using Kugg.Domain.Cards;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Kugg.Tests.Features.CardExecution;

namespace Kugg.Tests.Features.Runners;

/// <summary>A repository with an origin, a board that builds, checks and shares, and two computers.</summary>
internal sealed class RepositoryTeam : IAsyncDisposable
{
    private static readonly GitCli Git = new(new ProcessRunner());
    public required SampleRepository Sample { get; init; }
    public required McpDashboard Dashboard { get; set; }
    private TimeSpan Lease { get; init; }
    public required string Address { get; init; }
    public string Origin => Path.Combine(Sample.Root, "shared.git");
    public string OtherAddress => Address + "-other";
    public string OtherOrigin => Path.Combine(Sample.Root, "other.git");
    public RecordingLogger Log { get; } = new();
    public HttpClient Http { get; } = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <param name="leaseSeconds">How long a runner that went away keeps its step.</param>
    public static async Task<RepositoryTeam> StartAsync(int leaseSeconds = 60)
    {
        var lease = TimeSpan.FromSeconds(leaseSeconds);
        var token = TestContext.Current.CancellationToken;
        // A repository name may start with digits, which has broken text replacement before.
        var address = $"example.test/team/20260101000-{Guid.NewGuid():N}";
        var sample = await SampleRepository.CreateAsync("code", $"https://{address}", ("build", "check"), ("check", "share"), ("share", "done"));
        Assert.True((await Git.RunAsync(sample.Root, "clone --bare repo shared.git", token)).Succeeded);
        await RedirectAsync(sample.Root, sample.Repo, address);
        var board = Workspaces.BoardFolder(sample.Workspace, SampleRepository.Key);
        Directory.CreateDirectory(Path.Combine(board, "skills", "share"));
        File.WriteAllText(Path.Combine(board, "skills", "share", "SKILL.md"), "---\nname: Share\naccess: write\npushes: true\n---\n\nShare the branch.\n");
        File.WriteAllText(Path.Combine(board, "steps", "share.yaml"),
            "id: share\nname: share\nagents:\n  - id: code\n    skill: share\nroutes:\n  - outcome: completed\n    to: done\n");
        // As for a team: the server keeps the board, and every computer has a checkout of its own.
        sample.ForgetCheckout();
        WorkspaceRepos.AttachRunner(sample.Workspace, address);
        return new() { Sample = sample, Address = address, Lease = lease, Dashboard = await McpDashboard.StartAsync(sample.Home, runnerLease: lease) };
    }

    /// <summary>Stop the server and start another on the same data. Runners made after this know its address.</summary>
    public async Task RestartServerAsync()
    {
        await Dashboard.DisposeAsync();
        Dashboard = await McpDashboard.StartAsync(Sample.Home, runnerLease: Lease);
    }

    /// <summary>Connect a second repository to the workspace. Only computers created after this have it.</summary>
    public async Task ConnectOtherAsync()
    {
        Assert.True((await Git.RunAsync(Sample.Root, "clone -q --bare repo other.git", TestContext.Current.CancellationToken)).Succeeded);
        WorkspaceRepos.AttachRunner(Sample.Workspace, OtherAddress);
    }

    private async Task<string> CloneAsync(string origin, string address, string name, string owner)
    {
        var token = TestContext.Current.CancellationToken;
        var checkout = Path.Combine(Sample.Root, name);
        Assert.True((await Git.RunAsync(Sample.Root, $"clone -q {origin} {name}", token)).Succeeded);
        foreach (var command in new[] { $"remote set-url origin https://{address}", $"config user.name {owner}", "config user.email test@example.com" })
            Assert.True((await Git.RunAsync(checkout, command, token)).Succeeded);
        await RedirectAsync(Sample.Root, checkout, address, origin);
        return checkout;
    }

    private static async Task RedirectAsync(string root, string checkout, string address, string origin = "shared.git") =>
        Assert.True((await Git.RunAsync(checkout, $"config url.{new Uri(Path.Combine(root, origin)).AbsoluteUri}.insteadOf https://{address}", TestContext.Current.CancellationToken)).Succeeded);

    public async Task<RemoteRunner> ComputerAsync(string name, RecordingAgent agent, string? owner = null, HttpClient? http = null, RecoveryKey? key = null)
    {
        List<string> checkouts = [await CloneAsync("shared.git", Address, name, owner ?? "Test")];
        if (Directory.Exists(OtherOrigin)) checkouts.Add(await CloneAsync("other.git", OtherAddress, name + "-other", owner ?? "Test"));
        return new(http ?? Http, Dashboard.Server.Url, new ProcessRunner(), Log)
        {
            Agents = _ => agent, Clis = ["claude"], Home = name, Checkouts = checkouts,
            RegistryPath = Path.Combine(Sample.Root, name + ".json"),
            ReadRecoveryKey = () => key, FirstRecoveryAfter = TimeSpan.FromMilliseconds(100), RecoveryEvery = TimeSpan.FromMinutes(1),
        };
    }

    public async Task<string> OriginRefsAsync(string? origin = null) =>
        (await Git.RunAsync(origin ?? Origin, "for-each-ref --format=\"%(refname:short) %(objectname)\" refs/heads", TestContext.Current.CancellationToken)).Output;

    public async ValueTask DisposeAsync()
    {
        foreach (var entry in Log.Entries) TestContext.Current.TestOutputHelper?.WriteLine($"{entry.Message} {entry.Error}");
        Http.Dispose();
        await Dashboard.DisposeAsync();
        Sample.Dispose();
    }

    /// <summary>Start a job as the form in New job does.</summary>
    public async Task<string> StartInDashboardAsync(string request, string? repository, params string[] others)
    {
        var reply = await PostAsync("api/workspace/run", new { workspace = Sample.BoardId, request, tool = "claude", repository, otherRepositories = others });
        return reply.Trim();
    }

    public async Task<string> PostAsync(string path, object body)
    {
        using var content = new StringContent(System.Text.Json.JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json");
        return await PostAsync(path, content);
    }

    public async Task<string> PostAsync(string path, HttpContent content)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Dashboard.Server.Url + path) { Content = content };
        request.Headers.Add("Origin", Dashboard.Server.Url.TrimEnd('/'));
        request.Headers.Add("X-Kugg-Dashboard", "workspace");
        using var response = await Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"{path}: {response.StatusCode} {text}");
        return text;
    }

    internal static async Task CommitAsync(string worktree, string file, CancellationToken token)
    {
        await File.WriteAllTextAsync(Path.Combine(worktree, file), "work", token);
        Assert.True((await Git.RunAsync(worktree, $"add {file}", token)).Succeeded);
        Assert.True((await Git.RunAsync(worktree, $"commit -q -m {file}", token)).Succeeded);
    }

    // Every worktree of the job, as an agent finds them.
    internal static Dictionary<string, string> Worktrees(Kugg.Features.Agents.AgentRunOptions run) =>
        System.Text.Json.JsonDocument.Parse(run.Environment!["KUGG_REPOSITORIES"]).RootElement.EnumerateArray()
            .ToDictionary(item => item.GetProperty("repository").GetString()!, item => item.GetProperty("worktree").GetString()!);
}

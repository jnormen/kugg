using Kugg.Domain.Cards;
using Kugg.Features.Boards.Installation;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

namespace Kugg.Tests;

/// <summary>A Git repository in a workspace of its own, with one board whose steps a test writes.</summary>
internal sealed class SampleRepository : IDisposable
{
    public const string Key = "sample";
    private readonly string _root;

    private SampleRepository(string root, WorkspaceInfo workspace) => (_root, Workspace, Home) = (root, workspace, Path.Combine(root, "repo"));

    public string Repo => Path.Combine(_root, "repo");

    /// <summary>The test's own folder, beside the repository.</summary>
    public string Root => _root;
    public WorkspaceInfo Workspace { get; }
    private string EntryBoard { get; init; } = Key;
    public string BoardId => $"{Workspace.Id}/{EntryBoard}";
    /// <summary>The folder the board is found through: the repository, or the workspace's own folder
    /// once this machine has no checkout of it.</summary>
    public string Home { get; private set; } = "";

    public BoardRuntime Store => CardStore.Runtime(Home, EntryBoard);

    /// <summary>Take the checkout off the workspace: what is left is a server that keeps the board and
    /// its cards and has none of the code.</summary>
    public void ForgetCheckout()
    {
        WorkspaceRepos.Remove(Workspace, Repo);
        Home = Workspace.Folder;
    }

    public Card Card(string id) => Store.Board.Find(id) ?? throw new InvalidOperationException($"No card {id}.");

    /// <param name="steps">Each step's ID with where its outcome <c>completed</c> leads; the first is the board's start.
    /// Every step has one agent, <c>code</c>.</param>
    public static Task<SampleRepository> CreateAsync(params (string Step, string To)[] steps) => CreateAsync("code", null, steps);

    private static async Task<SampleRepository> CheckoutAsync(string? remote, string entryBoard)
    {
        var root = Directory.CreateTempSubdirectory("sample-repo-").FullName;
        var repo = Path.Combine(root, "repo");
        Directory.CreateDirectory(repo);
        var git = new GitCli(new ProcessRunner());
        foreach (var command in new[] { "init -q -b main", "config user.name Test", "config user.email test@example.com", "commit -q --allow-empty -m base" })
            Assert.True((await git.RunAsync(repo, command, TestContext.Current.CancellationToken)).Succeeded, command);
        if (remote != null) Assert.True((await git.RunAsync(repo, $"remote add origin {remote}", TestContext.Current.CancellationToken)).Succeeded);
        return new SampleRepository(root, TestWorkspace.Join(repo)) { EntryBoard = entryBoard };
    }

    public static async Task<SampleRepository> FromTemplateAsync(string template, string entryBoard)
    {
        var sample = await CheckoutAsync(null, entryBoard);
        try
        {
            WorkspaceTemplates.InstallCopy(sample.Workspace, template);
            return sample;
        }
        catch
        {
            TestWorkspace.DeleteCheckout(sample.Root);
            throw;
        }
    }

    /// <param name="agent">The one agent of every step.</param>
    /// <param name="remote">The address of the repository's <c>origin</c>, which is how another clone of it is known as the same repository.</param>
    public static async Task<SampleRepository> CreateAsync(string agent, string? remote, params (string Step, string To)[] steps)
    {
        var sample = await CheckoutAsync(remote, Key);
        var repo = sample.Repo;
        var folder = TestWorkspace.CreateEmptyBoard(repo, sample.Workspace, Key);
        File.WriteAllText(Path.Combine(folder, "board.yaml"),
            $"id: {Key}\nname: Sample\nstart: {steps[0].Step}\ncolumns:\n  - name: Work\n    steps: [{string.Join(", ", steps.Select(s => $"./steps/{s.Step}.yaml"))}]\n    triggers: [mcp, dashboard]\n  - name: Finished\n    states: [done, failed, stopped]\n");
        foreach (var (step, to) in steps)
            File.WriteAllText(Path.Combine(folder, "steps", $"{step}.yaml"),
                $"id: {step}\nname: {step}\nagents:\n  - id: {agent}\n    instructions: ./instructions/work.md\nroutes:\n  - outcome: completed\n    to: {to}\n");
        return sample;
    }

    /// <summary>Create a card as a chat does, in the repository with this identity or folder.</summary>
    public async Task<string> CreateCardAsync(McpDashboard dashboard, string? repo, string startedBy = "Test", Dictionary<string, object?>? more = null)
    {
        var call = new Dictionary<string, object?> { ["board"] = BoardId, ["request"] = "Do the work", ["cli"] = "claude", ["startedBy"] = startedBy };
        if (repo != null) call["repo"] = repo;
        foreach (var (key, value) in more ?? []) call[key] = value;
        var result = await dashboard.Client.CallToolAsync("create_card", call, cancellationToken: TestContext.Current.CancellationToken);
        var text = ((ModelContextProtocol.Protocol.TextContentBlock)result.Content.Single()).Text;
        Assert.True(result.IsError != true, text);
        return System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("card").GetString()!;
    }

    /// <summary>The card once <paramref name="until"/> holds: the server moves it after the runner's report is accepted.</summary>
    public async Task<Card> CardWhenAsync(string id, Func<Card, bool> until)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        while (true)
        {
            var card = CardStore.Runtime(Workspace.Folder, EntryBoard).Board.Find(id)!;
            if (until(card)) return card;
            try { await Task.Delay(30, limit.Token); }
            catch (OperationCanceledException) { Assert.Fail($"The card stayed in {card.Stage}: {card.Note}\n{string.Join('\n', card.Events.Select(e => e.Text))}"); }
        }
    }

    public void Dispose()
    {
        // The card's store and any worktree live in the factory folder, outside the test's own.
        var state = Store;
        foreach (var job in Directory.Exists(state.StateDirectory) ? state.Board.Read().Jobs : [])
            if (job.Worktree is { } worktree) TestWorkspace.DeleteDirectory(worktree);
        TestWorkspace.DeleteDirectory(state.StateDirectory);
        TestWorkspace.DeleteCheckout(_root);
    }
}

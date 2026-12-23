using System.Text.Json;
using Kugg.Features.CardExecution;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Kugg.Tests.Features.CardExecution;

namespace Kugg.Tests.Features.Runners;

/// <summary>A repository's ignore file, read and changed in the dashboard through a computer that can sign in to Git.</summary>
[Trait("Category", "Regression")]
public sealed class IgnoreFileTests
{
    private static readonly GitCli Git = new(new ProcessRunner());
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Save_PutsTheChangeOnABranchOfItsOwnAndLeavesTheCheckoutAlone()
    {
        // Arrange
        await using var team = await RepositoryTeam.StartAsync();
        var runner = await team.ComputerAsync("one", new RecordingAgent((_, _) => Task.FromResult("completed")));
        var mine = Path.Combine(team.Sample.Root, "one");
        await File.WriteAllTextAsync(Path.Combine(mine, "own.txt"), "mine", Token);
        var refs = await team.OriginRefsAsync();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await runner.RunOnceAsync(0, Token);
        var running = runner.RunAsync(stop.Token);

        // Act
        var opened = await AskAsync(team, null, null);
        var saved = await AskAsync(team, "local/\r\nhemlig-å.json\r\n", null);
        var stale = await SendAsync(team, "other/", "0123456789012345678901234567890123456789");
        await stop.CancelAsync();
        await running;

        // Assert
        Assert.Equal("main", opened.GetProperty("base").GetString());
        Assert.Equal("", opened.GetProperty("text").GetString());
        var branch = saved.GetProperty("branch").GetString()!;
        Assert.StartsWith("kugg/ignore-file-", branch);
        Assert.Equal("local/\nhemlig-å.json", (await Git.RunAsync(team.Origin, $"show {branch}:.gitignore", Token)).Output);
        Assert.Equal(".gitignore", (await Git.RunAsync(team.Origin, $"diff --name-only main {branch}", Token)).Output);
        Assert.Contains(refs, await team.OriginRefsAsync());
        Assert.Equal("?? own.txt", (await Git.RunAsync(mine, "status --porcelain", Token)).Output);
        Assert.Equal("main", await Git.CurrentBranchAsync(mine, Token));
        Assert.Equal(System.Net.HttpStatusCode.PreconditionFailed, stale.Status);
        Assert.Equal("", JsonDocument.Parse(stale.Text).RootElement.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Open_SaysWhichComputerIsMissing()
    {
        // Arrange
        await using var team = await RepositoryTeam.StartAsync();

        // Act
        var result = await SendAsync(team, null, null);

        // Assert
        Assert.Equal(System.Net.HttpStatusCode.Conflict, result.Status);
        Assert.Contains("No computer", result.Text);
    }

    [Fact]
    public async Task Open_IsRefusedForARepositoryTheWorkspaceDoesNotHave()
    {
        // Arrange
        await using var team = await RepositoryTeam.StartAsync();

        // Act
        var result = await SendAsync(team, null, null, "example.test/team/unknown");

        // Assert
        Assert.Equal(System.Net.HttpStatusCode.NotFound, result.Status);
    }

    private static async Task<JsonElement> AskAsync(RepositoryTeam team, string? text, string? version)
    {
        var (status, reply) = await SendAsync(team, text, version);
        Assert.True(status == System.Net.HttpStatusCode.OK, $"{status} {reply}");
        return JsonDocument.Parse(reply).RootElement;
    }

    private static async Task<(System.Net.HttpStatusCode Status, string Text)> SendAsync(RepositoryTeam team, string? text, string? version, string? repository = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, team.Dashboard.Server.Url + "api/workspaces/ignore-file")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { workspace = team.Sample.Workspace.Id, repository = repository ?? team.Address, text, version }),
                System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Origin", team.Dashboard.Server.Url.TrimEnd('/'));
        request.Headers.Add("X-Kugg-Dashboard", "workspace");
        using var response = await team.Http.SendAsync(request, Token);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Token));
    }
}

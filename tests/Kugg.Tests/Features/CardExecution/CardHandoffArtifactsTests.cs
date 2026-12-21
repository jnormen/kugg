using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;

namespace Kugg.Tests.Features.CardExecution;

public sealed class CardHandoffArtifactsTests
{
    [Fact]
    public async Task RemoteOperationRequiresAValidCurrentRunnerLease()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunnerAuthorization.DemandAsync(sample.Root, token));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        File.WriteAllText(Path.Combine(sample.Root, RunnerAuthorization.FileName),
            JsonSerializer.Serialize(new RunnerAuthorization(dashboard.Server.Url, new(Assignment: "expired", LeaseId: "old")), BoardJson.Options));
        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => RunnerAuthorization.DemandAsync(sample.Root, token));
        Assert.Equal(System.Net.HttpStatusCode.Conflict, refused.StatusCode);
    }

    [Fact]
    public async Task CurrentSummaryUsesLatestVisitPerStepAndKeepsHistoricalReports()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var card = new Card { Id = "123", Title = "A story", Branch = "work", Base = "main" };
        var folder = sample.Store.JobDirectory(card.Id);
        foreach (var (visit, step, text) in new[] { (1, "build", "First implementation"), (2, "check", "Checks passed"), (3, "build", "Revised implementation") })
        {
            var path = Path.Combine(folder, $"visit-{visit}");
            Directory.CreateDirectory(path);
            card.Steps.Add(new() { Step = "code", WorkspaceRun = new(visit, step, step, null, false) });
            File.WriteAllText(Path.Combine(path, "code.md"), text);
            File.WriteAllText(Path.Combine(path, "code" + StepRunner.ReceiptFile),
                JsonSerializer.Serialize(new MemberReport("code", "PASS", "## Summary\n" + text + "\n## Evidence\nDetailed evidence")));
        }
        CardSummary.Update(sample.Store, card);
        var summary = File.ReadAllText(Path.Combine(folder, CardSummary.FileName));
        Assert.Contains("Revised implementation", summary);
        Assert.Contains("Checks passed", summary);
        Assert.DoesNotContain("First implementation", summary);
        Assert.DoesNotContain("Detailed evidence", summary);
        Assert.Equal("First implementation", File.ReadAllText(Path.Combine(folder, "visit-1/code.md")));
        Assert.Contains("visit-3/code.md", summary);
    }

    [Fact]
    public async Task SavedDiffSurvivesWorktreeAndBranchRemovalAndIsServedByTheDashboard()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        var token = TestContext.Current.CancellationToken;
        var git = new GitCli(new ProcessRunner());
        var card = new Card { Id = "123", Title = "Persistent diff", Branch = "card-123", Base = "main", Worktree = Path.Combine(sample.Root, "tree") };
        Assert.True((await git.EnsureWorktreeAsync(sample.Repo, card.Worktree, card.Branch, card.Base, token)).Succeeded);
        File.WriteAllText(Path.Combine(card.Worktree, "change.txt"), "Persistent code");
        Assert.True((await git.RunAsync(card.Worktree, "add change.txt", token)).Succeeded);
        Assert.True((await git.RunAsync(card.Worktree, "commit -m Change", token)).Succeeded);
        Directory.CreateDirectory(sample.Store.JobDirectory(card.Id));
        sample.Store.Board.Update(board => board.Jobs.Add(card));
        await CardChanges.CaptureAsync(sample.Store, card, git, token);
        Assert.True((await git.RunAsync(sample.Repo, $"worktree remove \"{card.Worktree}\"", token)).Succeeded);
        Assert.True((await git.RunAsync(sample.Repo, $"branch -D {card.Branch}", token)).Succeeded);
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo);
        using var http = new HttpClient();
        using var reply = await http.GetAsync($"{dashboard.Server.Url}api/diff?repo={Uri.EscapeDataString(sample.BoardId)}&job={card.Id}", token);
        Assert.True(reply.IsSuccessStatusCode, await reply.Content.ReadAsStringAsync(token));
        Assert.Contains("Persistent code", await reply.Content.ReadAsStringAsync(token));
    }
}

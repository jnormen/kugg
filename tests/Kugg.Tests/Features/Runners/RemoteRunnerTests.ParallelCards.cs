using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.CardExecution;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using static Kugg.Tests.Features.Runners.RunnerQueueTests;

namespace Kugg.Tests.Features.Runners;

public sealed partial class RemoteRunnerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ParallelCardsKeepTheirHeadsAndSeeTheNewBaseAtReview(bool sameFile)
    {
        using var sample = await SampleRepository.CreateAsync(("edit", "inspect"), ("inspect", "done"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var git = new GitCli(new ProcessRunner());
        async Task<string> Git(string path, string arguments)
        {
            var result = await git.RunAsync(path, arguments, token);
            Assert.True(result.Succeeded, result.Combined);
            return result.Output.Trim();
        }

        var remote = Path.Combine(sample.Root, "origin.git");
        await Git(sample.Repo, $"clone --bare . \"{remote}\"");
        await Git(sample.Repo, $"remote add origin \"{remote}\"");
        WorkspaceRepos.Add(sample.Workspace, sample.Repo);
        var original = await Git(remote, "rev-parse main");
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        using var http = new HttpClient();

        // Identical requests must still allocate different cards. Neither author can finish alone.
        var ids = await Task.WhenAll(NewCardAsync(dashboard, sample), NewCardAsync(dashboard, sample));
        Assert.NotEqual(ids[0], ids[1]);
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrivals = 0;
        var fileNumber = 0;
        var author = new ScriptedAgent(("Edited", "completed"))
        {
            OnWorktree = async (tree, ct) =>
            {
                var name = await Git(tree, "branch --show-current");
                var file = sameFile ? "shared.txt" : $"{Interlocked.Increment(ref fileNumber)}.txt";
                await File.WriteAllTextAsync(Path.Combine(tree, file), name, ct);
                if (Interlocked.Increment(ref arrivals) == 2) both.TrySetResult();
                await both.Task.WaitAsync(ct);
                await Git(tree, $"add {file}");
                await Git(tree, "commit -m edit");
            }
        };
        var writer = Runner(dashboard, author, http);
        await Task.WhenAll(writer.RunOnceAsync(15, token), writer.RunOnceAsync(15, token));
        Assert.Equal(2, author.Worktrees.Distinct().Count());
        var cards = await Task.WhenAll(ids.Select(id => UntilAsync(sample, id, card => card.Stage != "edit")));
        Assert.NotEqual(cards[0].Branch, cards[1].Branch);
        foreach (var card in cards)
        {
            Assert.Equal("inspect", card.Stage);
            Assert.Equal(card.PublishedHead, await Git(remote, $"rev-parse refs/heads/{card.Branch}"));
            var file = await Git(remote, $"ls-tree --name-only {card.PublishedHead}");
            Assert.Equal(card.Branch, await Git(remote, $"show {card.PublishedHead}:{file}"));
        }
        Assert.Equal(original, await Git(remote, "rev-parse main"));

        // Simulate the provider fast-forwarding the first approved head while both reviews wait.
        await Git(remote, $"update-ref refs/heads/main {cards[0].PublishedHead} {original}");
        var reader = Runner(dashboard, new MergeProbe(git, cards[0].PublishedHead!), http);
        await Task.WhenAll(reader.RunOnceAsync(15, token), reader.RunOnceAsync(15, token));
        var inspected = await Task.WhenAll(ids.Select(id => UntilAsync(sample, id, c => c.Stage != "inspect")));
        Assert.Equal("done", inspected[0].Stage);
        Assert.Equal(sameFile ? Stage.NeedsHuman : "done", inspected[1].Stage);
        if (sameFile)
            Assert.Equal(cards[1].PublishedHead, await Git(remote, $"rev-parse refs/heads/{cards[1].Branch}"));
        Assert.Equal(cards[0].PublishedHead, await Git(remote, "rev-parse main"));
        Assert.Equal(original, await Git(sample.Repo, "rev-parse HEAD"));
    }

    // Test the merge against the actual refreshed base without writing to the target branch.
    private sealed class MergeProbe(GitCli git, string expectedBase) : IAgentRunner
    {
        public string Tool => "claude";

        public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken token)
        {
            var tree = options.WorkingDirectory;
            Assert.Equal(expectedBase, (await git.RunAsync(tree, "rev-parse origin/main", token)).Output.Trim());
            var result = await git.RunAsync(tree, "merge-tree --write-tree origin/main HEAD", token);
            Assert.True(result.ExitCode is 0 or 1, result.Combined);
            await File.WriteAllTextAsync(options.ReportFile!, result.Combined, token);
            await File.WriteAllTextAsync(options.ReportFile + ".outcome", result.Succeeded ? "completed" : "ASK", token);
            return 0;
        }
    }
}

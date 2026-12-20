using System.Net;
using System.Text.Json;
using Kugg.Boards;
using Kugg.Engine;
using static Kugg.Tests.RunnerQueueTests;

namespace Kugg.Tests;

public sealed partial class FactoryResilienceTests
{
    // Five real branches and the templates' HTTP assignments. Script the agent decisions
    // and use the local target checkout in place of a hosted PR provider.
    [Theory]
    [InlineData("dark-factory", false)]
    [InlineData("dark-factory", true)]
    [InlineData("enterprise", false)]
    [InlineData("enterprise", true)]
    public async Task FiveBranchesShareOneTarget(string template, bool conflicts)
    {
        using var sample = await SampleRepository.FromTemplateAsync(template, template == "enterprise" ? "orchestrator" : template);
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: LeaseDuration);
        var ids = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => NewCardAsync(server, sample)));
        var compact = template == "enterprise";
        var git = new IntegrationRepo(sample, conflicts, compact);
        foreach (var step in template == "enterprise"
                     ? new[] { "intake", "spec", "build", "pr" }
                     : new[] { "intake", "spec", "prepare", "build", "gate", "acceptance", "review", "docs", "pr" })
        {
            var wave = await Task.WhenAll(ids.Select(_ => Take(server)));
            Assert.Equal(5, wave.DistinctBy(g => g.Card).Count());
            Assert.All(wave, g => Assert.Equal(step, g.Step));
            if (step == "build") await Task.WhenAll(wave.Select(git.CreateBranch));
            await Task.WhenAll(wave.Select(g => CompleteVisit(server, g, git)));
        }

        await Task.WhenAll(ids.Select(id => UntilAsync(sample, id, j => j.Assignment?.Step == (compact ? "review" : "approve"))));
        var polls = await Task.WhenAll(ids.Select(_ => RunnerAsync(server, "take", Worker with { WaitSeconds = 0 })));
        Assert.Equal(4, polls.Count(p => p.Status == HttpStatusCode.NoContent));
        var first = Assert.Single(polls, p => p.Status == HttpStatusCode.OK).Body.Deserialize<StepAssignment>(BoardJson.Options)!;
        await CompleteVisit(server, first, git);
        // An external writer can still advance the protected branch after a decision.
        await git.AdvanceTarget();
        var next = await Take(server);
        Assert.Equal((first.Card, "merge"), (next.Card, next.Step));
        await CompleteVisit(server, next, git);
        for (var i = 0; git.Finished < 5 && i < 60; i++)
            await CompleteVisit(server, await Take(server), git);

        Assert.Equal(5, git.Finished);
        var cards = await Task.WhenAll(ids.Select(id => UntilAsync(sample, id, j => j.Ended != null || j.Stage == Stage.NeedsHuman)));
        Assert.Equal(conflicts ? 4 : 5, cards.Count(c => c.Stage == "merged"));
        Assert.Contains(cards, c => c.Events.Any(e => e.Outcome == "REVIEW_REQUIRED"));
        if (compact)
        {
            foreach (var card in cards)
            {
                var visited = card.Events.Where(e => e.Outcome != null).Select(e => e.StepId).ToArray();
                if (card.Stage == Stage.NeedsHuman) Assert.Equal("build", card.Progress.PausedAt);
                else Assert.Equal(["build", "pr", "review", "merge"], visited.TakeLast(4));
            }
            // The first branch can be the one that ultimately needs an owner to resolve a conflict.
            var invalidated = cards.Single(c => c.Id == first.Card);
            Assert.Equal(["review", "merge", "pr", "review"],
                invalidated.Events.Where(e => e.Outcome != null).Skip(4).Take(4).Select(e => e.StepId));
            if (conflicts) Assert.Equal(2, git.Repairs);
            await git.Verify(cards);
            return;
        }
        foreach (var card in cards)
        {
            var results = card.Events.Where(e => e.Outcome != null).Select(e => e.Outcome).ToList();
            Assert.True(results.Count(o => o == "REFRESHED") <= 1);
            var i = results.IndexOf("REFRESHED");
            if (i >= 0)
                Assert.Equal(["PASS", "APPROVED", "MERGED"], results.Skip(i + 1));
        }
        if (!conflicts) Assert.All(cards, c => Assert.Contains(c.Events, e => e.Outcome == "REFRESHED"));
        if (conflicts)
        {
            var stopped = Assert.Single(cards, c => c.Stage == Stage.NeedsHuman);
            Assert.Equal("resolve", stopped.Progress.PausedAt);
            var fixedCard = Assert.Single(cards, c => c.Events.Any(e => e.Outcome == "RESOLVED"));
            var decisions = fixedCard.Events.Where(e => e.Outcome != null).SkipWhile(e => e.Outcome != "RESOLVED");
            Assert.Equal(["resolve", "rebuild", "recheck", "acceptance", "review", "docs", "pr", "approve"],
                decisions.Take(8).Select(e => e.StepId));
            Assert.Equal("MERGED", decisions.Last().Outcome);
        }
        await git.Verify(cards);
    }

    private static async Task CompleteVisit(McpDashboard server, StepAssignment grant, IntegrationRepo git)
    {
        var outcome = grant.Step switch
        {
            "intake" when git.Compact => "TASK",
            "review" when git.Compact => await git.Approve(grant.Card) == "APPROVED" ? "PASS" : "CHANGES",
            "build" when git.Compact => await git.UpdateIfNeeded(grant.Card),
            "intake" => "ACCEPT", "triage" => "TASK", "spec" => "READY_TO_BUILD", "prepare" => "PASS",
            "build" or "rebuild" or "pr" => "completed",
            "gate" or "recheck" or "acceptance" or "review" or "review-refresh" => "PASS", "docs" => "UNCHANGED",
            "approve" => await git.Approve(grant.Card),
            "merge" => await git.Deliver(grant.Card),
            "refresh" => await git.Refresh(grant.Card),
            "resolve" => await git.Resolve(grant.Card),
            _ => throw new InvalidOperationException(grant.Step)
        };
        var response = await RunnerAsync(server, "report", Report(grant, outcome));
        Assert.True(response.Status == HttpStatusCode.OK, response.Text);
    }

    private sealed class IntegrationRepo(SampleRepository sample, bool conflicts, bool compact)
    {
        public bool Compact => compact;
        public int Repairs => _repairs;
        private readonly GitCli _git = new(new ProcessRunner());
        private readonly Dictionary<string, (string Source, string Target)> _approved = [];
        private int _authors;
        private int _repairs;
        public int Finished { get; private set; }

        private string Tree(string id) => Path.Combine(sample.Root, $"tree-{id}");

        private async Task<string> Run(string dir, string args)
        {
            var result = await _git.RunAsync(dir, args, TestContext.Current.CancellationToken);
            Assert.True(result.Succeeded, result.Combined);
            return result.Output.Trim();
        }

        public async Task CreateBranch(StepAssignment grant)
        {
            var id = grant.Card;
            var tree = Tree(id);
            var attached = await _git.EnsureWorktreeAsync(sample.Repo, tree, grant.State!.Branch, "main", TestContext.Current.CancellationToken);
            Assert.True(attached.Succeeded, attached.Combined);
            var file = conflicts && Interlocked.Increment(ref _authors) <= 3 ? "formats" : $"file-{id}";
            File.WriteAllText(Path.Combine(tree, file), id + "\n");
            await Run(tree, $"add {file}");
            await Run(tree, "commit -m add");
        }

        public async Task<string> Approve(string id)
        {
            var tree = Tree(id);
            var target = await Run(tree, "rev-parse main");
            var source = await Run(tree, "rev-parse HEAD");
            var check = await _git.RunAsync(tree, $"merge-tree --write-tree {target} {source}", TestContext.Current.CancellationToken);
            Assert.True(check.ExitCode is 0 or 1, check.Combined);
            if (!check.Succeeded) return "CONFLICT";
            if (await Run(tree, "merge-base HEAD main") != target) return "UPDATE_REQUIRED";
            _approved[id] = (source, target);
            return "APPROVED";
        }

        public async Task<string> UpdateIfNeeded(string id)
        {
            var tree = Tree(id);
            if (await Run(tree, "merge-base HEAD main") == await Run(tree, "rev-parse main")) return "PASS";
            var check = await _git.RunAsync(tree, "merge-tree --write-tree main HEAD", TestContext.Current.CancellationToken);
            Assert.True(check.ExitCode is 0 or 1, check.Combined);
            var outcome = check.Succeeded ? await Refresh(id) : await Resolve(id);
            return outcome == "ASK" ? outcome : "PASS";
        }

        public Task<string> AdvanceTarget() => Run(sample.Repo, "commit --allow-empty -m external");

        public async Task<string> Refresh(string id)
        {
            var tree = Tree(id);
            var prior = await Run(tree, "diff --raw --no-abbrev --no-renames main...HEAD");
            Assert.NotEmpty(prior);
            await Run(tree, "merge --no-ff -m refresh main");
            Assert.Equal(prior, await Run(tree, "diff --raw --no-abbrev --no-renames main HEAD"));
            return "REFRESHED";
        }

        public async Task<string> Deliver(string id)
        {
            var (source, target) = _approved[id];
            Assert.Equal(source, await Run(Tree(id), "rev-parse HEAD"));
            if (target != await Run(sample.Repo, "rev-parse main"))
            {
                var check = await _git.RunAsync(sample.Repo, $"merge-tree --write-tree main {source}", TestContext.Current.CancellationToken);
                Assert.True(check.ExitCode is 0 or 1, check.Combined);
                return check.Succeeded ? "REVIEW_REQUIRED" : "CONFLICT";
            }
            await Run(sample.Repo, $"merge --no-ff -m deliver {source}");
            Finished++;
            return "MERGED";
        }

        public async Task<string> Resolve(string id)
        {
            var tree = Tree(id);
            var source = await Run(tree, "rev-parse HEAD");
            var merge = await _git.RunAsync(tree, "merge --no-ff --no-commit main", TestContext.Current.CancellationToken);
            Assert.Equal(1, merge.ExitCode);
            Assert.Equal("formats", await Run(tree, "diff --name-only --diff-filter=U"));
            if (++_repairs > 1)
            {
                await Run(tree, "merge --abort");
                Assert.Equal(source, await Run(tree, "rev-parse HEAD"));
                Finished++;
                return "ASK";
            }
            File.WriteAllText(Path.Combine(tree, "formats"), await Run(tree, "show main:formats") + "\n" + id + "\n");
            await Run(tree, "add formats");
            await Run(tree, "commit -m resolve");
            return "RESOLVED";
        }

        public async Task Verify(Card[] cards)
        {
            var files = Directory.GetFiles(sample.Repo).SelectMany(File.ReadAllLines).Order();
            Assert.Equal(cards.Where(c => c.Stage == "merged").Select(c => c.Id).Order(), files);
            Assert.Equal(Finished - cards.Count(c => c.Stage == Stage.NeedsHuman),
                int.Parse(await Run(sample.Repo, "rev-list --first-parent --count --merges main")));
            foreach (var card in cards) Assert.Empty(await Run(Tree(card.Id), "status --porcelain"));
        }
    }
}

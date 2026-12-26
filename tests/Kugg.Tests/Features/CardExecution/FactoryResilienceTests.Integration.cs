using System.Net;
using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Actions;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Kugg.Tests.Features.Runners;
using static Kugg.Tests.Features.Runners.RunnerQueueTests;

namespace Kugg.Tests.Features.CardExecution;

public sealed partial class FactoryResilienceTests
{
    // Five real branches and the templates' HTTP assignments. Script the agent decisions
    // and use the local target checkout in place of a hosted PR provider.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FiveBranchesShareOneTarget(bool conflicts) => CheckBranches("dark-factory", conflicts);

    internal static async Task CheckBranches(string template, bool conflicts)
    {
        using var sample = await SampleRepository.FromTemplateAsync(template, template == "enterprise" ? "orchestrator" : template);
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: LeaseDuration);
        var ids = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => NewCardAsync(server, sample)));
        var compact = template == "enterprise";
        var git = new IntegrationRepo(sample, conflicts, compact);
        foreach (var step in template == "enterprise"
                     ? new[] { "intake", "spec", "build", "pr", "specialists" }
                     : new[] { "intake", "spec", "prepare", "build", "gate", "acceptance", "pr", "review", "review-decision", "docs" })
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
        // The invalidated PR repeats publication and specialist review. Each target
        // revision can send every remaining branch through decision, build, PR and
        // specialists once. Each successful branch adds a final decision and merge.
        var remainingRounds = ids.Length * (ids.Length + 1) / 2;
        var maxAssignments = compact ? 2 + 4 * remainingRounds + 2 * ids.Length : 60;
        var returns = new Dictionary<string, int>();
        for (var i = 0; git.Finished < ids.Length && i < maxAssignments; i++)
        {
            var grant = await Take(server);
            var outcome = await CompleteVisit(server, grant, git);
            if (!compact || outcome is not ("CHANGES" or "CONFLICT" or "UPDATE_REQUIRED")) continue;

            // Other branches can move the target more than twice. Exercise the real pause
            // and answer only the expected rework question, never a Git conflict.
            var count = returns[grant.Card] = returns.GetValueOrDefault(grant.Card) + 1;
            var card = await UntilAsync(sample, grant.Card,
                c => c.Stage == Stage.NeedsHuman || c.Assignment?.Step == "build");
            if (count <= 2)
            {
                Assert.Equal("build", card.Stage);
                continue;
            }
            Assert.Equal(Stage.NeedsHuman, card.Stage);
            Assert.Equal(grant.Step, card.Progress.PausedAt);
            Assert.Equal("build", card.Progress.Destination);
            Assert.Equal(grant.Visit, card.Progress.Visit);
            Assert.Contains("2 automatic rework attempts", card.Note);
            var reply = await server.Client.CallToolAsync("answer_card", new Dictionary<string, object?>
            {
                ["board"] = $"{sample.Workspace.Id}/{grant.Board}", ["card"] = $"{grant.Card}~{grant.HomeBoard}",
                ["visit"] = grant.Visit, ["answer"] = "Verify the updated target once more."
            }, cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(reply.IsError == true);
        }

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
                else Assert.Equal(["build", "pr", "specialists", "review", "merge"], visited.TakeLast(5));
            }
            // The first branch can be the one that ultimately needs an owner to resolve a conflict.
            var invalidated = cards.Single(c => c.Id == first.Card);
            Assert.Equal(["review", "merge", "pr", "specialists", "review"],
                invalidated.Events.Where(e => e.Outcome != null).Skip(5).Take(5).Select(e => e.StepId));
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
            Assert.Equal(["resolve", "rebuild", "recheck", "acceptance", "pr", "review", "review-decision", "docs", "approve"],
                decisions.Take(9).Select(e => e.StepId));
            Assert.Equal("MERGED", decisions.Last().Outcome);
        }
        await git.Verify(cards);
    }

    private static async Task<string> CompleteVisit(McpDashboard server, StepAssignment grant, IntegrationRepo git)
    {
        var outcome = grant.Step switch
        {
            "intake" when git.Compact => "TASK",
            "review" when git.Compact => await git.Approve(grant.Card) == "APPROVED" ? "PASS" : "CHANGES",
            "build" when git.Compact => await git.UpdateIfNeeded(grant.Card),
            "intake" => "ACCEPT", "triage" => "TASK", "spec" => "READY_TO_BUILD", "prepare" => "PASS",
            "pr" when !git.Compact => "FULL",
            "build" or "rebuild" or "pr" => "completed",
            "gate" or "recheck" or "acceptance" or "review" or "specialists" or "review-decision" or "review-refresh" => "PASS", "docs" => "UNCHANGED",
            "approve" => await git.Approve(grant.Card),
            "merge" => await git.Deliver(grant.Card),
            "refresh" => await git.Refresh(grant.Card),
            "resolve" => await git.Resolve(grant.Card),
            _ => throw new InvalidOperationException(grant.Step)
        };
        var response = await RunnerAsync(server, "report", Report(grant, outcome));
        Assert.True(response.Status == HttpStatusCode.OK, response.Text);
        return outcome;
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

        private async Task<(string Source, string Target)> Revisions(string id)
        {
            var pair = (await Run(Tree(id), "rev-parse HEAD main")).Split('\n', StringSplitOptions.TrimEntries);
            Assert.Equal(2, pair.Length);
            return (pair[0], pair[1]);
        }

        public async Task<string> Approve(string id)
        {
            var tree = Tree(id);
            var (source, target) = await Revisions(id);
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
            var current = await _git.RunAsync(tree, "merge-base --is-ancestor main HEAD", TestContext.Current.CancellationToken);
            Assert.True(current.ExitCode is 0 or 1, current.Combined);
            if (current.Succeeded) return "PASS";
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
            var current = await Revisions(id);
            Assert.Equal(source, current.Source);
            if (target != current.Target)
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
            var statuses = await Task.WhenAll(cards.Select(card => Run(Tree(card.Id), "status --porcelain")));
            Assert.All(statuses, status => Assert.Empty(status));
        }
    }
}

// Separate checkouts and servers let xUnit schedule both templates within its normal worker limit.
public sealed class EnterpriseBranchTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FiveBranchesShareOneTarget(bool conflicts) => FactoryResilienceTests.CheckBranches("enterprise", conflicts);
}

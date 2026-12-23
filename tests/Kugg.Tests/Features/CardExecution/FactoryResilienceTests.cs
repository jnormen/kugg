using System.Net;
using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Runners;
using Kugg.Features.Skills;
using Kugg.Tests.Features.Runners;
using static Kugg.Tests.Features.Runners.RunnerQueueTests;

namespace Kugg.Tests.Features.CardExecution;

/// <summary>Generated schedules run through the same HTTP queue as remote workers. No live CLI or provider.</summary>
public sealed partial class FactoryResilienceTests
{
    private static int Setting(string name, int fallback, int maximum)
    {
        if (Environment.GetEnvironmentVariable(name) is not { } raw) return fallback;
        return int.TryParse(raw, out var value) && value > 0 && value <= maximum
            ? value : throw new ArgumentException($"{name} must be 1..{maximum}.");
    }

    private static IEnumerable<int> Seeds()
    {
        int start = Setting("KUGG_RESILIENCE_SEED", 20261214, int.MaxValue - 100);
        return Enumerable.Range(start, Setting("KUGG_RESILIENCE_ROUNDS", 1, 100));
    }

    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);
    private sealed record Visit(string Board, string Step, string Outcome);

    // Independent expectations for the shipped templates, never inferred from the route under test.
    private static List<Visit> Journey(string template, Random random, string verdict)
    {
        const string dark = "dark-factory", bug = "bug-factory", intake = "orchestrator";
        List<Visit> path = [];
        void Build(bool highRisk, string outcome = "PASS")
        {
            path.Add(new(dark, "build", "completed"));
            path.Add(new(dark, "gate", highRisk ? "HIGH_RISK" : "PASS"));
            if (highRisk) path.Add(new(dark, "mutation", random.Next(2) == 0 ? "PASS" : "UNMEASURED"));
            path.Add(new(dark, "acceptance", outcome));
            path.Add(new(dark, "pr", outcome == "PASS" ? "FULL" : outcome));
        }

        if (template == "custom")
            return [new("sample", "weave", "completed"), new("sample", "pack", "completed")];
        if (template == "enterprise")
        {
            path.AddRange([new(intake, "intake", "BUG"),
                new(bug, "diagnose", "CONFIRMED"), new(bug, "fix", "completed"),
                new(bug, "verify", verdict),
                new(dark, "pr", "completed"), new(dark, "specialists", "CHANGES"), new(dark, "review", "CHANGES"), new(dark, "build", "PASS"),
                new(dark, "pr", "completed"), new(dark, "specialists", "PASS"), new(dark, "review", "PASS"), new(dark, "merge", "MERGED")]);
            return path;
        }
        else
        {
            path.Add(new(dark, "intake", "ACCEPT"));
            path.Add(new(dark, "spec", "READY_TO_BUILD"));
            path.Add(new(dark, "prepare", "PASS"));
            Build(highRisk: verdict != "ROUTINE", outcome: verdict);
        }
        if (verdict == "ROUTINE") path.AddRange([new(dark, "review-change", "BROADEN"), new(dark, "review-change-decision", "BROADEN")]);
        if (verdict == "SYSTEMS") path.AddRange([new(dark, "review-systems", "BROADEN"), new(dark, "review-systems-decision", "BROADEN")]);
        path.Add(new(dark, "review", "CHANGES"));
        path.Add(new(dark, "review-decision", "CHANGES"));
        Build(random.Next(2) == 0);
        path.AddRange([new(dark, "review", "PASS"), new(dark, "review-decision", "PASS"), new(dark, "docs", "UNCHANGED"),
            new(dark, "approve", "APPROVED"), new(dark, "merge", "MERGED")]);
        return path;
    }

    [Theory]
    [Trait("Category", "Smoke")]
    [InlineData("dark-factory", "PASS")]
    [InlineData("dark-factory", "ROUTINE")]
    [InlineData("enterprise", "PASS")]
    [InlineData("custom", "PASS")]
    public async Task ReassignmentDuringRestartCannotReviveAnOldReport(string template, string verdict)
    {
        foreach (var seed in Seeds())
        {
            var random = new Random(seed);
            var visits = Journey(template, random, verdict);
            var trace = new List<string>();
            using var sample = template == "custom"
                ? await SampleRepository.CreateAsync("artisan", null, ("weave", "pack"), ("pack", "done"))
                : await SampleRepository.FromTemplateAsync(template, visits[0].Board);
            var clock = new LeaseClock();
            Task<McpDashboard> Start() => McpDashboard.StartAsync(sample.Repo, runnerLease: LeaseDuration, runnerClock: clock);
            var server = await Start();
            try
            {
                var id = await NewCardAsync(server, sample);
                RunnerCall? late = null;
                var receipts = new List<RunnerCall>();
                var versions = new Dictionary<string, string>();
                var interrupt = template == "custom" ? random.Next(visits.Count) : visits.FindIndex(v => v.Step is "review" or "review-change" or "review-systems");
                for (int i = 0; i < visits.Count; i++)
                {
                    var visit = visits[i];
                    trace.Add($"{visit.Board}/{visit.Step}={visit.Outcome}");
                    var grant = await Take(server);
                    Assert.Equal((id, visit.Board, visit.Step, i + 1), (grant.Card, grant.Board, grant.Step, grant.Visit));
                    versions.TryAdd(grant.Board, grant.Version);
                    Assert.Equal(versions[grant.Board], grant.Version);
                    if (i == interrupt)
                    {
                        late = Report(grant, template == "custom" ? visit.Outcome : "PASS");
                        // A worker disappears just before, at or after the server is replaced.
                        var before = random.Next(3);
                        trace.Add($"restart({before})");
                        if (before == 0) clock.Advance(LeaseDuration);
                        await server.DisposeAsync();
                        if (before == 1) clock.Advance(LeaseDuration);
                        server = await Start();
                        await UntilAsync(sample, id, j => j.Owner != null && server.Server.Queue.Snapshot().QueuedSteps.Count == 1);
                        if (before == 2)
                        {
                            Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "pulse", Grant(grant))).Status);
                            clock.Advance(LeaseDuration);
                        }
                        grant = await ReplaceExpiredGrant(server, grant);
                    }
                    if (visit.Step == "review") CheckReviewBundle(grant);
                    if (late != null)
                        Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(server, "report", late)).Status);
                    if (random.Next(2) == 0)
                        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "pulse", Grant(grant))).Status);
                    var report = Report(grant, visit.Outcome);
                    Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", report)).Status);
                    receipts.Add(report);
                    await Replay(server, receipts[random.Next(receipts.Count)]);
                }
                var finished = await UntilAsync(sample, id, j => j.Ended != null && j.Owner == null);
                Assert.Equal(template == "custom" ? "done" : "merged", finished.Stage);
                Assert.Equal(visits.Select(v => (v.Board, v.Step, v.Outcome)),
                    finished.Events.Where(e => e.Outcome != null).Select(e => (e.Workspace!, e.StepId!, e.Outcome!)));
                Assert.Null(finished.Assignment);
                Assert.Equal(receipts.Sum(r => r.Results!.Count), finished.Steps.Count);
                Assert.Equal(finished.Steps.Count * 0.125m, finished.Steps.Sum(r => r.CostUsd));
                Assert.Equal(finished.Steps.Count, finished.Steps.Select(s => s.AttemptId).Distinct().Count());
                await Replay(server, receipts[^1]);
                Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(server, "report", late!)).Status);
                Assert.Equal(JsonSerializer.Serialize(finished, BoardJson.Options),
                    JsonSerializer.Serialize(sample.Card(id), BoardJson.Options));
                Assert.Empty(server.Server.Queue.Snapshot().QueuedSteps);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"KUGG_RESILIENCE_SEED={seed} {template}: {string.Join(" -> ", trace)}", ex);
            }
            finally { await server.DisposeAsync(); }
        }
    }

    private static void CheckReviewBundle(StepAssignment grant)
    {
        const string skill = "review/test-mindset";
        var packaged = KuggSkills.FilesFor(skill);
        foreach (var name in new[] { "SKILL.md", "GUIDE.md" })
        {
            var path = $"{skill}/{name}";
            var expected = Assert.Single(packaged, f => f.RelativePath == path);
            var file = Assert.Single(grant.Files, f => f.Root == RunnerFile.Version && f.Path == "skills/" + path);
            Assert.Equal(expected.Content, Convert.FromBase64String(file.Content));
        }
    }

    private static async Task<StepAssignment> ReplaceExpiredGrant(McpDashboard server, StepAssignment grant)
    {
        var replacement = await RaceForExpiredLease(server);
        Assert.Equal((grant.Assignment, grant.Visit, grant.Attempt + 1, grant.Version),
            (replacement.Assignment, replacement.Visit, replacement.Attempt, replacement.Version));
        Assert.NotEqual(grant.LeaseId, replacement.LeaseId);
        Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(server, "pulse", Grant(grant))).Status);
        return replacement;
    }

    // The client lost the response. Only the exact delivery may be replayed.
    private static async Task Replay(McpDashboard server, RunnerCall report)
    {
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", report)).Status);
        var changed = report.Results!.ToArray();
        changed[0] = changed[0] with { Report = "later revision" };
        Assert.Equal(HttpStatusCode.Conflict, (await RunnerAsync(server, "report", report with { Results = changed })).Status);
    }

    private static RunnerCall Grant(StepAssignment grant) => new(Assignment: grant.Assignment, LeaseId: grant.LeaseId);

    private static RunnerCall Report(StepAssignment grant, string outcome)
    {
        var results = grant.Members.Select(member => new MemberResult(member,
            grant.Step switch
            {
                "review" when grant.Members.Count() > 1 && member != "test" => "PASS",
                "review-systems" when member != "testing" => "PASS",
                _ => outcome
            }, $"Observation on visit {grant.Visit}")).ToArray();
        var state = grant.State!;
        foreach (var result in results)
            state.Steps.Add(new StepRun { Step = result.Member, AttemptId = Guid.NewGuid(), CostUsd = 0.125m,
                Status = StepStatus.Done, Outcome = result.Outcome });
        return Grant(grant) with { Results = results, State = state };
    }

    private static readonly RunnerCall Worker = new(Clis: ["claude"], Owners: ["Test"], ProtocolVersion: RunnerLimits.ProtocolVersion, WaitSeconds: 10);

    private static async Task<StepAssignment> Take(McpDashboard server)
    {
        var response = await RunnerAsync(server, "take", Worker);
        Assert.True(response.Status == HttpStatusCode.OK, $"Take returned {response.Status}: {response.Text}");
        return response.Body.Deserialize<StepAssignment>(BoardJson.Options)!;
    }

    private static async Task<StepAssignment> RaceForExpiredLease(McpDashboard server)
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 3)
            .Select(_ => RunnerAsync(server, "take", Worker with { WaitSeconds = 0 })));
        Assert.Equal(2, results.Count(r => r.Status == HttpStatusCode.NoContent));
        return Assert.Single(results, r => r.Status == HttpStatusCode.OK).Body.Deserialize<StepAssignment>(BoardJson.Options)!;
    }
}

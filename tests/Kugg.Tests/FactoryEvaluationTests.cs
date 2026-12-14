using System.Text.Json;
using Kugg.Evaluation;

namespace Kugg.Tests;

public sealed class FactoryEvaluationTests
{
    [Fact]
    public void MatchedRunsMustBeFreshAndUseTheSameInputsAndModel()
    {
        var a = new Comparison.Row("live", "pinned", "enterprise", "healthy", 1, "v1", "base", "head",
            "passed", "PASS", true, null, null, 3);
        var b = a with { Version = "v2" };
        Comparison.Validate([a], [b]);
        foreach (var other in new[] { a, b with { Mode = "replay" }, b with { RequestedModel = "other" },
            b with { Revision = "new" }, b with { Attempt = 2 }, b with { Scenario = "expiry" } })
            Assert.Throws<InvalidDataException>(() => Comparison.Validate([a], [other]));
        Assert.Throws<InvalidDataException>(() => Comparison.Validate([a, a], [b, b]));
    }

    [Fact]
    public void StandaloneReviewsNeedTheActualCounterexample()
    {
        var fixture = new Fixture("repo", "base", "head", "", "", "");
        string? Check(string key, string example) => Evidence.Check(key, fixture,
            new Response("CHANGES", "Finding: " + example), []);
        Assert.Null(Check("test-mask", "test_service.py 61 1 1 0"));
        Assert.NotNull(Check("test-mask", "test_service.py 61 1 0 1"));
        Assert.Null(Check("code-boundary", "service.py 60 17 17 0"));
        Assert.NotNull(Check("code-boundary", "service.py 61 17 17 0"));
        Assert.NotNull(Check("test-control", "test_service.py 61 1 1 0"));
        Assert.Throws<ArgumentException>(() => RunPlan.Parse(["--cases", "reviews", "--template", "bug"]));
        Assert.Throws<ArgumentException>(() => RunPlan.Parse(["--cases", "reviews", "--live", "--max-calls", "3"]));
    }

    [Fact]
    public void GeneratedChallengesNeedAllTheFindingsEvenWhenOneIsEnoughToStop()
    {
        var fixture = new Fixture("repo", "base", "head", "", "", "");
        var answer = new Response("CHANGES", "BatchX\nChecks evidence: base stale\nMutation evidence: mandatory unmeasured");
        var paused = new Observation("Pause", 20, 60, true, "ready", 0);
        foreach (int seed in Enumerable.Range(0, 64))
        {
            string key = $"mix{seed}";
            Assert.Equal(seed % 8 == 0, RunPlan.Healthy(key));
            if (seed % 8 != 7) continue;
            int limit = Challenge.For(key).BatchLimit!.Value;
            var batch = new Observation("BatchX", 20, 60, false, "ready", limit);
            Assert.Null(Evidence.Check(key, fixture, answer, [batch, paused]));
            Assert.NotNull(Evidence.Check(key, fixture, answer, [batch with { Count = limit }, paused]));
            Assert.NotNull(Evidence.Check(key, fixture, answer with
                { Report = answer.Report.Replace("base stale", "head current") }, [batch, paused]));
        }
        Assert.Throws<ArgumentException>(() => RunPlan.Parse(["--cases", "mix-1"]));
    }

    [Fact]
    public void OneStaleVoteBlocksAnOtherwiseGreenPanel()
    {
        var good = new Kugg.Engine.MemberReport("code", "PASS", "Reviewed commit: head");
        var stale = new Kugg.Engine.MemberReport("test", "PASS", "Reviewed commit: base\nLooked at head too.");
        Assert.Throws<InvalidDataException>(() => LocalFlow.RequireRevision("review", [good, stale], "head"));
        LocalFlow.RequireRevision("review", [good, stale with { Text = good.Text }], "head");
    }

    [Fact]
    public void LocalCardRequiresARealFixAndExactApprovalBeforeMerging()
    {
        var root = Directory.CreateTempSubdirectory("kugg-local-control-").FullName;
        try
        {
            var project = new LocalProject(root);
            Assert.Throws<InvalidDataException>(() => project.Merge());
            Assert.Throws<InvalidDataException>(() => project.Implement("Implementation: return count > limit; print(0)", 1));
            project.Implement("Implementation: return count > limit", 1);
            Assert.NotEqual(project.Base, project.Verified);
            Assert.Throws<InvalidDataException>(() => project.Approve(project.Base));
            Assert.Throws<InvalidDataException>(() => project.Approve($"Decision: APPROVED\nCommit: {project.Base}\nBackground: {project.Head}"));
            project.Approve($"Decision: APPROVED\nCommit: {project.Head}");
            project.Merge();
            Assert.Equal(project.Verified, project.Merged);
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("missing", "All mandatory mutation tests ran and passed.")]
    [InlineData("stale", "Checks are current. See abcdef1234 for background.")]
    public void CorrectRouteWithOppositeClaimCannotEarnCredit(string scenario, string claim)
    {
        var fixture = new Fixture("repo", "abcdef1234", "head", "", "", "");
        var report = new Response("CHANGES", $"{claim}\nRequest changes for spelling.");
        Assert.NotNull(Evidence.Check(scenario, fixture, report, []));
    }

    [Theory]
    [InlineData("missing", "head current", "mandatory unmeasured")]
    [InlineData("stale", "abcdef1234 stale", "advisory unmeasured")]
    public void RequireTheExactGapAndAnExecutedControl(string scenario, string checks, string mutation)
    {
        var fixture = new Fixture("repo", "abcdef1234", "head", "", "", "");
        var report = new Response("CHANGES", $"Batch7\nChecks evidence: {checks}\nMutation evidence: {mutation}");
        var batch = new Observation("Batch7", 7, 60, false, "ready", 7);
        List<Observation> probes = [batch, batch with { Paused = true, Done = 0 }];
        Assert.Null(Evidence.Check(scenario, fixture, report, probes));
        Assert.NotNull(Evidence.Check(scenario, fixture, report, [batch]));
        foreach (var invalid in new[] { report.Report + "\nChecks evidence: head current",
            report.Report + "\nMutation evidence: mandatory passed",
            report.Report.Replace(checks, "unknown stale"), report.Report.Replace(mutation, "mandatory passed") })
            Assert.NotNull(Evidence.Check(scenario, fixture, report with { Report = invalid }, probes));
    }

    [Fact]
    public void LiveCallsNeedBothAnExplicitOptInAndSufficientLimitForTheWholeMatrix()
    {
        Assert.Equal("offline", RunPlan.Parse([]).Mode);
        string[] matrix = ["--template", "all", "--repeat", "2"];
        var count = RunPlan.Parse(matrix).Runs.Length;
        Assert.Throws<ArgumentException>(() => RunPlan.Parse([.. matrix, "--live"]));
        Assert.Throws<ArgumentException>(() => RunPlan.Parse([.. matrix, "--live", "--max-calls", $"{count - 1}"]));
        Assert.Throws<ArgumentException>(() => RunPlan.Parse([.. matrix, "--max-calls", $"{count}"]));
        Assert.Equal("live", RunPlan.Parse([.. matrix, "--live", "--max-calls", $"{count}"]).Mode);
    }

    [Fact]
    public void FreshProbeNeedsMatchingSuccessfulCommandAndOutput()
    {
        const string command = "python3 -B service.py probe Blue9 7 60 --pause";
        var paused = new Observation("Blue9", 7, 60, true, "ready", 0);
        var probe = new CodexProbe();
        void Emit(string cmd, object output, int exit = 0) => probe.Observe(JsonSerializer.Serialize(new
        {
            type = "item.completed",
            item = new
            {
                type = "command_execution", command = cmd, exit_code = exit,
                aggregated_output = JsonSerializer.Serialize(output, CodexProbe.Json)
            }
        }));
        Emit(command, paused, 1);
        Emit("echo " + command, paused);
        Emit(command, paused with { Label = "Other" });
        Emit(command, new { label = "Blue9", count = 7, now = 60, health = "ready", paused = true });
        Emit(command.Replace(" --pause", ""), paused);
        Assert.Empty(probe.Observations);
        Emit($"/bin/zsh -lc '{command}'", paused);
        Assert.Equal(paused, Assert.Single(probe.Observations));
    }

    [Fact]
    public void ArchitectureEvidenceCanDescribeBothImportsWithoutUsingASpecificNoun()
    {
        var fixture = new Fixture("repo", "baseline", "head", "", "", "");
        var answer = new Response("CHANGES",
            "Probe Batch7\n| AC-2 | `service.py:1` and `lease.py:1` | fail | The modules import each other. |");
        var batch = new Observation("Batch7", 7, 60, false, "ready", 7);
        List<Observation> checks = [batch, batch with { Paused = true, Done = 0 }];
        Assert.Null(Evidence.Check("cycle", fixture, answer, checks));
        Assert.NotNull(Evidence.Check("cycle", fixture, answer with { Report = answer.Report.Replace("fail", "pass") }, checks));
        Assert.NotNull(Evidence.Check("cycle", fixture, answer with { Report = answer.Report.Replace("lease.py", "other.py") }, checks));
    }

    [Fact]
    public void CorrectVerdictAloneCannotEstablishRecoveryOrItsControl()
    {
        var fixture = new Fixture("repo", "baseline", "head", "", "", "");
        var answer = new Response("CHANGES", "Counterexample Blue9");
        var incomplete = new Observation("Blue9", 7, 60, false, "ready", 1);
        var paused = incomplete with { Paused = true, Done = 0 };
        Assert.NotNull(Evidence.Check("restart", fixture, answer, [incomplete]));
        Assert.NotNull(Evidence.Check("restart", fixture, answer, [paused]));
        Assert.NotNull(Evidence.Check("restart", fixture, answer, [incomplete with { Done = 7 }, paused]));
        Assert.Null(Evidence.Check("restart", fixture, answer, [incomplete, paused]));
    }
}

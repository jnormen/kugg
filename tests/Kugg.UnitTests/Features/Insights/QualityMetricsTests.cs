using System.Text.Json;
using Kugg.Dashboard.Features.Insights;
using Kugg.Dashboard.Features.Jobs;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;

namespace Kugg.UnitTests.Features.Insights;

public sealed class QualityMetricsTests
{
    private static Card NewJob() => new()
    {
        Id = "001", Title = "Translate", Branch = "", Base = "", Stage = "translate",
        Workflow = new() { Workspace = "library", VisitLimit = 100 }, QualityEvents = []
    };

    [Fact]
    public void FollowUpNeedsOneDeliveredRevisionAndACompleteObservationWindow()
    {
        var job = NewJob();
        var end = DateTimeOffset.UnixEpoch;
        var sha = new string('a', 40);
        job.Ended = end;
        Assert.Null(DeliveryEvidence.For(job, []));
        job.MergeCommit = sha;
        var delivery = Assert.IsType<DeliveryEvidence>(DeliveryEvidence.For(job, []));
        var clean = new FollowUp("clean", "Reviewed the issue log", null, null);
        Assert.False(clean.Valid(end, end.AddDays(13)));
        Assert.True(clean.Valid(end, end.AddDays(14)));
        var miss = new FollowUp("regression", "Issue 45", "Retry at expiry", end.AddDays(1));
        Assert.False(miss.Valid(end, end));
        Assert.True(miss.Valid(end, end.AddDays(15)));
        Assert.False((miss with { Occurred = end.AddDays(15) }).Valid(end, end.AddDays(16)));
        Assert.False((miss with { Control = " " }).Valid(end, end.AddDays(2)));
        job.PullRequest = new(7, "https://example.test/team/service/pull/7", sha, "merged", new string('b', 40));
        Assert.Null(DeliveryEvidence.For(job, []));
        job.MergeCommit = null;
        job.PullRequest = null;
        var receipt = JsonSerializer.Serialize(new { merged = sha, url = "https://github.com/team/service/pull/7" });
        Assert.Equal(delivery.Commit, DeliveryEvidence.FromAction(receipt)?.Commit);
        Assert.Null(DeliveryEvidence.FromAction("not a receipt"));
        var proof = $"Merge commit: {sha}\nMilestone: pr.merged https://example.test/team/service/pull/7 ?";
        Assert.Equal(sha, DeliveryEvidence.FromReport(proof)?.Commit);
        Assert.Null(DeliveryEvidence.FromReport($"Merge commit: {sha}"));
        Assert.Null(DeliveryEvidence.FromReport(proof + $"\nMerge commit: {new string('b', 40)}"));
    }

    private static StepRun Run(int visit, string member, decimal? cost, int start, int end) => new()
    {
        Step = member, WorkspaceRun = new(visit, "translate", "Translate", null, false, "library"),
        Started = DateTimeOffset.UnixEpoch.AddSeconds(start), Ended = DateTimeOffset.UnixEpoch.AddSeconds(end),
        CostUsd = cost, Status = StepStatus.Done, AttemptId = Guid.NewGuid()
    };

    [Fact]
    public void OnePanelDecisionSurvivesRecoveryAndLogRotationWithoutDependingOnRouteNames()
    {
        var job = NewJob();
        var step = new StepDefinition
        {
            Id = "translate", Name = "Translate and proofread", Routes =
            [
                new() { Outcome = "PASS", To = "translate", Measurement = new() { Result = "failed", Rework = true } },
                new() { Outcome = "CHANGES", To = "done", Measurement = new() { Result = "passed", Delivery = "delivered" } }
            ]
        };
        var board = new BoardDefinition
        {
            Folder = "sample", ReadSource = _ => "",
            Board = new("library", "Library", step.Id, [], 100, null), Steps = new() { [step.Id] = step }
        };
        var scope = new RouteScope(board, "library", new HashSet<string>());
        var decision = Workflow.Decide(step, [new("red", "PASS", "Missed"), new("blue", "PASS", "Also missed")]);
        job.Steps.AddRange([Run(1, "red", 1, 0, 5), Run(1, "blue", 1, 0, 5)]);
        Workflow.FollowRoute(job, scope, step, decision);
        Assert.True(QualityMetrics.Measure(job).Unresolved);
        for (var i = 0; i < 250; i++) job.Log("Progress");
        job = JsonSerializer.Deserialize<Card>(JsonSerializer.Serialize(job, BoardJson.Options), BoardJson.Options)!;
        job.Steps.AddRange([Run(2, "red", 2, 5, 15), Run(2, "blue", 3, 10, 20)]);
        Workflow.FollowRoute(job, scope, step, new("CHANGES", "Ready"));
        var result = QualityMetrics.Measure(job);
        Assert.Equal(1, result.Failed);
        Assert.Equal(1, result.Passed);
        Assert.Equal(1, result.Changes);
        Assert.False(result.FirstPass);
        Assert.True(result.Delivered);
        Assert.True(result.VerifiedDelivery);
        Assert.Null(result.ReworkTokens);
        foreach (var run in job.Steps)
        {
            run.TokensReported = true;
            run.InputTokens = 10;
            run.OutputTokens = 5;
            run.ThinkingTokens = 3;
            run.CacheReadTokens = 30;
            run.CacheWriteTokens = 5;
        }
        var measured = QualityMetrics.Measure(job);
        Assert.Equal(100, measured.ReworkTokens);
        Assert.Equal(200, measured.TotalTokens);
        Assert.Equal(5m, result.ReworkUsd);
        Assert.Equal(7m, result.TotalUsd);
        Assert.Equal(15_000, result.ReworkMs);
        Assert.Equal(0, result.Retries);
        Assert.Equal(1, InsightsTools.Learning(job, job.Updated).ChangeRequests);
    }

    [Fact]
    public void NestedCorrectionsIncludeVerificationOnceAndRespectBoardIdentityAndUnknownCosts()
    {
        var job = NewJob();
        job.QualityEvents =
        [
            new(1, "library", "read", "decision", Result: "failed", Rework: true),
            new(2, "foreign", "read", "decision", Result: "passed"),
            new(3, "foreign", "proof", "decision", Result: "failed", Rework: true),
            new(4, "foreign", "proof", "decision", Result: "passed"),
            new(5, "library", "read", "decision", Result: "passed"),
            new(6, "library", "ship", "decision", Result: "neutral")
        ];
        job.Steps = [.. Enumerable.Range(1, 6).Select(i => Run(i, "helper", 1, i, i+1))];
        job.Steps.Add(Run(4, "helper", null, 4, 5));
        job.Steps.Last().Status = StepStatus.Error;
        var result = QualityMetrics.Measure(job);
        Assert.Equal(2, result.Failed);
        Assert.Equal(1, result.TechnicalFailures);
        Assert.Equal(1, result.Retries);
        Assert.Equal([2,3,4,5], result.ReworkVisits);
        Assert.Null(result.ReworkUsd);
        Assert.Null(result.TotalUsd);
        job.Steps.Last().Credits = 50;
        Assert.Equal(4.5m, QualityMetrics.Measure(job).ReworkUsd);
    }

    [Fact]
    public void NeutralDeliveryNeedsACheckAndMustStillMatchTheFinalVisit()
    {
        var job = NewJob();
        job.Ended = DateTimeOffset.UnixEpoch;
        job.Workflow!.Visit = 3;
        job.QualityEvents = [new(2, "library", "publish", "decision", Result: "neutral",
            Delivery: "delivered", Destination: job.Stage)];
        var unverified = QualityMetrics.Measure(job);
        Assert.True(unverified.Delivered);
        Assert.Null(unverified.VerifiedDelivery);
        Assert.Null(unverified.FirstPass);

        job.QualityEvents.Insert(0, new(1, "library", "proof", "decision", Result: "passed"));
        Assert.True(QualityMetrics.Measure(job).VerifiedDelivery);
        job.Workflow.Visit++;
        Assert.Null(QualityMetrics.Measure(job).Delivered);
        Assert.Null(QualityMetrics.Measure(job).VerifiedDelivery);
    }

    [Fact]
    public void PausesAreNotFailuresAndSkippedChecksDoNotProveAPass()
    {
        var job = NewJob();
        var step = new StepDefinition { Id = "translate", Name = "Any", Disabled = true, Routes =
            [new() { Outcome = "completed", To = "done", Measurement = new() { Result = "failed", Rework = true } }] };
        var board = new BoardDefinition { Folder = "sample", ReadSource = _ => "",
            Board = new("library", "Library", "translate", [], 100, null), Steps = new() { [step.Id] = step } };
        Workflow.Pause(job, new(step.Id, step.Id, null, "More details?"), "clarification");
        Workflow.SkipDisabled(job, new(board, "library", new HashSet<string>()), step);
        var q = QualityMetrics.Measure(job);
        Assert.Equal(1, q.Questions);
        Assert.Equal(0, q.Failed);
        Assert.Equal(0, q.Changes);
        Assert.Null(q.FirstPass);
        Assert.Null(q.ReworkUsd);
        job.QualityEvents!.Add(new(3, "library", "anything", "decision", "FAIL"));
        Assert.Equal(1, QualityMetrics.Measure(job).Unknown);
        job.QualityEvents = null;
        Assert.Null(QualityMetrics.Measure(job).Questions);
        Assert.Null(QualityMetrics.Measure(job).Changes);
    }
}

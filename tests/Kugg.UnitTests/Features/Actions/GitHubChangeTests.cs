using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Actions;
using Kugg.Features.Boards.Definitions;
using Kugg.Infrastructure.Processes;
using Xunit;

namespace Kugg.UnitTests.Features.Actions;

public sealed class GitHubChangeTests
{
    private static readonly string Head = new('a', 40);
    private static readonly string Target = new('b', 40);
    private static readonly GitHubChange.Source Source = new("github.com/acme/demo", "workspace/lab/job", "main", Head, Target);
    private static string Response(string? head = null, string? target = null, string status = "open", string repo = "acme/demo") =>
        JsonSerializer.Serialize(new
        {
            number = 4, html_url = "https://github.com/acme/demo/pull/4", state = status,
            head = new { @ref = Source.Branch, sha = head ?? Head, repo = new { full_name = repo } },
            @base = new { @ref = "main", sha = target ?? Target, repo = new { full_name = "acme/demo" } }
        });

    [Fact]
    public void RequiredEvidenceRejectsMissingDuplicateOrStaleCriteria()
    {
        var report = $"## Review evidence {Head}\n| AC-1 | pass | observed |\n| AC-2 | pass | checked |";
        bool Valid(string text) => GitHubChange.Proves(text, "Review", Head, ["AC-1", "AC-2"]);
        Assert.True(Valid(report));
        Assert.False(Valid(report.Replace(Head, Target)));
        Assert.False(Valid(report.Replace("AC-2", "AC-3")));
        Assert.False(Valid(report.Replace("checked", " ")));
        Assert.False(Valid(report + "\n| AC-2 | fail | conflict |"));
        Assert.False(Valid(report.Replace("pass", "fail")));
        Assert.False(Valid(report + "\n" + report.Replace("pass", "fail")));
        Assert.False(Valid(report.Replace("checked", " || ")));
    }

    [Fact]
    public async Task OnlyAttributeNewFailuresWithAPassingBaselineFromTheSameProvider()
    {
        var api = (string path) => Task.FromResult(path.Contains("/protection/")
            ? """{"checks":[{"context":"build","app_id":7}]}"""
            : path.Contains("/check-runs")
                ? JsonSerializer.Serialize(new { total_count = 1, check_runs = new[] {
                    new { head_sha = Target, app = new { id = 7 }, name = "build", status = "completed", conclusion = "success" }
                }})
                : JsonSerializer.Serialize(new { sha = Target, total_count = 0, statuses = Array.Empty<string>() }));
        var failed = new GitHubChecks.Evidence(Head, "FAILED", [new("build", 7, "failure")]);
        var prior = await GitHubChecks.ObserveAsync("acme/demo", "main", Target, api, TestContext.Current.CancellationToken);
        Assert.Contains("new failure", GitHubChecks.Compare(failed, prior));
        Assert.Contains("unknown", GitHubChecks.Compare(
            failed with { Checks = [new("build", null, "failure")] }, prior with { Checks = [new("build", null, "success")] }));
        Assert.Contains("already failing", GitHubChecks.Compare(failed, failed with { Revision = Target }));
        Assert.Contains("unknown", GitHubChecks.Compare(failed, prior with { Checks = [new("build", 9, "success")] }));
        Assert.Equal("UNKNOWN", (await GitHubChecks.ObserveAsync("acme/demo", "main", Head, api, TestContext.Current.CancellationToken)).Outcome);
    }

    [Fact]
    public async Task RequiredChecksNeverCreditMissingTruncatedOrForeignResults()
    {
        var profile = JsonElement.Parse("""{"contexts":["build"],"checks":[{"context":"build","app_id":7}]}""");
        async Task<string> Verdict(int provider, string status, int count = 1, string conclusion = "success")
        {
            var result = await GitHubChecks.ReadAsync("acme/demo", Head, profile, path =>
                Task.FromResult(path.Contains("/check-runs")
                    ? JsonSerializer.Serialize(new { total_count = count, check_runs = new[] {
                        new { head_sha = Head, app = new { id = provider }, name = "build", status, conclusion }
                    }})
                    : JsonSerializer.Serialize(new { sha = Head, total_count = 0, statuses = Array.Empty<string>() })));
            return result.Outcome;
        }
        Assert.Equal("PASSED", await Verdict(7, "completed"));
        Assert.Equal("FAILED", await Verdict(7, "completed", conclusion: "failure"));
        foreach (var technical in new[] { "timed_out", "cancelled", "action_required", "error" })
            Assert.Equal("UNKNOWN", await Verdict(7, "completed", conclusion: technical));
        Assert.Equal("UNKNOWN", await Verdict(7, "completed", 2));
        Assert.Equal("UNKNOWN", await Verdict(5, "completed"));
        Assert.Equal("PENDING", await Verdict(7, "in_progress"));
        Assert.Equal("UNKNOWN", await Verdict(7, "unrecognized"));
        var duplicate = await GitHubChecks.ReadAsync("acme/demo", Head, profile, path =>
        {
            var entry = new { head_sha = Head, app = new { id = 7 }, name = "build", status = "completed", conclusion = "success" };
            return Task.FromResult(path.Contains("/check-runs")
                ? JsonSerializer.Serialize(new { total_count = 2, check_runs = new[] { entry, entry } })
                : JsonSerializer.Serialize(new { sha = Head, total_count = 0, statuses = Array.Empty<string>() }));
        });
        Assert.Equal("UNKNOWN", duplicate.Outcome);
    }

    [Fact]
    public async Task MergeRequiresCurrentReviewAndReconcilesALostReply()
    {
        var opened = await GitHubChange.ReconcileAsync(Source, _ => Task.FromResult($"[{Response()}]"), () => Task.CompletedTask);
        var decision = $"Approved: {Head} {Target}";
        var merged = new string('c', 40);
        var state = "clean";
        var writes = 0;
        var leases = 0;
        var target = Target;
        var strict = false;
        var ci = "failure";
        var parent = Target;
        Task<string> Api(string args)
        {
            if (args.Contains("PUT"))
            {
                Assert.Contains("pulls/4/merge", args);
                Assert.Contains($"sha={Head}", args);
                writes++;
                throw new IOException("lost reply");
            }
            if (args.Contains("/protection/")) return Task.FromResult(JsonSerializer.Serialize(new { strict, checks = new[] { new { context = "build", app_id = 7 } } }));
            if (args.Contains("/check-runs"))
                return Task.FromResult(JsonSerializer.Serialize(new { total_count = 1, check_runs = new[] {
                    new { head_sha = Head, app = new { id = 7 }, name = "build", status = "completed", conclusion = ci }
                }}));
            if (args.Contains("/status?")) return Task.FromResult(JsonSerializer.Serialize(new { sha = Head, total_count = 0, statuses = Array.Empty<string>() }));
            if (args.Contains("/commits/"))
                return Task.FromResult(JsonSerializer.Serialize(new { sha = merged, parents = new[] { new { sha = parent }, new { sha = Head } } }));
            var pr = Response(target: target, status: writes > 0 ? "closed" : "open");
            return Task.FromResult(pr[..^1] + ",\"merged\":" + (writes > 0 ? "true" : "false") +
                $",\"merge_commit_sha\":\"{merged}\",\"draft\":false,\"mergeable\":true,\"mergeable_state\":\"{state}\"}}");
        }
        Task Merge(string proof, string? checkout = null) => GitHubChange.MergeAsync(Source with { Target = checkout ?? Target }, opened, proof, Api, () => { leases++; return Task.CompletedTask; });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Merge("PASS"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Merge($"Approved: {Target} {Head}"));
        target = Head;
        Assert.Contains("target revision", (await Assert.ThrowsAsync<InvalidOperationException>(() => Merge(decision))).Message);
        target = Target;
        state = "blocked";
        Assert.Contains("mergeable_state=blocked", (await Assert.ThrowsAsync<InvalidOperationException>(() => Merge(decision))).Message);
        state = "clean";
        await Assert.ThrowsAsync<InvalidOperationException>(() => Merge(decision));
        strict = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Merge(decision));
        ci = "success";
        await Assert.ThrowsAsync<InvalidOperationException>(() => Merge(decision, Head));
        Assert.Equal(0, leases);
        Assert.Equal(0, writes);
        await Assert.ThrowsAsync<IOException>(() => Merge(decision));
        parent = Head;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Merge(decision, merged));
        parent = Target;
        await Merge(decision, merged);
        Assert.Equal(1, writes);
        Assert.Equal(1, leases);
    }

    [Fact]
    public async Task ACallThatTakesTooLongIsAFailureAndNotAStop()
    {
        // Arrange: gh never answers.
        using var owner = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        async Task<ProcessResult> Silent(string args, CancellationToken stop)
        {
            await Task.Delay(Timeout.Infinite, stop);
            return new(0, "", "");
        }
        var sut = GitHubChange.Client(Silent, TimeSpan.FromMilliseconds(20), owner.Token);
        var patient = GitHubChange.Client(Silent, TimeSpan.FromMinutes(5), owner.Token);

        // Act
        var late = await Record.ExceptionAsync(() => sut("repos/acme/demo/pulls/4"));
        var stopped = patient("repos/acme/demo/pulls/4");
        await owner.CancelAsync();

        // Assert
        Assert.IsType<IOException>(late);
        Assert.Contains("GitHub did not answer", late.Message);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopped);
    }

    [Fact]
    public async Task AMergeWithoutAReplySaysThatItMayHaveGoneThrough()
    {
        // Arrange
        var receipt = await GitHubChange.ReconcileAsync(Source, _ => Task.FromResult($"[{Response()}]"), () => Task.CompletedTask);
        Task<string> Api(string args) => args.Contains("PUT") ? throw new IOException("no answer") : Task.FromResult(Ready(args));

        // Act
        var sut = await Assert.ThrowsAsync<IOException>(() =>
            GitHubChange.MergeAsync(Source, receipt, $"Approved: {Head} {Target}", Api, () => Task.CompletedTask));

        // Assert
        Assert.Contains("https://github.com/acme/demo/pull/4 may be merged", sut.Message);
        Assert.Contains("Resume", sut.Message);
        Assert.Equal("no answer", sut.InnerException?.Message);
    }

    // The answers for a pull request that is ready to merge.
    private static string Ready(string args, string? target = null, string state = "clean", string status = "open") =>
        args.Contains("/protection/") ? JsonSerializer.Serialize(new { strict = true, contexts = new[] { "build" } })
        : args.Contains("/check-runs") ? JsonSerializer.Serialize(new { total_count = 0, check_runs = Array.Empty<string>() })
        : args.Contains("/status?") ? JsonSerializer.Serialize(new { sha = Head, total_count = 1, statuses = new[] { new { context = "build", state = "success" } } })
        : Response(target: target, status: status)[..^1] + $",\"merged\":false,\"merge_commit_sha\":null,\"draft\":false,\"mergeable\":{(state == "dirty" ? "false" : "true")},\"mergeable_state\":\"{state}\"}}";

    private static StepDefinition Merge(params string[] outcomes) =>
        new() { Id = "deliver", Name = "Deliver", Routes = [.. outcomes.Select(o => new RouteDefinition { Outcome = o, To = "done" })] };

    [Theory]
    [InlineData("moved", "clean")]
    [InlineData("same", "behind")]
    [InlineData("same", "dirty")]
    public async Task ATargetThatMovedIsAnOutcomeOnlyWhereTheBoardRoutesIt(string target, string state)
    {
        // Arrange
        var now = target == "moved" ? new string('d', 40) : Target;
        var receipt = await GitHubChange.ReconcileAsync(Source, _ => Task.FromResult($"[{Response()}]"), () => Task.CompletedTask);
        var writes = 0;
        Task<string> Api(string args)
        {
            if (args.Contains("PUT")) writes++;
            return Task.FromResult(Ready(args, now, state));
        }
        Task<string> MergeAsync() => GitHubChange.MergeAsync(Source with { Target = now }, receipt, $"Approved: {Head} {Target}", Api, () => Task.CompletedTask);

        // Act
        var sut = await GitHubChange.OutcomeAsync(Merge("completed", "STALE"), MergeAsync);
        var plain = await Record.ExceptionAsync(() => GitHubChange.OutcomeAsync(Merge("completed"), MergeAsync));

        // Assert
        Assert.Equal("STALE", sut.Outcome);
        var report = JsonElement.Parse(sut.Text);
        Assert.Equal((Head, Target, now), (report.GetProperty("Head").GetString(), report.GetProperty("approved").GetString(), report.GetProperty("current").GetString()));
        Assert.False(report.TryGetProperty("merged", out _));
        Assert.IsType<InvalidOperationException>(plain);
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData("blocked", "open")]
    [InlineData("unstable", "open")]
    [InlineData("unknown", "open")]
    [InlineData("behind", "closed")]
    public async Task OtherReasonsNotToMergeStillStopTheStep(string state, string status)
    {
        var receipt = await GitHubChange.ReconcileAsync(Source, _ => Task.FromResult($"[{Response()}]"), () => Task.CompletedTask);

        var sut = () => GitHubChange.OutcomeAsync(Merge("completed", "STALE"), () => GitHubChange.MergeAsync(Source, receipt,
            $"Approved: {Head} {Target}", args => Task.FromResult(Ready(args, state: state, status: status)), () => Task.CompletedTask));

        await Assert.ThrowsAsync<InvalidOperationException>(sut);
    }

    [Fact]
    public async Task Reconcile_AfterLostReplyReusesTheExactOpenChange()
    {
        var calls = new List<string>();
        var created = false;
        Task<string> Api(string args)
        {
            calls.Add(args);
            if (args.Contains("POST"))
            {
                created = true;
                throw new IOException("lost reply");
            }
            return Task.FromResult(created ? $"[{Response()}]" : "[]");
        }
        var leases = 0;
        Task Authorize() { leases++; return Task.CompletedTask; }
        await Assert.ThrowsAsync<IOException>(() => GitHubChange.ReconcileAsync(Source, Api, Authorize));
        var receipt = await GitHubChange.ReconcileAsync(Source, Api, Authorize);
        Assert.Equal(1, leases);
        Assert.Single(calls, c => c.Contains("POST"));
        Assert.All(calls, c => Assert.Contains("repos/acme/demo/pulls", c));
        Assert.Contains("state=all", calls[0]);
        Assert.Contains("head=acme:workspace/lab/job", calls[0]);
        Assert.Contains(Head, receipt);
        Assert.Contains(Target, receipt);
        Assert.Contains("https://github.com/acme/demo/pull/4", receipt);
        var input = JsonSerializer.Deserialize<JsonElement>(receipt);
        Assert.Equal("open", input.GetProperty("state").GetString());
        Assert.Equal("acme/demo", input.GetProperty("Repository").GetString()!.Split('/', 2)[1]);
        Assert.Equal(Source.Branch, input.GetProperty("Branch").GetString());
    }

    [Fact]
    public async Task Reconcile_RefusesStaleClosedAmbiguousOrForeignChangesAndLostLeases()
    {
        foreach (var existing in new[] { Response(head: Target), Response(target: Head), Response(status: "closed"),
                     Response(repo: "fork/demo"), Response() + "," + Response() })
            await Assert.ThrowsAsync<InvalidOperationException>(() => GitHubChange.ReconcileAsync(Source,
                _ => Task.FromResult($"[{existing}]"), () => throw new Exception("Unexpected write")));
        await Assert.ThrowsAsync<OperationCanceledException>(() => GitHubChange.ReconcileAsync(Source,
            args => { Assert.DoesNotContain("POST", args); return Task.FromResult("[]"); }, () => throw new OperationCanceledException()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => GitHubChange.ReconcileAsync(Source,
            args => Task.FromResult(args.Contains("POST") ? Response(head: Target) : "[]"), () => Task.CompletedTask));
    }
}

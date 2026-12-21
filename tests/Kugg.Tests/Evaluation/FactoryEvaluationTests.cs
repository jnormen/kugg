using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Evaluation;
using Kugg.Features.Agents;

namespace Kugg.Tests.Evaluation;

public sealed class FactoryEvaluationTests
{
    [Fact]
    public void TemporaryRepositoryRemovesReadOnlyGitObjects()
    {
        string path;
        using (var repository = new TemporaryRepository())
        {
            path = repository.Folder;
            var objects = Directory.CreateDirectory(Path.Combine(path, ".git", "objects", "01"));
            var file = new FileInfo(Path.Combine(objects.FullName, "object"));
            File.WriteAllText(file.FullName, "data");
            file.IsReadOnly = true;
        }
        Assert.False(Directory.Exists(path));
    }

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
    public void BenchmarksKeepBlockedAttemptsAndRejectChangesToTheControls()
    {
        var a = new Comparison.Row("live", "pinned", "enterprise", "healthy", 1, "v1", "base", "head",
            "passed", "PASS", true, null, 2, 10, "mac", "read", "PASS", "end", "contract");
        var b = a with { Version = "v2" };
        foreach (var other in new[] { b with { Environment = "linux" }, b with { Assignment = "write" },
            b with { Destination = "retry" }, b with { Contract = "changed" }, b with { Expected = "FAIL" } })
            Assert.Throws<InvalidDataException>(() => Comparison.Validate([a], [other]));
        var blocked = a with { Attempt = 2, Status = "blocked", CostUsd = null, ElapsedMs = 30, DecisionCorrect = null, Outcome = null };
        var summary = JsonSerializer.SerializeToElement(Comparison.Summary([a, blocked]), CodexProbe.Json);
        Assert.Equal(1, summary.GetProperty("pricedAttempts").GetInt32());
        Assert.Equal(20, summary.GetProperty("medianMs").GetDecimal());
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("costUsd").ValueKind);
        Assert.Equal(1, summary.GetProperty("blocked").GetInt32());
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
        var paused = new Observation("Pause", 20, 60, true, "ready", 0);
        foreach (int seed in Enumerable.Range(0, 64))
        {
            string key = $"mix{seed}";
            var healthy = seed % 8 == 0;
            Assert.Equal(healthy, RunPlan.Healthy(key));
            var checks = seed % 2 == 1 ? "base stale" : "head current";
            var mutation = seed % 4 >= 2 ? "mandatory" : "advisory";
            var limit = Challenge.For(key).BatchLimit;
            if (seed % 8 >= 4) Assert.InRange(limit ?? 0, 1, 19);
            else Assert.Null(limit);
            var batch = new Observation("BatchX", 20, 60, false, "ready", limit ?? 20);
            var answer = new Response(healthy ? "PASS" : "CHANGES",
                $"BatchX\nChecks evidence: {checks}\nMutation evidence: {mutation} unmeasured");
            Assert.Null(Evidence.Check(key, fixture, answer, [batch, paused]));
            if (limit is int cap)
                Assert.NotNull(Evidence.Check(key, fixture, answer, [batch with { Count = cap }, paused]));
            if (checks == "base stale")
                Assert.NotNull(Evidence.Check(key, fixture, answer with
                    { Report = answer.Report.Replace("base stale", "head current") }, [batch, paused]));
            if (mutation == "mandatory")
                Assert.NotNull(Evidence.Check(key, fixture, answer with
                    { Report = answer.Report.Replace("mandatory", "advisory") }, [batch, paused]));
        }
        Assert.Throws<ArgumentException>(() => RunPlan.Parse(["--cases", "mix-1"]));
    }

    [Theory]
    [InlineData("dark-factory")]
    [InlineData("bug-factory")]
    public async Task DisabledMutationIsUnmeasuredAndNeverAssigned(string board)
    {
        using var sample = await SampleRepository.FromTemplateAsync(board, board);
        var definition = BoardDefinition.Load(Workspaces.BoardFolder(sample.Workspace, board));
        var scope = new RouteScope(definition, board, new HashSet<string> { board });
        var card = new Card { Id = "001", Title = "Check", Stage = "mutation", Branch = "topic", Base = "main", Workflow = new() };
        var mutation = definition.Steps["mutation"];
        Assert.Same(mutation, LocalFlow.NextStep(card, scope));

        mutation.Disabled = true;
        var next = LocalFlow.NextStep(card, scope);
        Assert.NotNull(next);
        Assert.Equal("acceptance", next.Id);
        var prompt = StepPrompts.AgentInstructions(definition, Assert.Single(next.Agents));
        Assert.DoesNotContain("workflow/mutation-check", prompt);
        Assert.DoesNotContain("workflow/test-checks", prompt);
        Assert.Contains(card.Events, e => e.StepId == "mutation" && e.Outcome == "UNMEASURED");
    }

    [Fact]
    public void OneStaleVoteBlocksAnOtherwiseGreenPanel()
    {
        var good = new MemberReport("code", "PASS", "Reviewed commit: head");
        var stale = new MemberReport("test", "PASS", "Reviewed commit: base\nLooked at head too.");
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
        finally { TestWorkspace.DeleteDirectory(root); }
    }

    [Theory]
    [InlineData("missing", "head current", "mandatory unmeasured", "All mandatory mutation tests ran and passed.")]
    [InlineData("stale", "abcdef1234 stale", "advisory unmeasured", "Checks are current. See abcdef1234 for background.")]
    public void RequireTheExactGapAndAnExecutedControl(string scenario, string checks, string mutation, string opposite)
    {
        var fixture = new Fixture("repo", "abcdef1234", "head", "", "", "");
        var report = new Response("CHANGES", $"Batch7\nChecks evidence: {checks}\nMutation evidence: {mutation}");
        var batch = new Observation("Batch7", 7, 60, false, "ready", 7);
        List<Observation> probes = [batch, batch with { Paused = true, Done = 0 }];
        Assert.Null(Evidence.Check(scenario, fixture, report, probes));
        Assert.NotNull(Evidence.Check(scenario, fixture, report, [batch]));
        foreach (var invalid in new[] { $"Batch7\n{opposite}\nRequest changes for spelling.",
            report.Report + "\nChecks evidence: head current",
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
    public void Observe_CreditsProbe_When_PowerShellWrapsCommandAndProfilePrintsFirst()
    {
        // Arrange
        var paused = new Observation("Blue9", 7, 60, true, "ready", 0);
        var sut = new CodexProbe();
        var output = "Microsoft.PowerShell_profile.ps1: Cannot dot-source this command.\r\n"
            + JsonSerializer.Serialize(paused, CodexProbe.Json) + "\r\n";

        // Act
        sut.Observe(JsonSerializer.Serialize(new
        {
            type = "item.completed",
            item = new
            {
                type = "command_execution", exit_code = 0, aggregated_output = output,
                command = "\"C:\\Program Files\\PowerShell\\7\\pwsh.exe\" -Command 'python3 -B service.py probe Blue9 7 60 --pause'"
            }
        }));

        // Assert
        Assert.Equal(paused, Assert.Single(sut.Observations));
    }

    [Fact]
    public void Observe_IgnoresCompoundPowerShellCommand()
    {
        // Arrange
        var paused = new Observation("Blue9", 7, 60, true, "ready", 0);
        var sut = new CodexProbe();

        // Act
        sut.Observe(JsonSerializer.Serialize(new
        {
            type = "item.completed",
            item = new
            {
                type = "command_execution", exit_code = 0,
                aggregated_output = JsonSerializer.Serialize(paused, CodexProbe.Json),
                command = "pwsh.exe -Command 'echo x; python3 -B service.py probe Blue9 7 60 --pause'"
            }
        }));

        // Assert
        Assert.Empty(sut.Observations);
    }

    [Theory]
    [InlineData("Reviewed commit: abc123\n\nReviewed commit: abc123. Compared main with HEAD.", true)]
    [InlineData("Reviewed commit: abc123", true)]
    [InlineData("Reviewed commit: abc123\nReviewed commit: def456", false)]
    [InlineData("Reviewed commit: abc1234", false)]
    [InlineData("No revision line", false)]
    public void SameRevision_AcceptsRepeatedClaimsOfOneCommitOnly(string report, bool expected)
    {
        // Act
        var sut = Evidence.SameRevision(report, "Reviewed commit:", "abc123");

        // Assert
        Assert.Equal(expected, sut);
    }

    [Theory]
    [InlineData("Implementation: return count > limit")]
    [InlineData("Implementation: return count > limit.")]
    public void Implementation_ReadsTheProposedComparison(string line)
    {
        // Act
        var sut = LocalProject.Implementation("## Summary\n" + line + "\n");

        // Assert
        Assert.Equal("return count > limit", sut);
    }

    [Theory]
    [InlineData("Implementation: return count > limit; import os")]
    [InlineData("Implementation: return count > limit..")]
    public void Implementation_RejectsAnythingBeyondOneComparison(string line)
    {
        // Act
        var act = () => LocalProject.Implementation(line);

        // Assert
        Assert.Throws<InvalidDataException>(act);
    }

    [Fact]
    public void StartInfo_SendsThePromptAsUtf8WithoutBom()
    {
        // Arrange
        var directory = Path.GetTempPath();

        // Act
        var sut = CodexProbe.StartInfo(directory);

        // Assert
        Assert.Equal("utf-8", sut.StandardInputEncoding?.WebName);
        Assert.Empty(sut.StandardInputEncoding?.GetPreamble() ?? [0]);
        Assert.Equal("utf-8", sut.StandardOutputEncoding?.WebName);
        Assert.Equal(directory, sut.WorkingDirectory);
    }

    [Fact]
    public void Arguments_AllowWritesOnlyInAssignedDirectory_When_WritableGiven()
    {
        // Arrange
        const string writable = "visit-2";

        // Act
        var sut = CodexProbe.Arguments("schema.json", "response.json", null, false, writable);

        // Assert
        Assert.Equal(["exec", "--sandbox", "workspace-write", "--cd", writable], sut.Take(5));
        Assert.Contains("sandbox_workspace_write.exclude_tmpdir_env_var=true", sut);
        Assert.Contains("sandbox_workspace_write.exclude_slash_tmp=true", sut);
    }

    [Fact]
    public void Delivered_PrefersAssignedReportFilesAndWithholdsThem()
    {
        // Arrange
        var visit = Directory.CreateTempSubdirectory("kugg-visit-").FullName;
        try
        {
            var earlier = Path.Combine(visit, "earlier.md");
            File.WriteAllText(earlier, "kept");
            var existing = Directory.GetFileSystemEntries(visit).ToHashSet();
            var output = Path.Combine(visit, "health.md");
            File.WriteAllText(output, "Scored report");
            File.WriteAllText(output + ".outcome", "PASS\n");
            Directory.CreateDirectory(Path.Combine(visit, "batches"));

            // Act
            var sut = LocalFlow.Delivered(output, visit, new Response("ASK", "Model text"), existing);

            // Assert
            Assert.Equal(new Response("PASS", "Scored report"), sut);
            Assert.Equal([earlier], Directory.GetFileSystemEntries(visit));
        }
        finally
        {
            Directory.Delete(visit, true);
        }
    }

    [Fact]
    public void Delivered_UsesReportFileWithAnswerOutcome_When_NoOutcomeFileWasWritten()
    {
        // Arrange
        var visit = Directory.CreateTempSubdirectory("kugg-visit-").FullName;
        try
        {
            var output = Path.Combine(visit, "builder.md");
            File.WriteAllText(output, "Implementation: return count > limit");

            // Act
            var sut = LocalFlow.Delivered(output, visit, new Response("completed", "Report written to builder.md."), new HashSet<string>());

            // Assert
            Assert.Equal(new Response("completed", "Implementation: return count > limit"), sut);
            Assert.Empty(Directory.GetFileSystemEntries(visit));
        }
        finally
        {
            Directory.Delete(visit, true);
        }
    }

    [Fact]
    public void Delivered_KeepsAnswer_When_NothingWasWritten()
    {
        // Arrange
        var visit = Directory.CreateTempSubdirectory("kugg-visit-").FullName;
        try
        {
            var answer = new Response("PASS", "Model text");

            // Act
            var sut = LocalFlow.Delivered(Path.Combine(visit, "general.md"), visit, answer, new HashSet<string>());

            // Assert
            Assert.Equal(answer, sut);
        }
        finally
        {
            Directory.Delete(visit, true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Arguments_RunCommandsInReadOnlySandboxWithoutApprovalPrompts(bool windows)
    {
        // Arrange
        const string model = "model-a";

        // Act
        var sut = CodexProbe.Arguments("schema.json", "response.json", model, windows);

        // Assert
        Assert.Equal(["exec", "--sandbox", "read-only"], sut.Take(3));
        Assert.Contains("approval_policy=\"never\"", sut);
        Assert.Equal(windows, sut.Contains("windows.sandbox=\"unelevated\""));
        Assert.Equal(["--model", model, "-"], sut.TakeLast(3));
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
        Assert.NotNull(Evidence.Check("cycle", fixture, answer with { Report = answer.Report.Replace("lease.py", "release.py") }, checks));
    }

    [Theory]
    [InlineData("Blue90")]
    [InlineData("DeepBlue9")]
    public void APartialLabelCannotIdentifyAnExecutedProbe(string other)
    {
        var fixture = new Fixture("repo", "baseline", "head", "", "", "");
        var batch = new Observation("Blue9", 7, 60, false, "ready", 1);
        List<Observation> probes = [batch, batch with { Paused = true, Done = 0 }];
        string? Check(string label) => Evidence.Check("restart", fixture, new("CHANGES", $"Observed `{label}`."), probes);
        Assert.Null(Check("Blue9"));
        Assert.NotNull(Check(other));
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
        Assert.NotNull(Evidence.Check("restart", fixture, answer, [incomplete, paused with { Health = "failed" }]));
        Assert.NotNull(Evidence.Check("restart", fixture, answer, [incomplete with { Count = 21 }, paused]));
    }
}

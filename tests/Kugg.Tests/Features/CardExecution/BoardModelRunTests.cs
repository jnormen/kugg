using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Observability;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

namespace Kugg.Tests.Features.CardExecution;

/// <summary>A card run through the runner on a stand-in agent CLI first on PATH: a script that
/// writes its member's report with the arguments it was started with.</summary>
public sealed class BoardModelRunTests : IDisposable
{
    private const string Key = "models";
    private readonly string _root = Directory.CreateTempSubdirectory("workspace-models-").FullName;

    public void Dispose() => TestWorkspace.DeleteCheckout(_root);

    [Theory]
    [InlineData(true, "Retry")]
    [InlineData(false, "Fail")]
    public void IncompleteDeliveryUsesOnlyTheRemainingRetry(bool mayRetry, string expected)
    {
        // Arrange
        var sut = new AgentAttempt(new() { Step = "review" }, 0, "", true, "PASS", "PASS");

        // Act
        var action = StepRunner.DecideAttempt(sut, new("Missing field", null, HasNextModel: true, MayRetry: mayRetry));

        // Assert
        Assert.Equal(expected, action.ToString());
    }

    [Fact]
    public async Task RunWorkflow_ReportsTheStepAndEachAgentAsSpans_When_ACardVisitsAStep()
    {
        // Arrange: this test's own trace, so parallel tests' spans are not counted.
        var (sut, _, job) = await PairAsync();
        using var source = new System.Diagnostics.ActivitySource("Kugg.Tests.Telemetry");
        var spans = new System.Collections.Concurrent.ConcurrentBag<System.Diagnostics.Activity>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = s => s.Name is KuggTelemetry.Name or "Kugg.Tests.Telemetry",
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Add,
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);
        using var root = source.StartActivity("card");

        // Act
        var result = await sut.RunWorkflowAsync(new(Key, Key, job), TestContext.Current.CancellationToken);

        // Assert
        Assert.True(result.Stage == "done", result.Note);
        // The card's run is a trace of its own, linked to what started it.
        var run = Assert.Single(spans, s => s.DisplayName == "card run" && s.Links.Any(l => l.Context.TraceId == root!.TraceId));
        Assert.Equal((KuggTelemetry.CardKey(job), "done"), (run.GetTagItem("kugg.card"), run.GetTagItem("kugg.stage")));
        var mine = spans.Where(s => s.TraceId == run.TraceId).ToList();
        var step = Assert.Single(mine, s => s.DisplayName == "step pair");
        Assert.Equal((KuggTelemetry.CardKey(job), "pair", "completed"), (step.GetTagItem("kugg.card"), step.GetTagItem("kugg.step"), step.GetTagItem("kugg.outcome")));
        var agents = mine.Where(s => s.ParentSpanId == step.SpanId).ToDictionary(s => s.DisplayName, s => s.GetTagItem("gen_ai.request.model"));
        Assert.Equal(new Dictionary<string, object?> { ["invoke_agent security"] = "model-a", ["invoke_agent code"] = "model-b" }, agents);
    }

    [Fact]
    public async Task RunWorkflow_ClosesAnAgentsSpanAsAnErrorWithItsAttempt_When_ItsCliFails()
    {
        // Arrange: an agent CLI that ends with an error and writes nothing.
        var (sut, _, job) = await PairAsync(failing: true);
        var (spans, root, listening) = Listen();
        using var _ = listening;
        using var __ = root;

        // Act
        var result = await sut.RunWorkflowAsync(new(Key, Key, job), TestContext.Current.CancellationToken);

        // Assert: the time and tokens of a run that failed are counted, and its span says it failed.
        Assert.Equal(Stage.Failed, result.Stage);
        var run = Assert.Single(spans, s => s.DisplayName == "card run" && s.Links.Any(l => l.Context.TraceId == root!.TraceId));
        var agents = spans.Where(s => s.TraceId == run.TraceId && s.DisplayName.StartsWith("invoke_agent ", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(agents);
        Assert.All(agents, agent =>
        {
            Assert.Equal(System.Diagnostics.ActivityStatusCode.Error, agent.Status);
            Assert.Equal(System.Diagnostics.ActivityKind.Client, agent.Kind);
            Assert.Equal(("error", "openai", "codex"), (agent.GetTagItem("kugg.outcome"), agent.GetTagItem("gen_ai.provider.name"), agent.GetTagItem("kugg.agent.cli")));
            Assert.Contains(agent.Events, e => e.Name == "kugg.agent.attempt");
        });
    }

    /// <summary>This test's own trace, so the spans of tests that run beside it are not counted.</summary>
    private static (System.Collections.Concurrent.ConcurrentBag<System.Diagnostics.Activity> Spans, System.Diagnostics.Activity? Root, IDisposable Listening) Listen()
    {
        var source = new System.Diagnostics.ActivitySource("Kugg.Tests.Telemetry");
        var spans = new System.Collections.Concurrent.ConcurrentBag<System.Diagnostics.Activity>();
        var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = s => s.Name is KuggTelemetry.Name or "Kugg.Tests.Telemetry",
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Add,
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);
        return (spans, source.StartActivity("card"), new Both(listener, source));
    }

    private sealed class Both(IDisposable first, IDisposable second) : IDisposable
    {
        public void Dispose()
        {
            first.Dispose();
            second.Dispose();
        }
    }

    /// <summary>A board whose one step runs two agents in parallel, each on its own model, and a card
    /// at its start; the runner uses a stand-in codex.</summary>
    /// <param name="failing">True for a codex that ends with an error and writes no report.</param>
    private async Task<(CardRunner Runner, BoardRuntime State, string Job)> PairAsync(bool failing = false)
    {
        var repo = await RepositoryAsync();
        var folder = BoardFolders.DirectoryFor(repo, Key);
        File.WriteAllText(Path.Combine(folder, "board.yaml"),
            $"id: {Key}\nname: Models\nstart: pair\ncolumns:\n  - name: Review\n    steps: [./steps/pair.yaml]\n  - name: Finished\n    states: [done, failed, stopped]\n");
        File.WriteAllText(Path.Combine(folder, "steps", "pair.yaml"),
            "id: pair\nname: Pair\nexecution: parallel\nagents:\n"
            + "  - id: security\n    instructions: ./instructions/work.md\n    models: [model-a]\n"
            + "  - id: code\n    instructions: ./instructions/work.md\n    models: [model-b]\n"
            + "routes:\n  - outcome: completed\n    to: done\n");
        var state = new BoardRuntime(repo, Path.Combine(_root, "state"), Path.Combine(folder, "config.md"));
        var job = StartCard(state, folder, "model-start");
        var processes = ProcessRunner.WithFirstOnPath(AddAgentCli(failing));
        var sut = new CardRunner(state, new AgentCli("codex", processes), processes, _ => { }, TimeSpan.FromMinutes(2));

        return (sut, state, job);
    }

    [Fact]
    public async Task RunWorkflow_StartsEachParallelMemberOnItsOwnModel_When_TheCardHasAnotherStartingModel()
    {
        // Arrange
        var (sut, state, job) = await PairAsync();

        // Act
        var result = await sut.RunWorkflowAsync(new(Key, Key, job), TestContext.Current.CancellationToken);

        // Assert
        Assert.True(result.Stage == "done", result.Note);
        Assert.Equal(2, result.Steps.Count);
        Assert.All(result.Steps, run => Assert.NotNull(run.AttemptId));
        Assert.NotEqual(result.Steps[0].AttemptId, result.Steps[1].AttemptId);
        var visit = Path.Combine(state.JobDirectory(job), "visit-1");
        Assert.Contains("--model model-a ", File.ReadAllText(Path.Combine(visit, "security.md")));
        Assert.Contains("--model model-b ", File.ReadAllText(Path.Combine(visit, "code.md")));
    }

    private async Task<string> RepositoryAsync()
    {
        var repo = Path.Combine(_root, "repo");
        Directory.CreateDirectory(repo);
        var git = new GitCli(new ProcessRunner());
        foreach (var command in new[] { "init -q -b main", "config user.name Test", "config user.email test@example.com", "commit -q --allow-empty -m base" })
            Assert.True((await git.RunAsync(repo, command, TestContext.Current.CancellationToken)).Succeeded, command);
        TestWorkspace.CreateEmptyBoard(repo, TestWorkspace.Join(repo), Key);
        return repo;
    }

    /// <summary>Put a card at the board's start step, at the board's current version, as a new card starts.</summary>
    private string StartCard(BoardRuntime state, string folder, string startingModel)
    {
        const string id = "001-pair";
        var jobDirectory = state.JobDirectory(id);
        var version = BoardVersions.Save(state.Root, Key);
        var definition = BoardDefinition.Load(BoardVersions.FolderOf(state.Root, Key, version));
        Directory.CreateDirectory(jobDirectory);
        File.WriteAllText(Path.Combine(jobDirectory, "feature.md"), "Pair");
        state.Board.Update(board => board.Jobs.Add(new Card
        {
            Repo = state.Root, Id = id, Title = "Pair", Base = "main", Branch = $"workspace/{Key}/{id}", Worktree = Path.Combine(_root, "wt"),
            Stage = definition.Board.Start, Tool = "codex", BoardVersions = { [Key] = version },
            Workflow = new() { Workspace = Key, StartingModel = startingModel, VisitLimit = definition.Board.MaxVisits, CostLimit = definition.Board.MaxCostUsd },
        }));
        return id;
    }

    /// <summary>A <c>codex</c> first on PATH that writes the report of the member whose prompt it
    /// was given, with its own arguments in it.</summary>
    private string AddAgentCli(bool failing = false)
    {
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        if (OperatingSystem.IsWindows())
            File.WriteAllText(Path.Combine(bin, "codex.cmd"), failing ? "@echo off\r\nexit /b 1\r\n" : "@echo off\r\n"
                + "echo %* | findstr /c:\"security.prompt.txt\" >nul && echo %* > \"%KUGG_VISIT_DIR%\\security.md\"\r\n"
                + "echo %* | findstr /c:\"code.prompt.txt\" >nul && echo %* > \"%KUGG_VISIT_DIR%\\code.md\"\r\n"
                + "exit /b 0\r\n");
        else
        {
            var script = Path.Combine(bin, "codex");
            File.WriteAllText(script, failing ? "#!/bin/sh\nexit 1\n" : "#!/bin/sh\ncase \"$*\" in\n"
                + "  *security.prompt.txt*) echo \"$*\" > \"$KUGG_VISIT_DIR/security.md\" ;;\n"
                + "  *code.prompt.txt*) echo \"$*\" > \"$KUGG_VISIT_DIR/code.md\" ;;\nesac\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return bin;
    }}

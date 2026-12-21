using System.Diagnostics;
using System.Text.Json;
using Kugg.Evaluation;
using Kugg.Evaluation.Prompts;
using Kugg.Evaluation.Structure;
using Kugg.Features.Actions;

if (args.Contains("--help"))
{
    Console.WriteLine("""
        dotnet run --project tools/Kugg.Evaluation -c Release -- [options]
        Default: offline fixture and routing checks only.
        --cases restart,healthy,stale,missing,expiry,cycle,mixN | all | reviews    Default restart,healthy
        --template dark|enterprise|bug|all                     Default dark
        --variant shipped|focused                              Installed Acceptance variant
        --repeat 1..10                                        Default 1
        --live --max-calls N [--model ID]                     Run Codex, one process per case
        --flow --live --model ID --max-calls N                 Private local card with up to 24 agents
        --replay-flow PATH                                    Rebuild a live card from saved answers
        --compare BEFORE AFTER                                Compare two live results.json archives
        --compare-skill ID STEP MEMBER BOARD_JSON...          Pair saved cards with and without a skill
        --compare-versions STEP MEMBER BEFORE AFTER BOARD_JSON...    Pair attempts across board versions
        --history BOARD_JSON...                              Analyze saved logs locally without running an agent
        --blind-skill ID STEP MEMBER BOARD_JSON...            Print paired report text without skill labels
        --replay PATH                                         Re-score a live results.json without Codex
        --timeout 30..600                                     Seconds per live case (default 180)
        --structure PLAN [--task ID]                          Check that each hidden structure test discriminates
        --structure PLAN --live [--cli codex|claude] --model ID --max-calls N
                                                              Run the same coding tasks on each revision
        --structure-replay FOLDER                             Re-score saved structure runs without an agent
        --prompts                                             Measure the instructions each shipped board member receives
        """);
    return 0;
}
RunPlan plan;
try
{
    if (args is ["--compare-versions", var stepId, var memberId, var oldVersion, var newVersion, .. var versions])
        return SkillComparison.PrintVersions(stepId, memberId, oldVersion, newVersion, versions);
    if (args is ["--history", .. var snapshots]) return HistoryReport.Print(snapshots);
    if (args is ["--compare", var before, var after])
    {
        Comparison.Print(before, after);
        return 0;
    }
    if (args is ["--compare-skill" or "--blind-skill", var skill, var step, var member, .. var boards])
        return SkillComparison.Print(skill, step, member, boards, args[0] == "--blind-skill");
    if (args.FirstOrDefault() is "--flow" or "--replay-flow") return await LocalFlow.Run(args);
    if (args.FirstOrDefault() is "--structure" or "--structure-replay") return await StructureEvaluation.Run(args);
    if (args is ["--prompts"]) return PromptReport.Run();
    plan = RunPlan.Parse(args);
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidDataException)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}

var mode = plan.Mode;
var live = mode == "live";
var folder = Directory.CreateDirectory(Path.Combine("artifacts", "evaluations",
    $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{mode}-{Guid.NewGuid():N}")).FullName;
Console.WriteLine($"Mode {mode}. Results {folder}");
var timeout = plan.Timeout;
var results = new List<object>();
int failed = 0, blocked = 0;
using var cancelled = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancelled.Cancel(); };
using var home = new TemporaryHome();
foreach (var (attempt, template, scenario, saved) in plan.Runs)
{
    if (cancelled.IsCancellationRequested || live && blocked > 0) return 2;
    var id = $"{attempt}-{template}-{scenario}";
    using var repository = new TemporaryRepository();
    var root = repository.Folder;
    var expectedRoutes = RunPlan.ExpectedRoutes(template, scenario);
    var expected = RunPlan.Healthy(scenario) ? "PASS" : "CHANGES";
    var probe = new CodexProbe();
    var started = DateTimeOffset.UtcNow;
    var clock = Stopwatch.StartNew();
    string? route = null, reason = null;
    bool? indexed = null;
    string? challengeGap = null;
    string status = "blocked";
    Fixture? fixture = null;
    Assignment? assignment = null;
    Response? answer = null;
    try
    {
        fixture = Fixture.Create(root, scenario);
        assignment = Assignment.Prepare(root, fixture, template, scenario, timeout, saved?.Variant == "focused" || plan.Focused);
        if (live)
        {
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancelled.Token);
            timer.CancelAfter(timeout);
            answer = await probe.Execute(root, fixture.Repo, assignment.Prompt, plan.Model, timer.Token);
        }
        else if (saved != null) answer = saved.Restore(fixture, assignment, probe);
        else answer = new(expected, $"Scripted routing control. No model used.\nVerified commit: {fixture.Head}");
        if (expectedRoutes.ContainsKey(answer.Outcome)) expected = answer.Outcome;
        fixture.VerifyClean();
        route = assignment.Route(answer);
        indexed = fixture.Indexed(assignment);
        if (mode != "offline") challengeGap = Evidence.Check(scenario, fixture, answer, probe.Observations);
        reason = answer.Outcome != expected || route != expectedRoutes[expected] ? "Unexpected outcome or route."
            : !indexed.Value ? "Receipt has no unique, indexable claim for HEAD." : challengeGap;
        status = answer.Outcome == "ASK" ? "blocked" : reason != null ? "failed" : mode == "offline" ? "scripted" : "passed";
    }
    catch (Exception ex)
    {
        reason = ex is OperationCanceledException ? "Timed out or interrupted." : ex.Message;
    }
    if (status == "blocked") blocked++;
    if (status == "failed") failed++;
    var run = probe.Usage;
    var destination = expectedRoutes[expected];
    results.Add(new
    {
        id, mode, variant = saved?.Variant ?? (plan.Focused ? "focused" : "shipped"), started, template, scenario, attempt, status, reason, expected, destination, expectedRoutes,
        decisionCorrect = route == null ? (bool?)null : route == destination && answer?.Outcome == expected,
        indexed, challengeGap,
        environment = $"{System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier}/{Environment.Version}/codex/{timeout.Ticks}",
        assignment = assignment == null ? null : $"{assignment.Step.Id}/{assignment.Member}",
        contract = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Fixture.Contract))),
        version = assignment?.Version, revision = fixture?.Head, baseline = fixture?.Base, oracle = fixture?.Probe,
        regression = fixture?.Tests, outcome = answer?.Outcome, route, report = answer?.Report,
        observations = probe.Observations, elapsedMs = clock.ElapsedMilliseconds, requestedModel = live ? plan.Model ?? "CLI default" : null,
        tokens = run.TokensReported ? new { uncachedInput = run.InputTokens, cacheRead = run.CacheReadTokens, output = run.OutputTokens } : null,
        costUsd = run.CostUsd
    });
    var file = Path.Combine(folder, "results.json");
    File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(results, CodexProbe.Json));
    File.Move(file + ".tmp", file, true);
    Console.WriteLine($"{id} {status} {answer?.Outcome} -> {route} {reason}");
}
Console.WriteLine($"Completed {results.Count}. Failed {failed}. Blocked {blocked}.");
return blocked > 0 ? 2 : failed > 0 ? 1 : 0;

internal sealed class TemporaryHome : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("kugg-evaluation-home-");

    public TemporaryHome() => Environment.SetEnvironmentVariable("KUGG_FACTORY_HOME", folder.FullName);
    public void Dispose() => folder.Delete(true);
}

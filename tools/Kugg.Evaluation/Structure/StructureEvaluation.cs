using System.Diagnostics;
using System.Text.Json;

namespace Kugg.Evaluation.Structure;

/// <summary>Runs the same coding tasks on several revisions and measures how the agent worked. Without
/// <c>--live</c> it only checks that each hidden test fails before and passes after its reference solution.</summary>
internal static class StructureEvaluation
{
    private static readonly JsonSerializerOptions Lines = new(JsonSerializerDefaults.Web);

    private const string Transport = """

        You work in a checkout of this repository. Follow its AGENTS.md. Make the change in the checkout and verify it
        with the repository's tests where you can. There is no network. When you are done, answer with outcome DONE and a
        short report of what you changed, or ASK with the one question that blocks you. Start that answer with DONE or ASK.
        """;

    public static async Task<int> Run(string[] args)
    {
        if (args is ["--structure-replay", var saved]) return Replay(saved);
        if (args is not ["--structure", var path, .. var rest]) throw new ArgumentException("Use --structure PLAN [--live [--cli codex|claude] --model ID --max-calls N] [--task ID].");
        var options = Options(rest);
        var plan = StructurePlan.Load(path);
        if (options.TryGetValue("--task", out var only))
            plan = plan with { Tasks = plan.Tasks.Where(t => t.Id == only).ToArray() is { Length: 1 } one ? one : throw new ArgumentException($"No task {only}.") };
        var live = options.ContainsKey("--live");
        var runs = plan.Runs().ToList();
        if (live && (!int.TryParse(options.GetValueOrDefault("--max-calls"), out var calls) || calls < runs.Count))
            throw new ArgumentException($"--max-calls must cover {runs.Count} runs.");
        if (!live && (options.ContainsKey("--model") || options.ContainsKey("--max-calls") || options.ContainsKey("--cli")))
            throw new ArgumentException("--cli, --model and --max-calls need --live.");
        var cli = options.GetValueOrDefault("--cli", "codex");
        if (cli is not ("codex" or "claude")) throw new ArgumentException("--cli is codex or claude.");
        if (cli == "claude" && !options.ContainsKey("--model")) throw new ArgumentException("--cli claude needs --model.");
        using var cancelled = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancelled.Cancel(); };
        var repo = Directory.GetCurrentDirectory();
        var commits = await Resolve(repo, plan, cancelled.Token);
        var folder = Directory.CreateDirectory(Path.Combine("artifacts", "evaluations",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-structure-{(live ? "live" : "control")}-{Guid.NewGuid():N}"[..56])).FullName;
        Console.WriteLine($"Structure {(live ? "live" : "control")}. Results {folder}");
        foreach (var (name, commit) in commits) Console.WriteLine($"  {name} = {commit}");
        return live
            ? await Live(plan, runs, commits, repo, folder, cli, options.GetValueOrDefault("--model"), cancelled.Token)
            : await Control(plan, commits, repo, folder, cancelled.Token);
    }

    private static async Task<int> Control(StructurePlan plan, Dictionary<string, string> commits, string repo, string folder, CancellationToken token)
    {
        var lines = new List<string> { "| Task | Revision | Fails without solution | Solution in scope | Passes with solution | Unit suite with solution |", "| --- | --- | --- | --- | --- | --- |" };
        var failures = 0;
        foreach (var task in plan.Tasks)
        foreach (var revision in plan.Revisions)
        {
            await using var checkout = await StructureCheckout.CreateAsync(repo, commits[revision.Name], plan.Instructions, Hidden(repo, plan), token);
            var test = task.Tests[revision.Name];
            checkout.Place(plan.Source(test), test.Destination);
            var red = (await Check(plan, task, checkout, token)).ExitCode != 0;
            checkout.Remove(test.Destination);
            string scope = "-", green = "-", suite = "-";
            if (task.Solutions?[revision.Name] is { } patch)
            {
                await checkout.ApplyAsync(plan.Solution(patch), token);
                var outside = (await checkout.ChangedFilesAsync(token)).Where(f => !StructurePlan.InScope(f, task.Scope[revision.Name])).ToArray();
                scope = outside.Length == 0 ? "yes" : "no: " + string.Join(", ", outside);
                suite = (await Suite(plan, checkout, token)).ExitCode == 0 ? "yes" : "no";
                checkout.Place(plan.Source(test), test.Destination);
                green = (await Check(plan, task, checkout, token)).ExitCode == 0 ? "yes" : "no";
            }
            var ok = red && scope is "-" or "yes" && green is "-" or "yes" && suite is "-" or "yes";
            if (!ok) failures++;
            lines.Add($"| {task.Id} | {revision.Name} | {(red ? "yes" : "no")} | {scope} | {green} | {suite} |");
            Console.WriteLine(lines[^1]);
        }
        await File.WriteAllLinesAsync(Path.Combine(folder, "control.md"), lines, token);
        Console.WriteLine(failures == 0 ? "Every hidden test discriminates." : $"{failures} task revisions need attention.");
        return failures == 0 ? 0 : 1;
    }

    private static async Task<int> Live(StructurePlan plan, List<StructureRun> runs, Dictionary<string, string> commits, string repo, string folder,
        string cli, string? model, CancellationToken token)
    {
        var results = new List<StructureResult>();
        foreach (var run in runs)
        {
            if (token.IsCancellationRequested) break;
            var id = $"{run.Task.Id}-{run.Revision.Name}-{run.Attempt}";
            var directory = Directory.CreateDirectory(Path.Combine(folder, "runs", id)).FullName;
            var result = await Attempt(plan, run, commits[run.Revision.Name], repo, directory, cli, model, token);
            results.Add(result);
            await File.WriteAllTextAsync(Path.Combine(directory, "run.json"), JsonSerializer.Serialize(result, CodexProbe.Json), token);
            Console.WriteLine($"{id} {result.Status} {result.Reason} tokens={result.Metrics.PromptTokens} files={result.Metrics.FilesRead.Length} outside={result.OutsideScope.Length}");
        }
        Write(folder, plan.Revisions.Select(r => r.Name), results);
        return results.Any(r => r.Status == "error") ? 2 : 0;
    }

    private static async Task<StructureResult> Attempt(StructurePlan plan, StructureRun run, string commit, string repo, string directory,
        string cli, string? model, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        var probe = new CodexProbe();
        var claude = new ClaudeSession();
        var lines = cli == "claude" ? claude.Lines : probe.Lines;
        string status = "error", reason = "";
        bool succeeded = false, regressed = false;
        string[] changed = [], outside = [];
        try
        {
            await using var checkout = await StructureCheckout.CreateAsync(repo, commit, plan.Instructions, Hidden(repo, plan), token);
            try
            {
                using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
                timer.CancelAfter(TimeSpan.FromSeconds(plan.TimeoutSeconds));
                var prompt = run.Task.Prompt.Trim() + Transport;
                reason = cli == "claude" && model != null
                    ? await claude.ExecuteAsync(checkout.Folder, prompt, model, checkout.AgentEnvironment, timer.Token)
                    : (await probe.Execute(directory, checkout.Folder, prompt, model, timer.Token, checkout.Folder, checkout.AgentEnvironment)).Outcome;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { reason = "timed out"; }
            catch (InvalidOperationException ex) when (lines.Count > 0) { reason = ex.Message; }
            finally { await WriteEvents(directory, lines, token); }
            changed = await checkout.ChangedFilesAsync(token);
            outside = [.. changed.Where(f => !StructurePlan.InScope(f, run.Task.Scope[run.Revision.Name]))];
            await File.WriteAllTextAsync(Path.Combine(directory, "diff.patch"), await checkout.PatchAsync(token), token);
            regressed = (await Suite(plan, checkout, token)).ExitCode != 0;
            var test = run.Task.Tests[run.Revision.Name];
            checkout.Place(plan.Source(test), test.Destination);
            succeeded = reason == "DONE" && (await Check(plan, run.Task, checkout, token)).ExitCode == 0;
            status = succeeded ? "passed" : "failed";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or JsonException)
        {
            reason = ex.Message[..Math.Min(ex.Message.Length, 240)];
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            reason = "a test run timed out";
        }
        var metrics = SessionMetrics.Read(lines);
        return new(run.Task.Id, run.Revision.Name, run.Attempt, status, succeeded, regressed, clock.Elapsed.TotalSeconds, metrics,
            changed, outside, plan.Prices?.Cost(metrics) ?? metrics.CostUsd, reason);
    }

    private static int Replay(string folder)
    {
        var results = new List<StructureResult>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(folder, "runs"), "run.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var saved = JsonSerializer.Deserialize<StructureResult>(File.ReadAllText(file), CodexProbe.Json) ?? throw new InvalidDataException(file);
            var lines = File.ReadLines(Path.Combine(Path.GetDirectoryName(file)!, "events.jsonl"))
                .Select(line => JsonSerializer.Deserialize<TimedLine>(line, Lines));
            results.Add(saved with { Metrics = SessionMetrics.Read(lines) });
        }
        Write(folder, results.Select(r => r.Revision).Distinct(StringComparer.Ordinal), results);
        return 0;
    }

    private static void Write(string folder, IEnumerable<string> revisions, List<StructureResult> results)
    {
        var report = StructureReport.Markdown(StructureReport.Summarize(results, revisions), results);
        File.WriteAllText(Path.Combine(folder, "report.md"), report);
        File.WriteAllText(Path.Combine(folder, "results.json"), JsonSerializer.Serialize(results, CodexProbe.Json));
        Console.WriteLine(report);
    }

    private static async Task WriteEvents(string directory, List<TimedLine> lines, CancellationToken token) =>
        await File.WriteAllLinesAsync(Path.Combine(directory, "events.jsonl"), lines.Select(l => JsonSerializer.Serialize(l, Lines)), token);

    // A plan inside the repository would hand the agent its hidden tests and reference solutions.
    private static string? Hidden(string repo, StructurePlan plan) =>
        Path.GetRelativePath(repo, plan.Folder) is var relative && !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative)
            ? relative : null;

    private static Task<Kugg.Infrastructure.Processes.ProcessResult> Check(StructurePlan plan, StructureTask task, StructureCheckout checkout, CancellationToken token) =>
        checkout.DotnetAsync($"test --project {plan.TestProject} -c Release --no-progress --filter-class \"{task.Filter}\" --minimum-expected-tests 1",
            TimeSpan.FromMinutes(15), token);

    private static Task<Kugg.Infrastructure.Processes.ProcessResult> Suite(StructurePlan plan, StructureCheckout checkout, CancellationToken token) =>
        checkout.DotnetAsync($"test --project {plan.TestProject} -c Release --no-progress", TimeSpan.FromMinutes(15), token);

    private static async Task<Dictionary<string, string>> Resolve(string repo, StructurePlan plan, CancellationToken token)
    {
        var commits = new Dictionary<string, string>();
        foreach (var revision in plan.Revisions)
        {
            if (revision.Commit != StructurePlan.WorkingTree)
            {
                commits[revision.Name] = (await StructureCheckout.Git(repo, $"rev-parse --verify {revision.Commit}^{{commit}}", token)).Trim();
                continue;
            }
            // A snapshot holds tracked files only, so untracked source would silently be missing.
            var untracked = await StructureCheckout.Git(repo, "ls-files --others --exclude-standard -- src tests", token);
            if (untracked.Trim().Length > 0) throw new ArgumentException($"Track or remove these files before measuring WORKTREE:\n{untracked.Trim()}");
            var snapshot = (await StructureCheckout.Git(repo, "stash create", token)).Trim();
            commits[revision.Name] = snapshot.Length > 0 ? snapshot : (await StructureCheckout.Git(repo, "rev-parse HEAD", token)).Trim();
        }
        return commits;
    }

    private static Dictionary<string, string> Options(string[] args)
    {
        var options = new Dictionary<string, string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is not ("--live" or "--cli" or "--model" or "--max-calls" or "--task")) throw new ArgumentException($"Unknown option {args[i]}.");
            options[args[i]] = args[i] == "--live" ? "" : i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
        }
        return options;
    }
}

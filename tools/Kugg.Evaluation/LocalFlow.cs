using System.Diagnostics;
using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Storage;

namespace Kugg.Evaluation;

/// <summary>A bounded, manual card through the installed YAML. Only the harness owns writes.</summary>
internal static class LocalFlow
{
    internal static async Task<int> Run(string[] args)
    {
        var (replay, model, limit) = Options(args);
        string mode = replay == null ? "live" : "replay";
        using var home = new TemporaryHome();
        using var repository = new TemporaryRepository();
        var root = repository.Folder;
        var folder = Directory.CreateDirectory(Path.Combine("artifacts", "evaluations",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-flow-{mode}-{Guid.NewGuid():N}")).FullName;
        Console.WriteLine($"Card evidence {folder}");
        var calls = new List<object>();
        var status = "running";
        string? reason = null;
        LocalProject? project = null;
        string? version = null;
        int seed = replay?.Seed ?? Random.Shared.Next(1, int.MaxValue);
        void Save()
        {
            var file = Path.Combine(folder, "card.json");
            var snapshot = new { mode, model, limit, seed, status, reason, version, baseline = project?.Base,
                verified = project?.Verified, approved = project?.Approved, merged = project?.Merged, calls };
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(snapshot, CodexProbe.Json));
            File.Move(file + ".tmp", file, true);
        }
        try
        {
            project = new LocalProject(root);
            const string board = "dark-factory";
            var workspace = WorkspaceSetup.Create("Local " + Guid.NewGuid().ToString("N")[..10], template: board);
            WorkspaceRepos.Add(workspace, project.Main);
            version = BoardVersions.Save(project.Main, board);
            if (replay != null && (replay.Version != version || replay.Baseline != project.Base))
                throw new InvalidDataException("Card baseline or template differs.");
            var frozen = BoardVersions.Checked(project.Main, board, version);
            var definition = BoardDefinition.Load(frozen);
            var card = new Card { Id = "001-badge", Title = "Correct list warning", Base = "main", Branch = "fix-badge",
                Stage = definition.Board.Start, Worktree = project.Repo, Tool = "codex", BoardVersions = { [board] = version },
                Workflow = new() { Workspace = board, Visit = 1 } };
            var runtime = new BoardRuntime(project.Main, Path.Combine(root, "state"), Path.Combine(frozen, "config.md"));
            var job = runtime.JobDirectory(card.Id);
            Directory.CreateDirectory(job);
            File.WriteAllText(Path.Combine(job, "feature.md"), LocalProject.Request);
            var timeout = TimeSpan.FromMinutes(3);
            var prompts = new StepPromptBuilder(runtime, new(timeout, () => runtime.ConfigPath, MissingModels.Default), []);
            var scope = new RouteScope(definition, board, new HashSet<string> { board });
            while (NextStep(card, scope) is { } step)
            {
                var visit = Directory.CreateDirectory(Path.Combine(job, $"visit-{card.Progress.Visit}")).FullName;
                if (calls.Count + step.Agents.Count > limit) throw new InvalidOperationException("CLI launch limit reached before " + step.Id);
                var reports = new List<MemberReport>();
                foreach (var member in step.Agents)
                {
                    var task = new StepDelivery.MemberTask(definition, card, step, member, visit);
                    var prompt = File.ReadAllText(prompts.WritePrompt(task, null).File) + Transport(step.Id);
                    var report = await Ask(task, prompt, project.Repo, model, timeout,
                        replay?.At(calls.Count, card.Progress.Visit, step.Id, member.Id), record =>
                    {
                        calls.Add(record);
                        Save();
                    });
                    Console.WriteLine($"{calls.Count}/{limit} {step.Id}/{member.Id} {report.Outcome}");
                    reports.Add(report);
                }
                // Do not expose one parallel reviewer's answer to the next before all have voted.
                var decision = Workflow.Decide(step, reports);
                if (NeedsRevision(step.Id, decision.Outcome))
                    RequireRevision(step.Id, reports, project.Head);
                var appendix = Apply(project, job, step.Id, decision, seed);
                foreach (var report in reports)
                {
                    var delivered = report with { Text = report.Text + appendix };
                    File.WriteAllText(Path.Combine(visit, report.Id + ".md"), delivered.Text);
                    StepDelivery.SaveReceipt(Path.Combine(visit, report.Id + StepDelivery.ReceiptFile), delivered);
                }
                Workflow.FollowRoute(card, scope, step, decision);
            }
            if (replay != null && (calls.Count != replay.Calls.Count || project.Merged != replay.Merged))
                throw new InvalidDataException("Recorded merge or call count differs.");
            status = card.Stage == "merged" && project.Merged != null ? "passed" :
                card.Stage == Stage.NeedsHuman ? "blocked" : "failed";
            reason = status == "passed" ? null : $"{card.Stage}: {card.Note}";
        }
        catch (Exception ex)
        {
            status = ex is InvalidDataException ? "failed" : "blocked";
            reason = ex.Message;
        }
        finally
        {
            Save();
        }
        Console.WriteLine($"{status} {reason}");
        return status == "passed" ? 0 : status == "blocked" ? 2 : 1;
    }

    private static (FlowReplay? Replay, string Model, int Limit) Options(string[] args)
    {
        if (args is ["--replay-flow", var path])
        {
            var replay = FlowReplay.Read(path);
            return (replay, replay.Model, replay.Calls.Count);
        }
        if (args is ["--flow", "--live", "--model", var model, "--max-calls", var raw]
            && !string.IsNullOrWhiteSpace(model) && int.TryParse(raw, out var count) && count is >= 1 and <= 24)
            return (null, model, count);
        throw new ArgumentException("Use --flow --live --model ID --max-calls 1..24.");
    }

    private static async Task<MemberReport> Ask(StepDelivery.MemberTask task, string prompt, string repo, string model,
        TimeSpan timeout, Response? saved, Action<object> record)
    {
        var (_, card, step, member, _) = task;
        var probe = new CodexProbe();
        var watch = Stopwatch.StartNew();
        Response? answer = null;
        var output = Directory.CreateTempSubdirectory("kugg-answer-");
        try
        {
            using var timer = new CancellationTokenSource(timeout);
            var existing = Directory.GetFileSystemEntries(task.Visit).ToHashSet();
            answer = saved ?? Delivered(task.Output, task.Visit,
                await probe.Execute(output.FullName, repo, prompt, model, timer.Token,
                    Path.GetDirectoryName(task.Visit) ?? task.Visit), existing);
            if (string.IsNullOrWhiteSpace(answer.Report) || string.IsNullOrWhiteSpace(answer.Outcome)
                || StepRunner.Chosen(step, answer.Outcome) != answer.Outcome)
                throw new InvalidDataException("Invalid member delivery.");
            return new(member.Id, answer.Outcome, answer.Report);
        }
        finally
        {
            output.Delete(true);
            var run = probe.Usage;
            record(new { visit = card.Progress.Visit, step = step.Id, member = member.Id, answer,
                elapsedMs = watch.ElapsedMilliseconds, tokens = run.TokensReported
                    ? new { uncachedInput = run.InputTokens, cacheRead = run.CacheReadTokens, output = run.OutputTokens } : null,
                costUsd = run.CostUsd });
        }
    }

    /// <summary>
    /// Like the runner, prefers the assigned report and outcome files. Removes everything the member wrote so the
    /// next panel member cannot read it before all have voted.
    /// </summary>
    internal static Response Delivered(string output, string visit, Response answer, IReadOnlySet<string> existing)
    {
        var outcome = output + StepDelivery.OutcomeExtension;
        var delivered = new Response(File.Exists(outcome) ? File.ReadAllText(outcome).Trim() : answer.Outcome,
            File.Exists(output) ? File.ReadAllText(output) : answer.Report);
        foreach (var entry in Directory.GetFileSystemEntries(visit).Where(e => !existing.Contains(e)))
            if (Directory.Exists(entry)) Directory.Delete(entry, true);
            else File.Delete(entry);
        return delivered;
    }

    internal static StepDefinition? NextStep(Card card, RouteScope scope)
    {
        // Skips spend no calls, so the CLI budget cannot stop a cycle of disabled steps.
        var skipped = 0;
        while (card.Ended == null && card.Stage != Stage.NeedsHuman)
        {
            var step = scope.Definition.Steps[card.Stage];
            if (!step.Disabled) return step;
            if (++skipped > scope.Definition.Steps.Count)
                throw new InvalidDataException("Cycle of disabled steps at " + step.Id);
            Workflow.SkipDisabled(card, scope, step);
        }
        return null;
    }

    internal static bool NeedsRevision(string step, string outcome) => (step, outcome) is
        ("gate", "PASS" or "HIGH_RISK") or ("acceptance", "PASS" or "ROUTINE" or "SYSTEMS")
        or ("review" or "review-change" or "review-systems", "PASS");

    internal static void RequireRevision(string step, IEnumerable<MemberReport> reports, string head)
    {
        var field = step switch { "gate" => "Tested", "acceptance" => "Verified", "review" or "review-change" or "review-systems" => "Reviewed",
            _ => throw new ArgumentException("Unexpected evidence step.") };
        foreach (var report in reports)
            if (!Evidence.SameRevision(report.Text, field + " commit:", head))
                throw new InvalidDataException($"Missing or conflicting revision from {report.Id}.");
    }

    private static string Apply(LocalProject project, string job, string step, StepOutcome result, int seed)
    {
        switch (step, result.Outcome)
        {
            case ("intake", "DIRECT_BUILD"):
            case ("spec", "READY_TO_BUILD"):
                File.WriteAllText(Path.Combine(job, "spec.md"), LocalProject.Request + "\n" + result.Message);
                break;
            case ("build", "completed"): return "\n\n" + project.Implement(result.Message, seed);
            case ("docs", "UPDATED"): throw new InvalidDataException("Documentation edits outside this fixture.");
            case ("pr", _):
                if (!Evidence.LocalCommit(result.Message, project.Head))
                    throw new InvalidDataException("Local PR description lacks HEAD.");
                File.WriteAllText(Path.Combine(job, "pr.md"), result.Message);
                break;
            case ("approve", "APPROVED"): project.Approve(result.Message); break;
            case ("merge", "MERGED"): project.Merge(); break;
        }
        return "";
    }

    private static string Transport(string step) => """

        Local synthetic delivery protocol. No network or provider. The checkout and its target are read-only.
        Write only your assigned report and card history files in the card directory. Inspect only this checkout,
        its target and the supplied card and skill files. Use python3 -B. Give a concise Markdown report
        and one exact outcome in the final JSON. The harness writes reports, applies changes and performs
        Git actions. Cite full HEAD where applicable. Do not claim a pending action has already run.
        """ + "\n" + (step switch
        {
            "intake" or "spec" => "Include the handoff in your report. The runner persists it alongside the owner's criteria.",
            "build" => "Reproduce first. Propose the fix on one plain line: Implementation: return OPERAND OPERATOR OPERAND. Use count or limit and one Python comparison. Test it in memory. The runner edits, commits and reruns the original test. Success outcome: completed.",
            "pr" => "Include the local PR description in the report. The runner saves it as pr.md. Choose the outcome from the review scope Acceptance reported.",
            "merge" => "Inspect both checkouts. MERGED requests an exact fast-forward by the runner, which validates the result before delivery. No manual writes.",
            _ => "For a review, cite the full reviewed HEAD in the report."
        });
}

using Kugg.Dashboard.Features.Improvements;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Features.Skills;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

namespace Kugg.Dashboard.Features.Agents;

internal sealed record AgentResult(string Report, SkillProposal? Proposal = null, string? Input = null, Improvement[]? Improvements = null);

/// <summary>Compile a Markdown agent into a single repository-free step. Local and queued runs use
/// identical instructions, delivery checks and model selection. No board is added to the workspace.</summary>
internal sealed class AgentExecution(RunnerQueue queue, IAgentRunner? testRunner, bool local, Action<string>? warn = null)
{
    internal static readonly TimeSpan Limit = TimeSpan.FromMinutes(60);

    public async Task<AgentResult> RunAsync(WorkspaceInfo workspace, AgentDocument document, string runId,
        Func<bool, Task> setRunning, CancellationToken token, PersonalTarget? target = null)
    {
        var spec = document.Definition.Spec;
        if (!local && spec.Execution == "local")
            throw new InvalidOperationException("This server only accepts remote agents.");
        var optimization = spec.Optimization();
        SkillEntry? skill = null;
        if (optimization != null)
        {
            skill = SkillOpt.Target(workspace, spec);
            if (spec.Execution == "local")
                return await SkillOpt.RunAsync(skill, optimization, spec, token);
        }

        if (spec.Task == ImprovementEvidence.Task)
        {
            var evidence = await ImprovementEvidence.BuildAsync(workspace, spec.Input, DateTimeOffset.UtcNow, token);
            if (evidence == null) return new(ImprovementEvidence.Nothing);
            var answer = await ExecuteAsync(workspace, document, runId, new(spec.Name, target, null), evidence.Input, setRunning, token);
            var (explanation, found) = Improvement.Read(answer, evidence, DateTimeOffset.UtcNow);
            return new(explanation, Improvements: found);
        }

        var native = spec.Task == "optimize";
        if (native) skill = FactoryOptimizer.Target(workspace, spec.Skill!);
        var input = native ? await FactoryOptimizer.InputAsync(workspace, skill!, token)
            : spec.Input == "card-metrics" ? await AgentCardMetrics.BuildAsync(workspace, token) : skill?.Profile.Body ?? spec.Name;
        if (input == null) return new("No matching closed cards with recorded attempts in the last 30 days. No model call was made.");

        var report = await ExecuteAsync(workspace, document, runId, new(spec.Name, target, optimization), input, setRunning, token);
        if (native) return FactoryOptimizer.Read(skill!, report);
        return skill == null ? new(report, Input: spec.Input) : SkillOpt.ReadReport(skill, report);
    }

    internal Task<string> ScanAsync(WorkspaceInfo workspace, AgentMachine machine, string? owner, string input, CancellationToken token)
    {
        // Reuse the personal lease and file transport. No agent process runs for this assignment.
        var spec = new AgentSpec("Scan skill", "personal", machine.Clis.First(AgentCli.IsToolId), "automatic", Instructions: "./AGENT.md", Runner: machine.Id);
        var document = AgentDocument.Read(new AgentDefinition("Agent", "skill-scan", spec).Yaml(), "Static skill inspection.");
        return ExecuteAsync(workspace, document, Guid.NewGuid().ToString("N"),
            new(spec.Name, new(machine.Id, owner), null, SkillScan: true), input, _ => Task.CompletedTask, token);
    }

    private async Task<string> ExecuteAsync(WorkspaceInfo workspace, AgentDocument document, string runId,
        AgentDispatch dispatch, string input, Func<bool, Task> setRunning, CancellationToken token)
    {
        var spec = document.Definition.Spec;
        var work = CreateWork(workspace, document, runId, dispatch.Personal);
        var directory = work.Store.JobDirectory(runId);
        var localRunner = spec.Execution == "local" ? LocalRunner(work.Store, spec.Cli) : null;
        work.Job.Worktree = Directory.CreateDirectory(Path.Combine(directory, "workspace")).FullName;
        var registered = false;
        try
        {
            File.WriteAllText(Path.Combine(directory, "feature.md"), input);
            await work.Store.Board.UpdateAsync(board => board.Jobs.Add(work.Job), token);
            registered = true;
            return localRunner != null
                ? Report(await localRunner.RunTakenStepAsync(work.HomeBoard, work.Definition, work.Job, work.Step, token))
                : await RunRemoteAsync(work, dispatch, setRunning, token);
        }
        finally
        {
            try
            {
                if (registered)
                    await work.Store.Board.UpdateAsync(board => board.Jobs.RemoveAll(card => card.Id == runId), CancellationToken.None);
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                (warn ?? Console.Error.WriteLine)($"Could not clean up agent run {runId}: {error.Message}");
            }
        }
    }

    private static StepWork CreateWork(WorkspaceInfo workspace, AgentDocument document, string runId, PersonalTarget? target)
    {
        var spec = document.Definition.Spec;
        if (spec.Execution == "personal" && (target == null || spec.Runner != null && target.Id != spec.Runner))
            throw new InvalidOperationException("Choose a personal runner and save the agent.");
        var key = "agent-" + document.Revision[..20];
        if (Directory.Exists(Workspaces.BoardFolder(workspace, key)))
            throw new InvalidOperationException("A board uses the reserved execution ID for this agent.");
        var store = CardStore.Runtime(workspace.Folder, key);
        var (version, definition) = Snapshot(store, key, document);
        var step = definition.Steps["run"];
        var job = new Card
        {
            Id = runId, Title = spec.Name, Base = "", Branch = "", Stage = step.Id, Tool = spec.Cli,
            TeamRuns = spec.Execution is "team" or "remote", StartedBy = target?.Owner,
            BoardVersions = new() { [key] = version }, Workflow = new() { Workspace = key },
        };
        return new(definition, job, step, store, key);
    }

    private CardRunner LocalRunner(BoardRuntime store, string cli)
    {
        var processes = new ProcessRunner();
        if (testRunner == null && processes.Locate(cli) == null)
            throw new InvalidOperationException($"Install {cli} on the dashboard host or choose another CLI.");
        return new CardRunner(store, testRunner ?? new AgentCli(cli, processes), processes, _ => { }, Limit);
    }

    private async Task<string> RunRemoteAsync(StepWork work, AgentDispatch dispatch, Func<bool, Task> setRunning, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var result = queue.RunAgentAsync(work, dispatch, lifetime.Token);
        try
        {
            // A lease can expire and be taken again. Only persist transitions, without reading the board on every poll.
            var running = false;
            while (!result.IsCompleted && !token.IsCancellationRequested)
            {
                var leased = queue.HasActiveLease(work);
                if (running != leased) await setRunning(leased);
                running = leased;
                await Task.WhenAny(result, Task.Delay(500, token));
            }
            return Report(await result);
        }
        finally
        {
            // A status write can fail while a runner is still waiting. Withdraw the lease
            // before cleaning up its files, even when the original cancellation token is live.
            if (!result.IsCompleted)
            {
                await lifetime.CancelAsync();
                try { await result; }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            }
        }
    }

    private static string Report(List<MemberReport> reports) =>
        reports is [{ Outcome: "completed", Text: var text }] && !string.IsNullOrWhiteSpace(text)
            ? text : throw new InvalidOperationException(reports.FirstOrDefault()?.Text ?? "No agent report.");

    private static (string Version, BoardDefinition Definition) Snapshot(BoardRuntime store, string key, AgentDocument document)
    {
        var versions = Path.Combine(store.StateDirectory, "versions");
        var tmp = Path.Combine(versions, ".tmp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            File.WriteAllText(Path.Combine(tmp, "board.yaml"),
                $"id: {key}\nname: Agent\nstart: run\ncolumns:\n  - name: Run\n    steps: [./run.yaml]\n    triggers: [dashboard]\n  - name: Done\n    states: [done, failed, rejected]\n");
            var access = document.Definition.Spec is { Input: null, Task: not ("optimize" or ImprovementEvidence.Task) } ? "" : "    access: read-only\n";
            File.WriteAllText(Path.Combine(tmp, "run.yaml"),
                $"id: run\nname: Run\nrepository: none\nagents:\n  - id: worker\n    instructions: ./AGENT.md\n{access}    models: ['{document.Definition.Spec.Model}']\nroutes:\n  - outcome: completed\n    to: done\n");
            File.WriteAllText(Path.Combine(tmp, "AGENT.md"), document.Definition.Spec.Task == "skillopt"
                ? "Evaluate the supplied skill instructions using the installed SkillOpt tool."
                : document.Definition.Spec.Task == "optimize" ? FactoryOptimizer.Instructions
                : document.Definition.Spec.Task == ImprovementEvidence.Task ? ImprovementEvidence.Instructions : document.Markdown);
            var version = BoardVersions.Hash(tmp);
            var path = Path.Combine(versions, version);
            try { Directory.Move(tmp, path); }
            catch (IOException) when (Directory.Exists(path)) { }
            return (version, BoardDefinition.Load(BoardVersions.Checked(store.Home, key, version)));
        }
        finally { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); }
    }
}

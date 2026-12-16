using Kugg.Boards;

namespace Kugg.Dashboard;

/// <summary>Compile a Markdown agent into a single repository-free step. Local and team runs use
/// identical instructions, delivery checks and model selection. No board is added to the workspace.</summary>
/// <summary>What a run delivers: its report and, from an optimizer, the instructions it proposes.</summary>
internal sealed record AgentResult(string Report, SkillProposal? Proposal = null);

internal sealed class AgentExecution(RunnerQueue queue, IAgentRunner? testRunner, bool local)
{
    internal static readonly TimeSpan Limit = TimeSpan.FromMinutes(60);

    public async Task<AgentResult> RunAsync(WorkspaceInfo workspace, AgentDocument document, string runId,
        Action running, CancellationToken token)
    {
        var spec = document.Definition.Spec;
        if (!local && spec.Execution == "local")
            throw new InvalidOperationException("This server only accepts remote agents.");
        if (spec.Task == "skillopt") return await SkillOpt.RunAsync(workspace, spec, token);

        var remote = spec.Execution == "remote";
        var processes = new ProcessRunner();
        if (!remote && testRunner == null && processes.Locate(spec.Cli) == null)
            throw new InvalidOperationException($"Install {spec.Cli} on the dashboard host or choose another CLI.");
        var key = "agent-" + document.Revision[..20];
        if (Directory.Exists(Workspaces.BoardFolder(workspace, key)))
            throw new InvalidOperationException("A board uses the reserved execution ID for this agent.");
        var store = CardStore.Runtime(workspace.Folder, key);
        var (version, definition) = Snapshot(store, key, document);
        var step = definition.Steps["run"];
        var job = new Card
        {
            Id = runId, Title = spec.Name, Base = "", Branch = "", Stage = step.Id, Tool = spec.Cli, TeamRuns = remote,
            BoardVersions = new() { [key] = version }, Workflow = new() { Workspace = key },
            Worktree = Path.Combine(store.JobDirectory(runId), "workspace")
        };
        Directory.CreateDirectory(job.Worktree);
        File.WriteAllText(Path.Combine(store.JobDirectory(runId), "feature.md"), spec.Name);
        await store.Board.UpdateAsync(board => board.Jobs.Add(job), token);
        try
        {
            if (remote) return new(await RunRemoteAsync(new(definition, job, step, store, key), running, token));
            var runner = new CardRunner(store, testRunner ?? new AgentCli(spec.Cli, processes), processes, _ => { }, Limit);
            return new(Report(await runner.RunTakenStepAsync(key, definition, job, step, token)));
        }
        finally
        {
            await store.Board.UpdateAsync(board => board.Jobs.RemoveAll(card => card.Id == runId), CancellationToken.None);
            Directory.Delete(store.JobDirectory(runId), recursive: true);
        }
    }

    private async Task<string> RunRemoteAsync(StepWork work, Action running, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var result = queue.RunAsync(work, lifetime.Token);
        try
        {
            while (!result.IsCompleted && !token.IsCancellationRequested && work.Store.Board.Find(work.Job.Id)?.Assignment?.LeaseId == null)
                await Task.WhenAny(result, Task.Delay(500, token));
            if (!result.IsCompleted && !token.IsCancellationRequested) running();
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
            File.WriteAllText(Path.Combine(tmp, "run.yaml"),
                $"id: run\nname: Run\nrepository: none\nagents:\n  - id: worker\n    instructions: ./AGENT.md\n    models: ['{document.Definition.Spec.Model}']\nroutes:\n  - outcome: completed\n    to: done\n");
            File.WriteAllText(Path.Combine(tmp, "AGENT.md"), document.Markdown);
            var version = BoardVersions.Hash(tmp);
            var path = Path.Combine(versions, version);
            try { Directory.Move(tmp, path); }
            catch (IOException) when (Directory.Exists(path)) { }
            return (version, BoardDefinition.Load(BoardVersions.Checked(store.Home, key, version)));
        }
        finally { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); }
    }
}

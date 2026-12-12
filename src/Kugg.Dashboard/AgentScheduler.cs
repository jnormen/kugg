using Kugg.Boards;

namespace Kugg.Dashboard;

internal sealed class AgentScheduler(Func<IReadOnlyList<WorkspaceInfo>> workspaces, AgentExecution execution, TimeProvider clock,
    CancellationToken stopping, Action<string> warn)
{
    private readonly Dictionary<string, (CancellationTokenSource Cancel, Task Work)> _live = [];
    private readonly Lock _gate = new();
    private volatile bool _scheduled;
    internal bool KeepAlive { get { lock (_gate) return _scheduled || _live.Count > 0; } }
    internal void KeepScheduled() => _scheduled = true;

    internal async Task ServeAsync()
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                try { Tick(); }
                catch (Exception e) when (e is not OutOfMemoryException) { warn("Agent scheduler: " + e.Message); }
                await Task.Delay(TimeSpan.FromSeconds(10), clock, stopping);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        Task[] running;
        lock (_gate) running = [.. _live.Values.Select(a => a.Work)];
        await Task.WhenAll(running);
    }

    internal void Tick()
    {
        if (!Directory.Exists(AgentStore.Root)) { _scheduled = false; return; }
        using var hold = Workspaces.Exclusive();
        var scheduled = false;
        foreach (var ws in workspaces().Where(w => w.RepositoryError == null))
        {
            var store = new AgentStore(ws);
            foreach (var id in store.Ids())
            {
                try
                {
                    var state = store.State(id);
                    if (state.Next is not { } next) continue;
                    var doc = store.Get(id);
                    if (doc.Revision != state.Revision || doc.Definition.Spec.Schedule is not { Enabled: true } schedule) continue;
                    scheduled = true;
                    var now = clock.GetUtcNow();
                    if (next > now) continue;
                    // Consume this occurrence before dispatch. Skip overlaps and missed minutes after sleep.
                    state = state with { Next = schedule.Next(now) };
                    store.Write(id, state);
                    if (state.Active == null && now - next < TimeSpan.FromMinutes(1)) Start(ws, doc, "schedule");
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                { warn($"Agent {ws.Id}/{id}: {e.Message}"); }
            }
        }
        _scheduled = scheduled;
    }

    // The caller holds Workspaces.Exclusive. Persist the running owner before returning to the UI.
    internal void Start(WorkspaceInfo ws, AgentDocument doc, string trigger)
    {
        var store = new AgentStore(ws);
        var id = doc.Definition.Id;
        var state = store.State(id);
        if (state.Active != null) throw new InvalidOperationException("This agent is already running.");
        var remote = doc.Definition.Spec.Execution == "remote";
        var run = new AgentRun(Guid.NewGuid().ToString("N"), clock.GetUtcNow(), trigger,
            remote ? "queued" : "running", Owner: JobOwner.Current());
        lock (_gate)
        {
            stopping.ThrowIfCancellationRequested();
            store.Write(id, state with { Runs = [run, .. state.Runs.Take(9)] });
            var cancel = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            cancel.CancelAfter(AgentExecution.Limit);
            _live.Add(run.Id, (cancel, Task.Run(() => ExecuteAsync(ws, doc, run, cancel))));
        }
    }

    internal void Stop(AgentRun run)
    {
        lock (_gate)
        {
            if (!_live.TryGetValue(run.Id, out var item))
                throw new InvalidOperationException("Stop this run on the server that started it.");
            item.Cancel.Cancel();
        }
    }

    private async Task ExecuteAsync(WorkspaceInfo ws, AgentDocument doc, AgentRun run, CancellationTokenSource cancel)
    {
        try
        {
            string status, report;
            SkillProposal? proposal = null;
            try
            {
                (report, proposal) = await execution.RunAsync(ws, doc, run.Id, () => Update(run with { Status = "running" }), cancel.Token);
                status = "completed";
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                status = stopping.IsCancellationRequested ? "interrupted" : "stopped";
                report = clock.GetUtcNow() - run.Started >= AgentExecution.Limit ? "Reached the one-hour limit." : "Run cancelled.";
            }
            catch (Exception e) when (e is not OutOfMemoryException) { status = "failed"; report = e.Message; }
            Update(run with { Status = status, Report = report.Length > 32000 ? report[..32000] + "…" : report,
                Ended = clock.GetUtcNow(), Owner = null, Proposal = proposal });
        }
        catch (Exception e) when (e is not OutOfMemoryException) { warn("Could not save agent result: " + e.Message); }
        finally
        {
            lock (_gate) _live.Remove(run.Id);
            cancel.Dispose();
        }

        void Update(AgentRun current)
        {
            using var hold = Workspaces.Exclusive();
            var store = new AgentStore(ws);
            var state = store.State(doc.Definition.Id);
            if (state.Active?.Id != run.Id) return;
            state.Runs[0] = current;
            store.Write(doc.Definition.Id, state);
        }
    }
}

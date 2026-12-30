using Kugg.Dashboard.Features.Improvements;
using Kugg.Dashboard.Features.Skills;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.Dashboard.Features.Agents;

internal sealed class AgentScheduler(Func<IReadOnlyList<WorkspaceInfo>> workspaces, AgentExecution execution, TimeProvider clock,
    CancellationToken stopping, Action<string> warn)
{
    private readonly Dictionary<string, (CancellationTokenSource Cancel, Task Work)> _live = [];
    private readonly Lock _gate = new();
    private volatile bool _scheduled;
    internal bool Running { get { lock (_gate) return _live.Count > 0; } }
    internal bool KeepAlive { get { lock (_gate) return _scheduled || _live.Count > 0; } }
    internal void KeepScheduled() => _scheduled = true;

    internal async Task ServeAsync()
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                try { await TickAsync(); }
                catch (OperationCanceledException) when (stopping.IsCancellationRequested) { break; }
                catch (Exception e) when (e is not OutOfMemoryException) { warn("Agent scheduler: " + e.Message); }
                await Task.Delay(TimeSpan.FromSeconds(10), clock, stopping);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        Task[] running;
        lock (_gate) running = [.. _live.Values.Select(a => a.Work)];
        await Task.WhenAll(running);
    }

    internal async Task TickAsync()
    {
        if (!Directory.Exists(AgentStore.Root)) { _scheduled = false; return; }
        _scheduled = await Workspaces.ExclusiveAsync(CheckSchedules, stopping);
    }

    private bool CheckSchedules()
    {
        var scheduled = false;
        foreach (var ws in workspaces().Where(w => w.RepositoryError == null))
        {
            var store = new AgentStore(ws);
            foreach (var id in store.Ids())
                scheduled |= CheckSchedule(ws, store, id);
        }
        return scheduled;
    }

    private bool CheckSchedule(WorkspaceInfo ws, AgentStore store, string id)
    {
        var enabled = false;
        try
        {
            var state = store.State(id);
            if (state.Next is not { } next) return false;
            var doc = store.Get(id);
            if (doc.Revision != state.Revision || doc.Definition.Spec.Schedule is not { Enabled: true } schedule)
                return false;

            // Keep the scheduler alive even if dispatch fails for this occurrence.
            enabled = true;
            var now = clock.GetUtcNow();
            if (next > now) return true;
            // Consume this occurrence before dispatch. Skip overlaps and missed minutes after sleep.
            store.Write(id, state with { Next = schedule.Next(now) });
            if (state.Active == null && now - next < TimeSpan.FromMinutes(1))
                Start(ws, doc, "schedule", state.ScheduledRunner);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            warn($"Agent {ws.Id}/{id}: {e.Message}");
        }
        return enabled;
    }

    // The caller holds Workspaces.Exclusive. Persist the running owner before returning to the UI.
    internal void Start(WorkspaceInfo ws, AgentDocument doc, string trigger, PersonalTarget? target = null)
    {
        var store = new AgentStore(ws);
        var id = doc.Definition.Id;
        var state = store.State(id);
        if (state.Active != null) throw new InvalidOperationException("This agent is already running.");
        var remote = doc.Definition.Spec.Execution != "local";
        var run = new AgentRun(Guid.NewGuid().ToString("N"), clock.GetUtcNow(), trigger,
            remote ? "queued" : "running", Owner: JobOwner.Current(), UsesRunLock: true);
        lock (_gate)
        {
            stopping.ThrowIfCancellationRequested();
            var lease = store.LockRun(id);
            try
            {
                store.Write(id, state with { Runs = [run, .. state.Runs.Where((previous, index) => index < 9 || previous.Proposal != null)] });
                var cancel = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                cancel.CancelAfter(AgentExecution.Limit);
                _live.Add(run.Id, (cancel, Task.Run(async () =>
                {
                    using (lease) await ExecuteAsync(ws, doc, run, cancel, target);
                })));
            }
            catch
            {
                lease.Dispose();
                throw;
            }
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

    private async Task ExecuteAsync(WorkspaceInfo ws, AgentDocument doc, AgentRun run, CancellationTokenSource cancel, PersonalTarget? target)
    {
        try
        {
            string status, report;
            SkillProposal? proposal = null;
            string? input = null;
            Improvement[]? improvements = null;
            try
            {
                (report, proposal, input, improvements) = await execution.RunAsync(ws, doc, run.Id,
                    running => Update(run with { Status = running ? "running" : "queued" }), cancel.Token, target);
                status = "completed";
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                status = stopping.IsCancellationRequested ? "interrupted" : "stopped";
                report = clock.GetUtcNow() - run.Started >= AgentExecution.Limit ? "Reached the one-hour limit." : "Run cancelled.";
            }
            catch (Exception e) when (e is not OutOfMemoryException) { status = "failed"; report = e.Message; }
            await Update(run with { Status = status, Report = report.Length > 32000 ? report[..32000] + "…" : report,
                Ended = clock.GetUtcNow(), Owner = null, Proposal = proposal, Input = input }, improvements);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { warn("Could not save agent result: " + e.Message); }
        finally
        {
            lock (_gate) _live.Remove(run.Id);
            cancel.Dispose();
        }

        Task Update(AgentRun current, Improvement[]? found = null) => Workspaces.ExclusiveAsync(() =>
        {
            var store = new AgentStore(ws);
            var state = store.State(doc.Definition.Id);
            if (state.Active?.Id != run.Id) return false;
            state.Runs[0] = current;
            if (found != null) new ImprovementStore(ws).Found(found);
            store.Write(doc.Definition.Id, state);
            return true;
        }, CancellationToken.None);
    }
}

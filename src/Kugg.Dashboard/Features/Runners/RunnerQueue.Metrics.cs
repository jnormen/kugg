using System.Diagnostics;
using System.Diagnostics.Metrics;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Observability;

namespace Kugg.Dashboard.Features.Runners;

internal sealed partial class RunnerQueue
{
    // The host owns the callbacks. Never read a repository, reload cards or run matching
    // from the collection thread. In particular, do not call the dashboard Snapshot here.
    internal void Observe(IMeterFactory meters)
    {
        var meter = meters.Create(KuggTelemetry.Name);
        meter.CreateObservableGauge("kugg.runner.online", Online, "{runner}", "Runners polling or recently in contact.");
        meter.CreateObservableGauge("kugg.runner.queue.oldest", Oldest, "s", "Age of the oldest unleased step.");
    }

    internal long Online()
    {
        lock (_gate) return _presence.OnlineCount(_clock.GetUtcNow());
    }

    internal double Oldest()
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            var oldest = now;
            foreach (var item in _waiting)
            {
                if (item.Stopped || item.Done.Task.IsCompleted) continue;
                var since = item.Leased ? item.Expires : item.Offered;
                if (since < oldest) oldest = since;
            }
            return (now - oldest).TotalSeconds;
        }
    }

    private static TagList QueueTags(Waiting item) => new()
    {
        { "kugg.workspace", KuggTelemetry.Label(item.Work.Store.WorkspaceId) },
        { RunnerLimits.BoardTagName, KuggTelemetry.Label(item.Work.Job.Progress.Board) },
        { "kugg.step", KuggTelemetry.Label(item.Work.Step.Id) },
    };
}

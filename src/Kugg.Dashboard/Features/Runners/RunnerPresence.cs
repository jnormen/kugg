using Kugg.Dashboard.Features.Skills;
using Kugg.Features.Runners;

namespace Kugg.Dashboard.Features.Runners;

/// <summary>Tracks runners that have recently polled the queue, for diagnostics and online matching.</summary>
internal sealed class RunnerPresence
{
    private static readonly TimeSpan StaleRunnerWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan OnlineRunnerWindow = TimeSpan.FromMinutes(2);
    internal static bool Recent(DateTimeOffset now, DateTimeOffset seen) => seen >= now - OnlineRunnerWindow;
    private readonly Dictionary<(string Key, bool Team), SeenRunner> _runners = [];

    internal sealed class SeenRunner(string key)
    {
        public string Key { get; } = key;
        public RunnerCall LastCall { get; set; } = new();
        public DateTimeOffset LastSeen { get; set; }
        public int ActivePolls { get; set; }
    }

    public SeenRunner Enter(RunnerCall runner, DateTimeOffset now)
    {
        var key = RunnerMatching.RunnerKey(runner);
        if (!_runners.TryGetValue((key, runner.Team), out var seen))
            _runners[(key, runner.Team)] = seen = new(key);
        seen.LastCall = runner;
        seen.LastSeen = now;
        seen.ActivePolls++;
        Prune(now);
        return seen;
    }

    public static void Leave(SeenRunner seen, DateTimeOffset now)
    {
        seen.ActivePolls = Math.Max(0, seen.ActivePolls - 1);
        seen.LastSeen = now;
    }

    public static void Touch(SeenRunner seen, DateTimeOffset now) => seen.LastSeen = now;

    internal int OnlineCount(DateTimeOffset now) =>
        _runners.Values.Count(runner => runner.ActivePolls > 0 || Recent(now, runner.LastSeen));

    public (List<RunnerInfo> Runners, List<RunnerCall> OnlineCalls) Snapshot(DateTimeOffset now,
        IReadOnlySet<string>? scope = null, string? workspace = null)
    {
        Prune(now);
        var ordered = _runners.Values
            .Where(item => workspace == null || item.LastCall.Allows(workspace))
            .Where(item => scope == null || item.LastCall.AllowedWorkspaces?.Overlaps(scope) == true)
            .Select(runner => (Runner: runner, Online: runner.ActivePolls > 0 || Recent(now, runner.LastSeen)))
            .OrderByDescending(entry => entry.Online)
            .ThenByDescending(entry => entry.Runner.LastSeen)
            .ToList();
        var onlineCalls = ordered.Where(entry => entry.Online).Select(entry => entry.Runner.LastCall).ToList();
        var infos = ordered.Select(entry => BuildInfo(entry.Runner, entry.Online))
            .Select(info => scope == null ? info : info with { Owners = [], Repositories = [] }).ToList();
        return (infos, onlineCalls);
    }

    private void Prune(DateTimeOffset now)
    {
        var stale = now - StaleRunnerWindow;
        foreach (var key in _runners.Where(kv => kv.Value.ActivePolls == 0 && kv.Value.LastSeen < stale).Select(kv => kv.Key).ToList())
            _runners.Remove(key);
    }

    private static RunnerInfo BuildInfo(SeenRunner runner, bool online) => new(
        runner.Key, online, runner.ActivePolls > 0, runner.LastCall.Team, runner.LastCall.CanPublish,
        [.. (runner.LastCall.Clis ?? [])], [.. (runner.LastCall.Owners ?? [])],
        [.. (runner.LastCall.Repositories ?? [])], runner.LastSeen, !runner.LastCall.Team && runner.LastCall.RecoveryKeyId is { Length: 64 },
        runner.LastCall.Capacity is >= 0 ? runner.LastCall.Capacity : null, runner.LastCall.SkillOpt, runner.LastCall.Measurements,
        runner.LastCall.Harnesses);
}

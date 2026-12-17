using Kugg.Boards;
using Kugg.Engine;

namespace Kugg.Dashboard;

internal sealed record RunnerTarget(string Id, string Name);

internal sealed partial class RunnerQueue
{
    // Home contains a local path. Only the machine label and an opaque routing key
    // are useful in the browser. Neither authenticates the runner or the operator.
    private static RunnerTarget Target(RunnerCall call) => Target(RunnerMatching.RunnerKey(call));

    internal bool OwnsGrant(string assignment, string home)
    {
        lock (_gate)
        {
            // A replay after completion is checked against the digest, which includes the bound Home.
            var grant = _waiting.Find(item => item.Id == assignment);
            return grant == null || grant.RunnerId == Target(home).Id;
        }
    }

    private static RunnerTarget Target(string key)
    {
        var id = RunnerLimits.RoutingId(key);
        var separator = key.IndexOf(':');
        var host = separator is > 0 and <= 100 ? key[..separator] : null;
        if (string.IsNullOrWhiteSpace(host) ||
            !host.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_')) host = "Runner";
        return new(id, $"{host} · {id[..6]}");
    }

    internal object DashboardStatus(IReadOnlySet<string>? scope = null)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            var (runners, _) = _presence.Snapshot(now, scope);
            var active = _waiting.Where(w => scope == null || w.Work.Store.WorkspaceId is { } ws && scope.Contains(ws))
                .Where(w => w.Leased && w.Expires > now && !w.Stopped && !w.Done.Task.IsCompleted)
                .Select(w => w.Runner?.Key).OfType<string>().ToLookup(key => key);
            return new
            {
                Runners = runners.Select(info => new
                {
                    Target(info.Runner).Name,
                    info.Team, info.Online, info.Polling, info.LastSeen, info.Clis, info.RecoveryEnabled,
                    Checkouts = info.Repositories.Count, Active = active[info.Runner].Count()
                }).ToList()
            };
        }
    }

    internal IReadOnlyList<RunnerTarget> ResumeTargets(BoardSource board, string reference) =>
        ResumeTargets(board, CardStore.FindCard(board.Repo.Path, board.BoardKey, reference)?.Job);

    internal IReadOnlyList<RunnerTarget> ResumeTargets(BoardSource board, Card? card)
    {
        if (card == null || card.Assignment != null || card.Owner?.IsAlive() == true ||
            !CardAction.Available(card, false).Contains(CardAction.Resume) ||
            !card.BoardVersions.TryGetValue(board.BoardKey, out var version)) return [];
        try
        {
            var snapshot = BoardVersions.Checked(board.Repo.Path, board.BoardKey, version);
            return MatchingTargets(board.Workspace.Id, card, CardRepository.UsesRepository(BoardDefinition.Load(snapshot), card));
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // A missing snapshot must not fall back to a different board version.
            return [];
        }
    }

    internal WorkspaceRepo AttachRepository(WorkspaceInfo workspace, string identity)
    {
        if (!ExternalRunnersOnly || string.IsNullOrWhiteSpace(identity) || identity.Any(char.IsControl)
            || identity.IndexOfAny(['?', '#']) >= 0 || RepoAddress.Identity(identity) != identity
            || !AdvertisesRepository(workspace.Id, identity))
            throw new InvalidOperationException($"Choose an exact repository identity advertised by an online runner for {workspace.Name}.");
        return WorkspaceRepos.AttachRunner(workspace, identity);
    }

    private bool AdvertisesRepository(string workspace, string identity)
    {
        lock (_gate)
            return _presence.Snapshot(_clock.GetUtcNow()).OnlineCalls
                .Any(call => call.Allows(workspace) && call.Repositories?.Contains(identity) == true);
    }

    private IReadOnlyList<RunnerTarget> MatchingTargets(string workspace, Card card, bool usesRepository)
    {
        lock (_gate)
            return [.. _presence.Snapshot(_clock.GetUtcNow()).OnlineCalls
                .Where(call => call.Allows(workspace) && RunnerMatching.MayTake(call, card, usesRepository) && CanTarget(call, card, usesRepository))
                .Select(Target).OrderBy(item => item.Name)];
    }

    private static bool CanTarget(RunnerCall call, Card card, bool usesRepository) =>
        CanRecover(card, call) && !call.Team && !card.TeamRuns && !string.IsNullOrWhiteSpace(card.StartedBy) &&
        !string.IsNullOrWhiteSpace(call.Home) && !string.IsNullOrWhiteSpace(card.Tool) &&
        (!usesRepository || (call.CanPublish && call.Repositories != null && !string.IsNullOrWhiteSpace(card.Repo)
            && !Path.IsPathRooted(card.Repo)));

    internal IStepExecutor ResumeOn(RunnerTarget target) => new TargetedResume(this, target);

    // Per resume, never a global override. The first grant consumes the choice.
    // Later steps and recovery after a lost lease use ordinary queue matching.
    private sealed class TargetedResume(RunnerQueue queue, RunnerTarget target) : IStepExecutor
    {
        private RunnerTarget? _next = target;
        public bool ExternalRunnersOnly => queue.ExternalRunnersOnly;
        public Task<List<MemberReport>> RunAsync(StepWork work, CancellationToken token) =>
            queue.EnqueueAsync(work, Interlocked.Exchange(ref _next, null), token);
        public void RequestCleanup(BranchCleanup cleanup) => queue.RequestCleanup(cleanup);
    }
}

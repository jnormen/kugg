using Kugg.Dashboard.Features.Agents;
using Kugg.Dashboard.Features.Skills;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Harnesses;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Storage;

namespace Kugg.Dashboard.Features.Runners;

internal sealed record RunnerTarget(string Id, string Name);
internal sealed record AgentDispatch(string Name, PersonalTarget? Personal, RunnerOptimization? Optimization, bool SkillScan = false);
internal sealed record AgentMachine(string Id, string Name, IReadOnlyList<string> Clis, bool SkillOpt,
    IReadOnlyList<string> Repositories, bool SkillScan = false);

internal sealed partial class RunnerQueue
{
    // Home contains a local path. Only the machine label and an opaque routing key
    // are useful in the browser. Neither authenticates the runner or the operator.
    internal static RunnerTarget Target(RunnerCall call) => Target(RunnerMatching.RunnerKey(call));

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

    private RunnerCall[] PersonalCalls(string workspace, string? owner)
    {
        lock (_gate)
            return [.. _presence.Snapshot(_clock.GetUtcNow()).OnlineCalls
                .Where(call => call.Allows(workspace) && !call.Team && !string.IsNullOrWhiteSpace(call.Home) &&
                    // Shared servers bind ownership to the verified identity.
                    (owner == null ? call.AllowedWorkspaces == null : call.Owners?.Contains(owner, StringComparer.Ordinal) == true))];
    }

    internal IReadOnlyList<AgentMachine> PersonalMachines(string workspace, string? owner, IReadOnlyList<string>? connected = null) =>
        [.. PersonalCalls(workspace, owner)
            .Select(call => new AgentMachine(Target(call).Id, Target(call).Name, call.Clis ?? [], call.SkillOpt,
                call.SkillOpt && connected != null ? [.. connected.Intersect(call.Repositories ?? [], StringComparer.OrdinalIgnoreCase)] : [], call.SkillScan))
            .OrderBy(m => m.Name)];

    // Never return the runner's other checkouts or its local home path.
    internal object WorkspaceMachines(WorkspaceInfo workspace, string? owner)
    {
        var connected = WorkspaceRepos.Of(workspace).Select(repo => repo.Identity).ToArray();
        var personal = PersonalCalls(workspace.Id, owner).Select(call => new
        {
            Target(call).Id, Target(call).Name, Clis = call.Clis ?? [],
            SignedIn = call.Harnesses?.ToDictionary(h => h.Key, h => h.Value.SignedIn),
            Repositories = connected.Intersect(call.Repositories ?? [], StringComparer.OrdinalIgnoreCase)
        }).OrderBy(m => m.Name);
        return new { personal, External = ExternalRunnersOnly };
    }

    /// <summary>What each online runner's agent CLIs report, in every workspace.</summary>
    internal IReadOnlyList<IReadOnlyDictionary<string, HarnessReport>> HarnessReports()
    {
        lock (_gate)
            return [.. _presence.Snapshot(_clock.GetUtcNow()).OnlineCalls.Select(call => call.Harnesses).OfType<IReadOnlyDictionary<string, HarnessReport>>()];
    }

    internal string[] TeamClis(string workspace)
    {
        lock (_gate)
            return [.. _presence.Snapshot(_clock.GetUtcNow()).OnlineCalls
                .Where(call => call.Team && call.Allows(workspace))
                .SelectMany(call => call.Clis ?? []).Where(AgentCli.IsToolId).Distinct().Order()];
    }

    internal PersonalTarget? BindPersonal(string workspace, AgentSpec spec, string? owner)
    {
        if (spec.Execution != "personal") return null;
        var choices = PersonalMachines(workspace, owner, spec.Repository == null ? null : [spec.Repository])
            .Where(m => m.Clis.Contains(spec.Cli, StringComparer.OrdinalIgnoreCase) && (spec.Runner == null || m.Id == spec.Runner)
                && (spec.Task != "skillopt" || m.Repositories.Count > 0)).ToList();
        return choices.Count switch
        {
            1 => new(choices[0].Id, owner),
            0 => throw new InvalidOperationException($"No matching personal runner online with {spec.Cli}. Check Runners and edit the agent."),
            _ => throw new InvalidOperationException("Several personal runners match. Edit the agent and choose a machine.")
        };
    }

    internal object DashboardStatus(IReadOnlySet<string>? scope = null, string? workspace = null)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (workspace != null && scope != null)
                scope = scope.Where(id => id == workspace).ToHashSet(StringComparer.Ordinal);
            var (runners, online) = _presence.Snapshot(now, scope, workspace);
            var visible = _waiting.Where(item => item.VisibleTo(scope, workspace)).ToList();
            var machines = runners.ToDictionary(r => (Target(r.Runner).Id, r.Team));
            bool Active(Waiting item) => item.HasLease(now) && item.RunnerId != null;
            var active = visible.Where(Active).ToLookup(item => (Id: item.RunnerId!, Team: item.Work.Job.TeamRuns));

            // A busy runner may only pulse after restart. Show its durable grant until
            // the next poll advertises capabilities. Never use a grant to match new work.
            var keys = machines.Keys.Union(active.Select(group => group.Key));
            return new
            {
                Runners = keys.Select(Machine).ToList(),
                Waiting = visible.Where(item => !Active(item))
                    .Select(item => Describe(item, online.Count(call => CanRunAssignment(call, item, item.MatchHint ?? item.Work.Job)))).ToList()
            };

            object Machine((string Id, bool Team) key)
            {
                var info = machines.GetValueOrDefault(key);
                var tasks = active[key].ToList();
                var latest = tasks.MaxBy(item => item.LastContact);
                var seen = info?.LastSeen ?? latest?.LastContact ?? DateTimeOffset.MinValue;
                return new
                {
                    Name = info != null ? Target(info.Runner).Name : latest?.RunnerName ?? "Runner",
                    key.Team, Online = info?.Online ?? RunnerPresence.Recent(now, seen),
                    Polling = info?.Polling ?? false, LastSeen = seen, Clis = info?.Clis ?? [],
                    Measurements = info?.Measurements, SignedIn = info?.Harnesses?.ToDictionary(h => h.Key, h => h.Value.SignedIn), RecoveryEnabled = info?.RecoveryEnabled, Capacity = info?.Capacity, SkillOpt = info?.SkillOpt,
                    Checkouts = scope == null ? info?.Repositories.Count : null,
                    Active = tasks.Count, Tasks = tasks.Select(item => Describe(item, 0)).ToList()
                };
            }
        }

        object Describe(Waiting item, int matching) => new
        {
            TargetBusy = TargetBusy(item, _clock.GetUtcNow()), item.Work.UsesRepository,
            Team = item.Work.Job.TeamRuns, Cli = item.Work.Job.Tool, item.Offered, Matching = matching,
            Agent = item.Agent?.Name, Board = item.Agent == null ? item.Work.Job.Progress.Board : null,
            Card = item.Agent == null ? item.Work.Job.Id : null, Step = item.Agent == null ? item.Work.Step.Name : null
        };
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
            return MatchingTargets(board.Workspace.Id, card, BoardDefinition.Load(snapshot));
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // A missing snapshot must not fall back to a different board version.
            return [];
        }
    }

    internal WorkspaceRepo AttachRepository(WorkspaceInfo workspace, string identity, string? runnerId = null)
    {
        if (!ExternalRunnersOnly || string.IsNullOrWhiteSpace(identity) || identity.Any(char.IsControl)
            || identity.IndexOfAny(['?', '#']) >= 0 || RepoAddress.Identity(identity) != identity
            || !AdvertisesRepository(workspace.Id, identity, runnerId))
            throw new InvalidOperationException($"Choose an exact repository identity advertised by an online runner for {workspace.Name}.");
        return WorkspaceRepos.AttachRunner(workspace, identity);
    }

    private bool AdvertisesRepository(string workspace, string identity, string? runnerId)
    {
        lock (_gate)
            return _presence.Snapshot(_clock.GetUtcNow()).OnlineCalls
                .Any(call => call.Allows(workspace) && call.Repositories?.Contains(identity) == true
                    && (runnerId == null || Target(call).Id == runnerId));
    }

    private IReadOnlyList<RunnerTarget> MatchingTargets(string workspace, Card card, BoardDefinition definition)
    {
        var usesRepository = CardRepository.UsesRepository(definition, card);
        lock (_gate)
            return [.. _presence.Snapshot(_clock.GetUtcNow()).OnlineCalls
                .Where(call => call.Allows(workspace) && RunnerMatching.MayTake(call, card, usesRepository) && CanTarget(call, card, usesRepository)
                    && RunnerMatching.CanRead(call, definition))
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

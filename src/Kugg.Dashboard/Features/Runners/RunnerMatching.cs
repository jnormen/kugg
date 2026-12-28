using Kugg.Domain.Cards;
using Kugg.Features.Actions;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;

namespace Kugg.Dashboard.Features.Runners;

/// <summary>Pure matching, validation and runner-description helpers used by <see cref="RunnerQueue"/>.</summary>
internal static class RunnerMatching
{
    private const int Sha1HexLength = 40;
    private const int Sha256HexLength = 64;

    internal static string RunnerKey(RunnerCall runner) =>
        runner.Home ?? string.Join("|", [runner.Team ? "team" : "own",
            string.Join(",", (runner.Owners ?? []).Order(StringComparer.Ordinal)),
            string.Join(",", (runner.Clis ?? []).Order(StringComparer.OrdinalIgnoreCase)),
            string.Join(",", (runner.Repositories ?? []).Order(StringComparer.OrdinalIgnoreCase))]);

    /// <summary>Which runner a card waits for, in words.</summary>
    internal static string WhichRunner(Card job, bool usesRepository = true)
    {
        var owner = job.StartedBy is { } starter ? $"{starter}'s own" : "anyone's";
        if (job.TeamRuns) owner = "the team's";
        return owner + (job.Tool is { } cli ? $", with {cli}" : "")
            + (job.CleanStartHead != null ? ", with support for restarting from a shared commit (update the runner)" : "")
            + (usesRepository && job.DiscardUnfinishedWork ? ", with support for confirming discarded work (update the runner)" : "")
            + (usesRepository && job.Repo is { } repository ? $" and {string.Join(", ", (job.OtherRepositories ?? []).Select(other => other.Repo).Prepend(repository))}" : "")
            + (usesRepository && job is { LocalWork: not null, WorkPlace: { } place } ? $". The job's work is not pushed yet and is on {place.RunnerName}" : "");
    }

    /// <summary>A computer that is only turned away because its Kugg cannot check the .gitignore.</summary>
    internal static string? NeedsUpdate(IReadOnlyList<RunnerCall> online, Card job) =>
        online.Any(runner => MayTake(runner, job)) ? null
        : online.FirstOrDefault(runner => !runner.ChecksIgnoreFiles && !MayTake(runner, job) && MayTake(runner with { ChecksIgnoreFiles = true }, job)) is { } old
            ? RunnerQueue.Target(old).Name : null;

    /// <summary>An older runner refuses the whole board, so it would fail every step of the card.</summary>
    internal static bool CanRead(RunnerCall runner, BoardDefinition board) => runner.AcceptOptionalOutcomes || !StepActions.RoutesOptionalOutcome(board);

    internal static bool IsValidCommitId(string head) =>
        head.Length is Sha1HexLength or Sha256HexLength && head.All(char.IsAsciiHexDigit);

    internal static bool IsInvalidBranchName(string branch) =>
        branch.StartsWith('-') || branch.Contains("..", StringComparison.Ordinal) || branch.Any(IsInvalidBranchChar);

    private static bool IsInvalidBranchChar(char ch) =>
        char.IsWhiteSpace(ch) || char.IsControl(ch) || ch is '"' or '\'' or '~' or '^' or ':' or '?' or '*' or '[' or '\\';

    /// <summary>The rule for who runs a card, asked every time its step is handed out, also after a
    /// pause or a lost lease: the runner has the card's agent CLI and repository, and it is the
    /// team's runner for a card handed to the team, else a runner of the person who started the card.</summary>
    internal static bool MayTake(RunnerCall runner, Card job, bool usesRepository = true)
    {
        if (SelectTool(runner, job) == null) return false;
        if (usesRepository && (!HasMatchingRepository(runner, job) || !HasUnpushedWork(runner, job))) return false;
        return MatchesOwner(runner, job);
    }

    internal static string? SelectTool(RunnerCall runner, Card job) =>
        runner.Clis?.FirstOrDefault(tool => AgentCli.IsToolId(tool) &&
            (job.Tool == null || string.Equals(tool, job.Tool, StringComparison.OrdinalIgnoreCase)));

    private static bool HasMatchingRepository(RunnerCall runner, Card job) =>
        (runner.ChecksIgnoreFiles || !runner.CanPublish) &&
        (job.CleanStartHead == null || (runner.AcceptCleanStart && runner.CanPublish && runner.Repositories != null)) &&
        (!job.DiscardUnfinishedWork || runner.AcceptDiscard) &&
        (job.OtherRepositories is not { Count: > 0 } || runner.AcceptOtherRepositories && runner.CanPublish) &&
        (HasCheckout(runner, job) || runner.AcceptClone && Addresses(job).All(address => !RepoAddress.IsCheckoutPath(address)));

    private static IEnumerable<string> Addresses(Card job) =>
        (job.OtherRepositories ?? []).Select(other => other.Repo).Prepend(job.Repo).OfType<string>();

    // Nobody else has the commits. An accepted push frees the card for any matching runner again.
    private static bool HasUnpushedWork(RunnerCall runner, Card job) =>
        job is not { LocalWork: not null, WorkPlace: { } place } || RunnerQueue.Target(runner).Id == place.RunnerId;

    /// <summary>True for a runner that can start at once, without cloning.</summary>
    internal static bool HasCheckout(RunnerCall runner, Card job) =>
        runner.Repositories == null || Addresses(job).All(repository => runner.Repositories.Contains(repository, StringComparer.OrdinalIgnoreCase));

    private static bool MatchesOwner(RunnerCall runner, Card job)
    {
        if (job.TeamRuns || runner.Team) return job.TeamRuns && runner.Team;
        return job.StartedBy is not { } starter || (runner.Owners ?? []).Contains(starter, StringComparer.Ordinal);
    }
}

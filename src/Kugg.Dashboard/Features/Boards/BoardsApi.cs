using Microsoft.Extensions.Caching.Memory;
using System.Text.Json;
using Kugg.Dashboard.Features.Guide;
using Kugg.Dashboard.Features.Insights;
using Kugg.Dashboard.Features.Jobs;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Attachments;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Storage;

using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Features.Boards;

/// <summary>The boards the page shows: <c>/api/boards</c>.</summary>
internal sealed class BoardsApi(DashboardContext context, bool runners = false, TimeProvider? clock = null) : IDisposable
{
    private readonly SnapshotCache _snapshots = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    // A reconnect or a delayed broadcast can share the latest response for this
    // scope. Bound clock skew even if no watcher notification has arrived yet.
    public async ValueTask<(int, string, byte[])> SnapshotAsync(long? revision, BoardChanges changes, CancellationToken token)
    {
        while (true)
        {
            var version = changes.CacheVersion;
            var slot = _snapshots.For(version, context.Index.VisibleWorkspaces);
            await slot.Gate.WaitAsync(token);
            try
            {
                if (version != changes.CacheVersion) continue;
                var lifetime = revision == changes.Revision ? TimeSpan.FromSeconds(1) : TimeSpan.FromMilliseconds(500);
                if (slot.Bytes?.TryGetTarget(out var bytes) == true && _clock.GetElapsedTime(slot.Created) < lifetime)
                    return (200, "application/json", bytes);
                var sources = context.Boards().ToList();
                var errors = new Dictionary<string, string>();
                var cards = await BoardIndex.CardsByBoardAsync(sources, errors, token);
                var result = DescribeBoards(changes, sources, errors, cards);
                slot.Created = _clock.GetTimestamp();
                _snapshots.Publish(slot, result.Item3);
                return result;
            }
            finally { slot.Gate.Release(); }
        }
    }

    public (int, string, byte[]) BoardsJson(BoardChanges? changes = null)
    {
        var sources = context.Boards().ToList();
        var errors = new Dictionary<string, string>();
        var cards = BoardIndex.CardsByBoard(sources, errors);
        return DescribeBoards(changes, sources, errors, cards);
    }

    private (int, string, byte[]) DescribeBoards(BoardChanges? changes, List<BoardSource> sources,
        Dictionary<string, string> errors, ILookup<string, StoredCard> cards)
    {
        changes?.ObserveOwners([.. cards.SelectMany(group => group)
            .Select(card => card.Job).Where(job => job.IsWorking).Select(job => job.Owner).OfType<JobOwner>()
            .Where(owner => owner.Pid != Environment.ProcessId && owner.Machine.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            .Distinct().Where(owner => owner.IsAlive())]);
        var archived = BoardIndex.Archived(sources).ToLookup(card => card.BoardId);
        var repos = sources.Select(source => DescribeBoard(source, cards[source.Id], archived[source.Id], errors.GetValueOrDefault(source.Id)));
        return Json(new { Now = DateTimeOffset.Now, Repos = repos, Workspaces = true, Runners = runners });
    }

    private object DescribeBoard(BoardSource source, IEnumerable<StoredCard> cards, IEnumerable<StoredCard> archived, string? readError)
    {
        var repo = source.Repo;
        var definition = BoardIndex.Definition(source, out var definitionError);
        var configurationError = definitionError ?? readError;
        RepoConfig config;
        try { config = readError == null ? RepoConfig.Load(source.Open().ConfigPath) : RepoConfig.Parse(""); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            configurationError ??= e.Message;
            // Only the dashboard's stall indicators use defaults. Running the board still requires valid settings.
            config = RepoConfig.Parse("");
        }
        return new
        {
            source.Id,
            RepositoryId = repo.Id,
            repo.Name,
            WorkspaceId = source.BoardKey,
            // The page names the workspace teamId and teamName, and the board workspaceId and workspaceName.
            TeamId = source.Workspace.Id,
            TeamName = source.Workspace.Name,
            // The repositories a new card on the board can work in.
            Repositories = WorkspaceRepos.Of(source.Workspace).Where(r => r.RunnerOnly ? runners : Directory.Exists(r.Path)).Select(r => new { r.Identity, r.Name }),
            ConfiguredAt = definition != null && File.Exists(Path.Combine(definition.Folder, "board.yaml"))
                ? (DateTime?)File.GetLastWriteTimeUtc(Path.Combine(definition.Folder, "board.yaml")) : null,
            WorkspaceName = definition?.Board.Name ?? source.BoardKey,
            // What the board's row shows when several boards are on the page: its colour, and what it is for.
            definition?.Board.Color,
            RepositoryLocked = source.Workspace.RepositoryRoot != null,
            Purpose = definition == null ? null : GuideApi.Purpose(definition),
            Columns = definition?.Board.Columns,
            StepDefinitions = definition == null ? null : DescribeSteps(definition),
            CardTypes = definition?.CardTypes.Values.Select(type => new { type.Id, type.Name, type.Starter }),
            Start = definition?.Board.Start,
            // The other boards that this board's own routes hand jobs to.
            Handoffs = definition?.Steps.Values.SelectMany(step => step.Routes).Select(route => RouteDefinition.Handoff(route.To)?.Board).OfType<string>().Distinct(),
            ConfigurationError = configurationError,
            Path = context.Index.VisibilityConfigured ? null : repo.Path,
            config.StallWarningSeconds,
            StallTimeoutMinutes = (int)config.StallTimeout.TotalMinutes,
            Jobs = cards.Select(card => DescribeCard(source, card)),
            Archived = archived.Select(card => DescribeCard(source, card, archived: true)),
        };
    }

    private object DescribeCard(BoardSource board, StoredCard card, bool archived = false)
    {
        var job = card.Job;
        var files = JobFiles(card.Store, job.Id);
        var attachments = job.Id.Length > 0 && job.Id == Path.GetFileName(job.Id)
            ? JobAttachments.In(card.Store.JobDirectory(job.Id)).Select(file => new { file.Name, Size = file.Length }).ToList() : [];
        if (card.Source != board) job.Id += "~" + card.Source.BoardKey;
        var live = job.Owner?.IsAlive() == true;
        if (runners && job is { AwaitingRepositoryAt: not null, Stage: Stage.NeedsHuman })
            job.Note = CardRepository.RunnerRepositoryQuestion;
        var actions = archived ? [] : CardAction.Available(job, live);
        if (context.Index.VisibilityConfigured)
        {
            // The browser needs presence, never the credentials of a running step.
            if (job.Assignment is { } grant) job.Assignment = grant with
            {
                LeaseId = grant.LeaseId == null ? null : "active",
                RecoveryKeyId = grant.RecoveryKeyId == null ? null : "enabled"
            };
            if (job.Recovery is { } point) job.Recovery = point with { KeyId = "enabled" };
        }
        var canTakeOver = !archived && CardHandoff.CanTakeOver(job, live);
        return new { Job = job, Live = live, Files = files, Attachments = attachments, Actions = actions, PullRequests = PullRequestInsight.Read([job]),
            Archived = archived, CanTakeOver = canTakeOver, HandoffNote = CardHandoff.Note(job, live),
            UnpushedWork = canTakeOver ? CardHandoff.UnpushedWork(job) : null,
            Quality = QualityMetrics.Measure(job) };
    }

    /// <summary>The job's markdown files, relative to its folder, in reading order (feature, spec,
    /// build, reworks, rounds, decision), each with the tone of its verdict line and when it was
    /// written, for the dashboard.</summary>
    private IReadOnlyList<object> JobFiles(BoardRuntime workspace, string jobId)
    {
        if (jobId.Length == 0 || jobId is "." or ".." || jobId != Path.GetFileName(jobId) || Path.IsPathRooted(jobId))
            return [];
        var directory = workspace.JobDirectory(jobId);
        var root = new DirectoryInfo(directory);
        if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint) || root.Parent!.Attributes.HasFlag(FileAttributes.ReparsePoint))
            return [];
        var files = root.EnumerateFiles("*.md").Concat(root.EnumerateDirectories()
            .Where(d => d.Name is not ("prompts" or JobAttachments.FolderName) && !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .SelectMany(d => d.EnumerateFiles("*.md")));
        return [.. files
            .Where(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .Select(f => (File: f, Relative: Path.GetRelativePath(directory, f.FullName).Replace('\\', '/')))
            .OrderBy(f => ReadingOrder(f.Relative)).ThenBy(f => f.Relative, StringComparer.Ordinal)
            .Select(f => (object)new { Path = f.Relative, Tone = Tone(f.File), Written = new DateTimeOffset(f.File.LastWriteTimeUtc) })];
    }

    private static (int, int) ReadingOrder(string file)
    {
        // A card's visits in the order they happened: visit-10 after visit-9.
        if (file.StartsWith("visit-", StringComparison.Ordinal))
            return (400, int.TryParse(file.Split('/')[0]["visit-".Length..], out var visit) ? visit : 0);
        return file switch
        {
            "feature.md" => (0, 0),
            "spec.md" => (1, 0),
            "pr.md" => (899, 0),
            _ => (800, 0),
        };
    }

    /// <summary>A file's verdict tone, reused across snapshots until its stamp changes or the entry is evicted.</summary>
    private string? Tone(FileInfo file)
    {
        try
        {
            var stamp = (file.LastWriteTimeUtc, file.Length);
            if (_tones.TryGetValue(file.FullName, out CachedTone? known) && known is not null && known.Stamp == stamp)
                return known.Tone;
            var tone = ReportTone.Of(file.FullName);
            _tones.Set(file.FullName, new CachedTone(stamp, tone), new MemoryCacheEntryOptions().SetSize(1));
            return tone;
        }
        catch (IOException)
        {
            // A writer may hold the report exclusively. Leave its verdict uncached for the next poll.
            return null;
        }
    }

    private sealed record CachedTone((DateTime Written, long Length) Stamp, string? Tone);
    private readonly MemoryCache _tones = new(new MemoryCacheOptions { SizeLimit = 4096 });
    public void Dispose() => _tones.Dispose();

    internal static object DescribeSteps(Kugg.Features.Boards.Definitions.BoardDefinition definition) =>
        definition.Steps.ToDictionary(s => s.Key, s => new
        {
            s.Value.Name, s.Value.Marker, s.Value.Disabled, s.Value.Repository,
            Harnesses = s.Value.Agents.Select(a => a.Harness ?? s.Value.Harness).OfType<string>().Distinct(),
            Agents = s.Value.Agents.Select(a => a.Id), Icons = s.Value.Agents.ToDictionary(a => a.Id, a => a.Icon)
        });
}

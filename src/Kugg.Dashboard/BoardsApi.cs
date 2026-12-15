using Microsoft.Extensions.Caching.Memory;
using System.Text.Json;
using Kugg.Boards;

using static Kugg.Dashboard.DashboardHttp;
using Kugg.Engine;

namespace Kugg.Dashboard;

/// <summary>The boards the page shows: <c>/api/boards</c>.</summary>
internal sealed class BoardsApi(DashboardContext context, bool runners = false) : IDisposable
{
    private readonly Lock _snapshotLock = new();
    private long _cachedRevision;
    private byte[]? _cachedSnapshot;

    // Tabs receiving the same broadcast share the serialized snapshot. Opening or reconnecting
    // always reads current state. At most one response below the size cap is retained.
    public (int, string, byte[]) Snapshot(long? revision, BoardChanges changes)
    {
        if (revision == null || revision != changes.Revision) return BoardsJson(changes);
        lock (_snapshotLock)
        {
            if (_cachedRevision == revision && _cachedSnapshot != null)
                return (200, "application/json", _cachedSnapshot);
            var result = BoardsJson(changes);
            _cachedRevision = revision.Value;
            _cachedSnapshot = result.Item3.Length <= 4 * 1024 * 1024 ? result.Item3 : null;
            return result;
        }
    }

    public (int, string, byte[]) BoardsJson(BoardChanges? changes = null)
    {
        var sources = context.Boards().ToList();
        var errors = new Dictionary<string, string>();
        var cards = BoardIndex.CardsByBoard(sources, errors);
        changes?.ObserveOwners([.. cards.SelectMany(group => group)
            .Select(card => card.Job).Where(job => job.IsWorking).Select(job => job.Owner).OfType<JobOwner>()
            .Where(owner => owner.Pid != Environment.ProcessId && owner.Machine.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            .Distinct().Where(owner => owner.IsAlive())]);
        var repos = sources.Select(source => DescribeBoard(source, cards[source.Id], errors.GetValueOrDefault(source.Id)));
        return Json(new { Now = DateTimeOffset.Now, Repos = repos, Workspaces = true, Runners = runners });
    }

    private object DescribeBoard(BoardSource source, IEnumerable<StoredCard> cards, string? readError)
    {
        var repo = source.Repo;
        var definition = BoardIndex.Definition(source, out var definitionError);
        var configurationError = definitionError ?? readError;
        var config = RepoConfig.Load(source.Open().ConfigPath);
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
            Repositories = WorkspaceRepos.Of(source.Workspace).Where(r => Directory.Exists(r.Path)).Select(r => new { r.Identity, r.Name }),
            WorkspaceName = definition?.Board.Name ?? source.BoardKey,
            // What the board's row shows when several boards are on the page: its colour, and what it is for.
            definition?.Board.Color,
            Repository = definition?.Board.Repository ?? BoardDefinition.RepositoryRequired,
            UsesRepository = definition?.Board.UsesRepository ?? true,
            Purpose = definition == null ? null : GuideApi.Purpose(definition),
            Columns = definition?.Board.Columns,
            StepDefinitions = definition == null ? null : DescribeSteps(definition),
            Start = definition?.Board.Start,
            ConfigurationError = configurationError,
            repo.Path,
            config.StallWarningSeconds,
            StallTimeoutMinutes = (int)config.StallTimeout.TotalMinutes,
            Jobs = cards.Select(card => DescribeCard(source, card)),
        };
    }

    private object DescribeCard(BoardSource board, StoredCard card)
    {
        var job = card.Job;
        var files = JobFiles(card.Store, job.Id);
        if (card.Source != board) job.Id += "~" + card.Source.BoardKey;
        var live = job.Owner?.IsAlive() == true;
        if (runners && job is { AwaitingRepositoryAt: not null, Stage: Stage.NeedsHuman })
            job.Note = CardRepository.RunnerRepositoryQuestion;
        var actions = CardAction.Available(job, live);
        return new { Job = job, Live = live, Files = files, Actions = actions, PullRequests = PullRequestInsight.Read([job]),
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
            .Where(d => d.Name != "prompts" && !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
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

    internal static object DescribeSteps(Kugg.Boards.BoardDefinition definition) =>
        definition.Steps.ToDictionary(s => s.Key, s => new
        {
            s.Value.Name, s.Value.Marker, s.Value.Disabled, Agents = s.Value.Agents.Select(a => a.Id), Icons = s.Value.Agents.ToDictionary(a => a.Id, a => a.Icon)
        });
}

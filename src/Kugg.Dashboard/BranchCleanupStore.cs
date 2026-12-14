using System.Text.Json;
using Kugg.Boards;
using Kugg.Engine;

namespace Kugg.Dashboard;

/// <summary>Persistent queue of ended cards on a headless server waiting for a runner with their
/// repository to clean up worktrees and remote branches.</summary>
internal sealed class BranchCleanupStore(string directory, TimeProvider clock)
{
    private readonly List<BranchCleanup> _cleanups = ReadCleanups(directory);
    private readonly Dictionary<Guid, DateTimeOffset> _retryAfter = [];

    public int Count => _cleanups.Count;

    public bool Add(BranchCleanup cleanup)
    {
        if (_cleanups.Any(c => c.CardId == cleanup.CardId && c.Branch == cleanup.Branch && c.SyncOwner == cleanup.SyncOwner
            && c.CardDirectory == cleanup.CardDirectory && SameRepository(c.Repository, cleanup.Repository)))
            return false;
        Directory.CreateDirectory(directory);
        AtomicFile.Write(CleanupPath(cleanup.Id), JsonSerializer.Serialize(cleanup, BoardJson.Options));
        _cleanups.Add(cleanup);
        return true;
    }

    public bool HasAnyFor(RunnerCall runner) => _cleanups.Any(item => IsAvailable(item, runner));

    public List<BranchCleanup> TakeFor(RunnerCall runner)
    {
        var matched = _cleanups.Where(item => IsAvailable(item, runner))
            .Select(item => item with { CardDirectory = null }).ToList();
        var retryAt = clock.GetUtcNow() + TimeSpan.FromMinutes(1);
        foreach (var item in matched) _retryAfter[item.Id] = retryAt;
        return matched;
    }

    public BranchCleanup? Complete(Guid id, CheckoutResult? result)
    {
        if (_cleanups.Find(item => item.Id == id) is not { } item || (item.SyncOwner != null) != result.HasValue) return null;
        File.Delete(CleanupPath(id));
        _cleanups.Remove(item);
        _retryAfter.Remove(id);
        return item;
    }

    private string CleanupPath(Guid id) => Path.Combine(directory, $"{id:N}.json");

    private bool IsAvailable(BranchCleanup item, RunnerCall runner) =>
        _retryAfter.GetValueOrDefault(item.Id) <= clock.GetUtcNow()
        && runner.Repositories?.Any(repo => SameRepository(repo, item.Repository)
            && (item.SyncOwner == null || !runner.Team && runner.CheckoutOwners?.GetValueOrDefault(repo) == item.SyncOwner)) == true;

    private static bool SameRepository(string left, string right) =>
        string.Equals(RepoAddress.Normalize(left), RepoAddress.Normalize(right), StringComparison.OrdinalIgnoreCase);

    private static List<BranchCleanup> ReadCleanups(string folder) => !Directory.Exists(folder) ? [] :
        Directory.EnumerateFiles(folder, "*.json").Select(file => JsonSerializer.Deserialize<BranchCleanup>(
            File.ReadAllText(file), BoardJson.Options) ?? throw new InvalidDataException($"Empty cleanup in {file}.")).ToList();
}

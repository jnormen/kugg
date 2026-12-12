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
        if (_cleanups.Any(c => c.CardId == cleanup.CardId && c.Branch == cleanup.Branch && SameRepository(c.Repository, cleanup.Repository)))
            return false;
        Directory.CreateDirectory(directory);
        AtomicFile.Write(CleanupPath(cleanup.Id), JsonSerializer.Serialize(cleanup, BoardJson.Options));
        _cleanups.Add(cleanup);
        return true;
    }

    public bool HasAnyFor(IReadOnlyList<string>? repositories) =>
        repositories is { Count: > 0 } && _cleanups.Any(item => IsAvailable(item, repositories));

    public List<BranchCleanup> TakeFor(IReadOnlyList<string>? repositories)
    {
        if (repositories is not { Count: > 0 }) return [];
        var matched = _cleanups.Where(item => IsAvailable(item, repositories)).ToList();
        var retryAt = clock.GetUtcNow() + TimeSpan.FromMinutes(1);
        foreach (var item in matched) _retryAfter[item.Id] = retryAt;
        return matched;
    }

    public void Complete(Guid id)
    {
        if (_cleanups.Find(item => item.Id == id) is not { } item) return;
        File.Delete(CleanupPath(id));
        _cleanups.Remove(item);
        _retryAfter.Remove(id);
    }

    private string CleanupPath(Guid id) => Path.Combine(directory, $"{id:N}.json");

    private bool IsAvailable(BranchCleanup item, IReadOnlyList<string> repositories) =>
        _retryAfter.GetValueOrDefault(item.Id) <= clock.GetUtcNow()
        && repositories.Any(repo => SameRepository(repo, item.Repository));

    private static bool SameRepository(string left, string right) =>
        string.Equals(RepoAddress.Normalize(left), RepoAddress.Normalize(right), StringComparison.OrdinalIgnoreCase);

    private static List<BranchCleanup> ReadCleanups(string folder) => !Directory.Exists(folder) ? [] :
        Directory.EnumerateFiles(folder, "*.json").Select(file => JsonSerializer.Deserialize<BranchCleanup>(
            File.ReadAllText(file), BoardJson.Options) ?? throw new InvalidDataException($"Empty cleanup in {file}.")).ToList();
}

using System.Text.Json;
using Kugg.Dashboard.Features.Runners;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;

namespace Kugg.Dashboard.Features.Jobs;

/// <summary>Persistent queue of ended cards on a headless server waiting for a runner with their
/// repository to clean up worktrees and remote branches.</summary>
internal sealed class BranchCleanupStore(string directory, TimeProvider clock)
{
    private readonly List<BranchCleanup> _cleanups = ReadCleanups(directory);
    private readonly Dictionary<Guid, DateTimeOffset> _retryAfter = [];
    private readonly Dictionary<Guid, string?> _recipients = [];

    public int Count => _cleanups.Count;

    internal int CountFor(IReadOnlySet<string>? scope) =>
        scope == null ? Count : _cleanups.Count(item => item.WorkspaceId != null && scope.Contains(item.WorkspaceId));

    public bool Add(BranchCleanup cleanup)
    {
        Validate(cleanup);
        if (_cleanups.Any(c => c.WorkspaceId == cleanup.WorkspaceId && c.CardId == cleanup.CardId && c.Branch == cleanup.Branch
            && c.PendingAssignment == cleanup.PendingAssignment && c.RunnerId == cleanup.RunnerId && c.ThrowAway == cleanup.ThrowAway && c.CardDirectory == cleanup.CardDirectory && SameRepository(c.Repository, cleanup.Repository)))
            return false;
        Directory.CreateDirectory(directory);
        // A pre-upgrade queue entry has an expected head, but no proof the board allowed deletion.
        // Give authorised tips a distinct on-disk field. Older servers will also keep the branch.
        var stored = JsonSerializer.SerializeToNode(cleanup with { ExpectedHead = null }, BoardJson.Options)!;
        if (cleanup.ExpectedHead != null) stored["deletableHead"] = cleanup.ExpectedHead;
        AtomicFile.Write(CleanupPath(cleanup.Id), stored.ToJsonString(BoardJson.Options));
        _cleanups.Add(cleanup);
        return true;
    }

    public bool HasAnyFor(RunnerCall runner) => _cleanups.Any(item => IsAvailable(item, runner));

    public List<BranchCleanup> TakeFor(RunnerCall runner)
    {
        var matched = _cleanups.Where(item => IsAvailable(item, runner))
            .Select(item => item with { CardDirectory = null }).ToList();
        var retryAt = clock.GetUtcNow() + TimeSpan.FromMinutes(1);
        foreach (var item in matched)
        {
            _retryAfter[item.Id] = retryAt;
            _recipients[item.Id] = runner.Home;
        }
        return matched;
    }

    public BranchCleanup? Complete(Guid id, string? home = null)
    {
        if (_cleanups.Find(item => item.Id == id) is not { } item) return null;
        if (home != null && _recipients.GetValueOrDefault(id) != home)
            throw new LeaseLostException("Cleanup belongs to another runner.");
        File.Delete(CleanupPath(id));
        _recipients.Remove(id);
        _cleanups.Remove(item);
        _retryAfter.Remove(id);
        return item;
    }

    private string CleanupPath(Guid id) => Path.Combine(directory, $"{id:N}.json");

    private bool IsAvailable(BranchCleanup item, RunnerCall runner) =>
        (item.RunnerId == null || item.RunnerId == RunnerQueue.Target(runner).Id) &&
        (item.PendingAssignment == null || runner.AcceptPendingCleanup) && runner.Allows(item.WorkspaceId) && _retryAfter.GetValueOrDefault(item.Id) <= clock.GetUtcNow()
        && runner.Repositories?.Any(repo => SameRepository(repo, item.Repository)) == true;

    private static bool SameRepository(string left, string right) =>
        string.Equals(RepoAddress.Normalize(left), RepoAddress.Normalize(right), StringComparison.OrdinalIgnoreCase);

    private static void Validate(BranchCleanup request)
    {
        if (request is not { Repository.Length: > 0, Branch.Length: > 0, CardId.Length: > 0 } ||
            string.IsNullOrWhiteSpace(request.Base))
            throw new InvalidDataException("Invalid cleanup identity.");
        if (request.ExpectedHead is { } head && !RunnerMatching.IsValidCommitId(head))
            throw new InvalidDataException("Invalid cleanup head.");
    }

    private static List<BranchCleanup> ReadCleanups(string folder)
    {
        var requests = new List<BranchCleanup>();
        if (!Directory.Exists(folder)) return requests;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                using var stored = JsonDocument.Parse(File.ReadAllText(file));
                // Pre-upgrade personal pulls shared this queue. Never replay one as a branch deletion.
                if (stored.RootElement.TryGetProperty("syncOwner", out var owner) && owner.ValueKind != JsonValueKind.Null) continue;
                var request = stored.RootElement.Deserialize<BranchCleanup>(BoardJson.Options);
                if (request == null || Path.GetFileNameWithoutExtension(file) != request.Id.ToString("N"))
                    throw new InvalidDataException("Invalid cleanup identity.");
                var head = stored.RootElement.TryGetProperty("deletableHead", out var value) ? value.GetString() : null;
                request = request with { ExpectedHead = head };
                Validate(request);
                requests.Add(request);
            }
            catch (Exception error) when (error is JsonException or IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            {
                Console.Error.WriteLine($"Keeping unreadable cleanup {Path.GetFileName(file)} for inspection ({error.GetType().Name}).");
            }
        }
        return requests;
    }
}

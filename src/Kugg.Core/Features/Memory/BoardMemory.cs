using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.Memory;

/// <summary>A workspace's <c>memory/</c> folder: the decisions its owner wants every future card to follow.</summary>
internal static class BoardMemory
{
    /// <summary>What the owner has decided once, for every agent on this workspace's cards: the
    /// Markdown files in <c>memory/</c>. Read from the checkout, like <c>config.md</c>, so a decision
    /// saved today reaches a card that is already running. Empty when there is none.</summary>
    public static string ForAgents(string repo, string workspace, ISet<string>? promptFiles = null)
    {
        return ForAgents(Notes(BoardFolders.DirectoryFor(repo, workspace)), promptFiles);
    }

    public static string ForAgents(IEnumerable<MemoryNote> decisions, ISet<string>? promptFiles)
    {
        var notes = decisions.Where(note => note.Body.Length > 0).ToList();
        foreach (var note in notes) promptFiles?.Add($"./memory/{note.Id}.md");
        return notes.Count == 0 ? ""
            : "\n\nStanding decisions from the owner. They are settled: apply them, and do not ask about them again.\n\n" + string.Join("\n\n", notes.Select(note => note.Body));
    }

    // A worker can serve concurrent cards with different snapshots of the same board.
    public static IReadOnlyList<MemoryNote> FromAssignment(IReadOnlyList<RunnerFile> files) =>
        files.Where(f => f.Root == RunnerFile.Board && Path.GetDirectoryName(f.Path) == "memory"
            && Path.GetExtension(f.Path).Equals(".md", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Path, StringComparer.Ordinal)
            .Select(f => MemoryNote.Read(Path.GetFileNameWithoutExtension(f.Path),
                System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(f.Content)).TrimStart('\uFEFF'))).ToList();

    /// <summary>The decisions kept in a workspace folder's <c>memory/</c>, in file-name order.</summary>
    public static IReadOnlyList<MemoryNote> Notes(string folder)
    {
        var directory = new DirectoryInfo(Path.Combine(folder, "memory"));
        if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) return [];
        return [.. directory.EnumerateFiles("*.md").Where(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .Select(f => MemoryNote.Read(Path.GetFileNameWithoutExtension(f.Name), BoardDefinition.ReadText(f.FullName)))];
    }

    /// <summary>Keep an answer for future cards: one file in the workspace's <c>memory/</c> with what
    /// was asked and what the owner decided. The owner edits or deletes it like any other file.</summary>
    public static string Remember(string repo, string workspace, Card job, string? question, string answer)
    {
        var folder = Path.Combine(BoardFolders.DirectoryFor(repo, workspace), "memory");
        var name = $"decision-{job.Id.Split('-')[0]}-{job.Workflow?.Visit ?? 0}";
        // A card that came from another board can carry a number this board has used.
        var path = Enumerable.Range(1, 100).Select(n => Path.Combine(folder, n == 1 ? $"{name}.md" : $"{name}-{n}.md")).First(p => !File.Exists(p));
        BoardFolders.CheckTarget(repo, path);
        Directory.CreateDirectory(folder);
        var title = job.Title.ReplaceLineEndings("\n").Split('\n')[0].Trim();
        File.WriteAllText(path, MemoryNote.Compose(job.Id, job.Workflow?.StepName, DateTime.Now, title, question, answer));
        return path;
    }
}

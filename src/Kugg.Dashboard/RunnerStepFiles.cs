using System.Text.Json;
using Kugg.Boards;
using Kugg.Engine;

namespace Kugg.Dashboard;

/// <summary>Bundles step input files for remote runners, saves reported card files safely inside
/// the card folder, and merges reported card state back into the server's store.</summary>
internal static class RunnerStepFiles
{
    public static string PreparedPath(StepWork work, string assignmentId) =>
        Path.Combine(work.Store.StateDirectory, $"publish-{assignmentId}.json");

    public static RunnerCall ReadPrepared(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<RunnerCall>(stream, BoardJson.Options)
            ?? throw new InvalidDataException("Empty prepared report.");
    }

    /// <summary>Take the card as the runner's step has left it: its runs, what each member delivered,
    /// its title and fields. Who keeps the card and where its worktree is on this machine stay the server's.</summary>
    public static void KeepState(StepWork work, Card state, DateTimeOffset? expires = null, DateTimeOffset? lastContact = null)
    {
        if (state.Id != work.Job.Id)
            throw new InvalidDataException($"The state is of card '{state.Id}', not of '{work.Job.Id}'.");
        work.Store.Board.Update(board =>
        {
            var index = board.Jobs.FindIndex(job => job.Id == state.Id);
            if (index < 0) return;
            state.PublishedHead = board.Jobs[index].PublishedHead;
            state.Recovery = board.Jobs[index].Recovery;
            state.RecoveryStatus = board.Jobs[index].RecoveryStatus;
            (state.Owner, state.Worktree, state.Assignment) = (board.Jobs[index].Owner, board.Jobs[index].Worktree, board.Jobs[index].Assignment);
            if (expires != null && state.Assignment != null)
                state.Assignment = state.Assignment with { Expires = expires, LastContact = lastContact };
            board.Jobs[index] = state;
        });
    }

    /// <summary>Write a file the step made into the card's folder, and nowhere else.</summary>
    public static void Save(StepWork work, RunnerFile file)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(work.Store.JobDirectory(work.Job.Id)));
        if (file.Root != RunnerFile.Card)
            throw new InvalidDataException($"A report carries files of the card's folder only: '{file.Root}/{file.Path}'.");
        var path = ConfinedFile.ResolveTarget(root, file.Path)
            ?? throw new InvalidDataException($"'{file.Path}' is outside the card's folder.");
        if (ConfinedFile.IsReservedCardFile(root, path))
            throw new InvalidDataException($"'{file.Path}' is a reserved runner control file.");
        if (file.Deleted)
        {
            DeleteCardFile(root, path);
            return;
        }
        if (Directory.Exists(path)) Directory.Delete(path, recursive: false);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidDataException("Missing parent folder."));
        File.WriteAllBytes(path, Convert.FromBase64String(file.Content));
    }

    private static void DeleteCardFile(string root, string path)
    {
        if (!File.Exists(path)) return;
        File.Delete(path);
        // An absent directory may become a file in this report (including after a retry).
        var workspace = Path.Combine(root, "workspace") + Path.DirectorySeparatorChar;
        for (var parent = Path.GetDirectoryName(path); parent != null && parent.StartsWith(workspace, StringComparison.Ordinal); parent = Path.GetDirectoryName(parent))
        {
            if (Directory.EnumerateFileSystemEntries(parent).Any()) break;
            Directory.Delete(parent);
        }
    }

    /// <summary>Everything the step reads, by what it is and not by where it lies on this machine.</summary>
    public static List<RunnerFile> Bundle(StepWork work, string version)
    {
        var files = new List<RunnerFile>();
        var board = work.Job.Progress.Board;
        // The card's logs stay here: a runner writes its own and hands them in.
        AddFiles(files, RunnerFile.Card, work.Store.JobDirectory(work.Job.Id),
            file => !file.StartsWith("logs/", StringComparison.Ordinal) && file is not (RunnerLimits.LockFileName or CardRunner.StopRequest.FileName or RunnerAuthorization.FileName));
        AddFiles(files, RunnerFile.Version, BoardVersions.FolderOf(work.Store.Home, board, version), _ => true);
        AddFiles(files, RunnerFile.Board, BoardFolders.DirectoryFor(work.Store.Home, board),
            file => file == RunnerLimits.BoardConfigFileName || file.StartsWith("memory/", StringComparison.Ordinal));
        return files;
    }

    private static void AddFiles(List<RunnerFile> files, string root, string folder, Func<string, bool> wanted)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false }).Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(folder, file).Replace('\\', '/');
            if (wanted(relative)) files.Add(new(root, relative, Convert.ToBase64String(File.ReadAllBytes(file))));
        }
    }
}

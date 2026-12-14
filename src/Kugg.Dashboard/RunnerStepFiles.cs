using System.Text.Json;
using Kugg.Boards;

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

    public static void ValidateState(Card current, Card state)
    {
        if (state.Id != current.Id || state.Stage != current.Stage || state.Workflow?.Visit != current.Workflow?.Visit ||
            state.Workflow?.Board != current.Workflow?.Board)
            throw new InvalidDataException("The state does not belong to this card and step visit.");
        // JSON can supply explicit nulls even for non-nullable CLR properties.
        if (state is not { Title: not null, Base: not null, Running: { }, Workflow.Activities: { }, Workflow.Icons: { } } ||
            !ValidRuns(state.Steps) || !ValidEvents(state.Events))
            throw new InvalidDataException("Invalid runner progress.");
    }

    private static bool ValidRuns(IEnumerable<StepRun?>? runs) =>
        runs != null && runs.All(run => run is { Step: not null, Status: not null, Models: not null,
            Skills: not null, Recent: not null, Signals: not null } && run.AttemptId != Guid.Empty &&
            run.Models.All(m => m != null) && run.Skills.All(s => s != null) && run.Recent.All(r => r != null) &&
            run.Signals.All(signal => signal is { Tool: not null }));

    private static bool ValidEvents(IEnumerable<JobEvent?>? events) =>
        events != null && events.All(entry => entry is { Text: not null });

    // Only the fields produced by the step travel back. A snapshot can predate
    // changes to the card's owner, routing, cost limits and recovery information.
    public static void MergeState(Card current, Card state)
    {
        ValidateState(current, state);
        if (string.IsNullOrEmpty(current.Base)) current.Base = state.Base;
        current.Title = state.Title;
        current.Type = state.Type;
        current.CardFields = state.CardFields;
        current.CardFieldsVisit = state.CardFieldsVisit;
        current.MergeCommit = state.MergeCommit;
        current.PullRequest = state.PullRequest;
        current.Progress.Activities = state.Progress.Activities;
        current.Progress.Icons = state.Progress.Icons;
        current.Progress.StepName = state.Progress.StepName;
        current.Running = state.Running;
        current.MergeEvents(state.Events);
        StepDelivery.MergeSteps(current, state.Steps);
    }

    /// <summary>Resolve the target inside the card folder, including on each replay.</summary>
    private static (string Root, string Path) Target(StepWork work, RunnerFile file)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(work.Store.JobDirectory(work.Job.Id)));
        if (file.Root != RunnerFile.Card)
            throw new InvalidDataException($"A report carries files of the card's folder only: '{file.Root}/{file.Path}'.");
        var path = ConfinedFile.ResolveTarget(root, file.Path)
            ?? throw new InvalidDataException($"'{file.Path}' is outside the card's folder.");
        if (ConfinedFile.IsReservedCardFile(root, path))
            throw new InvalidDataException($"'{file.Path}' is a reserved runner control file.");
        return (root, path);
    }

    public static void ValidateFiles(StepWork work, IReadOnlyList<RunnerFile>? files)
    {
        if (files == null) return;
        foreach (var file in files)
        {
            if (file == null || (!file.Deleted && file.Content == null))
                throw new InvalidDataException("Missing runner file or content.");
            Target(work, file);
            if (!file.Deleted && !System.Buffers.Text.Base64.IsValid(file.Content))
                throw new InvalidDataException("Invalid base64 file content.");
        }
    }

    public static void Save(StepWork work, RunnerFile file)
    {
        var (root, path) = Target(work, file);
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

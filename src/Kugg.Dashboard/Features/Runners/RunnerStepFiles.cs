using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Dashboard.Features.Runners;

/// <summary>Bundles step input files for remote runners, saves reported card files safely inside
/// the card folder, and merges reported card state back into the server's store.</summary>
internal static class RunnerStepFiles
{
    public static string PreparedPath(StepWork work, string assignmentId) =>
        CardStore.PreparedPath(work.Store, assignmentId);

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
        if (string.IsNullOrEmpty(current.Base) && RunnerMatching.IsInvalidBranchName(state.Base))
            throw new InvalidDataException("Invalid base branch name.");
    }

    private static bool ValidRuns(IEnumerable<StepRun?>? runs) =>
        runs != null && runs.All(run => run is { Step: not null, Status: not null, Models: not null,
            Skills: not null, Recent: not null, Phases.Count: <= 20, Signals: not null } && run.AttemptId != Guid.Empty &&
            run.Models.All(m => m != null) && run.Skills.All(s => s != null) && run.Recent.All(r => r != null) &&
            run.PhaseStartedMs != null && (run.PhaseStartedMs.Count == 0 || run.PhaseStartedMs.Count == run.Phases.Count) &&
            run.PhaseStartedMs.All(ms => ms is null or >= 0) &&
            run.Phases.All(p => p is { Length: > 0 and <= 80 } && !p.Any(char.IsControl)) &&
            run.Signals.All(signal => signal is { Tool: not null }));

    private static bool ValidEvents(IEnumerable<JobEvent?>? events) =>
        events != null && events.All(entry => entry is { Text: not null });

    // Only the fields produced by the step travel back. A snapshot can predate
    // changes to the card's owner, routing, visit limits and recovery information.
    public static void MergeState(Card current, Card state, bool usesRepository)
    {
        ValidateState(current, state);
        if (usesRepository && string.IsNullOrEmpty(current.Base)) current.Base = state.Base;
        current.Title = state.Title;
        current.Type = state.Type;
        CardTagging.Fill(current, state.Tags);
        current.CardFields = state.CardFields;
        current.CardFieldsVisit = state.CardFieldsVisit;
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
        var budget = new RunnerFileBudget();
        foreach (var file in files)
        {
            budget.Validate(file, report: true);
            Target(work, file);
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
        if (file.Content.Length < 64 * 1024)
        {
            File.WriteAllBytes(path, Convert.FromBase64String(file.Content));
            return;
        }
        // The entire delta has already been validated and journaled. Decode larger
        // entries in chunks, including wrapped base64 from older clients.
        using var output = File.Create(path);
        using var decoder = new FromBase64Transform();
        using var decoded = new CryptoStream(output, decoder, CryptoStreamMode.Write);
        using var text = new StreamWriter(decoded, Encoding.ASCII, 16 * 1024);
        text.Write(file.Content);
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
        var budget = new RunnerFileBudget();
        var board = work.Job.Progress.Board;
        // The card's logs stay here: a runner writes its own and hands them in.
        AddFiles(RunnerFile.Card, work.Store.JobDirectory(work.Job.Id),
            file => !file.StartsWith("logs/", StringComparison.Ordinal) && !ConfinedFile.IsControlName(file));
        AddFiles(RunnerFile.Version, BoardVersions.FolderOf(work.Store.Home, board, version), _ => true);
        AddFiles(RunnerFile.Board, BoardFolders.DirectoryFor(work.Store.Home, board),
            file => file == RunnerLimits.BoardConfigFileName || file.StartsWith("memory/", StringComparison.Ordinal));
        // A subsequent lease compares this list in order to reuse a completed step.
        return [.. files.OrderBy(f => f.Root, StringComparer.Ordinal).ThenBy(f => f.Path, StringComparer.Ordinal)];

        void AddFiles(string root, string folder, Func<string, bool> wanted)
        {
            if (!Directory.Exists(folder)) return;
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            foreach (var file in Directory.EnumerateFiles(folder, "*", options))
            {
                var relative = Path.GetRelativePath(folder, file).Replace('\\', '/');
                if (!wanted(relative)) continue;
                using var stream = File.OpenRead(file);
                files.Add(new(root, relative, budget.Read(stream)));
            }
        }
    }
}

using Kugg.Boards;
using System.Text.RegularExpressions;
using static Kugg.Engine.StepDelivery;

namespace Kugg.Engine;

/// <summary>Optional implementation of a declared read-only member on a delayed self-loop.
/// A worker-owned observer may only repeat that wait, never select another outcome.</summary>
internal static partial class RepeatObservation
{
    internal static string? DirectorySetting => Environment.GetEnvironmentVariable("KUGG_OBSERVER_DIRECTORY");

    [GeneratedRegex(@"\AObservation: ([a-zA-Z0-9._:/-]{1,400}) ([0-9a-f]{64})\z")]
    private static partial Regex FirstLine();

    internal static async Task<MemberReport?> TryAsync(MemberTask task, ProcessRunner runner,
        string? directory, CancellationToken token)
    {
        if (string.IsNullOrEmpty(directory) || !Path.IsPathFullyQualified(directory)
            || task.Member.Observer is not { } name || !BoardDefinition.IsId(name) || name.Length > 64
            || task.Member.PrimarySkillFile == null || !IsReadOnly(task.Member)
            || task.Step.Agents.Count != 1 || task.Job.Feedback.Count != 0
            || task.Member.AllowedTools.Count > 0 && !task.Member.AllowedTools.Contains("Bash", StringComparer.OrdinalIgnoreCase)
            || task.Job.Type == null && task.Definition.TypesToClassify(task.Step).Any()
            || File.Exists(task.Output) || File.Exists(task.Output + ".type") || File.Exists(task.Output + ".title")
            || File.Exists(task.Output + OutcomeExtension)) return null;
        var job = task.Job;
        var entry = job.Events.LastOrDefault(e => e.Delayed || e.Outcome != null);
        if (entry is not { Delayed: true } || entry.Workspace != job.Progress.Board || entry.StepId != task.Step.Id)
            return null;
        var last = job.Steps.LastOrDefault();
        if (last?.WorkspaceRun is not { } run || run.Visit != job.Progress.Visit - 1
            || run.Workspace != job.Progress.Board || run.StepId != task.Step.Id || last.Step != task.Member.Id
            || last.Status != StepStatus.Done || last.Outcome == null
            || !task.Step.Routes.Any(r => r.Outcome == last.Outcome && r.To == task.Step.Id
                && r.DelaySeconds > 0 && r.Approval == null)) return null;
        // Revisit even an unchanged signal periodically. An observation can omit indirect changes.
        if (job.Steps.TakeLast(3).Count(s => s.Tool == "tool") == 3) return null;

        var prior = Path.Combine(Path.GetDirectoryName(task.Visit)!, $"visit-{run.Visit}", task.Member.Id + ReceiptFile);
        var file = name + ".py";
        var approved = Path.Combine(directory, file);
        var supplied = Path.Combine(Path.GetDirectoryName(task.Member.PrimarySkillFile)!, file);
        try
        {
            if (ReadReceipt(prior) is not { Text.Length: > 0 } receipt || receipt.Id != last.Step || receipt.Outcome != last.Outcome)
                return null;
            using var reader = new StringReader(receipt.Text);
            var first = reader.ReadLine();
            if (first == null || first.Length > 490 || FirstLine().Match(first) is not { Success: true } match)
                return null;
            if (Inside(directory, job.Worktree) || Inside(directory, Path.GetDirectoryName(task.Member.PrimarySkillFile))
                || !Identical(approved, supplied) || runner.Locate("python3") is not { } python
                || !Path.IsPathFullyQualified(python) || Inside(python, job.Worktree)
                || OperatingSystem.IsWindows() && !python.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(40));
            var result = await runner.CaptureAsync(python, "-I -B " + file, directory, timeout.Token,
                new Dictionary<string, string> { ["KUGG_OBSERVE_KEY"] = match.Groups[1].Value }, maxCharsPerStream: 128);
            if (!result.Succeeded || result.Error.Length != 0 || result.Output.TrimEnd('\r', '\n') != match.Groups[2].Value)
                return null;
            return new(task.Member.Id, last.Outcome, first + "\nUnchanged observation. Repeating the scheduled wait.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static bool Inside(string path, string? root)
    {
        if (root == null) return false;
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static bool Identical(string approved, string supplied)
    {
        var file = new FileInfo(approved);
        var source = new FileInfo(supplied);
        return file.Exists && file.Directory?.LinkTarget == null && file.LinkTarget == null && file.Length is > 0 and <= 65536
            && source.Exists && source.LinkTarget == null && source.Length == file.Length
            && File.ReadAllBytes(approved).AsSpan().SequenceEqual(File.ReadAllBytes(supplied));
    }
}

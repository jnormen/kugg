using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Actions;
using Kugg.Infrastructure.Processes;
using System.Text.RegularExpressions;
using static Kugg.Features.CardExecution.StepDelivery;

namespace Kugg.Features.CardExecution;

/// <summary>Optional implementation of a declared read-only member on a delayed self-loop.
/// A worker-owned observer may only repeat that wait, never select another outcome.</summary>
internal static partial class RepeatObservation
{
    internal static string? DirectorySetting => Environment.GetEnvironmentVariable("KUGG_OBSERVER_DIRECTORY");

    [GeneratedRegex(@"\AObservation: ([a-zA-Z0-9._:/-]{1,400}) ([0-9a-f]{64})\z")]
    private static partial Regex FirstLine();

    internal sealed record Observation(MemberReport Report, ScriptUsage Script, ProcessUsage? Resources);

    internal static async Task<Observation?> TryAsync(MemberTask task, ProcessRunner runner,
        string? directory, CancellationToken token)
    {
        if (string.IsNullOrEmpty(directory) || !Path.IsPathFullyQualified(directory)
            || task.Member.Observer is not { } name || !BoardDefinition.IsId(name) || name.Length > 64
            || task.Member.PrimarySkillFile is not { } skill || !CanObserve(task)
            || PreviousWait(task) is not { } last) return null;
        var file = name + ".py";
        try
        {
            var first = ObservationLine(task, last);
            if (first == null || FirstLine().Match(first) is not { Success: true } match) return null;
            if (ObserverPython(runner, directory, file, Path.GetDirectoryName(skill)!, task.Job.Worktree, out var version)
                is not { } python) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(40));
            ProcessUsage? resources = null;
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var result = await runner.CaptureAsync(python, "-I -B " + file, directory, timeout.Token,
                new Dictionary<string, string> { ["KUGG_OBSERVE_KEY"] = match.Groups[1].Value }, maxCharsPerStream: 128,
                unset: AgentCli.PrivateVariables(), measured: value => resources = value);
            var elapsed = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (!result.Succeeded || result.Error.Length != 0 || result.Output.TrimEnd('\r', '\n') != match.Groups[2].Value)
                return null;
            return new(new(task.Member.Id, last.Outcome!, first + "\nUnchanged observation. Repeating the scheduled wait."),
                new("observer", file, 1, 1, 0, 1, elapsed, null, 1, result.Output.Length, version), resources);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static bool CanObserve(MemberTask task)
    {
        if (!IsReadOnly(task.Member) || task.Step.Agents.Count != 1 || task.Job.Feedback.Count != 0) return false;
        if (task.Member.AllowedTools.Count > 0 && !task.Member.AllowedTools.Contains("Bash", StringComparer.OrdinalIgnoreCase))
            return false;
        if (task.Job.Type == null && task.Definition.TypesToClassify(task.Step).Any()) return false;
        return !File.Exists(task.Output) && !File.Exists(task.Output + ".type") &&
            !File.Exists(task.Output + ".title") && !File.Exists(task.Output + OutcomeExtension);
    }

    private static StepRun? PreviousWait(MemberTask task)
    {
        var job = task.Job;
        var entry = job.Events.LastOrDefault(e => e.Delayed || e.Outcome != null);
        if (entry is not { Delayed: true } || entry.Workspace != job.Progress.Board || entry.StepId != task.Step.Id)
            return null;
        var last = job.Steps.LastOrDefault();
        if (last?.WorkspaceRun is not { } run || run.Visit != job.Progress.Visit - 1
            || run.Workspace != job.Progress.Board || run.StepId != task.Step.Id || last.Step != task.Member.Id
            || last.Status != StepStatus.Done || last.Outcome == null) return null;
        if (!task.Step.Routes.Any(r => r.Outcome == last.Outcome && r.To == task.Step.Id
            && r.DelaySeconds > 0 && r.Approval == null)) return null;
        // Revisit even an unchanged signal periodically. An observation can omit indirect changes.
        return job.Steps.TakeLast(3).Count(s => s.Tool == "tool") == 3 ? null : last;
    }

    private static string? ObservationLine(MemberTask task, StepRun last)
    {
        var prior = Path.Combine(Path.GetDirectoryName(task.Visit)!, $"visit-{last.WorkspaceRun!.Visit}", task.Member.Id + ReceiptFile);
        var receipt = ReadReceipt(prior);
        if (receipt is not { Text.Length: > 0 } || receipt.Id != last.Step || receipt.Outcome != last.Outcome) return null;
        using var reader = new StringReader(receipt.Text);
        return reader.ReadLine() is { Length: <= 490 } line ? line : null;
    }

    private static string? ObserverPython(ProcessRunner runner, string directory, string file, string skill, string? worktree, out string? version)
    {
        version = null;
        if (Inside(directory, worktree) || Inside(directory, skill)
            || !Identical(Path.Combine(directory, file), Path.Combine(skill, file), out version)) return null;
        var python = runner.Locate("python3");
        if (python == null || !Path.IsPathFullyQualified(python) || Inside(python, worktree)
            || OperatingSystem.IsWindows() && !python.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        return python;
    }

    private static bool Inside(string path, string? root)
    {
        if (root == null) return false;
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static bool Identical(string approved, string supplied, out string? version)
    {
        version = null;
        var file = new FileInfo(approved);
        var source = new FileInfo(supplied);
        if (!(file.Exists && file.Directory?.LinkTarget == null && file.LinkTarget == null && file.Length is > 0 and <= 65536
            && source.Exists && source.LinkTarget == null && source.Length == file.Length)) return false;
        var bytes = File.ReadAllBytes(approved);
        if (!bytes.AsSpan().SequenceEqual(File.ReadAllBytes(supplied))) return false;
        version = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..16];
        return true;
    }
}

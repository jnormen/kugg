using System.Security.Cryptography;
using Kugg.Domain.Cards;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Runners;

/// <summary>Fingerprints a card's folder and builds the delta of files created, changed or removed
/// during a remote runner step.</summary>
internal static class RunnerFileTransfer
{
    internal static Dictionary<string, string> Fingerprints(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
        };
        var hashes = new Dictionary<string, string>();
        foreach (var file in Directory.EnumerateFiles(folder, "*", options))
        {
            if (ConfinedFile.IsReservedCardFile(folder, file)) continue;
            if (hashes.Count == RunnerLimits.MaxFiles)
                throw new InvalidDataException($"Card folder exceeds the limit of {RunnerLimits.MaxFiles} files.");
            hashes.Add(file, Fingerprint(file));
        }
        return hashes;
    }

    /// <summary>The files in the card's folder that the step wrote or changed.</summary>
    internal static List<RunnerFile> Changed(string folder, Dictionary<string, string> before)
    {
        var files = new List<RunnerFile>();
        var budget = new RunnerFileBudget();
        var current = Fingerprints(folder);
        foreach (var removed in before.Keys.Except(current.Keys))
        {
            budget.Charge(0);
            files.Add(new(RunnerFile.Card, RelativePath(folder, removed), "", Deleted: true));
        }
        foreach (var (file, hash) in current
                     .OrderBy(entry => RelativePath(folder, entry.Key).StartsWith("logs/", StringComparison.Ordinal))
                     .ThenBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (before.TryGetValue(file, out var known) && known == hash) continue;
            if (TryReadTransferFile(folder, file, budget) is { } transfer)
                files.Add(transfer);
        }
        return files;
    }

    private static RunnerFile? TryReadTransferFile(string folder, string file, RunnerFileBudget budget)
    {
        var relative = RelativePath(folder, file);
        using var stream = File.OpenRead(file);
        if (relative.StartsWith("logs/", StringComparison.Ordinal) && !budget.Fits(stream.Length)) return null;
        if (stream.Length > RunnerLimits.MaxFileBytes)
        {
            if (relative.StartsWith("logs/", StringComparison.Ordinal)) return null;
            throw new InvalidDataException($"Cannot transfer {relative}: it exceeds the {RunnerLimits.MaxFileBytes}-byte file limit.");
        }
        return new(RunnerFile.Card, relative, budget.Read(stream));
    }

    private static string Fingerprint(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string RelativePath(string folder, string file) =>
        Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/');
}

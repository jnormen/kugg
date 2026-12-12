using System.Security.Cryptography;

namespace Kugg.Engine;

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
        return Directory.EnumerateFiles(folder, "*", options)
            .Where(IsTransferableFile)
            .ToDictionary(file => file, Fingerprint);
    }

    /// <summary>The files in the card's folder that the step wrote or changed.</summary>
    internal static List<RunnerFile> Changed(string folder, Dictionary<string, string> before)
    {
        var files = new List<RunnerFile>();
        var current = Fingerprints(folder);
        foreach (var removed in before.Keys.Except(current.Keys))
            files.Add(new(RunnerFile.Card, RelativePath(folder, removed), "", Deleted: true));
        foreach (var (file, hash) in current.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (before.TryGetValue(file, out var known) && known == hash) continue;
            if (TryReadTransferFile(folder, file) is { } transfer)
                files.Add(transfer);
        }
        return files;
    }

    private static RunnerFile? TryReadTransferFile(string folder, string file)
    {
        var relative = RelativePath(folder, file);
        if (new FileInfo(file).Length > RunnerLimits.MaxFileBytes)
        {
            if (relative.StartsWith("logs/", StringComparison.Ordinal)) return null;
            throw new InvalidDataException($"Cannot transfer {relative}: it exceeds the {RunnerLimits.MaxFileBytes}-byte file limit.");
        }
        return new(RunnerFile.Card, relative, Convert.ToBase64String(File.ReadAllBytes(file)));
    }

    private static string Fingerprint(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string RelativePath(string folder, string file) =>
        Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/');

    private static bool IsTransferableFile(string file) =>
        Path.GetFileName(file) is not (RunnerLimits.LockFileName or CardRunner.StopRequest.FileName or RunnerAuthorization.FileName);
}

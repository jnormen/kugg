using System.Security.Cryptography;
using Kugg.Features.Actions;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Home;

namespace Kugg.Cli.Features.Mcp;

internal enum LauncherMode
{
    Install,  // Explicit setup backs up unknown files before replacing them.
    FirstRun, // Also install missing clients, preserving edits.
    Refresh,  // Only update installed clients.
    Check     // Inspect installed clients without writing.
}

internal static class FactoryLauncher
{
    private const string Launcher = "SKILL.md";
    private const string Guide = "GUIDE.md";
    private const string Receipt = ".kugg-sha256";

    private sealed record Update(string Path, byte[] Content, bool Changed, bool Unrecognized);

    internal static bool IsInstalled(string home, AgentClient client) =>
        SkillTargets(home).Where(target => target.Client == client).All(target => File.Exists(Path.Combine(target.Dir, Launcher)));

    /// <summary>Without <paramref name="clients"/> every client is included.</summary>
    internal static IReadOnlyList<SetupEntryResult> Apply(string home, LauncherMode mode, IReadOnlyList<AgentClient>? clients = null)
    {
        var files = KuggSkills.FilesFor("factory");
        var results = new List<SetupEntryResult>();
        foreach (var (client, name, dir) in SkillTargets(home))
        {
            if (clients?.Contains(client) == false) continue;
            if (mode is LauncherMode.Refresh or LauncherMode.Check && !File.Exists(Path.Combine(dir, Launcher))) continue;
            try
            {
                // Inspect every file before changing the guide or launcher.
                var pending = files.Select(file => InspectSkillFile(home, dir, file)).ToArray();
                results.Add(ApplyToClient(name, dir, pending, mode));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                results.Add(new(name, false, ex.Message));
            }
        }
        return results;
    }

    /// <summary>Delete the installed files unless one of them holds instructions Kugg did not write.</summary>
    internal static IReadOnlyList<SetupEntryResult> Remove(string home, IReadOnlyList<AgentClient> clients)
    {
        var files = KuggSkills.FilesFor("factory");
        var results = new List<SetupEntryResult>();
        foreach (var (client, name, dir) in SkillTargets(home))
        {
            if (!clients.Contains(client) || !File.Exists(Path.Combine(dir, Launcher))) continue;
            try
            {
                var installed = files.Select(file => InspectSkillFile(home, dir, file)).ToArray();
                if (installed.FirstOrDefault(file => file.Unrecognized) is { } edited)
                {
                    results.Add(new(name, false, $"Kept locally edited {edited.Path}. Delete {dir} by hand to remove /factory."));
                    continue;
                }
                foreach (var file in installed)
                {
                    File.Delete(file.Path);
                    File.Delete(file.Path + Receipt);
                }
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
                results.Add(new(name, true, $"Removed /factory from {dir}."));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                results.Add(new(name, false, ex.Message));
            }
        }
        return results;
    }

    private static SetupEntryResult ApplyToClient(string name, string dir, Update[] pending, LauncherMode mode)
    {
        var unknown = pending.Where(file => file.Unrecognized).ToArray();
        if (unknown.Length > 0 && !CanReplaceUnknown(dir, mode))
            return new(name, false, $"Kept unrecognized or locally edited {unknown[0].Path}. Run 'kugg init' to back it up and replace it.");

        if (mode == LauncherMode.Check)
            return pending.FirstOrDefault(file => file.Changed) is { } update
                ? new(name, false, $"Update available for {update.Path}.")
                : new(name, true, dir);

        var detail = dir;
        foreach (var file in unknown)
        {
            var backup = $"{file.Path}.{Guid.NewGuid():N}.bak";
            File.Copy(file.Path, backup);
            detail += $" (previous file saved as {backup})";
        }
        foreach (var file in pending) InstallSkillFile(file);
        return new(name, true, detail);
    }

    private static bool CanReplaceUnknown(string dir, LauncherMode mode) => mode switch
    {
        LauncherMode.Install => true,
        LauncherMode.Check => false,
        _ => HasLegacyLauncher(dir)
    };

    // Older installs sometimes wrote a guide receipt alone. Only migrate such installations
    // with an intact guide, and keep a backup because we cannot prove the launcher is original.
    private static bool HasLegacyLauncher(string targetDir)
    {
        var guide = Path.Combine(targetDir, Guide);
        return !File.Exists(Path.Combine(targetDir, Launcher + Receipt)) &&
            File.Exists(guide) && File.Exists(guide + Receipt) &&
            ManagedFile(guide + Receipt, File.ReadAllBytes(guide));
    }

    private static Update InspectSkillFile(
        string home, string targetDir, PackagedSkillFile file)
    {
        var relative = file.RelativePath.StartsWith("factory/", StringComparison.OrdinalIgnoreCase)
            ? file.RelativePath["factory/".Length..] : file.RelativePath;
        var path = Path.Combine(targetDir, relative.Replace('/', Path.DirectorySeparatorChar));
        BoardFolders.CheckTarget(home, path);
        BoardFolders.CheckTarget(home, path + Receipt);
        var installed = File.Exists(path) ? File.ReadAllBytes(path) : null;
        var changed = installed == null || !file.Content.AsSpan().SequenceEqual(installed);
        var unrecognized = changed && installed != null && !ManagedFile(path + Receipt, installed);
        return new(path, file.Content, changed, unrecognized);
    }

    private static void InstallSkillFile(Update file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file.Path)!);
        if (file.Changed) AtomicFile.Write(file.Path, stream => stream.Write(file.Content));
        var marker = file.Path + Receipt;
        var digest = Convert.ToHexStringLower(SHA256.HashData(file.Content));
        if (!File.Exists(marker) || File.ReadAllText(marker) != digest)
            AtomicFile.Write(marker, digest);
    }

    // Before install receipts, only known unmodified releases are safe to refresh.
    private static bool ManagedFile(string marker, byte[] installed)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(installed));
        if (File.Exists(marker)) return File.ReadAllText(marker) == hash;
        return hash is "65027e82468117dccad717aa27dd3cad7b3d1b0f83b39cffc22039c93592fc81"
            or "73c671fc4793f26b74be02ca47398538b297f07e3e440036a65a87ac140f8f8d"
            or "61370bc6e9ea22061e3f4d3874629aec5937ca1b855bb85f7cb4477f317fe17d"
            or "c7c0fa32a32954a3a074bc6934466facdbe254ed41d67416c73fe653d0b26452"
            or "24b2c94485dc8a2a2646b4281b892b7343ca77fbdccd25fcc8a9617c7e3c68bf"
            or "f6714e9bde14c493f8ca698e13c07bafc344854a1a9219a97271a09bc63fe127";
    }

    // Codex also reads the shared .agents folder.
    private static (AgentClient Client, string Name, string Dir)[] SkillTargets(string home) =>
    [
        (AgentClient.Claude, "Claude skill", Path.Combine(home, ".claude", "skills", "factory")),
        (AgentClient.Copilot, "Copilot skill", Path.Combine(home, ".copilot", "skills", "factory")),
        (AgentClient.Codex, "Codex skill", Path.Combine(home, ".codex", "skills", "factory")),
        (AgentClient.Codex, "Agents skill", Path.Combine(home, ".agents", "skills", "factory")),
    ];
}

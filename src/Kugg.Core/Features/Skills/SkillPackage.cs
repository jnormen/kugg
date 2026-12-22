using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.Skills;

/// <summary>Track the last package offered, never the contents of an owner's edited copy.</summary>
internal sealed class SkillPackage
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, NewLine = "\n" };
    internal static readonly SkillPackage Global = new(KuggSkills.Defaults(), KuggSkills.CompatibilityFiles());

    private const string Receipt = ".kugg-package.json";
    private readonly Dictionary<string, byte[]> _files;
    private readonly Dictionary<string, byte[]> _retired;
    private readonly string _manifest;

    internal SkillPackage(IEnumerable<PackagedSkillFile> files, IEnumerable<PackagedSkillFile>? retired = null)
    {
        _retired = (retired ?? []).ToDictionary(f => f.RelativePath, f => f.Content, StringComparer.Ordinal);
        _files = files.OrderBy(f => f.RelativePath, StringComparer.Ordinal)
            .ToDictionary(f => f.RelativePath, f => f.Content, StringComparer.OrdinalIgnoreCase);
        _manifest = JsonSerializer.Serialize(_files.ToDictionary(f => f.Key, f => Hash(f.Value)), Json);
    }

    private bool MissingFiles(string root) => _files.Keys.Any(name => !File.Exists(Path.Combine(root, name)));

    // Older template imports installed the entire package. Partial trees without a
    // receipt are owner files, including copies saved after the migration.
    internal bool HasWorkspacePackage(string root) =>
        File.Exists(Path.Combine(root, Receipt)) || Directory.Exists(root) && !MissingFiles(root);

    // Operate on the private staging tree. Never split a local skill from its helpers,
    // or expose a different, customized global version underneath a workspace copy.
    internal void RemoveWorkspacePackage(string root, string shared)
    {
        var receipt = Target(root, Receipt);
        var previous = File.Exists(receipt) ? ReadHashes(receipt) : [];
        var globals = SkillCatalog.ReadRoot(shared, SkillCatalog.GlobalScope).ToDictionary(s => s.Id);
        RetireOriginals(root, previous, globals);
        foreach (var entry in SkillCatalog.ReadRoot(root, SkillCatalog.WorkspaceScope))
        {
            if (!globals.TryGetValue(entry.Id, out var original)) continue;
            var prefix = entry.Id + "/";
            var files = _files.Where(pair => pair.Key.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            if (files.Length == 0 || !Matches(entry.Directory, prefix, files, previous)
                || !Matches(original.Directory, prefix, files, [])) continue;
            Directory.Delete(entry.Directory, recursive: true);
            if (entry.Folder != null)
            {
                var group = Path.Combine(root, entry.Folder);
                if (!Directory.EnumerateFileSystemEntries(group).Any()) Directory.Delete(group);
            }
        }
        File.Delete(receipt);
        if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
    }

    private static bool Matches(string folder, string prefix, KeyValuePair<string, byte[]>[] files,
        Dictionary<string, string> previous)
    {
        if (!Directory.Exists(folder)) return false;
        var expected = files.ToDictionary(f => f.Key[prefix.Length..], f => f.Value, StringComparer.Ordinal);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new(folder));
        while (pending.TryPop(out var dir))
        {
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            foreach (var item in dir.EnumerateFileSystemInfos())
            {
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
                var path = Path.GetRelativePath(folder, item.FullName).Replace('\\', '/');
                if (item is DirectoryInfo child)
                {
                    if (!files.Any(f => f.Key.StartsWith(prefix + path + "/", StringComparison.Ordinal))) return false;
                    pending.Push(child);
                    continue;
                }
                if (!expected.Remove(path, out var packaged)) return false;
                var bytes = File.ReadAllBytes(item.FullName);
                if (!bytes.AsSpan().SequenceEqual(packaged) && Hash(bytes) != previous.GetValueOrDefault(prefix + path))
                    return false;
            }
        }
        return expected.Count == 0;
    }

    internal bool NeedsUpdate(string root)
    {
        var path = Target(root, Receipt);
        return !File.Exists(path) || File.ReadAllText(path) != _manifest || MissingFiles(root);
    }

    internal void Sync(string root)
    {
        var receipt = Target(root, Receipt);
        var legacy = !File.Exists(receipt);
        var previous = legacy ? LegacyHashes() : ReadHashes(receipt);
        foreach (var (name, content) in _files)
            Install(Target(root, name), content, previous.GetValueOrDefault(name), legacy);
        if (!legacy)
        {
            RetireOriginals(root, previous);
            foreach (var (name, hash) in previous)
            {
                if (_files.ContainsKey(name) || _retired.ContainsKey(name)) continue;
                var path = Target(root, name);
                if (File.Exists(path) && Hash(File.ReadAllBytes(path)) == hash) File.Delete(path);
            }
        }
        Directory.CreateDirectory(root);
        AtomicFile.Write(receipt, _manifest);
    }

    // A changed guide, extra file or missing receipt makes the entire folder
    // owner-managed. Its original instructions must stay with it.
    private void RetireOriginals(string root, Dictionary<string, string> previous,
        Dictionary<string, SkillEntry>? shared = null)
    {
        foreach (var group in _retired.GroupBy(f => f.Key[..f.Key.LastIndexOf('/')]))
        {
            if (shared != null && shared.TryGetValue(group.Key, out var global)
                && !Matches(global.Directory, group.Key + "/", group.ToArray(), [])) continue;
            var folder = Target(root, group.Key);
            if (group.All(f => previous.ContainsKey(f.Key)) && Matches(folder, group.Key + "/", group.ToArray(), previous))
                Directory.Delete(folder, recursive: true);
        }
    }

    private static string Target(string root, string name)
    {
        if (!WorkspaceResources.IsRelativePath(name)) throw new InvalidDataException($"Invalid package path '{name}'.");
        var path = Path.Combine(root, name);
        BoardFolders.CheckTarget(Path.GetDirectoryName(root)!, path);
        return path;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void Install(string path, byte[] content, string? expected, bool legacy)
    {
        var exists = File.Exists(path);
        if (exists)
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.AsSpan().SequenceEqual(content)) return;
            if (legacy && Path.GetExtension(path) is ".md" or ".py")
            {
                // A Windows checkout and a Linux release may use different line endings.
                bytes = WithLf(bytes);
                expected ??= Hash(WithLf(content));
            }
            if (Hash(bytes) != expected) return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFile.Write(path, stream => stream.Write(content), overwrite: exists);
    }

    // Map bytes one-to-one so only CRLF pairs change, even for an unknown file encoding.
    private static byte[] WithLf(byte[] bytes) =>
        Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(bytes).Replace("\r\n", "\n"));

    private static Dictionary<string, string> ReadHashes(string path)
    {
        try
        {
            var hashes = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
            if (hashes == null || hashes.Any(f => !f.Key.Contains('/') || !WorkspaceResources.IsRelativePath(f.Key)
                    || f.Value is not { Length: 64 } || !f.Value.All(char.IsAsciiHexDigit)))
                throw new InvalidDataException($"Invalid skill package receipt '{path}'.");
            return hashes;
        }
        catch (JsonException e) { throw new InvalidDataException($"Invalid skill package receipt '{path}'.", e); }
    }

    // Only files changed since the last pre-receipt release (5a15121), hashed with LF endings.
    private static Dictionary<string, string> LegacyHashes()
    {
        using var stream = typeof(SkillPackage).Assembly.GetManifestResourceStream("LegacySkills.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }
}

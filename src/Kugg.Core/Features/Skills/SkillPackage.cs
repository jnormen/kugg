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
    internal static readonly SkillPackage Global = new(KuggSkills.GlobalFiles());
    internal static readonly SkillPackage Workspace = new(KuggSkills.GlobalFiles().Concat(KuggSkills.WorkspaceFiles()));

    private const string Receipt = ".kugg-package.json";
    private readonly Dictionary<string, byte[]> _files;
    private readonly string _manifest;

    internal SkillPackage(IEnumerable<PackagedSkillFile> files)
    {
        _files = files.OrderBy(f => f.RelativePath, StringComparer.Ordinal)
            .ToDictionary(f => f.RelativePath, f => f.Content, StringComparer.OrdinalIgnoreCase);
        _manifest = JsonSerializer.Serialize(_files.ToDictionary(f => f.Key, f => Hash(f.Value)), Json);
    }

    internal bool MissingFiles(string root) => _files.Keys.Any(name => !File.Exists(Path.Combine(root, name)));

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
            foreach (var (name, hash) in previous)
            {
                if (_files.ContainsKey(name)) continue;
                var path = Target(root, name);
                if (File.Exists(path) && Hash(File.ReadAllBytes(path)) == hash) File.Delete(path);
            }
        Directory.CreateDirectory(root);
        AtomicFile.Write(receipt, _manifest);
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

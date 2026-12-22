using System.Text;
using System.Text.RegularExpressions;

namespace Kugg.Features.Skills;

/// <summary>One file of a skill built into Kugg.</summary>
/// <param name="RelativePath">Below the skills root, starting with the skill's folder and with
/// <c>/</c> between the segments: <c>review/observability-review/signal-bars.md</c>.</param>
internal sealed record PackagedSkillFile(string RelativePath, byte[] Content);

/// <summary>The skills built into Kugg.Core: global factory skills (<c>global/</c>), default workspace
/// guidelines (<c>workspace/</c>) and the <c>/factory</c> chat skill (<c>chat/</c>).</summary>
internal static class KuggSkills
{
    private const string ResourcePrefix = "KuggSkills/";

    /// <summary>Where an agent CLI reads a project's skills: Claude Code under <c>.claude</c>, Codex and
    /// Copilot under <c>.agents</c>.</summary>
    private static readonly string[] SkillFolders = [".agents", ".claude"];

    private static readonly Lazy<List<PackagedSkillFile>> AllFiles = new(Read);

    /// <summary>Every file of a packaged skill by its relative skill ID (e.g. <c>factory</c>, <c>workflow/build</c>).</summary>
    public static IReadOnlyList<PackagedSkillFile> FilesFor(string skill)
    {
        var chatPrefix = $"chat/{skill}/";
        var globalPrefix = $"global/{skill}/";
        var workspacePrefix = $"workspace/{skill}/";
        return [.. AllFiles.Value
            .Select(f => f.RelativePath.StartsWith(chatPrefix, StringComparison.OrdinalIgnoreCase)
                ? f with { RelativePath = f.RelativePath[5..] }
                : f.RelativePath.StartsWith(globalPrefix, StringComparison.OrdinalIgnoreCase)
                    ? f with { RelativePath = f.RelativePath[7..] }
                    : f.RelativePath.StartsWith(workspacePrefix, StringComparison.OrdinalIgnoreCase)
                        ? f with { RelativePath = f.RelativePath[10..] }
                        : null)
            .OfType<PackagedSkillFile>()];
    }

    internal static IEnumerable<PackagedSkillFile> Defaults() => GlobalFiles().Concat(WorkspaceFiles());

    internal static IEnumerable<PackagedSkillFile> CompatibilityFiles() =>
        AllFiles.Value.Where(f => f.RelativePath.StartsWith("compatibility/", StringComparison.Ordinal))
            .Select(f => f with { RelativePath = f.RelativePath["compatibility/".Length..] });

    /// <summary>Packaged global skills (relative paths like <c>workflow/build/SKILL.md</c> or <c>experts/architect/SKILL.md</c>).</summary>
    public static IEnumerable<PackagedSkillFile> GlobalFiles() =>
        AllFiles.Value
            .Where(f => f.RelativePath.StartsWith("global/", StringComparison.OrdinalIgnoreCase))
            .Select(f => f with { RelativePath = f.RelativePath[7..] });

    /// <summary>Packaged guideline skills (relative paths like <c>guidelines/csharp-15/SKILL.md</c>).</summary>
    public static IEnumerable<PackagedSkillFile> WorkspaceFiles() =>
        AllFiles.Value
            .Where(f => f.RelativePath.StartsWith("workspace/", StringComparison.OrdinalIgnoreCase))
            .Select(f => f with { RelativePath = f.RelativePath[10..] });

    /// <summary>Each path in a project where an agent CLI reads this skill file.</summary>
    public static IEnumerable<string> ProjectTargets(string projectRoot, PackagedSkillFile file) =>
        SkillFolders.Select(folder => Path.Combine([projectRoot, folder, "skills", .. file.RelativePath.Split('/')]));

    private static List<PackagedSkillFile> Read()
    {
        var assembly = typeof(KuggSkills).Assembly;
        var files = new List<PackagedSkillFile>();
        // Only expand trusted package inputs. Installed copies, owner edits and
        // frozen card versions are plain, self-contained files.
        string Part(Match match)
        {
            var key = match.Groups[1].Value;
            using var stream = assembly.GetManifestResourceStream("KuggParts/" + key)
                ?? throw new InvalidDataException($"Missing packaged instruction '{key}'.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().TrimEnd();
        }
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            var path = name[ResourcePrefix.Length..].Replace('\\', '/');
            var content = bytes.ToArray();
            if (path.EndsWith("/SKILL.md", StringComparison.Ordinal) && content.AsSpan().IndexOf("{{part:"u8) >= 0)
                content = Encoding.UTF8.GetBytes(Regex.Replace(Encoding.UTF8.GetString(content), @"\{\{part:([a-z-]+)\}\}", Part));
            files.Add(new PackagedSkillFile(path, content));
        }
        // Both independently installable observers must match the runner's approved bytes.
        var observer = files.Single(f => f.RelativePath == "global/workflow/pr-approve/review_snapshot.py");
        files.Add(observer with { RelativePath = "global/workflow/pr-feedback/review_snapshot.py" });
        return files;
    }
}

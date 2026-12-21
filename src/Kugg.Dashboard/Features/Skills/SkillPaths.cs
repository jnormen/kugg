using System.Text.RegularExpressions;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Storage;

namespace Kugg.Dashboard.Features.Skills;

/// <summary>Confinement and naming rules shared by guide edits and the skill library.</summary>
internal static class SkillPaths
{
    private static readonly Regex ReservedName = new(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SlugReplace = new(@"[^a-zA-Z0-9_-]+", RegexOptions.Compiled);

    internal static bool IsSafeCompanionPath(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Length > 180 || Path.IsPathRooted(relative)) return false;
        var parts = relative.Split('/');
        if (parts.Length > 3 || parts.Length > 1 && parts[^1].Equals("SKILL.md", StringComparison.OrdinalIgnoreCase)) return false;
        return parts.All(part =>
            part.Length is > 0 and <= 100 &&
            part is not ("." or "..") &&
            !part.StartsWith('.') &&
            !part.EndsWith('.') &&
            !ReservedName.IsMatch(part) &&
            part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
            part.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.'));
    }

    internal static bool HasReservedSegment(string skillId) =>
        skillId.Split('/').Any(seg => ReservedName.IsMatch(seg));

    internal static string? DeriveSkillSlug(string? frontmatterName, string fileStem)
    {
        foreach (var raw in new[] { frontmatterName, fileStem })
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var slug = SlugReplace.Replace(raw.Trim().ToLowerInvariant(), "-").Trim('-');
            if (slug.Length > 60) slug = slug[..60].TrimEnd('-');
            if (BoardDefinition.IsId(slug) && !ReservedName.IsMatch(slug)) return slug;
        }
        return null;
    }

    // A one-part ID can name a flat skill or the parent of grouped skills. Never turn
    // a category into a skill, even temporarily, or treat a nested skill as a companion.
    internal static void CheckSkillSlot(string root, string id, bool create = false)
    {
        var main = ConfinedFile.ResolveTarget(root, id + "/SKILL.md")
            ?? throw new InvalidDataException("Invalid skill path.");
        if (!create && !File.Exists(main)) throw new InvalidDataException("Skill not found.");
        if (SkillCatalog.SplitId(id).Folder is { } folder)
        {
            if (File.Exists(Path.Combine(root, folder, "SKILL.md")))
                throw new InvalidDataException("Choose a category outside the existing skill.");
            return;
        }
        var directory = Path.GetDirectoryName(main)!;
        if (Directory.Exists(directory) && Directory.EnumerateDirectories(directory)
            .Any(child => File.Exists(Path.Combine(child, "SKILL.md"))))
            throw new InvalidDataException("This folder contains skills. Choose a specific skill.");
    }
}

using Kugg.Features.Actions;
using Kugg.Features.Skills;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Kugg.Dashboard.Features.Skills;

/// <summary>Advisory feedback for the library. Only declared metadata affects execution.</summary>
internal sealed record SkillQuality(int EstimatedTokens, IReadOnlyList<string> Errors, IReadOnlyList<string> Suggestions)
{
    internal static SkillQuality Check(SkillEntry skill, IReadOnlyDictionary<string, SkillEntry> visible)
    {
        var profile = skill.Profile;
        List<string> errors = [], suggestions = [];
        if (skill.HeaderError is { } problem) errors.Add(problem);
        else
        {
            if (profile.Name == null) suggestions.Add("Add a name to make the skill easier to find.");
            if (profile.Description == null) suggestions.Add("Describe when to use this skill.");
            if (string.IsNullOrWhiteSpace(profile.Body)) suggestions.Add("Add instructions below the header.");
            foreach (var id in profile.Skills)
            {
                var dependency = SkillCatalog.ResolveInMap(id, visible);
                if (dependency == null) errors.Add($"Missing or ambiguous supporting skill ‘{id}’.");
                else if (dependency.HeaderError != null) errors.Add($"Check the header of ‘{dependency.Id}’.");
            }
        }

        // Match links against catalog entries only. Never open a URL or a path supplied in Markdown.
        foreach (var link in Markdown.Parse(profile.Body).Descendants<LinkInline>())
        {
            if (link.Url is not { Length: > 0 } url || url.StartsWith('#') || url.StartsWith('?')
                || url.StartsWith('/') || Uri.TryCreate(url, UriKind.Absolute, out _)) continue;
            var target = Uri.UnescapeDataString(url.Split('#', '?')[0]);
            var parts = SkillReferences.Combine(skill.Id + "/SKILL.md", target);
            if (parts != null)
            {
                var path = string.Join('/', parts);
                // While inspecting an overridden version, its own attachments belong to that version.
                var owner = path.StartsWith(skill.Id + "/", StringComparison.Ordinal) ? skill
                    : visible.Values.FirstOrDefault(e => path.StartsWith(e.Id + "/", StringComparison.Ordinal));
                if (owner != null && owner.Files.Contains(path[(owner.Id.Length + 1)..])) continue;
            }
            errors.Add($"SKILL.md line {skill.HeaderLines + link.Line + 1} · Cannot resolve ‘{target}’ in the skill library.");
        }

        // A rough size for the instructions. Actual tokenization depends on model and language.
        return new((profile.Body.Length + 3) / 4, errors, suggestions);
    }
}

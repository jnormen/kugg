using Kugg.Domain.Cards;
using System.Globalization;
using System.Text.RegularExpressions;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.Features.Insights;

/// <summary>A reported fact about an external resource. Never used to authorize work or choose a route.</summary>
public sealed record ReportMilestone(string Name, string Resource, DateTimeOffset? At, int Visit);

internal static partial class ReportMilestones
{
    // Keep first occurrences outside the rolling event log. A later observation may supply a missing date.
    private const int Capacity = 64;

    [GeneratedRegex(@"\AMilestone: ([a-z][a-z0-9.-]{0,39}) (https://[^\s?#@\\<>""']{1,480}) (\?|\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?Z)\z")]
    private static partial Regex Format();

    internal static void Record(Card card, string report)
    {
        var rest = report.AsSpan().TrimEnd();
        for (var n = 0; n < 8 && !rest.IsEmpty; n++)
        {
            var start = rest.LastIndexOf('\n') + 1;
            var line = rest[start..];
            if (line.Length > 560 || !line.StartsWith("Milestone: ", StringComparison.Ordinal)) break;
            rest = rest[..start].TrimEnd();
            var match = Format().Match(line.ToString());
            if (!match.Success || !Uri.TryCreate(match.Groups[2].Value, UriKind.Absolute, out var uri)
                || uri.UserInfo.Length != 0 || !uri.IsWellFormedOriginalString()) continue;
            var raw = match.Groups[3].Value;
            DateTimeOffset? at = null;
            if (raw != "?")
            {
                if (!DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var time)
                    || time > DateTimeOffset.UtcNow) continue;
                at = time;
            }
            var name = match.Groups[1].Value;
            var key = uri.AbsoluteUri.TrimEnd('/');
            var facts = card.Milestones ??= [];
            var index = facts.FindIndex(f => f.Name == name && f.Resource == key);
            if (index < 0)
            {
                if (facts.Count < Capacity) facts.Add(new(name, key, at, card.Progress.Visit));
                else card.MilestonesTruncated = true;
            }
            else if (facts[index].At == null && at != null) facts[index] = facts[index] with { At = at };
        }
    }
}

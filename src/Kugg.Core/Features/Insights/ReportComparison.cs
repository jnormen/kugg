using System.Text.RegularExpressions;

namespace Kugg.Features.Insights;

/// <summary>Optional final line of a report. Retain one bounded set of reported counts for
/// display, without interpreting metric names, scores or the outcome of a step.</summary>
internal static partial class ReportComparison
{
    private const string Prefix = "Comparison: ";
    private const string Revision = "[0-9a-f]{40}(?:[0-9a-f]{24})?";
    private const string Count = @"(?:[0-9]{1,10}|\?)";

    [GeneratedRegex(@"\A" + Revision + " " + Revision + "(?: [a-z][a-z0-9-]{0,23}=" + Count + "/" + Count + @"){1,16}\z")]
    private static partial Regex Format();

    internal static string? Read(string report)
    {
        var text = report.AsSpan().TrimEnd();
        var last = text[(text.LastIndexOf('\n') + 1)..];
        if (last.Length > 1024 || !last.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var line = last[Prefix.Length..];
        if (!Format().IsMatch(line)) return null;
        var fields = line.ToString().Split(' ');
        return fields.Skip(2).Select(f => f.Split('=')[0]).Distinct().Count() == fields.Length - 2
            ? line.ToString() : null;
    }
}

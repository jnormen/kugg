namespace Kugg.Dashboard.Features.Insights;

/// <summary>
/// How the dashboard colours a report in a card's file list: by a result on its first line. The
/// checks tool writes one (<c>GATE: PASS</c>), the code-health scan another (<c>HEALTH: OK</c>), and
/// a review skill or the approver may begin its report with its verdict. A report without such a
/// line gets no colour.
/// </summary>
internal static class ReportTone
{
    private static readonly (string Line, string Tone)[] Lines =
    [
        ("VERDICT: PASS", "good"), ("GATE: PASS", "good"), ("APPROVE", "good"), ("HEALTH: OK", "good"),
        ("VERDICT: CHANGES", "warn"), ("HEALTH: WARN", "warn"),
        ("GATE: FAIL", "stop"), ("ESCALATE", "stop"), ("HEALTH: ALERT", "stop"),
    ];

    /// <summary>good, warn or stop, or null. Markdown decoration (#, *, &gt;) before the result is ignored.</summary>
    public static string? Of(string path)
    {
        if (!File.Exists(path)) return null;
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var first = line.Trim().TrimStart('#', '*', '>', ' ').Trim();
            if (first.Length > 0)
                return Lines.FirstOrDefault(known => first.StartsWith(known.Line, StringComparison.OrdinalIgnoreCase)).Tone;
        }
        return null;
    }
}

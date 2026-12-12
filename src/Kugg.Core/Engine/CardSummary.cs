using System.Text;
using System.Text.RegularExpressions;
using Kugg.Boards;

namespace Kugg.Engine;

internal static class CardSummary
{
    internal const string FileName = "summary.md";

    internal static void Update(BoardRuntime store, Card card, string? source = null)
    {
        var folder = store.JobDirectory(card.Id);
        var latest = new Dictionary<string, (int Visit, string Member, string Outcome, string Text)>();
        foreach (var visit in Directory.EnumerateDirectories(folder, "visit-*")
            .Select(path => (Path: path, Number: int.TryParse(Path.GetFileName(path)[6..], out var n) ? n : 0)).OrderBy(v => v.Number))
        {
            foreach (var receipt in Directory.EnumerateFiles(visit.Path, "*" + StepRunner.ReceiptFile).Order(StringComparer.Ordinal))
            {
                if (StepRunner.ReadReceipt(receipt) is not { } report) continue;
                var step = card.Steps.FirstOrDefault(run => run.WorkspaceRun?.Visit == visit.Number)?.WorkspaceRun?.StepId ?? $"visit-{visit.Number}";
                latest[step + " / " + report.Id] = (visit.Number, report.Id, report.Outcome, Summary(report.Text));
            }
        }
        var text = new StringBuilder("# ").AppendLine(card.Title).AppendLine();
        if ((source ?? card.PublishedHead) is { } head) text.AppendLine($"Source commit: {head}").AppendLine();
        if (card.PullRequest is { } pr) text.AppendLine($"[Pull request #{pr.Id}]({pr.Url})").AppendLine()
            .AppendLine($"Reviewed source commit: {pr.Head}").AppendLine();
        foreach (var (member, report) in latest.OrderBy(entry => entry.Value.Visit).ThenBy(entry => entry.Key, StringComparer.Ordinal))
        {
            text.AppendLine($"## {member}").AppendLine()
                .AppendLine(report.Outcome).AppendLine().AppendLine(report.Text).AppendLine()
                .AppendLine($"Report: `visit-{report.Visit}/{report.Member}.md`").AppendLine();
        }
        AtomicFile.Write(Path.Combine(folder, FileName), text.ToString());
    }

    internal static string Description(string directory)
    {
        var files = new[] { "pr.md", FileName };
        return string.Join("\n\n", files.Where(file => File.Exists(Path.Combine(directory, file)))
            .Select(file => File.ReadAllText(Path.Combine(directory, file))));
    }

    private static string Summary(string report)
    {
        var match = Regex.Match(report, @"(?ims)^##\s+Summary\s*\r?\n(.*?)(?=^#{1,2}\s|\z)");
        return TextPreview.Prefix((match.Success ? match.Groups[1].Value : report).Trim(), 1600);
    }
}

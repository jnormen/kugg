using System.Text.Json;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Actions;
using Kugg.Features.Insights;
using Kugg.Infrastructure.Storage;

namespace Kugg.Evaluation;

internal static class HistoryReport
{
    internal static int Print(string[] paths)
    {
        if (paths.Length == 0) throw new ArgumentException("Supply at least one saved board.json.");
        var reader = new HistoricalMetrics();
        var rows = new List<object>();
        var attempts = new List<SavedMeasurement>();
        int cards = 0;
        foreach (var path in paths)
        {
            using var input = File.OpenRead(path);
            if (input.Length > 128 * 1024 * 1024) throw new InvalidDataException("Board snapshot exceeds 128 MiB.");
            var board = JsonSerializer.Deserialize<BoardState>(input, BoardJson.Options)
                ?? throw new InvalidDataException("Expected a board snapshot.");
            var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "jobs");
            foreach (var job in board.Jobs)
            {
                var history = reader.Read(job, root);
                if (history.Length == 0) continue;
                cards++;
                attempts.AddRange(history);
                foreach (var sample in history)
                {
                    var r = job.Steps[sample.Number - 1];
                    var visit = r.WorkspaceRun;
                    rows.Add(new
                    {
                        card = cards, visit = visit?.Visit, step = visit?.StepId, member = r.Step, r.Skills,
                        adapter = r.Tool, r.Status, r.DurationMs, r.Outcome, sample
                    });
                }
            }
        }
        var measured = attempts.Where(a => a.Context?.Activity != null).Select(a => a.Context!.Activity!).ToList();
        var tokens = attempts.Where(a => a.Tokens.HasValue).ToArray();
        var priced = attempts.Where(a => a.CostUsd.HasValue).ToArray();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            version = HistoricalMetrics.Version, cards, attempts = attempts.Count, reader.Duplicates,
            coverage = attempts.GroupBy(a => a.Source).ToDictionary(g => g.Key, g => g.Count()),
            promptSizes = attempts.Count(a => a.PromptChars.HasValue),
            measured = measured.Count, calls = measured.Count == 0 ? (long?)null : measured.Sum(a => (long)a.Calls),
            tokenSamples = tokens.Length, knownTokens = tokens.Length == 0 ? null : tokens.Sum(a => a.Tokens),
            priced = priced.Length, knownCostUsd = priced.Length == 0 ? null : priced.Sum(a => a.CostUsd),
            rows
        }, BoardJson.Options));
        return 0;
    }
}

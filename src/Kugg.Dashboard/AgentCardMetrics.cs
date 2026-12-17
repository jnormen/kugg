using System.Text.Json;
using Kugg.Boards;

namespace Kugg.Dashboard;

// Materialize only the selected workspace's observations. Never serialize a Card or a raw event
// into the model input. The file travels with the run, outside the immutable agent definition.
internal static class AgentCardMetrics
{
    internal static async Task<string?> BuildAsync(WorkspaceInfo ws, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow;
        var since = now.AddDays(-30);
        var repo = new RegisteredRepo(ws.Id, ws.Name, ws.Folder);
        var boards = Workspaces.Boards(ws).Select(key => new BoardSource(repo, key, ws));
        var errors = new Dictionary<string, string>();
        var stored = await BoardIndex.CardsByBoardAsync(boards, errors, token);
        if (errors.Count != 0) throw new InvalidDataException("Cannot read all boards for this workspace. Check the board errors in Insights.");
        var eligible = stored.SelectMany(group => group)
            .Where(c => c.Job.Ended >= since && c.Job.Ended <= now && c.Job.Steps.Count > 0)
            .OrderByDescending(c => c.Job.Ended).ToList();
        if (eligible.Count == 0) return null;

        var cards = new List<JsonElement>();
        var repositories = new Dictionary<string, int>();
        var size = 0;
        foreach (var card in eligible.Take(20))
        {
            token.ThrowIfCancellationRequested();
            var repository = card.Job.Repo;
            if (repository != null) repositories.TryAdd(repository, repositories.Count + 1);
            var data = SerializeCard(card, repository == null ? null : repositories[repository]);
            size += data.GetRawText().Length;
            if (size > 48000) break;
            cards.Add(data);
        }
        return JsonSerializer.Serialize(new { since, until = now, eligible = eligible.Count, included = cards.Count, cards }, JsonSerializerOptions.Web);
    }

    private static JsonElement SerializeCard(StoredCard card, int? repositoryGroup)
    {
        var job = card.Job;
        var quality = QualityMetrics.Measure(job);
        return JsonSerializer.SerializeToElement(new
        {
            board = Label(card.Source.BoardKey), number = int.TryParse(job.Id.Split('-')[0], out var cardNumber) ? cardNumber : (int?)null,
            type = Label(job.Type), closed = job.Ended,
            repositoryGroup,
            quality.VerifiedDelivery, quality.FirstPass, quality.Retries, quality.TechnicalFailures,
            quality.TotalTokens, quality.TotalUsd, quality.ReworkTokens, quality.ReworkUsd,
            attempts = job.Steps.Count,
            latestAttempts = job.Steps.TakeLast(6).Select(run => Attempt(card, run))
        }, JsonSerializerOptions.Web);
    }

    private static string? Label(string? value) => value is { Length: > 0 and <= 96 }
        && value[0] != '/' && !value.Contains("..") &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/') ? value : null;

    private static object Attempt(StoredCard card, StepRun run)
    {
        var board = run.WorkspaceRun?.Workspace ?? card.Source.BoardKey;
        var usage = run.Context;
        return new
        {
            board = Label(board), version = Label(card.Job.BoardVersions.GetValueOrDefault(board)),
            step = Label(run.WorkspaceRun?.StepId), member = Label(run.Step),
            models = run.Models.Take(3).Select(Label), assignedSkills = run.Skills.Take(6).Select(Label),
            skillCount = run.Skills.Count, uncachedInput = run.TokensReported ? run.InputTokens : (long?)null,
            usage?.Searches, usage?.Reads, usage?.Writes, usage?.OpaqueShell, usage?.FirstProjectWriteMs,
            usage?.Truncated, observed = Observations(card, run)
        };
    }

    private static bool SafeName(string name) =>
        name is not ("" or "." or "..") && name.IndexOfAny(['/', '\\', ':']) < 0;

    private static object? Observations(StoredCard card, StepRun run)
    {
        const string folder = "logs/";
        if (run.Context is not { Saved: true, Events: > 0 } || run.Log is not { } log) return null;
        if (!log.StartsWith(folder, StringComparison.Ordinal) || !log.EndsWith(".log", StringComparison.Ordinal)) return null;
        if (!SafeName(card.Job.Id) || !SafeName(log[folder.Length..])) return null;
        try
        {
            var path = ConfinedFile.Resolve(card.Store.JobsDirectory, Path.Combine(card.Job.Id, Path.ChangeExtension(log, ".context.log")));
            if (path == null || new FileInfo(path).Length > ContextTrace.MaxLogBytes) return null;
            using var stream = File.OpenRead(path);
            var events = JsonSerializer.Deserialize<ContextEvent[]>(stream, BoardJson.Options);
            if (events == null || events.Any(e => e == null)) return null;
            var project = events.Where(e => !e.Failed && e.Source == "project" && e.Path != null).OrderBy(e => e.At).ToList();
            var read = project.Where(e => e.Operation == "read").ToLookup(e => e.Path!);
            var written = project.Where(e => e.Operation == "write").Select(e => e.Path!).ToHashSet();
            return new
            {
                filesRead = read.Count, filesWritten = written.Count,
                directories = read.Select(g => Path.GetDirectoryName(g.Key)).Distinct().Count(),
                readWithoutWrite = read.Count(g => !written.Contains(g.Key)),
                repeatedFiles = read.Count(g => g.Count() > 1),
                repeatedBeforeFirstWrite = written.Count == 0 ? (int?)null : project.TakeWhile(e => e.Operation != "write")
                    .Where(e => e.Operation == "read").GroupBy(e => e.Path).Count(g => g.Count() > 1),
                inferred = events.Count(e => e.Inferred),
                skillReads = events.Count(e => e.Source == "skill" && e.Operation == "read" && !e.Failed)
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        { return null; }
    }
}

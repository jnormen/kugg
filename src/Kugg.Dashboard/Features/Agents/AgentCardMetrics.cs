using System.Text.Json;
using Kugg.Dashboard.Features.Insights;
using Kugg.Dashboard.Features.Jobs;
using Kugg.Features.CardExecution;
using Kugg.Features.Insights;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Storage;

namespace Kugg.Dashboard.Features.Agents;

// Materialize only the selected workspace's observations. Never serialize a Card or a raw event
// into the model input. The file travels with the run, outside the immutable agent definition.
internal static class AgentCardMetrics
{
    internal static async Task<string?> BuildAsync(WorkspaceInfo ws, CancellationToken token, string? skill = null)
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
            .Where(c => skill == null || c.Job.Steps.Any(r => r.Skills.Contains(skill)))
            .OrderByDescending(c => c.Job.Ended).ToList();
        if (eligible.Count == 0) return null;

        var history = new HistoricalMetrics();
        var cards = new List<JsonElement>();
        var repositories = new Dictionary<string, int>();
        var size = 0;
        foreach (var card in eligible.Take(20))
        {
            token.ThrowIfCancellationRequested();
            var repository = card.Job.Repo;
            if (repository != null) repositories.TryAdd(repository, repositories.Count + 1);
            var samples = history.Read(card.Job, card.Store.JobsDirectory, token);
            if (skill != null) samples = samples.Where(s => card.Job.Steps[s.Number - 1].Skills.Contains(skill)).ToArray();
            if (samples.Length == 0) continue;
            var data = SerializeCard(card, repository == null ? null : repositories[repository], samples, skill);
            size += data.GetRawText().Length;
            if (size > 48000) break;
            cards.Add(data);
        }
        if (cards.Count == 0) return null;
        return JsonSerializer.Serialize(new { since, until = now, eligible = eligible.Count, included = cards.Count,
            historyVersion = HistoricalMetrics.Version, history.Duplicates, cards }, JsonSerializerOptions.Web);
    }

    private static JsonElement SerializeCard(StoredCard card, int? repositoryGroup, SavedMeasurement[] samples, string? skill)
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
            evaluations = skill == null ? null : CardsApi.OptimizationFeedback(card, skill),
            selectedAttempts = samples.Length,
            evidence = new
            {
                recorded = samples.Count(s => s.Source == "recorded"),
                replayed = samples.Count(s => s.Source == "replayed"),
                partial = samples.Count(s => s.Source == "partial"),
                unavailable = samples.Count(s => s.Source == "unavailable"),
                rejectedModels = samples.Any(s => s.ModelRejected.HasValue)
                    ? samples.Count(s => s.ModelRejected == true) : (int?)null,
                toolRestrictions = samples.Any(s => s.UnavailableTools.HasValue) ? samples.Sum(s => s.UnavailableTools) : null,
                connectionFailures = samples.Any(s => s.ConnectionFailure.HasValue)
                    ? samples.Count(s => s.ConnectionFailure == true) : (int?)null
            },
            latestAttempts = samples.TakeLast(6).Select(sample => Attempt(card, sample))
        }, JsonSerializerOptions.Web);
    }

    private static string? Label(string? value) => value is { Length: > 0 and <= 96 }
        && value[0] != '/' && !value.Contains("..") &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/') ? value : null;

    private static object Attempt(StoredCard card, SavedMeasurement sample)
    {
        var run = card.Job.Steps[sample.Number - 1];
        var board = run.WorkspaceRun?.Workspace ?? card.Source.BoardKey;
        var usage = sample.Context;
        return new
        {
            board = Label(board), version = Label(card.Job.BoardVersions.GetValueOrDefault(board)),
            attempt = sample.Number, visit = run.WorkspaceRun?.Visit,
            step = Label(run.WorkspaceRun?.StepId), member = Label(run.Step),
            models = run.Models.Take(3).Select(Label), assignedSkills = run.Skills.Take(6).Select(Label),
            skillCount = run.Skills.Count, uncachedInput = run.TokensReported ? run.InputTokens : (long?)null,
            usage?.Searches, usage?.Reads, usage?.Writes, usage?.OpaqueShell, usage?.FirstProjectWriteMs,
            adapter = Label(run.Tool), requestedModel = Label(run.RequestedModel),
            sample.Source, sample.UnavailableTools, sample.ModelRejected, sample.ConnectionFailure,
            sample.RecoveredTokens, sample.RecoveredCost, sample.Tokens, knownCostUsd = sample.CostUsd,
            run.Turns, run.DurationMs, status = Label(run.Status),
            sample.PromptChars, memoryChars = run.PromptUsage?.Memory,
            instructionChars = run.PromptUsage?.Instructions, briefChars = run.PromptUsage?.Brief,
            included = run.PromptUsage?.Included.Take(6).Select(s => new { id = Label(s.Id), version = Label(s.Version), s.Chars }),
            skillChars = run.PromptUsage?.Included.Sum(s => s.Chars), sample.UsageSamples, run.ContextWindow, sample.Compactions, run.FirstActivityMs, run.Resources,
            usage?.Truncated, usage?.Activity, usage?.GroupsLimited,
            scriptRepeats = usage?.Scripts is { Length: > 0 } scripts && scripts.All(s => s.Repeats.HasValue)
                ? scripts.Sum(s => s.Repeats) : null,
            toolOutputChars = usage?.Output is { Length: > 0 } sizes ? sizes.Sum(s => s.Chars) : (long?)null,
            observed = Observations(card, run)
        };
    }

    private static object? Observations(StoredCard card, StepRun run)
    {
        if (ContextHistory.Read(card.Store.JobsDirectory, card.Job.Id, run) is not { } events) return null;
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
}

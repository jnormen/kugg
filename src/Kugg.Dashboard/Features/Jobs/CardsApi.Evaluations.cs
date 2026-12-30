using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kugg.Dashboard.Features.Boards;
using Kugg.Dashboard.Features.WorkspaceFolders;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Insights;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using Microsoft.AspNetCore.Http;
using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Features.Jobs;

internal sealed partial class CardsApi
{
    private sealed record EvaluationEdit(string Repo, string Job, string? Revision, int? Visit,
        EvaluationRatings? Ratings, string? Reason, string? Improvement, Guid? Delete,
        string? Expected, string? Excluded, string? Candidates, FollowUp? FollowUp, bool? Good);

    // Keep assessments outside the job folder sent to workers. The original store follows handoffs.
    private static string EvaluationPath(StoredCard card)
    {
        // The checkout and factory home can use different aliases for the same
        // parent directory. Check links from the root that owns the card store.
        BoardFolders.CheckTarget(KuggHome.Directory, card.Store.StateDirectory);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(card.Job.Id)));
        return ConfinedFile.ResolveTarget(card.Store.StateDirectory, $".evaluations-{key}.json")
            ?? throw new InvalidDataException("Unsafe evaluation path.");
    }

    private static List<JobEvaluation> History(string path) => File.Exists(path)
        ? JsonSerializer.Deserialize<List<JobEvaluation>>(File.ReadAllText(path), BoardJson.Options)
            ?? throw new InvalidDataException("Unreadable evaluation history.")
        : [];

    /// <summary>The owner's answer to whether the job turned out well, and what went wrong.</summary>
    internal static (bool? Good, string? Wrong) Verdict(StoredCard card) =>
        History(EvaluationPath(card)).FirstOrDefault(e => e.Good != null && e.Ended == card.Job.Ended) is { } answer
            ? (answer.Good, answer.Improvement) : (null, null);

    internal static object[] OptimizationFeedback(StoredCard card, string skill)
    {
        var visits = card.Job.Steps.Where(r => r.Skills.Contains(skill)).Select(r => r.WorkspaceRun?.Visit).ToHashSet();
        return History(EvaluationPath(card)).Where(e => !e.FollowUpOnly && e.Ended == card.Job.Ended &&
            (e.Visit == null || visits.Contains(e.Visit))).Take(3)
            .Select(e => (object)new { e.Saved, e.Visit, e.Good, e.Ratings, e.Improvement }).ToArray();
    }

    private static bool EvaluationError(Exception e) =>
        e is IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException or JsonException;

    internal (int, string, byte[]) EvaluationSummaries()
    {
        try
        {
            var boards = context.Boards().ToList();
            var errors = new Dictionary<string, string>();
            var cards = BoardIndex.CardsByBoard(boards, errors);
            if (errors.Count != 0) return Text(409, "Could not read all boards. Refresh and try again.");
            var archived = BoardIndex.Archived(boards).ToLookup(card => card.BoardId);
            return Json(boards.SelectMany(board => cards[board.Id].Concat(archived[board.Id]).Where(c => Completion(c.Job) != null)
                .SelectMany(c => Summaries(board, c))));
        }
        catch (Exception e) when (EvaluationError(e)) { return Text(409, "Could not read evaluation history."); }
    }

    private static IEnumerable<object> Summaries(BoardSource board, StoredCard card)
    {
        var history = History(EvaluationPath(card));
        var delivery = history.Any(e => e.Delivery != null)
            ? DeliveryEvidence.For(card.Job, JobEvaluation.Inspect(card.Job, card.Store.JobsDirectory)) : null;
        return history.Select(e => new
        {
            Repo = board.Id, Job = BoardTools.Reference(board, card),
            Evaluation = e.Summary(delivery != null && delivery == e.Delivery && e.Ended == card.Job.Ended)
        });
    }

    // Resumable failures have no final end time. A later completion supersedes this snapshot.
    private static DateTimeOffset? Completion(Card job) =>
        job.Ended ?? (job.Stage is Stage.Failed or StepStatus.Stopped ? job.Updated : null);

    internal (int, string, byte[]) PreviewEvaluation(string? repo, string? job) => Evaluate(repo, job, null);

    internal async Task<(int, string, byte[])> EditEvaluationAsync(HttpRequest request, CancellationToken token)
    {
        var (edit, error) = await TryReadBodyAsync<EvaluationEdit>(request, "Keep the evaluation under 64 KiB.", "Invalid evaluation.", token);
        if (error is { } failed) return failed;
        if (edit == null || edit.Reason?.Length > 2000 || edit.Improvement?.Length > 2000 ||
            edit.Ratings?.Valid(edit.Reason) == false)
            return Text(400, "Use scores of 0, 0.5 or 1 and explain your ratings in up to 2,000 characters.");
        return await Workspaces.ExclusiveAsync(() => Evaluate(edit.Repo, edit.Job, edit), token);
    }

    private (int, string, byte[]) Evaluate(string? repo, string? job, EvaluationEdit? edit)
    {
        try
        {
            if (context.FindBoard(repo) is not { } board || string.IsNullOrWhiteSpace(job)) return Text(404, "Unknown board or card.");
            var card = context.Index.RecordedCard(board, job, out var error);
            if (error != null) return Text(409, "Could not read the board.");
            if (card == null) return Text(404, "Unknown card.");
            var current = card.Job;
            if (Completion(current) is not { } ended || CardArchive.IsRunning(current))
                return Text(409, "Wait until the job has finished.");
            var path = EvaluationPath(card);
            var history = History(path);
            var checks = JobEvaluation.Inspect(current, card.Store.JobsDirectory);
            var revision = JobEvaluation.Revision(current, checks);
            var delivery = DeliveryEvidence.For(current, checks);
            var now = DateTimeOffset.UtcNow;
            if (edit != null)
            {
                if (revision != edit.Revision) return Text(409, "The job or evidence changed. Reopen the evaluation.");
                if (edit.Delete is { } id)
                {
                    if (history.RemoveAll(e => e.Id == id) != 1) return Text(404, "Evaluation not found.");
                }
                else if (edit.Good is { } good)
                {
                    if (current.Ended == null || edit.Visit != null || edit.Ratings != null || edit.FollowUp != null)
                        return Text(400, "Answer for the whole finished job.");
                    // One answer per completion. Changing it replaces the earlier one.
                    history.RemoveAll(e => e.Good != null && e.Ended == ended);
                    history.Insert(0, new(Guid.NewGuid(), now, ended, JobEvaluation.CurrentVersion, null, checks, null, null,
                        string.IsNullOrWhiteSpace(edit.Improvement) ? null : edit.Improvement.Trim(), Good: good));
                }
                else
                {
                    if (edit.FollowUp is { } follow && (delivery == null || edit.Visit != null || !follow.Valid(ended, now)))
                        return Text(400, "Use a whole delivered job, cite evidence and give a control for a confirmed miss. Check the observation period.");
                    var selected = edit.Visit == null ? checks : checks.Where(c => c.Visit == edit.Visit).ToArray();
                    if (edit.Visit != null && selected.Length == 0) return Text(400, "Unknown step visit.");
                    if (!DiscoveryKey.TryCreate(edit.Expected, edit.Excluded, edit.Candidates, out var key))
                        return Text(400, "Provide expected relative files, separate exclusions and up to three candidates. Use up to 64 paths in total.");
                    var results = key == null ? null : selected.Select(c => Discovery.Measure(key,
                        card.Store.JobsDirectory, current.Id, current.Steps[c.Number - 1], c.Number)).ToArray();
                    history.Insert(0, new(Guid.NewGuid(), DateTimeOffset.UtcNow, ended, JobEvaluation.CurrentVersion,
                        edit.Visit, selected, edit.Ratings, edit.Reason?.Trim(), edit.Improvement?.Trim(), key, results,
                        edit.FollowUp == null ? null : delivery, edit.FollowUp));
                }
                if (history.Count == 0) File.Delete(path);
                else AtomicFile.Write(path, JsonSerializer.Serialize(history, BoardJson.Options));
            }
            return Json(new { revision, checks, history, delivery, ended,
                windowDays = FollowUp.Days, windowClosed = now - ended >= TimeSpan.FromDays(FollowUp.Days) });
        }
        catch (Exception e) when (EvaluationError(e)) { return Text(409, "Could not access evaluation history. Refresh and try again."); }
    }
}

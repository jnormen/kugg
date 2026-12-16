using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kugg.Boards;
using Microsoft.AspNetCore.Http;
using static Kugg.Dashboard.DashboardHttp;

namespace Kugg.Dashboard;

internal sealed partial class CardsApi
{
    private sealed record EvaluationEdit(string Repo, string Job, string? Revision, int? Visit,
        EvaluationRatings? Ratings, string? Reason, string? Improvement, Guid? Delete);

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
            return Json(boards.SelectMany(board => cards[board.Id].Where(c => Completion(c.Job) != null)
                .SelectMany(c => History(EvaluationPath(c)).Select(e => new
                {
                    Repo = board.Id, Job = BoardTools.Reference(board, c), Evaluation = e.Summary()
                }))));
        }
        catch (Exception e) when (EvaluationError(e)) { return Text(409, "Could not read evaluation history."); }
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
            var card = context.Index.CardsOn(board, out var error).SingleOrDefault(c => BoardTools.Reference(board, c) == job);
            if (error != null) return Text(409, "Could not read the board.");
            if (card == null) return Text(404, "Unknown card.");
            var current = card.Job;
            if (Completion(current) is not { } ended || current.Assignment != null || current.Owner?.IsAlive() == true)
                return Text(409, "Wait until the job has finished.");
            var path = EvaluationPath(card);
            var history = History(path);
            var checks = JobEvaluation.Inspect(current, card.Store.JobsDirectory);
            var revision = JobEvaluation.Revision(current, checks);
            if (edit != null)
            {
                if (revision != edit.Revision) return Text(409, "The job or evidence changed. Reopen the evaluation.");
                if (edit.Delete is { } id)
                {
                    if (history.RemoveAll(e => e.Id == id) != 1) return Text(404, "Evaluation not found.");
                }
                else
                {
                    var selected = edit.Visit == null ? checks : checks.Where(c => c.Visit == edit.Visit).ToArray();
                    if (edit.Visit != null && selected.Length == 0) return Text(400, "Unknown step visit.");
                    history.Insert(0, new(Guid.NewGuid(), DateTimeOffset.UtcNow, ended, JobEvaluation.CurrentVersion,
                        edit.Visit, selected, edit.Ratings, edit.Reason?.Trim(), edit.Improvement?.Trim()));
                }
                if (history.Count == 0) File.Delete(path);
                else AtomicFile.Write(path, JsonSerializer.Serialize(history, BoardJson.Options));
            }
            return Json(new { revision, checks, history });
        }
        catch (Exception e) when (EvaluationError(e)) { return Text(409, "Could not access evaluation history. Refresh and try again."); }
    }
}

using Kugg.Domain.Cards;
using Kugg.Infrastructure.Git;

namespace Kugg.Features.CardExecution;

public sealed partial class CardRunner
{
    private async Task SaveStepContextAsync(Card job, bool requiresWorktree, CancellationToken token)
    {
        var current = workspace.Board.Find(job.Id) ?? job;
        CardSummary.Update(workspace, current);
        if (!requiresWorktree) return;
        try
        {
            await CardChanges.CaptureAsync(workspace, current, new GitCli(runner), token);
            if (current.DiffUnavailable)
                await workspace.Board.UpdateJobAsync(job.Id, card => card.DiffUnavailable = false, token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            token.ThrowIfCancellationRequested();
            await workspace.Board.UpdateJobAsync(job.Id, card =>
            {
                card.DiffUnavailable = true;
                card.Log("Diff unavailable for this visit. Check the base and head revisions and storage.");
            }, token);
        }
    }
}

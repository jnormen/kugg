namespace Kugg.Engine;

public sealed partial class CardRunner
{
    private async Task SaveStepContextAsync(Card job, bool requiresWorktree, CancellationToken token)
    {
        var current = workspace.Board.Find(job.Id) ?? job;
        CardSummary.Update(workspace, current);
        if (requiresWorktree) await CardChanges.CaptureAsync(workspace, current, new GitCli(runner), token);
    }
}

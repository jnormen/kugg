using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Infrastructure.Storage;
using static Kugg.Features.CardExecution.Workflow;

namespace Kugg.Domain.Cards;

internal sealed class CardQuestions(BoardRuntime workspace)
{
    /// <summary>Keep the owner's answer where the next agents read it, and send the waiting card on:
    /// to what the checkpoint offered, or to its rework step when the answer asks for changes.</summary>
    internal Card ApplyAnswer(Card job, string answer, bool rework, BoardDefinition definition, string board, string? actor)
    {
        var destination = (rework ? job.Progress.Rework : job.Progress.Destination)
            ?? throw new InvalidOperationException("This checkpoint has no such action.");
        // The question asked for a model: the answer is its name, and the card keeps it for the CLI that asked.
        string? chosen = null;
        IReadOnlyList<string> askedBy = [];
        var modelQuestion = Path.Combine(workspace.JobDirectory(job.Id), StepRunner.ModelQuestionFile(job.Progress.Visit));
        if (!rework && File.Exists(modelQuestion))
        {
            askedBy = StepRunner.ModelQuestionClis(modelQuestion);
            chosen = answer.Trim().Trim('`', '"', '.');
            if (!BoardDefinition.ModelId(chosen))
                throw new InvalidOperationException($"'{Headline(answer)}' is not a model's name. Answer with one name, for example gpt-5.5, or automatic for the agent CLI's own.");
        }
        var response = $"response-{job.Progress.Visit}.md";
        File.WriteAllText(Path.Combine(workspace.JobDirectory(job.Id), response), answer);
        return KeepQuestion(workspace.Board.UpdateJob(job.Id, j =>
        {
            var progress = j.Progress;
            if (rework)
                j.QualityEvents?.Add(new(progress.Visit, board, progress.PausedAt ?? j.Stage, "owner", Rework: true));
            j.Interactions.Add(new(DateTimeOffset.Now, rework ? "rework" : "answered", actor, progress.Visit));
            j.Feedback = [.. j.Feedback, response];
            j.Log($"Human {(rework ? "requested changes" : "answered")}: {Headline(answer)}");
            if (chosen != null)
            {
                progress.ChosenModel = chosen;
                progress.ChosenModels ??= [];
                foreach (var cli in askedBy) progress.ChosenModels[cli] = chosen;
            }
            if (rework) progress.NotBefore = null;
            j.Stage = progress.PausedAt ?? j.Stage;
            progress.Destination = progress.Rework = progress.PausedAt = progress.QuestionColumn = null;
            j.Note = null;
            // Answering an unrelated question does not authorize unreported spend.
            if (progress.CostLimit == null || progress.PendingUnknownCosts != null)
                ExtendLimits(j, definition.Board);
            Enter(j, definition, board, destination);
            if (j.Stage == Stage.NeedsHuman && progress.Visit == job.Progress.Visit)
            {
                // A follow-up question needs its own reply file and stale-answer guard.
                // No step ran, so keep the remaining visit allowance unchanged.
                progress.Visit++;
                progress.VisitLimit++;
            }
        }));
    }

    /// <summary>Keep the question a card waits with as <c>question-&lt;visit&gt;.md</c>, next to the
    /// <c>response-&lt;visit&gt;.md</c> it is answered with: the card's note holds only the latest
    /// question, and the dashboard shows every one with its answer. A visit keeps the question its
    /// answer belongs to.</summary>
    internal Card KeepQuestion(Card job)
    {
        if (job.Stage != Stage.NeedsHuman || string.IsNullOrWhiteSpace(job.Note)) return job;
        var directory = workspace.JobDirectory(job.Id);
        var visit = job.Progress.Visit;
        if (!File.Exists(Path.Combine(directory, $"response-{visit}.md")))
            File.WriteAllText(Path.Combine(directory, $"question-{visit}.md"), job.Note);
        return job;
    }
}

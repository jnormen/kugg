using System.Text.Json.Serialization;

namespace Kugg.Domain.Cards;

/// <summary>A repository that a job works in besides its first one. The job's branch has the same name in all of them.</summary>
public sealed record JobRepository(string Repo)
{
    public string Base { get; init; } = "";

    /// <summary>The job's last commit on this repository's origin.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PublishedHead { get; init; }

    /// <summary>The commit a runner was about to push here: see <see cref="Card.PushingHead"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PushingHead { get; init; }

    /// <summary>The accepted commit that only the computer in <see cref="Card.WorkPlace"/> has.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LocalHead { get; init; }

    /// <summary>Where the checkout and the job's worktree are on the computer that runs the step.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Checkout { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Worktree { get; init; }

    /// <summary>The job as seen from this repository, for the Git work that is the same in each.</summary>
    internal Card View(Card job) => new()
    {
        Id = job.Id, Title = job.Title, Branch = job.Branch, Base = Base, Repo = Repo, Worktree = Worktree,
        PublishedHead = PublishedHead, PushingHead = PushingHead, WorkAttempt = job.WorkAttempt,
        LocalWork = LocalHead == null ? null : new(LocalHead, job.LocalWork?.Board ?? "", job.LocalWork?.Step ?? ""),
    };
}

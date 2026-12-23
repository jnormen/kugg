using Kugg.Features.Repositories;
using Kugg.Features.Runners;

namespace Kugg.Dashboard.Features.Runners;

/// <summary>Questions about a repository's ignore file. The server cannot sign in to Git, so a connected computer answers.</summary>
internal sealed class IgnoreFileDesk(TimeProvider? clock = null)
{
    private readonly Lock _gate = new();
    private readonly List<Ask> _asks = [];
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    // A save runs the repository's own hooks, and they can build and test.
    private static readonly TimeSpan ToOpen = TimeSpan.FromMinutes(1), ToSave = TimeSpan.FromMinutes(10);

    private sealed class Ask(IgnoreFileRequest request, string workspace, string? person, bool needsCheckout, DateTimeOffset until)
    {
        public DateTimeOffset Until => until;
        public IgnoreFileRequest Request => request;
        public string? TakenBy { get; set; }
        public TaskCompletionSource<IgnoreFileReply> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Suits(RunnerCall runner) => TakenBy == null && CanAnswer(runner, request.Repository, workspace, person)
            && (!needsCheckout || HasCheckout(runner, request.Repository));
    }

    /// <summary>Wait for a computer's answer. <paramref name="person"/> is who asks on a shared server, so nobody commits as someone else.</summary>
    internal async Task<IgnoreFileReply> AskAsync(IgnoreFileRequest request, string workspace, string? person,
        IReadOnlyList<RunnerCall> online, Action offered, CancellationToken token)
    {
        var able = online.Where(runner => CanAnswer(runner, request.Repository, workspace, person)).ToList();
        if (able.Count == 0)
        {
            var old = online.FirstOrDefault(runner => CanAnswer(runner with { ChecksIgnoreFiles = true }, request.Repository, workspace, person));
            return new(request.Id, Error: old == null ? "No computer with this repository is connected. Start Kugg on one, then try again."
                : $"Update Kugg on {RunnerQueue.Target(old).Name}, then try again. Its version cannot open the ignore file.");
        }
        var patience = request.Text == null ? ToOpen : ToSave;
        var ask = new Ask(request, workspace, person, able.Exists(runner => HasCheckout(runner, request.Repository)), _clock.GetUtcNow() + patience);
        lock (_gate) _asks.Add(ask);
        try
        {
            offered();
            return await ask.Reply.Task.WaitAsync(patience, _clock, token);
        }
        catch (TimeoutException) { return new(request.Id, Error: "The computer did not answer in time. Try again in a moment."); }
        finally { lock (_gate) _asks.Remove(ask); }
    }

    internal bool HasFor(RunnerCall runner) { lock (_gate) return _asks.Exists(ask => ask.Suits(runner)); }

    internal List<IgnoreFileRequest> TakeFor(RunnerCall runner)
    {
        lock (_gate)
        {
            var mine = _asks.FindAll(ask => ask.Suits(runner));
            foreach (var ask in mine) ask.TakenBy = RunnerMatching.RunnerKey(runner);
            return mine.ConvertAll(ask => ask.Request with { Seconds = (int)Math.Max(0, (ask.Until - _clock.GetUtcNow()).TotalSeconds) });
        }
    }

    internal void Answer(RunnerCall runner, IgnoreFileReply reply)
    {
        lock (_gate) _asks.Find(ask => ask.Request.Id == reply.Id && ask.TakenBy == RunnerMatching.RunnerKey(runner))?.Reply.TrySetResult(reply);
    }

    private static bool CanAnswer(RunnerCall runner, string repository, string workspace, string? person) =>
        runner.ChecksIgnoreFiles && runner.CanPublish && runner.Allows(workspace)
        && (person == null || runner.Team || (runner.Owners ?? []).Contains(person, StringComparer.Ordinal))
        && (HasCheckout(runner, repository) || runner.AcceptClone && !RepoAddress.IsCheckoutPath(repository));

    private static bool HasCheckout(RunnerCall runner, string repository) =>
        runner.Repositories?.Contains(repository, StringComparer.OrdinalIgnoreCase) == true;
}

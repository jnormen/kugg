using System.Net;
using Xunit;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;

namespace Kugg.Browser.Tests.Features.Jobs;

public sealed class ConsultationTests
{
    [Fact]
    public async Task ReadOnlyAgentsCommitToolsAndRememberedConsultationsRespectVisitLimits()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var folder = await workspace.AddBoardAsync("guarded", template: false);
        WorkflowBoards.Guarded(folder);
        var boardId = (await workspace.BoardAsync("guarded")).Id;
        var job = await workspace.RunAsync(boardId, "Guarded card");
        Assert.Equal("needs-human", job.Stage);
        Assert.Equal("loop", job.Workflow!.PausedAt);
        Assert.Equal(3, job.Workflow.Visit);
        Assert.Contains("step visits", job.Note);
        Assert.Equal(2, job.Steps.Count(s => s.Step == "reader"));
        Assert.Contains(job.Events, e => e.Text.Contains("read-only agent") && e.Text.Contains("stray.txt"));
        Assert.False(File.Exists(Path.Combine(job.Worktree!, "stray.txt")));
        Assert.Equal("made\n", File.ReadAllText(Path.Combine(job.Worktree!, "made.txt")));
        Assert.Contains("workspace(" + job.Id + ")", await workspace.GitAsync("-C", job.Worktree!, "log", "--oneline", "-1"));
        Assert.Empty(await workspace.GitAsync("-C", job.Worktree!, "status", "--porcelain"));
        var log = job.Steps.First(s => s.Step == "maker").Log!;
        Task<ApiReply> GetFile(string path) => workspace.GetAsync("/api/file", ("repo", boardId), ("path", job.Id + "/" + path));
        var readable = await GetFile(log);
        Assert.Equal(HttpStatusCode.OK, readable.Status);
        Assert.Contains("codex", readable.Text);
        Assert.Equal(HttpStatusCode.NotFound, (await GetFile(log.Replace(".log", ".jsonl"))).Status);

        async Task<CardEntry> Current() => (await workspace.BoardAsync("guarded")).Jobs.Single(e => e.Job.Id == job.Id);
        Task<CardEntry> WaitFor(string description, Func<CardEntry, bool> predicate) => WorkflowWorkspace.WaitForAsync(async () =>
        {
            var entry = await Current();
            return predicate(entry) ? entry : null;
        }, description);
        Task<CardEntry> AdviceFrom(string agent) => WaitFor(agent + " consultation report",
            e => !e.Live && e.Files.Any(f => f.Path == $"consult-3-{agent}.md"));
        Task<HttpStatusCode> Consult(string agent) => workspace.SubmitAsync(boardId, job, consult: agent);
        string[] waiting = ["answer", "consult", "cancel"];
        Assert.Equal(HttpStatusCode.Accepted, await Consult("architect"));
        var advised = await AdviceFrom("architect");
        Assert.Equal("needs-human", advised.Job.Stage);
        Assert.Equal("done", Assert.Single(advised.Job.Steps, step => step.Step == "consult-architect").Status);
        Assert.Equal(3, advised.Job.Workflow!.Visit);
        Assert.Equal(waiting, advised.ActionIds);
        Assert.False(File.Exists(Path.Combine(job.Worktree!, "consult-stray.txt")));
        Assert.Equal(HttpStatusCode.Conflict, await Consult("nobody"));
        Assert.Equal(HttpStatusCode.Conflict, await Consult("maker"));
        var cardDir = Path.GetDirectoryName(Assert.Single(workspace.CardFiles(job.Id + "/feature.md")))!;
        var hold = Path.Combine(cardDir, "hold-consult");
        var question = advised.Job.Note;

        File.WriteAllText(hold, "");
        try
        {
            Assert.Equal(HttpStatusCode.Accepted, await Consult("security"));
            var consulting = await WaitFor("running security consultation", e => e.Live && e.Job.Running.ContainsKey("consult-security"));
            Assert.Equal("running", Assert.Single(consulting.Job.Steps, step => step.Step == "consult-security").Status);
            Assert.Equal(["answer", "consult", "cancel", "stop"], consulting.ActionIds);
            Assert.Equal(HttpStatusCode.Conflict, await workspace.SubmitAsync(boardId, job));
            Assert.Equal(HttpStatusCode.Conflict, await Consult("architect"));
            var current = await Current();
            Assert.True(current.Live);
            Assert.Equal("consult-security", Assert.Single(current.Job.Running.Keys));
            Assert.Equal("needs-human", current.Job.Stage);
            Assert.Equal(3, current.Job.Workflow!.Visit);
            Assert.Equal(question, current.Job.Note);
        }
        finally { File.Delete(hold); }
        Assert.Equal(waiting, (await AdviceFrom("security")).ActionIds);

        Assert.Equal(HttpStatusCode.Accepted, await Consult("reader"));
        const string noAdvicePrefix = "No advice from Reader: ";
        var noAdvice = await WaitFor("empty reader consultation", e =>
            !e.Live && e.Job.Events.Any(v => v.Text.StartsWith(noAdvicePrefix, StringComparison.Ordinal)));
        Assert.Equal(waiting, noAdvice.ActionIds);
        Assert.Equal("error", Assert.Single(noAdvice.Job.Steps, step => step.Step == "consult-reader").Status);
        Assert.Equal(3, noAdvice.Job.Workflow!.Visit);
        Assert.Equal(question, noAdvice.Job.Note);
        Assert.Matches(@"see logs/3-consult-reader-[0-9a-f]{32}\.log$",
            noAdvice.Job.Events.First(e => e.Text.StartsWith(noAdvicePrefix, StringComparison.Ordinal)).Text);

        File.WriteAllText(hold, "");
        try
        {
            Assert.Equal(HttpStatusCode.Accepted, await Consult("reader"));
            var consulting = await WaitFor("running reader consultation", e => e.Live && e.Job.Running.ContainsKey("consult-reader"));
            Assert.Equal(HttpStatusCode.Accepted, await workspace.SubmitAsync(boardId, consulting.Job, stop: true));
            var stopped = await WaitFor("stopped consultation", e => !e.Live && e.Job.Events.Any(v => v.Text == noAdvicePrefix + "stopped by the owner"));
            Assert.Contains(stopped.Job.Steps, step => step.Step == "consult-reader" && step.Status == "stopped");
            Assert.Equal(waiting, stopped.ActionIds);
            Assert.Equal(3, stopped.Job.Workflow!.Visit);
            Assert.Equal(question, stopped.Job.Note);
        }
        finally { File.Delete(hold); }

        Assert.Equal(HttpStatusCode.Accepted, await workspace.SubmitAsync(boardId, job, remember: true));
        for (var visit = 4; visit <= 6; visit++)
            await WaitFor($"resumed card to reach visit {visit}", entry => entry.Job.Workflow!.Visit >= visit);
        await WaitFor("next three visits to reach the limit", e => e.Job.Stage == "needs-human" && e.Job.Workflow!.Visit == 6);
        var note = File.ReadAllText(Path.Combine(folder, "memory/decision-001-3.md"));
        Assert.Contains($"card: \"{job.Id}\"", note);
        Assert.Contains("Approved.", note);
        var prompt = File.ReadAllText(Assert.Single(workspace.CardFiles(job.Id + "/visit-5/looper.prompt.txt")));
        Assert.Contains("Standing decisions from the owner", prompt);
        Assert.Contains("Approved.", prompt);
        var structure = await workspace.MapAsync(("id", boardId), ("view", "structure"));
        Assert.Equal(["decision-001-3"], structure["memory"]!.AsArray().Select(m => (string?)m!["id"]));
        Assert.Equal(HttpStatusCode.BadRequest, (await workspace.StartAsync(boardId, "Invalid CLI", tool: "../bogus")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await workspace.StartAsync(boardId, "Model without CLI", tool: null, model: "gpt-5.5")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await workspace.StartAsync(boardId, "Invalid model", tool: "codex", model: "bad model!")).Status);
        var next = await workspace.RunAsync(boardId, "From the dashboard");
        Assert.StartsWith("002-", next.Id);
        Assert.Equal("needs-human", next.Stage);
        Assert.Equal("gpt-5.5", next.Workflow!.StartingModel);
        foreach (var entry in (await workspace.BoardAsync("guarded")).Jobs)
            Assert.Equal(HttpStatusCode.Accepted, await workspace.SubmitAsync(boardId, entry.Job, cancel: true));
    }
}

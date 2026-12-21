using System.Net;
using Xunit;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;

namespace Kugg.Browser.Tests.Features.Agents;

public sealed class AgentControlTests
{
    [Fact]
    public async Task OwnerStopsStalledOrLoopingAgentsAnswersQuestionsAndRoutesByToolExitCode()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var folder = await workspace.TransferBoardAsync("stoppable", "done", "Finish?");
        WorkflowBoards.Slow(folder);
        var boardId = (await workspace.BoardAsync("stoppable")).Id;
        Assert.Equal(HttpStatusCode.Accepted, (await workspace.StartAsync(boardId, "Stuck card")).Status);
        async Task<CardEntry?> Current() => (await workspace.BoardAsync("stoppable")).Jobs.SingleOrDefault();
        var running = await WorkflowWorkspace.WaitForAsync(async () =>
        {
            var entry = await Current();
            return entry?.Live == true && entry.Job.Running.ContainsKey("slow") ? entry : null;
        }, "stalled agent to start");
        Assert.Equal(["stop"], running.ActionIds);
        Assert.Equal(HttpStatusCode.Accepted, await workspace.SubmitAsync(boardId, running.Job, stop: true));
        var stopped = await WorkflowWorkspace.WaitForAsync(async () => await Current() is { Live: false } entry ? entry : null,
            "stalled agent to stop");
        Assert.Equal("act", stopped.Job.Stage);
        Assert.Null(stopped.Job.Ended);
        Assert.Equal(["resume", "instructions", "cancel"], stopped.ActionIds);
        Assert.Contains(stopped.Job.Events, e => e.Text == "Stopped by the owner in act");
        Assert.Equal(HttpStatusCode.Conflict, await workspace.SubmitAsync(boardId, stopped.Job, stop: true));
        Assert.Equal(HttpStatusCode.Accepted, await workspace.SubmitAsync(boardId, stopped.Job, cancel: true, interruptedAt: stopped.Job.Updated));
        await WorkflowWorkspace.UntilAsync(async () => (await Current())?.Job.Decision == "cancelled");

        WorkflowBoards.Circler(folder);
        var circling = await workspace.RunAsync(boardId, "Circling card");
        Assert.Equal("failed", circling.Stage);
        Assert.Contains("same call over and over", circling.Note);
        Assert.Equal(["looping", "looping"], circling.Steps.Select(s => s.Status));
        var entry = (await workspace.BoardAsync("stoppable")).Jobs.Single(e => e.Job.Id == circling.Id);
        Assert.Equal(["resume", "instructions", "cancel"], entry.ActionIds);
        Assert.Contains("Do not repeat that command", File.ReadAllText(Assert.Single(workspace.CardFiles(circling.Id + "/visit-1/circler.prompt.txt"))));

        WorkflowBoards.BranchChecks(folder);
        var refused = await workspace.StartAsync(boardId, "Painted card", reference: "a & b");
        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.StartsWith("A reference is", refused.Text);
        Assert.DoesNotContain((await workspace.BoardAsync("stoppable")).Jobs, e => e.Job.Title == "Painted card");
        var asking = await workspace.RunAsync(boardId, "Painted card", reference: "demo:PAINT-7");
        Assert.Equal("needs-human", asking.Stage);
        Assert.Equal("Which colour should it be?", asking.Note);
        Assert.Equal("ask", asking.Workflow!.PausedAt);
        Assert.Equal("ask", asking.Workflow.Destination);
        Assert.Equal(HttpStatusCode.Accepted, await workspace.SubmitAsync(boardId, asking, answer: "cancel"));
        var painted = await workspace.SettledAsync(boardId, asking.Id);
        Assert.Equal("done", painted.Stage);
        Assert.Equal("demo:PAINT-7", painted.Reference);
        Assert.Equal(["ASK", "completed", "GREEN", "RED"], painted.Events.Select(e => e.Outcome).OfType<string>());
        Assert.Equal("Painted it cancel.", File.ReadAllText(Assert.Single(workspace.CardFiles(asking.Id + "/visit-2/asker.md"))));
        var probe = File.ReadAllText(Assert.Single(workspace.CardFiles(asking.Id + "/visit-3/probe.md")));
        Assert.Contains("exited with 0", probe);
        Assert.Contains("came-from demo:PAINT-7", probe);
    }
}

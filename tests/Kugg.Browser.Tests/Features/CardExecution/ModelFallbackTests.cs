using System.Net;
using Xunit;
using Kugg.Domain.Cards;

namespace Kugg.Browser.Tests.Features.CardExecution;

public sealed class ModelFallbackTests
{
    [Fact]
    public async Task SequentialAgentsInheritModelsRetryWithFallbackAndResumeFromSnapshot()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var existing = await workspace.RunAsync(workspace.Source.Id, "Reject duplicate");
        var folder = await workspace.AddBoardAsync("neighbor", template: false);
        WorkflowBoards.Neighbor(folder);
        var boardId = (await workspace.BoardAsync("neighbor")).Id;
        var failed = await workspace.RunAsync(boardId, "Sequence", model: "inherited");
        Assert.Equal(failed.Id, Assert.Single((await workspace.BoardAsync("neighbor")).Jobs).Job.Id);
        Assert.Equal("failed", failed.Stage);
        Assert.Equal("read", failed.FailedAt);
        File.WriteAllText(Path.Combine(folder, "board.yaml"), "id: neighbor\nname: Neighbor\nstart: read\ncolumns:\n  - \n");
        // An external YAML edit reaches the snapshot cache through the file watcher.
        await WorkflowWorkspace.UntilAsync(async () =>
            !string.IsNullOrEmpty((await workspace.BoardAsync("neighbor")).ConfigurationError));
        var healthy = await workspace.BoardAsync("dark-factory");
        Assert.Equal(workspace.Source.Id, healthy.Id);
        Assert.Equal(existing.Id, Assert.Single(healthy.Jobs).Job.Id);
        Assert.Equal(HttpStatusCode.Accepted, await workspace.SubmitAsync(boardId, failed, answer: "", interruptedAt: failed.Updated));
        var completed = await workspace.SettledAsync(boardId, failed.Id);
        Assert.Equal("done", completed.Stage);
        var first = Assert.Single(completed.Steps, step => step.Step == "first");
        Assert.Equal("card", first.ModelSource);
        Assert.Contains(completed.Steps, step => step.Step == "second" && step.ModelSource == "member fallback");
    }
}

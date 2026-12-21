using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Decisions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Storage;

namespace Kugg.UnitTests.Features.CardExecution;

public sealed class CardTypeDecisionTests
{
    [Fact]
    public async Task AnAdapterReceivesTheOriginalRequestAndCanReturnAnotherOfferedType()
    {
        var ws = WorkspaceSetup.Create("Choice " + Guid.NewGuid().ToString("N"), template: "dark-factory");
        try
        {
            const string request = "Export used to work.\nNow the file is empty.";
            var board = BoardDefinition.Load(Workspaces.BoardFolder(ws, "dark-factory"));
            var step = board.Steps[board.Board.Start];
            var job = new Card { Id = "001", Title = "Export", Base = "", Branch = "", Stage = step.Id };
            var folder = CardStore.Runtime(ws.Folder, "dark-factory").JobDirectory(job.Id);
            var visit = Directory.CreateDirectory(Path.Combine(folder, "visit-1")).FullName;
            var task = new StepDelivery.MemberTask(board, job, step, Assert.Single(step.Agents), visit);
            File.WriteAllText(Path.Combine(folder, "feature.md"), request);
            File.WriteAllText(task.Output + ".type", "task");
            var sut = Assert.IsType<CardTypeDecision>(CardTypeDecision.For(task));
            var tool = new DecisionTool((input, _) =>
            {
                Assert.Equal(request, input.Input);
                Assert.Equal("task", input.Choice);
                Assert.Equal(board.CardTypes.Keys.Order(), input.Choices.Select(o => o.Id).Order());
                return Task.FromResult(new DecisionResult("bug"));
            });

            var result = await sut.ReadAsync(task, folder, tool, TestContext.Current.CancellationToken);

            Assert.Equal("bug", result);
            Assert.Equal("task", File.ReadAllText(task.Output + ".type"));
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }
}

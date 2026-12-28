using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.CardExecution;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.UnitTests.Domain.Cards;

public sealed class CardQuestionsTests : IDisposable
{
    private const string Key = "orchard";
    private const string CardId = "001-pears";
    private readonly string _root = TestWorkspace.NewCheckout("kugg-questions-");
    private readonly BoardRuntime _store;

    public CardQuestionsTests()
    {
        TestWorkspace.CreateEmptyBoard(_root, Kugg.Features.WorkspaceFolders.WorkspaceRepos.WorkspaceOf(_root)!, Key);
        _store = CardStore.Runtime(_root, Key);
    }

    public void Dispose()
    {
        TestWorkspace.DeleteDirectory(BoardFolders.StateFolder(_root, Key));
        TestWorkspace.DeleteCheckout(_root);
    }

    private static BoardDefinition Definition(params StepDefinition[] steps) => new()
    {
        Folder = ".", ReadSource = _ => "",
        Board = new(Key, "Orchard", steps[0].Id, [], 60),
        Steps = steps.ToDictionary(step => step.Id),
    };

    private static StepDefinition Step(string id, string to, string? rework = null) => new()
    {
        Id = id, Name = id,
        Routes = [new() { Outcome = "NEXT", To = to, Approval = new() { Mode = "always", Question = "Continue?", OnRework = rework } }],
    };

    private Card Waiting(BoardDefinition definition, string step, string outcome)
    {
        Directory.CreateDirectory(_store.JobDirectory(CardId));
        var card = new Card
        {
            Id = CardId, Title = "Pears", Base = "", Branch = "", Stage = step, QualityEvents = [],
            Workflow = new() { Workspace = Key, VisitLimit = 60, Visit = 3 },
        };
        Workflow.FollowRoute(card, new(definition, Key, new HashSet<string>()), definition.Steps[step], new(outcome, "The report"));
        _store.Board.Update(state => { state.Jobs.Clear(); state.Jobs.Add(card); });
        return card;
    }

    private Card Answer(Card card, BoardDefinition definition, bool rework = false) =>
        new CardQuestions(_store).ApplyAnswer(card, "It belongs here. Look again.", rework, definition, Key, "Eva");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ApplyAnswer_HasTheJobLookedAtAgain_When_AnAgentSuggestedRejectingIt(bool rework)
    {
        // Arrange
        var definition = Definition(Step("sort", Stage.Rejected, "weigh"), Step("weigh", "done"));
        var waiting = Waiting(definition, "sort", "NEXT");

        // Act
        var sut = Answer(waiting, definition, rework);

        // Assert
        Assert.Equal(("weigh", null), (sut.Stage, sut.Ended));
        Assert.Equal("rework", Assert.Single(sut.Interactions).Action);
        Assert.Equal("It belongs here. Look again.",
            File.ReadAllText(Path.Combine(_store.JobDirectory(CardId), Assert.Single(sut.Feedback))));
    }

    [Theory]
    [InlineData("pack", "weigh", false, "pack", "answered")]
    [InlineData("pack", "weigh", true, "weigh", "rework")]
    [InlineData("done", "weigh", false, "done", "answered")]
    [InlineData("rejected", null, false, "rejected", "answered")]
    public void ApplyAnswer_FollowsTheChosenAction_When_ThereIsNoRejectionToReconsider(
        string to, string? onRework, bool rework, string expected, string action)
    {
        // Arrange
        var definition = Definition(Step("sort", to, onRework), Step("weigh", "done"), Step("pack", "done"));
        var waiting = Waiting(definition, "sort", "NEXT");

        // Act
        var sut = Answer(waiting, definition, rework);

        // Assert
        Assert.Equal(expected, sut.Stage);
        Assert.Equal(action, Assert.Single(sut.Interactions).Action);
    }

    [Theory]
    [InlineData("enterprise", "orchestrator")]
    [InlineData("dark-factory", "dark-factory")]
    [InlineData("github-factory", "github-factory")]
    [InlineData("bug-factory", "bug-factory")]
    [InlineData("ux-factory", "ux-factory")]
    public void ApplyAnswer_KeepsTheShippedPromiseToLookAgain(string template, string board)
    {
        // Arrange
        var files = BoardTemplate.Materialize(template, false).Single(b => b.Board == board).Files;
        var steps = files.Where(f => f.Key.StartsWith("steps/", StringComparison.Ordinal))
            .Select(f => BoardDefinition.Parse<StepDefinition>(board, f.Key, f.Value)).ToArray();
        var definition = Definition(steps);
        var suggestions = steps.SelectMany(step => step.Routes, (step, route) => (step, route))
            .Where(s => s.route.To == Stage.Rejected && s.route.Approval?.OnRework != null).ToList();
        Assert.NotEmpty(suggestions);
        Assert.All(suggestions, suggestion =>
        {
            var waiting = Waiting(definition, suggestion.step.Id, suggestion.route.Outcome);

            // Act
            var sut = Answer(waiting, definition);

            // Assert
            Assert.Equal((suggestion.route.Approval!.OnRework, null), (sut.Stage, sut.Ended));
        });
    }
}

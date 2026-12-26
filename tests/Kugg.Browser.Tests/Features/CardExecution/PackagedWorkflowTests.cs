using System.Net;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Infrastructure.Storage;

namespace Kugg.Browser.Tests.Features.CardExecution;

// Exercise the installed boards and scripted CLI through HTTP. Only UI cases open a browser.
[Trait("Category", "PackagedWorkflow")]
public sealed class SpecialistIntakeTests
{
    [Theory]
    [InlineData(GreetingCase.StandaloneBug, "bug-factory", "Repair the missing greeting", "bug", "merged")]
    [InlineData(GreetingCase.StandaloneDesign, "ux-factory", "Design the greeting", "story", "needs-human")]
    public async Task SpecialistIntakeClassifiesAndRunsWithoutAnOrchestrator(GreetingCase scenario, string templateId, string request, string type, string stage)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(greeting: scenario);
        var created = await ws.PostAsync("/api/board-editor/create", new
        {
            repository = ws.Source.RepositoryId, id = "studio", name = "Studio", template = true, templateId
        });
        Assert.True(created.Status == HttpStatusCode.OK, created.Text);
        var board = await ws.BoardAsync("studio");
        var card = await ws.RunAsync(board.Id, request, auto: true);
        Assert.True(card.Stage == stage, card.Note);
        Assert.Equal(type, card.Type);
        Assert.Equal("studio", Assert.Single(card.BoardVersions.Keys));
        Assert.DoesNotContain(card.Steps, step => step.Step == "dispatcher");
        if (type == "bug")
        {
            Assert.Equal(2, card.Steps.Count(s => s.Step == "fixer"));
            // Documentation can add another revision. Each verification needs fresh checks.
            var evidence = card.Steps.Where(s => s.Step is "checks" or "verifier").ToArray();
            Assert.True(evidence.Length >= 4);
            Assert.All(evidence.Chunk(2), (pair, index) => Assert.Collection(pair,
                check => Assert.Equal(("checks", "PASS"), (check.Step, check.Outcome)),
                verdict => Assert.Equal(("verifier", index == 0 ? "CHANGES" : "PASS"), (verdict.Step, verdict.Outcome))));
            Assert.Contains(card.Steps, step => step.Step == "merge");
            Assert.Equal("Hello.\n", await ws.GitAsync("show", "main:greeting.txt"));
        }
        else
        {
            Assert.Equal("present", card.Workflow!.PausedAt);
            Assert.Equal("Needs you", card.Workflow.QuestionColumn);
            Assert.Equal(HttpStatusCode.Accepted, await ws.SubmitAsync(board.Id, card));
            var approved = await ws.SettledAsync(board.Id, card.Id);
            Assert.Equal("done", approved.Stage);
            Assert.DoesNotContain(approved.Steps, step => step.Step is "builder" or "checks" or "pr-create" or "merge");
            Assert.False(File.Exists(Path.Combine(ws.Repo, "greeting.txt")));
        }
    }
}

[Trait("Category", "PackagedWorkflow")]
public sealed class EnterpriseDeliveryTests
{
    [Fact]
    public async Task ReviewWaitsForEverySpecialistAndKeepsCorrectionsWhenAsking()
    {
        // Arrange
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true, greeting: GreetingCase.Story);
        var started = await ws.StartAsync(ws.Source.Id, "Conflicting review findings", auto: true);
        Assert.True(started.Status == HttpStatusCode.Accepted, started.Text);

        // Act
        var waiting = await ws.NextStopAsync();

        // Assert
        Assert.Equal("review", waiting.Workflow!.PausedAt);
        var reports = waiting.Steps.Where(s => s.WorkspaceRun?.StepId == "specialists").ToList();
        Assert.Equal(5, reports.Count);
        Assert.Contains(reports, s => s.Outcome == "CHANGES");
        Assert.Contains(reports, s => s.Outcome == "UNCLEAR");
        Assert.DoesNotContain(reports, s => s.Outcome == "ASK");
        var decision = Assert.Single(waiting.Steps, s => s.Step == "reviewer");
        Assert.All(reports, s => Assert.True(s.Ended <= decision.Started));
        Assert.Contains("punctuation", waiting.Note);
        Assert.Equal(HttpStatusCode.Accepted, await ws.SubmitAsync("demo-workspace/dark-factory", waiting, "Use a period."));
        var done = await ws.NextStopAsync(waiting.Workflow.Visit);
        Assert.Equal("merged", done.Stage);
        Assert.Equal(["ASK", "CHANGES", "PASS"], done.Steps.Where(s => s.Step == "reviewer").Select(s => s.Outcome));
        var rounds = done.Steps.Where(s => s.WorkspaceRun?.StepId == "specialists").Chunk(5).ToArray();
        Assert.Equal(2, rounds.Length);
        Assert.All(rounds, round =>
        {
            Assert.Equal(["code", "health", "observability", "security", "test"], round.Select(s => s.Step).Order());
            Assert.All(round, s => Assert.DoesNotContain("workflow/acceptance", s.Skills));
        });
        var final = done.Steps.Last(s => s.Step == "reviewer");
        Assert.All(rounds[^1], s => Assert.True(s.Ended <= final.Started));
        Assert.Contains("workflow/acceptance", final.Skills);
    }

    [Theory]
    [InlineData(GreetingCase.Story, "Add a greeting", "story")]
    [InlineData(GreetingCase.Issue, "issue: Missing greeting", "issue")]
    [Trait("Category", "Smoke")]
    public async Task TheSameCardTravelsFromIntakeToSharedReview(GreetingCase scenario, string request, string type)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true, greeting: scenario);
        var started = await ws.StartAsync(ws.Source.Id, request, auto: true);
        Assert.True(started.Status == HttpStatusCode.Accepted, started.Text);
        var id = started.Text.Trim() + "~orchestrator";

        var card = await ws.NextStopAsync();
        await AssertDeliveryAsync(ws, card, id, type);
    }

    internal static async Task AssertDeliveryAsync(WorkflowWorkspace ws, Card card, string id, string type)
    {
        Assert.Equal("merged", card.Stage);
        Assert.Equal(id, card.Id);
        Assert.Equal(type, card.Type);
        Assert.Equal("dark-factory", card.Workflow!.CurrentWorkspace);
        Assert.Empty((await ws.BoardAsync("orchestrator")).Jobs);
        Assert.Empty((await ws.BoardAsync("bug-factory")).Jobs);
        Assert.Single((await ws.BoardAsync("dark-factory")).Jobs);
        Assert.Contains(card.Events, e => e.StepId == "intake" && e.Outcome == type.ToUpperInvariant());
        Assert.Contains(card.CardFields!, f => f.Id == "classification");
        Assert.Contains(card.CardFields!, f => f.Id == "acceptance" && f.Scenarios?.Count == 1);
        Assert.Contains(card.Events, e => e.StepId == "review" && e.Outcome == "PASS");
        Assert.Contains(card.Events, e => e.StepId == "pr" && e.Destination == "specialists");
        Assert.Contains(card.Events, e => e.StepId == "specialists" && e.Destination == "review");
        if (type == "story")
        {
            Assert.DoesNotContain("bug-factory", card.BoardVersions.Keys);
            Assert.Contains(card.Events, e => e.StepId == "spec" && e.Outcome == "READY_TO_BUILD");
            Assert.Single(card.Steps, s => s.Step == "spec-writer");
            var criterion = Assert.Single(card.CardFields!.Single(f => f.Id == "acceptance").Scenarios!);
            Assert.Equal("AC-1", criterion.Id);
            Assert.Contains("final character must be a period", criterion.Then);
            Assert.Equal(2, card.Steps.Count(s => s.Step == "builder"));
            Assert.Equal(["CHANGES", "PASS"], card.Steps.Where(s => s.Step == "reviewer").Select(s => s.Outcome));
            Assert.Contains(card.Events, e => e.StepId == "review" && e.Outcome == "CHANGES" && e.Destination == "build");
            Assert.Equal("Hello.\n", await ws.GitAsync("show", "main:greeting.txt"));
        }
        else
        {
            Assert.Contains("bug-factory", card.BoardVersions.Keys);
            Assert.Contains(card.CardFields!, f => f.Id == (type == "bug" ? "reproduction" : "problem"));
            Assert.DoesNotContain(card.Steps, s => s.Step == "spec-writer");
            Assert.Equal(2, card.Steps.Count(s => s.Step == "fixer"));
            Assert.DoesNotContain(card.Steps, s => s.Step == "checks" && s.WorkspaceRun?.Workspace == "bug-factory");
            Assert.Equal(["CHANGES", "PASS"], card.Steps.Where(s => s.Step == "verifier").Select(s => s.Outcome));
            Assert.Contains(card.Events, e => e.StepId == "verify" && e.Destination == "workspace/dark-factory/pr");
            Assert.Equal("Hello.\n", await ws.GitAsync("show", "main:greeting.txt"));
            if (type == "issue")
            {
                Assert.Equal(["CHANGES", "PASS"], card.Steps.Where(s => s.Step == "reviewer").Select(s => s.Outcome));
                Assert.Contains(card.Events, e => e.StepId == "review" && e.Destination == "build");
                Assert.Equal(2, card.Steps.Count(s => s.Step == "pr-create"));
            }
        }
    }
}

[Trait("Category", "PackagedWorkflow")]
public sealed class EnterpriseIntakeTests
{
    [Fact]
    public async Task ServiceWorkReachesSpecificationWithoutAVisualDecision()
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true, greeting: GreetingCase.Service);
        var started = await ws.StartAsync(ws.Source.Id, "Add a greeting endpoint", auto: true);
        Assert.True(started.Status == HttpStatusCode.Accepted, started.Text);
        var card = await ws.NextStopAsync();
        Assert.Equal("merged", card.Stage);
        Assert.Equal("dark-factory", card.Workflow!.CurrentWorkspace);
        Assert.DoesNotContain("ux-factory", card.BoardVersions.Keys);
        Assert.Contains(card.Events, e => e.StepId == "intake" && e.Destination == "workspace/dark-factory/spec");
        Assert.Contains(card.Steps, step => step.Step == "builder");
    }

    [Theory]
    [InlineData(GreetingCase.DirectEdit, "Update the documentation", "DIRECT_BUILD")]
    [InlineData(GreetingCase.ScopeDecision, "Update code and documentation", "TASK")]
    [InlineData(GreetingCase.Documentation, "Document the greeting", "STORY")]
    public async Task WordingAndCodeShareBuildPublicationAndReview(GreetingCase scenario, string request, string route)
    {
        await using var ws = await WorkflowWorkspace.CreateAsync(freshDemo: true, greeting: scenario);
        var started = await ws.StartAsync(ws.Source.Id, request, auto: true);
        Assert.True(started.Status == HttpStatusCode.Accepted, started.Text);
        var card = await ws.NextStopAsync();
        var direct = route == "DIRECT_BUILD";
        Assert.Contains(card.Events, e => e.StepId == "intake" && e.Outcome == route &&
            e.Destination == "workspace/dark-factory/" + (direct ? "build" : "spec"));
        Assert.Empty((await ws.BoardAsync("orchestrator")).Jobs);
        if (route == "TASK")
        {
            Assert.Equal("spec", card.Workflow!.PausedAt);
            Assert.False(File.Exists(Path.Combine(ws.Repo, "docs", "greeting.md")));
            return;
        }
        Assert.Equal("merged", card.Stage);
        string[] expected = direct ? ["intake", "builder", "pr-create", "reviewer", "merge"]
            : ["intake", "spec-writer", "builder", "pr-create", "reviewer", "merge"];
        Assert.Equal(expected, card.Steps.Where(s => s.WorkspaceRun?.StepId != "specialists").Select(s => s.Step));
        var panel = card.Steps.Where(s => s.WorkspaceRun?.StepId == "specialists").ToList();
        Assert.Equal(["code", "health", "observability", "security", "test"], panel.Select(s => s.Step).Order());
        Assert.All(panel, s => Assert.DoesNotContain("workflow/acceptance", s.Skills));
        var decision = Assert.Single(card.Steps, s => s.Step == "reviewer");
        Assert.Contains("workflow/acceptance", decision.Skills);
        Assert.DoesNotContain("review/repository-health", decision.Skills);
        Assert.Contains("Updated wording.", await ws.GitAsync("show", "main:docs/greeting.md"));
    }
}

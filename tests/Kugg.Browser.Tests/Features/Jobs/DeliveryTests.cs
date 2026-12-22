using System.Net;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Jobs;

public sealed class DeliveryTests(BrowserFixture browser)
{
    [Fact]
    public async Task ScriptedReviewReturnsToBuildAndRequiresFreshEvidenceBeforeMerge()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        ConfigureDeliveryBoard(workspace);
        var job = await workspace.RunAsync(workspace.Source.Id, "Direct greeting with review");
        Assert.True(job.Stage == "merged", job.Note);
        var afterHealth = job.Steps.SkipWhile(s => s.Step != "health").ToList();
        Assert.Equal("CHANGES", afterHealth.First().Outcome);
        Assert.Equal(["builder", "checks", "acceptance"], afterHealth.Skip(1).TakeWhile(s => s.Step != "health")
            .Where(s => s.Step is "builder" or "checks" or "acceptance").Select(s => s.Step));
        Assert.Equal("PASS", afterHealth.Last(s => s.Step == "health").Outcome);

        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/#view-boards");
        await page.Locator($".card[data-job='{job.Id}'] .open-btn").ClickAsync();
        await page.Locator("#drawer [data-tab=reports]").ClickAsync();
        var reports = page.Locator("#d-doc");
        await Expect(reports.Locator("[data-file='summary.md']")).ToContainTextAsync("Code Health 10.0/10");
        await Expect(reports.Locator("summary .report-rating").Filter(new() { HasText = "8.5/10" })).ToBeVisibleAsync();
        Assert.Equal(["pr.changes", "pr.created", "pr.human", "pr.merged"], job.Milestones!.Select(m => m.Name).Order());
        Assert.Collection(job.QualityEvents!.Where(e => e.Step == "approve" && e.Kind == "decision"),
            e => Assert.True(e is { Result: "failed", Rework: true }),
            e => Assert.True(e is { Result: "passed", Rework: false }));
        Assert.Equal(["CHANGES", "APPROVED"],
            job.Steps.Where(s => s.Step == "approver").Select(s => s.Outcome));
        Assert.Equal(["builder", "checks", "acceptance", "code", "pr-create"],
            job.Steps.SkipWhile(s => s.Step != "approver").Skip(1).TakeWhile(s => s.Step != "approver")
                .Where(s => s.Step is "builder" or "checks" or "acceptance" or "code" or "pr-create")
                .Select(s => s.Step));
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task PackagedCliInstallsLaunchersAndMergesAfterHumanRework()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync(alreadyLinked: true);
        var boardId = workspace.Source.Id;
        async Task<CardEntry> Entry() => Assert.Single((await workspace.BoardAsync("dark-factory")).Jobs);
        foreach (var launcher in new[] { ".claude", ".agents" })
            Assert.Contains("name: factory", File.ReadAllText(Path.Combine(workspace.Repo, launcher, "skills/factory/SKILL.md")));
        ConfigureDeliveryBoard(workspace);
        var folder = workspace.Folder("dark-factory");
        File.AppendAllText(Path.Combine(folder, "card-types/task.yaml"),
            "\n  - id: decision\n    label: Approval summary\n    type: markdown\n    description: Record the approval decision.\n    fillAt: approve\n    writer: approver\n");
        var paused = await workspace.RunAsync(boardId, "Risky greeting", auto: true);
        Assert.Equal(paused.Id, (await Entry()).Job.Id);
        Assert.Equal("needs-human", paused.Stage);
        Assert.Equal("spec", paused.Workflow!.PausedAt);
        await workspace.CheckUiAsync(browser, "--rework", paused.Id);

        var revision = await WorkflowWorkspace.WaitForAsync(async () =>
        {
            var entry = await Entry();
            var card = entry.Job;
            return !entry.Live && card.Stage == "needs-human" && card.Workflow!.Visit > paused.Workflow.Visit ? card : null;
        }, "revised specification to accept an answer");
        Assert.Equal(HttpStatusCode.Conflict, await workspace.SubmitAsync(boardId, paused));
        Assert.Equal(HttpStatusCode.Accepted, await workspace.SubmitAsync(boardId, revision));

        var first = await WorkflowWorkspace.WaitForAsync(async () =>
        {
            var entry = await Entry();
            var card = entry.Job;
            if (card.Workflow!.Visit != revision.Workflow!.Visit)
                Assert.True(card.Stage is not ("failed" or "needs-human"), card.Note);
            return !entry.Live && card.Stage == "merged" ? card : null;
        }, "approved work to merge", seconds: 100);
        Assert.Equal("Factory test", first.StartedBy);
        Assert.Equal("Card: Risky greeting", first.Title);
        Assert.Equal("task", first.Type);
        Assert.Equal(40, first.MergeCommit?.Length);
        Assert.Contains(workspace.CardFiles(first.Id + "/visit-*/spec-writer.prompt.txt"),
            path => File.ReadAllText(path).Contains("the owner's answer or change request"));

        Assert.Collection(first.CardFields!,
            objective =>
            {
                Assert.Equal("objective", objective.Id);
                Assert.Equal("Write a greeting.", objective.Text);
            },
            acceptance =>
            {
                Assert.Equal(first.CardFields![0].Visit, acceptance.Visit);
                Assert.Equal(new CardScenario("AC-1", "a fresh checkout", "I read greeting.txt", "I see Hello.", "inspection — greeting.txt"),
                    Assert.Single(acceptance.Scenarios!));
            },
            approval =>
            {
                Assert.Equal("decision", approval.Id);
                Assert.Equal("Ready to merge.", approval.Text);
                Assert.True(approval.Visit > first.CardFields![1].Visit);
            });
        var steps = first.Steps.Select(s => s.Step).ToHashSet();
        foreach (var expected in new[] { "intake", "spec-writer", "critic", "builder", "checks", "acceptance", "docs", "pr-create", "approver", "merge",
            "security", "test", "code", "observability", "health", "accessibility" })
            Assert.Contains(expected, steps);
        Assert.Contains(first.Events, e => e.Outcome == "PASS" && e.StepId == "gate");
        Assert.Contains("Code Health 10.0/10", File.ReadAllText(Assert.Single(workspace.CardFiles(first.Id + "/summary.md"))));
        var security = first.Steps.First(s => s.Step == "security");
        Assert.Equal("PASS", security.Outcome);
        Assert.Contains("review/security-review", security.Skills);
        Assert.Equal("PASS", first.Steps.First(s => s.Step == "checks").Outcome);
        await WaitForCleanCheckout(workspace, first);
        var greeting = Path.Combine(workspace.Repo, "greeting.txt");
        Assert.Equal("Hello Risky greeting", File.ReadAllText(greeting).Trim());
        var checks = first.Events.Where(e => e.StepId == "gate" && e.Outcome == "PASS").ToArray();
        Assert.Equal(2, checks.Length);
        Assert.All(checks, e => Assert.NotNull(e.Comparison));
        Assert.NotEqual(checks[0].Comparison, checks[1].Comparison);
        Assert.Equal(["UPDATED", "UNCHANGED"], first.Steps.Where(s => s.Step == "docs").Select(s => s.Outcome));
        var reports = workspace.CardFiles($"{first.Id}/visit-*/checks.md").ToList();
        Assert.Equal(2, reports.Count);
        Assert.All(reports, file => Assert.StartsWith("GATE: PASS", File.ReadAllText(file)));
    }

    [Fact]
    public async Task RejectedCardLeavesACleanCheckoutForTheNextAutomaticDelivery()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var boardId = workspace.Source.Id;
        ConfigureDeliveryBoard(workspace);
        var rejected = await workspace.RunAsync(boardId, "Reject duplicate");
        Assert.Equal("rejected", rejected.Stage);
        Assert.Equal("Already up to date.", rejected.Note);
        await WaitForCleanCheckout(workspace, rejected);

        var fast = await workspace.RunAsync(boardId, "Direct greeting");
        Assert.Equal(fast.Id, (await workspace.BoardAsync("dark-factory")).Jobs[^1].Job.Id);
        Assert.True(fast.Stage == "merged", fast.Note);
        Assert.DoesNotContain(fast.Events, e => e.Text.StartsWith("Waiting for a response", StringComparison.Ordinal));
        Assert.Contains(fast.Events, e => e.StepId == "intake" && e.Outcome == "DIRECT_BUILD");
        Assert.DoesNotContain(fast.Steps, s => s.Step is "spec-writer" or "critic");
        foreach (var member in new[] { "builder", "checks", "acceptance", "security", "approver", "merge" })
            Assert.Contains(fast.Steps, s => s.Step == member);
        Assert.Equal("Hello Direct greeting", File.ReadAllText(Path.Combine(workspace.Repo, "greeting.txt")).Trim());
    }

    private static Task WaitForCleanCheckout(WorkflowWorkspace workspace, Card card) => WorkflowWorkspace.UntilAsync(async () =>
        !Directory.Exists(card.Worktree) && !(await workspace.GitAsync("branch", "--list", card.Branch)).Contains(card.Branch));

    private static void ConfigureDeliveryBoard(WorkflowWorkspace workspace)
    {
        File.WriteAllText(Path.Combine(workspace.Folder("dark-factory"), "config.md"), "## Test commands\n- `git --version`\n");
        // The deterministic reviewers wait for each other before reporting.
        workspace.AddAccessibilityReviewer();
    }
}

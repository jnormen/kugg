using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using static Microsoft.Playwright.Assertions;
using Xunit;

namespace Kugg.Browser.Tests.Features.Jobs;

public sealed class HandoffTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SimulatorsSkipEachDisabledVisitAndPauseBeforeRepeatingWork(bool editor)
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var folder = await workspace.TransferBoardAsync("reeds", "done", "Go?");
        var file = Path.Combine(folder, "board.yaml");
        File.WriteAllText(file, File.ReadAllText(file).Replace("./steps/act.yaml]", "./steps/act.yaml, ./steps/sing.yaml]"));
        File.WriteAllText(Path.Combine(folder, "steps/act.yaml"), """
            id: act
            name: Act
            disabled: true
            whenDisabled: NEXT
            agents:
              - id: worker
                skill: code
            routes:
              - outcome: BYPASS
                when: No music needed.
                to: done
              - outcome: NEXT
                when: Ready to sing.
                to: sing
            """);
        File.WriteAllText(Path.Combine(folder, "steps/sing.yaml"), """
            id: sing
            name: Sing
            askAfterVisits: 1
            agents:
              - id: artist
                skill: code
            routes:
              - outcome: AGAIN
                when: Another verse is needed.
                to: act
              - outcome: FINISH
                when: Song is complete.
                to: done
            """);
        var id = (await workspace.BoardAsync("reeds")).Id;
        var map = await workspace.MapAsync(("id", id));
        Assert.Equal(2, map["steps"]!.AsArray().Count);
        var board = Uri.EscapeDataString(id);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        page.PageError += (_, error) => TestContext.Current.TestOutputHelper?.WriteLine(error);
        await page.GotoAsync(workspace.Url + (editor ? "/?board=" + board + "#view-editor" : "/guide?board=" + board));
        if (editor) await Expect(page.Locator("[data-sel='step:sing']")).ToBeVisibleAsync();
        await page.Locator(editor ? "[data-be=test]" : "#flow-test").ClickAsync();
        var panel = page.Locator(editor ? "#be-test" : "#flow-details");
        Task Choose(string label) => panel.GetByRole(AriaRole.Button, new() { Name = label, Exact = true }).ClickAsync();
        await Expect(panel).ToContainTextAsync("AGAIN");
        await Choose("AGAIN");
        await Expect(panel).ToContainTextAsync("Sing reached its visit limit");
        if (editor) await page.Locator("#be-answer").FillAsync("Once more");
        await Choose(editor ? "Send answer" : "Continue");
        await Choose("FINISH");
        await Expect(panel).ToContainTextAsync(editor ? "Finished in done" : "finished at done");
    }

    [Fact]
    public async Task EditorRoutesToTheSelectedStepOnAnotherBoard()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var senderFolder = await workspace.TransferBoardAsync("sender", "done", "Send for review?");
        var folder = await workspace.TransferBoardAsync("receiver", "done", "Start here?");
        var boardFile = Path.Combine(folder, "board.yaml");
        var originalBoard = File.ReadAllText(boardFile);
        var twoSteps = originalBoard.Replace("./steps/act.yaml]", "./steps/act.yaml, ./steps/review.yaml]");
        var review = File.ReadAllText(Path.Combine(folder, "steps/act.yaml")).ReplaceLineEndings("\n")
            .Replace("id: act\n", "id: review\n").Replace("name: receiver action", "name: sender action")
            .Replace("Start here?", "Review this card?").Replace("onRework: act", "onRework: review");
        // The sender's local step and the receiver's second step deliberately have the same display name.
        File.WriteAllText(Path.Combine(folder, "steps/review.yaml"), review);
        File.WriteAllText(boardFile, twoSteps);
        var sender = (await workspace.BoardAsync("sender")).Id;
        var receiver = (await workspace.BoardAsync("receiver")).Id;
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?board=" + Uri.EscapeDataString(sender) + "#view-editor");
        var senderButton = page.Locator($"[data-open-board='{sender}']");
        var receiverButton = page.Locator($"[data-open-board='{receiver}']");
        await Expect(page.Locator("#be-form [data-be=delete]")).ToBeVisibleAsync();
        await Expect(page.Locator("#be-form").GetByText("Start step", new() { Exact = true })).ToHaveCountAsync(0);
        // Change boards before the server can echo the new order. Neither click should move the next target.
        var releaseMove = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.RouteAsync("**/api/workspaces/move", async route =>
        {
            await releaseMove.Task;
            await route.ContinueAsync();
        });
        var move = page.WaitForResponseAsync("**/api/workspaces/move");
        try
        {
            await BrowserFixture.DragBeforeAsync(receiverButton, senderButton);
            var preceding = senderButton.Locator("../preceding-sibling::*[1]");
            await Expect(preceding).ToHaveAttributeAsync("data-board", receiver);
            await receiverButton.ClickAsync();
            await Expect(receiverButton).ToHaveAttributeAsync("aria-current", "true");
            await Expect(preceding).ToHaveAttributeAsync("data-board", receiver);
            await senderButton.ClickAsync();
            await Expect(senderButton).ToHaveAttributeAsync("aria-current", "true");
        }
        finally { releaseMove.TrySetResult(); }
        Assert.True((await move).Ok);
        await page.Locator("[data-sel='step:act']").ClickAsync();
        var picker = page.GetByRole(AriaRole.Combobox, new() { Name = "Leads to", Exact = true });
        await Expect(picker.Locator("option[value='act']")).ToHaveTextAsync("sender / sender action");
        await Expect(picker.Locator("option[value='workspace/receiver']")).ToHaveCountAsync(0);
        await Expect(picker.Locator("option[value='workspace/receiver/act']")).ToHaveTextAsync("receiver / receiver action");
        await picker.SelectOptionAsync(new SelectOptionValue { Label = "receiver / sender action" });
        await Expect(picker).ToHaveValueAsync("workspace/receiver/review");
        await BrowserLayout.CheckAsync(page, "route to another board's step", allSizes: true);
        await Expect(page.Locator("#be-status")).ToContainTextAsync("ready to publish");
        const string publish = "**/api/board-editor/publish";
        await page.RouteAsync(publish, route => route.FulfillAsync(new() { Status = 409, Body = "Try later" }));
        await page.Locator("[data-be=publish]").ClickAsync();
        var confirmation = page.GetByRole(AriaRole.Alertdialog);
        await confirmation.Locator("[value=yes]").ClickAsync();
        await Expect(confirmation.Locator("[role=alert]")).ToHaveTextAsync("Try later");
        await confirmation.Locator("[value=no]").ClickAsync();
        await receiverButton.ClickAsync();
        await Expect(receiverButton).ToHaveAttributeAsync("aria-current", "true");
        await senderButton.ClickAsync();
        await page.Locator("[data-sel='step:act']").ClickAsync();
        await Expect(picker).ToHaveValueAsync("workspace/receiver/review");
        await page.UnrouteAsync(publish);
        await page.Locator("[data-be=publish]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(page.Locator("#be-status")).ToContainTextAsync("Published.", new() { Timeout = 30_000 });
        Assert.Contains("to: workspace/receiver/review", File.ReadAllText(Path.Combine(senderFolder, "steps/act.yaml")));

        var card = await workspace.RunAsync(sender, "Hand over for review");
        Assert.Equal("workspace/receiver/review", card.Workflow!.Destination);
        await page.GotoAsync(workspace.Url + "/guide?board=" + Uri.EscapeDataString(sender));
        await page.Locator(".skill-board [data-kind=handoff]").ClickAsync();
        var details = page.Locator("#flow-details");
        await details.GetByRole(AriaRole.Button, new() { Name = "Follow to receiver" }).ClickAsync();
        await Expect(details).ToContainTextAsync("Enters at sender action");
        await page.Locator("#flow-test").ClickAsync();
        await details.GetByRole(AriaRole.Button, new() { Name = "completed", Exact = true }).ClickAsync();
        await details.GetByRole(AriaRole.Button, new() { Name = "Continue", Exact = true }).ClickAsync();
        await Expect(details).ToContainTextAsync("receiver / sender action");
        File.WriteAllText(boardFile, originalBoard);
        Assert.Equal(HttpStatusCode.Accepted, await workspace.SubmitAsync(sender, card));
        var failed = await workspace.SettledAsync(sender, card.Id);
        Assert.Equal("failed", failed.Stage);
        Assert.Contains("no step 'review'", failed.Note);
        File.WriteAllText(boardFile, twoSteps);
        Assert.Equal(HttpStatusCode.Accepted, await workspace.SubmitAsync(sender, failed, answer: "", interruptedAt: failed.Updated));
        var moved = await workspace.SettledAsync(receiver, card.Id + "~sender");
        Assert.Equal("review", moved.Workflow!.PausedAt);
        Assert.StartsWith("Review this card?", moved.Note);
        Assert.DoesNotContain(moved.Events, e => e.Workspace == "receiver" && e.StepId == "act");
    }

    [Fact]
    public async Task HandoffRecoversMissingDestinationAndKeepsHistoryWhenCardIdsCollide()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var senderFolder = await workspace.TransferBoardAsync("sender", "workspace/receiver", "Transfer this card?");
        var sender = (await workspace.BoardAsync("sender")).Id;
        var card = await workspace.RunAsync(sender, "Same title");
        Assert.Equal("needs-human", card.Stage);
        var entry = Assert.Single((await workspace.BoardAsync("sender")).Jobs);
        Assert.Equal(["answer", "rework", "consult", "cancel"], entry.ActionIds);
        Assert.All(entry.Actions, action => Assert.False(string.IsNullOrEmpty(action.Label)));
        Assert.Equal(HttpStatusCode.Accepted, await workspace.SubmitAsync(sender, card, answer: "Yes"));
        var failed = await workspace.SettledAsync(sender, card.Id);
        Assert.Equal("failed", failed.Stage);
        Assert.Contains("receiver", failed.Note);

        var receiverFolder = await workspace.TransferBoardAsync("receiver", "done", "Finish here?");
        File.AppendAllText(Path.Combine(receiverFolder, "board.yaml"), "instructions: ./instructions.md\n");
        File.WriteAllText(Path.Combine(receiverFolder, "instructions.md"), "Finish what the sender hands over.\n");
        Directory.CreateDirectory(Path.Combine(receiverFolder, "skills/spare"));
        var spare = Path.Combine(receiverFolder, "skills/spare/SKILL.md");
        File.WriteAllText(spare, "A workspace skill available to configure.");
        var receiver = (await workspace.BoardAsync("receiver")).Id;
        Assert.Equal("needs-human", (await workspace.RunAsync(receiver, "Same title")).Stage);
        Assert.Equal(HttpStatusCode.Accepted, await workspace.SubmitAsync(sender, failed, answer: "", interruptedAt: failed.Updated));
        var moved = await workspace.SettledAsync(receiver, card.Id + "~sender");
        Assert.Equal("needs-human", moved.Stage);

        var structure = await workspace.MapAsync(("view", "structure"), ("id", receiver));
        Assert.Contains("spare", structure["skills"]!.AsArray().Select(skill => (string?)skill));
        Assert.Empty(structure["jobs"]!.AsArray());
        Assert.Equal("Finish what the sender hands over.", (string?)structure["purpose"]);
        Assert.Equal("./instructions.md", (string?)structure["board"]!["instructions"]);
        var agentSkills = structure["steps"]!.AsArray().SelectMany(step => step!["agents"]!.AsArray())
            .SelectMany(agent => agent!["skills"]!.AsArray()).Select(skill => (string?)skill);
        Assert.DoesNotContain("spare", agentSkills);
        Assert.Equal(File.ReadAllText(spare), await workspace.GetTextAsync("/guide/map", ("id", receiver), ("skill", "spare")));
        Assert.Empty((await workspace.BoardAsync("sender")).Jobs);
        var receiving = await workspace.BoardAsync("receiver");
        Assert.Equal([card.Id, moved.Id], receiving.Jobs.Select(e => e.Job.Id).Order(StringComparer.Ordinal));
        var local = receiving.Jobs.Single(e => e.Job.Id == card.Id).Job;
        Assert.StartsWith("Finish here?\n\nRead card: ", moved.Note);
        Assert.Equal("receiver", moved.Workflow!.CurrentWorkspace);
        Assert.Equal(HttpStatusCode.Conflict, await workspace.SubmitAsync(sender, card));
        Assert.Equal("Yes", await workspace.GetTextAsync("/api/file", ("repo", receiver), ("path", moved.Id + "/response-1.md")));
        Assert.Contains("workspace/receiver", await workspace.GetTextAsync("/guide/map", ("id", sender), ("format", "readme")));
        await workspace.CheckUiAsync(browser, "--transfer-map", sender);

        File.WriteAllText(Path.Combine(receiverFolder, "steps/act.yaml"), "invalid: edited after handoff");
        var snapshot = await workspace.MapAsync(("id", receiver), ("job", moved.Id));
        Assert.Equal("receiver action", (string?)snapshot["steps"]![0]!["name"]);
        var history = snapshot["history"]!;
        Assert.Equal(["receiver"], history["runs"]!.AsArray().Select(run => (string?)run!["workspaceRun"]!["workspace"]));
        Assert.Contains(history["events"]!.AsArray(), e => (string?)e!["outcome"] == "completed");
        Assert.Equal(HttpStatusCode.Accepted, await workspace.SubmitAsync(receiver, moved));
        await WorkflowWorkspace.UntilAsync(async () =>
        {
            var jobs = (await workspace.BoardAsync("receiver")).Jobs;
            Assert.Equal("needs-human", jobs.Single(e => e.Job.Id == local.Id).Job.Stage);
            return jobs.Single(e => e.Job.Id == moved.Id) is { Live: false, Job.Stage: "done" };
        });

        var senderStep = Path.Combine(senderFolder, "steps/act.yaml");
        var automatic = File.ReadAllText(senderStep).Split("    approval:")[0];
        File.WriteAllText(senderStep, automatic);
        File.WriteAllText(Path.Combine(receiverFolder, "steps/act.yaml"), automatic.Replace("workspace/receiver", "workspace/sender"));
        var roundTrip = await workspace.StartAsync(sender, "Round trip");
        Assert.True(roundTrip.Status == HttpStatusCode.Accepted, $"{roundTrip.Status}: {roundTrip.Text}");
        var loop = await workspace.SettledAsync(receiver, roundTrip.Text + "~sender");
        Assert.Equal("Round trip", loop.Title);
        Assert.Equal("needs-human", loop.Stage);
        Assert.Equal("workspace/sender", loop.Workflow!.Destination);
        Assert.Contains("already visited", loop.Note);
        foreach (var job in new[] { loop, local })
        {
            Assert.Equal(HttpStatusCode.Accepted, await workspace.SubmitAsync(receiver, job, cancel: true));
            if (job == loop) Assert.Equal(HttpStatusCode.Conflict, await workspace.SubmitAsync(receiver, job, cancel: true));
            var closed = await workspace.SettledAsync(receiver, job.Id);
            Assert.NotNull(closed.Ended);
            Assert.Equal("rejected", closed.Stage);
            Assert.Equal("cancelled", closed.Decision);
            Assert.Equal(job.Workflow!.Visit, closed.Workflow!.Visit);
            Assert.Equal(JsonSerializer.Serialize(job.Steps, BoardJson.Options), JsonSerializer.Serialize(closed.Steps, BoardJson.Options));
        }
    }
}

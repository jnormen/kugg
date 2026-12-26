namespace Kugg.Browser.Tests.Features.Boards;

public sealed class NextStepTests(BrowserFixture browser)
{
    [Fact]
    public async Task AddingAWhenRouteDefaultsToNextStepAndLeavesTheExistingChoiceAlone()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var folder = await workspace.TransferBoardAsync("choices", "done", "Accept?");
        var file = Path.Combine(folder, "steps/act.yaml");
        File.WriteAllText(file, File.ReadAllText(file).Replace("outcome: completed", "outcome: ACCEPT\n    when: Ready"));
        var board = (await workspace.BoardAsync("choices")).Id;
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?board=" + Uri.EscapeDataString(board) + "#view-editor");
        var step = page.Locator("#be-canvas [data-sel='step:act']");
        await step.ClickAsync();
        var form = page.Locator("#be-form");
        var destinations = form.GetByLabel("Leads to");
        await form.GetByRole(AriaRole.Button, new() { Name = "Route", Exact = true }).ClickAsync();
        await Assertions.Expect(destinations.Last).ToHaveValueAsync("@next");
        await form.GetByLabel("Outcome", new() { Exact = true }).Last.FillAsync("RETRY");
        await form.GetByRole(AriaRole.Textbox, new() { Name = "When" }).Last.FillAsync("More work needed");
        await destinations.Last.SelectOptionAsync("act");

        await Assertions.Expect(destinations.First).ToHaveValueAsync("done");
        await Assertions.Expect(destinations.Last).ToHaveValueAsync("act");
        await Assertions.Expect(step).ToContainTextAsync("RETRY → choices action");
        await Assertions.Expect(form.GetByLabel("Require my approval before continuing").First).ToBeCheckedAsync();
        await Assertions.Expect(page.Locator("#be-status")).ToContainTextAsync("ready to publish");
    }

    [Fact]
    public async Task ReorderingUpdatesThePreviewAndPublishedJobButKeepsFixedDestinations()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var folder = await workspace.AddBoardAsync("order", template: false);
        File.WriteAllText(Path.Combine(folder, "board.yaml"), """
            id: order
            name: Order
            start: a
            columns:
              - name: A1
                steps: [./steps/a.yaml, ./steps/b.yaml, ./steps/c.yaml]
                triggers: [dashboard]
              - name: Waiting
                states: [needs-human, failed, stopped]
              - name: B1
                steps: [./steps/d.yaml]
              - name: C1
                steps: [./steps/e.yaml]
              - name: Finished
                states: [done, rejected]
            """);
        foreach (var id in new[] { "a", "b", "c", "d", "e" })
            File.WriteAllText(Path.Combine(folder, $"steps/{id}.yaml"), $$"""
                id: {{id}}
                name: {{id.ToUpperInvariant()}}
                repository: none
                agents:
                  - id: worker
                    instructions: ./instructions/work-task.md
                routes:
                  - outcome: completed
                    to: {{(id == "e" ? "done" : "'@next'")}}
                """);
        File.AppendAllText(Path.Combine(folder, "steps/a.yaml"), "\n    approval: {mode: always, question: 'Continue?'}\n");
        var board = (await workspace.BoardAsync("order")).Id;
        var paused = await workspace.RunAsync(board, "Keep the original order");
        Assert.Equal("needs-human", paused.Stage);
        Assert.Equal("b", paused.Workflow?.Destination);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?board=" + Uri.EscapeDataString(board) + "#view-editor");
        var form = page.Locator("#be-form");
        var picker = form.GetByLabel("Leads to");
        ILocator Step(string id) => page.Locator($"#be-canvas [data-sel='step:{id}']");

        await Step("a").ClickAsync();
        await Assertions.Expect(picker.Locator("option:checked")).ToHaveTextAsync("Next step");
        await Assertions.Expect(form).ToContainTextAsync("Next step → B");
        await Step("c").ClickAsync();
        await Assertions.Expect(form).ToContainTextAsync("Next step → D");
        await form.GetByRole(AriaRole.Button, new() { Name = "Move up in its column" }).ClickAsync();
        await Assertions.Expect(form).ToContainTextAsync("Next step → B");
        await Assertions.Expect(Step("a")).ToContainTextAsync("completed → C");
        await page.Locator("#be-canvas .lane-head", new() { HasText = "C1" }).ClickAsync();
        await form.GetByRole(AriaRole.Button, new() { Name = "Move column left" }).ClickAsync();
        await Step("b").ClickAsync();
        await Assertions.Expect(form).ToContainTextAsync("Next step → E");
        await Step("e").ClickAsync();
        await Assertions.Expect(picker).ToHaveValueAsync("done");
        await Assertions.Expect(form).Not.ToContainTextAsync("Next step → D");
        await page.Locator("[data-be=test]").ClickAsync();
        var test = page.Locator("#be-test");
        foreach (var name in new[] { "A", "C", "B", "E" })
        {
            await Assertions.Expect(test).ToContainTextAsync("in " + name + ":");
            await test.GetByRole(AriaRole.Button, new() { Name = "completed" }).ClickAsync();
            if (name == "A")
            {
                await page.Locator("#be-answer").FillAsync("Approved");
                await test.GetByRole(AriaRole.Button, new() { Name = "Send answer" }).ClickAsync();
            }
        }
        await Assertions.Expect(test).ToContainTextAsync("Finished in done");
        await test.GetByRole(AriaRole.Button, new() { Name = "End test" }).ClickAsync();
        await page.Locator("[data-be=publish]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Assertions.Expect(page.Locator("#be-status")).ToContainTextAsync("Published.");
        await page.ReloadAsync();
        await Step("b").ClickAsync();
        await Assertions.Expect(picker).ToHaveValueAsync("@next");
        await Assertions.Expect(form).ToContainTextAsync("Next step → E");
        await Step("e").ClickAsync();
        await Assertions.Expect(picker).ToHaveValueAsync("done");

        Assert.Equal(System.Net.HttpStatusCode.Accepted, await workspace.SubmitAsync(board, paused));
        var resumed = await workspace.SettledAsync(board, paused.Id);
        Assert.Equal("done", resumed.Stage);
        Assert.Equal(["a", "b", "c", "d", "e"], resumed.Steps.Select(s => s.WorkspaceRun?.StepId));
        var started = await workspace.RunAsync(board, "Follow the board order");
        Assert.Equal("c", started.Workflow?.Destination);
        Assert.Equal(System.Net.HttpStatusCode.Accepted, await workspace.SubmitAsync(board, started));
        var card = await workspace.SettledAsync(board, started.Id);
        Assert.Equal("done", card.Stage);
        Assert.Equal(["a", "c", "b", "e"], card.Steps.Select(s => s.WorkspaceRun?.StepId));
    }
}

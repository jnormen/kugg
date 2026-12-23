using System.Net;
using Microsoft.Playwright;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Boards;

public sealed class ColumnRemovalTests(BrowserFixture browser)
{
    [Fact]
    public async Task DeletingAColumn_NamesWhatPointsAtIt_ThenArchivesItsJobsOnPublish()
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var folder = await workspace.AddBoardAsync("orchard", template: false);
        File.AppendAllText(Path.Combine(folder, "columns/work.yaml"), "\ntriggers: [mcp, dashboard]\n");
        var board = await workspace.BoardAsync("orchard");
        var started = await workspace.StartAsync(board.Id, "Pick pears", tool: null, model: null, useCheckout: false);
        Assert.Equal(HttpStatusCode.Accepted, started.Status);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=" + board.Id.Split('/')[0] + "#view-editor?board=orchard");
        var dialog = page.GetByRole(AriaRole.Alertdialog);
        var remove = page.GetByRole(AriaRole.Button, new() { Name = "Delete column" });
        ILocator Column(string name) => page.Locator("#be-canvas .lane-head", new() { HasText = name });

        // Act and assert: the column for waiting and failed jobs stays.
        await Column("Needs you").ClickAsync();
        await remove.ClickAsync();
        await Expect(dialog).ToContainTextAsync("Needs you cannot be deleted");
        await Expect(dialog.Locator("[value=yes]")).ToHaveCountAsync(0);
        await dialog.GetByText("Close").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove state" }).First.ClickAsync();
        await Expect(dialog).ToContainTextAsync("needs-human cannot be removed");
        await dialog.GetByText("Close").ClickAsync();

        // A step that others point at stays until they point elsewhere.
        await page.EvaluateAsync("""
            () => {
              const copy = structuredClone(findStep('work').step)
              Object.assign(copy, {id: 'sort', name: 'Sort'})
              copy.routes[0].to = 'work'
              editor.model.steps.push({file: null, step: copy})
              editor.model.columns.splice(1, 0, {...structuredClone(editor.model.columns.find(c => c.steps.includes('work'))), file: './columns/sort.yaml', instructions: null, name: 'Sorting', steps: ['sort']})
              changed({inspector: true})
            }
            """);
        await Column("Work").ClickAsync();
        await remove.ClickAsync();
        await Expect(dialog).ToContainTextAsync("Work cannot be deleted yet");
        await Expect(dialog).ToContainTextAsync("Board settings");
        await BrowserLayout.CheckAsync(page, "column still in use", allSizes: true);
        await dialog.Locator("li", new() { HasText = "Sort" }).GetByText("Open step").ClickAsync();
        await Expect(page.Locator("#be-form h2").First).ToContainTextAsync("Sort");
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Leads to", Exact = true }).SelectOptionAsync("done");
        await page.EvaluateAsync("() => { editor.model.start = 'sort'; changed() }");
        await Column("Work").ClickAsync();
        await remove.ClickAsync();
        await Expect(dialog.Locator("h2")).ToHaveTextAsync("Delete column?");
        await LiveChecks.ConfirmDialogAsync(page);

        // Publishing names the job that has no column any more and archives it.
        await Expect(page.Locator("#be-status")).ToContainTextAsync("ready to publish");
        await page.Locator("[data-be=publish]").ClickAsync();
        await Expect(dialog.Locator("h2")).ToHaveTextAsync("Publish and archive 1 job?");
        await Expect(dialog).ToContainTextAsync("Pick pears");
        await dialog.GetByText("Cancel", new() { Exact = true }).ClickAsync();
        Assert.Single((await workspace.BoardAsync("orchard")).Jobs);
        await page.Locator("[data-be=publish]").ClickAsync();
        await LiveChecks.ConfirmDialogAsync(page);
        await Expect(page.Locator("#be-status")).ToContainTextAsync("Published.");
        Assert.Empty((await workspace.BoardAsync("orchard")).Jobs);
        await page.Locator("a[href$='#view-jobs']").First.ClickAsync();
        await page.Locator("[data-jobs-archived]").ClickAsync();
        await Expect(page.Locator(".job-row")).ToContainTextAsync("Pick pears");
    }

    [Fact]
    public async Task ConfirmationStaysOpenAndLocked_While_TheActionRuns()
    {
        // Arrange
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await page.EvaluateAsync("""
            () => {
              window.runs = 0
              confirmAction({title: 'Delete pears?', icon: 'trash', action: 'Delete pears', html: '<p>They are gone for good.</p>',
                run: () => { window.runs++; return new Promise((_, fail) => { window.fail = () => fail(Error('The basket is locked.')) }) }})
            }
            """);
        var dialog = page.GetByRole(AriaRole.Alertdialog);
        var action = dialog.GetByText("Delete pears", new() { Exact = true });

        // Act
        await action.ClickAsync();

        // Assert
        await Expect(dialog.Locator("[value=yes]")).ToHaveAttributeAsync("aria-busy", "true");
        await Expect(dialog.Locator("[value=yes]")).ToBeDisabledAsync();
        await Expect(dialog.Locator("[value=no]")).ToBeDisabledAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToBeVisibleAsync();
        await page.EvaluateAsync("() => window.fail()");
        await Expect(dialog.Locator("[role=alert]")).ToHaveTextAsync("The basket is locked.");
        await Expect(dialog.Locator("[value=yes]")).ToBeEnabledAsync();
        Assert.Equal(1, await page.EvaluateAsync<int>("() => window.runs"));
        await dialog.Locator("[value=no]").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task ASuggestedRejection_OffersAnAnswerOrTheArchive()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await Expect(page.Locator(".job-row:not(.sk-row)").First).ToBeVisibleAsync();

        // Act
        await page.EvaluateAsync("""
            () => {
              const {repo, job} = allJobs().find(entry => entry.job.stage === 'needs-human' && entry.job.workflow)
              Object.assign(job.workflow, {pausedAt: 'intake', destination: 'rejected', rework: 'intake'})
              job.actions = [{id: 'answer', label: 'Send answer'}, {id: 'rework', label: 'Request changes'}, {id: 'cancel', label: 'Cancel job'}]
              job.note = 'The agent suggests rejecting this job.'
              openReply(repo.id, job.id, document.body)
            }
            """);

        // Assert
        await Expect(page.Locator("#reply-actions button")).ToHaveTextAsync(["Send answer", "Archive job"]);
        await Expect(page.Locator("#reply-actions button").First).ToHaveAttributeAsync("value", "rework");
    }
}

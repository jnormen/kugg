using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Attachments;

public sealed class AttachmentsTests(BrowserFixture browser)
{
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    [Trait("Category", "Smoke")]
    public async Task NewJob_SendsTheFilesTheOwnerKeeps(int width)
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync(alreadyLinked: true);
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-overview");
        var form = page.Locator("#composer");
        var files = form.Locator("[data-files] li");
        var status = form.Locator("[role=status]");
        await Expect(form.Locator("[data-files]")).ToBeHiddenAsync();

        // Act: choose three files, one of them refused, paste one and remove one.
        await form.Locator("[data-file-input]").SetInputFilesAsync(new Microsoft.Playwright.FilePayload[] {
            new() { Name = "export dialog.png", MimeType = "image/png", Buffer = Convert.FromBase64String(Png) },
            new() { Name = "server.log", MimeType = "text/plain", Buffer = "row 101 is cut"u8.ToArray() },
            new() { Name = "page.html", MimeType = "text/html", Buffer = "<b>no</b>"u8.ToArray() },
        });
        await Expect(status).ToContainTextAsync("page.html cannot be attached");
        await Expect(files).ToHaveCountAsync(2);
        await form.Locator("textarea").EvaluateAsync("""
            (el, data) => {
              const bytes = Uint8Array.from(atob(data), c => c.charCodeAt(0)), carried = new DataTransfer()
              carried.items.add(new File([bytes], 'image.png', {type: 'image/png'}))
              el.dispatchEvent(new ClipboardEvent('paste', {clipboardData: carried, bubbles: true, cancelable: true}))
            }
            """, Png);
        await Expect(files).ToHaveCountAsync(3);
        await Expect(form.Locator("[data-files] [aria-busy=true]")).ToHaveCountAsync(0);
        await BrowserLayout.CheckAsync(page, "New job with files");
        if (Environment.GetEnvironmentVariable("KUGG_ATTACH_SHOTS") is { } shots)
            await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"new-job-{width}.png") });
        await form.GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Remove server.log" }).ClickAsync();
        await form.Locator("textarea").FillAsync("Match the picture");
        await form.Locator("[type=submit]").ClickAsync();
        await page.WaitForURLAsync("**/*#view-jobs");

        // Assert: the job has the two that were left, and its details show them.
        await page.Locator(".monitor-open-job").First.ClickAsync();
        await page.Locator("#board .card .open-btn").ClickAsync();
        await page.Locator(".d-tab[data-tab=details]").ClickAsync();
        var attached = page.Locator(".job-files a");
        await Expect(attached).ToHaveCountAsync(2);
        await Expect(attached.First).ToContainTextAsync("export-dialog.png");
        Assert.True(await attached.First.Locator("img").EvaluateAsync<bool>("async img => { await img.decode(); return img.naturalWidth > 0 }"));
        await BrowserLayout.CheckAsync(page, "job with files");
        if (Environment.GetEnvironmentVariable("KUGG_ATTACH_SHOTS") is { } folder)
            await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"job-{width}.png") });
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(workspace.Home, "uploads")));
    }

    [Fact]
    public async Task NewJob_KeepsTheRefusalWhenTheBoardsChange()
    {
        // Arrange
        await using var workspace = await WorkflowWorkspace.CreateAsync(alreadyLinked: true);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-overview");
        var sut = page.Locator("#composer [role=status]");
        await Expect(page.Locator("#composer select[name=board] option")).Not.ToHaveCountAsync(0);
        await page.Locator("#composer [data-file-input]").SetInputFilesAsync(
            new Microsoft.Playwright.FilePayload { Name = "page.html", MimeType = "text/html", Buffer = "<b>no</b>"u8.ToArray() });
        await Expect(sut).ToContainTextAsync("page.html cannot be attached");

        // Act: the list of boards is drawn again, as when it arrives late or a board is added.
        await page.EvaluateAsync("() => { delete document.getElementById('composer').dataset.boards; offerBoards() }");

        // Assert
        await Expect(sut).ToContainTextAsync("page.html cannot be attached");
    }
}

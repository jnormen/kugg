namespace Kugg.Browser.Tests.Infrastructure.Hosting;

public sealed class PackagedDashboardTests(BrowserFixture browser)
{
    [Fact]
    public async Task PackagedDashboardSupportsBoardInteractionsAndBothMotionPreferences()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        await using var context = await browser.NewContextAsync();
        await ParityChecks.RunAsync(await context.NewPageAsync(), workspace.Url);
    }
}

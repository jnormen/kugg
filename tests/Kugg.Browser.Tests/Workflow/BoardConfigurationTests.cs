namespace Kugg.Browser.Tests;

public sealed class BoardConfigurationTests(BrowserFixture browser)
{
    [Theory]
    [InlineData("--handbook")]
    [InlineData("--board-editor")]
    public async Task ConfiguredBoardSupportsItsDashboardView(string view)
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        workspace.AddAccessibilityReviewer();
        await workspace.CheckUiAsync(browser, view);
    }

    [Fact]
    public async Task WorkspaceSettingsJobsAndInsightsWorkWithAPausedCard()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var card = await workspace.RunAsync(workspace.Source.Id, "Review the greeting");
        Assert.Equal("needs-human", card.Stage);
        await workspace.CheckUiAsync(browser, "--workspace-overview");
    }
}

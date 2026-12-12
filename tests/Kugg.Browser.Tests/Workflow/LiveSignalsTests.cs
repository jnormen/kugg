using System.Net;
using Xunit;

namespace Kugg.Browser.Tests;

public sealed class LiveSignalsTests(BrowserFixture browser)
{
    [Fact]
    public async Task SignalsKeepCollidingCardAndMemberIdsDistinctAcrossLiveBoards()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        string[] boards = ["signal-east", "signal-west"];
        var hold = Path.Combine(workspace.Home, "hold-signals");
        File.WriteAllText(hold, "");
        try
        {
            foreach (var board in boards)
            {
                var folder = await workspace.TransferBoardAsync(board, "done", "Finish?");
                foreach (var skill in new[] { "signal-used", "signal-spare" })
                {
                    var path = Directory.CreateDirectory(Path.Combine(folder, "skills", skill)).FullName;
                    File.WriteAllText(Path.Combine(path, "SKILL.md"), $"# {skill}\n\n[Evidence](evidence.md)\n");
                    File.WriteAllText(Path.Combine(path, "evidence.md"), "Supporting notes.\n");
                }
                File.WriteAllText(Path.Combine(folder, "steps/act.yaml"), """
                    id: act
                    name: Read feature
                    agents:
                      - id: signal-reader
                        skill: code
                        skills: [signal-used]
                    routes:
                      - outcome: completed
                        to: done
                    """ + "\n");
                var id = (await workspace.BoardAsync(board)).Id;
                string[] titles = board == "signal-east" ? ["Signal check", "Second signal check"] : ["Signal check"];
                foreach (var title in titles)
                {
                    Assert.Equal(HttpStatusCode.Accepted, (await workspace.StartAsync(id, title)).Status);
                    await WorkflowWorkspace.UntilAsync(async () => (await workspace.BoardAsync(board)).Jobs
                        .Any(e => e.Live && e.Job.Title == title && e.Job.Steps.Count > 0));
                }
            }
            await workspace.CheckUiAsync(browser, "--signals");
        }
        finally { File.Delete(hold); }

        foreach (var board in boards)
            await WorkflowWorkspace.UntilAsync(async () => (await workspace.BoardAsync(board)).Jobs.All(entry => entry.Job.Stage == "done"));
    }
}

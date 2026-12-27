using Kugg.Features.Boards.Definitions;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.UnitTests.Features.WorkspaceFolders;

public sealed class WorkspaceGuideTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IndividualFactoriesKeepTheirOwnIntakeAndDelivery(bool inherit)
    {
        using var hold = Workspaces.Exclusive();
        List<string> selected = ["ux-factory", "bug-factory"];
        var sut = WorkspaceSetup.Create("Guide " + Guid.NewGuid().ToString("N"), inherit: inherit, templates: selected);
        try
        {
            Assert.Equal(selected, Workspaces.Boards(sut));
            Assert.Equal(inherit ? selected : [], Workspaces.Settings(sut).Templates);
            Assert.Equal(inherit ? selected : [], Workspaces.Inheritance(sut).Keys.ToList());
            foreach (var key in selected)
            {
                var definition = BoardDefinition.Load(Workspaces.BoardFolder(sut, key));
                Assert.Contains("intake", definition.Steps.Keys);
                Assert.DoesNotContain(definition.Steps.Values.SelectMany(s => s.Routes), r => RouteDefinition.Handoff(r.To) != null);
                if (key == "bug-factory")
                {
                    Assert.Contains("pr", definition.Steps.Keys);
                    Assert.Contains("review", definition.Steps.Keys);
                }
                else Assert.Equal("done", definition.Steps["present"].Routes.Single(r => r.Outcome == "READY").To);
            }
        }
        finally { TestWorkspace.DeleteWorkspace(sut); }
    }

    [Theory]
    [InlineData("enterprise,bug-factory")]
    [InlineData("ux-factory,unknown")]
    [InlineData("ux-factory,ux-factory")]
    [InlineData("")]
    public void InvalidSelectionsLeaveNoWorkspace(string selection)
    {
        using var hold = Workspaces.Exclusive();
        var name = "guide-" + Guid.NewGuid().ToString("N");
        List<string> selected = [.. selection.Split(',', StringSplitOptions.RemoveEmptyEntries)];
        Assert.Throws<InvalidDataException>(() => WorkspaceSetup.Create(name, templates: selected));
        Assert.Null(Workspaces.Find(name));
    }
}

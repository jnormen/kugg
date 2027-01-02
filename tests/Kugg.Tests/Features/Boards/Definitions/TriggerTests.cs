using Kugg.Cli.Features.Lint;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Drafts;
using Kugg.Features.Boards.Installation;
using Kugg.Features.Actions;
using Kugg.Features.Connections;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

namespace Kugg.Tests.Features.Boards.Definitions;

/// <summary>Triggers on columns: the column that lists a source receives that source's new cards.</summary>
public sealed class TriggerTests : IDisposable
{
    private const string Key = "sample";
    private readonly string _repo = TestWorkspace.NewCheckout("trigger-tests-");

    public void Dispose()
    {
        var state = BoardFolders.StateFolder(_repo, Key);
        if (Directory.Exists(state)) Directory.Delete(state, recursive: true);
        TestWorkspace.DeleteCheckout(_repo);
    }

    private string Folder => BoardFolders.DirectoryFor(_repo, Key);
    private string Column(string id) => Path.Combine(Folder, "columns", id + ".yaml");

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void LintChecksBindingsAcrossBoardFormats(bool exportFirst, bool exportSecond)
    {
        using var hold = Workspaces.Exclusive();
        var ws = WorkspaceRepos.Join(_repo);
        using var errors = new StringWriter();
        int Lint() => Kugg.Cli.Features.Lint.LintCommand.Check(ws.Folder, TextWriter.Null, errors);
        void Link(string key, bool export)
        {
            var folder = TestWorkspace.CreateEmptyBoard(_repo, ws, key);
            File.AppendAllText(Path.Combine(folder, "columns", "work.yaml"), "\ntriggers: [{trigger: delivery}]\n");
            if (export) WorkspaceDocuments.Export(ws, key);
        }

        Link(Key, exportFirst);
        Assert.Equal(1, Lint());
        Assert.Contains("Unknown workspace trigger 'delivery'", errors.ToString());
        ConnectionStore.Read(ws).Save(new("Connection", "farm", new("Harvest", "azure-devops", "Work", Organization: "farm")), null);
        ConnectionStore.Read(ws).SaveTrigger(new("Trigger", "delivery", new("Delivery", "issue-matched", "farm", "5m")), null);
        Assert.Equal(0, Lint());
        Link("orchard", exportSecond);
        Assert.Equal(1, Lint());
        Assert.Contains("already has a receiving column", errors.ToString());
    }

    private string Board()
    {
        BoardInstaller.Create(_repo, Key);
        return Folder;
    }

    private static void Rewrite(string file, string old, string replacement)
    {
        var text = File.ReadAllText(file);
        Assert.Contains(old, text);
        File.WriteAllText(file, text.Replace(old, replacement));
    }

    private async Task<string> RepositoryAsync()
    {
        var git = new GitCli(new ProcessRunner());
        foreach (var command in new[] { "init -q -b main", "config user.name Test", "config user.email test@example.com", "commit -q --allow-empty -m base" })
            Assert.True((await git.RunAsync(_repo, command, TestContext.Current.CancellationToken)).Succeeded, command);
        return Board();
    }

    [Theory]
    [InlineData(ColumnTrigger.Mcp)]
    [InlineData(ColumnTrigger.Dashboard)]
    public void EntryStep_IsIntake_When_TheTemplateReceivesTheSource(string source)
    {
        // Arrange
        var sut = BoardDefinition.Load(Board());

        // Act
        var step = sut.EntryStep(source);

        // Assert
        Assert.Equal("intake", step);
    }

    [Fact]
    public void EntryStep_IsTheFirstStepOfSpec_When_TheTriggersMoveThere()
    {
        // Arrange
        Board();
        Rewrite(Column("intake"), "triggers: [mcp, dashboard]\n", "");
        File.AppendAllText(Column("spec"), "triggers: [mcp, dashboard]\n");
        var sut = BoardDefinition.Load(Folder);

        // Act
        var step = sut.EntryStep(ColumnTrigger.Dashboard);

        // Assert
        Assert.Equal("spec", step);
        Assert.Equal("intake", sut.Board.Start);
    }

    [Fact]
    public void EntryStep_NamesTheFix_When_NoColumnReceivesTheSource()
    {
        // Arrange
        Board();
        Rewrite(Column("intake"), "triggers: [mcp, dashboard]\n", "triggers: [dashboard]\n");
        var sut = BoardDefinition.Load(Folder);

        // Act
        var error = Record.Exception(() => sut.EntryStep(ColumnTrigger.Mcp));

        // Assert
        Assert.Equal("Board 'sample' has no column that receives cards from mcp. Add \"triggers: [mcp]\" to the column that should.",
            Assert.IsType<InvalidDataException>(error).Message);
    }

    [Fact]
    public void Load_NamesBothColumns_When_TwoColumnsReceiveTheSameSource()
    {
        // Arrange
        Board();
        File.AppendAllText(Column("spec"), "triggers: [mcp]\n");

        // Act
        var error = Record.Exception(() => BoardDefinition.Load(Folder));

        // Assert
        Assert.Contains("Columns 'Intake' and 'Spec' both receive cards from mcp. Keep the trigger on one of them.",
            Assert.IsType<InvalidDataException>(error).Message);
    }

    [Theory]
    [InlineData("done", "triggers: [dashboard]\n", "Column 'Done' has triggers but no step for a new card to enter.")]
    [InlineData("spec", "triggers: [email]\n", "Unknown trigger 'email' on column 'Spec'.")]
    [InlineData("spec", "triggers:\n  - dashboard: { every: 5m }\n", "Trigger 'dashboard' on column 'Spec' takes no settings.")]
    [InlineData("spec", "triggers:\n  - jira: { project: UNI }\n    github: { label: bug }\n", "Trigger 'jira' has more than one key.")]
    public void Load_Refuses_When_ATriggerIsWrong(string column, string triggers, string expected)
    {
        // Arrange
        Board();
        File.AppendAllText(Column(column), triggers);

        // Act
        var error = Record.Exception(() => BoardDefinition.Load(Folder));

        // Assert
        Assert.Contains(expected, Assert.IsType<InvalidDataException>(error).Message);
    }

    [Fact]
    public void Load_KeepsAReservedTrigger_When_ItHasSettings()
    {
        // Arrange
        Board();
        File.AppendAllText(Column("spec"), "triggers:\n  - jira:\n      project: UNI\n");

        // Act
        var sut = BoardDefinition.Load(Folder);

        // Assert
        var trigger = Assert.Single(sut.Board.Columns.Single(c => c.Name == "Spec").Triggers);
        Assert.Equal("jira", trigger.Source);
        Assert.Equal("project: UNI", trigger.Settings);
    }

    [Fact]
    public void Editor_ShowsNoChanges_When_AColumnHasTriggersWithAndWithoutSettings()
    {
        // Arrange
        Board();
        Rewrite(Column("intake"), "triggers: [mcp, dashboard]\n", "triggers:\n  - mcp\n  - jira:\n      project: UNI\n");
        var sut = new BoardDraft(_repo, Key);

        // Act
        var state = sut.Open();

        // Assert
        Assert.Null(state.Problem);
        Assert.Empty(state.Changes);
        Assert.Equal(["mcp", "jira"], state.Model.Columns.Single(c => c.Name == "Intake").Triggers.Select(t => t.Source));
    }

    [Fact]
    public void Editor_WritesTheTriggers_When_TheyMoveToAnotherColumn()
    {
        // Arrange
        Board();
        var sut = new BoardDraft(_repo, Key);
        var opened = sut.Open();
        var model = opened.Model;
        var intake = model.Columns.Single(c => c.Name == "Intake");
        model.Columns.Single(c => c.Name == "Spec").Triggers = intake.Triggers;
        intake.Triggers = [];

        // Act
        var saved = sut.Save(opened.Base, model);
        sut.Publish(saved.Base);

        // Assert
        Assert.EndsWith("triggers: [mcp, dashboard]\n", File.ReadAllText(Column("spec")));
        Assert.DoesNotContain("triggers", File.ReadAllText(Column("intake")));
        Assert.Equal("spec", BoardDefinition.Load(Folder).EntryStep(ColumnTrigger.Mcp));
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task Create_PutsTheCardInTheReceivingColumnAndRecordsItsSource()
    {
        // Arrange
        await RepositoryAsync();
        Rewrite(Column("intake"), "triggers: [mcp, dashboard]\n", "triggers: [mcp]\n");
        File.AppendAllText(Column("spec"), "triggers: [dashboard]\n");

        // Act
        var id = await Cards.CreateAsync(new(_repo, Key, "Add a filter") { Source = ColumnTrigger.Dashboard }, TestContext.Current.CancellationToken);

        // Assert
        var card = CardStore.Runtime(_repo, Key).Board.Read().Jobs.Single(j => j.Id == id);
        Assert.Equal("spec", card.Stage);
        Assert.Equal(ColumnTrigger.Dashboard, card.Source);
        Assert.Contains(card.Events, e => e.Text == "Created in sample from dashboard");
    }

    [Fact]
    public async Task Create_RefusesTheCard_When_NoColumnReceivesItsSource()
    {
        // Arrange
        await RepositoryAsync();
        Rewrite(Column("intake"), "triggers: [mcp, dashboard]\n", "triggers: [mcp]\n");

        // Act
        var act = () => Cards.CreateAsync(new(_repo, Key, "Add a filter") { Source = ColumnTrigger.Dashboard }, TestContext.Current.CancellationToken);

        // Assert
        var error = await Assert.ThrowsAsync<InvalidDataException>(act);
        Assert.Contains("no column that receives cards from dashboard", error.Message);
        Assert.Empty(CardStore.Runtime(_repo, Key).Board.Read().Jobs);
    }
}

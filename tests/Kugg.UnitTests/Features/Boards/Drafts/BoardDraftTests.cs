using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Drafts;
using Kugg.Features.Actions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.UnitTests.Features.Boards.Drafts;

public sealed class BoardDraftTests : IDisposable
{
    private const string Key = "dark-factory";
    private readonly string _repo = TestWorkspace.NewCheckout("board-draft-tests-");

    public void Dispose()
    {
        foreach (var key in new[] { Key, "fresh" })
        {
            var state = BoardFolders.StateFolder(_repo, key);
            if (Directory.Exists(state)) Directory.Delete(state, recursive: true);
        }
        TestWorkspace.DeleteCheckout(_repo);
    }

    private string Folder => BoardFolders.DirectoryFor(_repo, Key);
    private string File(string path) => Path.Combine(Folder, path);

    private BoardDraft Template()
    {
        var workspace = WorkspaceRepos.Join(_repo);
        TestWorkspace.WriteTemplate(Folder, Key);
        Workspaces.AddBoard(workspace, Key);
        return new BoardDraft(_repo, Key);
    }

    [Fact]
    public void PublishingAnOlderBoardKeepsItsVisitLimitAndDropsTheObsoleteCostSetting()
    {
        using var hold = Workspaces.Exclusive();
        var folder = TestWorkspace.CreateEmptyBoard(_repo, WorkspaceRepos.Join(_repo), "fresh");
        var path = Path.Combine(folder, "board.yaml");
        System.IO.File.AppendAllText(path, "\nmaxVisits: 17\nmaxCostUsd: 4\n");
        var sut = new BoardDraft(_repo, "fresh");
        var current = sut.Open();

        var edit = sut.Save(current.Base, current.Model with { Name = "Renamed" });
        Assert.Null(edit.Problem);
        sut.Publish(edit.Base);

        var reopened = BoardDefinition.Load(folder);
        Assert.Equal("Renamed", reopened.Board.Name);
        Assert.Equal(17, reopened.Board.MaxVisits);
        Assert.DoesNotContain("maxCostUsd", System.IO.File.ReadAllText(path));
    }

    [Fact]
    public void StaleEditorsCannotReplacePublishOrDiscardAnotherEditorsDraft()
    {
        var first = Template();
        var second = new BoardDraft(_repo, Key);
        var initial = first.Open();
        var competing = second.Open();
        var saved = first.Save(initial.Base, initial.Model with { Name = "Approved" });
        Assert.Throws<InvalidOperationException>(() => second.Save(competing.Base, competing.Model));
        var reviewed = first.Open();
        Assert.Equal(saved.Base, reviewed.Base);
        Assert.Equal("Approved", reviewed.Model.Name);

        var latest = second.Open();
        var updated = second.Save(latest.Base, latest.Model with { Name = "Unreviewed" });
        Assert.Throws<InvalidOperationException>(() => first.Publish(reviewed.Base));
        Assert.Throws<InvalidOperationException>(() => first.Discard(reviewed.Base));
        Assert.Throws<InvalidOperationException>(() => first.Save(reviewed.Base, reviewed.Model));
        Assert.Throws<InvalidOperationException>(() => first.SaveText(reviewed.Base, reviewed.Model, "./board.yaml", "name: ["));
        Assert.Equal(initial.Model.Name, BoardDefinition.Load(Folder).Board.Name);

        var reopened = new BoardDraft(_repo, Key);
        Assert.Equal("Unreviewed", reopened.Open().Model.Name);
        reopened.Publish(updated.Base);
        Assert.Equal("Unreviewed", BoardDefinition.Load(Folder).Board.Name);
        Assert.Throws<InvalidOperationException>(() => second.Save(updated.Base, updated.Model));
    }

    [Fact]
    public void DeletingAnInstructionOnlyTakesEffectOnPublishAndRefusesSharedOrUnrelatedFiles()
    {
        using var hold = Workspaces.Exclusive();
        BoardDraft.CreateEmpty(_repo, "fresh", "Orchard");
        var ws = WorkspaceRepos.Join(_repo);
        Workspaces.AddBoard(ws, "fresh");
        WorkspaceDocuments.Export(ws, "fresh");
        var board = new BoardDraft(_repo, "fresh");
        var opened = board.Open();
        var file = Path.Combine(BoardFolders.DirectoryFor(_repo, "fresh"), "instructions", "work.md");
        const string relative = "./instructions/work.md";
        var model = opened.Model with { RemovedInstructions = [relative] };
        model.Texts.Remove(relative);
        var referenced = board.Save(opened.Base, model);
        Assert.NotNull(referenced.Problem);
        var reserved = board.Save(referenced.Base, model with { RemovedInstructions = ["./config.md"] });
        Assert.NotNull(reserved.Problem);
        model.Columns.Single(c => c.Name == "Work").Instructions = null;
        var valid = board.Save(reserved.Base, model);
        Assert.Null(valid.Problem);
        Assert.True(System.IO.File.Exists(file));
        board.Discard(valid.Base);
        Assert.True(System.IO.File.Exists(file));
        var saved = board.Save(opened.Base, model);
        board.Publish(saved.Base);
        WorkspaceDocuments.LoadLocal(ws);
        Assert.False(System.IO.File.Exists(file));
    }

    [Fact]
    public void Publish_RefusesToOverwriteAWorkspaceDocumentEditedDuringTheDraft()
    {
        var draft = Template();
        var workspace = WorkspaceRepos.Join(_repo);
        WorkspaceDocuments.Export(workspace, Key);
        var opened = draft.Open();
        var saved = draft.Save(opened.Base, opened.Model with { Name = "From the editor" });
        var yaml = Path.Combine(workspace.Folder, $"board-{Key}.yaml");
        var external = System.IO.File.ReadAllText(yaml).Replace("name: Dark Factory", "name: Edited on disk");
        Assert.Contains("name: Edited on disk", external);
        // FirstStart in another test reloads every local workspace. Keep this edit on disk
        // until we have checked that the attempted publish left the live board alone.
        using var hold = Workspaces.Exclusive();
        System.IO.File.WriteAllText(yaml, external);

        Assert.Throws<InvalidOperationException>(() => draft.Publish(saved.Base));
        Assert.Equal(external, System.IO.File.ReadAllText(yaml));
        Assert.Equal("Dark Factory", BoardDefinition.Load(Folder).Board.Name);
        Assert.True(draft.Open().Drafted);
    }

    [Theory]
    [InlineData("./steps/work.yml")]
    [InlineData("./custom/work.yaml")]
    [InlineData("./steps/work.yaml")]
    public void Publish_ProtectsEveryReferencedStepFile(string reference)
    {
        using var hold = Workspaces.Exclusive();
        var folder = TestWorkspace.CreateEmptyBoard(_repo, WorkspaceRepos.Join(_repo), "fresh");
        var column = Path.Combine(folder, "columns", "work.yaml");
        const string originalReference = "./steps/work.yaml";
        var path = Path.Combine(folder, reference[2..]);
        if (reference != originalReference)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            System.IO.File.Move(Path.Combine(folder, originalReference[2..]), path);
            System.IO.File.WriteAllText(column, System.IO.File.ReadAllText(column).Replace(originalReference, reference));
        }
        var draft = new BoardDraft(_repo, "fresh");
        var opened = draft.Open();
        Assert.Equal(reference, opened.StepFiles["work"]);
        var saved = draft.Save(opened.Base, opened.Model with { Name = "Renamed" });
        Assert.Null(saved.Problem);
        Assert.Equal("./board.yaml", Assert.Single(saved.Changes).Path);

        var original = System.IO.File.ReadAllText(path);
        var edit = original.Replace("name: Work", "name: Edited externally");
        System.IO.File.WriteAllText(path, edit);
        Assert.Equal("Edited externally", BoardDefinition.Load(folder).Steps["work"].Name);
        var reopened = new BoardDraft(_repo, "fresh");
        Assert.Throws<InvalidOperationException>(() => reopened.Publish(saved.Base));
        Assert.Equal(edit, System.IO.File.ReadAllText(path));
        Assert.True(reopened.Open().Stale);
        Assert.Equal(opened.Model.Name, BoardDefinition.Load(folder).Board.Name);

        System.IO.File.WriteAllText(path, original);
        reopened.Publish(saved.Base);
        Assert.Equal("Renamed", BoardDefinition.Load(folder).Board.Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Publish_RejectsUnreadableChangesBeforeRendering(bool delete)
    {
        using var hold = Workspaces.Exclusive();
        var folder = TestWorkspace.CreateEmptyBoard(_repo, WorkspaceRepos.Join(_repo), "fresh");
        var draft = new BoardDraft(_repo, "fresh");
        var opened = draft.Open();
        var saved = draft.Save(opened.Base, opened.Model with { Name = "Renamed" });
        var path = Path.Combine(folder, "steps", "work.yaml");
        if (delete) System.IO.File.Delete(path);
        else System.IO.File.WriteAllText(path, "name: [");

        var conflict = Assert.Throws<InvalidOperationException>(() => draft.Publish(saved.Base));
        Assert.Contains("files changed", conflict.Message);
        if (delete) Assert.False(System.IO.File.Exists(path));
        else Assert.Equal("name: [", System.IO.File.ReadAllText(path));
    }

    private static BoardModel WithStep(BoardModel model, string column, StepDefinition step)
    {
        model.Columns.Single(c => c.Name == column).Steps.Add(step.Id);
        return model with { Steps = [.. model.Steps, new BoardStep(null, step)] };
    }

    private static StepDefinition Triage(string to = "spec") => new()
    {
        Id = "triage", Name = "Triage", Agents = [new StepMember { Id = "intake", Skill = "workflow/intake" }],
        Routes = [new RouteDefinition { Outcome = BoardDefinition.Completed, To = to }],
    };

    [Fact]
    public void NextStepFollowsTheSavedOrderWhileExplicitRoutesAndEarlierVersionsStayFixed()
    {
        using var hold = Workspaces.Exclusive();
        var folder = TestWorkspace.CreateEmptyBoard(_repo, WorkspaceRepos.Join(_repo), "fresh");
        var sut = new BoardDraft(_repo, "fresh");
        var opened = sut.Open();
        var model = opened.Model;
        var work = model.Steps.Single().Step;
        Assert.Equal("@next", work.Routes.Single().To);
        Assert.Equal("done", BoardDefinition.Load(folder).Steps["work"].Routes.Single().To);
        StepDefinition Step(string id) => new()
        {
            Id = id, Name = id, Agents = work.Agents, Repository = "none",
            Routes = [new() { Outcome = "completed", To = "@next" }]
        };
        var check = Step("inspect");
        check.Routes = [
            new() { Outcome = "clear", When = "Checks passed", To = "@next", Approval = new() { Mode = "always" } },
            new() { Outcome = "redo", When = "Try again", To = "next" },
            new() { Outcome = "finish", When = "Nothing left", To = "done" }
        ];
        model = WithStep(model, "Work", check);
        // The Done column sits between two work columns. The literal step ID "next" stays addressable.
        model.Columns.Add(new() { Name = "Later" });
        model = WithStep(model, "Later", Step("next"));
        model = WithStep(model, "Later", Step("pack"));
        var draft = sut.Save(opened.Base, model);
        Assert.Null(draft.Problem);
        sut.Publish(draft.Base);
        var snapshot = BoardVersions.FolderOf(_repo, "fresh", BoardVersions.Save(_repo, "fresh"));
        var edit = sut.Open();
        Assert.Equal("@next", edit.Model.Steps.Single(s => s.Step.Id == "inspect").Step.Routes[0].To);
        edit.Model.Columns.Single(c => c.Name == "Work").Steps.Reverse();
        var later = edit.Model.Columns.Single(c => c.Name == "Later");
        edit.Model.Columns.Remove(later);
        edit.Model.Columns.Insert(0, later);

        var moved = sut.Save(edit.Base, edit.Model);
        Assert.Null(moved.Problem);
        sut.Publish(moved.Base);

        var old = BoardDefinition.Load(snapshot).Steps;
        Assert.Equal("inspect", old["work"].Routes.Single().To);
        Assert.Equal("next", old["inspect"].Routes[0].To);
        Assert.Equal("done", old["pack"].Routes.Single().To);
        var current = BoardDefinition.Load(folder).Steps;
        Assert.Equal("inspect", current["pack"].Routes.Single().To);
        Assert.Equal(["work", "next", "done"], current["inspect"].Routes.Select(r => r.To));
        Assert.Equal("always", current["inspect"].Routes[0].Approval?.Mode);
        Assert.Equal("done", current["work"].Routes.Single().To);
    }

    [Fact]
    public void Open_ShowsTheBoardWithoutChangesOrProblems_When_NoDraftExists()
    {
        // Arrange
        var sut = Template();

        // Act
        var state = sut.Open();

        // Assert
        Assert.False(state.Drafted);
        Assert.Null(state.Problem);
        Assert.Empty(state.Changes);
        var approval = state.Model.Steps.Single(s => s.Step.Id == "approve").Step;
        Assert.Equal(900, approval.Routes.Single(r => r.Outcome == "WAITING").DelaySeconds);
        Assert.Equal(BoardDefinition.Load(Folder).Steps.Keys, state.Model.Columns.SelectMany(c => c.Steps));
        Assert.True(state.Model.Steps.Single(s => s.Step.Id == "merge").Step.ExclusiveTarget);
        Assert.Equal(2, state.Model.Steps.Single(s => s.Step.Id == "resolve").Step.AskAfterVisits);
        Assert.Contains(state.Model.Steps.Single(s => s.Step.Id == "gate").Step.Agents, a => a is { Id: "checks", Skill: "workflow/test-checks" });
    }

    [Fact]
    public void PublishCreatesAColumnFileAndItsSharedInstructions()
    {
        var draft = Template();
        var opened = draft.Open();
        var model = opened.Model;
        model.Columns.Single(c => c.Name == "Review").Steps.Remove("docs");
        model.Columns.Add(new() { File = "./columns/writing.yaml", Name = "Writing", Steps = ["docs"], Instructions = "./instructions/writing.md" });
        model.Texts["./instructions/writing.md"] = "Verify documentation against the change.";
        var saved = draft.Save(opened.Base, model);
        Assert.Null(saved.Problem);
        var edited = draft.SaveText(saved.Base, model, "./columns/writing.yaml",
            "name: Publishing\ninstructions: ./instructions/writing.md\nsteps: [./steps/docs.yaml]\n");
        Assert.Null(edited.Problem);
        draft.Publish(edited.Base);
        Assert.Contains("file: ./columns/writing.yaml", System.IO.File.ReadAllText(File("board.yaml")));
        var board = BoardDefinition.Load(Folder);
        Assert.Equal("Publishing", board.Board.Columns.Last().Name);
        var agent = board.Steps["docs"].Agents.First();
        Assert.Contains("Verify documentation against the change.", StepPrompts.AgentInstructions(board, agent));
        Assert.Empty(draft.Open().Changes);
    }

    [Fact]
    public void EditingANamePreservesExplicitRunnerHintsAndLeavesDefaultsUnset()
    {
        var draft = Template();
        var opened = draft.Open();
        var step = opened.Model.Steps.Single(s => s.Step.Id == "build").Step;
        Assert.Null(step.Effort);
        Assert.All(step.Agents, member => Assert.Null(member.Effort));
        step.Effort = "high";
        step.Agents[0].Effort = "medium";
        var configured = draft.Save(opened.Base, opened.Model);
        Assert.Null(configured.Problem);
        draft.Publish(configured.Base);
        var reopened = draft.Open();
        var renamed = draft.Save(reopened.Base, reopened.Model with { Name = "Renamed" });
        Assert.Null(renamed.Problem);
        draft.Publish(renamed.Base);
        var saved = BoardDefinition.Load(Folder).Steps;
        Assert.Equal("high", saved["build"].Effort);
        Assert.Equal("medium", saved["build"].Agents[0].Effort);
        Assert.Null(saved["merge"].Effort);
        Assert.Null(saved["merge"].Agents[0].Effort);
    }

    [Fact]
    public void PublishedBranchRetentionSurvivesEditingAndPublishing()
    {
        var draft = Template();
        var opened = draft.Open();
        var publishing = opened.Model.Steps.Single(s => s.Step.Id == "pr").Step;
        Assert.True(publishing.RetainBranch);
        Assert.False(opened.Model.Steps.Single(s => s.Step.Id == "build").Step.RetainBranch);
        publishing.RetainBranch = false;
        opened.Model.Steps.Single(s => s.Step.Id == "docs").Step.RetainBranch = true;
        var saved = draft.Save(opened.Base, opened.Model);
        Assert.Null(saved.Problem);
        draft.Publish(saved.Base);
        var steps = BoardDefinition.Load(Folder).Steps;
        Assert.False(steps["pr"].RetainBranch);
        Assert.True(steps["docs"].RetainBranch);
    }

    [Fact]
    public void CardTypeAliasesCanBeReplacedAndRemovedWithoutChangingTheTypeId()
    {
        var draft = Template();
        var path = File("card-types/bug.yaml");
        var legacy = System.IO.File.ReadAllLines(path).Where(line => !line.TrimStart().StartsWith("aliases:", StringComparison.Ordinal));
        System.IO.File.WriteAllLines(path, legacy);
        var opened = draft.Open();
        var types = opened.Model.CardTypes!;
        Assert.Equal("bug", JobType.Parse("Fix", BoardDefinition.Load(Folder)));
        Assert.Contains("fix", types["bug"].Aliases);
        types["bug"].Aliases = ["repair"];
        types["story"].Aliases = ["REPAIR"];
        var invalid = draft.Save(opened.Base, opened.Model);
        Assert.Contains("alias", invalid.Problem);
        types["story"].Aliases = [];
        var saved = draft.Save(invalid.Base, opened.Model);
        Assert.Null(saved.Problem);
        Assert.Equal("repair", Assert.Single(draft.Open().Model.CardTypes!["bug"].Aliases));
        draft.Publish(saved.Base);
        var published = BoardDefinition.Load(Folder);
        Assert.Null(JobType.Parse("fix", published));
        Assert.Null(JobType.Parse("feature", published));
        Assert.Equal("story", JobType.Parse("story", published));
        Assert.Equal("bug", JobType.Parse("Repair", published));
        Assert.Empty(draft.Open().Changes);
    }

    [Fact]
    public void Template_OffersAStarterWithAPlaceholder_ForEveryCardType()
    {
        // Arrange
        var sut = Template();

        // Act
        var types = sut.Open().Model.CardTypes!.Values;

        // Assert
        Assert.NotEmpty(types);
        Assert.All(types, type => Assert.Matches(@"\[[^\]]+\]", type.Starter));
    }

    [Fact]
    public void Publish_KeepsAnEditedStarterAndOmitsARemovedOne_When_TheOwnerChangesCardTypes()
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();
        opened.Model.CardTypes!["bug"].Starter = "Repair [what breaks]";
        opened.Model.CardTypes!["story"].Starter = null;

        // Act
        var saved = sut.Save(opened.Base, opened.Model);
        sut.Publish(saved.Base);

        // Assert
        Assert.Null(saved.Problem);
        var published = BoardDefinition.Load(Folder).CardTypes;
        Assert.Equal("Repair [what breaks]", published["bug"].Starter);
        Assert.Null(published["story"].Starter);
        Assert.DoesNotContain("starter:", System.IO.File.ReadAllText(File("card-types/story.yaml")));
    }

    [Fact]
    public void Publish_KeepsAPinnedHarnessAndDropsInherit_When_TheOwnerSetsHarnesses()
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();
        var step = opened.Model.Steps.First(s => s.Step.Agents.Count > 0).Step;
        step.Harness = "codex";
        step.Agents[0].Harness = BoardDefinition.InheritHarness;

        // Act
        var saved = sut.Save(opened.Base, opened.Model);
        sut.Publish(saved.Base);

        // Assert
        Assert.Null(saved.Problem);
        var published = BoardDefinition.Load(Folder).Steps[step.Id];
        Assert.Equal("codex", published.Harness);
        Assert.Null(published.Agents[0].Harness);
    }

    [Fact]
    public void Save_RejectsTheHarness_When_ItIsNotAnId()
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();
        opened.Model.Steps.First(s => s.Step.Agents.Count > 0).Step.Harness = "../codex";

        // Act
        var saved = sut.Save(opened.Base, opened.Model);

        // Assert
        Assert.Contains("harness", saved.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("Fix [this]\nand that")]
    [InlineData(null)]
    public void Save_RejectsTheStarter_When_ItIsBlankMultilineOrTooLong(string? starter)
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();
        opened.Model.CardTypes!["bug"].Starter = starter ?? new string('x', 301);

        // Act
        var saved = sut.Save(opened.Base, opened.Model);

        // Assert
        Assert.Contains("starter", saved.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CardTypeEditsReachNewSpecPromptsOnlyAfterPublish()
    {
        var draft = Template();
        var opened = draft.Open();
        var original = BoardDefinition.Load(Folder).CardTypeFor("bug", "spec")!;
        var bug = opened.Model.CardTypes!["bug"];
        var field = bug.Fields.Single(f => f.Id == "reproduction");
        field.Description = "Record the smallest repeatable example.";
        field.Instructions = "./card-types/missing.md";
        var invalid = draft.Save(opened.Base, opened.Model);
        Assert.NotNull(invalid.Problem);
        Assert.Throws<FileNotFoundException>(() => draft.Publish(invalid.Base));
        field.Instructions = null;
        var saved = draft.Save(invalid.Base, opened.Model);
        Assert.Null(saved.Problem);
        Assert.Equal("./card-types/bug.yaml", Assert.Single(saved.Changes).Path);
        Assert.Equal(field.Description, draft.Open().Model.CardTypes!["bug"].Fields.Single(f => f.Id == field.Id).Description);
        Assert.DoesNotContain(field.Description, original.Instructions("spec", "spec-writer", Folder));
        draft.Publish(saved.Base);
        Assert.Contains(field.Description, BoardDefinition.Load(Folder).CardTypeFor("bug", "spec")!.Instructions("spec", "spec-writer", Folder));
        Assert.Empty(draft.Open().Changes);
    }

    [Fact]
    public void CardTypeYamlEditedOutsideTheDraftBlocksPublication()
    {
        var draft = Template();
        var state = draft.Open();
        const string path = "./card-types/story.yaml";
        var original = state.Files.Single(f => f.Path == path).Text;
        var saved = draft.SaveText(state.Base, state.Model, path, original.Replace("name: Story", "name: User story"));
        Assert.Equal("User story", saved.Model.CardTypes!["story"].Name);
        System.IO.File.AppendAllText(File(path), "\n# Further edits\n");
        Assert.True(draft.Open().Stale);
        Assert.Throws<InvalidOperationException>(() => draft.Publish(saved.Base));
        draft.Discard(saved.Base);
        Assert.Equal("Story", draft.Open().Model.CardTypes!["story"].Name);
    }

    [Fact]
    public void InvalidRouteStaysInTheDraftAndBlocksPreviewAndPublication()
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();
        var board = System.IO.File.ReadAllText(File("board.yaml"));

        // Act
        var saved = sut.Save(opened.Base, WithStep(opened.Model, "Intake", Triage(to: "nowhere")));

        // Assert
        Assert.Contains("Unknown destination 'nowhere'", saved.Problem);
        Assert.Equal(board, System.IO.File.ReadAllText(File("board.yaml")));
        Assert.False(System.IO.File.Exists(File("steps/triage.yaml")));
        var reopened = sut.Open();
        Assert.True(reopened.Drafted);
        Assert.Contains(reopened.Model.Steps, s => s.Step.Id == "triage");

        Assert.Throws<InvalidDataException>(() => sut.DraftDefinition());
        Assert.Throws<InvalidDataException>(() => sut.Publish(saved.Base));
        Assert.False(System.IO.File.Exists(File("steps/triage.yaml")));
        Assert.True(sut.Open().Drafted);
    }

    [Fact]
    public void AddingAStepPreviewsAndPublishesOnlyTheChangedFiles()
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();
        var review = System.IO.File.ReadAllText(File("steps/review.yaml"));
        var saved = sut.Save(opened.Base, WithStep(opened.Model, "Intake", Triage()));

        Assert.Equal("changed", saved.Files.Single(f => f.Path == "./columns/intake.yaml").Kind);
        Assert.Equal("unchanged", saved.Files.Single(f => f.Path == "./board.yaml").Kind);
        Assert.Equal("./steps/triage.yaml", saved.StepFiles["triage"]);
        Assert.Equal("./steps/review.yaml", saved.StepFiles["review"]);
        Assert.Contains("id: triage", saved.Files.Single(f => f is { Path: "./steps/triage.yaml", Kind: "added" }).Text);
        Assert.Equal(new BoardFile("./steps/review.yaml", review, "unchanged"), saved.Files.Single(f => f.Path == "./steps/review.yaml"));
        Assert.Contains(saved.Files, f => f is { Path: "./columns/spec.yaml", Kind: "unchanged" });
        Assert.Contains("triage", sut.DraftDefinition().Steps.Keys);
        Assert.DoesNotContain("triage", BoardDefinition.Load(Folder).Steps.Keys);

        var published = sut.Publish(saved.Base);

        // Assert
        Assert.Equal([new BoardChange("./columns/intake.yaml", "changed"), new BoardChange("./steps/triage.yaml", "added")], published);
        Assert.Equal(review, System.IO.File.ReadAllText(File("steps/review.yaml")));
        // Publish keeps a CRLF checkout's line endings (core.autocrlf), so compare line content only.
        Assert.Contains("steps: [./steps/intake.yaml, ./steps/triage.yaml]\n", System.IO.File.ReadAllText(File("columns/intake.yaml")).ReplaceLineEndings("\n"));
        var definition = BoardDefinition.Load(Folder);
        Assert.Equal(["intake", "triage"], definition.Board.Columns.Single(c => c.Name == "Intake").Steps);
        Assert.False(sut.Open().Drafted);
    }

    [Fact]
    public void Publish_RemovesTheStepFile_When_AStepIsDeleted()
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();
        var approve = opened.Model.Steps.Single(s => s.Step.Id == "approve").Step;
        approve.Routes.Single(r => r.Outcome == "APPROVED").To = "merged";
        opened.Model.Columns.Single(c => c.Name == "Approve").Steps.Remove("merge");
        var saved = sut.Save(opened.Base, opened.Model);

        // Act
        var published = sut.Publish(saved.Base);

        // Assert
        Assert.Contains(new BoardChange("./steps/merge.yaml", "removed"), published);
        Assert.Contains(new BoardChange("./steps/approve.yaml", "changed"), published);
        Assert.False(System.IO.File.Exists(File("steps/merge.yaml")));
        Assert.DoesNotContain("merge", BoardDefinition.Load(Folder).Steps.Keys);
    }

    [Fact]
    public void Publish_Refuses_When_TheFilesChangedAfterTheDraftWasStarted()
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();
        var saved = sut.Save(opened.Base, WithStep(opened.Model, "Intake", Triage()));
        System.IO.File.AppendAllText(File("steps/review.yaml"), "# edited by hand\n");

        // Act
        var act = () => sut.Publish(saved.Base);

        // Assert
        Assert.Throws<InvalidOperationException>(act);
        Assert.True(sut.Open().Stale);
        Assert.False(System.IO.File.Exists(File("steps/triage.yaml")));
    }

    [Theory]
    [InlineData("./board.md")]
    [InlineData("./instructions/../config.md")]
    [InlineData("./skills/workflow/build/SKILL.md")]
    public void Save_ReportsAProblem_When_ATaskTextIsNotAPlainTaskFile(string path)
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();
        var texts = new Dictionary<string, string>(opened.Model.Texts) { [path] = "Do the work." };

        // Act
        var saved = sut.Save(opened.Base, opened.Model with { Texts = texts });

        // Assert
        Assert.NotNull(saved.Problem);
        Assert.Contains(path, saved.Problem);
    }

    [Fact]
    public void SharedInstructionsCanBePreviewedInADraftAndReopenedAfterPublishing()
    {
        var editor = Template();
        var opened = editor.Open();
        var step = opened.Model.Steps.Single(s => s.Step.Id == "review").Step;
        const string path = "./instructions/step-review.md";
        const string shared = "Check every changed path.";
        step.Instructions = path;
        opened.Model.Texts[path] = shared;
        var saved = editor.Save(opened.Base, opened.Model);
        Assert.Null(saved.Problem);

        var draft = editor.DraftDefinition();
        Assert.NotEmpty(draft.Steps["review"].Agents);
        Assert.All(draft.Steps["review"].Agents, a => Assert.Contains(shared, StepPrompts.AgentInstructions(draft, a)));
        Assert.False(System.IO.File.Exists(File(path)));
        editor.Publish(saved.Base);
        var reopened = editor.Open().Model;
        Assert.Equal(path, reopened.Steps.Single(s => s.Step.Id == "review").Step.Instructions);
        Assert.Equal(shared, reopened.Texts[path]);
    }

    [Fact]
    public void Publish_WritesATaskText_When_AMemberGetsNewInstructions()
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();
        var triage = Triage();
        triage.Agents[0].Instructions = "./instructions/triage-task.md";
        var model = WithStep(opened.Model, "Intake", triage);
        var saved = sut.Save(opened.Base, model with { Texts = new(model.Texts) { ["./instructions/triage-task.md"] = "Sort the request.\n" } });

        // Act
        sut.Publish(saved.Base);

        // Assert
        Assert.Equal("Sort the request.\n", System.IO.File.ReadAllText(File("instructions/triage-task.md")));
        Assert.Equal("./instructions/triage-task.md", BoardDefinition.Load(Folder).Steps["triage"].Agents[0].Instructions);
    }

    [Fact]
    public void DraftKeepsTheResolvedStepPathWhenTheDefaultNameIsTaken()
    {
        var draft = Template();
        System.IO.File.WriteAllText(File("steps/triage.yaml"), "# Unrelated file\n");
        var opened = draft.Open();
        var saved = draft.Save(opened.Base, WithStep(opened.Model, "Intake", Triage()));

        Assert.Null(saved.Problem);
        Assert.Equal("./steps/triage-2.yaml", saved.StepFiles["triage"]);
        var reopened = draft.Open();
        Assert.Equal(saved.StepFiles["triage"], reopened.StepFiles["triage"]);
        Assert.Contains("id: triage", reopened.Files.Single(f => f.Path == reopened.StepFiles["triage"]).Text);
    }

    [Fact]
    public void PublishingAnOlderBoardPreservesItsRoutesAndColumns()
    {
        var sut = Template();
        System.IO.File.AppendAllText(File("board.yaml"), "\nsuccessfulStates: [published]\n");
        var column = File("columns/done.yaml");
        var step = File("steps/merge.yaml");
        System.IO.File.WriteAllText(column, System.IO.File.ReadAllText(column).Replace("[merged,", "[published, merged,"));
        System.IO.File.WriteAllText(step, System.IO.File.ReadAllText(step).Replace("to: merged", "to: published"));
        var opened = sut.Open();
        var original = opened.Model.Steps.SelectMany(s => s.Step.Routes.Select(r => (s.Step.Id, r.Outcome, r.To))).ToList();
        Assert.Contains(original, route => route.To == "published");

        var saved = sut.Save(opened.Base, opened.Model with { Name = "Renamed" });
        Assert.Null(saved.Problem);
        sut.Publish(saved.Base);

        var reopened = sut.Open();
        Assert.Null(reopened.Problem);
        Assert.Equal(original, reopened.Model.Steps.SelectMany(s => s.Step.Routes.Select(r => (s.Step.Id, r.Outcome, r.To))));
        Assert.Contains(reopened.Model.Columns, c => c.States.Contains("published") && c.States.Contains("merged"));
    }

    [Fact]
    public void BoardYamlCannotIntroduceAnUnknownEndState()
    {
        var sut = Template();
        var opened = sut.Open();
        var yaml = opened.Files.Single(file => file.Path == "./board.yaml").Text;

        var refused = sut.SaveText(opened.Base, opened.Model, "./board.yaml", yaml + "\nsuccessfulStates: [published]\n");

        Assert.NotNull(refused.Problem);
        Assert.False(refused.Drafted);
        Assert.False(sut.Open().Drafted);
        Assert.DoesNotContain("successfulStates", System.Text.Json.JsonSerializer.Serialize(opened.Model, BoardDraft.Json));
    }

    [Fact]
    public void SaveText_TakesAStepFileIntoTheDraft_When_ItsYamlCanBeRead()
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();
        var text = System.IO.File.ReadAllText(File("steps/review.yaml")).Replace("name: Review", "name: Peer review");

        // Act
        var saved = sut.SaveText(opened.Base, opened.Model, "./steps/review.yaml", text);

        // Assert
        Assert.Null(saved.Problem);
        Assert.True(saved.Drafted);
        Assert.Equal("Peer review", saved.Model.Steps.Single(s => s.Step.Id == "review").Step.Name);
        Assert.Equal("Peer review", sut.Open().Model.Steps.Single(s => s.Step.Id == "review").Step.Name);
    }

    [Fact]
    public void SaveText_NamesTheLineAndKeepsTheDraft_When_TheYamlCannotBeRead()
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();

        // Act
        var saved = sut.SaveText(opened.Base, opened.Model, "./steps/review.yaml", "id: review\nname: [unclosed\n");

        // Assert
        Assert.Contains("./steps/review.yaml, line", saved.Problem);
        Assert.False(saved.Drafted);
        Assert.Equal("Review", sut.Open().Model.Steps.Single(s => s.Step.Id == "review").Step.Name);
    }

    [Fact]
    public void SaveText_MovesTheReferences_When_AStepGetsAnotherId()
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();
        var text = System.IO.File.ReadAllText(File("steps/gate.yaml")).Replace("id: gate", "id: checks-step");

        // Act
        var saved = sut.SaveText(opened.Base, opened.Model, "./steps/gate.yaml", text);

        // Assert
        Assert.Null(saved.Problem);
        Assert.Contains("checks-step", saved.Model.Columns.Single(c => c.Name == "Build & test").Steps);
        Assert.Equal("checks-step", saved.Model.Steps.Single(s => s.Step.Id == "build").Step.Routes.Single().To);
    }

    [Fact]
    public void SaveText_ReportsAProblem_When_BoardYamlNamesAFileThatIsNoStep()
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();
        var text = System.IO.File.ReadAllText(File("columns/intake.yaml")).Replace("./steps/intake.yaml", "./steps/unknown.yaml");

        // Act
        var saved = sut.SaveText(opened.Base, opened.Model, "./columns/intake.yaml", text);

        // Assert
        Assert.Contains("./steps/unknown.yaml is not a step of this board", saved.Problem);
        Assert.Contains("intake", saved.Model.Columns.Single(c => c.Name == "Intake").Steps);
    }

    [Fact]
    public void Discard_DropsTheDraft_When_OneExists()
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();
        var saved = sut.Save(opened.Base, WithStep(opened.Model, "Intake", Triage()));

        // Act
        sut.Discard(saved.Base);

        // Assert
        var state = sut.Open();
        Assert.False(state.Drafted);
        Assert.DoesNotContain(state.Model.Steps, s => s.Step.Id == "triage");
    }

    [Fact]
    public void CreateEmpty_MakesTheSmallestBoardThatLoads_When_TheNameIsFree()
    {
        // Arrange
        var name = "Support: first line";

        // Act
        BoardDraft.CreateEmpty(_repo, "fresh", name);

        // Assert
        var definition = BoardDefinition.Load(BoardFolders.DirectoryFor(_repo, "fresh"));
        Assert.Equal(name, definition.Board.Name);
        Assert.Equal("work", definition.Board.Start);
        Assert.Equal(["Needs you", "Work", "Done"], definition.Board.Columns.Select(c => c.Name));
    }

    [Fact]
    public void CreateEmpty_Refuses_When_TheBoardExists()
    {
        // Arrange
        Template();

        // Act
        var act = () => BoardDraft.CreateEmpty(_repo, Key, "Again");

        // Assert
        Assert.Throws<InvalidOperationException>(act);
    }

    [Fact]
    public void CreateEmpty_WritesWhatTheBoardIsFor_When_InstructionsAreGiven()
    {
        // Act
        BoardDraft.CreateEmpty(_repo, "fresh", "Support", "  Fix customer bugs.\r\nNothing else.  ");

        // Assert
        var folder = BoardFolders.DirectoryFor(_repo, "fresh");
        var definition = BoardDefinition.Load(folder);
        Assert.Equal("./instructions.md", definition.Board.Instructions);
        Assert.Equal("Fix customer bugs.\nNothing else.\n", System.IO.File.ReadAllText(Path.Combine(folder, "instructions.md")).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void CreateEmpty_ProvidesQuestionInstructions_When_NoneAreGiven()
    {
        // Act
        BoardDraft.CreateEmpty(_repo, "fresh", "Support", " ");

        // Assert
        var folder = BoardFolders.DirectoryFor(_repo, "fresh");
        Assert.Equal("./instructions.md", BoardDefinition.Load(folder).Board.Instructions);
        Assert.Contains("ASK", System.IO.File.ReadAllText(Path.Combine(folder, "instructions.md")).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void CreateFromTemplate_WritesWhatTheBoardIsFor_When_InstructionsAreGiven()
    {
        // Act
        BoardDraft.CreateFromTemplate(_repo, "fresh", "Brownfield", "Modernise the legacy checkout.");

        // Assert
        var folder = BoardFolders.DirectoryFor(_repo, "fresh");
        var definition = BoardDefinition.Load(folder);
        Assert.Equal(("Brownfield", "./instructions.md"), (definition.Board.Name, definition.Board.Instructions));
        Assert.Equal("Modernise the legacy checkout.\n", System.IO.File.ReadAllText(Path.Combine(folder, "instructions.md")).ReplaceLineEndings("\n"));
        Assert.False(new BoardDraft(_repo, "fresh").Open().Drafted);
    }

    [Fact]
    public void Publish_WritesTheBoardsInstructions_When_TheEditorGivesThemText()
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();
        var model = opened.Model with { Instructions = "./instructions.md", Texts = new(opened.Model.Texts) { ["./instructions.md"] = "Bugs only.\n" } };
        var saved = sut.Save(opened.Base, model);

        // Act
        var published = sut.Publish(saved.Base);

        // Assert
        Assert.Equal([new BoardChange("./instructions.md", "changed")], published);
        Assert.Contains("instructions: ./instructions.md\n", System.IO.File.ReadAllText(File("board.yaml")).ReplaceLineEndings("\n"));
        var reopened = sut.Open().Model;
        Assert.Equal(("./instructions.md", "Bugs only.\n"), (reopened.Instructions, reopened.Texts["./instructions.md"].ReplaceLineEndings("\n")));
    }

    [Fact]
    public void Save_NamesTheProblem_When_TheBoardsInstructionsAreAFileTheEngineOwns()
    {
        // Arrange
        var sut = Template();
        var opened = sut.Open();
        var model = opened.Model with { Instructions = "./config.md", Texts = new(opened.Model.Texts) { ["./config.md"] = "Overwritten.\n" } };

        // Act
        var saved = sut.Save(opened.Base, model);

        // Assert
        Assert.Contains("not in ./config.md", saved.Problem);
    }
}

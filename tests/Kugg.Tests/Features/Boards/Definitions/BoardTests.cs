using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using Kugg.Tests.Features.Agents;
using Kugg.Tests.Features.CardExecution;

namespace Kugg.Tests.Features.Boards.Definitions;

public sealed class BoardTests : IDisposable
{
    private readonly string _repo = TestWorkspace.NewCheckout("workspace-tests-");
    public void Dispose() => TestWorkspace.DeleteCheckout(_repo);

    [Theory]
    [InlineData("story", "Intent")]
    [InlineData("bug", "Reproduction and expected behaviour")]
    [InlineData("issue", "Problem and impact")]
    [InlineData("task", "Objective")]
    public void ConfiguredWriterReadsOnlyItsAssignedFieldsFromItsReport(string id, string label)
    {
        TestWorkspace.WriteTemplate(_repo, BoardTemplate.Default);
        var board = BoardDefinition.Load(_repo);
        var job = new Kugg.Domain.Cards.Card { Id = "123", Title = "Greeting", Branch = "work", Base = "main", Type = id };
        var type = Assert.IsType<CardTypeDefinition>(board.CardTypeFor(id, "spec"));
        Assert.True(type.WritesFields("spec", "spec-writer"));
        Assert.False(type.WritesFields("spec", "reviewer"));
        Assert.Contains("## " + label, type.Instructions("spec", "spec-writer", board.Folder));
        Assert.Contains("Keep IDs on revisions", type.Instructions("spec", "spec-writer", board.Folder));
        Assert.Throws<InvalidDataException>(() => board.CardTypeFor(null, "spec"));

        var path = Path.Combine(_repo, "agent-report.md");
        var fields = $"## {label}\nFirst line.\nSecond line.\n\n## Acceptance criteria\n";
        const string ac = "- AC-1 **Given** a card\n  **When** opened\n  **Then** its fields appear\n  Verify: browser test";
        File.WriteAllText(path, fields + ac);
        job.CardFields = type.ReadFields("spec", "spec-writer", path);
        Assert.Equal("First line.\nSecond line.", job.CardFields[0].Text);
        Assert.Equal("its fields appear", Assert.Single(job.CardFields[1].Scenarios!).Then);
        File.WriteAllText(path, fields + ac + "\n" + ac);
        Assert.Throws<InvalidDataException>(() => type.ReadFields("spec", "spec-writer", path));
        File.WriteAllText(path, fields + ac.Replace("**When**", "**Then**"));
        Assert.Throws<InvalidDataException>(() => type.ReadFields("spec", "spec-writer", path));
    }

    [Fact]
    public void BoardColumnStepAndAgentFilesReachEveryReviewerInOrder()
    {
        BoardInstaller.Create(_repo, "sample");
        var folder = BoardFolders.DirectoryFor(_repo, "sample");
        File.WriteAllText(Path.Combine(folder, "instructions/review.md"), "Column marker.");
        File.WriteAllText(Path.Combine(folder, "instructions/review-step.md"), "Step marker.");
        var stepPath = Path.Combine(folder, "steps/review.yaml");
        File.WriteAllText(stepPath, File.ReadAllText(stepPath).ReplaceLineEndings("\n")
            .Replace("execution: parallel\n", "instructions: ./instructions/review-step.md\nexecution: parallel\n"));
        var board = BoardDefinition.Load(folder);
        var skills = SkillCatalog.VisibleForBoard(folder);
        foreach (var reviewer in board.Steps["review"].Agents)
        {
            var prompt = StepPrompts.AgentInstructions(board, reviewer);
            var skillBody = SkillProfile.Instructions(File.ReadAllText(skills[reviewer.Skill!].SkillFile)).Trim();
            var firstSkillLine = skillBody.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)[0];
            var markers = new[] { "When you need a decision", "Column marker.", "Step marker.", firstSkillLine };
            var position = -1;
            foreach (var marker in markers)
            {
                position = prompt.IndexOf(marker, position + 1, StringComparison.Ordinal);
                Assert.True(position >= 0, $"Missing or unordered {marker} for {reviewer.Id}");
            }
        }
        Assert.DoesNotContain("Column marker.", StepPrompts.AgentInstructions(board, board.Steps["approve"].Agents[0]));
    }

    [Fact]
    public void HealthCommandsUseTheSameCardDirectoryAcrossReviewSteps()
    {
        BoardInstaller.Create(_repo, "sample");
        var board = BoardDefinition.Load(BoardFolders.DirectoryFor(_repo, "sample"));
        var store = CardStore.Runtime(_repo, "sample");
        var builder = new StepPromptBuilder(store, new(TimeSpan.FromMinutes(1), () => store.ConfigPath, MissingModels.Default), []);
        var job = new Card
        {
            Id = "001", Title = "Totals", Worktree = _repo, Base = "main", Branch = "totals",
            Workflow = new() { Workspace = "sample" }
        };
        var folder = store.JobDirectory(job.Id);
        var reviews = board.Steps.Values.Where(s => s.Agents.Any(a => a.Skill == "review/repository-health")).ToList();
        Assert.NotEmpty(reviews);
        foreach (var step in reviews)
        {
            job.Stage = step.Id;
            var visit = Directory.CreateDirectory(Path.Combine(folder, $"visit-{++job.Progress.Visit}")).FullName;
            var health = Assert.Single(step.Agents, a => a.Skill == "review/repository-health");
            var prompt = builder.WritePrompt(new(board, job, step, health, visit), null);
            var commands = File.ReadLines(prompt.File).Where(line => line.StartsWith("python3 -I -B", StringComparison.Ordinal));
            foreach (var mode in new[] { "--plan", "--report" })
                Assert.Contains($"--card-dir \"{folder.Replace('\\', '/')}\"", Assert.Single(commands, line => line.Contains(mode)));
        }
    }

    [Fact]
    public void ReturnedBuildCanLocateBothIndependentCorrectionsFromTheSameVisit()
    {
        BoardInstaller.Create(_repo, "sample");
        var board = BoardDefinition.Load(BoardFolders.DirectoryFor(_repo, "sample"));
        var store = CardStore.Runtime(_repo, "sample");
        var review = board.Steps["review-change"];
        var job = new Card
        {
            Id = "001", Title = "Totals", Worktree = _repo, Base = "main", Branch = "totals",
            Stage = review.Id, Workflow = new() { Workspace = "sample", Visit = 4 }
        };
        var previous = Directory.CreateDirectory(Path.Combine(store.JobDirectory(job.Id), "visit-4")).FullName;
        var reports = review.Agents.Select(member => new MemberReport(member.Id, "CHANGES",
            member.Skill == "review/repository-health" ? "H7: Clarify units." : "T3: Reproduce rounding.")).ToList();
        foreach (var report in reports)
        {
            File.WriteAllText(Path.Combine(previous, report.Id + ".md"), report.Text);
            StepDelivery.SaveReceipt(Path.Combine(previous, report.Id + StepDelivery.ReceiptFile), report);
        }

        Workflow.FollowRoute(job, new(board, "sample", new HashSet<string>()), review, Workflow.Decide(review, reports));
        Assert.Equal("build", job.Stage);
        var build = board.Steps[job.Stage];
        var visit = Directory.CreateDirectory(Path.Combine(store.JobDirectory(job.Id), $"visit-{job.Progress.Visit}")).FullName;
        var builder = new StepPromptBuilder(store, new(TimeSpan.FromMinutes(1), () => store.ConfigPath, MissingModels.Default), []);
        var assignment = builder.WritePrompt(new(board, job, build, Assert.Single(build.Agents), visit), null);
        var history = Assert.Single(File.ReadLines(assignment.File), line => line.Contains(previous.Replace('\\', '/')));
        Assert.Contains("general", history);
        Assert.Contains("health", history);
        Assert.DoesNotContain("./instructions/review-health.md", assignment.Sources);
        Assert.Contains("./skills/workflow/build/SKILL.md", assignment.Sources);
    }

    [Fact]
    public void CardTitleLimitCountsVisibleCharactersInTheReport()
    {
        var type = new CardTypeDefinition { Fields = [new() { Id = "title", Label = "عنوان", FillAt = "work", Writer = "agent" }] };
        var path = Path.Combine(_repo, "report.md");
        var title = string.Concat(Enumerable.Repeat("कि", 140));
        File.WriteAllText(path, $"## عنوان\n{title}");
        Assert.Equal(title, Assert.Single(type.ReadFields("work", "agent", path)).Text);

        File.AppendAllText(path, "界");
        Assert.Throws<InvalidDataException>(() => type.ReadFields("work", "agent", path));
    }

    [Fact]
    public void FieldsFollowTheirOwnStepAndWriter()
    {
        var type = new CardTypeDefinition { Id = "task", Name = "Task", Fields =
        [
            new() { Id = "summary", Label = "Summary", FillAt = "approve", Writer = "owner", Description = "Summarize the decision.", Instructions = "./detail.md" },
            new() { Id = "cost", Label = "Cost", FillAt = "approve", Writer = "buyer" },
            new() { Id = "notes", Label = "Notes" }
        ] };
        File.WriteAllText(Path.Combine(_repo, "detail.md"), "Cite the approval.");
        var prompt = type.Instructions("approve", "owner", _repo);
        Assert.Contains("Cite the approval.", prompt);
        Assert.DoesNotContain("## Cost", prompt);
        Assert.DoesNotContain("## Notes", prompt);
        var report = Path.Combine(_repo, "owner.md");
        File.WriteAllText(report, "## Summary\nReady to ship.\n## Cost\nOut of scope.");
        Assert.Equal("Ready to ship.", Assert.Single(type.ReadFields("approve", "owner", report)).Text);
    }

    [Fact, Trait("Platform", "Windows")]
    public async Task MoveDirectory_Moves_When_AFileInsideIsHeldOpenForAMoment()
    {
        // Arrange: a new folder whose file another process holds, as a virus scanner does on Windows.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to move a folder with an open file.");
        var source = Directory.CreateDirectory(Path.Combine(_repo, ".creating-x")).FullName;
        var target = Path.Combine(_repo, "board");
        var file = Path.Combine(source, "board.yaml");
        File.WriteAllText(file, "id: x");
        var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        var released = Task.Delay(400, TestContext.Current.CancellationToken).ContinueWith(_ => held.Dispose(), TaskScheduler.Default);

        // Act
        BoardFolders.MoveDirectory(source, target);
        await released;

        // Assert
        Assert.True(File.Exists(Path.Combine(target, "board.yaml")));
        Assert.False(Directory.Exists(source));
    }

    [Theory]
    [InlineData("  - ")]
    [InlineData("  - name: Broken\n    steps: [null]")]
    public void IncompleteColumnReportsAConfigurationError(string column)
    {
        var board = Path.Combine(_repo, "board.yaml");
        File.WriteAllText(board, $"id: test\nname: Test\nstart: read\ncolumns:\n{column}\n");
        Assert.Throws<InvalidDataException>(() => BoardDefinition.Load(_repo));
    }

    [Fact]
    public void Create_KeepsTheRepositorysOwnChatSkillAndSettings_When_ASecondBoardIsMade()
    {
        // Arrange
        BoardInstaller.Create(_repo, "dark-factory");
        var claude = Path.Combine(_repo, ".claude", "skills", "factory", "SKILL.md");
        var agents = Path.Combine(_repo, ".agents", "skills", "factory", "SKILL.md");
        var settings = Path.Combine(_repo, "kugg.md");
        var bundled = File.ReadAllText(claude);
        Assert.Contains("name: factory", bundled);
        Assert.Equal(bundled, File.ReadAllText(agents));
        File.WriteAllText(claude, "custom instructions");
        File.WriteAllText(settings, "# Our settings");
        File.Delete(agents);

        // Act
        BoardInstaller.Create(_repo, "brownfield");

        // Assert
        Assert.Equal("custom instructions", File.ReadAllText(claude));
        Assert.Equal("# Our settings", File.ReadAllText(settings));
        Assert.Equal(bundled, File.ReadAllText(agents));
    }

    [Fact, Trait("Platform", "Windows")]
    public void Load_ReadsTheBoard_While_AnEditorHoldsAFileOpenToSaveIt()
    {
        // Arrange: an editor in the middle of saving a step, its file open for writing.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses a read that does not share write access.");
        BoardInstaller.Create(_repo, "dark-factory");
        var folder = BoardFolders.DirectoryFor(_repo, "dark-factory");
        using var editor = new FileStream(Path.Combine(folder, "steps", "review.yaml"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

        // Act: the dashboard's poll reads the board.
        var definition = BoardDefinition.Load(folder);

        // Assert
        Assert.Contains("review", definition.Steps.Keys);
    }

    [Fact]
    public void SkillExplorerFollowsOnlyDocumentedFilesAndRelatedWorkspaceSkills()
    {
        var first = Path.Combine(_repo, "skills", "first");
        var second = Path.Combine(_repo, "skills", "second");
        Directory.CreateDirectory(Path.Combine(first, "references"));
        Directory.CreateDirectory(second);
        File.WriteAllText(Path.Combine(first, "SKILL.md"), """
            # Local check

            | Read | When |
            | --- | --- |
            | `references/check.md` | When changing a handler |

            ```
            `internal.md`
            ```
            [External](https://example.com/check.md)
            [Missing](absent.md)
            [Outside](../../outside.md)
            """);
        File.WriteAllText(Path.Combine(first, "internal.md"), "Unlinked");
        File.WriteAllText(Path.Combine(first, "references", "check.md"), "[Second](../../second/SKILL.md)");
        File.WriteAllText(Path.Combine(second, "SKILL.md"), "[First](../first/SKILL.md)");
        File.WriteAllText(Path.Combine(_repo, "outside.md"), "Outside the skill library");
        var installed = new HashSet<string> { "first", "second" };
        var root = SkillReferences.Read(_repo, "first", [], installed);
        var check = Assert.Single(root.References);
        Assert.Equal(("first/references/check.md", "When changing a handler", 5), (check.Path, check.Context, check.Line));
        var next = SkillReferences.Read(_repo, "first", [check.Path, "second/SKILL.md"], installed);
        Assert.Equal("first/SKILL.md", Assert.Single(next.References).Path);
        Assert.Throws<InvalidDataException>(() => SkillReferences.Read(_repo, "first", ["first/internal.md"], installed));
        Assert.Throws<InvalidDataException>(() => SkillReferences.Read(_repo, "first", ["second/SKILL.md"], installed));
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public void CreateMakesIndependentEditableDefinitions()
    {
        BoardInstaller.Create(_repo, "dark-factory");
        var first = BoardFolders.DirectoryFor(_repo, "dark-factory");
        var readme = Path.Combine(first, "README.md");
        var snapshot = File.ReadAllText(readme);
        Assert.Contains("```mermaid", snapshot);
        Assert.Contains("security-review", snapshot);
        Assert.Contains("workspace=dark-factory", snapshot);

        var second = BoardFolders.DirectoryFor(_repo, "brownfield");
        BoardFolders.Snapshot(first, second);
        var definition = BoardDefinition.Load(second);
        var security = definition.Steps["review"].Agents.First(a => a.Id == "security");
        Assert.Equal("review/security-review", security.Skill);
        foreach (var step in new[] { "spec", "build", "review" })
        {
            var agent = Assert.Single(definition.Steps[step].Agents, a => a.AssignedSkills().Contains("guidelines/ai-native-code"));
            Assert.Contains("guidelines/ai-native-code/SKILL.md", StepPrompts.AgentInstructions(definition, agent));
        }
        Assert.DoesNotContain("guidelines/add-test", definition.Steps["review"].Agents.SelectMany(agent => agent.AssignedSkills()));
        var instructions = StepPrompts.AgentInstructions(definition, security);
        Assert.Contains("# Writing for this board", instructions);
        Assert.DoesNotContain("{{include:", instructions);
        Assert.NotEqual(CardStore.Runtime(_repo, "dark-factory").StateDirectory,
            CardStore.Runtime(_repo, "brownfield").StateDirectory);
    }

    [Fact]
    public void FrontendWorkspaceAddsBothFrontendReviewersInTheAgentList()
    {
        File.WriteAllText(Path.Combine(_repo, "package.json"), """{ "dependencies": { "react": "19.0.0" } }""");
        BoardInstaller.Create(_repo, "web");
        var definition = BoardDefinition.Load(BoardFolders.DirectoryFor(_repo, "web"));
        Assert.Equal(["security", "code", "test", "observability", "health", "ux-review", "ui-review"],
            definition.Steps["review"].Agents.Select(a => a.Id));
    }

    [Fact]
    public void SnapshotKeepsRouteOrderAndAgentInstructionsWhenAuthorEditsLiveDefinition()
    {
        BoardInstaller.Create(_repo, "sample");
        var live = BoardFolders.DirectoryFor(_repo, "sample");
        var version = BoardVersions.Save(_repo, "sample");
        var snapshot = BoardVersions.FolderOf(_repo, "sample", version);
        var edited = Path.Combine(live, "steps", "review.yaml");
        File.WriteAllText(edited, File.ReadAllText(edited).Replace("to: docs", "to: misspelled"));
        File.WriteAllText(Path.Combine(live, "instructions", "review.md"), "edited");

        Assert.Contains("misspelled", Assert.Throws<InvalidDataException>(() => BoardDefinition.Load(live)).Message);
        var saved = BoardDefinition.Load(snapshot);
        Assert.Equal(["CHANGES", "PASS"], saved.Steps["review"].Routes.Select(r => r.Outcome));
        Assert.Equal("parallel", saved.Steps["review"].Execution);
        Assert.DoesNotContain("misspelled", File.ReadAllText(Path.Combine(snapshot, "steps", "review.yaml")));
        Assert.NotEqual("edited", StepPrompts.Instructions(saved, "./instructions/review.md"));
    }

    [Theory]
    [InlineData("./../outside.yaml")]
    [InlineData("C:/private/step.yaml")]
    public void ReferencesMustStayInsideTheDefinition(string reference)
    {
        Assert.Throws<InvalidDataException>(() => BoardDefinition.Resolve(_repo, reference));
    }
}

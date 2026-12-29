using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.CardExecution;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Home;

namespace Kugg.UnitTests.Features.CardExecution;

public sealed class BoardAgentTests : IDisposable
{
    [Theory]
    [InlineData("UNCLEAR", "ASK")]
    [InlineData("ASK", "@ask")]
    public void OnlyTheOwnerQuestionInterruptsIndependentRoutes(string internalOutcome, string question)
    {
        // Arrange
        var step = new StepDefinition { Id = "sort", Routes = [new() { Outcome = internalOutcome, To = "pack" }] };
        var first = new MemberReport("one", internalOutcome, "Check the evidence");
        var second = new MemberReport("two", question, "Which region?");

        // Act
        var sut = Workflow.Decide(step, [first, second]);

        // Assert
        Assert.Equal(question, StepRunner.Chosen(step, question));
        Assert.Equal(new StepOutcome(question, second.Text), sut);
        Assert.Equal(internalOutcome, Workflow.Decide(step, [first]).Outcome);
    }

    private string? _repo;
    public void Dispose()
    {
        if (_repo != null) TestWorkspace.DeleteCheckout(_repo);
    }

    private string Workspace()
    {
        _repo = Directory.CreateTempSubdirectory("board-definition-").FullName;
        TestWorkspace.WriteTemplate(_repo, "sample");
        return _repo;
    }

    private string InstalledBoard()
    {
        _repo = TestWorkspace.NewCheckout("workspace-agent-tests-");
        BoardInstaller.Create(_repo, "sample");
        return BoardFolders.DirectoryFor(_repo, "sample");
    }

    private static void Rewrite(string file, string old, string replacement)
    {
        var text = File.ReadAllText(file).ReplaceLineEndings("\n");
        Assert.Contains(old, text);
        File.WriteAllText(file, text.Replace(old, replacement));
    }

    [Fact]
    public void SharedSkillsReachEveryAgentWithoutBecomingIndividualAssignments()
    {
        // Arrange
        var folder = InstalledBoard();
        var path = Path.Combine(folder, "steps/review.yaml");
        Rewrite(path, "models: [automatic]", "models: [inherit]");
        Rewrite(path, "agents:", "skills: [workflow/acceptance]\nharness: inherit\nagents:");

        // Act
        var sut = BoardDefinition.Load(folder);
        var step = sut.Steps["review"];

        // Assert
        Assert.All(step.Agents, agent =>
        {
            Assert.Contains("workflow/acceptance", agent.AssignedSkills());
            Assert.DoesNotContain("workflow/acceptance", agent.Skills);
            Assert.Single(StepPrompts.SupportingSkillFiles(sut, agent), file => file.EndsWith("/workflow/acceptance/SKILL.md"));
            Assert.Equal(["shared"], MemberHarness.Plan(step, agent, "codex", "codex", "shared", null, null, null).Models);
        });
        Assert.Contains("workflow/acceptance", BoardYamlWriter.Step(step));
    }

    [Theory]
    [InlineData("skills: [unknown/not-present]")]
    [InlineData("skills: [workflow/acceptance, workflow/acceptance]")]
    [InlineData("models: [inherit, specific]")]
    [InlineData("harness: automatic")]
    public void InvalidStepDefaultsAreRejected(string setting)
    {
        // Arrange
        var folder = InstalledBoard();
        Rewrite(Path.Combine(folder, "steps/review.yaml"), "agents:", setting + "\nagents:");

        // Act
        var sut = Record.Exception(() => BoardDefinition.Load(folder));

        // Assert
        Assert.IsType<InvalidDataException>(sut);
    }

    private static Card Job(int visit, int? visitLimit) => new()
    {
        Id = "001-card", Title = "Card", Branch = "workspace/sample/001-card", Base = "main",
        Workflow = new() { Workspace = "sample", Visit = visit, VisitLimit = visitLimit },
        Steps = [new StepRun { Step = "builder" }],
    };

    [Theory]
    [InlineData("model: opus")]
    [InlineData("models: [opus, sonnet]")]
    [InlineData("models: null")]
    [InlineData("models: ['not a model']")]
    public void Load_LeavesTheMemberOnTheJobsModel_When_ItsSkillHeaderNamesAModel(string header)
    {
        // Arrange
        var folder = Workspace();
        TestBoards.ClearModelsAndSkills(folder, "review");
        var skill = Directory.CreateDirectory(Path.Combine(folder, "skills", "pinned"));
        File.WriteAllText(Path.Combine(skill.FullName, "SKILL.md"), $"---\n{header}\naccess: read-only\n---\nReview.\n");
        Rewrite(Path.Combine(folder, "steps", "review.yaml"), "  - id: security\n    skill: review/security-review\n", "  - id: security\n    skill: pinned\n");

        // Act
        var sut = BoardDefinition.Load(folder).Steps["review"].Agents.Single(a => a.Id == "security");

        // Assert
        Assert.Empty(sut.Models);
        Assert.Equal(SkillProfile.ReadOnly, sut.Access);
    }

    [Fact]
    public void Parse_ReadsHeaderAndBody_When_FileHasHeader()
    {
        // Arrange
        const string text = "---\nname: Architect\ndescription: Advises on design.\nicon: spec\nmodels: [opus, sonnet]\n"
            + "access: read-only\nskills: [review/design-review, docs/to-adr]\ntools: Read, Grep, Glob\n---\n\nGround advice in the ADRs.\n";

        // Act
        var sut = SkillProfile.Parse(text);

        // Assert
        Assert.Equal(("Architect", "Advises on design.", "spec", SkillProfile.ReadOnly), (sut.Name, sut.Description, sut.Icon, sut.Access));
        Assert.Equal(["review/design-review", "docs/to-adr"], sut.Skills);
        Assert.Equal(["Read", "Grep", "Glob"], sut.AllowedTools);
        Assert.Equal("Ground advice in the ADRs.\n", sut.Body);
    }

    [Fact]
    public void Parse_ReturnsDefaults_When_FileHasNoHeader()
    {
        // Arrange
        const string text = "Compare the issue with known incidents.\n";

        // Act
        var sut = SkillProfile.Parse(text);

        // Assert
        Assert.Null(sut.Access);
        Assert.Empty(sut.Skills);
        Assert.Empty(sut.AllowedTools);
        Assert.Equal(text, sut.Body);
        Assert.Equal(text, SkillProfile.Instructions(text));
    }

    [Theory]
    [InlineData("---\naccess: admin\n---\nBody")]
    [InlineData("---\nname: Unclosed\nBody")]
    [InlineData("---\nskills: [review, review]\n---\nBody")]
    public void Parse_Throws_When_HeaderIsInvalid(string text)
    {
        // Arrange
        var act = () => SkillProfile.Parse(text);

        // Act
        var error = Record.Exception(act);

        // Assert
        Assert.IsType<InvalidDataException>(error);
    }

    [Fact]
    public void Files_YieldsBoardRelativePathsAndText_When_TemplateIsRead()
    {
        // Arrange
        string[] expected = ["board.yaml", "steps/review.yaml", "instructions.md", "instructions/review.md"];

        // Act
        var sut = BoardTemplate.Files().ToDictionary(file => file.Path, file => file.Text);

        // Assert
        Assert.Subset(sut.Keys.ToHashSet(), expected.ToHashSet());
        Assert.DoesNotContain(sut.Keys, path => path.Contains('\\'));
        Assert.StartsWith("id: dark-factory", sut["board.yaml"]);
    }

    [Fact]
    public void MembersReadSharedInstructionsThenSkillAndOwnInstructions()
    {
        var folder = Workspace();
        File.WriteAllText(Path.Combine(folder, "instructions", "review.md"), "Shared review rules");
        File.WriteAllText(Path.Combine(folder, "instructions", "review-security.md"), "Inspect security boundaries");
        Rewrite(Path.Combine(folder, "steps", "review.yaml"),
            "  - id: security\n    skill: review/security-review\n",
            "  - id: security\n    skill: review/security-review\n    instructions: ./instructions/review-security.md\n");
        var board = BoardDefinition.Load(folder);
        var step = board.Steps["review"];
        foreach (var member in step.Agents)
        {
            var prompt = StepPrompts.AgentInstructions(board, member);
            Assert.Contains("Shared review rules", prompt);
            Assert.Equal(member.Id == "security", prompt.Contains("Inspect security boundaries"));
            if (member.Id == "security")
                Assert.True(prompt.IndexOf("Shared review rules", StringComparison.Ordinal) < prompt.IndexOf("Inspect security boundaries", StringComparison.Ordinal));
        }
        var security = step.Agents.Single(a => a.Id == "security");
        Assert.Equal(("Security reviewer", "security", "read-only"), (security.Name, security.Icon, security.Access));
        Assert.Equal(["automatic"], security.Models);
    }

    [Theory]
    [InlineData("intake")]
    [InlineData("gate")]
    public void FreshAssignmentsStartWithTheCardModelAndKeepExplicitOverrides(string id)
    {
        var definition = BoardDefinition.Load(Workspace());
        var step = definition.Steps[id];
        var member = Assert.Single(step.Agents);
        Assert.Equal(["custom-model"], MemberHarness.Plan(step, member, "claude", "claude", "custom-model", null, null, null).Models);
        member.Models = ["specific", "backup"];
        Assert.Equal(["specific", "backup"], MemberHarness.Plan(step, member, "claude", "claude", "custom-model", null, null, null).Models);
    }

    [Fact]
    public void ToolRestrictedAssignmentsExplainAvailableEvidenceWithoutGrantingTools()
    {
        var definition = BoardDefinition.Load(Workspace());
        var member = definition.Steps["review-systems"].Agents.Single(m => m.Id == "testing");
        var before = member.AllowedTools.ToArray();
        Assert.DoesNotContain("Bash", before);
        var prompt = StepPrompts.AgentInstructions(definition, member);
        Assert.Contains("declared capabilities (" + string.Join(", ", before) + ")", prompt);
        Assert.Contains("state what evidence is missing", prompt);
        Assert.Equal(before, member.AllowedTools);
        Assert.DoesNotContain("declared capabilities (", StepPrompts.AgentInstructions(definition, new() { Id = "invented" }));
    }

    [Fact]
    public void Load_ReadsSkillMembers_When_StepListsSkills()
    {
        // Arrange
        var folder = Workspace();

        // Act
        var definition = BoardDefinition.Load(folder);
        var sut = definition.Steps["gate"].Agents.Single();

        // Assert
        Assert.Equal(("checks", "workflow/test-checks"), (sut.Id, sut.Skill));
        Assert.Equal(["builder"], definition.Steps["build"].Agents.Select(a => a.Id));
        Assert.Contains("workflow/git-commit", definition.Steps["build"].Agents[0].Skills);
    }

    [Theory]
    [InlineData("board.yaml", "./columns/spec.yaml", "./columns/../board.yaml", "Use ./columns/<id>.yaml.")]
    [InlineData("board.yaml", "./columns/spec.yaml", "./columns/intake.yaml", "Duplicate column file './columns/intake.yaml'.")]
    [InlineData("board.yaml", "file: ./columns/spec.yaml", "file: ./columns/spec.yaml\n  name: Spec", "The board entry contains only its file.")]
    [InlineData("columns/spec.yaml", "name: Spec", "file: ./columns/intake.yaml", "a column file cannot reference another column.")]
    [InlineData("columns/spec.yaml", "name: Spec\n", "name: ' '\n", "Invalid column ' '.")]
    [InlineData("columns/spec.yaml", "name: Spec\n", "name: Intake\n", "Duplicate column 'Intake'.")]
    [InlineData("columns/done.yaml", "states: [merged, rejected, done]", "states: [merged, rejected, finished]", "Invalid state 'finished'.")]
    [InlineData("columns/done.yaml", "states: [merged, rejected, done]", "states: [merged, rejected, failed]", "Duplicate state 'failed'.")]
    [InlineData("steps/approve.yaml", "delaySeconds: 900", "delaySeconds: 0", "delaySeconds requires 1 to 86400 seconds in ./steps/approve.yaml.")]
    [InlineData("steps/gate.yaml", "result: failed", "result: maybe", "Invalid measurement result in ./steps/gate.yaml. Use passed, failed, neutral or unknown.")]
    [InlineData("steps/approve.yaml", "to: approve", "to: done", "A delayed route must lead to a step on this board. Unknown step 'done'.")]
    [InlineData("steps/gate.yaml", "id: gate\n", "id: merged\n", "Invalid step 'merged'.")]
    [InlineData("steps/gate.yaml", "id: gate\n", "id: build\n", "Duplicate step 'build'.")]
    [InlineData("steps/review.yaml", "  - id: code\n", "  - id: 1st\n", "Invalid member '1st' in ./steps/review.yaml.")]
    [InlineData("steps/review.yaml", "  - id: code\n", "  - id: security\n", "Repeated member 'security' in ./steps/review.yaml.")]
    [InlineData("steps/review.yaml", "  - id: code\n", "  - id: code\n    models: ['not a model']\n", "Invalid model on 'code' in ./steps/review.yaml.")]
    [InlineData("steps/review.yaml", "  - id: code\n", "  - id: code\n    skills: ['not a skill']\n", "Invalid skill on 'code' in ./steps/review.yaml.")]
    [InlineData("steps/review.yaml", "  - id: code\n", "  - id: code\n    skills: [docs/to-adr, docs/to-adr]\n", "Repeated skill on 'code' in ./steps/review.yaml.")]
    [InlineData("steps/review.yaml", "  - outcome: PASS\n", "  - outcome: 1st\n", "Invalid outcome '1st' in ./steps/review.yaml.")]
    [InlineData("steps/review.yaml", "  - outcome: PASS\n", "  - outcome: CHANGES\n", "Duplicate outcome 'CHANGES' in ./steps/review.yaml.")]
    public void Load_NamesTheFault_When_AnEntryIsInvalidOrRepeated(string file, string old, string replacement, string expected)
    {
        // Arrange
        var folder = Workspace();
        if (file == "steps/review.yaml") TestBoards.ClearModelsAndSkills(folder, "review");
        Rewrite(Path.Combine(folder, file), old, replacement);

        // Act
        var error = Record.Exception(() => BoardDefinition.Load(folder));

        // Assert
        Assert.EndsWith(expected, Assert.IsType<InvalidDataException>(error).Message);
    }

    [Fact]
    public void Load_Throws_When_VisitLimitIsNotPositive()
    {
        // Arrange
        var folder = Workspace();
        Rewrite(Path.Combine(folder, "board.yaml"), "start: intake", "start: intake\nmaxVisits: 0");

        // Act
        var error = Record.Exception(() => BoardDefinition.Load(folder));

        // Assert
        Assert.IsType<InvalidDataException>(error);
    }

    [Theory]
    [InlineData("maxReworkAttempts: -1")]
    [InlineData("maxReworkAttempts: 2\naskAfterVisits: 1")]
    public void ReworkLimitRejectsNegativeOrAmbiguousSettings(string setting)
    {
        var folder = Workspace();
        Rewrite(Path.Combine(folder, "steps", "gate.yaml"), "routes:", setting + "\nroutes:");

        var sut = Assert.Throws<InvalidDataException>(() => BoardDefinition.Load(folder));
        Assert.Contains("maxReworkAttempts", sut.Message);
    }

    [Fact]
    public void Load_ReadsVisitLimit_When_BoardSetsIt()
    {
        // Arrange
        var folder = Workspace();
        var unset = BoardDefinition.Load(folder).Board;
        Rewrite(Path.Combine(folder, "board.yaml"), "start: intake", "start: intake\nmaxVisits: 12");

        // Act
        var sut = BoardDefinition.Load(folder).Board;

        // Assert
        Assert.Equal(BoardDefinition.DefaultMaxVisits, unset.MaxVisits);
        Assert.Equal(12, sut.MaxVisits);
    }

    [Fact]
    public void AgentInstructions_PutsTheBoardFirst_When_BoardNamesInstructions()
    {
        // Arrange
        var folder = Workspace();
        File.WriteAllText(Path.Combine(folder, "instructions.md"), "This board fixes bugs in the order service.\n");
        var definition = BoardDefinition.Load(folder);
        var builder = definition.Steps["build"].Agents.Single(a => a.Id == "builder");

        // Act
        var sut = StepPrompts.AgentInstructions(definition, builder);

        // Assert
        var board = sut.IndexOf("This board fixes bugs in the order service.", StringComparison.Ordinal);
        var skill = sut.IndexOf("# Build — card", StringComparison.Ordinal);
        Assert.Equal("./instructions.md", definition.Board.Instructions);
        Assert.True(board >= 0 && skill > board);
    }

    [Fact]
    public void AgentInstructions_LeavesTheBoardOut_When_BoardNamesNoInstructions()
    {
        // Arrange
        var folder = Workspace();
        Rewrite(Path.Combine(folder, "board.yaml"), "instructions: ./instructions.md\n", "");
        var definition = BoardDefinition.Load(folder);

        // Act
        var sut = StepPrompts.AgentInstructions(definition, definition.Steps["spec"].Agents.Single());

        // Assert
        Assert.Null(definition.Board.Instructions);
        Assert.DoesNotContain("About this board", sut);
    }

    [Theory]
    [InlineData("instructions: ./missing.md", typeof(FileNotFoundException))]
    [InlineData("instructions: ./board.yaml", typeof(InvalidDataException))]
    public void Load_Throws_When_BoardInstructionsAreNotAMarkdownFileOfTheBoard(string line, Type expected)
    {
        // Arrange
        var folder = Workspace();
        Rewrite(Path.Combine(folder, "board.yaml"), "instructions: ./instructions.md", line);

        // Act
        var error = Record.Exception(() => BoardDefinition.Load(folder));

        // Assert
        Assert.IsType(expected, error);
    }

    [Fact]
    public void AgentInstructions_PutsSkillBeforeMemberInstructions_When_StepHasBoth()
    {
        // Arrange
        var folder = Workspace();
        File.WriteAllText(Path.Combine(folder, "instructions", "extra-build.md"), "Extra build constraint.");
        Rewrite(Path.Combine(folder, "steps", "build.yaml"),
            "  - id: builder\n    skill: workflow/build\n",
            "  - id: builder\n    skill: workflow/build\n    instructions: ./instructions/extra-build.md\n");
        var definition = BoardDefinition.Load(folder);
        var builder = definition.Steps["build"].Agents.Single(a => a.Id == "builder");

        // Act
        var sut = StepPrompts.AgentInstructions(definition, builder);

        // Assert
        var skill = sut.IndexOf("# Build — card", StringComparison.Ordinal);
        var extra = sut.IndexOf("Extra build constraint.", StringComparison.Ordinal);
        Assert.True(skill >= 0 && extra > skill);
        Assert.DoesNotContain("access: write", sut);
        Assert.DoesNotContain("{{include:", sut);
        Assert.Contains("guidelines/add-test/SKILL.md", sut);
        // These fit some repositories only. The owner adds them where they belong.
        foreach (var guideline in new[] { "add-feature", "add-endpoint", "add-mcp-tool", "snapshot-testing" })
            Assert.DoesNotContain($"guidelines/{guideline}", sut);
    }

    [Theory]
    [InlineData("dark-factory", "spec", "workflow/spec", true)]
    [InlineData("dark-factory", "build", "workflow/build", true)]
    [InlineData("dark-factory", "review", "review/test-mindset", false)]
    [InlineData("dark-factory", "review", "review/observability-review", false)]
    [InlineData("bug-factory", "build", "workflow/repair", true)]
    [InlineData("github-factory", "spec", "workflow/spec", true)]
    [InlineData("github-factory", "build", "workflow/build", true)]
    [InlineData("github-factory", "specialists", "review/test-mindset", false)]
    [InlineData("github-factory", "specialists", "review/observability-review", false)]
    public void AgentInstructions_FollowTheProjectsRulesAndAskAboutTests_When_BoardIsNew(string template, string step, string skill, bool asks)
    {
        // Arrange
        _repo = TestWorkspace.NewCheckout("workspace-agent-tests-");
        BoardInstaller.Create(_repo, "sample", template);
        var definition = BoardDefinition.Load(BoardFolders.DirectoryFor(_repo, "sample"));
        var member = definition.Steps[step].Agents.Single(a => a.Skill == skill);

        // Act
        var sut = StepPrompts.AgentInstructions(definition, member);

        // Assert
        Assert.Contains("`AGENTS.md`", sut);
        Assert.Equal(asks, sut.Contains("Which framework", StringComparison.Ordinal));
        Assert.Equal(skill == "review/observability-review", sut.Contains("## Missing baseline", StringComparison.Ordinal));
        Assert.DoesNotContain("{{part:", sut);
    }

    [Theory]
    [InlineData("dark-factory", "spec", "workflow/spec", true, false)]
    [InlineData("dark-factory", "build", "workflow/build", true, true)]
    [InlineData("dark-factory", "review", "review/observability-review", false, true)]
    [InlineData("github-factory", "spec", "workflow/spec", true, false)]
    [InlineData("github-factory", "build", "workflow/build", true, true)]
    [InlineData("github-factory", "specialists", "review/observability-review", false, true)]
    [InlineData("bug-factory", "build", "workflow/repair", false, true)]
    public void AgentInstructions_ShareOneObservabilityStandard_When_BoardIsNew(
        string template, string step, string skill, bool agrees, bool appliesRules)
    {
        // Arrange
        _repo = TestWorkspace.NewCheckout("workspace-agent-tests-");
        BoardInstaller.Create(_repo, "sample", template);
        var definition = BoardDefinition.Load(BoardFolders.DirectoryFor(_repo, "sample"));
        var member = definition.Steps[step].Agents.Single(a => a.Skill == skill);
        static string Part(string name)
        {
            using var stream = typeof(BoardDefinition).Assembly.GetManifestResourceStream("KuggParts/" + name);
            Assert.NotNull(stream);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().TrimEnd();
        }

        // Act
        var sut = StepPrompts.AgentInstructions(definition, member);

        // Assert
        Assert.Equal(agrees, sut.Contains(Part("observability-agreement"), StringComparison.Ordinal));
        Assert.Equal(appliesRules, sut.Contains(Part("observability-rules"), StringComparison.Ordinal));
        Assert.DoesNotContain("{{part:", sut);
    }

    [Fact]
    public void Create_ShipsStepsAndSkillsWithoutToolsOrAgentFiles_When_WorkspaceIsAdded()
    {
        // Arrange
        var folder = InstalledBoard();

        // Act
        var sut = BoardDefinition.Load(folder);

        // Assert
        Assert.Equal(["intake", "spec", "prepare", "build", "gate", "rebuild", "recheck", "mutation", "acceptance", "pr", "review-change", "review-change-decision", "review-systems", "review-systems-decision", "review", "review-decision", "docs", "review-text", "approve", "refresh", "review-refresh", "resolve", "merge"], sut.Steps.Keys);
        var critic = Assert.Single(sut.Steps["prepare"].Agents);
        Assert.Equal(SkillProfile.ReadOnly, critic.Access);
        Assert.Contains("review/readiness", critic.Skills);
        Assert.True(sut.Steps["merge"].ExclusiveTarget);
        Assert.Equal(2, sut.Steps["resolve"].AskAfterVisits);
        Assert.False(Directory.Exists(Path.Combine(folder, "operations")));
        Assert.False(Directory.Exists(Path.Combine(folder, "tools")));
        Assert.False(Directory.Exists(Path.Combine(folder, "agents")));
        Assert.Equal(SkillProfile.Write, sut.Steps["build"].Agents[0].Access);
        Assert.NotEmpty(sut.Steps["review"].Agents);
        Assert.All(sut.Steps["review"].Agents, a => Assert.Equal(SkillProfile.ReadOnly, a.Access));
        Assert.Equal("workflow/pr-merge", sut.Steps["merge"].Agents.Single().Skill);
        Assert.Contains(SkillCatalog.ExpertsForBoard(folder), e => e.Id == "experts/architect");
    }

    [Theory]
    [InlineData("dark-factory")]
    [InlineData("bug-factory")]
    public void Template_ReviewsOnlyAPublishedChange_When_WorkLeavesTheBuilder(string template)
    {
        // Arrange
        _repo = Directory.CreateTempSubdirectory("board-definition-").FullName;
        TestWorkspace.WriteTemplate(_repo, template);
        var sut = BoardDefinition.Load(_repo);
        var publishing = sut.Steps.Values.Single(s => s.Agents.Any(a => a.Skill == "workflow/pr-create"));

        // Act: follow every route from the builder, but never through the step that opens the pull request.
        var reached = new HashSet<string> { "build", "rebuild" };
        var next = new Queue<string>(reached);
        while (next.TryDequeue(out var id))
            foreach (var target in sut.Steps[id].Routes.Select(r => r.To))
                if (target != publishing.Id && sut.Steps.ContainsKey(target) && reached.Add(target))
                    next.Enqueue(target);

        // Assert
        Assert.DoesNotContain(reached, id => sut.Steps[id].Agents.Any(a => a.Skill?.StartsWith("review/", StringComparison.Ordinal) == true));
        Assert.DoesNotContain("merge", reached);
        Assert.True(publishing.RetainBranch);
    }

    [Fact]
    public void Create_TellsTheSpecWriterHowCriteriaAreVerified_When_WorkspaceIsAdded()
    {
        // Arrange
        var definition = BoardDefinition.Load(InstalledBoard());

        // Act
        var sut = StepPrompts.AgentInstructions(definition, definition.Steps["spec"].Agents.Single());

        // Assert
        Assert.Contains("Acceptance criteria", sut);
        Assert.Contains("unit test, integration test, command, or inspection", sut);
    }

    [Fact]
    public void WorkspaceFeedback_DescribesEachKind_When_AnswersAndInstructionsWait()
    {
        // Arrange
        string[] feedback = ["response-3.md", "instructions-4.md"];

        // Act
        var sut = StepRunner.WorkspaceFeedback(feedback, "C:/jobs/001-card");

        // Assert
        Assert.Contains("`C:/jobs/001-card/response-3.md` — the owner's answer or change request", sut);
        Assert.Contains("`C:/jobs/001-card/instructions-4.md` — the owner's instructions", sut);
    }

    [Fact]
    public void WorkspaceFeedback_IsEmpty_When_NothingWaits()
    {
        // Arrange
        string[] feedback = [];

        // Act
        var sut = StepRunner.WorkspaceFeedback(feedback, "C:/jobs/001-card");

        // Assert
        Assert.Equal("", sut);
    }

    [Fact]
    public void VisitLimitPausesUntilAnAnswerGrantsAnotherAllowance()
    {
        var job = Job(visit: 6, visitLimit: 6);
        var board = new BoardLayout("sample", "Sample", "read", [], MaxVisits: 6);
        Assert.Contains("step visits", Workflow.LimitReached(job));

        Workflow.ExtendVisitLimit(job, board);

        Assert.Equal(12, job.Progress.VisitLimit);
        Assert.Null(Workflow.LimitReached(job));
    }

    [Fact]
    public void Load_NamesTheFileAndLine_When_AStepFileHasATypo()
    {
        // Arrange
        var folder = Workspace();
        var file = Path.Combine(folder, "steps", "gate.yaml");
        Rewrite(file, "routes:", "rotes:");
        var line = Array.FindIndex(File.ReadAllLines(file), row => row.TrimStart().StartsWith("rotes:", StringComparison.Ordinal)) + 1;
        Assert.True(line > 0);

        // Act
        var error = Record.Exception(() => BoardDefinition.Load(folder));

        // Assert
        var message = Assert.IsType<InvalidDataException>(error).Message;
        Assert.Contains($"./steps/gate.yaml, line {line}: ", message);
        Assert.Contains("'rotes' is not a key here", message);
        Assert.DoesNotContain("StepDefinition", message);
    }

    [Fact]
    public void Load_RefusesBoard_When_AMemberReferencesAMissingSkill()
    {
        // Arrange
        var folder = Workspace();
        Rewrite(Path.Combine(folder, "steps", "gate.yaml"), "skill: workflow/test-checks", "skill: workflow/missing-skill");

        // Act
        var error = Record.Exception(() => BoardDefinition.Load(folder));

        // Assert
        Assert.Contains("Unknown skill 'workflow/missing-skill'", Assert.IsType<InvalidDataException>(error).Message);
    }

    [Fact]
    public void StopRuns_ReleasesTheCardAndClosesItsOpenRuns_When_ARunnerLeavesIt()
    {
        // Arrange
        var sut = Job(visit: 2, visitLimit: null);
        sut.Owner = JobOwner.Current();
        sut.Running["builder"] = DateTimeOffset.Now;
        sut.Steps.Add(new StepRun { Step = "code", Status = "done" });

        // Act
        sut.StopRuns();

        // Assert
        Assert.Null(sut.Owner);
        Assert.Empty(sut.Running);
        Assert.Equal(["stopped", "done"], sut.Steps.Select(run => run.Status));
        Assert.NotNull(sut.Steps[0].Ended);
        Assert.Null(sut.Steps[1].Ended);
    }

    [Theory]
    [InlineData("build", false, true)]
    [InlineData("build", true, false)]
    [InlineData(Stage.NeedsHuman, false, false)]
    [InlineData(Stage.Failed, false, false)]
    [InlineData("stopped", false, false)]
    public void IsWorking_IsTrueOnlyInAStep_When_TheCardHasNotEnded(string stage, bool ended, bool expected)
    {
        // Arrange
        var sut = Job(visit: 2, visitLimit: null);
        sut.Stage = stage;
        sut.Ended = ended ? DateTimeOffset.Now : null;

        // Act
        var working = sut.IsWorking;

        // Assert
        Assert.Equal(expected, working);
    }

}

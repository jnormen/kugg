using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Storage;

namespace Kugg.UnitTests.Features.CardExecution;

public sealed class StepPromptBuilderTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("kugg-prompt-");
    public void Dispose() => _root.Delete(recursive: true);

    [Theory]
    [InlineData("dark-factory", "dark-factory")]
    [InlineData("enterprise", "orchestrator")]
    [InlineData("bug-factory", "bug-factory")]
    [InlineData("ux-factory", "ux-factory")]
    public void IntakeOffersTheSavedTypesOnlyWhenTheOwnerHasNotChosen(string template, string key)
    {
        // Arrange
        var ws = WorkspaceSetup.Create("Decision " + Guid.NewGuid().ToString("N"), template: template);
        try
        {
            var board = BoardDefinition.Load(Workspaces.BoardFolder(ws, key));
            var step = board.Steps[board.Board.Start];
            var member = Assert.Single(step.Agents);
            var store = CardStore.Runtime(ws.Folder, key);
            var job = new Card { Id = "001", Title = "Export fails", Worktree = ws.Folder, Base = "main", Branch = "export",
                Stage = step.Id, Workflow = new() { Workspace = key, Visit = 1 } };
            var visit = Directory.CreateDirectory(Path.Combine(store.JobDirectory(job.Id), "visit-1")).FullName;
            var sut = Builder(store, TimeSpan.FromMinutes(1));
            var task = new StepDelivery.MemberTask(board, job, step, member, visit);

            // Act
            var prepared = sut.WritePrompt(task, null);
            var prompt = File.ReadAllText(prepared.File);
            job.Type = board.CardTypes.Keys.First();
            var assigned = File.ReadAllText(sut.WritePrompt(task, board.CardTypes[job.Type]).File);

            // Assert
            Assert.Contains("kugg_decide(card-type)", member.AllowedTools);
            Assert.DoesNotContain("Bash", member.AllowedTools);
            Assert.Contains(task.Output.Replace('\\', '/') + ".type", prompt);
            Assert.DoesNotContain(task.Output.Replace('\\', '/') + ".type", assigned);
            foreach (var type in board.CardTypes.Values)
            {
                Assert.Contains($"./card-types/{type.Id}.yaml", prepared.Sources);
                Assert.Contains(type.Name, prompt);
            }
        }
        finally { TestWorkspace.DeleteWorkspace(ws); }
    }

    [Theory]
    [InlineData("sequential", true)]
    [InlineData("parallel", false)]
    public void AssignmentControlsWhenToReadPreviousConclusions(string execution, bool includeTeammate)
    {
        const string instruction = "Estimate the weight before consulting earlier measurements.";
        var member = new StepMember { Id = "weigher", ColumnInstructions = "./weigh.md" };
        var step = new StepDefinition
        {
            Id = "weigh", Name = "Weigh", Repository = StepDefinition.RepositoryNone, Execution = execution,
            Agents = [new() { Id = "counter" }, member],
            Routes = [new() { Outcome = BoardDefinition.Completed, To = "done" }]
        };
        var board = new BoardDefinition
        {
            Folder = _root.FullName, ReadSource = _ => instruction,
            Board = new("parcels", "Parcels", step.Id, [], BoardDefinition.DefaultMaxVisits),
            Steps = new() { [step.Id] = step }
        };
        var job = new Card { Id = "001", Title = "Package", Base = "", Branch = "", Stage = step.Id, Workflow = new() { Visit = 2 } };
        var store = new BoardRuntime(_root.FullName, _root.FullName);
        var directory = store.JobDirectory(job.Id);
        var previous = Directory.CreateDirectory(Path.Combine(directory, "visit-1")).FullName;
        var visit = Directory.CreateDirectory(Path.Combine(directory, "visit-2")).FullName;
        var receipt = Path.Combine(previous, "packer" + StepDelivery.ReceiptFile);
        StepDelivery.SaveReceipt(receipt, new("packer", "OVERSIZE", "Exceeds the limit."));
        File.WriteAllText(Path.Combine(previous, "packer.md"), "Exceeds the limit.");
        CardSummary.Update(store, job);
        File.WriteAllText(Path.Combine(visit, "counter.md"), "Too many items.");

        var builder = Builder(store, TimeSpan.FromSeconds(90));
        var prepared = builder.WritePrompt(new(board, job, step, member, visit), null);
        var prompt = File.ReadAllText(prepared.File);
        Assert.Equal(prompt.Length, prepared.Usage?.Chars);
        Assert.Equal(new FileInfo(prepared.File).Length, (long?)prepared.Usage?.Bytes);
        Assert.True(prepared.Usage?.Brief > 0);
        Assert.Empty(prepared.Usage!.Included);

        var usage = System.Text.Json.JsonSerializer.SerializeToElement(prepared.Usage, BoardJson.Options);
        var handoff = usage.GetProperty("handoff");
        Assert.True(handoff.GetProperty("summary").GetBoolean());
        Assert.Contains("packer", handoff.GetRawText());
        Assert.Equal(includeTeammate, handoff.GetRawText().Contains("counter"));
        Assert.DoesNotContain("OVERSIZE", handoff.GetRawText());

        Assert.Contains(instruction, prompt);
        Assert.Contains("90 s for this attempt", prompt);
        Assert.Contains("summary.md", prompt);
        Assert.Contains(previous.Replace('\\', '/'), prompt);
        Assert.Contains("packer", prompt);
        Assert.Contains("<member>.receipt.json", prompt);
        Assert.Equal(includeTeammate, prompt.Contains("counter.md", StringComparison.Ordinal));
        Assert.DoesNotContain("OVERSIZE", prompt);
        Assert.DoesNotContain("Exceeds the limit.", prompt);
        Assert.DoesNotContain("Too many items.", prompt);
        Assert.DoesNotContain("read it first", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("read them first", prompt, StringComparison.OrdinalIgnoreCase);

        var packer = new StepMember { Id = "packer", Output = "Weight" };
        var pack = new StepDefinition { Id = "pack", Name = "Pack", Agents = [packer] };
        board.Steps.Add("pack", pack);
        board.Outputs.Add("result:Weight", (pack, packer));
        job.Steps.Add(new() { Step = "packer", Status = StepStatus.Done, Outcome = "OVERSIZE",
            WorkspaceRun = new(1, "pack", "Pack", null, false, job.Progress.Board) });
        step.Inputs.Add("result:Weight");
        var selected = builder.WritePrompt(new(board, job, step, member, visit), null);
        var inputs = System.Text.Json.JsonSerializer.SerializeToElement(selected.Usage, BoardJson.Options).GetProperty("handoff");
        Assert.False(inputs.GetProperty("summary").GetBoolean());
        Assert.Contains("Weight", inputs.GetRawText());
        Assert.DoesNotContain("Exceeds", inputs.GetRawText());
        Assert.DoesNotContain("summary.md", File.ReadAllText(selected.File));
    }

    [Theory]
    [InlineData("Read, Bash", true)]
    [InlineData("Read, Grep", false)]
    public void OnlyMembersWithAShellAreToldHowToFindTheComparisonCommit(string tools, bool told)
    {
        // Arrange
        var member = new StepMember { Id = "weigher", ColumnInstructions = "./weigh.md" };
        member.Apply(new("weigher", null, "Weigher", "board", _root.FullName, "SKILL.md",
            new(null, null, null, null, SkillProfile.ReadOnly, [], tools.Split(", "), ""), []));
        var step = new StepDefinition { Id = "weigh", Name = "Weigh", Agents = [member],
            Routes = [new() { Outcome = BoardDefinition.Completed, To = "done" }] };
        var board = new BoardDefinition
        {
            Folder = _root.FullName, ReadSource = _ => "Weigh against {{base}}.",
            Board = new("parcels", "Parcels", step.Id, [], BoardDefinition.DefaultMaxVisits),
            Steps = new() { [step.Id] = step }
        };
        var job = new Card { Id = "001", Title = "Package", Base = "develop", Branch = "work/001", Worktree = _root.FullName,
            Stage = step.Id, Workflow = new() { Visit = 1 } };
        var store = new BoardRuntime(_root.FullName, _root.FullName);
        var visit = Directory.CreateDirectory(Path.Combine(store.JobDirectory(job.Id), "visit-1")).FullName;
        var sut = Builder(store, TimeSpan.FromMinutes(1));

        // Act
        var prompt = File.ReadAllText(sut.WritePrompt(new(board, job, step, member, visit), null).File);

        // Assert
        Assert.Contains("Weigh against develop.", prompt); // A branch name, as a pull request needs.
        Assert.Equal(told, prompt.Contains("refs/remotes/origin/develop refs/heads/develop", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(120_000, "2 min")]
    [InlineData(61_000, "61 s")]
    [InlineData(500, "0.5 s")]
    public void BudgetMatchesTheAgentTimeout(int milliseconds, string expected)
    {
        var store = new BoardRuntime(_root.FullName, _root.FullName);
        Assert.Equal(expected, Builder(store, TimeSpan.FromMilliseconds(milliseconds)).TimeBudgetLabel());
    }

    private static StepPromptBuilder Builder(BoardRuntime store, TimeSpan timeout) =>
        new(store, new(timeout, () => store.ConfigPath, new(Path.Combine(store.StateDirectory, "missing-models.json"))), []);
}

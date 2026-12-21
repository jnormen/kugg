using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Infrastructure.Storage;

namespace Kugg.UnitTests.Features.CardExecution;

public sealed class StepPromptBuilderTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("kugg-prompt-");
    public void Dispose() => _root.Delete(recursive: true);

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
            Board = new("parcels", "Parcels", step.Id, [], BoardDefinition.DefaultMaxVisits, null),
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

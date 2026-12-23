using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Storage;
using Kugg.Evaluation;
using Kugg.Tests.Features.CardExecution;

namespace Kugg.Tests.Evaluation;

public sealed class SkillComparisonTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("kugg-compare-");
    private const string Skill = "fabric/contrast";
    private string Archive => Path.Combine(_root.FullName, "board.json");
    public void Dispose() => _root.Delete(true);

    private Card Add(string id, bool assigned, int minute, string request = "Compare these samples")
    {
        var start = DateTimeOffset.UnixEpoch.AddMinutes(minute);
        var run = new StepRun
        {
            AttemptId = Guid.NewGuid(), Step = "weaver", WorkspaceRun = new(1, "fold", "Fold", null, false, "fabric"),
            Status = StepStatus.Done, Outcome = "agreed", Tool = "example", Access = "read-only", Models = ["pinned"],
            Skills = assigned ? ["fabric/thread", Skill] : ["fabric/thread"], DurationMs = 80,
            Started = start, Ended = start.AddMilliseconds(80), Credits = 25m,
            TokensReported = true, InputTokens = 50, OutputTokens = 20, CacheReadTokens = 30, CacheWriteTokens = 5,
        };
        var card = new Card
        {
            Id = id, Title = "A renamed card", Branch = "fabric/" + id, Base = "main", Repo = "example/fabric",
            Stage = "stacked", Workflow = new() { Workspace = "fabric", Visit = 2 }, Steps = [run],
            BoardVersions = { ["fabric"] = assigned ? "rev-b" : "rev-a" }, Created = start, Ended = run.Ended,
            QualityEvents = [new(1, "fabric", "fold", "decision", "agreed", "passed", Delivery: "delivered", Destination: "stacked")],
        };
        var runtime = new BoardRuntime(_root.FullName, _root.FullName);
        var folder = runtime.JobDirectory(id);
        Directory.CreateDirectory(Path.Combine(folder, "visit-1"));
        File.WriteAllText(Path.Combine(folder, "feature.md"), request);
        StepDelivery.SaveReceipt(Path.Combine(folder, "visit-1", "weaver" + StepDelivery.ReceiptFile),
            new("weaver", "agreed", assigned ? "Blue" : "Grey"));
        return card;
    }

    private (SkillComparison.Pair[] Pairs, Dictionary<string, int> Excluded) Compare(params Card[] cards)
    {
        new BoardStore(_root.FullName).Update(board => board.Jobs = [.. cards]);
        return SkillComparison.Match(Skill, "fold", "weaver", [Archive]);
    }

    [Fact]
    public void VersionComparisonMatchesUnchangedAssignmentsAndExcludesOtherModels()
    {
        var before = Add("before", true, 1);
        before.BoardVersions["fabric"] = "rev-a";
        var after = Add("after", true, 2);
        after.Steps[0].DurationMs = 30;
        foreach (var card in new[] { before, after })
        {
            var trace = new ContextTrace(_root.FullName, null);
            trace.Record(card.Created, "script", "tools/dye.py");
            if (card == before) trace.Record(card.Created, "script", "tools/dye.py");
            card.Steps[0].Context = trace.Save(Path.Combine(_root.FullName, card.Id), card.Created);
            var prompt = Path.Combine(_root.FullName, "jobs", card.Id, "visit-1", "weaver.prompt.txt");
            File.WriteAllText(prompt, card == before ? "longer" : "short");
        }
        var different = Add("different", true, 3);
        different.Steps[0].Models = ["changed"];
        var mixed = Add("mixed", false, 4);
        new BoardStore(_root.FullName).Update(board => board.Jobs = [before, after, different, mixed]);
        var (pairs, excluded) = SkillComparison.Versions("fold", "weaver", "rev-a", "rev-b", [Archive]);
        var pair = Assert.Single(pairs);
        Assert.Equal("rev-a", pair.Without.Version);
        Assert.Equal("rev-b", pair.With.Version);
        Assert.Equal(-50, SkillComparison.Totals(pairs)["durationMs"].Difference);
        Assert.Equal(-1, SkillComparison.Totals(pairs)["calls"].Difference);
        Assert.Equal(-1, SkillComparison.Totals(pairs)["scripts"].Difference);
        Assert.Equal(-1, SkillComparison.Totals(pairs)["promptChars"].Difference);
        Assert.Equal(0, SkillComparison.Totals(pairs)["delivered"].Difference);
        Assert.Equal(2, excluded.Values.Sum());
        Assert.Throws<ArgumentException>(() => SkillComparison.Versions("fold", "weaver", "rev-a", "rev-a", [Archive]));
    }

    [Fact]
    public void PairsByRequestAndModelBeforeLookingAtCostOrSuccess()
    {
        var control = Add("a", false, 1);
        var early = Add("b", true, 2);
        early.Steps[0].CostUsd = 2m;
        early.QualityEvents![0] = early.QualityEvents[0] with { Result = "failed", Rework = true, Delivery = "declined" };
        var cheap = Add("c", true, 3);
        var differentTask = Add("d", false, 4, "Inspect a different sample");
        var differentModel = Add("e", false, 5);
        differentModel.Steps[0].Models = ["different"];
        var differentSkills = Add("f", false, 6);
        differentSkills.Steps[0].Skills = ["other"];
        var (pairs, excluded) = Compare(cheap, differentTask, differentSkills, early, differentModel, control);
        var pair = Assert.Single(pairs);
        Assert.Equal(1, excluded["unmatchedWith"]);
        Assert.Equal(3, excluded["unmatchedWithout"]);
        Assert.Equal(1.75m, SkillComparison.Totals(pairs)["costUsd"].Difference);
        Assert.Equal(105, pair.With.Tokens);
        Assert.Equal(1, pair.With.Rework);
        Assert.False(pair.With.Delivered);
        Assert.Equal(-1m, SkillComparison.Totals(pairs)["firstPassed"].Difference);
        var blind = SkillComparison.Blind(pair, "weaver");
        Assert.Equal("Blue", pair.WithLabel == "A" ? blind.A : blind.B);
        var json = JsonSerializer.Serialize(blind, CodexProbe.Json);
        Assert.Contains("Grey", json);
        Assert.DoesNotContain("rev-a", json);
        Assert.DoesNotContain("receipt", JsonSerializer.Serialize(pair, CodexProbe.Json));
        Assert.Throws<InvalidDataException>(() => SkillComparison.Match(Skill, "fold", "weaver", [Archive, Archive]));
    }

    [Fact]
    public void RetriesCountOncePerCardAndPartialUsageRemainsUnknown()
    {
        var a = Add("a", false, 1);
        var b = Add("b", true, 2);
        b.Steps.Insert(0, new StepRun
        {
            Step = "weaver", AttemptId = Guid.NewGuid(), WorkspaceRun = b.Steps[0].WorkspaceRun,
            Tool = "example", Access = "read-only", Status = StepStatus.Timeout, DurationMs = 70,
            Skills = b.Steps[0].Skills, Models = ["pinned"],
        });
        b.QualityEvents = null;
        var (pairs, _) = Compare(a, b);
        var run = Assert.Single(pairs).With;
        Assert.Equal(1, run.Retries);
        Assert.Equal(1, run.TechnicalFailures);
        Assert.Equal(150, run.DurationMs);
        Assert.Null(run.Rework);
        Assert.Null(run.Tokens);
        Assert.Null(run.CostUsd);
        Assert.Equal(new SkillComparison.Metric(0, null, null), SkillComparison.Totals(pairs)["costUsd"]);
    }

    [Fact]
    public void MissingSkillsAndUnknownModelsAreNotControls()
    {
        var a = Add("a", false, 1);
        var b = Add("b", true, 2);
        a.Steps[0].Models.Clear();
        Assert.Empty(Compare(a, b).Pairs);
        a.Steps[0].RequestedModel = "pinned";
        Assert.Empty(Compare(a, b).Pairs);
        b.Steps[0].Models.Clear();
        b.Steps[0].RequestedModel = "pinned";
        Assert.True(Assert.Single(Compare(a, b).Pairs).RequestedOnly);
        var saved = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Archive))!;
        saved["jobs"]![0]!["steps"]![0]!.AsObject().Remove("skills");
        File.WriteAllText(Archive, saved.ToJsonString());
        var result = SkillComparison.Match(Skill, "fold", "weaver", [Archive]);
        Assert.Empty(result.Pairs);
        Assert.Equal(1, result.Excluded["missingHistory"]);
    }

    [Theory]
    [InlineData("dark", "dark-factory", "dark-factory", "acceptance")]
    [InlineData("enterprise", "enterprise", "dark-factory", "review")]
    [InlineData("bug", "enterprise", "bug-factory", "verify")]
    public async Task EvaluatorChecksEveryHealthyRouteAndItsRevision(string key, string template, string board, string id)
    {
        using var sample = await SampleRepository.FromTemplateAsync(template, board);
        var definition = BoardDefinition.Load(Workspaces.BoardFolder(sample.Workspace, board));
        var expected = RunPlan.ExpectedRoutes(key, "healthy");
        Assert.DoesNotContain("ROUTINE", expected.Keys);
        Assert.True(LocalFlow.NeedsRevision("acceptance", "ROUTINE"));
        Assert.True(LocalFlow.NeedsRevision("review-change", "PASS"));
        Assert.Equal(key == "dark" ? new[] { "PASS", "SYSTEMS" } : ["PASS"], expected.Keys);
        foreach (var choice in expected.Keys)
        {
            Assert.Equal(expected[choice], definition.Steps[id].Routes.Single(route => route.Outcome == choice).To);
            Assert.DoesNotContain(choice, RunPlan.ExpectedRoutes(key, "restart").Keys);
            Assert.True(LocalFlow.NeedsRevision("acceptance", choice));
            var panel = choice == "SYSTEMS" ? "review-systems" : "review";
            Assert.True(LocalFlow.NeedsRevision(panel, "PASS"));
            Assert.Throws<InvalidDataException>(() => LocalFlow.RequireRevision(panel, [new("reader", "PASS", "Reviewed commit: old")], "head"));
        }
        Assert.DoesNotContain("ROUTINE", RunPlan.ExpectedRoutes("dark", "code-control").Keys);
    }
}

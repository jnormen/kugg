using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Infrastructure.Home;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Processes;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kugg.Tests.Features.Agents;

/// <summary>A scored review on a board whose workspace has its own copy of the reviewer. The agent plans with
/// the card's saved copy of the skill and the runner grades with its own scorer.</summary>
public sealed class ReportProcessorTests
{
    private const string Skill = "review/repository-health";

    /// <summary>Does what the skill asks: inventory, plan and evidence, all from the saved copy it was given.</summary>
    private sealed class Reviewer : IAgentRunner
    {
        public string Tool => "claude";
        public int Runs;

        /// <summary>Breaks the first report over two lines and corrects it only when told what was wrong.</summary>
        public bool BreaksALine;
        public bool NeverCorrects;

        public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken token)
        {
            Interlocked.Increment(ref Runs);
            if (options.Processor == null)
            {
                await File.WriteAllTextAsync(options.ReportFile!, "Read.\n", token);
                await File.WriteAllTextAsync(options.ReportFile! + ".outcome", "CLEAN", token);
                return 0;
            }
            var script = Regex.Match(await File.ReadAllTextAsync(options.PromptFile, token), @"(?m)^Scorer: (.+score\.py) ").Groups[1].Value;
            var broken = NeverCorrects || BreaksALine && !(await File.ReadAllTextAsync(options.PromptFile, token)).Contains("one line without line breaks");
            var processes = new ProcessRunner();
            async Task<JsonElement> Score(string arguments, string? input)
            {
                var result = await processes.CaptureAsync("python3", $"-I -B \"{script}\" {arguments}", options.WorkingDirectory, token,
                    options.Environment, inputLine: input);
                Assert.True(result.Succeeded, result.Combined);
                return JsonElement.Parse(result.Output);
            }
            var commit = (await Score("", null)).GetProperty("commit").GetString();
            var classified = new Dictionary<string, object?> { ["commit"] = commit, ["production"] = "1", ["tests"] = "", ["other"] = "" };
            var plan = await Score($"--plan --card-dir \"{options.Environment["KUGG_JOB_DIR"]}\"", JsonSerializer.Serialize(classified));
            var evidence = new Dictionary<string, object?>(classified)
            {
                ["plan"] = plan.GetProperty("plan").GetString(),
                ["summary"] = "Read the whole tree.", ["evidence"] = "One call.",
                ["complexity"] = "One entry point.", ["cohesion"] = "One operation.", ["findings"] = Array.Empty<object>(),
                ["checks"] = new[] { new { file = 1, anchor = "run()", challenge = "Can the call be skipped?", evidence = broken ? "It is the only\nstatement." : "It is the only statement." } },
            };
            try { await FinalReport.DeliverAsync(options, "EVIDENCE\n" + JsonSerializer.Serialize(new[] { evidence }), processes, token); }
            catch (InvalidDataException error) when (broken)
            {
                run.Turns = 1; // It worked before its report was refused.
                run.RejectedReport = ReportProcessor.Rejection(error.Message);
                return 1;
            }
            return 0;
        }
    }

    private static async Task<(Card Card, int Runs)> ReviewAsync(Action<string>? edit, bool withColleague = false, bool breaksALine = false, bool neverCorrects = false)
    {
        var token = TestContext.Current.CancellationToken;
        using var sample = await SampleRepository.CreateAsync(("review", "done"));
        File.WriteAllText(Path.Combine(sample.Repo, "app.py"), "run()\n");
        var processes = new ProcessRunner();
        foreach (var command in new[] { "add app.py", "commit -q -m app" })
            Assert.True((await processes.CaptureAsync("git", command, sample.Repo, token)).Succeeded);
        var skill = Path.Combine(Workspaces.SkillsFolder(sample.Workspace), Skill);
        Directory.CreateDirectory(skill);
        foreach (var file in KuggSkills.FilesFor(Skill))
            File.WriteAllBytes(Path.Combine(skill, Path.GetFileName(file.RelativePath)), file.Content);
        edit?.Invoke(skill);
        var board = BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key);
        var definition = Path.Combine(board, "board.yaml");
        File.WriteAllText(definition, File.ReadAllText(definition).Replace("states: [done,", "states: [done, rejected,"));
        File.WriteAllText(Path.Combine(board, "instructions", "work.md"),
            $"Scorer: {{{{skill:{Skill}}}}}/score.py --perfect CLEAN --below FIX\n");
        File.WriteAllText(Path.Combine(board, "instructions", "read.md"), "Read the change.\n");
        File.WriteAllText(Path.Combine(board, "steps", "review.yaml"), $"""
            id: review
            name: Review
            execution: parallel
            agents:
              - id: health
                skill: {Skill}
                instructions: ./instructions/work.md
            {(withColleague ? "  - id: colleague\n    access: read-only\n    instructions: ./instructions/read.md\n" : "")}
            routes:
              - outcome: CLEAN
                when: Nothing to repair.
                to: done
              - outcome: FIX
                when: Something to repair.
                to: rejected
            """);
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        using var http = new HttpClient();
        var id = await sample.CreateCardAsync(dashboard, sample.Repo);
        var agent = new Reviewer { BreaksALine = breaksALine, NeverCorrects = neverCorrects };
        var sut = new RemoteRunner(http, dashboard.Server.Url, processes, NullLogger.Instance)
        {
            Agents = _ => agent, Clis = ["claude"], PulseEvery = TimeSpan.FromMilliseconds(100),
        };

        await sut.RunOnceAsync(20, token);

        return (await sample.CardWhenAsync(id, card => card.Ended != null || card.Stage == Stage.Failed), agent.Runs);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("SKILL.md")]
    [InlineData("checks.md")]
    public async Task AReviewerWithTheOwnersInstructionsIsStillGraded(string? edited)
    {
        // Arrange
        void Edit(string skill)
        {
            if (edited != null) File.AppendAllText(Path.Combine(skill, edited), "\nAlso check our naming rules.\n");
        }

        // Act
        var (sut, runs) = await ReviewAsync(Edit);

        // Assert
        Assert.True(sut.Stage == "done", sut.Note);
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task ARejectedReviewIsCorrected_When_TheAgentLearnsWhatWasWrong()
    {
        // Act
        var (sut, runs) = await ReviewAsync(edit: null, breaksALine: true);

        // Assert
        Assert.True(sut.Stage == "done", sut.Note);
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task ACardSaysWhyTheReviewWasRefused_When_TheAgentNeverCorrectsIt()
    {
        // Act
        var (sut, runs) = await ReviewAsync(edit: null, neverCorrects: true);

        // Assert
        Assert.Equal(Stage.Failed, sut.Stage);
        Assert.Equal(2, runs);
        Assert.Contains("Kugg could not accept its report. Every text value must be one line", sut.Note);
        Assert.DoesNotContain("wrote no report", sut.Note);
        Assert.True(sut.Steps[^1].ReportRejected);
    }

    [Theory]
    [InlineData("score.py", false)]
    [InlineData("review_plan.py", false)]
    [InlineData("cohesion.py", true)]
    public async Task AnotherScorerIsRefusedBeforeAnyAgentRuns(string script, bool removed)
    {
        // Arrange
        void Edit(string skill)
        {
            var file = Path.Combine(skill, script);
            if (removed) File.Delete(file);
            else File.AppendAllText(file, "\n# Local change\n");
        }

        // Act
        var (sut, runs) = await ReviewAsync(Edit, withColleague: true);

        // Assert
        Assert.Equal(0, runs);
        Assert.Equal(Stage.Failed, sut.Stage);
        Assert.Contains(script, sut.Note);
        Assert.Contains(Skill, sut.Note);
    }
}

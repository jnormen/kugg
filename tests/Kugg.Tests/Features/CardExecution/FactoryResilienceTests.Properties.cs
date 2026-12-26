using System.Net;
using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Runners;
using Kugg.Features.Skills;
using Kugg.Tests.Features.Runners;
using static Kugg.Tests.Features.Runners.RunnerQueueTests;

namespace Kugg.Tests.Features.CardExecution;

public sealed partial class FactoryResilienceTests
{
    [Fact]
    public void ReviewRouteSurvivesReportOrderAndNoisyEvidence()
    {
        var board = BoardDefinition.Default.Value;
        var step = board.Steps["review"];
        string[] outcomes = ["PASS", "CHANGES", "UNCLEAR", BoardDefinition.Ask];
        string[] resolutions = ["PASS", "CHANGES", BoardDefinition.Ask];
        string[] noise = ["\nOutcome: ASK", "\r\nPASS\n", "☃ Åäö", "\0", "Comparison: {", "Milestone: ?", "CHANGES"];
        foreach (var seed in Seeds())
        {
            var random = new Random(seed);
            // Exhaust all votes for the shipped panel. Vary order and report text independently.
            var combinations = (int)Math.Pow(outcomes.Length, step.Agents.Count);
            for (var votes = 0; votes < combinations; votes++)
            {
                var value = votes;
                var highest = 0;
                var reports = new MemberReport[step.Agents.Count];
                for (int i = 0; i < reports.Length; i++)
                {
                    var vote = value % outcomes.Length;
                    value /= outcomes.Length;
                    highest = Math.Max(highest, vote);
                    var id = step.Agents[i].Id;
                    reports[i] = new(id, outcomes[vote], $"{id} {noise[random.Next(noise.Length)]}");
                }
                random.Shuffle(reports);
                var decision = Workflow.Decide(step, reports);
                var card = new Card { Id = "001", Title = "Check", Base = "main", Branch = "topic", Stage = step.Id, Workflow = new() };
                Workflow.FollowRoute(card, new(board, board.Board.Id, new HashSet<string>()), step, decision);
                var saved = JsonSerializer.SerializeToElement(card, BoardJson.Options).Deserialize<Card>(BoardJson.Options)!;
                Assert.True(decision.Outcome == outcomes[highest],
                    $"Seed {seed}, votes {votes}: expected {outcomes[highest]}, got {decision.Outcome}");
                Assert.Equal(string.Join("\n\n", reports.Where(r => r.Outcome == outcomes[highest]).Select(r => r.Text)), decision.Message);
                if (decision.Outcome == BoardDefinition.Ask)
                {
                    Assert.Equal((Stage.NeedsHuman, step.Id, step.Id, decision.Message),
                        (saved.Stage, saved.Progress.PausedAt, saved.Progress.Destination, saved.Note));
                    continue;
                }

                Assert.Equal("review-decision", saved.Stage);
                // A reviewer can resolve an internal question or ask the owner from this step.
                var summary = board.Steps[saved.Stage];
                var verdict = decision.Outcome == "UNCLEAR" ? resolutions[votes % resolutions.Length] : decision.Outcome;
                var result = Workflow.Decide(summary, [new(summary.Agents.Single().Id, verdict, "Evidence checked")]);
                Workflow.FollowRoute(saved, new(board, board.Board.Id, new HashSet<string>()), summary, result);
                var destination = verdict switch { "PASS" => "docs", "CHANGES" => "build", _ => Stage.NeedsHuman };
                Assert.Equal(destination, saved.Stage);
                if (verdict == BoardDefinition.Ask) Assert.Equal(summary.Id, saved.Progress.Destination);
            }
        }
    }

    [Fact]
    public void SkillHeadersEitherNormalizeListsOrGiveAValidationError()
    {
        string[] values = ["null", "~", "", "[]", "[null, ' ', alpha]", "[alpha, alpha]", "alpha",
            "{name: alpha}", "[alpha", "[../outside]", "[' alpha ', beta]", "[alpha, beta]\naccess: write"];
        foreach (var seed in Seeds())
        {
            var random = new Random(seed);
            foreach (var value in values)
            {
                var newline = random.Next(2) == 0 ? "\n" : "\r\n";
                var header = $"access: read-only{newline}skills: {value}";
                var text = $"---{newline}{header}{newline}---{newline}Observe";
                if (value is not ("[]" or "[null, ' ', alpha]" or "[' alpha ', beta]"))
                {
                    Assert.Throws<InvalidDataException>(() => SkillProfile.Parse(text));
                    continue;
                }
                var profile = SkillProfile.Parse(text);
                Assert.Equal("read-only", profile.Access);
                Assert.Equal("Observe", profile.Body.Trim());
                string[] expected = value switch
                {
                    "[]" => [],
                    "[' alpha ', beta]" => ["alpha", "beta"],
                    _ => ["alpha"]
                };
                Assert.Equal(expected, profile.Skills);
            }
        }
    }

    [Theory]
    [InlineData("prepare")]
    [InlineData("report")]
    public async Task MissingEvidenceCannotPublishFilesOrConsumeTheLease(string action)
    {
        using var sample = await SampleRepository.CreateAsync("artisan", null, ("grade", "done"));
        await using var server = await McpDashboard.StartAsync(sample.Repo, runnerLease: LeaseDuration);
        var id = await NewCardAsync(server, sample);
        var grant = await Take(server);
        var valid = Report(grant, "completed");
        if (action == "prepare") valid = valid with { PublishedHead = new string('a', 40) };
        var path = Path.Combine(sample.Store.JobDirectory(id), "proof.md");
        foreach (var text in new[] { "", " \t\r\n", "\u2003", null })
        {
            var invalid = valid with
            {
                Results = [valid.Results![0] with { Report = text! }],
                Files = [new(RunnerFile.Card, "proof.md", "MQ==")]
            };
            Assert.Equal(HttpStatusCode.BadRequest, (await RunnerAsync(server, action, invalid)).Status);
            Assert.False(File.Exists(path));
            Assert.Empty(sample.Card(id).Steps);
        }
        if (action == "prepare")
        {
            Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, action, valid)).Status);
            valid = Grant(grant) with { PublishedHead = valid.PublishedHead, Results = [] };
        }
        Assert.Equal(HttpStatusCode.OK, (await RunnerAsync(server, "report", valid)).Status);
        var finished = await UntilAsync(sample, id, j => j.Ended != null);
        Assert.Equal("done", finished.Stage);
        Assert.Equal(valid.PublishedHead, finished.PublishedHead);
        Assert.Single(finished.Steps);
        Assert.False(File.Exists(path));
    }
}

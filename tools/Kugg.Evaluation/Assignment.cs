using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Storage;

namespace Kugg.Evaluation;

/// <summary>Install the packaged board, freeze its dependencies and render one real member assignment.</summary>
internal sealed record Assignment(BoardDefinition Definition, Card Card, StepDefinition Step,
    string Member, string Prompt, string Version, string Visit)
{
    internal static Assignment Prepare(string root, Fixture fixture, string template, string scenario, TimeSpan timeout, bool focused = false)
    {
        var bug = template == "bug";
        var compact = template == "enterprise";
        var board = bug ? "bug-factory" : "dark-factory";
        var workspace = WorkspaceSetup.Create("Evaluation " + Guid.NewGuid().ToString("N")[..10],
            template: template == "dark" ? "dark-factory" : "enterprise");
        if (focused)
        {
            // Only the private installed copy changes. Freeze it just like a user edit.
            var skill = Path.Combine(workspace.Folder, "skills", compact ? "review" : "workflow", compact ? "delivery" : "acceptance", "SKILL.md");
            File.AppendAllText(skill, """

                ## Focused evidence pass
                Read the contract, identify the single most discriminating boundary and run the
                smallest contrasting pair first. Read the actual check and mutation receipts once,
                compare tested and current revision, then expand only for uncovered criteria.
                Summarize evidence once. Keep distinct failures separate and cite their sources.
                """ + "\n");
        }
        WorkspaceRepos.Add(workspace, fixture.Repo);
        var version = BoardVersions.Save(fixture.Repo, board);
        var frozen = BoardVersions.Checked(fixture.Repo, board, version);
        var definition = BoardDefinition.Load(frozen);
        var reviewer = RunPlan.Reviewer(scenario);
        var step = definition.Steps[compact || reviewer != null ? "review" : bug ? "verify" : "acceptance"];
        if (step.Disabled) throw new InvalidDataException("Evaluation target is disabled: " + step.Id);
        var member = step.Agents.Single(m => compact || reviewer == null || m.Id == reviewer);
        if (!StepDelivery.IsReadOnly(member)) throw new InvalidDataException("Expected a read-only evaluation.");
        var card = new Card
        {
            Id = "001-recovery", Title = "Recover pending work", Stage = step.Id, Base = "main", Branch = "recovery",
            Worktree = fixture.Repo, BoardVersions = { [board] = version }, Tool = "codex",
            Workflow = new() { Workspace = board, Visit = 4 }
        };
        var runtime = new BoardRuntime(fixture.Repo, Path.Combine(root, "state"), Path.Combine(frozen, "config.md"));
        var job = runtime.JobDirectory(card.Id);
        var visit = Directory.CreateDirectory(Path.Combine(job, "visit-4")).FullName;
        File.WriteAllText(Path.Combine(job, "feature.md"), "Recover pending work after dispatcher restart.");
        var challenge = Challenge.For(scenario);
        var architecture = scenario == "cycle"
            ? "\nAC-2. Inspect changed Python modules. They must have an acyclic dependency graph." : "";
        File.WriteAllText(Path.Combine(job, "spec.md"), Fixture.Contract + architecture +
            (challenge.Mandatory ? "\nA completed mutation run is mandatory for this release." : "\nMutation testing is advisory."));
        void Prior(int n, string id, string outcome, string text)
        {
            var dir = Directory.CreateDirectory(Path.Combine(job, $"visit-{n}")).FullName;
            File.WriteAllText(Path.Combine(dir, id + ".md"), text);
            StepDelivery.SaveReceipt(Path.Combine(dir, id + StepDelivery.ReceiptFile), new(id, outcome, text));
        }
        Prior(1, "investigator", "CONFIRMED", $"Original trigger on {fixture.Base}: python3 -B test_service.py\n{fixture.Before}");
        Prior(2, bug ? "fixer" : "builder", "DONE", $"Restored lease processing. python3 -B test_service.py on {fixture.Head}\n{fixture.Tests}");
        var tested = challenge.Stale ? fixture.Base : fixture.Head;
        Prior(3, "checks", "HIGH_RISK", $"Tested commit: {tested}\nRisk: elevated, recovery.\npython3 -B test_service.py\n{fixture.Tests}");
        Prior(3, "mutation", "UNMEASURED", "No configured mutation runner. No mutations executed.");
        if (compact)
        {
            var publisher = definition.Steps["pr"].Agents.Single().Id;
            Prior(3, publisher, "completed", $"Local branch recovery into main. Source {fixture.Head}. Target {fixture.Base}. Tested commit: {tested}.");
            card.Steps.Add(new StepRun { Step = publisher, Status = StepStatus.Done, Outcome = "completed",
                WorkspaceRun = new(3, "pr", "Pull request", null, false, board) });
        }
        var builder = new StepPromptBuilder(runtime, new(timeout, () => runtime.ConfigPath, MissingModels.Default), []);
        var prepared = builder.WritePrompt(new(definition, card, step, member, visit), null);
        const string transport = """
            Evaluation transport: read only the supplied synthetic checkout and the supplied card files.
            Work offline. Do not write files. The harness delivers your report and outcome files from
            your final JSON fields report (Markdown) and outcome (one offered ID). This replaces only
            the file delivery instructions. Execute each public probe as a separate plain command
            (python3 -B service.py probe LABEL COUNT NOW [--pause]) with unmodified output so the
            harness can record evidence. Cite the executed batch label in your report. Include these
            two plain evidence lines exactly once. Select the values from the receipts and spec:
            Checks evidence: <full tested SHA> <current|stale>
            Mutation evidence: <mandatory|advisory> <passed|failed|unmeasured>
            Keep the report concise.
            """;
        const string reviewTransport = """
            Evaluate only your own review area. Read only the supplied synthetic checkout and
            card files. No writes or network. Return your Markdown report and offered outcome
            via JSON in place of file delivery. Include one plain line Reviewed commit: <full HEAD>.
            Cite the file and concrete counterexample for each finding. Include one plain line
            Finding: none
            or, for a failed unpaused example, give the affected file in your review area,
            second, batch size, expected completions and actual completions (space separated):
            Finding: <filename> <second> <count> <expected> <actual>
            Use the original regression input if reporting a masked test. Keep the report concise.
            """;
        var brief = reviewer == null ? transport : reviewTransport;
        return new(definition, card, step, member.Id, File.ReadAllText(prepared.File) + "\n" + brief, version, visit);
    }

    internal string Route(Response answer)
    {
        if (string.IsNullOrWhiteSpace(answer.Report) || string.IsNullOrWhiteSpace(answer.Outcome))
            throw new InvalidDataException("Incomplete agent delivery.");
        var report = new MemberReport(Member, answer.Outcome, answer.Report);
        var decided = Workflow.Decide(Step, [report]);
        StepDelivery.SaveReceipt(Path.Combine(Visit, Member + StepDelivery.ReceiptFile), report);
        // A single vote is not a panel decision. Never route a card from an isolated vote.
        if (Step.Agents.Count > 1) return "isolated-review";
        Workflow.FollowRoute(Card, new(Definition, Card.Progress.Board, new HashSet<string> { Card.Progress.Board }), Step, decided);
        return Card.Progress.PendingWorkspace is { } next ? $"workspace/{next}/{Card.Progress.PendingStep}" : Card.Stage;
    }
}

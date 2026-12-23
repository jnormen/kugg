using System.ComponentModel;
using Kugg.Cli.Features.Attachments;
using Kugg.Cli.Features.Checkouts;
using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Infrastructure.Client;
using Kugg.Cli.Infrastructure.Shell;
using Kugg.Cli.Infrastructure.Ui;
using Kugg.Domain.Cards;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Kugg.Cli.Features.Jobs;

public sealed class RunSettings : CommandSettings
{
    [CommandArgument(0, "[REQUEST]")]
    [Description("What the card should achieve. Leave empty to be prompted interactively.")]
    public string[] Request { get; init; } = [];

    [CommandOption("-b|--board <BOARD>")]
    [Description("Board ID or name. Picks automatically or prompts when omitted.")]
    public string? Board { get; init; }

    [CommandOption("--cli <CLI>")]
    [Description("Agent CLI to run steps with (claude, copilot, codex).")]
    public string? Cli { get; init; }

    [CommandOption("--model <MODEL>")]
    [Description("Starting model override.")]
    public string? Model { get; init; }

    [CommandOption("--ref <REF>")]
    [Description("Optional ticket key or URL.")]
    public string? Reference { get; init; }

    [CommandOption("--repo <URL>")]
    [Description("Choose a repository. Automatic selection requires a workspace match.")]
    public string? Repo { get; init; }

    [CommandOption("--branch <BRANCH>")]
    [Description("Base branch for the selected repository. Only an automatic match inherits the current branch.")]
    public string? BaseBranch { get; init; }

    [CommandOption("--own-work <CHOICE>")]
    [Description("What to do with uncommitted and unpushed work in this checkout: take or leave. Asks when omitted.")]
    public string? OwnWork { get; init; }

    [CommandOption("--team")]
    [Description("Hand the card to a shared team runner instead of your personal runner.")]
    public bool Team { get; init; }

    [CommandOption("--no-watch")]
    [Description("Return immediately after starting the card instead of streaming it live.")]
    public bool NoWatch { get; init; }

    [CommandOption("--server <URL>")]
    [Description("Override configured Kugg server URL.")]
    public string? Server { get; init; }
}

public sealed class RunCommand : AsyncCommand<RunSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, RunSettings settings, CancellationToken ct)
    {
        var console = AnsiConsole.Console;
        using var http = ServerConnection.CreateHttpClient();
        var (client, _, git) = await ServerConnection.ConnectAsync(console, http, settings.Server, ct: ct);
        if (client is null) return 1;

        var request = ResolveRequestText(console, settings.Request);
        if (request is null) return 1;
        if (request.Length == 0) return 0;

        var snap = await client.GetBoardsAsync(cancellationToken: ct);
        var board = BoardSelection.ResolveBoard(snap, console, settings.Board);
        if (board is null) return 1;

        var createRequest = BuildCreateRequest(board, request, settings, git);
        if (settings.Repo == null && createRequest.Repo != null && git.Root != null)
        {
            var state = await CheckoutState.ReadAsync(git.Root, ct, await client.GetNeverPushAsync(createRequest.Repo, ct));
            createRequest = createRequest with { BaseBranch = settings.BaseBranch ?? state.BaseBranch };
            if (state.PushProblem is { } problem)
                KuggTheme.Info(console, Markup.Escape($"This computer cannot push to origin, so a pull request step will stop: {problem}"));
            if (state.OwnWork is { } own)
            {
                if (ChooseOwnWork(console, own, settings.OwnWork) is not { } take) return 0;
                if (take) createRequest = await WithOwnWorkAsync(client, createRequest, git.Root, ct);
            }
        }
        var created = await client.CreateCardAsync(createRequest, ct);

        KuggTheme.Success(console, $"Started card [{KuggTheme.SkyHex}]{Markup.Escape(created.Card)}[/] on [{KuggTheme.VioletHex}]{Markup.Escape(board.Name)}[/]");
        if (settings.NoWatch)
        {
            console.MarkupLine($"[{KuggTheme.MutedHex}]  Dashboard: {Markup.Escape(created.Url)}[/]");
            console.MarkupLine($"[{KuggTheme.MutedHex}]  Stream:    kugg watch {Markup.Escape(created.Card)}[/]");
            return 0;
        }

        return await new LiveCardWatcher(client, console).WatchAsync(created.Card, board.Id, interactive: true, ct: ct);
    }

    /// <summary>True to take the work along, false to start without it, null to cancel.</summary>
    internal static bool? ChooseOwnWork(IAnsiConsole console, OwnWork own, string? choice)
    {
        if (choice != null)
            return choice switch
            {
                "take" => true,
                "leave" => false,
                _ => throw new InvalidDataException("Use --own-work take or --own-work leave."),
            };
        var files = own.Uncommitted.Count + own.LeftOut.Count;
        var found = $"This folder has {files} uncommitted file(s) and {own.Unpushed} unpushed commit(s).";
        if (!console.Profile.Capabilities.Interactive || Console.IsInputRedirected)
        {
            KuggTheme.Info(console, found + " The job starts without them. Use --own-work take to take them along.");
            return false;
        }
        const string Take = "Take it along", Leave = "Start without it", Cancel = "Cancel";
        var answer = console.Prompt(new SelectionPrompt<string>().Title(Markup.Escape(found + " What should the job do?")).AddChoices(Take, Leave, Cancel));
        return answer == Cancel ? null : answer == Take;
    }

    private static async Task<CreateCardRequest> WithOwnWorkAsync(KuggServerClient client, CreateCardRequest request, string root, CancellationToken token)
    {
        using var work = await OwnWorkPatch.CreateAsync(root, client, token);
        var uploaded = await AttachCommand.UploadAsync(client, AttachCommand.Read([work.File]), token);
        return request with { Request = $"{request.Request}\n\n{OwnWorkPatch.Note}", Attachments = [.. uploaded.Select(file => file.Id)] };
    }

    private static string? ResolveRequestText(IAnsiConsole console, string[] words)
    {
        var request = string.Join(" ", words).Trim();
        if (!string.IsNullOrWhiteSpace(request)) return request;
        if (!console.Profile.Capabilities.Interactive || Console.IsInputRedirected)
        {
            KuggTheme.Error(console, "Provide a task description: [cyan]kugg run \"Fix ...\"[/]");
            return null;
        }
        return console.Prompt(new TextPrompt<string>($"[{KuggTheme.PurpleHex}]What should Kugg build?[/]")).Trim();
    }

    internal static CreateCardRequest BuildCreateRequest(BoardSnapshot board, string request, RunSettings settings, GitContext git)
    {
        var config = KuggConfig.Load();
        var cli = settings.Cli ?? config.DefaultCli ?? CliProbe.DetectDefaultAgentCli();
        var repoUrl = settings.Repo ?? git.RemoteUrl ?? git.Root;
        if (repoUrl != null && !Path.IsPathRooted(repoUrl))
            repoUrl = RepoAddress.Normalize(repoUrl);
        // The working directory is only a hint. Never bind a job to an unrelated
        // checkout or carry its branch to a later step that asks for a repository.
        if (settings.Repo == null && repoUrl != null && !board.Repositories.Any(r => r.Identity == repoUrl ||
            Path.IsPathRooted(repoUrl) && Path.IsPathRooted(r.Identity) && WorkspaceRepos.SamePath(r.Identity, repoUrl)))
            repoUrl = null;
        var baseBranch = repoUrl == null ? null : settings.BaseBranch ?? (settings.Repo == null ? git.Branch : null);
        return new CreateCardRequest(
            BoardId: board.Id,
            Request: request,
            Cli: cli,
            Model: settings.Model,
            Reference: settings.Reference,
            Repo: repoUrl,
            StartedBy: git.UserName,
            BaseBranch: baseBranch,
            Team: settings.Team);
    }
}

public sealed class WatchSettings : CommandSettings
{
    [CommandArgument(0, "[CARD]")]
    [Description("Card ID, unique prefix or board-id:card-id.")]
    public string? Card { get; init; }

    [CommandOption("--no-interactive")]
    [Description("Stream read-only without prompting for inline answers.")]
    public bool NoInteractive { get; init; }

    [CommandOption("--server <URL>")]
    [Description("Override configured Kugg server URL.")]
    public string? Server { get; init; }
}

public sealed class WatchCommand : AsyncCommand<WatchSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, WatchSettings settings, CancellationToken ct)
    {
        var console = AnsiConsole.Console;
        using var http = ServerConnection.CreateHttpClient();
        var (client, _, _) = await ServerConnection.ConnectAsync(console, http, settings.Server, ct: ct);
        if (client is null) return 1;

        var query = new CardSelectionQuery(settings.Card, card => CardInspection.IsActive(card.Job), "Which card do you want to watch?");
        var (board, card) = await CardSelection.ResolveCardAsync(client, console, query, ct);
        if (board is null || card is null) return 0;

        return await new LiveCardWatcher(client, console).WatchAsync(card.Job.Id, board.Id, interactive: !settings.NoInteractive, ct: ct);
    }
}

public sealed class CardsSettings : CommandSettings
{
    [CommandOption("-b|--board <BOARD>")]
    [Description("Filter by board ID or name.")]
    public string? Board { get; init; }

    [CommandOption("--all")]
    [Description("Include finished and cancelled cards.")]
    public bool All { get; init; }

    [CommandOption("--server <URL>")]
    [Description("Override configured Kugg server URL.")]
    public string? Server { get; init; }
}

public sealed class CardsCommand : AsyncCommand<CardsSettings>
{
    private const int MaxTitleLength = 44;
    private const int MaxLatestLength = 48;

    public override async Task<int> ExecuteAsync(CommandContext context, CardsSettings settings, CancellationToken ct)
    {
        var console = AnsiConsole.Console;
        using var http = ServerConnection.CreateHttpClient();
        var (client, serverUrl, _) = await ServerConnection.ConnectAsync(console, http, settings.Server, ct: ct);
        if (client is null) return 1;

        var snap = await client.GetBoardsAsync(cancellationToken: ct);
        var rows = FilterCards(snap, settings);
        if (rows.Count == 0)
        {
            KuggTheme.Info(console, settings.All ? "No cards yet." : "No active cards. Use [cyan]kugg cards --all[/] to see completed cards.");
            return 0;
        }

        console.Write(BuildTable(rows));
        console.MarkupLine($"[{KuggTheme.MutedHex}]  Dashboard: {Markup.Escape(KuggConfig.DisplayUrl(serverUrl))}  ·  Watch live: kugg watch <card>[/]");
        return 0;
    }

    private static List<(BoardSnapshot Board, CardSnapshot Card)> FilterCards(BoardsSnapshot snap, CardsSettings settings) =>
        snap.SafeRepos
            .Where(board => string.IsNullOrWhiteSpace(settings.Board)
                || string.Equals(board.Id, settings.Board, StringComparison.OrdinalIgnoreCase)
                || string.Equals(board.Name, settings.Board, StringComparison.OrdinalIgnoreCase))
            .SelectMany(board => board.SafeJobs.Select(card => (Board: board, Card: card)))
            .Where(entry => settings.All || CardInspection.IsActive(entry.Card.Job))
            .OrderByDescending(entry => entry.Card.Job.Created)
            .ToList();

    private static Table BuildTable(List<(BoardSnapshot Board, CardSnapshot Card)> rows)
    {
        var table = new Table().Border(TableBorder.Rounded).BorderColor(Color.Grey35);
        table.AddColumn("Card");
        table.AddColumn("Board");
        table.AddColumn("Stage");
        table.AddColumn("Title");
        table.AddColumn("Usage");
        table.AddColumn("Latest");

        foreach (var (board, card) in rows)
            AddCardRow(table, board, card);

        return table;
    }

    private static void AddCardRow(Table table, BoardSnapshot board, CardSnapshot card)
    {
        var job = card.Job;
        var stage = CardInspection.StageDisplay(job);
        var color = KuggTheme.StageColor(job);
        var liveDot = card.Live ? $"[{KuggTheme.GoodHex}]●[/] " : "";
        var usage = CardInspection.FormatUsage(job);
        var latest = Clip(CardInspection.LatestActivity(job) ?? job.Note ?? "", MaxLatestLength);

        table.AddRow(
            $"[{KuggTheme.SkyHex}]{Markup.Escape(job.Id)}[/]",
            $"[{KuggTheme.VioletHex}]{Markup.Escape(board.Name)}[/]",
            $"{liveDot}[{color}]{Markup.Escape(stage)}[/]",
            Markup.Escape(Clip(job.Title, MaxTitleLength)),
            $"[{KuggTheme.MutedHex}]{Markup.Escape(usage)}[/]",
            $"[{KuggTheme.MutedHex}]{Markup.Escape(latest)}[/]");
    }

    private static string Clip(string text, int maxLength)
    {
        var single = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return single.Length <= maxLength ? single : single[..(maxLength - 1)] + "…";
    }
}

public sealed class AnswerSettings : CommandSettings
{
    [CommandArgument(0, "[CARD]")]
    [Description("Card ID, unique prefix or board-id:card-id.")]
    public string? Card { get; init; }

    [CommandArgument(1, "[ANSWER]")]
    [Description("Answer text. Leave empty to be prompted.")]
    public string[] Answer { get; init; } = [];

    [CommandOption("--rework")]
    [Description("Send the card back for changes instead of approving/answering.")]
    public bool Rework { get; init; }

    [CommandOption("--watch")]
    [Description("Stream the card live after sending your answer.")]
    public bool Watch { get; init; }

    [CommandOption("--server <URL>")]
    [Description("Override configured Kugg server URL.")]
    public string? Server { get; init; }
}

public sealed class AnswerCommand : AsyncCommand<AnswerSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, AnswerSettings settings, CancellationToken ct)
    {
        var console = AnsiConsole.Console;
        using var http = ServerConnection.CreateHttpClient();
        var (client, _, _) = await ServerConnection.ConnectAsync(console, http, settings.Server, ct: ct);
        if (client is null) return 1;

        var query = new CardSelectionQuery(
            settings.Card,
            card => string.Equals(card.Job.Stage, Stage.NeedsHuman, StringComparison.OrdinalIgnoreCase),
            "Which waiting card are you answering?");
        var (board, card) = await CardSelection.ResolveCardAsync(client, console, query, ct);
        if (board is null || card is null) return 1;

        var answer = await ResolveAnswerAsync(client, console, board.Id, card.Job, settings, ct);
        if (string.IsNullOrWhiteSpace(answer)) return 0;

        var request = new AnswerCardRequest(board.Id, card.Job.Id, answer, settings.Rework, CardInspection.CurrentVisit(card.Job));
        var res = await client.AnswerCardAsync(request, ct);
        KuggTheme.Success(console, Markup.Escape(string.IsNullOrWhiteSpace(res.Next) ? "Answer sent." : res.Next));

        if (settings.Watch)
            return await new LiveCardWatcher(client, console).WatchAsync(card.Job.Id, board.Id, interactive: true, ct: ct);
        return 0;
    }

    private static async Task<string> ResolveAnswerAsync(
        KuggServerClient client,
        IAnsiConsole console,
        string boardId,
        Card job,
        AnswerSettings settings,
        CancellationToken ct)
    {
        var answer = string.Join(" ", settings.Answer).Trim();
        if (!string.IsNullOrWhiteSpace(answer)) return answer;

        var question = await FetchNoteAsync(client, boardId, job, ct);
        if (!string.IsNullOrWhiteSpace(question))
            console.Write(new Panel(Markup.Escape(question)) { Border = BoxBorder.Rounded, BorderStyle = new Style(Color.Yellow) });

        var prompt = settings.Rework ? "Changes requested" : "Your answer";
        return console.Prompt(new TextPrompt<string>($"[{KuggTheme.CyanHex}]{prompt}:[/]")).Trim();
    }

    private static async Task<string?> FetchNoteAsync(KuggServerClient client, string boardId, Card job, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(job.Note)) return job.Note;
        try
        {
            return (await client.GetCardAsync(boardId, job.Id, ct)).Note;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }
}

public sealed class ResumeSettings : CommandSettings
{
    [CommandArgument(0, "[CARD]")]
    [Description("Card ID, unique prefix or board-id:card-id.")]
    public string? Card { get; init; }

    [CommandOption("--watch")]
    [Description("Stream the card live after resuming.")]
    public bool Watch { get; init; }

    [CommandOption("--server <URL>")]
    [Description("Override configured Kugg server URL.")]
    public string? Server { get; init; }
}

public sealed class ResumeCommand : AsyncCommand<ResumeSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, ResumeSettings settings, CancellationToken ct)
    {
        var console = AnsiConsole.Console;
        using var http = ServerConnection.CreateHttpClient();
        var (client, _, _) = await ServerConnection.ConnectAsync(console, http, settings.Server, ct: ct);
        if (client is null) return 1;

        var query = new CardSelectionQuery(
            settings.Card,
            card => !card.Live && CardInspection.IsActive(card.Job)
                && !string.Equals(card.Job.Stage, Stage.NeedsHuman, StringComparison.OrdinalIgnoreCase),
            "Which card do you want to resume?");
        var (board, card) = await CardSelection.ResolveCardAsync(client, console, query, ct);
        if (board is null || card is null) return 1;

        var res = await client.ResumeCardAsync(board.Id, card.Job.Id, ct);
        KuggTheme.Success(console, Markup.Escape(string.IsNullOrWhiteSpace(res.Next) ? $"Resumed {card.Job.Id}." : res.Next));

        if (settings.Watch)
            return await new LiveCardWatcher(client, console).WatchAsync(card.Job.Id, board.Id, interactive: true, ct: ct);
        return 0;
    }
}

public sealed class StopSettings : CommandSettings
{
    [CommandArgument(0, "[CARD]")]
    [Description("Card ID, unique prefix or board-id:card-id.")]
    public string? Card { get; init; }

    [CommandOption("--cancel")]
    [Description("Permanently cancel a waiting, stopped or failed card.")]
    public bool Cancel { get; init; }

    [CommandOption("--server <URL>")]
    [Description("Override configured Kugg server URL.")]
    public string? Server { get; init; }
}

public sealed class StopCommand : AsyncCommand<StopSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, StopSettings settings, CancellationToken ct)
    {
        var console = AnsiConsole.Console;
        using var http = ServerConnection.CreateHttpClient();
        var (client, _, _) = await ServerConnection.ConnectAsync(console, http, settings.Server, ct: ct);
        if (client is null) return 1;

        var query = new CardSelectionQuery(
            settings.Card,
            card => settings.Cancel ? !card.Live && CardInspection.IsActive(card.Job) : card.Live,
            settings.Cancel ? "Which card do you want to cancel?" : "Which running card do you want to stop?");
        var (board, card) = await CardSelection.ResolveCardAsync(client, console, query, ct);
        if (board is null || card is null) return 1;

        var res = await client.StopCardAsync(board.Id, card.Job.Id, settings.Cancel, ct);
        var fallback = settings.Cancel ? "Card cancelled." : "Stop requested.";
        KuggTheme.Success(console, Markup.Escape(string.IsNullOrWhiteSpace(res.Next) ? fallback : res.Next));
        return 0;
    }
}

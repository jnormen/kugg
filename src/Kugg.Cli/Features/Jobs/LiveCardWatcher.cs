using System.Threading.Channels;
using System.Diagnostics;
using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Infrastructure.Client;
using Kugg.Cli.Infrastructure.Ui;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Runners;
using Microsoft.AspNetCore.SignalR.Client;
using Spectre.Console;

namespace Kugg.Cli.Features.Jobs;

/// <summary>
/// Zero-token live terminal stream for a Kugg card over SignalR (<c>/live/boards</c>).
/// Renders step transitions, tool activity, completed run summaries, and interactive inline
/// Q&amp;A / failure recovery — while keeping the browser dashboard in real-time sync.
/// </summary>
public sealed class LiveCardWatcher(KuggServerClient client, IAnsiConsole console)
{
    private static readonly TimeSpan FallbackPollInterval = TimeSpan.FromSeconds(2.5);
    private const int MaxActionLineLength = 130;

    private const string AnswerChoice = "Answer / approve and continue";
    private const string ReworkChoice = "Request rework / changes";
    private const string OpenChoice = "Open card in browser";
    private const string KeepWatchingChoice = "Keep watching (answer in dashboard)";
    private const string DetachChoice = "Detach";

    private const string ResumeChoice = "Resume from failed step";
    private const string InspectChoice = "Open card in browser (inspect diff/logs/instructions)";
    private const string CancelChoice = "Cancel card";
    private const string ExitChoice = "Exit";

    public async Task<int> WatchAsync(string cardId, string? boardId = null, bool interactive = true, CancellationToken ct = default)
    {
        var changes = Channel.CreateBounded<long?>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
        await using var hub = await ConnectHubAsync(changes.Writer, ct);
        var (board, initial) = await FindCardAsync(cardId, boardId, ct);
        if (board is null || initial is null)
        {
            KuggTheme.Error(console, $"Card [{KuggTheme.SkyHex}]{Markup.Escape(cardId)}[/] not found on {Markup.Escape(KuggConfig.DisplayUrl(client.ServerUrl))}.");
            return 1;
        }

        var state = WatchState.FromInitial(board, initial.Job);
        PrintCardHeader(board, initial.Job);

        var curBoard = board;
        var current = initial;
        while (!ct.IsCancellationRequested)
        {
            if (curBoard is null || current is null)
            {
                KuggTheme.Warn(console, $"Card {Markup.Escape(state.CardId)} is no longer on the server.");
                return 1;
            }

            state.CardId = current.Job.Id;
            RenderDelta(current.Job, state);

            var exitCode = await EvaluateCardStateAsync(curBoard, current, state, interactive, ct);
            if (exitCode is not null)
                return exitCode.Value;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(hub.State == HubConnectionState.Connected ? TimeSpan.FromSeconds(45) : FallbackPollInterval);
            long? revision = null;
            try { revision = await changes.Reader.ReadAsync(timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { } // reconcile after a missed signal
            catch (OperationCanceledException) { break; }
            var snapshot = await ReadBoardsAsync(revision, ct);
            (curBoard, current) = FindTrackedCard(snapshot, state.TeamId, state.HomeBoard, state.LocalId);
        }

        console.WriteLine();
        KuggTheme.Info(console, $"Detached — card [{KuggTheme.SkyHex}]{Markup.Escape(state.CardId)}[/] keeps running on the server. Reattach: [{KuggTheme.CyanHex}]kugg watch {Markup.Escape(state.CardId)}[/]");
        return 0;
    }

    private async Task<HubConnection> ConnectHubAsync(ChannelWriter<long?> changes, CancellationToken ct)
    {
        var hub = new HubConnectionBuilder()
            .WithUrl(client.ServerUrl + "live/boards", options =>
            {
                if (Environment.GetEnvironmentVariable("KUGG_AUTH_SERVER") == null) return;
                // Keep tokens in headers even when reconnecting. Never put them into a SignalR URL.
                options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = handler => ServerAccess.Handler(handler);
            })
            .WithAutomaticReconnect(new WatchReconnect())
            .Build();

        hub.On<long>("BoardsChanged", revision => { changes.TryWrite(revision); });
        hub.Reconnecting += _ => { changes.TryWrite(null); return Task.CompletedTask; };
        hub.Reconnected += _ => { changes.TryWrite(null); return Task.CompletedTask; };
        hub.Closed += _ => { changes.TryWrite(null); return Task.CompletedTask; };

        try
        {
            await hub.StartAsync(ct);
            console.MarkupLine($"[{KuggTheme.MutedHex}]  ● Live connected (0 tokens) · Ctrl+C to detach[/]");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            console.MarkupLine($"[{KuggTheme.MutedHex}]  ○ Live hub unavailable ({Markup.Escape(ex.Message)}) — polling every {FallbackPollInterval.TotalSeconds:0.#}s[/]");
        }

        return hub;
    }

    private sealed class WatchReconnect : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext context) => Backoff(context.PreviousRetryCount);
    }

    private static TimeSpan Backoff(long failures) =>
        TimeSpan.FromMilliseconds(250 << (int)Math.Min(failures, 5));

    internal async Task<BoardsSnapshot> ReadBoardsAsync(long? revision, CancellationToken ct)
    {
        // Only repeat reads. An uncertain command result must never submit a second action.
        for (long retry = 0; ; retry++)
        {
            try
            {
                var snapshot = await client.GetBoardsAsync(revision, ct);
                if (retry > 0) KuggTheme.Info(console, "Server available again. Watching the current card.");
                return snapshot;
            }
            catch (Exception error) when (!ct.IsCancellationRequested && Transient(error))
            {
                if (retry == 0) KuggTheme.Warn(console, "Connection interrupted. Retrying until the server returns or you press Ctrl+C.");
                await Task.Delay(Backoff(retry), ct);
                revision = null; // A restarted server may have a different revision sequence.
            }
        }

        static bool Transient(Exception error) => error is IOException or OperationCanceledException
            or HttpRequestException { StatusCode: null, HttpRequestError: HttpRequestError.Unknown
                or HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded }
            or HttpRequestException { StatusCode: System.Net.HttpStatusCode.RequestTimeout
                or System.Net.HttpStatusCode.TooManyRequests or >= System.Net.HttpStatusCode.InternalServerError };
    }

    private async Task<int?> EvaluateCardStateAsync(
        BoardSnapshot board,
        CardSnapshot snapshot,
        WatchState state,
        bool interactive,
        CancellationToken ct)
    {
        var job = snapshot.Job;
        if (CardInspection.IsCancelled(job))
        {
            KuggTheme.Warn(console, $"Card [{KuggTheme.SkyHex}]{Markup.Escape(job.Id)}[/] was cancelled.");
            return 1;
        }

        if (string.Equals(job.Stage, Stage.Failed, StringComparison.OrdinalIgnoreCase))
            return await HandleFailedStateAsync(board, snapshot, state, interactive, ct);

        if (job.Ended is not null)
        {
            PrintCompletion(job);
            return 0;
        }

        if (string.Equals(job.Stage, Stage.NeedsHuman, StringComparison.OrdinalIgnoreCase))
            return await HandleNeedsHumanStateAsync(board, job, state, interactive, ct);

        state.SuppressedPromptKey = null;
        return null;
    }

    private async Task<int?> HandleNeedsHumanStateAsync(
        BoardSnapshot board,
        Card job,
        WatchState state,
        bool interactive,
        CancellationToken ct)
    {
        var promptKey = $"needs-human:{CardInspection.CurrentVisit(job)}:{job.Updated:O}:{job.Note}";
        if (!string.Equals(promptKey, state.LastNeedKey, StringComparison.Ordinal))
        {
            state.LastNeedKey = promptKey;
            var question = await FetchQuestionAsync(board.Id, job.Id, job.Note, ct);
            PrintNeedsHuman(job, question);
        }

        if (!CanPrompt(interactive))
        {
            console.MarkupLine($"[{KuggTheme.MutedHex}]  Answer with: kugg answer {Markup.Escape(job.Id)} \"...\"[/]");
            return 0;
        }

        if (string.Equals(promptKey, state.SuppressedPromptKey, StringComparison.Ordinal))
            return null;

        var outcome = await PromptNeedsHumanAsync(board.Id, job, ct);
        if (outcome == InteractionOutcome.Detach) return 0;
        if (outcome == InteractionOutcome.KeepWatching)
        {
            state.SuppressedPromptKey = promptKey;
            console.MarkupLine($"[{KuggTheme.MutedHex}]  Watching live — answer in the dashboard to continue...[/]");
            return null;
        }

        state.LastNeedKey = string.Empty;
        state.SuppressedPromptKey = null;
        return null;
    }

    private async Task<int?> HandleFailedStateAsync(
        BoardSnapshot board,
        CardSnapshot snapshot,
        WatchState state,
        bool interactive,
        CancellationToken ct)
    {
        var job = snapshot.Job;
        var err = job.Note ?? "Card failed.";
        var promptKey = $"failed:{CardInspection.CurrentVisit(job)}:{job.Updated:O}:{err}";
        if (!string.Equals(promptKey, state.LastErrorKey, StringComparison.Ordinal))
        {
            state.LastErrorKey = promptKey;
            PrintFailure(job, err);
        }

        if (!CanPrompt(interactive))
        {
            console.MarkupLine($"[{KuggTheme.MutedHex}]  Resume with: kugg resume {Markup.Escape(job.Id)}[/]");
            return 1;
        }

        if (string.Equals(promptKey, state.SuppressedPromptKey, StringComparison.Ordinal))
            return null;

        var outcome = await PromptFailureAsync(board.Id, job, ct);
        if (outcome == InteractionOutcome.Detach) return 1;
        if (outcome == InteractionOutcome.KeepWatching)
        {
            state.SuppressedPromptKey = promptKey;
            console.MarkupLine($"[{KuggTheme.MutedHex}]  Watching live — resume from the dashboard to continue...[/]");
            return null;
        }

        state.LastErrorKey = string.Empty;
        state.SuppressedPromptKey = null;
        return null;
    }

    private bool CanPrompt(bool interactive) =>
        interactive && console.Profile.Capabilities.Interactive && !Console.IsInputRedirected;

    private void PrintCardHeader(BoardSnapshot board, Card job)
    {
        var repoPart = string.IsNullOrWhiteSpace(job.Repo) ? "" : $" [{KuggTheme.MutedHex}]({Markup.Escape(job.Repo)})[/]";
        var displayUrl = KuggConfig.DisplayUrl(client.ServerUrl);
        console.MarkupLine($"[bold {KuggTheme.PurpleHex}]▸ {Markup.Escape(job.Title)}[/]  [{KuggTheme.SkyHex}]{Markup.Escape(job.Id)}[/] [{KuggTheme.MutedHex}]on[/] [{KuggTheme.VioletHex}]{Markup.Escape(board.Name)}[/]{repoPart}");
        console.MarkupLine($"[{KuggTheme.MutedHex}]  Dashboard: {Markup.Escape(displayUrl)}/#card={Markup.Escape(job.Id)}[/]");
    }

    private void RenderDelta(Card job, WatchState state)
    {
        var now = DateTime.Now.ToString("HH:mm:ss");
        var activeRun = job.Steps.LastOrDefault(run => run.Ended is null);

        RenderStageTransition(job, activeRun, state, now);
        RenderNewEvents(job, state);
        RenderLatestAction(activeRun, state, now);
        RenderCompletedRuns(job, state, now);
    }

    private void RenderStageTransition(Card job, StepRun? activeRun, WatchState state, string now)
    {
        var stage = CardInspection.StageDisplay(job);
        var model = activeRun is null ? null : CardInspection.LatestModel(activeRun);
        var runHeader = activeRun is null
            ? stage
            : $"{stage}|{CardInspection.StepLabel(activeRun)}|{model}";

        if (string.Equals(stage, state.LastStage, StringComparison.OrdinalIgnoreCase)
            && string.Equals(runHeader, state.LastRunHeader, StringComparison.OrdinalIgnoreCase))
            return;

        state.LastStage = stage;
        state.LastRunHeader = runHeader;
        state.LastAction = string.Empty;

        var color = KuggTheme.StageColor(job);
        var agentPart = activeRun is null ? "" : $"  [{KuggTheme.VioletHex}]{Markup.Escape(CardInspection.StepLabel(activeRun))}[/]";
        var modelPart = string.IsNullOrWhiteSpace(model) ? "" : $" [{KuggTheme.MutedHex}]({Markup.Escape(model)})[/]";
        console.MarkupLine($"[{KuggTheme.MutedHex}]{now}[/]  [bold {color}]▸ {Markup.Escape(stage)}[/]{agentPart}{modelPart}");
    }

    private void RenderNewEvents(Card job, WatchState state)
    {
        if (job.EventCount <= state.LastEventCount) return;
        if (state.LastEventCount < job.EventOffset)
            console.MarkupLine($"[{KuggTheme.MutedHex}]{job.EventOffset - state.LastEventCount} earlier events are no longer available.[/]");
        for (var i = Math.Max(0, state.LastEventCount - job.EventOffset); i < job.Events.Count; i++)
        {
            var entry = job.Events[i];
            console.MarkupLine($"[{KuggTheme.MutedHex}]{entry.At.ToLocalTime():HH:mm:ss}  · {Markup.Escape(entry.Text)}[/]");
        }
        state.LastEventCount = job.EventCount;
    }

    private void RenderLatestAction(StepRun? activeRun, WatchState state, string now)
    {
        var latestAction = activeRun?.Recent.LastOrDefault();
        if (string.IsNullOrWhiteSpace(latestAction) || string.Equals(latestAction, state.LastAction, StringComparison.Ordinal))
            return;

        state.LastAction = latestAction;
        console.MarkupLine($"[{KuggTheme.MutedHex}]{now}    {Markup.Escape(Truncate(latestAction, MaxActionLineLength))}[/]");
    }

    private void RenderCompletedRuns(Card job, WatchState state, string now)
    {
        foreach (var run in job.Steps.Where(step => step.Ended is not null || !string.IsNullOrWhiteSpace(step.Outcome)))
        {
            if (!state.ReportedRuns.Add(RunKey(run))) continue;

            var ok = string.Equals(run.Status, StepStatus.Done, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(run.Outcome) && run.Status is not (StepStatus.Error or StepStatus.Timeout or StepStatus.Stalled or StepStatus.Looping or StepStatus.Stopped));
            var icon = ok ? $"[{KuggTheme.GoodHex}]✓[/]" : $"[{KuggTheme.WarnHex}]•[/]";
            var meta = FormatRunMeta(run);
            var metaPart = meta.Length > 0 ? $" [{KuggTheme.MutedHex}]({meta})[/]" : "";
            var outcomePart = string.IsNullOrWhiteSpace(run.Outcome) ? "" : $" [{KuggTheme.MutedHex}]— {Markup.Escape(run.Outcome.Trim())}[/]";
            var label = CardInspection.StepLabel(run);
            console.MarkupLine($"[{KuggTheme.MutedHex}]{now}[/]  {icon} [{KuggTheme.SkyHex}]{Markup.Escape(label)}[/]{metaPart}{outcomePart}");
        }
    }

    private static string FormatRunMeta(StepRun run)
    {
        var meta = new List<string>();
        if (run.DurationMs is > 0) meta.Add(KuggTheme.FormatDuration(TimeSpan.FromMilliseconds(run.DurationMs.Value)));
        else if (run.Ended is not null) meta.Add(KuggTheme.FormatDuration(run.Ended.Value - run.Started));

        var tokens = CardInspection.StepTokens(run);
        if (tokens > 0) meta.Add($"{KuggTheme.FormatTokens(tokens)} tok");

        var cost = KuggTheme.FormatCost(run.KnownCostUsd ?? 0m);
        if (!string.IsNullOrEmpty(cost)) meta.Add(cost);
        else if (run.Credits is > 0) meta.Add($"{run.Credits.Value:0.##} cr");

        return string.Join(" · ", meta);
    }

    private async Task<string> FetchQuestionAsync(string boardId, string cardId, string? fallbackNote, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(fallbackNote)) return fallbackNote;
        try
        {
            var detail = await client.GetCardAsync(boardId, cardId, ct);
            if (!string.IsNullOrWhiteSpace(detail.Note)) return detail.Note;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fall through to generic prompt if detail lookup fails.
        }
        return "Agent is waiting for your answer.";
    }

    private void PrintNeedsHuman(Card job, string prompt)
    {
        console.WriteLine();
        var panel = new Panel(Markup.Escape(prompt.Trim()))
        {
            Header = new PanelHeader($" [bold {KuggTheme.WarnHex}]NEEDS YOU · visit {CardInspection.CurrentVisit(job)}[/] "),
            Border = BoxBorder.Rounded,
            BorderStyle = new Style(Color.Yellow),
            Padding = new Padding(1, 0, 1, 0),
        };
        console.Write(panel);
    }

    private void PrintFailure(Card job, string err)
    {
        console.WriteLine();
        var body = err.Trim();
        var lastAction = CardInspection.LatestActivity(job);
        if (!string.IsNullOrWhiteSpace(lastAction))
            body += $"\n\nLast action: {lastAction}";
        var lastLog = job.Steps.LastOrDefault(step => !string.IsNullOrWhiteSpace(step.Log))?.Log;
        if (!string.IsNullOrWhiteSpace(lastLog))
            body += $"\nLog: {lastLog}";

        var failedAt = string.IsNullOrWhiteSpace(job.FailedAt) ? job.Stage : job.FailedAt;
        var panel = new Panel(Markup.Escape(body))
        {
            Header = new PanelHeader($" [bold {KuggTheme.BadHex}]FAILED · {Markup.Escape(failedAt)}[/] "),
            Border = BoxBorder.Rounded,
            BorderStyle = new Style(Color.Red),
            Padding = new Padding(1, 0, 1, 0),
        };
        console.Write(panel);
    }

    private void PrintCompletion(Card job)
    {
        console.WriteLine();
        var endLabel = string.IsNullOrWhiteSpace(job.Stage) ? "Done" : job.Stage;
        var lines = new List<string> { $"[bold {KuggTheme.GoodHex}]✓ {Markup.Escape(endLabel)}[/]  {Markup.Escape(job.Title)}" };
        var stats = new List<string>();
        if (job.Ended is not null) stats.Add(KuggTheme.FormatDuration(job.Ended.Value - job.Created));
        var usage = CardInspection.FormatUsage(job);
        if (!string.IsNullOrEmpty(usage)) stats.Add(usage);
        if (stats.Count > 0) lines.Add($"[{KuggTheme.MutedHex}]{string.Join(" · ", stats)}[/]");
        if (!string.IsNullOrWhiteSpace(job.Branch)) lines.Add($"Branch: [{KuggTheme.SkyHex}]{Markup.Escape(job.Branch)}[/]");
        lines.Add($"View:   [{KuggTheme.MutedHex}]{Markup.Escape(KuggConfig.DisplayUrl(client.ServerUrl))}/#card={Markup.Escape(job.Id)}[/]");

        var panel = new Panel(new Markup(string.Join("\n", lines)))
        {
            Border = BoxBorder.Rounded,
            BorderStyle = new Style(Color.Green),
            Padding = new Padding(1, 0, 1, 0),
        };
        console.Write(panel);
    }

    private async Task<InteractionOutcome> PromptNeedsHumanAsync(string boardId, Card job, CancellationToken ct)
    {
        var choice = PromptChoice($"[{KuggTheme.WarnHex}]How would you like to respond?[/]",
            AnswerChoice, ReworkChoice, OpenChoice, KeepWatchingChoice, DetachChoice);

        if (choice == DetachChoice) return InteractionOutcome.Detach;
        if (choice == OpenChoice)
        {
            OpenBrowser($"{KuggConfig.DisplayUrl(client.ServerUrl)}/#card={job.Id}");
            return InteractionOutcome.KeepWatching;
        }
        if (choice == KeepWatchingChoice) return InteractionOutcome.KeepWatching;

        var rework = choice == ReworkChoice;
        var label = rework ? "What should change?" : "Your answer (or 'approve')";
        var reply = console.Prompt(new TextPrompt<string>($"[{KuggTheme.CyanHex}]{label}:[/]").AllowEmpty());
        if (string.IsNullOrWhiteSpace(reply)) return InteractionOutcome.KeepWatching;

        var request = new AnswerCardRequest(boardId, job.Id, reply.Trim(), rework, CardInspection.CurrentVisit(job));
        var res = await client.AnswerCardAsync(request, ct);
        var fallback = rework ? "Rework requested." : "Answer sent.";
        KuggTheme.Success(console, Markup.Escape(string.IsNullOrWhiteSpace(res.Next) ? fallback : res.Next));
        return InteractionOutcome.Replied;
    }

    private async Task<InteractionOutcome> PromptFailureAsync(string boardId, Card job, CancellationToken ct)
    {
        var choice = PromptChoice($"[{KuggTheme.BadHex}]Recovery action[/]",
            ResumeChoice, InspectChoice, CancelChoice, ExitChoice);

        if (choice == ExitChoice) return InteractionOutcome.Detach;
        if (choice == InspectChoice)
        {
            OpenBrowser($"{KuggConfig.DisplayUrl(client.ServerUrl)}/#card={job.Id}");
            return InteractionOutcome.KeepWatching;
        }
        if (choice == CancelChoice)
        {
            await client.StopCardAsync(boardId, job.Id, cancel: true, ct);
            KuggTheme.Warn(console, $"Card {Markup.Escape(job.Id)} cancelled.");
            return InteractionOutcome.Detach;
        }

        var res = await client.ResumeCardAsync(boardId, job.Id, ct);
        KuggTheme.Success(console, Markup.Escape(string.IsNullOrWhiteSpace(res.Next) ? "Card resumed." : res.Next));
        return InteractionOutcome.Replied;
    }

    private string PromptChoice(string titleMarkup, params string[] choices) =>
        console.Prompt(
            new SelectionPrompt<string>()
                .Title(titleMarkup)
                .HighlightStyle(new Style(KuggTheme.BrandCyan, decoration: Decoration.Bold))
                .AddChoices(choices));

    private async Task<(BoardSnapshot? Board, CardSnapshot? Card)> FindCardAsync(string cardId, string? boardId, CancellationToken ct)
    {
        var snap = await ReadBoardsAsync(null, ct);
        if (snap.SafeRepos.FirstOrDefault(b => b.Id == boardId) is { } source)
        {
            var parts = cardId.Split('~', 2);
            var exact = FindTrackedCard(snap, source.TeamId, parts.Length == 2 ? parts[1] : source.WorkspaceId, parts[0]);
            if (exact.Card != null) return exact;
        }
        foreach (var board in snap.SafeRepos)
        {
            if (!string.IsNullOrWhiteSpace(boardId) && !string.Equals(board.Id, boardId, StringComparison.OrdinalIgnoreCase))
                continue;
            var match = board.SafeJobs.FirstOrDefault(card =>
                string.Equals(card.Job.Id, cardId, StringComparison.OrdinalIgnoreCase)
                || card.Job.Id.StartsWith(cardId, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return (board, match);
        }
        return (null, null);
    }

    internal static (BoardSnapshot? Board, CardSnapshot? Card) FindTrackedCard(BoardsSnapshot snapshot, string teamId, string home, string localId)
    {
        foreach (var board in snapshot.SafeRepos.Where(b => b.TeamId == teamId))
        {
            var reference = board.WorkspaceId == home ? localId : $"{localId}~{home}";
            if (board.SafeJobs.FirstOrDefault(card => card.Job.Id == reference) is { } found) return (board, found);
        }
        return (null, null);
    }

    internal static void OpenBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = Kugg.Features.Runners.LocalAccess.BrowserUrl(url), UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            // Headless environment without a registered browser handler.
        }
    }

    private static string RunKey(StepRun run) => $"{run.Step}|{run.Agent}|{run.Started:O}|{run.Ended:O}";

    private static string Truncate(string text, int maxLength)
    {
        var single = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return single.Length <= maxLength ? single : single[..(maxLength - 1)] + "…";
    }

    private sealed class WatchState(string teamId, string homeBoard, string localId, string cardId, int lastEventCount, HashSet<string> reportedRuns)
    {
        public string TeamId { get; } = teamId;
        public string HomeBoard { get; } = homeBoard;
        public string LocalId { get; } = localId;
        public string CardId { get; set; } = cardId;
        public string LastStage { get; set; } = string.Empty;
        public string LastRunHeader { get; set; } = string.Empty;
        public string LastAction { get; set; } = string.Empty;
        public int LastEventCount { get; set; } = lastEventCount;
        public string LastNeedKey { get; set; } = string.Empty;
        public string LastErrorKey { get; set; } = string.Empty;
        public string? SuppressedPromptKey { get; set; }
        public HashSet<string> ReportedRuns { get; } = reportedRuns;

        public static WatchState FromInitial(BoardSnapshot board, Card job)
        {
            var reported = new HashSet<string>(StringComparer.Ordinal);
            foreach (var run in job.Steps.Where(step => step.Ended is not null))
                reported.Add(RunKey(run));
            var parts = job.Id.Split('~', 2);
            return new WatchState(board.TeamId, parts.Length == 2 ? parts[1] : board.WorkspaceId, parts[0], job.Id, Math.Max(0, job.EventCount - 1), reported);
        }
    }

    private enum InteractionOutcome { Replied, KeepWatching, Detach }
}

using System.ComponentModel;
using System.Text.Json;
using Kugg.Dashboard.Features.Connections;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Connections;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;
using Spectre.Console.Cli;

namespace Kugg.Cli.Features.Jobs;

public sealed class ReceiveSettings : CommandSettings
{
    [CommandArgument(0, "<WORKSPACE>")] public string Workspace { get; set; } = "";
    [CommandArgument(1, "<BOARD>")] public string Board { get; set; } = "";
    [CommandOption("--trigger <ID>"), Description("Published polling trigger. Pipe its credential on standard input.")]
    public string? Trigger { get; set; }
    [CommandOption("--method <METHOD>"), Description("bearer, pat or service-account.")]
    public string Method { get; set; } = "bearer";
    [CommandOption("--client-id <ID>")] public string? ClientId { get; set; }
    [CommandOption("--github <REPOSITORY>"), Description("Read open GitHub issues. Pipe a token for private repositories.")]
    public string? GitHub { get; set; }
    [CommandOption("--schedule <ID>"), Description("One request per UTC date. Invoke from your scheduler.")]
    public string? Schedule { get; set; }
    [CommandOption("--event <ID>"), Description("Stable delivery ID from a verified webhook receiver.")]
    public string? Event { get; set; }
    [CommandOption("--request <TEXT>"), Description("Trusted request for a schedule or event.")]
    public string? Request { get; set; }
    [CommandOption("--accept"), Description("Queue references for manual takeover. Default is preview.")]
    public bool Accept { get; set; }
    [CommandOption("--feedback <CARD>"), Description("Preview a status comment on the originating issue.")]
    public string? Feedback { get; set; }
    [CommandOption("--send"), Description("Send the previewed status once for this card and status.")]
    public bool Send { get; set; }
}

// The local operator owns destination and credentials. Only provider-issued IDs cross into requests.
// Labels become tags, which only sort the board.
public sealed class ReceiveCommand : AsyncCommand<ReceiveSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, ReceiveSettings settings, CancellationToken token)
    {
        try
        {
            var secret = Console.IsInputRedirected && (settings.Feedback == null || settings.Send) && (settings.Trigger != null || settings.GitHub != null)
                ? await Console.In.ReadLineAsync(token) ?? "" : "";
            foreach (var receipt in await ReadAsync(settings, secret, ConnectionPreview.Local, DateTimeOffset.UtcNow, token))
                Console.WriteLine(receipt);
            return 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            Console.Error.WriteLine(ex is InvalidDataException ? ex.Message : settings.Feedback != null ? "Feedback not confirmed. Inspect the original issue before retrying." :
                "Could not receive work. Check local access, source and published binding. Retry with the same IDs.");
            return 1;
        }
    }

    internal static async Task<string[]> ReadAsync(ReceiveSettings input, string secret, ConnectionPreview reader,
        DateTimeOffset now, CancellationToken token)
    {
        if (new[] { input.Trigger, input.GitHub, input.Schedule, input.Event }.Count(x => x != null) != 1)
            throw new InvalidDataException("Choose one of --trigger, --github, --schedule or --event.");
        if (input.Send && input.Feedback == null || input.Feedback != null &&
            (input.Accept || input.Request != null || input.Trigger == null && input.GitHub == null))
            throw new InvalidDataException("Use --feedback CARD with --trigger or --github. Only --send posts a status.");
        var ws = Workspaces.Find(input.Workspace) ?? throw new InvalidDataException("Choose a local workspace ID.");
        var root = ws.RepositoryRoot ?? ws.Folder;
        var board = input.Board;
        var source = input.Trigger == null ? ColumnTrigger.Dashboard : ColumnTrigger.Reference;
        SavedTrigger? trigger = null;
        SavedConnection? connection = null;
        void Recheck()
        {
            if (Workspaces.Find(input.Workspace)?.Folder != ws.Folder || !Workspaces.Boards(ws).Contains(board))
                throw new InvalidDataException("Choose a published board in this workspace.");
            var live = BoardDefinition.Load(Workspaces.BoardFolder(ws, board));
            live.EntryStep(source, input.Trigger);
            if (input.Trigger == null) return;
            var store = ConnectionStore.Read(ws);
            trigger ??= store.Triggers.SingleOrDefault(t => t.Definition.Id == input.Trigger)
                ?? throw new InvalidDataException("Choose a saved trigger.");
            store.GetTrigger(input.Trigger, trigger.Revision);
            connection ??= store.Items.SingleOrDefault(c => c.Definition.Id == trigger.Definition.Spec.Connection)
                ?? throw new InvalidDataException("Choose a saved connection.");
            store.Get(connection.Definition.Id, connection.Revision);
            trigger.Definition.Validate([connection.Definition]);
            var receivers = Workspaces.Boards(ws).SelectMany(key => TriggerDefinition.References(
                BoardDefinition.Load(Workspaces.BoardFolder(ws, key)).Board.Columns));
            if (receivers.Count(id => id == input.Trigger) != 1) throw new InvalidDataException("Choose one receiving column.");
        }
        Recheck();
        if (input.Feedback != null)
        {
            var runtime = CardStore.Runtime(root, board);
            return [await FeedbackAsync(input, secret, reader, runtime, connection?.Definition.Spec, Recheck, token)];
        }
        ConnectionPreview.Issue[] issues;
        string scope;
        if (trigger != null)
        {
            var spec = connection!.Definition.Spec;
            scope = JsonSerializer.Serialize(new[] { spec.Provider, spec.Organization, spec.CloudId, spec.Project });
            issues = await reader.ReadAsync(connection.Definition, trigger.Definition.Spec.PreviewRule(),
                input.Method, input.ClientId, secret, token);
        }
        else if (input.GitHub != null)
        {
            scope = "github";
            issues = await reader.IssuesAsync(input.GitHub.ToLowerInvariant(), secret, token);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(input.Request) || input.Request.Length > 4000 ||
                Cards.Reference(input.Event ?? input.Schedule) is not { } key)
                throw new InvalidDataException("Supply an event or schedule ID and trusted --request.");
            scope = input.Event != null ? "event" : "schedule";
            issues = [new(input.Event != null ? key : $"{key}/{now.UtcDateTime:yyyy-MM-dd}", [])];
        }
        var receipts = new List<string>();
        foreach (var issue in issues.DistinctBy(i => i.Reference, StringComparer.Ordinal))
        {
            var reference = Cards.Reference(issue.Reference) ?? throw new InvalidDataException("Missing issue ID.");
            string? id = null, stage = null;
            if (input.Accept)
            {
                var request = input.Event != null || input.Schedule != null ? input.Request! : $"Assess {reference} against the project requirements.";
                var intake = new IntakeReceipt(JsonSerializer.Serialize(new[] { scope, reference }),
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(request))));
                var store = CardStore.Runtime(root, board);
                Card? Received() => Cards.Received(store.Board.Read().Jobs, store.StateDirectory, intake.Key);
                var received = Received();
                if (received == null)
                {
                    await Cards.CreateAsync(new(root, board, request)
                    {
                        Source = source, Reference = reference, Tags = issue.Tags, TriggerId = input.Trigger, Intake = intake,
                        AwaitingTakeover = true, RecheckIntake = Recheck
                    }, token);
                    received = Received();
                }
                if (received?.Intake != intake)
                    throw new InvalidDataException("This delivery ID already belongs to a different request. Check the original before retrying.");
                (id, stage) = (received.Id, received.Stage);
            }
            receipts.Add(JsonSerializer.Serialize(new { workspace = ws.Id, board, reference, tags = issue.Tags, id, stage }));
        }
        return receipts.ToArray();
    }

    private static async Task<string> FeedbackAsync(ReceiveSettings input, string secret, ConnectionPreview reader,
        BoardRuntime runtime, ConnectionSpec? spec, Action recheck, CancellationToken token)
    {
        var repository = input.GitHub?.ToLowerInvariant();
        if (repository != null) ConnectionPreview.ValidateRepository(repository);
        var scope = spec == null ? "github" : JsonSerializer.Serialize(new[] { spec.Provider, spec.Organization, spec.CloudId, spec.Project });
        Card? Recorded(string id) => runtime.Board.Find(id) ?? CardArchive.Find(runtime.StateDirectory, job => job.Id == id);
        var card = Recorded(input.Feedback!);
        if (card?.Reference is not { } reference || card.Intake?.Key != JsonSerializer.Serialize(new[] { scope, reference }) ||
            repository != null && !reference.StartsWith($"https://github.com/{repository}/issues/", StringComparison.Ordinal))
            throw new InvalidDataException("Choose a card received from this source in this workspace and board.");

        static string Status(Card current) => current.Stage switch
        {
            Stage.Rejected => "closed", Stage.Failed => "failed", Stage.NeedsHuman => "needs a decision",
            StepStatus.Stopped => "stopped", _ => current.Ended != null ? "finished" : current.AwaitingTakeover ? "queued" : "in progress"
        };
        var state = Status(card);
        var message = $"Kugg job {card.Id.Split('-')[0]} is {state}.";
        string Report(string status, string? commentId = null) => JsonSerializer.Serialize(new { reference, message, status, commentId });
        if (!input.Send) return Report("preview");

        // A crash between POST and acknowledgement must never cause a second comment.
        var key = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new { card.Id, card.Created, card.Intake.Key, state })));
        var receipt = Path.Combine(runtime.StateDirectory, ".feedback-" + Convert.ToHexString(key));
        if (File.Exists(receipt))
        {
            var saved = File.ReadAllText(receipt);
            if (saved == "sent") return Report("sent"); // Older confirmations have no comment ID.
            if (saved.StartsWith("sent:", StringComparison.Ordinal) && saved.Length is > 5 and <= 25 && saved[5..].All(char.IsAsciiDigit))
                return Report("sent", saved[5..]);
            throw new InvalidDataException("Delivery is uncertain. Check the original issue. No duplicate comment was sent.");
        }
        void Reserve()
        {
            recheck();
            if (Recorded(card.Id) is not { } live || live.Intake != card.Intake ||
                live.Reference != reference || live.Created != card.Created || Status(live) != state)
                throw new InvalidDataException("Card or source changed. Preview the current status again.");
            AtomicFile.Write(receipt, "pending", overwrite: false);
        }
        var commentId = await reader.CommentAsync(spec, repository, reference, message, input.Method, input.ClientId, secret, Reserve, token);
        AtomicFile.Write(receipt, "sent:" + commentId);
        return Report("sent", commentId);
    }
}

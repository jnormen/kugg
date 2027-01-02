using System.ComponentModel;
using System.Text.Json;
using Kugg.Dashboard.Features.Connections;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Connections;
using Kugg.Features.Incoming;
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
    [CommandOption("--method <METHOD>"), Description("api-token, service-account or bearer for Jira. pat or bearer for Azure DevOps.")]
    public string Method { get; set; } = "bearer";
    [CommandOption("--client-id <ID>"), Description("Email for a Jira API token, or the client ID of a service account.")] public string? ClientId { get; set; }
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
        var work = IncomingWork.Open(input.Workspace, input.Board, input.Trigger);
        var spec = input.GitHub != null ? ConnectionPreview.Repository(input.GitHub.ToLowerInvariant()) : work.Connection?.Definition.Spec;
        if (input.Feedback != null) return [await FeedbackAsync(input, secret, reader, work, spec!, token)];
        ConnectionPreview.Issue[] issues;
        string scope;
        if (work.Trigger != null)
        {
            scope = Scope(spec!);
            issues = await reader.ReadAsync(work.Connection!.Definition, work.Trigger.Definition.Spec.PreviewRule(),
                input.Method, input.ClientId, secret, token);
        }
        else if (input.GitHub != null)
        {
            scope = Scope(spec!);
            issues = await reader.IssuesAsync(spec!.Project, secret, token);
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
                var request = input.Event != null || input.Schedule != null ? input.Request! : IncomingWork.TicketRequest(reference);
                var received = await work.AcceptAsync(scope, reference, issue.Tags, request, token);
                (id, stage) = (received.Id, received.Stage);
            }
            receipts.Add(JsonSerializer.Serialize(new { workspace = work.WorkspaceId, board = input.Board, reference, tags = issue.Tags, id, stage }));
        }
        return receipts.ToArray();
    }

    private static string Scope(ConnectionSpec spec) => ConnectionPreview.ProviderOf(spec).Scope(spec);

    private static async Task<string> FeedbackAsync(ReceiveSettings input, string secret, ConnectionPreview reader,
        IncomingWork work, ConnectionSpec spec, CancellationToken token)
    {
        var runtime = work.Runtime;
        Card? Recorded(string id) => runtime.Board.Find(id) ?? CardArchive.Find(runtime.StateDirectory, job => job.Id == id);
        var card = Recorded(input.Feedback!);
        if (card?.Reference is not { } reference || card.Intake?.Key != IncomingWork.Key(Scope(spec), reference) ||
            input.GitHub != null && !reference.StartsWith($"https://github.com/{spec.Project}/issues/", StringComparison.Ordinal))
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
            work.Recheck();
            if (Recorded(card.Id) is not { } live || live.Intake != card.Intake ||
                live.Reference != reference || live.Created != card.Created || Status(live) != state)
                throw new InvalidDataException("Card or source changed. Preview the current status again.");
            AtomicFile.Write(receipt, "pending", overwrite: false);
        }
        var commentId = await reader.CommentAsync(spec, reference, message, new(input.Method, input.ClientId, secret), Reserve, token);
        AtomicFile.Write(receipt, "sent:" + commentId);
        return Report("sent", commentId);
    }
}

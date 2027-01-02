using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Connections;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Incoming;

/// <summary>
/// The one way in for work from outside. It does not matter who found the work: a command, a poll or a webhook
/// gives a source and a reference, and the same pair always leads to the same card.
/// </summary>
internal sealed class IncomingWork
{
    private readonly WorkspaceInfo _workspace;
    private readonly string _board;
    private readonly string? _triggerId;

    private IncomingWork(WorkspaceInfo workspace, string board, string? triggerId) =>
        (_workspace, _board, _triggerId) = (workspace, board, triggerId);

    /// <summary>Null when the work comes without a trigger.</summary>
    internal SavedTrigger? Trigger { get; private set; }
    internal SavedConnection? Connection { get; private set; }

    internal string WorkspaceId => _workspace.Id;
    internal BoardRuntime Runtime => CardStore.Runtime(Root, _board);
    private string Root => _workspace.RepositoryRoot ?? _workspace.Folder;
    private string Source => _triggerId == null ? ColumnTrigger.Dashboard : ColumnTrigger.Reference;

    internal static IncomingWork Open(string workspace, string board, string? triggerId)
    {
        var work = new IncomingWork(Workspaces.Find(workspace) ?? throw new InvalidDataException("Choose a local workspace ID."), board, triggerId);
        work.Recheck();
        return work;
    }

    /// <summary>What a card from a ticket asks for. The ticket's own text stays out: anyone who can write a ticket could otherwise instruct an agent.
    /// Saved on cards to recognise a repeated delivery, so it must not change.</summary>
    internal static string TicketRequest(string reference) => $"Assess {reference} against the project requirements.";

    /// <summary>The published board that receives this trigger, or null while none does.</summary>
    internal static string? Receiver(WorkspaceInfo workspace, string triggerId) => Workspaces.Boards(workspace).FirstOrDefault(key =>
        TriggerDefinition.References(BoardDefinition.Load(Workspaces.BoardFolder(workspace, key)).Board.Columns).Contains(triggerId));

    internal static string Key(string scope, string reference) => JsonSerializer.Serialize(new[] { scope, reference });

    /// <summary>Refuses when the board, trigger or connection is no longer the one this work was opened with.</summary>
    internal void Recheck()
    {
        if (Workspaces.Find(_workspace.Id)?.Folder != _workspace.Folder || !Workspaces.Boards(_workspace).Contains(_board))
            throw new InvalidDataException("Choose a published board in this workspace.");
        BoardDefinition.Load(Workspaces.BoardFolder(_workspace, _board)).EntryStep(Source, _triggerId);
        if (_triggerId == null) return;
        var store = ConnectionStore.Read(_workspace);
        Trigger ??= store.Triggers.SingleOrDefault(t => t.Definition.Id == _triggerId)
            ?? throw new InvalidDataException("Choose a saved trigger.");
        store.GetTrigger(_triggerId, Trigger.Revision);
        Connection ??= store.Items.SingleOrDefault(c => c.Definition.Id == Trigger.Definition.Spec.Connection)
            ?? throw new InvalidDataException("Choose a saved connection.");
        store.Get(Connection.Definition.Id, Connection.Revision);
        Trigger.Definition.Validate([Connection.Definition]);
        var receivers = Workspaces.Boards(_workspace).SelectMany(key => TriggerDefinition.References(
            BoardDefinition.Load(Workspaces.BoardFolder(_workspace, key)).Board.Columns));
        if (receivers.Count(id => id == _triggerId) != 1) throw new InvalidDataException("Choose one receiving column.");
    }

    /// <summary>The card for this reference: a new one that waits to be started, or the one it already became.</summary>
    internal async Task<Card> AcceptAsync(string scope, string reference, List<string> tags, string request, CancellationToken token)
    {
        var intake = new IntakeReceipt(Key(scope, reference), Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request))));
        var store = Runtime;
        Card? Received() => Cards.Received(store.Board.Read().Jobs, store.StateDirectory, intake.Key);
        var received = Received();
        if (received == null)
        {
            await Cards.CreateAsync(new(Root, _board, request)
            {
                Source = Source, Reference = reference, Tags = tags, TriggerId = _triggerId, Intake = intake,
                AwaitingTakeover = true, RecheckIntake = Recheck
            }, token);
            received = Received();
        }
        if (received?.Intake != intake)
            throw new InvalidDataException("This delivery ID already belongs to a different request. Check the original before retrying.");
        return received;
    }
}

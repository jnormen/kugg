namespace Kugg.Cli.Infrastructure.Client;

public sealed record TakeOverCardRequest(
    string BoardId,
    string CardId,
    string? Cli = null,
    string? Model = null,
    string? Repo = null,
    string? StartedBy = null,
    string? BaseBranch = null,
    bool Team = false,
    string? QueuedAssignment = null,
    string? RestartWithoutDraft = null);

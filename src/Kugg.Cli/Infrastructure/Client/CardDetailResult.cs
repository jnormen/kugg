namespace Kugg.Cli.Infrastructure.Client;

public sealed record CardDetailResult(
    string Card,
    string? Title,
    string? Type,
    string? Stage,
    string? Note,
    string? Branch,
    string? Base,
    string? Repo,
    string? Reference,
    string? StartedBy,
    string? Tool,
    bool Live,
    List<string>? Files,
    string? QueuedAssignment = null,
    string? RestartWithoutDraft = null);

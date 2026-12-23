namespace Kugg.Cli.Infrastructure.Client;

public sealed record CreateCardRequest(
    string BoardId,
    string Request,
    string? Cli = null,
    string? Model = null,
    string? Reference = null,
    string? Repo = null,
    string? StartedBy = null,
    string? BaseBranch = null,
    bool Team = false,
    IReadOnlyList<string>? Attachments = null);

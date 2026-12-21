namespace Kugg.Cli.Infrastructure.Client;

public sealed record CardTurnResult(
    string Board,
    string Card,
    string Stage,
    string Status,
    string Next,
    string Url,
    string? Question = null,
    string? Note = null,
    int? Visit = null);

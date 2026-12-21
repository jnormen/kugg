namespace Kugg.Cli.Infrastructure.Client;

public sealed record AnswerCardRequest(
    string BoardId,
    string CardId,
    string Answer,
    bool Rework = false,
    int? Visit = null);

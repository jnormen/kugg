using Kugg.Cli.Infrastructure.Client;

namespace Kugg.Cli.Features.Jobs;

internal sealed record CardSelectionQuery(
    string? CardId,
    Func<CardSnapshot, bool>? Filter = null,
    string PromptTitle = "Select a card");

using Kugg.Domain.Cards;

namespace Kugg.Cli.Infrastructure.Client;

public sealed record CardSnapshot(
    Card Job,
    bool Live,
    List<CardDocument>? Files,
    List<CardActionSummary>? Actions)
{
    public IReadOnlyList<CardDocument> SafeFiles => Files ?? [];
    public IReadOnlyList<CardActionSummary> SafeActions => Actions ?? [];
}

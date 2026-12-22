using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Infrastructure.Home;

namespace Kugg.Infrastructure.Storage;

/// <summary>The cards taken off a board. Each is one file beside the board's store, and its job folder stays
/// in place, so reports, logs and costs can still be read. An archived card never runs again.</summary>
internal static class CardArchive
{
    internal const string Pattern = ".deleted-card-*.json";

    /// <summary>Move a card from the board to the archive. An unfinished card is closed as cancelled.
    /// <paramref name="check"/> refuses a card that changed after the owner decided.</summary>
    public static void Add(BoardRuntime store, string id, string reason, Action<Card> check)
    {
        BoardFolders.CheckTarget(KuggHome.Directory, store.StateDirectory);
        store.Board.UpdateNow(state =>
        {
            var card = state.Jobs.SingleOrDefault(job => job.Id == id)
                ?? throw new InvalidOperationException("The card changed or moved. Refresh and try again.");
            check(card);
            if (IsRunning(card)) throw new InvalidOperationException($"Stop job {card.Id} first.");
            Close(card, DateTimeOffset.Now);
            card.Log(reason);
            AtomicFile.Write(Path.Combine(store.StateDirectory, $".deleted-card-{Guid.NewGuid():N}.json"),
                JsonSerializer.Serialize(card, BoardJson.Options));
            state.Jobs.Remove(card);
        });
    }

    public static bool IsRunning(Card card) => card.Assignment != null || card.Owner?.IsAlive() == true;

    private static void Close(Card card, DateTimeOffset ended)
    {
        if (card.Ended != null) return;
        card.StopRuns();
        card.Stage = Stage.Rejected;
        card.Decision = "cancelled";
        card.Ended = ended;
    }

    public static IReadOnlyList<Card> Read(string stateDirectory)
    {
        if (!Directory.Exists(stateDirectory)) return [];
        return [.. Directory.EnumerateFiles(stateDirectory, Pattern).Order(StringComparer.Ordinal).Select(ReadCard)];
    }

    private static Card ReadCard(string file)
    {
        var card = JsonSerializer.Deserialize<Card>(File.ReadAllText(file), BoardJson.Options)
            ?? throw new InvalidDataException($"The archived job {Path.GetFileName(file)} is empty.");
        // Jobs deleted before there was an archive were saved as they stood.
        Close(card, card.Updated);
        return card;
    }
}

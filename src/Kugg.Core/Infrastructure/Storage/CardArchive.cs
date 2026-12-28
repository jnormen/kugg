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

    public static bool IsRunning(Card card) => HasRunner(card) || card.Owner?.IsAlive() == true;

    /// <summary>An ended card takes no report, so a runner still named on it has nothing left to deliver.</summary>
    public static bool HasRunner(Card card) => card is { Ended: null, Assignment: not null };

    private static void Close(Card card, DateTimeOffset ended)
    {
        if (card.Ended != null) return;
        card.StopRuns();
        card.Stage = Stage.Rejected;
        card.Decision = "cancelled";
        card.Ended = ended;
    }

    /// <summary>The archived cards. A file that cannot be read is left as it is and named to
    /// <paramref name="unreadable"/>, so one damaged file never hides the other cards.</summary>
    public static IReadOnlyList<Card> Read(string stateDirectory, Action<string, Exception>? unreadable = null)
    {
        if (!Directory.Exists(stateDirectory)) return [];
        var cards = new List<Card>();
        foreach (var file in Directory.EnumerateFiles(stateDirectory, Pattern).Order(StringComparer.Ordinal))
        {
            try { cards.Add(ReadCard(file)); }
            catch (Exception e) when (BoardIndex.IsReadError(e))
            {
                // A board that is being removed takes its archive along.
                if (File.Exists(file)) unreadable?.Invoke(file, e);
            }
        }
        return cards;
    }

    /// <summary>The newest archived card that <paramref name="matches"/>, or null when there is none. A caller may
    /// act on a miss, so an archived card that cannot be read is an error unless the match is found elsewhere.</summary>
    public static Card? Find(string stateDirectory, Func<Card, bool> matches)
    {
        if (!Directory.Exists(stateDirectory)) return null;
        Card? found = null;
        string? unreadable = null;
        foreach (var file in Directory.EnumerateFiles(stateDirectory, Pattern).Order(StringComparer.Ordinal))
        {
            try
            {
                var card = ReadCard(file);
                if (matches(card) && (found == null || card.Created > found.Created)) found = card;
            }
            catch (Exception e) when (e is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                unreadable ??= file;
            }
        }
        if (found == null && unreadable != null)
            throw new InvalidDataException($"The archived job in {unreadable} cannot be read. Repair the file or move it out of the folder, then retry with the same IDs.");
        return found;
    }

    /// <summary>A text that changes when a card is archived or an archive file changes, without reading the cards.</summary>
    public static string Version(string stateDirectory) => !Directory.Exists(stateDirectory) ? "" :
        string.Join('\n', new DirectoryInfo(stateDirectory).EnumerateFiles(Pattern).OrderBy(file => file.Name, StringComparer.Ordinal)
            .Select(file => $"{file.Name}|{file.LastWriteTimeUtc.Ticks}|{file.Length}"));

    private static Card ReadCard(string file)
    {
        var card = JsonSerializer.Deserialize<Card>(File.ReadAllText(file), BoardJson.Options)
            ?? throw new InvalidDataException($"The archived job {Path.GetFileName(file)} is empty.");
        // Jobs deleted before there was an archive were saved as they stood.
        Close(card, card.Updated);
        return card;
    }
}

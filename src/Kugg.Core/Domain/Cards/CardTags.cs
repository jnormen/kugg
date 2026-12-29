using System.Text.RegularExpressions;

namespace Kugg.Domain.Cards;

/// <summary>What a card is about, such as Security or Payments. A person writes tags, they come with the ticket,
/// or the agent that first reads the request picks them. They only sort cards on the board.</summary>
internal static partial class CardTags
{
    internal const int Limit = 10;
    private const int MaxLength = 40;
    private const int MostChosen = 2;
    private const int MostOffered = 20;

    /// <summary>Tags a person wrote, or null when none were. A name that cannot be used is refused.</summary>
    internal static List<string>? Typed(IEnumerable<string>? names)
    {
        var tags = Distinct((names ?? []).Select(name => name.Trim()));
        if (tags.Count > Limit) throw new InvalidDataException($"A job can have at most {Limit} tags.");
        if (tags.Exists(tag => tag.Length > MaxLength || NotAllowed().IsMatch(tag)))
            throw new InvalidDataException($"A tag is at most {MaxLength} characters: letters, digits, spaces and . _ / : & + # -");
        return tags.Count == 0 ? null : tags;
    }

    /// <summary>Labels from a ticket. Nobody can correct them here, so characters that a tag cannot have are left out.
    /// <paramref name="picked"/> is the label the trigger selects on: every card from it has that one.</summary>
    internal static List<string> Imported(IEnumerable<string?> labels, string? picked) =>
        [.. Distinct(labels.Select(label => NotAllowed().Replace(label ?? "", "").Trim())
            .Where(label => label.Length <= MaxLength && !label.Equals(picked, StringComparison.OrdinalIgnoreCase))).Take(Limit)];

    /// <summary>Tags an agent picked, spelled as the board already spells them, or null when none can be used.</summary>
    internal static List<string>? Chosen(IEnumerable<string>? names, IReadOnlyList<string>? inUse) =>
        Imported(names ?? [], null).Take(MostChosen)
            .Select(tag => inUse?.FirstOrDefault(known => known.Equals(tag, StringComparison.OrdinalIgnoreCase)) ?? tag).ToList()
            is { Count: > 0 } tags ? tags : null;

    /// <summary>The tags of these cards, the most used first, or null when they have none.</summary>
    internal static List<string>? InUse(IEnumerable<Card> cards) =>
        cards.SelectMany(card => card.Tags ?? []).GroupBy(tag => tag, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Take(MostOffered).Select(group => group.Key).ToList() is { Count: > 0 } tags ? tags : null;

    private static List<string> Distinct(IEnumerable<string> names) =>
        [.. names.Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];

    [GeneratedRegex(@"[^\p{L}\p{M}\p{Nd} ._/:&+#-]")]
    private static partial Regex NotAllowed();
}

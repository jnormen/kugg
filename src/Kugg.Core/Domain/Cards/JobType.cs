using Kugg.Features.Boards.Definitions;

namespace Kugg.Domain.Cards;

/// <summary>Resolves the request prefix or the first member's reported type against the saved board.</summary>
public static class JobType
{
    public static string? Parse(string? word) => Parse(word, null);

    internal static string? Parse(string? word, BoardDefinition? board) =>
        word?.Trim() is { Length: > 0 } id ? CardTypeDefinition.Resolve(id, board?.CardTypes) : null;

    /// <summary>Keep the original request when the prefix is unknown or the title is empty.</summary>
    public static (string? Type, string Text) SplitPrefix(string text) => SplitPrefix(text, null);

    internal static (string? Type, string Text) SplitPrefix(string text, BoardDefinition? board)
    {
        var colon = text.IndexOf(':');
        if (colon > 0 && Parse(text[..colon], board) is { } type && text[(colon + 1)..].Trim() is { Length: > 0 } rest)
            return (type, rest);
        return (null, text.Trim());
    }
}

namespace Kugg.Engine;

/// <summary>
/// What kind of work a card is. The type selects its field definition and its colour and icon
/// on the board. Taken from a
/// <c>bug:</c>-style prefix on the request, else from the first agent that writes one to
/// <c>&lt;report&gt;.type</c>.
/// </summary>
public static class JobType
{
    /// <summary>New behaviour a user can see or use.</summary>
    public const string Story = "story";

    /// <summary>Something that should work and doesn't.</summary>
    public const string Bug = "bug";

    /// <summary>A problem that is not a defect: tech debt, performance, security hardening, a gap.</summary>
    public const string Issue = "issue";

    /// <summary>Technical work with no user-visible change: upgrade, refactor, config, docs.</summary>
    public const string Task = "task";

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["story"] = Story, ["feature"] = Story, ["feat"] = Story,
        ["bug"] = Bug, ["fix"] = Bug, ["defect"] = Bug,
        ["issue"] = Issue, ["improvement"] = Issue, ["debt"] = Issue,
        ["task"] = Task, ["chore"] = Task, ["refactor"] = Task,
    };

    /// <summary>The type a word stands for (<c>feature</c> â†’ story, <c>fix</c> â†’ bug, â€¦), or null.</summary>
    public static string? Parse(string? word) =>
        word is not null && Aliases.TryGetValue(word.Trim(), out var type) ? type : null;

    /// <summary>Split <c>"bug: Login crashes"</c> into (bug, "Login crashes"). Text without a known
    /// prefix comes back unchanged with a null type.</summary>
    public static (string? Type, string Text) SplitPrefix(string text)
    {
        var colon = text.IndexOf(':');
        if (colon is > 0 and < 16 && Parse(text[..colon]) is { } type && text[(colon + 1)..].Trim() is { Length: > 0 } rest)
            return (type, rest);
        return (null, text.Trim());
    }
}

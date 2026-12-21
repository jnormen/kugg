namespace Kugg.Features.Boards.Definitions;

/// <summary>How a prompt's placeholders are filled per run.</summary>
public static class BoardRoles
{
    /// <summary>Fill <c>{{key}}</c> placeholders. Unknown placeholders are left as-is so a typo in a
    /// workspace's prompt is visible in the prompt log rather than silently empty.</summary>
    public static string Fill(string template, IReadOnlyDictionary<string, string> values)
    {
        var result = template;
        foreach (var (key, value) in values)
            result = result.Replace("{{" + key + "}}", value, StringComparison.Ordinal);
        return result;
    }
}

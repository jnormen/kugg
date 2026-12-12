namespace Kugg.Boards;

/// <summary>What the prompts of a workspace's agents share: the reviewers a front end adds to the
/// panel, and how a prompt's <c>{{name}}</c> placeholders are filled per run.</summary>
public static class BoardRoles
{
    /// <summary>Added to the review panel when the repo has a front end (Blazor, React, Vue, …).</summary>
    public static readonly IReadOnlyList<string> FrontendReviewers = ["review/ux-review", "review/ui-review"];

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

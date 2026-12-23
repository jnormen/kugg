using System.Text.RegularExpressions;

namespace Kugg.Features.Repositories;

/// <summary>The files Kugg never sends from a computer, whatever a repository's .gitignore says.</summary>
internal static class SecretFiles
{
    /// <summary>Written as lines of an ignore file. Templates without values are meant to be shared.</summary>
    internal static readonly IReadOnlyList<string> Patterns =
    [
        ".env", ".env.*", "!.env.example", "!.env.sample", "!.env.template",
        "*.pem", "*.key", "*.pfx", "*.p12", "*.jks", "*.kdbx", "id_rsa", "id_ed25519", ".netrc", ".aws/", ".ssh/",
    ];

    private static readonly List<(bool Stops, Regex Path)> Rules = [.. Patterns.Select(Rule)];

    /// <summary>True for a file, by its path from the repository's root with forward slashes, that must stay on this computer.</summary>
    internal static bool Matches(string path) => Rules.FindLast(rule => rule.Path.IsMatch(path)) is { Path: not null, Stops: true };

    private static (bool, Regex) Rule(string pattern)
    {
        var name = Regex.Escape(pattern.TrimStart('!').TrimEnd('/')).Replace(@"\*", "[^/]*", StringComparison.Ordinal);
        // A pattern that names a folder covers everything in it.
        return (!pattern.StartsWith('!'), new($"(?:^|/){name}{(pattern.EndsWith('/') ? "/" : "(?:/|$)")}",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking));
    }
}

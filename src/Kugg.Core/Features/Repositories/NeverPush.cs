using System.Text;
using System.Text.RegularExpressions;

namespace Kugg.Features.Repositories;

/// <summary>The files a job never pushes, written like the lines of an ignore file. The last line that
/// matches decides, and <c>!</c> lets a file through.</summary>
public sealed class NeverPush
{
    /// <summary>What a workspace starts with. Templates without values are meant to be shared.</summary>
    public static readonly IReadOnlyList<string> Defaults =
    [
        ".env", ".env.*", "!.env.example", "!.env.sample", "!.env.template",
        "*.pem", "*.key", "*.pfx", "*.p12", "*.jks", "*.kdbx", "id_rsa", "id_ed25519", ".netrc", ".aws/", ".ssh/",
    ];

    private readonly List<(bool Stops, Regex Path)> _rules;

    public NeverPush(IReadOnlyList<string> patterns)
    {
        Check(patterns);
        Patterns = patterns;
        _rules = [.. patterns.Select(Rule)];
    }

    public IReadOnlyList<string> Patterns { get; }

    /// <summary>True for a file, by its path from the repository's root with forward slashes, that must stay on this computer.</summary>
    public bool Matches(string path) => _rules.FindLast(rule => rule.Path.IsMatch(path)) is { Path: not null, Stops: true };

    /// <summary>Reject a line that Git and Kugg could read differently.</summary>
    public static void Check(IEnumerable<string> patterns)
    {
        foreach (var pattern in patterns)
        {
            var body = pattern.StartsWith('!') ? pattern[1..] : pattern;
            if (string.IsNullOrWhiteSpace(body.Trim('/')) || body != body.Trim() || pattern.StartsWith('#') || pattern.Length > 200 ||
                pattern.Any(c => char.IsControl(c) || c is '[' or ']' or '\\'))
                throw new InvalidDataException($"'{pattern}' is not a file pattern. Write one per line, such as .env, *.key or local/.");
        }
    }

    private static (bool, Regex) Rule(string pattern)
    {
        var stops = !pattern.StartsWith('!');
        var body = stops ? pattern : pattern[1..];
        var folder = body.EndsWith('/');
        body = body.TrimEnd('/');
        var anchored = body.Contains('/');
        body = body.TrimStart('/');
        var regex = new StringBuilder(anchored ? "^" : "(?:^|/)");
        for (var i = 0; i < body.Length; i++)
        {
            if (body[i..].StartsWith("**/", StringComparison.Ordinal)) { regex.Append("(?:.*/)?"); i += 2; }
            else if (body[i..].StartsWith("**", StringComparison.Ordinal)) { regex.Append(".*"); i++; }
            else regex.Append(body[i] switch { '*' => "[^/]*", '?' => "[^/]", var c => Regex.Escape(c.ToString()) });
        }
        // A pattern that names a folder covers everything in it.
        regex.Append(folder ? "/" : "(?:/|$)");
        return (stops, new(regex.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking));
    }
}

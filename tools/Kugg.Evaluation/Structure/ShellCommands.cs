using System.Text;
using System.Text.RegularExpressions;

namespace Kugg.Evaluation.Structure;

/// <summary>Recognises code searches and file reads in the shell commands an agent ran. Commands are
/// classified by name, so a script that reads files indirectly is not counted.</summary>
internal static partial class ShellCommands
{
    [GeneratedRegex("""\A(?:\S*/)?(?:ba|z)?sh -l?c (['"])(?<body>.*)\1\z""", RegexOptions.Singleline)]
    private static partial Regex PosixWrapper();

    [GeneratedRegex("""\A"?(?:[^"']*\\)?(?:pwsh|powershell)(?:\.exe)?"? (?:-NoProfile )?-Command (['"]?)(?<body>.*)\1\z""",
        RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex PowerShellWrapper();

    [GeneratedRegex(@"&&|\|\||[;|\n]")]
    private static partial Regex Separator();

    [GeneratedRegex(@"\A\d+(?:,\d+)?p\z")]
    private static partial Regex SedRange();

    private static readonly HashSet<string> Searches = new(["rg", "grep", "egrep", "fgrep", "findstr", "select-string", "sls", "find", "fd"],
        StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Listings = new(["get-childitem", "gci", "ls", "dir"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Readers = new(["cat", "type", "get-content", "gc", "head", "tail", "sed", "nl", "less", "more", "bat"],
        StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ValueOptions = new(["-n", "-c", "-e", "-totalcount", "-tail", "-head", "-first", "-last", "-skip", "-encoding"],
        StringComparer.OrdinalIgnoreCase);

    internal static IEnumerable<string[]> Segments(string command)
    {
        var text = command.Trim();
        var wrapped = PosixWrapper().Match(text);
        if (!wrapped.Success) wrapped = PowerShellWrapper().Match(text);
        if (wrapped.Success) text = wrapped.Groups["body"].Value;
        foreach (var part in Separator().Split(text))
            if (Words(part) is { Length: > 0 } words) yield return words;
    }

    internal static bool IsSearch(string[] words)
    {
        var name = Name(words[0]);
        if (name.Equals("git", StringComparison.OrdinalIgnoreCase)) return words is [_, "grep", ..];
        if (Searches.Contains(name)) return true;
        return Listings.Contains(name) && words.Skip(1).Any(word => word is "-R" or "-r" or "/s" || word.Equals("-Recurse", StringComparison.OrdinalIgnoreCase));
    }

    internal static IEnumerable<string> ReadTargets(string[] words)
    {
        var name = Name(words[0]);
        if (!Readers.Contains(name)) yield break;
        for (var i = 1; i < words.Length; i++)
        {
            var word = words[i];
            if (word.StartsWith('-'))
            {
                if (ValueOptions.Contains(word)) i++;
                continue;
            }
            if (name.Equals("sed", StringComparison.OrdinalIgnoreCase) && SedRange().IsMatch(word)) continue;
            if (word.IndexOfAny(['.', '/', '\\']) >= 0) yield return Normalize(word);
        }
    }

    private static string Name(string word)
    {
        var name = word.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    private static string Normalize(string path)
    {
        var normal = path.Replace('\\', '/');
        return normal.StartsWith("./", StringComparison.Ordinal) ? normal[2..] : normal;
    }

    private static string[] Words(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        char? quote = null;
        foreach (var c in text)
        {
            if (quote != null)
            {
                if (c == quote) quote = null;
                else word.Append(c);
            }
            else if (c is '\'' or '"') quote = c;
            else if (char.IsWhiteSpace(c))
            {
                if (word.Length > 0) words.Add(word.ToString());
                word.Clear();
            }
            else word.Append(c);
        }
        if (word.Length > 0) words.Add(word.ToString());
        return [.. words];
    }
}

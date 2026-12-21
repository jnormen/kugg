using System.Text.RegularExpressions;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.Repositories;

/// <summary>
/// A repository's identity: its <c>origin</c> address without scheme, user, password or <c>.git</c>,
/// in lower case, so that every clone of one repository has the same address on every machine.
/// Azure DevOps over SSH and the old <c>visualstudio.com</c> host are written as the HTTPS address.
/// </summary>
public static partial class RepoAddress
{
    /// <summary>The address of the repository at <paramref name="root"/>: its <c>origin</c>, else its
    /// first remote. Null for a repository without a remote, or a folder that is not one.</summary>
    public static string? Of(string root) => ConfigFile(root) is { } config ? ReadConfig(config) : null;

    internal static string? ReadConfig(string config)
    {
        string? first = null, origin = null, section = null;
        // A dashboard poll can coincide with Git opening or replacing its config on Windows.
        FileStream stream;
        try { stream = AtomicFile.Retry(() => File.Open(config, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); }
        // A checkout can disappear between discovery and the read.
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                section = RemoteSection().Match(line) is { Success: true } m ? m.Groups[1].Value : null;
                continue;
            }
            if (section == null || UrlLine().Match(line) is not { Success: true } url) continue;
            first ??= url.Groups[1].Value;
            if (section == "origin") origin ??= url.Groups[1].Value;
        }
        return (origin ?? first) is { } address ? Normalize(address) : null;
    }

    /// <summary>The address as Kugg compares it, from any form git accepts for a remote.</summary>
    public static string Normalize(string url)
    {
        var text = url.Trim();
        // scp-like SSH: user@host:path
        if (ScpLike().Match(text) is { Success: true } scp) text = $"{scp.Groups[1].Value}/{scp.Groups[2].Value}";
        else
        {
            var scheme = text.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) text = text[(scheme + 3)..];
            var at = text.IndexOf('@');
            var slash = text.IndexOf('/');
            if (at >= 0 && (slash < 0 || at < slash)) text = text[(at + 1)..];
        }
        text = text.TrimEnd('/');
        if (text.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) text = text[..^4];
        var parts = text.Split('/');
        var host = parts[0].Split(':')[0].ToLowerInvariant();
        var path = parts.Skip(1).Where(p => p.Length > 0).ToArray();
        // Azure DevOps over SSH (ssh.dev.azure.com/v3/org/project/repo, vs-ssh.visualstudio.com/v3/…)
        // and on its old host (org.visualstudio.com/project/_git/repo) is the dev.azure.com address.
        if ((host == "ssh.dev.azure.com" || host == "vs-ssh.visualstudio.com") && path.Length == 4 && path[0] == "v3")
            (host, path) = ("dev.azure.com", [path[1], path[2], "_git", path[3]]);
        else if (host.EndsWith(".visualstudio.com", StringComparison.Ordinal))
            (host, path) = ("dev.azure.com", [host.Split('.')[0], .. path]);
        return string.Join('/', path.Prepend(host)).ToLowerInvariant();
    }

    // A runner with no remote advertises its Git root, including Windows paths on a Linux server.
    internal static bool IsCheckoutPath(string value) =>
        Path.IsPathRooted(value) || value is [_, ':', '\\' or '/', ..] || value.StartsWith(@"\\", StringComparison.Ordinal);

    internal static string Identity(string value) => IsCheckoutPath(value) ? value : Normalize(value);

    /// <summary>The organization in an address (<c>dev.azure.com/&lt;org&gt;/…</c>, <c>github.com/&lt;org&gt;/…</c>), or null.</summary>
    public static string? Organization(string? address) => address?.Split('/') is [_, var organization, _, ..] ? organization : null;

    /// <summary>The git config that holds the repository's remotes, also from a worktree.</summary>
    private static string? ConfigFile(string root)
    {
        var dotGit = Path.Combine(root, ".git");
        if (Directory.Exists(dotGit)) return Existing(Path.Combine(dotGit, "config"));
        if (!File.Exists(dotGit)) return null;
        var pointer = File.ReadAllText(dotGit).Trim();
        if (!pointer.StartsWith("gitdir:", StringComparison.Ordinal)) return null;
        var gitDir = Path.GetFullPath(pointer[7..].Trim(), root);
        var common = Path.Combine(gitDir, "commondir");
        return Existing(File.Exists(common)
            ? Path.Combine(Path.GetFullPath(File.ReadAllText(common).Trim(), gitDir), "config")
            : Path.Combine(gitDir, "config"));
    }

    private static string? Existing(string path) => File.Exists(path) ? path : null;

    [GeneratedRegex(@"^\[remote\s+""([^""]+)""\]$")]
    private static partial Regex RemoteSection();

    [GeneratedRegex(@"^url\s*=\s*(.+)$")]
    private static partial Regex UrlLine();

    [GeneratedRegex(@"^(?:[^@/]+@)?([^:/]+):(?!//)(.+)$")]
    private static partial Regex ScpLike();
}

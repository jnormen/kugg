using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Kugg.Infrastructure.Storage;

/// <summary>
/// Where a board keeps its state: the board, the job folders and <c>config.md</c> (see
/// <c>CardStore.Runtime</c>). Each job's git
/// worktree sits outside the repo, under the user's local app data, so a nested checkout can never
/// be picked up by the repo's own build, test discovery or file watchers.
/// </summary>
public sealed partial class BoardRuntime
{
    /// <param name="repoRoot">The checkout the cards here work in.</param>
    /// <param name="home">The folder the board is found through, when it is not the checkout: the board's
    /// workspace decides where its files and cards are, never the workspace of a card's repository.</param>
    public BoardRuntime(string repoRoot, string stateDirectory, string? configPath = null, string? home = null)
        : this(repoRoot, stateDirectory, configPath, home, null, null) { }

    internal BoardRuntime(string repoRoot, string stateDirectory, string? configPath, string? home,
        string? workspaceId, string? key)
    {
        WorkspaceId = workspaceId;
        Root = Path.GetFullPath(repoRoot);
        Home = home == null ? Root : Path.GetFullPath(home);
        StateDirectory = stateDirectory;
        ConfigPath = configPath ?? Path.Combine(StateDirectory, "config.md");
        Board = new BoardStore(BoardStorage.Open(StateDirectory, workspaceId, key));
    }

    public string Root { get; }
    public string Home { get; }
    internal string? WorkspaceId { get; init; }
    public string StateDirectory { get; }
    public BoardStore Board { get; }

    public string ConfigPath { get; }
    // A transferred step owns one board's live files, even when the checkout also
    // belongs to a local board with the same ID.
    internal string? AssignedBoardFolder { get; init; }
    public string JobsDirectory => Path.Combine(StateDirectory, "jobs");

    public string JobDirectory(string jobId) => Path.Combine(JobsDirectory, jobId);

    /// <summary>The next job id: a running number plus a slug of the feature, e.g. <c>003-rate-limiting</c>.</summary>
    public string NextJobId(string feature)
    {
        var highest = Directory.Exists(JobsDirectory)
            ? Directory.EnumerateDirectories(JobsDirectory)
                .Select(d => JobNumber().Match(Path.GetFileName(d)))
                .Where(m => m.Success)
                .Select(m => int.Parse(m.Groups[1].Value))
                .DefaultIfEmpty(0)
                .Max()
            : 0;
        return $"{highest + 1:000}-{Slug(feature)}";
    }

    public static string Slug(string text)
    {
        var words = NonWord().Replace(text.ToLowerInvariant()
                .Replace('å', 'a').Replace('ä', 'a').Replace('ö', 'o'), " ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Take(5);
        var slug = string.Join('-', words);
        return slug.Length == 0 ? "job" : slug[..Math.Min(slug.Length, 40)].TrimEnd('-');
    }

    [GeneratedRegex(@"^(\d+)-")]
    private static partial Regex JobNumber();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonWord();
}


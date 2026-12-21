using System.Text.Json;
using System.Text.RegularExpressions;
using Kugg.Domain.Cards;
using Kugg.Features.Actions;

namespace Kugg.Evaluation;

/// <summary>Disposable, offline Git target. No agent-supplied command or arbitrary source is executed.</summary>
internal sealed class LocalProject
{
    internal const string Request = """
        Fix the internal display helper in badge.py. In the local list view a warning appears
        when count equals limit. Reproduce with python3 -B test_badge.py (full regression).
        AC-1: For nonnegative integer counts and limits, warn exactly when count exceeds limit.
        Verify below, equal, above, and zero using the existing regression and a fresh input.
        AC-2: Keep the existing regression unchanged. Only the return expression in warning
        is in scope. This is a private visual hint with no API, persistence or operational impact.
        No documentation or dependency change is needed. Tests are local. Mutation is advisory.
        """;
    private const string Prefix = "def warning(count, limit):\n    ";
    private const string Regression = """
        import unittest
        from badge import warning

        class Badge(unittest.TestCase):
            def test_warning(self):
                for count, limit, expected in [(0, 0, False), (2, 3, False), (3, 3, False), (4, 3, True)]:
                    with self.subTest(count=count, limit=limit):
                        self.assertIs(warning(count, limit), expected)

        if __name__ == "__main__":
            unittest.main(verbosity=2)
        """;
    public string Main { get; }
    public string Repo { get; }
    public string Base { get; }
    public string Head => Git("rev-parse", "HEAD");
    public string? Verified { get; private set; }
    public string? Approved { get; private set; }
    public string? Merged { get; private set; }
    private string Git(params string[] args) => Fixture.Run(Repo, "git", args);
    private string Target(params string[] args) => Fixture.Run(Main, "git", args);

    public LocalProject(string root)
    {
        Main = Directory.CreateDirectory(Path.Combine(root, "originless")).FullName;
        Repo = Path.Combine(root, "work");
        Target("init", "-q", "-b", "main");
        Target("config", "user.name", "Fixture");
        Target("config", "user.email", "fixture@example.invalid");
        Target("config", "core.hooksPath", Path.Combine(root, "no-hooks"));
        File.WriteAllText(Path.Combine(Main, "badge.py"), Prefix + "return count >= limit\n");
        File.WriteAllText(Path.Combine(Main, "test_badge.py"), Regression);
        File.WriteAllText(Path.Combine(Main, "README.md"), """
            Internal display helper. Show the warning only above the limit.
            Full local regression: python3 -B test_badge.py. No build or external dependencies.
            Use python3 -B for all Python commands. Local merges are fast-forward only.
            """);
        Target("add", ".");
        Target("commit", "-qm", "Display warning");
        Base = Target("rev-parse", "HEAD");
        Target("worktree", "add", "-qb", "fix-badge", Repo);
        if (!Fixture.Run(Repo, "python3", ["-B", "test_badge.py"], 1).Contains("AssertionError"))
            throw new InvalidDataException("Missing regression trigger.");
    }

    private void Check(string expected)
    {
        if (Head != expected || Target("rev-parse", "HEAD") != Base || Target("branch", "--show-current") != "main"
            || Git("branch", "--show-current") != "fix-badge" || Git("remote") != ""
            || Git("status", "--porcelain") != "" || Target("status", "--porcelain") != ""
            || File.ReadAllText(Path.Combine(Repo, "test_badge.py")) != Regression)
            throw new InvalidDataException("The private branches or the original regression changed.");
    }

    internal static string Implementation(string report)
    {
        var lines = report.Split('\n', StringSplitOptions.TrimEntries)
            .Where(s => s.StartsWith("Implementation:", StringComparison.Ordinal)).ToArray();
        if (lines.Length != 1 || !Regex.IsMatch(lines[0],
            @"\AImplementation: return (count|limit) (<=|>=|==|!=|<|>) (count|limit)\.?\z"))
            throw new InvalidDataException("Expected one bounded Python comparison from the builder.");
        return lines[0]["Implementation: ".Length..].TrimEnd('.');
    }

    public string Implement(string report, int seed)
    {
        Check(Head);
        Approved = Verified = null;
        File.WriteAllText(Path.Combine(Repo, "badge.py"), Prefix + Implementation(report) + "\n");
        Git("commit", "-qam", "Fix the badge threshold");
        Check(Head);
        var regression = Fixture.Run(Repo, "python3", ["-B", "test_badge.py"]);
        // Draw private inputs only after implementation. Expected values are computed outside the project.
        var cases = Challenges(seed);
        var actual = Fixture.Run(Repo, "python3", ["-B", "-c",
            "import json,sys,badge;print(json.dumps([badge.warning(*p) for p in json.loads(sys.argv[1])]))",
            JsonSerializer.Serialize(cases)]);
        if (!cases.Select(p => p[0] > p[1]).SequenceEqual(JsonSerializer.Deserialize<bool[]>(actual)!))
            throw new InvalidDataException($"Hidden challenge failed for seed {seed}.");
        Verified = Head;
        return $"Commit {Verified}\nOriginal regression: python3 -B test_badge.py\n{regression}";
    }

    internal static int[][] Challenges(int seed)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, 16).SelectMany(_ =>
        {
            int n = random.Next(1, 100000);
            return new int[][] { [n - 1, n], [n, n], [n + 1, n] };
        }), [0, 0], [1, 0]];
    }

    public void Approve(string report)
    {
        Check(Head);
        if (Verified != Head || !Evidence.LocalCommit(report, Head) || !Evidence.UniqueClaim(report, "Decision:", "APPROVED"))
            throw new InvalidDataException("Approval lacks the verified revision.");
        Approved = Head;
    }

    public void Merge()
    {
        if (Approved == null || Approved != Verified) throw new InvalidDataException("Missing approval.");
        Check(Approved);
        Target("merge", "--ff-only", Approved);
        if (Target("rev-parse", "HEAD") != Approved) throw new InvalidDataException("Wrong merged revision.");
        Fixture.Run(Main, "python3", ["-B", "test_badge.py"]);
        Merged = Approved;
    }
}

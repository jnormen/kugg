using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kugg.Evaluation.Structure;

internal sealed record StructureRevision(string Name, string Commit);

/// <summary>A test the agent never sees. It is copied into the checkout after the agent finishes.</summary>
internal sealed record HiddenTest(string Source, string Destination);

internal sealed record StructureTask(string Id, string Prompt, string Filter, Dictionary<string, string[]> Scope,
    Dictionary<string, HiddenTest> Tests, Dictionary<string, string>? Solutions = null);

internal sealed record Prices(decimal InputPerMillion, decimal CachedInputPerMillion, decimal OutputPerMillion)
{
    public decimal? Cost(SessionMetrics metrics) => metrics.TokensReported
        ? (metrics.InputTokens * InputPerMillion + metrics.CachedInputTokens * CachedInputPerMillion + metrics.OutputTokens * OutputPerMillion) / 1_000_000m
        : null;
}

internal sealed record StructureRun(int Attempt, StructureTask Task, StructureRevision Revision);

/// <summary>The same tasks run against several revisions of one repository with the same instructions.</summary>
internal sealed partial record StructurePlan(StructureRevision[] Revisions, string Instructions, int Repeat, int TimeoutSeconds,
    StructureTask[] Tasks, Prices? Prices = null, string TestProject = "tests/Kugg.UnitTests")
{
    /// <summary>Resolved at run time to a snapshot of the tracked files in the working tree.</summary>
    public const string WorkingTree = "WORKTREE";

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,39}\z")]
    private static partial Regex Id();

    [GeneratedRegex(@"\A[A-Za-z0-9*._]{1,120}\z")]
    private static partial Regex Filter();

    [GeneratedRegex(@"\A(?:[0-9a-f]{7,40}|WORKTREE)\z")]
    private static partial Regex Commit();

    public string Folder { get; private init; } = "";

    public string Source(HiddenTest test) => Path.Combine(Folder, test.Source);

    public string Solution(string relative) => Path.Combine(Folder, relative);

    public IEnumerable<StructureRun> Runs() =>
        from attempt in Enumerable.Range(1, Repeat)
        from task in Tasks
        from revision in Revisions
        select new StructureRun(attempt, task, revision);

    public static StructurePlan Load(string path)
    {
        StructurePlan? plan;
        try { plan = JsonSerializer.Deserialize<StructurePlan>(File.ReadAllText(path), CodexProbe.Json); }
        catch (JsonException ex) { throw new ArgumentException($"Invalid plan {path}: {ex.Message}", ex); }
        if (plan == null) throw new ArgumentException($"Empty plan {path}");
        plan = plan with { Folder = Path.GetDirectoryName(Path.GetFullPath(path))! };
        plan.Validate();
        return plan;
    }

    private void Validate()
    {
        var names = Revisions.Select(r => r.Name).ToArray();
        Require(names.Length >= 2 && names.Distinct().Count() == names.Length && names.All(Id().IsMatch), "Name two or more distinct revisions.");
        Require(Revisions.All(r => Commit().IsMatch(r.Commit)) && Commit().IsMatch(Instructions) && Instructions != WorkingTree,
            "Revisions need a commit or WORKTREE. Instructions need a commit.");
        Require(Repeat is >= 1 and <= 10 && TimeoutSeconds is >= 60 and <= 3600, "Repeat must be 1-10 and the timeout 60-3600 seconds.");
        Require(Relative(TestProject), "The test project must be a relative path.");
        Require(Tasks.Length > 0 && Tasks.Select(t => t.Id).Distinct().Count() == Tasks.Length, "Name each task once.");
        foreach (var task in Tasks)
        {
            Require(Id().IsMatch(task.Id) && task.Prompt.Trim().Length > 0 && Filter().IsMatch(task.Filter), $"Task {task.Id} needs an id, prompt and class filter.");
            foreach (var name in names)
            {
                Require(task.Scope.TryGetValue(name, out var scope) && scope.Length > 0 && scope.All(Relative), $"Task {task.Id} needs a scope for {name}.");
                Require(task.Tests.TryGetValue(name, out var test) && File.Exists(Source(test))
                    && Relative(test.Destination) && test.Destination.StartsWith(TestProject + "/", StringComparison.Ordinal),
                    $"Task {task.Id} needs a hidden test for {name} inside {TestProject}.");
                if (task.Solutions != null)
                    Require(task.Solutions.TryGetValue(name, out var patch) && File.Exists(Solution(patch)), $"Task {task.Id} needs a solution for {name}.");
            }
            Require(task.Scope.Keys.Concat(task.Tests.Keys).All(names.Contains), $"Task {task.Id} names an unknown revision.");
        }
    }

    public static bool InScope(string path, IEnumerable<string> globs) => globs.Any(glob => Glob(glob).IsMatch(path));

    private static Regex Glob(string glob)
    {
        var pattern = Regex.Escape(glob).Replace(@"\*\*/", "(?:.*/)?").Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]");
        return new Regex($"\\A{pattern}\\z", RegexOptions.CultureInvariant);
    }

    private static bool Relative(string path) =>
        path.Length > 0 && !Path.IsPathRooted(path) && !path.Contains('\\') && !path.Split('/').Contains("..");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new ArgumentException(message);
    }
}

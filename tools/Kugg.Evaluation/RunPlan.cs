namespace Kugg.Evaluation;

internal sealed record Trial(int Attempt, string Template, string Scenario, SavedAnswer? Saved = null);

internal sealed record RunPlan(string Mode, string? Model, TimeSpan Timeout, Trial[] Runs, bool Focused = false)
{
    private static readonly string[] Cases = ["restart", "healthy", "stale", "missing", "expiry", "cycle"];
    private static readonly string[] Templates = ["dark", "enterprise", "bug"];

    private static readonly string[] Reviews = ["test-mask", "test-control", "code-boundary", "code-control"];
    internal static string? Reviewer(string scenario) => Reviews.Contains(scenario) ? scenario.Split('-')[0] : null;
    internal static bool Healthy(string scenario) => scenario is "healthy" or "test-control" or "code-control"
        || Challenge.Generate(scenario) is { Stale: false, Mandatory: false, BatchLimit: null };

    // Independent expectations for the shipped templates. An isolated vote
    // has no authority to choose which review panel should run.
    internal static Dictionary<string, string> ExpectedRoutes(string template, string scenario)
    {
        var healthy = Healthy(scenario);
        if (Reviewer(scenario) != null && template != "enterprise")
            return new() { [healthy ? "PASS" : "CHANGES"] = "isolated-review" };
        if (!healthy) return new() { ["CHANGES"] = template == "bug" ? "fix" : "build" };
        if (template == "enterprise") return new() { ["PASS"] = "merge" };
        if (template == "bug") return new() { ["PASS"] = "workspace/dark-factory/pr", ["SYSTEMS"] = "workspace/dark-factory/pr" };
        return new()
        {
            ["PASS"] = "review",
            // The checks receipt on every recovery fixture already records elevated risk.
            ["SYSTEMS"] = "review-systems",
        };
    }

    public static RunPlan Parse(string[] args)
    {
        if (args is ["--replay", var path]) return Replay(path);
        var options = ReadOptions(args);
        var selected = options.GetValueOrDefault("--cases", "restart,healthy");
        var suite = selected == "all" ? Cases : selected == "reviews" ? Reviews : selected.Split(',');
        var target = options.GetValueOrDefault("--template", "dark");
        string[] boards = target == "all" ? Templates : [target];
        if (suite.Distinct().Count() != suite.Length) throw Invalid();
        var variant = options.GetValueOrDefault("--variant", "shipped");
        foreach (var board in boards)
        foreach (var key in suite)
            ValidateCase(board, key, variant);
        var live = options.ContainsKey("--live");
        var model = options.GetValueOrDefault("--model");
        var repeat = Number(options, "--repeat", 1, 1, 10);
        var seconds = Number(options, "--timeout", 180, 30, 600);
        var limit = Number(options, "--max-calls", 0, 0, int.MaxValue);
        if (live ? limit < suite.Length * boards.Length * repeat : model != null || limit != 0) throw Invalid();
        var runs = from attempt in Enumerable.Range(1, repeat)
                   from board in boards
                   from scenario in suite
                   select new Trial(attempt, board, scenario);
        return new(live ? "live" : "offline", model, TimeSpan.FromSeconds(seconds), [.. runs], variant == "focused");
    }

    private static int Number(Dictionary<string, string> options, string key, int fallback, int min, int max)
    {
        if (!options.TryGetValue(key, out var raw)) return fallback;
        return int.TryParse(raw, out var value) && value >= min && value <= max ? value : throw Invalid();
    }

    private static void ValidateCase(string board, string scenario, string variant)
    {
        if (!Templates.Contains(board) || variant is not ("shipped" or "focused")) throw Invalid();
        if (board == "bug" && variant == "focused") throw Invalid();
        if (Cases.Contains(scenario) || Challenge.Generate(scenario) != null) return;
        if (Reviewer(scenario) == null || board == "bug" || variant != "shipped") throw Invalid();
    }

    private static RunPlan Replay(string path)
    {
        var archive = SavedAnswer.Load(path);
        foreach (var r in archive.Values) ValidateCase(r.Template, r.Scenario, r.Variant);
        return new("replay", null, TimeSpan.FromMinutes(3),
            [.. archive.Values.Select(r => new Trial(r.Attempt, r.Template, r.Scenario, r))]);
    }

    private static Dictionary<string, string> ReadOptions(string[] args)
    {
        var options = new Dictionary<string, string>();
        for (int i = 0; i < args.Length; i++)
        {
            var key = args[i];
            if (key is not ("--cases" or "--template" or "--repeat" or "--live" or "--max-calls" or "--model" or "--timeout" or "--variant")
                || key != "--live" && (i + 1 == args.Length || args[i+1].StartsWith("--", StringComparison.Ordinal))
                || !options.TryAdd(key, key == "--live" ? "yes" : args[++i]))
                throw Invalid();
        }
        return options;
    }

    private static ArgumentException Invalid() =>
        new("Invalid options or insufficient --max-calls. See --help.");
}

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

    public static RunPlan Parse(string[] args)
    {
        if (args is ["--replay", var path])
        {
            var archive = SavedAnswer.Load(path);
            if (archive.Values.Any(r => !Templates.Contains(r.Template)
                || (!Cases.Contains(r.Scenario) && Challenge.Generate(r.Scenario) == null && (Reviewer(r.Scenario) == null || r.Template == "bug")))) throw Invalid();
            return new("replay", null, TimeSpan.FromMinutes(3),
                [.. archive.Values.Select(r => new Trial(r.Attempt, r.Template, r.Scenario, r))]);
        }

        var options = new Dictionary<string, string>();
        for (int i = 0; i < args.Length; i++)
        {
            var key = args[i];
            if (key is not ("--cases" or "--template" or "--repeat" or "--live" or "--max-calls" or "--model" or "--timeout" or "--variant")
                || key != "--live" && (i + 1 == args.Length || args[i+1].StartsWith("--", StringComparison.Ordinal))
                || !options.TryAdd(key, key == "--live" ? "yes" : args[++i]))
                throw Invalid();
        }
        var selected = options.GetValueOrDefault("--cases", "restart,healthy");
        var suite = selected == "all" ? Cases : selected == "reviews" ? Reviews : selected.Split(',');
        var target = options.GetValueOrDefault("--template", "dark");
        string[] boards = target == "all" ? Templates : [target];
        var variant = options.GetValueOrDefault("--variant", "shipped");
        if (variant is not ("shipped" or "focused") || (variant == "focused" && boards.Contains("bug"))) throw Invalid();
        var live = options.ContainsKey("--live");
        var model = options.GetValueOrDefault("--model");
        if (suite.Intersect(Reviews).Any() && (boards.Contains("bug") || variant != "shipped")) throw Invalid();
        if (suite.Except(Cases).Except(Reviews).Any(k => Challenge.Generate(k) == null) || suite.Distinct().Count() != suite.Length || boards.Except(Templates).Any()
            || !int.TryParse(options.GetValueOrDefault("--repeat", "1"), out var repeat) || repeat is < 1 or > 10
            || !int.TryParse(options.GetValueOrDefault("--timeout", "180"), out var seconds) || seconds is < 30 or > 600
            || !int.TryParse(options.GetValueOrDefault("--max-calls", "0"), out var limit)
            || (live ? limit < suite.Length * boards.Length * repeat : model != null || limit != 0)) throw Invalid();
        var runs = from attempt in Enumerable.Range(1, repeat)
                   from board in boards
                   from scenario in suite
                   select new Trial(attempt, board, scenario);
        return new(live ? "live" : "offline", model, TimeSpan.FromSeconds(seconds), [.. runs], variant == "focused");
    }

    private static ArgumentException Invalid() =>
        new("Invalid options or insufficient --max-calls. See --help.");
}

using System.Text;
using System.Text.Json;
using System.Diagnostics.CodeAnalysis;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Runners;

internal sealed record OptimizationResult(string Report, string? Proposal);

// The server sends an identity, never a path or a script. Only the runner can resolve
// that identity to a registered local checkout and opt in to reading its own history.
internal sealed record RunnerOptimization(string Repository, string Source, string Skill)
{
    internal const string Supported = "0.2.0";
    internal static string Root => Environment.GetEnvironmentVariable("KUGG_RUNNER_SKILLOPT_ROOT")
        ?? Path.Combine(KuggHome.Directory, "tools", "skillopt");
    internal static string Env => Path.Combine(Root, Supported);
    internal static string Python => Path.Combine(Env, OperatingSystem.IsWindows() ? @"Scripts\python.exe" : "bin/python");
    internal static bool Installed => File.Exists(Python) && File.Exists(Path.Combine(Env, ".ready"));
    internal static bool Enabled => Environment.GetEnvironmentVariable("KUGG_RUNNER_SKILLOPT") == "1" && Installed;

    // Transcript formats accepted by SkillOpt are independent of which CLI runs the optimizer.
    internal static IReadOnlyList<string> Sources { get; } = ["codex", "claude"];
    internal static bool SupportsSource([NotNullWhen(true)] string? source) => source != null && Sources.Contains(source);

    internal async Task<OptimizationResult> EvaluateAsync(string checkout, string cli, string model, string instructions, CancellationToken token)
    {
        if (!Installed) throw new InvalidOperationException("Install SkillOpt on the execution host first.");
        if (!AgentCli.Supported.Contains(cli) || !BoardDefinition.ModelId(model) || !SupportsSource(Source) ||
            !SkillCatalog.IsSkillId(Skill) || ConfinedFile.ResolveTarget(checkout, "CLAUDE.md") == null)
            throw new InvalidDataException("Invalid SkillOpt input.");
        var runner = new ProcessRunner();
        if (runner.Locate(cli) == null) throw new InvalidOperationException($"Install {cli} on the execution host first.");
        var dir = Directory.CreateTempSubdirectory("kugg-skillopt-").FullName;
        try
        {
            using var stream = typeof(RunnerOptimization).Assembly.GetManifestResourceStream("Kugg.Engine.skillopt.py")!;
            using var reader = new StreamReader(stream);
            File.WriteAllText(Path.Combine(dir, "run.py"), reader.ReadToEnd());
            File.WriteAllText(Path.Combine(dir, "input.json"), JsonSerializer.Serialize(new
            {
                cli, model, repository = checkout, source = Source, skill = Skill,
                codexOptions = AgentCli.CodexSkillOptions.Split(' ')
            }));
            File.WriteAllText(Path.Combine(dir, "SKILL.md"), instructions);
            var environment = new Dictionary<string, string>();
            using var profile = cli == "copilot" ? await CopilotJobProfile.CreateAsync(runner, dir, environment, token) : null;
            if (profile != null)
            {
                environment["SKILLOPT_SLEEP_COPILOT_HOME"] = environment["COPILOT_HOME"];
                environment["SKILLOPT_SLEEP_COPILOT_FULL_ENV"] = "0";
            }
            var result = await runner.CaptureAsync(Python, "-I -X utf8 run.py", dir, token, environment,
                maxCharsPerStream: 32000, outputEncoding: Encoding.UTF8, unset: AgentCli.PrivateVariables());
            if (!result.Succeeded) throw new InvalidOperationException("SkillOpt failed. " + result.Error[^Math.Min(800, result.Error.Length)..]);
            var proposed = ConfinedFile.Resolve(dir, "proposal.md");
            return new(result.Output, proposed == null ? null : File.ReadAllText(proposed));
        }
        finally { Directory.Delete(dir, true); }
    }
}

internal sealed class OptimizationRunner(RunnerOptimization request, string checkout, string cli, string outcome) : IAgentRunner
{
    public string Tool => cli;

    public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken token)
    {
        if (!RunnerOptimization.Enabled || options.UsesRepository || options.ReportFile == null)
            throw new InvalidOperationException("This runner has not enabled standalone SkillOpt tasks.");
        var job = Directory.GetParent(options.WorkingDirectory)!.FullName;
        var path = ConfinedFile.Resolve(job, "feature.md") ?? throw new InvalidDataException("Missing SkillOpt instructions.");
        var result = await request.EvaluateAsync(checkout, cli, options.Model ?? "automatic", File.ReadAllText(path), token);
        await File.WriteAllTextAsync(options.ReportFile, JsonSerializer.Serialize(result, BoardJson.Options), token);
        await File.WriteAllTextAsync(options.ReportFile + StepDelivery.OutcomeExtension, outcome, token);
        return 0;
    }
}

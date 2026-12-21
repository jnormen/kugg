using Kugg.Dashboard.Features.Agents;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Actions;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using System.Text.Json;

namespace Kugg.Dashboard.Features.Skills;

/// <summary>Optional Python tool. Never import project code or a user-wide Sleep config into Kugg.</summary>
internal static class SkillOpt
{
    internal const string Supported = RunnerOptimization.Supported;
    private static string Root => RunnerOptimization.Root;
    private static string Env => RunnerOptimization.Env;
    private static string Python => RunnerOptimization.Python;
    private static readonly HttpClient Registry = new() { Timeout = TimeSpan.FromSeconds(4) };
    private static string Cache => Path.Combine(Root, "latest");
    internal static bool Installed => RunnerOptimization.Installed;
    internal static string? Latest
    {
        get
        {
            try { return File.Exists(Cache) && Version.TryParse(File.ReadAllText(Cache).Trim(), out var latest) ? latest.ToString() : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    internal static async Task<string?> CheckAsync(bool force, CancellationToken token)
    {
        if (!Installed) return null;
        try
        {
            if (!force && File.GetLastWriteTimeUtc(Cache) > DateTime.UtcNow.AddDays(-1)) return Latest;
            using var index = JsonDocument.Parse(await Registry.GetStringAsync("https://pypi.org/pypi/skillopt/json", token));
            if (Version.TryParse(index.RootElement.GetProperty("info").GetProperty("version").GetString(), out var version))
            {
                AtomicFile.Write(Cache, version.ToString());
                return version.ToString();
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or UnauthorizedAccessException
            or TaskCanceledException or KeyNotFoundException or InvalidOperationException) { }
        return null;
    }

    internal static async Task InstallAsync(CancellationToken token)
    {
        Directory.CreateDirectory(Root);
        using var hold = File.Open(Path.Combine(Root, ".install"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (Installed) return;
        var runner = new ProcessRunner();
        var python = runner.Locate("python3") ?? runner.Locate("python")
            ?? throw new InvalidOperationException("Install Python 3.10+ with venv and restart Kugg.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        await Run(python, "-I -m venv " + Supported);
        await Run(Python, "-I -m pip --isolated --disable-pip-version-check install --no-input --quiet skillopt==" + Supported);
        await Run(Python, "-I -c \"from skillopt_sleep.cycle import run_sleep_cycle\"");
        AtomicFile.Write(Path.Combine(Env, ".ready"), Supported);
        async Task Run(string executable, string args)
        {
            var result = await runner.CaptureAsync(executable, args, Root, timeout.Token, maxCharsPerStream: 1000, unset: AgentCli.PrivateVariables());
            if (!result.Succeeded) throw new InvalidOperationException("SkillOpt installation failed. " + result.Error);
        }
    }

    internal static SkillEntry Target(WorkspaceInfo ws, AgentSpec spec)
    {
        var repositories = WorkspaceRepos.Of(ws);
        if (spec.Execution == "local")
        {
            if (spec.Repository == null || !Path.IsPathFullyQualified(spec.Repository) ||
                !repositories.Any(r => r.Path == spec.Repository && Directory.Exists(r.Path)) ||
                ConfinedFile.ResolveTarget(spec.Repository, "CLAUDE.md") == null)
                throw new InvalidDataException("Choose a connected repository that is present on the server.");
        }
        else if (spec.Repository == null || RepoAddress.IsCheckoutPath(spec.Repository) ||
            !repositories.Any(r => r.Identity == spec.Repository))
            throw new InvalidDataException("Choose a connected Git repository identity for the runner.");
        return FactoryOptimizer.Skills(ws).FirstOrDefault(s => s.Id == spec.Skill)
            ?? throw new InvalidDataException("Choose an existing workspace or global skill.");
    }

    internal static async Task<AgentResult> RunAsync(SkillEntry target, RunnerOptimization task, AgentSpec spec, CancellationToken token)
    {
        var result = await task.EvaluateAsync(task.Repository, spec.Cli, spec.Model, target.Profile.Body, token);
        return Result(target, result);
    }

    private static AgentResult Result(SkillEntry target, OptimizationResult result) =>
        new(result.Report, result.Proposal is { Length: > 0 } body ? new SkillProposal(target.Id, target.Profile.Body, body) : null);

    internal static AgentResult ReadReport(SkillEntry target, string report)
    {
        var result = JsonSerializer.Deserialize<OptimizationResult>(report, BoardJson.Options);
        if (result?.Report == null) throw new InvalidDataException("Missing SkillOpt report.");
        return Result(target, result);
    }
}

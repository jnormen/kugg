using System.Text;
using System.Text.Json;
using Kugg.Boards;

namespace Kugg.Dashboard;

/// <summary>Optional Python tool. Never import project code or a user-wide Sleep config into Kugg.</summary>
internal static class SkillOpt
{
    internal const string Supported = "0.2.0";
    private static readonly string Root = Path.Combine(KuggHome.Directory, "tools", "skillopt");
    private static readonly string Env = Path.Combine(Root, Supported);
    private static readonly string Python = Path.Combine(Env, OperatingSystem.IsWindows() ? @"Scripts\python.exe" : "bin/python");
    private static readonly HttpClient Registry = new() { Timeout = TimeSpan.FromSeconds(4) };
    private static string Cache => Path.Combine(Root, "latest");
    internal static bool Installed => File.Exists(Python) && File.Exists(Path.Combine(Env, ".ready"));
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
            var result = await runner.CaptureAsync(executable, args, Root, timeout.Token, maxCharsPerStream: 1000);
            if (!result.Succeeded) throw new InvalidOperationException("SkillOpt installation failed. " + result.Error);
        }
    }

    internal static IEnumerable<SkillEntry> Skills(WorkspaceInfo ws) =>
        SkillCatalog.ReadRoot(Workspaces.SkillsFolder(ws), SkillCatalog.WorkspaceScope)
            .Concat(SkillCatalog.ReadRoot(HomeLayout.Skills, SkillCatalog.GlobalScope))
            .DistinctBy(s => s.Id).Where(s => s.HeaderError == null);

    internal static SkillEntry Target(WorkspaceInfo ws, AgentSpec spec)
    {
        if (spec.Repository == null || !Path.IsPathFullyQualified(spec.Repository) ||
            !WorkspaceRepos.Of(ws).Any(r => r.Path == spec.Repository && Directory.Exists(r.Path)) ||
            ConfinedFile.ResolveTarget(spec.Repository, "CLAUDE.md") == null)
            throw new InvalidDataException("Choose a connected repository that is present on the server.");
        return Skills(ws).FirstOrDefault(s => s.Id == spec.Skill)
            ?? throw new InvalidDataException("Choose an existing workspace or global skill.");
    }

    internal static async Task<AgentResult> RunAsync(WorkspaceInfo ws, AgentSpec spec, CancellationToken token)
    {
        if (!Installed) throw new InvalidOperationException("Install SkillOpt in Agents first.");
        var runner = new ProcessRunner();
        if (runner.Locate(spec.Cli) == null) throw new InvalidOperationException("Install " + spec.Cli + " on the server first.");
        var target = Target(ws, spec);
        var dir = Directory.CreateTempSubdirectory("kugg-skillopt-").FullName;
        try
        {
            using var stream = typeof(SkillOpt).Assembly.GetManifestResourceStream("Kugg.Dashboard.skillopt.py")!;
            using var reader = new StreamReader(stream);
            File.WriteAllText(Path.Combine(dir, "run.py"), reader.ReadToEnd());
            File.WriteAllText(Path.Combine(dir, "input.json"), JsonSerializer.Serialize(spec, BoardJson.Options));
            // Omit all permissions and frontmatter. SkillOpt only sees a disposable copy of the instructions.
            File.WriteAllText(Path.Combine(dir, "SKILL.md"), target.Profile.Body);
            var result = await runner.CaptureAsync(Python, "-I -X utf8 run.py", dir, token, maxCharsPerStream: 32000, outputEncoding: Encoding.UTF8);
            if (!result.Succeeded) throw new InvalidOperationException("SkillOpt failed. " + result.Error[^Math.Min(800, result.Error.Length)..]);
            // The run leaves the instructions it proposes beside its report, when it proposes any.
            var proposed = Path.Combine(dir, "proposal.md");
            return new(result.Output, File.Exists(proposed) && File.ReadAllText(proposed) is { Length: > 0 } body
                ? new SkillProposal(target.Id, target.Profile.Body, body) : null);
        }
        finally { Directory.Delete(dir, true); }
    }
}

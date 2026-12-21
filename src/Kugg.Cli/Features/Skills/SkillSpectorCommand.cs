using Kugg.Features.Agents;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Processes;
using Spectre.Console.Cli;

namespace Kugg.Cli.Features.Skills;

public sealed class SkillSpectorSettings : CommandSettings
{
    [CommandArgument(0, "[action]")]
    public string Action { get; init; } = "check";
}

/// <summary>Installation is an explicit host operation, never a request from a dashboard client.</summary>
public sealed class SkillSpectorCommand : AsyncCommand<SkillSpectorSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, SkillSpectorSettings settings, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(6));
            var folder = SkillScanner.EnvironmentFolder;
            if (settings.Action == "check")
            {
                if (SkillScanner.Command(false) is not { } command)
                {
                    Console.WriteLine("SkillSpector is optional. Run kugg skillspector install or set KUGG_SKILLSPECTOR to its absolute path.");
                    return 0;
                }
                await SkillScanner.VerifyAsync(command, Path.GetDirectoryName(command)!, timeout.Token);
                Console.WriteLine($"SkillSpector {SkillScanner.Version} · {command}");
                return 0;
            }
            if (settings.Action is not ("install" or "remove"))
                throw new InvalidOperationException("Use kugg skillspector install, check or remove.");

            Directory.CreateDirectory(SkillScanner.ToolRoot);
            using var hold = File.Open(Path.Combine(SkillScanner.ToolRoot, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var marker = Path.Combine(folder, ".managed");
            if (Directory.Exists(folder) && (new DirectoryInfo(folder).LinkTarget != null || !File.Exists(marker)))
                throw new InvalidOperationException("This directory is not managed by Kugg. Leaving it unchanged.");
            if (settings.Action == "remove")
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
                Console.WriteLine("Kugg’s scanner environment is absent. External installations, skills and scan history are unchanged.");
                return 0;
            }
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KUGG_SKILLSPECTOR")))
                throw new InvalidOperationException("KUGG_SKILLSPECTOR overrides the local installation. Check that setting first.");

            Directory.CreateDirectory(folder);
            File.WriteAllText(marker, SkillScanner.Revision);
            var ready = Path.Combine(folder, ".ready");
            if (!File.Exists(ready))
            {
                Console.WriteLine($"Installing SkillSpector {SkillScanner.Version} with an isolated Python environment…");
                await InstallAsync(folder, timeout.Token);
            }
            await SkillScanner.VerifyAsync(SkillScanner.ManagedCommand, folder, timeout.Token);
            File.WriteAllText(ready, SkillScanner.Revision);
            Console.WriteLine("SkillSpector is ready. Reopen Skills on this host.");
            return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static async Task InstallAsync(string folder, CancellationToken token)
    {
        var runner = new ProcessRunner();
        if (runner.Locate("git") == null) throw new InvalidOperationException("Install Git first.");
        var env = new Dictionary<string, string>
        {
            ["UV_PYTHON_INSTALL_DIR"] = Path.Combine(folder, "python"),
            ["UV_NO_CONFIG"] = "1"
        };
        var uv = runner.Locate("uv");
        if (uv == null)
        {
            var python = runner.Locate("python3") ?? runner.Locate("python")
                ?? throw new InvalidOperationException("Install uv or Python 3.10+ with venv first.");
            await Run(python, "-I -m venv bootstrap");
            await Run(Path.Combine(folder, "bootstrap", OperatingSystem.IsWindows() ? @"Scripts\python.exe" : "bin/python"),
                "-I -m pip --isolated install --disable-pip-version-check uv==0.13.15");
            uv = Path.Combine(folder, "bootstrap", OperatingSystem.IsWindows() ? @"Scripts\uv.exe" : "bin/uv");
        }
        await Run(uv, "venv --python 3.13 env");
        await Run(uv, $"pip install --python env git+https://github.com/NVIDIA/SkillSpector@{SkillScanner.Revision}");

        async Task Run(string executable, string arguments)
        {
            var result = await runner.CaptureAsync(executable, arguments, folder, token, environment: env, maxCharsPerStream: 1600, unset: AgentCli.PrivateVariables());
            if (!result.Succeeded) throw new InvalidOperationException($"Could not install SkillSpector. {result.Error}");
        }
    }
}

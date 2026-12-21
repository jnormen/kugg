using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Features.Mcp;
using Kugg.Cli.Infrastructure.Ui;
using Kugg.Features.Actions;
using Spectre.Console;

namespace Kugg.Cli.Features.Updates;

public sealed partial class KuggUpdater
{
    internal static bool IsGlobalTool => IsGlobalInstallation(AppContext.BaseDirectory, KuggLockedToolReplacer.GlobalToolsRoot);

    internal static bool IsGlobalInstallation(string directory, string toolsRoot)
    {
        var store = Path.Combine(toolsRoot, ".store") + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(directory);
        if (path.StartsWith(store, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return true;
        // macOS resolves /var to /private/var before starting the CLI. Compare the
        // physical store as well, without accepting unrelated --tool-path installs.
        if (OperatingSystem.IsWindows()) return false;
        try
        {
            var resolved = Path.GetPathRoot(store)!;
            foreach (var part in store.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                var folder = new DirectoryInfo(Path.Combine(resolved, part));
                resolved = folder.ResolveLinkTarget(true)?.FullName ?? folder.FullName;
            }
            return path.StartsWith(resolved + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // Updating the CLI can replace its files while this process still has the old resources loaded.
    // Ask the verified new executable for the launcher, never copy the old one over it.
    internal async Task<bool> SyncCompanionsAsync(IAnsiConsole console, Version target, bool checkOnly, CancellationToken token)
    {
        var root = KuggLockedToolReplacer.GlobalToolsRoot;
        var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        DirectoryInfo? download = null;
        var ok = true;
        try
        {
            if (!IsGlobalTool) return true;
            using var lease = await AcquireUpdateLockAsync(root, token);
            if (await FindInstalledVersionAsync(token) != target.ToString())
                throw new InvalidOperationException("The installed CLI changed. Run kugg update again.");

            if (target == CurrentVersion)
            {
                foreach (var skill in FactoryLauncher.Apply(KuggConfig.DefaultHome, checkOnly ? LauncherMode.Check : LauncherMode.Refresh))
                    if (!skill.Ok)
                    {
                        KuggTheme.Warn(console, Markup.Escape(skill.Detail));
                        ok = false;
                    }
            }
            else if (!checkOnly)
            {
                var executable = Path.Combine(root, CommandName + suffix);
                var refresh = await _runner.CaptureAsync(executable, "init --refresh-skills", cancellationToken: token);
                if (!refresh.Succeeded)
                {
                    KuggTheme.Warn(console, Markup.Escape(refresh.Combined));
                    ok = false;
                }
                await PersonalRunner.RefreshActiveRemoteAsync(executable, target, token);
            }

            // The CLI's personal runner ships inside the CLI. Only update a separately installed tool.
            if (!File.Exists(Path.Combine(root, "kugg-runner" + suffix))) return ok;
            const string id = "Kugg.Runner";
            var installed = await FindInstalledVersionAsync(token, id);
            if (!Version.TryParse(installed, out var current))
                throw new InvalidOperationException("Could not verify the installed Kugg.Runner version.");
            if (current == target) return ok;
            KuggTheme.Warn(console, $"Kugg.Runner v{current} differs from CLI v{target}.");
            if (checkOnly || current > target) return false;

            download = Directory.CreateTempSubdirectory("kugg-runner-release-");
            var sources = await PrepareSourceAsync(download.FullName, id, target,
                Environment.GetEnvironmentVariable("KUGG_RUNNER_SHA256"), token);
            var update = await _runner.CaptureAsync("dotnet", $"tool update -g {id} --version {target}{sources}",
                cancellationToken: token, environment: PrivateCache(download.FullName));
            if (!update.Succeeded || await FindInstalledVersionAsync(token, id) != target.ToString())
                throw new InvalidOperationException($"Stop the standalone runner and retry kugg update. {update.Combined}");
            KuggTheme.Success(console, $"Updated Kugg.Runner to v{target}. Restart any running standalone runner.");
            return ok;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException or OperationCanceledException
            or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
        {
            KuggTheme.Warn(console, $"Companion update incomplete. {Markup.Escape(ex.Message)}");
            return false;
        }
        finally
        {
            try { download?.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

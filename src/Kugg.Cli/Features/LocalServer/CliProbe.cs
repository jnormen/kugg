using Kugg.Infrastructure.Processes;

namespace Kugg.Cli.Features.LocalServer;

/// <summary>Locates installed agent CLIs on the process PATH.</summary>
internal static class CliProbe
{
    private static readonly string[] KnownAgentClis = ["claude", "copilot", "codex"];
    private static readonly string[] WindowsExtensions = [".exe", ".cmd", ".bat", ""];
    private static readonly string[] UnixExtensions = [""];

    public static bool IsOnPath(string toolName)
    {
        var pathEnv = ProcessRunner.CurrentPath();
        if (string.IsNullOrEmpty(pathEnv)) return false;

        var extensions = OperatingSystem.IsWindows() ? WindowsExtensions : UnixExtensions;
        var directories = pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return directories.Any(dir => ExistsInDirectory(dir, toolName, extensions));
    }

    public static string? DetectDefaultAgentCli() =>
        KnownAgentClis.FirstOrDefault(IsOnPath);

    private static bool ExistsInDirectory(string directory, string toolName, string[] extensions)
    {
        foreach (var ext in extensions)
        {
            if (File.Exists(Path.Combine(directory, toolName + ext)))
                return true;
        }
        return false;
    }
}

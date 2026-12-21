using Kugg.Infrastructure.Processes;

namespace Kugg.Cli.Features.Updates;

/// <summary>
/// Allows updating the global <c>kugg</c> dotnet tool while it is running on Windows.
/// Windows locks a running executable from deletion, but permits renaming files one by one
/// into a stale folder so a fresh <c>dotnet tool install -g</c> can take its place cleanly.
/// </summary>
public static class KuggLockedToolReplacer
{
    public const string StaleFolderName = ".kugg-cli-backups";

    public static string GlobalToolsRoot =>
        Path.Combine(
            Environment.GetEnvironmentVariable("DOTNET_CLI_HOME") is { Length: > 0 } home
                ? home
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".dotnet", "tools");

    public sealed record MovedTool(IReadOnlyList<(string From, string To)> Moves);

    internal static async Task<ProcessResult> ActivateAsync(string toolsRoot, string installed, Func<Task<ProcessResult>> install)
    {
        // The default Ctrl+C action terminates the process without running finally.
        // Let the installer exit or report an interruption, then finish the swap or roll back.
        static void DeferExit(object? _, ConsoleCancelEventArgs signal) => signal.Cancel = true;
        Console.CancelKeyPress += DeferExit;
        try
        {
            var moved = MoveAside(toolsRoot, KuggUpdater.PackageId, installed, KuggUpdater.CommandName);
            var activated = false;
            try
            {
                var result = await install();
                activated = result.Succeeded;
                return result;
            }
            finally
            {
                if (!activated) Restore(moved);
            }
        }
        finally { Console.CancelKeyPress -= DeferExit; }
    }

    public static MovedTool MoveAside(string toolsRoot, string packageId, string version, string command, string staleFolder = StaleFolderName)
    {
        var target = Path.Combine(toolsRoot, staleFolder, $"{packageId.ToLowerInvariant()}-{version}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(target);

        var moves = new List<(string From, string To)>();
        try
        {
            foreach (var shim in new[] { $"{command}.exe", command })
                MoveFile(Path.Combine(toolsRoot, shim), Path.Combine(target, shim), moves);

            var store = Path.Combine(toolsRoot, ".store", packageId.ToLowerInvariant(), version);
            if (Directory.Exists(store))
            {
                foreach (var file in Directory.EnumerateFiles(store, "*", SearchOption.AllDirectories).ToList())
                    MoveFile(file, Path.Combine(target, "store", Path.GetRelativePath(store, file)), moves);
                Directory.Delete(store, recursive: true);
            }
        }
        catch
        {
            Restore(new MovedTool(moves));
            throw;
        }

        return new MovedTool(moves);
    }

    public static void Restore(MovedTool moved)
    {
        foreach (var (from, to) in moved.Moves.Reverse())
        {
            if (!File.Exists(to)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(from)!);
            File.Move(to, from, overwrite: true);
        }
    }

    public static void CleanUp(string toolsRoot, string staleFolder = StaleFolderName)
    {
        var stale = Path.Combine(toolsRoot, staleFolder);
        if (!Directory.Exists(stale)) return;

        foreach (var entry in Directory.EnumerateDirectories(stale))
        {
            try { Directory.Delete(entry, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void MoveFile(string from, string to, List<(string From, string To)> moves)
    {
        if (!File.Exists(from)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Move(from, to);
        moves.Add((from, to));
    }
}

using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Kugg.Features.Runners;

/// <summary>How a server tells one computer's Kugg folder from another's: the computer's name and the folder's path.</summary>
/// <remarks>Unpushed work, schedules and cleanups belong to this identity. The folder keeps the name it was first
/// used with, because people rename computers and some networks do it for them.</remarks>
internal static class RunnerIdentity
{
    private static readonly Lazy<string?> ThisComputer = new(Fingerprint);

    internal static string Of(string directory) => Of(directory, Environment.MachineName, ThisComputer.Value);

    /// <param name="fingerprint">What stays the same when the computer is renamed, or null when nothing does.</param>
    internal static string Of(string directory, string machine, string? fingerprint)
    {
        var folder = Path.GetFullPath(directory);
        var current = $"{machine}:{folder}";
        if (fingerprint == null || !Directory.Exists(folder)) return current;
        // A copy of the folder on another computer, or elsewhere on this one, is another runner and gets a file of its own.
        var file = Path.Combine(folder, $"runner-identity-{RunnerLimits.RoutingId(fingerprint + "\0" + folder)[..16]}");
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var saved = File.Exists(file) ? File.ReadAllText(file).Trim() : "";
                if (saved.Length == 0) saved = SaveFirst(file, current);
                return saved.EndsWith(":" + folder, StringComparison.Ordinal) && saved.Length > folder.Length + 1 ? saved : current;
            }
            // The server, the runner and the MCP bridge can start together. One of them is writing the name now.
            catch (IOException) when (attempt < 100) { Thread.Sleep(20); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return current; }
        }
    }

    // Everyone who asks at the same time gets the name that the first of them saved.
    private static string SaveFirst(string file, string current)
    {
        using var stream = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var saved = new StreamReader(stream).ReadToEnd().Trim();
        if (saved.Length > 0) return saved;
        stream.Write(System.Text.Encoding.UTF8.GetBytes(current));
        stream.Flush(flushToDisk: true);
        return current;
    }

    private static string? Fingerprint()
    {
        // An image gives all of its containers the same machine ID. Their names are the operator's choice.
        if (Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true" ||
            Environment.GetEnvironmentVariable("KUBERNETES_SERVICE_HOST") != null ||
            File.Exists("/.dockerenv") || File.Exists("/run/.containerenv")) return null;
        try
        {
            var id = OperatingSystem.IsWindows() ? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Cryptography", "MachineGuid", null) as string
                : OperatingSystem.IsMacOS() ? MacHardwareId()
                : File.ReadAllText("/etc/machine-id").Trim();
            return id is { Length: >= 32 } ? id : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    private static string? MacHardwareId()
    {
        var id = new byte[16];
        return HostUuid(id, new long[2]) == 0 && id.Any(part => part != 0) ? Convert.ToHexStringLower(id) : null;
    }

    [DllImport("libc", EntryPoint = "gethostuuid")]
    private static extern int HostUuid(byte[] id, long[] wait);
}

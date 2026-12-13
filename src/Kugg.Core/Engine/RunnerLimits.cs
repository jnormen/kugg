using System.Security.Cryptography;
using System.Text;

namespace Kugg.Engine;

/// <summary>What the server and a runner agree on.</summary>
internal static class RunnerLimits
{
    internal const string LockFileName = "runner.lock";
    internal const string BoardConfigFileName = "config.md";
    internal const string BoardTagName = "kugg.board";

    /// <summary>The longest one request for work is held open.</summary>
    public const int MaxWaitSeconds = 30;

    /// <summary>A Kugg folder as told apart from another machine's with the same path.</summary>
    public static string HomeOf(string directory) => $"{Environment.MachineName}:{Path.GetFullPath(directory)}";

    // A routing hint only. The runner must still match the card at grant time.
    internal const string RunnerHeader = "X-Kugg-Runner";
    internal static string RoutingId(string key) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// <summary>The largest single file a runner hands in: a log beyond it stays on the runner's machine.</summary>
    public const long MaxFileBytes = 8 * 1024 * 1024;
}

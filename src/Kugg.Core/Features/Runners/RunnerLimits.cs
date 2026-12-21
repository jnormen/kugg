using System.Security.Cryptography;
using System.Text;

namespace Kugg.Features.Runners;

/// <summary>What the server and a runner agree on.</summary>
internal static class RunnerLimits
{
    // First versioned take request. Runners must understand step-scoped checkouts.
    internal const int ProtocolVersion = 1;
    internal const string LockFileName = "runner.lock";
    internal const string BoardConfigFileName = "config.md";
    internal const string BoardTagName = "kugg.board";

    /// <summary>The longest one request for work is held open.</summary>
    public const int MaxWaitSeconds = 30;

    // Per-operation timers expire first. Let active uploads use a full default lease.
    internal static readonly TimeSpan ClientTimeout = TimeSpan.FromMinutes(11);

    /// <summary>A Kugg folder as told apart from another machine's with the same path.</summary>
    public static string HomeOf(string directory) => $"{Environment.MachineName}:{Path.GetFullPath(directory)}";

    // A routing hint only. The runner must still match the card at grant time.
    internal const string RunnerHeader = "X-Kugg-Runner";
    internal const string SessionHeader = "X-Kugg-Session";
    internal static string RoutingId(string key) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// <summary>The largest single file a runner hands in: a log beyond it stays on the runner's machine.</summary>
    public const long MaxFileBytes = 8 * 1024 * 1024;

    // Leave room for base64 expansion, JSON escaping, card state and results.
    internal const int MaxBundleBytes = 40 * 1024 * 1024;
    internal const int MaxTransferBytes = 64 * 1024 * 1024;
    internal const int MaxFiles = 16_384;

    internal static int RequestBytes(string action) => action switch
    {
        "prepare" or "report" or "recovery" => MaxTransferBytes,
        "pulse" => 4 * 1024 * 1024,
        _ => 1024 * 1024,
    };
}

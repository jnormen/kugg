using System.Globalization;
using System.Text.Json;
using Kugg.Boards;

namespace Kugg.Cli.Server;

/// <summary>What the standalone <c>kugg</c> CLI remembers in <c>~/.kugg/config.json</c>:
/// the target Kugg server (null = local server on this machine), local port, and preferred agent CLI.</summary>
public sealed record KuggConfig(string? Server = null, int Port = DashboardAddress.DefaultPort, string? DefaultCli = null)
{
    public const int DefaultPort = DashboardAddress.DefaultPort;
    public const string McpPath = "/mcp";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string DefaultHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string DirectoryFor(string home) => Path.Combine(home, ".kugg");

    public static string FilePathFor(string home) => Path.Combine(DirectoryFor(home), "config.json");

    public static KuggConfig Load(string? home = null)
    {
        var path = FilePathFor(home ?? DefaultHome);
        if (!File.Exists(path)) return new();
        try
        {
            var loaded = JsonSerializer.Deserialize<KuggConfig>(File.ReadAllText(path), Json);
            if (loaded is null) return new();
            return loaded.Port is > 0 and < 65536 ? loaded : loaded with { Port = DefaultPort };
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new();
        }
    }

    public static void Save(KuggConfig config, string? home = null)
    {
        var path = FilePathFor(home ?? DefaultHome);
        if (Path.GetDirectoryName(path) is { Length: > 0 } dir)
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(config, Json) + "\n");
    }

    /// <summary>Normalize a server URL with a trailing slash. Rejects anything other than http/https.</summary>
    public static string NormalizeUrl(string address)
    {
        var trimmed = address.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException($"'{address}' is not a valid Kugg server URL. Use http:// or https://.");
        return uri.ToString().TrimEnd('/') + "/";
    }

    // An explicitly configured URL may be a loopback tunnel to another machine.
    internal bool AutoStart(string? serverOverride = null) =>
        string.IsNullOrWhiteSpace(serverOverride) ? string.IsNullOrWhiteSpace(Server)
            : serverOverride.Equals("local", StringComparison.OrdinalIgnoreCase);

    /// <summary>Effective server URL (always ends with '/'). Local mode uses 127.0.0.1 to avoid IPv6 localhost mismatches.</summary>
    public string ResolveServerUrl(string? serverOverride = null, int? portOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(serverOverride))
        {
            if (serverOverride.Equals("local", StringComparison.OrdinalIgnoreCase))
                return LocalUrl(portOverride ?? Port);
            return NormalizeUrl(serverOverride);
        }
        if (!string.IsNullOrWhiteSpace(Server))
            return NormalizeUrl(Server);
        return LocalUrl(portOverride ?? Port);
    }

    public static string LocalUrl(int port)
    {
        if (port is <= 0 or >= 65536)
            throw new InvalidOperationException($"Port {port} must be between 1 and 65535.");
        return $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/";
    }

    /// <summary>True when <paramref name="serverUrl"/> points to this machine (and can be auto-started locally).</summary>
    public static bool IsLocal(string serverUrl) =>
        Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri) && uri.IsLoopback;

    /// <summary>The browser-friendly URL (uses localhost for loopback so links match the dashboard's canonical address).</summary>
    public static string DisplayUrl(string serverUrl)
    {
        if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri) || !uri.IsLoopback)
            return serverUrl.TrimEnd('/');
        var builder = new UriBuilder(uri) { Host = "localhost" };
        return builder.Uri.ToString().TrimEnd('/');
    }

    /// <summary>HTTP MCP endpoint for <paramref name="serverUrl"/>.</summary>
    public static string McpEndpoint(string serverUrl)
    {
        var builder = new UriBuilder(serverUrl);
        if (builder.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            builder.Host = "127.0.0.1";
        return builder.Uri.ToString().TrimEnd('/') + McpPath;
    }
}

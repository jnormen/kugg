using System.Globalization;
using System.Text.Json;
using Kugg.Infrastructure.Home;

namespace Kugg.Cli.Features.LocalServer;

/// <summary>What the standalone <c>kugg</c> CLI remembers in <c>~/.kugg/config.json</c>:
/// the target Kugg server (null = local server on this machine), local port, and preferred agent CLI.</summary>
public sealed record KuggConfig(string? Server = null, int Port = DashboardAddress.DefaultPort, string? DefaultCli = null)
{
    // Remember one remote while using Local. A different address never inherits its permission.
    public sealed record RemoteChoice(string Url, bool Enabled);
    public RemoteChoice? PersonalRunner { get; init; }

    /// <summary>IDs of the agent CLIs the user wants connected. Null until the user has chosen.</summary>
    public IReadOnlyList<string>? McpClients { get; init; }

    internal bool CanAskForRunner => Server is not null &&
        Uri.TryCreate(Server, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        uri.AbsolutePath == "/" && uri.AbsoluteUri == Server;

    internal bool AllowsRunner(string url) => CanAskForRunner && Server == url &&
        PersonalRunner is { Enabled: true } choice && choice.Url == url;

    internal KuggConfig WithRunner(bool enabled)
    {
        if (!CanAskForRunner) throw new InvalidOperationException("Use an HTTPS server address at the root of the host.");
        return this with { PersonalRunner = new(Server!, enabled) };
    }

    public const int DefaultPort = DashboardAddress.DefaultPort;
    public const string McpPath = "/mcp";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string DefaultHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string DirectoryFor(string home) => Path.Combine(home, ".kugg");

    public static string FilePathFor(string home) => Path.Combine(DirectoryFor(home), "config.json");

    /// <summary>The saved settings, or the defaults when nothing is saved. Defaults in place of a damaged file
    /// would switch to the local server, and the next save would replace the user's choices.</summary>
    public static KuggConfig Load(string? home = null)
    {
        var path = FilePathFor(home ?? DefaultHome);
        if (!File.Exists(path)) return new();
        try
        {
            var loaded = JsonSerializer.Deserialize<KuggConfig>(AtomicFile.Retry(() => File.ReadAllText(path), durable: true), Json)
                ?? throw new JsonException("The file holds no settings.");
            return loaded.Port is > 0 and < 65536 ? loaded : loaded with { Port = DefaultPort };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Cannot read the Kugg settings in {path}. Correct the file, or delete it to start over. {ex.Message}", ex);
        }
    }

    public static void Save(KuggConfig config, string? home = null)
    {
        var path = FilePathFor(home ?? DefaultHome);
        if (Path.GetDirectoryName(path) is { Length: > 0 } dir)
            Directory.CreateDirectory(dir);
        AtomicFile.Write(path, JsonSerializer.Serialize(config, Json) + "\n");
    }

    /// <summary>Normalize a server URL with a trailing slash. Rejects anything other than http/https.</summary>
    public static string NormalizeUrl(string address)
    {
        var trimmed = address.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException($"'{address}' is not a valid Kugg server URL. Use http:// or https://.");
        return uri.ToString().TrimEnd('/') + "/";
    }

    internal KuggConfig WithTarget(string target, int? port = null)
    {
        if (target.Equals("local", StringComparison.OrdinalIgnoreCase))
            return this with { Server = null, Port = port ?? Port };
        var address = new Uri(NormalizeUrl(target));
        if (address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
            throw new InvalidOperationException("Use the Kugg server address without credentials, query or fragment.");
        return this with
        {
            Server = address.AbsoluteUri,
            PersonalRunner = PersonalRunner?.Url == address.AbsoluteUri ? PersonalRunner : null
        };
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

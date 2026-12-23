using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kugg.Cli.Features.LocalServer;
using Kugg.Cli.Infrastructure.Client;
using Kugg.Domain.Cards;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;

namespace Kugg.Cli.Features.Mcp;

/// <summary>
/// Stdio JSON-RPC 2.0 ↔ HTTP <c>POST /mcp</c> bridge started by AI clients (<c>kugg mcp</c>).
///
/// Key UX properties:
/// <list type="bullet">
///   <item>Resolves the server URL from <c>~/.kugg/config.json</c> (so <c>kugg connect &lt;url&gt;</c>
///         instantly switches all AI clients between local and remote Kugg servers).</item>
///   <item>When pointing at local Kugg, transparently auto-starts the container and runner on first
///         request and retries discovery once if the local server stopped between calls.</item>
///   <item>Registers the current Git repository in <see cref="RepoRegistry"/> so the local runner
///         can pick up cards immediately without manual repo registration.</item>
///   <item>Never writes anything except JSON-RPC lines to stdout; diagnostics go to stderr.</item>
/// </list>
/// </summary>
public sealed class McpStdioBridge(
    Func<string> resolveServerUrl,
    Func<string, CancellationToken, Task<bool>> ensureLocalServer,
    HttpClient? httpClient = null,
    Func<string, bool>? runnerEnabled = null,
    Func<string, string?>? personalHome = null)
{
    private const int ServerErrorCode = -32000;
    private const string JsonMediaType = "application/json";

    private readonly HttpClient _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(6) };
    private Connection? _active;

    private sealed class Connection(string url)
    {
        public string Url => url;
        public volatile string? SessionId;
        public volatile bool ServerEnsured;
        public bool RunnerEnsured;
    }

    public static McpStdioBridge CreateDefault(string? explicitUrl = null)
    {
        var http = new HttpClient(ServerAccess.Handler()) { Timeout = TimeSpan.FromMinutes(6) };
        return new(
            resolveServerUrl: () => KuggConfig.Load().ResolveServerUrl(explicitUrl),
            ensureLocalServer: async (url, ct) =>
            {
                var repoRoot = await KuggLocalHost.FindGitRootAsync(Environment.CurrentDirectory, ct);
                var result = await KuggLocalHost.EnsureRunningAsync(http, url, repoRoot, cancellationToken: ct, autoStart: KuggConfig.Load().AutoStart(explicitUrl));
                if (!result.Ready && !string.IsNullOrWhiteSpace(result.Error))
                    await Console.Error.WriteLineAsync($"[kugg mcp] {result.Error}".AsMemory(), ct);
                return result.Ready;
            },
            httpClient: http,
            runnerEnabled: url => explicitUrl == null && KuggConfig.Load().AllowsRunner(url),
            personalHome: url => SelectedHome(url, explicitUrl, KuggConfig.Load()));
    }

    internal static string? SelectedHome(string url, string? explicitUrl, KuggConfig config)
    {
        if (config.ResolveServerUrl(explicitUrl) != url) return null;
        if (config.AutoStart(explicitUrl)) return KuggHome.Directory;
        return explicitUrl == null && config.AllowsRunner(url) ? PersonalRunner.RemoteHome(url) : null;
    }

    public async Task<int> RunAsync(TextReader input, TextWriter output, TextWriter error, CancellationToken ct = default)
    {
        // Keep reading control messages while a tool (e.g. wait_card) is streaming.
        // Initialization remains ordered and a slow consumer cannot split a JSON line.
        var calls = new List<Task>();
        using var writing = new SemaphoreSlim(1);
        error = TextWriter.Synchronized(error);
        async Task WriteAsync(string response)
        {
            await writing.WaitAsync(ct);
            try
            {
                await output.WriteLineAsync(response.AsMemory(), ct);
                await output.FlushAsync(ct);
            }
            finally { writing.Release(); }
        }

        try
        {
            while (await ReadLineSafeAsync(input, ct) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var request = RequestInfo(line);
                if (request.Method != "tools/call")
                {
                    await ForwardAsync(line, request, error, WriteAsync, ct);
                    continue;
                }
                foreach (var done in calls.Where(t => t.IsCompleted).ToArray())
                {
                    calls.Remove(done);
                    await done;
                }
                if (calls.Count >= 32)
                    await EmitAllAsync(ErrorResponse(request.Id, "Too many concurrent tool calls."), WriteAsync);
                else
                    calls.Add(ForwardAsync(line, request, error, WriteAsync, ct));
            }
        }
        finally { await Task.WhenAll(calls); }
        return 0;
    }

    internal async Task<IReadOnlyList<string>> ForwardMessageAsync(string rawJson, TextWriter error, CancellationToken ct)
    {
        var collected = new List<string>();
        await ForwardMessageAsync(rawJson, error, resp =>
        {
            collected.Add(resp);
            return Task.CompletedTask;
        }, ct);
        return collected;
    }

    internal Task ForwardMessageAsync(string rawJson, TextWriter error, Func<string, Task> onMessage, CancellationToken ct) =>
        ForwardAsync(rawJson, RequestInfo(rawJson), error, onMessage, ct);

    private async Task ForwardAsync(string rawJson, Request request, TextWriter error, Func<string, Task> onMessage, CancellationToken ct)
    {
        string serverUrl;
        try { serverUrl = resolveServerUrl(); }
        catch (InvalidOperationException ex)
        {
            // Without the saved server there is nowhere to send this. Answer, and keep serving once the file is corrected.
            await error.WriteLineAsync($"[kugg mcp] {ex.Message}".AsMemory(), ct);
            await EmitAllAsync(ErrorResponse(request.Id, ex.Message), onMessage);
            return;
        }
        if (_active?.Url != serverUrl) _active = new Connection(serverUrl);
        var connection = _active;
        var isLocal = KuggConfig.IsLocal(serverUrl);
        var retryable = request.Method is "initialize" or "tools/list" or "ping";
        try
        {
            await EnsureRunnerAsync(connection, error, ct);
            for (var attempt = 0; ; attempt++)
            {
                if (isLocal && !connection.ServerEnsured)
                {
                    connection.ServerEnsured = await ensureLocalServer(serverUrl, ct);
                    if (!connection.ServerEnsured)
                    {
                        await EmitAllAsync(ErrorResponse(request.Id, $"Local Kugg server at {serverUrl} could not be started. Run 'kugg start' to inspect."), onMessage);
                        return;
                    }
                }
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(_http.Timeout);
                    await SendOnceAsync(connection, rawJson, request.Id, request.ResumeHere, error, onMessage, timeout.Token);
                    return;
                }
                catch (HttpRequestException ex) when (retryable && isLocal && attempt == 0)
                {
                    await error.WriteLineAsync($"[kugg mcp] Local server unreachable ({ex.Message}); starting local Kugg server...".AsMemory(), ct);
                    connection.SessionId = null;
                    connection.ServerEnsured = false;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            if (ex is HttpRequestException) connection.ServerEnsured = false;
            await error.WriteLineAsync($"[kugg mcp] Request failed: {ex.Message}".AsMemory(), ct);
            var hint = isLocal ? "Run 'kugg start' to check the local server." : "Check server connectivity or run 'kugg connect local'.";
            if (request.Method == "tools/call") hint += " Check the result before retrying. The call may already have succeeded.";
            await EmitAllAsync(ErrorResponse(request.Id, $"Cannot reach Kugg at {serverUrl}: {ex.Message}. {hint}"), onMessage);
        }
    }

    private async Task EnsureRunnerAsync(Connection connection, TextWriter error, CancellationToken ct)
    {
        var serverUrl = connection.Url;
        if (runnerEnabled?.Invoke(serverUrl) != true) connection.RunnerEnsured = false;
        else if (!connection.RunnerEnsured)
        {
            try
            {
                var root = await KuggLocalHost.FindGitRootAsync(Environment.CurrentDirectory, ct);
                await PersonalRunner.EnsureRemoteAsync(serverUrl, root, ct);
                connection.RunnerEnsured = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // A separate team runner may still be available. Keep MCP usable.
                await error.WriteLineAsync($"[kugg mcp] Personal runner unavailable: {ex.Message}".AsMemory(), ct);
            }
        }

    }

    private async Task SendOnceAsync(
        Connection connection,
        string rawJson,
        JsonNode? requestId,
        bool resumeHere,
        TextWriter error,
        Func<string, Task> onMessage,
        CancellationToken ct)
    {
        var serverUrl = connection.Url;
        using var req = new HttpRequestMessage(HttpMethod.Post, serverUrl.TrimEnd('/') + "/mcp")
        {
            Content = new StringContent(rawJson, Encoding.UTF8, JsonMediaType),
        };
        req.Headers.TryAddWithoutValidation("Accept", $"{JsonMediaType}, text/event-stream");
        if (resumeHere && personalHome?.Invoke(serverUrl) is { } home)
            req.Headers.Add(RunnerLimits.RunnerHeader, RunnerLimits.RoutingId(RunnerLimits.HomeOf(home)));
        if (!string.IsNullOrEmpty(connection.SessionId))
            req.Headers.TryAddWithoutValidation("Mcp-Session-Id", connection.SessionId);

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (resp.Headers.TryGetValues("Mcp-Session-Id", out var ids))
            connection.SessionId = ids.FirstOrDefault() ?? connection.SessionId;

        if (resp.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.NoContent)
            return;

        if (!resp.IsSuccessStatusCode)
        {
            var errBody = await resp.Content.ReadAsStringAsync(ct);
            await error.WriteLineAsync($"[kugg mcp] HTTP {(int)resp.StatusCode} from {serverUrl}/mcp: {errBody}".AsMemory(), ct);
            await EmitAllAsync(ErrorResponse(requestId, $"Kugg server returned HTTP {(int)resp.StatusCode}: {errBody}"), onMessage);
            return;
        }

        if (string.Equals(resp.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            await StreamSseAsync(resp.Content, onMessage, ct);
            return;
        }

        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!string.IsNullOrWhiteSpace(body))
            await EmitAllAsync(SseJsonParser.ExtractJsonLines(body), onMessage);
    }

    private static async Task StreamSseAsync(HttpContent content, Func<string, Task> onMessage, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var eventData = new List<string>();

        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null) break;

            if (line.Length == 0)
            {
                await FlushSseEventAsync(eventData, onMessage);
                continue;
            }

            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                var payload = line[5..];
                eventData.Add(payload.StartsWith(' ') ? payload[1..] : payload);
            }
        }

        await FlushSseEventAsync(eventData, onMessage);
    }

    private static async Task FlushSseEventAsync(List<string> eventData, Func<string, Task> onMessage)
    {
        if (eventData.Count == 0) return;
        var combined = string.Join("\n", eventData).Trim();
        eventData.Clear();
        if (combined.Length > 0 && (combined.StartsWith('{') || combined.StartsWith('[')))
            await onMessage(SseJsonParser.ToSingleLine(combined));
    }

    private static async Task EmitAllAsync(IReadOnlyList<string> messages, Func<string, Task> onMessage)
    {
        foreach (var message in messages)
            await onMessage(message);
    }

    private static async Task<string?> ReadLineSafeAsync(TextReader input, CancellationToken ct)
    {
        try
        {
            return await input.ReadLineAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private static IReadOnlyList<string> ErrorResponse(JsonNode? requestId, string message) =>
        requestId is null ? [] : [BuildErrorJson(requestId, ServerErrorCode, message)];

    private sealed record Request(JsonNode? Id, string? Method, bool ResumeHere);

    private static Request RequestInfo(string rawJson)
    {
        try
        {
            var node = JsonNode.Parse(rawJson) as JsonObject;
            return new(node?["id"]?.DeepClone(), node?["method"]?.ToString(), node?["method"]?.ToString() == "tools/call" &&
                node["params"] is JsonObject args && args["name"]?.ToString() == "resume_card_here");
        }
        catch (JsonException)
        {
            return new(null, null, false);
        }
    }

    private static string BuildErrorJson(JsonNode id, int code, string message)
    {
        var obj = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message,
            },
        };
        return obj.ToJsonString();
    }
}

using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Kugg.Cli.Features.LocalServer;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Repositories;
using Kugg.Infrastructure.Processes;

namespace Kugg.Cli.Infrastructure.Client;

/// <summary>
/// HTTP + stateless MCP JSON-RPC client for any Kugg server (local or remote).
/// Uses <c>/api/boards</c> and <c>/api/file</c> for live state &amp; reports, and <c>POST /mcp</c>
/// for card mutations so local and shared remote servers work identically.
/// </summary>
public sealed class KuggServerClient(HttpClient http, string serverUrl)
{
    private const string JsonMediaType = "application/json";
    private const string BoardArg = "board";
    private const string CardArg = "card";

    private static readonly JsonSerializerOptions Json = new(BoardJson.Options)
    {
        PropertyNameCaseInsensitive = true,
    };

    private long _rpcId;

    public string ServerUrl { get; } = serverUrl.TrimEnd('/') + "/";

    public async Task<KuggInstance?> GetInstanceAsync(CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync(ServerUrl + "api/instance", cancellationToken);
        if (!response.IsSuccessStatusCode) return null;
        return JsonSerializer.Deserialize<KuggInstance>(await response.Content.ReadAsStringAsync(cancellationToken), Json);
    }

    public async Task<BoardsSnapshot> GetBoardsAsync(long? revision = null, CancellationToken cancellationToken = default)
    {
        var query = revision.HasValue ? $"api/boards?revision={revision.Value}" : "api/boards";
        using var response = await http.GetAsync(ServerUrl + query, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        return await JsonSerializer.DeserializeAsync<BoardsSnapshot>(stream, Json, timeout.Token)
            ?? new BoardsSnapshot(DateTimeOffset.Now, [], true, false);
    }

    /// <summary>The never push lists that count for a repository: one for each workspace that has it, or for each
    /// workspace when none does yet.</summary>
    public async Task<IReadOnlyList<NeverPush>> GetNeverPushAsync(string? repository, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync(ServerUrl + "api/workspaces", cancellationToken);
        response.EnsureSuccessStatusCode();
        var all = JsonSerializer.Deserialize<List<WorkspaceFiles>>(await response.Content.ReadAsStringAsync(cancellationToken), Json) ?? [];
        var own = all.Where(workspace => workspace.Repositories?.Any(repo => repo.Identity == repository) == true).ToList();
        if (own.Count == 0) own = all;
        if (own.Find(workspace => workspace.NeverPushProblem != null) is { } broken)
            throw new InvalidDataException($"Cannot read which files {broken.Name} never pushes: {broken.NeverPushProblem}");
        // An older server has no lists of its own.
        return own.Count == 0 ? [new(NeverPush.Defaults)] : [.. own.Select(workspace => new NeverPush([.. workspace.NeverPush ?? NeverPush.Defaults,
            .. workspace.Repositories?.FirstOrDefault(repo => repo.Identity == repository)?.NeverPush ?? []]))];
    }

    private sealed record WorkspaceFiles(string Name, IReadOnlyList<string>? NeverPush, string? NeverPushProblem, IReadOnlyList<RepositoryFiles>? Repositories);
    private sealed record RepositoryFiles(string Identity, IReadOnlyList<string>? NeverPush);

    public async Task<string?> ReadCardFileAsync(string repositoryId, string relativePath, CancellationToken cancellationToken = default)
    {
        var url = $"{ServerUrl}api/file?repo={Uri.EscapeDataString(repositoryId)}&path={Uri.EscapeDataString(relativePath)}";
        using var response = await http.GetAsync(url, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    public async Task<UploadedFile> UploadAttachmentAsync(string name, byte[] content, CancellationToken cancellationToken = default)
    {
        using var response = await SendAttachmentAsync("?name=" + Uri.EscapeDataString(name), content, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed)
            throw new InvalidOperationException("This Kugg server cannot receive files. Update it and try again.");
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(body) ? $"Could not upload {name} ({(int)response.StatusCode})." : body);
        return JsonSerializer.Deserialize<UploadedFile>(body, Json) ?? throw new InvalidOperationException($"Could not upload {name}.");
    }

    public async Task DeleteAttachmentAsync(string id, CancellationToken cancellationToken = default)
    {
        using var response = await SendAttachmentAsync("/delete?id=" + Uri.EscapeDataString(id), [], cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAttachmentAsync(string target, byte[] content, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ServerUrl + "api/workspace/attachment" + target) { Content = new ByteArrayContent(content) };
        // The endpoint is the dashboard's own, which asks where a change comes from.
        request.Headers.Add("Origin", new Uri(ServerUrl).GetLeftPart(UriPartial.Authority));
        request.Headers.Add("X-Kugg-Dashboard", "workspace");
        return await http.SendAsync(request, cancellationToken);
    }

    public Task<CardTurnResult> CreateCardAsync(CreateCardRequest request, CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            [BoardArg] = request.BoardId,
            ["request"] = request.Request,
            ["team"] = request.Team,
        };
        AddIfPresent(args, "cli", request.Cli);
        AddIfPresent(args, "model", request.Model);
        AddIfPresent(args, "reference", request.Reference);
        AddIfPresent(args, "repo", request.Repo);
        AddIfPresent(args, "startedBy", request.StartedBy);
        AddIfPresent(args, "baseBranch", request.BaseBranch);
        if (request.Attachments is { Count: > 0 } files) args["attachments"] = files;
        return CallToolAsync<CardTurnResult>("create_card", args, cancellationToken);
    }

    public Task<CardTurnResult> AnswerCardAsync(AnswerCardRequest request, CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            [BoardArg] = request.BoardId,
            [CardArg] = request.CardId,
            ["answer"] = request.Answer,
            ["rework"] = request.Rework,
        };
        if (request.Visit is > 0) args["visit"] = request.Visit.Value;
        return CallToolAsync<CardTurnResult>("answer_card", args, cancellationToken);
    }

    public Task<CardDetailResult> GetCardAsync(string boardId, string cardId, CancellationToken cancellationToken = default) =>
        CallToolAsync<CardDetailResult>("get_card", new Dictionary<string, object?>
        {
            [BoardArg] = boardId,
            [CardArg] = cardId,
        }, cancellationToken);

    public Task<CardTurnResult> ResumeCardAsync(string boardId, string cardId, CancellationToken cancellationToken = default) =>
        CallToolAsync<CardTurnResult>("resume_card", new Dictionary<string, object?>
        {
            [BoardArg] = boardId,
            [CardArg] = cardId,
        }, cancellationToken);

    public Task<CardTurnResult> StopCardAsync(string boardId, string cardId, bool cancel = false, CancellationToken cancellationToken = default) =>
        CallToolAsync<CardTurnResult>("stop_card", new Dictionary<string, object?>
        {
            [BoardArg] = boardId,
            [CardArg] = cardId,
            ["cancel"] = cancel,
        }, cancellationToken);

    public Task<CardTurnResult> TakeOverCardAsync(TakeOverCardRequest request, CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            [BoardArg] = request.BoardId,
            [CardArg] = request.CardId,
            ["team"] = request.Team,
        };
        AddIfPresent(args, "cli", request.Cli);
        AddIfPresent(args, "model", request.Model);
        AddIfPresent(args, "repo", request.Repo);
        AddIfPresent(args, "startedBy", request.StartedBy);
        AddIfPresent(args, "baseBranch", request.BaseBranch);
        AddIfPresent(args, "queuedAssignment", request.QueuedAssignment);
        AddIfPresent(args, "restartWithoutDraft", request.RestartWithoutDraft);
        return CallToolAsync<CardTurnResult>("take_over_card", args, cancellationToken);
    }

    /// <summary>Invoke a Kugg MCP tool over stateless Streamable HTTP and deserialize its JSON text payload.</summary>
    public async Task<T> CallToolAsync<T>(string toolName, IDictionary<string, object?> arguments, CancellationToken cancellationToken = default)
    {
        var payload = await CallToolRawAsync(toolName, arguments, cancellationToken);
        return JsonSerializer.Deserialize<T>(payload, Json)
            ?? throw new InvalidOperationException($"Kugg tool '{toolName}' returned an empty response.");
    }

    public async Task<string> CallToolRawAsync(string toolName, IDictionary<string, object?> arguments, CancellationToken cancellationToken = default)
    {
        var id = Interlocked.Increment(ref _rpcId);
        var rpc = new
        {
            jsonrpc = "2.0",
            id,
            method = "tools/call",
            @params = new { name = toolName, arguments },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, KuggConfig.McpEndpoint(ServerUrl))
        {
            Content = new StringContent(JsonSerializer.Serialize(rpc, Json), Encoding.UTF8, JsonMediaType),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(JsonMediaType));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var response = await http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Kugg server returned {(int)response.StatusCode}: {body.Trim()}");

        var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
        var messageJson = mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase)
            ? SseJsonParser.ExtractLastSseEvent(body)
            : body;

        return ParseRpcResult(toolName, messageJson);
    }

    /// <summary>Detect Git root, remote URL, current branch and user.name for the given directory.</summary>
    public static async Task<GitContext> DetectGitContextAsync(string directory, CancellationToken cancellationToken = default)
    {
        var root = await KuggLocalHost.FindGitRootAsync(directory, cancellationToken);
        if (root == null) return new(null, null, null, null);

        var runner = new Kugg.Infrastructure.Processes.ProcessRunner();
        var remoteTask = runner.CaptureAsync("git", "remote get-url origin", root, cancellationToken);
        var branchTask = runner.CaptureAsync("git", "branch --show-current", root, cancellationToken);
        var userTask = runner.CaptureAsync("git", "config user.name", root, cancellationToken);

        var remote = await remoteTask;
        var branch = await branchTask;
        var user = await userTask;

        return new(root, TrimOrNull(remote), TrimOrNull(branch), TrimOrNull(user));
    }

    private static string ParseRpcResult(string toolName, string messageJson)
    {
        using var doc = JsonDocument.Parse(messageJson);
        var root = doc.RootElement;
        if (root.TryGetProperty("error", out var error))
        {
            var message = error.TryGetProperty("message", out var msg) ? msg.GetString() : error.GetRawText();
            throw new InvalidOperationException(message ?? $"Kugg tool '{toolName}' failed.");
        }
        if (!root.TryGetProperty("result", out var result))
            throw new InvalidOperationException($"Kugg tool '{toolName}' returned no result.");

        var isError = result.TryGetProperty("isError", out var errFlag) && errFlag.ValueKind == JsonValueKind.True;
        var text = ExtractContentText(result);
        if (isError)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(text) ? $"Kugg tool '{toolName}' failed." : text);
        return text;
    }

    private static string ExtractContentText(JsonElement result)
    {
        if (result.TryGetProperty("structuredContent", out var structured) && structured.ValueKind == JsonValueKind.Object)
            return structured.GetRawText();
        if (!result.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
            return result.GetRawText();

        foreach (var item in content.EnumerateArray())
        {
            if (item.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                return text.GetString() ?? "";
        }
        return result.GetRawText();
    }

    private static void AddIfPresent(Dictionary<string, object?> args, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) args[key] = value;
    }

    private static string? TrimOrNull(Kugg.Infrastructure.Processes.ProcessResult output) =>
        output.Succeeded && !string.IsNullOrWhiteSpace(output.Output) ? output.Output.Trim() : null;
}

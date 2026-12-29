using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kugg.Domain.Cards;
using Kugg.Features.Connections;

namespace Kugg.Dashboard.Features.Connections;

/// <summary>Provider access for interactive previews and explicit local receipts. Fixed hosts, no redirects, no saved credentials or provider response bodies.</summary>
internal sealed class ConnectionPreview(HttpClient http)
{
    internal static readonly ConnectionPreview Local = new(new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 512 * 1024 });

    // Accept a single Cloud tenant name only. The site lookup never receives the pasted path or credentials.
    internal async Task<Guid> CloudIdAsync(string site, CancellationToken token)
    {
        if (!Regex.IsMatch(site, @"\A[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.atlassian\.net\z"))
            throw new InvalidDataException("Use a Jira Cloud site such as example.atlassian.net.");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{site}/_edge/tenant_info");
        using var response = await SendAsync(request, token);
        if (!response.RootElement.TryGetProperty("cloudId", out var value) || !value.TryGetGuid(out var id))
            throw new InvalidDataException("Could not find a Cloud ID. Enter it manually.");
        return id;
    }

    /// <summary>One issue: its ID, and its labels without the one the rule selects on.</summary>
    internal sealed record Issue(string Reference, List<string> Tags);

    internal async Task<Issue[]> ReadAsync(ConnectionDefinition definition, ConnectionRule rule, string method,
        string? clientId, string secret, CancellationToken token)
    {
        definition.Validate();
        rule.Validate(definition);
        var spec = definition.Spec;
        var authorization = await CredentialsAsync(spec, method, clientId, secret, token);
        if (spec.Provider == "jira")
        {
            var query = $"project = {spec.Project}";
            if (rule.Status != null) query += $" AND status = \"{rule.Status}\"";
            if (rule.IssueType != null) query += $" AND issuetype = \"{rule.IssueType}\"";
            if (rule.Label != null) query += $" AND labels = \"{rule.Label}\"";
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"https://api.atlassian.com/ex/jira/{Guid.Parse(spec.CloudId!)}/rest/api/3/search/jql")
            {
                Content = JsonContent.Create(new { jql = query + " ORDER BY updated DESC", maxResults = 10, fields = new[] { "labels" } })
            };
            request.Headers.Authorization = authorization;
            using var response = await SendAsync(request, token);
            return response.RootElement.GetProperty("issues").EnumerateArray().Take(10)
                .Select(i => new Issue(i.GetProperty("key").GetString() ?? throw new JsonException(),
                    CardTags.Imported(Labels(i.TryGetProperty("fields", out var fields) ? fields : default), rule.Label))).ToArray();
        }

        var wiql = "SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project";
        if (rule.Status != null) wiql += $" AND [System.State] = '{rule.Status}'";
        if (rule.IssueType != null) wiql += $" AND [System.WorkItemType] = '{rule.IssueType}'";
        if (rule.Label != null) wiql += $" AND [System.Tags] CONTAINS '{rule.Label}'";
        using var search = new HttpRequestMessage(HttpMethod.Post,
            $"https://dev.azure.com/{spec.Organization}/{Uri.EscapeDataString(spec.Project)}/_apis/wit/wiql?$top=10&api-version=7.1")
        {
            Content = JsonContent.Create(new { query = wiql + " ORDER BY [System.ChangedDate] DESC" })
        };
        search.Headers.Authorization = authorization;
        using var result = await SendAsync(search, token);
        var ids = result.RootElement.GetProperty("workItems").EnumerateArray().Take(10).Select(i => i.GetProperty("id").GetInt32()).ToArray();
        if (ids.Length == 0) return [];

        var tags = await AzureTagsAsync(spec, ids, authorization, token);
        return [.. ids.Select(id => new Issue("#" + id, CardTags.Imported(tags.GetValueOrDefault(id) ?? [], rule.Label)))];
    }

    // A query returns IDs alone, so tags take a second read. It only decorates the matches: when it fails they are used without tags.
    private async Task<Dictionary<int, string[]>> AzureTagsAsync(ConnectionSpec spec, int[] ids, AuthenticationHeaderValue authorization, CancellationToken token)
    {
        using var details = new HttpRequestMessage(HttpMethod.Get,
            $"https://dev.azure.com/{spec.Organization}/{Uri.EscapeDataString(spec.Project)}/_apis/wit/workitems?ids={string.Join(',', ids)}&fields=System.Tags&errorPolicy=omit&api-version=7.1");
        details.Headers.Authorization = authorization;
        try
        {
            using var items = await SendAsync(details, token);
            // A work item that was removed in between comes back as null.
            return items.RootElement.GetProperty("value").EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object)
                .ToDictionary(i => i.GetProperty("id").GetInt32(), i => i.TryGetProperty("fields", out var fields) &&
                    fields.TryGetProperty("System.Tags", out var value) ? value.GetString()?.Split(';') ?? [] : []);
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or TaskCanceledException
            or IOException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return [];
        }
    }

    // Jira lists names. GitHub lists objects with a name.
    private static IEnumerable<string?> Labels(JsonElement issue) =>
        issue.ValueKind == JsonValueKind.Object && issue.TryGetProperty("labels", out var labels) && labels.ValueKind == JsonValueKind.Array
            ? labels.EnumerateArray().Select(l => l.ValueKind == JsonValueKind.Object ? l.GetProperty("name").GetString() : l.GetString()) : [];

    private async Task<AuthenticationHeaderValue> CredentialsAsync(ConnectionSpec spec, string method,
        string? clientId, string secret, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(secret) || secret.Length > 16384 || secret.Any(char.IsControl))
            throw new InvalidDataException("Enter a credential for this request.");
        if (spec.Provider == "jira")
        {
            if (method == "service-account" && !string.IsNullOrWhiteSpace(clientId))
            {
                using var exchange = new HttpRequestMessage(HttpMethod.Post, "https://auth.atlassian.com/oauth/token")
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["grant_type"] = "client_credentials", ["client_id"] = clientId, ["client_secret"] = secret
                    })
                };
                using var grant = await SendAsync(exchange, token);
                secret = grant.RootElement.GetProperty("access_token").GetString() ?? throw new JsonException();
            }
            else if (method != "bearer") throw new InvalidDataException("Enter the Jira service account client ID and secret or an OAuth access token.");
            return new("Bearer", secret);
        }
        return method switch
        {
            "pat" => new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + secret))),
            "bearer" => new("Bearer", secret),
            _ => throw new InvalidDataException("Choose a PAT or Microsoft Entra access token.")
        };
    }

    internal static void ValidateRepository(string repository)
    {
        if (!Regex.IsMatch(repository, @"\A[a-zA-Z0-9_-]+/[a-zA-Z0-9_-][a-zA-Z0-9_.-]*\z") || repository.Length > 150)
            throw new InvalidDataException("Choose a GitHub owner/repository.");
    }

    internal async Task<Issue[]> IssuesAsync(string repository, string secret, CancellationToken token)
    {
        ValidateRepository(repository);
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.github.com/repos/{repository}/issues?state=open&sort=updated&per_page=10");
        request.Headers.UserAgent.ParseAdd("Kugg/1.0");
        if (secret.Length > 0) request.Headers.Authorization = new("Bearer", secret);
        using var result = await SendAsync(request, token);
        return result.RootElement.EnumerateArray().Take(10).Where(i => !i.TryGetProperty("pull_request", out _))
            .Where(i => i.GetProperty("number").GetInt64() > 0)
            .Select(i => new Issue($"https://github.com/{repository}/issues/{i.GetProperty("number").GetInt64()}", CardTags.Imported(Labels(i), null))).ToArray();
    }

    internal async Task<string> CommentAsync(ConnectionSpec? spec, string? repository, string reference, string message,
        string method, string? clientId, string secret, Action reserve, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(secret) || secret.Length > 16384 || secret.Any(char.IsControl))
            throw new InvalidDataException("A provider credential is required.");
        string url, comments;
        object payload;
        Func<JsonElement, bool> matches;
        if (repository != null)
        {
            ValidateRepository(repository);
            var prefix = $"https://github.com/{repository}/issues/";
            if (!reference.StartsWith(prefix, StringComparison.Ordinal) || !Regex.IsMatch(reference[prefix.Length..], @"\A[1-9][0-9]*\z"))
                throw new InvalidDataException("Choose the original GitHub repository.");
            url = $"https://api.github.com/repos/{repository}/issues/{reference[prefix.Length..]}";
            comments = url + "/comments";
            payload = new { body = message };
            matches = item => !item.TryGetProperty("pull_request", out _) && item.GetProperty("html_url").GetString() == reference;
        }
        else if (spec?.Provider == "jira" && Regex.IsMatch(reference, @"\A[A-Za-z][A-Za-z0-9_]*-[1-9][0-9]*\z"))
        {
            var issue = $"https://api.atlassian.com/ex/jira/{Guid.Parse(spec.CloudId!)}/rest/api/3/issue/{reference}";
            url = issue + "?fields=project";
            comments = issue + "/comment";
            var paragraph = new { type = "paragraph", content = new[] { new { type = "text", text = message } } };
            payload = new { body = new { type = "doc", version = 1, content = new[] { paragraph } } };
            matches = item => item.GetProperty("key").GetString() == reference &&
                string.Equals(item.GetProperty("fields").GetProperty("project").GetProperty("key").GetString(), spec.Project, StringComparison.OrdinalIgnoreCase);
        }
        else if (spec?.Provider == "azure-devops" && Regex.IsMatch(reference, @"\A#[1-9][0-9]*\z"))
        {
            var issue = $"https://dev.azure.com/{spec.Organization}/{Uri.EscapeDataString(spec.Project)}/_apis/wit/workItems/{reference[1..]}";
            url = issue + "?fields=System.TeamProject&api-version=7.1";
            comments = issue + "/comments?api-version=7.1-preview.4";
            payload = new { text = message };
            matches = item => "#" + item.GetProperty("id").GetInt32() == reference &&
                item.GetProperty("fields").GetProperty("System.TeamProject").GetString() == spec.Project;
        }
        else throw new InvalidDataException("Unknown source reference.");
        var auth = spec == null ? new AuthenticationHeaderValue("Bearer", secret)
            : await CredentialsAsync(spec, method, clientId, secret, token);
        using var check = new HttpRequestMessage(HttpMethod.Get, url);
        check.Headers.Authorization = auth;
        check.Headers.UserAgent.ParseAdd("Kugg/1.0");
        using var source = await SendAsync(check, token);
        if (!matches(source.RootElement)) throw new InvalidDataException("The issue changed project or identity.");
        var issueId = source.RootElement.GetProperty("id").ToString();
        using var post = new HttpRequestMessage(HttpMethod.Post, comments) { Content = JsonContent.Create(payload) };
        post.Headers.Authorization = auth;
        post.Headers.UserAgent.ParseAdd("Kugg/1.0");
        token.ThrowIfCancellationRequested();
        reserve();
        using var reply = await http.SendAsync(post, token);
        if (!reply.IsSuccessStatusCode)
            throw new InvalidDataException($"Comment returned HTTP {(int)reply.StatusCode}. Check issue access and delivery before retrying.");

        // A successful HTTP exchange alone does not identify a comment on this issue.
        var receipt = JsonElement.Parse(await reply.Content.ReadAsByteArrayAsync(token));
        var id = spec?.Provider == "azure-devops" && receipt.TryGetProperty("commentId", out var commentId)
            ? commentId.ToString() : receipt.GetProperty("id").ToString();
        var sameIssue = spec?.Provider switch
        {
            "jira" => Uri.TryCreate(receipt.GetProperty("self").GetString(), UriKind.Absolute, out var self) &&
                self.AbsolutePath.EndsWith($"/issue/{issueId}/comment/{id}", StringComparison.Ordinal),
            "azure-devops" => receipt.GetProperty("workItemId").ToString() == issueId,
            _ => receipt.GetProperty("issue_url").GetString() == url
        };
        if (!sameIssue || !Regex.IsMatch(id, @"\A[1-9][0-9]{0,19}\z"))
            throw new InvalidDataException("Unconfirmed delivery. Inspect the comment on the original issue.");
        return id;
    }

    private async Task<JsonDocument> SendAsync(HttpRequestMessage message, CancellationToken token)
    {
        message.Headers.Accept.Add(new("application/json"));
        using var response = await http.SendAsync(message, token);
        if (!response.IsSuccessStatusCode)
            throw new InvalidDataException($"Provider returned HTTP {(int)response.StatusCode}. Check project, credential and read access.");
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
    }
}

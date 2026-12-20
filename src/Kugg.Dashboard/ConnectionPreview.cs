using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kugg.Boards;

namespace Kugg.Dashboard;

/// <summary>One user-initiated read. Fixed hosts, no redirects, no saved credentials or provider response bodies.</summary>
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

    internal async Task<string[]> ReadAsync(ConnectionDefinition definition, ConnectionRule rule, string method,
        string? clientId, string secret, CancellationToken token)
    {
        definition.Validate();
        rule.Validate(definition);
        if (string.IsNullOrWhiteSpace(secret) || secret.Length > 16384 || secret.Any(char.IsControl))
            throw new InvalidDataException("Enter a credential for this request.");
        var spec = definition.Spec;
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
            var query = $"project = {spec.Project}";
            if (rule.Status != null) query += $" AND status = \"{rule.Status}\"";
            if (rule.IssueType != null) query += $" AND issuetype = \"{rule.IssueType}\"";
            if (rule.Label != null) query += $" AND labels = \"{rule.Label}\"";
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"https://api.atlassian.com/ex/jira/{Guid.Parse(spec.CloudId!)}/rest/api/3/search/jql")
            {
                Content = JsonContent.Create(new { jql = query + " ORDER BY updated DESC", maxResults = 10, fields = new[] { "key" } })
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            using var response = await SendAsync(request, token);
            return response.RootElement.GetProperty("issues").EnumerateArray().Take(10)
                .Select(i => i.GetProperty("key").GetString() ?? throw new JsonException()).ToArray();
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
        search.Headers.Authorization = method switch
        {
            "pat" => new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + secret))),
            "bearer" => new("Bearer", secret),
            _ => throw new InvalidDataException("Choose a PAT or Microsoft Entra access token.")
        };
        using var result = await SendAsync(search, token);
        return result.RootElement.GetProperty("workItems").EnumerateArray().Take(10)
            .Select(i => "#" + i.GetProperty("id").GetInt32()).ToArray();
    }

    internal async Task<string[]> IssuesAsync(string repository, string secret, CancellationToken token)
    {
        if (!Regex.IsMatch(repository, @"\A[a-zA-Z0-9_-]+/[a-zA-Z0-9_-][a-zA-Z0-9_.-]*\z") || repository.Length > 150)
            throw new InvalidDataException("Choose a GitHub owner/repository.");
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.github.com/repos/{repository}/issues?state=open&sort=updated&per_page=10");
        request.Headers.UserAgent.ParseAdd("Kugg/1.0");
        if (secret.Length > 0) request.Headers.Authorization = new("Bearer", secret);
        using var result = await SendAsync(request, token);
        return result.RootElement.EnumerateArray().Take(10).Where(i => !i.TryGetProperty("pull_request", out _))
            .Select(i => i.GetProperty("number").GetInt64()).Where(n => n > 0)
            .Select(n => $"https://github.com/{repository}/issues/{n}").ToArray();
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

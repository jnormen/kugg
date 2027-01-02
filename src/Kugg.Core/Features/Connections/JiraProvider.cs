using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kugg.Features.Connections;

/// <summary>Jira Cloud through the Atlassian API gateway.</summary>
internal sealed class JiraProvider : IConnectionProvider
{
    public string Id => "jira";

    public IReadOnlyList<SignInMethod> SignInMethods { get; } =
    [
        new("api-token", "API token", "Email", "API token",
            "In your Atlassian account open Security and choose Create API token with scopes. Select Jira and read:jira-work."),
        new("service-account", "OAuth 2.0 · Service account", "Client ID", "Client secret", "Use read:jira-work. The secret is exchanged at auth.atlassian.com."),
        new("bearer", "OAuth access token", null, "Access token", "Use read:jira-work. An access token often expires within an hour.")
    ];

    public void CheckFields(ConnectionSpec spec)
    {
        if (spec.Organization != null) throw new InvalidDataException("Use cloudId for Jira or organization for Azure DevOps.");
    }

    public void Validate(ConnectionSpec spec)
    {
        if (!Guid.TryParseExact(spec.CloudId, "D", out _) || spec.Organization != null)
            throw new InvalidDataException("Enter the Jira Cloud ID as a UUID.");
        if (!Regex.IsMatch(spec.Project ?? "", @"\A[A-Za-z][A-Za-z0-9_]{0,63}\z"))
            throw new InvalidDataException("Enter a Jira project key, for example SD.");
    }

    public async Task<AuthenticationHeaderValue?> SignInAsync(ProviderHttp http, SignIn signIn, CancellationToken token)
    {
        if (signIn.Method == "bearer") return new("Bearer", signIn.Secret);
        if (signIn.Method is not ("api-token" or "service-account") || string.IsNullOrWhiteSpace(signIn.ClientId))
            throw new InvalidDataException("Enter your email and a Jira API token, a service account client ID and secret, or an OAuth access token.");
        if (signIn.Method == "api-token")
            return new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(signIn.ClientId + ":" + signIn.Secret)));
        using var exchange = new HttpRequestMessage(HttpMethod.Post, "https://auth.atlassian.com/oauth/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials", ["client_id"] = signIn.ClientId, ["client_secret"] = signIn.Secret
            })
        };
        using var grant = await http.SendAsync(exchange, token);
        return new("Bearer", grant.RootElement.GetProperty("access_token").GetString() ?? throw new JsonException());
    }

    public async Task<Ticket[]> FindAsync(ProviderHttp http, ConnectionSpec spec, ConnectionRule rule, string? reference, int limit,
        AuthenticationHeaderValue? authorization, CancellationToken token)
    {
        var query = $"project = {spec.Project}";
        if (reference != null)
            query += IsTicket(reference) ? $" AND issuekey = \"{reference}\"" : throw new InvalidDataException("Unknown source reference.");
        if (rule.Status != null) query += $" AND status = \"{rule.Status}\"";
        if (rule.IssueType != null) query += $" AND issuetype = \"{rule.IssueType}\"";
        if (rule.Label != null) query += $" AND labels = \"{rule.Label}\"";
        var tickets = new List<Ticket>();
        string? page = null;
        do
        {
            var body = new Dictionary<string, object>
            {
                ["jql"] = query + " ORDER BY updated DESC", ["maxResults"] = Math.Min(limit - tickets.Count, 50), ["fields"] = new[] { "labels" }
            };
            if (page != null) body["nextPageToken"] = page;
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{Api(spec)}/search/jql") { Content = JsonContent.Create(body) };
            request.Headers.Authorization = authorization;
            using var response = await http.SendAsync(request, token);
            var before = tickets.Count;
            tickets.AddRange(response.RootElement.GetProperty("issues").EnumerateArray().Take(limit - before)
                .Select(issue => new Ticket(issue.GetProperty("key").GetString() ?? throw new JsonException(), Labels(issue))));
            // Jira has reported pages that never end. An empty page or the same token again is the end.
            var next = tickets.Count > before && response.RootElement.TryGetProperty("nextPageToken", out var value) ? value.GetString() : null;
            page = next == page ? null : next;
        } while (page != null && tickets.Count < limit);
        return [.. tickets];
    }

    public TicketComment? Comment(ConnectionSpec spec, string reference, string message)
    {
        if (!IsTicket(reference)) return null;
        var issue = $"{Api(spec)}/issue/{reference}";
        var paragraph = new { type = "paragraph", content = new[] { new { type = "text", text = message } } };
        return new(issue + "?fields=project", issue + "/comment", new { body = new { type = "doc", version = 1, content = new[] { paragraph } } },
            item => item.GetProperty("key").GetString() == reference && string.Equals(
                item.GetProperty("fields").GetProperty("project").GetProperty("key").GetString(), spec.Project, StringComparison.OrdinalIgnoreCase),
            (receipt, ticket) =>
            {
                var id = receipt.GetProperty("id").ToString();
                return Uri.TryCreate(receipt.GetProperty("self").GetString(), UriKind.Absolute, out var self) &&
                    self.AbsolutePath.EndsWith($"/issue/{ticket}/comment/{id}", StringComparison.Ordinal) ? id : null;
            });
    }

    private static string Api(ConnectionSpec spec) => $"https://api.atlassian.com/ex/jira/{Guid.Parse(spec.CloudId!)}/rest/api/3";

    private static bool IsTicket(string reference) => Regex.IsMatch(reference, @"\A[A-Za-z][A-Za-z0-9_]*-[1-9][0-9]*\z");

    private static string?[] Labels(JsonElement issue) =>
        issue.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Object &&
        fields.TryGetProperty("labels", out var labels) && labels.ValueKind == JsonValueKind.Array
            ? [.. labels.EnumerateArray().Select(label => label.GetString())] : [];
}

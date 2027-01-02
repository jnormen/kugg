using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kugg.Features.Connections;

/// <summary>Issues in one GitHub repository, which is the connection's project. Used by <c>kugg receive --github</c>;
/// a saved connection cannot name it yet.</summary>
internal sealed class GitHubProvider : IConnectionProvider
{
    public string Id => "github";

    public IReadOnlyList<SignInMethod> SignInMethods { get; } =
        [new("bearer", "Access token", null, "Access token", "Only a private repository needs one.")];

    public void CheckFields(ConnectionSpec spec)
    {
        if (spec.CloudId != null || spec.Organization != null) throw new InvalidDataException("Choose a GitHub owner/repository.");
    }

    public void Validate(ConnectionSpec spec)
    {
        CheckFields(spec);
        if (!Regex.IsMatch(spec.Project, @"\A[a-zA-Z0-9_-]+/[a-zA-Z0-9_-][a-zA-Z0-9_.-]*\z") || spec.Project.Length > 150)
            throw new InvalidDataException("Choose a GitHub owner/repository.");
    }

    // A reference is a full address, so it names the repository by itself.
    public string Scope(ConnectionSpec spec) => "github";

    // Public repositories can be read without signing in.
    public Task<AuthenticationHeaderValue?> SignInAsync(ProviderHttp http, SignIn signIn, CancellationToken token) =>
        Task.FromResult<AuthenticationHeaderValue?>(signIn.Secret.Length > 0 ? new("Bearer", signIn.Secret) : null);

    public async Task<Ticket[]> FindAsync(ProviderHttp http, ConnectionSpec spec, ConnectionRule rule, string? reference, int limit,
        AuthenticationHeaderValue? authorization, CancellationToken token)
    {
        if (reference != null || rule.Status != null || rule.IssueType != null || rule.Label != null)
            throw new InvalidDataException("GitHub issues cannot be filtered yet.");
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.github.com/repos/{spec.Project}/issues?state=open&sort=updated&per_page={Math.Min(limit, 100)}");
        request.Headers.Authorization = authorization;
        using var result = await http.SendAsync(request, token);
        return [.. result.RootElement.EnumerateArray().Take(limit).Where(issue => !issue.TryGetProperty("pull_request", out _))
            .Where(issue => issue.GetProperty("number").GetInt64() > 0)
            .Select(issue => new Ticket(Address(spec) + issue.GetProperty("number").GetInt64(), Labels(issue)))];
    }

    public TicketComment? Comment(ConnectionSpec spec, string reference, string message)
    {
        var prefix = Address(spec);
        if (!reference.StartsWith(prefix, StringComparison.Ordinal) || !Regex.IsMatch(reference[prefix.Length..], @"\A[1-9][0-9]*\z"))
            throw new InvalidDataException("Choose the original GitHub repository.");
        var issue = $"https://api.github.com/repos/{spec.Project}/issues/{reference[prefix.Length..]}";
        return new(issue, issue + "/comments", new { body = message },
            item => !item.TryGetProperty("pull_request", out _) && item.GetProperty("html_url").GetString() == reference,
            (receipt, _) => receipt.GetProperty("issue_url").GetString() == issue ? receipt.GetProperty("id").ToString() : null);
    }

    private static string Address(ConnectionSpec spec) => $"https://github.com/{spec.Project}/issues/";

    // GitHub lists objects with a name.
    private static string?[] Labels(JsonElement issue) =>
        issue.TryGetProperty("labels", out var labels) && labels.ValueKind == JsonValueKind.Array
            ? [.. labels.EnumerateArray().Select(l => l.ValueKind == JsonValueKind.Object ? l.GetProperty("name").GetString() : l.GetString())] : [];
}

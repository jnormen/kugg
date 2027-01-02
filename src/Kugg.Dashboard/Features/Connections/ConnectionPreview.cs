using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kugg.Domain.Cards;
using Kugg.Features.Connections;

namespace Kugg.Dashboard.Features.Connections;

/// <summary>Provider access for interactive previews and explicit local receipts. Fixed hosts, no redirects, no provider response bodies.
/// What a request looks like belongs to each <see cref="IConnectionProvider"/>.</summary>
internal sealed class ConnectionPreview(HttpClient client)
{
    internal static readonly ConnectionPreview Local = new(new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 512 * 1024 });

    private static readonly GitHubProvider GitHub = new();
    private readonly ProviderHttp _http = new(client);

    // Accept a single Cloud tenant name only. The site lookup never receives the pasted path or credentials.
    internal async Task<Guid> CloudIdAsync(string site, CancellationToken token)
    {
        if (!Regex.IsMatch(site, @"\A[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.atlassian\.net\z"))
            throw new InvalidDataException("Use a Jira Cloud site such as example.atlassian.net.");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{site}/_edge/tenant_info");
        using var response = await _http.SendAsync(request, token);
        if (!response.RootElement.TryGetProperty("cloudId", out var value) || !value.TryGetGuid(out var id))
            throw new InvalidDataException("Could not find a Cloud ID. Enter it manually.");
        return id;
    }

    /// <summary>One issue: its ID, and its labels without the one the rule selects on.</summary>
    internal sealed record Issue(string Reference, List<string> Tags);

    /// <summary>The tickets that match the rule now, or only the one with this <paramref name="reference"/> while it still does.</summary>
    internal async Task<Issue[]> ReadAsync(ConnectionDefinition definition, ConnectionRule rule, string method,
        string? clientId, string secret, CancellationToken token, string? reference = null)
    {
        var provider = Check(definition, rule);
        var signIn = new SignIn(method, clientId, secret);
        if (!signIn.IsUsable) throw new InvalidDataException("Enter a credential for this request.");
        return await FindAsync(provider, definition.Spec, rule, signIn, reference, token);
    }

    /// <summary>Every match, for jobs that Kugg creates by itself. The label must be exact: Azure DevOps also finds longer ones.</summary>
    internal async Task<Issue[]> AllAsync(ConnectionDefinition definition, ConnectionRule rule, SignIn signIn, CancellationToken token)
    {
        var provider = Check(definition, rule);
        var authorization = await provider.SignInAsync(_http, signIn, token);
        var tickets = await provider.FindAsync(_http, definition.Spec, rule, null, Most, authorization, token);
        return [.. tickets.Where(t => rule.Label == null || t.Labels.Any(l => string.Equals(l?.Trim(), rule.Label, StringComparison.OrdinalIgnoreCase)))
            .Select(t => ToIssue(t, rule))];
    }

    internal const int Most = 1000;

    private static IConnectionProvider Check(ConnectionDefinition definition, ConnectionRule rule)
    {
        definition.Validate();
        rule.Validate(definition);
        return ConnectionProviders.Get(definition.Spec.Provider);
    }

    private static Issue ToIssue(Ticket ticket, ConnectionRule rule) => new(ticket.Reference, CardTags.Imported(ticket.Labels, rule.Label));

    internal static IConnectionProvider ProviderOf(ConnectionSpec spec) => spec.Provider == GitHub.Id ? GitHub : ConnectionProviders.Get(spec.Provider);

    internal static ConnectionSpec Repository(string repository)
    {
        var spec = new ConnectionSpec(repository, GitHub.Id, repository);
        GitHub.Validate(spec);
        return spec;
    }

    internal Task<Issue[]> IssuesAsync(string repository, string secret, CancellationToken token) =>
        FindAsync(GitHub, Repository(repository), new(GitHub.Id), new("bearer", null, secret), null, token);

    internal async Task<Issue[]> FindAsync(IConnectionProvider provider, ConnectionSpec spec, ConnectionRule rule, SignIn signIn,
        string? reference, CancellationToken token)
    {
        var authorization = await provider.SignInAsync(_http, signIn, token);
        var tickets = await provider.FindAsync(_http, spec, rule, reference, 10, authorization, token);
        return [.. tickets.Select(ticket => ToIssue(ticket, rule))];
    }

    internal async Task<string> CommentAsync(ConnectionSpec spec, string reference, string message, SignIn signIn, Action reserve, CancellationToken token)
    {
        if (!signIn.IsUsable) throw new InvalidDataException("A provider credential is required.");
        var provider = ProviderOf(spec);
        var target = provider.Comment(spec, reference, message) ?? throw new InvalidDataException("Unknown source reference.");
        var authorization = await provider.SignInAsync(_http, signIn, token);
        using var check = new HttpRequestMessage(HttpMethod.Get, target.Url);
        check.Headers.Authorization = authorization;
        using var source = await _http.SendAsync(check, token);
        if (!target.IsTicket(source.RootElement)) throw new InvalidDataException("The issue changed project or identity.");
        var ticket = source.RootElement.GetProperty("id").ToString();
        using var post = new HttpRequestMessage(HttpMethod.Post, target.Comments) { Content = JsonContent.Create(target.Payload) };
        post.Headers.Authorization = authorization;
        token.ThrowIfCancellationRequested();
        reserve();
        using var reply = await _http.SendRawAsync(post, token);
        if (!reply.IsSuccessStatusCode)
            throw new InvalidDataException($"Comment returned HTTP {(int)reply.StatusCode}. Check issue access and delivery before retrying.");

        // A successful HTTP exchange alone does not identify a comment on this issue.
        var id = target.Confirm(JsonElement.Parse(await reply.Content.ReadAsByteArrayAsync(token)), ticket);
        if (id == null || !Regex.IsMatch(id, @"\A[1-9][0-9]{0,19}\z"))
            throw new InvalidDataException("Unconfirmed delivery. Inspect the comment on the original issue.");
        return id;
    }
}

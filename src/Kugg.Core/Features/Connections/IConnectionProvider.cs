using System.Net.Http.Headers;
using System.Text.Json;

namespace Kugg.Features.Connections;

/// <summary>One ticket as its system names it, with its labels as they are written there.</summary>
internal sealed record Ticket(string Reference, IReadOnlyList<string?> Labels);

/// <summary>One way to sign in, and what the page asks for. <paramref name="Account"/> is null when the secret is enough.</summary>
internal sealed record SignInMethod(string Id, string Label, string? Account, string Secret, string Help);

/// <summary>What the owner gave. <paramref name="ClientId"/> is the account that the method asks for, such as an email address.
/// Kept only when the owner signs in to the connection, in <see cref="CredentialStore"/>.</summary>
internal sealed record SignIn(string Method, string? ClientId, string Secret)
{
    internal bool IsUsable => !string.IsNullOrWhiteSpace(Secret) && Secret.Length <= 16384 && !Secret.Any(char.IsControl);
}

/// <summary>How to comment on one ticket: read <paramref name="Url"/> first to confirm which ticket it is, then post to
/// <paramref name="Comments"/>. <paramref name="Confirm"/> finds the comment ID in the answer, or null when the answer concerns another ticket.</summary>
internal sealed record TicketComment(string Url, string Comments, object Payload,
    Func<JsonElement, bool> IsTicket, Func<JsonElement, string, string?> Confirm);

/// <summary>
/// One kind of system that work can come from. Everything that differs between systems lives here: which settings a
/// connection needs, how to sign in, how to ask for tickets and how to write back. Triggers, boards and cards never
/// know which system it is, or whether Kugg asked for a ticket or was told about it.
/// </summary>
internal interface IConnectionProvider
{
    /// <summary>The <c>provider</c> value in a connection.</summary>
    string Id { get; }

    /// <summary>The ways to sign in, the recommended one first. The page shows these and knows no provider by itself.</summary>
    IReadOnlyList<SignInMethod> SignInMethods { get; }

    /// <summary>Refuses settings that belong to another system. An unfinished connection passes.</summary>
    void CheckFields(ConnectionSpec spec);

    /// <summary>Refuses a connection that cannot be used.</summary>
    void Validate(ConnectionSpec spec);

    /// <summary>Names the source in the key that stops a ticket from becoming two cards. Saved on cards, so it must never change.</summary>
    string Scope(ConnectionSpec spec) =>
        JsonSerializer.Serialize(new[] { spec.Provider, spec.Organization, spec.CloudId, spec.Project });

    Task<AuthenticationHeaderValue?> SignInAsync(ProviderHttp http, SignIn signIn, CancellationToken token);

    /// <summary>
    /// The tickets that match now. With a <paramref name="reference"/> only that ticket, and only while it still matches:
    /// a webhook can be late, repeated or forged, so it only says where to look. At most <paramref name="limit"/>, newest change first.
    /// </summary>
    Task<Ticket[]> FindAsync(ProviderHttp http, ConnectionSpec spec, ConnectionRule rule, string? reference, int limit,
        AuthenticationHeaderValue? authorization, CancellationToken token);

    /// <summary>Null when the reference is not a ticket in this system.</summary>
    TicketComment? Comment(ConnectionSpec spec, string reference, string message);
}

/// <summary>The systems a connection can name. A new one is a class of its own and a line here.</summary>
internal static class ConnectionProviders
{
    private static readonly IConnectionProvider[] All = [new JiraProvider(), new AzureDevOpsProvider()];

    internal static IConnectionProvider Get(string? id) => All.SingleOrDefault(provider => provider.Id == id)
        ?? throw new InvalidDataException("Choose Jira Cloud or Azure DevOps.");
}

/// <summary>Requests to a provider. Answers from it are never quoted in an error.</summary>
internal sealed class ProviderHttp(HttpClient http)
{
    /// <summary>Where a refused request keeps how long the provider asked us to wait.</summary>
    internal const string RetryAfter = "RetryAfter";

    internal Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage message, CancellationToken token)
    {
        message.Headers.UserAgent.ParseAdd("Kugg/1.0");
        return http.SendAsync(message, token);
    }

    internal async Task<JsonDocument> SendAsync(HttpRequestMessage message, CancellationToken token)
    {
        message.Headers.Accept.Add(new("application/json"));
        using var response = await SendRawAsync(message, token);
        if (!response.IsSuccessStatusCode)
        {
            var error = new InvalidDataException($"Provider returned HTTP {(int)response.StatusCode}. Check project, credential and read access.");
            if (response.Headers.RetryAfter is { } wait)
                error.Data[RetryAfter] = wait.Delta ?? wait.Date - DateTimeOffset.UtcNow;
            throw error;
        }
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
    }
}

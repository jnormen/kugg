using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kugg.Features.Connections;

/// <summary>Work items in Azure DevOps Services.</summary>
internal sealed class AzureDevOpsProvider : IConnectionProvider
{
    public string Id => "azure-devops";

    public IReadOnlyList<SignInMethod> SignInMethods { get; } =
    [
        new("pat", "Personal access token (PAT)", null, "Personal access token", "Scope the token to this organization with Work Items (Read)."),
        new("bearer", "Microsoft Entra access token", null, "Access token", "Use Work Items (Read). An access token often expires within an hour.")
    ];

    public void CheckFields(ConnectionSpec spec)
    {
        if (spec.CloudId != null) throw new InvalidDataException("Use cloudId for Jira or organization for Azure DevOps.");
    }

    public void Validate(ConnectionSpec spec)
    {
        if (!Regex.IsMatch(spec.Organization ?? "", @"\A[a-zA-Z0-9][a-zA-Z0-9-]{0,49}\z") || spec.CloudId != null)
            throw new InvalidDataException("Enter the Azure DevOps organization name, without the URL.");
        if (!Regex.IsMatch(spec.Project ?? "", @"\A[\p{L}\p{N}_-][\p{L}\p{N} _.-]{0,63}\z") || spec.Project!.TrimEnd(' ', '.') != spec.Project)
            throw new InvalidDataException("Enter the Azure DevOps project name.");
    }

    public Task<AuthenticationHeaderValue?> SignInAsync(ProviderHttp http, SignIn signIn, CancellationToken token) =>
        Task.FromResult<AuthenticationHeaderValue?>(signIn.Method switch
        {
            "pat" => new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + signIn.Secret))),
            "bearer" => new("Bearer", signIn.Secret),
            _ => throw new InvalidDataException("Choose a PAT or Microsoft Entra access token.")
        });

    public async Task<Ticket[]> FindAsync(ProviderHttp http, ConnectionSpec spec, ConnectionRule rule, string? reference, int limit,
        AuthenticationHeaderValue? authorization, CancellationToken token)
    {
        var query = "SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project";
        if (reference != null)
            query += IsTicket(reference) ? $" AND [System.Id] = {reference[1..]}" : throw new InvalidDataException("Unknown source reference.");
        if (rule.Status != null) query += $" AND [System.State] = '{rule.Status}'";
        if (rule.IssueType != null) query += $" AND [System.WorkItemType] = '{rule.IssueType}'";
        if (rule.Label != null) query += $" AND [System.Tags] CONTAINS '{rule.Label}'";
        using var search = new HttpRequestMessage(HttpMethod.Post, $"{Api(spec)}/wiql?$top={limit}&api-version=7.1")
        {
            Content = JsonContent.Create(new { query = query + " ORDER BY [System.ChangedDate] DESC" })
        };
        search.Headers.Authorization = authorization;
        using var result = await http.SendAsync(search, token);
        var ids = result.RootElement.GetProperty("workItems").EnumerateArray().Take(limit).Select(item => item.GetProperty("id").GetInt32()).ToArray();
        var tags = new Dictionary<int, string[]>();
        // One read takes at most 200 work items.
        foreach (var chunk in ids.Chunk(200))
            foreach (var (id, values) in await TagsAsync(http, spec, chunk, authorization, token)) tags[id] = values;
        return [.. ids.Select(id => new Ticket("#" + id, tags.GetValueOrDefault(id) ?? []))];
    }

    public TicketComment? Comment(ConnectionSpec spec, string reference, string message)
    {
        if (!IsTicket(reference)) return null;
        var item = $"{Api(spec)}/workItems/{reference[1..]}";
        return new(item + "?fields=System.TeamProject&api-version=7.1", item + "/comments?api-version=7.1-preview.4", new { text = message },
            found => "#" + found.GetProperty("id").GetInt32() == reference &&
                found.GetProperty("fields").GetProperty("System.TeamProject").GetString() == spec.Project,
            (receipt, ticket) => receipt.GetProperty("workItemId").ToString() != ticket ? null
                : (receipt.TryGetProperty("commentId", out var id) ? id : receipt.GetProperty("id")).ToString());
    }

    // A query returns IDs alone, so tags take a second read. It only decorates the matches: when it fails they are used without tags.
    private static async Task<Dictionary<int, string[]>> TagsAsync(ProviderHttp http, ConnectionSpec spec, int[] ids,
        AuthenticationHeaderValue? authorization, CancellationToken token)
    {
        using var details = new HttpRequestMessage(HttpMethod.Get,
            $"{Api(spec)}/workitems?ids={string.Join(',', ids)}&fields=System.Tags&errorPolicy=omit&api-version=7.1");
        details.Headers.Authorization = authorization;
        try
        {
            using var items = await http.SendAsync(details, token);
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

    private static string Api(ConnectionSpec spec) => $"https://dev.azure.com/{spec.Organization}/{Uri.EscapeDataString(spec.Project)}/_apis/wit";

    private static bool IsTicket(string reference) => Regex.IsMatch(reference, @"\A#[1-9][0-9]{0,9}\z");
}

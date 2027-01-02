using System.Net;
using System.Text;
using System.Text.Json;
using Kugg.Dashboard.Features.Connections;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Connections;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.UnitTests.Features.Connections;

public sealed class ConnectionTests
{
    private const string CloudId = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
    private static readonly ConnectionDefinition Jira = new("Connection", "store", new("Store", "jira", "SD", CloudId));
    private static readonly ConnectionDefinition Azure = new("Connection", "dev", new("Dev", "azure-devops", "Store Dev", Organization:"retail"));

    [Fact]
    public void OldRepositoryHintsSurviveEditsButNeverReachPreviewsOrNewTriggers()
    {
        var folder = Directory.CreateTempSubdirectory("trigger-compatibility-");
        try
        {
            var ws = new WorkspaceInfo("other", "Other", folder.FullName);
            var file = Path.Combine(ws.Folder, "existing.yml");
            const string legacy = """
                kind: Trigger
                id: orders
                spec:
                  name: Orders
                  connection: store
                  type: polling
                  interval: 5m
                  repository: old-target
                """;
            File.WriteAllText(file, WorkspaceResources.Join(["kind: Workspace\nname: Other\nboards: []", ConnectionDefinition.Writer.Serialize(Jira), legacy]));
            WorkspaceDocuments.LoadLocal(ws);
            var store = ConnectionStore.Read(ws);
            var saved = Assert.Single(store.Triggers);
            Assert.Null(saved.Definition.Spec.PreviewRule().Repository);
            Assert.DoesNotContain("old-target", JsonSerializer.Serialize(saved));
            Assert.Throws<InvalidDataException>(() => store.SaveTrigger(saved.Definition with { Id = "clone" }, null));
            store.SaveTrigger(new("Trigger", "orders", new("New orders", "issue-matched", "store", "10m")), saved.Revision);
            Assert.Contains("repository: old-target", File.ReadAllText(file));
            var edited = Assert.Single(ConnectionStore.Read(ws).Triggers);
            Assert.Equal("10m", edited.Definition.Spec.Interval);
            Assert.Null(edited.Definition.Spec.PreviewRule().Repository);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void StandaloneTriggersArePortableAndEditsProtectSharedDocuments()
    {
        var folder = Directory.CreateTempSubdirectory("triggers-");
        try
        {
            var ws = new WorkspaceInfo("other", "Other", folder.FullName);
            var file = Path.Combine(ws.Folder, "anything.YML");
            var workspace = "kind: Workspace\nname: Other\nboards: []\n# Keep this line\n---\n" + ConnectionDefinition.Writer.Serialize(Jira);
            var trigger = new TriggerDefinition("Trigger", "store", new("Store bugs", "issue-matched", "store", "5m", new("New", "pos", "Bug")));
            var yaml = ConnectionDefinition.Writer.Serialize(trigger);
            File.WriteAllText(file, workspace + "---\n" + yaml);
            WorkspaceDocuments.LoadLocal(ws);
            var store = ConnectionStore.Read(ws);
            var saved = Assert.Single(store.Triggers);
            Assert.Equal(trigger, saved.Definition);
            Assert.Throws<InvalidOperationException>(() => store.Disconnect(Assert.Single(store.Items)));
            Assert.Throws<InvalidOperationException>(() => store.SaveTrigger(trigger, null));
            Assert.Throws<InvalidDataException>(() => TriggerDefinition.Parse(yaml + "  secret: rejected\n"));
            Assert.Throws<InvalidDataException>(() => TriggerDefinition.Parse(yaml + "  interval: 1h\n", draft: true));
            Assert.Throws<InvalidDataException>(() => TriggerDefinition.Parse(yaml + "---\n" + yaml));
            var changed = trigger with { Spec = trigger.Spec with { Interval = "1h" } };
            store.SaveTrigger(changed, saved.Revision);
            Assert.Throws<InvalidOperationException>(() => store.DeleteTrigger(saved));
            store = ConnectionStore.Read(ws);
            Assert.Throws<InvalidOperationException>(() => store.GetTrigger(trigger.Id, saved.Revision));
            Assert.Equal(changed, Assert.Single(store.Triggers).Definition);
            store.DeleteTrigger(Assert.Single(store.Triggers));
            Assert.StartsWith(workspace, File.ReadAllText(file));
            Assert.Empty(ConnectionStore.Read(ws).Triggers);
            WorkspaceDocuments.LoadLocal(ws);
            File.WriteAllText(file, workspace + "---\n" + yaml + "---\n" + yaml);
            Assert.Throws<InvalidDataException>(() => WorkspaceDocuments.LoadLocal(ws));
            File.WriteAllText(file, workspace + "---\n" + yaml.Replace("connection: store", "connection: missing"));
            Assert.Throws<InvalidDataException>(() => WorkspaceDocuments.LoadLocal(ws));
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("0m", "Bug")]
    [InlineData("5s", "Bug")]
    [InlineData("1h", "Bug' OR")]
    public void InvalidPollingSettingsCannotBeSaved(string interval, string issueType)
    {
        var rule = new TriggerDefinition("Trigger", "bugs", new("Bugs", "issue-matched", "store", interval, new(IssueType: issueType)));
        Assert.Throws<InvalidDataException>(() => rule.Validate([Jira]));
    }

    [Fact]
    public void MixedWorkspaceRetainsOtherDocumentsAndRejectsStaleEdits()
    {
        var folder = Directory.CreateTempSubdirectory("connections-");
        try
        {
            var ws = new WorkspaceInfo("other", "Other", folder.FullName);
            var file = Path.Combine(ws.Folder, "custom.YML");
            const string workspace = "kind: Workspace\nname: Other\nboards: []\n# Keep this line\n";
            File.WriteAllText(file, workspace + "---\n" + ConnectionDefinition.Writer.Serialize(Jira));
            WorkspaceDocuments.LoadLocal(ws);
            var store = ConnectionStore.Read(ws);
            var saved = Assert.Single(store.Items);
            Assert.Equal(Jira, saved.Definition);
            Assert.Throws<InvalidOperationException>(() => store.Save(Jira, null));
            store.Save(Jira with { Spec = Jira.Spec with { Project = "NEW" } }, saved.Revision);
            Assert.Throws<InvalidOperationException>(() => store.Disconnect(saved));
            store = ConnectionStore.Read(ws);
            Assert.Throws<InvalidOperationException>(() => store.Get("store",saved.Revision));
            Assert.Equal("NEW", Assert.Single(store.Items).Definition.Spec.Project);
            store.Save(Azure, null);
            store.Disconnect(Assert.Single(store.Items));
            Assert.StartsWith(workspace, File.ReadAllText(file));
            Assert.Equal(Azure, Assert.Single(ConnectionStore.Read(ws).Items).Definition);
            WorkspaceDocuments.LoadLocal(ws);
            File.AppendAllText(file, ConnectionDefinition.Writer.Serialize(Azure));
            Assert.Throws<InvalidDataException>(() => WorkspaceDocuments.LoadLocal(ws));
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("  token: secret")]
    [InlineData("  project: SD")]
    [InlineData("  secretRef: OTHER")]
    [InlineData("  url: https://example.org")]
    [InlineData("---\nkind: Board")]
    public void RefuseSecretsExtraDocumentsAndDuplicateKeys(string field)
    {
        var yaml = ConnectionDefinition.Writer.Serialize(Jira) + field + "\n";
        var error = Assert.Throws<InvalidDataException>(() => ConnectionDefinition.Parse(yaml));
        Assert.DoesNotContain("secret", error.Message);
    }

    private sealed class Handler(Func<HttpRequestMessage,string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            respond(request, request.Content == null ? "" : await request.Content.ReadAsStringAsync(token));
    }

    [Fact]
    public async Task CloudLookupIsLimitedToOneTenantAndSendsNoAuthorization()
    {
        var count = 0;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            count++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://retail.atlassian.net/_edge/tenant_info", request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { cloudId = CloudId })) };
        }));
        var preview = new ConnectionPreview(http);
        var token = TestContext.Current.CancellationToken;
        foreach (var invalid in new[] { "other.example", "a.atlassian.net/other", "a.atlassian.net:123", "a.b.atlassian.net", "user@a.atlassian.net" })
            await Assert.ThrowsAsync<InvalidDataException>(() => preview.CloudIdAsync(invalid, token));
        Assert.Equal(Guid.Parse(CloudId), await preview.CloudIdAsync("retail.atlassian.net", token));
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task JiraExchangesOnceAndRequestsOnlyMatchingKeys()
    {
        var count = 0;
        using var http = new HttpClient(new Handler((request, body) =>
        {
            if (++count == 1)
            {
                Assert.Equal("https://auth.atlassian.com/oauth/token", request.RequestUri!.AbsoluteUri);
                Assert.Contains("grant_type=client_credentials", body);
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"temporary"}""") };
            }
            Assert.Equal($"https://api.atlassian.com/ex/jira/{CloudId}/rest/api/3/search/jql", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer temporary", request.Headers.Authorization!.ToString());
            using var json = JsonDocument.Parse(body);
            Assert.Equal("project = SD AND status = \"To Do\" AND issuetype = \"Bug\" AND labels = \"kugg-pos\" ORDER BY updated DESC", json.RootElement.GetProperty("jql").GetString());
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"issues":[{"key":"SD-42","text":"ignored","fields":{"labels":["kugg-pos","Payments"]}},{"key":"SD-43"}]}""") };
        }));
        var matches = await new ConnectionPreview(http).ReadAsync(Jira, new("store","To Do","kugg-pos", IssueType: "Bug"), "service-account",
            "app", "fake", TestContext.Current.CancellationToken);
        Assert.Equal(["SD-42", "SD-43"], matches.Select(match => match.Reference));
        Assert.Equal(["Payments"], matches[0].Tags);
        Assert.Empty(matches[1].Tags);
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task AzureUsesProjectScopedReadAndRejectsUnsafeFiltersAndTargets()
    {
        var count = 0;
        using var http = new HttpClient(new Handler((request, body) =>
        {
            if (++count == 2)
            {
                Assert.Equal("https://dev.azure.com/retail/Store%20Dev/_apis/wit/workitems?ids=123,124&fields=System.Tags&errorPolicy=omit&api-version=7.1", request.RequestUri!.AbsoluteUri);
                Assert.Equal(HttpMethod.Get, request.Method);
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"value":[{"id":123,"fields":{"System.Tags":"UX; Security"}},null]}""") };
            }
            Assert.Equal("https://dev.azure.com/retail/Store%20Dev/_apis/wit/wiql?$top=10&api-version=7.1", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(":fake")), request.Headers.Authorization!.ToString());
            using var json = JsonDocument.Parse(body);
            Assert.Contains("[System.TeamProject] = @project AND [System.State] = 'Active' AND [System.WorkItemType] = 'Task'", json.RootElement.GetProperty("query").GetString());
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"workItems":[{"id":123},{"id":124}]}""") };
        }));
        var preview = new ConnectionPreview(http);
        var token = TestContext.Current.CancellationToken;
        var matches = await preview.ReadAsync(Azure, new("dev","Active", IssueType: "Task"), "pat", null, "fake", token);
        Assert.Equal(["#123", "#124"], matches.Select(match => match.Reference));
        Assert.Equal(["UX", "Security"], matches[0].Tags);
        Assert.Empty(matches[1].Tags);
        await Assert.ThrowsAsync<InvalidDataException>(() => preview.ReadAsync(Azure, new("dev","' OR"), "pat", null, "fake", token));
        await Assert.ThrowsAsync<InvalidDataException>(() => preview.ReadAsync(Azure with { Spec = Azure.Spec with { Organization = "../outside" } },
            new("dev"), "pat", null, "fake", token));
        Assert.Equal(2, count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "{}")]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, "<html>")]
    public async Task AzureReturnsTheMatches_When_TheirTagsCannotBeRead(HttpStatusCode status, string body)
    {
        // Arrange
        using var http = new HttpClient(new Handler((request, _) => request.Method == HttpMethod.Post
            ? new(HttpStatusCode.OK) { Content = new StringContent("""{"workItems":[{"id":123}]}""") }
            : new(status) { Content = new StringContent(body) }));
        var sut = new ConnectionPreview(http);

        // Act
        var matches = await sut.ReadAsync(Azure, new("dev"), "pat", null, "fake", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("#123", Assert.Single(matches).Reference);
        Assert.Empty(matches[0].Tags);
    }

    /// <summary>A webhook only says where to look: the ticket is read again with the whole rule.</summary>
    [Theory]
    [InlineData("jira", "SD-42", "project = SD AND issuekey = \"SD-42\" AND labels = \"ripe\" ORDER BY updated DESC")]
    [InlineData("azure-devops", "#42", "SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND [System.Id] = 42 AND [System.Tags] CONTAINS 'ripe' ORDER BY [System.ChangedDate] DESC")]
    public async Task Read_AsksForOneTicketWithTheWholeRule_When_AReferenceIsGiven(string provider, string reference, string expected)
    {
        // Arrange
        string? query = null;
        using var http = new HttpClient(new Handler((_, body) =>
        {
            using var json = JsonDocument.Parse(body);
            query = json.RootElement.EnumerateObject().First().Value.GetString();
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"issues":[],"workItems":[]}""") };
        }));
        var (definition, method) = provider == "jira" ? (Jira, "bearer") : (Azure, "pat");
        var sut = new ConnectionPreview(http);

        // Act
        var matches = await sut.ReadAsync(definition, new(definition.Id, Label: "ripe"), method, null, "fake", TestContext.Current.CancellationToken, reference);

        // Assert
        Assert.Empty(matches);
        Assert.Equal(expected, query);
    }

    [Theory]
    [InlineData("jira", "SD-42\" OR project = HR")]
    [InlineData("jira", "#42")]
    [InlineData("azure-devops", "#42 OR 1=1")]
    [InlineData("azure-devops", "SD-42")]
    public async Task Read_RefusesAReferenceThatIsNoTicket_BeforeAskingForIt(string provider, string reference)
    {
        // Arrange
        using var http = new HttpClient(new Handler((_, _) => throw new InvalidOperationException("Nothing may be sent.")));
        var (definition, method) = provider == "jira" ? (Jira, "bearer") : (Azure, "pat");
        var sut = new ConnectionPreview(http);

        // Act
        var act = () => sut.ReadAsync(definition, new(definition.Id), method, null, "fake", TestContext.Current.CancellationToken, reference);

        // Assert
        await Assert.ThrowsAsync<InvalidDataException>(act);
    }

    [Fact]
    public async Task AzureAsksForNoTags_When_NothingMatches()
    {
        // Arrange
        var count = 0;
        using var http = new HttpClient(new Handler((_, _) =>
        {
            count++;
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"workItems":[]}""") };
        }));
        var sut = new ConnectionPreview(http);

        // Act
        var matches = await sut.ReadAsync(Azure, new("dev"), "pat", null, "fake", TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(matches);
        Assert.Equal(1, count);
    }
}

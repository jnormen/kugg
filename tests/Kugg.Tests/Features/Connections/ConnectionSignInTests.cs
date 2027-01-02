using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kugg.Dashboard.Features.Connections;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Connections;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.Tests.Features.Connections;

/// <summary>The server of kugg dashboard runs in a container, opened with its key. The owner signs in on its page.</summary>
public sealed class ConnectionSignInTests
{
    [Fact]
    [Trait("Category", "Smoke")]
    public async Task ASignInIsCheckedKeptAndUsed_AndNeverShown()
    {
        // Arrange
        using var sample = await SampleRepository.CreateAsync(("parcel", "done"));
        var token = TestContext.Current.CancellationToken;
        var workspace = WorkspaceRepos.WorkspaceOf(sample.Repo)!;
        var board = Assert.Single(Workspaces.Boards(workspace));
        ConnectionStore.Read(workspace).Save(new("Connection", "garden", new("Garden", "jira", "SD", "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa")), null);
        ConnectionStore.Read(workspace).SaveTrigger(TriggerDefinition.Parse(
            "kind: Trigger\nid: harvest\nspec:\n  name: Harvest\n  event: issue-matched\n  connection: garden\n  interval: 5m\n  filter:\n    label: ripe\n"), null);
        var definition = Path.Combine(Workspaces.BoardFolder(workspace, board), "board.yaml");
        File.WriteAllText(definition, File.ReadAllText(definition).Replace("triggers: [mcp, dashboard]", "triggers: [mcp, dashboard, {trigger: harvest}]"));
        var key = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var secrets = Directory.CreateTempSubdirectory("kugg-credentials-").FullName;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var (server, serving, _) = await DashboardTestHost.StartAsync(port => new DashboardServer(port, sample.Repo)
        {
            OwnRunner = false, RegisteredRepositories = () => [], LocalSession = Guid.NewGuid(), LocalKey = key,
            AllWorkspaces = () => [workspace], Credentials = new(secrets), Connections = new ConnectionPreview(new HttpClient(new JiraSite()))
        }, stop.Token);
        try
        {
            using var sut = new HttpClient { BaseAddress = new Uri(server.Url) };
            async Task<(HttpStatusCode Status, string Text)> PostAsync(string action, object body)
            {
                using var response = await sut.PostAsync("/api/connections/" + action, new StringContent(JsonSerializer.Serialize(body), null, "application/json"), token);
                return (response.StatusCode, await response.Content.ReadAsStringAsync(token));
            }
            async Task<JsonElement> ListAsync() => JsonElement.Parse((await PostAsync("list", new { workspace = workspace.Id })).Text);
            sut.DefaultRequestHeaders.Add("Origin", server.Url.TrimEnd('/'));
            sut.DefaultRequestHeaders.Add("X-Kugg-Dashboard", "workspace");
            object SignIn(string secret, string revision) => new { workspace = workspace.Id, id = "garden", revision, method = "api-token", clientId = "pear@example.com", secret };

            // Act
            var stranger = await PostAsync("sign-in", SignIn("pear-secret", ""));
            using (var login = new HttpRequestMessage(HttpMethod.Post, "/local-login"))
            {
                login.Headers.Add(LocalAccess.Header, LocalAccess.Proof(key, "browser"));
                (await sut.SendAsync(login, token)).EnsureSuccessStatusCode();
            }
            var connection = (await ListAsync()).GetProperty("connections")[0];
            var revision = connection.GetProperty("revision").GetString()!;
            var wrong = await PostAsync("sign-in", SignIn("wrong", revision));
            var afterWrong = Directory.GetFiles(secrets, "*.json", SearchOption.AllDirectories);
            var right = await PostAsync("sign-in", SignIn("pear-secret", revision));
            var list = await ListAsync();
            var saved = await PostAsync("test", new { workspace = workspace.Id, id = "garden", revision });
            string? reference = null;
            for (var i = 0; i < 300 && reference == null; i++)
            {
                await Task.Delay(100, token);
                reference = Kugg.Infrastructure.Storage.CardStore.Runtime(workspace.RepositoryRoot ?? workspace.Folder, board).Board.Read().Jobs
                    .FirstOrDefault(job => job.Reference == "SD-7")?.Reference;
            }
            var checks = (await ListAsync()).GetProperty("checks").GetRawText();
            var signedOut = await PostAsync("sign-out", new { workspace = workspace.Id, id = "garden", revision });

            // Assert
            Assert.Equal(HttpStatusCode.Unauthorized, stranger.Status);
            Assert.False(connection.GetProperty("signedIn").GetBoolean());
            Assert.Equal("api-token", connection.GetProperty("methods")[0].GetProperty("id").GetString());
            Assert.Equal(HttpStatusCode.BadRequest, wrong.Status);
            Assert.Empty(afterWrong);
            Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (right.Status, saved.Status));
            Assert.Contains("SD-7", saved.Text);
            Assert.True(list.GetProperty("connections")[0].GetProperty("signedIn").GetBoolean());
            Assert.DoesNotContain("pear-secret", list.GetRawText());
            Assert.True(reference == "SD-7", checks);
            Assert.Equal(HttpStatusCode.OK, signedOut.Status);
            Assert.Empty(Directory.GetFiles(secrets, "*.json", SearchOption.AllDirectories));
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
            Directory.Delete(secrets, true);
        }
    }

    private sealed class JiraSite : HttpMessageHandler
    {
        private static readonly string Right = Convert.ToBase64String("pear@example.com:pear-secret"u8);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(request.Headers.Authorization?.Parameter == Right
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"issues":[{"key":"SD-7","fields":{"labels":["ripe"]}}]}""") }
                : new HttpResponseMessage(HttpStatusCode.Unauthorized));
    }
}

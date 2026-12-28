using Kugg.Dashboard.Features.Access;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Kugg.Tests.Features.Access;

public sealed class SharedAccessTests
{
    private const string Issuer = "https://issuer.example.internal";
    private const string Host = "kugg.example.internal";

    [Theory]
    [InlineData("Keycloak")]
    [InlineData("Entra")]
    public async Task WorkspaceScopeFollowsRequestsThroughHttpCacheFilesAndMcp(string provider)
    {
        using var a = await SampleRepository.CreateAsync(("collect", "done"));
        using var b = await SampleRepository.CreateAsync(("pack", "done"));
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test" };
        var metadata = new OpenIdConnectConfiguration { Issuer = Issuer };
        metadata.SigningKeys.Add(key);
        DashboardServer Create(int port) => new(port, b.Repo)
        {
            AnyAddress = true, OwnRunner = false, IngressHost = Host, RegisteredRepositories = () => [],
            AllWorkspaces = () => [a.Workspace, b.Workspace],
            ConfigureHost = builder =>
            {
                builder.Configuration["Identity:Provider"] = provider;
                builder.Configuration["Identity:Authority"] = Issuer;
                builder.Configuration["Identity:Audience"] = "api";
                builder.Configuration["Identity:ClientId"] = "web";
                builder.Configuration["Identity:ClientSecret"] = "test-only";
                builder.Services.Configure<JwtBearerOptions>("Bearer", o => o.Configuration = metadata);
            }
        };
        var token = TestContext.Current.CancellationToken;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var (server, serving, port) = await DashboardTestHost.StartAsync(Create, stop.Token);
        using var http = new HttpClient { BaseAddress = new Uri($"http://localhost:{port}/") };
        string Sign(string role, params string[] workspaces)
        {
            List<Claim> claims = [new("roles", role), new("sub", "tester"), new("kugg_owner", "Test"),
                new("kugg_repository", WorkspaceRepo.At(a.Repo).Identity)];
            claims.AddRange(workspaces.Select(id => new Claim("kugg_workspace", id)));
            return SignClaims(claims);
        }
        string SignClaims(IEnumerable<Claim> claims) =>
            new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(Issuer, "api", claims,
                expires: DateTime.UtcNow.AddMinutes(2), signingCredentials: new SigningCredentials(key, SecurityAlgorithms.RsaSha256)));
        async Task<string> Send(string access, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
        {
            using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, path);
            request.Headers.Host = Host;
            request.Headers.Authorization = new("Bearer", access);
            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            if (body != null)
            {
                if (!path.StartsWith("api/runner/", StringComparison.Ordinal)) request.Headers.Add("Origin", "https://" + Host);
                request.Headers.Add(DashboardServer.StopHeader, "workspace");
                request.Content = new StringContent(JsonSerializer.Serialize(body, BoardJson.Options), Encoding.UTF8, "application/json");
            }
            using var response = await http.SendAsync(request, token);
            var content = await response.Content.ReadAsStringAsync(token);
            Assert.True(expected == response.StatusCode, $"{path} expected {expected} got {response.StatusCode} {content[..Math.Min(300, content.Length)]}");
            return content;
        }
        static object Tool(string name) => new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name, arguments = new { } } };
        try
        {
            var reader = Sign("Kugg.Reader", a.Workspace.Id);
            var writer = Sign("Kugg.Operator", b.Workspace.Id);
            var admin = Sign("Kugg.Admin");
            await Send(Sign("Kugg.Operator"), "api/boards", expected: HttpStatusCode.Forbidden);
            await Send(Sign("Kugg.Reader", "*"), "api/boards", expected: HttpStatusCode.Forbidden);
            await Send(Sign("Kugg.TeamRunner"), "api/runner/take", new { home = "pc" }, HttpStatusCode.Forbidden);
            await Send(Sign("Kugg.TeamRunner", a.Workspace.Id, b.Workspace.Id), "api/runner/take", new { home = "pc" }, HttpStatusCode.Forbidden);
            foreach (var path in new[] { "api/workspaces", "api/boards?revision=0", "api/boards?archived=count", "api/archived-jobs", "guide/map", "mcp" })
            {
                var body = path == "mcp" ? Tool("list_boards") : null;
                var all = await Send(admin, path, body);
                Assert.Contains(a.Workspace.Id, all);
                Assert.Contains(b.Workspace.Id, all);
                var first = await Send(reader, path, body);
                Assert.Contains(a.Workspace.Id, first);
                Assert.DoesNotContain(b.Workspace.Id, first);
                var second = await Send(writer, path, body);
                Assert.Contains(b.Workspace.Id, second);
                Assert.DoesNotContain(a.Workspace.Id, second);
            }
            var directory = a.Store.JobDirectory("proof");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "note.md"), "visible to a");
            var file = $"api/file?repo={a.BoardId}&path=proof/note.md";
            Assert.Equal("visible to a", await Send(reader, file));
            await Send(writer, file, expected: HttpStatusCode.NotFound);
            await Send(writer, $"guide/map?id={a.BoardId}", expected: HttpStatusCode.NotFound);
            await Send(reader, "api/workspace/run", new { workspace = a.BoardId, request = "Read only" }, HttpStatusCode.Forbidden);
            await Send(writer, "api/workspace/run", new { workspace = a.BoardId, request = "Wrong team" }, HttpStatusCode.BadRequest);
            await Send(writer, "api/workspace/answer", new { workspace = b.BoardId, job = "proof", consult = "expert" }, HttpStatusCode.Forbidden);
            Assert.Contains("requires write access", await Send(reader, "mcp", Tool("create_card")));
            Assert.Contains("administrator", await Send(writer, "api/harnesses/remove", new { harness = "codex" }, HttpStatusCode.Forbidden));
            await Send(writer, "api/harnesses");
            await Send(admin, "api/harnesses/add", new { harness = "codex" });
            await Send(writer, "api/skills/save", new { scope = "global", id = "shared-proof", file = "GUIDE.md", content = "test" }, HttpStatusCode.NotFound);
            await Send(writer, "api/skills/save", new { scope = "workspace", workspace = a.Workspace.Id, id = "forbidden", file = "GUIDE.md", content = "test" }, HttpStatusCode.NotFound);
            var id = await Cards.CreateAsync(new(a.Repo, SampleRepository.Key, "Follow the grant")
                { Tool = "claude", Source = ColumnTrigger.Mcp }, token);
            var card = a.Card(id);
            var definition = BoardDefinition.Load(BoardFolders.DirectoryFor(a.Repo, SampleRepository.Key));
            using var execution = CancellationTokenSource.CreateLinkedTokenSource(token);
            var running = server.Queue.RunAsync(new(definition, card, definition.Steps[card.Stage], a.Store, SampleRepository.Key), execution.Token);
            try
            {
                var take = new { home = "pc", clis = new[] { "claude" }, repositories = new[] { card.Repo },
                    allowedWorkspaces = new[] { a.Workspace.Id }, protocolVersion = RunnerLimits.ProtocolVersion, waitSeconds = 0 };
                var workerA = Sign("Kugg.Runner", a.Workspace.Id);
                var workerB = Sign("Kugg.Runner", b.Workspace.Id);
                // One unrelated auto-remembered checkout invalidates the entire advertisement.
                // The worker must narrow its offer, while the server continues rejecting the raw one.
                var unrelated = WorkspaceRepo.At(b.Repo).Identity;
                await Send(workerA, "api/runner/take", take with { repositories = new[] { card.Repo, unrelated } }, HttpStatusCode.Forbidden);
                await Send(workerA, "api/runner/cleanup", new { home = "pc", repositories = new[] { unrelated } }, HttpStatusCode.Forbidden);
                await Send(workerB, "api/runner/take", take, HttpStatusCode.NoContent);
                Assert.DoesNotContain("worker", await Send(reader, "api/runners"));
                Assert.Contains("worker", await Send(writer, "api/runners"));
                Assert.Contains("worker", await Send(writer, $"api/runners?workspace={b.Workspace.Id}"));
                await Send(writer, $"api/runners?workspace={a.Workspace.Id}", expected: HttpStatusCode.NotFound);
                var grant = JsonSerializer.Deserialize<StepAssignment>(await Send(workerA, "api/runner/take", take), BoardJson.Options)!;
                var pulse = new { home = "pc", grant.Assignment, grant.LeaseId };
                await Send(workerB, "api/runner/pulse", pulse, HttpStatusCode.Forbidden);
                // Even with the original subject, workspace and machine, a reduced grant cannot renew this lease.
                var reduced = SignClaims([new("roles", "Kugg.Runner"), new("sub", "tester"),
                    new("kugg_owner", "Test"), new("kugg_workspace", a.Workspace.Id)]);
                await Send(reduced, "api/runner/pulse", pulse, HttpStatusCode.Forbidden);
                await Send(workerA, "api/runner/pulse", pulse);
                Assert.DoesNotContain(grant.LeaseId, await Send(reader, "api/boards"));
                var report = new RunnerCall(Home: "pc", Assignment: grant.Assignment, LeaseId: grant.LeaseId,
                    Results: [new("code", "completed", "finished")]);
                await Send(workerB, "api/runner/report", report, HttpStatusCode.Forbidden);
                await Send(workerA, "api/runner/report", report);
                Assert.Equal("finished", Assert.Single(await running).Text);
                await Send(workerA, "api/runner/report", report);
                await Send(workerB, "api/runner/report", report, HttpStatusCode.Conflict);
            }
            finally
            {
                await execution.CancelAsync();
                try { await running; }
                catch (OperationCanceledException) when (execution.IsCancellationRequested) { }
            }
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
        }
    }

    [Fact]
    public void SnapshotCacheSharesOnlyTheSameWorkspaceSetAndRevisionWithinOneBudget()
    {
        var cache = new SnapshotCache();
        var first = cache.For(3, new HashSet<string> { "a", "b" });
        var second = cache.For(3, new HashSet<string> { "b" });
        var admin = cache.For(3, null);
        Assert.NotSame(first, second);
        Assert.NotSame(admin, first);
        Assert.NotSame(admin, cache.For(3, new HashSet<string>()));
        Assert.Same(first, cache.For(3, new HashSet<string> { "b", "a" }));
        cache.Publish(first, new byte[17 * 1024 * 1024]);
        Assert.NotNull(first.Retained);
        Assert.Same(second, cache.For(3, new HashSet<string> { "b" }));
        cache.Publish(second, new byte[16 * 1024 * 1024]);
        Assert.Null(first.Retained);
        Assert.NotNull(second.Retained);
        var newer = cache.For(4, null);
        cache.Publish(admin, [1]);
        Assert.NotSame(admin, newer);
        Assert.Same(newer, cache.For(4, null));
        Assert.Null(newer.Bytes);
        Assert.Null(admin.Retained);
    }

    [Fact]
    public async Task WorkspaceLimitsApplyToGrantsQueueStatusAndPersistentCleanup()
    {
        var token = TestContext.Current.CancellationToken;
        using var sample = await SampleRepository.CreateAsync(("collect", "done"));
        var path = Path.Combine(sample.Root, "cleanup");
        var queue = new RunnerQueue(cleanupDirectory: path);
        var id = await Cards.CreateAsync(new(sample.Repo, SampleRepository.Key, "Run here")
            { Tool = "claude", Source = ColumnTrigger.Mcp }, token);
        var card = sample.Card(id);
        var definition = BoardDefinition.Load(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var running = queue.RunAsync(new(definition, card, definition.Steps[card.Stage], sample.Store, SampleRepository.Key), stop.Token);
        var other = new RunnerCall(Clis: ["claude"], Owners: ["Test"], Repositories: [card.Repo!], Home: "other")
            { AllowedWorkspaces = new HashSet<string> { "other" } };
        var own = other with { AllowedWorkspaces = new HashSet<string> { sample.Workspace.Id }, Home = "own" };
        try
        {
            Assert.Null(await queue.TakeAsync(other, TimeSpan.Zero, token));
            Assert.Empty(queue.Snapshot(other.AllowedWorkspaces).QueuedSteps);
            Assert.Single(queue.Snapshot(own.AllowedWorkspaces).QueuedSteps);
            var grant = Assert.IsType<StepAssignment>(await queue.TakeAsync(own, TimeSpan.Zero, token));
            Assert.Equal(id, grant.Card);
            var view = System.Text.Json.JsonSerializer.SerializeToElement(queue.DashboardStatus(null, sample.Workspace.Id), BoardJson.Options);
            Assert.Single(view.GetProperty("runners").EnumerateArray());
            Assert.False(queue.OwnsGrant(grant.Assignment, other.Home!));
            Assert.True(queue.OwnsGrant(grant.Assignment, own.Home!));
            queue.RequestCleanup(new(card.Repo!, "card", "main", id, null) { WorkspaceId = sample.Workspace.Id });
            queue.RequestCleanup(new(card.Repo!, "legacy", "main", id, null));
            var restored = new RunnerQueue(cleanupDirectory: path);
            Assert.Empty(restored.TakeCleanups(other));
            Assert.Equal("card", Assert.Single(restored.TakeCleanups(own)).Branch);
            Assert.Equal(1, restored.Snapshot(own.AllowedWorkspaces).PendingCleanups);
        }
        finally
        {
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        }
    }

    [Fact]
    public async Task RevocationStopsOpenRequestsAndDeniesNewOnesUntilRestored()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "[]");
            using var revocations = new RevokedSubjects(path);
            await revocations.StartAsync(token);
            try
            {
                var connected = new DefaultHttpContext();
                using var lifetime = new CancellationTokenSource();
                connected.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpRequestLifetimeFeature>(new Connection(lifetime));
                var access = new SharedAccess("person", null, false);
                var serving = revocations.ServeAsync(connected, access, null,
                    context => Task.Delay(Timeout.Infinite, context.RequestAborted));
                AtomicFile.Write(path, """["person"]""");
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => serving.WaitAsync(TimeSpan.FromSeconds(6), token));
                var denied = new DefaultHttpContext();
                await revocations.ServeAsync(denied, access, null, _ => throw new InvalidOperationException());
                Assert.Equal(403, denied.Response.StatusCode);
                var other = new DefaultHttpContext();
                await revocations.ServeAsync(other, access with { Subject = "other" }, null, _ => Task.CompletedTask);
                Assert.Equal(200, other.Response.StatusCode);
                AtomicFile.Write(path, "[]");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                do
                {
                    await Task.Delay(50, timeout.Token);
                    var restored = new DefaultHttpContext();
                    await revocations.ServeAsync(restored, access, null, _ => Task.CompletedTask);
                    if (restored.Response.StatusCode == 200) break;
                } while (true);
            }
            finally { await revocations.StopAsync(token); }
        }
        finally { File.Delete(path); }
    }

    private sealed class Connection(CancellationTokenSource lifetime) : Microsoft.AspNetCore.Http.Features.IHttpRequestLifetimeFeature
    {
        public CancellationToken RequestAborted { get; set; } = lifetime.Token;
        public void Abort() => lifetime.Cancel();
    }
}

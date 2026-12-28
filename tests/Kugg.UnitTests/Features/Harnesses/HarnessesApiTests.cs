using System.Text;
using Kugg.Dashboard.Features.Harnesses;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Features.Harnesses;
using Kugg.Infrastructure.Storage;
using Microsoft.AspNetCore.Http;

namespace Kugg.UnitTests.Features.Harnesses;

public sealed class HarnessesApiTests : IDisposable
{
    private const string Url = "http://localhost/";
    private readonly string _root = Directory.CreateTempSubdirectory("kugg-harnesses-api-").FullName;

    private string Settings => Path.Combine(_root, "harnesses.json");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // No set of visible workspaces stands for an administrator and for local mode.
    private HarnessesApi Api(params string[]? visible) => new(
        new DashboardContext(Url, _root, new BoardIndex(_root, () => []) { Visibility = () => visible?.ToHashSet() }),
        Settings, new RunnerQueue());

    private static HttpRequest Request(string harness)
    {
        var request = new DefaultHttpContext().Request;
        var body = Encoding.UTF8.GetBytes($$"""{"harness":"{{harness}}"}""");
        request.Method = "POST";
        request.Headers.Origin = Url.TrimEnd('/');
        request.Headers[DashboardServer.StopHeader] = "workspace";
        request.Body = new MemoryStream(body);
        request.ContentLength = body.Length;
        return request;
    }

    [Theory]
    [InlineData("remove", "claude")]
    [InlineData("add", "codex")]
    public async Task ActionAsync_RefusesAndKeepsTheList_When_TheCallerIsLimitedToWorkspaces(string action, string harness)
    {
        // Arrange
        HarnessSettings.Load(Settings).Remove("codex").Save(Settings);
        var before = HarnessSettings.Load(Settings).Added;
        var sut = Api("orchard");

        // Act
        var (status, _, body) = await sut.ActionAsync(Request(harness), action, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(before, HarnessSettings.Load(Settings).Added);
        Assert.Equal(403, status);
        Assert.Contains("administrator", Encoding.UTF8.GetString(body));
        Assert.Equal(200, sut.List().Item1);
    }

    [Fact]
    public async Task ActionAsync_ChangesTheList_When_TheCallerManagesTheServer()
    {
        // Arrange
        var sut = Api(null);

        // Act
        var (removed, _, _) = await sut.ActionAsync(Request("codex"), "remove", TestContext.Current.CancellationToken);
        var without = HarnessSettings.Load(Settings).Added;
        var (added, _, _) = await sut.ActionAsync(Request("codex"), "add", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal((200, 200), (removed, added));
        Assert.DoesNotContain("codex", without);
        Assert.Contains("codex", HarnessSettings.Load(Settings).Added);
    }
}

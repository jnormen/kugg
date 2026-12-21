namespace Kugg.Tests.Shared;

public abstract class CliTestHome : IDisposable
{
    protected string Home { get; } = Directory.CreateTempSubdirectory("kugg-cli-test-").FullName;

    public void Dispose() => TestWorkspace.DeleteDirectory(Home);
}

internal sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : this((request, _) => Task.FromResult(respond(request))) { }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
        respond(request, token);
}

using Kugg.Cli.Features.Mcp;

namespace Kugg.Tests.Features.Mcp;

public sealed class KuggMcpSetupTests
{
    [Fact, Trait("Category", "Smoke")]
    public async Task RegistrationTimeoutIsDistinctFromCancellingTheEntireSetup()
    {
        // Arrange
        const string wait = "import time; time.sleep(30)";
        var ct = TestContext.Current.CancellationToken;
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cancelled.Cancel();
        Task<(int ExitCode, string Stderr)> RunAsync(string command, CancellationToken token, TimeSpan? limit = null) =>
            KuggMcpSetup.RunCliAsync("python3", ["-I", "-c", command], token, limit);

        // Act
        var sut = await RunAsync("pass", ct);

        // Assert
        Assert.Equal(0, sut.ExitCode);
        await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(wait, ct, TimeSpan.FromMilliseconds(100)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(wait, cancelled.Token));
    }
}

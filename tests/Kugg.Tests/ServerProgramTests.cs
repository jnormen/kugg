using System.Diagnostics;
using System.Globalization;

namespace Kugg.Tests;

/// <summary>Kugg.Server as a program of its own, started as a container starts it.</summary>
public sealed class ServerProgramTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("kugg-server-").FullName;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public async Task Probe_ExitsWithZero_When_TheServerIsHealthy_And_WithOne_When_NoServerAnswers()
    {
        // Arrange
        var port = FreePort().ToString(CultureInfo.InvariantCulture);
        using var server = Start("--port", port, "--repo", _home);
        try
        {
            await AnswersAsync(server, port);

            // Act
            var healthy = await ProbeAsync(port);
            server.Kill(entireProcessTree: true);
            await server.WaitForExitAsync(TestContext.Current.CancellationToken);
            var gone = await ProbeAsync(port);

            // Assert
            Assert.Equal((0, 1), (healthy, gone));
        }
        finally
        {
            if (!server.HasExited) server.Kill(entireProcessTree: true);
            await server.WaitForExitAsync(CancellationToken.None);
        }
    }

    private Process Start(params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { RunnerProgramTests.Built("src/Kugg.Server", "Kugg.Server.dll") },
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = _home,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["KUGG_FACTORY_HOME"] = _home;
        var process = Process.Start(start) ?? throw new InvalidOperationException("Kugg.Server did not start.");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private async Task<int> ProbeAsync(string port)
    {
        using var probe = Start("probe", "--port", port);
        await probe.WaitForExitAsync(TestContext.Current.CancellationToken);
        return probe.ExitCode;
    }

    private static async Task AnswersAsync(Process server, string port)
    {
        using var http = new HttpClient();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        while (true)
        {
            Assert.False(server.HasExited, "Kugg.Server ended before it answered.");
            try
            {
                using var answer = await http.GetAsync($"http://localhost:{port}/alive", limit.Token);
                if (answer.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { }
            await Task.Delay(100, limit.Token);
        }
    }

    private static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}

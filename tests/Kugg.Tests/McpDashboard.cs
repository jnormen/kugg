using Kugg.Dashboard;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;

namespace Kugg.Tests;

/// <summary>A dashboard on a free port with an MCP client connected to it; disposing stops both.</summary>
internal sealed class McpDashboard(DashboardServer server, CancellationTokenSource stop, Task serving, McpClient client) : IAsyncDisposable
{
    public DashboardServer Server => server;
    public McpClient Client => client;

    /// <param name="agents">What runs the cards' agents. Left out, a card that starts fails: a test
    /// never starts an agent CLI installed on the machine.</param>
    /// <param name="runnerLease">With a value, runners do the cards' work and keep a step this long without a pulse.</param>
    public static async Task<McpDashboard> StartAsync(string root, Kugg.Engine.IAgentRunner? agents = null, TimeSpan? runnerLease = null, bool? ownRunner = null, int firstLook = 0, TimeProvider? runnerClock = null, ILoggerProvider? logs = null, TextWriter? output = null, int? port = null)
    {
        // Capture the owning test before the server starts work on background threads.
        // xUnit includes this transcript in its failure report even for simulated card failures.
        var transcript = new DashboardOutput(TestContext.Current.TestOutputHelper!);
        var server = new DashboardServer(port ?? FreePort(), root)
        {
            RegisteredRepositories = () => [],
            // A runner can finish a poll with only a cleanup. Never pick up work from another test's queue.
            CleanupDirectory = Path.Combine(Kugg.Boards.KuggHome.Directory, "test-cleanups", Guid.NewGuid().ToString("N")),
            ConfigureHost = logs == null ? null : builder => builder.Logging.AddProvider(logs),
            Output = output ?? transcript,
            ReportFailure = transcript.WriteLine,
            // A test that wants a card's first turn at once must not wait for the card.
            FirstLookSeconds = firstLook,
            // When external runners drive the test (runnerLease != null without ownRunner: true), the server starts no agent.
            Agents = agents ?? (runnerLease != null && ownRunner != true ? null : new NoAgent()),
            OwnRunner = ownRunner ?? (runnerLease == null),
            RunnerLease = runnerLease ?? TimeSpan.FromMinutes(10),
            RunnerClock = runnerClock ?? TimeProvider.System,
        };
        var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var serving = await server.StartAsync(stop.Token);
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(server.Url.TrimEnd('/') + DashboardServer.McpPath) });
        var client = await McpClient.CreateAsync(transport, cancellationToken: stop.Token);
        return new McpDashboard(server, stop, serving, client);
    }

    public async ValueTask DisposeAsync()
    {
        await client.DisposeAsync();
        await stop.CancelAsync();
        await serving;
        stop.Dispose();
    }

    private sealed class DashboardOutput(ITestOutputHelper test) : TextWriter
    {
        public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;
        public override void WriteLine(string? value) => test.WriteLine(value ?? "");
        public override void Write(string? value) => test.Write(value ?? "");
        public override void Write(char value) => test.Write(value.ToString());
    }

    private sealed class NoAgent : Kugg.Engine.IAgentRunner
    {
        public string Tool => "claude";

        public Task<int> RunAsync(Kugg.Engine.AgentRunOptions options, Kugg.Engine.StepRun run, Action<Kugg.Engine.StepRun> flush, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("This test gave the dashboard no agent.");
    }

    internal static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}

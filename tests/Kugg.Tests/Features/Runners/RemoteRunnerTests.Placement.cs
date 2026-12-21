using System.Net;
using System.Net.Http.Json;
using Kugg.Cli.Features.LocalServer;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using static Kugg.Tests.Features.Runners.RunnerQueueTests;

namespace Kugg.Tests.Features.Runners;

public sealed partial class RemoteRunnerTests
{
    // Both endpoints share the process registry. Map the workspace ID to the runner's
    // separate folder, keeping the board ID, version, files and lease unchanged.
    private sealed class RunnerWorkspace(string id) : DelegatingHandler(new HttpClientHandler())
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var response = await base.SendAsync(request, token);
            if (request.RequestUri!.Segments.Last() != "take" || response.StatusCode != HttpStatusCode.OK) return response;
            using var body = response.Content;
            var assignment = await body.ReadFromJsonAsync<StepAssignment>(BoardJson.Options, token);
            response.Content = JsonContent.Create(assignment! with { WorkspaceId = id }, options: BoardJson.Options);
            return response;
        }
    }

    private sealed class BoardReader(CancellationTokenSource? cancel, Func<string> savedBase) : IAgentRunner
    {
        public string Tool => "claude";
        public string? Config { get; private set; }
        public string? Prompt { get; private set; }
        public string? BaseAtStart { get; private set; }
        public bool HasDefinition { get; private set; }

        public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken token)
        {
            BaseAtStart = savedBase();
            HasDefinition = run.DefinitionRoot is { } source && File.Exists(Path.Combine(source, "board.yaml"));
            Prompt = File.ReadAllText(options.PromptFile);
            var file = options.Environment["KUGG_CONFIG"];
            Config = File.Exists(file) ? File.ReadAllText(file) : null;
            if (cancel != null) await cancel.CancelAsync();
            token.ThrowIfCancellationRequested();
            File.WriteAllText(options.ReportFile!, "Woven");
            File.WriteAllText(options.ReportFile + ".outcome", "completed");
            return 0;
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task TransferredBoardFilesStayPrivate(bool hasConfig, bool cancel)
    {
        using var remote = await SampleRepository.CreateAsync(("weave", "done"));
        using var local = await SampleRepository.CreateAsync(("local", "done"));
        static string Note(SampleRepository sample) => Path.Combine(Directory.CreateDirectory(
            Path.Combine(BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key), "memory")).FullName, "note.md");
        File.WriteAllText(Note(remote), "Remote decision");
        File.WriteAllText(Note(local), "Local decision");
        File.WriteAllText(local.Store.ConfigPath, "Local settings");
        if (hasConfig) File.WriteAllText(remote.Store.ConfigPath, "Remote settings");
        else File.Delete(remote.Store.ConfigPath);
        var folder = BoardFolders.DirectoryFor(remote.Repo, SampleRepository.Key);
        if (hasConfig) WorkspaceRepos.AttachRunner(remote.Workspace, local.Repo);
        else File.AppendAllText(Path.Combine(folder, "steps", "weave.yaml"), "repository: none\n");
        await using var server = await McpDashboard.StartAsync(remote.Repo, runnerLease: TimeSpan.FromMinutes(1));
        var card = await CreateCardAsync(server, remote, false, repository: hasConfig ? local.Repo : remote.Repo);
        if (hasConfig) Assert.Empty(remote.Card(card).Base);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var agent = new BoardReader(cancel ? stop : null, () => remote.Card(card).Base);
        using var http = new HttpClient(new RunnerWorkspace(local.Workspace.Id));
        var runner = new RemoteRunner(http, server.Server.Url, new ProcessRunner(), NullLogger.Instance)
            { Clis = ["claude"], Agents = _ => agent, Home = "runner:/home/Kugg", RegistryPath = null };
        Assert.True(await runner.RunOnceAsync(10, stop.Token));
        if (!cancel) Assert.Equal("done", (await UntilAsync(remote, card, c => c.Ended != null)).Stage);
        else Assert.True(stop.IsCancellationRequested);
        Assert.Contains("Remote decision", agent.Prompt);
        Assert.DoesNotContain("Local decision", agent.Prompt);
        Assert.Equal(hasConfig ? "Remote settings" : null, agent.Config);
        Assert.Equal("Local decision", File.ReadAllText(Note(local)));
        Assert.Equal("Local settings", File.ReadAllText(local.Store.ConfigPath));
        Assert.True(agent.HasDefinition);
        if (hasConfig) Assert.Equal("main", agent.BaseAtStart);
        var version = remote.Card(card).BoardVersions[SampleRepository.Key];
        Assert.False(Directory.Exists(BoardVersions.FolderOf(local.Repo, SampleRepository.Key, version)));
    }
}

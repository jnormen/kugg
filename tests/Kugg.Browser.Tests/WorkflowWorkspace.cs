using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.WorkspaceFolders;
using Xunit;

namespace Kugg.Browser.Tests;

internal sealed record BoardResponse(BoardSnapshot[] Repos);
internal sealed record BoardSnapshot(string Id, string WorkspaceId, string RepositoryId, string? ConfigurationError, CardEntry[] Jobs, RepositoryOption[] Repositories);
internal sealed record RepositoryOption(string Identity);
internal sealed record CardEntry(Card Job, bool Live, CardFile[] Files, AvailableAction[] Actions)
{
    public string[] ActionIds => [.. Actions.Select(action => action.Id)];
}
internal sealed record CardFile(string Path);
internal sealed record AvailableAction(string Id, string Label);
internal sealed record ApiReply(HttpStatusCode Status, string Text);

/// <summary>One packaged CLI serving a disposable repository. Each test gets its own agents, port and factory.</summary>
internal sealed class WorkflowWorkspace : IAsyncDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("kugg-workflow-").FullName;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private Process? _server;
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public string Repo => Path.Combine(_root, "Smoke repository");
    public string Home => Path.Combine(_root, "state");
    public string ScannerPath => Path.Combine(_root, "bin", OperatingSystem.IsWindows() ? "skillspector.cmd" : "skillspector");
    public string Url => (_http.BaseAddress ?? throw new InvalidOperationException("The server is not ready.")).GetLeftPart(UriPartial.Authority);
    private BoardSnapshot? _source;
    public BoardSnapshot Source => _source ?? throw new InvalidOperationException("No board has been loaded.");

    private readonly GreetingCase? _greeting;
    private WorkflowWorkspace(GreetingCase? greeting) => _greeting = greeting;

    public static async Task<WorkflowWorkspace> CreateAsync(bool runners = false, bool freshDemo = false,
        Action<string>? prepareHome = null, bool alreadyLinked = false, int? firstPort = null, GreetingCase? greeting = null)
    {
        var workspace = new WorkflowWorkspace(greeting);
        try
        {
            prepareHome?.Invoke(workspace.Home);
            await workspace.StartServerAsync(runners, freshDemo, alreadyLinked, firstPort);
            return workspace;
        }
        catch
        {
            await workspace.DisposeAsync();
            throw;
        }
    }

    private async Task StartServerAsync(bool runners, bool freshDemo, bool alreadyLinked, int? firstPort)
    {
        // Most workflow tests explicitly choose the standalone template, including its own intake.
        if (!freshDemo)
        {
            var demo = Directory.CreateDirectory(Path.Combine(Home, "workspaces", "demo-workspace"));
            File.WriteAllText(Path.Combine(demo.FullName, "workspace.yaml"),
                "kind: Workspace\nname: Demo Workspace\nmode: follow-template\ntemplateSelected: true\ntemplates: [dark-factory]\nboards: [dark-factory]\n");
        }
        await CreateRepositoryAsync();
        var start = ServerStartInfo(runners, alreadyLinked);
        var output = TestContext.Current.TestOutputHelper;
        (_server, _http.BaseAddress) = await PackagedServer.StartAsync(start, Cancellation, line => output?.WriteLine(line), firstPort);
        _http.DefaultRequestHeaders.Add("Origin", Url);
        _http.DefaultRequestHeaders.Add("X-Kugg-Dashboard", "workspace");
        _source = await LoadSourceAsync(freshDemo, alreadyLinked);
    }

    private async Task CreateRepositoryAsync()
    {
        Directory.CreateDirectory(Repo);
        await GitAsync("init", "-q", "-b", "main");
        await GitAsync("config", "core.autocrlf", "false");
        await GitAsync("config", "user.name", "Factory test");
        await GitAsync("config", "user.email", "test@example.com");
        Directory.CreateDirectory(Path.Combine(Repo, "docs"));
        File.WriteAllText(Path.Combine(Repo, "docs", "README.md"), "# Greeting service\n");
        await GitAsync("add", "docs");
        await GitAsync("commit", "-qm", "base");
    }

    private ProcessStartInfo ServerStartInfo(bool runners, bool alreadyLinked)
    {
        var start = StartInfo("dotnet", BrowserFixture.ServerDll, "--parent", Environment.ProcessId.ToString());
        if (alreadyLinked)
        {
            // Simulate a restart in a previously approved checkout, using the same path even through /var symlinks.
            File.WriteAllText(Path.Combine(Home, "workspaces", "demo-workspace", "repos.json"),
                JsonSerializer.Serialize(new[] { WorkspaceRepo.At(Repo) }, BoardJson.Options));
            start.ArgumentList.Add("--repo");
            start.ArgumentList.Add(Repo);
        }
        if (runners) start.ArgumentList.Add("--runners");
        start.Environment["KUGG_FACTORY_HOME"] = Home;
        // Never run an operator's installed scanner from a browser fixture.
        start.Environment["KUGG_SKILLSPECTOR"] = runners ? "" : ScannerPath;
        start.Environment["ANTHROPIC_API_KEY"] = "server-only";
        BrowserFixture.UseTestTools(start, _root);
        start.Environment["KUGG_TEST_GREETING"] = _greeting?.ToString();
        start.Environment["AI_AGENT"] = "codex";
        return start;
    }

    private async Task<BoardSnapshot> LoadSourceAsync(bool freshDemo, bool alreadyLinked)
    {
        var initial = await WaitForAsync(async () => await BoardsAsync() is { Length: > 0 } boards ? boards : null,
            "the server to create the initial board");
        Assert.Equal(freshDemo ? new[] { "orchestrator", "ux-factory", "bug-factory", "dark-factory" } : ["dark-factory"],
            initial.Select(board => board.WorkspaceId));
        var source = initial[0];
        if (!alreadyLinked)
        {
            Assert.Empty(source.Repositories);
            Assert.False(Directory.Exists(Path.Combine(Repo, ".agents")));
            Assert.False(Directory.Exists(Path.Combine(Repo, ".claude")));
            var attach = await PostAsync("/api/workspaces/repository", new { workspace = "demo-workspace", path = Repo });
            Assert.True(attach.Status == HttpStatusCode.OK, attach.Text);
            source = (await BoardsAsync())[0];
        }
        Assert.Single(source.Repositories);
        return source;
    }

    private ProcessStartInfo StartInfo(string executable, params string[] arguments)
    {
        var info = new ProcessStartInfo(executable) { WorkingDirectory = Repo, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return info;
    }

    public async Task<string> GitAsync(params string[] args)
    {
        var info = StartInfo("git", args);
        info.RedirectStandardOutput = info.RedirectStandardError = true;
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start git.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw;
        }
        var error = await stderr;
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', args)}: {error}");
        return await stdout;
    }

    public string Folder(string board) => Assert.Single(Directory.EnumerateDirectories(Path.Combine(Home, "workspaces"))
        .Select(dir => Workspaces.BoardFolder(new WorkspaceInfo(Path.GetFileName(dir), Path.GetFileName(dir), dir), board)), Directory.Exists);

    // Limit a search to the card and visit specified by its path, even when two boards have an identical card ID.
    public IEnumerable<string> CardFiles(string pattern)
    {
        var root = Path.Combine(Home, "cards");
        var parts = pattern.Split('/');
        foreach (var file in Directory.EnumerateFiles(root, parts[^1], SearchOption.AllDirectories))
        {
            var path = Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar);
            if (path.Length >= parts.Length && parts.Select((part, i) =>
                System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(part, path[path.Length - parts.Length + i], ignoreCase: false)).All(matches => matches))
                yield return file;
        }
    }

    internal async Task<BoardSnapshot[]> BoardsAsync()
    {
        if (_server == null) throw new InvalidOperationException("No server has been started.");
        if (_server.HasExited) throw new InvalidOperationException($"Packaged Kugg exited with code {_server.ExitCode}.");
        try
        {
            using var response = await _http.GetAsync("/api/boards", Cancellation);
            if (!response.IsSuccessStatusCode)
                throw new InvalidDataException($"Reading /api/boards returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Cancellation)}");
            var boards = await response.Content.ReadFromJsonAsync<BoardResponse>(BoardJson.Options, Cancellation);
            Assert.NotNull(boards);
            return boards.Repos.Where(board => board.ConfigurationError?.StartsWith("Could not read the board", StringComparison.Ordinal) != true).ToArray();
        }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.ConnectionError) { return []; }
        catch (TaskCanceledException) when (!Cancellation.IsCancellationRequested) { return []; }
    }

    public Task<BoardSnapshot> BoardAsync(string key) =>
        WaitForAsync(async () => (await BoardsAsync()).SingleOrDefault(board => board.WorkspaceId == key), $"board {key}");

    public async Task<string> AddBoardAsync(string key, bool template = true)
    {
        var result = await PostAsync("/api/board-editor/create", new {repository = Source.RepositoryId, id = key, name = key, template});
        Assert.True(result.Status == HttpStatusCode.OK, result.Text);
        return Folder(key);
    }

    public void AddAccessibilityReviewer()
    {
        var board = Folder("dark-factory");
        var skillDir = Path.Combine(board, "skills", "accessibility");
        Directory.CreateDirectory(skillDir);
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), "---\nname: Accessibility reviewer\naccess: read-only\n---\nReview accessibility.\n");
        var review = Path.Combine(board, "steps/review.yaml");
        File.WriteAllText(review, File.ReadAllText(review).Replace("routes:", "  - id: accessibility\n    skill: accessibility\nroutes:"));
    }

    public async Task<string> TransferBoardAsync(string key, string destination, string question)
    {
        var folder = await AddBoardAsync(key, template: false);
        WorkflowBoards.Transfer(folder, key, destination, question);
        return folder;
    }

    public async Task<ApiReply> PostAsync(string path, object payload)
    {
        // The dashboard requires a Content-Length for writes.
        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync(path, content, Cancellation);
        return new ApiReply(response.StatusCode, await response.Content.ReadAsStringAsync(Cancellation));
    }

    public async Task<ApiReply> GetAsync(string path, params (string Key, string Value)[] query)
    {
        var url = path + "?" + string.Join('&', query.Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));
        using var response = await _http.GetAsync(url, Cancellation);
        return new ApiReply(response.StatusCode, await response.Content.ReadAsStringAsync(Cancellation));
    }

    public async Task<string> GetTextAsync(string path, params (string Key, string Value)[] query)
    {
        var response = await GetAsync(path, query);
        Assert.Equal(HttpStatusCode.OK, response.Status);
        return response.Text;
    }

    public async Task<JsonObject> MapAsync(params (string Key, string Value)[] query) =>
        JsonNode.Parse(await GetTextAsync("/guide/map", query))?.AsObject() ?? throw new InvalidDataException("Missing guide map.");

    public Task<ApiReply> StartAsync(string workspace, string request, string? tool = "codex", string? model = "gpt-5.5", string? reference = null, bool auto = false, bool useCheckout = true) =>
        PostAsync("/api/workspace/run", new {workspace, request, tool, model, reference, auto,
            repository = useCheckout && workspace.Split('/')[0] == Source.Id.Split('/')[0] ? Source.Repositories.SingleOrDefault()?.Identity : null});

    public async Task<HttpStatusCode> SubmitAsync(string workspace, Card card, string? answer = null, bool cancel = false,
        string? consult = null, bool remember = false, bool stop = false, DateTimeOffset? interruptedAt = null)
    {
        Assert.NotNull(card.Workflow);
        var result = await PostAsync("/api/workspace/answer", new {workspace, job = card.Id, visit = card.Workflow.Visit,
            answer = answer ?? (cancel ? "" : "Approved."), cancel, consult, remember, stop, interruptedAt});
        if (result.Status != HttpStatusCode.Accepted)
            TestContext.Current.TestOutputHelper?.WriteLine($"Card {card.Id} returned {(int)result.Status}: {result.Text}");
        return result.Status;
    }

    public async Task<Card> RunAsync(string workspace, string request, string? model = "gpt-5.5", string? reference = null, bool auto = false)
    {
        var result = await StartAsync(workspace, request, model: model, reference: reference, auto: auto);
        Assert.True(result.Status == HttpStatusCode.Accepted, result.Text);
        return await SettledAsync(workspace, result.Text);
    }

    /// <summary>A card whose intake suggested a rejection that the owner accepted by cancelling. An answer has it looked at again.</summary>
    public async Task<Card> RejectAsync(string workspace)
    {
        var asked = await RunAsync(workspace, "Reject duplicate");
        Assert.Equal("needs-human", asked.Stage);
        Assert.Equal("rejected", asked.Workflow!.Destination);
        Assert.Equal(HttpStatusCode.Accepted, await SubmitAsync(workspace, asked, cancel: true));
        var closed = await SettledAsync(workspace, asked.Id);
        Assert.Equal("rejected", closed.Stage);
        return closed;
    }

    public Task<Card> NextStopAsync(int after = 0) =>
        WaitForAsync(async () =>
        {
            foreach (var board in await BoardsAsync())
            {
                var entry = board.Jobs.SingleOrDefault();
                if (entry == null || entry.Live || entry.Job.Workflow!.Visit <= after) continue;
                Assert.True(entry.Job.Stage != "failed", entry.Job.Note);
                if (entry.Job.Stage is "needs-human" or "merged" or "rejected") return entry.Job;
            }
            return null;
        }, "the card to finish or ask for help", seconds: 100, pollMilliseconds: 350);

    public Task<Card> SettledAsync(string workspace, string cardId) =>
        WaitForAsync(async () =>
        {
            var board = (await BoardsAsync()).SingleOrDefault(b => b.Id == workspace);
            var entry = board?.Jobs.SingleOrDefault(e => e.Job.Id == cardId);
            return entry is { Live: false, Job.Stage: "needs-human" or "done" or "merged" or "failed" or "rejected" or "stopped" } ? entry.Job : null;
        }, $"card {cardId} to settle on {workspace}", seconds: 100, pollMilliseconds: 1000);

    public static async Task<T> WaitForAsync<T>(Func<Task<T?>> read, string condition, int seconds = 30, int pollMilliseconds = 125) where T : class
    {
        var started = Stopwatch.StartNew();
        do
        {
            Cancellation.ThrowIfCancellationRequested();
            if (await read() is { } result) return result;
            await Task.Delay(TimeSpan.FromMilliseconds(pollMilliseconds), Cancellation);
        } while (started.Elapsed < TimeSpan.FromSeconds(seconds));
        throw new TimeoutException($"Timed out waiting for {condition}.");
    }

    public static Task UntilAsync(Func<Task<bool>> condition, [CallerArgumentExpression(nameof(condition))] string description = "") =>
        WaitForAsync(async () => await condition() ? description : null, description);

    public async Task CheckUiAsync(BrowserFixture browser, string mode, string? id = null)
    {
        await using var context = await browser.NewContextAsync();
        await LiveChecks.RunAsync(await context.NewPageAsync(), Url, mode, id, Home);
    }

    private void ClearReadOnlyFiles()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            var attributes = File.GetAttributes(file);
            if (attributes.HasFlag(FileAttributes.ReadOnly))
                File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_server != null)
            {
                if (!_server.HasExited) _server.Kill(entireProcessTree: true);
                // A descendant can still hold a redirected pipe after the server process has exited.
                if (!_server.WaitForExit(10_000)) throw new TimeoutException("The test dashboard server did not exit after termination.");
            }
        }
        finally
        {
            _server?.Dispose();
            _http.Dispose();
            var cleanup = Stopwatch.StartNew();
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                if (OperatingSystem.IsWindows()) ClearReadOnlyFiles();
                    Directory.Delete(_root, recursive: true);
                    break;
                }
                catch (Exception e) when (cleanup.Elapsed < TimeSpan.FromSeconds(15) && e is IOException or UnauthorizedAccessException)
                {
                    await Task.Delay(Math.Min(1000, 150 * (attempt + 1)), CancellationToken.None);
                }
            }
        }
    }
}

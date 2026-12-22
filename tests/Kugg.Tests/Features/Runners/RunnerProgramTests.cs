using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;

namespace Kugg.Tests.Features.Runners;

/// <summary>The runner as a program of its own, in a Kugg folder of its own and with its own clone
/// of the repository: it shares no file with the server. The server is the test's dashboard.</summary>
public sealed class RunnerProgramTests
{
    private const string Remote = "https://github.com/org/greetings.git";

    internal static string Built(string project, string dll)
    {
        var configuration = typeof(RunnerProgramTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        var kugg = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        return Path.Combine(kugg, project, "bin", configuration, "net11.0", dll);
    }

    /// <summary>What the runner's agents wrote to their logs, for a test that fails.</summary>
    private static string AgentLogs(string home) =>
        string.Join("\n", Directory.EnumerateFiles(home, "*.log", SearchOption.AllDirectories).Select(log => $"{Path.GetFileName(log)}:\n{File.ReadAllText(log)}"));

    private static async Task GitAsync(string folder, string command) =>
        Assert.True((await new GitCli(new ProcessRunner()).RunAsync(folder, command, TestContext.Current.CancellationToken)).Succeeded, command);

    private static void AddCommitSkill(SampleRepository sample)
    {
        var board = Kugg.Infrastructure.Home.BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key);
        var step = Path.Combine(board, "steps", "work.yaml");
        File.WriteAllText(step, File.ReadAllText(step)
            .Replace("agents:\n", "execution: sequential\nagents:\n")
            .Replace("routes:\n", "    access: write\n  - id: commit\n    skill: workflow/git-commit\nroutes:\n"));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [Trait("Category", "Smoke")]
    public async Task Card_RunsToItsEnd_When_TheServerHasNoCheckoutOfItsRepository(bool personalCli, bool exporting)
    {
        // Arrange: the worker has a clone; the server keeps the board and has none of the code.
        using var sample = await SampleRepository.CreateAsync("docs", Remote, ("work", "done"));
        AddCommitSkill(sample);
        var (clone, home, start) = await RunnerSetupAsync(sample);
        const string owner = "Renée";
        await GitAsync(clone, $"config user.name {owner}");
        sample.ForgetCheckout();
        WorkspaceRepos.AttachRunner(sample.Workspace, RepoAddress.Normalize(Remote));
        // Exercise the standalone runner while the in-process runner test's listener is active.
        using var listener = personalCli ? null : RecordingLogger.ListenToRunnerActivities();
        await using var dashboard = await McpDashboard.StartAsync(sample.Home, runnerLease: TimeSpan.FromMinutes(1));
        if (personalCli)
        {
            start.ArgumentList[0] = Built("src/Kugg.Cli", "kugg.dll");
            start.ArgumentList.Insert(1, "runner");
        }
        start.ArgumentList.Add("--server");
        start.ArgumentList.Add(dashboard.Server.Url);
        await using var receiver = await OtlpReceiver.StartAsync(TestContext.Current.CancellationToken);
        OtlpReceiver.Configure(start, receiver.Endpoint);
        start.Environment["OTEL_EXPORTER_OTLP_HEADERS"] = "x-test=runner-only";
        start.Environment["KUGG_TOKEN_FILE"] = Path.Combine(home, "runner-only.token");
        start.Environment["IDENTITY__CLIENTSECRET"] = "test-runner-only";
        using var runner = Process.Start(start)!;
        var transcript = Transcript(runner);
        try
        {
            if (!exporting) await receiver.StopAsync(TestContext.Current.CancellationToken);
            // Act: the card names its repository by address and who starts it.
            var card = await NewCardAsync(dashboard, sample, owner);
            var created = sample.Card(card);
            var sut = await EndedAsync(sample, card, transcript);

            // Assert: the card knew its repository from the start, the worker said which branch it starts from, and the work is in the worker's clone.
            Assert.Equal(("github.com/org/greetings", owner, ""), (created.Repo, created.StartedBy, created.Base));
            // Read the logs only after a failure. A finished runner is already removing them.
            if (sut.Stage != "done") Assert.Fail($"{sut.Stage}: {sut.Note}\nRunner:\n{transcript}\n{AgentLogs(home)}");
            var deliveredLogs = AgentLogs(sample.Store.JobDirectory(card));
            Assert.Contains("💬 Läser sökvägen 東京 🚀", deliveredLogs);
            Assert.Contains("Kontrollerar ändringen 🧪", deliveredLogs);
            Assert.Equal("main", sut.Base);
            Assert.False(Directory.Exists(sut.Worktree));
            Assert.Contains(sut.Steps, step => step.TraceId?.Length == 32);
            Assert.DoesNotContain(sut.Events, e => e.Text.StartsWith("Worktree not released", StringComparison.Ordinal));
            var log = await new GitCli(new ProcessRunner()).RunAsync(clone, $"log --format=%s -1 {sut.Branch}", TestContext.Current.CancellationToken);
            Assert.Equal($"workspace({card}): changes", log.Output.Trim());
            if (!exporting) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            while (!receiver.Found("logs", "StepTaken") || !receiver.Found("traces", "invoke_agent")
                || !receiver.Found("metrics", "kugg.agent.attempts"))
                await Task.Delay(100, timeout.Token);
            foreach (var signal in new[] { "logs", "traces", "metrics" })
            {
                Assert.True(receiver.Found(signal, "sample-pod"), signal);
                Assert.True(receiver.Found(signal, personalCli ? "personal" : "standalone"), signal);
                foreach (var value in new[] { card, owner, clone, "Läser sökvägen" })
                    Assert.False(receiver.Found(signal, value), signal);
            }
        }
        finally
        {
            if (!runner.HasExited) runner.Kill(entireProcessTree: true);
            await runner.WaitForExitAsync(CancellationToken.None);
        }
    }

    /// <summary>The runner's own clone, Kugg folder and agent CLIs, and how its program is started (without the server's address).</summary>
    private static async Task<(string Clone, string Home, ProcessStartInfo Start)> RunnerSetupAsync(SampleRepository sample)
    {
        var clone = Path.Combine(sample.Root, "runner-clone");
        var home = Directory.CreateDirectory(Path.Combine(sample.Root, "runner-home")).FullName;
        var bin = Directory.CreateDirectory(Path.Combine(sample.Root, "bin")).FullName;
        var remote = Path.Combine(sample.Root, "origin.git");
        await GitAsync(sample.Root, $"clone -q --bare \"{sample.Repo}\" \"{remote}\"");
        await GitAsync(sample.Root, $"clone -q \"{remote}\" \"{clone}\"");
        foreach (var command in new[] { $"remote set-url origin {Remote}", $"config \"url.{new Uri(remote).AbsoluteUri}.insteadOf\" {Remote}",
            "config user.name Test", "config user.email test@example.com" })
            await GitAsync(clone, command);
        // Every agent CLI the runner could start is the test agent: it must never reach one installed on this machine.
        foreach (var tool in AgentCli.Supported)
        {
            if (OperatingSystem.IsWindows())
                File.WriteAllText(Path.Combine(bin, tool + ".cmd"), $"@echo off\r\ndotnet \"%KUGG_TEST_AGENT_DLL%\" {tool} %*\r\n");
            else
            {
                File.WriteAllText(Path.Combine(bin, tool), $"#!/bin/sh\nexec dotnet \"$KUGG_TEST_AGENT_DLL\" {tool} \"$@\"\n");
                File.SetUnixFileMode(Path.Combine(bin, tool), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { Built("src/Kugg.Runner", "Kugg.Runner.dll"), "--repo", clone },
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = sample.Root,
        };
        start.Environment["KUGG_FACTORY_HOME"] = home;
        start.Environment["KUGG_TEST_AGENT_DLL"] = Built("tests/Kugg.TestAgent", "Kugg.TestAgent.dll");
        start.Environment["PATH"] = bin + Path.PathSeparator + start.Environment["PATH"];
        return (clone, home, start);
    }

    private static System.Text.StringBuilder Transcript(Process runner)
    {
        var transcript = new System.Text.StringBuilder();
        void Log(object sender, DataReceivedEventArgs entry) { lock (transcript) transcript.AppendLine(entry.Data); }
        runner.OutputDataReceived += Log;
        runner.ErrorDataReceived += Log;
        runner.BeginOutputReadLine();
        runner.BeginErrorReadLine();
        return transcript;
    }

    private static async Task<string> NewCardAsync(McpDashboard dashboard, SampleRepository sample, string owner = "Test", string request = "Write a greeting")
    {
        var created = await dashboard.Client.CallToolAsync("create_card",
            new Dictionary<string, object?> { ["board"] = sample.BoardId, ["request"] = request, ["cli"] = "codex", ["repo"] = Remote, ["startedBy"] = owner },
            cancellationToken: TestContext.Current.CancellationToken);
        var text = ((ModelContextProtocol.Protocol.TextContentBlock)created.Content.Single()).Text;
        Assert.True(created.IsError != true, text);
        return JsonDocument.Parse(text).RootElement.GetProperty("card").GetString()!;
    }

    private static async Task<Card> EndedAsync(SampleRepository sample, string card, System.Text.StringBuilder transcript)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            while (sample.Card(card) is { Ended: null, Stage: not Stage.Failed }) await Task.Delay(100, limit.Token);
        }
        catch (OperationCanceledException) { Assert.Fail($"The card stayed in {sample.Card(card).Stage}. Runner:\n{transcript}"); }
        return sample.Card(card);
    }

    [Fact]
    public async Task Card_RunsToItsEnd_When_TheRunnerIsAnotherProgramInItsOwnFolderWithItsOwnClone()
    {
        // Arrange: the server's repository and board; the runner's clone, Kugg folder and agent CLI.
        using var sample = await SampleRepository.CreateAsync("placement-agent", Remote, ("work", "check"), ("check", "done"));
        var (clone, home, start) = await RunnerSetupAsync(sample);
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        start.ArgumentList.Add("--server");
        start.ArgumentList.Add(dashboard.Server.Url);
        using var runner = Process.Start(start)!;
        var transcript = Transcript(runner);
        try
        {
            // The full request travels to both steps in a separate worker process.
            const string request = "表单验证 · 안녕하세요 · Grüß dich · Cafe\u0301 · مرحبًا · 👩🏽‍💻";
            var card = await NewCardAsync(dashboard, sample, request: request);
            var sut = await EndedAsync(sample, card, transcript);

            // Assert: the server has the card's end and both steps' reports, and made no worktree itself.
            // Read the logs only after a failure. A finished runner is already removing them.
            if (sut.Stage != "done") Assert.Fail($"{sut.Stage}: {sut.Note}\nRunner:\n{transcript}\n{AgentLogs(home)}");
            var reports = Directory.EnumerateFiles(sample.Store.JobDirectory(card), "placement-agent.md", SearchOption.AllDirectories).Order().ToList();
            Assert.Equal(2, reports.Count);
            Assert.All(reports, report => Assert.Contains($"Read card: {request}.", File.ReadAllText(report)));
            Assert.Equal("codex", sut.Tool);
            Assert.Equal(2, sut.Steps.Count);
            Assert.False(Directory.Exists(sut.Worktree));
            // Check where the agent actually ran, even if the worker has already removed its copy.
            var expected = await new GitCli(new ProcessRunner()).RunAsync(clone, "rev-parse --path-format=absolute --git-common-dir", TestContext.Current.CancellationToken);
            Assert.True(expected.Succeeded, expected.Combined);
            var jobs = new HashSet<string>();
            foreach (var report in reports)
            {
                var location = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(Path.GetDirectoryName(report)!, "placement.json")));
                Assert.True(WorkspaceRepos.SamePath(expected.Output.Trim(), location.GetProperty("git").GetString()!));
                var job = location.GetProperty("job").GetString()!;
                Assert.StartsWith(Path.Combine(home, "runner-cache") + Path.DirectorySeparatorChar, job);
                Assert.True(jobs.Add(job), "Each assignment needs its own private copy.");
            }
            Assert.False(Directory.Exists(Path.Combine(home, "cards")));
            Assert.True(Directory.Exists(Path.Combine(home, "workspaces", sample.Workspace.Id)));
        }
        finally
        {
            if (!runner.HasExited) runner.Kill(entireProcessTree: true);
            await runner.WaitForExitAsync(CancellationToken.None);
        }
    }
}

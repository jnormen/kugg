using System.Text.RegularExpressions;
using Kugg.Domain.Cards;
using Kugg.Features.Runners;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Processes;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kugg.Tests.Features.CardExecution;

/// <summary>What an agent sees as the job's own changes. The runner fetches the base branch and starts the
/// job there, and nothing moves the local branch of that name.</summary>
public sealed class ComparisonBaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<string> GitAsync(string folder, string arguments)
    {
        var result = await new ProcessRunner().CaptureAsync("git", arguments, folder, Token);
        Assert.True(result.Succeeded, $"git {arguments}\n{result.Combined}");
        return result.Output.Trim();
    }

    private static async Task CommitAsync(string folder, string file)
    {
        File.WriteAllText(Path.Combine(folder, file), "content\n");
        await GitAsync(folder, $"add {file}");
        await GitAsync(folder, $"-c user.name=Test -c user.email=test@example.com -c commit.gpgSign=false commit -q -m {file}");
    }

    /// <summary>Run one job in a clone whose local main is one commit behind, and give the agent's commands to the shell.</summary>
    private static async Task<Dictionary<string, string[]>> ChangesAsync(bool hosted, Func<string, IEnumerable<(string Name, string Command)>> commands)
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        if (hosted)
        {
            var origin = Path.Combine(sample.Root, "origin.git");
            await GitAsync(sample.Root, $"init -q --bare -b main \"{origin}\"");
            await GitAsync(sample.Repo, $"remote add origin \"{origin}\"");
            await GitAsync(sample.Repo, "push -q origin main");
            var colleague = Path.Combine(sample.Root, "colleague");
            await GitAsync(sample.Root, $"clone -q \"{origin}\" \"{colleague}\"");
            await CommitAsync(colleague, "colleague.txt");
            await GitAsync(colleague, "push -q origin main");
        }
        else await CommitAsync(sample.Repo, "colleague.txt");
        var changes = new Dictionary<string, string[]>();
        var agent = new RecordingAgent(async (options, token) =>
        {
            await CommitAsync(options.WorkingDirectory, "mine.txt");
            foreach (var (name, command) in commands(await File.ReadAllTextAsync(options.PromptFile, token)))
            {
                var script = Path.Combine(sample.Root, "command.sh");
                await File.WriteAllTextAsync(script, command + "\n", token);
                var result = await new ProcessRunner().CaptureAsync("bash", $"\"{script.Replace('\\', '/')}\"", options.WorkingDirectory, token);
                Assert.True(result.Succeeded, $"{name}: {command}\n{result.Combined}");
                changes.Add(name, result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
            return "completed";
        });
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        using var http = new HttpClient();
        var id = await sample.CreateCardAsync(dashboard, sample.Repo);
        var runner = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => agent, Clis = ["claude"], PulseEvery = TimeSpan.FromMilliseconds(100),
        };
        await runner.RunOnceAsync(20, Token);
        var card = await sample.CardWhenAsync(id, card => card.Ended != null || card.Stage == Stage.Failed);
        Assert.True(card.Stage == "done", card.Note);
        return changes;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PackagedDiffCommandsShowOnlyTheJobsOwnChanges(bool hosted)
    {
        // Arrange
        var commands = KuggSkills.GlobalFiles().Where(file => file.RelativePath.EndsWith("/SKILL.md", StringComparison.Ordinal))
            .SelectMany(file => Regex.Matches(System.Text.Encoding.UTF8.GetString(file.Content), @"`(git diff [^`]*\{\{base\}\}[^`]*)`")
                .Select((match, index) => (Name: $"{file.RelativePath}#{index}", Command: match.Groups[1].Value)))
            .Select(entry => (entry.Name, entry.Command.Replace("{{base}}", "main").Replace("git diff", "git diff --name-only").Replace(" --stat", "")))
            .ToList();

        // Act
        var sut = await ChangesAsync(hosted, _ => commands);

        // Assert
        Assert.NotEmpty(sut);
        Assert.All(sut, entry => Assert.True(entry.Value is ["mine.txt"], $"{entry.Key} shows {string.Join(", ", entry.Value)}"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThePromptSaysWhereTheJobsOwnChangesStart(bool hosted)
    {
        // Act
        var sut = await ChangesAsync(hosted, prompt =>
            [("prompt", $"git diff --name-only $({Regex.Match(prompt, @"`(git merge-base [^`]+)`").Groups[1].Value}) HEAD")]);

        // Assert
        Assert.Equal(["mine.txt"], Assert.Single(sut).Value);
    }
}

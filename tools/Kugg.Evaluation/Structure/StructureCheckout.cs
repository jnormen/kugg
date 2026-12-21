using Kugg.Infrastructure.Processes;

namespace Kugg.Evaluation.Structure;

/// <summary>A throwaway Git worktree of one revision with the plan's instructions. Its starting tree is
/// recorded without a commit, so changed files are measured against it.</summary>
internal sealed class StructureCheckout : IAsyncDisposable
{
    private const string Scratch = ".eval-tmp";
    private static readonly ProcessRunner Runner = new();
    private readonly string _repo;
    private string _baseline = "";

    private StructureCheckout(string repo, string folder)
    {
        _repo = repo;
        Folder = folder;
    }

    public string Folder { get; }

    /// <summary>Temporary and tool folders inside the checkout, the only place the agent may write.</summary>
    public IReadOnlyDictionary<string, string> AgentEnvironment => new Dictionary<string, string>
    {
        ["TEMP"] = Path.Combine(Folder, Scratch), ["TMP"] = Path.Combine(Folder, Scratch), ["TMPDIR"] = Path.Combine(Folder, Scratch),
        ["DOTNET_CLI_HOME"] = Path.Combine(Folder, Scratch, "dotnet"), ["DOTNET_NOLOGO"] = "1", ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
        ["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1", ["MSBUILDDISABLENODEREUSE"] = "1",
    };

    /// <summary>A detached checkout of <paramref name="commit"/>. <paramref name="hidden"/> is a folder below the repository,
    /// such as the plan with its hidden tests and solutions, that the agent must not find.</summary>
    public static async Task<StructureCheckout> CreateAsync(string repo, string commit, string instructions, string? hidden, CancellationToken token)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"kugg-structure-{Guid.NewGuid():N}"[..28]);
        await Git(repo, $"worktree add --detach \"{folder}\" {commit}", token);
        var checkout = new StructureCheckout(repo, folder);
        try
        {
            var shared = (await Git(repo, $"ls-tree --name-only {instructions} AGENTS.md .agents", token)).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            if (shared.Length > 0) await Git(folder, $"checkout {instructions} -- {string.Join(' ', shared)}", token);
            if (hidden != null && Directory.Exists(Path.Combine(folder, hidden))) Directory.Delete(Path.Combine(folder, hidden), true);
            Directory.CreateDirectory(Path.Combine(folder, Scratch, "dotnet"));
            checkout._baseline = await checkout.TreeAsync(token);
            return checkout;
        }
        catch
        {
            await checkout.DisposeAsync();
            throw;
        }
    }

    /// <summary>Tracked and new files that differ from the starting tree, ignoring build output and scratch space.</summary>
    public async Task<string[]> ChangedFilesAsync(CancellationToken token)
    {
        await TreeAsync(token);
        var names = await Git(Folder, $"diff --cached --name-only {_baseline} -- . \":(exclude){Scratch}\"", token);
        return names.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public async Task<string> PatchAsync(CancellationToken token)
    {
        await TreeAsync(token);
        return await Git(Folder, $"diff --cached {_baseline} -- . \":(exclude){Scratch}\"", token);
    }

    public Task ApplyAsync(string patch, CancellationToken token) => Git(Folder, $"apply --whitespace=nowarn \"{patch}\"", token);

    public void Place(string source, string destination)
    {
        var target = Path.Combine(Folder, destination.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target, true);
    }

    public void Remove(string destination) => File.Delete(Path.Combine(Folder, destination.Replace('/', Path.DirectorySeparatorChar)));

    public async Task<ProcessResult> DotnetAsync(string arguments, TimeSpan limit, CancellationToken token)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
        timer.CancelAfter(limit);
        return await Runner.CaptureAsync("dotnet", arguments, Folder, timer.Token,
            new Dictionary<string, string> { ["DOTNET_NOLOGO"] = "1", ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1", ["MSBUILDDISABLENODEREUSE"] = "1" });
    }

    public async ValueTask DisposeAsync()
    {
        try { await Git(_repo, $"worktree remove --force \"{Folder}\"", CancellationToken.None); }
        catch (InvalidOperationException)
        {
            if (Directory.Exists(Folder)) Directory.Delete(Folder, true);
            await Git(_repo, "worktree prune", CancellationToken.None);
        }
    }

    private async Task<string> TreeAsync(CancellationToken token)
    {
        await Git(Folder, $"add -A -- . \":(exclude){Scratch}\"", token);
        return (await Git(Folder, "write-tree", token)).Trim();
    }

    internal static async Task<string> Git(string folder, string arguments, CancellationToken token)
    {
        var result = await Runner.CaptureAsync("git", arguments, folder, token,
            new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0", ["GIT_OPTIONAL_LOCKS"] = "0" });
        return result.ExitCode == 0 ? result.Output : throw new InvalidOperationException($"git {arguments}: {result.Error.Trim()}");
    }
}

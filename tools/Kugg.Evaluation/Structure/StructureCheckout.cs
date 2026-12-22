using Kugg.Infrastructure.Processes;

namespace Kugg.Evaluation.Structure;

/// <summary>A throwaway copy of one revision with the plan's instructions, in a repository of its own with no
/// history, refs or remotes, so Git cannot reveal other revisions or the plan. Its starting tree is recorded
/// without a commit, so changed files are measured against it.</summary>
internal sealed class StructureCheckout : IAsyncDisposable
{
    private const string Scratch = ".eval-tmp";
    private static readonly ProcessRunner Runner = new();
    private string _baseline = "";

    internal StructureCheckout(string folder) => Folder = folder;

    public string Folder { get; }

    /// <summary>Temporary and tool folders inside the checkout, the only place the agent may write.</summary>
    public IReadOnlyDictionary<string, string> AgentEnvironment => new Dictionary<string, string>
    {
        ["TEMP"] = Path.Combine(Folder, Scratch), ["TMP"] = Path.Combine(Folder, Scratch), ["TMPDIR"] = Path.Combine(Folder, Scratch),
        ["DOTNET_CLI_HOME"] = Path.Combine(Folder, Scratch, "dotnet"), ["DOTNET_NOLOGO"] = "1", ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
        // On Windows dotnet otherwise adds every new CLI home to the owner's saved PATH.
        ["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"] = "0",
        ["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1", ["MSBUILDDISABLENODEREUSE"] = "1",
    };

    /// <summary>A detached checkout of <paramref name="commit"/>. <paramref name="hidden"/> is a folder below the repository,
    /// such as the plan with its hidden tests and solutions, that the agent must not find.</summary>
    public static async Task<StructureCheckout> CreateAsync(string repo, string commit, string instructions, string? hidden, CancellationToken token)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"kugg-structure-{Guid.NewGuid():N}"[..28])).FullName;
        var checkout = new StructureCheckout(folder);
        try
        {
            await ExtractAsync(repo, commit, [], folder, token);
            var shared = (await Git(repo, $"ls-tree --name-only {instructions} AGENTS.md .agents", token)).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            foreach (var path in shared.Where(p => Directory.Exists(Path.Combine(folder, p)))) Delete(Path.Combine(folder, path));
            if (shared.Length > 0) await ExtractAsync(repo, instructions, shared, folder, token);
            if (hidden != null && Directory.Exists(Path.Combine(folder, hidden))) Delete(Path.Combine(folder, hidden));
            await Git(folder, "init -q", token);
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

    public ValueTask DisposeAsync()
    {
        if (Directory.Exists(Folder)) Delete(Folder);
        return ValueTask.CompletedTask;
    }

    // The archive is written inside the checkout and named relatively: GNU tar reads "C:\..." as a remote host.
    private static async Task ExtractAsync(string repo, string treeish, IEnumerable<string> paths, string folder, CancellationToken token)
    {
        const string archive = ".kugg-structure.tar";
        try
        {
            await Git(repo, $"archive --format=tar -o \"{Path.Combine(folder, archive)}\" {treeish} {string.Join(' ', paths)}", token);
            var result = await Runner.CaptureAsync("tar", $"-xf {archive}", folder, token);
            if (result.ExitCode != 0) throw new InvalidOperationException($"tar -xf: {result.Error.Trim()}");
        }
        finally
        {
            File.Delete(Path.Combine(folder, archive));
        }
    }

    // Git marks its objects read-only, which Directory.Delete refuses on Windows.
    private static void Delete(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, true);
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

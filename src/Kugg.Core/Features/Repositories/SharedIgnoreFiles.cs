using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;

namespace Kugg.Features.Repositories;

/// <summary>What the .gitignore files on a repository's shared branch ignore. A job can change the files in
/// its own worktree and force a file in, so the worktree cannot answer this.</summary>
internal static class SharedIgnoreFiles
{
    internal static async Task<IReadOnlyList<string>> IgnoredAsync(GitCli git, string repo, string revision, IReadOnlyCollection<string> paths, CancellationToken token)
    {
        if (paths.Count == 0) return [];
        async Task<string> Read(string folder, string arguments)
        {
            var result = await git.RunAsync(folder, arguments, token);
            return result.Succeeded ? result.Output : throw new IOException("Cannot read the repository's ignore files. " + result.Combined);
        }
        var files = (await Read(repo, $"ls-tree -r --name-only --full-tree -z {revision}")).Split('\0')
            .Where(path => path == ".gitignore" || path.EndsWith("/.gitignore", StringComparison.Ordinal)).ToList();
        if (files.Count == 0) return [];
        // An empty repository keeps the person's own excludes out of the answer.
        var folder = Directory.CreateTempSubdirectory("kugg-ignore-").FullName;
        try
        {
            await Read(folder, "init -q --template=");
            foreach (var path in files)
            {
                var target = Path.Combine(folder, path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await File.WriteAllTextAsync(target, await Read(repo, $"show \"{revision}:{path}\""), token);
            }
            var none = Path.Combine(folder, ".git", "no-excludes");
            var answer = await new ProcessRunner().CaptureAsync("git", $"-c \"core.excludesFile={none}\" check-ignore --no-index --stdin -z", folder, token,
                inputLine: string.Join('\0', paths) + '\0', outputEncoding: System.Text.Encoding.UTF8);
            // 1 means that none of them is ignored.
            if (answer.ExitCode is not (0 or 1)) throw new IOException("Cannot check the repository's ignore files. " + answer.Combined);
            return [.. answer.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(paths.Contains)];
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}

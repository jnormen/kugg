using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Repositories;

/// <summary>Kugg's own copies of repositories this computer has no checkout of. Each is cloned once,
/// with the Git sign-in of the person running it, and only fetched after that.</summary>
internal sealed class RepoClones(ProcessRunner processes, string? folder = null)
{
    private readonly GitCli _git = new(processes) { NetworkTimeout = TimeSpan.FromHours(1) };

    internal string Folder { get; } = folder ?? Path.Combine(KuggHome.WorkFolder, "repos");

    /// <summary>More options for <c>git clone</c>. A test redirects an address to a local repository.</summary>
    internal string Options { get; init; } = "";
    internal bool UseSsh { get; init; } = true;

    internal async Task<string> EnsureAsync(string repository, CancellationToken token)
    {
        var addresses = Addresses(repository);
        var path = Path.Combine([Folder, .. repository.Split('/')]);
        var parent = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(parent);
        await using var hold = await ExclusiveFile.OpenAsync(path + ".lock", TimeSpan.FromHours(1), token);
        if (RepoAddress.Of(path) == repository) return path;
        if (Directory.Exists(path)) throw new InvalidOperationException($"{path} is not a clone of {repository}. Move the folder away, then resume the job.");
        List<string> errors = [];
        foreach (var address in UseSsh ? addresses : addresses[..1])
        {
            // A clone that stops halfway must never be taken for a finished one.
            var partial = $"{path}.{Guid.NewGuid():N}.partial";
            try
            {
                var cloned = await _git.RunAsync(parent, $"clone {Options} \"{address}\" \"{partial}\"", token);
                if (cloned.Succeeded)
                {
                    Directory.Move(partial, path);
                    return path;
                }
                errors.Add(cloned.Combined.Trim());
            }
            finally { Remove(partial); }
        }
        throw new InvalidOperationException($"This computer has no copy of {repository} and could not clone it. Check that Git can sign in to it here, " +
            $"or clone it yourself and run 'kugg checkout --register' in it. Then resume the job. {string.Join(" ", errors)}");
    }

    /// <summary>The addresses to clone a repository from, by its identity. HTTPS uses the saved sign-in, SSH the computer's key.</summary>
    internal static string[] Addresses(string repository)
    {
        var parts = repository.Split('/');
        if (RepoAddress.IsCheckoutPath(repository) || parts.Length < 2 || parts.Any(part => part is "" or "." or ".." || part.StartsWith('-')) ||
            !parts[0].All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') ||
            !repository.All(c => char.IsLetterOrDigit(c) || c is '/' or '.' or '-' or '_' or '~' or '%' or '+'))
            throw new InvalidDataException($"'{repository}' is not a repository address that Kugg can clone.");
        var ssh = parts is ["dev.azure.com", var organization, var project, "_git", var name]
            ? $"git@ssh.dev.azure.com:v3/{organization}/{project}/{name}" : $"git@{parts[0]}:{string.Join('/', parts[1..])}";
        return [$"https://{repository}", ssh];
    }

    private static void Remove(string folder)
    {
        if (!Directory.Exists(folder)) return;
        try
        {
            // Git marks its object files read-only, which stops deletion on Windows.
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Its name says it is unfinished, and nothing uses it.
        }
    }
}

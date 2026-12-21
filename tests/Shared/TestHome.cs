using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Kugg.Features.Boards.Drafts;
using Kugg.Features.Boards.Installation;
using Kugg.Features.Repositories;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;

[assembly: Xunit.v3.Parallelization(MaxThreads = 4)]

namespace Kugg.Tests.Shared;

/// <summary>The tests keep their cards, boards and teams in a factory folder of their own, never in the
/// one on this machine: set once, before any test reads it, and inherited by every process they start.</summary>
internal static class TestHome
{
    internal static string? Postgres { get; private set; }

#pragma warning disable CA2255 // A test assembly sets up its own process before its tests run.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Isolate()
    {
        // Only the in-process server may use the disposable test database.
        // Git, agent shims and separate runners must never inherit its credentials.
        Postgres = Environment.GetEnvironmentVariable("KUGG_TEST_POSTGRES");
        Environment.SetEnvironmentVariable("KUGG_TEST_POSTGRES", null);

        // Keep the factory and its workspaces on the same physical path. macOS
        // otherwise puts both under /var, a link excluded from local recovery.
        if (OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("TMPDIR") is { } temp
            && temp.StartsWith("/var/", StringComparison.Ordinal)
            && Directory.ResolveLinkTarget("/var", true) is { } target)
            Environment.SetEnvironmentVariable("TMPDIR", Path.Combine(target.FullName, temp["/var/".Length..]));
        var home = Directory.CreateTempSubdirectory("kugg-test-home-");
        // Reproduce startup with existing agent metadata, even on a clean machine.
        home.CreateSubdirectory(Path.Combine("workspaces", ".agents"));
        Environment.SetEnvironmentVariable("KUGG_FACTORY_HOME", home.FullName);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { home.Delete(recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Test home cleanup failed ({e.GetType().Name}).");
            }
        };
    }
}

/// <summary>A workspace of the test's own for a checkout: tests run side by side in one factory folder, and
/// would otherwise share the default workspace and each other's boards.</summary>
internal static class TestWorkspace
{
    // Only directories allocated by this fixture are removed at checkout teardown.
    private static readonly ConcurrentDictionary<string, WorkspaceInfo> Owned = new();

    public static Kugg.Features.WorkspaceFolders.WorkspaceInfo Join(string root)
    {
        var workspace = Kugg.Features.WorkspaceFolders.Workspaces.Create("Test " + Guid.NewGuid().ToString("N")[..8]);
        Kugg.Features.WorkspaceFolders.WorkspaceRepos.Add(workspace, root);
        Owned[root] = workspace;
        return workspace;
    }

    /// <summary>A new temporary folder that belongs to a workspace of its own.</summary>
    public static string NewCheckout(string prefix)
    {
        var root = Directory.CreateTempSubdirectory(prefix).FullName;
        Join(root);
        return root;
    }

    // Keep the advertised repository identity while fetching from a real, isolated origin.
    public static async Task RedirectOriginAsync(string repo, string address)
    {
        var bare = repo + ".git";
        var token = TestContext.Current.CancellationToken;
        var git = new Kugg.Infrastructure.Git.GitCli(new ProcessRunner());
        foreach (var command in new[] { $"clone --bare . \"{bare}\"", $"config \"url.{new Uri(bare).AbsoluteUri}.insteadOf\" \"{address}\"" })
        {
            var result = await git.RunAsync(repo, command, token);
            Assert.True(result.Succeeded, result.Combined);
        }
    }

    // Loader and editor tests need fresh, editable YAML. The installer and checkout
    // tests separately exercise seeding, registration and repository side effects.
    public static void WriteTemplate(string folder, string key)
    {
        var skills = Path.Combine(SkillCatalog.WorkspaceFolderForBoard(folder) ?? folder, "skills");
        foreach (var file in KuggSkills.WorkspaceFiles())
        {
            var path = Path.Combine(skills, file.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, file.Content);
        }
        foreach (var (relative, text) in BoardTemplate.Files(installedId: key == BoardTemplate.Default ? null : key))
        {
            var path = Path.Combine(folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        File.WriteAllText(Path.Combine(folder, "config.md"), RepoConfig.BoardDefaults);
    }

    // Workflow fixtures supply their own steps. Only template tests need the packaged agents and skills.
    public static string CreateEmptyBoard(string root, WorkspaceInfo workspace, string key)
    {
        BoardDraft.CreateEmpty(root, key, "Sample");
        Workspaces.AddBoard(workspace, key);
        return Workspaces.BoardFolder(workspace, key);
    }

    /// <summary>Git marks object files read-only, which prevents recursive deletion on Windows.</summary>
    public static void DeleteCheckout(string root)
    {
        foreach (var (checkout, workspace) in Owned)
        {
            if (checkout != root && !checkout.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
            if (!Owned.TryRemove(checkout, out _)) continue;
            DeleteWorkspace(workspace);
        }
        DeleteDirectory(root);
    }

    internal static void DeleteWorkspace(WorkspaceInfo workspace)
    {
        // A parallel startup may be staging boards in this workspace. Wait for it before retiring the directory.
        var retired = Path.Combine(KuggHome.Directory, $".retired-{Guid.NewGuid():N}");
        using (Workspaces.Exclusive()) BoardFolders.MoveDirectory(workspace.Folder, retired);
        DeleteDirectory(retired);
    }

    internal static void DeleteDirectory(string root)
    {
        if (!Directory.Exists(root)) return;
        if (OperatingSystem.IsWindows())
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var attributes = File.GetAttributes(file);
                if (attributes.HasFlag(FileAttributes.ReadOnly))
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
            }
        }
        // A stopped tool or a Windows scanner can still hold the checkout directory after
        // its files have gone. Use the same cleanup window as the browser's workflow fixture.
        var cleanup = Stopwatch.StartNew();
        for (var attempt = 1; ; attempt++)
        {
            try { Directory.Delete(root, recursive: true); return; }
            catch (Exception e) when (cleanup.Elapsed < TimeSpan.FromSeconds(15) && e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(Math.Min(attempt * 150, 1000));
            }
        }
    }

    /// <summary>The ID of board <paramref name="key"/> of the checkout's workspace.</summary>
    public static string BoardId(string root, string key) => $"{Kugg.Features.WorkspaceFolders.WorkspaceRepos.WorkspaceOf(root)!.Id}/{key}";
}

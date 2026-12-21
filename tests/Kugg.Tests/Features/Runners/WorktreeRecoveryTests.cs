using System.Security.Cryptography;
using System.Text;
using Kugg.Dashboard.Features.Runners;
using Kugg.Domain.Cards;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;

namespace Kugg.Tests.Features.Runners;

public sealed class WorktreeRecoveryTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly GitCli Git = new(new ProcessRunner());

    private static async Task<string> Run(string tree, string command)
    {
        var result = await Git.RunAsync(tree, command, Token);
        Assert.True(result.Succeeded, result.Combined);
        return result.Output;
    }

    [Fact]
    public async Task WorktreeOperationsWaitForTheCommonDirectoryAndCanBeCancelled()
    {
        using var sample = await SampleRepository.CreateAsync(("fold", "done"));
        var repo = sample.Repo;
        var linked = Path.Combine(sample.Root, "linked");
        var next = Path.Combine(sample.Root, "next");
        await Run(repo, $"worktree add -b first \"{linked}\" main");
        var other = new GitCli(new ProcessRunner());

        // Simulate another runner holding the registry while Git is initializing a worktree.
        using (File.Open(Path.Combine(repo, ".git", "kugg-worktrees.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(Token))
        {
            wait.CancelAfter(TimeSpan.FromSeconds(1));
            var attach = other.EnsureWorktreeAsync(linked, next, "second", "main", wait.Token);
            var lookup = Git.FindWorktreeForBranchAsync(repo, "first", wait.Token);
            var release = Git.ReleaseAsync(repo, linked, "first", "main", wait.Token);
            await Task.WhenAll(new Task[] { attach, lookup, release }.Select(task =>
                Assert.ThrowsAnyAsync<OperationCanceledException>(() => task)));
        }

        Assert.False(Directory.Exists(next));
        Assert.Equal("first", await Git.CurrentBranchAsync(linked, Token));
        var retry = await other.EnsureWorktreeAsync(linked, next, "second", "main", Token);
        Assert.True(retry.Succeeded, retry.Combined);
        Assert.Equal("second", await Git.CurrentBranchAsync(next, Token));
    }

    [Fact]
    public async Task ParallelRunnersShareOneCheckoutAndKeepWorkOnReattach()
    {
        using var sample = await SampleRepository.CreateAsync(("fold", "done"));
        var tree = Path.Combine(sample.Root, "shared");
        var clients = Enumerable.Range(0, 5).Select(_ => new GitCli(new ProcessRunner())).ToArray();
        var results = await Task.WhenAll(clients.Select(git =>
            git.EnsureWorktreeAsync(sample.Repo, tree, "shared", "main", Token)));
        Assert.All(results, result => Assert.True(result.Succeeded, result.Combined));
        Assert.Equal("shared", await Git.CurrentBranchAsync(tree, Token));
        File.WriteAllText(Path.Combine(tree, "draft"), "unsaved");
        Assert.Contains("kept", await Git.ReleaseAsync(sample.Repo, tree, "shared", "main", Token));
        Assert.True((await clients[0].EnsureWorktreeAsync(sample.Repo, tree, "shared", "main", Token)).Succeeded);
        Assert.Equal("unsaved", File.ReadAllText(Path.Combine(tree, "draft")));
    }

    [Fact]
    public async Task PrivateIndexCapturesNetChangesAndProtectsDirtyWorktrees()
    {
        using var sample = await SampleRepository.CreateAsync(("fold", "done"));
        var repo = sample.Repo;
        await Run(repo, "config core.autocrlf false");
        File.WriteAllText(Path.Combine(repo, "old"), "original\n");
        File.WriteAllText(Path.Combine(repo, "gone"), "removed\n");
        File.WriteAllText(Path.Combine(repo, ".gitignore"), "ignored\n");
        await Run(repo, "add old gone .gitignore");
        await Run(repo, "commit -m baseline");
        var start = await Run(repo, "rev-parse HEAD");
        var tree = Path.Combine(sample.Root, "tree");
        var job = new Card { Id = "123", Title = "Draft", Base = "main", Branch = "workspace/draft/123", Worktree = tree };
        Assert.True((await Git.EnsureWorktreeAsync(repo, tree, job.Branch, start, Token)).Succeeded);
        File.WriteAllText(Path.Combine(tree, "old"), "local commit\n");
        await Run(tree, "commit -am local");
        File.WriteAllText(Path.Combine(tree, "old"), "staged\n");
        await Run(tree, "add old");
        File.AppendAllText(Path.Combine(tree, "old"), "unstaged\n");
        File.Delete(Path.Combine(tree, "gone"));
        File.WriteAllText(Path.Combine(tree, "new file å.txt"), "hello");
        foreach (var name in new[] { ".env", ".ENV.local", "ignored", "private.key", "credentials.json" })
            File.WriteAllText(Path.Combine(tree, name), "excluded-value");
        var index = await Run(tree, "diff --cached");
        var head = await Run(tree, "rev-parse HEAD");
        var engine = new RecoveryPatch(new ProcessRunner());
        var patch = await engine.CaptureAsync(repo, job, start, Token);
        Assert.DoesNotContain("excluded-value", Encoding.UTF8.GetString(patch));
        Assert.Equal(index, await Run(tree, "diff --cached"));
        Assert.Equal(head, await Run(tree, "rev-parse HEAD"));
        File.AppendAllText(Path.Combine(tree, "old"), "another edit");
        await Assert.ThrowsAsync<IOException>(() => engine.RestoreAsync(repo, job, start, patch, false, Token));
        Assert.Contains("Kept", await engine.RestoreAsync(repo, job, start, patch, true, Token));
        Assert.EndsWith("another edit", File.ReadAllText(Path.Combine(tree, "old")));

        var other = Path.Combine(sample.Root, "second");
        job.Branch = "other";
        job.Worktree = other;
        Assert.True((await Git.EnsureWorktreeAsync(repo, other, job.Branch, start, Token)).Succeeded);
        await engine.RestoreAsync(repo, job, start, patch, false, Token);
        Assert.Equal("staged\nunstaged\n", File.ReadAllText(Path.Combine(other, "old")));
        Assert.Equal("hello", File.ReadAllText(Path.Combine(other, "new file å.txt")));
        Assert.False(File.Exists(Path.Combine(other, "gone")));
        Assert.Empty(await Run(other, "diff --cached"));
        Assert.Contains("already present", await engine.RestoreAsync(repo, job, start, patch, false, Token));
        File.WriteAllText(Path.Combine(other, "unexpected.txt"), "-----BEGIN PRIVATE KEY-----");
        await Assert.ThrowsAsync<InvalidDataException>(() => engine.CaptureAsync(repo, job, start, Token));
        File.Delete(Path.Combine(other, "unexpected.txt"));
        File.WriteAllBytes(Path.Combine(other, "binary"), [0, 1, 2]);
        await Assert.ThrowsAsync<InvalidDataException>(() => engine.CaptureAsync(repo, job, start, Token));
        File.Delete(Path.Combine(other, "binary"));
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(other, "link"), Path.Combine(tree, "old"));
            await Assert.ThrowsAsync<InvalidDataException>(() => engine.CaptureAsync(repo, job, start, Token));
        }
    }

    [Fact]
    public void RecoveryKeyIsServerScopedAndCiphertextCannotBeReplayedOnAnotherCard()
    {
        using var root = new TemporaryFolder();
        var key = RecoveryKey.Generate();
        const string url = "https://example.invalid/";
        key.Save(url, root.Path);
        var loaded = RecoveryKey.Load(url, root.Path)!;
        Assert.Equal(key.Id, loaded.Id);
        Assert.Throws<IOException>(() => key.Save(url, root.Path));
        Assert.Null(RecoveryKey.Load("https://other.invalid", root.Path));
        Assert.Throws<FormatException>(() => RecoveryKey.Parse("YWJj"));
        Assert.Equal(key.Id, RecoveryKey.Parse(key.Export()).Id);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(RecoveryKey.FilePath(url, root.Path)));
        var step = new StepAssignment("id", "sample", "Sample", "board", "base", "version", "123", "fold", 1,
            ["agent"], 1, "lease", 600, "claude", "sample.invalid/repo")
        {
            State = new Card { Id = "123", Title = "Draft", Base = "main", Branch = "workspace/base/123" }
        };
        var start = new string('a', 40);
        var packet = key.Seal(url, step, start, new string('f', 64), "unfinished"u8.ToArray());
        var other = step with { LeaseId = "second", Attempt = 2 };
        Assert.Equal("unfinished"u8.ToArray(), loaded.Open(url, other, start, packet));
        Assert.Throws<InvalidDataException>(() => loaded.Open(url, other, new string('b', 40), packet));
        Assert.ThrowsAny<CryptographicException>(() => loaded.Open(url, other with { Card = "124" }, start, packet));
        Assert.ThrowsAny<CryptographicException>(() => loaded.Open(url, other with { Repository = "other" }, start, packet));
        Assert.ThrowsAny<CryptographicException>(() => RecoveryKey.Generate().Open(url, other, start, packet));
        packet.Ciphertext[0] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => loaded.Open(url, other, start, packet));
        Assert.Throws<InvalidDataException>(() => (packet with { Ciphertext = new byte[RecoveryPacket.Limit + 1] }).Validate());
    }

    [Fact]
    public void VaultExpiresOnlyItsOwnPackets()
    {
        using var root = new TemporaryFolder();
        var vault = new RecoveryVault(root.Path);
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var point = new RecoveryPoint(id, "key", new string('a', 40), "board", "step", now);
        var data = new RecoveryPacket(point.BaseHead, new string('a', 64), 1, new byte[12], new byte[16], [1]);
        vault.Write(id, data);
        Assert.Equal(data.Ciphertext, vault.Read(point, now).Ciphertext);
        Assert.Throws<InvalidDataException>(() => vault.Read(point, now.AddDays(7)));
        var keep = Path.Combine(root.Path, "unrelated.json");
        File.WriteAllText(keep, "keep");
        vault.Prune(now.AddDays(8));
        Assert.Equal(keep, Assert.Single(Directory.GetFiles(root.Path)));
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("kugg-recovery-test-").FullName;
        public void Dispose() => TestWorkspace.DeleteDirectory(Path);
    }
}

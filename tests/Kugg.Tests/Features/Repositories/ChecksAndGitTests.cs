using Kugg.Dashboard.Features.Insights;
using Kugg.Dashboard.Features.Jobs;
using Kugg.Domain.Cards;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;

namespace Kugg.Tests.Features.Repositories;

public sealed class ChecksAndGitTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("factory-").FullName;

    public void Dispose()
    {
        // git writes its objects read-only, which Directory.Delete refuses on Windows.
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Inspect_FindsDotNetStack_When_RepoIsAnApi()
    {
        // Arrange
        Write("Service.slnx", "<Solution />");
        Write("src/Api/Api.csproj", """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>""");
        Write("src/AppHost/AppHost.csproj", """<Project Sdk="Aspire.AppHost.Sdk/13.0.0"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>""");
        Write("tests/Api.Tests/Api.Tests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFrameworks>net10.0;net11.0</TargetFrameworks></PropertyGroup>
              <ItemGroup><PackageReference Include="xunit.v3" Version="4.0.3" /><PackageReference Include="NSubstitute" Version="5.3.0" /></ItemGroup>
            </Project>
            """);
        Write("AGENTS.md", "# rules");

        // Act
        var sut = RepoProfile.Inspect(_root);
        Assert.Equal(sut.HasFrontend, RepoProfile.ContainsFrontend(_root));

        // Assert
        Assert.Equal(["Service.slnx"], sut.Solutions);
        Assert.Equal(["net10.0", "net11.0"], sut.TargetFrameworks);
        Assert.Equal(["tests/Api.Tests/Api.Tests.csproj"], sut.TestProjects);
        Assert.Equal(["NSubstitute", "xUnit v3"], sut.TestFrameworks);
        Assert.True(sut.HasAspire);
        Assert.False(sut.HasFrontend);
        Assert.Equal(["dotnet test Service.slnx"], sut.TestCommands);
        Assert.Equal(["AGENTS.md"], sut.ConventionFiles);
    }

    [Theory]
    [InlineData("""{ "dependencies": { "react": "19.0.0" }, "scripts": { "test": "vitest" } }""", "React")]
    [InlineData("""{ "dependencies": { "vue": "3.5.0" } }""", "Vue")]
    [InlineData("""{ "devDependencies": { "nuxt": "4.0.0" } }""", "Vue (Nuxt)")]
    [InlineData("""{ "scripts": { "build": "vite build" } }""", "Web front end")]
    public void Inspect_FindsTheFrontend_When_RepoHasAJavaScriptPackage(string packageJson, string kind)
    {
        // Arrange
        Write("web/package.json", packageJson);

        // Act
        var sut = RepoProfile.Inspect(_root);
        Assert.Equal(sut.HasFrontend, RepoProfile.ContainsFrontend(_root));

        // Assert
        Assert.Equal(kind, Assert.Single(sut.Frontends).Kind);
        Assert.True(sut.HasFrontend);
    }

    [Fact]
    public void Inspect_UsesTheLockfilesPackageManager_When_FrontendHasTests()
    {
        Write("web/package.json", """{ "dependencies": { "react": "19.0.0" }, "scripts": { "test": "vitest" } }""");
        Write("web/pnpm-lock.yaml", "");

        Assert.Contains("cd web && pnpm test", RepoProfile.Inspect(_root).TestCommands);
    }

    [Fact]
    public void Inspect_IgnoresPackagesInNodeModules_And_PlainToolingPackageJson()
    {
        Write("node_modules/react/package.json", """{ "dependencies": { "react": "19.0.0" } }""");
        Write("package.json", """{ "devDependencies": { "prettier": "3.0.0" } }""");

        Assert.Empty(RepoProfile.Inspect(_root).Frontends);
    }

    [Fact]
    public void Inspect_DetectsBlazor_When_RazorComponentsExist()
    {
        // Arrange
        Write("src/App/Pages/Home.razor", "<h1>Hi</h1>");

        // Act
        var sut = RepoProfile.Inspect(_root);
        Assert.Equal(sut.HasFrontend, RepoProfile.ContainsFrontend(_root));

        // Assert
        Assert.True(sut.HasBlazor);
        Assert.True(sut.HasFrontend);
    }

    [Theory]
    [InlineData("VERDICT: PASS", "good")]
    [InlineData("GATE: PASS", "good")]
    [InlineData("APPROVE", "good")]
    [InlineData("VERDICT: CHANGES", "warn")]
    [InlineData("GATE: FAIL", "stop")]
    [InlineData("HEALTH: ALERT", "stop")]
    [InlineData("ESCALATE", "stop")]
    [InlineData("# Spec: x", null)]
    public void Tone_ColoursEveryVerdictLine(string content, string? expected)
    {
        Write("file.md", content);

        Assert.Equal(expected, ReportTone.Of(Path.Combine(_root, "file.md")));
    }

    [Theory]
    [InlineData("bug: Login crashes on empty password", "bug", "Login crashes on empty password")]
    [InlineData("Feature: Add a wishlist", "story", "Add a wishlist")]
    [InlineData("chore: bump packages", "task", "bump packages")]
    [InlineData("Add rate limiting: per client", null, "Add rate limiting: per client")]
    [InlineData("bug:", null, "bug:")]
    public void SplitPrefix_ReadsTheCardTypeFromAKnownPrefixOnly(string text, string? type, string rest)
    {
        Assert.Equal((type, rest), JobType.SplitPrefix(text));
    }

    [Fact]
    public void JobOwner_IsAliveForThisProcess_AndDeadForAnExitedOne()
    {
        Assert.True(JobOwner.Current().IsAlive());
        var navigator = JobOwner.Current() with { Navigator = Guid.NewGuid() };
        var snapshot = System.Text.Json.JsonSerializer.Deserialize<JobOwner>(
            System.Text.Json.JsonSerializer.Serialize(navigator))!;
        var other = navigator with { Navigator = Guid.NewGuid() };
        Assert.True(snapshot.IsAlive());
        navigator.ReleaseFailed();
        Assert.False(snapshot.IsAlive());
        Assert.True(other.IsAlive());
        navigator.Replaced();
        Assert.False(new JobOwner(int.MaxValue, DateTime.UtcNow, Environment.MachineName).IsAlive());
        Assert.True(new JobOwner(int.MaxValue, DateTime.UtcNow, "some-other-machine").IsAlive());
    }

    [Fact]
    public void NextJobId_NumbersAfterTheHighestExistingJob()
    {
        var workspace = new BoardRuntime(_root, Path.Combine(_root, "factory"));
        Directory.CreateDirectory(workspace.JobDirectory("002-old"));
        Directory.CreateDirectory(workspace.JobDirectory("007-older"));

        Assert.Equal("008-add-rate-limiting-to-the", workspace.NextJobId("Add rate limiting to the Orders API!"));
    }

    [Theory]
    [InlineData("Lägg till rate limiting", "lagg-till-rate-limiting")]
    [InlineData("!!!", "job")]
    public void Slug_IsAsciiKebabCase(string text, string expected) =>
        Assert.Equal(expected, BoardRuntime.Slug(text));

    [Fact]
    public async Task Board_KeepsEveryUpdate_When_WritersRaceInParallel()
    {
        var board = new BoardStore(Path.Combine(_root, "factory"));
        board.Update(state => state.Jobs.Add(new Card { Id = "001-x", Title = "x", Branch = "factory/001-x", Base = "main" }));
        var reviewers = Enumerable.Range(0, 20).Select(i => $"r{i}").ToList();

        await Task.WhenAll(reviewers.Select(r => Task.Run(() => board.UpdateJob("001-x", job => job.Feedback.Add(r)))));

        Assert.Equal(reviewers.Order(), board.Find("001-x")!.Feedback.Order());
    }

    [Fact]
    public void Board_IgnoresLateWorkerProgressAfterStopOrReassignment()
    {
        var directory = Path.Combine(_root, "factory");
        var navigator = new BoardStore(directory);
        var worker = new BoardStore(directory) { WorkerLeaseId = "first" };
        var card = new Card { Id = "001-x", Title = "x", Branch = "factory/001-x", Base = "main", Assignment = new("a", "work", 1, 1, "first") };
        navigator.Update(state => state.Jobs.Add(card));
        Assert.Equal("working", worker.UpdateJob(card.Id, j => j.Note = "working").Note);
        foreach (var lease in new StepLease?[] { null, new("a", "work", 1, 2, "second") })
        {
            var current = navigator.UpdateJob(card.Id, j => j.Assignment = lease);
            worker.UpdateJob(card.Id, j => j.Note = "late update");
            var saved = navigator.Find(card.Id)!;
            Assert.Equal((current.Note, current.Updated, lease), (saved.Note, saved.Updated, saved.Assignment));
        }
    }

    [Fact]
    public void AtomicFile_KeepsTheOriginalAndCleansUpAfterFailedWrites()
    {
        var path = Path.Combine(_root, "notes.md");
        AtomicFile.Write(path, "åäö");
        Assert.Throws<IOException>(() => AtomicFile.Write(path, "another writer", overwrite: false));
        Assert.Throws<InvalidDataException>(() => AtomicFile.Write(path, stream =>
        {
            stream.WriteByte(1);
            throw new InvalidDataException("interrupted");
        }));
        Assert.Equal("åäö"u8.ToArray(), File.ReadAllBytes(path));
        Assert.Empty(Directory.EnumerateFiles(_root, "*.tmp"));
    }

    [Fact]
    public async Task Board_SilentContactsSurviveRestartAndDoNotFollowAReassignedCard()
    {
        var board = new BoardStore(_root);
        var path = Path.Combine(_root, "board.json");
        var contacts = Path.Combine(_root, "board.contacts");
        var start = DateTimeOffset.UtcNow;
        var lease = TimeSpan.FromMinutes(2);
        var grant = new StepLease("a", "sample", 1, 1, "first") { LastContact = start, Expires = start + lease };
        board.Update(state => state.Jobs.Add(new Card { Id = "001-x", Title = "x", Branch = "test", Base = "main", Assignment = grant }));
        var snapshot = File.ReadAllBytes(path);
        foreach (var seconds in new[] { 5, 10 })
        {
            var now = start.AddSeconds(seconds);
            Assert.True(await board.TryPulseAsync("001-x", now, lease, job => job.Assignment!, null, 0, TestContext.Current.CancellationToken));
            Assert.Equal(snapshot, File.ReadAllBytes(path));
            var restored = new BoardStore(_root).Find("001-x")!.Assignment;
            Assert.Equal(grant with { LastContact = now, Expires = now + lease }, restored);
        }
        var old = File.ReadAllBytes(contacts);
        Assert.True(await board.TryPulseAsync("001-x", start.AddSeconds(15), lease, job => job.Assignment!, null, 0, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(contacts));
        Assert.Equal(start.AddSeconds(15), board.Find("001-x")!.Assignment!.LastContact);
        var replacement = grant with { LeaseId = "second" };
        board.UpdateJob("001-x", job => job.Assignment = replacement);
        File.WriteAllBytes(contacts, old); // Interrupted cleanup of the previous lease.
        Assert.Equal(replacement, board.Find("001-x")!.Assignment);
    }

    [Fact]
    public void Board_DoesNotOverwriteTheOnlyCopyAfterAnInterruptedReplacement()
    {
        var board = new BoardStore(_root);
        var pending = Path.Combine(_root, "board.json.tmp");
        File.WriteAllText(pending, "unfinished replacement");
        Assert.Throws<IOException>(() => board.Update(_ => { }));
        Assert.Equal("unfinished replacement", File.ReadAllText(pending));
        Assert.False(File.Exists(Path.Combine(_root, "board.json")));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"jobs\":null}")]
    public void Board_RefusesNullStateBeforeWriting(string contents)
    {
        var path = Path.Combine(_root, "board.json");
        File.WriteAllText(path, contents);
        Assert.Throws<System.Text.Json.JsonException>(() => new BoardStore(_root).Update(_ => { }));
        Assert.Equal(contents, File.ReadAllText(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Board_ReadsTheCards_When_ItsFileIsBeingReplacedAtTheMomentOfTheRead(bool asynchronous)
    {
        // Arrange: a writer between "board.json is gone" and "board.json.tmp is moved in", as Windows
        // shows a replace to a reader for a moment.
        var directory = Path.Combine(_root, "factory");
        var board = new BoardStore(directory);
        board.Update(state => state.Jobs.Add(new Card { Id = "001-x", Title = "x", Branch = "factory/001-x", Base = "main" }));
        var file = Path.Combine(directory, "board.json");
        File.Move(file, file + ".tmp");
        var replaced = Task.Run(async () => { await Task.Delay(150); File.Move(file + ".tmp", file); }, TestContext.Current.CancellationToken);

        // Act
        BoardState state;
        try { state = asynchronous ? await board.ReadAsync(TestContext.Current.CancellationToken) : board.Read(); }
        finally { await replaced; }

        // Assert
        Assert.Equal(["001-x"], state.Jobs.Select(j => j.Id));
    }

    [Fact]
    public void DurableWriteRetriesWindowsSharingErrorsButPropagatesOtherFailures()
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var attempts = 0;
        var result = AtomicFile.RetryWindows(() =>
        {
            if (++attempts <= 4) throw new IOException("Sharing violation", unchecked((int)0x80070020));
            return "published";
        }, durable: true);
        Assert.Equal("published", result);
        Assert.True(elapsed.Elapsed >= TimeSpan.FromMilliseconds(150));

        var permanent = new IOException("Disk full", unchecked((int)0x80070070));
        attempts = 0;
        Assert.Same(permanent, Assert.Throws<IOException>(() => AtomicFile.RetryWindows<int>(() =>
        {
            attempts++;
            throw permanent;
        }, durable: true)));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void DurableWriteReplacesAFileHeldBrieflyByAReader()
    {
        // Arrange
        var path = Path.Combine(_root, "receipt.json");
        AtomicFile.Write(path, "old");
        using var held = File.OpenRead(path);
        using var release = new Timer(_ => held.Dispose(), null, 200, Timeout.Infinite);

        // Act
        AtomicFile.Write(path, "new");

        // Assert
        Assert.Equal("new", File.ReadAllText(path));
        Assert.Empty(Directory.EnumerateFiles(_root, "*.tmp"));
    }

    [Fact]
    public async Task UnrelatedBoardReleasesCannotExhaustAWaitingWritersTimeout()
    {
        var board = new BoardStore(_root);
        // Find another directory sharing the same monitor. Only the original
        // board's lock file stays busy while the other writer keeps signalling.
        static int Bucket(string path) => StringComparer.OrdinalIgnoreCase.GetHashCode(path) & 63;
        var other = new BoardStore(Enumerable.Range(0, 10000).Select(i => Path.Combine(_root, $"other-{i}"))
            .First(path => Bucket(path) == Bucket(_root)));
        var token = TestContext.Current.CancellationToken;
        Task<BoardState> writer;
        using (board.AcquireLock())
        {
            writer = Task.Run(() => board.Update(_ => { }), token);
            for (var i = 0; i < 350 && !writer.IsCompleted; i++)
            {
                using (other.AcquireLock()) { }
                await Task.Delay(3, token);
            }
        }
        await writer;
        Assert.True(File.Exists(Path.Combine(_root, "board.json")));
    }

    [Theory]
    [InlineData("main", "factory/001-x", null, "main...factory/001-x")]
    [InlineData("release/2026.11", "factory/002-y", null, "release/2026.11...factory/002-y")]
    [InlineData("main", "factory/001-x", "0123456789abcdef0123456789abcdef01234567", "0123456789abcdef0123456789abcdef01234567~1 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("main", "factory/001-x", "HEAD; rm -rf /", null)]
    [InlineData("main --output=x", "factory/001-x", null, null)]
    [InlineData("-c", "factory/001-x", null, null)]
    [InlineData("main", "factory/../x", null, null)]
    [InlineData("main", "factory/\"x\"", null, null)]
    public void DiffRange_ComparesTheBranch_OrTheMergeCommit_AndRefusesAnythingButPlainRefs(string baseBranch, string branch, string? mergeCommit, string? expected)
    {
        // Arrange
        var job = new Card { Id = "001-x", Title = "x", Branch = branch, Base = baseBranch, MergeCommit = mergeCommit };

        // Act
        var range = CardFilesApi.DiffRange(job);

        // Assert
        Assert.Equal(expected, range);
    }

    [Fact]
    public async Task DiffRange_IsWhatTheBranchChanges_InARealRepo()
    {
        // Arrange: main, and a job branch that edits one file and adds another.
        var git = new GitCli(new ProcessRunner());
        async Task<string> Git(string arguments)
        {
            var result = await git.RunAsync(_root, arguments, TestContext.Current.CancellationToken);
            Assert.True(result.Succeeded, arguments);
            return result.Output;
        }
        await Git("init -q -b main");
        await Git("config user.email factory@example.com");
        await Git("config user.name factory");
        Write("src/A.cs", "// v1\n");
        await Git("add -A");
        await Git("commit -q -m init");
        await Git("checkout -q -b factory/001-x");
        Write("src/A.cs", "// v2\n");
        Write("src/B.cs", "// new\n");
        await Git("add -A");
        await Git("commit -q -m change");
        var job = new Card { Id = "001-x", Title = "x", Branch = "factory/001-x", Base = "main" };

        // Act
        var diff = await Git($"diff --no-color --no-ext-diff --find-renames {CardFilesApi.DiffRange(job)}");

        // Assert
        Assert.Contains("diff --git a/src/A.cs b/src/A.cs", diff);
        Assert.Contains("+// v2", diff);
        Assert.Contains("new file mode", diff);
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task BranchDiff_NamesAFileAsItIsOnDisk_When_ItsNameIsNotAscii()
    {
        // Arrange
        Write("src/A.cs", "// v1\n");
        var sut = await RepoWithFirstCommit();
        await Git(sut, "checkout -q -b factory/001-x");
        Write("src/Räksmörgås.cs", "// new\n");
        await Git(sut, "add -A");
        await Git(sut, "commit -q -m change");

        // Act
        var diff = await sut.RunAsync(_root, "diff --name-only main...HEAD --", TestContext.Current.CancellationToken);

        // Assert
        Assert.True(diff.Succeeded, diff.Combined);
        Assert.Equal("src/Räksmörgås.cs", diff.Output);
    }

    [Fact]
    public async Task Restore_Throws_When_GitCannotPutTheWorktreeBack()
    {
        // Arrange
        Write("src/A.cs", "// v1\n");
        var sut = await RepoWithFirstCommit();
        Write("src/A.cs", "// changed by a read-only agent\n");

        // Act
        var act = () => sut.RestoreAsync(_root, "no-such-commit", TestContext.Current.CancellationToken);

        // Assert
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(act);
        Assert.StartsWith("could not restore the worktree:", thrown.Message);
    }

    [Fact]
    public async Task Restore_NamesEachPathInFull_When_AFileIsChangedButNotStaged()
    {
        // Arrange
        Write("src/A.cs", "// v1\n");
        var sut = await RepoWithFirstCommit();
        var head = await sut.CleanHeadAsync(_root, TestContext.Current.CancellationToken)
            ?? throw new InvalidOperationException("The new repository should have no changes.");
        Write("src/A.cs", "// changed by a read-only agent\n");
        Write("stray.txt", "left behind\n");

        // Act
        var undone = await sut.RestoreAsync(_root, head, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("src/A.cs, stray.txt", undone);
        Assert.StartsWith("// v1", File.ReadAllText(Path.Combine(_root, "src", "A.cs")));
        Assert.False(File.Exists(Path.Combine(_root, "stray.txt")));
    }

    [Fact]
    public void StatusPaths_KeepsTheWholePath_When_TheStatusColumnStartsWithASpace()
    {
        // Arrange
        const string porcelain = " M src/Api/Program.cs\r\nM  staged.cs\r\n?? new file.txt\r\nR  old.cs -> renamed.cs";

        // Act
        var sut = GitCli.StatusPaths(porcelain);

        // Assert
        Assert.Equal(["src/Api/Program.cs", "staged.cs", "new file.txt", "old.cs -> renamed.cs"], sut);
    }

    [Fact]
    public async Task ReleaseKeepsUntrackedLinkAndItsExternalTarget()
    {
        // Arrange
        Write("src/A.cs", "// v1\n");
        var git = await RepoWithFirstCommit();
        var outside = Directory.CreateTempSubdirectory("outside-").FullName;
        File.WriteAllText(Path.Combine(outside, "precious.md"), "outside the worktree\n");
        var tree = Path.Combine(_root, "linked-tree");
        var token = TestContext.Current.CancellationToken;
        Assert.True((await git.EnsureWorktreeAsync(_root, tree, "work/link", "main", token)).Succeeded);
        var link = Path.Combine(tree, "link");
        if (OperatingSystem.IsWindows())
            Assert.True((await new ProcessRunner().CaptureAsync("cmd", $"/c mklink /J \"{link}\" \"{outside}\"", cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        else
            Directory.CreateSymbolicLink(link, outside);

        try
        {
            // Act
            var message = await git.ReleaseAsync(_root, tree, "work/link", "main", token);

            // Assert
            Assert.Contains("uncommitted changes", message);
            Assert.Equal("outside the worktree\n", File.ReadAllText(Path.Combine(outside, "precious.md")));
            Assert.NotNull(new DirectoryInfo(link).LinkTarget);
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link);
            Directory.Delete(outside, recursive: true);
        }
    }

    public enum Delivered { MainAheadOfTheCheckout, NoLocalMain, LocalMainBehind }

    [Theory]
    [InlineData(Delivered.MainAheadOfTheCheckout)]
    [InlineData(Delivered.NoLocalMain)]
    [InlineData(Delivered.LocalMainBehind)]
    public async Task ReleaseRemovesADeliveredBranch_WhateverThePersonHasCheckedOut(Delivered delivered)
    {
        // Arrange: main has the card's commit. The person works on a branch from before it.
        var token = TestContext.Current.CancellationToken;
        var git = await RepoWithFirstCommit();
        await Git(git, "switch -q -c mine");
        var tree = Path.Combine(_root, "card-tree");
        Assert.True((await git.EnsureWorktreeAsync(_root, tree, "work/card", "main", token)).Succeeded);
        Assert.True((await git.RunAsync(tree, "commit -q --allow-empty -m card", token)).Succeeded);
        await Git(git, $"update-ref refs/{(delivered == Delivered.MainAheadOfTheCheckout ? "heads" : "remotes/origin")}/main work/card");
        if (delivered == Delivered.NoLocalMain) await Git(git, "branch -q -D main");

        // Act
        var message = await git.ReleaseAsync(_root, tree, "work/card", "main", token);

        // Assert
        Assert.Equal("Worktree and empty branch removed", message);
        Assert.False(Directory.Exists(tree));
        Assert.False((await git.RunAsync(_root, "show-ref --verify --quiet refs/heads/work/card", token)).Succeeded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReleaseKeepsABranch_WithCommitsMainLacks(bool pushed)
    {
        // Arrange: a card that was cancelled. Its branch on origin can be removed right after this.
        var token = TestContext.Current.CancellationToken;
        var git = await RepoWithFirstCommit();
        await Git(git, "update-ref refs/remotes/origin/main main");
        var tree = Path.Combine(_root, "card-tree");
        Assert.True((await git.EnsureWorktreeAsync(_root, tree, "work/card", "main", token)).Succeeded);
        Assert.True((await git.RunAsync(tree, "commit -q --allow-empty -m card", token)).Succeeded);
        if (pushed) await Git(git, "update-ref refs/remotes/origin/work/card work/card");

        // Act
        var message = await git.ReleaseAsync(_root, tree, "work/card", "main", token);

        // Assert
        Assert.Equal("Worktree removed; branch work/card keeps 1 commit(s)", message);
        await Git(git, "show-ref --verify --quiet refs/heads/work/card");
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "1 commit that is not pushed")]
    public async Task OnlyHere_CountsCommitsThatLocalMainLacks_When_TheRepositoryHasNoRemote(bool merged, string? expected)
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var sut = await RepoWithFirstCommit();
        var tree = Path.Combine(_root, "card-tree");
        Assert.True((await sut.EnsureWorktreeAsync(_root, tree, "work/card", "main", token)).Succeeded);
        Assert.True((await sut.RunAsync(tree, "commit -q --allow-empty -m card", token)).Succeeded);
        if (merged) await Git(sut, "merge -q --ff-only work/card");

        // Act
        var work = await sut.OnlyHereAsync(_root, tree, "work/card", "main", null, token);

        // Assert
        Assert.Equal(expected, work);
    }

    /// <summary>Make the test folder a repo on <c>main</c> with one commit of what the test has written.</summary>
    private async Task<GitCli> RepoWithFirstCommit()
    {
        var git = new GitCli(new ProcessRunner());
        foreach (var arguments in new[] { "init -q -b main", "config user.email factory@example.com", "config user.name factory", "add -A", "commit -q --allow-empty -m init" })
            await Git(git, arguments);
        return git;
    }

    private async Task Git(GitCli git, string arguments) =>
        Assert.True((await git.RunAsync(_root, arguments, TestContext.Current.CancellationToken)).Succeeded, arguments);

    private void Write(string relativePath, string content)
    {
        var path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}

using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Actions;
using Kugg.Features.Boards.Definitions;

namespace Kugg.UnitTests.Features.Actions;

/// <summary>A job in several repositories has one pull request in each. All are verified before the first is merged.</summary>
public sealed class GitHubSeveralChangesTests
{
    private static readonly GitHubChange.Source Api = new("github.com/acme/api", "workspace/lab/job", "main", new('a', 40), new('b', 40));
    private static readonly GitHubChange.Source Web = new("github.com/acme/web", "workspace/lab/job", "trunk", new('c', 40), new('d', 40));
    private static readonly string Merged = new('e', 40);

    /// <summary>GitHub with an open, clean pull request in each repository.</summary>
    private sealed class Host
    {
        public string WebChecks { get; set; } = "success";
        public List<string> Merges { get; } = [];
        public bool WebMovesAfterAMerge { get; init; }

        public Task<string> CallAsync(string args)
        {
            var source = args.Contains("acme/web", StringComparison.Ordinal) ? Web : Api;
            var name = source.Repository["github.com/".Length..];
            if (args.Contains("PUT", StringComparison.Ordinal)) { Merges.Add(name); return Task.FromResult("{}"); }
            if (args.Contains("/protection/", StringComparison.Ordinal)) return Json(new { strict = true, contexts = new[] { "build" } });
            if (args.Contains("/check-runs", StringComparison.Ordinal)) return Json(new { total_count = 0, check_runs = Array.Empty<string>() });
            if (args.Contains("/status?", StringComparison.Ordinal))
                return Json(new { sha = source.Head, total_count = 1, statuses = new[] { new { context = "build", state = source == Web ? WebChecks : "success" } } });
            if (args.Contains("/commits/", StringComparison.Ordinal))
                return Json(new { sha = Merged, parents = new[] { new { sha = source.Target }, new { sha = source.Head } } });
            var merged = Merges.Contains(name);
            return Json(new
            {
                number = 4, html_url = $"https://github.com/{name}/pull/4", state = merged ? "closed" : "open", merged, merge_commit_sha = Merged,
                draft = false, mergeable = true, mergeable_state = "clean",
                head = new { @ref = source.Branch, sha = source.Head, repo = new { full_name = name } },
                @base = new { @ref = source.Base, sha = source == Web && WebMovesAfterAMerge && Merges.Count > 0 ? new('f', 40) : source.Target, repo = new { full_name = name } },
            });
        }

        private static Task<string> Json(object value) => Task.FromResult(JsonSerializer.Serialize(value));
    }

    private static string Receipt(params GitHubChange.Source[] sources) => GitHubChange.Combine([.. sources.Select(source =>
        JsonSerializer.Serialize(new { number = 4, url = $"https://{source.Repository}/pull/4", source.Repository, source.Branch, source.Head, source.Base, source.Target }))]);

    private static readonly string Approval = $"Approved: {Api.Head} {Api.Target}\nApproved: {Web.Head} {Web.Target}\n\nEvidence";

    [Fact]
    public async Task EveryApprovedChangeIsMerged()
    {
        var sut = new Host();

        var result = await GitHubChange.MergeAllAsync([Api, Web], Receipt(Api, Web), Approval, sut.CallAsync, () => Task.CompletedTask);

        Assert.Equal(["acme/api", "acme/web"], sut.Merges);
        Assert.Equal([Api.Repository, Web.Repository], GitHubChange.Receipts(JsonElement.Parse(result)).Select(r => r.GetProperty("Repository").GetString()));
    }

    [Fact]
    public async Task NothingIsMerged_When_OneOfTheChangesIsNotReady()
    {
        var sut = new Host { WebChecks = "failure" };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GitHubChange.MergeAllAsync([Api, Web], Receipt(Api, Web), Approval, sut.CallAsync, () => Task.CompletedTask));

        Assert.Empty(sut.Merges);
    }

    [Fact]
    public async Task ADeliveredRepositoryNeedsNoNewApproval_When_AnotherHadToBeVerifiedAgain()
    {
        // The first merge went through and the second did not, so only the second was opened and reviewed again.
        var sut = new Host();
        var approval = Approval.Split('\n')[1];

        var result = await GitHubChange.MergeAllAsync([Api with { Delivered = true }, Web], Receipt(Web), approval, sut.CallAsync, () => Task.CompletedTask);

        Assert.Equal(["acme/web"], sut.Merges);
        Assert.Equal([Web.Repository], GitHubChange.Receipts(JsonElement.Parse(result)).Select(r => r.GetProperty("Repository").GetString()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GitHubChange.MergeAllAsync([Api, Web], Receipt(Web), approval, new Host().CallAsync, () => Task.CompletedTask));
    }

    [Fact]
    public async Task AMoveBetweenTwoMergesKeepsTheReceiptOfTheFirst()
    {
        // Arrange
        var sut = new Host { WebMovesAfterAMerge = true };
        var step = new StepDefinition { Id = "deliver", Name = "Deliver", Routes = [new() { Outcome = "completed", To = "done" }, new() { Outcome = "STALE", To = "make" }] };

        // Act
        var result = await GitHubChange.OutcomeAsync(step, () =>
            GitHubChange.MergeAllAsync([Api, Web], Receipt(Api, Web), Approval, sut.CallAsync, () => Task.CompletedTask));

        // Assert
        Assert.Equal("STALE", result.Outcome);
        Assert.Equal(["acme/api"], sut.Merges);
        var report = JsonElement.Parse(result.Text);
        Assert.Equal(Web.Repository, report.GetProperty("Repository").GetString());
        Assert.Equal(Api.Repository, Assert.Single(report.GetProperty("delivered").EnumerateArray()).GetProperty("Repository").GetString());
    }

    [Fact]
    public void EvidenceCoversTheRepositoriesThatAreLeft_When_AnotherIsDelivered()
    {
        // Arrange: the job published to both, and only the second is in the new pull request result.
        var card = new Card { Id = "001", Title = "Pears", Branch = Api.Branch, Base = Api.Base, Repo = Api.Repository, PublishedHead = Api.Head,
            OtherRepositories = [new(Web.Repository) { Base = Web.Base, PublishedHead = Web.Head }] };
        bool Proven(string heads, string receipt) => GitHubChange.EvidenceHeads(card, receipt).Exists(sha =>
            GitHubChange.Proves($"## Review evidence {heads}\n| AC-1 | pass | seen |", "Review", sha, ["AC-1"]));

        // Act and assert
        Assert.True(Proven(Web.Head, Receipt(Web)));
        Assert.True(Proven($"{Api.Head} {Web.Head}", Receipt(Web)));
        Assert.True(Proven($"{Api.Head} {Web.Head}", Receipt(Api, Web)));
        Assert.False(Proven(Web.Head, Receipt(Api, Web)));
        Assert.False(Proven(Api.Head, Receipt(Web)));
    }

    [Fact]
    public void OnlyRepositoriesWithSomethingLeftAreOpenedAgain()
    {
        var delivered = Api with { Delivered = true };

        Assert.Equal([Web], GitHubChange.Remaining([delivered, Web]));
        Assert.Equal([Api, Web], GitHubChange.Remaining([Api, Web]));
        Assert.Equal([delivered], GitHubChange.Remaining([delivered]));
    }

    [Fact]
    public async Task ADecisionMustApproveEveryChange()
    {
        var sut = new Host();

        foreach (var decision in new[] { Approval.Split('\n')[0], Approval.Replace(Web.Target, Api.Target), Approval + "\n" })
            if (decision == Approval + "\n") await GitHubChange.MergeAllAsync([Api, Web], Receipt(Api, Web), decision, new Host().CallAsync, () => Task.CompletedTask);
            else await Assert.ThrowsAsync<InvalidOperationException>(() =>
                GitHubChange.MergeAllAsync([Api, Web], Receipt(Api, Web), decision, sut.CallAsync, () => Task.CompletedTask));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GitHubChange.MergeAllAsync([Api, Web], Receipt(Api), Approval, sut.CallAsync, () => Task.CompletedTask));

        Assert.Empty(sut.Merges);
    }

    [Theory]
    [InlineData("PASSED,PASSED", "PASSED")]
    [InlineData("PASSED,FAILED", "FAILED")]
    [InlineData("FAILED,PENDING", "PENDING")]
    [InlineData("PENDING,UNKNOWN", "UNKNOWN")]
    public void ChecksCountTogether(string outcomes, string expected) =>
        Assert.Equal(expected, GitHubChecks.Overall(outcomes.Split(',')));

    [Theory]
    [InlineData("github.com/acme/api", true)]
    [InlineData("github.com/acme/web, github.com/Acme/API", true)]
    [InlineData("github.com/acme/api-other", false)]
    [InlineData(null, false)]
    public void ARunnerNamesTheRepositoriesItMayWriteTo(string? setting, bool expected) =>
        Assert.Equal(expected, GitHubChange.Allows(setting, "github.com/acme/api"));
}

using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Actions;

namespace Kugg.UnitTests.Features.Actions;

/// <summary>A job in two repositories, where the first was merged before the second had to be reviewed again.</summary>
public sealed class GitHubChecksTests
{
    private static readonly string Pears = new('a', 40);
    private static readonly string Plums = new('b', 40);
    private static readonly string PearsMerged = new('c', 40);
    private static readonly string PlumsMerged = new('d', 40);

    private static Card Job() => new()
    {
        Id = "001", Title = "Fruit", Branch = "workspace/lab/job", Base = "main", Repo = "github.com/acme/pears", PublishedHead = Pears,
        OtherRepositories = [new("github.com/acme/plums") { Base = "trunk", PublishedHead = Plums }],
    };

    private sealed class Host
    {
        public string Compare { get; init; } = "behind";
        public string PearsCheck { get; init; } = "success";
        public string PullHead { get; init; } = Pears;
        public bool Silent { get; init; }
        public List<string> Observed { get; } = [];

        public Task<string> CallAsync(string args)
        {
            if (args.Contains("/protection/", StringComparison.Ordinal)) return Json(new { strict = true, contexts = new[] { "build" } });
            if (args.Contains("/check-runs", StringComparison.Ordinal)) return Json(new { total_count = 0, check_runs = Array.Empty<string>() });
            if (args.Contains("/status?", StringComparison.Ordinal))
            {
                var sha = args.Split("/commits/")[1][..40];
                Observed.Add(sha);
                return Json(new { sha, total_count = 1, statuses = new[] { new { context = "build", state = args.Contains("pears", StringComparison.Ordinal) ? PearsCheck : "success" } } });
            }
            Assert.StartsWith("repos/acme/pears/", args);
            if (Silent) throw new IOException("no answer");
            if (args.Contains("/compare/", StringComparison.Ordinal))
            {
                Assert.Contains($"/compare/main...{Pears}", args);
                return Json(new { status = Compare });
            }
            Assert.Contains("/pulls ", args);
            Assert.DoesNotContain("POST", args);
            return Json(new[] { new { merged_at = "2026-01-01T00:00:00Z", merge_commit_sha = PearsMerged,
                head = new { @ref = "workspace/lab/job", sha = PullHead }, @base = new { @ref = "main" } } });
        }

        private static Task<string> Json(object value) => Task.FromResult(JsonSerializer.Serialize(value));
    }

    private static Task<StepActions.Result> ObserveAsync(Host host, object receipt, bool merged = true, string allowed = "github.com/acme/pears,github.com/acme/plums") =>
        GitHubChecks.ObserveAllAsync(Job(), JsonSerializer.SerializeToElement(receipt), merged, _ => allowed, host.CallAsync, _ => Task.CompletedTask,
            TestContext.Current.CancellationToken);

    private static readonly object SecondMerge = new { number = 4, Repository = "github.com/acme/plums", Base = "trunk", merged = PlumsMerged };

    [Theory]
    [InlineData("success", "PASSED")]
    [InlineData("failure", "FAILED")]
    public async Task ARepositoryDeliveredEarlierIsCheckedOnItsOwnMerge(string check, string expected)
    {
        var sut = new Host { PearsCheck = check };

        var result = await ObserveAsync(sut, SecondMerge);

        Assert.Equal(expected, result.Outcome);
        Assert.Equal([PlumsMerged, PearsMerged], sut.Observed);
        Assert.Equal([PlumsMerged, PearsMerged], GitHubChange.Receipts(JsonElement.Parse(result.Text)).Select(r => r.GetProperty("revision").GetString()));
    }

    [Fact]
    public async Task ADeliveredHeadThatMovedOnIsCheckedItself()
    {
        var sut = new Host { PullHead = new('e', 40) };

        var result = await ObserveAsync(sut, SecondMerge);

        Assert.Equal("PASSED", result.Outcome);
        Assert.Equal([PlumsMerged, Pears], sut.Observed);
    }

    [Fact]
    public async Task APullRequestResultNeedsNoMoreFromADeliveredRepository()
    {
        var sut = new Host();

        var result = await ObserveAsync(sut, new { number = 4, Repository = "github.com/acme/plums", Branch = "workspace/lab/job", Base = "trunk", Head = Plums }, merged: false);

        Assert.Equal("PASSED", result.Outcome);
        Assert.Equal([Plums], sut.Observed);
    }

    [Theory]
    [InlineData("diverged")]
    [InlineData("ahead")]
    public async Task ARepositoryThatIsNotDeliveredStillStopsTheCheck(string compare)
    {
        var sut = new Host { Compare = compare };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ObserveAsync(sut, SecondMerge));

        Assert.Contains("does not cover every repository", error.Message);
    }

    [Fact]
    public async Task ADeliveryThatCannotBeReadIsUnknown()
    {
        var result = await ObserveAsync(new Host { Silent = true }, SecondMerge);

        Assert.Equal("UNKNOWN", result.Outcome);
    }

    [Fact]
    public async Task ARunnerWithoutPermissionForTheDeliveredRepositoryReadsNothingFromIt()
    {
        var sut = new Host();

        await Assert.ThrowsAsync<InvalidOperationException>(() => ObserveAsync(sut, SecondMerge, allowed: "github.com/acme/plums"));

        Assert.DoesNotContain(PearsMerged, sut.Observed);
    }
}

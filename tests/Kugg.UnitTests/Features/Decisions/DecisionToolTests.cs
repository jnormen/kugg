using Kugg.Features.Decisions;

namespace Kugg.UnitTests.Features.Decisions;

public sealed class DecisionToolTests
{
    private static readonly DecisionRequest Request = new("Which bin?", "Glass bottle",
        [new("glass", "Glass"), new("paper", "Paper")], "glass");

    [Theory]
    [InlineData("glass", false)]
    [InlineData(null, true)]
    public async Task CurrentModelSuppliesTheChoiceWithoutInventingProbabilities(string? choice, bool clarify)
    {
        var sut = DecisionTool.InRun;

        var result = await sut.DecideAsync(Request with { Choice = choice }, TestContext.Current.CancellationToken);

        Assert.Equal(choice, result.Choice);
        Assert.Equal(clarify, result.NeedsClarification);
        Assert.Null(result.Probabilities);
    }

    [Fact]
    public async Task InvalidRequestsNeverReachTheProvider()
    {
        var token = TestContext.Current.CancellationToken;
        var sut = new DecisionTool((_, _) => throw new InvalidOperationException("Unexpected call"));

        foreach (var request in new[] { Request with { Choices = [] }, Request with { Question = " " },
            Request with { Input = "" }, Request with { Choice = "metal" }, Request with { Choice = "" },
            Request with { Choices = [new("glass", "Glass"), new("glass", "Duplicate")] },
            Request with { Choices = [null!] } })
            await Assert.ThrowsAsync<InvalidDataException>(() => sut.DecideAsync(request, token));
    }

    [Fact]
    public async Task AProviderMustMeasureAllOptionsAndReturnAProbabilityDistribution()
    {
        var scores = new Dictionary<string, double> { ["glass"] = 1 };
        var sut = new DecisionTool((_, _) => Task.FromResult(new DecisionResult("glass", scores)));
        var token = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<InvalidDataException>(() => sut.DecideAsync(Request, token));
        scores["paper"] = 0.1;
        await Assert.ThrowsAsync<InvalidDataException>(() => sut.DecideAsync(Request, token));
        scores["paper"] = double.NaN;
        await Assert.ThrowsAsync<InvalidDataException>(() => sut.DecideAsync(Request, token));
    }

    [Fact]
    public async Task AnotherProviderUsesTheSameContractAndCannotInventAnOption()
    {
        var token = TestContext.Current.CancellationToken;
        var answer = new DecisionResult("paper", new Dictionary<string, double> { ["glass"] = 0.1, ["paper"] = 0.9 });
        var sut = new DecisionTool((request, ct) =>
        {
            Assert.Equal(Request, request);
            Assert.Equal(token, ct);
            return Task.FromResult(answer);
        });

        Assert.Equal(answer, await sut.DecideAsync(Request, token));
        answer = new("metal");
        await Assert.ThrowsAsync<InvalidDataException>(() => sut.DecideAsync(Request, token));
    }
}

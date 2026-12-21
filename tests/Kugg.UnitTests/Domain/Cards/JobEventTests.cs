using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;

namespace Kugg.UnitTests.Domain.Cards;

public sealed class JobEventTests
{
    [Theory]
    [InlineData("Waiting for a response: May it go on?", true)]
    [InlineData("Human answered: yes", false)]
    [InlineData("Which repository is this for?", false)]
    public void AsksOwner_IsTrue_When_TheCardPausedForTheOwner(string text, bool expected)
    {
        // Arrange
        var sut = new JobEvent(DateTimeOffset.UnixEpoch, text);

        // Act
        var asks = sut.AsksOwner;

        // Assert
        Assert.Equal(expected, asks);
    }

    [Fact]
    public void Serialize_SendsAsksOwnerToTheDashboard_When_TheEventIsAQuestion()
    {
        // Arrange
        JobEvent[] events = [new(DateTimeOffset.UnixEpoch, JobEvent.QuestionPrefix + "Go on?"), new(DateTimeOffset.UnixEpoch, "Entered build")];

        // Act
        var sut = JsonSerializer.Serialize(events, BoardJson.Options);

        // Assert
        Assert.Equal(1, sut.Split("\"asksOwner\": true").Length - 1);
        Assert.DoesNotContain("\"asksOwner\": false", sut);
    }

    [Fact]
    public void Deserialize_ReadsAStoredQuestion_When_TheFileHasNoFlag()
    {
        // Arrange
        const string stored = """[{"at":"2026-01-01T00:00:00+00:00","text":"Waiting for a response: Go on?"}]""";

        // Act
        var sut = JsonSerializer.Deserialize<JobEvent[]>(stored, BoardJson.Options)!;

        // Assert
        Assert.True(sut[0].AsksOwner);
    }
}

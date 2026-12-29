using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;

namespace Kugg.UnitTests.Domain.Cards;

public sealed class CardTagsTests
{
    [Fact]
    public void Typed_TrimsAndKeepsOneOfEachName_When_NamesRepeatInAnotherCase()
    {
        // Act
        var sut = CardTags.Typed([" Security ", "", "security", "UX", "Säkerhet & drift"]);

        // Assert
        Assert.Equal(["Security", "UX", "Säkerhet & drift"], sut);
    }

    [Fact]
    public void Typed_IsNull_When_NothingWasWritten()
    {
        // Act
        var sut = CardTags.Typed([" ", ""]);

        // Assert
        Assert.Null(sut);
    }

    [Theory]
    [InlineData("<b>")]
    [InlineData("two\nlines")]
    [InlineData("12345678901234567890123456789012345678901")]
    public void Typed_Refuses_When_TheNameIsNotATag(string name)
    {
        // Act
        var error = Assert.Throws<InvalidDataException>(() => CardTags.Typed([name]));

        // Assert
        Assert.Contains("40 characters", error.Message);
    }

    [Fact]
    public void Typed_Refuses_When_ThereAreTooMany()
    {
        // Arrange
        var names = Enumerable.Range(1, CardTags.Limit + 1).Select(n => "tag " + n);

        // Act and Assert
        Assert.Throws<InvalidDataException>(() => CardTags.Typed(names));
    }

    [Fact]
    public void Imported_LeavesOutTheTriggersOwnLabel_AndWhatCannotBeShown()
    {
        // Act
        var sut = CardTags.Imported(["ai-factory", "🔒 Security", "🎉", "Payments", null], "AI-Factory");

        // Assert
        Assert.Equal(["Security", "Payments"], sut);
    }

    [Fact]
    public void Imported_KeepsTheFirstTen_When_TheTicketHasMore()
    {
        // Act
        var sut = CardTags.Imported(Enumerable.Range(1, 30).Select(n => "tag " + n), null);

        // Assert
        Assert.Equal(CardTags.Limit, sut.Count);
    }

    [Fact]
    public void Chosen_KeepsTwo_AndSpellsThemAsTheBoardDoes()
    {
        // Act
        var sut = CardTags.Chosen([" security", "New area", "Third"], ["Security", "UX"]);

        // Assert
        Assert.Equal(["Security", "New area"], sut);
    }

    [Fact]
    public void InUse_PutsTheMostUsedFirst()
    {
        // Arrange
        Card[] cards = [Tagged("UX"), Tagged("Security", "ux"), Tagged("Payments", "Security", "UX"), Tagged()];

        // Act
        var sut = CardTags.InUse(cards);

        // Assert
        Assert.Equal(["UX", "Security", "Payments"], sut);
        Assert.Null(CardTags.InUse([Tagged()]));
    }

    private static Card Tagged(params string[] tags) =>
        new() { Id = "001", Title = "Any", Base = "", Branch = "", Tags = tags.Length == 0 ? null : [.. tags] };

    [Fact]
    public void Card_LoadsAndSavesWithoutTags_When_ItWasCreatedBeforeTags()
    {
        // Arrange
        var saved = JsonSerializer.Serialize(new Card { Id = "001", Title = "Old", Base = "", Branch = "" }, BoardJson.Options);

        // Act
        var sut = JsonSerializer.Deserialize<Card>(saved, BoardJson.Options)!;

        // Assert
        Assert.Null(sut.Tags);
        Assert.DoesNotContain("tags", saved, StringComparison.OrdinalIgnoreCase);
    }
}

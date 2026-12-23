using Kugg.Features.Repositories;

namespace Kugg.UnitTests.Features.Repositories;

public sealed class IgnoreFileTests
{
    [Theory]
    [InlineData("", "local/", "local/\n")]
    [InlineData("a\n", "a\r\nb\r\n\r\n", "a\nb\n")]
    [InlineData("a\r\n", "a\nb", "a\r\nb\r\n")]
    [InlineData("a\r\n", "a\n", null)]
    [InlineData("a\n", "", "")]
    public void Compose_ChangesOnlyWhatThePersonChanged(string before, string edited, string? expected) =>
        Assert.Equal(expected, IgnoreFile.Compose(before, edited));
}

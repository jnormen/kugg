using Kugg.Features.Repositories;

namespace Kugg.UnitTests.Features.Repositories;

public sealed class NeverPushTests
{
    [Theory]
    [InlineData(".env", true)]
    [InlineData("src/api/.env", true)]
    [InlineData("src/.ENV.local", true)]
    [InlineData("certs/server.pem", true)]
    [InlineData(".env.example", false)]
    [InlineData("src/environment.ts", false)]
    [InlineData("docs/key.md", false)]
    public void Defaults_StopSecretFilesAndLetTemplatesThrough(string path, bool stopped)
    {
        var sut = new NeverPush(NeverPush.Defaults);

        Assert.Equal(stopped, sut.Matches(path));
    }

    [Theory]
    [InlineData("local/", "src/local/a.txt", true)]
    [InlineData("local/", "src/local", false)]
    [InlineData("/config.json", "config.json", true)]
    [InlineData("/config.json", "src/config.json", false)]
    [InlineData("src/*.txt", "src/a.txt", true)]
    [InlineData("src/*.txt", "src/deep/a.txt", false)]
    [InlineData("src/**/a.txt", "src/a.txt", true)]
    [InlineData("src/**/a.txt", "src/one/two/a.txt", true)]
    [InlineData("a?.txt", "ab.txt", true)]
    [InlineData("a+b.txt", "aab.txt", false)]
    public void Patterns_ReadLikeAnIgnoreFile(string pattern, string path, bool stopped)
    {
        var sut = new NeverPush([pattern]);

        Assert.Equal(stopped, sut.Matches(path));
    }

    [Fact]
    public void LastMatchingPattern_Decides()
    {
        var sut = new NeverPush(["*.txt", "!notes.txt", "secret/notes.txt"]);

        Assert.True(sut.Matches("a.txt"));
        Assert.False(sut.Matches("notes.txt"));
        Assert.True(sut.Matches("secret/notes.txt"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("!")]
    [InlineData("/")]
    [InlineData("# note")]
    [InlineData("a\nb")]
    [InlineData("[ab].txt")]
    [InlineData("a\\b")]
    public void Check_RejectsWhatCannotBeReadAsOnePattern(string pattern) =>
        Assert.Throws<InvalidDataException>(() => NeverPush.Check([pattern]));
}

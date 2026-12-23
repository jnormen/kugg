using Kugg.Features.Repositories;

namespace Kugg.UnitTests.Features.Repositories;

public sealed class SecretFilesTests
{
    [Theory]
    [InlineData(".env", true)]
    [InlineData("src/api/.env", true)]
    [InlineData("src/.ENV.local", true)]
    [InlineData(".env/values.txt", true)]
    [InlineData("certs/server.pem", true)]
    [InlineData("home/.ssh/config", true)]
    [InlineData(".env.example", false)]
    [InlineData("src/environment.ts", false)]
    [InlineData("docs/key.md", false)]
    [InlineData("docs/.ssh", false)]
    public void Matches_StopsSecretFilesAndLetsTemplatesThrough(string path, bool stopped) =>
        Assert.Equal(stopped, SecretFiles.Matches(path));
}

using Kugg.Features.Repositories;

namespace Kugg.UnitTests.Features.Repositories;

public sealed class RepoClonesTests
{
    [Theory]
    [InlineData("github.com/team/api", "https://github.com/team/api", "git@github.com:team/api")]
    [InlineData("dev.azure.com/org/project/_git/api", "https://dev.azure.com/org/project/_git/api", "git@ssh.dev.azure.com:v3/org/project/api")]
    public void Addresses_TriesHttpsThenSsh(string repository, string https, string ssh) =>
        Assert.Equal([https, ssh], RepoClones.Addresses(repository));

    [Theory]
    [InlineData("api")]
    [InlineData("/srv/api")]
    [InlineData(@"C:\work\api")]
    [InlineData("github.com/team/../../etc")]
    [InlineData("github.com/team/api --upload-pack=x")]
    [InlineData("-host/team/api")]
    [InlineData("github.com/team/api?token=1")]
    public void Addresses_RefusesWhatIsNotARepositoryAddress(string repository) =>
        Assert.Throws<InvalidDataException>(() => RepoClones.Addresses(repository));
}

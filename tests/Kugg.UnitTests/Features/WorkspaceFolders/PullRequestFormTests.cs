using Kugg.Dashboard.Features.WorkspaceFolders;

namespace Kugg.UnitTests.Features.WorkspaceFolders;

public sealed class PullRequestFormTests
{
    [Theory]
    [InlineData("github.com/acme/api", "https://github.com/acme/api/compare/main...kugg/ignore-file-1?expand=1")]
    [InlineData("dev.azure.com/acme/shop/_git/api", "https://dev.azure.com/acme/shop/_git/api/pullrequestcreate?sourceRef=kugg%2Fignore-file-1&targetRef=main")]
    [InlineData("git.example.org/acme/api", null)]
    public void Link_OpensTheFormOfAKnownHost(string repository, string? expected) =>
        Assert.Equal(expected, PullRequestForm.Link(repository, "main", "kugg/ignore-file-1"));
}

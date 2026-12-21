using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.UnitTests.Features.Repositories;

public sealed class CardRepositoryTests
{
    [Fact]
    public void Resolve_RequiresIdentityWhenTwoRepositoriesShareAName()
    {
        WorkspaceRepo[] sut = [new("example.org/team/service", "service", "/work/service"),
            new("example.org/other/service", "service", "")];

        Assert.Throws<InvalidOperationException>(() => CardRepository.Resolve(sut, "Service"));
        Assert.Equal(sut[0], CardRepository.Resolve(sut, "/work/service"));
        Assert.Equal(sut[1], CardRepository.Resolve(sut, "git@example.org:other/service.git"));
        Assert.Null(CardRepository.Resolve(sut, ""));
        Assert.Null(CardRepository.Resolve(sut, "example.org/missing/service"));
        Assert.Equal(sut[1], CardRepository.Resolve([sut[1]], " Service "));
    }
}

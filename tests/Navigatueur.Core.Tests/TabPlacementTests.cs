using Navigatueur.Core.Tabs;
using Xunit;

namespace Navigatueur.Core.Tests;

public class TabPlacementTests
{
    [Fact]
    public void ALinkOpensAfterItsTab_AndAfterTheOnesAlreadyOpenedFromIt()
    {
        var page = Guid.NewGuid();
        var other = Guid.NewGuid();

        Assert.Equal(1, TabPlacement.AfterOpener(new Guid?[] { null }, 0, page));
        Assert.Equal(1, TabPlacement.AfterOpener(new Guid?[] { null, null }, 0, page));
        Assert.Equal(3, TabPlacement.AfterOpener(new Guid?[] { null, page, page, null }, 0, page));
        Assert.Equal(2, TabPlacement.AfterOpener(new Guid?[] { null, null, other, page }, 1, page));
    }
}

using Hisn.Platform.Windows.Implementations;
using Xunit;

namespace Hisn.Tests;

public sealed class WindowsWfpGatewayTests
{
    [Fact]
    public void ProviderAndSubLayerKeys_AreDistinctNonEmptyGuids()
    {
        Assert.NotEqual(Guid.Empty, WindowsWfpGateway.ProviderKey);
        Assert.NotEqual(Guid.Empty, WindowsWfpGateway.SubLayerKey);
        Assert.NotEqual(WindowsWfpGateway.ProviderKey, WindowsWfpGateway.SubLayerKey);
        Assert.Equal(new Guid("A4D8B912-3F4E-4B8A-9C12-7E5A1F8D0001"), WindowsWfpGateway.ProviderKey);
        Assert.Equal(new Guid("A4D8B912-3F4E-4B8A-9C12-7E5A1F8D0002"), WindowsWfpGateway.SubLayerKey);
    }

    [Fact]
    public void IsOwnedByHisnFilter_ReturnsTrue_WhenProviderKeyMatchesWithArbitrarySubLayer()
    {
        var arbitrarySubLayer = new Guid("11111111-2222-3333-4444-555555555555");

        var owned = WindowsWfpGateway.IsOwnedByHisnFilter(WindowsWfpGateway.ProviderKey, arbitrarySubLayer);

        Assert.True(owned);
    }

    [Fact]
    public void IsOwnedByHisnFilter_ReturnsTrue_WhenSubLayerMatchesAndProviderKeyIsNull()
    {
        var owned = WindowsWfpGateway.IsOwnedByHisnFilter(null, WindowsWfpGateway.SubLayerKey);

        Assert.True(owned);
    }

    [Fact]
    public void IsOwnedByHisnFilter_ReturnsTrue_WhenSubLayerMatchesWithUnrelatedProviderKey()
    {
        var unrelatedProvider = new Guid("AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE");

        var owned = WindowsWfpGateway.IsOwnedByHisnFilter(unrelatedProvider, WindowsWfpGateway.SubLayerKey);

        Assert.True(owned);
    }

    [Fact]
    public void IsOwnedByHisnFilter_ReturnsFalse_WhenBothProviderAndSubLayerAreUnrelated()
    {
        var unrelatedProvider = new Guid("AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE");
        var unrelatedSubLayer = new Guid("11111111-2222-3333-4444-555555555555");

        var owned = WindowsWfpGateway.IsOwnedByHisnFilter(unrelatedProvider, unrelatedSubLayer);

        Assert.False(owned);
    }

    [Fact]
    public void IsOwnedByHisnFilter_ReturnsFalse_WhenProviderKeyIsNullAndSubLayerIsUnrelated()
    {
        var unrelatedSubLayer = new Guid("11111111-2222-3333-4444-555555555555");

        var owned = WindowsWfpGateway.IsOwnedByHisnFilter(null, unrelatedSubLayer);

        Assert.False(owned);
    }
}

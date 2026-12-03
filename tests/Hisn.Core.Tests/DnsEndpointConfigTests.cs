using Hisn.Core.Models;
using Xunit;

namespace Hisn.Core.Tests;

public class DnsEndpointConfigTests
{
    [Theory]
    [InlineData(FamilyDnsProvider.CloudflareFamily, "1.1.1.3", "1.0.0.3")]
    [InlineData(FamilyDnsProvider.ControlDFamily, "76.76.2.2", "76.76.10.2")]
    [InlineData(FamilyDnsProvider.AdGuardFamily, "94.140.14.15", "94.140.15.16")]
    public void Resolve_ReturnsValidFamilyEndpoints(FamilyDnsProvider provider, string primaryIpv4, string secondaryIpv4)
    {
        var config = DnsEndpointConfig.Resolve(provider);

        Assert.Equal(provider, config.Provider);
        Assert.NotEmpty(config.DisplayName);
        Assert.Contains(primaryIpv4, config.Ipv4Addresses);
        Assert.Contains(secondaryIpv4, config.Ipv4Addresses);
        Assert.NotEmpty(config.Ipv6Addresses);
        Assert.StartsWith("https://", config.DohTemplateUri, StringComparison.OrdinalIgnoreCase);
    }
}

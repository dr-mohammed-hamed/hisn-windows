using System.Net.NetworkInformation;
using Hisn.Platform.Windows.Implementations;
using Xunit;

namespace Hisn.Tests;

public sealed class WindowsNetworkGatewayTests
{
    [Fact]
    public void ShouldTargetAdapter_IncludesActiveWifiWithIpv4Only()
    {
        var result = WindowsNetworkGateway.ShouldTargetAdapter(
            OperationalStatus.Up,
            NetworkInterfaceType.Wireless80211,
            "Intel(R) Dual Band Wireless-AC 8260",
            supportsIpv4: true,
            supportsIpv6: false,
            hasGateway: true,
            includeDownOrNoGateway: false);

        Assert.True(result);
    }

    [Theory]
    [InlineData("Intel(R) Dual Band Wireless-AC 8260-WFP Native MAC Layer LightWeight Filter-0000", NetworkInterfaceType.Wireless80211)]
    [InlineData("Intel(R) Dual Band Wireless-AC 8260-QoS Packet Scheduler-0000", NetworkInterfaceType.Wireless80211)]
    [InlineData("Intel(R) Dual Band Wireless-AC 8260-Virtual WiFi Filter Driver-0000", NetworkInterfaceType.Wireless80211)]
    [InlineData("Intel(R) Dual Band Wireless-AC 8260-Native WiFi Filter Driver-0000", NetworkInterfaceType.Wireless80211)]
    [InlineData("Intel(R) Dual Band Wireless-AC 8260-WFP 802.3 MAC Layer LightWeight Filter-0000", NetworkInterfaceType.Wireless80211)]
    [InlineData("WAN Miniport (IP)", NetworkInterfaceType.Ethernet)]
    [InlineData("WAN Miniport (IPv6)", NetworkInterfaceType.Ethernet)]
    [InlineData("WAN Miniport (Network Monitor)", NetworkInterfaceType.Ethernet)]
    public void ShouldTargetAdapter_ExcludesNdisFilterAndWanMiniportPseudoAdapters(
        string description,
        NetworkInterfaceType interfaceType)
    {
        // Even if OperationalStatus is Up and type is Ethernet/Wireless80211, non-IP LWF/WAN pseudo-adapters must be excluded.
        Assert.False(WindowsNetworkGateway.ShouldTargetAdapter(
            OperationalStatus.Up,
            interfaceType,
            description,
            supportsIpv4: false,
            supportsIpv6: false,
            hasGateway: false,
            includeDownOrNoGateway: false));

        // Defense-in-depth: also excluded by description even if a driver reports IP support or during teardown.
        Assert.False(WindowsNetworkGateway.ShouldTargetAdapter(
            OperationalStatus.Up,
            interfaceType,
            description,
            supportsIpv4: true,
            supportsIpv6: false,
            hasGateway: false,
            includeDownOrNoGateway: true));
    }

    [Fact]
    public void ShouldTargetAdapter_ExcludesAdapterWithoutIpv4OrIpv6EvenWithNormalDescription()
    {
        var result = WindowsNetworkGateway.ShouldTargetAdapter(
            OperationalStatus.Up,
            NetworkInterfaceType.Ethernet,
            "Generic Virtual Interface",
            supportsIpv4: false,
            supportsIpv6: false,
            hasGateway: false,
            includeDownOrNoGateway: false);

        Assert.False(result);
    }

    [Fact]
    public void ShouldTargetAdapter_IncludesDownEthernetWithIpv4DuringTeardown()
    {
        var duringEnforcement = WindowsNetworkGateway.ShouldTargetAdapter(
            OperationalStatus.Down,
            NetworkInterfaceType.Ethernet,
            "Realtek PCIe GbE Family Controller",
            supportsIpv4: true,
            supportsIpv6: false,
            hasGateway: false,
            includeDownOrNoGateway: false);

        var duringTeardown = WindowsNetworkGateway.ShouldTargetAdapter(
            OperationalStatus.Down,
            NetworkInterfaceType.Ethernet,
            "Realtek PCIe GbE Family Controller",
            supportsIpv4: true,
            supportsIpv6: false,
            hasGateway: false,
            includeDownOrNoGateway: true);

        Assert.False(duringEnforcement);
        Assert.True(duringTeardown);
    }
}

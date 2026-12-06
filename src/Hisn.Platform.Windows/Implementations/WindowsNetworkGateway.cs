using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Native;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.NetworkManagement.IpHelper;

namespace Hisn.Platform.Windows.Implementations;

public sealed class WindowsNetworkGateway : ISafeNetworkGateway, IDisposable
{
    private const uint DnsInterfaceSettingsVersion1 = 1;
    private const ulong DnsSettingIpv6 = 0x0001;
    private const ulong DnsSettingNameserver = 0x0002;
    private const string GatewayName = "WindowsNetworkGateway";

    private static readonly string[] ExcludedDescriptionKeywords =
    [
        "Loopback",
        "Teredo",
        "isatap",
        "Bluetooth",
        "NPF",
        "WinPcap",
        "Npcap",
        "LightWeight Filter",
        "QoS Packet Scheduler",
        "Filter Driver",
        "WAN Miniport"
    ];

    private readonly SemaphoreSlim _networkLock = new(1, 1);
    private readonly ConcurrentDictionary<Guid, byte> _ipv6UnsupportedAdapters = new();
    private readonly ILogger<WindowsNetworkGateway> _logger;

    public WindowsNetworkGateway(ILogger<WindowsNetworkGateway>? logger = null)
    {
        _logger = logger ?? NullLogger<WindowsNetworkGateway>.Instance;
    }

    public async Task<ShieldResult> SetAdapterDnsServersAsync(
        IReadOnlyList<string> primaryIpv4,
        IReadOnlyList<string> primaryIpv6,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(primaryIpv4);
        ArgumentNullException.ThrowIfNull(primaryIpv6);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryValidateAddresses(primaryIpv4, AddressFamily.InterNetwork, out var ipv4Error))
        {
            return ShieldResult.Fail(GatewayName, ipv4Error);
        }

        if (!TryValidateAddresses(primaryIpv6, AddressFamily.InterNetworkV6, out var ipv6Error))
        {
            return ShieldResult.Fail(GatewayName, ipv6Error);
        }

        await _networkLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var adapters = GetTargetAdapters(includeDownOrNoGateway: false);
            if (adapters.Count == 0)
            {
                return ShieldResult.Fail(GatewayName, "No active network adapters found.");
            }

            var ipv4ServerList = primaryIpv4.Count > 0 ? string.Join(",", primaryIpv4) : null;
            var ipv6ServerList = primaryIpv6.Count > 0 ? string.Join(",", primaryIpv6) : null;

            var expectedV4 = ParseAddressSet(primaryIpv4, AddressFamily.InterNetwork);
            var expectedV6 = ParseAddressSet(primaryIpv6, AddressFamily.InterNetworkV6);

            var successCount = 0;
            var anyChanged = false;
            WIN32_ERROR lastError = WIN32_ERROR.NO_ERROR;

            foreach (var (nic, interfaceGuid) in adapters)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var ipProps = nic.GetIPProperties();
                var supportsIpv4 = nic.Supports(NetworkInterfaceComponent.IPv4);
                var ipv4Ok = ipv4ServerList is null || !supportsIpv4;
                if (!ipv4Ok && ipv4ServerList is not null)
                {
                    if (HasExactStaticDnsMatch(interfaceGuid, expectedV4, isIpv6: false, ipProps, AddressFamily.InterNetwork))
                    {
                        ipv4Ok = true;
                    }
                    else
                    {
                        var err4 = ApplyInterfaceDns(interfaceGuid, DnsSettingNameserver, ipv4ServerList);
                        if (err4 == WIN32_ERROR.ERROR_ACCESS_DENIED)
                        {
                            return ShieldResult.Fail(
                                GatewayName,
                                "Administrator or LocalSystem privileges required to configure adapter DNS.");
                        }

                        if (err4 == WIN32_ERROR.NO_ERROR)
                        {
                            ipv4Ok = true;
                            anyChanged = true;
                        }
                        else
                        {
                            lastError = err4;
                            _logger.LogWarning(
                                "Failed to set IPv4 DNS on adapter {AdapterName} ({InterfaceGuid}): Win32 error {ErrorCode}.",
                                nic.Name,
                                interfaceGuid,
                                (uint)err4);
                        }
                    }
                }

                var ipv6Ok = ipv6ServerList is null || !IsIpv6ActiveOnAdapter(nic);
                if (!ipv6Ok && ipv6ServerList is not null)
                {
                    if (HasExactStaticDnsMatch(interfaceGuid, expectedV6, isIpv6: true, ipProps, AddressFamily.InterNetworkV6))
                    {
                        ipv6Ok = true;
                    }
                    else
                    {
                        var err6 = ApplyInterfaceDns(interfaceGuid, DnsSettingIpv6 | DnsSettingNameserver, ipv6ServerList);
                        if (err6 == WIN32_ERROR.ERROR_ACCESS_DENIED)
                        {
                            return ShieldResult.Fail(
                                GatewayName,
                                "Administrator or LocalSystem privileges required to configure adapter DNS.");
                        }

                        if (err6 == WIN32_ERROR.NO_ERROR)
                        {
                            ipv6Ok = true;
                            anyChanged = true;
                            _ipv6UnsupportedAdapters.TryRemove(interfaceGuid, out _);
                        }
                        else
                        {
                            lastError = err6;
                            if (err6 is WIN32_ERROR.ERROR_NOT_SUPPORTED or WIN32_ERROR.ERROR_FILE_NOT_FOUND or WIN32_ERROR.ERROR_INVALID_PARAMETER)
                            {
                                _ipv6UnsupportedAdapters[interfaceGuid] = 1;
                            }
                            _logger.LogDebug(
                                "IPv6 DNS configuration skipped/failed on adapter {AdapterName} ({InterfaceGuid}): Win32 error {ErrorCode}.",
                                nic.Name,
                                interfaceGuid,
                                (uint)err6);
                        }
                    }
                }

                if ((ipv4ServerList is not null && supportsIpv4 && ipv4Ok) ||
                    ((ipv4ServerList is null || !supportsIpv4) && ipv6Ok))
                {
                    successCount++;
                }
            }

            if (anyChanged)
            {
                _ = DnsApiNative.DnsFlushResolverCache();
            }

            if (successCount == 0)
            {
                return ShieldResult.Fail(
                    GatewayName,
                    $"Failed to configure DNS on any active network adapter. Last Win32 error: {(uint)lastError}.");
            }

            return ShieldResult.Ok(GatewayName);
        }
        finally
        {
            _networkLock.Release();
        }
    }

    public async Task<ShieldResult> ResetAdapterDnsToDhcpAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _networkLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var adapters = GetTargetAdapters(includeDownOrNoGateway: true);
            WIN32_ERROR lastFailure = WIN32_ERROR.NO_ERROR;
            var anyChanged = false;

            foreach (var (nic, interfaceGuid) in adapters)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (nic.Supports(NetworkInterfaceComponent.IPv4) && HasStaticDnsConfigured(interfaceGuid, isIpv6: false))
                {
                    var err4 = ApplyInterfaceDns(interfaceGuid, DnsSettingNameserver, null);
                    if (err4 == WIN32_ERROR.ERROR_ACCESS_DENIED)
                    {
                        return ShieldResult.Fail(
                            GatewayName,
                            "Administrator or LocalSystem privileges required to reset adapter DNS.");
                    }

                    if (err4 == WIN32_ERROR.NO_ERROR)
                    {
                        anyChanged = true;
                    }
                    else
                    {
                        lastFailure = err4;
                        _logger.LogWarning(
                            "Failed to reset IPv4 DNS to DHCP on adapter {AdapterName} ({InterfaceGuid}): Win32 error {ErrorCode}.",
                            nic.Name,
                            interfaceGuid,
                            (uint)err4);
                    }
                }

                if (IsIpv6ActiveOnAdapter(nic) && HasStaticDnsConfigured(interfaceGuid, isIpv6: true))
                {
                    var err6 = ApplyInterfaceDns(interfaceGuid, DnsSettingIpv6 | DnsSettingNameserver, null);
                    if (err6 == WIN32_ERROR.ERROR_ACCESS_DENIED)
                    {
                        return ShieldResult.Fail(
                            GatewayName,
                            "Administrator or LocalSystem privileges required to reset IPv6 adapter DNS.");
                    }

                    if (err6 == WIN32_ERROR.NO_ERROR)
                    {
                        anyChanged = true;
                    }
                    else
                    {
                        lastFailure = err6;
                        _logger.LogDebug(
                            "Failed to reset IPv6 DNS to DHCP on adapter {AdapterName} ({InterfaceGuid}): Win32 error {ErrorCode}.",
                            nic.Name,
                            interfaceGuid,
                            (uint)err6);
                    }
                }
            }

            if (anyChanged)
            {
                _ = DnsApiNative.DnsFlushResolverCache();
            }

            return lastFailure == WIN32_ERROR.NO_ERROR
                ? ShieldResult.Ok(GatewayName)
                : ShieldResult.Fail(GatewayName, $"One or more adapters failed to reset DNS to DHCP (Win32 error {(uint)lastFailure}).");
        }
        finally
        {
            _networkLock.Release();
        }
    }

    public Task<IReadOnlyList<string>> GetCurrentDnsAddressesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        foreach (var (nic, _) in GetTargetAdapters(includeDownOrNoGateway: false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var addr in nic.GetIPProperties().DnsAddresses)
            {
                var str = addr.ToString();
                if (distinct.Add(str))
                {
                    result.Add(str);
                }
            }
        }

        return Task.FromResult<IReadOnlyList<string>>(result);
    }

    public Task<bool> IsLockedToExpectedDnsAsync(
        IReadOnlyList<string> expectedIpv4,
        IReadOnlyList<string> expectedIpv6,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedIpv4);
        ArgumentNullException.ThrowIfNull(expectedIpv6);
        cancellationToken.ThrowIfCancellationRequested();

        var expectedV4Set = ParseAddressSet(expectedIpv4, AddressFamily.InterNetwork);
        var expectedV6Set = ParseAddressSet(expectedIpv6, AddressFamily.InterNetworkV6);

        if (expectedV4Set.Count == 0 && expectedV6Set.Count == 0)
        {
            return Task.FromResult(false);
        }

        var adapters = GetTargetAdapters(includeDownOrNoGateway: false);
        if (adapters.Count == 0)
        {
            return Task.FromResult(false);
        }

        foreach (var (nic, interfaceGuid) in adapters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dnsAddresses = nic.GetIPProperties().DnsAddresses;

            if (expectedV4Set.Count > 0 && nic.Supports(NetworkInterfaceComponent.IPv4))
            {
                var ipv4Dns = dnsAddresses
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                    .ToList();

                if (ipv4Dns.Count == 0 || ipv4Dns.Any(a => !expectedV4Set.Contains(a)))
                {
                    return Task.FromResult(false);
                }
            }

            if (expectedV6Set.Count > 0)
            {
                var ipv6Dns = dnsAddresses
                    .Where(a => a.AddressFamily == AddressFamily.InterNetworkV6)
                    .ToList();

                if (ipv6Dns.Any(a => !expectedV6Set.Contains(a)))
                {
                    return Task.FromResult(false);
                }

                if (IsIpv6ActiveOnAdapter(nic) &&
                    !_ipv6UnsupportedAdapters.ContainsKey(interfaceGuid) &&
                    ipv6Dns.Count == 0)
                {
                    return Task.FromResult(false);
                }
            }
        }

        return Task.FromResult(true);
    }

    public Task<bool> IsCleanStateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var (nic, interfaceGuid) in GetTargetAdapters(includeDownOrNoGateway: true))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (nic.Supports(NetworkInterfaceComponent.IPv4) && HasStaticDnsConfigured(interfaceGuid, isIpv6: false))
            {
                return Task.FromResult(false);
            }

            if (IsIpv6ActiveOnAdapter(nic) && HasStaticDnsConfigured(interfaceGuid, isIpv6: true))
            {
                return Task.FromResult(false);
            }
        }

        return Task.FromResult(true);
    }

    public Task FlushDnsCacheAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            if (!DnsApiNative.DnsFlushResolverCache())
            {
                _logger.LogDebug("DnsFlushResolverCache returned false.");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to flush Windows DNS resolver cache.");
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _networkLock.Dispose();
    }

    private static bool HasExactStaticDnsMatch(
        Guid interfaceGuid,
        HashSet<IPAddress> expected,
        bool isIpv6,
        IPInterfaceProperties ipProps,
        AddressFamily family)
    {
        if (!HasStaticDnsConfigured(interfaceGuid, isIpv6))
        {
            return false;
        }

        var actual = ipProps.DnsAddresses
            .Where(a => a.AddressFamily == family)
            .ToList();

        return actual.Count == expected.Count && actual.All(expected.Contains);
    }

    internal static ulong BuildQueryDnsSettingsFlags(bool isIpv6)
        => isIpv6 ? DnsSettingIpv6 : 0;

    private static unsafe bool HasStaticDnsConfigured(Guid interfaceGuid, bool isIpv6)
    {
        var settings = new DNS_INTERFACE_SETTINGS
        {
            Version = DnsInterfaceSettingsVersion1,
            Flags = BuildQueryDnsSettingsFlags(isIpv6)
        };

        try
        {
            var err = PInvoke.GetInterfaceDnsSettings(interfaceGuid, ref settings);
            if (err != WIN32_ERROR.NO_ERROR)
            {
                // If IPv6 is not supported on this adapter, treat as not configured rather than stuck.
                if (isIpv6 && err is WIN32_ERROR.ERROR_NOT_SUPPORTED or WIN32_ERROR.ERROR_FILE_NOT_FOUND or WIN32_ERROR.ERROR_INVALID_PARAMETER)
                {
                    return false;
                }

                return true; // Assume configured so reset/apply runs safely on transient errors.
            }

            var rawServers = settings.NameServer.Value is null ? null : settings.NameServer.ToString();
            if (string.IsNullOrWhiteSpace(rawServers))
            {
                return false;
            }

            var targetFamily = isIpv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
            var tokens = rawServers.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var token in tokens)
            {
                if (IPAddress.TryParse(token, out var addr) && addr.AddressFamily == targetFamily)
                {
                    return true;
                }
            }

            return false;
        }
        finally
        {
            PInvoke.FreeInterfaceDnsSettings(ref settings);
        }
    }

    private static unsafe WIN32_ERROR ApplyInterfaceDns(Guid interfaceGuid, ulong flags, string? nameServers)
    {
        fixed (char* pServers = nameServers)
        {
            var settings = new DNS_INTERFACE_SETTINGS
            {
                Version = DnsInterfaceSettingsVersion1,
                Flags = flags,
                NameServer = nameServers is null ? default : new PWSTR(pServers)
            };

            return PInvoke.SetInterfaceDnsSettings(interfaceGuid, in settings);
        }
    }

    private static HashSet<IPAddress> ParseAddressSet(IReadOnlyList<string> addresses, AddressFamily family)
    {
        var set = new HashSet<IPAddress>();
        foreach (var raw in addresses)
        {
            if (IPAddress.TryParse(raw, out var parsed) && parsed.AddressFamily == family)
            {
                set.Add(parsed);
            }
        }

        return set;
    }

    private static bool TryValidateAddresses(
        IReadOnlyList<string> addresses,
        AddressFamily expectedFamily,
        out string errorMessage)
    {
        foreach (var raw in addresses)
        {
            if (!IPAddress.TryParse(raw, out var parsed) || parsed.AddressFamily != expectedFamily)
            {
                errorMessage = $"Invalid {expectedFamily} DNS address '{raw}'.";
                return false;
            }
        }

        errorMessage = string.Empty;
        return true;
    }

    internal static bool ShouldTargetAdapter(
        OperationalStatus operationalStatus,
        NetworkInterfaceType interfaceType,
        string? description,
        bool supportsIpv4,
        bool supportsIpv6,
        bool hasGateway,
        bool includeDownOrNoGateway)
    {
        if (!includeDownOrNoGateway && operationalStatus != OperationalStatus.Up)
        {
            return false;
        }

        if (interfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
        {
            return false;
        }

        // Exclude NDIS LightWeight Filters, QoS Packet Schedulers, and other non-IP pseudo-adapters
        // that .NET 10 enumerates with OperationalStatus.Up and Ethernet/Wireless80211 types.
        if (!supportsIpv4 && !supportsIpv6)
        {
            return false;
        }

        if (IsExcludedDescription(description ?? string.Empty))
        {
            return false;
        }

        return includeDownOrNoGateway ||
               IsEthernetOrWireless(interfaceType) ||
               hasGateway;
    }

    private static List<(NetworkInterface Adapter, Guid InterfaceGuid)> GetTargetAdapters(bool includeDownOrNoGateway)
    {
        var candidates = new List<(NetworkInterface Adapter, Guid InterfaceGuid)>();

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (!Guid.TryParse(nic.Id, out var interfaceGuid))
            {
                continue;
            }

            var supportsIpv4 = nic.Supports(NetworkInterfaceComponent.IPv4);
            var supportsIpv6 = nic.Supports(NetworkInterfaceComponent.IPv6);
            var hasGateway = !includeDownOrNoGateway &&
                             !IsEthernetOrWireless(nic.NetworkInterfaceType) &&
                             (supportsIpv4 || supportsIpv6) &&
                             HasGatewayAddress(nic);

            if (ShouldTargetAdapter(
                nic.OperationalStatus,
                nic.NetworkInterfaceType,
                nic.Description,
                supportsIpv4,
                supportsIpv6,
                hasGateway,
                includeDownOrNoGateway))
            {
                candidates.Add((nic, interfaceGuid));
            }
        }

        return candidates;
    }

    private static bool IsExcludedDescription(string description)
    {
        foreach (var keyword in ExcludedDescriptionKeywords)
        {
            if (description.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsIpv6ActiveOnAdapter(NetworkInterface nic)
    {
        if (!nic.Supports(NetworkInterfaceComponent.IPv6))
        {
            return false;
        }

        try
        {
            _ = nic.GetIPProperties().GetIPv6Properties();
            return true;
        }
        catch (NetworkInformationException)
        {
            return false;
        }
    }

    private static bool HasGatewayAddress(NetworkInterface nic)
    {
        try
        {
            return nic.GetIPProperties().GatewayAddresses.Count > 0;
        }
        catch (NetworkInformationException)
        {
            return false;
        }
    }

    private static bool IsEthernetOrWireless(NetworkInterfaceType type) =>
        type is NetworkInterfaceType.Ethernet
            or NetworkInterfaceType.Ethernet3Megabit
            or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx
            or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.Wireless80211;
}

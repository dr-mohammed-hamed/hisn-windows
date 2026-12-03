using System.Net;
using System.Net.Sockets;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Data;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Windows.Win32;
using Windows.Win32.NetworkManagement.WindowsFilteringPlatform;

namespace Hisn.Platform.Windows.Implementations;

public sealed class WindowsWfpGateway : ISafeWfpGateway, IDisposable
{
    private const string GatewayName = "WindowsWfpGateway";
    private const uint RpcCAuthnWinnt = 10;
    private const uint ErrorSuccess = 0;
    private const uint ErrorAccessDenied = 5;
    private const uint FwpEProviderNotFound = 0x80320005;
    private const uint FwpESublayerNotFound = 0x80320007;
    private const uint FwpEAlreadyExists = 0x80320009;
    private const uint FwpEInUse = 0x8032000A;

    private const uint FwpmProviderFlagPersistent = 0x00000001;
    private const uint FwpmSublayerFlagPersistent = 0x00000001;

    private const ulong PermitWeight = 100;
    private const ulong BlockWeight = 50;
    private const ushort SubLayerWeight = 0xFFFF;

    private const byte ProtocolTcp = 6;
    private const byte ProtocolUdp = 17;

    internal static readonly Guid ProviderKey = new("A4D8B912-3F4E-4B8A-9C12-7E5A1F8D0001");
    internal static readonly Guid SubLayerKey = new("A4D8B912-3F4E-4B8A-9C12-7E5A1F8D0002");
    internal static readonly Guid AppFirewallSubLayerKey = new("A4D8B912-3F4E-4B8A-9C12-7E5A1F8D0003");

    private static readonly string[] PrivateLanCidrs =
    [
        "10.0.0.0/8",
        "172.16.0.0/12",
        "192.168.0.0/16",
        "169.254.0.0/16"
    ];

    private readonly ILogger<WindowsWfpGateway> _logger;
    private readonly SemaphoreSlim _wfpLock = new(1, 1);

    public WindowsWfpGateway(ILogger<WindowsWfpGateway>? logger = null)
    {
        _logger = logger ?? NullLogger<WindowsWfpGateway>.Instance;
    }

    public async Task<ShieldResult> RegisterFamilyDnsFiltersAsync(
        IReadOnlyList<string> allowedIpv4DnsIps,
        IReadOnlyList<string> allowedIpv6DnsIps,
        IReadOnlyList<string> allowedDohIps,
        NetworkShieldConfig networkConfig,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(allowedIpv4DnsIps);
        ArgumentNullException.ThrowIfNull(allowedIpv6DnsIps);
        ArgumentNullException.ThrowIfNull(allowedDohIps);
        ArgumentNullException.ThrowIfNull(networkConfig);
        cancellationToken.ThrowIfCancellationRequested();

        await _wfpLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!TryOpenEngine(out var engineHandle, out var openFailure))
            {
                return openFailure;
            }

            using (engineHandle)
            {
                var txErr = PInvoke.FwpmTransactionBegin0(engineHandle, 0);
                if (txErr != ErrorSuccess)
                {
                    return FailFromCode("FwpmTransactionBegin0", txErr);
                }

                try
                {
                    EnsureProviderAndSubLayer(engineHandle);
                    DeleteAllProviderFilters(engineHandle, cancellationToken);

                    // Rule Group 1: PERMIT Allowed DNS (Weight = 100)
                    AddHostPortFilters(engineHandle, IPAddress.Loopback, 53, FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight, "Hisn Permit Loopback V4 DNS");
                    AddHostPortFilters(engineHandle, IPAddress.IPv6Loopback, 53, FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight, "Hisn Permit Loopback V6 DNS");

                    foreach (var rawIp in allowedIpv4DnsIps)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (IPAddress.TryParse(rawIp, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
                        {
                            AddHostPortFilters(engineHandle, ip, 53, FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight, $"Hisn Permit Family DNS V4 {ip}");
                        }
                    }

                    foreach (var rawIp in allowedIpv6DnsIps)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (IPAddress.TryParse(rawIp, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6)
                        {
                            AddHostPortFilters(engineHandle, ip, 53, FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight, $"Hisn Permit Family DNS V6 {ip}");
                        }
                    }

                    foreach (var rawIp in allowedDohIps)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (IPAddress.TryParse(rawIp, out var ip))
                        {
                            AddHostPortFilters(engineHandle, ip, 443, FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight, $"Hisn Permit Family DoH {ip}");
                        }
                    }

                    if (networkConfig.AllowPrivateLanSubnets)
                    {
                        foreach (var cidr in PrivateLanCidrs)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var (addr, mask) = WfpAddressHelper.ParseIpv4Cidr(cidr);
                            AddIpv4CidrPortFilter(engineHandle, addr, mask, ProtocolTcp, 80, FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight, $"Hisn Permit LAN HTTP {cidr}");
                            AddIpv4CidrPortFilter(engineHandle, addr, mask, ProtocolTcp, 443, FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight, $"Hisn Permit LAN HTTPS {cidr}");
                        }
                    }

                    // Rule Group 2: BLOCK Direct DNS Bypass Port 53 (Weight = 50)
                    if (networkConfig.BlockDirectDnsPort53)
                    {
                        AddWildcardPortFilters(engineHandle, isIpv6: false, 53, FWP_ACTION_TYPE.FWP_ACTION_BLOCK, BlockWeight, "Hisn Block Unapproved V4 DNS Port 53");
                        AddWildcardPortFilters(engineHandle, isIpv6: true, 53, FWP_ACTION_TYPE.FWP_ACTION_BLOCK, BlockWeight, "Hisn Block Unapproved V6 DNS Port 53");
                    }

                    // Rule Group 3: BLOCK DoT / DoQ Port 853 (Weight = 50)
                    if (networkConfig.BlockDnsOverTlsPort853)
                    {
                        AddWildcardPortFilters(engineHandle, isIpv6: false, 853, FWP_ACTION_TYPE.FWP_ACTION_BLOCK, BlockWeight, "Hisn Block V4 DoT/DoQ Port 853");
                        AddWildcardPortFilters(engineHandle, isIpv6: true, 853, FWP_ACTION_TYPE.FWP_ACTION_BLOCK, BlockWeight, "Hisn Block V6 DoT/DoQ Port 853");
                    }

                    // Rule Group 4: BLOCK Known Public Unfiltered DoH Servers (Weight = 50)
                    if (networkConfig.BlockKnownPublicDohServers)
                    {
                        var blockedV4 = KnownBypassEndpoints.GetBlockedDohIpv4(allowedIpv4DnsIps.Concat(allowedDohIps));
                        foreach (var rawIp in blockedV4)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (IPAddress.TryParse(rawIp, out var ip))
                            {
                                AddHostPortFilters(engineHandle, ip, 443, FWP_ACTION_TYPE.FWP_ACTION_BLOCK, BlockWeight, $"Hisn Block Public DoH V4 {ip}");
                            }
                        }

                        var blockedV6 = KnownBypassEndpoints.GetBlockedDohIpv6(allowedIpv6DnsIps.Concat(allowedDohIps));
                        foreach (var rawIp in blockedV6)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (IPAddress.TryParse(rawIp, out var ip))
                            {
                                AddHostPortFilters(engineHandle, ip, 443, FWP_ACTION_TYPE.FWP_ACTION_BLOCK, BlockWeight, $"Hisn Block Public DoH V6 {ip}");
                            }
                        }
                    }

                    // Rule Group 5: BLOCK Common VPN Ports (Weight = 50)
                    if (networkConfig.BlockCommonVpnPorts)
                    {
                        foreach (var (protocol, port, label) in KnownBypassEndpoints.CommonVpnPorts)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            AddWildcardProtocolPortFilter(engineHandle, isIpv6: false, protocol, port, FWP_ACTION_TYPE.FWP_ACTION_BLOCK, BlockWeight, $"Hisn Block VPN V4 {label}");
                            AddWildcardProtocolPortFilter(engineHandle, isIpv6: true, protocol, port, FWP_ACTION_TYPE.FWP_ACTION_BLOCK, BlockWeight, $"Hisn Block VPN V6 {label}");
                        }
                    }

                    var commitErr = PInvoke.FwpmTransactionCommit0(engineHandle);
                    if (commitErr != ErrorSuccess)
                    {
                        return FailFromCode("FwpmTransactionCommit0", commitErr);
                    }

                    return ShieldResult.Ok(GatewayName);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    _ = PInvoke.FwpmTransactionAbort0(engineHandle);
                    throw;
                }
                catch (WfpNativeException ex)
                {
                    _ = PInvoke.FwpmTransactionAbort0(engineHandle);
                    return FailFromCode(ex.Operation, ex.ErrorCode);
                }
                catch (Exception ex)
                {
                    _ = PInvoke.FwpmTransactionAbort0(engineHandle);
                    return ShieldResult.Fail(GatewayName, ex.Message);
                }
            }
        }
        finally
        {
            _wfpLock.Release();
        }
    }

    public async Task<ShieldResult> RemoveFamilyDnsFiltersAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _wfpLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!TryOpenEngine(out var engineHandle, out var openFailure))
            {
                return openFailure;
            }

            using (engineHandle)
            {
                var txErr = PInvoke.FwpmTransactionBegin0(engineHandle, 0);
                if (txErr != ErrorSuccess)
                {
                    return FailFromCode("FwpmTransactionBegin0", txErr);
                }

                try
                {
                    DeleteAllProviderFilters(engineHandle, cancellationToken);

                    var subErr = PInvoke.FwpmSubLayerDeleteByKey0(engineHandle, SubLayerKey);
                    if (subErr is not ErrorSuccess and not FwpESublayerNotFound)
                    {
                        throw new WfpNativeException("FwpmSubLayerDeleteByKey0", subErr);
                    }

                    var appFwSubErr = PInvoke.FwpmSubLayerDeleteByKey0(engineHandle, AppFirewallSubLayerKey);
                    if (appFwSubErr is not ErrorSuccess and not FwpESublayerNotFound and not FwpEInUse)
                    {
                        throw new WfpNativeException("FwpmSubLayerDeleteByKey0", appFwSubErr);
                    }

                    var provErr = PInvoke.FwpmProviderDeleteByKey0(engineHandle, ProviderKey);
                    if (provErr is not ErrorSuccess and not FwpEProviderNotFound and not FwpEInUse)
                    {
                        throw new WfpNativeException("FwpmProviderDeleteByKey0", provErr);
                    }

                    var commitErr = PInvoke.FwpmTransactionCommit0(engineHandle);
                    if (commitErr != ErrorSuccess)
                    {
                        return FailFromCode("FwpmTransactionCommit0", commitErr);
                    }

                    return ShieldResult.Ok(GatewayName);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    _ = PInvoke.FwpmTransactionAbort0(engineHandle);
                    throw;
                }
                catch (WfpNativeException ex)
                {
                    _ = PInvoke.FwpmTransactionAbort0(engineHandle);
                    return FailFromCode(ex.Operation, ex.ErrorCode);
                }
                catch (Exception ex)
                {
                    _ = PInvoke.FwpmTransactionAbort0(engineHandle);
                    return ShieldResult.Fail(GatewayName, ex.Message);
                }
            }
        }
        finally
        {
            _wfpLock.Release();
        }
    }

    public async Task<bool> AreFiltersRegisteredAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _wfpLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!TryOpenEngine(out var engineHandle, out _))
            {
                return false;
            }

            using (engineHandle)
            {
                try
                {
                    var filters = EnumerateProviderFilters(engineHandle);
                    if (filters.Count > 0)
                    {
                        return true;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (WfpNativeException ex)
                {
                    _logger.LogWarning(ex, "WFP filter enumeration failed during registration check; falling back to provider/sublayer check.");
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Unexpected error enumerating WFP filters during registration check; falling back to provider/sublayer check.");
                }

                try
                {
                    return IsSubLayerOrProviderPresent(engineHandle);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (WfpNativeException ex)
                {
                    _logger.LogWarning(ex, "WFP provider/sublayer check failed during registration check.");
                    return false;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Unexpected error checking WFP provider/sublayer presence.");
                    return false;
                }
            }
        }
        finally
        {
            _wfpLock.Release();
        }
    }

    public async Task<bool> VerifyPolicyFiltersAsync(
        IReadOnlyList<string> allowedIpv4DnsIps,
        IReadOnlyList<string> allowedIpv6DnsIps,
        IReadOnlyList<string> allowedDohIps,
        NetworkShieldConfig networkConfig,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(allowedIpv4DnsIps);
        ArgumentNullException.ThrowIfNull(allowedIpv6DnsIps);
        ArgumentNullException.ThrowIfNull(allowedDohIps);
        ArgumentNullException.ThrowIfNull(networkConfig);
        cancellationToken.ThrowIfCancellationRequested();

        var expectedNames = BuildExpectedFilterNames(allowedIpv4DnsIps, allowedIpv6DnsIps, allowedDohIps, networkConfig);

        await _wfpLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!TryOpenEngine(out var engineHandle, out _))
            {
                return false;
            }

            using (engineHandle)
            {
                try
                {
                    var activeNames = EnumerateProviderFilters(engineHandle)
                        .Select(f => f.Name)
                        .ToHashSet(StringComparer.Ordinal);

                    return expectedNames.All(activeNames.Contains);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (WfpNativeException ex)
                {
                    _logger.LogWarning(ex, "WFP filter enumeration failed while verifying policy filters.");
                    return false;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Unexpected error verifying WFP policy filters.");
                    return false;
                }
            }
        }
        finally
        {
            _wfpLock.Release();
        }
    }

    public void Dispose()
    {
        _wfpLock.Dispose();
    }

    private static List<string> BuildExpectedFilterNames(
        IReadOnlyList<string> allowedIpv4DnsIps,
        IReadOnlyList<string> allowedIpv6DnsIps,
        IReadOnlyList<string> allowedDohIps,
        NetworkShieldConfig networkConfig)
    {
        var names = new List<string>
        {
            "Hisn Permit Loopback V4 DNS (UDP)",
            "Hisn Permit Loopback V4 DNS (TCP)",
            "Hisn Permit Loopback V6 DNS (UDP)",
            "Hisn Permit Loopback V6 DNS (TCP)"
        };

        foreach (var rawIp in allowedIpv4DnsIps)
        {
            if (IPAddress.TryParse(rawIp, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            {
                names.Add($"Hisn Permit Family DNS V4 {ip} (UDP)");
                names.Add($"Hisn Permit Family DNS V4 {ip} (TCP)");
            }
        }

        foreach (var rawIp in allowedIpv6DnsIps)
        {
            if (IPAddress.TryParse(rawIp, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                names.Add($"Hisn Permit Family DNS V6 {ip} (UDP)");
                names.Add($"Hisn Permit Family DNS V6 {ip} (TCP)");
            }
        }

        foreach (var rawIp in allowedDohIps)
        {
            if (IPAddress.TryParse(rawIp, out var ip))
            {
                names.Add($"Hisn Permit Family DoH {ip} (UDP)");
                names.Add($"Hisn Permit Family DoH {ip} (TCP)");
            }
        }

        if (networkConfig.AllowPrivateLanSubnets)
        {
            foreach (var cidr in PrivateLanCidrs)
            {
                names.Add($"Hisn Permit LAN HTTP {cidr}");
                names.Add($"Hisn Permit LAN HTTPS {cidr}");
            }
        }

        if (networkConfig.BlockDirectDnsPort53)
        {
            names.Add("Hisn Block Unapproved V4 DNS Port 53 (UDP)");
            names.Add("Hisn Block Unapproved V4 DNS Port 53 (TCP)");
            names.Add("Hisn Block Unapproved V6 DNS Port 53 (UDP)");
            names.Add("Hisn Block Unapproved V6 DNS Port 53 (TCP)");
        }

        if (networkConfig.BlockDnsOverTlsPort853)
        {
            names.Add("Hisn Block V4 DoT/DoQ Port 853 (UDP)");
            names.Add("Hisn Block V4 DoT/DoQ Port 853 (TCP)");
            names.Add("Hisn Block V6 DoT/DoQ Port 853 (UDP)");
            names.Add("Hisn Block V6 DoT/DoQ Port 853 (TCP)");
        }

        if (networkConfig.BlockKnownPublicDohServers)
        {
            foreach (var rawIp in KnownBypassEndpoints.GetBlockedDohIpv4(allowedIpv4DnsIps.Concat(allowedDohIps)))
            {
                if (IPAddress.TryParse(rawIp, out var ip))
                {
                    names.Add($"Hisn Block Public DoH V4 {ip} (UDP)");
                    names.Add($"Hisn Block Public DoH V4 {ip} (TCP)");
                }
            }

            foreach (var rawIp in KnownBypassEndpoints.GetBlockedDohIpv6(allowedIpv6DnsIps.Concat(allowedDohIps)))
            {
                if (IPAddress.TryParse(rawIp, out var ip))
                {
                    names.Add($"Hisn Block Public DoH V6 {ip} (UDP)");
                    names.Add($"Hisn Block Public DoH V6 {ip} (TCP)");
                }
            }
        }

        if (networkConfig.BlockCommonVpnPorts)
        {
            foreach (var (_, _, label) in KnownBypassEndpoints.CommonVpnPorts)
            {
                names.Add($"Hisn Block VPN V4 {label}");
                names.Add($"Hisn Block VPN V6 {label}");
            }
        }

        return names;
    }

    private static unsafe bool IsSubLayerOrProviderPresent(FwpmEngineClose0SafeHandle engineHandle)
    {
        var addRef = false;
        try
        {
            engineHandle.DangerousAddRef(ref addRef);
            var rawEngine = (FWPM_ENGINE_HANDLE)engineHandle.DangerousGetHandle();

            var providerKey = ProviderKey;
            FWPM_PROVIDER0* pProvider = null;
            try
            {
                if (PInvoke.FwpmProviderGetByKey0(rawEngine, &providerKey, &pProvider) == ErrorSuccess)
                {
                    return true;
                }
            }
            finally
            {
                if (pProvider is not null)
                {
                    void* ptr = pProvider;
                    PInvoke.FwpmFreeMemory0(&ptr);
                }
            }

            var subLayerKey = SubLayerKey;
            FWPM_SUBLAYER0* pSubLayer = null;
            try
            {
                if (PInvoke.FwpmSubLayerGetByKey0(rawEngine, &subLayerKey, &pSubLayer) == ErrorSuccess)
                {
                    return true;
                }
            }
            finally
            {
                if (pSubLayer is not null)
                {
                    void* ptr = pSubLayer;
                    PInvoke.FwpmFreeMemory0(&ptr);
                }
            }

            return false;
        }
        finally
        {
            if (addRef)
            {
                engineHandle.DangerousRelease();
            }
        }
    }

    private static bool TryOpenEngine(out FwpmEngineClose0SafeHandle engineHandle, out ShieldResult failureResult)
    {
        var err = PInvoke.FwpmEngineOpen0(RpcCAuthnWinnt, null, null, out engineHandle);
        if (err == ErrorSuccess)
        {
            failureResult = ShieldResult.Ok(GatewayName);
            return true;
        }

        engineHandle.Dispose();
        failureResult = FailFromCode("FwpmEngineOpen0", err);
        return false;
    }

    private static ShieldResult FailFromCode(string operation, uint errorCode)
    {
        var message = errorCode == ErrorAccessDenied
            ? $"Administrator or LocalSystem privileges required for WFP ({operation}: 0x{errorCode:X8})."
            : $"WFP operation {operation} failed with error 0x{errorCode:X8}.";
        return ShieldResult.Fail(GatewayName, message);
    }

    private static unsafe void EnsureProviderAndSubLayer(FwpmEngineClose0SafeHandle engineHandle)
    {
        const string providerName = "Hisn Windows Filtering Provider";
        const string providerDesc = "Hisn Family Safety persistent DNS and bypass-prevention WFP provider";
        const string subLayerName = "Hisn Family Safety Sublayer";
        const string subLayerDesc = "Dedicated sublayer for Hisn permit and block rules";

        fixed (char* pProvName = providerName)
        fixed (char* pProvDesc = providerDesc)
        {
            var provider = new FWPM_PROVIDER0
            {
                providerKey = ProviderKey,
                displayData = new FWPM_DISPLAY_DATA0
                {
                    name = new global::Windows.Win32.Foundation.PWSTR(pProvName),
                    description = new global::Windows.Win32.Foundation.PWSTR(pProvDesc)
                },
                flags = FwpmProviderFlagPersistent,
                serviceName = default
            };

            var provErr = PInvoke.FwpmProviderAdd0(engineHandle, in provider);
            if (provErr is not ErrorSuccess and not FwpEAlreadyExists)
            {
                throw new WfpNativeException("FwpmProviderAdd0", provErr);
            }
        }

        var providerGuid = ProviderKey;
        fixed (char* pSubName = subLayerName)
        fixed (char* pSubDesc = subLayerDesc)
        {
            var subLayer = new FWPM_SUBLAYER0
            {
                subLayerKey = SubLayerKey,
                displayData = new FWPM_DISPLAY_DATA0
                {
                    name = new global::Windows.Win32.Foundation.PWSTR(pSubName),
                    description = new global::Windows.Win32.Foundation.PWSTR(pSubDesc)
                },
                flags = FwpmSublayerFlagPersistent,
                providerKey = &providerGuid,
                weight = SubLayerWeight
            };

            var subErr = PInvoke.FwpmSubLayerAdd0(engineHandle, in subLayer);
            if (subErr is not ErrorSuccess and not FwpEAlreadyExists)
            {
                throw new WfpNativeException("FwpmSubLayerAdd0", subErr);
            }
        }
    }

    private static void DeleteAllProviderFilters(FwpmEngineClose0SafeHandle engineHandle, CancellationToken cancellationToken)
    {
        var filters = EnumerateProviderFilters(engineHandle);
        foreach (var (filterId, _) in filters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var delErr = PInvoke.FwpmFilterDeleteById0(engineHandle, filterId);
            if (delErr != ErrorSuccess)
            {
                throw new WfpNativeException("FwpmFilterDeleteById0", delErr);
            }
        }
    }

    internal static bool IsOwnedByHisnFilter(Guid? providerKey, Guid subLayerKey)
        => subLayerKey == SubLayerKey || (providerKey == ProviderKey && subLayerKey != AppFirewallSubLayerKey);

    private static unsafe List<(ulong FilterId, string Name)> EnumerateProviderFilters(FwpmEngineClose0SafeHandle engineHandle)
    {
        var result = new List<(ulong FilterId, string Name)>();

        var addRef = false;
        FWPM_FILTER_ENUM_HANDLE enumHandle = default;
        var hasEnumHandle = false;

        try
        {
            engineHandle.DangerousAddRef(ref addRef);
            var rawEngine = (FWPM_ENGINE_HANDLE)engineHandle.DangerousGetHandle();

            var createErr = PInvoke.FwpmFilterCreateEnumHandle0(rawEngine, null, &enumHandle);
            if (createErr != ErrorSuccess)
            {
                throw new WfpNativeException("FwpmFilterCreateEnumHandle0", createErr);
            }

            hasEnumHandle = true;

            const uint batchSize = 128;
            while (true)
            {
                FWPM_FILTER0** entries = null;
                uint returned = 0;

                try
                {
                    var enumErr = PInvoke.FwpmFilterEnum0(rawEngine, enumHandle, batchSize, &entries, &returned);
                    if (enumErr != ErrorSuccess)
                    {
                        throw new WfpNativeException("FwpmFilterEnum0", enumErr);
                    }

                    for (var i = 0; i < returned; i++)
                    {
                        var entry = entries[i];
                        if (entry is not null)
                        {
                            Guid? entryProviderKey = entry->providerKey is not null ? *entry->providerKey : null;
                            if (IsOwnedByHisnFilter(entryProviderKey, entry->subLayerKey))
                            {
                                var name = entry->displayData.name.Value is null
                                    ? string.Empty
                                    : entry->displayData.name.ToString();
                                result.Add((entry->filterId, name));
                            }
                        }
                    }

                    if (returned < batchSize)
                    {
                        break;
                    }
                }
                finally
                {
                    if (entries is not null)
                    {
                        void* pEntries = entries;
                        PInvoke.FwpmFreeMemory0(&pEntries);
                    }
                }
            }
        }
        finally
        {
            if (hasEnumHandle)
            {
                var rawEngine = (FWPM_ENGINE_HANDLE)engineHandle.DangerousGetHandle();
                _ = PInvoke.FwpmFilterDestroyEnumHandle0(rawEngine, enumHandle);
            }

            if (addRef)
            {
                engineHandle.DangerousRelease();
            }
        }

        return result;
    }

    private static void AddHostPortFilters(
        FwpmEngineClose0SafeHandle engineHandle,
        IPAddress remoteIp,
        ushort port,
        FWP_ACTION_TYPE actionType,
        ulong weight,
        string filterName)
    {
        if (remoteIp.AddressFamily == AddressFamily.InterNetwork)
        {
            var hostOrderIp = WfpAddressHelper.ToWfpIpv4HostOrder(remoteIp);
            AddIpv4HostProtocolPortFilter(engineHandle, hostOrderIp, ProtocolUdp, port, actionType, weight, $"{filterName} (UDP)");
            AddIpv4HostProtocolPortFilter(engineHandle, hostOrderIp, ProtocolTcp, port, actionType, weight, $"{filterName} (TCP)");
        }
        else if (remoteIp.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var bytes = WfpAddressHelper.ToWfpIpv6NetworkBytes(remoteIp);
            AddIpv6HostProtocolPortFilter(engineHandle, bytes, ProtocolUdp, port, actionType, weight, $"{filterName} (UDP)");
            AddIpv6HostProtocolPortFilter(engineHandle, bytes, ProtocolTcp, port, actionType, weight, $"{filterName} (TCP)");
        }
    }

    private static void AddWildcardPortFilters(
        FwpmEngineClose0SafeHandle engineHandle,
        bool isIpv6,
        ushort port,
        FWP_ACTION_TYPE actionType,
        ulong weight,
        string filterName)
    {
        AddWildcardProtocolPortFilter(engineHandle, isIpv6, ProtocolUdp, port, actionType, weight, $"{filterName} (UDP)");
        AddWildcardProtocolPortFilter(engineHandle, isIpv6, ProtocolTcp, port, actionType, weight, $"{filterName} (TCP)");
    }

    private static unsafe void AddIpv4HostProtocolPortFilter(
        FwpmEngineClose0SafeHandle engineHandle,
        uint hostOrderIpv4,
        byte protocol,
        ushort port,
        FWP_ACTION_TYPE actionType,
        ulong weight,
        string filterName)
    {
        var conditions = stackalloc FWPM_FILTER_CONDITION0[3];

        conditions[0] = new FWPM_FILTER_CONDITION0
        {
            fieldKey = PInvoke.FWPM_CONDITION_IP_REMOTE_ADDRESS,
            matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL
        };
        conditions[0].conditionValue.type = FWP_DATA_TYPE.FWP_UINT32;
        conditions[0].conditionValue.uint32 = hostOrderIpv4;

        conditions[1] = CreateProtocolCondition(protocol);
        conditions[2] = CreatePortCondition(port);

        AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V4, actionType, weight, conditions, 3, filterName);
    }

    private static unsafe void AddIpv6HostProtocolPortFilter(
        FwpmEngineClose0SafeHandle engineHandle,
        byte[] ipv6Bytes,
        byte protocol,
        ushort port,
        FWP_ACTION_TYPE actionType,
        ulong weight,
        string filterName)
    {
        var addr16 = new FWP_BYTE_ARRAY16();
        for (var i = 0; i < 16; i++)
        {
            addr16.byteArray16[i] = ipv6Bytes[i];
        }

        var conditions = stackalloc FWPM_FILTER_CONDITION0[3];

        conditions[0] = new FWPM_FILTER_CONDITION0
        {
            fieldKey = PInvoke.FWPM_CONDITION_IP_REMOTE_ADDRESS,
            matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL
        };
        conditions[0].conditionValue.type = FWP_DATA_TYPE.FWP_BYTE_ARRAY16_TYPE;
        conditions[0].conditionValue.byteArray16 = &addr16;

        conditions[1] = CreateProtocolCondition(protocol);
        conditions[2] = CreatePortCondition(port);

        AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V6, actionType, weight, conditions, 3, filterName);
    }

    private static unsafe void AddIpv4CidrPortFilter(
        FwpmEngineClose0SafeHandle engineHandle,
        uint hostOrderAddr,
        uint hostOrderMask,
        byte protocol,
        ushort port,
        FWP_ACTION_TYPE actionType,
        ulong weight,
        string filterName)
    {
        var addrMask = new FWP_V4_ADDR_AND_MASK
        {
            addr = hostOrderAddr,
            mask = hostOrderMask
        };

        var conditions = stackalloc FWPM_FILTER_CONDITION0[3];

        conditions[0] = new FWPM_FILTER_CONDITION0
        {
            fieldKey = PInvoke.FWPM_CONDITION_IP_REMOTE_ADDRESS,
            matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL
        };
        conditions[0].conditionValue.type = FWP_DATA_TYPE.FWP_V4_ADDR_MASK;
        conditions[0].conditionValue.v4AddrMask = &addrMask;

        conditions[1] = CreateProtocolCondition(protocol);
        conditions[2] = CreatePortCondition(port);

        AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V4, actionType, weight, conditions, 3, filterName);
    }

    private static unsafe void AddWildcardProtocolPortFilter(
        FwpmEngineClose0SafeHandle engineHandle,
        bool isIpv6,
        byte protocol,
        ushort port,
        FWP_ACTION_TYPE actionType,
        ulong weight,
        string filterName)
    {
        var conditions = stackalloc FWPM_FILTER_CONDITION0[2];
        conditions[0] = CreateProtocolCondition(protocol);
        conditions[1] = CreatePortCondition(port);

        var layerKey = isIpv6 ? PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V6 : PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V4;
        AddFilterCore(engineHandle, layerKey, actionType, weight, conditions, 2, filterName);
    }

    private static FWPM_FILTER_CONDITION0 CreateProtocolCondition(byte protocol)
    {
        var cond = new FWPM_FILTER_CONDITION0
        {
            fieldKey = PInvoke.FWPM_CONDITION_IP_PROTOCOL,
            matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL
        };
        cond.conditionValue.type = FWP_DATA_TYPE.FWP_UINT8;
        cond.conditionValue.uint8 = protocol;
        return cond;
    }

    private static FWPM_FILTER_CONDITION0 CreatePortCondition(ushort port)
    {
        var cond = new FWPM_FILTER_CONDITION0
        {
            fieldKey = PInvoke.FWPM_CONDITION_IP_REMOTE_PORT,
            matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL
        };
        cond.conditionValue.type = FWP_DATA_TYPE.FWP_UINT16;
        cond.conditionValue.uint16 = port;
        return cond;
    }

    private static unsafe void AddFilterCore(
        FwpmEngineClose0SafeHandle engineHandle,
        Guid layerKey,
        FWP_ACTION_TYPE actionType,
        ulong weightValue,
        FWPM_FILTER_CONDITION0* conditions,
        uint conditionCount,
        string filterName)
    {
        var providerGuid = ProviderKey;
        var weightLocal = weightValue;

        fixed (char* pName = filterName)
        {
            var filter = new FWPM_FILTER0
            {
                displayData = new FWPM_DISPLAY_DATA0
                {
                    name = new global::Windows.Win32.Foundation.PWSTR(pName)
                },
                flags = FWPM_FILTER_FLAGS.FWPM_FILTER_FLAG_PERSISTENT,
                providerKey = &providerGuid,
                layerKey = layerKey,
                subLayerKey = SubLayerKey,
                numFilterConditions = conditionCount,
                filterCondition = conditions,
                action = new FWPM_ACTION0
                {
                    type = actionType
                }
            };

            filter.weight.type = FWP_DATA_TYPE.FWP_UINT64;
            filter.weight.uint64 = &weightLocal;

            var err = PInvoke.FwpmFilterAdd0(engineHandle, in filter, default, out _);
            if (err != ErrorSuccess)
            {
                throw new WfpNativeException($"FwpmFilterAdd0({filterName})", err);
            }
        }
    }

    private sealed class WfpNativeException : Exception
    {
        public WfpNativeException(string operation, uint errorCode)
            : base($"WFP call {operation} failed with 0x{errorCode:X8}")
        {
            Operation = operation;
            ErrorCode = errorCode;
        }

        public string Operation { get; }
        public uint ErrorCode { get; }
    }
}

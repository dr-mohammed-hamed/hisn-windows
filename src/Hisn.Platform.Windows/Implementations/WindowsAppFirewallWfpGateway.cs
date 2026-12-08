using System.Net;
using System.Net.Sockets;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.NetworkManagement.WindowsFilteringPlatform;
using Windows.Win32.Security;

namespace Hisn.Platform.Windows.Implementations;

public sealed class WindowsAppFirewallWfpGateway : ISafeAppFirewallWfpGateway, IDisposable
{
    private const string GatewayName = "WindowsAppFirewallWfpGateway";
    private const uint RpcCAuthnWinnt = 10;
    private const uint ErrorSuccess = 0;
    private const uint ErrorAccessDenied = 5;
    private const uint FwpESublayerNotFound = 0x80320007;
    private const uint FwpEAlreadyExists = 0x80320009;
    private const uint FwpEInUse = 0x8032000A;

    private const uint FwpmProviderFlagPersistent = 0x00000001;
    private const uint FwpmSublayerFlagPersistent = 0x00000001;

    private const ushort AppFirewallSubLayerWeight = 0xFFFE;

    internal const ulong LoopbackPermitWeight = 1000;
    internal const ulong ImmutablePermitWeight = 900;
    internal const ulong BlockedWeight = 800;
    internal const ulong AllowedPermitWeight = 700;
    internal const ulong DefaultBlockWeight = 100;

    internal const string MsixPrefix = "msix://";
    internal const string DefaultBlockV4OutName = "Hisn AppFW Default Block New Apps V4 Out";
    internal const string DefaultBlockV6OutName = "Hisn AppFW Default Block New Apps V6 Out";
    internal const string DefaultBlockV4InName = "Hisn AppFW Default Block New Apps V4 In";
    internal const string DefaultBlockV6InName = "Hisn AppFW Default Block New Apps V6 In";

    private readonly ILogger<WindowsAppFirewallWfpGateway> _logger;
    private readonly SemaphoreSlim _wfpLock = new(1, 1);

    public WindowsAppFirewallWfpGateway(ILogger<WindowsAppFirewallWfpGateway>? logger = null)
    {
        _logger = logger ?? NullLogger<WindowsAppFirewallWfpGateway>.Instance;
    }

    public async Task<ShieldResult> ApplyAppFirewallFiltersAsync(
        IReadOnlyList<string> immutableAllowPaths,
        IReadOnlyList<string> allowedPaths,
        IReadOnlyList<string> blockedPaths,
        bool blockNewAppsByDefault,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(immutableAllowPaths);
        ArgumentNullException.ThrowIfNull(allowedPaths);
        ArgumentNullException.ThrowIfNull(blockedPaths);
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
                    EnsureProviderAndAppFirewallSubLayer(engineHandle);
                    DeleteAllAppFirewallFilters(engineHandle, cancellationToken);

                    // Weight 1000: PERMIT loopback on all 4 ALE connect/recv-accept layers
                    AddLoopbackPermitFilters(engineHandle);

                    // Weight 900: PERMIT Hisn Service self-network lifeline (Law #6)
                    var selfExePath = Environment.ProcessPath;
                    if (!string.IsNullOrWhiteSpace(selfExePath) && File.Exists(selfExePath))
                    {
                        AddAppIdFiltersForPath(
                            engineHandle,
                            selfExePath,
                            FWP_ACTION_TYPE.FWP_ACTION_PERMIT,
                            ImmutablePermitWeight,
                            "Hisn AppFW Permit Lifeline");
                    }

                    // Weight 900: PERMIT immutable core paths
                    foreach (var path in immutableAllowPaths)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        AddAppIdFiltersForPath(
                            engineHandle,
                            path,
                            FWP_ACTION_TYPE.FWP_ACTION_PERMIT,
                            ImmutablePermitWeight,
                            "Hisn AppFW Permit Immutable");
                    }

                    // Weight 800: BLOCK explicitly blocked paths
                    foreach (var path in blockedPaths)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        AddAppIdFiltersForPath(
                            engineHandle,
                            path,
                            FWP_ACTION_TYPE.FWP_ACTION_BLOCK,
                            BlockedWeight,
                            "Hisn AppFW Block");
                    }

                    // Weight 700: PERMIT explicitly allowed paths
                    foreach (var path in allowedPaths)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        AddAppIdFiltersForPath(
                            engineHandle,
                            path,
                            FWP_ACTION_TYPE.FWP_ACTION_PERMIT,
                            AllowedPermitWeight,
                            "Hisn AppFW Permit Allowed");
                    }

                    // Weight 100: BLOCK all other apps if default-deny is enabled
                    if (blockNewAppsByDefault)
                    {
                        AddDefaultBlockFilters(engineHandle);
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

    public async Task<ShieldResult> RemoveAppFirewallFiltersAsync(CancellationToken cancellationToken = default)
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
                    DeleteAllAppFirewallFilters(engineHandle, cancellationToken);

                    var subErr = PInvoke.FwpmSubLayerDeleteByKey0(engineHandle, WindowsWfpGateway.AppFirewallSubLayerKey);
                    if (subErr is not ErrorSuccess and not FwpESublayerNotFound and not FwpEInUse)
                    {
                        throw new WfpNativeException("FwpmSubLayerDeleteByKey0", subErr);
                    }

                    // Do NOT delete ProviderKey because WindowsWfpGateway (DNS) may still use it.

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

    public async Task<bool> AreAppFirewallFiltersRegisteredAsync(CancellationToken cancellationToken = default)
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
                    var filters = EnumerateAppFirewallFilters(engineHandle);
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
                    _logger.LogWarning(ex, "WFP AppFirewall filter enumeration failed during registration check; falling back to sublayer check.");
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Unexpected error enumerating WFP AppFirewall filters; falling back to sublayer check.");
                }

                try
                {
                    return IsAppFirewallSubLayerPresent(engineHandle);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (WfpNativeException ex)
                {
                    _logger.LogWarning(ex, "WFP AppFirewall sublayer check failed during registration check.");
                    return false;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Unexpected error checking WFP AppFirewall sublayer presence.");
                    return false;
                }
            }
        }
        finally
        {
            _wfpLock.Release();
        }
    }

    public async Task<bool> VerifyAppFirewallFiltersAsync(
        IReadOnlyList<string> immutableAllowPaths,
        IReadOnlyList<string> allowedPaths,
        IReadOnlyList<string> blockedPaths,
        bool blockNewAppsByDefault,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(immutableAllowPaths);
        ArgumentNullException.ThrowIfNull(allowedPaths);
        ArgumentNullException.ThrowIfNull(blockedPaths);
        cancellationToken.ThrowIfCancellationRequested();

        var expectedNames = BuildExpectedFilterNames(
            immutableAllowPaths,
            allowedPaths,
            blockedPaths,
            blockNewAppsByDefault,
            Environment.ProcessPath,
            CanResolveWfpAppId);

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
                    var activeNames = EnumerateAppFirewallFilters(engineHandle)
                        .Select(f => f.Name)
                        .ToHashSet(StringComparer.Ordinal);

                    return DoFilterSetsMatch(activeNames, expectedNames);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (WfpNativeException ex)
                {
                    _logger.LogWarning(ex, "WFP AppFirewall filter enumeration failed while verifying policy filters.");
                    return false;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Unexpected error verifying WFP AppFirewall policy filters.");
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

    internal static List<string> BuildExpectedFilterNames(
        IReadOnlyList<string> immutableAllowPaths,
        IReadOnlyList<string> allowedPaths,
        IReadOnlyList<string> blockedPaths,
        bool blockNewAppsByDefault,
        string? selfExePath = null,
        Func<string, bool>? fileExists = null)
    {
        ArgumentNullException.ThrowIfNull(immutableAllowPaths);
        ArgumentNullException.ThrowIfNull(allowedPaths);
        ArgumentNullException.ThrowIfNull(blockedPaths);

        var names = new List<string>
        {
            "Hisn AppFW Permit Loopback V4 Out",
            "Hisn AppFW Permit Loopback V4 In",
            "Hisn AppFW Permit Loopback V6 Out",
            "Hisn AppFW Permit Loopback V6 In"
        };

        if (!string.IsNullOrWhiteSpace(selfExePath) && (fileExists is null || fileExists(selfExePath)))
        {
            AppendSingleAppFilterNames(names, selfExePath, "Hisn AppFW Permit Lifeline");
        }

        AppendAppFilterNames(names, immutableAllowPaths, "Hisn AppFW Permit Immutable", fileExists);
        AppendAppFilterNames(names, blockedPaths, "Hisn AppFW Block", fileExists);
        AppendAppFilterNames(names, allowedPaths, "Hisn AppFW Permit Allowed", fileExists);

        if (blockNewAppsByDefault)
        {
            names.Add(DefaultBlockV4OutName);
            names.Add(DefaultBlockV6OutName);
            names.Add(DefaultBlockV4InName);
            names.Add(DefaultBlockV6InName);
        }

        return names;
    }

    internal static bool IsAppFirewallSubLayerFilter(Guid subLayerKey)
        => subLayerKey == WindowsWfpGateway.AppFirewallSubLayerKey;

    internal static bool DoFilterSetsMatch(HashSet<string> activeNames, IEnumerable<string> expectedNames)
    {
        ArgumentNullException.ThrowIfNull(activeNames);
        ArgumentNullException.ThrowIfNull(expectedNames);
        return activeNames.SetEquals(expectedNames.ToHashSet(StringComparer.Ordinal));
    }

    internal static bool TryParseMsixPackageFamilyName(string? path, out string packageFamilyName)
    {
        packageFamilyName = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith(MsixPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var candidate = path[MsixPrefix.Length..].Trim();
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        packageFamilyName = candidate;
        return true;
    }

    private static unsafe bool CanResolveWfpAppId(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (TryParseMsixPackageFamilyName(path, out var packageFamilyName))
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(8))
            {
                return false;
            }

            PSID pSid = default;
            try
            {
                var hr = PInvoke.DeriveAppContainerSidFromAppContainerName(packageFamilyName, out pSid);
                return hr.Succeeded && !pSid.IsNull;
            }
            finally
            {
                if (!pSid.IsNull)
                {
                    _ = PInvoke.FreeSid(pSid);
                }
            }
        }

        if (!File.Exists(path))
        {
            return false;
        }

        FWP_BYTE_BLOB* appId = null;
        try
        {
            var err = PInvoke.FwpmGetAppIdFromFileName0(path, out appId);
            return err == ErrorSuccess && appId is not null;
        }
        finally
        {
            if (appId is not null)
            {
                void* ptr = appId;
                PInvoke.FwpmFreeMemory0(&ptr);
            }
        }
    }

    private static void AppendAppFilterNames(
        List<string> names,
        IReadOnlyList<string> paths,
        string prefix,
        Func<string, bool>? fileExists)
    {
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || (fileExists is not null && !fileExists(path)))
            {
                continue;
            }

            AppendSingleAppFilterNames(names, path, prefix);
        }
    }

    private static void AppendSingleAppFilterNames(List<string> names, string path, string prefix)
    {
        names.Add($"{prefix} {path} (V4 Out)");
        names.Add($"{prefix} {path} (V6 Out)");
        names.Add($"{prefix} {path} (V4 In)");
        names.Add($"{prefix} {path} (V6 In)");
    }

    private static unsafe bool IsAppFirewallSubLayerPresent(FwpmEngineClose0SafeHandle engineHandle)
    {
        var addRef = false;
        try
        {
            engineHandle.DangerousAddRef(ref addRef);
            var rawEngine = (FWPM_ENGINE_HANDLE)engineHandle.DangerousGetHandle();

            var subLayerKey = WindowsWfpGateway.AppFirewallSubLayerKey;
            FWPM_SUBLAYER0* pSubLayer = null;
            try
            {
                return PInvoke.FwpmSubLayerGetByKey0(rawEngine, &subLayerKey, &pSubLayer) == ErrorSuccess;
            }
            finally
            {
                if (pSubLayer is not null)
                {
                    void* ptr = pSubLayer;
                    PInvoke.FwpmFreeMemory0(&ptr);
                }
            }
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

    private static unsafe void EnsureProviderAndAppFirewallSubLayer(FwpmEngineClose0SafeHandle engineHandle)
    {
        const string providerName = "Hisn Windows Filtering Provider";
        const string providerDesc = "Hisn Family Safety persistent DNS and bypass-prevention WFP provider";
        const string subLayerName = "Hisn App Firewall Sublayer";
        const string subLayerDesc = "Dedicated sublayer for Hisn per-application firewall rules";

        fixed (char* pProvName = providerName)
        fixed (char* pProvDesc = providerDesc)
        {
            var provider = new FWPM_PROVIDER0
            {
                providerKey = WindowsWfpGateway.ProviderKey,
                displayData = new FWPM_DISPLAY_DATA0
                {
                    name = new PWSTR(pProvName),
                    description = new PWSTR(pProvDesc)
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

        var providerGuid = WindowsWfpGateway.ProviderKey;
        fixed (char* pSubName = subLayerName)
        fixed (char* pSubDesc = subLayerDesc)
        {
            var subLayer = new FWPM_SUBLAYER0
            {
                subLayerKey = WindowsWfpGateway.AppFirewallSubLayerKey,
                displayData = new FWPM_DISPLAY_DATA0
                {
                    name = new PWSTR(pSubName),
                    description = new PWSTR(pSubDesc)
                },
                flags = FwpmSublayerFlagPersistent,
                providerKey = &providerGuid,
                weight = AppFirewallSubLayerWeight
            };

            var subErr = PInvoke.FwpmSubLayerAdd0(engineHandle, in subLayer);
            if (subErr is not ErrorSuccess and not FwpEAlreadyExists)
            {
                throw new WfpNativeException("FwpmSubLayerAdd0", subErr);
            }
        }
    }

    private static void DeleteAllAppFirewallFilters(FwpmEngineClose0SafeHandle engineHandle, CancellationToken cancellationToken)
    {
        var filters = EnumerateAppFirewallFilters(engineHandle);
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

    private static unsafe List<(ulong FilterId, string Name)> EnumerateAppFirewallFilters(FwpmEngineClose0SafeHandle engineHandle)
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
                        if (entry is not null && IsAppFirewallSubLayerFilter(entry->subLayerKey))
                        {
                            var name = entry->displayData.name.Value is null
                                ? string.Empty
                                : entry->displayData.name.ToString();
                            result.Add((entry->filterId, name));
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

    private static unsafe void AddLoopbackPermitFilters(FwpmEngineClose0SafeHandle engineHandle)
    {
        var v4Loopback = WfpAddressHelper.ToWfpIpv4HostOrder(IPAddress.Loopback);
        var v4Conditions = stackalloc FWPM_FILTER_CONDITION0[1];
        v4Conditions[0] = new FWPM_FILTER_CONDITION0
        {
            fieldKey = PInvoke.FWPM_CONDITION_IP_REMOTE_ADDRESS,
            matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL
        };
        v4Conditions[0].conditionValue.type = FWP_DATA_TYPE.FWP_UINT32;
        v4Conditions[0].conditionValue.uint32 = v4Loopback;

        AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V4, FWP_ACTION_TYPE.FWP_ACTION_PERMIT, LoopbackPermitWeight, v4Conditions, 1, "Hisn AppFW Permit Loopback V4 Out");
        AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V4, FWP_ACTION_TYPE.FWP_ACTION_PERMIT, LoopbackPermitWeight, v4Conditions, 1, "Hisn AppFW Permit Loopback V4 In");

        var v6Bytes = WfpAddressHelper.ToWfpIpv6NetworkBytes(IPAddress.IPv6Loopback);
        var addr16 = new FWP_BYTE_ARRAY16();
        for (var i = 0; i < 16; i++)
        {
            addr16.byteArray16[i] = v6Bytes[i];
        }

        var v6Conditions = stackalloc FWPM_FILTER_CONDITION0[1];
        v6Conditions[0] = new FWPM_FILTER_CONDITION0
        {
            fieldKey = PInvoke.FWPM_CONDITION_IP_REMOTE_ADDRESS,
            matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL
        };
        v6Conditions[0].conditionValue.type = FWP_DATA_TYPE.FWP_BYTE_ARRAY16_TYPE;
        v6Conditions[0].conditionValue.byteArray16 = &addr16;

        AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V6, FWP_ACTION_TYPE.FWP_ACTION_PERMIT, LoopbackPermitWeight, v6Conditions, 1, "Hisn AppFW Permit Loopback V6 Out");
        AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V6, FWP_ACTION_TYPE.FWP_ACTION_PERMIT, LoopbackPermitWeight, v6Conditions, 1, "Hisn AppFW Permit Loopback V6 In");
    }

    private unsafe void AddAppIdFiltersForPath(
        FwpmEngineClose0SafeHandle engineHandle,
        string filePath,
        FWP_ACTION_TYPE actionType,
        ulong weight,
        string namePrefix)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        if (TryParseMsixPackageFamilyName(filePath, out var packageFamilyName))
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(8))
            {
                return;
            }

            PSID pSid = default;
            try
            {
                var hr = PInvoke.DeriveAppContainerSidFromAppContainerName(packageFamilyName, out pSid);
                if (hr.Failed || pSid.IsNull)
                {
                    _logger.LogWarning("DeriveAppContainerSidFromAppContainerName failed for {PackageFamilyName} with 0x{HResult:X8}; skipping.", packageFamilyName, hr.Value);
                    return;
                }

                var conditions = stackalloc FWPM_FILTER_CONDITION0[1];
                conditions[0] = new FWPM_FILTER_CONDITION0
                {
                    fieldKey = PInvoke.FWPM_CONDITION_ALE_PACKAGE_ID,
                    matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL
                };
                conditions[0].conditionValue.type = FWP_DATA_TYPE.FWP_SID;
                conditions[0].conditionValue.sid = (SID*)pSid.Value;

                AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V4, actionType, weight, conditions, 1, $"{namePrefix} {filePath} (V4 Out)");
                AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V6, actionType, weight, conditions, 1, $"{namePrefix} {filePath} (V6 Out)");
                AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V4, actionType, weight, conditions, 1, $"{namePrefix} {filePath} (V4 In)");
                AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V6, actionType, weight, conditions, 1, $"{namePrefix} {filePath} (V6 In)");
            }
            finally
            {
                if (!pSid.IsNull)
                {
                    _ = PInvoke.FreeSid(pSid);
                }
            }

            return;
        }

        if (!File.Exists(filePath))
        {
            _logger.LogWarning("Skipping WFP AppFirewall rule for missing path: {FilePath}", filePath);
            return;
        }

        FWP_BYTE_BLOB* appId = null;
        try
        {
            var err = PInvoke.FwpmGetAppIdFromFileName0(filePath, out appId);
            if (err != ErrorSuccess || appId is null)
            {
                _logger.LogWarning("FwpmGetAppIdFromFileName0 failed for {FilePath} with 0x{ErrorCode:X8}; skipping.", filePath, err);
                return;
            }

            var conditions = stackalloc FWPM_FILTER_CONDITION0[1];
            conditions[0] = new FWPM_FILTER_CONDITION0
            {
                fieldKey = PInvoke.FWPM_CONDITION_ALE_APP_ID,
                matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL
            };
            conditions[0].conditionValue.type = FWP_DATA_TYPE.FWP_BYTE_BLOB_TYPE;
            conditions[0].conditionValue.byteBlob = appId;

            AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V4, actionType, weight, conditions, 1, $"{namePrefix} {filePath} (V4 Out)");
            AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V6, actionType, weight, conditions, 1, $"{namePrefix} {filePath} (V6 Out)");
            AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V4, actionType, weight, conditions, 1, $"{namePrefix} {filePath} (V4 In)");
            AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V6, actionType, weight, conditions, 1, $"{namePrefix} {filePath} (V6 In)");
        }
        finally
        {
            if (appId is not null)
            {
                void* ptr = appId;
                PInvoke.FwpmFreeMemory0(&ptr);
            }
        }
    }

    private static unsafe void AddDefaultBlockFilters(FwpmEngineClose0SafeHandle engineHandle)
    {
        AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V4, FWP_ACTION_TYPE.FWP_ACTION_BLOCK, DefaultBlockWeight, null, 0, DefaultBlockV4OutName);
        AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V6, FWP_ACTION_TYPE.FWP_ACTION_BLOCK, DefaultBlockWeight, null, 0, DefaultBlockV6OutName);
        AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V4, FWP_ACTION_TYPE.FWP_ACTION_BLOCK, DefaultBlockWeight, null, 0, DefaultBlockV4InName);
        AddFilterCore(engineHandle, PInvoke.FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V6, FWP_ACTION_TYPE.FWP_ACTION_BLOCK, DefaultBlockWeight, null, 0, DefaultBlockV6InName);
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
        var providerGuid = WindowsWfpGateway.ProviderKey;
        var weightLocal = weightValue;

        fixed (char* pName = filterName)
        {
            var filter = new FWPM_FILTER0
            {
                displayData = new FWPM_DISPLAY_DATA0
                {
                    name = new PWSTR(pName)
                },
                flags = FWPM_FILTER_FLAGS.FWPM_FILTER_FLAG_PERSISTENT,
                providerKey = &providerGuid,
                layerKey = layerKey,
                subLayerKey = WindowsWfpGateway.AppFirewallSubLayerKey,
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

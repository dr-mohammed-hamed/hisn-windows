using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class SafeWindowsTeardownManager : IWindowsTeardownManager
{
    private static readonly string[] HardenedServices = ["HisnProtectionService", "HisnWatchdogService"];

    private readonly ISafeWfpGateway _wfpGateway;
    private readonly ISafeNetworkGateway _networkGateway;
    private readonly ISafeBrowserPolicyGateway _browserPolicyGateway;
    private readonly ISafeAppFirewallWfpGateway? _appFirewallWfpGateway;
    private readonly ISafeSystemAclGateway? _aclGateway;
    private readonly ISafeLockStateAnchorGateway? _lockStateAnchorGateway;
    private readonly string? _installDirectory;
    private readonly string? _dataDirectory;

    public SafeWindowsTeardownManager(
        ISafeWfpGateway wfpGateway,
        ISafeNetworkGateway networkGateway,
        ISafeBrowserPolicyGateway browserPolicyGateway,
        ISafeAppFirewallWfpGateway? appFirewallWfpGateway = null,
        ISafeSystemAclGateway? aclGateway = null,
        string? installDirectory = null,
        string? dataDirectory = null,
        ISafeLockStateAnchorGateway? lockStateAnchorGateway = null)
    {
        _wfpGateway = wfpGateway ?? throw new ArgumentNullException(nameof(wfpGateway));
        _networkGateway = networkGateway ?? throw new ArgumentNullException(nameof(networkGateway));
        _browserPolicyGateway = browserPolicyGateway ?? throw new ArgumentNullException(nameof(browserPolicyGateway));
        _appFirewallWfpGateway = appFirewallWfpGateway;
        _aclGateway = aclGateway;
        _installDirectory = installDirectory;
        _dataDirectory = dataDirectory;
        _lockStateAnchorGateway = lockStateAnchorGateway;
    }

    public async Task<IReadOnlyList<ShieldResult>> ExecuteAclTeardownAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<ShieldResult>(4);

        if (_aclGateway is not null)
        {
            results.Add(await SafeStepAsync("SafeBoot", () => _aclGateway.UnregisterSafeBootServicesAsync(HardenedServices, cancellationToken)).ConfigureAwait(false));
            results.Add(await SafeStepAsync("WatchdogServiceAcl", () => _aclGateway.RestoreServiceSecurityDescriptorAsync("HisnWatchdogService", cancellationToken)).ConfigureAwait(false));
            results.Add(await SafeStepAsync("ProtectionServiceAcl", () => _aclGateway.RestoreServiceSecurityDescriptorAsync("HisnProtectionService", cancellationToken)).ConfigureAwait(false));

            if (!string.IsNullOrWhiteSpace(_installDirectory))
            {
                results.Add(await SafeStepAsync("InstallDirectoryAcl", () => _aclGateway.RestoreInstallDirectoryAsync(_installDirectory, cancellationToken)).ConfigureAwait(false));
            }

            if (!string.IsNullOrWhiteSpace(_dataDirectory))
            {
                results.Add(await SafeStepAsync("DataDirectoryAcl", () => _aclGateway.RestoreDirectoryPermissionsAsync(_dataDirectory, cancellationToken)).ConfigureAwait(false));
            }
        }

        if (_lockStateAnchorGateway is not null)
        {
            results.Add(await SafeStepAsync("LockStateAnchor", () => _lockStateAnchorGateway.DeleteAnchorForAuthorizedUninstallAsync(cancellationToken)).ConfigureAwait(false));
        }

        return results;
    }

    public async Task<IReadOnlyList<ShieldResult>> ExecuteFullTeardownAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<ShieldResult>(8);

        results.AddRange(await ExecuteAclTeardownAsync(cancellationToken).ConfigureAwait(false));

        if (_appFirewallWfpGateway is not null)
        {
            results.Add(await SafeStepAsync("AppFirewallWFP", () => _appFirewallWfpGateway.RemoveAppFirewallFiltersAsync(cancellationToken)).ConfigureAwait(false));
        }

        results.Add(await SafeStepAsync("WFP", () => _wfpGateway.RemoveFamilyDnsFiltersAsync(cancellationToken)).ConfigureAwait(false));
        results.Add(await SafeStepAsync("Network", () => _networkGateway.ResetAdapterDnsToDhcpAsync(cancellationToken)).ConfigureAwait(false));
        results.Add(await SafeStepAsync("Browser", () => _browserPolicyGateway.RemoveEnterpriseBrowserPoliciesAsync(cancellationToken)).ConfigureAwait(false));

        return results;
    }

    public async Task<bool> VerifyCleanStateAsync(CancellationToken cancellationToken = default)
    {
        var safeBootClean = _aclGateway is null ||
            !await _aclGateway.AreSafeBootServicesRegisteredAsync(HardenedServices, cancellationToken).ConfigureAwait(false);
        var wfpClean = !await _wfpGateway.AreFiltersRegisteredAsync(cancellationToken).ConfigureAwait(false);
        var appFirewallClean = _appFirewallWfpGateway is null ||
            !await _appFirewallWfpGateway.AreAppFirewallFiltersRegisteredAsync(cancellationToken).ConfigureAwait(false);
        var browserClean = !await _browserPolicyGateway.ArePoliciesEnforcedAsync(cancellationToken).ConfigureAwait(false);
        var networkClean = await _networkGateway.IsCleanStateAsync(cancellationToken).ConfigureAwait(false);

        return safeBootClean && wfpClean && appFirewallClean && browserClean && networkClean;
    }

    private static async Task<ShieldResult> SafeStepAsync(string stepName, Func<Task<ShieldResult>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ShieldResult.Fail(stepName, ex.Message);
        }
    }
}

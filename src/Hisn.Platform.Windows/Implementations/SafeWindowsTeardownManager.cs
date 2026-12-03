using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class SafeWindowsTeardownManager : IWindowsTeardownManager
{
    private readonly ISafeWfpGateway _wfpGateway;
    private readonly ISafeNetworkGateway _networkGateway;
    private readonly ISafeBrowserPolicyGateway _browserPolicyGateway;
    private readonly ISafeAppFirewallWfpGateway? _appFirewallWfpGateway;

    public SafeWindowsTeardownManager(
        ISafeWfpGateway wfpGateway,
        ISafeNetworkGateway networkGateway,
        ISafeBrowserPolicyGateway browserPolicyGateway,
        ISafeAppFirewallWfpGateway? appFirewallWfpGateway = null)
    {
        _wfpGateway = wfpGateway ?? throw new ArgumentNullException(nameof(wfpGateway));
        _networkGateway = networkGateway ?? throw new ArgumentNullException(nameof(networkGateway));
        _browserPolicyGateway = browserPolicyGateway ?? throw new ArgumentNullException(nameof(browserPolicyGateway));
        _appFirewallWfpGateway = appFirewallWfpGateway;
    }

    public async Task<IReadOnlyList<ShieldResult>> ExecuteFullTeardownAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<ShieldResult>(4);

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
        var wfpClean = !await _wfpGateway.AreFiltersRegisteredAsync(cancellationToken).ConfigureAwait(false);
        var appFirewallClean = _appFirewallWfpGateway is null ||
            !await _appFirewallWfpGateway.AreAppFirewallFiltersRegisteredAsync(cancellationToken).ConfigureAwait(false);
        var browserClean = !await _browserPolicyGateway.ArePoliciesEnforcedAsync(cancellationToken).ConfigureAwait(false);
        var networkClean = await _networkGateway.IsCleanStateAsync(cancellationToken).ConfigureAwait(false);

        return wfpClean && appFirewallClean && browserClean && networkClean;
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

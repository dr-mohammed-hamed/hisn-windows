using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class SafeWindowsTeardownManager : IWindowsTeardownManager
{
    private readonly ISafeWfpGateway _wfpGateway;
    private readonly ISafeNetworkGateway _networkGateway;
    private readonly ISafeBrowserPolicyGateway _browserPolicyGateway;

    public SafeWindowsTeardownManager(
        ISafeWfpGateway wfpGateway,
        ISafeNetworkGateway networkGateway,
        ISafeBrowserPolicyGateway browserPolicyGateway)
    {
        _wfpGateway = wfpGateway ?? throw new ArgumentNullException(nameof(wfpGateway));
        _networkGateway = networkGateway ?? throw new ArgumentNullException(nameof(networkGateway));
        _browserPolicyGateway = browserPolicyGateway ?? throw new ArgumentNullException(nameof(browserPolicyGateway));
    }

    public async Task<IReadOnlyList<ShieldResult>> ExecuteFullTeardownAsync(CancellationToken cancellationToken = default)
    {
        return
        [
            await SafeStepAsync("WFP", () => _wfpGateway.RemoveFamilyDnsFiltersAsync(cancellationToken)).ConfigureAwait(false),
            await SafeStepAsync("Network", () => _networkGateway.ResetAdapterDnsToDhcpAsync(cancellationToken)).ConfigureAwait(false),
            await SafeStepAsync("Browser", () => _browserPolicyGateway.RemoveEnterpriseBrowserPoliciesAsync(cancellationToken)).ConfigureAwait(false)
        ];
    }

    public async Task<bool> VerifyCleanStateAsync(CancellationToken cancellationToken = default)
    {
        var wfpClean = !await _wfpGateway.AreFiltersRegisteredAsync(cancellationToken).ConfigureAwait(false);
        var browserClean = !await _browserPolicyGateway.ArePoliciesEnforcedAsync(cancellationToken).ConfigureAwait(false);
        var networkClean = await _networkGateway.IsCleanStateAsync(cancellationToken).ConfigureAwait(false);

        return wfpClean && browserClean && networkClean;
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

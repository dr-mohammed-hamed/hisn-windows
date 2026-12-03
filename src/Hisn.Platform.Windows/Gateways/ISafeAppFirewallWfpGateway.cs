using Hisn.Core.Models;

namespace Hisn.Platform.Windows.Gateways;

public interface ISafeAppFirewallWfpGateway
{
    Task<ShieldResult> ApplyAppFirewallFiltersAsync(
        IReadOnlyList<string> immutableAllowPaths,
        IReadOnlyList<string> allowedPaths,
        IReadOnlyList<string> blockedPaths,
        bool blockNewAppsByDefault,
        CancellationToken cancellationToken = default);

    Task<ShieldResult> RemoveAppFirewallFiltersAsync(CancellationToken cancellationToken = default);

    Task<bool> AreAppFirewallFiltersRegisteredAsync(CancellationToken cancellationToken = default);

    Task<bool> VerifyAppFirewallFiltersAsync(
        IReadOnlyList<string> immutableAllowPaths,
        IReadOnlyList<string> allowedPaths,
        IReadOnlyList<string> blockedPaths,
        bool blockNewAppsByDefault,
        CancellationToken cancellationToken = default);
}

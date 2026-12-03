using Hisn.Core.Models;

namespace Hisn.Platform.Windows.Gateways;

public interface ISafeBrowserPolicyGateway
{
    Task<ShieldResult> ApplyEnterpriseBrowserPoliciesAsync(
        bool blockIncognito,
        bool enforceSafeSearch,
        YouTubeRestrictedLevel youTubeLevel,
        BrowserShieldConfig browserConfig,
        CancellationToken cancellationToken = default);

    Task<ShieldResult> RemoveEnterpriseBrowserPoliciesAsync(CancellationToken cancellationToken = default);

    Task<bool> ArePoliciesEnforcedAsync(CancellationToken cancellationToken = default);

    Task<bool> ArePoliciesEnforcedAsync(
        bool blockIncognito,
        bool enforceSafeSearch,
        YouTubeRestrictedLevel youTubeLevel,
        BrowserShieldConfig browserConfig,
        CancellationToken cancellationToken = default);
}

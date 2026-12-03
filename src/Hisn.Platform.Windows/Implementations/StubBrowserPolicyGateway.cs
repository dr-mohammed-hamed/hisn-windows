using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class StubBrowserPolicyGateway : ISafeBrowserPolicyGateway
{
    private readonly object _syncRoot = new();
    private bool _isEnforced;
    private bool _lastBlockIncognito;
    private bool _lastEnforceSafeSearch;
    private YouTubeRestrictedLevel _lastYouTubeLevel;
    private BrowserShieldConfig? _lastBrowserConfig;

    public Task<ShieldResult> ApplyEnterpriseBrowserPoliciesAsync(
        bool blockIncognito,
        bool enforceSafeSearch,
        YouTubeRestrictedLevel youTubeLevel,
        BrowserShieldConfig browserConfig,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(browserConfig);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            _lastBlockIncognito = blockIncognito;
            _lastEnforceSafeSearch = enforceSafeSearch;
            _lastYouTubeLevel = youTubeLevel;
            _lastBrowserConfig = browserConfig;
            _isEnforced = true;
        }

        return Task.FromResult(ShieldResult.Ok("Browser-Enterprise-Policy-Stub"));
    }

    public Task<ShieldResult> RemoveEnterpriseBrowserPoliciesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            _isEnforced = false;
            _lastBrowserConfig = null;
        }

        return Task.FromResult(ShieldResult.Ok("Browser-Enterprise-Policy-Stub"));
    }

    public Task<bool> ArePoliciesEnforcedAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_syncRoot)
        {
            return Task.FromResult(_isEnforced);
        }
    }

    public Task<bool> ArePoliciesEnforcedAsync(
        bool blockIncognito,
        bool enforceSafeSearch,
        YouTubeRestrictedLevel youTubeLevel,
        BrowserShieldConfig browserConfig,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(browserConfig);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            if (!_isEnforced || _lastBrowserConfig is null)
            {
                return Task.FromResult(false);
            }

            var matches = _lastBlockIncognito == blockIncognito
                && _lastEnforceSafeSearch == enforceSafeSearch
                && _lastYouTubeLevel == youTubeLevel
                && _lastBrowserConfig == browserConfig;

            return Task.FromResult(matches);
        }
    }
}

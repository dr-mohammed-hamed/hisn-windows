using Hisn.Platform.Windows.Data;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class StubInstalledAppsDiscoveryGateway : ISafeInstalledAppsDiscoveryGateway
{
    private readonly object _syncRoot = new();
    private readonly Dictionary<string, DiscoveredAppInfo> _apps = new(StringComparer.OrdinalIgnoreCase);

    public void SetApps(IEnumerable<DiscoveredAppInfo> apps)
    {
        ArgumentNullException.ThrowIfNull(apps);

        lock (_syncRoot)
        {
            _apps.Clear();
            foreach (var app in apps)
            {
                var normalized = AppFirewallDefaults.ExpandAndNormalizePath(app.NormalizedPath);
                _apps[normalized] = app with { NormalizedPath = normalized };
            }
        }
    }

    public Task<IReadOnlyList<DiscoveredAppInfo>> DiscoverAppsAsync(CancellationToken cancellationToken = default) =>
        DiscoverAppsAsync(forceRefresh: false, cancellationToken);

    public Task<IReadOnlyList<DiscoveredAppInfo>> DiscoverAppsAsync(
        bool forceRefresh,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            IReadOnlyList<DiscoveredAppInfo> snapshot = [.. _apps.Values];
            return Task.FromResult(snapshot);
        }
    }

    public DiscoveredAppInfo? InspectExecutableFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        var normalized = AppFirewallDefaults.ExpandAndNormalizePath(filePath);
        lock (_syncRoot)
        {
            return _apps.TryGetValue(normalized, out var info) ? info : null;
        }
    }
}

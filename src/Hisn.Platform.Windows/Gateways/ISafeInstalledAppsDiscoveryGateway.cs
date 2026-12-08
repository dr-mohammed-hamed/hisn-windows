using Hisn.Core.Models;

namespace Hisn.Platform.Windows.Gateways;

public sealed record DiscoveredAppInfo(
    string NormalizedPath,
    string DisplayName,
    AppTrustTier TrustTier,
    bool IsRunning,
    AppSignatureInfo Signature,
    string? WarningReasonKey,
    AppCategory Category = AppCategory.DesktopApp,
    string? IconCachePath = null,
    string? PackageFamilyName = null);

public interface ISafeInstalledAppsDiscoveryGateway
{
    Task<IReadOnlyList<DiscoveredAppInfo>> DiscoverAppsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DiscoveredAppInfo>> DiscoverAppsAsync(
        bool forceRefresh,
        CancellationToken cancellationToken = default) =>
        DiscoverAppsAsync(cancellationToken);

    DiscoveredAppInfo? InspectExecutableFile(string filePath);
}

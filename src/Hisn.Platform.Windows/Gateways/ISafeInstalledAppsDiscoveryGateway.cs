using Hisn.Core.Models;

namespace Hisn.Platform.Windows.Gateways;

public sealed record DiscoveredAppInfo(
    string NormalizedPath,
    string DisplayName,
    AppTrustTier TrustTier,
    bool IsRunning,
    AppSignatureInfo Signature,
    string? WarningReasonKey);

public interface ISafeInstalledAppsDiscoveryGateway
{
    Task<IReadOnlyList<DiscoveredAppInfo>> DiscoverAppsAsync(CancellationToken cancellationToken = default);

    DiscoveredAppInfo? InspectExecutableFile(string filePath);
}

namespace Hisn.Platform.Windows.Gateways;

public sealed record CaptivePortalState(bool IsCaptivePortalDetected, string? GatewayIpAddress);

public interface ISafeCaptivePortalDetector
{
    Task<CaptivePortalState> DetectAsync(CancellationToken cancellationToken = default);
}

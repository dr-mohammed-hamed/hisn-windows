using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class StubCaptivePortalDetector : ISafeCaptivePortalDetector
{
    public Func<CancellationToken, Task<CaptivePortalState>>? DetectHandler { get; set; }

    public CaptivePortalState NextState { get; set; } = new(false, null);

    public Task<CaptivePortalState> DetectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return DetectHandler is not null
            ? DetectHandler(cancellationToken)
            : Task.FromResult(NextState);
    }
}

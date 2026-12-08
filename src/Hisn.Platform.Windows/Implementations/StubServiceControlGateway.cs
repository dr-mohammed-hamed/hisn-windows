using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class StubServiceControlGateway : ISafeServiceControlGateway
{
    public Task<ServiceRecoveryOutcome> EnsureServiceRunningAsync(
        string serviceName,
        TimeSpan waitTimeout,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ServiceRecoveryOutcome.NotInstalled);
    }

    public Task WaitForServiceStateChangeAsync(
        string serviceName,
        CancellationToken cancellationToken = default) =>
        Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

    public Task<bool> StopServiceAsync(
        string serviceName,
        TimeSpan waitTimeout,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(true);
    }
}

namespace Hisn.Platform.Windows.Gateways;

public enum ServiceRecoveryOutcome
{
    AlreadyRunning = 0,
    Restarted = 1,
    NotInstalled = 2,
    OtherState = 3,
    Failed = 4
}

public interface ISafeServiceControlGateway
{
    Task<ServiceRecoveryOutcome> EnsureServiceRunningAsync(
        string serviceName,
        TimeSpan waitTimeout,
        CancellationToken cancellationToken = default);

    Task WaitForServiceStateChangeAsync(
        string serviceName,
        CancellationToken cancellationToken = default);

    Task<bool> StopServiceAsync(
        string serviceName,
        TimeSpan waitTimeout,
        CancellationToken cancellationToken = default);
}

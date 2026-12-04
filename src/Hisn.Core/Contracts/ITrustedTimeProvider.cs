namespace Hisn.Core.Contracts;

public interface ITrustedTimeProvider
{
    bool HasVerifiedNetworkTime => true;

    Task<DateTimeOffset> GetCurrentTimeUtcAsync(CancellationToken cancellationToken = default);

    Task<bool> VerifyClockIntegrityAsync(CancellationToken cancellationToken = default);
}

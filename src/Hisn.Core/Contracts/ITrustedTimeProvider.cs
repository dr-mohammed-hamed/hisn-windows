namespace Hisn.Core.Contracts;

public interface ITrustedTimeProvider
{
    bool HasVerifiedNetworkTime => true;

    DateTimeOffset? LastVerifiedNetworkUtc => null;

    Task<DateTimeOffset> GetCurrentTimeUtcAsync(CancellationToken cancellationToken = default);

    Task<bool> VerifyClockIntegrityAsync(CancellationToken cancellationToken = default);
}

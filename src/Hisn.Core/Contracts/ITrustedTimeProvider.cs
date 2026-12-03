namespace Hisn.Core.Contracts;

public interface ITrustedTimeProvider
{
    Task<DateTimeOffset> GetCurrentTimeUtcAsync(CancellationToken cancellationToken = default);

    Task<bool> VerifyClockIntegrityAsync(CancellationToken cancellationToken = default);
}

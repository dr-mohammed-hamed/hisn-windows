using Hisn.Core.Models;

namespace Hisn.Core.Contracts;

public interface IProtectionShield
{
    string Name { get; }

    Task<ShieldResult> ApplyAsync(DevicePolicyBundle policy, CancellationToken cancellationToken = default);

    Task<ShieldStatus> CheckStatusAsync(CancellationToken cancellationToken = default);

    Task<ShieldResult> RollbackAsync(CancellationToken cancellationToken = default);
}

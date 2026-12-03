using Hisn.Core.Models;

namespace Hisn.Data.Repositories;

public interface IPolicyRepository
{
    Task<DevicePolicyBundle> GetActivePolicyAsync(CancellationToken cancellationToken = default);

    Task SavePolicyAsync(DevicePolicyBundle policy, CancellationToken cancellationToken = default);
}

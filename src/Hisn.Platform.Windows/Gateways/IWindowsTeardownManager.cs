using Hisn.Core.Models;

namespace Hisn.Platform.Windows.Gateways;

/// <summary>
/// Teardown-First & VM Safety Law: Every enforcement feature MUST have its deterministic
/// rollback implemented inside IWindowsTeardownManager BEFORE activation code is written.
/// </summary>
public interface IWindowsTeardownManager
{
    Task<IReadOnlyList<ShieldResult>> ExecuteAclTeardownAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ShieldResult>> ExecuteFullTeardownAsync(CancellationToken cancellationToken = default);

    Task<bool> VerifyCleanStateAsync(CancellationToken cancellationToken = default);
}

using Hisn.Core.Models;

namespace Hisn.Platform.Windows.Gateways;

public interface ISafeSystemAclGateway
{
    Task<ShieldResult> LockDirectoryPermissionsAsync(string directoryPath, CancellationToken cancellationToken = default);

    Task<ShieldResult> RestoreDirectoryPermissionsAsync(string directoryPath, CancellationToken cancellationToken = default);

    Task<ShieldResult> LockServiceSecurityDescriptorAsync(string serviceName, CancellationToken cancellationToken = default);

    Task<ShieldResult> RestoreServiceSecurityDescriptorAsync(string serviceName, CancellationToken cancellationToken = default);
}

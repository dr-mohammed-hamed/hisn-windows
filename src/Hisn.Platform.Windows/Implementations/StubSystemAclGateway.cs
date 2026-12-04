using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

// PHASE 1/2 IMPLEMENTATION: Service and Filesystem Security Descriptors (ACLs)
public sealed class StubSystemAclGateway : ISafeSystemAclGateway
{
    public Task<ShieldResult> LockDirectoryPermissionsAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        // Phase 0: Safe no-op, no ACL changes
        return Task.FromResult(ShieldResult.Ok("System-Acl-Lock-Stub"));
    }

    public Task<ShieldResult> RestoreDirectoryPermissionsAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(ShieldResult.Ok("System-Acl-Lock-Stub"));
    }

    public Task<ShieldResult> LockServiceSecurityDescriptorAsync(string serviceName, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(ShieldResult.Ok("Service-Acl-Lock-Stub"));
    }

    public Task<ShieldResult> RestoreServiceSecurityDescriptorAsync(string serviceName, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(ShieldResult.Ok("Service-Acl-Lock-Stub"));
    }

    public Task<ShieldResult> LockInstallDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(ShieldResult.Ok("Install-Dir-Acl-Lock-Stub"));
    }

    public Task<ShieldResult> RestoreInstallDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(ShieldResult.Ok("Install-Dir-Acl-Lock-Stub"));
    }

    public Task<ShieldResult> RegisterSafeBootServicesAsync(IEnumerable<string> serviceNames, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(ShieldResult.Ok("SafeBoot-Stub"));
    }

    public Task<ShieldResult> UnregisterSafeBootServicesAsync(IEnumerable<string> serviceNames, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(ShieldResult.Ok("SafeBoot-Stub"));
    }

    public Task<bool> AreSafeBootServicesRegisteredAsync(IEnumerable<string> serviceNames, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(false);
    }
}

using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class WindowsSystemAclGateway : ISafeSystemAclGateway
{
    private const string GatewayName = "WindowsSystemAclGateway";

    public Task<ShieldResult> LockDirectoryPermissionsAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var dirInfo = Directory.CreateDirectory(directoryPath);
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

            security.AddAccessRule(new FileSystemAccessRule(
                systemSid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));

            security.AddAccessRule(new FileSystemAccessRule(
                adminsSid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));

            dirInfo.SetAccessControl(security);

            foreach (var file in dirInfo.EnumerateFiles("*", SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fileSecurity = new FileSecurity();
                fileSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                fileSecurity.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
                fileSecurity.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, AccessControlType.Allow));
                file.SetAccessControl(fileSecurity);
            }

            return Task.FromResult(ShieldResult.Ok(GatewayName));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, "Administrator or LocalSystem privileges required to lock directory ACLs."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, ex.Message));
        }
    }

    public Task<ShieldResult> RestoreDirectoryPermissionsAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            if (!Directory.Exists(directoryPath))
            {
                return Task.FromResult(ShieldResult.Ok(GatewayName));
            }

            var dirInfo = new DirectoryInfo(directoryPath);
            var security = dirInfo.GetAccessControl();
            security.SetAccessRuleProtection(isProtected: false, preserveInheritance: true);
            dirInfo.SetAccessControl(security);

            return Task.FromResult(ShieldResult.Ok(GatewayName));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, "Administrator or LocalSystem privileges required to restore directory ACLs."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, ex.Message));
        }
    }

    public Task<ShieldResult> LockServiceSecurityDescriptorAsync(string serviceName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ShieldResult.Ok(GatewayName));
    }

    public Task<ShieldResult> RestoreServiceSecurityDescriptorAsync(string serviceName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ShieldResult.Ok(GatewayName));
    }
}

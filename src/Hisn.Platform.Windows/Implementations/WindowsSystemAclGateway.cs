using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;

namespace Hisn.Platform.Windows.Implementations;

public sealed class WindowsSystemAclGateway : ISafeSystemAclGateway
{
    private const string GatewayName = "WindowsSystemAclGateway";
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceWriteDac = 0x00040000;
    private const int ErrorServiceDoesNotExist = 1060;

    private const string LockedServiceSddl =
        "D:(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;SY)(A;;CCLCSWLOCRRC;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)";

    private const string DefaultRestoredServiceSddl =
        "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)";

    private const string SafeBootMinimalPrefix = @"SYSTEM\CurrentControlSet\Control\SafeBoot\Minimal";
    private const string SafeBootNetworkPrefix = @"SYSTEM\CurrentControlSet\Control\SafeBoot\Network";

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

            security.AddAccessRule(new FileSystemAccessRule(
                systemSid,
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

            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            security.SetAccessRule(new FileSystemAccessRule(
                adminsSid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));

            dirInfo.SetAccessControl(security);

            foreach (var file in dirInfo.EnumerateFiles("*", SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fileSecurity = file.GetAccessControl();
                fileSecurity.SetAccessRuleProtection(isProtected: false, preserveInheritance: true);
                fileSecurity.SetAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, AccessControlType.Allow));
                file.SetAccessControl(fileSecurity);
            }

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

        return Task.FromResult(ApplyServiceSddl(serviceName, LockedServiceSddl, ignoreMissingService: false));
    }

    public Task<ShieldResult> RestoreServiceSecurityDescriptorAsync(string serviceName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(ApplyServiceSddl(serviceName, DefaultRestoredServiceSddl, ignoreMissingService: true));
    }

    public Task<ShieldResult> LockInstallDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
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
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

            security.AddAccessRule(new FileSystemAccessRule(
                systemSid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));

            security.AddAccessRule(new FileSystemAccessRule(
                adminsSid,
                FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));

            security.AddAccessRule(new FileSystemAccessRule(
                usersSid,
                FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));

            dirInfo.SetAccessControl(security);
            return Task.FromResult(ShieldResult.Ok(GatewayName));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, "Administrator or LocalSystem privileges required to lock install directory ACLs."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, ex.Message));
        }
    }

    public Task<ShieldResult> RestoreInstallDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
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

            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            security.SetAccessRule(new FileSystemAccessRule(
                adminsSid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));

            dirInfo.SetAccessControl(security);
            return Task.FromResult(ShieldResult.Ok(GatewayName));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, "Administrator or LocalSystem privileges required to restore install directory ACLs."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, ex.Message));
        }
    }

    public Task<ShieldResult> RegisterSafeBootServicesAsync(IEnumerable<string> serviceNames, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(serviceNames);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            foreach (var serviceName in serviceNames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(serviceName))
                {
                    continue;
                }

                SetSafeBootEntry($@"{SafeBootMinimalPrefix}\{serviceName}");
                SetSafeBootEntry($@"{SafeBootNetworkPrefix}\{serviceName}");
            }

            return Task.FromResult(ShieldResult.Ok(GatewayName));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, "Administrator or LocalSystem privileges required to register SafeBoot services."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, ex.Message));
        }
    }

    public Task<ShieldResult> UnregisterSafeBootServicesAsync(IEnumerable<string> serviceNames, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(serviceNames);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            foreach (var serviceName in serviceNames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(serviceName))
                {
                    continue;
                }

                Registry.LocalMachine.DeleteSubKeyTree($@"{SafeBootMinimalPrefix}\{serviceName}", throwOnMissingSubKey: false);
                Registry.LocalMachine.DeleteSubKeyTree($@"{SafeBootNetworkPrefix}\{serviceName}", throwOnMissingSubKey: false);
            }

            return Task.FromResult(ShieldResult.Ok(GatewayName));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, "Administrator or LocalSystem privileges required to unregister SafeBoot services."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, ex.Message));
        }
    }

    public Task<bool> AreSafeBootServicesRegisteredAsync(IEnumerable<string> serviceNames, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(serviceNames);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var hasAny = false;
            foreach (var serviceName in serviceNames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(serviceName))
                {
                    continue;
                }

                hasAny = true;
                if (!IsSafeBootEntryPresent($@"{SafeBootMinimalPrefix}\{serviceName}") ||
                    !IsSafeBootEntryPresent($@"{SafeBootNetworkPrefix}\{serviceName}"))
                {
                    return Task.FromResult(false);
                }
            }

            return Task.FromResult(hasAny);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    private static unsafe ShieldResult ApplyServiceSddl(string serviceName, string sddl, bool ignoreMissingService)
    {
        using var scm = PInvoke.OpenSCManager(null, null, ScManagerConnect);
        if (scm.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            return ShieldResult.Fail(GatewayName, $"OpenSCManager failed with Win32 error {err}.");
        }

        using var service = PInvoke.OpenService(scm, serviceName, ServiceWriteDac);
        if (service.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            if (ignoreMissingService && err == ErrorServiceDoesNotExist)
            {
                return ShieldResult.Ok(GatewayName);
            }

            return ShieldResult.Fail(GatewayName, $"OpenService('{serviceName}') failed with Win32 error {err}.");
        }

        var sd = new RawSecurityDescriptor(sddl);
        var bytes = new byte[sd.BinaryLength];
        sd.GetBinaryForm(bytes, 0);

        fixed (byte* pSd = bytes)
        {
            var ok = PInvoke.SetServiceObjectSecurity(
                service,
                OBJECT_SECURITY_INFORMATION.DACL_SECURITY_INFORMATION,
                new PSECURITY_DESCRIPTOR(pSd));

            if (!ok)
            {
                var err = Marshal.GetLastWin32Error();
                return ShieldResult.Fail(GatewayName, $"SetServiceObjectSecurity('{serviceName}') failed with Win32 error {err}.");
            }
        }

        return ShieldResult.Ok(GatewayName);
    }

    private static void SetSafeBootEntry(string subKeyPath)
    {
        using var key = Registry.LocalMachine.CreateSubKey(subKeyPath, writable: true)
            ?? throw new InvalidOperationException($"Failed to create SafeBoot subkey '{subKeyPath}'.");
        key.SetValue(string.Empty, "Service", RegistryValueKind.String);
    }

    private static bool IsSafeBootEntryPresent(string subKeyPath)
    {
        using var key = Registry.LocalMachine.OpenSubKey(subKeyPath, writable: false);
        return key is not null && string.Equals(key.GetValue(string.Empty) as string, "Service", StringComparison.OrdinalIgnoreCase);
    }
}

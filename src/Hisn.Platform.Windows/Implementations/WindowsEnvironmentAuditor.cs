using System.Runtime.InteropServices;
using System.Security.Principal;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class WindowsEnvironmentAuditor : IOsEnvironmentAuditor
{
    public OsEnvironmentReport AuditEnvironment()
    {
        var osVersion = Environment.OSVersion.Version;
        var isWindows10Or11 = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && osVersion.Major >= 10;

        var isElevated = false;
        var isSystem = false;
        var currentIdentityName = "Unknown";

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            try
            {
                using var currentIdentity = WindowsIdentity.GetCurrent();
                currentIdentityName = currentIdentity.Name;
                isSystem = currentIdentity.IsSystem;

                var principal = new WindowsPrincipal(currentIdentity);
                isElevated = principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                // Non-invasive audit fallback
            }
        }

        return new OsEnvironmentReport(
            OsDescription: RuntimeInformation.OSDescription,
            OsVersion: osVersion,
            IsWindows10Or11: isWindows10Or11,
            IsElevatedAdministrator: isElevated,
            IsLocalSystemAccount: isSystem,
            CurrentUserIdentity: currentIdentityName);
    }
}

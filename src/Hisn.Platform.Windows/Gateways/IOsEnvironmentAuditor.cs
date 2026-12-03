namespace Hisn.Platform.Windows.Gateways;

public sealed record OsEnvironmentReport(
    string OsDescription,
    Version OsVersion,
    bool IsWindows10Or11,
    bool IsElevatedAdministrator,
    bool IsLocalSystemAccount,
    string CurrentUserIdentity);

public interface IOsEnvironmentAuditor
{
    OsEnvironmentReport AuditEnvironment();
}

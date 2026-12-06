namespace Hisn.Ipc.Constants;

public static class IpcConstants
{
    public const string PipeName = "Hisn_Service_Ipc_Endpoint";
    public const string ProtectionServiceName = "HisnProtectionService";
    public const string WatchdogServiceName = "HisnWatchdogService";
    public const int ProtocolVersion = 1;
    public const int ConnectTimeoutMilliseconds = 3000;
    public const int MaxMessageSizeBytes = 1024 * 1024;

    public const string CommandPing = "Ping";
    public const string CommandGetSnapshot = "GetSnapshot";
    public const string CommandUpdatePolicy = "UpdatePolicy";
    public const string CommandEmergencyRollback = "EmergencyRollback";
    public const string CommandGetGuardianStatus = "GetGuardianStatus";
    public const string CommandSetGuardianLock = "SetGuardianLock";
    public const string CommandEnableSelfControlLock = "EnableSelfControlLock";
    public const string CommandDisableOrRotateSelfControlLock = "DisableOrRotateSelfControlLock";
    public const string CommandRequestEmergencyReset = "RequestEmergencyReset";
    public const string CommandCancelEmergencyReset = "CancelEmergencyReset";
    public const string CommandCompleteEmergencyReset = "CompleteEmergencyReset";
    public const string CommandRequestUnlockToken = "RequestUnlockToken";
    public const string CommandExportDiagnostics = "ExportDiagnostics";
    public const string CommandGetManagedApps = "GetManagedApps";
    public const string CommandInspectAppFile = "InspectAppFile";
    public const string CommandGetAppIcon = "GetAppIcon";
    public const string CommandGetUninstallStatus = "GetUninstallStatus";
    public const string CommandRequestUninstall = "RequestUninstall";
    public const string CommandCancelUninstall = "CancelUninstall";
    public const string CommandPrepareUninstall = "PrepareUninstall";
    public const string CommandGetUpdateStatus = "GetUpdateStatus";
    public const string CommandCheckForUpdates = "CheckForUpdates";
    public const string CommandApplyLocalUpdate = "ApplyLocalUpdate";
    public const string CommandDownloadAndApplyUpdate = "DownloadAndApplyUpdate";
}

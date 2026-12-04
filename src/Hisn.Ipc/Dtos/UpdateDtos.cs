namespace Hisn.Ipc.Dtos;

public sealed record UpdateStatusDto(
    string CurrentVersion,
    bool IsUpdateInProgress,
    string? AvailableVersion,
    string? ReleaseNotes,
    string? LastError,
    bool IsCloudConfigured,
    string Stage = "Idle",
    int DownloadProgressPercent = 0,
    bool IsMandatoryUpdate = false);

public sealed record ApplyLocalUpdateRequestDto(string PackagePath);

public sealed record UpdateActionResultDto(
    bool Success,
    string? Message,
    string? TargetVersion,
    bool RestartInitiated);

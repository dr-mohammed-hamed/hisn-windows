using System.Reflection;
using Hisn.Cloud.Contracts;
using Hisn.Cloud.Models;
using Hisn.Core.Contracts;
using Hisn.Ipc.Dtos;
using Hisn.Platform.Windows.Gateways;
using Hisn.Service.HostedServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hisn.Service.Services;

public sealed class SelfUpdateOrchestrator
{
    private readonly ISignedUpdateVerifier _verifier;
    private readonly IOtaUpdater _otaUpdater;
    private readonly ISafeUpdateApplierGateway _applierGateway;
    private readonly ISafeSystemAclGateway _aclGateway;
    private readonly IBlackBoxRecorder _recorder;
    private readonly WatchdogPeerMonitorService? _watchdogPeerMonitor;
    private readonly ILogger<SelfUpdateOrchestrator> _logger;
    private readonly string _baseDataDirectory;
    private readonly string _installDirectory;
    private readonly bool _isCloudConfigured;
    private readonly string _currentVersion;

    private int _updateInProgress;
    private string? _availableVersion;
    private string? _releaseNotes;
    private string? _lastError;
    private string _stage = "Idle";
    private int _downloadProgressPercent;
    private bool _isMandatoryUpdate;
    private OtaManifestDto? _latestManifest;
    private long _lastSuccessfulCheckTickMs;

    [ActivatorUtilitiesConstructor]
    public SelfUpdateOrchestrator(
        ISignedUpdateVerifier verifier,
        IOtaUpdater otaUpdater,
        ISafeUpdateApplierGateway applierGateway,
        ISafeSystemAclGateway aclGateway,
        IBlackBoxRecorder recorder,
        ILogger<SelfUpdateOrchestrator> logger,
        WatchdogPeerMonitorService? watchdogPeerMonitor = null)
        : this(
            verifier,
            otaUpdater,
            applierGateway,
            aclGateway,
            recorder,
            watchdogPeerMonitor,
            logger,
            baseDataDirectory: null,
            installDirectory: null,
            isCloudConfigured: null)
    {
    }

    public SelfUpdateOrchestrator(
        ISignedUpdateVerifier verifier,
        IOtaUpdater otaUpdater,
        ISafeUpdateApplierGateway applierGateway,
        ISafeSystemAclGateway aclGateway,
        IBlackBoxRecorder recorder,
        WatchdogPeerMonitorService? watchdogPeerMonitor,
        ILogger<SelfUpdateOrchestrator> logger,
        string? baseDataDirectory = null,
        string? installDirectory = null,
        bool? isCloudConfigured = null,
        string? currentVersionOverride = null)
    {
        _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        _otaUpdater = otaUpdater ?? throw new ArgumentNullException(nameof(otaUpdater));
        _applierGateway = applierGateway ?? throw new ArgumentNullException(nameof(applierGateway));
        _aclGateway = aclGateway ?? throw new ArgumentNullException(nameof(aclGateway));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _watchdogPeerMonitor = watchdogPeerMonitor;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _baseDataDirectory = string.IsNullOrWhiteSpace(baseDataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Hisn")
            : baseDataDirectory;

        _installDirectory = string.IsNullOrWhiteSpace(installDirectory)
            ? AppContext.BaseDirectory
            : installDirectory;

        _isCloudConfigured = isCloudConfigured ?? true;

        _currentVersion = string.IsNullOrWhiteSpace(currentVersionOverride)
            ? ResolveCurrentVersion()
            : currentVersionOverride;
    }

    public string CurrentVersion => _currentVersion;

    public Task<UpdateStatusDto> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(BuildStatusSnapshot());
    }

    public async Task<UpdateStatusDto> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _updateInProgress) == 0)
        {
            Volatile.Write(ref _stage, "Checking");
        }

        try
        {
            OtaManifestDto? manifest = await _otaUpdater
                .CheckForUpdatesAsync(_currentVersion, cancellationToken)
                .ConfigureAwait(false);

            Volatile.Write(ref _latestManifest, manifest);
            Volatile.Write(ref _isMandatoryUpdate, manifest?.IsMandatorySecurityUpdate ?? false);

            if (manifest is not null)
            {
                Volatile.Write(ref _availableVersion, manifest.TargetVersion);
                Volatile.Write(ref _releaseNotes, manifest.ReleaseNotes);
            }
            else
            {
                Volatile.Write(ref _availableVersion, null);
                Volatile.Write(ref _releaseNotes, null);
            }

            Volatile.Write(ref _lastError, null);
            Interlocked.Exchange(ref _lastSuccessfulCheckTickMs, Environment.TickCount64);
            if (Volatile.Read(ref _updateInProgress) == 0)
            {
                Volatile.Write(ref _stage, "Idle");
            }
        }
        catch (OperationCanceledException)
        {
            if (Volatile.Read(ref _updateInProgress) == 0)
            {
                Volatile.Write(ref _stage, "Idle");
            }
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to check for updates.");
            Volatile.Write(ref _lastError, ex.Message);
            if (Volatile.Read(ref _updateInProgress) == 0)
            {
                Volatile.Write(ref _stage, "Failed");
            }
        }

        return BuildStatusSnapshot();
    }

    public Task<UpdateStatusDto> CheckForUpdatesIfStaleAsync(
        TimeSpan minInterval,
        CancellationToken cancellationToken = default)
    {
        long lastCheck = Interlocked.Read(ref _lastSuccessfulCheckTickMs);
        if (lastCheck != 0 && (Environment.TickCount64 - lastCheck) < (long)minInterval.TotalMilliseconds)
        {
            return GetStatusAsync(cancellationToken);
        }

        return CheckForUpdatesAsync(cancellationToken);
    }

    public UpdateActionResultDto StartCloudUpdateInBackground(CancellationToken shutdownToken = default)
    {
        if (Volatile.Read(ref _updateInProgress) == 1)
        {
            return new UpdateActionResultDto(false, "An update is already in progress.", null, false);
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await DownloadAndApplyCloudUpdateAsync(shutdownToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Shutdown requested
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled error in background cloud update.");
            }
        }, CancellationToken.None);

        return new UpdateActionResultDto(
            true,
            "Cloud update download started in background.",
            Volatile.Read(ref _availableVersion),
            false);
    }

    public async Task CheckAndAutoApplyCloudUpdateAsync(CancellationToken cancellationToken = default)
    {
        await CheckForUpdatesAsync(cancellationToken).ConfigureAwait(false);

        if (Volatile.Read(ref _availableVersion) is not null &&
            Volatile.Read(ref _isMandatoryUpdate) &&
            Volatile.Read(ref _updateInProgress) == 0)
        {
            await DownloadAndApplyCloudUpdateAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<UpdateActionResultDto> DownloadAndApplyCloudUpdateAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _updateInProgress, 1, 0) != 0)
        {
            return new UpdateActionResultDto(false, "An update is already in progress.", null, false);
        }

        var launchSucceeded = false;
        string? downloadedPath = null;

        try
        {
            OtaManifestDto? manifest = Volatile.Read(ref _latestManifest);
            if (manifest is null || !IsNewerVersion(manifest.TargetVersion, _currentVersion))
            {
                manifest = await _otaUpdater
                    .CheckForUpdatesAsync(_currentVersion, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (manifest is null)
            {
                Volatile.Write(ref _latestManifest, null);
                Volatile.Write(ref _isMandatoryUpdate, false);
                Volatile.Write(ref _availableVersion, null);
                Volatile.Write(ref _releaseNotes, null);
                Volatile.Write(ref _stage, "Idle");
                return new UpdateActionResultDto(false, "No newer update is available.", null, false);
            }

            Volatile.Write(ref _latestManifest, manifest);
            Volatile.Write(ref _isMandatoryUpdate, manifest.IsMandatorySecurityUpdate);
            Volatile.Write(ref _availableVersion, manifest.TargetVersion);
            Volatile.Write(ref _releaseNotes, manifest.ReleaseNotes);
            Volatile.Write(ref _lastError, null);
            Volatile.Write(ref _downloadProgressPercent, 0);
            Volatile.Write(ref _stage, "Downloading");

            var progress = new Progress<double>(p =>
                Volatile.Write(ref _downloadProgressPercent, (int)Math.Round(Math.Clamp(p, 0.0, 1.0) * 100)));

            downloadedPath = await _otaUpdater
                .DownloadUpdatePackageAsync(manifest, progress, cancellationToken)
                .ConfigureAwait(false);

            Volatile.Write(ref _downloadProgressPercent, 100);
            Volatile.Write(ref _stage, "Verifying");

            if (!string.IsNullOrWhiteSpace(manifest.Sha256Hash) &&
                _verifier is IOtaIntegrityVerifier integrityVerifier)
            {
                var shaValid = await integrityVerifier
                    .VerifySha256ChecksumAsync(downloadedPath, manifest.Sha256Hash, cancellationToken)
                    .ConfigureAwait(false);

                if (!shaValid)
                {
                    const string error = "Downloaded update package failed SHA-256 integrity verification.";
                    Volatile.Write(ref _lastError, error);
                    Volatile.Write(ref _stage, "Failed");

                    await _recorder.RecordTamperAttemptAsync(
                        "SelfUpdate",
                        $"SHA-256 checksum mismatch for cloud update package '{manifest.TargetVersion}'.",
                        cancellationToken: cancellationToken).ConfigureAwait(false);

                    return new UpdateActionResultDto(false, error, manifest.TargetVersion, false);
                }
            }

            Volatile.Write(ref _stage, "Applying");

            var result = await ApplyLocalUpdateInternalAsync(
                downloadedPath,
                alreadyHoldsLock: true,
                cancellationToken).ConfigureAwait(false);

            if (result.Success)
            {
                launchSucceeded = true;
            }
            else
            {
                Volatile.Write(ref _stage, "Failed");
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            Volatile.Write(ref _stage, "Idle");
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Cloud update failed.");
            Volatile.Write(ref _lastError, ex.Message);
            Volatile.Write(ref _stage, "Failed");
            return new UpdateActionResultDto(false, ex.Message, Volatile.Read(ref _availableVersion), false);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(downloadedPath))
            {
                TryDeleteFile(downloadedPath);
            }

            if (!launchSucceeded)
            {
                Interlocked.Exchange(ref _updateInProgress, 0);
            }
        }
    }

    public Task<UpdateActionResultDto> ApplyLocalUpdateAsync(
        string packagePath,
        CancellationToken cancellationToken = default)
        => ApplyLocalUpdateInternalAsync(packagePath, alreadyHoldsLock: false, cancellationToken);

    private async Task<UpdateActionResultDto> ApplyLocalUpdateInternalAsync(
        string packagePath,
        bool alreadyHoldsLock,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(packagePath) || !File.Exists(packagePath))
        {
            return new UpdateActionResultDto(false, "Update package file not found.", null, false);
        }

        if (!alreadyHoldsLock && Interlocked.CompareExchange(ref _updateInProgress, 1, 0) != 0)
        {
            return new UpdateActionResultDto(false, "An update is already in progress.", null, false);
        }

        if (!alreadyHoldsLock)
        {
            Volatile.Write(ref _stage, "Applying");
        }

        string operationId = Guid.NewGuid().ToString("N");
        string stagingRoot = Path.Combine(_baseDataDirectory, "staging", operationId);
        string payloadDir = Path.Combine(stagingRoot, "payload");
        string updaterDir = Path.Combine(_baseDataDirectory, "updater", operationId);
        string backupDir = Path.Combine(_baseDataDirectory, "backup", $"{_currentVersion}_{operationId}");
        var launchSucceeded = false;

        try
        {
            Directory.CreateDirectory(stagingRoot);

            var stagingAclResult = await _aclGateway
                .LockDirectoryPermissionsAsync(stagingRoot, cancellationToken)
                .ConfigureAwait(false);
            if (!stagingAclResult.Success)
            {
                var error = stagingAclResult.ErrorMessage ?? "Failed to lock staging directory ACLs.";
                Volatile.Write(ref _lastError, error);
                Volatile.Write(ref _stage, "Failed");
                TryDeleteDirectory(stagingRoot);
                return new UpdateActionResultDto(false, error, null, false);
            }

            string stagedPackagePath = Path.Combine(stagingRoot, "package.hisnup");
            await CopyFileAsync(packagePath, stagedPackagePath, cancellationToken).ConfigureAwait(false);

            VerifiedUpdateResult verified;
            try
            {
                verified = await _verifier.VerifyAndExtractPackageAsync(
                    stagedPackagePath,
                    _currentVersion,
                    payloadDir,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (!alreadyHoldsLock)
                {
                    Volatile.Write(ref _stage, "Idle");
                }
                TryDeleteDirectory(stagingRoot);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Update package verification failed for '{PackagePath}'.", packagePath);
                Volatile.Write(ref _lastError, ex.Message);
                Volatile.Write(ref _stage, "Failed");

                await _recorder.RecordTamperAttemptAsync(
                    "SelfUpdate",
                    $"Rejected update package '{Path.GetFileName(packagePath)}': {ex.Message}",
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                TryDeleteDirectory(stagingRoot);
                return new UpdateActionResultDto(false, ex.Message, null, false);
            }

            Directory.CreateDirectory(updaterDir);
            var updaterAclResult = await _aclGateway
                .LockDirectoryPermissionsAsync(updaterDir, cancellationToken)
                .ConfigureAwait(false);
            if (!updaterAclResult.Success)
            {
                var error = updaterAclResult.ErrorMessage ?? "Failed to lock updater directory ACLs.";
                Volatile.Write(ref _lastError, error);
                Volatile.Write(ref _stage, "Failed");
                TryDeleteDirectory(stagingRoot);
                TryDeleteDirectory(updaterDir);
                return new UpdateActionResultDto(false, error, verified.TargetVersion, false);
            }

            string applierSourceDir = File.Exists(Path.Combine(payloadDir, "Hisn.Service.exe"))
                ? payloadDir
                : _installDirectory;

            CopyUpdaterRuntimeFiles(applierSourceDir, updaterDir);

            string applierExePath = Path.Combine(updaterDir, "Hisn.Service.exe");
            _watchdogPeerMonitor?.SuspendRecoveryForAuthorizedUpdate();

            var launchResult = await _applierGateway.LaunchDetachedUpdateApplierAsync(
                applierExePath,
                payloadDir,
                _installDirectory,
                backupDir,
                _currentVersion,
                verified.TargetVersion,
                cancellationToken).ConfigureAwait(false);

            if (!launchResult.Success)
            {
                var error = launchResult.ErrorMessage ?? "Failed to launch detached update applier.";
                Volatile.Write(ref _lastError, error);
                Volatile.Write(ref _stage, "Failed");
                TryDeleteDirectory(stagingRoot);
                TryDeleteDirectory(updaterDir);
                return new UpdateActionResultDto(false, error, verified.TargetVersion, false);
            }

            launchSucceeded = true;
            Volatile.Write(ref _lastError, null);
            Volatile.Write(ref _availableVersion, verified.TargetVersion);
            Volatile.Write(ref _releaseNotes, verified.ReleaseNotes);

            return new UpdateActionResultDto(
                Success: true,
                Message: $"Update to version {verified.TargetVersion} verified and detached applier launched.",
                TargetVersion: verified.TargetVersion,
                RestartInitiated: true);
        }
        finally
        {
            if (!alreadyHoldsLock && !launchSucceeded)
            {
                Interlocked.Exchange(ref _updateInProgress, 0);
            }
        }
    }

    private static bool IsNewerVersion(string candidateVersion, string currentVersion)
    {
        return TryFormatThreePartSemVer(candidateVersion, out var formattedCandidate) &&
               TryFormatThreePartSemVer(currentVersion, out var formattedCurrent) &&
               Version.TryParse(formattedCandidate, out var candidate) &&
               Version.TryParse(formattedCurrent, out var current) &&
               candidate > current;
    }

    private UpdateStatusDto BuildStatusSnapshot() => new(
        CurrentVersion: _currentVersion,
        IsUpdateInProgress: Volatile.Read(ref _updateInProgress) == 1,
        AvailableVersion: Volatile.Read(ref _availableVersion),
        ReleaseNotes: Volatile.Read(ref _releaseNotes),
        LastError: Volatile.Read(ref _lastError),
        IsCloudConfigured: _isCloudConfigured,
        Stage: Volatile.Read(ref _stage),
        DownloadProgressPercent: Volatile.Read(ref _downloadProgressPercent),
        IsMandatoryUpdate: Volatile.Read(ref _isMandatoryUpdate));

    internal static string ResolveCurrentVersion()
    {
        var assembly = typeof(SelfUpdateOrchestrator).Assembly;
        var infoVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (TryFormatThreePartSemVer(infoVersion, out var formatted))
        {
            return formatted;
        }

        var asmVersion = assembly.GetName().Version;
        if (asmVersion is not null)
        {
            return $"{asmVersion.Major}.{Math.Max(0, asmVersion.Minor)}.{Math.Max(0, asmVersion.Build)}";
        }

        return "1.0.0";
    }

    internal static bool TryFormatThreePartSemVer(string? rawVersion, out string formatted)
    {
        formatted = string.Empty;
        if (string.IsNullOrWhiteSpace(rawVersion))
        {
            return false;
        }

        var trimmed = rawVersion.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        var suffixIdx = trimmed.IndexOfAny(['-', '+']);
        if (suffixIdx > 0)
        {
            trimmed = trimmed[..suffixIdx];
        }

        if (!Version.TryParse(trimmed, out var parsed))
        {
            return false;
        }

        formatted = $"{parsed.Major}.{Math.Max(0, parsed.Minor)}.{Math.Max(0, parsed.Build)}";
        return true;
    }

    private static async Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        await using var source = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);

        await using var dest = new FileStream(
            destinationPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true);

        await source.CopyToAsync(dest, cancellationToken).ConfigureAwait(false);
    }

    private static void CopyUpdaterRuntimeFiles(string sourceDir, string destinationDir)
    {
        if (!Directory.Exists(sourceDir))
        {
            return;
        }

        foreach (var filePath in Directory.EnumerateFiles(sourceDir))
        {
            var ext = Path.GetExtension(filePath);
            if (string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ext, ".dll", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ext, ".json", StringComparison.OrdinalIgnoreCase))
            {
                var fileName = Path.GetFileName(filePath);
                File.Copy(filePath, Path.Combine(destinationDir, fileName), overwrite: true);
            }
        }

        var runtimesSource = Path.Combine(sourceDir, "runtimes");
        if (Directory.Exists(runtimesSource))
        {
            CopyDirectoryRecursive(runtimesSource, Path.Combine(destinationDir, "runtimes"));
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var filePath in Directory.EnumerateFiles(sourceDir))
        {
            var fileName = Path.GetFileName(filePath);
            File.Copy(filePath, Path.Combine(destinationDir, fileName), overwrite: true);
        }

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
        {
            var dirName = Path.GetFileName(subDir);
            CopyDirectoryRecursive(subDir, Path.Combine(destinationDir, dirName));
        }
    }

    private static void TryDeleteFile(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch
        {
            // Best-effort cleanup of downloaded temporary package.
        }
    }

    private static void TryDeleteDirectory(string directoryPath)
    {
        try
        {
            if (Directory.Exists(directoryPath))
            {
                Directory.Delete(directoryPath, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of staging/updater directories.
        }
    }
}

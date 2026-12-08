using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hisn.Core.Models;
using Hisn.Core.Validation;
using Hisn.Ipc.Contracts;
using Hisn.Ipc.Dtos;
using Hisn.UI.Services;
using Microsoft.Win32;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace Hisn.UI.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly IIpcClient _ipcClient;
    private readonly LocalizationService _localizationService;
    private readonly Hisn.UI.Services.ThemeService? _themeService;
    private readonly ISnackbarService? _snackbarService;
    private readonly IContentDialogService? _contentDialogService;
    private readonly HomeViewModel? _homeViewModel;
    private readonly SelfControlViewModel? _selfControlViewModel;
    private readonly SemaphoreSlim _operationLock = new(1, 1);
    private GuardianStatusDto? _lastGuardianStatus;
    private UninstallStatusDto? _lastUninstallStatus;
    private UpdateStatusDto? _lastUpdateStatus;
    private DispatcherTimer? _updateProgressTimer;
    private bool _isRefreshingUpdateStatus;
    private bool _isDisposed;

    public Func<CancellationToken, Task<(bool Confirmed, SelfControlLockMode Mode, string? KeyFileContent)>>? PromptActivateLockAsync { get; set; }
    public Func<string, string, CancellationToken, Task<(bool Confirmed, string? KeyFileContent)>>? PromptKeyFileAsync { get; set; }
    public Func<CancellationToken, Task<(bool Confirmed, string? KeyFileContent)>>? PromptCreateAndVerifyNewKeyAsync { get; set; }

    [ObservableProperty]
    private string _currentLanguageName = "العربية (Arabic)";

    [ObservableProperty]
    private AppThemePreference _selectedTheme = AppThemePreference.System;

    public bool IsArabicSelected => _localizationService.CurrentLanguage == SupportedLanguage.Arabic;

    public bool IsEnglishSelected => _localizationService.CurrentLanguage == SupportedLanguage.English;

    [ObservableProperty]
    private string _version = ResolveUiVersion();

    // Self-Control Lock (.hisnkey)
    [ObservableProperty]
    private SelfControlLockMode _lockMode = SelfControlLockMode.Off;

    [ObservableProperty]
    private bool _isLockActive;

    [ObservableProperty]
    private bool _isLockOff = true;

    [ObservableProperty]
    private bool _isKeyFileMode;

    [ObservableProperty]
    private bool _isKeylessMode;

    [ObservableProperty]
    private bool _hasPendingEmergencyReset;

    [ObservableProperty]
    private bool _isEmergencyResetReady;

    [ObservableProperty]
    private string _emergencyResetCountdownText = string.Empty;

    [ObservableProperty]
    private bool _isReplayTamperDetected;

    [ObservableProperty]
    private bool _isClockTamperDetected;

    [ObservableProperty]
    private string _selfControlLockStatusSummary = string.Empty;

    [ObservableProperty]
    private string _selfControlLockActionMessage = string.Empty;

    // Diagnostics Export
    [ObservableProperty]
    private string _diagnosticsExportStatus = string.Empty;

    // Policy Backup / Restore
    [ObservableProperty]
    private string _policyBackupStatus = string.Empty;

    // Safe Pause
    [ObservableProperty]
    private string _pauseStatusMessage = string.Empty;

    // Tiered Uninstall Protection (24h with key / 48h without key)
    [ObservableProperty]
    private bool _hasPendingUninstall;

    [ObservableProperty]
    private bool _isUninstallReady;

    [ObservableProperty]
    private bool _canRequestUninstall = true;

    [ObservableProperty]
    private bool _canRequestUninstallWithKey;

    [ObservableProperty]
    private string _uninstallStatusMessage = string.Empty;

    [ObservableProperty]
    private string _uninstallActionError = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    // Self-Update
    [ObservableProperty]
    private string _currentAppVersion = ResolveUiVersion();

    [ObservableProperty]
    private string? _availableUpdateVersion;

    [ObservableProperty]
    private string _updateStatusMessage = string.Empty;

    [ObservableProperty]
    private bool _isCheckingForUpdates;

    [ObservableProperty]
    private bool _isApplyingUpdate;

    [ObservableProperty]
    private bool _isUpdateAvailable;

    [ObservableProperty]
    private bool _hasAvailableCloudUpdate;

    [ObservableProperty]
    private bool _isCloudDownloadInProgress;

    [ObservableProperty]
    private int _downloadProgressPercent;

    [ObservableProperty]
    private string _updateStageText = string.Empty;

    public SettingsViewModel(
        IIpcClient ipcClient,
        LocalizationService localizationService,
        Hisn.UI.Services.ThemeService? themeService = null,
        ISnackbarService? snackbarService = null,
        IContentDialogService? contentDialogService = null,
        HomeViewModel? homeViewModel = null,
        SelfControlViewModel? selfControlViewModel = null)
    {
        _ipcClient = ipcClient ?? throw new ArgumentNullException(nameof(ipcClient));
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        _themeService = themeService;
        _snackbarService = snackbarService;
        _contentDialogService = contentDialogService;
        _homeViewModel = homeViewModel;
        _selfControlViewModel = selfControlViewModel;
        if (_themeService is not null)
        {
            _selectedTheme = _themeService.CurrentTheme;
        }

        _localizationService.LanguageChanged += (_, _) =>
        {
            RenderSelfControlLockSummary();
            RenderUninstallStatus();
            RenderUpdateStatus();
            OnPropertyChanged(nameof(IsArabicSelected));
            OnPropertyChanged(nameof(IsEnglishSelected));
        };
    }

    partial void OnSelectedThemeChanged(AppThemePreference value)
    {
        _themeService?.ApplyTheme(value);
    }

    private void InvalidateDependentCaches()
    {
        _homeViewModel?.InvalidateCache();
        _selfControlViewModel?.InvalidateCache();
    }

    [RelayCommand]
    private async Task LoadGuardianStatusAsync(CancellationToken cancellationToken)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            await LoadGuardianStatusCoreAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        catch (Exception)
        {
            _lastGuardianStatus = null;
            RenderSelfControlLockSummary();
            RenderUninstallStatus();
            RenderUpdateStatus();
        }
        finally
        {
            _operationLock.Release();
        }
    }

    private async Task LoadGuardianStatusCoreAsync(CancellationToken cancellationToken)
    {
        var statusTask = _ipcClient.GetGuardianStatusAsync(cancellationToken);
        var snapshotTask = _ipcClient.GetProtectionSnapshotAsync(cancellationToken);
        var uninstallTask = _ipcClient.GetUninstallStatusAsync(cancellationToken);
        var updateTask = _ipcClient.GetUpdateStatusAsync(cancellationToken);
        await Task.WhenAll(statusTask, snapshotTask, uninstallTask, updateTask).ConfigureAwait(true);

        _lastGuardianStatus = await statusTask.ConfigureAwait(true);
        _lastUninstallStatus = await uninstallTask.ConfigureAwait(true);
        _lastUpdateStatus = await updateTask.ConfigureAwait(true);
        if (await snapshotTask.ConfigureAwait(true) is { ServiceVersion: { Length: > 0 } svcVersion })
        {
            Version = svcVersion;
            CurrentAppVersion = svcVersion;
        }

        if (_lastGuardianStatus is { } status)
        {
            LockMode = status.LockMode;
            IsLockActive = status.LockMode != SelfControlLockMode.Off;
            IsLockOff = status.LockMode == SelfControlLockMode.Off;
            IsKeyFileMode = status.LockMode == SelfControlLockMode.KeyFile;
            IsKeylessMode = status.LockMode == SelfControlLockMode.KeylessEmergencyOnly;
            HasPendingEmergencyReset = status.HasPendingEmergencyReset;
            IsEmergencyResetReady = status.IsEmergencyResetReady;
            IsReplayTamperDetected = status.ReplayTamperDetected;
            IsClockTamperDetected = status.ClockTamperDetected;
        }
        else
        {
            LockMode = SelfControlLockMode.Off;
            IsLockActive = false;
            IsLockOff = false;
            IsKeyFileMode = false;
            IsKeylessMode = false;
            HasPendingEmergencyReset = false;
            IsEmergencyResetReady = false;
            IsReplayTamperDetected = false;
            IsClockTamperDetected = false;
        }

        RenderSelfControlLockSummary();
        RenderUninstallStatus();
        RenderUpdateStatus();
    }

    private void RenderSelfControlLockSummary()
    {
        if (_lastGuardianStatus is not { } status)
        {
            SelfControlLockStatusSummary = _localizationService.GetString("StatusServiceOffline");
            EmergencyResetCountdownText = string.Empty;
            return;
        }

        SelfControlLockStatusSummary = status.LockMode switch
        {
            SelfControlLockMode.KeyFile => _localizationService.GetString("SelfControlLockKeyFileStatus"),
            SelfControlLockMode.KeylessEmergencyOnly => _localizationService.GetString("SelfControlLockKeylessStatus"),
            _ => _localizationService.GetString("SelfControlLockOffStatus")
        };

        if (status.HasPendingEmergencyReset)
        {
            if (status.IsEmergencyResetReady)
            {
                EmergencyResetCountdownText = _localizationService.GetString("SelfControlLockEmergencyReady");
            }
            else
            {
                var totalMinutes = (long)Math.Ceiling(status.EmergencyResetRemainingSeconds / 60.0);
                var hours = totalMinutes / 60;
                var minutes = totalMinutes % 60;
                EmergencyResetCountdownText = string.Format(
                    CultureInfo.CurrentCulture,
                    _localizationService.GetString("SelfControlLockEmergencyPendingFormat"),
                    hours,
                    minutes);
            }
        }
        else
        {
            EmergencyResetCountdownText = string.Empty;
        }
    }

    private Task<(bool Confirmed, SelfControlLockMode Mode, string? KeyFileContent)> RunActivateWizardAsync(CancellationToken ct)
    {
        if (PromptActivateLockAsync is not null)
        {
            return PromptActivateLockAsync(ct);
        }

        if (_contentDialogService is not null)
        {
            return SelfControlKeyDialogHelper.ShowActivateLockWizardAsync(_contentDialogService, _localizationService, ct);
        }

        return Task.FromResult((false, SelfControlLockMode.Off, (string?)null));
    }

    private Task<(bool Confirmed, string? KeyFileContent)> RunKeyFilePromptAsync(string headerKey, string message, CancellationToken ct)
    {
        if (PromptKeyFileAsync is not null)
        {
            return PromptKeyFileAsync(headerKey, message, ct);
        }

        if (_contentDialogService is not null)
        {
            return SelfControlKeyDialogHelper.ShowKeyFileAuthorizationDialogAsync(_contentDialogService, _localizationService, headerKey, message, ct);
        }

        return Task.FromResult((false, (string?)null));
    }

    private Task<(bool Confirmed, string? KeyFileContent)> RunCreateAndVerifyNewKeyAsync(CancellationToken ct)
    {
        if (PromptCreateAndVerifyNewKeyAsync is not null)
        {
            return PromptCreateAndVerifyNewKeyAsync(ct);
        }

        if (_contentDialogService is not null)
        {
            return SelfControlKeyDialogHelper.ShowCreateAndVerifyNewKeyDialogAsync(_contentDialogService, _localizationService, ct);
        }

        return Task.FromResult((false, (string?)null));
    }

    [RelayCommand]
    private async Task ActivateSelfControlLockAsync(CancellationToken cancellationToken)
    {
        var (confirmed, mode, keyContent) = await RunActivateWizardAsync(cancellationToken).ConfigureAwait(true);
        if (!confirmed || mode == SelfControlLockMode.Off)
        {
            return;
        }

        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        SelfControlLockActionMessage = string.Empty;
        try
        {
            var result = await _ipcClient.EnableSelfControlLockAsync(mode, keyContent, cancellationToken).ConfigureAwait(true);
            if (result.Success)
            {
                InvalidateDependentCaches();
                await LoadGuardianStatusCoreAsync(cancellationToken).ConfigureAwait(true);
                SelfControlLockActionMessage = SelfControlLockStatusSummary;
                _snackbarService?.Show(
                    _localizationService.GetString("SelfControlLockTitle"),
                    SelfControlLockActionMessage,
                    ControlAppearance.Success,
                    new SymbolIcon(SymbolRegular.CheckmarkCircle24),
                    TimeSpan.FromSeconds(3));
            }
            else
            {
                SelfControlLockActionMessage = result.ErrorMessage ?? _localizationService.GetString("KeyFileInvalidError");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            SelfControlLockActionMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
            ReleaseOperationLockSafely();
        }
    }

    [RelayCommand]
    private async Task DisableSelfControlLockAsync(CancellationToken cancellationToken)
    {
        var (confirmed, keyContent) = await RunKeyFilePromptAsync(
            "BtnDisableSelfControlLock",
            _localizationService.GetString("KeyFileRequiredForChangeMessage"),
            cancellationToken).ConfigureAwait(true);
        if (!confirmed || string.IsNullOrWhiteSpace(keyContent))
        {
            return;
        }

        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        SelfControlLockActionMessage = string.Empty;
        try
        {
            var result = await _ipcClient.DisableOrRotateSelfControlLockAsync(
                keyContent,
                SelfControlLockMode.Off,
                null,
                cancellationToken).ConfigureAwait(true);

            if (result.Success)
            {
                InvalidateDependentCaches();
                await LoadGuardianStatusCoreAsync(cancellationToken).ConfigureAwait(true);
                SelfControlLockActionMessage = _localizationService.GetString("SelfControlLockOffStatus");
            }
            else
            {
                SelfControlLockActionMessage = MapLockErrorMessage(result.Status, result.ErrorMessage);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            SelfControlLockActionMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
            ReleaseOperationLockSafely();
        }
    }

    [RelayCommand]
    private async Task RotateSelfControlKeyAsync(CancellationToken cancellationToken)
    {
        var (oldConfirmed, oldKeyContent) = await RunKeyFilePromptAsync(
            "BtnRotateSelfControlKey",
            _localizationService.GetString("KeyFileRequiredForChangeMessage"),
            cancellationToken).ConfigureAwait(true);
        if (!oldConfirmed || string.IsNullOrWhiteSpace(oldKeyContent))
        {
            return;
        }

        var (newConfirmed, newKeyContent) = await RunCreateAndVerifyNewKeyAsync(cancellationToken).ConfigureAwait(true);
        if (!newConfirmed || string.IsNullOrWhiteSpace(newKeyContent))
        {
            return;
        }

        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        SelfControlLockActionMessage = string.Empty;
        try
        {
            var result = await _ipcClient.DisableOrRotateSelfControlLockAsync(
                oldKeyContent,
                SelfControlLockMode.KeyFile,
                newKeyContent,
                cancellationToken).ConfigureAwait(true);

            if (result.Success)
            {
                InvalidateDependentCaches();
                await LoadGuardianStatusCoreAsync(cancellationToken).ConfigureAwait(true);
                SelfControlLockActionMessage = _localizationService.GetString("SelfControlLockKeyFileStatus");
            }
            else
            {
                SelfControlLockActionMessage = MapLockErrorMessage(result.Status, result.ErrorMessage);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            SelfControlLockActionMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
            ReleaseOperationLockSafely();
        }
    }

    [RelayCommand]
    private async Task RequestEmergencyResetAsync(CancellationToken cancellationToken)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        SelfControlLockActionMessage = string.Empty;
        try
        {
            var result = await _ipcClient.RequestEmergencyResetAsync("User requested 24-hour emergency reset from Settings", cancellationToken).ConfigureAwait(true);
            InvalidateDependentCaches();
            await LoadGuardianStatusCoreAsync(cancellationToken).ConfigureAwait(true);
            if (!result.Success)
            {
                SelfControlLockActionMessage = result.ErrorMessage ?? _localizationService.GetString("StatusServiceOffline");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            SelfControlLockActionMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
            ReleaseOperationLockSafely();
        }
    }

    [RelayCommand]
    private async Task CancelEmergencyResetAsync(CancellationToken cancellationToken)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        SelfControlLockActionMessage = string.Empty;
        try
        {
            await _ipcClient.CancelEmergencyResetAsync(cancellationToken).ConfigureAwait(true);
            InvalidateDependentCaches();
            await LoadGuardianStatusCoreAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            SelfControlLockActionMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
            ReleaseOperationLockSafely();
        }
    }

    [RelayCommand]
    private async Task CompleteEmergencyResetOffAsync(CancellationToken cancellationToken)
    {
        await CompleteEmergencyResetCoreAsync(SelfControlLockMode.Off, null, cancellationToken).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task CompleteEmergencyResetNewKeyAsync(CancellationToken cancellationToken)
    {
        var (confirmed, newKeyContent) = await RunCreateAndVerifyNewKeyAsync(cancellationToken).ConfigureAwait(true);
        if (!confirmed || string.IsNullOrWhiteSpace(newKeyContent))
        {
            return;
        }

        await CompleteEmergencyResetCoreAsync(SelfControlLockMode.KeyFile, newKeyContent, cancellationToken).ConfigureAwait(true);
    }

    private async Task CompleteEmergencyResetCoreAsync(
        SelfControlLockMode nextMode,
        string? newKeyContent,
        CancellationToken cancellationToken)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        SelfControlLockActionMessage = string.Empty;
        try
        {
            var result = await _ipcClient.CompleteEmergencyResetAsync(nextMode, newKeyContent, cancellationToken).ConfigureAwait(true);
            if (result.Success)
            {
                InvalidateDependentCaches();
                await LoadGuardianStatusCoreAsync(cancellationToken).ConfigureAwait(true);
                SelfControlLockActionMessage = SelfControlLockStatusSummary;
            }
            else
            {
                SelfControlLockActionMessage = MapLockErrorMessage(result.Status, result.ErrorMessage);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            SelfControlLockActionMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
            ReleaseOperationLockSafely();
        }
    }

    private string MapLockErrorMessage(string? status, string? fallback)
    {
        return status switch
        {
            "InvalidKeyFile" => _localizationService.GetString("KeyFileInvalidError"),
            "ServiceOffline" => _localizationService.GetString("StatusServiceOffline"),
            "ClockTamperDetected" => _localizationService.GetString("ClockTamperWarning"),
            _ => fallback ?? _localizationService.GetString("KeyFileInvalidError")
        };
    }

    [RelayCommand]
    private async Task ExportDiagnosticsAsync(CancellationToken cancellationToken)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        DiagnosticsExportStatus = string.Empty;
        try
        {
            var desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var result = await _ipcClient.ExportDiagnosticsAsync(desktopDir, cancellationToken).ConfigureAwait(true);

            DiagnosticsExportStatus = result.Success && !string.IsNullOrWhiteSpace(result.ZipFilePath)
                ? string.Format(CultureInfo.CurrentCulture, _localizationService.GetString("DiagnosticsExportedFormat"), Path.GetFullPath(result.ZipFilePath))
                : result.ErrorMessage ?? _localizationService.GetString("DiagnosticsExportFailed");

            if (result.Success)
            {
                _snackbarService?.Show(
                    _localizationService.GetString("DiagnosticsExportTitle"),
                    DiagnosticsExportStatus,
                    ControlAppearance.Success,
                    new SymbolIcon(SymbolRegular.CheckmarkCircle24),
                    TimeSpan.FromSeconds(4));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            DiagnosticsExportStatus = ex.Message;
        }
        finally
        {
            IsBusy = false;
            ReleaseOperationLockSafely();
        }
    }

    [RelayCommand]
    private async Task SafePauseProtectionAsync(CancellationToken cancellationToken)
    {
        if (IsKeylessMode)
        {
            PauseStatusMessage = _localizationService.GetString("KeylessModeWeakeningBlockedMessage");
            return;
        }

        string? keyContent = null;
        if (IsKeyFileMode)
        {
            var (confirmed, selected) = await RunKeyFilePromptAsync(
                "SafePauseTitle",
                _localizationService.GetString("KeyFileRequiredForChangeMessage"),
                cancellationToken).ConfigureAwait(true);
            if (!confirmed || string.IsNullOrWhiteSpace(selected))
            {
                return;
            }

            keyContent = selected;
        }

        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        PauseStatusMessage = string.Empty;
        try
        {
            var unlock = await _ipcClient.RequestUnlockTokenAsync(keyContent, "Authorized Safe Pause from Hisn Settings", cancellationToken).ConfigureAwait(true);

            if (unlock.Success && unlock.Token is not null)
            {
                var rollbackResults = await _ipcClient.RequestEmergencyRollbackAsync("Authorized Safe Pause", unlock.Token, cancellationToken).ConfigureAwait(true);
                var failed = rollbackResults.FirstOrDefault(r => !r.Success);
                PauseStatusMessage = failed is null
                    ? _localizationService.GetString("SafePauseSucceeded")
                    : failed.ErrorMessage ?? _localizationService.GetString("SafePauseFailed");
                if (failed is null)
                {
                    InvalidateDependentCaches();
                    _snackbarService?.Show(
                        _localizationService.GetString("SafePauseTitle"),
                        PauseStatusMessage,
                        ControlAppearance.Success,
                        new SymbolIcon(SymbolRegular.CheckmarkCircle24),
                        TimeSpan.FromSeconds(3));
                }
            }
            else
            {
                PauseStatusMessage = MapLockErrorMessage(unlock.Status, unlock.ErrorMessage);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            PauseStatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
            _operationLock.Release();
        }
    }

    [RelayCommand]
    private async Task RequestUninstallAsync(CancellationToken cancellationToken)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        UninstallActionError = string.Empty;
        try
        {
            _lastUninstallStatus = await _ipcClient
                .RequestUninstallAsync("User requested uninstall from Hisn Settings", null, cancellationToken)
                .ConfigureAwait(true);

            RenderUninstallStatus();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            UninstallActionError = ex.Message;
        }
        finally
        {
            IsBusy = false;
            _operationLock.Release();
        }
    }

    [RelayCommand]
    private async Task RequestUninstallWithKeyAsync(CancellationToken cancellationToken)
    {
        var (confirmed, keyContent) = await RunKeyFilePromptAsync(
            "BtnRequestUninstallWithKey24h",
            _localizationService.GetString("KeyFileRequiredForChangeMessage"),
            cancellationToken).ConfigureAwait(true);
        if (!confirmed || string.IsNullOrWhiteSpace(keyContent))
        {
            return;
        }

        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        UninstallActionError = string.Empty;
        try
        {
            _lastUninstallStatus = await _ipcClient
                .RequestUninstallAsync("User requested key-verified 24h uninstall from Hisn Settings", keyContent, cancellationToken)
                .ConfigureAwait(true);

            if (_lastUninstallStatus?.ErrorCode is "InvalidKeyFile" or "KeyLockedOut")
            {
                UninstallActionError = MapLockErrorMessage(_lastUninstallStatus.ErrorCode, _lastUninstallStatus.ErrorMessage);
            }

            RenderUninstallStatus();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            UninstallActionError = ex.Message;
        }
        finally
        {
            IsBusy = false;
            _operationLock.Release();
        }
    }

    [RelayCommand]
    private async Task CancelUninstallAsync(CancellationToken cancellationToken)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        try
        {
            _lastUninstallStatus = await _ipcClient
                .CancelUninstallAsync(cancellationToken)
                .ConfigureAwait(true);
            RenderUninstallStatus();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            UninstallActionError = ex.Message;
        }
        finally
        {
            IsBusy = false;
            _operationLock.Release();
        }
    }

    private void ReleaseOperationLockSafely()
    {
        if (_isDisposed)
        {
            return;
        }

        try
        {
            _operationLock.Release();
        }
        catch (ObjectDisposedException)
        {
            // ViewModel disposed while an async operation was unwinding
        }
    }

    public void Dispose()
    {
        _isDisposed = true;
        StopUpdateProgressTimer();
        _operationLock.Dispose();
    }

    private void RenderUninstallStatus()
    {
        if (_lastUninstallStatus is not { } status)
        {
            HasPendingUninstall = false;
            IsUninstallReady = false;
            CanRequestUninstall = false;
            CanRequestUninstallWithKey = false;
            UninstallStatusMessage = _localizationService.GetString("StatusServiceOffline");
            return;
        }

        if (!status.HasPendingUninstall)
        {
            HasPendingUninstall = false;
            IsUninstallReady = false;
            CanRequestUninstall = true;
            CanRequestUninstallWithKey = IsKeyFileMode;
            UninstallStatusMessage = _localizationService.GetString("UninstallProtectionDesc");
            return;
        }

        HasPendingUninstall = true;
        CanRequestUninstall = false;
        CanRequestUninstallWithKey = IsKeyFileMode && status.RequiredDelayHours > 24;

        if (status.ClockTamperDetected)
        {
            IsUninstallReady = false;
            UninstallStatusMessage = _localizationService.GetString("ClockTamperWarning");
            return;
        }

        if (status.IsReadyToUninstall)
        {
            IsUninstallReady = true;
            UninstallStatusMessage = _localizationService.GetString("UninstallReadyMessage");
            return;
        }

        IsUninstallReady = false;
        var totalMinutes = (long)Math.Ceiling(status.RemainingSeconds / 60.0);
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;
        var formatKey = status.RequiredDelayHours <= 24
            ? "UninstallTier24hRemainingFormat"
            : "UninstallTier48hRemainingFormat";
        UninstallStatusMessage = string.Format(
            CultureInfo.CurrentCulture,
            _localizationService.GetString(formatKey),
            hours,
            minutes);
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync(CancellationToken cancellationToken)
    {
        if (IsCheckingForUpdates || IsApplyingUpdate)
        {
            return;
        }

        IsCheckingForUpdates = true;
        UpdateStatusMessage = _localizationService.GetString("UpdateChecking");
        try
        {
            _lastUpdateStatus = await _ipcClient.CheckForUpdatesAsync(cancellationToken).ConfigureAwait(true);
            RenderUpdateStatus();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            UpdateStatusMessage = ex.Message;
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    [RelayCommand]
    private async Task InstallLocalUpdatePackageAsync(CancellationToken cancellationToken)
    {
        if (IsApplyingUpdate || IsCheckingForUpdates)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Filter = _localizationService.GetString("UpdateFileDialogFilter"),
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return;
        }

        IsApplyingUpdate = true;
        UpdateStatusMessage = _localizationService.GetString("UpdateApplying");
        try
        {
            var result = await _ipcClient.ApplyLocalUpdateAsync(dialog.FileName, cancellationToken).ConfigureAwait(true);
            if (result is { Success: true })
            {
                UpdateStatusMessage = result.RestartInitiated
                    ? _localizationService.GetString("UpdateAppliedRestarting")
                    : (string.IsNullOrWhiteSpace(result.Message)
                        ? _localizationService.GetString("UpdateAppliedRestarting")
                        : result.Message);
            }
            else
            {
                UpdateStatusMessage = result?.Message ?? _localizationService.GetString("UpdateApplyFailed");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            UpdateStatusMessage = ex.Message;
        }
        finally
        {
            IsApplyingUpdate = false;
        }
    }

    [RelayCommand]
    private async Task DownloadAndApplyUpdateAsync(CancellationToken cancellationToken)
    {
        if (IsApplyingUpdate || IsCheckingForUpdates || IsCloudDownloadInProgress)
        {
            return;
        }

        IsApplyingUpdate = true;
        IsCloudDownloadInProgress = true;
        HasAvailableCloudUpdate = false;
        DownloadProgressPercent = 0;
        UpdateStageText = _localizationService.GetString("UpdateStageChecking");
        UpdateStatusMessage = UpdateStageText;
        StartUpdateProgressTimer();

        try
        {
            var result = await _ipcClient.DownloadAndApplyUpdateAsync(cancellationToken).ConfigureAwait(true);
            _lastUpdateStatus = await _ipcClient.GetUpdateStatusAsync(cancellationToken).ConfigureAwait(true);
            RenderUpdateStatus();

            if (result is { Success: true })
            {
                UpdateStatusMessage = result.RestartInitiated
                    ? _localizationService.GetString("UpdateAppliedRestarting")
                    : (string.IsNullOrWhiteSpace(result.Message)
                        ? _localizationService.GetString("UpdateAppliedRestarting")
                        : result.Message);
            }
            else if (result is not null)
            {
                UpdateStatusMessage = string.IsNullOrWhiteSpace(result.Message)
                    ? _localizationService.GetString("UpdateApplyFailed")
                    : result.Message;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            UpdateStatusMessage = ex.Message;
        }
        finally
        {
            IsApplyingUpdate = false;
            if (_lastUpdateStatus?.IsUpdateInProgress != true)
            {
                StopUpdateProgressTimer();
                IsCloudDownloadInProgress = false;
            }
        }
    }

    public void StopUpdateProgressTimer()
    {
        if (_updateProgressTimer is not null)
        {
            _updateProgressTimer.Stop();
            _updateProgressTimer.Tick -= OnUpdateProgressTimerTick;
            _updateProgressTimer = null;
        }
    }

    private void StartUpdateProgressTimer()
    {
        if (_isDisposed)
        {
            return;
        }

        if (_updateProgressTimer is not null)
        {
            if (!_updateProgressTimer.IsEnabled)
            {
                _updateProgressTimer.Start();
            }
            return;
        }

        _updateProgressTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _updateProgressTimer.Tick += OnUpdateProgressTimerTick;
        _updateProgressTimer.Start();
    }

    private async void OnUpdateProgressTimerTick(object? sender, EventArgs e)
    {
        if (_isDisposed || _isRefreshingUpdateStatus)
        {
            return;
        }

        _isRefreshingUpdateStatus = true;
        try
        {
            _lastUpdateStatus = await _ipcClient.GetUpdateStatusAsync(CancellationToken.None).ConfigureAwait(true);
            if (_isDisposed)
            {
                return;
            }

            RenderUpdateStatus();
        }
        catch
        {
            // Keep UI responsive; ignore transient IPC errors during progress refresh.
        }
        finally
        {
            _isRefreshingUpdateStatus = false;
        }
    }

    private void RenderUpdateStatus()
    {
        if (_lastUpdateStatus is not { } status)
        {
            IsUpdateAvailable = false;
            HasAvailableCloudUpdate = false;
            IsCloudDownloadInProgress = false;
            DownloadProgressPercent = 0;
            UpdateStageText = string.Empty;
            AvailableUpdateVersion = null;
            UpdateStatusMessage = _localizationService.GetString("StatusServiceOffline");
            StopUpdateProgressTimer();
            return;
        }

        if (!string.IsNullOrWhiteSpace(status.CurrentVersion))
        {
            CurrentAppVersion = status.CurrentVersion;
        }

        DownloadProgressPercent = Math.Clamp(status.DownloadProgressPercent, 0, 100);
        IsCloudDownloadInProgress = status.IsUpdateInProgress;
        HasAvailableCloudUpdate = !string.IsNullOrWhiteSpace(status.AvailableVersion) && !status.IsUpdateInProgress;
        UpdateStageText = status.Stage switch
        {
            "Checking" => _localizationService.GetString("UpdateStageChecking"),
            "Downloading" => string.Format(
                CultureInfo.CurrentCulture,
                _localizationService.GetString("UpdateStageDownloading"),
                DownloadProgressPercent),
            "Verifying" => _localizationService.GetString("UpdateStageVerifying"),
            "Applying" => _localizationService.GetString("UpdateStageApplying"),
            "Failed" => string.IsNullOrWhiteSpace(status.LastError)
                ? _localizationService.GetString("UpdateApplyFailed")
                : status.LastError,
            _ => string.Empty
        };

        if (status.IsUpdateInProgress)
        {
            IsUpdateAvailable = false;
            AvailableUpdateVersion = status.AvailableVersion;
            UpdateStatusMessage = string.IsNullOrWhiteSpace(UpdateStageText)
                ? _localizationService.GetString("UpdateApplying")
                : UpdateStageText;
            StartUpdateProgressTimer();
            return;
        }

        StopUpdateProgressTimer();

        if (!string.IsNullOrWhiteSpace(status.LastError))
        {
            IsUpdateAvailable = false;
            AvailableUpdateVersion = null;
            UpdateStatusMessage = status.LastError;
            return;
        }

        if (!string.IsNullOrWhiteSpace(status.AvailableVersion))
        {
            IsUpdateAvailable = true;
            AvailableUpdateVersion = status.AvailableVersion;
            var baseMessage = string.Format(
                CultureInfo.CurrentCulture,
                _localizationService.GetString("UpdateAvailableFormat"),
                status.AvailableVersion);
            UpdateStatusMessage = string.IsNullOrWhiteSpace(status.ReleaseNotes)
                ? baseMessage
                : $"{baseMessage}\n{status.ReleaseNotes}";
            return;
        }

        IsUpdateAvailable = false;
        AvailableUpdateVersion = null;
        UpdateStatusMessage = status.IsCloudConfigured
            ? _localizationService.GetString("UpdateCloudReady")
            : _localizationService.GetString("UpdateCloudNotConfigured");
    }

    [RelayCommand]
    private void SetArabic()
    {
        _localizationService.ApplyLanguage(SupportedLanguage.Arabic);
        CurrentLanguageName = "العربية (Arabic)";
        OnPropertyChanged(nameof(IsArabicSelected));
        OnPropertyChanged(nameof(IsEnglishSelected));
    }

    [RelayCommand]
    private void SetEnglish()
    {
        _localizationService.ApplyLanguage(SupportedLanguage.English);
        CurrentLanguageName = "English";
        OnPropertyChanged(nameof(IsArabicSelected));
        OnPropertyChanged(nameof(IsEnglishSelected));
    }

    [RelayCommand]
    private async Task ExportPolicyAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        PolicyBackupStatus = string.Empty;
        try
        {
            var snapshot = await _ipcClient.GetProtectionSnapshotAsync(cancellationToken).ConfigureAwait(true);
            if (snapshot?.ActivePolicy is null)
            {
                PolicyBackupStatus = _localizationService.GetString("StatusServiceOffline");
                return;
            }

            var dialog = new SaveFileDialog
            {
                Title = _localizationService.GetString("PolicyExportButton"),
                Filter = "Hisn Policy Backup (*.hisnpolicy.json)|*.hisnpolicy.json|JSON (*.json)|*.json",
                DefaultExt = ".hisnpolicy.json",
                FileName = $"hisn-policy-{DateTime.Now:yyyyMMdd}.hisnpolicy.json"
            };

            if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
            {
                return;
            }

            var json = PolicyBackupSerializer.Serialize(snapshot.ActivePolicy);
            await File.WriteAllTextAsync(dialog.FileName, json, cancellationToken).ConfigureAwait(true);
            PolicyBackupStatus = _localizationService.GetString("PolicyExportSuccess");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            PolicyBackupStatus = ex.Message;
        }
        finally
        {
            IsBusy = false;
            _operationLock.Release();
        }
    }

    [RelayCommand]
    private async Task ImportPolicyAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        PolicyBackupStatus = string.Empty;
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = _localizationService.GetString("PolicyImportButton"),
                Filter = "Hisn Policy Backup (*.hisnpolicy.json;*.json)|*.hisnpolicy.json;*.json",
                Multiselect = false
            };

            if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
            {
                return;
            }

            var fileInfo = new FileInfo(dialog.FileName);
            if (!fileInfo.Exists || fileInfo.Length > PolicyBackupSerializer.MaxBackupSizeBytes)
            {
                PolicyBackupStatus = _localizationService.GetString("PolicyImportInvalid");
                return;
            }

            var json = await File.ReadAllTextAsync(dialog.FileName, cancellationToken).ConfigureAwait(true);
            if (!PolicyBackupSerializer.TryDeserialize(json, out var importedPolicy, out _) || importedPolicy is null)
            {
                PolicyBackupStatus = _localizationService.GetString("PolicyImportInvalid");
                return;
            }

            var snapshot = await _ipcClient.GetProtectionSnapshotAsync(cancellationToken).ConfigureAwait(true);
            if (snapshot?.ActivePolicy is null)
            {
                PolicyBackupStatus = _localizationService.GetString("StatusServiceOffline");
                return;
            }

            var nextPolicy = importedPolicy with
            {
                Version = snapshot.ActivePolicy.Version + 1,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };

            var results = await _ipcClient.RequestPolicyUpdateAsync(nextPolicy, token: null, cancellationToken).ConfigureAwait(true);
            var firstFailure = results.FirstOrDefault(static r => !r.Success);
            if (firstFailure is null && results.Count > 0)
            {
                _selfControlViewModel?.InvalidateCache();
                PolicyBackupStatus = _localizationService.GetString("PolicyImportSuccess");
                return;
            }

            if (firstFailure is not null &&
                string.Equals(firstFailure.ErrorCode, "TransitionTokenRequired", StringComparison.Ordinal))
            {
                var guardianStatus = await _ipcClient.GetGuardianStatusAsync(cancellationToken).ConfigureAwait(true);
                if (guardianStatus is null)
                {
                    PolicyBackupStatus = _localizationService.GetString("StatusServiceOffline");
                    return;
                }

                if (guardianStatus.LockMode == SelfControlLockMode.Off)
                {
                    var unlock = await _ipcClient.RequestUnlockTokenAsync(null, "Policy backup import from UI", cancellationToken).ConfigureAwait(true);
                    if (unlock.Success && unlock.Token is not null)
                    {
                        var authResults = await _ipcClient.RequestPolicyUpdateAsync(nextPolicy, unlock.Token, cancellationToken).ConfigureAwait(true);
                        if (authResults.All(static r => r.Success) && authResults.Count > 0)
                        {
                            _selfControlViewModel?.InvalidateCache();
                            PolicyBackupStatus = _localizationService.GetString("PolicyImportSuccess");
                            return;
                        }
                    }
                }
                else if (guardianStatus.LockMode == SelfControlLockMode.KeylessEmergencyOnly)
                {
                    PolicyBackupStatus = _localizationService.GetString("KeylessModeWeakeningBlockedMessage");
                    return;
                }
                else if (PromptKeyFileAsync is { } promptKeyFileAsync)
                {
                    var message = _localizationService.GetString("KeyFileRequiredForChangeMessage");
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        IsBusy = false;
                        var (confirmed, keyContent) = await promptKeyFileAsync(
                            "GuardianAuthHeader",
                            message,
                            cancellationToken).ConfigureAwait(true);
                        if (!confirmed || string.IsNullOrWhiteSpace(keyContent))
                        {
                            return;
                        }

                        IsBusy = true;
                        var unlock = await _ipcClient.RequestUnlockTokenAsync(
                            keyContent,
                            "Authorized policy backup import from UI",
                            cancellationToken).ConfigureAwait(true);

                        if (unlock.Success && unlock.Token is not null)
                        {
                            var authResults = await _ipcClient.RequestPolicyUpdateAsync(nextPolicy, unlock.Token, cancellationToken).ConfigureAwait(true);
                            if (authResults.All(static r => r.Success) && authResults.Count > 0)
                            {
                                _selfControlViewModel?.InvalidateCache();
                                PolicyBackupStatus = _localizationService.GetString("PolicyImportSuccess");
                                return;
                            }

                            PolicyBackupStatus = _localizationService.GetString("PolicySaveFailed");
                            return;
                        }

                        message = unlock.Status == "InvalidKeyFile"
                            ? _localizationService.GetString("KeyFileInvalidError")
                            : unlock.ErrorMessage ?? _localizationService.GetString("PolicySaveFailed");
                    }
                }
                else
                {
                    PolicyBackupStatus = _localizationService.GetString("KeyFileRequiredForChangeMessage");
                    return;
                }
            }

            PolicyBackupStatus = string.IsNullOrWhiteSpace(firstFailure?.ErrorMessage)
                ? _localizationService.GetString("PolicySaveFailed")
                : firstFailure.ErrorMessage;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            PolicyBackupStatus = ex.Message;
        }
        finally
        {
            IsBusy = false;
            _operationLock.Release();
        }
    }

    private static string ResolveUiVersion()
    {
        var attr = typeof(SettingsViewModel).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        if (!string.IsNullOrWhiteSpace(attr?.InformationalVersion))
        {
            var plusIdx = attr.InformationalVersion.IndexOf('+');
            return plusIdx > 0
                ? attr.InformationalVersion[..plusIdx]
                : attr.InformationalVersion;
        }

        return typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0-phase2-beta";
    }
}

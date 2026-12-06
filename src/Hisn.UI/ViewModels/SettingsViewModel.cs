using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hisn.Ipc.Contracts;
using Hisn.Ipc.Dtos;
using Hisn.UI.Services;
using Microsoft.Win32;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace Hisn.UI.ViewModels;

public sealed record CooldownOption(int Minutes, string Label);

public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly IIpcClient _ipcClient;
    private readonly LocalizationService _localizationService;
    private readonly Hisn.UI.Services.ThemeService? _themeService;
    private readonly ISnackbarService? _snackbarService;
    private readonly SemaphoreSlim _operationLock = new(1, 1);
    private GuardianStatusDto? _lastGuardianStatus;
    private UninstallStatusDto? _lastUninstallStatus;
    private UpdateStatusDto? _lastUpdateStatus;
    private DispatcherTimer? _updateProgressTimer;
    private bool _isRefreshingUpdateStatus;
    private bool _isDisposed;

    public event EventHandler? PinInputsCleared;

    [ObservableProperty]
    private string _currentLanguageName = "العربية (Arabic)";

    [ObservableProperty]
    private AppThemePreference _selectedTheme = AppThemePreference.System;

    public bool IsArabicSelected => _localizationService.CurrentLanguage == SupportedLanguage.Arabic;

    public bool IsEnglishSelected => _localizationService.CurrentLanguage == SupportedLanguage.English;

    [ObservableProperty]
    private string _version = ResolveUiVersion();

    // Guardian Lock & Cooldown
    [ObservableProperty]
    private bool _hasPin;

    [ObservableProperty]
    private int _selectedCooldownMinutes;

    [ObservableProperty]
    private string _newPinInput = string.Empty;

    [ObservableProperty]
    private string _currentPinInput = string.Empty;

    [ObservableProperty]
    private string _guardianStatusSummary = string.Empty;

    [ObservableProperty]
    private string _guardianActionMessage = string.Empty;

    [ObservableProperty]
    private bool _isGuardianLockUnprotected;

    // Diagnostics Export
    [ObservableProperty]
    private string _diagnosticsExportStatus = string.Empty;

    // Safe Pause
    [ObservableProperty]
    private string _pausePinInput = string.Empty;

    [ObservableProperty]
    private string _pauseStatusMessage = string.Empty;

    // 48-Hour Uninstall Protection
    [ObservableProperty]
    private bool _hasPendingUninstall;

    [ObservableProperty]
    private bool _isUninstallReady;

    [ObservableProperty]
    private bool _canRequestUninstall = true;

    [ObservableProperty]
    private string _uninstallStatusMessage = string.Empty;

    [ObservableProperty]
    private string _uninstallPinInput = string.Empty;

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

    public ObservableCollection<CooldownOption> CooldownOptions { get; } = [];

    public SettingsViewModel(
        IIpcClient ipcClient,
        LocalizationService localizationService,
        Hisn.UI.Services.ThemeService? themeService = null,
        ISnackbarService? snackbarService = null)
    {
        _ipcClient = ipcClient ?? throw new ArgumentNullException(nameof(ipcClient));
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        _themeService = themeService;
        _snackbarService = snackbarService;
        if (_themeService is not null)
        {
            _selectedTheme = _themeService.CurrentTheme;
        }

        RebuildCooldownOptions();
        _localizationService.LanguageChanged += (_, _) =>
        {
            RebuildCooldownOptions();
            RenderGuardianStatusSummary();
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

    private void RebuildCooldownOptions()
    {
        var current = SelectedCooldownMinutes;
        CooldownOptions.Clear();
        CooldownOptions.Add(new(0, _localizationService.GetString("CooldownOption0")));
        CooldownOptions.Add(new(15, _localizationService.GetString("CooldownOption15")));
        CooldownOptions.Add(new(60, _localizationService.GetString("CooldownOption60")));
        CooldownOptions.Add(new(1440, _localizationService.GetString("CooldownOption1440")));
        SelectedCooldownMinutes = current;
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
            RenderGuardianStatusSummary();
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
            HasPin = status.HasPin;
            SelectedCooldownMinutes = status.CooldownMinutes;
        }

        RenderGuardianStatusSummary();
        RenderUninstallStatus();
        RenderUpdateStatus();
    }

    private void RenderGuardianStatusSummary()
    {
        if (_lastGuardianStatus is not { } status)
        {
            IsGuardianLockUnprotected = false;
            GuardianStatusSummary = _localizationService.GetString("StatusServiceOffline");
            return;
        }

        IsGuardianLockUnprotected = !status.HasPin && status.CooldownMinutes == 0;

        var parts = new List<string>
        {
            status.HasPin
                ? _localizationService.GetString("GuardianPinConfigured")
                : _localizationService.GetString("GuardianPinNotSet"),
            string.Format(CultureInfo.CurrentCulture, _localizationService.GetString("GuardianCooldownStatusFormat"), status.CooldownMinutes)
        };

        if (status.HasPendingUnlock)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture, _localizationService.GetString("CooldownRemainingFormat"), status.RemainingSeconds));
        }

        if (status.ClockTamperDetected)
        {
            parts.Add(_localizationService.GetString("ClockTamperWarning"));
        }

        GuardianStatusSummary = string.Join(" — ", parts);
    }

    [RelayCommand]
    private async Task SaveGuardianLockAsync(CancellationToken cancellationToken)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        GuardianActionMessage = string.Empty;
        try
        {
            var newPin = string.IsNullOrWhiteSpace(NewPinInput) ? null : NewPinInput.Trim();
            var currentPin = string.IsNullOrWhiteSpace(CurrentPinInput) ? null : CurrentPinInput.Trim();

            var result = await _ipcClient.SetGuardianLockAsync(
                newPin,
                SelectedCooldownMinutes,
                currentPin,
                transitionToken: null,
                cancellationToken).ConfigureAwait(true);

            if (!result.Success && string.Equals(result.Status, "TransitionTokenRequired", StringComparison.Ordinal))
            {
                var unlock = await _ipcClient.RequestUnlockTokenAsync(
                    currentPin,
                    "Modify cooldown-only Guardian Lock",
                    cancellationToken).ConfigureAwait(true);

                if (unlock.Success && unlock.Token is not null)
                {
                    result = await _ipcClient.SetGuardianLockAsync(
                        newPin,
                        SelectedCooldownMinutes,
                        currentPin,
                        unlock.Token,
                        cancellationToken).ConfigureAwait(true);
                }
                else if (unlock.Status is "CooldownStarted" or "CooldownPending")
                {
                    GuardianActionMessage = string.Format(
                        CultureInfo.CurrentCulture,
                        _localizationService.GetString("CooldownRemainingFormat"),
                        unlock.RemainingSeconds);
                    await LoadGuardianStatusCoreAsync(cancellationToken).ConfigureAwait(true);
                    return;
                }
            }

            if (result.Success)
            {
                GuardianActionMessage = _localizationService.GetString("GuardianLockSaved");
                NewPinInput = string.Empty;
                CurrentPinInput = string.Empty;
                PinInputsCleared?.Invoke(this, EventArgs.Empty);
                await LoadGuardianStatusCoreAsync(cancellationToken).ConfigureAwait(true);
                _snackbarService?.Show(
                    _localizationService.GetString("GuardianLockTitle"),
                    GuardianActionMessage,
                    ControlAppearance.Success,
                    new SymbolIcon(SymbolRegular.CheckmarkCircle24),
                    TimeSpan.FromSeconds(3));
            }
            else if (string.Equals(result.Status, "ServiceOffline", StringComparison.Ordinal))
            {
                GuardianActionMessage = _localizationService.GetString("StatusServiceOffline");
            }
            else if (string.Equals(result.Status, "PinLockedOut", StringComparison.Ordinal))
            {
                GuardianActionMessage = result.ErrorMessage ?? _localizationService.GetString("GuardianLockRejected");
            }
            else if (string.Equals(result.Status, "TransitionTokenRequired", StringComparison.Ordinal))
            {
                GuardianActionMessage = _localizationService.GetString("GuardianLockCooldownTokenRequired");
            }
            else
            {
                GuardianActionMessage = _localizationService.GetString("GuardianLockRejected");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            GuardianActionMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
            _operationLock.Release();
        }
    }

    [RelayCommand]
    private async Task ExportDiagnosticsAsync(CancellationToken cancellationToken)
    {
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
        }
    }

    [RelayCommand]
    private async Task SafePauseProtectionAsync(CancellationToken cancellationToken)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        PauseStatusMessage = string.Empty;
        try
        {
            var pin = string.IsNullOrWhiteSpace(PausePinInput) ? null : PausePinInput.Trim();
            var unlock = await _ipcClient.RequestUnlockTokenAsync(pin, "Authorized Safe Pause from Hisn Settings", cancellationToken).ConfigureAwait(true);
            PausePinInput = string.Empty;
            PinInputsCleared?.Invoke(this, EventArgs.Empty);

            if (unlock.Success && unlock.Token is not null)
            {
                var rollbackResults = await _ipcClient.RequestEmergencyRollbackAsync("Authorized Safe Pause", unlock.Token, cancellationToken).ConfigureAwait(true);
                var failed = rollbackResults.FirstOrDefault(r => !r.Success);
                PauseStatusMessage = failed is null
                    ? _localizationService.GetString("SafePauseSucceeded")
                    : failed.ErrorMessage ?? _localizationService.GetString("SafePauseFailed");
                if (failed is null)
                {
                    _snackbarService?.Show(
                        _localizationService.GetString("SafePauseTitle"),
                        PauseStatusMessage,
                        ControlAppearance.Success,
                        new SymbolIcon(SymbolRegular.CheckmarkCircle24),
                        TimeSpan.FromSeconds(3));
                }
            }
            else if (unlock.Status is "CooldownStarted" or "CooldownPending")
            {
                PauseStatusMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    _localizationService.GetString("CooldownRemainingFormat"),
                    unlock.RemainingSeconds);
                await LoadGuardianStatusCoreAsync(cancellationToken).ConfigureAwait(true);
            }
            else
            {
                PauseStatusMessage = unlock.ErrorMessage ?? _localizationService.GetString("SafePauseFailed");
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
            var pin = string.IsNullOrWhiteSpace(UninstallPinInput) ? null : UninstallPinInput.Trim();
            _lastUninstallStatus = await _ipcClient
                .RequestUninstallAsync("User requested uninstall from Hisn Settings", pin, cancellationToken)
                .ConfigureAwait(true);
            UninstallPinInput = string.Empty;
            PinInputsCleared?.Invoke(this, EventArgs.Empty);

            if (_lastUninstallStatus?.ErrorCode is "InvalidPin" or "PinLockedOut")
            {
                UninstallActionError = _lastUninstallStatus.ErrorCode == "PinLockedOut"
                    ? _localizationService.GetString("UninstallPinLockedOut")
                    : _localizationService.GetString("UninstallPinRejected");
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
            UninstallStatusMessage = _localizationService.GetString("StatusServiceOffline");
            return;
        }

        if (!status.HasPendingUninstall)
        {
            HasPendingUninstall = false;
            IsUninstallReady = false;
            CanRequestUninstall = true;
            UninstallStatusMessage = _localizationService.GetString("UninstallProtectionDesc");
            return;
        }

        HasPendingUninstall = true;
        CanRequestUninstall = false;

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
        UninstallStatusMessage = string.Format(
            CultureInfo.CurrentCulture,
            _localizationService.GetString("UninstallRemainingFormat"),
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

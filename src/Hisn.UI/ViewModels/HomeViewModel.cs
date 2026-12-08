using System.Globalization;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hisn.Core.Models;
using Hisn.Ipc.Contracts;
using Hisn.Ipc.Dtos;
using Hisn.UI.Collections;
using Hisn.UI.Services;
using Wpf.Ui.Controls;

namespace Hisn.UI.ViewModels;

public sealed record ShieldStatusItem(
    string ShieldName,
    string StateText,
    string Details,
    string StateTone,
    string FriendlyName,
    string FriendlyDetails);

public sealed partial class HomeViewModel : ObservableObject, IDisposable
{
    private readonly IIpcClient _ipcClient;
    private readonly LocalizationService _localizationService;
    private ProtectionSnapshotDto? _lastSnapshot;
    private UpdateStatusDto? _lastUpdateStatus;
    private bool _hasAttemptedLoad;
    private const long CacheValidityMilliseconds = 15_000;
    private const long UpdateCheckCooldownMilliseconds = 15 * 60 * 1000L;
    private long _lastLoadedTimestampMs = -1;
    private long _lastUpdateCheckTimestampMs = -1;
    private int _refreshVersion;
    private DispatcherTimer? _updateProgressTimer;
    private DispatcherTimer? _calmFeedbackTimer;
    private bool _isRefreshingUpdateStatus;
    private int _consecutiveNullUpdateTicks;
    private bool _isDisposed;

    public void InvalidateCache() => _lastLoadedTimestampMs = -1;

    [ObservableProperty]
    private bool _isProtected;

    [ObservableProperty]
    private bool _isServiceOnline;

    [ObservableProperty]
    private string _providerDisplayName = "—";

    [ObservableProperty]
    private string _localDnsBadgeText = "—";

    [ObservableProperty]
    private string _protectionStatusText;

    [ObservableProperty]
    private string _statusBannerTone = "Warning";

    [ObservableProperty]
    private long _totalDnsQueries;

    [ObservableProperty]
    private long _blockedDnsQueries;

    [ObservableProperty]
    private string _activeShieldsSummary = "—";

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _selfControlLockBadgeText = string.Empty;

    [ObservableProperty]
    private string _selfControlLockBadgeTone = "Neutral";

    [ObservableProperty]
    private bool _showSelfControlLockBadge;

    [ObservableProperty]
    private double _blockedRatePercent;

    [ObservableProperty]
    private string _blockedRateText = "0%";

    [ObservableProperty]
    private string _activeShieldCountText = "0 / 0";

    [ObservableProperty]
    private SymbolRegular _statusHeroIcon = SymbolRegular.Shield24;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    private bool _isCheckingForUpdates;

    [ObservableProperty]
    private bool _hasAvailableUpdate;

    [ObservableProperty]
    private bool _isUpdateBannerOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateBannerTone))]
    private string _updateBannerSeverity = "Informational";

    public string UpdateBannerTone => UpdateBannerSeverity;

    [ObservableProperty]
    private string _updateBannerTitle = string.Empty;

    [ObservableProperty]
    private string _updateBannerMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseUpdateBanner))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallAvailableUpdateCommand))]
    private bool _isUpdateDownloadInProgress;

    public bool CanCloseUpdateBanner => !IsUpdateDownloadInProgress;

    [ObservableProperty]
    private int _updateDownloadProgressPercent;

    [ObservableProperty]
    private string _calmUpdateFeedbackMessage = string.Empty;

    public RangeObservableCollection<ShieldStatusItem> ShieldStatuses { get; } = [];

    public HomeViewModel(IIpcClient ipcClient, LocalizationService localizationService)
    {
        _ipcClient = ipcClient ?? throw new ArgumentNullException(nameof(ipcClient));
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        _protectionStatusText = _localizationService.GetString("StatusChecking");
        _localizationService.LanguageChanged += (_, _) =>
        {
            ApplySnapshotToUi();
            if (_lastUpdateStatus is not null)
            {
                RenderUpdateStatus(showIfUpToDate: false);
            }
        };
    }

    public Task RefreshStatusIfStaleAsync(CancellationToken cancellationToken = default)
    {
        if (_lastSnapshot is not null &&
            _lastLoadedTimestampMs >= 0 &&
            (Environment.TickCount64 - _lastLoadedTimestampMs) < CacheValidityMilliseconds)
        {
            return Task.CompletedTask;
        }

        return RefreshStatusAsync(cancellationToken);
    }

    [RelayCommand]
    private async Task RefreshStatusAsync(CancellationToken cancellationToken)
    {
        var version = Interlocked.Increment(ref _refreshVersion);
        IsBusy = true;
        try
        {
            var snapshot = await _ipcClient.GetProtectionSnapshotAsync(cancellationToken).ConfigureAwait(true);
            if (version != _refreshVersion)
            {
                return;
            }

            _lastSnapshot = snapshot;
            _hasAttemptedLoad = true;
            if (_lastSnapshot is not null)
            {
                _lastLoadedTimestampMs = Environment.TickCount64;
            }
            ApplySnapshotToUi();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // View navigated away or cancelled
        }
        catch (Exception)
        {
            if (version == _refreshVersion)
            {
                _lastSnapshot = null;
                _hasAttemptedLoad = true;
                ApplySnapshotToUi();
            }
        }
        finally
        {
            if (version == _refreshVersion)
            {
                IsBusy = false;
            }
        }
    }

    private void ApplySnapshotToUi()
    {
        if (!_hasAttemptedLoad)
        {
            ProtectionStatusText = _localizationService.GetString("StatusChecking");
            return;
        }

        if (_lastSnapshot is null)
        {
            ShieldStatuses.ReplaceAll([]);
            IsServiceOnline = false;
            IsProtected = false;
            StatusBannerTone = "Error";
            ProviderDisplayName = "—";
            LocalDnsBadgeText = "—";
            TotalDnsQueries = 0;
            BlockedDnsQueries = 0;
            BlockedRatePercent = 0;
            BlockedRateText = "0%";
            ActiveShieldCountText = "0 / 0";
            StatusHeroIcon = SymbolRegular.ShieldError24;
            ProtectionStatusText = _localizationService.GetString("StatusServiceOffline");
            ActiveShieldsSummary = _localizationService.GetString("ShieldsOfflineSummary");
            ShowSelfControlLockBadge = false;
            SelfControlLockBadgeText = string.Empty;
            SelfControlLockBadgeTone = "Neutral";
            return;
        }

        var snapshot = _lastSnapshot;
        IsServiceOnline = true;
        IsProtected = snapshot.IsOverallProtected;
        StatusBannerTone = snapshot.IsOverallProtected ? "Success" : "Warning";
        StatusHeroIcon = snapshot.IsOverallProtected ? SymbolRegular.ShieldCheckmark24 : SymbolRegular.ShieldError24;
        ProviderDisplayName = DnsEndpointConfig.Resolve(snapshot.ActiveProvider).DisplayName;
        LocalDnsBadgeText = snapshot.IsLocalDnsActive
            ? _localizationService.GetString("LocalDnsBadgeActive")
            : _localizationService.GetString("LocalDnsBadgeDirect");
        TotalDnsQueries = snapshot.TotalDnsQueries;
        BlockedDnsQueries = snapshot.BlockedDnsQueries;
        double rate = snapshot.TotalDnsQueries > 0
            ? Math.Clamp((double)snapshot.BlockedDnsQueries * 100.0 / snapshot.TotalDnsQueries, 0.0, 100.0)
            : 0.0;
        BlockedRatePercent = rate;
        BlockedRateText = $"{rate:0.#}%";
        var activeCount = snapshot.ShieldStatuses.Count(s => s.State == ShieldState.Active);
        var hasAnyProtection = activeCount > 0 || snapshot.ShieldStatuses.Any(s => s.State == ShieldState.Degraded);
        ActiveShieldCountText = $"{activeCount} / {snapshot.ShieldStatuses.Count}";
        ProtectionStatusText = snapshot.IsOverallProtected
            ? _localizationService.GetString("StatusProtected")
            : hasAnyProtection
                ? _localizationService.GetString("StatusPartiallyProtected")
                : _localizationService.GetString("StatusUnprotected");

        var mappedShields = new List<ShieldStatusItem>(snapshot.ShieldStatuses.Count);
        foreach (var s in snapshot.ShieldStatuses)
        {
            var (stateText, tone) = LocalizeShieldState(s.State);
            var friendlyName = LocalizeShieldName(s.ShieldName);
            var friendlyDetails = LocalizeShieldDetails(s.ShieldName, s.State);
            mappedShields.Add(new ShieldStatusItem(s.ShieldName, stateText, s.Details, tone, friendlyName, friendlyDetails));
        }

        ShieldStatuses.ReplaceAll(mappedShields);

        ActiveShieldsSummary = snapshot.IsOverallProtected
            ? _localizationService.GetString("HomeHeroProtectedSummary")
            : _localizationService.GetString("HomeHeroUnprotectedSummary");

        ShowSelfControlLockBadge = true;
        if (snapshot.HasPendingEmergencyReset)
        {
            SelfControlLockBadgeText = _localizationService.GetString("SelfControlLockHomeBadgeEmergency");
            SelfControlLockBadgeTone = "Warning";
        }
        else if (snapshot.SelfControlLockMode != SelfControlLockMode.Off)
        {
            SelfControlLockBadgeText = _localizationService.GetString("SelfControlLockHomeBadgeActive");
            SelfControlLockBadgeTone = "Success";
        }
        else
        {
            SelfControlLockBadgeText = _localizationService.GetString("SelfControlLockHomeBadgeOff");
            SelfControlLockBadgeTone = "Neutral";
        }
    }

    private string LocalizeShieldName(string rawName)
    {
        if (rawName.Contains("Dns", StringComparison.OrdinalIgnoreCase))
        {
            return _localizationService.GetString("ShieldNameDns");
        }

        if (rawName.Contains("AppFirewall", StringComparison.OrdinalIgnoreCase))
        {
            return _localizationService.GetString("ShieldNameAppFirewall");
        }

        if (rawName.Contains("ProcessGuard", StringComparison.OrdinalIgnoreCase))
        {
            return _localizationService.GetString("ShieldNameProcessGuard");
        }

        return rawName;
    }

    private string LocalizeShieldDetails(string rawName, ShieldState state) => state switch
    {
        ShieldState.Active when rawName.Contains("Dns", StringComparison.OrdinalIgnoreCase) =>
            _localizationService.GetString("ShieldDescDnsActive"),
        ShieldState.Active when rawName.Contains("AppFirewall", StringComparison.OrdinalIgnoreCase) =>
            _localizationService.GetString("ShieldDescAppFirewallActive"),
        ShieldState.Active when rawName.Contains("ProcessGuard", StringComparison.OrdinalIgnoreCase) =>
            _localizationService.GetString("ShieldDescProcessGuardActive"),
        ShieldState.Active => _localizationService.GetString("ShieldDescGenericActive"),
        ShieldState.Degraded => _localizationService.GetString("ShieldDescGenericDegraded"),
        ShieldState.Error => _localizationService.GetString("ShieldDescGenericError"),
        ShieldState.Disabled => _localizationService.GetString("ShieldDescGenericDisabled"),
        _ => _localizationService.GetString("ShieldDescGenericInactive")
    };

    private (string Text, string Tone) LocalizeShieldState(ShieldState state) => state switch
    {
        ShieldState.Active => (_localizationService.GetString("ShieldStateActive"), "Success"),
        ShieldState.Degraded => (_localizationService.GetString("ShieldStateDegraded"), "Warning"),
        ShieldState.Error => (_localizationService.GetString("ShieldStateError"), "Error"),
        ShieldState.Disabled => (_localizationService.GetString("ShieldStateDisabled"), "Neutral"),
        _ => (_localizationService.GetString("ShieldStateInactive"), "Neutral")
    };

    public async Task CheckForUpdatesOnAppOpenIfStaleAsync(CancellationToken cancellationToken = default)
    {
        if (_isDisposed || IsCheckingForUpdates || IsUpdateDownloadInProgress)
        {
            return;
        }

        try
        {
            var status = await _ipcClient.GetUpdateStatusAsync(cancellationToken).ConfigureAwait(true);
            if (status is null)
            {
                return;
            }

            _lastUpdateStatus = status;
            if (status.IsUpdateInProgress ||
                !string.IsNullOrWhiteSpace(status.AvailableVersion) ||
                !string.IsNullOrWhiteSpace(status.LastError))
            {
                RenderUpdateStatus(showIfUpToDate: false);
                return;
            }

            if (_lastUpdateCheckTimestampMs >= 0 &&
                (Environment.TickCount64 - _lastUpdateCheckTimestampMs) < UpdateCheckCooldownMilliseconds)
            {
                return;
            }

            IsCheckingForUpdates = true;
            var checkedStatus = await _ipcClient.CheckForUpdatesAsync(cancellationToken).ConfigureAwait(true);
            if (checkedStatus is not null)
            {
                _lastUpdateCheckTimestampMs = Environment.TickCount64;
                _lastUpdateStatus = checkedStatus;
                RenderUpdateStatus(showIfUpToDate: false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // View navigated away or cancelled
        }
        catch (Exception)
        {
            // Keep HomePage calm on background open checks
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    private bool CanCheckForUpdates() => !IsCheckingForUpdates && !IsUpdateDownloadInProgress;

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private async Task CheckForUpdatesAsync(CancellationToken cancellationToken)
    {
        if (IsCheckingForUpdates || IsUpdateDownloadInProgress)
        {
            return;
        }

        IsCheckingForUpdates = true;
        ShowCalmFeedback(_localizationService.GetString("HomeUpdateCheckingText"), autoHide: false);
        try
        {
            var status = await _ipcClient.CheckForUpdatesAsync(cancellationToken).ConfigureAwait(true);
            if (status is null)
            {
                ShowCalmFeedback(_localizationService.GetString("StatusServiceOffline"), autoHide: true);
                return;
            }

            _lastUpdateCheckTimestampMs = Environment.TickCount64;
            _lastUpdateStatus = status;
            RenderUpdateStatus(showIfUpToDate: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ClearCalmFeedback();
        }
        catch (Exception)
        {
            ShowCalmFeedback(_localizationService.GetString("StatusServiceOffline"), autoHide: true);
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    private bool CanInstallAvailableUpdate() => !IsUpdateDownloadInProgress;

    [RelayCommand(CanExecute = nameof(CanInstallAvailableUpdate))]
    private async Task InstallAvailableUpdateAsync(CancellationToken cancellationToken)
    {
        if (IsUpdateDownloadInProgress || IsCheckingForUpdates)
        {
            return;
        }

        IsUpdateDownloadInProgress = true;
        HasAvailableUpdate = false;
        UpdateDownloadProgressPercent = 0;
        UpdateBannerSeverity = "Informational";
        UpdateBannerTitle = _localizationService.GetString("HomeUpdateInProgressTitle");
        UpdateBannerMessage = _localizationService.GetString("UpdateStageChecking");
        IsUpdateBannerOpen = true;
        ClearCalmFeedback();
        StartUpdateProgressTimer();
        var keepPollingForRestart = false;

        try
        {
            var result = await _ipcClient.DownloadAndApplyUpdateAsync(cancellationToken).ConfigureAwait(true);
            if (result is { Success: true })
            {
                if (result.RestartInitiated)
                {
                    keepPollingForRestart = true;
                    UpdateBannerSeverity = "Informational";
                    UpdateBannerTitle = _localizationService.GetString("HomeUpdateInProgressTitle");
                    UpdateBannerMessage = _localizationService.GetString("HomeUpdateInstallingText");
                    IsUpdateBannerOpen = true;
                    return;
                }

                var status = await _ipcClient.GetUpdateStatusAsync(cancellationToken).ConfigureAwait(true);
                if (status is not null)
                {
                    _lastUpdateStatus = status;
                    RenderUpdateStatus(showIfUpToDate: false);
                }
                else
                {
                    keepPollingForRestart = true;
                    UpdateBannerSeverity = "Informational";
                    UpdateBannerTitle = _localizationService.GetString("HomeUpdateInProgressTitle");
                    UpdateBannerMessage = _localizationService.GetString("HomeUpdateInstallingText");
                    IsUpdateBannerOpen = true;
                }
            }
            else if (result is not null)
            {
                UpdateBannerSeverity = "Error";
                UpdateBannerTitle = _localizationService.GetString("HomeUpdateErrorTitle");
                UpdateBannerMessage = string.IsNullOrWhiteSpace(result.Message)
                    ? _localizationService.GetString("UpdateApplyFailed")
                    : result.Message;
                IsUpdateBannerOpen = true;
            }
            else
            {
                // Null result during apply typically indicates pipe disconnect as Hisn.Service restarts
                keepPollingForRestart = true;
                UpdateBannerSeverity = "Informational";
                UpdateBannerTitle = _localizationService.GetString("HomeUpdateInProgressTitle");
                UpdateBannerMessage = _localizationService.GetString("HomeUpdateInstallingText");
                IsUpdateBannerOpen = true;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            keepPollingForRestart = true;
            UpdateBannerSeverity = "Informational";
            UpdateBannerTitle = _localizationService.GetString("HomeUpdateInProgressTitle");
            UpdateBannerMessage = _localizationService.GetString("HomeUpdateInstallingText");
            IsUpdateBannerOpen = true;
        }
        catch (Exception ex)
        {
            UpdateBannerSeverity = "Error";
            UpdateBannerTitle = _localizationService.GetString("HomeUpdateErrorTitle");
            UpdateBannerMessage = ex.Message;
            IsUpdateBannerOpen = true;
        }
        finally
        {
            if (!keepPollingForRestart && _lastUpdateStatus?.IsUpdateInProgress != true)
            {
                StopUpdateProgressTimer();
                IsUpdateDownloadInProgress = false;
            }
        }
    }

    private void RenderUpdateStatus(bool showIfUpToDate)
    {
        if (_lastUpdateStatus is not { } status)
        {
            return;
        }

        UpdateDownloadProgressPercent = Math.Clamp(status.DownloadProgressPercent, 0, 100);
        IsUpdateDownloadInProgress = status.IsUpdateInProgress;
        HasAvailableUpdate = !string.IsNullOrWhiteSpace(status.AvailableVersion) && !status.IsUpdateInProgress;

        if (status.IsUpdateInProgress)
        {
            ClearCalmFeedback();
            UpdateBannerSeverity = "Informational";
            UpdateBannerTitle = _localizationService.GetString("HomeUpdateInProgressTitle");
            UpdateBannerMessage = status.Stage switch
            {
                "Checking" => _localizationService.GetString("UpdateStageChecking"),
                "Downloading" => string.Format(
                    CultureInfo.CurrentCulture,
                    _localizationService.GetString("UpdateStageDownloading"),
                    UpdateDownloadProgressPercent),
                "Verifying" => _localizationService.GetString("UpdateStageVerifying"),
                "Applying" => _localizationService.GetString("HomeUpdateInstallingText"),
                _ => _localizationService.GetString("UpdateApplying")
            };
            IsUpdateBannerOpen = true;
            StartUpdateProgressTimer();
            return;
        }

        StopUpdateProgressTimer();

        if (!string.IsNullOrWhiteSpace(status.LastError))
        {
            ClearCalmFeedback();
            UpdateBannerSeverity = "Error";
            UpdateBannerTitle = _localizationService.GetString("HomeUpdateErrorTitle");
            UpdateBannerMessage = status.LastError;
            IsUpdateBannerOpen = true;
            return;
        }

        if (!string.IsNullOrWhiteSpace(status.AvailableVersion))
        {
            ClearCalmFeedback();
            UpdateBannerSeverity = status.IsMandatoryUpdate ? "Warning" : "Informational";
            UpdateBannerTitle = _localizationService.GetString("HomeUpdateAvailableTitle");
            var baseMessage = string.Format(
                CultureInfo.CurrentCulture,
                _localizationService.GetString("HomeUpdateAvailableFormat"),
                status.AvailableVersion);
            UpdateBannerMessage = string.IsNullOrWhiteSpace(status.ReleaseNotes)
                ? baseMessage
                : $"{baseMessage}\n{status.ReleaseNotes}";
            IsUpdateBannerOpen = true;
            return;
        }

        IsUpdateBannerOpen = false;
        if (showIfUpToDate)
        {
            var feedback = status.IsCloudConfigured
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    _localizationService.GetString("HomeUpdateUpToDateFormat"),
                    string.IsNullOrWhiteSpace(status.CurrentVersion) ? "1.0.0" : status.CurrentVersion)
                : _localizationService.GetString("HomeUpdateCloudDisabledText");
            ShowCalmFeedback(feedback, autoHide: true);
        }
    }

    private void StartUpdateProgressTimer()
    {
        if (_isDisposed)
        {
            return;
        }

        _consecutiveNullUpdateTicks = 0;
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
            var status = await _ipcClient.GetUpdateStatusAsync(CancellationToken.None).ConfigureAwait(true);
            if (_isDisposed)
            {
                return;
            }

            if (status is null)
            {
                _consecutiveNullUpdateTicks++;
                if (IsUpdateDownloadInProgress)
                {
                    UpdateBannerSeverity = "Informational";
                    UpdateBannerTitle = _localizationService.GetString("HomeUpdateInProgressTitle");
                    UpdateBannerMessage = _localizationService.GetString("HomeUpdateInstallingText");
                    IsUpdateBannerOpen = true;
                }

                if (_consecutiveNullUpdateTicks >= 20)
                {
                    StopUpdateProgressTimer();
                    IsUpdateDownloadInProgress = false;
                }
                return;
            }

            _consecutiveNullUpdateTicks = 0;
            _lastUpdateStatus = status;
            RenderUpdateStatus(showIfUpToDate: false);
        }
        catch
        {
            // Keep UI responsive; ignore transient IPC errors during service restart.
        }
        finally
        {
            _isRefreshingUpdateStatus = false;
        }
    }

    private void ShowCalmFeedback(string message, bool autoHide)
    {
        StopCalmFeedbackTimer();
        CalmUpdateFeedbackMessage = message;
        if (!autoHide || _isDisposed)
        {
            return;
        }

        _calmFeedbackTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        _calmFeedbackTimer.Tick += OnCalmFeedbackTimerTick;
        _calmFeedbackTimer.Start();
    }

    private void ClearCalmFeedback()
    {
        StopCalmFeedbackTimer();
        CalmUpdateFeedbackMessage = string.Empty;
    }

    private void OnCalmFeedbackTimerTick(object? sender, EventArgs e)
    {
        ClearCalmFeedback();
    }

    public void StopUpdateTimers()
    {
        StopUpdateProgressTimer();
        StopCalmFeedbackTimer();
    }

    private void StopUpdateProgressTimer()
    {
        if (_updateProgressTimer is not null)
        {
            _updateProgressTimer.Stop();
            _updateProgressTimer.Tick -= OnUpdateProgressTimerTick;
            _updateProgressTimer = null;
        }
    }

    private void StopCalmFeedbackTimer()
    {
        if (_calmFeedbackTimer is not null)
        {
            _calmFeedbackTimer.Stop();
            _calmFeedbackTimer.Tick -= OnCalmFeedbackTimerTick;
            _calmFeedbackTimer = null;
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        StopUpdateTimers();
        GC.SuppressFinalize(this);
    }
}

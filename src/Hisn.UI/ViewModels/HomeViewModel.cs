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

public sealed partial class HomeViewModel : ObservableObject
{
    private readonly IIpcClient _ipcClient;
    private readonly LocalizationService _localizationService;
    private ProtectionSnapshotDto? _lastSnapshot;
    private bool _hasAttemptedLoad;
    private const long CacheValidityMilliseconds = 15_000;
    private long _lastLoadedTimestampMs = -1;
    private int _refreshVersion;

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

    public RangeObservableCollection<ShieldStatusItem> ShieldStatuses { get; } = [];

    public HomeViewModel(IIpcClient ipcClient, LocalizationService localizationService)
    {
        _ipcClient = ipcClient ?? throw new ArgumentNullException(nameof(ipcClient));
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        _protectionStatusText = _localizationService.GetString("StatusChecking");
        _localizationService.LanguageChanged += (_, _) => ApplySnapshotToUi();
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
}

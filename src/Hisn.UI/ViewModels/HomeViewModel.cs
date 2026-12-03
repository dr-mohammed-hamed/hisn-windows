using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hisn.Core.Models;
using Hisn.Ipc.Contracts;
using Hisn.Ipc.Dtos;
using Hisn.UI.Services;

namespace Hisn.UI.ViewModels;

public sealed record ShieldStatusItem(string ShieldName, string StateText, string Details, string StateTone);

public sealed partial class HomeViewModel : ObservableObject
{
    private readonly IIpcClient _ipcClient;
    private readonly LocalizationService _localizationService;
    private ProtectionSnapshotDto? _lastSnapshot;
    private bool _hasAttemptedLoad;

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

    public ObservableCollection<ShieldStatusItem> ShieldStatuses { get; } = [];

    public HomeViewModel(IIpcClient ipcClient, LocalizationService localizationService)
    {
        _ipcClient = ipcClient ?? throw new ArgumentNullException(nameof(ipcClient));
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        _protectionStatusText = _localizationService.GetString("StatusChecking");
        _localizationService.LanguageChanged += (_, _) => ApplySnapshotToUi();
    }

    [RelayCommand]
    private async Task RefreshStatusAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            _lastSnapshot = await _ipcClient.GetProtectionSnapshotAsync(cancellationToken).ConfigureAwait(true);
            _hasAttemptedLoad = true;
            ApplySnapshotToUi();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // View navigated away or cancelled
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplySnapshotToUi()
    {
        if (!_hasAttemptedLoad)
        {
            ProtectionStatusText = _localizationService.GetString("StatusChecking");
            return;
        }

        ShieldStatuses.Clear();

        if (_lastSnapshot is null)
        {
            IsServiceOnline = false;
            IsProtected = false;
            StatusBannerTone = "Error";
            ProviderDisplayName = "—";
            LocalDnsBadgeText = "—";
            TotalDnsQueries = 0;
            BlockedDnsQueries = 0;
            ProtectionStatusText = _localizationService.GetString("StatusServiceOffline");
            ActiveShieldsSummary = _localizationService.GetString("ShieldsOfflineSummary");
            return;
        }

        var snapshot = _lastSnapshot;
        IsServiceOnline = true;
        IsProtected = snapshot.IsOverallProtected;
        StatusBannerTone = snapshot.IsOverallProtected ? "Success" : "Warning";
        ProviderDisplayName = DnsEndpointConfig.Resolve(snapshot.ActiveProvider).DisplayName;
        LocalDnsBadgeText = snapshot.IsLocalDnsActive
            ? _localizationService.GetString("LocalDnsBadgeActive")
            : _localizationService.GetString("LocalDnsBadgeDirect");
        TotalDnsQueries = snapshot.TotalDnsQueries;
        BlockedDnsQueries = snapshot.BlockedDnsQueries;
        ProtectionStatusText = snapshot.IsOverallProtected
            ? _localizationService.GetString("StatusProtected")
            : _localizationService.GetString("StatusUnprotected");

        var summaryParts = new List<string>(snapshot.ShieldStatuses.Count);
        foreach (var s in snapshot.ShieldStatuses)
        {
            var (stateText, tone) = LocalizeShieldState(s.State);
            ShieldStatuses.Add(new ShieldStatusItem(s.ShieldName, stateText, s.Details, tone));
            summaryParts.Add($"{s.ShieldName}: {stateText}");
        }

        ActiveShieldsSummary = summaryParts.Count > 0
            ? string.Join(" | ", summaryParts)
            : "—";
    }

    private (string Text, string Tone) LocalizeShieldState(ShieldState state) => state switch
    {
        ShieldState.Active => (_localizationService.GetString("ShieldStateActive"), "Success"),
        ShieldState.Degraded => (_localizationService.GetString("ShieldStateDegraded"), "Warning"),
        ShieldState.Error => (_localizationService.GetString("ShieldStateError"), "Error"),
        ShieldState.Disabled => (_localizationService.GetString("ShieldStateDisabled"), "Neutral"),
        _ => (_localizationService.GetString("ShieldStateInactive"), "Neutral")
    };
}

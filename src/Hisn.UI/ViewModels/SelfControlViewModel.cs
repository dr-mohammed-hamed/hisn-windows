using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hisn.Core.Catalog;
using Hisn.Core.Models;
using Hisn.Core.Validation;
using Hisn.Ipc.Contracts;
using Hisn.Ipc.Dtos;
using Hisn.UI.Collections;
using Hisn.UI.Services;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace Hisn.UI.ViewModels;

public sealed record DnsProviderOption(FamilyDnsProvider Value, string Label);

public sealed record YouTubeLevelOption(YouTubeRestrictedLevel Value, string Label);

public sealed record GuardianAuthorizationDialogRequest(
    bool HasPin,
    bool HasCooldown,
    bool HasPendingUnlock,
    long RemainingSeconds,
    string Message,
    bool IsError);

public sealed record GuardianAuthorizationDialogResult(
    bool Confirmed,
    string? Pin);

public sealed partial class SelfControlViewModel : ObservableObject, IDisposable
{
    private readonly IIpcClient _ipcClient;
    private readonly LocalizationService _localizationService;
    private readonly ISnackbarService? _snackbarService;
    private readonly IContentDialogService? _contentDialogService;
    private readonly SemaphoreSlim _operationLock = new(1, 1);
    private readonly object _pendingSaveSync = new();

    private const long PolicyCacheValidityMilliseconds = 30_000;
    private DevicePolicyBundle? _loadedPolicy;
    private long _lastPolicyLoadedTimestampMs = -1;

    public void InvalidateCache() => _lastPolicyLoadedTimestampMs = -1;
    private DevicePolicyBundle? _pendingWeakeningPolicy;
    private string? _pendingSuccessToast;
    private bool _suppressAutoSave;
    private bool _suppressBlockedListSearchRebuild;
    private bool _disposed;
    private Task _pendingSaveTask = Task.CompletedTask;

    public event EventHandler? PinInputCleared;

    /// <summary>
    /// Optional interactive modal prompt delegate hooked by SelfControlPage when a ContentDialogHost is available.
    /// When null (e.g. headless unit tests), ViewModel uses the inline fallback Guardian prompt state.
    /// </summary>
    public Func<GuardianAuthorizationDialogRequest, CancellationToken, Task<GuardianAuthorizationDialogResult>>? PromptGuardianAuthorizationAsync { get; set; }

    [ObservableProperty]
    private FamilyDnsProvider _selectedDnsProvider = FamilyDnsProvider.CloudflareFamily;

    // Network & Kernel Shields
    [ObservableProperty]
    private bool _isLocalDnsEnabled = true;

    [ObservableProperty]
    private bool _isBlockDirectDnsPort53 = true;

    [ObservableProperty]
    private bool _isBlockDotPort853 = true;

    [ObservableProperty]
    private bool _isBlockPublicDoh = true;

    [ObservableProperty]
    private bool _isBlockCommonVpnPorts;

    // Browser & Bypass Shields
    [ObservableProperty]
    private bool _isIncognitoBlocked = true;

    [ObservableProperty]
    private bool _isSafeSearchEnforced = true;

    [ObservableProperty]
    private YouTubeRestrictedLevel _selectedYouTubeLevel = YouTubeRestrictedLevel.Strict;

    [ObservableProperty]
    private bool _isBlockVpnExtensions = true;

    [ObservableProperty]
    private bool _isBlockBraveTor = true;

    [ObservableProperty]
    private bool _isProcessGuardEnabled = true;

    [ObservableProperty]
    private bool _isCurfewEnabled;

    [ObservableProperty]
    private string _curfewStartTime = "22:00";

    [ObservableProperty]
    private string _curfewEndTime = "06:00";

    // Smart Blocklist & Allowlist Inputs
    [ObservableProperty]
    private string _newBlockedDomain = string.Empty;

    [ObservableProperty]
    private string _newAllowedDomain = string.Empty;

    [ObservableProperty]
    private string _blockedListSearchQuery = string.Empty;

    [ObservableProperty]
    private string _liveInputPreviewMessage = string.Empty;

    [ObservableProperty]
    private string _inlineValidationMessage = string.Empty;

    [ObservableProperty]
    private string _allowlistValidationMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSuggestedDomainFix))]
    private string? _suggestedDomainFix;

    public bool HasSuggestedDomainFix => !string.IsNullOrWhiteSpace(SuggestedDomainFix);

    [ObservableProperty]
    private bool _showBrowserReloadHint;

    [ObservableProperty]
    private bool _showBlockedListSearch;

    [ObservableProperty]
    private bool _isBlockedListEmpty = true;

    [ObservableProperty]
    private string _blockedItemsCountText = "0";

    [ObservableProperty]
    private bool _isLocalDnsDisabledWarningVisible;

    [ObservableProperty]
    private bool _isSelfControlLockActive;

    [ObservableProperty]
    private string _selfControlLockBannerMessage = string.Empty;

    [ObservableProperty]
    private bool _hasPendingEmergencyReset;

    // Guardian Prompt Fallback State (used when PromptGuardianAuthorizationAsync is not attached)
    [ObservableProperty]
    private bool _isGuardianPromptVisible;

    [ObservableProperty]
    private bool _guardianHasPin;

    [ObservableProperty]
    private bool _guardianHasCooldown;

    [ObservableProperty]
    private string _guardianPinInput = string.Empty;

    [ObservableProperty]
    private string _guardianPromptMessage = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    private bool _isBusy;

    public bool IsNotBusy => !IsBusy;

    public RangeObservableCollection<DnsProviderOption> DnsProviders { get; } = [];

    public RangeObservableCollection<YouTubeLevelOption> YouTubeLevels { get; } = [];

    public RangeObservableCollection<QuickBlockServiceViewModel> FeaturedServices { get; } = [];

    public RangeObservableCollection<SiteSuggestionItem> Suggestions { get; } = [];

    public RangeObservableCollection<BlockedSiteItemViewModel> FilteredBlockedDomains { get; } = [];

    public RangeObservableCollection<BlockedSiteItemViewModel> FilteredAllowedDomains { get; } = [];

    public SelfControlViewModel(
        IIpcClient ipcClient,
        LocalizationService localizationService,
        ISnackbarService? snackbarService = null,
        IContentDialogService? contentDialogService = null)
    {
        _ipcClient = ipcClient ?? throw new ArgumentNullException(nameof(ipcClient));
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        _snackbarService = snackbarService;
        _contentDialogService = contentDialogService;

        FeaturedServices.ReplaceAll(
            PopularSiteCatalog.Featured.Select(s => new QuickBlockServiceViewModel(s, _localizationService)));

        RebuildDnsProviders();
        RebuildYouTubeLevels();
        _localizationService.LanguageChanged += OnLanguageChanged;
    }

    public IContentDialogService? ContentDialogService => _contentDialogService;

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        RebuildDnsProviders();
        RebuildYouTubeLevels();
        foreach (var service in FeaturedServices)
        {
            service.RefreshLocalizedText();
        }

        UpdateSuggestionsForInput(NewBlockedDomain);
        RebuildFilteredBlockedDomains();
        RebuildFilteredAllowedDomains();
    }

    partial void OnSelectedDnsProviderChanged(FamilyDnsProvider value) =>
        QueuePropertyAutoSave(p => p with { DnsProtectionMode = DnsProtectionMode.FamilyEnforced, FamilyDnsProvider = value });

    partial void OnIsLocalDnsEnabledChanged(bool value)
    {
        IsLocalDnsDisabledWarningVisible = _loadedPolicy is not null && !value;
        QueuePropertyAutoSave(p => p with { LocalDns = p.EffectiveLocalDns with { Enabled = value } });
    }

    partial void OnIsBlockDirectDnsPort53Changed(bool value) =>
        QueuePropertyAutoSave(p => p with { NetworkShield = p.EffectiveNetworkShield with { BlockDirectDnsPort53 = value } });

    partial void OnIsBlockDotPort853Changed(bool value) =>
        QueuePropertyAutoSave(p => p with { NetworkShield = p.EffectiveNetworkShield with { BlockDnsOverTlsPort853 = value } });

    partial void OnIsBlockPublicDohChanged(bool value) =>
        QueuePropertyAutoSave(p => p with { NetworkShield = p.EffectiveNetworkShield with { BlockKnownPublicDohServers = value } });

    partial void OnIsBlockCommonVpnPortsChanged(bool value) =>
        QueuePropertyAutoSave(p => p with { NetworkShield = p.EffectiveNetworkShield with { BlockCommonVpnPorts = value } });

    partial void OnIsIncognitoBlockedChanged(bool value) =>
        QueuePropertyAutoSave(p => p with { BrowserIncognitoBlocked = value });

    partial void OnIsSafeSearchEnforcedChanged(bool value) =>
        QueuePropertyAutoSave(p => p with
        {
            SafeSearchEnforced = value,
            LocalDns = p.EffectiveLocalDns with { EnforceUniversalSafeSearchDns = value }
        });

    partial void OnSelectedYouTubeLevelChanged(YouTubeRestrictedLevel value) =>
        QueuePropertyAutoSave(p => p with { YouTubeRestrictedLevel = value });

    partial void OnIsBlockVpnExtensionsChanged(bool value) =>
        QueuePropertyAutoSave(p => p with { BrowserShield = p.EffectiveBrowserShield with { BlockKnownVpnExtensions = value } });

    partial void OnIsBlockBraveTorChanged(bool value) =>
        QueuePropertyAutoSave(p => p with { BrowserShield = p.EffectiveBrowserShield with { BlockBraveTor = value } });

    partial void OnIsProcessGuardEnabledChanged(bool value) =>
        QueuePropertyAutoSave(p => p with { ProcessGuard = p.EffectiveProcessGuard with { Enabled = value } });

    partial void OnIsCurfewEnabledChanged(bool value) =>
        QueuePropertyAutoSave(p => p with { CurfewConfig = p.CurfewConfig with { Enabled = value } });

    private static readonly string[] CurfewTimeFormats = [@"hh\:mm", @"h\:mm"];

    partial void OnCurfewStartTimeChanged(string value)
    {
        if (TryParseCurfewTime(value, out var start))
        {
            InlineValidationMessage = string.Empty;
            QueuePropertyAutoSave(p => p with { CurfewConfig = p.CurfewConfig with { StartTime = start } });
        }
        else if (!string.IsNullOrWhiteSpace(value))
        {
            InlineValidationMessage = "Invalid curfew start time. Use HH:mm (00:00 - 23:59).";
        }
    }

    partial void OnCurfewEndTimeChanged(string value)
    {
        if (TryParseCurfewTime(value, out var end))
        {
            InlineValidationMessage = string.Empty;
            QueuePropertyAutoSave(p => p with { CurfewConfig = p.CurfewConfig with { EndTime = end } });
        }
        else if (!string.IsNullOrWhiteSpace(value))
        {
            InlineValidationMessage = "Invalid curfew end time. Use HH:mm (00:00 - 23:59).";
        }
    }

    private static bool TryParseCurfewTime(string? input, out TimeSpan result)
    {
        if (!string.IsNullOrWhiteSpace(input) &&
            TimeSpan.TryParseExact(input.Trim(), CurfewTimeFormats, CultureInfo.InvariantCulture, out result) &&
            result >= TimeSpan.Zero &&
            result < TimeSpan.FromDays(1))
        {
            return true;
        }

        result = default;
        return false;
    }

    partial void OnNewBlockedDomainChanged(string value)
    {
        InlineValidationMessage = string.Empty;
        SuggestedDomainFix = null;
        UpdateSuggestionsForInput(value);
    }

    partial void OnNewAllowedDomainChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(AllowlistValidationMessage))
        {
            AllowlistValidationMessage = string.Empty;
        }
    }

    partial void OnBlockedListSearchQueryChanged(string value)
    {
        if (_suppressBlockedListSearchRebuild)
        {
            return;
        }

        RebuildFilteredBlockedDomains();
    }

    private void QueuePropertyAutoSave(Func<DevicePolicyBundle, DevicePolicyBundle> buildNextPolicy)
    {
        if (_suppressAutoSave || _loadedPolicy is null || _disposed)
        {
            return;
        }

        lock (_pendingSaveSync)
        {
            var previous = _pendingSaveTask;
            _pendingSaveTask = RunSafeAutoSaveAfterAsync(previous, buildNextPolicy);
        }
    }

    private async Task RunSafeAutoSaveAfterAsync(
        Task previousTask,
        Func<DevicePolicyBundle, DevicePolicyBundle> buildNextPolicy)
    {
        try
        {
            await previousTask.ConfigureAwait(true);
        }
        catch
        {
            // Previous save handled its own status reporting.
        }

        await RunSafeAutoSaveAsync(buildNextPolicy).ConfigureAwait(true);
    }

    private async Task RunSafeAutoSaveAsync(Func<DevicePolicyBundle, DevicePolicyBundle> buildNextPolicy)
    {
        try
        {
            await PersistMutationAsync(
                buildNextPolicy,
                _localizationService.GetString("PolicySavedSuccess"),
                CancellationToken.None).ConfigureAwait(true);
        }
        catch (ObjectDisposedException)
        {
            // ViewModel disposed
        }
        catch (OperationCanceledException)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            StatusMessage = FormatPolicySaveError(ex.Message);
        }
    }

    /// <summary>
    /// Awaits any in-flight automatic property persistence triggered by two-way bindings.
    /// Primarily useful for deterministic unit verification.
    /// </summary>
    public Task WaitForPendingSaveAsync()
    {
        lock (_pendingSaveSync)
        {
            return _pendingSaveTask;
        }
    }

    /// <summary>
    /// Applies and persists a policy mutation using the serialized instant-save pipeline.
    /// </summary>
    public Task<bool> PersistPolicyChangeAsync(
        Func<DevicePolicyBundle, DevicePolicyBundle> buildNextPolicy,
        string? successToastMessage = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(buildNextPolicy);
        return PersistMutationAsync(
            buildNextPolicy,
            successToastMessage ?? _localizationService.GetString("PolicySavedSuccess"),
            cancellationToken);
    }

    private void RebuildDnsProviders()
    {
        var previousSuppress = _suppressAutoSave;
        _suppressAutoSave = true;
        try
        {
            var current = SelectedDnsProvider;
            DnsProviders.ReplaceAll(
            [
                new(FamilyDnsProvider.CloudflareFamily, _localizationService.GetString("DnsProviderCloudflareLabel")),
                new(FamilyDnsProvider.CleanBrowsingFamily, _localizationService.GetString("DnsProviderCleanBrowsingLabel")),
                new(FamilyDnsProvider.ControlDFamily, _localizationService.GetString("DnsProviderControlDLabel")),
                new(FamilyDnsProvider.AdGuardFamily, _localizationService.GetString("DnsProviderAdGuardLabel"))
            ]);
            SelectedDnsProvider = current;
        }
        finally
        {
            _suppressAutoSave = previousSuppress;
        }
    }

    private void RebuildYouTubeLevels()
    {
        var previousSuppress = _suppressAutoSave;
        _suppressAutoSave = true;
        try
        {
            var current = SelectedYouTubeLevel;
            YouTubeLevels.ReplaceAll(
            [
                new(YouTubeRestrictedLevel.Strict, _localizationService.GetString("YouTubeLevelStrict")),
                new(YouTubeRestrictedLevel.Moderate, _localizationService.GetString("YouTubeLevelModerate")),
                new(YouTubeRestrictedLevel.Disabled, _localizationService.GetString("YouTubeLevelDisabled"))
            ]);
            SelectedYouTubeLevel = current;
        }
        finally
        {
            _suppressAutoSave = previousSuppress;
        }
    }

    public Task LoadPolicyIfStaleAsync(CancellationToken cancellationToken = default)
    {
        if (_loadedPolicy is not null &&
            _lastPolicyLoadedTimestampMs >= 0 &&
            (Environment.TickCount64 - _lastPolicyLoadedTimestampMs) < PolicyCacheValidityMilliseconds)
        {
            return Task.CompletedTask;
        }

        return LoadPolicyAsync(cancellationToken);
    }

    [RelayCommand]
    private async Task LoadPolicyAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;
        }

        var lockAcquired = false;
        try
        {
            await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
            lockAcquired = true;
            if (_disposed)
            {
                return;
            }

            IsBusy = true;
            var snapshot = await _ipcClient.GetProtectionSnapshotAsync(cancellationToken).ConfigureAwait(true);
            if (snapshot?.ActivePolicy is { } policy)
            {
                _loadedPolicy = policy;
                _pendingWeakeningPolicy = null;
                StatusMessage = string.Empty;
                InlineValidationMessage = string.Empty;
                AllowlistValidationMessage = string.Empty;
                SuggestedDomainFix = null;
                ShowBrowserReloadHint = false;
                IsGuardianPromptVisible = false;
                IsSelfControlLockActive = snapshot.SelfControlLockMode != SelfControlLockMode.Off;
                HasPendingEmergencyReset = snapshot.HasPendingEmergencyReset;
                SelfControlLockBannerMessage = snapshot.SelfControlLockMode switch
                {
                    SelfControlLockMode.KeyFile => _localizationService.GetString("SelfControlLockPageBannerKeyFile"),
                    SelfControlLockMode.KeylessEmergencyOnly => _localizationService.GetString("SelfControlLockPageBannerKeyless"),
                    _ => string.Empty
                };
                ApplyPolicyToView(policy);
                _lastPolicyLoadedTimestampMs = Environment.TickCount64;
            }
            else
            {
                StatusMessage = _localizationService.GetString("StatusServiceOffline");
            }
        }
        catch (ObjectDisposedException) when (_disposed)
        {
            // ViewModel disposed
        }
        catch (OperationCanceledException)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            StatusMessage = FormatPolicySaveError(ex.Message);
        }
        finally
        {
            if (lockAcquired)
            {
                IsBusy = false;
                ReleaseOperationLockSafely();
            }
        }
    }

    [RelayCommand]
    private async Task ToggleQuickServiceAsync(QuickBlockServiceViewModel? service, CancellationToken cancellationToken)
    {
        if (service is null)
        {
            return;
        }

        if (_loadedPolicy is null)
        {
            StatusMessage = _localizationService.GetString("PolicyNotLoadedError");
            return;
        }

        service.IsBusy = true;
        try
        {
            var localizedName = service.DisplayName;
            var removedAllowlistOverlap = false;
            var targetBlocked = false;

            var saved = await PersistMutationAsync(
                basePolicy =>
                {
                    targetBlocked = !basePolicy.BlockedServiceIds.Contains(service.Id, StringComparer.OrdinalIgnoreCase);
                    if (targetBlocked)
                    {
                        var nextServices = basePolicy.BlockedServiceIds.Contains(service.Id, StringComparer.OrdinalIgnoreCase)
                            ? basePolicy.BlockedServiceIds
                            : [.. basePolicy.BlockedServiceIds, service.Id];

                        var filteredAllowlist = basePolicy.CustomAllowlist
                            .Where(allowed => !IsDomainCoveredByService(allowed, service.Service))
                            .ToArray();

                        removedAllowlistOverlap = filteredAllowlist.Length != basePolicy.CustomAllowlist.Count;

                        return basePolicy with
                        {
                            BlockedServiceIds = nextServices,
                            CustomAllowlist = filteredAllowlist
                        };
                    }

                    removedAllowlistOverlap = false;
                    var remainingServices = basePolicy.BlockedServiceIds
                        .Where(id => !string.Equals(id, service.Id, StringComparison.OrdinalIgnoreCase))
                        .ToArray();

                    return basePolicy with
                    {
                        BlockedServiceIds = remainingServices
                    };
                },
                successToastMessage: null,
                cancellationToken).ConfigureAwait(true);

            if (saved)
            {
                if (targetBlocked)
                {
                    ShowBrowserReloadHint = true;
                    var toastKey = removedAllowlistOverlap
                        ? "ServiceBlockedAllowlistClearedFormat"
                        : "ServiceBlockedToastFormat";
                    var toast = string.Format(
                        CultureInfo.CurrentCulture,
                        _localizationService.GetString(toastKey),
                        localizedName);
                    ShowSuccessFeedback(toast);
                }
                else
                {
                    ShowSuccessFeedback(_localizationService.GetString("PolicySavedSuccess"));
                }
            }
        }
        finally
        {
            service.IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SubmitBlockedInputAsync(string? explicitInput = null, CancellationToken cancellationToken = default)
    {
        var rawInput = explicitInput ?? NewBlockedDomain;
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return;
        }

        if (_loadedPolicy is null)
        {
            StatusMessage = _localizationService.GetString("PolicyNotLoadedError");
            return;
        }

        var batch = DomainInputAnalyzer.AnalyzeBatch(rawInput);
        if (batch.Count == 0)
        {
            return;
        }

        if (batch.Count == 1)
        {
            await SubmitSingleAnalyzedInputAsync(batch[0], cancellationToken).ConfigureAwait(true);
            return;
        }

        await SubmitBatchAnalyzedInputAsync(batch, cancellationToken).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task SelectSuggestionAsync(SiteSuggestionItem? suggestion, CancellationToken cancellationToken)
    {
        if (suggestion is null)
        {
            return;
        }

        if (_loadedPolicy is null)
        {
            StatusMessage = _localizationService.GetString("PolicyNotLoadedError");
            return;
        }

        if (suggestion.Service is { } service)
        {
            await BlockMatchedServiceAsync(service, cancellationToken).ConfigureAwait(true);
            return;
        }

        await SubmitBlockedInputAsync(suggestion.Key, cancellationToken).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task AcceptSuggestedDomainFixAsync(CancellationToken cancellationToken)
    {
        var suggested = SuggestedDomainFix;
        if (string.IsNullOrWhiteSpace(suggested))
        {
            return;
        }

        SuggestedDomainFix = null;
        InlineValidationMessage = string.Empty;
        await SubmitBlockedInputAsync(suggested, cancellationToken).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task RemoveBlockedItemAsync(BlockedSiteItemViewModel? item, CancellationToken cancellationToken)
    {
        if (item is null)
        {
            return;
        }

        if (_loadedPolicy is null)
        {
            StatusMessage = _localizationService.GetString("PolicyNotLoadedError");
            return;
        }

        await PersistMutationAsync(
            basePolicy =>
            {
                if (item.IsServiceBundle && !string.IsNullOrWhiteSpace(item.ServiceId))
                {
                    return basePolicy with
                    {
                        BlockedServiceIds = basePolicy.BlockedServiceIds
                            .Where(id => !string.Equals(id, item.ServiceId, StringComparison.OrdinalIgnoreCase))
                            .ToArray()
                    };
                }

                return basePolicy with
                {
                    CustomBlocklist = basePolicy.CustomBlocklist
                        .Where(d => !string.Equals(d, item.Domain, StringComparison.OrdinalIgnoreCase))
                        .ToArray()
                };
            },
            _localizationService.GetString("PolicySavedSuccess"),
            cancellationToken).ConfigureAwait(true);
    }

    [RelayCommand]
    private Task EnableLocalDnsNowAsync(CancellationToken cancellationToken)
    {
        if (_loadedPolicy is null)
        {
            StatusMessage = _localizationService.GetString("PolicyNotLoadedError");
            return Task.CompletedTask;
        }

        return PersistMutationAsync(
            basePolicy => basePolicy with
            {
                LocalDns = basePolicy.EffectiveLocalDns with { Enabled = true }
            },
            _localizationService.GetString("PolicySavedSuccess"),
            cancellationToken);
    }

    [RelayCommand]
    private void DismissBrowserReloadHint()
    {
        ShowBrowserReloadHint = false;
    }

    [RelayCommand]
    private async Task SubmitAllowedInputAsync(string? explicitInput = null, CancellationToken cancellationToken = default)
    {
        var rawInput = explicitInput ?? NewAllowedDomain;
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return;
        }

        if (_loadedPolicy is null)
        {
            StatusMessage = _localizationService.GetString("PolicyNotLoadedError");
            return;
        }

        var analysis = DomainInputAnalyzer.AnalyzeSingle(rawInput);
        switch (analysis.Status)
        {
            case DomainInputStatus.Empty:
                return;

            case DomainInputStatus.ProtectedLifeline:
                AllowlistValidationMessage = _localizationService.GetString("DomainProtectedLifelineError");
                return;

            case DomainInputStatus.MissingTldSuggestion:
            case DomainInputStatus.InvalidFormat:
                AllowlistValidationMessage = _localizationService.GetString("DomainInvalidFormatError");
                return;
        }

        var normalized = analysis.NormalizedDomain;
        if (_loadedPolicy.CustomAllowlist.Contains(normalized, StringComparer.OrdinalIgnoreCase))
        {
            NewAllowedDomain = string.Empty;
            AllowlistValidationMessage = string.Format(
                CultureInfo.CurrentCulture,
                _localizationService.GetString("AllowlistAlreadyPresentFormat"),
                normalized);
            return;
        }

        AllowlistValidationMessage = string.Empty;
        var toast = string.Format(
            CultureInfo.CurrentCulture,
            _localizationService.GetString("AllowlistAddedToastFormat"),
            normalized);

        var saved = await PersistMutationAsync(
            basePolicy =>
            {
                var nextAllowlist = basePolicy.CustomAllowlist.Contains(normalized, StringComparer.OrdinalIgnoreCase)
                    ? basePolicy.CustomAllowlist
                    : [normalized, .. basePolicy.CustomAllowlist];

                var nextBlocklist = basePolicy.CustomBlocklist
                    .Where(d => !string.Equals(d, normalized, StringComparison.OrdinalIgnoreCase))
                    .ToArray();

                return basePolicy with
                {
                    CustomAllowlist = nextAllowlist,
                    CustomBlocklist = nextBlocklist
                };
            },
            toast,
            cancellationToken).ConfigureAwait(true);

        if (saved)
        {
            NewAllowedDomain = string.Empty;
        }
    }

    [RelayCommand]
    private async Task RemoveAllowedDomainAsync(BlockedSiteItemViewModel? item, CancellationToken cancellationToken)
    {
        if (item is null)
        {
            return;
        }

        if (_loadedPolicy is null)
        {
            StatusMessage = _localizationService.GetString("PolicyNotLoadedError");
            return;
        }

        await PersistMutationAsync(
            basePolicy => basePolicy with
            {
                CustomAllowlist = basePolicy.CustomAllowlist
                    .Where(d => !string.Equals(d, item.Domain, StringComparison.OrdinalIgnoreCase))
                    .ToArray()
            },
            _localizationService.GetString("PolicySavedSuccess"),
            cancellationToken).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task AuthorizeAndSaveAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;
        }

        var lockAcquired = false;
        try
        {
            await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
            lockAcquired = true;
            if (_disposed)
            {
                return;
            }

            IsBusy = true;
            if (_pendingWeakeningPolicy is null)
            {
                IsGuardianPromptVisible = false;
                return;
            }

            var unlock = await _ipcClient.RequestUnlockTokenAsync(
                string.IsNullOrWhiteSpace(GuardianPinInput) ? null : GuardianPinInput,
                "Authorized policy update from UI",
                cancellationToken).ConfigureAwait(true);

            GuardianPinInput = string.Empty;
            PinInputCleared?.Invoke(this, EventArgs.Empty);

            if (unlock.Success && unlock.Token is not null)
            {
                await ApplyWithTokenAsync(
                    _pendingWeakeningPolicy,
                    unlock.Token,
                    _pendingSuccessToast,
                    cancellationToken).ConfigureAwait(true);
            }
            else if (unlock.Status is "CooldownStarted" or "CooldownPending")
            {
                GuardianPromptMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    _localizationService.GetString("CooldownRemainingFormat"),
                    unlock.RemainingSeconds);
            }
            else
            {
                GuardianPromptMessage = unlock.ErrorMessage ?? _localizationService.GetString("PolicySaveFailed");
            }
        }
        catch (ObjectDisposedException) when (_disposed)
        {
            // ViewModel disposed
        }
        catch (OperationCanceledException)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            StatusMessage = FormatPolicySaveError(ex.Message);
        }
        finally
        {
            if (lockAcquired)
            {
                IsBusy = false;
                ReleaseOperationLockSafely();
            }
        }
    }

    [RelayCommand]
    private void CancelGuardianPrompt()
    {
        _pendingWeakeningPolicy = null;
        _pendingSuccessToast = null;
        GuardianPinInput = string.Empty;
        PinInputCleared?.Invoke(this, EventArgs.Empty);
        IsGuardianPromptVisible = false;
        if (_loadedPolicy is not null)
        {
            ApplyPolicyToView(_loadedPolicy);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _localizationService.LanguageChanged -= OnLanguageChanged;
        _operationLock.Dispose();
    }

    private async Task SubmitSingleAnalyzedInputAsync(
        DomainInputAnalysisResult item,
        CancellationToken cancellationToken)
    {
        switch (item.Status)
        {
            case DomainInputStatus.Empty:
                return;

            case DomainInputStatus.MissingTldSuggestion:
                SuggestedDomainFix = item.SuggestedDomain;
                InlineValidationMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    _localizationService.GetString("DomainDidYouMeanFormat"),
                    item.SuggestedDomain);
                return;

            case DomainInputStatus.ProtectedLifeline:
                SuggestedDomainFix = null;
                InlineValidationMessage = _localizationService.GetString("DomainProtectedLifelineError");
                return;

            case DomainInputStatus.InvalidFormat:
                SuggestedDomainFix = null;
                InlineValidationMessage = _localizationService.GetString("DomainInvalidFormatError");
                return;

            case DomainInputStatus.MatchedService when item.MatchedService is { } matchedService:
                await BlockMatchedServiceAsync(matchedService, cancellationToken).ConfigureAwait(true);
                return;

            case DomainInputStatus.ValidDomain:
                await BlockSingleDomainAsync(item.NormalizedDomain, cancellationToken).ConfigureAwait(true);
                return;
        }
    }

    private async Task BlockMatchedServiceAsync(PopularSiteService service, CancellationToken cancellationToken)
    {
        SuggestedDomainFix = null;
        var localizedName = GetLocalizedServiceName(service);

        if (_loadedPolicy is not null &&
            _loadedPolicy.BlockedServiceIds.Contains(service.Id, StringComparer.OrdinalIgnoreCase))
        {
            NewBlockedDomain = string.Empty;
            InlineValidationMessage = string.Format(
                CultureInfo.CurrentCulture,
                _localizationService.GetString("ServiceAlreadyBlockedFormat"),
                localizedName);
            return;
        }

        InlineValidationMessage = string.Empty;
        var removedAllowlistOverlap = false;

        var saved = await PersistMutationAsync(
            basePolicy =>
            {
                var nextServices = basePolicy.BlockedServiceIds.Contains(service.Id, StringComparer.OrdinalIgnoreCase)
                    ? basePolicy.BlockedServiceIds
                    : [.. basePolicy.BlockedServiceIds, service.Id];

                var filteredAllowlist = basePolicy.CustomAllowlist
                    .Where(allowed => !IsDomainCoveredByService(allowed, service))
                    .ToArray();

                removedAllowlistOverlap = filteredAllowlist.Length != basePolicy.CustomAllowlist.Count;

                return basePolicy with
                {
                    BlockedServiceIds = nextServices,
                    CustomAllowlist = filteredAllowlist
                };
            },
            successToastMessage: null,
            cancellationToken).ConfigureAwait(true);

        if (saved)
        {
            NewBlockedDomain = string.Empty;
            ShowBrowserReloadHint = true;
            var toastKey = removedAllowlistOverlap
                ? "ServiceBlockedAllowlistClearedFormat"
                : "ServiceBlockedToastFormat";
            var toast = string.Format(
                CultureInfo.CurrentCulture,
                _localizationService.GetString(toastKey),
                localizedName);
            ShowSuccessFeedback(toast);
        }
    }

    private async Task BlockSingleDomainAsync(string normalizedDomain, CancellationToken cancellationToken)
    {
        SuggestedDomainFix = null;

        if (_loadedPolicy is not null &&
            _loadedPolicy.CustomBlocklist.Contains(normalizedDomain, StringComparer.OrdinalIgnoreCase))
        {
            NewBlockedDomain = string.Empty;
            InlineValidationMessage = string.Format(
                CultureInfo.CurrentCulture,
                _localizationService.GetString("DomainAlreadyBlockedFormat"),
                normalizedDomain);
            return;
        }

        InlineValidationMessage = string.Empty;
        var removedAllowlistOverlap = false;

        var saved = await PersistMutationAsync(
            basePolicy =>
            {
                var nextBlocklist = new List<string>(basePolicy.CustomBlocklist.Count + 1)
                {
                    normalizedDomain
                };
                foreach (var existing in basePolicy.CustomBlocklist)
                {
                    if (!string.Equals(existing, normalizedDomain, StringComparison.OrdinalIgnoreCase))
                    {
                        nextBlocklist.Add(existing);
                    }
                }

                var filteredAllowlist = basePolicy.CustomAllowlist
                    .Where(allowed => !string.Equals(allowed, normalizedDomain, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                removedAllowlistOverlap = filteredAllowlist.Length != basePolicy.CustomAllowlist.Count;

                return basePolicy with
                {
                    CustomBlocklist = nextBlocklist,
                    CustomAllowlist = filteredAllowlist
                };
            },
            successToastMessage: null,
            cancellationToken).ConfigureAwait(true);

        if (saved)
        {
            NewBlockedDomain = string.Empty;
            ShowBrowserReloadHint = true;
            var toastKey = removedAllowlistOverlap
                ? "DomainBlockedAllowlistClearedFormat"
                : "DomainBlockedToastFormat";
            var toast = string.Format(
                CultureInfo.CurrentCulture,
                _localizationService.GetString(toastKey),
                normalizedDomain);
            ShowSuccessFeedback(toast);
        }
    }

    private async Task SubmitBatchAnalyzedInputAsync(
        IReadOnlyList<DomainInputAnalysisResult> batch,
        CancellationToken cancellationToken)
    {
        SuggestedDomainFix = null;

        var newDomains = new List<string>();
        var seenDomains = new HashSet<string>(
            _loadedPolicy?.CustomBlocklist ?? [],
            StringComparer.OrdinalIgnoreCase);

        var newServices = new List<PopularSiteService>();
        var seenServiceIds = new HashSet<string>(
            _loadedPolicy?.BlockedServiceIds ?? [],
            StringComparer.OrdinalIgnoreCase);

        var skippedCount = 0;

        foreach (var entry in batch)
        {
            switch (entry.Status)
            {
                case DomainInputStatus.MatchedService when entry.MatchedService is { } svc:
                    if (seenServiceIds.Add(svc.Id))
                    {
                        newServices.Add(svc);
                    }
                    else
                    {
                        skippedCount++;
                    }
                    break;

                case DomainInputStatus.ValidDomain:
                    if (seenDomains.Add(entry.NormalizedDomain))
                    {
                        newDomains.Add(entry.NormalizedDomain);
                    }
                    else
                    {
                        skippedCount++;
                    }
                    break;

                case DomainInputStatus.Empty:
                    break;

                default:
                    skippedCount++;
                    break;
            }
        }

        var addedCount = newDomains.Count + newServices.Count;
        if (addedCount == 0)
        {
            InlineValidationMessage = _localizationService.GetString("BatchNoValidEntriesError");
            return;
        }

        InlineValidationMessage = string.Empty;

        var saved = await PersistMutationAsync(
            basePolicy =>
            {
                var nextBlocklist = new List<string>(newDomains.Count + basePolicy.CustomBlocklist.Count);
                var blocklistSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var domain in newDomains)
                {
                    if (blocklistSet.Add(domain))
                    {
                        nextBlocklist.Add(domain);
                    }
                }

                foreach (var existing in basePolicy.CustomBlocklist)
                {
                    if (blocklistSet.Add(existing))
                    {
                        nextBlocklist.Add(existing);
                    }
                }

                var nextServices = new List<string>(basePolicy.BlockedServiceIds);
                var serviceSet = new HashSet<string>(basePolicy.BlockedServiceIds, StringComparer.OrdinalIgnoreCase);
                foreach (var svc in newServices)
                {
                    if (serviceSet.Add(svc.Id))
                    {
                        nextServices.Add(svc.Id);
                    }
                }

                var filteredAllowlist = basePolicy.CustomAllowlist
                    .Where(allowed =>
                        !newDomains.Contains(allowed, StringComparer.OrdinalIgnoreCase) &&
                        !newServices.Any(svc => IsDomainCoveredByService(allowed, svc)))
                    .ToArray();

                return basePolicy with
                {
                    CustomBlocklist = nextBlocklist,
                    BlockedServiceIds = nextServices,
                    CustomAllowlist = filteredAllowlist
                };
            },
            successToastMessage: null,
            cancellationToken).ConfigureAwait(true);

        if (saved)
        {
            NewBlockedDomain = string.Empty;
            ShowBrowserReloadHint = true;

            if (skippedCount > 0)
            {
                InlineValidationMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    _localizationService.GetString("BatchBlockedPartialFormat"),
                    addedCount,
                    skippedCount);
            }

            var toast = string.Format(
                CultureInfo.CurrentCulture,
                _localizationService.GetString("BatchBlockedToastFormat"),
                addedCount);
            ShowSuccessFeedback(toast);
        }
    }

    private async Task<bool> PersistMutationAsync(
        Func<DevicePolicyBundle, DevicePolicyBundle> buildNextPolicy,
        string? successToastMessage,
        CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return false;
        }

        var lockAcquired = false;
        try
        {
            await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
            lockAcquired = true;
            if (_disposed)
            {
                return false;
            }

            IsBusy = true;
            StatusMessage = string.Empty;
            IsGuardianPromptVisible = false;

            if (_loadedPolicy is null)
            {
                StatusMessage = _localizationService.GetString("PolicyNotLoadedError");
                return false;
            }

            var basePolicy = _loadedPolicy;
            var candidate = buildNextPolicy(basePolicy);
            var updatedPolicy = candidate with
            {
                DnsProtectionMode = DnsProtectionMode.FamilyEnforced,
                Version = basePolicy.Version + 1,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };

            var results = await _ipcClient.RequestPolicyUpdateAsync(updatedPolicy, token: null, cancellationToken).ConfigureAwait(true);
            var firstFailure = results.FirstOrDefault(r => !r.Success);

            if (firstFailure is null && results.Count > 0)
            {
                _loadedPolicy = updatedPolicy;
                _pendingWeakeningPolicy = null;
                _pendingSuccessToast = null;
                ApplyPolicyToView(_loadedPolicy);
                if (!string.IsNullOrWhiteSpace(successToastMessage))
                {
                    ShowSuccessFeedback(successToastMessage);
                }
                return true;
            }

            if (firstFailure is not null &&
                string.Equals(firstFailure.ErrorCode, "TransitionTokenRequired", StringComparison.Ordinal))
            {
                var guardianStatus = await _ipcClient.GetGuardianStatusAsync(cancellationToken).ConfigureAwait(true);
                if (guardianStatus is null)
                {
                    ApplyPolicyToView(_loadedPolicy);
                    StatusMessage = _localizationService.GetString("StatusServiceOffline");
                    return false;
                }

                if (guardianStatus.LockMode == SelfControlLockMode.Off)
                {
                    var unlock = await _ipcClient.RequestUnlockTokenAsync(null, "Policy update from UI", cancellationToken).ConfigureAwait(true);
                    if (unlock.Success && unlock.Token is not null)
                    {
                        return await ApplyWithTokenAsync(updatedPolicy, unlock.Token, successToastMessage, cancellationToken).ConfigureAwait(true);
                    }
                }

                if (guardianStatus.LockMode == SelfControlLockMode.KeylessEmergencyOnly)
                {
                    ApplyPolicyToView(_loadedPolicy);
                    StatusMessage = _localizationService.GetString("KeylessModeWeakeningBlockedMessage");
                    return false;
                }

                if (PromptGuardianAuthorizationAsync is { } promptGuardianAsync)
                {
                    var authorized = await RunInteractiveGuardianLoopAsync(
                        promptGuardianAsync,
                        updatedPolicy,
                        guardianStatus,
                        successToastMessage,
                        cancellationToken).ConfigureAwait(true);

                    if (!authorized)
                    {
                        ApplyPolicyToView(_loadedPolicy);
                    }

                    return authorized;
                }

                // Headless / fallback path when no ContentDialog host is wired.
                _pendingWeakeningPolicy = updatedPolicy;
                _pendingSuccessToast = successToastMessage;
                ApplyPolicyToView(_loadedPolicy);
                GuardianHasPin = true;
                GuardianHasCooldown = false;
                GuardianPromptMessage = _localizationService.GetString("KeyFileRequiredForChangeMessage");
                IsGuardianPromptVisible = true;
                return false;
            }

            ApplyPolicyToView(_loadedPolicy);
            StatusMessage = FormatPolicySaveError(firstFailure?.ErrorMessage);
            return false;
        }
        catch (ObjectDisposedException) when (_disposed)
        {
            return false;
        }
        catch (OperationCanceledException)
        {
            _lastPolicyLoadedTimestampMs = -1;
            if (_loadedPolicy is not null)
            {
                ApplyPolicyToView(_loadedPolicy);
            }
            return false;
        }
        catch (Exception ex)
        {
            if (_loadedPolicy is not null)
            {
                ApplyPolicyToView(_loadedPolicy);
            }
            StatusMessage = FormatPolicySaveError(ex.Message);
            return false;
        }
        finally
        {
            if (lockAcquired)
            {
                IsBusy = false;
                ReleaseOperationLockSafely();
            }
        }
    }

    private void ReleaseOperationLockSafely()
    {
        try
        {
            _operationLock.Release();
        }
        catch (ObjectDisposedException)
        {
            // ViewModel disposed while an operation was in flight.
        }
    }

    private async Task<bool> RunInteractiveGuardianLoopAsync(
        Func<GuardianAuthorizationDialogRequest, CancellationToken, Task<GuardianAuthorizationDialogResult>> promptGuardianAsync,
        DevicePolicyBundle updatedPolicy,
        GuardianStatusDto guardianStatus,
        string? successToastMessage,
        CancellationToken cancellationToken)
    {
        var isError = false;
        var message = _localizationService.GetString("KeyFileRequiredForChangeMessage");

        while (!cancellationToken.IsCancellationRequested && !_disposed && PromptGuardianAuthorizationAsync is not null)
        {
            var request = new GuardianAuthorizationDialogRequest(
                HasPin: true,
                HasCooldown: false,
                HasPendingUnlock: false,
                RemainingSeconds: 0,
                Message: message,
                IsError: isError);

            var dialogResult = await promptGuardianAsync(request, cancellationToken).ConfigureAwait(true);
            if (!dialogResult.Confirmed)
            {
                return false;
            }

            var unlock = await _ipcClient.RequestUnlockTokenAsync(
                string.IsNullOrWhiteSpace(dialogResult.Pin) ? null : dialogResult.Pin,
                "Authorized policy update from UI",
                cancellationToken).ConfigureAwait(true);

            if (unlock.Success && unlock.Token is not null)
            {
                return await ApplyWithTokenAsync(updatedPolicy, unlock.Token, successToastMessage, cancellationToken).ConfigureAwait(true);
            }

            isError = true;
            message = unlock.Status == "InvalidKeyFile"
                ? _localizationService.GetString("KeyFileInvalidError")
                : unlock.ErrorMessage ?? _localizationService.GetString("PolicySaveFailed");
        }

        return false;
    }

    private async Task<bool> ApplyWithTokenAsync(
        DevicePolicyBundle policy,
        ProtectionTransitionToken token,
        string? successToastMessage,
        CancellationToken cancellationToken)
    {
        var results = await _ipcClient.RequestPolicyUpdateAsync(policy, token, cancellationToken).ConfigureAwait(true);
        var firstFailure = results.FirstOrDefault(r => !r.Success);
        if (firstFailure is null && results.Count > 0)
        {
            _loadedPolicy = policy;
            _pendingWeakeningPolicy = null;
            _pendingSuccessToast = null;
            IsGuardianPromptVisible = false;
            ApplyPolicyToView(_loadedPolicy);
            ShowSuccessFeedback(successToastMessage ?? _localizationService.GetString("PolicySavedSuccess"));
            return true;
        }

        if (_loadedPolicy is not null)
        {
            ApplyPolicyToView(_loadedPolicy);
        }

        StatusMessage = FormatPolicySaveError(firstFailure?.ErrorMessage);
        return false;
    }

    private void ApplyPolicyToView(DevicePolicyBundle policy)
    {
        var previousSuppress = _suppressAutoSave;
        _suppressAutoSave = true;
        try
        {
            SelectedDnsProvider = policy.FamilyDnsProvider == FamilyDnsProvider.Custom
                ? FamilyDnsProvider.CloudflareFamily
                : policy.FamilyDnsProvider;

            var localDns = policy.EffectiveLocalDns;
            var net = policy.EffectiveNetworkShield;
            var browser = policy.EffectiveBrowserShield;
            var proc = policy.EffectiveProcessGuard;

            IsLocalDnsEnabled = localDns.Enabled;
            IsLocalDnsDisabledWarningVisible = !localDns.Enabled;
            IsBlockDirectDnsPort53 = net.BlockDirectDnsPort53;
            IsBlockDotPort853 = net.BlockDnsOverTlsPort853;
            IsBlockPublicDoh = net.BlockKnownPublicDohServers;
            IsBlockCommonVpnPorts = net.BlockCommonVpnPorts;

            IsIncognitoBlocked = policy.BrowserIncognitoBlocked;
            IsSafeSearchEnforced = policy.SafeSearchEnforced;
            SelectedYouTubeLevel = policy.YouTubeRestrictedLevel;
            IsBlockVpnExtensions = browser.BlockKnownVpnExtensions;
            IsBlockBraveTor = browser.BlockBraveTor;
            IsProcessGuardEnabled = proc.Enabled;
            IsCurfewEnabled = policy.CurfewConfig.Enabled;
            CurfewStartTime = policy.CurfewConfig.StartTime.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
            CurfewEndTime = policy.CurfewConfig.EndTime.ToString(@"hh\:mm", CultureInfo.InvariantCulture);

            var blockedServices = new HashSet<string>(policy.BlockedServiceIds, StringComparer.OrdinalIgnoreCase);
            foreach (var featured in FeaturedServices)
            {
                featured.IsBlocked = blockedServices.Contains(featured.Id);
            }

            UpdateSuggestionsForInput(NewBlockedDomain);
            RebuildFilteredBlockedDomains();
            RebuildFilteredAllowedDomains();
        }
        finally
        {
            _suppressAutoSave = previousSuppress;
        }
    }

    private void UpdateSuggestionsForInput(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            Suggestions.ReplaceAll([]);
            LiveInputPreviewMessage = string.Empty;
            return;
        }

        var blockedServices = _loadedPolicy is not null
            ? new HashSet<string>(_loadedPolicy.BlockedServiceIds, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var matchedServices = PopularSiteCatalog.Search(rawInput).Take(6);
        var suggestionItems = matchedServices.Select(service =>
        {
            var isBlocked = blockedServices.Contains(service.Id);
            var subtitle = isBlocked
                ? $"{service.PrimaryDomain} • {_localizationService.GetString("SuggestionAlreadyBlocked")}"
                : $"{service.PrimaryDomain} • {_localizationService.GetString("SuggestionBlockFullPlatform")}";

            return new SiteSuggestionItem(
                Key: service.Id,
                Title: GetLocalizedServiceName(service),
                Subtitle: subtitle,
                Icon: QuickBlockServiceViewModel.MapIconKey(service.IconKey),
                IsAlreadyBlocked: isBlocked,
                Service: service);
        });

        Suggestions.ReplaceAll(suggestionItems);

        var analysis = DomainInputAnalyzer.AnalyzeSingle(rawInput);
        if (analysis.Status == DomainInputStatus.MatchedService &&
            analysis.HadSubpagePath &&
            analysis.MatchedService is { } matched)
        {
            LiveInputPreviewMessage = string.Format(
                CultureInfo.CurrentCulture,
                _localizationService.GetString("LivePreviewFullServiceFormat"),
                GetLocalizedServiceName(matched));
        }
        else if (analysis.Status == DomainInputStatus.ValidDomain && analysis.HadSubpagePath)
        {
            LiveInputPreviewMessage = string.Format(
                CultureInfo.CurrentCulture,
                _localizationService.GetString("LivePreviewFullDomainFormat"),
                analysis.NormalizedDomain);
        }
        else
        {
            LiveInputPreviewMessage = string.Empty;
        }
    }

    private void RebuildFilteredBlockedDomains()
    {
        if (_loadedPolicy is null)
        {
            FilteredBlockedDomains.ReplaceAll([]);
            IsBlockedListEmpty = true;
            ShowBlockedListSearch = false;
            BlockedItemsCountText = "0";
            return;
        }

        var allItems = new List<BlockedSiteItemViewModel>();

        // Custom domains are stored newest-first (inserted at index 0), so keep them at the top.
        foreach (var domain in _loadedPolicy.CustomBlocklist)
        {
            allItems.Add(new BlockedSiteItemViewModel(
                Domain: domain,
                DisplayTitle: domain,
                SecondaryLabel: null,
                BadgeGlyph: BlockedSiteItemViewModel.CreateBadgeGlyph(domain),
                IsServiceBundle: false,
                ServiceId: null,
                Icon: SymbolRegular.Globe24));
        }

        // Active extended (non-featured) platforms appear as bundle entries.
        foreach (var serviceId in _loadedPolicy.BlockedServiceIds)
        {
            var service = PopularSiteCatalog.FindById(serviceId);
            if (service is null || service.IsFeatured)
            {
                continue;
            }

            var displayTitle = GetLocalizedServiceName(service);
            var secondary = string.Format(
                CultureInfo.CurrentCulture,
                _localizationService.GetString("ExtendedServiceLabelFormat"),
                service.Domains.Count);

            allItems.Add(new BlockedSiteItemViewModel(
                Domain: service.PrimaryDomain,
                DisplayTitle: displayTitle,
                SecondaryLabel: secondary,
                BadgeGlyph: BlockedSiteItemViewModel.CreateBadgeGlyph(service.PrimaryDomain),
                IsServiceBundle: true,
                ServiceId: service.Id,
                Icon: QuickBlockServiceViewModel.MapIconKey(service.IconKey)));
        }

        var totalCount = allItems.Count;
        IsBlockedListEmpty = totalCount == 0;
        ShowBlockedListSearch = totalCount > 5;
        BlockedItemsCountText = totalCount.ToString(CultureInfo.CurrentCulture);

        if (!ShowBlockedListSearch && !string.IsNullOrEmpty(BlockedListSearchQuery))
        {
            _suppressBlockedListSearchRebuild = true;
            try
            {
                BlockedListSearchQuery = string.Empty;
            }
            finally
            {
                _suppressBlockedListSearchRebuild = false;
            }
        }

        if (string.IsNullOrWhiteSpace(BlockedListSearchQuery))
        {
            FilteredBlockedDomains.ReplaceAll(allItems);
            return;
        }

        var query = BlockedListSearchQuery.Trim();
        var filtered = allItems.Where(item =>
            item.Domain.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.DisplayTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(item.SecondaryLabel) &&
             item.SecondaryLabel.Contains(query, StringComparison.OrdinalIgnoreCase)));

        FilteredBlockedDomains.ReplaceAll(filtered);
    }

    private void RebuildFilteredAllowedDomains()
    {
        if (_loadedPolicy is null)
        {
            FilteredAllowedDomains.ReplaceAll([]);
            return;
        }

        var items = _loadedPolicy.CustomAllowlist.Select(domain => new BlockedSiteItemViewModel(
            Domain: domain,
            DisplayTitle: domain,
            SecondaryLabel: null,
            BadgeGlyph: BlockedSiteItemViewModel.CreateBadgeGlyph(domain),
            IsServiceBundle: false,
            ServiceId: null,
            Icon: SymbolRegular.CheckmarkCircle24));

        FilteredAllowedDomains.ReplaceAll(items);
    }

    private void ShowSuccessFeedback(string message)
    {
        StatusMessage = message;
        _snackbarService?.Show(
            _localizationService.GetString("SelfControlTitle"),
            message,
            ControlAppearance.Success,
            new SymbolIcon(SymbolRegular.CheckmarkCircle24),
            TimeSpan.FromSeconds(3));
    }

    private string GetLocalizedServiceName(PopularSiteService service) =>
        _localizationService.CurrentLanguage == SupportedLanguage.Arabic
            ? service.ArabicName
            : service.EnglishName;

    private static bool IsDomainCoveredByService(string domain, PopularSiteService service)
    {
        var normalized = domain.Trim().TrimEnd('.').ToLowerInvariant();
        foreach (var serviceDomain in service.Domains)
        {
            if (normalized.Equals(serviceDomain, StringComparison.OrdinalIgnoreCase) ||
                (normalized.Length > serviceDomain.Length &&
                 normalized.EndsWith(serviceDomain, StringComparison.OrdinalIgnoreCase) &&
                 normalized[normalized.Length - serviceDomain.Length - 1] == '.'))
            {
                return true;
            }
        }

        return false;
    }

    private string FormatPolicySaveError(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage))
        {
            return _localizationService.GetString("PolicySaveFailed");
        }

        var isolatedError = $"\u2066{errorMessage.Trim()}\u2069";
        var format = _localizationService.GetString("PolicySaveFailedDetailsFormat");
        return format.Contains("{0}", StringComparison.Ordinal)
            ? string.Format(CultureInfo.CurrentCulture, format, isolatedError)
            : $"{_localizationService.GetString("PolicySaveFailed")} {isolatedError}";
    }
}

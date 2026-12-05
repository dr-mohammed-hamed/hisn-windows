using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hisn.Core.Models;
using Hisn.Ipc.Contracts;
using Hisn.UI.Collections;
using Hisn.UI.Services;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace Hisn.UI.ViewModels;

public sealed record DnsProviderOption(FamilyDnsProvider Value, string Label);

public sealed record YouTubeLevelOption(YouTubeRestrictedLevel Value, string Label);

public sealed partial class SelfControlViewModel : ObservableObject, IDisposable
{
    private static readonly string[] CommonDistractionDomains =
    [
        "reddit.com",
        "x.com",
        "tumblr.com",
        "9gag.com"
    ];

    private readonly IIpcClient _ipcClient;
    private readonly LocalizationService _localizationService;
    private readonly ISnackbarService? _snackbarService;
    private readonly SemaphoreSlim _operationLock = new(1, 1);
    private DevicePolicyBundle? _loadedPolicy;
    private DevicePolicyBundle? _pendingWeakeningPolicy;

    public event EventHandler? PinInputCleared;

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

    // Custom Lists
    [ObservableProperty]
    private string _newBlockedDomain = string.Empty;

    [ObservableProperty]
    private string _newAllowedDomain = string.Empty;

    // Guardian Prompt State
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
    private bool _isBusy;

    [ObservableProperty]
    private bool _hasUnsavedChanges;

    public ObservableCollection<DnsProviderOption> DnsProviders { get; } =
    [
        new(FamilyDnsProvider.CloudflareFamily, "Cloudflare Family (1.1.1.3)"),
        new(FamilyDnsProvider.CleanBrowsingFamily, "CleanBrowsing Family (185.228.168.168)"),
        new(FamilyDnsProvider.ControlDFamily, "Control D Family (76.76.2.2)"),
        new(FamilyDnsProvider.AdGuardFamily, "AdGuard Family (94.140.14.15)")
    ];

    public ObservableCollection<YouTubeLevelOption> YouTubeLevels { get; } = [];

    public RangeObservableCollection<string> BlockedDomains { get; } = [];

    public RangeObservableCollection<string> AllowedDomains { get; } = [];

    public SelfControlViewModel(
        IIpcClient ipcClient,
        LocalizationService localizationService,
        ISnackbarService? snackbarService = null)
    {
        _ipcClient = ipcClient ?? throw new ArgumentNullException(nameof(ipcClient));
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        _snackbarService = snackbarService;
        RebuildYouTubeLevels();
        _localizationService.LanguageChanged += (_, _) => RebuildYouTubeLevels();
        BlockedDomains.CollectionChanged += (_, _) => UpdateDirtyState();
        AllowedDomains.CollectionChanged += (_, _) => UpdateDirtyState();
    }

    partial void OnSelectedDnsProviderChanged(FamilyDnsProvider value) => UpdateDirtyState();
    partial void OnIsLocalDnsEnabledChanged(bool value) => UpdateDirtyState();
    partial void OnIsBlockDirectDnsPort53Changed(bool value) => UpdateDirtyState();
    partial void OnIsBlockDotPort853Changed(bool value) => UpdateDirtyState();
    partial void OnIsBlockPublicDohChanged(bool value) => UpdateDirtyState();
    partial void OnIsBlockCommonVpnPortsChanged(bool value) => UpdateDirtyState();
    partial void OnIsIncognitoBlockedChanged(bool value) => UpdateDirtyState();
    partial void OnIsSafeSearchEnforcedChanged(bool value) => UpdateDirtyState();
    partial void OnSelectedYouTubeLevelChanged(YouTubeRestrictedLevel value) => UpdateDirtyState();
    partial void OnIsBlockVpnExtensionsChanged(bool value) => UpdateDirtyState();
    partial void OnIsBlockBraveTorChanged(bool value) => UpdateDirtyState();
    partial void OnIsProcessGuardEnabledChanged(bool value) => UpdateDirtyState();

    private void UpdateDirtyState()
    {
        if (_loadedPolicy is null)
        {
            HasUnsavedChanges = false;
            return;
        }

        var loadedDns = _loadedPolicy.FamilyDnsProvider == FamilyDnsProvider.Custom
            ? FamilyDnsProvider.CloudflareFamily
            : _loadedPolicy.FamilyDnsProvider;
        var localDns = _loadedPolicy.EffectiveLocalDns;
        var net = _loadedPolicy.EffectiveNetworkShield;
        var browser = _loadedPolicy.EffectiveBrowserShield;
        var proc = _loadedPolicy.EffectiveProcessGuard;

        HasUnsavedChanges =
            SelectedDnsProvider != loadedDns ||
            IsLocalDnsEnabled != localDns.Enabled ||
            IsBlockDirectDnsPort53 != net.BlockDirectDnsPort53 ||
            IsBlockDotPort853 != net.BlockDnsOverTlsPort853 ||
            IsBlockPublicDoh != net.BlockKnownPublicDohServers ||
            IsBlockCommonVpnPorts != net.BlockCommonVpnPorts ||
            IsIncognitoBlocked != _loadedPolicy.BrowserIncognitoBlocked ||
            IsSafeSearchEnforced != _loadedPolicy.SafeSearchEnforced ||
            SelectedYouTubeLevel != _loadedPolicy.YouTubeRestrictedLevel ||
            IsBlockVpnExtensions != browser.BlockKnownVpnExtensions ||
            IsBlockBraveTor != browser.BlockBraveTor ||
            IsProcessGuardEnabled != proc.Enabled ||
            !BlockedDomains.SequenceEqual(_loadedPolicy.CustomBlocklist, StringComparer.OrdinalIgnoreCase) ||
            !AllowedDomains.SequenceEqual(_loadedPolicy.CustomAllowlist, StringComparer.OrdinalIgnoreCase);
    }

    private void RebuildYouTubeLevels()
    {
        var current = SelectedYouTubeLevel;
        YouTubeLevels.Clear();
        YouTubeLevels.Add(new(YouTubeRestrictedLevel.Strict, _localizationService.GetString("YouTubeLevelStrict")));
        YouTubeLevels.Add(new(YouTubeRestrictedLevel.Moderate, _localizationService.GetString("YouTubeLevelModerate")));
        YouTubeLevels.Add(new(YouTubeRestrictedLevel.Disabled, _localizationService.GetString("YouTubeLevelDisabled")));
        SelectedYouTubeLevel = current;
    }

    [RelayCommand]
    private async Task LoadPolicyAsync(CancellationToken cancellationToken)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        try
        {
            var snapshot = await _ipcClient.GetProtectionSnapshotAsync(cancellationToken).ConfigureAwait(true);
            if (snapshot?.ActivePolicy is { } p)
            {
                _loadedPolicy = p;
                SelectedDnsProvider = p.FamilyDnsProvider == FamilyDnsProvider.Custom
                    ? FamilyDnsProvider.CloudflareFamily
                    : p.FamilyDnsProvider;

                var localDns = p.EffectiveLocalDns;
                var net = p.EffectiveNetworkShield;
                var browser = p.EffectiveBrowserShield;
                var proc = p.EffectiveProcessGuard;

                IsLocalDnsEnabled = localDns.Enabled;
                IsBlockDirectDnsPort53 = net.BlockDirectDnsPort53;
                IsBlockDotPort853 = net.BlockDnsOverTlsPort853;
                IsBlockPublicDoh = net.BlockKnownPublicDohServers;
                IsBlockCommonVpnPorts = net.BlockCommonVpnPorts;

                IsIncognitoBlocked = p.BrowserIncognitoBlocked;
                IsSafeSearchEnforced = p.SafeSearchEnforced;
                SelectedYouTubeLevel = p.YouTubeRestrictedLevel;
                IsBlockVpnExtensions = browser.BlockKnownVpnExtensions;
                IsBlockBraveTor = browser.BlockBraveTor;
                IsProcessGuardEnabled = proc.Enabled;

                BlockedDomains.ReplaceAll(p.CustomBlocklist);
                AllowedDomains.ReplaceAll(p.CustomAllowlist);
                UpdateDirtyState();
            }
            else
            {
                StatusMessage = _localizationService.GetString("StatusServiceOffline");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        finally
        {
            IsBusy = false;
            _operationLock.Release();
        }
    }

    [RelayCommand]
    private void AddBlockedDomain()
    {
        var normalized = NormalizeDomainInput(NewBlockedDomain);
        if (!string.IsNullOrWhiteSpace(normalized) &&
            !BlockedDomains.Contains(normalized, StringComparer.OrdinalIgnoreCase))
        {
            BlockedDomains.Add(normalized);
        }

        NewBlockedDomain = string.Empty;
    }

    [RelayCommand]
    private void RemoveBlockedDomain(string? domain)
    {
        if (!string.IsNullOrWhiteSpace(domain))
        {
            BlockedDomains.Remove(domain);
        }
    }

    [RelayCommand]
    private void AddCommonTriggersPreset()
    {
        foreach (var domain in CommonDistractionDomains)
        {
            if (!BlockedDomains.Contains(domain, StringComparer.OrdinalIgnoreCase))
            {
                BlockedDomains.Add(domain);
            }
        }
    }

    [RelayCommand]
    private void AddAllowedDomain()
    {
        var normalized = NormalizeDomainInput(NewAllowedDomain);
        if (!string.IsNullOrWhiteSpace(normalized) &&
            !AllowedDomains.Contains(normalized, StringComparer.OrdinalIgnoreCase))
        {
            AllowedDomains.Add(normalized);
        }

        NewAllowedDomain = string.Empty;
    }

    [RelayCommand]
    private void RemoveAllowedDomain(string? domain)
    {
        if (!string.IsNullOrWhiteSpace(domain))
        {
            AllowedDomains.Remove(domain);
        }
    }

    [RelayCommand]
    private async Task SavePolicyAsync(CancellationToken cancellationToken)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        StatusMessage = string.Empty;
        IsGuardianPromptVisible = false;

        try
        {
            if (_loadedPolicy is null)
            {
                StatusMessage = _localizationService.GetString("PolicyNotLoadedError");
                return;
            }

            var updatedPolicy = BuildUpdatedPolicy(_loadedPolicy);
            var results = await _ipcClient.RequestPolicyUpdateAsync(updatedPolicy, token: null, cancellationToken).ConfigureAwait(true);
            var firstFailure = results.FirstOrDefault(r => !r.Success);

            if (firstFailure is null && results.Count > 0)
            {
                _loadedPolicy = updatedPolicy;
                _pendingWeakeningPolicy = null;
                UpdateDirtyState();
                StatusMessage = _localizationService.GetString("PolicySavedSuccess");
                _snackbarService?.Show(
                    _localizationService.GetString("SelfControlTitle"),
                    StatusMessage,
                    ControlAppearance.Success,
                    new SymbolIcon(SymbolRegular.CheckmarkCircle24),
                    TimeSpan.FromSeconds(3));
                return;
            }

            if (firstFailure is not null &&
                string.Equals(firstFailure.ErrorCode, "TransitionTokenRequired", StringComparison.Ordinal))
            {
                _pendingWeakeningPolicy = updatedPolicy;
                var guardianStatus = await _ipcClient.GetGuardianStatusAsync(cancellationToken).ConfigureAwait(true);
                if (guardianStatus is null)
                {
                    StatusMessage = _localizationService.GetString("StatusServiceOffline");
                    return;
                }

                if (!guardianStatus.HasPin && guardianStatus.CooldownMinutes == 0)
                {
                    // Easy/Standard mode: immediately claim token and apply.
                    var unlock = await _ipcClient.RequestUnlockTokenAsync(null, "Policy update from UI", cancellationToken).ConfigureAwait(true);
                    if (unlock.Success && unlock.Token is not null)
                    {
                        await ApplyWithTokenAsync(updatedPolicy, unlock.Token, cancellationToken).ConfigureAwait(true);
                        return;
                    }
                }

                GuardianHasPin = guardianStatus.HasPin;
                GuardianHasCooldown = guardianStatus.CooldownMinutes > 0;
                GuardianPromptMessage = guardianStatus.HasPendingUnlock
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        _localizationService.GetString("CooldownRemainingFormat"),
                        guardianStatus.RemainingSeconds)
                    : _localizationService.GetString("GuardianAuthRequiredPrompt");
                IsGuardianPromptVisible = true;
            }
            else
            {
                StatusMessage = FormatPolicySaveError(firstFailure?.ErrorMessage);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        finally
        {
            IsBusy = false;
            _operationLock.Release();
        }
    }

    [RelayCommand]
    private async Task AuthorizeAndSaveAsync(CancellationToken cancellationToken)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsBusy = true;
        try
        {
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
                await ApplyWithTokenAsync(_pendingWeakeningPolicy, unlock.Token, cancellationToken).ConfigureAwait(true);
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
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled
        }
        finally
        {
            IsBusy = false;
            _operationLock.Release();
        }
    }

    public void Dispose() => _operationLock.Dispose();

    private async Task ApplyWithTokenAsync(
        DevicePolicyBundle policy,
        ProtectionTransitionToken token,
        CancellationToken cancellationToken)
    {
        var results = await _ipcClient.RequestPolicyUpdateAsync(policy, token, cancellationToken).ConfigureAwait(true);
        var firstFailure = results.FirstOrDefault(r => !r.Success);
        if (firstFailure is null && results.Count > 0)
        {
            _loadedPolicy = policy;
            _pendingWeakeningPolicy = null;
            IsGuardianPromptVisible = false;
            UpdateDirtyState();
            StatusMessage = _localizationService.GetString("PolicySavedSuccess");
            _snackbarService?.Show(
                _localizationService.GetString("SelfControlTitle"),
                StatusMessage,
                ControlAppearance.Success,
                new SymbolIcon(SymbolRegular.CheckmarkCircle24),
                TimeSpan.FromSeconds(3));
        }
        else
        {
            StatusMessage = FormatPolicySaveError(firstFailure?.ErrorMessage);
        }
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

    private DevicePolicyBundle BuildUpdatedPolicy(DevicePolicyBundle basePolicy)
    {
        var baseNet = basePolicy.EffectiveNetworkShield;
        var baseBrowser = basePolicy.EffectiveBrowserShield;
        var baseLocalDns = basePolicy.EffectiveLocalDns;
        var baseProc = basePolicy.EffectiveProcessGuard;

        return basePolicy with
        {
            DnsProtectionMode = DnsProtectionMode.FamilyEnforced,
            FamilyDnsProvider = SelectedDnsProvider,
            CustomBlocklist = [.. BlockedDomains],
            CustomAllowlist = [.. AllowedDomains],
            BrowserIncognitoBlocked = IsIncognitoBlocked,
            SafeSearchEnforced = IsSafeSearchEnforced,
            YouTubeRestrictedLevel = SelectedYouTubeLevel,
            NetworkShield = baseNet with
            {
                BlockDirectDnsPort53 = IsBlockDirectDnsPort53,
                BlockDnsOverTlsPort853 = IsBlockDotPort853,
                BlockKnownPublicDohServers = IsBlockPublicDoh,
                BlockCommonVpnPorts = IsBlockCommonVpnPorts
            },
            BrowserShield = baseBrowser with
            {
                BlockKnownVpnExtensions = IsBlockVpnExtensions,
                BlockBraveTor = IsBlockBraveTor
            },
            LocalDns = baseLocalDns with
            {
                Enabled = IsLocalDnsEnabled,
                EnforceUniversalSafeSearchDns = IsSafeSearchEnforced
            },
            ProcessGuard = baseProc with
            {
                Enabled = IsProcessGuardEnabled
            },
            Version = basePolicy.Version + 1,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
    }

    private static string NormalizeDomainInput(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var trimmed = raw.Trim().ToLowerInvariant();
        if (trimmed.StartsWith("https://", StringComparison.Ordinal))
        {
            trimmed = trimmed[8..];
        }
        else if (trimmed.StartsWith("http://", StringComparison.Ordinal))
        {
            trimmed = trimmed[7..];
        }

        var slashIdx = trimmed.IndexOfAny(['/', '?', '#']);
        if (slashIdx >= 0)
        {
            trimmed = trimmed[..slashIdx];
        }

        return trimmed.Trim('.');
    }
}

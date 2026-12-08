using System.Globalization;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hisn.Core.Models;
using Hisn.Ipc.Contracts;
using Hisn.Ipc.Dtos;
using Hisn.UI.Collections;
using Hisn.UI.Services;
using Wpf.Ui.Controls;

namespace Hisn.UI.ViewModels;

public enum AppRestrictionMode
{
    Allowed = 0,
    BlockInternetOnly = 1,
    BlockLaunchCompletely = 2
}

public sealed record AppRestrictionModeOption(AppRestrictionMode Mode, string Label);

public sealed partial class AppRowViewModel : ObservableObject
{
    private readonly LocalizationService _localizationService;
    private int _iconLoadRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(StatusTone))]
    private bool _isAllowed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(StatusTone))]
    private AppRestrictionMode _restrictionMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAppIcon))]
    private ImageSource? _appIcon;

    [ObservableProperty]
    private bool _showTechnicalDetails;

    public string NormalizedPath { get; }
    public string DisplayName { get; }
    public AppTrustTier TrustTier { get; }
    public AppCategory Category { get; }
    public string? IconCachePath { get; }
    public bool IsRunning { get; }
    public AppSignatureStatus SignatureStatus { get; }
    public string? PublisherName { get; }
    public string? WarningReasonKey { get; }
    public string? PackageFamilyName { get; }
    public string? PinnedPublisher { get; set; }
    public bool IsManuallyAdded { get; set; }

    public bool HasAppIcon => AppIcon is not null;
    public bool IsImmutable => TrustTier == AppTrustTier.ImmutableLifeline;
    public bool IsToggleEnabled => !IsImmutable;
    public bool IsMsixPackage => !string.IsNullOrWhiteSpace(PackageFamilyName) || NormalizedPath.StartsWith("msix://", StringComparison.OrdinalIgnoreCase);
    public bool CanBlockLaunch => !IsImmutable && !IsMsixPackage && !string.IsNullOrWhiteSpace(GetProcessName());
    public bool IsDefaultWarning => TrustTier == AppTrustTier.DefaultAllowedWithWarning;
    public bool HasTrustBadge => TrustTier != AppTrustTier.UserManaged;
    public bool HasCategoryBadge => Category != AppCategory.DesktopApp;
    public bool IsSigned => SignatureStatus == AppSignatureStatus.ValidSigned && !string.IsNullOrWhiteSpace(PublisherName);

    public string StatusBadgeText => RestrictionMode switch
    {
        AppRestrictionMode.Allowed => _localizationService.GetString("AppModeAllowed"),
        AppRestrictionMode.BlockInternetOnly => _localizationService.GetString("AppModeBlockInternet"),
        AppRestrictionMode.BlockLaunchCompletely => _localizationService.GetString("AppModeBlockLaunch"),
        _ => _localizationService.GetString("AppsStatusBlocked")
    };

    public IReadOnlyList<AppRestrictionModeOption> AvailableRestrictionModes
    {
        get
        {
            var options = new List<AppRestrictionModeOption>(3)
            {
                new(AppRestrictionMode.Allowed, _localizationService.GetString("AppModeAllowed")),
                new(AppRestrictionMode.BlockInternetOnly, _localizationService.GetString("AppModeBlockInternet"))
            };

            if (CanBlockLaunch)
            {
                options.Add(new(AppRestrictionMode.BlockLaunchCompletely, _localizationService.GetString("AppModeBlockLaunch")));
            }

            return options;
        }
    }

    public string? GetProcessName()
    {
        if (IsMsixPackage || string.IsNullOrWhiteSpace(NormalizedPath))
        {
            return null;
        }

        var name = Path.GetFileNameWithoutExtension(NormalizedPath);
        return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
    }

    public SymbolRegular RowIcon => TrustTier switch
    {
        AppTrustTier.ImmutableLifeline => SymbolRegular.ShieldLock24,
        AppTrustTier.DefaultAllowedWithWarning => SymbolRegular.Warning24,
        _ => Category switch
        {
            AppCategory.BackgroundOrCli => SymbolRegular.WindowConsole20,
            AppCategory.SystemComponent => SymbolRegular.Settings24,
            _ => SymbolRegular.Apps24
        }
    };

    public string StatusTone => RestrictionMode switch
    {
        AppRestrictionMode.Allowed => "Success",
        AppRestrictionMode.BlockInternetOnly => "Warning",
        _ => "Error"
    };

    public string TrustTone => IsImmutable ? "Info" : "Warning";

    public string TrustBadgeText => TrustTier switch
    {
        AppTrustTier.ImmutableLifeline => _localizationService.GetString("AppsBadgeImmutable"),
        AppTrustTier.DefaultAllowedWithWarning => _localizationService.GetString("AppsBadgeDefaultWarning"),
        _ => string.Empty
    };

    public string CategoryBadgeText => Category switch
    {
        AppCategory.BackgroundOrCli => _localizationService.GetString("AppsBadgeCategoryBackground"),
        AppCategory.SystemComponent => _localizationService.GetString("AppsBadgeCategorySystem"),
        _ => string.Empty
    };

    public string SignatureBadgeText => IsSigned
        ? string.Format(
            CultureInfo.CurrentCulture,
            _localizationService.GetString("AppsBadgeSignedFormat"),
            PublisherName)
        : _localizationService.GetString("AppsBadgeUnsigned");

    public string RowTechnicalToolTip => $"{NormalizedPath}\n{SignatureBadgeText}";

    public AppRowViewModel(
        ManagedAppItemDto dto,
        LocalizationService localizationService,
        string? pinnedPublisher = null,
        bool isManuallyAdded = false,
        AppRestrictionMode? initialMode = null)
    {
        ArgumentNullException.ThrowIfNull(dto);
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));

        NormalizedPath = dto.NormalizedPath;
        DisplayName = dto.DisplayName;
        TrustTier = dto.TrustTier;
        Category = dto.Category;
        IconCachePath = dto.IconCachePath;
        PackageFamilyName = dto.PackageFamilyName;
        _restrictionMode = initialMode ?? (dto.IsAllowed ? AppRestrictionMode.Allowed : AppRestrictionMode.BlockInternetOnly);
        _isAllowed = _restrictionMode == AppRestrictionMode.Allowed;
        IsRunning = dto.IsRunning;
        SignatureStatus = dto.SignatureStatus;
        PublisherName = dto.PublisherName;
        WarningReasonKey = dto.WarningReasonKey;
        PinnedPublisher = pinnedPublisher;
        IsManuallyAdded = isManuallyAdded;
    }

    partial void OnRestrictionModeChanged(AppRestrictionMode value)
    {
        var shouldBeAllowed = value == AppRestrictionMode.Allowed;
        if (_isAllowed != shouldBeAllowed)
        {
            IsAllowed = shouldBeAllowed;
        }
    }

    partial void OnIsAllowedChanged(bool value)
    {
        if (value && _restrictionMode != AppRestrictionMode.Allowed)
        {
            RestrictionMode = AppRestrictionMode.Allowed;
        }
        else if (!value && _restrictionMode == AppRestrictionMode.Allowed)
        {
            RestrictionMode = AppRestrictionMode.BlockInternetOnly;
        }
    }

    public bool TryMarkIconLoadRequested() =>
        Interlocked.CompareExchange(ref _iconLoadRequested, 1, 0) == 0;

    public void ResetIconLoadRequested() =>
        Interlocked.Exchange(ref _iconLoadRequested, 0);

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(AvailableRestrictionModes));
        OnPropertyChanged(nameof(TrustBadgeText));
        OnPropertyChanged(nameof(CategoryBadgeText));
        OnPropertyChanged(nameof(SignatureBadgeText));
        OnPropertyChanged(nameof(RowTechnicalToolTip));
    }
}

public sealed partial class AppManagementViewModel : ObservableObject, IDisposable
{
    public const string FilterApps = "Apps";
    public const string FilterBackground = "Background";
    public const string FilterAll = "All";
    public const string FilterAllowed = "Allowed";
    public const string FilterBlocked = "Blocked";
    public const string FilterSystem = "System";

    private const long CacheValidityMilliseconds = 60_000;

    private readonly IIpcClient _ipcClient;
    private readonly LocalizationService _localizationService;
    private readonly AppIconLoaderService? _iconLoader;
    private readonly SemaphoreSlim _operationLock = new(1, 1);
    private readonly List<AppRowViewModel> _allApps = [];
    private DevicePolicyBundle? _loadedPolicy;
    private DevicePolicyBundle? _pendingWeakeningPolicy;
    private long _lastLoadedTimestampMs = -1;

    [ObservableProperty]
    private bool _blockNewAppsByDefault;

    public Func<string, string, CancellationToken, Task<(bool Confirmed, string? KeyFileContent)>>? PromptKeyFileAsync { get; set; }

    [ObservableProperty]
    private bool _requireGuardianForWeakening;

    [ObservableProperty]
    private bool _isGuardianPromptVisible;

    [ObservableProperty]
    private bool _guardianHasPin;

    [ObservableProperty]
    private string _guardianPinInput = string.Empty;

    [ObservableProperty]
    private string _guardianPromptMessage = string.Empty;

    public event EventHandler? PinInputCleared;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCrossCategorySearchActive))]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterApps))]
    [NotifyPropertyChangedFor(nameof(IsFilterBackground))]
    [NotifyPropertyChangedFor(nameof(IsFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsFilterAllowed))]
    [NotifyPropertyChangedFor(nameof(IsFilterBlocked))]
    [NotifyPropertyChangedFor(nameof(IsFilterSystem))]
    private string _selectedFilter = FilterApps;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isInitialLoading;

    [ObservableProperty]
    private bool _isRefreshing;

    [ObservableProperty]
    private bool _hasLoadError;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _hasNoFilteredApps;

    [ObservableProperty]
    private int _desktopAppsCount;

    [ObservableProperty]
    private int _backgroundAppsCount;

    [ObservableProperty]
    private int _systemAppsCount;

    [ObservableProperty]
    private int _totalAppsCount;

    [ObservableProperty]
    private int _allowedAppsCount;

    [ObservableProperty]
    private int _blockedAppsCount;

    [ObservableProperty]
    private bool _showAdvancedCategories;

    [ObservableProperty]
    private bool _showTechnicalRowDetails;

    public RangeObservableCollection<AppRowViewModel> FilteredApps { get; } = [];

    public bool IsCrossCategorySearchActive => !string.IsNullOrWhiteSpace(SearchQuery);
    public bool IsFilterApps => string.Equals(SelectedFilter, FilterApps, StringComparison.OrdinalIgnoreCase);
    public bool IsFilterBackground => string.Equals(SelectedFilter, FilterBackground, StringComparison.OrdinalIgnoreCase);
    public bool IsFilterAll => string.Equals(SelectedFilter, FilterAll, StringComparison.OrdinalIgnoreCase);
    public bool IsFilterAllowed => string.Equals(SelectedFilter, FilterAllowed, StringComparison.OrdinalIgnoreCase);
    public bool IsFilterBlocked => string.Equals(SelectedFilter, FilterBlocked, StringComparison.OrdinalIgnoreCase);
    public bool IsFilterSystem => string.Equals(SelectedFilter, FilterSystem, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Confirmation callback invoked when blocking a <see cref="AppTrustTier.DefaultAllowedWithWarning"/> app.
    /// Parameters: (dialogTitle, dialogBody). Returns true to proceed with blocking.
    /// </summary>
    public Func<string, string, Task<bool>>? ConfirmWarningAsync { get; set; }

    public AppManagementViewModel(
        IIpcClient ipcClient,
        LocalizationService localizationService,
        AppIconLoaderService? iconLoader = null)
    {
        _ipcClient = ipcClient ?? throw new ArgumentNullException(nameof(ipcClient));
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        _iconLoader = iconLoader;
        _localizationService.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var app in _allApps)
        {
            app.RefreshLocalizedText();
        }
    }

    public async Task EnsureRowIconLoadedAsync(AppRowViewModel? row, CancellationToken cancellationToken = default)
    {
        if (row is null || _iconLoader is null || row.HasAppIcon || !row.TryMarkIconLoadRequested())
        {
            return;
        }

        if (_iconLoader.TryGetCached(row.NormalizedPath, out var cached))
        {
            row.AppIcon = cached;
            return;
        }

        try
        {
            var loaded = await _iconLoader
                .GetIconAsync(row.NormalizedPath, row.IconCachePath, cancellationToken)
                .ConfigureAwait(true);

            if (loaded is not null)
            {
                row.AppIcon = loaded;
            }
            else
            {
                row.ResetIconLoadRequested();
            }
        }
        catch (OperationCanceledException)
        {
            row.ResetIconLoadRequested();
            throw;
        }
        catch
        {
            row.ResetIconLoadRequested();
            throw;
        }
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    partial void OnSelectedFilterChanged(string value) => ApplyFilter();

    partial void OnShowAdvancedCategoriesChanged(bool value)
    {
        if (!value && (IsFilterBackground || IsFilterSystem || IsFilterAll))
        {
            SelectedFilter = FilterApps;
        }
    }

    partial void OnShowTechnicalRowDetailsChanged(bool value)
    {
        foreach (var app in _allApps)
        {
            app.ShowTechnicalDetails = value;
        }
    }

    [RelayCommand]
    private void SetFilter(string? filter)
    {
        SelectedFilter = string.IsNullOrWhiteSpace(filter) ? FilterApps : filter;
    }

    public Task LoadAppsIfStaleAsync(CancellationToken cancellationToken = default)
    {
        if (_allApps.Count > 0 &&
            _lastLoadedTimestampMs >= 0 &&
            (Environment.TickCount64 - _lastLoadedTimestampMs) < CacheValidityMilliseconds)
        {
            return Task.CompletedTask;
        }

        return LoadAppsCoreAsync(forceRefresh: false, cancellationToken);
    }

    [RelayCommand]
    public Task LoadAppsAsync(CancellationToken cancellationToken = default)
        => LoadAppsCoreAsync(forceRefresh: false, cancellationToken);

    [RelayCommand]
    public Task RefreshAppsAsync(CancellationToken cancellationToken = default)
        => LoadAppsCoreAsync(forceRefresh: true, cancellationToken);

    [RelayCommand]
    public Task RetryLoadAsync(CancellationToken cancellationToken = default)
        => LoadAppsCoreAsync(forceRefresh: false, cancellationToken);

    private async Task LoadAppsCoreAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            IsLoading = true;
            HasLoadError = false;
            StatusMessage = string.Empty;

            if (_allApps.Count == 0)
            {
                IsInitialLoading = true;
                IsRefreshing = false;
                HasNoFilteredApps = false;
            }
            else
            {
                IsInitialLoading = false;
                IsRefreshing = true;
            }
            var snapshotTask = _ipcClient.GetProtectionSnapshotAsync(cancellationToken);
            var appsTask = _ipcClient.GetManagedAppsAsync(forceRefresh, cancellationToken);

            await Task.WhenAll(snapshotTask, appsTask).ConfigureAwait(true);

            var snapshot = await snapshotTask.ConfigureAwait(true);
            if (snapshot?.ActivePolicy is { } activePolicy)
            {
                _loadedPolicy = activePolicy;
            }

            var response = await appsTask.ConfigureAwait(true);
            if (response is null)
            {
                StatusMessage = _localizationService.GetString("StatusServiceOffline");
                IsInitialLoading = false;
                IsRefreshing = false;
                if (_allApps.Count == 0)
                {
                    HasLoadError = true;
                    ApplyFilter();
                }

                return;
            }

            BlockNewAppsByDefault = response.BlockNewAppsByDefault;
            RequireGuardianForWeakening = _loadedPolicy?.EffectiveAppFirewall.RequireGuardianForWeakening ?? false;

            var existingRules = (_loadedPolicy?.EffectiveAppFirewall.Rules ?? [])
                .Where(static r => !string.IsNullOrWhiteSpace(r.NormalizedPath))
                .ToDictionary(r => r.NormalizedPath, StringComparer.OrdinalIgnoreCase);

            var blockedProcessNames = (_loadedPolicy?.EffectiveProcessGuard.CustomBlockedProcessNames ?? [])
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            _allApps.Clear();
            foreach (var dto in response.Apps)
            {
                existingRules.TryGetValue(dto.NormalizedPath, out var existingRule);
                var isMsix = !string.IsNullOrWhiteSpace(dto.PackageFamilyName)
                    || dto.NormalizedPath.StartsWith("msix://", StringComparison.OrdinalIgnoreCase);
                var procName = isMsix ? null : Path.GetFileNameWithoutExtension(dto.NormalizedPath);
                var initialMode = !string.IsNullOrWhiteSpace(procName) && blockedProcessNames.Contains(procName)
                    ? AppRestrictionMode.BlockLaunchCompletely
                    : (dto.IsAllowed ? AppRestrictionMode.Allowed : AppRestrictionMode.BlockInternetOnly);

                var row = new AppRowViewModel(
                    dto,
                    _localizationService,
                    pinnedPublisher: existingRule?.PinnedPublisher,
                    initialMode: initialMode)
                {
                    ShowTechnicalDetails = ShowTechnicalRowDetails
                };
                _allApps.Add(row);
            }

            _lastLoadedTimestampMs = Environment.TickCount64;
            IsInitialLoading = false;
            IsRefreshing = false;
            HasLoadError = false;
            ApplyFilter();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // View navigated away or cancelled
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            HasLoadError = _allApps.Count == 0;
        }
        finally
        {
            IsLoading = false;
            IsInitialLoading = false;
            IsRefreshing = false;
            _operationLock.Release();
        }
    }

    [RelayCommand]
    public async Task SaveBlockNewAppsAsync(CancellationToken cancellationToken = default)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        var previousValue = _loadedPolicy?.EffectiveAppFirewall.BlockNewAppsByDefault ?? !BlockNewAppsByDefault;
        try
        {
            var saved = await PersistPolicyAsync(cancellationToken).ConfigureAwait(true);
            if (!saved)
            {
                BlockNewAppsByDefault = previousValue;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            BlockNewAppsByDefault = previousValue;
        }
        catch (Exception ex)
        {
            BlockNewAppsByDefault = previousValue;
            StatusMessage = ex.Message;
        }
        finally
        {
            ReleaseOperationLockSafely();
        }
    }

    [RelayCommand]
    public async Task SaveRequireGuardianAsync(CancellationToken cancellationToken = default)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        var previousValue = _loadedPolicy?.EffectiveAppFirewall.RequireGuardianForWeakening ?? !RequireGuardianForWeakening;
        try
        {
            var saved = await PersistPolicyAsync(cancellationToken).ConfigureAwait(true);
            if (!saved)
            {
                RequireGuardianForWeakening = previousValue;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            RequireGuardianForWeakening = previousValue;
        }
        catch (Exception ex)
        {
            RequireGuardianForWeakening = previousValue;
            StatusMessage = ex.Message;
        }
        finally
        {
            ReleaseOperationLockSafely();
        }
    }

    public Task ToggleAppAsync(
        AppRowViewModel? app,
        bool? desiredAllowed = null,
        CancellationToken cancellationToken = default)
    {
        if (app is null || app.IsImmutable)
        {
            return Task.CompletedTask;
        }

        var targetAllowed = desiredAllowed ?? !app.IsAllowed;
        var nextMode = targetAllowed ? AppRestrictionMode.Allowed : AppRestrictionMode.BlockInternetOnly;
        return SetAppRestrictionModeAsync(app, nextMode, cancellationToken);
    }

    public async Task SetAppRestrictionModeAsync(
        AppRowViewModel? app,
        AppRestrictionMode nextMode,
        CancellationToken cancellationToken = default)
    {
        if (app is null || app.IsImmutable)
        {
            return;
        }

        if (nextMode == AppRestrictionMode.BlockLaunchCompletely && !app.CanBlockLaunch)
        {
            nextMode = AppRestrictionMode.BlockInternetOnly;
        }

        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        var currentRow = _allApps.FirstOrDefault(a =>
            string.Equals(a.NormalizedPath, app.NormalizedPath, StringComparison.OrdinalIgnoreCase)) ?? app;
        var previousMode = currentRow.RestrictionMode;
        try
        {
            if (currentRow.TrustTier == AppTrustTier.DefaultAllowedWithWarning
                && nextMode != AppRestrictionMode.Allowed
                && previousMode == AppRestrictionMode.Allowed)
            {
                var confirmed = true;
                if (ConfirmWarningAsync is not null)
                {
                    var title = _localizationService.GetString("AppsWarnDialogTitle");
                    var body = string.Format(
                        CultureInfo.CurrentCulture,
                        _localizationService.GetString("AppsWarnDialogBodyFormat"),
                        currentRow.DisplayName);
                    confirmed = await ConfirmWarningAsync(title, body).ConfigureAwait(true);
                }

                if (!confirmed)
                {
                    currentRow.RestrictionMode = previousMode;
                    return;
                }
            }

            currentRow.RestrictionMode = nextMode;

            if (nextMode == AppRestrictionMode.Allowed &&
                currentRow.SignatureStatus == AppSignatureStatus.ValidSigned &&
                !string.IsNullOrWhiteSpace(currentRow.PublisherName))
            {
                currentRow.PinnedPublisher = currentRow.PublisherName;
            }

            var saved = await PersistPolicyAsync(cancellationToken).ConfigureAwait(true);
            if (!saved)
            {
                currentRow.RestrictionMode = previousMode;
            }
            else if (SelectedFilter is FilterAllowed or FilterBlocked)
            {
                ApplyFilter();
            }
            else
            {
                UpdateSummaryCounts();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            currentRow.RestrictionMode = previousMode;
        }
        catch (Exception ex)
        {
            currentRow.RestrictionMode = previousMode;
            StatusMessage = ex.Message;
        }
        finally
        {
            ReleaseOperationLockSafely();
        }
    }

    public async Task<bool> AddManualAppAsync(string? filePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        IsLoading = true;
        StatusMessage = string.Empty;

        try
        {
            var response = await _ipcClient.InspectAppFileAsync(filePath, cancellationToken).ConfigureAwait(true);
            if (!response.Success || response.App is null)
            {
                StatusMessage = string.IsNullOrWhiteSpace(response.ErrorMessage)
                    ? _localizationService.GetString("AppsInspectFailed")
                    : response.ErrorMessage;
                return false;
            }

            var existingIndex = _allApps.FindIndex(a =>
                string.Equals(a.NormalizedPath, response.App.NormalizedPath, StringComparison.OrdinalIgnoreCase));
            var previousRow = existingIndex >= 0 ? _allApps[existingIndex] : null;

            var pinnedPublisher = response.App.IsAllowed &&
                response.App.SignatureStatus == AppSignatureStatus.ValidSigned &&
                !string.IsNullOrWhiteSpace(response.App.PublisherName)
                    ? response.App.PublisherName
                    : previousRow?.PinnedPublisher;

            var row = new AppRowViewModel(
                response.App,
                _localizationService,
                pinnedPublisher: pinnedPublisher,
                isManuallyAdded: true)
            {
                ShowTechnicalDetails = ShowTechnicalRowDetails
            };

            if (existingIndex >= 0)
            {
                _allApps[existingIndex] = row;
            }
            else
            {
                _allApps.Insert(0, row);
            }

            var saved = await PersistPolicyAsync(cancellationToken).ConfigureAwait(true);
            if (!saved)
            {
                if (previousRow is not null)
                {
                    _allApps[existingIndex] = previousRow;
                }
                else
                {
                    _allApps.Remove(row);
                }

                ApplyFilter();
                return false;
            }

            ApplyFilter();
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            return false;
        }
        finally
        {
            IsLoading = false;
            _operationLock.Release();
        }
    }

    private async Task<bool> PersistPolicyAsync(CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await _ipcClient.GetProtectionSnapshotAsync(cancellationToken).ConfigureAwait(true);
            if (snapshot?.ActivePolicy is { } activePolicy)
            {
                _loadedPolicy = activePolicy;
                _lastLoadedTimestampMs = Environment.TickCount64;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            return false;
        }

        if (_loadedPolicy is null)
        {
            StatusMessage = _localizationService.GetString("PolicyNotLoadedError");
            return false;
        }

        var basePolicy = _loadedPolicy;
        var baseFirewall = basePolicy.EffectiveAppFirewall;

        var rulesByPath = new Dictionary<string, AppNetworkRule>(StringComparer.OrdinalIgnoreCase);
        foreach (var existingRule in baseFirewall.Rules)
        {
            if (!string.IsNullOrWhiteSpace(existingRule.NormalizedPath))
            {
                rulesByPath[existingRule.NormalizedPath] = existingRule;
            }
        }

        foreach (var app in _allApps)
        {
            if (app.IsImmutable || string.IsNullOrWhiteSpace(app.NormalizedPath))
            {
                continue;
            }

            if (app.IsAllowed &&
                string.IsNullOrWhiteSpace(app.PinnedPublisher) &&
                app.SignatureStatus == AppSignatureStatus.ValidSigned &&
                !string.IsNullOrWhiteSpace(app.PublisherName))
            {
                app.PinnedPublisher = app.PublisherName;
            }

            var shouldPersist =
                !app.IsAllowed ||
                app.IsManuallyAdded ||
                !string.IsNullOrWhiteSpace(app.PinnedPublisher) ||
                rulesByPath.ContainsKey(app.NormalizedPath) ||
                app.TrustTier == AppTrustTier.UserManaged;

            if (!shouldPersist)
            {
                continue;
            }

            rulesByPath[app.NormalizedPath] = new AppNetworkRule(
                NormalizedPath: app.NormalizedPath,
                DisplayName: app.DisplayName,
                IsAllowed: app.IsAllowed,
                PinnedPublisher: app.PinnedPublisher,
                IsDefaultAllowedEntry: app.TrustTier == AppTrustTier.DefaultAllowedWithWarning,
                PackageFamilyName: app.PackageFamilyName);
        }

        var blockedProcesses = new HashSet<string>(
            basePolicy.EffectiveProcessGuard.CustomBlockedProcessNames,
            StringComparer.OrdinalIgnoreCase);

        foreach (var app in _allApps)
        {
            var procName = app.GetProcessName();
            if (string.IsNullOrWhiteSpace(procName))
            {
                continue;
            }

            if (app.RestrictionMode == AppRestrictionMode.BlockLaunchCompletely)
            {
                blockedProcesses.Add(procName);
            }
            else
            {
                blockedProcesses.Remove(procName);
            }
        }

        var updatedFirewall = baseFirewall with
        {
            BlockNewAppsByDefault = BlockNewAppsByDefault,
            RequireGuardianForWeakening = RequireGuardianForWeakening,
            Rules = rulesByPath.Values.ToList()
        };

        var updatedProcessGuard = basePolicy.EffectiveProcessGuard with
        {
            CustomBlockedProcessNames = blockedProcesses
                .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };

        var updatedPolicy = basePolicy with
        {
            Version = basePolicy.Version + 1,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            AppFirewall = updatedFirewall,
            ProcessGuard = updatedProcessGuard
        };

        IsLoading = true;
        IsGuardianPromptVisible = false;
        try
        {
            var results = await _ipcClient
                .RequestPolicyUpdateAsync(updatedPolicy, token: null, cancellationToken)
                .ConfigureAwait(true);

            var firstFailure = results.FirstOrDefault(static r => !r.Success);
            if (firstFailure is null && results.Count > 0)
            {
                _loadedPolicy = updatedPolicy;
                _lastLoadedTimestampMs = Environment.TickCount64;
                _pendingWeakeningPolicy = null;
                StatusMessage = _localizationService.GetString("AppsSaveSuccess");
                return true;
            }

            if (firstFailure is not null &&
                string.Equals(firstFailure.ErrorCode, "TransitionTokenRequired", StringComparison.Ordinal))
            {
                _pendingWeakeningPolicy = updatedPolicy;
                var guardianStatus = await _ipcClient.GetGuardianStatusAsync(cancellationToken).ConfigureAwait(true);
                if (guardianStatus is null)
                {
                    StatusMessage = _localizationService.GetString("StatusServiceOffline");
                    return false;
                }

                if (guardianStatus.LockMode == SelfControlLockMode.Off)
                {
                    var unlock = await _ipcClient.RequestUnlockTokenAsync(
                        null,
                        "App firewall policy update from UI",
                        cancellationToken).ConfigureAwait(true);
                    if (unlock.Success && unlock.Token is not null)
                    {
                        return await ApplyWithTokenAsync(updatedPolicy, unlock.Token, cancellationToken).ConfigureAwait(true);
                    }
                }

                if (guardianStatus.LockMode == SelfControlLockMode.KeylessEmergencyOnly)
                {
                    _pendingWeakeningPolicy = null;
                    StatusMessage = _localizationService.GetString("KeylessModeWeakeningBlockedMessage");
                    return false;
                }

                if (PromptKeyFileAsync is { } promptKeyFileAsync)
                {
                    var message = _localizationService.GetString("KeyFileRequiredForChangeMessage");
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        IsLoading = false;
                        var (confirmed, keyContent) = await promptKeyFileAsync(
                            "GuardianAuthHeader",
                            message,
                            cancellationToken).ConfigureAwait(true);
                        if (!confirmed || string.IsNullOrWhiteSpace(keyContent))
                        {
                            _pendingWeakeningPolicy = null;
                            return false;
                        }

                        IsLoading = true;

                        var unlock = await _ipcClient.RequestUnlockTokenAsync(
                            keyContent,
                            "Authorized app firewall policy update from UI",
                            cancellationToken).ConfigureAwait(true);

                        if (unlock.Success && unlock.Token is not null)
                        {
                            return await ApplyWithTokenAsync(updatedPolicy, unlock.Token, cancellationToken).ConfigureAwait(true);
                        }

                        message = unlock.Status == "InvalidKeyFile"
                            ? _localizationService.GetString("KeyFileInvalidError")
                            : unlock.ErrorMessage ?? _localizationService.GetString("PolicySaveFailed");
                    }
                }

                GuardianHasPin = true;
                GuardianPromptMessage = _localizationService.GetString("KeyFileRequiredForChangeMessage");
                IsGuardianPromptVisible = true;
                return false;
            }

            StatusMessage = string.IsNullOrWhiteSpace(firstFailure?.ErrorMessage)
                ? _localizationService.GetString("PolicySaveFailed")
                : firstFailure.ErrorMessage;
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            return false;
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task AuthorizeAndSaveAsync(CancellationToken cancellationToken)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            var pendingPolicy = _pendingWeakeningPolicy;
            if (pendingPolicy is null)
            {
                IsGuardianPromptVisible = false;
                return;
            }

            IsLoading = true;
            var unlock = await _ipcClient.RequestUnlockTokenAsync(
                string.IsNullOrWhiteSpace(GuardianPinInput) ? null : GuardianPinInput,
                "Authorized app firewall policy update from UI",
                cancellationToken).ConfigureAwait(true);

            GuardianPinInput = string.Empty;
            PinInputCleared?.Invoke(this, EventArgs.Empty);

            if (unlock.Success && unlock.Token is not null)
            {
                await ApplyWithTokenAsync(pendingPolicy, unlock.Token, cancellationToken).ConfigureAwait(true);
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
        catch (Exception ex)
        {
            GuardianPromptMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
            _operationLock.Release();
        }
    }

    private async Task<bool> ApplyWithTokenAsync(
        DevicePolicyBundle policy,
        ProtectionTransitionToken token,
        CancellationToken cancellationToken)
    {
        var results = await _ipcClient.RequestPolicyUpdateAsync(policy, token, cancellationToken).ConfigureAwait(true);
        var firstFailure = results.FirstOrDefault(static r => !r.Success);
        if (firstFailure is null && results.Count > 0)
        {
            _loadedPolicy = policy;
            _pendingWeakeningPolicy = null;
            IsGuardianPromptVisible = false;
            BlockNewAppsByDefault = policy.EffectiveAppFirewall.BlockNewAppsByDefault;
            RequireGuardianForWeakening = policy.EffectiveAppFirewall.RequireGuardianForWeakening;

            var ruleMap = policy.EffectiveAppFirewall.Rules
                .GroupBy(static r => r.NormalizedPath, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(static g => g.Key, static g => g.First(), StringComparer.OrdinalIgnoreCase);

            foreach (var app in _allApps)
            {
                if (ruleMap.TryGetValue(app.NormalizedPath, out var rule))
                {
                    app.IsAllowed = rule.IsAllowed;
                    app.PinnedPublisher = rule.PinnedPublisher;
                }
            }

            if (_allApps.Count > 0)
            {
                // Ensure any newly authorized manual rules trigger a fresh load on next check
                var existingPaths = _allApps
                    .Select(static a => a.NormalizedPath)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (policy.EffectiveAppFirewall.Rules.Any(r =>
                        !string.IsNullOrWhiteSpace(r.NormalizedPath) &&
                        !existingPaths.Contains(r.NormalizedPath)))
                {
                    _lastLoadedTimestampMs = -1;
                }
            }

            ApplyFilter();
            StatusMessage = _localizationService.GetString("AppsSaveSuccess");
            return true;
        }

        StatusMessage = string.IsNullOrWhiteSpace(firstFailure?.ErrorMessage)
            ? _localizationService.GetString("PolicySaveFailed")
            : firstFailure.ErrorMessage;
        return false;
    }

    private void ApplyFilter()
    {
        var query = SearchQuery?.Trim() ?? string.Empty;
        IEnumerable<AppRowViewModel> items = _allApps;

        if (!string.IsNullOrWhiteSpace(query))
        {
            items = items.Where(a =>
                a.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                a.NormalizedPath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(a.PublisherName) &&
                 a.PublisherName.Contains(query, StringComparison.OrdinalIgnoreCase)));
        }
        else
        {
            items = SelectedFilter switch
            {
                FilterApps => items.Where(static a => a.Category == AppCategory.DesktopApp || a.IsManuallyAdded),
                FilterBackground => items.Where(static a => a.Category == AppCategory.BackgroundOrCli),
                FilterSystem => items.Where(static a =>
                    a.Category == AppCategory.SystemComponent ||
                    a.TrustTier is AppTrustTier.ImmutableLifeline or AppTrustTier.DefaultAllowedWithWarning),
                FilterAllowed => items.Where(static a => a.IsAllowed),
                FilterBlocked => items.Where(static a => !a.IsAllowed),
                _ => items
            };
        }

        FilteredApps.ReplaceAll(items.ToList());

        UpdateSummaryCounts();
        HasNoFilteredApps = !IsInitialLoading && !HasLoadError && FilteredApps.Count == 0;
    }

    private void UpdateSummaryCounts()
    {
        DesktopAppsCount = _allApps.Count(static a => a.Category == AppCategory.DesktopApp || a.IsManuallyAdded);
        BackgroundAppsCount = _allApps.Count(static a => a.Category == AppCategory.BackgroundOrCli);
        SystemAppsCount = _allApps.Count(static a =>
            a.Category == AppCategory.SystemComponent ||
            a.TrustTier is AppTrustTier.ImmutableLifeline or AppTrustTier.DefaultAllowedWithWarning);
        TotalAppsCount = _allApps.Count;
        AllowedAppsCount = _allApps.Count(static a => a.IsAllowed);
        BlockedAppsCount = _allApps.Count(static a => !a.IsAllowed);
    }

    private bool _isDisposed;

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
        _localizationService.LanguageChanged -= OnLanguageChanged;
        _operationLock.Dispose();
    }
}

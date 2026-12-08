using System.Collections.Concurrent;
using System.Diagnostics;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Data;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Helpers;
using Microsoft.Win32;

namespace Hisn.Platform.Windows.Implementations;

public sealed class WindowsInstalledAppsDiscoveryGateway : ISafeInstalledAppsDiscoveryGateway, IDisposable
{
    private static readonly string[] UninstallRegistrySubKeys =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
    ];

    private static readonly (string RawPath, string DisplayName)[] CommonSystemBrowserPaths =
    [
        (@"%ProgramFiles%\Google\Chrome\Application\chrome.exe", "Google Chrome"),
        (@"%ProgramFiles(x86)%\Google\Chrome\Application\chrome.exe", "Google Chrome"),
        (@"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe", "Microsoft Edge"),
        (@"%ProgramFiles%\Microsoft\Edge\Application\msedge.exe", "Microsoft Edge"),
        (@"%ProgramFiles%\BraveSoftware\Brave-Browser\Application\brave.exe", "Brave Browser"),
        (@"%ProgramFiles%\Mozilla Firefox\firefox.exe", "Mozilla Firefox"),
        (@"%ProgramFiles(x86)%\Mozilla Firefox\firefox.exe", "Mozilla Firefox"),
        (@"%ProgramFiles%\Opera\opera.exe", "Opera"),
        (@"%ProgramFiles%\Vivaldi\Application\vivaldi.exe", "Vivaldi"),
        (@"%ProgramFiles%\LibreWolf\librewolf.exe", "LibreWolf"),
        (@"%ProgramFiles%\Waterfox\waterfox.exe", "Waterfox")
    ];

    private static readonly (string RelativePath, string DisplayName)[] CommonUserLocalAppDataApps =
    [
        (@"Google\Chrome\Application\chrome.exe", "Google Chrome"),
        (@"BraveSoftware\Brave-Browser\Application\brave.exe", "Brave Browser"),
        (@"Programs\Opera\opera.exe", "Opera"),
        (@"Programs\Opera GX\opera.exe", "Opera GX"),
        (@"Vivaldi\Application\vivaldi.exe", "Vivaldi"),
        (@"Microsoft\Edge\Application\msedge.exe", "Microsoft Edge"),
        (@"Programs\Microsoft VS Code\Code.exe", "Visual Studio Code")
    ];

    private static readonly string SystemRootPrefix =
        EnsureTrailingSeparator(AppFirewallDefaults.ExpandAndNormalizePath(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows)));

    private readonly ISafeAppSignatureVerifier _signatureVerifier;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _cacheSync = new();
    private IReadOnlyList<DiscoveredAppInfo>? _cachedApps;
    private Task<IReadOnlyList<DiscoveredAppInfo>>? _inFlightDiscovery;
    private bool _inFlightIsForced;
    private bool _disposed;

    public WindowsInstalledAppsDiscoveryGateway(ISafeAppSignatureVerifier signatureVerifier)
    {
        ArgumentNullException.ThrowIfNull(signatureVerifier);
        _signatureVerifier = signatureVerifier;
    }

    public Task<IReadOnlyList<DiscoveredAppInfo>> DiscoverAppsAsync(CancellationToken cancellationToken = default) =>
        DiscoverAppsAsync(forceRefresh: false, cancellationToken);

    public async Task<IReadOnlyList<DiscoveredAppInfo>> DiscoverAppsAsync(
        bool forceRefresh,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        while (true)
        {
            Task<IReadOnlyList<DiscoveredAppInfo>> taskToAwait;
            bool waitBeforeForcedRetry = false;

            lock (_cacheSync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                if (!forceRefresh && _cachedApps is { } cached)
                {
                    return cached;
                }

                if (_inFlightDiscovery is { } existingScan)
                {
                    taskToAwait = existingScan;
                    waitBeforeForcedRetry = forceRefresh && !_inFlightIsForced;
                }
                else
                {
                    var shutdownToken = _disposeCts.Token;
                    _inFlightIsForced = forceRefresh;
                    taskToAwait = RunDiscoveryScanAsync(shutdownToken);
                    _inFlightDiscovery = taskToAwait;
                }
            }

            var result = await taskToAwait.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (!waitBeforeForcedRetry)
            {
                return result;
            }
        }
    }

    private async Task<IReadOnlyList<DiscoveredAppInfo>> RunDiscoveryScanAsync(CancellationToken shutdownToken)
    {
        try
        {
            var results = await Task.Run(() => DiscoverAppsInternal(shutdownToken), shutdownToken).ConfigureAwait(false);
            IReadOnlyList<DiscoveredAppInfo> snapshot = results.AsReadOnly();
            lock (_cacheSync)
            {
                _cachedApps = snapshot;
            }

            return snapshot;
        }
        finally
        {
            lock (_cacheSync)
            {
                _inFlightDiscovery = null;
                _inFlightIsForced = false;
            }
        }
    }

    public void Dispose()
    {
        lock (_cacheSync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _disposeCts.Cancel();
            _disposeCts.Dispose();
        }
    }

    public DiscoveredAppInfo? InspectExecutableFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        var normalizedPath = AppFirewallDefaults.ExpandAndNormalizePath(filePath);
        if (string.IsNullOrEmpty(normalizedPath) || !File.Exists(normalizedPath))
        {
            return null;
        }

        var (trustTier, defaultDisplayName, warningReasonKey) = ResolveTrustTierAndMetadata(normalizedPath);
        var displayName = defaultDisplayName ?? ResolveExecutableDisplayName(normalizedPath);
        var signature = _signatureVerifier.VerifyExecutable(normalizedPath);
        var subsystem = PeSubsystemDetector.Detect(normalizedPath);
        var isManuallyAddedGui = trustTier == AppTrustTier.UserManaged
            && subsystem == PeExecutableSubsystem.WindowsGui
            && !IsUnderSystemRoot(normalizedPath);
        var category = ClassifyExecutable(
            normalizedPath,
            trustTier,
            isFromInstalledRegistryOrKnownBrowser: isManuallyAddedGui,
            hasMainWindow: false,
            subsystem);

        return new DiscoveredAppInfo(
            normalizedPath,
            displayName,
            trustTier,
            IsRunning: false,
            signature,
            warningReasonKey,
            category);
    }

    private List<DiscoveredAppInfo> DiscoverAppsInternal(CancellationToken cancellationToken)
    {
        var discovered = new Dictionary<string, DiscoveredEntry>(StringComparer.OrdinalIgnoreCase);

        // 1. Immutable safety allowlist paths (Tier 1)
        foreach (var path in AppFirewallDefaults.ResolveExpandedImmutablePaths())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(path))
            {
                continue;
            }

            AddOrMerge(
                discovered,
                path,
                ResolveExecutableDisplayName(path),
                AppTrustTier.ImmutableLifeline,
                isRunning: false,
                warningReasonKey: null);
        }

        // 2. Default allowed with warning entries (Tier 2)
        foreach (var entry in AppFirewallDefaults.DefaultAllowedWithWarningEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var normalized = AppFirewallDefaults.ExpandAndNormalizePath(entry.RelativeOrExpandedPath);
            if (string.IsNullOrEmpty(normalized) || !File.Exists(normalized))
            {
                continue;
            }

            AddOrMerge(
                discovered,
                normalized,
                entry.DisplayName,
                AppTrustTier.DefaultAllowedWithWarning,
                isRunning: false,
                warningReasonKey: entry.WarningReasonKey);
        }

        // 3. Running processes
        CollectRunningProcesses(discovered, cancellationToken);

        // 4. Installed apps from Uninstall registry keys (HKLM, loaded user hives, HKCU fallback) + common browsers
        CollectFromRegistryHive(Registry.LocalMachine, UninstallRegistrySubKeys, discovered, cancellationToken);
        CollectFromLoadedUserHives(discovered, cancellationToken);
        CollectFromRegistryHive(Registry.CurrentUser, UninstallRegistrySubKeys, discovered, cancellationToken);
        CollectCommonBrowsers(discovered, cancellationToken);

        // 5. Microsoft Store (UWP / MSIX) apps
        CollectMsixStoreApps(discovered, cancellationToken);

        var parallelResults = new ConcurrentBag<DiscoveredAppInfo>();
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 4),
            CancellationToken = cancellationToken
        };

        Parallel.ForEach(discovered.Values, parallelOptions, item =>
        {
            if (item.PackageFamilyName is not null)
            {
                parallelResults.Add(new DiscoveredAppInfo(
                    item.NormalizedPath,
                    item.DisplayName,
                    item.TrustTier,
                    item.IsRunning,
                    new AppSignatureInfo(AppSignatureStatus.ValidSigned, "Microsoft Store", null, null),
                    item.WarningReasonKey,
                    AppCategory.DesktopApp,
                    PackageFamilyName: item.PackageFamilyName));
                return;
            }

            var signature = _signatureVerifier.VerifyExecutable(item.NormalizedPath);
            var subsystem = PeSubsystemDetector.Detect(item.NormalizedPath);
            var category = ClassifyExecutable(
                item.NormalizedPath,
                item.TrustTier,
                item.IsInstalledApp,
                item.HasMainWindow,
                subsystem);

            parallelResults.Add(new DiscoveredAppInfo(
                item.NormalizedPath,
                item.DisplayName,
                item.TrustTier,
                item.IsRunning,
                signature,
                item.WarningReasonKey,
                category));
        });

        var results = parallelResults.ToList();

        results.Sort(static (a, b) =>
        {
            var categoryComparison = a.Category.CompareTo(b.Category);
            if (categoryComparison != 0)
            {
                return categoryComparison;
            }

            var runningComparison = b.IsRunning.CompareTo(a.IsRunning);
            if (runningComparison != 0)
            {
                return runningComparison;
            }

            return StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName);
        });

        return results;
    }

    private static void CollectRunningProcesses(
        Dictionary<string, DiscoveredEntry> discovered,
        CancellationToken cancellationToken)
    {
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string? rawPath = null;
                bool hasMainWindow = false;
                try
                {
                    rawPath = process.MainModule?.FileName;
                    hasMainWindow = process.MainWindowHandle != IntPtr.Zero;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // Protected, kernel, or already-exited processes cannot expose MainModule.
                    continue;
                }

                if (string.IsNullOrWhiteSpace(rawPath))
                {
                    continue;
                }

                var normalized = AppFirewallDefaults.ExpandAndNormalizePath(rawPath);
                if (string.IsNullOrEmpty(normalized) || !File.Exists(normalized))
                {
                    continue;
                }

                var displayName = ResolveExecutableDisplayName(normalized);
                AddOrMerge(
                    discovered,
                    normalized,
                    displayName,
                    AppTrustTier.UserManaged,
                    isRunning: true,
                    warningReasonKey: null,
                    isInstalledApp: false,
                    hasMainWindow: hasMainWindow);
            }
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    private static void CollectFromRegistryHive(
        RegistryKey rootHive,
        string[] subKeyPaths,
        Dictionary<string, DiscoveredEntry> discovered,
        CancellationToken cancellationToken)
    {
        foreach (var subKeyPath in subKeyPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var uninstallKey = SafeOpenSubKey(rootHive, subKeyPath);
            if (uninstallKey is null)
            {
                continue;
            }

            foreach (var appKeyName in uninstallKey.GetSubKeyNames())
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var appKey = SafeOpenSubKey(uninstallKey, appKeyName);
                if (appKey is null || IsHiddenSystemUninstallEntry(appKey))
                {
                    continue;
                }

                var displayName = appKey.GetValue("DisplayName") as string;
                var displayIcon = appKey.GetValue("DisplayIcon") as string;
                var installLocation = appKey.GetValue("InstallLocation") as string;

                var exePath = ExtractExecutableFromDisplayIcon(displayIcon)
                    ?? FindExecutableInInstallLocation(installLocation, displayName);

                if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                {
                    continue;
                }

                var resolvedName = !string.IsNullOrWhiteSpace(displayName)
                    ? displayName.Trim()
                    : ResolveExecutableDisplayName(exePath);

                AddOrMerge(
                    discovered,
                    exePath,
                    resolvedName,
                    AppTrustTier.UserManaged,
                    isRunning: false,
                    warningReasonKey: null,
                    isInstalledApp: true);
            }
        }
    }

    internal static bool IsInteractiveUserSid(string? sidName)
    {
        return !string.IsNullOrWhiteSpace(sidName)
            && sidName.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase)
            && !sidName.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase);
    }

    private static void CollectFromLoadedUserHives(
        Dictionary<string, DiscoveredEntry> discovered,
        CancellationToken cancellationToken)
    {
        string[] sidNames;
        try
        {
            sidNames = Registry.Users.GetSubKeyNames();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return;
        }

        foreach (var sidName in sidNames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsInteractiveUserSid(sidName))
            {
                continue;
            }

            using var userHive = SafeOpenSubKey(Registry.Users, sidName);
            if (userHive is null)
            {
                continue;
            }

            CollectFromRegistryHive(userHive, UninstallRegistrySubKeys, discovered, cancellationToken);
        }
    }

    private static List<string> ResolveUserLocalAppDataPaths()
    {
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var profileListKey = SafeOpenSubKey(
            Registry.LocalMachine,
            @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");

        if (profileListKey is not null)
        {
            string[] sidNames;
            try
            {
                sidNames = profileListKey.GetSubKeyNames();
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                sidNames = [];
            }

            foreach (var sidName in sidNames)
            {
                if (!IsInteractiveUserSid(sidName))
                {
                    continue;
                }

                using var profileKey = SafeOpenSubKey(profileListKey, sidName);
                if (profileKey?.GetValue("ProfileImagePath") is not string rawProfilePath
                    || string.IsNullOrWhiteSpace(rawProfilePath))
                {
                    continue;
                }

                var expandedProfile = Environment.ExpandEnvironmentVariables(rawProfilePath.Trim());
                var localAppData = AppFirewallDefaults.ExpandAndNormalizePath(
                    Path.Combine(expandedProfile, "AppData", "Local"));

                if (!string.IsNullOrEmpty(localAppData)
                    && Directory.Exists(localAppData)
                    && seen.Add(localAppData))
                {
                    paths.Add(localAppData);
                }
            }
        }

        var currentLocalAppData = AppFirewallDefaults.ExpandAndNormalizePath(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

        if (!string.IsNullOrEmpty(currentLocalAppData)
            && Directory.Exists(currentLocalAppData)
            && seen.Add(currentLocalAppData))
        {
            paths.Add(currentLocalAppData);
        }

        return paths;
    }

    private static void CollectCommonBrowsers(
        Dictionary<string, DiscoveredEntry> discovered,
        CancellationToken cancellationToken)
    {
        foreach (var (rawPath, displayName) in CommonSystemBrowserPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var normalized = AppFirewallDefaults.ExpandAndNormalizePath(rawPath);
            if (string.IsNullOrEmpty(normalized) || !File.Exists(normalized))
            {
                continue;
            }

            AddOrMerge(
                discovered,
                normalized,
                displayName,
                AppTrustTier.UserManaged,
                isRunning: false,
                warningReasonKey: null,
                isInstalledApp: true);
        }

        foreach (var localAppData in ResolveUserLocalAppDataPaths())
        {
            foreach (var (relativePath, displayName) in CommonUserLocalAppDataApps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var normalized = AppFirewallDefaults.ExpandAndNormalizePath(
                    Path.Combine(localAppData, relativePath));

                if (string.IsNullOrEmpty(normalized) || !File.Exists(normalized))
                {
                    continue;
                }

                AddOrMerge(
                    discovered,
                    normalized,
                    displayName,
                    AppTrustTier.UserManaged,
                    isRunning: false,
                    warningReasonKey: null,
                    isInstalledApp: true);
            }
        }
    }

    private static RegistryKey? SafeOpenSubKey(RegistryKey parent, string name)
    {
        try
        {
            return parent.OpenSubKey(name, writable: false);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private static string? ExtractExecutableFromDisplayIcon(string? displayIcon)
    {
        if (string.IsNullOrWhiteSpace(displayIcon))
        {
            return null;
        }

        var candidate = displayIcon.Trim();
        if (candidate.StartsWith('"'))
        {
            var closingQuote = candidate.IndexOf('"', 1);
            if (closingQuote > 1)
            {
                candidate = candidate[1..closingQuote];
            }
        }
        else
        {
            var commaIndex = candidate.LastIndexOf(',');
            if (commaIndex > 0)
            {
                candidate = candidate[..commaIndex];
            }
        }

        candidate = AppFirewallDefaults.ExpandAndNormalizePath(candidate);
        return candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(candidate)
            ? candidate
            : null;
    }

    private static string? FindExecutableInInstallLocation(string? installLocation, string? displayName)
    {
        if (string.IsNullOrWhiteSpace(installLocation))
        {
            return null;
        }

        var normalizedDir = AppFirewallDefaults.ExpandAndNormalizePath(installLocation);
        if (string.IsNullOrEmpty(normalizedDir) || !Directory.Exists(normalizedDir))
        {
            return null;
        }

        try
        {
            string? fallback = null;
            foreach (var file in Directory.EnumerateFiles(normalizedDir, "*.exe", SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileNameWithoutExtension(file);
                if (fileName.StartsWith("unins", StringComparison.OrdinalIgnoreCase)
                    || fileName.Contains("uninstall", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(displayName)
                    && displayName.Contains(fileName, StringComparison.OrdinalIgnoreCase))
                {
                    return AppFirewallDefaults.ExpandAndNormalizePath(file);
                }

                fallback ??= AppFirewallDefaults.ExpandAndNormalizePath(file);
            }

            return fallback;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static (AppTrustTier Tier, string? DisplayName, string? WarningReasonKey) ResolveTrustTierAndMetadata(string normalizedPath)
    {
        foreach (var immutablePath in AppFirewallDefaults.ResolveExpandedImmutablePaths())
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(normalizedPath, immutablePath))
            {
                return (AppTrustTier.ImmutableLifeline, null, null);
            }
        }

        foreach (var entry in AppFirewallDefaults.DefaultAllowedWithWarningEntries)
        {
            var expanded = AppFirewallDefaults.ExpandAndNormalizePath(entry.RelativeOrExpandedPath);
            if (StringComparer.OrdinalIgnoreCase.Equals(normalizedPath, expanded))
            {
                return (AppTrustTier.DefaultAllowedWithWarning, entry.DisplayName, entry.WarningReasonKey);
            }
        }

        return (AppTrustTier.UserManaged, null, null);
    }

    private static string ResolveExecutableDisplayName(string normalizedPath)
    {
        try
        {
            var versionInfo = FileVersionInfo.GetVersionInfo(normalizedPath);
            if (!string.IsNullOrWhiteSpace(versionInfo.FileDescription))
            {
                return versionInfo.FileDescription.Trim();
            }

            if (!string.IsNullOrWhiteSpace(versionInfo.ProductName))
            {
                return versionInfo.ProductName.Trim();
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException)
        {
            // Fall back to file name below.
        }

        var fileName = Path.GetFileNameWithoutExtension(normalizedPath);
        return string.IsNullOrWhiteSpace(fileName) ? normalizedPath : fileName;
    }

    private static string EnsureTrailingSeparator(string path) =>
        string.IsNullOrEmpty(path) || path.EndsWith(Path.DirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;

    internal static bool IsUnderSystemRoot(string normalizedPath) =>
        !string.IsNullOrEmpty(SystemRootPrefix) &&
        normalizedPath.StartsWith(SystemRootPrefix, StringComparison.OrdinalIgnoreCase);

    internal static AppCategory ClassifyExecutable(
        string normalizedPath,
        AppTrustTier trustTier,
        bool isFromInstalledRegistryOrKnownBrowser,
        bool hasMainWindow,
        PeExecutableSubsystem subsystem)
    {
        if (trustTier is AppTrustTier.ImmutableLifeline or AppTrustTier.DefaultAllowedWithWarning)
        {
            return AppCategory.SystemComponent;
        }

        if (IsUnderSystemRoot(normalizedPath))
        {
            return AppCategory.SystemComponent;
        }

        if (subsystem == PeExecutableSubsystem.WindowsCui)
        {
            return AppCategory.BackgroundOrCli;
        }

        if (isFromInstalledRegistryOrKnownBrowser)
        {
            return AppCategory.DesktopApp;
        }

        if (hasMainWindow && subsystem == PeExecutableSubsystem.WindowsGui)
        {
            return AppCategory.DesktopApp;
        }

        return AppCategory.BackgroundOrCli;
    }

    private static bool IsHiddenSystemUninstallEntry(RegistryKey appKey)
    {
        if (appKey.GetValue("SystemComponent") is int sysComp && sysComp == 1)
        {
            return true;
        }

        if (appKey.GetValue("ParentKeyName") is string parentKey && !string.IsNullOrWhiteSpace(parentKey))
        {
            return true;
        }

        if (appKey.GetValue("ReleaseType") is string releaseType && !string.IsNullOrWhiteSpace(releaseType))
        {
            return true;
        }

        return false;
    }

    private static void AddOrMerge(
        Dictionary<string, DiscoveredEntry> discovered,
        string normalizedPath,
        string displayName,
        AppTrustTier trustTier,
        bool isRunning,
        string? warningReasonKey,
        bool isInstalledApp = false,
        bool hasMainWindow = false,
        string? packageFamilyName = null)
    {
        if (discovered.TryGetValue(normalizedPath, out var existing))
        {
            if (trustTier < existing.TrustTier)
            {
                existing.TrustTier = trustTier;
                existing.DisplayName = displayName;
                existing.WarningReasonKey = warningReasonKey;
            }
            else if (isInstalledApp && !existing.IsInstalledApp && existing.TrustTier == AppTrustTier.UserManaged)
            {
                existing.DisplayName = displayName;
            }

            if (isRunning)
            {
                existing.IsRunning = true;
            }

            existing.IsInstalledApp |= isInstalledApp;
            existing.HasMainWindow |= hasMainWindow;
            return;
        }

        discovered[normalizedPath] = new DiscoveredEntry
        {
            NormalizedPath = normalizedPath,
            DisplayName = displayName,
            TrustTier = trustTier,
            IsRunning = isRunning,
            WarningReasonKey = warningReasonKey,
            IsInstalledApp = isInstalledApp,
            HasMainWindow = hasMainWindow,
            PackageFamilyName = packageFamilyName
        };
    }

    private static void CollectMsixStoreApps(
        Dictionary<string, DiscoveredEntry> discovered,
        CancellationToken cancellationToken)
    {
        CollectMsixFromKey(
            Registry.LocalMachine,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\Applications",
            discovered,
            cancellationToken);

        string[] sidNames;
        try
        {
            sidNames = Registry.Users.GetSubKeyNames();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return;
        }

        foreach (var sidName in sidNames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsInteractiveUserSid(sidName))
            {
                continue;
            }

            using var userHive = SafeOpenSubKey(Registry.Users, sidName);
            if (userHive is null)
            {
                continue;
            }

            CollectMsixFromKey(
                userHive,
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages",
                discovered,
                cancellationToken);
        }
    }

    private static void CollectMsixFromKey(
        RegistryKey rootHive,
        string subKeyPath,
        Dictionary<string, DiscoveredEntry> discovered,
        CancellationToken cancellationToken)
    {
        using var packagesKey = SafeOpenSubKey(rootHive, subKeyPath);
        if (packagesKey is null)
        {
            return;
        }

        string[] packageFullNames;
        try
        {
            packageFullNames = packagesKey.GetSubKeyNames();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return;
        }

        foreach (var packageFullName in packageFullNames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryExtractPackageFamilyName(packageFullName, out var packageFamilyName, out var shortName))
            {
                continue;
            }

            if (IsSystemOrRuntimePackage(shortName))
            {
                continue;
            }

            using var pkgKey = SafeOpenSubKey(packagesKey, packageFullName);
            var rawDisplayName = pkgKey?.GetValue("DisplayName") as string;
            var displayName = !string.IsNullOrWhiteSpace(rawDisplayName) &&
                              !rawDisplayName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) &&
                              !rawDisplayName.StartsWith('@')
                ? rawDisplayName.Trim()
                : FormatPackageDisplayName(shortName);

            var normalizedPath = $"msix://{packageFamilyName.ToLowerInvariant()}";
            AddOrMerge(
                discovered,
                normalizedPath,
                displayName,
                AppTrustTier.UserManaged,
                isRunning: false,
                warningReasonKey: null,
                isInstalledApp: true,
                hasMainWindow: false,
                packageFamilyName: packageFamilyName);
        }
    }

    internal static bool TryExtractPackageFamilyName(
        string? packageFullName,
        out string packageFamilyName,
        out string packageName)
    {
        packageFamilyName = string.Empty;
        packageName = string.Empty;
        if (string.IsNullOrWhiteSpace(packageFullName))
        {
            return false;
        }

        var parts = packageFullName.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4)
        {
            return false;
        }

        packageName = parts[0];
        var publisherId = parts[^1];
        if (string.IsNullOrWhiteSpace(packageName) || publisherId.Length < 10)
        {
            return false;
        }

        packageFamilyName = $"{packageName}_{publisherId}";
        return true;
    }

    private static bool IsSystemOrRuntimePackage(string packageName)
    {
        return packageName.StartsWith("Microsoft.Windows.", StringComparison.OrdinalIgnoreCase)
            || packageName.StartsWith("Microsoft.VCLibs.", StringComparison.OrdinalIgnoreCase)
            || packageName.StartsWith("Microsoft.UI.", StringComparison.OrdinalIgnoreCase)
            || packageName.StartsWith("Microsoft.NET.", StringComparison.OrdinalIgnoreCase)
            || packageName.StartsWith("Microsoft.Services.Store.", StringComparison.OrdinalIgnoreCase)
            || packageName.StartsWith("Windows.", StringComparison.OrdinalIgnoreCase)
            || packageName.StartsWith("Microsoft.Advertising.", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatPackageDisplayName(string packageName)
    {
        var dotIndex = packageName.IndexOf('.', StringComparison.Ordinal);
        return dotIndex >= 0 && dotIndex + 1 < packageName.Length
            ? packageName[(dotIndex + 1)..]
            : packageName;
    }

    private sealed class DiscoveredEntry
    {
        public required string NormalizedPath { get; init; }
        public required string DisplayName { get; set; }
        public AppTrustTier TrustTier { get; set; }
        public bool IsRunning { get; set; }
        public string? WarningReasonKey { get; set; }
        public bool IsInstalledApp { get; set; }
        public bool HasMainWindow { get; set; }
        public string? PackageFamilyName { get; init; }
    }
}

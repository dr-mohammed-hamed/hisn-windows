using System.Collections.Concurrent;
using System.Diagnostics;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Data;
using Hisn.Platform.Windows.Gateways;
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

        return new DiscoveredAppInfo(
            normalizedPath,
            displayName,
            trustTier,
            IsRunning: false,
            signature,
            warningReasonKey);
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

        var parallelResults = new ConcurrentBag<DiscoveredAppInfo>();
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 4),
            CancellationToken = cancellationToken
        };

        Parallel.ForEach(discovered.Values, parallelOptions, item =>
        {
            var signature = _signatureVerifier.VerifyExecutable(item.NormalizedPath);
            parallelResults.Add(new DiscoveredAppInfo(
                item.NormalizedPath,
                item.DisplayName,
                item.TrustTier,
                item.IsRunning,
                signature,
                item.WarningReasonKey));
        });

        var results = parallelResults.ToList();

        results.Sort(static (a, b) =>
        {
            var tierComparison = a.TrustTier.CompareTo(b.TrustTier);
            if (tierComparison != 0)
            {
                return tierComparison;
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
                try
                {
                    rawPath = process.MainModule?.FileName;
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
                    warningReasonKey: null);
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
                if (appKey is null)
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
                    warningReasonKey: null);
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
                warningReasonKey: null);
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
                    warningReasonKey: null);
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

    private static void AddOrMerge(
        Dictionary<string, DiscoveredEntry> discovered,
        string normalizedPath,
        string displayName,
        AppTrustTier trustTier,
        bool isRunning,
        string? warningReasonKey)
    {
        if (discovered.TryGetValue(normalizedPath, out var existing))
        {
            if (trustTier < existing.TrustTier)
            {
                existing.TrustTier = trustTier;
                existing.DisplayName = displayName;
                existing.WarningReasonKey = warningReasonKey;
            }

            if (isRunning)
            {
                existing.IsRunning = true;
            }

            return;
        }

        discovered[normalizedPath] = new DiscoveredEntry
        {
            NormalizedPath = normalizedPath,
            DisplayName = displayName,
            TrustTier = trustTier,
            IsRunning = isRunning,
            WarningReasonKey = warningReasonKey
        };
    }

    private sealed class DiscoveredEntry
    {
        public required string NormalizedPath { get; init; }
        public required string DisplayName { get; set; }
        public AppTrustTier TrustTier { get; set; }
        public bool IsRunning { get; set; }
        public string? WarningReasonKey { get; set; }
    }
}

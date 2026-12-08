using System.Globalization;
using System.Security;
using System.Text.Json;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Data;
using Hisn.Platform.Windows.Gateways;
using Microsoft.Win32;

namespace Hisn.Platform.Windows.Implementations;

public sealed class WindowsBrowserPolicyGateway : ISafeBrowserPolicyGateway, IDisposable
{
    private const string GatewayName = "WindowsBrowserPolicyGateway";
    private const string HisnManagedValueName = "_HisnManaged";

    private const string ChromePolicyPath = @"SOFTWARE\Policies\Google\Chrome";
    private const string EdgePolicyPath = @"SOFTWARE\Policies\Microsoft\Edge";
    private const string BravePolicyPath = @"SOFTWARE\Policies\BraveSoftware\Brave";
    private const string FirefoxPolicyPath = @"SOFTWARE\Policies\Mozilla\Firefox";

    private const string ExtensionBlocklistSubKey = "ExtensionInstallBlocklist";
    private const string FirefoxDohSubKey = "DNSOverHTTPS";
    private const string FirefoxProxySubKey = "Proxy";
    private const string FirefoxExtensionSettingsValueName = "ExtensionSettings";
    private const string FirefoxPreferencesValueName = "Preferences";
    private const string FirefoxHttp3DisabledPreferencesJson = """{"network.http.http3.enable":{"Value":false,"Status":"locked"}}""";

    private static readonly string[] AllManagedRoots =
    [
        ChromePolicyPath,
        EdgePolicyPath,
        BravePolicyPath,
        FirefoxPolicyPath
    ];

    private readonly SemaphoreSlim _registryLock = new(1, 1);

    public async Task<ShieldResult> ApplyEnterpriseBrowserPoliciesAsync(
        bool blockIncognito,
        bool enforceSafeSearch,
        YouTubeRestrictedLevel youTubeLevel,
        BrowserShieldConfig browserConfig,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(browserConfig);
        cancellationToken.ThrowIfCancellationRequested();

        await _registryLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var blockedChromiumExtensions = BuildBlockedChromiumExtensionList(browserConfig);
            var blockedFirefoxJson = BuildBlockedFirefoxExtensionsJson(browserConfig);

            ApplyChromiumPolicies(
                ChromePolicyPath,
                isEdge: false,
                isBrave: false,
                blockIncognito,
                enforceSafeSearch,
                youTubeLevel,
                browserConfig,
                blockedChromiumExtensions);

            ApplyChromiumPolicies(
                EdgePolicyPath,
                isEdge: true,
                isBrave: false,
                blockIncognito,
                enforceSafeSearch,
                youTubeLevel,
                browserConfig,
                blockedChromiumExtensions);

            ApplyChromiumPolicies(
                BravePolicyPath,
                isEdge: false,
                isBrave: true,
                blockIncognito,
                enforceSafeSearch,
                youTubeLevel,
                browserConfig,
                blockedChromiumExtensions);

            ApplyFirefoxPolicies(blockIncognito, browserConfig, blockedFirefoxJson);

            return ShieldResult.Ok(GatewayName);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return ShieldResult.Fail(
                GatewayName,
                "Administrator or LocalSystem privileges required to write HKLM browser policies.");
        }
        catch (Exception ex)
        {
            return ShieldResult.Fail(GatewayName, ex.Message);
        }
        finally
        {
            _registryLock.Release();
        }
    }

    public async Task<ShieldResult> RemoveEnterpriseBrowserPoliciesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _registryLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CleanupBrowserRoot(
                ChromePolicyPath,
                valueNames:
                [
                    "IncognitoModeAvailability",
                    "ForceGoogleSafeSearch",
                    "ForceYouTubeRestrict",
                    "DnsOverHttpsMode",
                    "BrowserGuestModeEnabled",
                    "BrowserAddPersonEnabled",
                    "ProxyMode",
                    "QuicAllowed",
                    HisnManagedValueName
                ],
                subKeyNames: [ExtensionBlocklistSubKey]);

            CleanupBrowserRoot(
                EdgePolicyPath,
                valueNames:
                [
                    "InPrivateModeAvailability",
                    "ForceGoogleSafeSearch",
                    "ForceBingSafeSearch",
                    "ForceYouTubeRestrict",
                    "DnsOverHttpsMode",
                    "BrowserGuestModeEnabled",
                    "BrowserAddPersonEnabled",
                    "ProxyMode",
                    "QuicAllowed",
                    HisnManagedValueName
                ],
                subKeyNames: [ExtensionBlocklistSubKey]);

            CleanupBrowserRoot(
                BravePolicyPath,
                valueNames:
                [
                    "IncognitoModeAvailability",
                    "ForceGoogleSafeSearch",
                    "ForceYouTubeRestrict",
                    "DnsOverHttpsMode",
                    "BrowserGuestModeEnabled",
                    "BrowserAddPersonEnabled",
                    "ProxyMode",
                    "QuicAllowed",
                    "TorDisabled",
                    HisnManagedValueName
                ],
                subKeyNames: [ExtensionBlocklistSubKey]);

            CleanupBrowserRoot(
                FirefoxPolicyPath,
                valueNames:
                [
                    "DisablePrivateBrowsing",
                    FirefoxExtensionSettingsValueName,
                    FirefoxPreferencesValueName,
                    HisnManagedValueName
                ],
                subKeyNames: [FirefoxDohSubKey, FirefoxProxySubKey]);

            return ShieldResult.Ok(GatewayName);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return ShieldResult.Fail(
                GatewayName,
                "Administrator or LocalSystem privileges required to remove HKLM browser policies.");
        }
        catch (Exception ex)
        {
            return ShieldResult.Fail(GatewayName, ex.Message);
        }
        finally
        {
            _registryLock.Release();
        }
    }

    public async Task<bool> ArePoliciesEnforcedAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _registryLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var root in AllManagedRoots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var key = Registry.LocalMachine.OpenSubKey(root, writable: false);
                if (key is not null && EqualsDword(key.GetValue(HisnManagedValueName), 1))
                {
                    return true;
                }
            }

            return false;
        }
        finally
        {
            _registryLock.Release();
        }
    }

    public async Task<bool> ArePoliciesEnforcedAsync(
        bool blockIncognito,
        bool enforceSafeSearch,
        YouTubeRestrictedLevel youTubeLevel,
        BrowserShieldConfig browserConfig,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(browserConfig);
        cancellationToken.ThrowIfCancellationRequested();

        await _registryLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var blockedChromiumExtensions = BuildBlockedChromiumExtensionList(browserConfig);
            var blockedFirefoxJson = BuildBlockedFirefoxExtensionsJson(browserConfig);

            return VerifyChromiumPolicies(ChromePolicyPath, isEdge: false, isBrave: false, blockIncognito, enforceSafeSearch, youTubeLevel, browserConfig, blockedChromiumExtensions)
                && VerifyChromiumPolicies(EdgePolicyPath, isEdge: true, isBrave: false, blockIncognito, enforceSafeSearch, youTubeLevel, browserConfig, blockedChromiumExtensions)
                && VerifyChromiumPolicies(BravePolicyPath, isEdge: false, isBrave: true, blockIncognito, enforceSafeSearch, youTubeLevel, browserConfig, blockedChromiumExtensions)
                && VerifyFirefoxPolicies(blockIncognito, browserConfig, blockedFirefoxJson);
        }
        finally
        {
            _registryLock.Release();
        }
    }

    public void Dispose()
    {
        _registryLock.Dispose();
    }

    private static void ApplyChromiumPolicies(
        string rootPath,
        bool isEdge,
        bool isBrave,
        bool blockIncognito,
        bool enforceSafeSearch,
        YouTubeRestrictedLevel youTubeLevel,
        BrowserShieldConfig browserConfig,
        List<string> blockedExtensions)
    {
        using var key = Registry.LocalMachine.CreateSubKey(rootPath, writable: true);
        SetOrDeleteDword(key, HisnManagedValueName, 1);

        var incognitoValueName = isEdge ? "InPrivateModeAvailability" : "IncognitoModeAvailability";
        SetOrDeleteDword(key, incognitoValueName, blockIncognito ? 1 : null);

        SetOrDeleteDword(key, "ForceGoogleSafeSearch", enforceSafeSearch ? 1 : null);
        if (isEdge)
        {
            SetOrDeleteDword(key, "ForceBingSafeSearch", enforceSafeSearch ? 2 : null);
        }

        SetOrDeleteDword(
            key,
            "ForceYouTubeRestrict",
            youTubeLevel != YouTubeRestrictedLevel.Disabled ? (int)youTubeLevel : null);

        SetOrDeleteString(key, "DnsOverHttpsMode", browserConfig.EnforceDohDisabled ? "off" : null);

        SetOrDeleteDword(key, "BrowserGuestModeEnabled", browserConfig.BlockGuestModeAndProfileCreation ? 0 : null);
        SetOrDeleteDword(key, "BrowserAddPersonEnabled", browserConfig.BlockGuestModeAndProfileCreation ? 0 : null);

        SetOrDeleteString(key, "ProxyMode", browserConfig.ForceDirectProxy ? "direct" : null);
        SetOrDeleteDword(key, "QuicAllowed", browserConfig.BlockQuicProtocol ? 0 : null);

        if (isBrave)
        {
            SetOrDeleteDword(key, "TorDisabled", browserConfig.BlockBraveTor ? 1 : null);
        }

        if (blockedExtensions.Count == 0)
        {
            using var existingExtKey = key.OpenSubKey(ExtensionBlocklistSubKey, writable: false);
            if (existingExtKey is not null)
            {
                key.DeleteSubKeyTree(ExtensionBlocklistSubKey, throwOnMissingSubKey: false);
            }
            return;
        }

        if (!ChromiumExtensionsMatch(key, blockedExtensions))
        {
            key.DeleteSubKeyTree(ExtensionBlocklistSubKey, throwOnMissingSubKey: false);
            using var extKey = key.CreateSubKey(ExtensionBlocklistSubKey, writable: true);
            for (var i = 0; i < blockedExtensions.Count; i++)
            {
                extKey.SetValue((i + 1).ToString(CultureInfo.InvariantCulture), blockedExtensions[i], RegistryValueKind.String);
            }
        }
    }

    private static void ApplyFirefoxPolicies(
        bool blockIncognito,
        BrowserShieldConfig browserConfig,
        string? blockedFirefoxJson)
    {
        using var key = Registry.LocalMachine.CreateSubKey(FirefoxPolicyPath, writable: true);
        SetOrDeleteDword(key, HisnManagedValueName, 1);

        SetOrDeleteDword(key, "DisablePrivateBrowsing", blockIncognito ? 1 : null);
        SetOrDeleteString(key, FirefoxExtensionSettingsValueName, blockedFirefoxJson);
        SetOrDeleteString(
            key,
            FirefoxPreferencesValueName,
            browserConfig.BlockQuicProtocol ? FirefoxHttp3DisabledPreferencesJson : null);

        if (browserConfig.EnforceDohDisabled)
        {
            using var dohKey = key.CreateSubKey(FirefoxDohSubKey, writable: true);
            SetOrDeleteDword(dohKey, "Enabled", 0);
            SetOrDeleteDword(dohKey, "Locked", 1);
        }
        else
        {
            using var existingDoh = key.OpenSubKey(FirefoxDohSubKey, writable: false);
            if (existingDoh is not null)
            {
                key.DeleteSubKeyTree(FirefoxDohSubKey, throwOnMissingSubKey: false);
            }
        }

        if (browserConfig.ForceDirectProxy)
        {
            using var proxyKey = key.CreateSubKey(FirefoxProxySubKey, writable: true);
            SetOrDeleteString(proxyKey, "Mode", "none");
            SetOrDeleteDword(proxyKey, "Locked", 1);
        }
        else
        {
            using var existingProxy = key.OpenSubKey(FirefoxProxySubKey, writable: false);
            if (existingProxy is not null)
            {
                key.DeleteSubKeyTree(FirefoxProxySubKey, throwOnMissingSubKey: false);
            }
        }
    }

    private static bool VerifyChromiumPolicies(
        string rootPath,
        bool isEdge,
        bool isBrave,
        bool blockIncognito,
        bool enforceSafeSearch,
        YouTubeRestrictedLevel youTubeLevel,
        BrowserShieldConfig browserConfig,
        List<string> blockedExtensions)
    {
        using var key = Registry.LocalMachine.OpenSubKey(rootPath, writable: false);
        if (key is null || !EqualsDword(key.GetValue(HisnManagedValueName), 1))
        {
            return false;
        }

        var incognitoValueName = isEdge ? "InPrivateModeAvailability" : "IncognitoModeAvailability";
        if (blockIncognito && !EqualsDword(key.GetValue(incognitoValueName), 1))
        {
            return false;
        }

        if (enforceSafeSearch)
        {
            if (!EqualsDword(key.GetValue("ForceGoogleSafeSearch"), 1))
            {
                return false;
            }

            if (isEdge && !EqualsDword(key.GetValue("ForceBingSafeSearch"), 2))
            {
                return false;
            }
        }

        if (youTubeLevel != YouTubeRestrictedLevel.Disabled &&
            !EqualsDword(key.GetValue("ForceYouTubeRestrict"), (int)youTubeLevel))
        {
            return false;
        }

        if (browserConfig.EnforceDohDisabled &&
            !EqualsString(key.GetValue("DnsOverHttpsMode"), "off"))
        {
            return false;
        }

        if (browserConfig.BlockGuestModeAndProfileCreation &&
            (!EqualsDword(key.GetValue("BrowserGuestModeEnabled"), 0) ||
             !EqualsDword(key.GetValue("BrowserAddPersonEnabled"), 0)))
        {
            return false;
        }

        if (browserConfig.ForceDirectProxy &&
            !EqualsString(key.GetValue("ProxyMode"), "direct"))
        {
            return false;
        }

        if (browserConfig.BlockQuicProtocol &&
            !EqualsDword(key.GetValue("QuicAllowed"), 0))
        {
            return false;
        }

        if (isBrave && browserConfig.BlockBraveTor &&
            !EqualsDword(key.GetValue("TorDisabled"), 1))
        {
            return false;
        }

        if (blockedExtensions.Count > 0 && !ChromiumExtensionsMatch(key, blockedExtensions))
        {
            return false;
        }

        return true;
    }

    private static bool ChromiumExtensionsMatch(RegistryKey rootKey, List<string> expectedExtensions)
    {
        using var extKey = rootKey.OpenSubKey(ExtensionBlocklistSubKey, writable: false);
        if (extKey is null)
        {
            return false;
        }

        var actualSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var valueName in extKey.GetValueNames())
        {
            if (extKey.GetValue(valueName) is string extId && !string.IsNullOrWhiteSpace(extId))
            {
                actualSet.Add(extId);
            }
        }

        return actualSet.Count == expectedExtensions.Count && expectedExtensions.All(actualSet.Contains);
    }

    private static bool VerifyFirefoxPolicies(
        bool blockIncognito,
        BrowserShieldConfig browserConfig,
        string? blockedFirefoxJson)
    {
        using var key = Registry.LocalMachine.OpenSubKey(FirefoxPolicyPath, writable: false);
        if (key is null || !EqualsDword(key.GetValue(HisnManagedValueName), 1))
        {
            return false;
        }

        if (blockIncognito && !EqualsDword(key.GetValue("DisablePrivateBrowsing"), 1))
        {
            return false;
        }

        if (blockedFirefoxJson is not null &&
            !EqualsString(key.GetValue(FirefoxExtensionSettingsValueName), blockedFirefoxJson))
        {
            return false;
        }

        if (browserConfig.BlockQuicProtocol &&
            !EqualsString(key.GetValue(FirefoxPreferencesValueName), FirefoxHttp3DisabledPreferencesJson))
        {
            return false;
        }

        if (browserConfig.EnforceDohDisabled)
        {
            using var dohKey = key.OpenSubKey(FirefoxDohSubKey, writable: false);
            if (dohKey is null ||
                !EqualsDword(dohKey.GetValue("Enabled"), 0) ||
                !EqualsDword(dohKey.GetValue("Locked"), 1))
            {
                return false;
            }
        }

        if (browserConfig.ForceDirectProxy)
        {
            using var proxyKey = key.OpenSubKey(FirefoxProxySubKey, writable: false);
            if (proxyKey is null ||
                !EqualsString(proxyKey.GetValue("Mode"), "none") ||
                !EqualsDword(proxyKey.GetValue("Locked"), 1))
            {
                return false;
            }
        }

        return true;
    }

    private static void CleanupBrowserRoot(string rootPath, string[] valueNames, string[] subKeyNames)
    {
        bool shouldDeleteRoot;
        using (var key = Registry.LocalMachine.OpenSubKey(rootPath, writable: true))
        {
            if (key is null)
            {
                return;
            }

            foreach (var valueName in valueNames)
            {
                key.DeleteValue(valueName, throwOnMissingValue: false);
            }

            foreach (var subKeyName in subKeyNames)
            {
                key.DeleteSubKeyTree(subKeyName, throwOnMissingSubKey: false);
            }

            shouldDeleteRoot = key.ValueCount == 0 && key.SubKeyCount == 0;
        }

        if (shouldDeleteRoot)
        {
            Registry.LocalMachine.DeleteSubKey(rootPath, throwOnMissingSubKey: false);
        }
    }

    private static List<string> BuildBlockedChromiumExtensionList(BrowserShieldConfig browserConfig)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        if (browserConfig.BlockKnownVpnExtensions)
        {
            foreach (var id in KnownVpnExtensions.ChromiumIds)
            {
                if (seen.Add(id))
                {
                    result.Add(id);
                }
            }
        }

        foreach (var customId in browserConfig.CustomBlockedExtensionIds)
        {
            var trimmed = customId?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed) &&
                KnownVpnExtensions.IsChromiumExtensionId(trimmed) &&
                seen.Add(trimmed))
            {
                result.Add(trimmed);
            }
        }

        return result;
    }

    private static string? BuildBlockedFirefoxExtensionsJson(BrowserShieldConfig browserConfig)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        if (browserConfig.BlockKnownVpnExtensions)
        {
            foreach (var id in KnownVpnExtensions.FirefoxIds)
            {
                if (seen.Add(id))
                {
                    entries[id] = new { installation_mode = "blocked" };
                }
            }
        }

        foreach (var customId in browserConfig.CustomBlockedExtensionIds)
        {
            var trimmed = customId?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed) &&
                KnownVpnExtensions.IsFirefoxExtensionId(trimmed) &&
                seen.Add(trimmed))
            {
                entries[trimmed] = new { installation_mode = "blocked" };
            }
        }

        return entries.Count == 0 ? null : JsonSerializer.Serialize(entries);
    }

    private static void SetOrDeleteDword(RegistryKey key, string valueName, int? value)
    {
        var existing = key.GetValue(valueName);
        if (value.HasValue)
        {
            if (!EqualsDword(existing, value.Value))
            {
                key.SetValue(valueName, value.Value, RegistryValueKind.DWord);
            }
        }
        else if (existing is not null)
        {
            key.DeleteValue(valueName, throwOnMissingValue: false);
        }
    }

    private static void SetOrDeleteString(RegistryKey key, string valueName, string? value)
    {
        var existing = key.GetValue(valueName);
        if (value is not null)
        {
            if (!EqualsString(existing, value))
            {
                key.SetValue(valueName, value, RegistryValueKind.String);
            }
        }
        else if (existing is not null)
        {
            key.DeleteValue(valueName, throwOnMissingValue: false);
        }
    }

    private static bool EqualsDword(object? value, int expected) =>
        value is int intVal && intVal == expected;

    private static bool EqualsString(object? value, string expected) =>
        value is string strVal && string.Equals(strVal, expected, StringComparison.OrdinalIgnoreCase);
}

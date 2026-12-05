using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Hisn.Platform.Windows.Gateways;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Hisn.Platform.Windows.Implementations;

public sealed class WindowsAppIconExtractorGateway : ISafeAppIconExtractorGateway
{
    private static readonly TimeSpan DefaultCacheRetention = TimeSpan.FromDays(30);
    private static readonly TimeSpan CacheTouchInterval = TimeSpan.FromDays(1);
    private static readonly TimeSpan StaleTempFileRetention = TimeSpan.FromHours(1);
    private static readonly TimeSpan NegativeCacheTtl = TimeSpan.FromMinutes(10);

    private readonly string _cacheDirectory;
    private readonly bool _applyHardenedAcl;
    private readonly ConcurrentDictionary<string, DateTime> _failedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _extractionLocks = new(StringComparer.OrdinalIgnoreCase);

    public WindowsAppIconExtractorGateway(string? cacheDirectory = null)
    {
        _applyHardenedAcl = string.IsNullOrWhiteSpace(cacheDirectory);
        _cacheDirectory = _applyHardenedAcl
            ? GetDefaultCacheDirectory()
            : cacheDirectory!;

        try
        {
            if (EnsureSafeCacheDirectory())
            {
                EvictStaleCacheEntries(DefaultCacheRetention);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or SecurityException)
        {
            // Never fail service startup if icon cache directory initialization encounters an IO issue.
        }
    }

    public static string GetDefaultCacheDirectory()
    {
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrEmpty(programData))
        {
            programData = @"C:\ProgramData";
        }

        // MUST remain sibling to %ProgramData%\Hisn\data (never inside data\, which is locked SYSTEM-only).
        return Path.Combine(programData, "Hisn", "icon-cache");
    }

    public string? TryGetCachedIconPath(string normalizedExecutablePath)
    {
        if (!IsSafeCacheDirectory())
        {
            return null;
        }

        var metadata = ComputeCacheFileMetadata(normalizedExecutablePath);
        if (metadata is null || !File.Exists(metadata.Value.CachePath))
        {
            return null;
        }

        TouchLastWriteTimeIfStale(metadata.Value.CachePath);
        return metadata.Value.CachePath;
    }

    public string? GetOrExtractIconPath(string normalizedExecutablePath)
    {
        if (string.IsNullOrWhiteSpace(normalizedExecutablePath) || !IsSafeCacheDirectory())
        {
            return null;
        }

        var metadata = ComputeCacheFileMetadata(normalizedExecutablePath);
        if (metadata is null)
        {
            return null;
        }

        var (cacheKey, cachePath) = metadata.Value;

        if (File.Exists(cachePath))
        {
            TouchLastWriteTimeIfStale(cachePath);
            return cachePath;
        }

        if (_failedKeys.TryGetValue(cacheKey, out var failedAtUtc))
        {
            if (DateTime.UtcNow - failedAtUtc < NegativeCacheTtl)
            {
                return null;
            }

            _failedKeys.TryRemove(cacheKey, out _);
        }

        var gate = _extractionLocks.GetOrAdd(cachePath, static _ => new SemaphoreSlim(1, 1));
        gate.Wait();
        try
        {
            if (!EnsureSafeCacheDirectory())
            {
                return null;
            }

            if (File.Exists(cachePath))
            {
                TouchLastWriteTimeIfStale(cachePath);
                return cachePath;
            }

            var hIcon = ExtractBestIconHandle(normalizedExecutablePath);
            if (hIcon == HICON.Null)
            {
                _failedKeys[cacheKey] = DateTime.UtcNow;
                return null;
            }

            var tempPath = $"{cachePath}.{Guid.NewGuid():N}.tmp";
            var moved = false;
            try
            {
                try
                {
                    SaveIconAsPng(hIcon, tempPath);
                }
                finally
                {
                    PInvoke.DestroyIcon(hIcon);
                }

                File.Move(tempPath, cachePath, overwrite: true);
                moved = true;
                return cachePath;
            }
            finally
            {
                if (!moved)
                {
                    TryDeleteFile(tempPath);
                }
            }
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or SecurityException
            or System.Runtime.InteropServices.ExternalException)
        {
            // Do not permanently negative-cache transient IO/sharing errors.
            return null;
        }
        finally
        {
            gate.Release();
        }
    }

    public void EvictStaleCacheEntries(TimeSpan maxAge)
    {
        if (!Directory.Exists(_cacheDirectory) || !IsSafeCacheDirectory())
        {
            return;
        }

        var cutoffUtc = DateTime.UtcNow - maxAge;
        var tempCutoffUtc = DateTime.UtcNow - StaleTempFileRetention;
        try
        {
            foreach (var file in Directory.EnumerateFiles(_cacheDirectory, "*.png", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoffUtc)
                    {
                        File.Delete(file);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best-effort eviction.
                }
            }

            foreach (var tempFile in Directory.EnumerateFiles(_cacheDirectory, "*.tmp", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(tempFile) < tempCutoffUtc)
                    {
                        File.Delete(tempFile);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best-effort eviction.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort eviction.
        }
    }

    private bool EnsureSafeCacheDirectory()
    {
        if (!IsSafeCacheDirectory())
        {
            return false;
        }

        var dirInfo = Directory.CreateDirectory(_cacheDirectory);
        if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            return false;
        }

        if (_applyHardenedAcl)
        {
            try
            {
                var security = new DirectorySecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

                var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
                var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                var usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

                security.AddAccessRule(new FileSystemAccessRule(
                    systemSid,
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));
                security.AddAccessRule(new FileSystemAccessRule(
                    adminsSid,
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));
                security.AddAccessRule(new FileSystemAccessRule(
                    usersSid,
                    FileSystemRights.ReadAndExecute,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));

                dirInfo.SetAccessControl(security);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
            {
                // Non-admin test/dev processes cannot re-ACL %ProgramData%; fail safe if directory is a reparse point.
            }
        }

        return true;
    }

    private bool IsSafeCacheDirectory()
    {
        try
        {
            var parent = Path.GetDirectoryName(_cacheDirectory);
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent) &&
                (File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            if (Directory.Exists(_cacheDirectory) &&
                (File.GetAttributes(_cacheDirectory) & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    private static void TouchLastWriteTimeIfStale(string cachePath)
    {
        try
        {
            var nowUtc = DateTime.UtcNow;
            if (nowUtc - File.GetLastWriteTimeUtc(cachePath) >= CacheTouchInterval)
            {
                File.SetLastWriteTimeUtc(cachePath, nowUtc);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort touch; UI reading or unprivileged caller may not have write permission.
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private (string CacheKey, string CachePath)? ComputeCacheFileMetadata(string normalizedExecutablePath)
    {
        if (string.IsNullOrWhiteSpace(normalizedExecutablePath) || !File.Exists(normalizedExecutablePath))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(normalizedExecutablePath);
            var keySource = $"{normalizedExecutablePath.ToUpperInvariant()}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";
            var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(keySource));
            var hexHash = Convert.ToHexStringLower(hashBytes).Substring(0, 16);
            return (keySource, Path.Combine(_cacheDirectory, $"{hexHash}.png"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static unsafe void SaveIconAsPng(HICON hIcon, string tempPath)
    {
        using var icon = Icon.FromHandle((IntPtr)hIcon.Value);
        using var bitmap = icon.ToBitmap();
        bitmap.Save(tempPath, ImageFormat.Png);
    }

    private static unsafe HICON ExtractBestIconHandle(string executablePath)
    {
        var handle = ExtractSingleIconHandle(executablePath, 48);
        if (handle != HICON.Null)
        {
            return handle;
        }

        return ExtractSingleIconHandle(executablePath, 32);
    }

    private static unsafe HICON ExtractSingleIconHandle(string executablePath, int size)
    {
        HICON hIcon = HICON.Null;
        uint iconId = 0;
        uint extractedCount;

        fixed (char* pPath = executablePath)
        {
            extractedCount = PInvoke.PrivateExtractIcons(
                new PCWSTR(pPath),
                0,
                size,
                size,
                &hIcon,
                &iconId,
                1,
                0);
        }

        if (extractedCount == 0 || extractedCount == uint.MaxValue || hIcon == HICON.Null)
        {
            if (hIcon != HICON.Null)
            {
                PInvoke.DestroyIcon(hIcon);
            }

            return HICON.Null;
        }

        return hIcon;
    }
}

namespace Hisn.Platform.Windows.Gateways;

public interface ISafeAppIconExtractorGateway
{
    /// <summary>
    /// Returns the cached PNG file path if already extracted and up-to-date; otherwise null without performing extraction.
    /// </summary>
    string? TryGetCachedIconPath(string normalizedExecutablePath);

    /// <summary>
    /// Returns the cached PNG file path, extracting and caching it on demand if not yet cached.
    /// Returns null if the executable has no embedded icon or extraction fails.
    /// </summary>
    string? GetOrExtractIconPath(string normalizedExecutablePath);

    /// <summary>
    /// Removes cached icon PNGs that have not been accessed/written within the retention window.
    /// </summary>
    void EvictStaleCacheEntries(TimeSpan maxAge);
}

using System.Collections.Concurrent;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class StubAppIconExtractorGateway : ISafeAppIconExtractorGateway
{
    private readonly ConcurrentDictionary<string, string?> _icons = new(StringComparer.OrdinalIgnoreCase);

    public void SetIconPath(string normalizedExecutablePath, string? iconPngPath)
    {
        _icons[normalizedExecutablePath] = iconPngPath;
    }

    public string? TryGetCachedIconPath(string normalizedExecutablePath) =>
        _icons.TryGetValue(normalizedExecutablePath, out var path) ? path : null;

    public string? GetOrExtractIconPath(string normalizedExecutablePath) =>
        TryGetCachedIconPath(normalizedExecutablePath);

    public void EvictStaleCacheEntries(TimeSpan maxAge)
    {
    }
}

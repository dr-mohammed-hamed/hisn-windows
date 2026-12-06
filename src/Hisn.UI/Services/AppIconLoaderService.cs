using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Hisn.Ipc.Contracts;

namespace Hisn.UI.Services;

public sealed class AppIconLoaderService : IDisposable
{
    private readonly IIpcClient _ipcClient;
    private readonly ConcurrentDictionary<string, ImageSource> _memoryCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<ImageSource?>> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _ipcConcurrencyGate = new(4, 4);
    private readonly CancellationTokenSource _disposeCts = new();
    private int _disposed;

    public AppIconLoaderService(IIpcClient ipcClient)
    {
        _ipcClient = ipcClient ?? throw new ArgumentNullException(nameof(ipcClient));
    }

    public bool TryGetCached(string normalizedPath, out ImageSource? icon)
    {
        if (!string.IsNullOrWhiteSpace(normalizedPath) && _memoryCache.TryGetValue(normalizedPath, out var cached))
        {
            icon = cached;
            return true;
        }

        icon = null;
        return false;
    }

    public async Task<ImageSource?> GetIconAsync(
        string normalizedPath,
        string? initialIconCachePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(normalizedPath) || Volatile.Read(ref _disposed) != 0)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (_memoryCache.TryGetValue(normalizedPath, out var cached))
        {
            return cached;
        }

        CancellationToken disposeToken;
        try
        {
            disposeToken = _disposeCts.Token;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }

        var sharedTask = _inFlight.GetOrAdd(
            normalizedPath,
            key => LoadAndCacheCoreAsync(key, initialIconCachePath, disposeToken));

        return await sharedTask.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<ImageSource?> LoadAndCacheCoreAsync(
        string normalizedPath,
        string? initialIconCachePath,
        CancellationToken cancellationToken)
    {
        try
        {
            var pngPath = initialIconCachePath;
            var hasLocalCache = !string.IsNullOrWhiteSpace(pngPath) &&
                await Task.Run(() => File.Exists(pngPath), cancellationToken).ConfigureAwait(false);

            if (!hasLocalCache)
            {
                await _ipcConcurrencyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var response = await _ipcClient.GetAppIconAsync(normalizedPath, cancellationToken).ConfigureAwait(false);
                    pngPath = response is { Success: true } ? response.IconCachePath : null;
                }
                finally
                {
                    if (Volatile.Read(ref _disposed) == 0)
                    {
                        try
                        {
                            _ipcConcurrencyGate.Release();
                        }
                        catch (ObjectDisposedException)
                        {
                            // Disposed concurrently while in-flight
                        }
                    }
                }

                hasLocalCache = !string.IsNullOrWhiteSpace(pngPath) &&
                    await Task.Run(() => File.Exists(pngPath), cancellationToken).ConfigureAwait(false);
            }

            if (!hasLocalCache || string.IsNullOrWhiteSpace(pngPath))
            {
                return null;
            }

            var image = await Task.Run(() => DecodeFrozenBitmap(pngPath), cancellationToken).ConfigureAwait(false);
            if (image is not null)
            {
                _memoryCache[normalizedPath] = image;
            }

            return image;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or TimeoutException)
        {
            return null;
        }
        finally
        {
            _inFlight.TryRemove(normalizedPath, out _);
        }
    }

    internal static ImageSource? DecodeFrozenBitmap(string pngPath)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(pngPath, UriKind.Absolute);
            bitmap.DecodePixelWidth = 48;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or UriFormatException or InvalidOperationException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _disposeCts.Cancel();
        _disposeCts.Dispose();
        _ipcConcurrencyGate.Dispose();
        _inFlight.Clear();
        _memoryCache.Clear();
    }
}

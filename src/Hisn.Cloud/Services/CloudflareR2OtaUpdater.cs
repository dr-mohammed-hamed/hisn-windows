using System.Net.Http.Headers;
using System.Net.Http.Json;
using Hisn.Cloud.Contracts;
using Hisn.Cloud.Models;

namespace Hisn.Cloud.Services;

public sealed class CloudflareR2OtaUpdater : IOtaUpdater
{
    public const string DefaultManifestUrl =
        "https://pub-e568dc85c0ec4f2fb3d1b90e310b4310.r2.dev/windows/version.json";

    private static readonly TimeSpan ChunkReadTimeout = TimeSpan.FromSeconds(60);

    private readonly HttpClient _httpClient;
    private readonly string? _manifestUrl;

    public CloudflareR2OtaUpdater(HttpClient httpClient, string? manifestUrl)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _manifestUrl = manifestUrl;
    }

    public async Task<OtaManifestDto?> CheckForUpdatesAsync(
        string currentVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currentVersion);

        if (string.IsNullOrWhiteSpace(_manifestUrl))
        {
            return null;
        }

        ValidateUpdateUrl(_manifestUrl);

        using var request = new HttpRequestMessage(HttpMethod.Get, _manifestUrl);
        request.Headers.CacheControl = new CacheControlHeaderValue
        {
            NoCache = true,
            NoStore = true
        };

        using HttpResponseMessage response = await _httpClient
            .SendAsync(request, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        OtaManifestDto? manifest = await response.Content
            .ReadFromJsonAsync<OtaManifestDto>(cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (manifest is null)
        {
            return null;
        }

        if (!SignedUpdateVerifier.TryParseComparableVersion(currentVersion, out Version? current) ||
            !SignedUpdateVerifier.TryParseComparableVersion(manifest.TargetVersion, out Version? target))
        {
            return null;
        }

        return target > current ? manifest : null;
    }

    public async Task<string> DownloadUpdatePackageAsync(
        OtaManifestDto manifest,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(manifest.DownloadUrl);
        ValidateUpdateUrl(manifest.DownloadUrl);

        if (manifest.PackageSizeBytes > SignedUpdateVerifier.MaxPackageSizeBytes)
        {
            throw new InvalidDataException(
                $"Declared package size ({manifest.PackageSizeBytes} bytes) exceeds maximum allowed ({SignedUpdateVerifier.MaxPackageSizeBytes} bytes).");
        }

        using HttpResponseMessage response = await _httpClient
            .GetAsync(manifest.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        long? contentLength = response.Content.Headers.ContentLength;
        if (contentLength > SignedUpdateVerifier.MaxPackageSizeBytes)
        {
            throw new InvalidDataException(
                $"Remote package size ({contentLength} bytes) exceeds maximum allowed ({SignedUpdateVerifier.MaxPackageSizeBytes} bytes).");
        }

        string tempFilePath = Path.Combine(
            Path.GetTempPath(),
            $"hisn-update-{Guid.NewGuid():N}.hisnup");

        byte[] buffer = new byte[81920];
        long totalRead = 0;

        try
        {
            await using Stream networkStream = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);

            await using var fileStream = new FileStream(
                tempFilePath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true);

            using var chunkTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            while (true)
            {
                chunkTimeoutCts.CancelAfter(ChunkReadTimeout);

                int bytesRead;
                try
                {
                    bytesRead = await networkStream
                        .ReadAsync(buffer.AsMemory(), chunkTimeoutCts.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"Timed out after {ChunkReadTimeout.TotalSeconds:F0} seconds waiting for update package data.",
                        ex);
                }

                if (bytesRead == 0)
                {
                    break;
                }

                totalRead += bytesRead;
                if (totalRead > SignedUpdateVerifier.MaxPackageSizeBytes)
                {
                    throw new InvalidDataException(
                        $"Downloaded package exceeded maximum allowed size ({SignedUpdateVerifier.MaxPackageSizeBytes} bytes).");
                }

                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);

                if (progress is not null && contentLength is > 0)
                {
                    progress.Report(Math.Clamp((double)totalRead / contentLength.Value, 0.0, 1.0));
                }
            }

            progress?.Report(1.0);
            return tempFilePath;
        }
        catch
        {
            if (File.Exists(tempFilePath))
            {
                File.Delete(tempFilePath);
            }
            throw;
        }
    }

    private static void ValidateUpdateUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            throw new InvalidOperationException($"Update URL is not a valid absolute URI: '{url}'.");
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        throw new InvalidOperationException(
            $"Update URL must use HTTPS (or HTTP on localhost/127.0.0.1 for local testing): '{url}'.");
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Hisn.Cloud.Models;
using Hisn.Cloud.Services;
using Xunit;

namespace Hisn.Tests.Cloud;

public sealed class CloudflareR2OtaUpdaterTests
{
    [Fact]
    public async Task CheckForUpdatesAsync_NewerTargetVersion_ReturnsManifestAndSendsNoCacheHeader()
    {
        var expectedManifest = new OtaManifestDto(
            TargetVersion: "1.0.2",
            DownloadUrl: "https://updates.example.com/hisn-1.0.2.hisnup",
            Sha256Hash: "abc123",
            ExpectedAuthenticodeSubject: "CN=Hisn",
            PackageSizeBytes: 1024,
            ReleasedAtUtc: DateTimeOffset.UtcNow,
            IsMandatorySecurityUpdate: true,
            ReleaseNotes: "Bug fixes");

        HttpRequestMessage? capturedRequest = null;
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            capturedRequest = request;
            string json = JsonSerializer.Serialize(expectedManifest);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        using var httpClient = new HttpClient(handler);
        var updater = new CloudflareR2OtaUpdater(httpClient, "https://updates.example.com/version.json");

        OtaManifestDto? result = await updater.CheckForUpdatesAsync("1.0.1");

        Assert.NotNull(result);
        Assert.Equal("1.0.2", result.TargetVersion);
        Assert.Equal(expectedManifest.DownloadUrl, result.DownloadUrl);
        Assert.True(result.IsMandatorySecurityUpdate);
        Assert.NotNull(capturedRequest);
        CacheControlHeaderValue? cacheControl = capturedRequest.Headers.CacheControl;
        Assert.NotNull(cacheControl);
        Assert.True(cacheControl.NoCache);
        Assert.True(cacheControl.NoStore);
    }

    [Theory]
    [InlineData("1.0.2", "1.0.2")]
    [InlineData("1.0.3", "1.0.2")]
    public async Task CheckForUpdatesAsync_TargetNotNewerThanCurrent_ReturnsNull(
        string currentVersion,
        string targetVersion)
    {
        var manifest = new OtaManifestDto(
            TargetVersion: targetVersion,
            DownloadUrl: "https://updates.example.com/hisn.hisnup",
            Sha256Hash: "abc123",
            ExpectedAuthenticodeSubject: "CN=Hisn",
            PackageSizeBytes: 1024,
            ReleasedAtUtc: DateTimeOffset.UtcNow,
            IsMandatorySecurityUpdate: false);

        var handler = new StubHttpMessageHandler((_, _) =>
        {
            string json = JsonSerializer.Serialize(manifest);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        using var httpClient = new HttpClient(handler);
        var updater = new CloudflareR2OtaUpdater(httpClient, "https://updates.example.com/version.json");

        OtaManifestDto? result = await updater.CheckForUpdatesAsync(currentVersion);

        Assert.Null(result);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_NonHttpsExternalUrl_ThrowsInvalidOperationException()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP handler should not be invoked for insecure URLs."));

        using var httpClient = new HttpClient(handler);
        var updater = new CloudflareR2OtaUpdater(httpClient, "http://updates.example.com/version.json");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            updater.CheckForUpdatesAsync("1.0.0"));
    }

    [Fact]
    public async Task CheckForUpdatesAsync_HttpLocalhostUrl_IsAllowedForLocalTesting()
    {
        var manifest = new OtaManifestDto(
            TargetVersion: "1.1.0",
            DownloadUrl: "http://localhost:8080/hisn-1.1.0.hisnup",
            Sha256Hash: "abc123",
            ExpectedAuthenticodeSubject: "CN=Hisn",
            PackageSizeBytes: 512,
            ReleasedAtUtc: DateTimeOffset.UtcNow,
            IsMandatorySecurityUpdate: false);

        var handler = new StubHttpMessageHandler((_, _) =>
        {
            string json = JsonSerializer.Serialize(manifest);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        using var httpClient = new HttpClient(handler);
        var updater = new CloudflareR2OtaUpdater(httpClient, "http://localhost:8080/version.json");

        OtaManifestDto? result = await updater.CheckForUpdatesAsync("1.0.0");

        Assert.NotNull(result);
        Assert.Equal("1.1.0", result.TargetVersion);
    }

    [Fact]
    public async Task DownloadUpdatePackageAsync_ValidPackage_DownloadsToTempFileAndReportsProgress()
    {
        byte[] payloadBytes = Encoding.UTF8.GetBytes("fake-hisnup-binary-payload-content");
        var manifest = new OtaManifestDto(
            TargetVersion: "1.0.2",
            DownloadUrl: "https://updates.example.com/hisn-1.0.2.hisnup",
            Sha256Hash: "abc123",
            ExpectedAuthenticodeSubject: "CN=Hisn",
            PackageSizeBytes: payloadBytes.Length,
            ReleasedAtUtc: DateTimeOffset.UtcNow,
            IsMandatorySecurityUpdate: false);

        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var content = new ByteArrayContent(payloadBytes);
            content.Headers.ContentLength = payloadBytes.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content
            });
        });

        using var httpClient = new HttpClient(handler);
        var updater = new CloudflareR2OtaUpdater(httpClient, "https://updates.example.com/version.json");
        var progress = new RecordingProgress();

        string? downloadedPath = null;
        try
        {
            downloadedPath = await updater.DownloadUpdatePackageAsync(manifest, progress);

            Assert.True(File.Exists(downloadedPath));
            byte[] actualBytes = await File.ReadAllBytesAsync(downloadedPath);
            Assert.Equal(payloadBytes, actualBytes);
            Assert.NotEmpty(progress.Values);
            Assert.True(progress.Values[0] > 0.0);
            Assert.Equal(1.0, progress.Values[^1]);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(downloadedPath) && File.Exists(downloadedPath))
            {
                File.Delete(downloadedPath);
            }
        }
    }

    [Fact]
    public async Task DownloadUpdatePackageAsync_DeclaredSizeExceedsMaxPackageSizeBytes_ThrowsInvalidDataException()
    {
        var manifest = new OtaManifestDto(
            TargetVersion: "1.0.2",
            DownloadUrl: "https://updates.example.com/hisn-1.0.2.hisnup",
            Sha256Hash: "abc123",
            ExpectedAuthenticodeSubject: "CN=Hisn",
            PackageSizeBytes: SignedUpdateVerifier.MaxPackageSizeBytes + 1,
            ReleasedAtUtc: DateTimeOffset.UtcNow,
            IsMandatorySecurityUpdate: false);

        var handler = new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP handler should not be invoked when declared size exceeds limit."));

        using var httpClient = new HttpClient(handler);
        var updater = new CloudflareR2OtaUpdater(httpClient, "https://updates.example.com/version.json");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            updater.DownloadUpdatePackageAsync(manifest));
    }

    [Fact]
    public async Task DownloadUpdatePackageAsync_NonHttpsExternalUrl_ThrowsInvalidOperationException()
    {
        var manifest = new OtaManifestDto(
            TargetVersion: "1.0.2",
            DownloadUrl: "http://updates.example.com/hisn-1.0.2.hisnup",
            Sha256Hash: "abc123",
            ExpectedAuthenticodeSubject: "CN=Hisn",
            PackageSizeBytes: 1024,
            ReleasedAtUtc: DateTimeOffset.UtcNow,
            IsMandatorySecurityUpdate: false);

        var handler = new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP handler should not be invoked for insecure download URL."));

        using var httpClient = new HttpClient(handler);
        var updater = new CloudflareR2OtaUpdater(httpClient, "https://updates.example.com/version.json");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            updater.DownloadUpdatePackageAsync(manifest));
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            _handler(request, cancellationToken);
    }

    private sealed class RecordingProgress : IProgress<double>
    {
        public List<double> Values { get; } = [];

        public void Report(double value) => Values.Add(value);
    }
}

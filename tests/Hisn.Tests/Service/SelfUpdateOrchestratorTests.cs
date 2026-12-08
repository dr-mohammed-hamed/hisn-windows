using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hisn.Cloud.Contracts;
using Hisn.Cloud.Models;
using Hisn.Cloud.Services;
using Hisn.Core.Contracts;
using Hisn.Core.Models;
using Hisn.Ipc.Dtos;
using Hisn.Platform.Windows.Implementations;
using Hisn.Service.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Hisn.Tests.Service;

public sealed class SelfUpdateOrchestratorTests : IDisposable
{
    private readonly string _tempRoot;

    public SelfUpdateOrchestratorTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"hisn-selfupdate-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyLocalUpdateAsync_ValidSignedPackage_LaunchesDetachedApplier()
    {
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        string publicKeyPem = signingKey.ExportSubjectPublicKeyInfoPem();

        var payloadFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["Hisn.Service.exe"] = Encoding.UTF8.GetBytes("fake-service-exe-v1.0.2"),
            ["Hisn.Service.dll"] = Encoding.UTF8.GetBytes("fake-service-dll-v1.0.2")
        };

        string packagePath = Path.Combine(_tempRoot, "valid-1.0.2.hisnup");
        CreateSignedPackage(
            packagePath,
            signingKey,
            targetVersion: "1.0.2",
            isMandatory: false,
            releaseNotes: "Phase 2 test release",
            payloadFiles);

        string dataRoot = Path.Combine(_tempRoot, "programdata");
        string installRoot = Path.Combine(_tempRoot, "install");
        Directory.CreateDirectory(installRoot);

        var verifier = new SignedUpdateVerifier(publicKeyPem);
        var otaUpdater = new StubOtaUpdater();
        var applierGateway = new StubUpdateApplierGateway();
        var aclGateway = new StubSystemAclGateway();
        var recorder = new SpyBlackBoxRecorder();

        var orchestrator = new SelfUpdateOrchestrator(
            verifier,
            otaUpdater,
            applierGateway,
            aclGateway,
            recorder,
            watchdogPeerMonitor: null,
            NullLogger<SelfUpdateOrchestrator>.Instance,
            baseDataDirectory: dataRoot,
            installDirectory: installRoot,
            isCloudConfigured: false,
            currentVersionOverride: "1.0.1");

        var result = await orchestrator.ApplyLocalUpdateAsync(packagePath);

        Assert.True(result.Success);
        Assert.Equal("1.0.2", result.TargetVersion);
        Assert.True(result.RestartInitiated);
        Assert.Empty(recorder.TamperEvents);

        Assert.Single(applierGateway.LaunchedAppliers);
        var launched = applierGateway.LaunchedAppliers[0];
        Assert.Equal("1.0.1", launched.PreviousVersion);
        Assert.Equal("1.0.2", launched.TargetVersion);
        Assert.Equal(installRoot, launched.TargetInstallDirectory);
        Assert.True(File.Exists(launched.ApplierExePath));
        Assert.True(Directory.Exists(launched.StagingDirectory));
        Assert.True(File.Exists(Path.Combine(launched.StagingDirectory, "Hisn.Service.dll")));

        var status = await orchestrator.GetStatusAsync();
        Assert.True(status.IsUpdateInProgress);
        Assert.Equal("1.0.2", status.AvailableVersion);
        Assert.Equal("Phase 2 test release", status.ReleaseNotes);
        Assert.Null(status.LastError);
    }

    [Fact]
    public async Task ApplyLocalUpdateAsync_TamperedPackage_RecordsTamperAttemptAndCleansStaging()
    {
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        string publicKeyPem = signingKey.ExportSubjectPublicKeyInfoPem();

        var payloadFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["Hisn.Service.dll"] = Encoding.UTF8.GetBytes("clean-binary")
        };

        string packagePath = Path.Combine(_tempRoot, "tampered.hisnup");
        CreateSignedPackage(
            packagePath,
            signingKey,
            targetVersion: "1.0.2",
            isMandatory: true,
            releaseNotes: "Tampered test",
            payloadFiles);

        // Tamper payload entry inside ZIP without re-signing manifest
        using (var archive = ZipFile.Open(packagePath, ZipArchiveMode.Update))
        {
            ZipArchiveEntry? entry = archive.GetEntry("payload/Hisn.Service.dll");
            Assert.NotNull(entry);
            entry.Delete();

            ZipArchiveEntry replacement = archive.CreateEntry("payload/Hisn.Service.dll");
            using Stream s = replacement.Open();
            byte[] tampered = Encoding.UTF8.GetBytes("tampered-binary");
            s.Write(tampered, 0, tampered.Length);
        }

        string dataRoot = Path.Combine(_tempRoot, "programdata");
        string installRoot = Path.Combine(_tempRoot, "install");
        Directory.CreateDirectory(installRoot);

        var verifier = new SignedUpdateVerifier(publicKeyPem);
        var otaUpdater = new StubOtaUpdater();
        var applierGateway = new StubUpdateApplierGateway();
        var aclGateway = new StubSystemAclGateway();
        var recorder = new SpyBlackBoxRecorder();

        var orchestrator = new SelfUpdateOrchestrator(
            verifier,
            otaUpdater,
            applierGateway,
            aclGateway,
            recorder,
            watchdogPeerMonitor: null,
            NullLogger<SelfUpdateOrchestrator>.Instance,
            baseDataDirectory: dataRoot,
            installDirectory: installRoot,
            isCloudConfigured: false,
            currentVersionOverride: "1.0.1");

        var result = await orchestrator.ApplyLocalUpdateAsync(packagePath);

        Assert.False(result.Success);
        Assert.False(result.RestartInitiated);
        Assert.Empty(applierGateway.LaunchedAppliers);

        Assert.Single(recorder.TamperEvents);
        Assert.Equal("SelfUpdate", recorder.TamperEvents[0].Source);
        Assert.Contains("tampered.hisnup", recorder.TamperEvents[0].Message, StringComparison.Ordinal);

        string stagingParent = Path.Combine(dataRoot, "staging");
        if (Directory.Exists(stagingParent))
        {
            Assert.Empty(Directory.GetDirectories(stagingParent));
        }

        var status = await orchestrator.GetStatusAsync();
        Assert.False(status.IsUpdateInProgress);
        Assert.NotNull(status.LastError);
    }

    [Fact]
    public async Task DownloadAndApplyCloudUpdateAsync_ValidSignedPackage_VerifiesSha256AndSignatureLaunchesApplierAndCleansTempFile()
    {
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        string publicKeyPem = signingKey.ExportSubjectPublicKeyInfoPem();

        var payloadFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["Hisn.Service.exe"] = Encoding.UTF8.GetBytes("fake-service-exe-v1.0.2"),
            ["Hisn.Service.dll"] = Encoding.UTF8.GetBytes("fake-service-dll-v1.0.2")
        };

        string sourcePackagePath = Path.Combine(_tempRoot, "cloud-valid-1.0.2.hisnup");
        CreateSignedPackage(
            sourcePackagePath,
            signingKey,
            targetVersion: "1.0.2",
            isMandatory: true,
            releaseNotes: "Cloud OTA release 1.0.2",
            payloadFiles);

        string sha256Hex = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(sourcePackagePath)));
        string downloadedTempCopy = Path.Combine(_tempRoot, "downloaded-1.0.2.hisnup");
        File.Copy(sourcePackagePath, downloadedTempCopy);

        var manifest = new OtaManifestDto(
            TargetVersion: "1.0.2",
            DownloadUrl: "https://updates.example.com/hisn-1.0.2.hisnup",
            Sha256Hash: sha256Hex,
            ExpectedAuthenticodeSubject: "CN=Hisn",
            PackageSizeBytes: new FileInfo(sourcePackagePath).Length,
            ReleasedAtUtc: DateTimeOffset.UtcNow,
            IsMandatorySecurityUpdate: true,
            ReleaseNotes: "Cloud OTA release 1.0.2");

        string dataRoot = Path.Combine(_tempRoot, "programdata");
        string installRoot = Path.Combine(_tempRoot, "install");
        Directory.CreateDirectory(installRoot);

        var verifier = new SignedUpdateVerifier(publicKeyPem);
        var otaUpdater = new FakeOtaUpdater(manifest, downloadedTempCopy);
        var applierGateway = new StubUpdateApplierGateway();
        var aclGateway = new StubSystemAclGateway();
        var recorder = new SpyBlackBoxRecorder();

        var orchestrator = new SelfUpdateOrchestrator(
            verifier,
            otaUpdater,
            applierGateway,
            aclGateway,
            recorder,
            watchdogPeerMonitor: null,
            NullLogger<SelfUpdateOrchestrator>.Instance,
            baseDataDirectory: dataRoot,
            installDirectory: installRoot,
            isCloudConfigured: true,
            currentVersionOverride: "1.0.1");

        UpdateActionResultDto result = await orchestrator.DownloadAndApplyCloudUpdateAsync();

        Assert.True(result.Success);
        Assert.Equal("1.0.2", result.TargetVersion);
        Assert.True(result.RestartInitiated);
        Assert.Empty(recorder.TamperEvents);
        Assert.Single(applierGateway.LaunchedAppliers);
        Assert.False(File.Exists(downloadedTempCopy));

        var status = await orchestrator.GetStatusAsync();
        Assert.True(status.IsUpdateInProgress);
        Assert.Equal("Applying", status.Stage);
        Assert.Equal("1.0.2", status.AvailableVersion);
        Assert.Equal("Cloud OTA release 1.0.2", status.ReleaseNotes);
        Assert.Equal(100, status.DownloadProgressPercent);
        Assert.Null(status.LastError);
    }

    [Fact]
    public async Task DownloadAndApplyCloudUpdateAsync_Sha256Mismatch_RejectsPackageRecordsTamperCleansTempAndResetsState()
    {
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        string publicKeyPem = signingKey.ExportSubjectPublicKeyInfoPem();

        var payloadFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["Hisn.Service.dll"] = Encoding.UTF8.GetBytes("clean-binary")
        };

        string downloadedTempCopy = Path.Combine(_tempRoot, "downloaded-mismatch.hisnup");
        CreateSignedPackage(
            downloadedTempCopy,
            signingKey,
            targetVersion: "1.0.2",
            isMandatory: false,
            releaseNotes: "Mismatch test",
            payloadFiles);

        var manifest = new OtaManifestDto(
            TargetVersion: "1.0.2",
            DownloadUrl: "https://updates.example.com/hisn-1.0.2.hisnup",
            Sha256Hash: new string('0', 64),
            ExpectedAuthenticodeSubject: "CN=Hisn",
            PackageSizeBytes: new FileInfo(downloadedTempCopy).Length,
            ReleasedAtUtc: DateTimeOffset.UtcNow,
            IsMandatorySecurityUpdate: false,
            ReleaseNotes: "Mismatch test");

        string dataRoot = Path.Combine(_tempRoot, "programdata");
        string installRoot = Path.Combine(_tempRoot, "install");
        Directory.CreateDirectory(installRoot);

        var verifier = new SignedUpdateVerifier(publicKeyPem);
        var otaUpdater = new FakeOtaUpdater(manifest, downloadedTempCopy);
        var applierGateway = new StubUpdateApplierGateway();
        var aclGateway = new StubSystemAclGateway();
        var recorder = new SpyBlackBoxRecorder();

        var orchestrator = new SelfUpdateOrchestrator(
            verifier,
            otaUpdater,
            applierGateway,
            aclGateway,
            recorder,
            watchdogPeerMonitor: null,
            NullLogger<SelfUpdateOrchestrator>.Instance,
            baseDataDirectory: dataRoot,
            installDirectory: installRoot,
            isCloudConfigured: true,
            currentVersionOverride: "1.0.1");

        UpdateActionResultDto result = await orchestrator.DownloadAndApplyCloudUpdateAsync();

        Assert.False(result.Success);
        Assert.False(result.RestartInitiated);
        Assert.Empty(applierGateway.LaunchedAppliers);
        Assert.False(File.Exists(downloadedTempCopy));

        Assert.Single(recorder.TamperEvents);
        Assert.Equal("SelfUpdate", recorder.TamperEvents[0].Source);
        Assert.Contains("SHA-256", recorder.TamperEvents[0].Message, StringComparison.Ordinal);

        var status = await orchestrator.GetStatusAsync();
        Assert.False(status.IsUpdateInProgress);
        Assert.Equal("Failed", status.Stage);
        Assert.NotNull(status.LastError);

        // Verify _updateInProgress was reset to 0 by confirming a subsequent call is not blocked by "already in progress"
        UpdateActionResultDto secondAttempt = await orchestrator.DownloadAndApplyCloudUpdateAsync();
        Assert.DoesNotContain("already in progress", secondAttempt.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CheckAndAutoApplyCloudUpdateAsync_NewerUpdateFound_AutomaticallyDownloadsAndApplies()
    {
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        string publicKeyPem = signingKey.ExportSubjectPublicKeyInfoPem();

        var payloadFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["Hisn.Service.exe"] = Encoding.UTF8.GetBytes("fake-service-exe-v1.0.3"),
            ["Hisn.Service.dll"] = Encoding.UTF8.GetBytes("fake-service-dll-v1.0.3")
        };

        string downloadedTempCopy = Path.Combine(_tempRoot, "auto-apply-1.0.3.hisnup");
        CreateSignedPackage(
            downloadedTempCopy,
            signingKey,
            targetVersion: "1.0.3",
            isMandatory: true,
            releaseNotes: "Auto-apply release 1.0.3",
            payloadFiles);

        string sha256Hex = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(downloadedTempCopy)));

        var manifest = new OtaManifestDto(
            TargetVersion: "1.0.3",
            DownloadUrl: "https://updates.example.com/hisn-1.0.3.hisnup",
            Sha256Hash: sha256Hex,
            ExpectedAuthenticodeSubject: "CN=Hisn",
            PackageSizeBytes: new FileInfo(downloadedTempCopy).Length,
            ReleasedAtUtc: DateTimeOffset.UtcNow,
            IsMandatorySecurityUpdate: true,
            ReleaseNotes: "Auto-apply release 1.0.3");

        string dataRoot = Path.Combine(_tempRoot, "programdata");
        string installRoot = Path.Combine(_tempRoot, "install");
        Directory.CreateDirectory(installRoot);

        var verifier = new SignedUpdateVerifier(publicKeyPem);
        var otaUpdater = new FakeOtaUpdater(manifest, downloadedTempCopy);
        var applierGateway = new StubUpdateApplierGateway();
        var aclGateway = new StubSystemAclGateway();
        var recorder = new SpyBlackBoxRecorder();

        var orchestrator = new SelfUpdateOrchestrator(
            verifier,
            otaUpdater,
            applierGateway,
            aclGateway,
            recorder,
            watchdogPeerMonitor: null,
            NullLogger<SelfUpdateOrchestrator>.Instance,
            baseDataDirectory: dataRoot,
            installDirectory: installRoot,
            isCloudConfigured: true,
            currentVersionOverride: "1.0.1");

        await orchestrator.CheckAndAutoApplyCloudUpdateAsync();

        Assert.Equal(1, otaUpdater.CheckCalls);
        Assert.Equal(1, otaUpdater.DownloadCalls);
        Assert.Single(applierGateway.LaunchedAppliers);
        Assert.Equal("1.0.3", applierGateway.LaunchedAppliers[0].TargetVersion);
        Assert.False(File.Exists(downloadedTempCopy));
        Assert.Empty(recorder.TamperEvents);

        var status = await orchestrator.GetStatusAsync();
        Assert.True(status.IsUpdateInProgress);
        Assert.Equal("Applying", status.Stage);
        Assert.Equal("1.0.3", status.AvailableVersion);
        Assert.True(status.IsMandatoryUpdate);
    }

    [Fact]
    public async Task CheckAndAutoApplyCloudUpdateAsync_NonMandatoryUpdateFound_DoesNotDownloadAndLeavesAvailableVersionPopulated()
    {
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        string publicKeyPem = signingKey.ExportSubjectPublicKeyInfoPem();

        var manifest = new OtaManifestDto(
            TargetVersion: "1.0.3",
            DownloadUrl: "https://updates.example.com/hisn-1.0.3.hisnup",
            Sha256Hash: new string('a', 64),
            ExpectedAuthenticodeSubject: "CN=Hisn",
            PackageSizeBytes: 1024,
            ReleasedAtUtc: DateTimeOffset.UtcNow,
            IsMandatorySecurityUpdate: false,
            ReleaseNotes: "Optional release 1.0.3");

        string dataRoot = Path.Combine(_tempRoot, "programdata");
        string installRoot = Path.Combine(_tempRoot, "install");
        Directory.CreateDirectory(installRoot);

        var verifier = new SignedUpdateVerifier(publicKeyPem);
        var otaUpdater = new FakeOtaUpdater(manifest, Path.Combine(_tempRoot, "unused.hisnup"));
        var applierGateway = new StubUpdateApplierGateway();
        var aclGateway = new StubSystemAclGateway();
        var recorder = new SpyBlackBoxRecorder();

        var orchestrator = new SelfUpdateOrchestrator(
            verifier,
            otaUpdater,
            applierGateway,
            aclGateway,
            recorder,
            watchdogPeerMonitor: null,
            NullLogger<SelfUpdateOrchestrator>.Instance,
            baseDataDirectory: dataRoot,
            installDirectory: installRoot,
            isCloudConfigured: true,
            currentVersionOverride: "1.0.1");

        await orchestrator.CheckAndAutoApplyCloudUpdateAsync();

        Assert.Equal(1, otaUpdater.CheckCalls);
        Assert.Equal(0, otaUpdater.DownloadCalls);
        Assert.Empty(applierGateway.LaunchedAppliers);
        Assert.Empty(recorder.TamperEvents);

        var status = await orchestrator.GetStatusAsync();
        Assert.False(status.IsUpdateInProgress);
        Assert.Equal("Idle", status.Stage);
        Assert.Equal("1.0.3", status.AvailableVersion);
        Assert.Equal("Optional release 1.0.3", status.ReleaseNotes);
        Assert.False(status.IsMandatoryUpdate);
        Assert.Null(status.LastError);
    }

    [Fact]
    public async Task CheckForUpdatesIfStaleAsync_WithinCooldown_ReturnsCachedStatusWithoutRequeryingUpdater()
    {
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        string publicKeyPem = signingKey.ExportSubjectPublicKeyInfoPem();

        var manifest = new OtaManifestDto(
            TargetVersion: "1.0.4",
            DownloadUrl: "https://updates.example.com/hisn-1.0.4.hisnup",
            Sha256Hash: new string('b', 64),
            ExpectedAuthenticodeSubject: "CN=Hisn",
            PackageSizeBytes: 2048,
            ReleasedAtUtc: DateTimeOffset.UtcNow,
            IsMandatorySecurityUpdate: false,
            ReleaseNotes: "Cached release 1.0.4");

        var otaUpdater = new FakeOtaUpdater(manifest, Path.Combine(_tempRoot, "unused.hisnup"));
        var orchestrator = new SelfUpdateOrchestrator(
            new SignedUpdateVerifier(publicKeyPem),
            otaUpdater,
            new StubUpdateApplierGateway(),
            new StubSystemAclGateway(),
            new SpyBlackBoxRecorder(),
            watchdogPeerMonitor: null,
            NullLogger<SelfUpdateOrchestrator>.Instance,
            baseDataDirectory: Path.Combine(_tempRoot, "programdata"),
            installDirectory: Path.Combine(_tempRoot, "install"),
            isCloudConfigured: true,
            currentVersionOverride: "1.0.1");

        // First call should query the updater
        var first = await orchestrator.CheckForUpdatesIfStaleAsync(TimeSpan.FromMinutes(15));
        Assert.Equal("1.0.4", first.AvailableVersion);
        Assert.Equal(1, otaUpdater.CheckCalls);

        // Second call within cooldown should return cached status without calling updater again
        var second = await orchestrator.CheckForUpdatesIfStaleAsync(TimeSpan.FromMinutes(15));
        Assert.Equal("1.0.4", second.AvailableVersion);
        Assert.Equal(1, otaUpdater.CheckCalls);
    }

    private sealed class FakeOtaUpdater : IOtaUpdater
    {
        private readonly OtaManifestDto? _manifest;
        private readonly string _downloadedPackagePath;

        public FakeOtaUpdater(OtaManifestDto? manifest, string downloadedPackagePath)
        {
            _manifest = manifest;
            _downloadedPackagePath = downloadedPackagePath;
        }

        public int CheckCalls { get; private set; }
        public int DownloadCalls { get; private set; }

        public Task<OtaManifestDto?> CheckForUpdatesAsync(string currentVersion, CancellationToken cancellationToken = default)
        {
            CheckCalls++;
            return Task.FromResult(_manifest);
        }

        public Task<string> DownloadUpdatePackageAsync(
            OtaManifestDto manifest,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default)
        {
            DownloadCalls++;
            progress?.Report(0.5);
            progress?.Report(1.0);
            return Task.FromResult(_downloadedPackagePath);
        }
    }

    private sealed class StubOtaUpdater : IOtaUpdater
    {
        public Task<OtaManifestDto?> CheckForUpdatesAsync(string currentVersion, CancellationToken cancellationToken = default) =>
            Task.FromResult<OtaManifestDto?>(null);

        public Task<string> DownloadUpdatePackageAsync(
            OtaManifestDto manifest,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class SpyBlackBoxRecorder : IBlackBoxRecorder
    {
        public List<DiagnosticEvent> TamperEvents { get; } = [];

        public Task RecordEventAsync(
            DiagnosticSeverity severity,
            string source,
            string message,
            string? metadataJson = null,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task RecordTamperAttemptAsync(
            string source,
            string description,
            string? forensicPayload = null,
            CancellationToken cancellationToken = default)
        {
            TamperEvents.Add(DiagnosticEvent.Create(DiagnosticSeverity.CriticalTamper, source, description, forensicPayload));
            return Task.CompletedTask;
        }
    }

    private static void CreateSignedPackage(
        string outputPath,
        ECDsa signingKey,
        string targetVersion,
        bool isMandatory,
        string? releaseNotes,
        IReadOnlyDictionary<string, byte[]> payloadFiles)
    {
        DateTimeOffset releasedAtUtc = DateTimeOffset.UtcNow;
        var fileHashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, byte[]> kvp in payloadFiles)
        {
            fileHashes[kvp.Key] = Convert.ToHexStringLower(SHA256.HashData(kvp.Value));
        }

        byte[] canonicalPayload;
        using (var ms = new MemoryStream())
        {
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = false }))
            {
                writer.WriteStartObject();
                writer.WriteStartObject("Files");
                foreach (KeyValuePair<string, string> kvp in fileHashes)
                {
                    writer.WriteString(kvp.Key, kvp.Value);
                }
                writer.WriteEndObject();
                writer.WriteBoolean("IsMandatorySecurityUpdate", isMandatory);
                if (releaseNotes is null)
                {
                    writer.WriteNull("ReleaseNotes");
                }
                else
                {
                    writer.WriteString("ReleaseNotes", releaseNotes);
                }
                writer.WriteString("ReleasedAtUtc", releasedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                writer.WriteString("TargetVersion", targetVersion);
                writer.WriteEndObject();
            }
            canonicalPayload = ms.ToArray();
        }

        byte[] signatureBytes = signingKey.SignData(
            canonicalPayload,
            HashAlgorithmName.SHA384,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        var manifest = new SignedPackageManifest(
            targetVersion,
            releasedAtUtc,
            isMandatory,
            releaseNotes,
            fileHashes,
            SignedUpdateVerifier.ExpectedSignatureAlgorithm,
            Convert.ToBase64String(signatureBytes));

        using var fs = File.Create(outputPath);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);

        ZipArchiveEntry manifestEntry = archive.CreateEntry("manifest.json");
        using (Stream manifestStream = manifestEntry.Open())
        {
            JsonSerializer.Serialize(manifestStream, manifest);
        }

        foreach (KeyValuePair<string, byte[]> kvp in payloadFiles)
        {
            ZipArchiveEntry payloadEntry = archive.CreateEntry("payload/" + kvp.Key);
            using Stream entryStream = payloadEntry.Open();
            entryStream.Write(kvp.Value, 0, kvp.Value.Length);
        }
    }
}

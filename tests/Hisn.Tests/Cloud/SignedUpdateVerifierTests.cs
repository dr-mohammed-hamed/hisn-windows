using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hisn.Cloud.Models;
using Hisn.Cloud.Services;
using Xunit;

namespace Hisn.Tests.Cloud;

public sealed class SignedUpdateVerifierTests : IDisposable
{
    private readonly string _tempRoot;

    public SignedUpdateVerifierTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"hisn-ota-tests-{Guid.NewGuid():N}");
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
    public async Task ValidSignedPackage_VerifyAndExtract_Succeeds()
    {
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        string publicKeyPem = signingKey.ExportSubjectPublicKeyInfoPem();

        var payloadFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["Hisn.Service.dll"] = Encoding.UTF8.GetBytes("service-binary-v1.0.2"),
            ["nested/appsettings.json"] = Encoding.UTF8.GetBytes("{\"Mode\":\"Strict\"}")
        };

        string packagePath = Path.Combine(_tempRoot, "valid.hisnup");
        CreateSignedPackage(
            packagePath,
            signingKey,
            targetVersion: "1.0.2",
            isMandatory: true,
            releaseNotes: "Security update 1.0.2",
            payloadFiles);

        string extractDir = Path.Combine(_tempRoot, "extracted");
        var verifier = new SignedUpdateVerifier(publicKeyPem);

        VerifiedUpdateResult result = await verifier.VerifyAndExtractPackageAsync(
            packagePath,
            currentVersion: "1.0.1",
            extractDir);

        Assert.Equal("1.0.2", result.TargetVersion);
        Assert.True(result.IsMandatorySecurityUpdate);
        Assert.Equal("Security update 1.0.2", result.ReleaseNotes);
        Assert.Equal(2, result.ExtractedFiles.Count);
        Assert.Equal("service-binary-v1.0.2", File.ReadAllText(Path.Combine(extractDir, "Hisn.Service.dll")));
        Assert.Equal("{\"Mode\":\"Strict\"}", File.ReadAllText(Path.Combine(extractDir, "nested", "appsettings.json")));
    }

    [Fact]
    public async Task TamperedPayloadFile_ThrowsCryptographicException()
    {
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        string publicKeyPem = signingKey.ExportSubjectPublicKeyInfoPem();

        var payloadFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["Hisn.Service.dll"] = Encoding.UTF8.GetBytes("clean-binary")
        };

        string packagePath = Path.Combine(_tempRoot, "tampered-file.hisnup");
        CreateSignedPackage(packagePath, signingKey, "1.0.2", false, null, payloadFiles);

        // Tamper 1 byte in payload/Hisn.Service.dll inside the ZIP
        using (var archive = ZipFile.Open(packagePath, ZipArchiveMode.Update))
        {
            ZipArchiveEntry? entry = archive.GetEntry("payload/Hisn.Service.dll");
            Assert.NotNull(entry);
            entry.Delete();

            ZipArchiveEntry replacement = archive.CreateEntry("payload/Hisn.Service.dll");
            using Stream s = replacement.Open();
            byte[] tampered = Encoding.UTF8.GetBytes("clean-binarX");
            s.Write(tampered, 0, tampered.Length);
        }

        string extractDir = Path.Combine(_tempRoot, "extracted-tampered-file");
        var verifier = new SignedUpdateVerifier(publicKeyPem);

        await Assert.ThrowsAsync<CryptographicException>(() =>
            verifier.VerifyAndExtractPackageAsync(packagePath, "1.0.1", extractDir));
    }

    [Fact]
    public async Task TamperedManifest_ThrowsCryptographicException()
    {
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        string publicKeyPem = signingKey.ExportSubjectPublicKeyInfoPem();

        var payloadFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["Hisn.UI.exe"] = Encoding.UTF8.GetBytes("ui-binary")
        };

        string packagePath = Path.Combine(_tempRoot, "tampered-manifest.hisnup");
        CreateSignedPackage(packagePath, signingKey, "1.0.2", false, "Original notes", payloadFiles);

        // Tamper manifest.json without re-signing
        using (var archive = ZipFile.Open(packagePath, ZipArchiveMode.Update))
        {
            ZipArchiveEntry? manifestEntry = archive.GetEntry("manifest.json");
            Assert.NotNull(manifestEntry);

            SignedPackageManifest? original;
            using (Stream readStream = manifestEntry.Open())
            {
                original = JsonSerializer.Deserialize<SignedPackageManifest>(readStream);
            }
            Assert.NotNull(original);

            SignedPackageManifest modified = original with { ReleaseNotes = "Tampered notes" };
            manifestEntry.Delete();

            ZipArchiveEntry newEntry = archive.CreateEntry("manifest.json");
            using Stream writeStream = newEntry.Open();
            JsonSerializer.Serialize(writeStream, modified);
        }

        string extractDir = Path.Combine(_tempRoot, "extracted-tampered-manifest");
        var verifier = new SignedUpdateVerifier(publicKeyPem);

        await Assert.ThrowsAsync<CryptographicException>(() =>
            verifier.VerifyAndExtractPackageAsync(packagePath, "1.0.1", extractDir));
    }

    [Theory]
    [InlineData("1.0.2", "1.0.2")]
    [InlineData("1.0.3", "1.0.2")]
    [InlineData("2.0.0.0", "1.9.9.9")]
    public async Task DowngradeOrEqualVersion_ThrowsInvalidOperationException(string currentVersion, string targetVersion)
    {
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        string publicKeyPem = signingKey.ExportSubjectPublicKeyInfoPem();

        var payloadFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["Hisn.Service.dll"] = Encoding.UTF8.GetBytes("binary")
        };

        string packagePath = Path.Combine(_tempRoot, $"downgrade-{currentVersion}-{targetVersion}.hisnup");
        CreateSignedPackage(packagePath, signingKey, targetVersion, false, null, payloadFiles);

        string extractDir = Path.Combine(_tempRoot, $"extracted-{currentVersion}-{targetVersion}");
        var verifier = new SignedUpdateVerifier(publicKeyPem);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            verifier.VerifyAndExtractPackageAsync(packagePath, currentVersion, extractDir));
    }

    [Fact]
    public async Task ZipSlipTraversalEntry_ThrowsInvalidDataException()
    {
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        string publicKeyPem = signingKey.ExportSubjectPublicKeyInfoPem();

        var payloadFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["../../evil.dll"] = Encoding.UTF8.GetBytes("evil-payload")
        };

        string packagePath = Path.Combine(_tempRoot, "zipslip.hisnup");
        CreateSignedPackage(packagePath, signingKey, "1.0.2", false, null, payloadFiles);

        string extractDir = Path.Combine(_tempRoot, "sub", "extracted-zipslip");
        var verifier = new SignedUpdateVerifier(publicKeyPem);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            verifier.VerifyAndExtractPackageAsync(packagePath, "1.0.1", extractDir));

        Assert.False(File.Exists(Path.Combine(_tempRoot, "evil.dll")));
    }

    [Fact]
    public async Task CloudflareR2OtaUpdater_UnconfiguredManifestUrl_ReturnsNull()
    {
        using var httpClient = new HttpClient();
        var updater = new CloudflareR2OtaUpdater(httpClient, manifestUrl: null);

        OtaManifestDto? result = await updater.CheckForUpdatesAsync("1.0.1");

        Assert.Null(result);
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

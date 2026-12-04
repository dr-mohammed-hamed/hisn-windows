using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Hisn.Cloud.Contracts;
using Hisn.Cloud.Models;
using Hisn.Cloud.Security;

namespace Hisn.Cloud.Services;

public sealed class SignedUpdateVerifier : ISignedUpdateVerifier, IOtaIntegrityVerifier
{
    public const string ExpectedSignatureAlgorithm = "ECDSA-P384-SHA384";
    public const long MaxPackageSizeBytes = 250L * 1024L * 1024L;
    public const long MaxExtractedSizeBytes = 512L * 1024L * 1024L;
    private const long MaxManifestSizeBytes = 16L * 1024L * 1024L;
    private const string PayloadPrefix = "payload/";

    private readonly string _publicKeyPem;

    public SignedUpdateVerifier()
        : this(HisnUpdatePublicKey.PublicKeyPem)
    {
    }

    public SignedUpdateVerifier(string publicKeyPem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKeyPem);
        _publicKeyPem = publicKeyPem;
    }

    public async Task<VerifiedUpdateResult> VerifyAndExtractPackageAsync(
        string packagePath,
        string currentVersion,
        string extractDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(currentVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(extractDirectory);

        if (!File.Exists(packagePath))
        {
            throw new FileNotFoundException("Update package not found.", packagePath);
        }

        var packageInfo = new FileInfo(packagePath);
        if (packageInfo.Length <= 0 || packageInfo.Length > MaxPackageSizeBytes)
        {
            throw new InvalidDataException(
                $"Update package size ({packageInfo.Length} bytes) exceeds allowed limit ({MaxPackageSizeBytes} bytes).");
        }

        await using var packageStream = new FileStream(
            packagePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);

        using var archive = new ZipArchive(packageStream, ZipArchiveMode.Read, leaveOpen: false);

        SignedPackageManifest manifest = await ReadAndValidateManifestAsync(archive, cancellationToken).ConfigureAwait(false);
        VerifyManifestSignature(manifest);
        EnsureVersionUpgrade(currentVersion, manifest.TargetVersion);

        string extractRoot = Path.GetFullPath(extractDirectory);
        string extractRootWithSep = extractRoot.EndsWith(Path.DirectorySeparatorChar)
            ? extractRoot
            : extractRoot + Path.DirectorySeparatorChar;

        Directory.CreateDirectory(extractRoot);

        IReadOnlyList<string> extractedFiles = await ExtractAndVerifyPayloadAsync(
            archive,
            manifest,
            extractRoot,
            extractRootWithSep,
            cancellationToken).ConfigureAwait(false);

        return new VerifiedUpdateResult(
            manifest.TargetVersion,
            manifest.ReleasedAtUtc,
            manifest.IsMandatorySecurityUpdate,
            manifest.ReleaseNotes,
            extractRoot,
            extractedFiles);
    }

    public async Task<bool> VerifySha256ChecksumAsync(
        string packageFilePath,
        string expectedSha256Hex,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(packageFilePath) ||
            string.IsNullOrWhiteSpace(expectedSha256Hex) ||
            !File.Exists(packageFilePath))
        {
            return false;
        }

        await using var fs = new FileStream(
            packageFilePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);

        byte[] hashBytes = await SHA256.HashDataAsync(fs, cancellationToken).ConfigureAwait(false);
        string actualHex = Convert.ToHexStringLower(hashBytes);
        return string.Equals(actualHex, expectedSha256Hex.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public Task<bool> VerifyAuthenticodeSignatureAsync(
        string packageFilePath,
        string expectedSubjectName,
        CancellationToken cancellationToken = default)
    {
        // Authenticode verification requires Win32 WinVerifyTrust and belongs in Hisn.Platform.Windows.
        // Package integrity in Hisn.Cloud is enforced via ECDSA P-384 + SHA-384 in VerifyAndExtractPackageAsync.
        return Task.FromResult(false);
    }

    private static async Task<SignedPackageManifest> ReadAndValidateManifestAsync(
        ZipArchive archive,
        CancellationToken cancellationToken)
    {
        ZipArchiveEntry manifestEntry = archive.GetEntry("manifest.json")
            ?? throw new InvalidDataException("Update package is missing 'manifest.json'.");

        if (manifestEntry.Length <= 0 || manifestEntry.Length > MaxManifestSizeBytes)
        {
            throw new InvalidDataException("Manifest size is invalid or exceeds maximum allowed size.");
        }

        await using Stream manifestStream = manifestEntry.Open();
        SignedPackageManifest manifest = await JsonSerializer.DeserializeAsync<SignedPackageManifest>(
            manifestStream,
            cancellationToken: cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("Failed to deserialize 'manifest.json'.");

        if (string.IsNullOrWhiteSpace(manifest.TargetVersion) ||
            string.IsNullOrWhiteSpace(manifest.SignatureAlgorithm) ||
            string.IsNullOrWhiteSpace(manifest.SignatureBase64) ||
            manifest.Files is null)
        {
            throw new InvalidDataException("Manifest is missing required fields.");
        }

        return manifest;
    }

    private void VerifyManifestSignature(SignedPackageManifest manifest)
    {
        if (!string.Equals(manifest.SignatureAlgorithm, ExpectedSignatureAlgorithm, StringComparison.Ordinal))
        {
            throw new CryptographicException(
                $"Unsupported signature algorithm '{manifest.SignatureAlgorithm}'. Expected '{ExpectedSignatureAlgorithm}'.");
        }

        byte[] signatureBytes;
        try
        {
            signatureBytes = Convert.FromBase64String(manifest.SignatureBase64);
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("Manifest signature is not valid Base64.", ex);
        }

        byte[] canonicalPayload = BuildCanonicalPayloadUtf8(manifest);

        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(_publicKeyPem);

        bool isValid = ecdsa.VerifyData(
            canonicalPayload,
            signatureBytes,
            HashAlgorithmName.SHA384,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        if (!isValid)
        {
            throw new CryptographicException("Update package ECDSA P-384 signature verification failed.");
        }
    }

    private static byte[] BuildCanonicalPayloadUtf8(SignedPackageManifest manifest)
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("Files");
            foreach (KeyValuePair<string, string> kvp in manifest.Files.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                writer.WriteString(kvp.Key, kvp.Value);
            }
            writer.WriteEndObject();
            writer.WriteBoolean("IsMandatorySecurityUpdate", manifest.IsMandatorySecurityUpdate);
            if (manifest.ReleaseNotes is null)
            {
                writer.WriteNull("ReleaseNotes");
            }
            else
            {
                writer.WriteString("ReleaseNotes", manifest.ReleaseNotes);
            }
            writer.WriteString(
                "ReleasedAtUtc",
                manifest.ReleasedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("TargetVersion", manifest.TargetVersion);
            writer.WriteEndObject();
        }

        return ms.ToArray();
    }

    internal static void EnsureVersionUpgrade(string currentVersionRaw, string targetVersionRaw)
    {
        if (!TryParseComparableVersion(currentVersionRaw, out Version? currentVersion) ||
            !TryParseComparableVersion(targetVersionRaw, out Version? targetVersion))
        {
            throw new InvalidDataException(
                $"Invalid version format. Current='{currentVersionRaw}', Target='{targetVersionRaw}'.");
        }

        if (targetVersion <= currentVersion)
        {
            throw new InvalidOperationException(
                $"Anti-downgrade check rejected update: target version '{targetVersionRaw}' is not newer than current version '{currentVersionRaw}'.");
        }
    }

    internal static bool TryParseComparableVersion(string rawVersion, out Version? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(rawVersion))
        {
            return false;
        }

        string trimmed = rawVersion.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        int suffixIndex = trimmed.IndexOfAny(['-', '+']);
        if (suffixIndex > 0)
        {
            trimmed = trimmed[..suffixIndex];
        }

        if (!Version.TryParse(trimmed, out Version? v))
        {
            return false;
        }

        parsed = new Version(
            v.Major,
            v.Minor < 0 ? 0 : v.Minor,
            v.Build < 0 ? 0 : v.Build,
            v.Revision < 0 ? 0 : v.Revision);
        return true;
    }

    private static async Task<IReadOnlyList<string>> ExtractAndVerifyPayloadAsync(
        ZipArchive archive,
        SignedPackageManifest manifest,
        string extractRoot,
        string extractRootWithSep,
        CancellationToken cancellationToken)
    {
        long totalUncompressedBytes = 0;
        var verifiedFiles = new HashSet<string>(StringComparer.Ordinal);
        var extractedPaths = new List<string>(manifest.Files.Count);
        byte[] buffer = new byte[81920];

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.Equals(entry.FullName, "manifest.json", StringComparison.Ordinal))
            {
                continue;
            }

            if (string.IsNullOrEmpty(entry.Name) &&
                (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')))
            {
                continue;
            }

            if (!entry.FullName.StartsWith(PayloadPrefix, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Unexpected archive entry outside '{PayloadPrefix}': '{entry.FullName}'.");
            }

            string relativePath = entry.FullName[PayloadPrefix.Length..];
            if (string.IsNullOrWhiteSpace(relativePath) ||
                Path.IsPathRooted(relativePath) ||
                relativePath.StartsWith('/') ||
                relativePath.StartsWith('\\') ||
                relativePath.Contains("..", StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Unsafe archive entry path rejected: '{entry.FullName}'.");
            }

            string destinationPath = Path.GetFullPath(Path.Combine(extractRoot, relativePath));
            if (!destinationPath.StartsWith(extractRootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"ZipSlip path traversal detected: '{entry.FullName}'.");
            }

            string canonicalRelativePath = relativePath.Replace('\\', '/');
            if (!manifest.Files.TryGetValue(canonicalRelativePath, out string? expectedSha256))
            {
                throw new InvalidDataException(
                    $"Payload file '{canonicalRelativePath}' is not declared in signed manifest.");
            }

            if (!verifiedFiles.Add(canonicalRelativePath))
            {
                throw new InvalidDataException($"Duplicate payload entry detected: '{canonicalRelativePath}'.");
            }

            if (entry.Length > MaxExtractedSizeBytes)
            {
                throw new InvalidDataException($"Entry '{canonicalRelativePath}' exceeds maximum uncompressed size.");
            }

            string? parentDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (Stream entryStream = entry.Open())
            await using (var outStream = new FileStream(
                destinationPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true))
            {
                int bytesRead;
                while ((bytesRead = await entryStream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
                {
                    totalUncompressedBytes += bytesRead;
                    if (totalUncompressedBytes > MaxExtractedSizeBytes)
                    {
                        throw new InvalidDataException(
                            $"Uncompressed payload exceeds maximum allowed size ({MaxExtractedSizeBytes} bytes).");
                    }

                    hasher.AppendData(buffer.AsSpan(0, bytesRead));
                    await outStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                }
            }

            string actualSha256 = Convert.ToHexStringLower(hasher.GetHashAndReset());
            if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(destinationPath);
                throw new CryptographicException(
                    $"SHA-256 verification failed for '{canonicalRelativePath}'. Expected '{expectedSha256}', got '{actualSha256}'.");
            }

            extractedPaths.Add(destinationPath);
        }

        if (verifiedFiles.Count != manifest.Files.Count)
        {
            throw new InvalidDataException(
                $"Payload is missing {manifest.Files.Count - verifiedFiles.Count} file(s) declared in signed manifest.");
        }

        return extractedPaths;
    }
}

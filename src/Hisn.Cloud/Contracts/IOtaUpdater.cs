using Hisn.Cloud.Models;

namespace Hisn.Cloud.Contracts;

public interface IOtaUpdater
{
    Task<OtaManifestDto?> CheckForUpdatesAsync(string currentVersion, CancellationToken cancellationToken = default);

    Task<string> DownloadUpdatePackageAsync(OtaManifestDto manifest, IProgress<double>? progress = null, CancellationToken cancellationToken = default);
}

public interface IOtaIntegrityVerifier
{
    Task<bool> VerifySha256ChecksumAsync(string packageFilePath, string expectedSha256Hex, CancellationToken cancellationToken = default);

    Task<bool> VerifyAuthenticodeSignatureAsync(string packageFilePath, string expectedSubjectName, CancellationToken cancellationToken = default);
}

public interface ISignedUpdateVerifier
{
    Task<VerifiedUpdateResult> VerifyAndExtractPackageAsync(
        string packagePath,
        string currentVersion,
        string extractDirectory,
        CancellationToken cancellationToken = default);
}

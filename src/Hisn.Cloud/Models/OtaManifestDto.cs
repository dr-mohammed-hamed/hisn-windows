namespace Hisn.Cloud.Models;

public sealed record OtaManifestDto(
    string TargetVersion,
    string DownloadUrl,
    string Sha256Hash,
    string ExpectedAuthenticodeSubject,
    long PackageSizeBytes,
    DateTimeOffset ReleasedAtUtc,
    bool IsMandatorySecurityUpdate,
    string? SignatureBase64 = null,
    string? SignatureAlgorithm = null,
    string? ReleaseNotes = null);

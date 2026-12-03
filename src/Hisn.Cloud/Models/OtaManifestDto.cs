namespace Hisn.Cloud.Models;

public sealed record OtaManifestDto(
    string TargetVersion,
    string DownloadUrl,
    string Sha256Hash,
    string ExpectedAuthenticodeSubject,
    long PackageSizeBytes,
    DateTimeOffset ReleasedAtUtc,
    bool IsMandatorySecurityUpdate);

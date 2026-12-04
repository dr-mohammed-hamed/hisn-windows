namespace Hisn.Cloud.Models;

public sealed record SignedPackageManifest(
    string TargetVersion,
    DateTimeOffset ReleasedAtUtc,
    bool IsMandatorySecurityUpdate,
    string? ReleaseNotes,
    IReadOnlyDictionary<string, string> Files,
    string SignatureAlgorithm,
    string SignatureBase64);

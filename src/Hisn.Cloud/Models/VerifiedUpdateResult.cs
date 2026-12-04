namespace Hisn.Cloud.Models;

public sealed record VerifiedUpdateResult(
    string TargetVersion,
    DateTimeOffset ReleasedAtUtc,
    bool IsMandatorySecurityUpdate,
    string? ReleaseNotes,
    string ExtractedDirectory,
    IReadOnlyList<string> ExtractedFiles);

namespace Hisn.Core.Models;

public enum DiagnosticSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
    CriticalTamper = 3
}

public sealed record DiagnosticEvent(
    long Id,
    DateTimeOffset TimestampUtc,
    DiagnosticSeverity Severity,
    string Source,
    string Message,
    string? MetadataJson = null)
{
    public static DiagnosticEvent Create(
        DiagnosticSeverity severity,
        string source,
        string message,
        string? metadataJson = null) => new(
        Id: 0,
        TimestampUtc: DateTimeOffset.UtcNow,
        Severity: severity,
        Source: source,
        Message: message,
        MetadataJson: metadataJson);
}

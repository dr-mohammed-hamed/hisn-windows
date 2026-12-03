namespace Hisn.Core.Models;

public enum ShieldState
{
    Inactive = 0,
    Active = 1,
    Degraded = 2,
    Error = 3,
    Disabled = 4
}

public sealed record ShieldStatus(
    string ShieldName,
    ShieldState State,
    string Details,
    DateTimeOffset LastCheckedUtc);

public sealed record ShieldResult(
    bool Success,
    string ShieldName,
    string? ErrorMessage = null,
    DateTimeOffset TimestampUtc = default,
    string? ErrorCode = null)
{
    public static ShieldResult Ok(string shieldName) => new(
        Success: true,
        ShieldName: shieldName,
        TimestampUtc: DateTimeOffset.UtcNow);

    public static ShieldResult Fail(string shieldName, string errorMessage, string? errorCode = null) => new(
        Success: false,
        ShieldName: shieldName,
        ErrorMessage: errorMessage,
        TimestampUtc: DateTimeOffset.UtcNow,
        ErrorCode: errorCode);
}

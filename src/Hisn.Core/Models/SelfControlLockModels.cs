namespace Hisn.Core.Models;

public enum SelfControlLockMode
{
    Off = 0,
    KeyFile = 1,
    KeylessEmergencyOnly = 2
}

public sealed record SelfControlKeyFileDocument(
    string Format,
    int Version,
    string KeyId,
    string SecretBase64,
    DateTimeOffset CreatedAtUtc);

public sealed record ParsedSelfControlKey(
    string KeyId,
    byte[] SecretBytes,
    DateTimeOffset CreatedAtUtc);

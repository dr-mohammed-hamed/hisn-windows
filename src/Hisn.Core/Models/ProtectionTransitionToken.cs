namespace Hisn.Core.Models;

public sealed record ProtectionTransitionToken(
    Guid TokenId,
    string Initiator,
    string Reason,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string Signature)
{
    public bool IsExpired(DateTimeOffset currentTimeUtc) => currentTimeUtc > ExpiresAtUtc;

    public static ProtectionTransitionToken Create(string initiator, string reason, TimeSpan validity)
    {
        var now = DateTimeOffset.UtcNow;
        return new ProtectionTransitionToken(
            TokenId: Guid.NewGuid(),
            Initiator: initiator,
            Reason: reason,
            IssuedAtUtc: now,
            ExpiresAtUtc: now.Add(validity),
            Signature: Convert.ToBase64String(Guid.NewGuid().ToByteArray())
        );
    }
}

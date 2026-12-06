using Hisn.Core.Models;

namespace Hisn.Core.Contracts;

/// <summary>
/// Transition guard enforcing anti-false-positive settling windows during network shifts,
/// adapter handshakes, and intentional policy mutations.
/// </summary>
public interface IProtectionTransitionGuard
{
    bool IsTransitionActive { get; }

    TimeSpan SettleWindow { get; }

    IDisposable BeginTransition(string reason, TimeSpan? customWindow = null);

    ProtectionTransitionToken IssueSignedToken(string initiator, string reason, TimeSpan validity);

    bool ValidateTransitionToken(ProtectionTransitionToken token, DateTimeOffset currentTimeUtc);

    bool TryConsumeTransitionToken(ProtectionTransitionToken token, DateTimeOffset currentTimeUtc) =>
        ValidateTransitionToken(token, currentTimeUtc);

    string ComputeDataHmacBase64(string canonicalPayload) => string.Empty;

    bool VerifyDataHmacBase64(string canonicalPayload, string? expectedHmacBase64) => false;
}

using Hisn.Core.Models;

namespace Hisn.Platform.Windows.Gateways;

public sealed record AppSignatureInfo(
    AppSignatureStatus Status,
    string? PublisherName,
    string? Thumbprint,
    string? FailureReason);

public interface ISafeAppSignatureVerifier
{
    AppSignatureInfo VerifyExecutable(string filePath);
}

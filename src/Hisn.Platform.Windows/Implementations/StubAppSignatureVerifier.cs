using System.Collections.Concurrent;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Data;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class StubAppSignatureVerifier : ISafeAppSignatureVerifier
{
    private readonly ConcurrentDictionary<string, AppSignatureInfo> _overrides = new(StringComparer.OrdinalIgnoreCase);

    public AppSignatureInfo DefaultResult { get; set; } = new(
        AppSignatureStatus.ValidSigned,
        "Hisn Test Publisher",
        "0000000000000000000000000000000000000000",
        null);

    public void SetSignatureResult(string filePath, AppSignatureInfo result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var normalized = AppFirewallDefaults.ExpandAndNormalizePath(filePath);
        _overrides[normalized] = result;
    }

    public AppSignatureInfo VerifyExecutable(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return new AppSignatureInfo(AppSignatureStatus.NotChecked, null, null, "File path is empty.");
        }

        var normalized = AppFirewallDefaults.ExpandAndNormalizePath(filePath);
        return _overrides.TryGetValue(normalized, out var configured)
            ? configured
            : DefaultResult;
    }
}

namespace Hisn.Platform.Windows.Data;

public sealed record DefaultAllowedAppDefinition(
    string RelativeOrExpandedPath,
    string DisplayName,
    string WarningReasonKey);

public static class AppFirewallDefaults
{
    // MUST remain empty [] for Tier 1: no executable is unconditionally exempted at the kernel level.
    public static readonly IReadOnlyList<string> ImmutableSafetyAllowlistPaths = [];

    public static readonly IReadOnlyList<DefaultAllowedAppDefinition> DefaultAllowedWithWarningEntries =
    [
        new(@"%SystemRoot%\System32\svchost.exe", "Windows Service Host (svchost)", "WarnSvchost"),
        new(@"%SystemRoot%\System32\lsass.exe", "Local Security Authority (lsass)", "WarnSystemAuth"),
        new(@"%SystemRoot%\System32\services.exe", "Windows Services Manager", "WarnSystemCore"),
        new(@"%SystemRoot%\System32\wuauclt.exe", "Windows Update Client", "WarnWindowsUpdate"),
        new(@"%SystemRoot%\System32\UsoClient.exe", "Windows Update Orchestrator", "WarnWindowsUpdate"),
        new(@"%SystemRoot%\System32\MoUsoCoreWorker.exe", "Windows Update Worker", "WarnWindowsUpdate"),
        new(@"%SystemRoot%\System32\msiexec.exe", "Windows Installer", "WarnInstaller"),
        new(@"%SystemRoot%\explorer.exe", "Windows Explorer", "WarnExplorer")
    ];

    public static IReadOnlyList<string> ResolveExpandedImmutablePaths()
    {
        if (ImmutableSafetyAllowlistPaths.Count == 0)
        {
            return [];
        }

        var results = new List<string>(ImmutableSafetyAllowlistPaths.Count);
        foreach (var rawPath in ImmutableSafetyAllowlistPaths)
        {
            var normalized = ExpandAndNormalizePath(rawPath);
            if (!string.IsNullOrEmpty(normalized))
            {
                results.Add(normalized);
            }
        }

        return results;
    }

    public static string ExpandAndNormalizePath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return string.Empty;
        }

        var trimmed = rawPath.Trim().Trim('"');
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        if (trimmed.StartsWith("msix://", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed.ToLowerInvariant();
        }

        var expanded = Environment.ExpandEnvironmentVariables(trimmed);
        try
        {
            return Path.GetFullPath(expanded);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return expanded;
        }
    }
}

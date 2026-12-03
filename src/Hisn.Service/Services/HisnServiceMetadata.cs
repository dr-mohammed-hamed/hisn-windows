using System.Reflection;
using Hisn.Core.Models;

namespace Hisn.Service.Services;

internal static class HisnServiceMetadata
{
    public static string ServiceVersion { get; } = ResolveServiceVersion();

    public static bool IsOverallProtected(DevicePolicyBundle policy, IReadOnlyList<ShieldStatus> statuses)
    {
        if (policy.DnsProtectionMode == DnsProtectionMode.Off || statuses.Count == 0)
        {
            return false;
        }

        var activeRequired = statuses.Where(s => s.State != ShieldState.Disabled).ToList();
        return activeRequired.Count > 0 && activeRequired.All(s => s.State == ShieldState.Active);
    }

    private static string ResolveServiceVersion()
    {
        var attr = typeof(HisnServiceMetadata).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        if (!string.IsNullOrWhiteSpace(attr?.InformationalVersion))
        {
            var plusIdx = attr.InformationalVersion.IndexOf('+');
            return plusIdx > 0
                ? attr.InformationalVersion[..plusIdx]
                : attr.InformationalVersion;
        }

        return typeof(HisnServiceMetadata).Assembly.GetName().Version?.ToString(3) ?? "1.0.0-phase2-beta";
    }
}

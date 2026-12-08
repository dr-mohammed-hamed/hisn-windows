using System.Net;
using Hisn.Core.Models;

namespace Hisn.Service.Dns;

public static class SafeSearchVipCatalog
{
    private static readonly IPAddress GoogleSafeSearchV4 = IPAddress.Parse("216.239.38.120");
    private static readonly IPAddress GoogleSafeSearchV6 = IPAddress.Parse("2001:4860:4802:32::78");

    private static readonly IPAddress YouTubeModerateV4 = IPAddress.Parse("216.239.38.119");
    private static readonly IPAddress YouTubeModerateV6 = IPAddress.Parse("2001:4860:4802:32::77");

    private static readonly IPAddress BingSafeSearchV4 = IPAddress.Parse("204.79.197.220");

    private static readonly HashSet<string> YouTubeDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "www.youtube.com",
        "m.youtube.com",
        "youtubei.googleapis.com",
        "youtube.googleapis.com",
        "www.youtube-nocookie.com"
    };

    private static readonly HashSet<string> BingDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "www.bing.com",
        "bing.com"
    };

    private static readonly Dictionary<string, string> SafeSearchRewriteTargets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["duckduckgo.com"] = "safe.duckduckgo.com",
        ["www.duckduckgo.com"] = "safe.duckduckgo.com",
        ["search.brave.com"] = "forcesafe.search.brave.com"
    };

    public static bool TryGetSafeSearchRewriteTarget(string qName, out string targetHost)
    {
        targetHost = string.Empty;
        if (string.IsNullOrWhiteSpace(qName))
        {
            return false;
        }

        var normalized = qName.Trim().TrimEnd('.').ToLowerInvariant();
        return SafeSearchRewriteTargets.TryGetValue(normalized, out targetHost!);
    }

    public static bool TryGetVip(
        string qName,
        ushort qType,
        YouTubeRestrictedLevel youTubeLevel,
        out IPAddress vipAddress)
    {
        vipAddress = IPAddress.None;
        if (string.IsNullOrWhiteSpace(qName))
        {
            return false;
        }

        var normalized = qName.Trim().TrimEnd('.').ToLowerInvariant();

        if (IsGoogleSearchDomain(normalized))
        {
            vipAddress = qType == DnsWireCodec.TypeAaaa ? GoogleSafeSearchV6 : GoogleSafeSearchV4;
            return true;
        }

        if (BingDomains.Contains(normalized))
        {
            // Bing SafeSearch VIP is IPv4-only; BuildStaticIpResponse returns NODATA for AAAA/HTTPS automatically.
            vipAddress = BingSafeSearchV4;
            return true;
        }

        if (youTubeLevel != YouTubeRestrictedLevel.Disabled && YouTubeDomains.Contains(normalized))
        {
            if (youTubeLevel == YouTubeRestrictedLevel.Strict)
            {
                vipAddress = qType == DnsWireCodec.TypeAaaa ? GoogleSafeSearchV6 : GoogleSafeSearchV4;
            }
            else
            {
                vipAddress = qType == DnsWireCodec.TypeAaaa ? YouTubeModerateV6 : YouTubeModerateV4;
            }

            return true;
        }

        return false;
    }

    private static bool IsGoogleSearchDomain(string normalizedDomain)
    {
        var candidate = normalizedDomain.StartsWith("www.", StringComparison.Ordinal)
            ? normalizedDomain[4..]
            : normalizedDomain;

        if (!candidate.StartsWith("google.", StringComparison.Ordinal))
        {
            return false;
        }

        var tld = candidate[7..];
        if (tld.Length is < 2 or > 8)
        {
            return false;
        }

        // Match google.<ccTLD> or google.co.<cc> / google.com.<cc>
        if (!tld.Contains('.'))
        {
            return tld.All(char.IsAsciiLetter);
        }

        var parts = tld.Split('.');
        return parts.Length == 2
            && (parts[0] is "co" or "com")
            && parts[1].Length is >= 2 and <= 3
            && parts[1].All(char.IsAsciiLetter);
    }
}

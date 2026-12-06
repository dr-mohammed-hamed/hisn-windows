using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using Hisn.Core.Catalog;
using Hisn.Core.Models;

namespace Hisn.Core.Validation;

public enum DomainInputStatus
{
    Empty = 0,
    ValidDomain = 1,
    MatchedService = 2,
    MissingTldSuggestion = 3,
    ProtectedLifeline = 4,
    InvalidFormat = 5
}

public sealed record DomainInputAnalysisResult(
    DomainInputStatus Status,
    string NormalizedDomain,
    PopularSiteService? MatchedService,
    string? SuggestedDomain,
    bool HadSubpagePath);

/// <summary>
/// Pure domain normalization, lifeline protection, and multi-entry parsing
/// without any OS or UI dependencies.
/// </summary>
public static class DomainInputAnalyzer
{
    private static readonly char[] OuterTrimChars = [' ', '\t', '\r', '\n', '"', '\'', '`', '<', '>'];
    private static readonly char[] BatchSeparators = ['\r', '\n', ',', '،', ';', '؛'];
    private static readonly char[] PathQueryFragmentSeparators = ['/', '?', '#'];
    private static readonly string[] CommonSubdomainPrefixes = ["www.", "www2.", "m.", "mobile."];
    private static readonly IdnMapping IdnMapper = new();

    private static readonly string[] ProtectedHostFamilies =
    [
        "cloudflare-dns.com",
        "controld.com",
        "adguard.com",
        "cleanbrowsing.org",
        "pub-e568dc85c0ec4f2fb3d1b90e310b4310.r2.dev",
        "time.windows.com",
        "time.nist.gov",
        "pool.ntp.org"
    ];

    private static readonly string[] ProtectedRuntimeLifelineHosts =
    [
        "family.cloudflare-dns.com",
        "freedns.controld.com",
        "dns-family.adguard.com",
        "doh.cleanbrowsing.org",
        "pub-e568dc85c0ec4f2fb3d1b90e310b4310.r2.dev",
        "time.windows.com",
        "time.nist.gov",
        "pool.ntp.org"
    ];

    public static bool IsProtectedLifelineDomain(string? normalizedDomain)
    {
        if (!TryNormalizeLifelineCandidate(normalizedDomain, out var candidate))
        {
            return false;
        }

        if (IsLocalOrIpLiteral(candidate))
        {
            return true;
        }

        foreach (var protectedHost in ProtectedHostFamilies)
        {
            if (IsExactOrSubdomain(candidate, protectedHost))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsProtectedRuntimeLifelineQuery(string? qName)
    {
        if (!TryNormalizeLifelineCandidate(qName, out var candidate))
        {
            return false;
        }

        if (IsLocalOrIpLiteral(candidate))
        {
            return true;
        }

        foreach (var host in ProtectedRuntimeLifelineHosts)
        {
            if (candidate.Equals(host, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryNormalizeLifelineCandidate(string? input, out string candidate)
    {
        candidate = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        candidate = input.Trim().TrimEnd('.').ToLowerInvariant();
        if (candidate.StartsWith('[') && candidate.EndsWith(']') && candidate.Length > 2)
        {
            candidate = candidate[1..^1];
        }

        return candidate.Length > 0;
    }

    private static bool IsLocalOrIpLiteral(string candidate)
    {
        if ((candidate.Contains('.', StringComparison.Ordinal) || candidate.Contains(':', StringComparison.Ordinal))
            && IPAddress.TryParse(candidate, out _))
        {
            return true;
        }

        return candidate.Equals("localhost", StringComparison.Ordinal)
            || candidate.EndsWith(".localhost", StringComparison.Ordinal)
            || candidate.EndsWith(".local", StringComparison.Ordinal)
            || candidate.EndsWith(".internal", StringComparison.Ordinal);
    }

    public static string NormalizeDomain(
        string? raw,
        out bool hadSubpagePath,
        out bool strippedCommonPrefix,
        bool stripCommonSubdomains = true)
    {
        hadSubpagePath = false;
        strippedCommonPrefix = false;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var value = raw.Trim(OuterTrimChars);
        if (value.Length == 0)
        {
            return string.Empty;
        }

        value = StripLeadingScheme(value);
        if (value.Contains("://", StringComparison.Ordinal))
        {
            return string.Empty;
        }

        // Find path/query/fragment boundary before authority parsing.
        var pathStart = value.IndexOfAny(PathQueryFragmentSeparators);
        if (pathStart >= 0)
        {
            var tail = value[pathStart..];
            if (!string.Equals(tail, "/", StringComparison.Ordinal))
            {
                hadSubpagePath = true;
            }

            value = value[..pathStart];
        }

        // Strip userinfo@ inside authority.
        var atIndex = value.LastIndexOf('@');
        if (atIndex >= 0)
        {
            value = value[(atIndex + 1)..];
        }

        value = StripPort(value);

        while (value.StartsWith("*.", StringComparison.Ordinal))
        {
            value = value[2..];
        }

        // Strip common mobile/www prefixes only if a safe multi-label domain remains.
        if (stripCommonSubdomains)
        {
            bool removedPrefix;
            do
            {
                removedPrefix = false;
                foreach (var prefix in CommonSubdomainPrefixes)
                {
                    if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        var remainder = value[prefix.Length..];
                        if (CanSafelyStripPrefixRemainder(remainder))
                        {
                            value = remainder;
                            strippedCommonPrefix = true;
                            removedPrefix = true;
                            break;
                        }
                    }
                }
            }
            while (removedPrefix);
        }

        value = value.TrimEnd('.');
        if (value.Length == 0)
        {
            return string.Empty;
        }

        if (!ContainsWhitespace(value)
            && value.Contains('.', StringComparison.Ordinal)
            && !IPAddress.TryParse(value, out _))
        {
            try
            {
                value = IdnMapper.GetAscii(value);
            }
            catch (ArgumentException)
            {
                // Preserve lowercased value so callers/AnalyzeSingle can classify invalid syntax safely.
            }
        }

        return value.ToLowerInvariant().TrimEnd('.');
    }

    public static DomainInputAnalysisResult AnalyzeSingle(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return new DomainInputAnalysisResult(
                Status: DomainInputStatus.Empty,
                NormalizedDomain: string.Empty,
                MatchedService: null,
                SuggestedDomain: null,
                HadSubpagePath: false);
        }

        var trimmedRaw = rawInput.Trim(OuterTrimChars);
        var normalized = NormalizeDomain(trimmedRaw, out var hadSubpagePath, out _);

        if (normalized.Length > 0 && IsProtectedLifelineDomain(normalized))
        {
            return new DomainInputAnalysisResult(
                Status: DomainInputStatus.ProtectedLifeline,
                NormalizedDomain: normalized,
                MatchedService: null,
                SuggestedDomain: null,
                HadSubpagePath: hadSubpagePath);
        }

        // Match service by Arabic/English alias or exact name before single-label heuristics.
        var aliasMatch = PopularSiteCatalog.FindByAliasOrName(trimmedRaw);
        if (aliasMatch is not null)
        {
            var suggested = IsSingleAsciiLabel(normalized) ? $"{normalized}.com" : null;
            return new DomainInputAnalysisResult(
                Status: DomainInputStatus.MatchedService,
                NormalizedDomain: aliasMatch.PrimaryDomain,
                MatchedService: aliasMatch,
                SuggestedDomain: suggested,
                HadSubpagePath: hadSubpagePath);
        }

        if (IsValidDomainSyntax(normalized))
        {
            var domainMatch = PopularSiteCatalog.FindByDomain(normalized);
            if (domainMatch is not null)
            {
                return new DomainInputAnalysisResult(
                    Status: DomainInputStatus.MatchedService,
                    NormalizedDomain: normalized,
                    MatchedService: domainMatch,
                    SuggestedDomain: null,
                    HadSubpagePath: hadSubpagePath);
            }

            return new DomainInputAnalysisResult(
                Status: DomainInputStatus.ValidDomain,
                NormalizedDomain: normalized,
                MatchedService: null,
                SuggestedDomain: null,
                HadSubpagePath: hadSubpagePath);
        }

        if (IsSingleAsciiLabel(normalized))
        {
            return new DomainInputAnalysisResult(
                Status: DomainInputStatus.MissingTldSuggestion,
                NormalizedDomain: normalized,
                MatchedService: null,
                SuggestedDomain: $"{normalized}.com",
                HadSubpagePath: hadSubpagePath);
        }

        return new DomainInputAnalysisResult(
            Status: DomainInputStatus.InvalidFormat,
            NormalizedDomain: string.Empty,
            MatchedService: null,
            SuggestedDomain: null,
            HadSubpagePath: hadSubpagePath);
    }

    public static IReadOnlyList<DomainInputAnalysisResult> AnalyzeBatch(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return ImmutableArray<DomainInputAnalysisResult>.Empty;
        }

        var segments = rawInput.Split(BatchSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0)
        {
            return ImmutableArray<DomainInputAnalysisResult>.Empty;
        }

        var results = new List<DomainInputAnalysisResult>();

        foreach (var rawSegment in segments)
        {
            var segment = rawSegment.Trim(OuterTrimChars);
            if (segment.Length == 0)
            {
                continue;
            }

            if (!ContainsWhitespace(segment))
            {
                results.Add(AnalyzeSingle(segment));
                continue;
            }

            // Preserve multi-word service aliases like "فيس بوك" or "تيك توك" as a single entry.
            if (PopularSiteCatalog.FindByAliasOrName(segment) is not null)
            {
                results.Add(AnalyzeSingle(segment));
                continue;
            }

            var tokens = segment.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var domainLikeTokenCount = tokens.Count(static t =>
                t.Contains('.', StringComparison.Ordinal)
                || t.Contains("://", StringComparison.Ordinal));

            if (tokens.Length > 1 && domainLikeTokenCount >= 2)
            {
                foreach (var token in tokens)
                {
                    results.Add(AnalyzeSingle(token));
                }
            }
            else
            {
                results.Add(AnalyzeSingle(segment));
            }
        }

        return results.ToImmutableArray();
    }

    private static string StripLeadingScheme(string value)
    {
        if (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return value[8..];
        }

        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return value[7..];
        }

        if (value.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase))
        {
            return value[6..];
        }

        if (value.StartsWith("//", StringComparison.Ordinal))
        {
            return value[2..];
        }

        return value;
    }

    private static string StripPort(string value)
    {
        if (value.StartsWith('['))
        {
            var closeBracket = value.IndexOf(']');
            if (closeBracket > 1)
            {
                var inside = value[1..closeBracket];
                var remainder = value[(closeBracket + 1)..];
                if (remainder.Length == 0 || (remainder[0] == ':' && IsValidPortSuffix(remainder[1..])))
                {
                    return inside;
                }
            }

            return value;
        }

        var firstColon = value.IndexOf(':');
        if (firstColon <= 0)
        {
            return value;
        }

        // Only strip :port when there is a single colon and a valid numeric port (do not corrupt raw IPv6 or schemes).
        if (value.IndexOf(':', firstColon + 1) >= 0)
        {
            return value;
        }

        var portPart = value[(firstColon + 1)..];
        return IsValidPortSuffix(portPart) ? value[..firstColon] : value;
    }

    private static bool IsValidPortSuffix(string portPart) =>
        portPart.Length is >= 1 and <= 5
        && int.TryParse(portPart, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
        && port is >= 1 and <= 65535;

    private static bool CanSafelyStripPrefixRemainder(string remainder)
    {
        var firstDot = remainder.IndexOf('.', StringComparison.Ordinal);
        if (firstDot <= 0 || firstDot >= remainder.Length - 1)
        {
            return false;
        }

        if (remainder.IndexOf('.', firstDot + 1) >= 0)
        {
            return true;
        }

        // Avoid collapsing 2-label public suffixes such as co.uk, com.eg, org.au, gov.uk.
        var sld = remainder[..firstDot];
        var tld = remainder[(firstDot + 1)..];
        return !(tld.Length == 2 && sld.Length <= 3);
    }

    private static bool IsExactOrSubdomain(string candidate, string target) =>
        candidate.Equals(target, StringComparison.Ordinal)
        || (candidate.Length > target.Length
            && candidate.EndsWith(target, StringComparison.Ordinal)
            && candidate[candidate.Length - target.Length - 1] == '.');

    private static bool ContainsWhitespace(string value)
    {
        foreach (var ch in value)
        {
            if (char.IsWhiteSpace(ch))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsValidDomainSyntax(string domain)
    {
        if (domain.Length is < 3 or > 253 || !domain.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        var labels = domain.Split('.');
        if (labels.Length < 2)
        {
            return false;
        }

        for (var i = 0; i < labels.Length; i++)
        {
            if (!IsValidAsciiLabel(labels[i], minLength: 1))
            {
                return false;
            }
        }

        var tld = labels[^1];
        if (tld.Length < 2)
        {
            return false;
        }

        // Reject all-numeric TLDs such as "1.2".
        var hasAsciiLetter = false;
        foreach (var ch in tld)
        {
            if (ch is >= 'a' and <= 'z')
            {
                hasAsciiLetter = true;
                break;
            }
        }

        return hasAsciiLetter;
    }

    private static bool IsSingleAsciiLabel(string value)
    {
        if (value.Contains('.', StringComparison.Ordinal)
            || value.StartsWith("xn--", StringComparison.Ordinal)
            || !IsValidAsciiLabel(value, minLength: 2))
        {
            return false;
        }

        // Reject pure numbers such as "12345".
        foreach (var ch in value)
        {
            if (ch is >= 'a' and <= 'z')
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsValidAsciiLabel(string label, int minLength)
    {
        if (label.Length < minLength || label.Length > 63)
        {
            return false;
        }

        if (label[0] == '-' || label[^1] == '-')
        {
            return false;
        }

        foreach (var ch in label)
        {
            var isAllowed = (ch is >= 'a' and <= 'z')
                            || (ch is >= '0' and <= '9')
                            || ch == '-';
            if (!isAllowed)
            {
                return false;
            }
        }

        return true;
    }
}

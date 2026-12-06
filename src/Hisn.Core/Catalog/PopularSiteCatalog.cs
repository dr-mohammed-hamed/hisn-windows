using System.Collections.Immutable;
using System.Text;
using Hisn.Core.Models;

namespace Hisn.Core.Catalog;

/// <summary>
/// Built-in catalog of popular websites and social/streaming services with
/// canonical domain families and Arabic/English search aliases.
/// </summary>
public static class PopularSiteCatalog
{
    private static readonly ImmutableArray<PopularSiteService> AllServices =
    [
        new PopularSiteService(
            Id: "tiktok",
            ArabicName: "تيك توك",
            EnglishName: "TikTok",
            PrimaryDomain: "tiktok.com",
            IsFeatured: true,
            IconKey: "VideoClip24",
            Domains:
            [
                "tiktok.com",
                "tiktokv.com",
                "tiktokcdn.com",
                "tiktokcdn-us.com",
                "musical.ly",
                "muscdn.com",
                "byteoversea.com",
                "ibytedtos.com"
            ],
            SearchAliases: ["تيك توك", "تيكتوك", "تيك", "tiktok", "musically"]),

        new PopularSiteService(
            Id: "instagram",
            ArabicName: "إنستغرام",
            EnglishName: "Instagram",
            PrimaryDomain: "instagram.com",
            IsFeatured: true,
            IconKey: "Camera24",
            Domains:
            [
                "instagram.com",
                "cdninstagram.com",
                "ig.me",
                "instagr.am"
            ],
            SearchAliases: ["انستغرام", "انستا", "انستقرام", "instagram", "insta", "ig"]),

        new PopularSiteService(
            Id: "facebook",
            ArabicName: "فيسبوك",
            EnglishName: "Facebook",
            PrimaryDomain: "facebook.com",
            IsFeatured: true,
            IconKey: "Share24",
            Domains:
            [
                "facebook.com",
                "fb.com",
                "fb.me",
                "fbsbx.com",
                "fbcdn.net",
                "m.me"
            ],
            SearchAliases: ["فيسبوك", "فيس", "الفيس", "فيس بوك", "facebook", "fb"]),

        new PopularSiteService(
            Id: "x_twitter",
            ArabicName: "إكس (تويتر)",
            EnglishName: "X (Twitter)",
            PrimaryDomain: "x.com",
            IsFeatured: true,
            IconKey: "Chat24",
            Domains:
            [
                "x.com",
                "twitter.com",
                "t.co",
                "twimg.com",
                "twitpic.com"
            ],
            SearchAliases: ["إكس", "اكس", "تويتر", "twitter", "x"]),

        new PopularSiteService(
            Id: "youtube",
            ArabicName: "يوتيوب",
            EnglishName: "YouTube",
            PrimaryDomain: "youtube.com",
            IsFeatured: true,
            IconKey: "Play24",
            Domains:
            [
                "youtube.com",
                "youtu.be",
                "googlevideo.com",
                "ytimg.com",
                "youtube-nocookie.com",
                "yt3.ggpht.com",
                "youtubei.googleapis.com",
                "youtube.googleapis.com"
            ],
            SearchAliases: ["يوتيوب", "اليوتيوب", "youtube", "yt"]),

        new PopularSiteService(
            Id: "reddit",
            ArabicName: "ريديت",
            EnglishName: "Reddit",
            PrimaryDomain: "reddit.com",
            IsFeatured: true,
            IconKey: "News24",
            Domains:
            [
                "reddit.com",
                "redd.it",
                "redditmedia.com",
                "redditstatic.com",
                "redditinc.com"
            ],
            SearchAliases: ["ريديت", "رديت", "reddit"]),

        new PopularSiteService(
            Id: "snapchat",
            ArabicName: "سناب شات",
            EnglishName: "Snapchat",
            PrimaryDomain: "snapchat.com",
            IsFeatured: true,
            IconKey: "Flash24",
            Domains:
            [
                "snapchat.com",
                "sc-cdn.net",
                "snap-dev.net",
                "snapkit.co"
            ],
            SearchAliases: ["سناب", "سناب شات", "سنابشات", "snapchat", "snap"]),

        new PopularSiteService(
            Id: "twitch",
            ArabicName: "تويتش",
            EnglishName: "Twitch",
            PrimaryDomain: "twitch.tv",
            IsFeatured: true,
            IconKey: "Live24",
            Domains:
            [
                "twitch.tv",
                "ttvnw.net",
                "jtvnw.net",
                "twitchcdn.net"
            ],
            SearchAliases: ["تويتش", "توتش", "twitch"]),

        new PopularSiteService(
            Id: "telegram_web",
            ArabicName: "تليجرام ويب",
            EnglishName: "Telegram Web",
            PrimaryDomain: "web.telegram.org",
            IsFeatured: false,
            IconKey: "Send24",
            Domains:
            [
                "web.telegram.org",
                "t.me",
                "telegram.me",
                "telegram.org"
            ],
            SearchAliases: ["تليجرام", "تلجرام", "تيليجرام", "telegram"]),

        new PopularSiteService(
            Id: "discord",
            ArabicName: "ديسكورد",
            EnglishName: "Discord",
            PrimaryDomain: "discord.com",
            IsFeatured: false,
            IconKey: "Headphones24",
            Domains:
            [
                "discord.com",
                "discord.gg",
                "discordapp.com",
                "discordapp.net",
                "discord.media"
            ],
            SearchAliases: ["ديسكورد", "discord"]),

        new PopularSiteService(
            Id: "netflix",
            ArabicName: "نتفليكس",
            EnglishName: "Netflix",
            PrimaryDomain: "netflix.com",
            IsFeatured: false,
            IconKey: "MoviesAndTv24",
            Domains:
            [
                "netflix.com",
                "nflxvideo.net",
                "nflximg.net",
                "nflxso.net",
                "nflxext.com"
            ],
            SearchAliases: ["نتفليكس", "نيتفليكس", "netflix"]),

        new PopularSiteService(
            Id: "tumblr",
            ArabicName: "تمبلر",
            EnglishName: "Tumblr",
            PrimaryDomain: "tumblr.com",
            IsFeatured: false,
            IconKey: "Book24",
            Domains:
            [
                "tumblr.com",
                "txmblr.com"
            ],
            SearchAliases: ["تمبلر", "tumblr"]),

        new PopularSiteService(
            Id: "ninegag",
            ArabicName: "9GAG",
            EnglishName: "9GAG",
            PrimaryDomain: "9gag.com",
            IsFeatured: false,
            IconKey: "EmojiLaugh24",
            Domains:
            [
                "9gag.com",
                "9cache.com"
            ],
            SearchAliases: ["9gag", "ناين غاغ"]),

        new PopularSiteService(
            Id: "pinterest",
            ArabicName: "بينتريست",
            EnglishName: "Pinterest",
            PrimaryDomain: "pinterest.com",
            IsFeatured: false,
            IconKey: "Pin24",
            Domains:
            [
                "pinterest.com",
                "pinimg.com",
                "pin.it"
            ],
            SearchAliases: ["بينتريست", "بنترست", "pinterest"]),

        new PopularSiteService(
            Id: "kick",
            ArabicName: "كيك (Kick)",
            EnglishName: "Kick",
            PrimaryDomain: "kick.com",
            IsFeatured: false,
            IconKey: "Video24",
            Domains:
            [
                "kick.com",
                "kickcdn.com"
            ],
            SearchAliases: ["كيك", "kick"]),

        new PopularSiteService(
            Id: "threads",
            ArabicName: "ثريدز",
            EnglishName: "Threads",
            PrimaryDomain: "threads.net",
            IsFeatured: false,
            IconKey: "Comment24",
            Domains:
            [
                "threads.net",
                "threads.com"
            ],
            SearchAliases: ["ثريدز", "threads"])
    ];

    private static readonly ImmutableArray<PopularSiteService> FeaturedServices =
        AllServices.Where(static s => s.IsFeatured).ToImmutableArray();

    private static readonly ImmutableDictionary<string, PopularSiteService> ServicesById =
        AllServices.ToImmutableDictionary(static s => s.Id, StringComparer.OrdinalIgnoreCase);

    private static readonly ImmutableArray<ServiceSearchEntry> SearchIndex =
        AllServices.Select(static s => new ServiceSearchEntry(
            Service: s,
            NormalizedId: NormalizeSearchText(s.Id),
            NormalizedArabicName: NormalizeSearchText(s.ArabicName),
            NormalizedEnglishName: NormalizeSearchText(s.EnglishName),
            NormalizedPrimaryDomain: NormalizeSearchText(s.PrimaryDomain),
            NormalizedDomains: s.Domains.Select(NormalizeSearchText).ToImmutableArray(),
            NormalizedAliases: s.SearchAliases.Select(NormalizeSearchText).ToImmutableArray()))
        .ToImmutableArray();

    public static IReadOnlyList<PopularSiteService> All => AllServices;

    public static IReadOnlyList<PopularSiteService> Featured => FeaturedServices;

    public static PopularSiteService? FindById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return ServicesById.TryGetValue(id.Trim(), out var service) ? service : null;
    }

    public static PopularSiteService? FindByDomain(string? domainOrHost)
    {
        if (string.IsNullOrWhiteSpace(domainOrHost))
        {
            return null;
        }

        var host = domainOrHost.Trim().TrimEnd('.').ToLowerInvariant();
        if (host.StartsWith("*.", StringComparison.Ordinal))
        {
            host = host[2..];
        }

        if (host.Length == 0)
        {
            return null;
        }

        PopularSiteService? bestMatch = null;
        var bestMatchLength = -1;

        foreach (var service in AllServices)
        {
            foreach (var domain in service.Domains)
            {
                if (IsHostMatch(host, domain) && domain.Length > bestMatchLength)
                {
                    bestMatch = service;
                    bestMatchLength = domain.Length;
                }
            }
        }

        return bestMatch;
    }

    public static PopularSiteService? FindByAliasOrName(string? query)
    {
        var normalized = NormalizeSearchText(query);
        if (normalized.Length == 0)
        {
            return null;
        }

        foreach (var entry in SearchIndex)
        {
            if (entry.MatchesExactTerm(normalized))
            {
                return entry.Service;
            }
        }

        return null;
    }

    public static IReadOnlyList<PopularSiteService> Search(string? query)
    {
        var normalized = NormalizeSearchText(query);
        if (normalized.Length == 0)
        {
            return FeaturedServices;
        }

        var matches = new List<(PopularSiteService Service, int Rank, int Order)>();
        for (var i = 0; i < SearchIndex.Length; i++)
        {
            var entry = SearchIndex[i];
            var rank = entry.GetMatchRank(normalized);
            if (rank >= 0)
            {
                matches.Add((entry.Service, rank, i));
            }
        }

        matches.Sort(static (left, right) =>
        {
            var rankCompare = left.Rank.CompareTo(right.Rank);
            if (rankCompare != 0)
            {
                return rankCompare;
            }

            var featuredCompare = right.Service.IsFeatured.CompareTo(left.Service.IsFeatured);
            if (featuredCompare != 0)
            {
                return featuredCompare;
            }

            return left.Order.CompareTo(right.Order);
        });

        return matches.Select(static m => m.Service).ToImmutableArray();
    }

    public static IReadOnlySet<string> ExpandBlockedDomains(IEnumerable<string>? serviceIds)
    {
        if (serviceIds is null)
        {
            return ImmutableHashSet<string>.Empty.WithComparer(StringComparer.OrdinalIgnoreCase);
        }

        var builder = ImmutableHashSet.CreateBuilder<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in serviceIds)
        {
            var service = FindById(id);
            if (service is null)
            {
                continue;
            }

            foreach (var domain in service.Domains)
            {
                builder.Add(domain);
            }
        }

        return builder.ToImmutable();
    }

    internal static string NormalizeSearchText(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var formC = input.Trim().Normalize(NormalizationForm.FormC);
        var builder = new StringBuilder(formC.Length);
        var previousWasSpace = false;

        foreach (var ch in formC)
        {
            if (ch == '\u0640' || IsArabicDiacritic(ch))
            {
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (builder.Length > 0 && !previousWasSpace)
                {
                    builder.Append(' ');
                    previousWasSpace = true;
                }

                continue;
            }

            previousWasSpace = false;

            var normalizedChar = ch switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ى' => 'ي',
                'ة' => 'ه',
                _ => char.ToLowerInvariant(ch)
            };

            builder.Append(normalizedChar);
        }

        return builder.ToString().TrimEnd();
    }

    private static bool IsArabicDiacritic(char ch) =>
        (ch >= '\u064B' && ch <= '\u065F')
        || ch == '\u0670'
        || (ch >= '\u06D6' && ch <= '\u06ED');

    private static bool IsHostMatch(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase)
        || (host.Length > domain.Length
            && host.EndsWith(domain, StringComparison.OrdinalIgnoreCase)
            && host[host.Length - domain.Length - 1] == '.');

    private sealed record ServiceSearchEntry(
        PopularSiteService Service,
        string NormalizedId,
        string NormalizedArabicName,
        string NormalizedEnglishName,
        string NormalizedPrimaryDomain,
        ImmutableArray<string> NormalizedDomains,
        ImmutableArray<string> NormalizedAliases)
    {
        public bool MatchesExactTerm(string query) =>
            NormalizedId.Equals(query, StringComparison.Ordinal)
            || NormalizedArabicName.Equals(query, StringComparison.Ordinal)
            || NormalizedEnglishName.Equals(query, StringComparison.Ordinal)
            || NormalizedAliases.Any(a => a.Equals(query, StringComparison.Ordinal));

        public int GetMatchRank(string query)
        {
            if (MatchesExactTerm(query) || NormalizedPrimaryDomain.Equals(query, StringComparison.Ordinal))
            {
                return 0;
            }

            if (NormalizedArabicName.StartsWith(query, StringComparison.Ordinal)
                || NormalizedEnglishName.StartsWith(query, StringComparison.Ordinal)
                || NormalizedPrimaryDomain.StartsWith(query, StringComparison.Ordinal)
                || NormalizedAliases.Any(a => a.StartsWith(query, StringComparison.Ordinal)))
            {
                return 1;
            }

            if (NormalizedArabicName.Contains(query, StringComparison.Ordinal)
                || NormalizedEnglishName.Contains(query, StringComparison.Ordinal)
                || NormalizedPrimaryDomain.Contains(query, StringComparison.Ordinal)
                || NormalizedAliases.Any(a => a.Contains(query, StringComparison.Ordinal))
                || NormalizedDomains.Any(d => d.Contains(query, StringComparison.Ordinal)))
            {
                return 2;
            }

            return -1;
        }
    }
}

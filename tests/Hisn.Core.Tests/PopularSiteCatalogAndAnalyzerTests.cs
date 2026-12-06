using Hisn.Core.Catalog;
using Hisn.Core.Validation;
using Xunit;

namespace Hisn.Core.Tests;

public sealed class PopularSiteCatalogAndAnalyzerTests
{
    [Fact]
    public void Catalog_Has8FeaturedAnd8ExtendedServices_WithValidDomainsAndSafeYouTubeDomains()
    {
        Assert.Equal(16, PopularSiteCatalog.All.Count);
        Assert.Equal(8, PopularSiteCatalog.Featured.Count);
        Assert.Equal(8, PopularSiteCatalog.All.Count(static s => !s.IsFeatured));

        foreach (var service in PopularSiteCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(service.Id));
            Assert.False(string.IsNullOrWhiteSpace(service.ArabicName));
            Assert.False(string.IsNullOrWhiteSpace(service.EnglishName));
            Assert.False(string.IsNullOrWhiteSpace(service.PrimaryDomain));
            Assert.False(string.IsNullOrWhiteSpace(service.IconKey));
            Assert.NotEmpty(service.Domains);
            Assert.NotEmpty(service.SearchAliases);
            Assert.Contains(service.PrimaryDomain, service.Domains, StringComparer.OrdinalIgnoreCase);

            foreach (var domain in service.Domains)
            {
                Assert.False(string.IsNullOrWhiteSpace(domain));
                Assert.Contains('.', domain);
            }
        }

        var youtube = PopularSiteCatalog.FindById("youtube");
        Assert.NotNull(youtube);
        Assert.DoesNotContain("google.com", youtube.Domains, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("gstatic.com", youtube.Domains, StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("فيسبوك", "facebook")]
    [InlineData("فيس بوك", "facebook")]
    [InlineData("انستغرام", "instagram")]
    [InlineData("إنستغرام", "instagram")]
    [InlineData("تيك توك", "tiktok")]
    [InlineData("إكس", "x_twitter")]
    [InlineData("اكس", "x_twitter")]
    [InlineData("تيليجرام", "telegram_web")]
    [InlineData("تـيـك تـوك", "tiktok")]
    [InlineData("تِيكْ تُوك", "tiktok")]
    public void Search_NormalizesArabicVariantsAndDiacritics(string query, string expectedTopId)
    {
        var results = PopularSiteCatalog.Search(query);

        Assert.NotEmpty(results);
        Assert.Equal(expectedTopId, results[0].Id);
    }

    [Fact]
    public void Search_EmptyQuery_ReturnsFeaturedServices()
    {
        var results = PopularSiteCatalog.Search("   ");

        Assert.Equal(8, results.Count);
        Assert.All(results, static s => Assert.True(s.IsFeatured));
    }

    [Fact]
    public void FindByDomain_MatchesExactAndSubdomains_AndPrefersMostSpecificMatch()
    {
        Assert.Equal("tiktok", PopularSiteCatalog.FindByDomain("m.tiktok.com")?.Id);
        Assert.Equal("tiktok", PopularSiteCatalog.FindByDomain("tiktok.com")?.Id);
        Assert.Equal("telegram_web", PopularSiteCatalog.FindByDomain("web.telegram.org")?.Id);
        Assert.Equal("telegram_web", PopularSiteCatalog.FindByDomain("sub.web.telegram.org")?.Id);
        Assert.Null(PopularSiteCatalog.FindByDomain("not-a-catalog-domain.example"));
    }

    [Fact]
    public void ExpandBlockedDomains_ReturnsCaseInsensitiveUnionOfServiceDomains()
    {
        var expanded = PopularSiteCatalog.ExpandBlockedDomains(["TIKTOK", "kick", "unknown_id"]);

        Assert.Contains("tiktok.com", expanded);
        Assert.Contains("TIKTOK.COM", expanded);
        Assert.Contains("musical.ly", expanded);
        Assert.Contains("kick.com", expanded);
        Assert.Contains("kickcdn.com", expanded);
        Assert.Equal(10, expanded.Count);
    }

    [Fact]
    public void AnalyzeSingle_StripsSchemeWwwAndSubpagePath_AndMatchesInstagram()
    {
        var result = DomainInputAnalyzer.AnalyzeSingle("https://www.instagram.com/reels/123");

        Assert.Equal(DomainInputStatus.MatchedService, result.Status);
        Assert.Equal("instagram.com", result.NormalizedDomain);
        Assert.True(result.HadSubpagePath);
        Assert.NotNull(result.MatchedService);
        Assert.Equal("instagram", result.MatchedService.Id);
    }

    [Fact]
    public void NormalizeDomain_DoesNotStripCommonPrefixWhenOnlyTldRemains()
    {
        var normalized = DomainInputAnalyzer.NormalizeDomain(
            "https://m.com/",
            out var hadSubpagePath,
            out var strippedCommonPrefix);

        Assert.Equal("m.com", normalized);
        Assert.False(hadSubpagePath);
        Assert.False(strippedCommonPrefix);
    }

    [Fact]
    public void AnalyzeSingle_SingleAsciiWord_ReturnsMissingTldSuggestion()
    {
        var result = DomainInputAnalyzer.AnalyzeSingle("example");

        Assert.Equal(DomainInputStatus.MissingTldSuggestion, result.Status);
        Assert.Equal("example.com", result.SuggestedDomain);
        Assert.Null(result.MatchedService);
    }

    [Theory]
    [InlineData("مرحبا")]
    [InlineData("مرحبا بكم")]
    [InlineData("12345")]
    [InlineData("a")]
    [InlineData("bad..domain.com")]
    public void AnalyzeSingle_InvalidInputOrArbitraryArabicText_ReturnsInvalidFormat(string input)
    {
        var result = DomainInputAnalyzer.AnalyzeSingle(input);

        Assert.Equal(DomainInputStatus.InvalidFormat, result.Status);
    }

    [Theory]
    [InlineData("family.cloudflare-dns.com")]
    [InlineData("cloudflare-dns.com")]
    [InlineData("freedns.controld.com")]
    [InlineData("dns-family.adguard.com")]
    [InlineData("doh.cleanbrowsing.org")]
    [InlineData("pub-e568dc85c0ec4f2fb3d1b90e310b4310.r2.dev")]
    [InlineData("localhost")]
    [InlineData("printer.local")]
    [InlineData("api.internal")]
    [InlineData("127.0.0.1")]
    [InlineData("http://127.0.0.1:8080/admin")]
    [InlineData("http://[::1]:5000/")]
    [InlineData("time.windows.com")]
    [InlineData("time.nist.gov")]
    [InlineData("pool.ntp.org")]
    public void AnalyzeSingle_ProtectedLifelineDomains_ReturnProtectedLifeline(string input)
    {
        var result = DomainInputAnalyzer.AnalyzeSingle(input);

        Assert.Equal(DomainInputStatus.ProtectedLifeline, result.Status);
    }

    [Fact]
    public void AnalyzeBatch_SeparatesMultipleUrls_AndPreservesMultiWordArabicAlias()
    {
        var batchInput = """
                         https://www.instagram.com/reels/123
                         https://reddit.com/r/all, badsite.org; time.windows.com
                         فيس بوك
                         tiktok.com youtube.com
                         """;

        var results = DomainInputAnalyzer.AnalyzeBatch(batchInput);

        Assert.Equal(7, results.Count);

        Assert.Equal(DomainInputStatus.MatchedService, results[0].Status);
        Assert.Equal("instagram.com", results[0].NormalizedDomain);
        Assert.True(results[0].HadSubpagePath);

        Assert.Equal(DomainInputStatus.MatchedService, results[1].Status);
        Assert.Equal("reddit.com", results[1].NormalizedDomain);
        Assert.True(results[1].HadSubpagePath);

        Assert.Equal(DomainInputStatus.ValidDomain, results[2].Status);
        Assert.Equal("badsite.org", results[2].NormalizedDomain);

        Assert.Equal(DomainInputStatus.ProtectedLifeline, results[3].Status);
        Assert.Equal("time.windows.com", results[3].NormalizedDomain);

        Assert.Equal(DomainInputStatus.MatchedService, results[4].Status);
        Assert.Equal("facebook", results[4].MatchedService?.Id);

        Assert.Equal(DomainInputStatus.MatchedService, results[5].Status);
        Assert.Equal("tiktok", results[5].MatchedService?.Id);

        Assert.Equal(DomainInputStatus.MatchedService, results[6].Status);
        Assert.Equal("youtube", results[6].MatchedService?.Id);
    }

    [Theory]
    [InlineData("m.co.uk", "m.co.uk")]
    [InlineData("https://www.com.eg/news", "www.com.eg")]
    public void NormalizeDomain_DoesNotCollapseTwoLabelPublicSuffixes(string input, string expected)
    {
        var normalized = DomainInputAnalyzer.NormalizeDomain(input, out _, out var stripped);
        Assert.Equal(expected, normalized);
        Assert.False(stripped);
    }

    [Theory]
    [InlineData("chrome://settings")]
    [InlineData("file://server/share")]
    [InlineData("javascript:alert(1)")]
    [InlineData("mailto:user")]
    [InlineData("ws://evil")]
    public void AnalyzeSingle_UnsupportedSchemesAndNonNumericPorts_ReturnInvalidFormat(string input)
    {
        var result = DomainInputAnalyzer.AnalyzeSingle(input);

        Assert.Equal(DomainInputStatus.InvalidFormat, result.Status);
    }

    [Fact]
    public void AnalyzeSingle_HandlesIdnUserInfoCommonPrefixesAndArabicSeparators()
    {
        var userInfoResult = DomainInputAnalyzer.AnalyzeSingle("https://user:pass@www2.example.com:8443/path");
        Assert.Equal(DomainInputStatus.ValidDomain, userInfoResult.Status);
        Assert.Equal("example.com", userInfoResult.NormalizedDomain);
        Assert.True(userInfoResult.HadSubpagePath);

        var idnResult = DomainInputAnalyzer.AnalyzeSingle("münich.de");
        Assert.Equal(DomainInputStatus.ValidDomain, idnResult.Status);
        Assert.StartsWith("xn--", idnResult.NormalizedDomain, StringComparison.Ordinal);

        var arabicBatch = DomainInputAnalyzer.AnalyzeBatch("example.org، mobile.reddit.com؛ bad.net");
        Assert.Equal(3, arabicBatch.Count);
        Assert.Equal("example.org", arabicBatch[0].NormalizedDomain);
        Assert.Equal("reddit.com", arabicBatch[1].NormalizedDomain);
        Assert.Equal("bad.net", arabicBatch[2].NormalizedDomain);
    }

    [Fact]
    public void IsProtectedRuntimeLifelineQuery_ProtectsExactFamilyHosts_WithoutExemptingSiblingDohHosts()
    {
        Assert.True(DomainInputAnalyzer.IsProtectedRuntimeLifelineQuery("family.cloudflare-dns.com"));
        Assert.True(DomainInputAnalyzer.IsProtectedRuntimeLifelineQuery("dns-family.adguard.com"));
        Assert.True(DomainInputAnalyzer.IsProtectedRuntimeLifelineQuery("127.0.0.1"));
        Assert.False(DomainInputAnalyzer.IsProtectedRuntimeLifelineQuery("mozilla.cloudflare-dns.com"));
        Assert.False(DomainInputAnalyzer.IsProtectedRuntimeLifelineQuery("dns.adguard.com"));
    }
}

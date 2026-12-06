namespace Hisn.Core.Models;

/// <summary>
/// Represents a popular website or online service that can be toggled as a unit
/// in the protection policy, expanding into its canonical domain family.
/// </summary>
public sealed record PopularSiteService(
    string Id,
    string ArabicName,
    string EnglishName,
    string PrimaryDomain,
    bool IsFeatured,
    string IconKey,
    IReadOnlyList<string> Domains,
    IReadOnlyList<string> SearchAliases)
{
    private readonly IReadOnlyList<string> _domains =
        PolicyCollectionHelpers.NormalizeImmutable(Domains);

    private readonly IReadOnlyList<string> _searchAliases =
        PolicyCollectionHelpers.NormalizeImmutable(SearchAliases);

    public IReadOnlyList<string> Domains
    {
        get => _domains;
        init => _domains = PolicyCollectionHelpers.NormalizeImmutable(value);
    }

    public IReadOnlyList<string> SearchAliases
    {
        get => _searchAliases;
        init => _searchAliases = PolicyCollectionHelpers.NormalizeImmutable(value);
    }

    public bool Equals(PopularSiteService? other) =>
        other is not null
        && string.Equals(Id, other.Id, StringComparison.OrdinalIgnoreCase)
        && string.Equals(ArabicName, other.ArabicName, StringComparison.Ordinal)
        && string.Equals(EnglishName, other.EnglishName, StringComparison.Ordinal)
        && string.Equals(PrimaryDomain, other.PrimaryDomain, StringComparison.OrdinalIgnoreCase)
        && IsFeatured == other.IsFeatured
        && string.Equals(IconKey, other.IconKey, StringComparison.Ordinal)
        && PolicyCollectionHelpers.SequenceEquals(Domains, other.Domains, StringComparer.OrdinalIgnoreCase)
        && PolicyCollectionHelpers.SequenceEquals(SearchAliases, other.SearchAliases, StringComparer.OrdinalIgnoreCase);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Id, StringComparer.OrdinalIgnoreCase);
        hash.Add(ArabicName, StringComparer.Ordinal);
        hash.Add(EnglishName, StringComparer.Ordinal);
        hash.Add(PrimaryDomain, StringComparer.OrdinalIgnoreCase);
        hash.Add(IsFeatured);
        hash.Add(IconKey, StringComparer.Ordinal);
        PolicyCollectionHelpers.AddSequenceHash(ref hash, Domains, StringComparer.OrdinalIgnoreCase);
        PolicyCollectionHelpers.AddSequenceHash(ref hash, SearchAliases, StringComparer.OrdinalIgnoreCase);
        return hash.ToHashCode();
    }
}

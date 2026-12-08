using System.Collections.Immutable;

namespace Hisn.Core.Models;

public enum AppTrustTier
{
    ImmutableLifeline = 0,
    DefaultAllowedWithWarning = 1,
    UserManaged = 2
}

public enum AppCategory
{
    DesktopApp = 0,
    BackgroundOrCli = 1,
    SystemComponent = 2
}

public enum AppSignatureStatus
{
    NotChecked = 0,
    ValidSigned = 1,
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Domain term for executable without Authenticode signature.")]
    Unsigned = 2,
    InvalidOrTampered = 3
}

public sealed record AppNetworkRule(
    string NormalizedPath,
    string DisplayName,
    bool IsAllowed,
    string? PinnedPublisher = null,
    bool IsDefaultAllowedEntry = false,
    string? PackageFamilyName = null)
{
    private readonly string _normalizedPath = (NormalizedPath ?? string.Empty).Trim();
    private readonly string _displayName = (DisplayName ?? string.Empty).Trim();
    private readonly string? _pinnedPublisher = string.IsNullOrWhiteSpace(PinnedPublisher) ? null : PinnedPublisher.Trim();
    private readonly string? _packageFamilyName = string.IsNullOrWhiteSpace(PackageFamilyName) ? null : PackageFamilyName.Trim();

    public string NormalizedPath
    {
        get => _normalizedPath;
        init => _normalizedPath = (value ?? string.Empty).Trim();
    }

    public string DisplayName
    {
        get => _displayName;
        init => _displayName = (value ?? string.Empty).Trim();
    }

    public string? PinnedPublisher
    {
        get => _pinnedPublisher;
        init => _pinnedPublisher = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public string? PackageFamilyName
    {
        get => _packageFamilyName;
        init => _packageFamilyName = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public bool Equals(AppNetworkRule? other) =>
        other is not null
        && StringComparer.OrdinalIgnoreCase.Equals(NormalizedPath, other.NormalizedPath)
        && StringComparer.Ordinal.Equals(DisplayName, other.DisplayName)
        && IsAllowed == other.IsAllowed
        && StringComparer.OrdinalIgnoreCase.Equals(PinnedPublisher, other.PinnedPublisher)
        && IsDefaultAllowedEntry == other.IsDefaultAllowedEntry
        && StringComparer.OrdinalIgnoreCase.Equals(PackageFamilyName, other.PackageFamilyName);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(NormalizedPath, StringComparer.OrdinalIgnoreCase);
        hash.Add(DisplayName, StringComparer.Ordinal);
        hash.Add(IsAllowed);
        hash.Add(PinnedPublisher, StringComparer.OrdinalIgnoreCase);
        hash.Add(IsDefaultAllowedEntry);
        hash.Add(PackageFamilyName, StringComparer.OrdinalIgnoreCase);
        return hash.ToHashCode();
    }
}

public sealed record AppFirewallConfig(
    bool Enabled,
    bool BlockNewAppsByDefault,
    bool EnforceSignaturePinning,
    bool RequireGuardianForWeakening,
    IReadOnlyList<AppNetworkRule> Rules)
{
    private readonly IReadOnlyList<AppNetworkRule> _rules = NormalizeRules(Rules);

    public IReadOnlyList<AppNetworkRule> Rules
    {
        get => _rules;
        init => _rules = NormalizeRules(value);
    }

    public bool Equals(AppFirewallConfig? other) =>
        other is not null
        && Enabled == other.Enabled
        && BlockNewAppsByDefault == other.BlockNewAppsByDefault
        && EnforceSignaturePinning == other.EnforceSignaturePinning
        && RequireGuardianForWeakening == other.RequireGuardianForWeakening
        && SequenceEquals(Rules, other.Rules);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Enabled);
        hash.Add(BlockNewAppsByDefault);
        hash.Add(EnforceSignaturePinning);
        hash.Add(RequireGuardianForWeakening);
        hash.Add(Rules.Count);
        for (var i = 0; i < Rules.Count; i++)
        {
            hash.Add(Rules[i]);
        }

        return hash.ToHashCode();
    }

    public static AppFirewallConfig Default => new(
        Enabled: true,
        BlockNewAppsByDefault: false,
        EnforceSignaturePinning: true,
        RequireGuardianForWeakening: true,
        Rules: ImmutableArray<AppNetworkRule>.Empty);

    private static ImmutableArray<AppNetworkRule> NormalizeRules(IReadOnlyList<AppNetworkRule>? source)
    {
        if (source is null || source.Count == 0)
        {
            return ImmutableArray<AppNetworkRule>.Empty;
        }

        if (source is ImmutableArray<AppNetworkRule> existing)
        {
            return existing.IsDefault ? ImmutableArray<AppNetworkRule>.Empty : existing;
        }

        return source.Where(static r => r is not null).ToImmutableArray();
    }

    private static bool SequenceEquals(IReadOnlyList<AppNetworkRule> left, IReadOnlyList<AppNetworkRule> right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!Equals(left[i], right[i]))
            {
                return false;
            }
        }

        return true;
    }
}

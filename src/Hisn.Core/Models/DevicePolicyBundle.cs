using System.Collections.Immutable;

namespace Hisn.Core.Models;

public enum YouTubeRestrictedLevel
{
    Disabled = 0,
    Moderate = 1,
    Strict = 2
}

public enum TamperProtectionLevel
{
    Standard = 0,
    Hardened = 1,
    StrictGuardian = 2
}

public sealed record CurfewConfig(
    bool Enabled,
    TimeSpan StartTime,
    TimeSpan EndTime,
    int GraceMinutes)
{
    public static CurfewConfig Default => new(
        Enabled: false,
        StartTime: new TimeSpan(22, 0, 0),
        EndTime: new TimeSpan(6, 0, 0),
        GraceMinutes: 5
    );
}

public sealed record WaqfaConfig(
    bool Enabled,
    int SessionDurationMinutes,
    int PauseDurationMinutes,
    bool EnforceNonClosableOverlay)
{
    public static WaqfaConfig Default => new(
        Enabled: false,
        SessionDurationMinutes: 45,
        PauseDurationMinutes: 5,
        EnforceNonClosableOverlay: true
    );
}

public sealed record NetworkShieldConfig(
    bool BlockDirectDnsPort53,
    bool BlockDnsOverTlsPort853,
    bool BlockKnownPublicDohServers,
    bool BlockCommonVpnPorts,
    bool AllowPrivateLanSubnets,
    bool AutoHealNetworkChanges)
{
    public static NetworkShieldConfig Default => new(
        BlockDirectDnsPort53: true,
        BlockDnsOverTlsPort853: true,
        BlockKnownPublicDohServers: true,
        BlockCommonVpnPorts: false,
        AllowPrivateLanSubnets: true,
        AutoHealNetworkChanges: true);
}

public sealed record BrowserShieldConfig(
    bool EnforceDohDisabled,
    bool BlockGuestModeAndProfileCreation,
    bool ForceDirectProxy,
    bool BlockKnownVpnExtensions,
    bool BlockBraveTor,
    bool AutoHealRegistryTampering,
    IReadOnlyList<string> CustomBlockedExtensionIds,
    bool BlockQuicProtocol = true)
{
    private readonly IReadOnlyList<string> _customBlockedExtensionIds =
        PolicyCollectionHelpers.NormalizeImmutable(CustomBlockedExtensionIds);

    public IReadOnlyList<string> CustomBlockedExtensionIds
    {
        get => _customBlockedExtensionIds;
        init => _customBlockedExtensionIds = PolicyCollectionHelpers.NormalizeImmutable(value);
    }

    public bool Equals(BrowserShieldConfig? other) =>
        other is not null
        && EnforceDohDisabled == other.EnforceDohDisabled
        && BlockGuestModeAndProfileCreation == other.BlockGuestModeAndProfileCreation
        && ForceDirectProxy == other.ForceDirectProxy
        && BlockKnownVpnExtensions == other.BlockKnownVpnExtensions
        && BlockBraveTor == other.BlockBraveTor
        && AutoHealRegistryTampering == other.AutoHealRegistryTampering
        && BlockQuicProtocol == other.BlockQuicProtocol
        && PolicyCollectionHelpers.SequenceEquals(CustomBlockedExtensionIds, other.CustomBlockedExtensionIds, StringComparer.OrdinalIgnoreCase);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(EnforceDohDisabled);
        hash.Add(BlockGuestModeAndProfileCreation);
        hash.Add(ForceDirectProxy);
        hash.Add(BlockKnownVpnExtensions);
        hash.Add(BlockBraveTor);
        hash.Add(AutoHealRegistryTampering);
        hash.Add(BlockQuicProtocol);
        PolicyCollectionHelpers.AddSequenceHash(ref hash, CustomBlockedExtensionIds, StringComparer.OrdinalIgnoreCase);
        return hash.ToHashCode();
    }

    public static BrowserShieldConfig Default => new(
        EnforceDohDisabled: true,
        BlockGuestModeAndProfileCreation: true,
        ForceDirectProxy: true,
        BlockKnownVpnExtensions: true,
        BlockBraveTor: true,
        AutoHealRegistryTampering: true,
        CustomBlockedExtensionIds: ImmutableArray<string>.Empty,
        BlockQuicProtocol: true);
}

public sealed record LocalDnsConfig(
    bool Enabled,
    bool UseUpstreamDoh,
    bool EnforceUniversalSafeSearchDns)
{
    public static LocalDnsConfig Default => new(
        Enabled: true,
        UseUpstreamDoh: true,
        EnforceUniversalSafeSearchDns: true);
}

public sealed record ProcessGuardConfig(
    bool Enabled,
    bool BlockTorBrowsers,
    bool BlockKnownBypassTools,
    IReadOnlyList<string> CustomBlockedProcessNames,
    IReadOnlyList<string> AllowlistedProcessNames)
{
    private readonly IReadOnlyList<string> _customBlockedProcessNames =
        PolicyCollectionHelpers.NormalizeImmutable(CustomBlockedProcessNames);

    private readonly IReadOnlyList<string> _allowlistedProcessNames =
        PolicyCollectionHelpers.NormalizeImmutable(AllowlistedProcessNames);

    public IReadOnlyList<string> CustomBlockedProcessNames
    {
        get => _customBlockedProcessNames;
        init => _customBlockedProcessNames = PolicyCollectionHelpers.NormalizeImmutable(value);
    }

    public IReadOnlyList<string> AllowlistedProcessNames
    {
        get => _allowlistedProcessNames;
        init => _allowlistedProcessNames = PolicyCollectionHelpers.NormalizeImmutable(value);
    }

    public bool Equals(ProcessGuardConfig? other) =>
        other is not null
        && Enabled == other.Enabled
        && BlockTorBrowsers == other.BlockTorBrowsers
        && BlockKnownBypassTools == other.BlockKnownBypassTools
        && PolicyCollectionHelpers.SequenceEquals(CustomBlockedProcessNames, other.CustomBlockedProcessNames, StringComparer.OrdinalIgnoreCase)
        && PolicyCollectionHelpers.SequenceEquals(AllowlistedProcessNames, other.AllowlistedProcessNames, StringComparer.OrdinalIgnoreCase);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Enabled);
        hash.Add(BlockTorBrowsers);
        hash.Add(BlockKnownBypassTools);
        PolicyCollectionHelpers.AddSequenceHash(ref hash, CustomBlockedProcessNames, StringComparer.OrdinalIgnoreCase);
        PolicyCollectionHelpers.AddSequenceHash(ref hash, AllowlistedProcessNames, StringComparer.OrdinalIgnoreCase);
        return hash.ToHashCode();
    }

    public static ProcessGuardConfig Default => new(
        Enabled: true,
        BlockTorBrowsers: true,
        BlockKnownBypassTools: true,
        CustomBlockedProcessNames: ImmutableArray<string>.Empty,
        AllowlistedProcessNames: ImmutableArray<string>.Empty);
}

public sealed record DevicePolicyBundle(
    DnsProtectionMode DnsProtectionMode,
    FamilyDnsProvider FamilyDnsProvider,
    IReadOnlyList<string> CustomBlocklist,
    IReadOnlyList<string> CustomAllowlist,
    bool BrowserIncognitoBlocked,
    bool SafeSearchEnforced,
    YouTubeRestrictedLevel YouTubeRestrictedLevel,
    CurfewConfig CurfewConfig,
    WaqfaConfig WaqfaConfig,
    TamperProtectionLevel TamperProtectionLevel,
    long Version,
    DateTimeOffset UpdatedAtUtc,
    NetworkShieldConfig? NetworkShield = null,
    BrowserShieldConfig? BrowserShield = null,
    LocalDnsConfig? LocalDns = null,
    ProcessGuardConfig? ProcessGuard = null,
    AppFirewallConfig? AppFirewall = null,
    IReadOnlyList<string>? BlockedServiceIds = null)
{
    private readonly IReadOnlyList<string> _customBlocklist =
        PolicyCollectionHelpers.NormalizeImmutable(CustomBlocklist);

    private readonly IReadOnlyList<string> _customAllowlist =
        PolicyCollectionHelpers.NormalizeImmutable(CustomAllowlist);

    private readonly CurfewConfig _curfewConfig = CurfewConfig ?? CurfewConfig.Default;
    private readonly WaqfaConfig _waqfaConfig = WaqfaConfig ?? WaqfaConfig.Default;

    private readonly IReadOnlyList<string> _blockedServiceIds =
        PolicyCollectionHelpers.NormalizeImmutable(BlockedServiceIds);

    public IReadOnlyList<string> CustomBlocklist
    {
        get => _customBlocklist;
        init => _customBlocklist = PolicyCollectionHelpers.NormalizeImmutable(value);
    }

    public IReadOnlyList<string> CustomAllowlist
    {
        get => _customAllowlist;
        init => _customAllowlist = PolicyCollectionHelpers.NormalizeImmutable(value);
    }

    public CurfewConfig CurfewConfig
    {
        get => _curfewConfig;
        init => _curfewConfig = value ?? CurfewConfig.Default;
    }

    public WaqfaConfig WaqfaConfig
    {
        get => _waqfaConfig;
        init => _waqfaConfig = value ?? WaqfaConfig.Default;
    }

    public NetworkShieldConfig EffectiveNetworkShield => NetworkShield ?? NetworkShieldConfig.Default;

    public BrowserShieldConfig EffectiveBrowserShield => BrowserShield ?? BrowserShieldConfig.Default;

    public LocalDnsConfig EffectiveLocalDns => LocalDns ?? LocalDnsConfig.Default;

    public ProcessGuardConfig EffectiveProcessGuard => ProcessGuard ?? ProcessGuardConfig.Default;

    public AppFirewallConfig EffectiveAppFirewall => AppFirewall ?? AppFirewallConfig.Default;

    public IReadOnlyList<string> BlockedServiceIds
    {
        get => _blockedServiceIds;
        init => _blockedServiceIds = PolicyCollectionHelpers.NormalizeImmutable(value);
    }

    public bool Equals(DevicePolicyBundle? other) =>
        other is not null
        && DnsProtectionMode == other.DnsProtectionMode
        && FamilyDnsProvider == other.FamilyDnsProvider
        && PolicyCollectionHelpers.SequenceEquals(CustomBlocklist, other.CustomBlocklist, StringComparer.OrdinalIgnoreCase)
        && PolicyCollectionHelpers.SequenceEquals(CustomAllowlist, other.CustomAllowlist, StringComparer.OrdinalIgnoreCase)
        && BrowserIncognitoBlocked == other.BrowserIncognitoBlocked
        && SafeSearchEnforced == other.SafeSearchEnforced
        && YouTubeRestrictedLevel == other.YouTubeRestrictedLevel
        && Equals(CurfewConfig, other.CurfewConfig)
        && Equals(WaqfaConfig, other.WaqfaConfig)
        && TamperProtectionLevel == other.TamperProtectionLevel
        && Version == other.Version
        && UpdatedAtUtc == other.UpdatedAtUtc
        && Equals(NetworkShield, other.NetworkShield)
        && Equals(BrowserShield, other.BrowserShield)
        && Equals(LocalDns, other.LocalDns)
        && Equals(ProcessGuard, other.ProcessGuard)
        && Equals(AppFirewall, other.AppFirewall)
        && PolicyCollectionHelpers.SequenceEquals(BlockedServiceIds, other.BlockedServiceIds, StringComparer.OrdinalIgnoreCase);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(DnsProtectionMode);
        hash.Add(FamilyDnsProvider);
        PolicyCollectionHelpers.AddSequenceHash(ref hash, CustomBlocklist, StringComparer.OrdinalIgnoreCase);
        PolicyCollectionHelpers.AddSequenceHash(ref hash, CustomAllowlist, StringComparer.OrdinalIgnoreCase);
        hash.Add(BrowserIncognitoBlocked);
        hash.Add(SafeSearchEnforced);
        hash.Add(YouTubeRestrictedLevel);
        hash.Add(CurfewConfig);
        hash.Add(WaqfaConfig);
        hash.Add(TamperProtectionLevel);
        hash.Add(Version);
        hash.Add(UpdatedAtUtc);
        hash.Add(NetworkShield);
        hash.Add(BrowserShield);
        hash.Add(LocalDns);
        hash.Add(ProcessGuard);
        hash.Add(AppFirewall);
        PolicyCollectionHelpers.AddSequenceHash(ref hash, BlockedServiceIds, StringComparer.OrdinalIgnoreCase);
        return hash.ToHashCode();
    }

    public static DevicePolicyBundle Default => new(
        DnsProtectionMode: DnsProtectionMode.FamilyEnforced,
        FamilyDnsProvider: FamilyDnsProvider.CloudflareFamily,
        CustomBlocklist: ImmutableArray<string>.Empty,
        CustomAllowlist: ImmutableArray<string>.Empty,
        BrowserIncognitoBlocked: true,
        SafeSearchEnforced: true,
        YouTubeRestrictedLevel: YouTubeRestrictedLevel.Strict,
        CurfewConfig: CurfewConfig.Default,
        WaqfaConfig: WaqfaConfig.Default,
        TamperProtectionLevel: TamperProtectionLevel.Hardened,
        Version: 1,
        UpdatedAtUtc: DateTimeOffset.UtcNow,
        NetworkShield: NetworkShieldConfig.Default,
        BrowserShield: BrowserShieldConfig.Default,
        LocalDns: LocalDnsConfig.Default,
        ProcessGuard: ProcessGuardConfig.Default,
        AppFirewall: AppFirewallConfig.Default,
        BlockedServiceIds: ImmutableArray<string>.Empty
    );
}

internal static class PolicyCollectionHelpers
{
    public static ImmutableArray<string> NormalizeImmutable(IReadOnlyList<string>? source)
    {
        if (source is null || source.Count == 0)
        {
            return ImmutableArray<string>.Empty;
        }

        if (source is ImmutableArray<string> existing)
        {
            return existing.IsDefault ? ImmutableArray<string>.Empty : existing;
        }

        return source.ToImmutableArray();
    }

    public static bool SequenceEquals(IReadOnlyList<string> left, IReadOnlyList<string> right, StringComparer comparer)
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
            if (!comparer.Equals(left[i], right[i]))
            {
                return false;
            }
        }

        return true;
    }

    public static void AddSequenceHash(ref HashCode hash, IReadOnlyList<string> items, StringComparer comparer)
    {
        hash.Add(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            hash.Add(items[i], comparer);
        }
    }
}

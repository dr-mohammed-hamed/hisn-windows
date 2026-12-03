namespace Hisn.Core.Models;

public enum DnsProtectionMode
{
    Off = 0,
    FamilyEnforced = 1,
    Custom = 2
}

public enum FamilyDnsProvider
{
    CloudflareFamily = 0,
    ControlDFamily = 1,
    AdGuardFamily = 2,
    CleanBrowsingFamily = 3,
    Custom = 4
}

public sealed record DnsEndpointConfig(
    FamilyDnsProvider Provider,
    string DisplayName,
    IReadOnlyList<string> Ipv4Addresses,
    IReadOnlyList<string> Ipv6Addresses,
    string DohTemplateUri)
{
    public static DnsEndpointConfig CloudflareFamily => new(
        Provider: FamilyDnsProvider.CloudflareFamily,
        DisplayName: "Cloudflare Family (Malware + Adult Block)",
        Ipv4Addresses: ["1.1.1.3", "1.0.0.3"],
        Ipv6Addresses: ["2606:4700:4700::1113", "2606:4700:4700::1003"],
        DohTemplateUri: "https://family.cloudflare-dns.com/dns-query"
    );

    public static DnsEndpointConfig ControlDFamily => new(
        Provider: FamilyDnsProvider.ControlDFamily,
        DisplayName: "Control D Family Friendly",
        Ipv4Addresses: ["76.76.2.2", "76.76.10.2"],
        Ipv6Addresses: ["2606:1a40::2", "2606:1a40:1::2"],
        DohTemplateUri: "https://freedns.controld.com/family"
    );

    public static DnsEndpointConfig AdGuardFamily => new(
        Provider: FamilyDnsProvider.AdGuardFamily,
        DisplayName: "AdGuard Family Protection",
        Ipv4Addresses: ["94.140.14.15", "94.140.15.16"],
        Ipv6Addresses: ["2a10:50c0::bad1:ff", "2a10:50c0::bad2:ff"],
        DohTemplateUri: "https://dns-family.adguard.com/dns-query"
    );

    public static DnsEndpointConfig CleanBrowsingFamily => new(
        Provider: FamilyDnsProvider.CleanBrowsingFamily,
        DisplayName: "CleanBrowsing Family Filter",
        Ipv4Addresses: ["185.228.168.168", "185.228.169.168"],
        Ipv6Addresses: ["2a0d:2a00:1::", "2a0d:2a00:2::"],
        DohTemplateUri: "https://doh.cleanbrowsing.org/doh/family-filter/"
    );

    public static bool TryResolve(FamilyDnsProvider provider, out DnsEndpointConfig endpoint)
    {
        switch (provider)
        {
            case FamilyDnsProvider.CloudflareFamily:
                endpoint = CloudflareFamily;
                return true;
            case FamilyDnsProvider.ControlDFamily:
                endpoint = ControlDFamily;
                return true;
            case FamilyDnsProvider.AdGuardFamily:
                endpoint = AdGuardFamily;
                return true;
            case FamilyDnsProvider.CleanBrowsingFamily:
                endpoint = CleanBrowsingFamily;
                return true;
            default:
                endpoint = CloudflareFamily;
                return false;
        }
    }

    public static DnsEndpointConfig Resolve(FamilyDnsProvider provider) => provider switch
    {
        FamilyDnsProvider.CloudflareFamily => CloudflareFamily,
        FamilyDnsProvider.ControlDFamily => ControlDFamily,
        FamilyDnsProvider.AdGuardFamily => AdGuardFamily,
        FamilyDnsProvider.CleanBrowsingFamily => CleanBrowsingFamily,
        _ => CloudflareFamily
    };
}

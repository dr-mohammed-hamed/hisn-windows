namespace Hisn.Platform.Windows.Data;

public static class KnownVpnExtensions
{
    public static readonly IReadOnlyList<string> ChromiumIds =
    [
        "eppiocemhmnlbhjplcgkofciiegomcon", // Urban VPN
        "omghfjlpggmjjaagoclmmobgdodcjboh", // Browsec VPN
        "gkojfkhlekighikafcpjkiklfbnlmeio", // Hola VPN
        "bihmplhobchoageeokmgbdihknkjbknd", // Touch VPN
        "majdfhpaihoncoakbjgbdhglocklcgno", // VeePN
        "oofgbpoabipfcfjapgnbbjjaenockbdp", // SetupVPN
        "fdcgdnkidjaadafnichfpabhfomcebme", // ZenMate VPN
        "omdakjcmkglenbhjadbccaookpfjihpa", // TunnelBear VPN
        "jplgfhpmjnbigmhklmmbgecoobifkmpa", // Proton VPN Extension
        "hnmpcagpplmpfojmgmnngilcnanddlhb", // Windscribe Extension
        "fcfhplploccackoneaefokcmbjfbkenj", // 1clickVPN
        "padekgcemlokbadohgkifijomclgjgif"  // Proxy SwitchyOmega
    ];

    public static readonly IReadOnlyList<string> FirefoxIds =
    [
        "browsec@browsec.com",
        "extension@windscribe.com"
    ];

    public static bool IsFirefoxExtensionId(string id) =>
        !string.IsNullOrWhiteSpace(id) &&
        (id.Contains('@', StringComparison.Ordinal) ||
         (id.StartsWith('{') && id.EndsWith('}')));

    public static bool IsChromiumExtensionId(string id) =>
        !string.IsNullOrWhiteSpace(id) &&
        !IsFirefoxExtensionId(id);
}

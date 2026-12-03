namespace Hisn.Platform.Windows.Data;

public static class KnownBypassProcesses
{
    public static readonly IReadOnlyList<string> TorProcessNames =
    [
        "tor",
        "firefox-tor",
        "torbrowser"
    ];

    public static readonly IReadOnlyList<string> BypassToolProcessNames =
    [
        "psiphon3",
        "psiphon-tunnel-core",
        "ultrasurf",
        "lantern",
        "hotspotshield",
        "hsswd",
        "windscribe",
        "protonvpn",
        "warp-svc",
        "cloudflare warp",
        "betternet",
        "proxifier",
        "privoxy"
    ];
}

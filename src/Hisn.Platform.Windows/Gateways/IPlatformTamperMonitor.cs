namespace Hisn.Platform.Windows.Gateways;

[Flags]
public enum HealTrigger
{
    None = 0,
    BrowserPolicies = 1 << 0,
    WfpFilters = 1 << 1,
    NetworkAdapters = 1 << 2,
    ProcessGuard = 1 << 3,
    All = BrowserPolicies | WfpFilters | NetworkAdapters | ProcessGuard
}

public interface IPlatformTamperMonitor
{
    IDisposable Subscribe(Action<HealTrigger> onTrigger);
}

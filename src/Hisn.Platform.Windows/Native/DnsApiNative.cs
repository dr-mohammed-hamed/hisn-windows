using System.Runtime.InteropServices;

namespace Hisn.Platform.Windows.Native;

internal static partial class DnsApiNative
{
    [LibraryImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DnsFlushResolverCache();
}

using System.Reflection;
using System.Runtime.InteropServices;
using Hisn.Core.Models;
using Hisn.UI.Views;
using Xunit;

namespace Hisn.Architecture.Tests;

public class BoundaryGuardrailTests
{
    [Fact]
    public void HisnCore_MustHaveZeroReferencesToWindows_UI_OrData()
    {
        var coreAssembly = typeof(DevicePolicyBundle).Assembly;
        var referencedAssemblies = coreAssembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();

        Assert.DoesNotContain(referencedAssemblies, name => name.Contains("Windows", StringComparison.OrdinalIgnoreCase) && !name.Equals("System.Private.CoreLib", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedAssemblies, name => name.Contains("Sqlite", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedAssemblies, name => name.Contains("Wpf", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedAssemblies, name => name.Contains("PresentationFramework", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedAssemblies, name => name.Contains("Platform", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedAssemblies, name => name.Contains("UI", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void HisnUI_MustNotReferencePlatformWindows_Service_Watchdog_Cloud_OrData()
    {
        var uiAssembly = typeof(MainWindow).Assembly;
        var referencedAssemblies = uiAssembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();

        Assert.DoesNotContain(referencedAssemblies, name => name.Equals("Hisn.Platform.Windows", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedAssemblies, name => name.Equals("Hisn.Data", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedAssemblies, name => name.Equals("Hisn.Service", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedAssemblies, name => name.Equals("Hisn.Watchdog", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedAssemblies, name => name.Equals("Hisn.Cloud", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedAssemblies, name => name.Contains("CsWin32", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedAssemblies, name => name.Equals("Microsoft.Win32.Registry", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CsWin32_AndDirectOsApis_MustOnlyBeUsedInPlatformWindows()
    {
        var assembliesToCheck = new[]
        {
            typeof(DevicePolicyBundle).Assembly, // Core
            typeof(Hisn.Ipc.Dtos.ProtectionSnapshotDto).Assembly, // Ipc
            typeof(Hisn.Data.Database.SqliteConnectionFactory).Assembly, // Data
            typeof(Hisn.Cloud.Models.OtaManifestDto).Assembly, // Cloud
            typeof(MainWindow).Assembly, // UI
            typeof(Hisn.Service.Program).Assembly, // Service
            typeof(Hisn.Watchdog.Program).Assembly // Watchdog
        };

        var forbiddenAssemblyPrefixes = new[]
        {
            "Microsoft.Windows.CsWin32",
            "Microsoft.Win32.Registry",
            "System.ServiceProcess.ServiceController",
            "System.IO.Pipes.AccessControl"
        };

        foreach (var assembly in assembliesToCheck)
        {
            var referenced = assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToList();
            foreach (var prefix in forbiddenAssemblyPrefixes)
            {
                Assert.DoesNotContain(referenced, name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            }

            foreach (var type in assembly.GetTypes())
            {
                Assert.False(
                    type.Namespace?.StartsWith("Windows.Win32", StringComparison.Ordinal) ?? false,
                    $"Type '{type.FullName}' in '{assembly.GetName().Name}' violates Safe Gateway Exclusivity.");

                const BindingFlags allMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
                foreach (var method in type.GetMethods(allMembers))
                {
                    var hasPInvoke = method.GetCustomAttributes(inherit: false)
                        .Any(attr => attr is DllImportAttribute || attr.GetType().FullName == "System.Runtime.InteropServices.LibraryImportAttribute");
                    Assert.False(
                        hasPInvoke,
                        $"Method '{type.FullName}.{method.Name}' in '{assembly.GetName().Name}' uses P/Invoke outside Hisn.Platform.Windows.");
                }
            }
        }
    }

    [Fact]
    public void HisnCore_PolicyModels_MustRemainImmutable()
    {
        var coreAssembly = typeof(DevicePolicyBundle).Assembly;
        var modelTypes = coreAssembly.GetTypes()
            .Where(t => t.Namespace == typeof(DevicePolicyBundle).Namespace && t.IsClass && !t.IsAbstract);

        foreach (var modelType in modelTypes)
        {
            foreach (var prop in modelType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (prop.SetMethod is not null)
                {
                    var isInitOnly = prop.SetMethod.ReturnParameter
                        .GetRequiredCustomModifiers()
                        .Any(m => m.FullName == "System.Runtime.CompilerServices.IsExternalInit");
                    Assert.True(isInitOnly, $"Property '{modelType.Name}.{prop.Name}' must be init-only.");
                }
            }
        }
    }

    [Fact]
    public void HisnWatchdog_MustGateStubBypassBehindDebugDirective()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Hisn.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var watchdogProgramPath = Path.Combine(dir.FullName, "src", "Hisn.Watchdog", "Program.cs");
        Assert.True(File.Exists(watchdogProgramPath), $"Missing {watchdogProgramPath}");

        var source = File.ReadAllText(watchdogProgramPath);
        var debugIndex = source.IndexOf("#if DEBUG", StringComparison.Ordinal);
        var stubIndex = source.IndexOf("HISN_USE_STUBS", StringComparison.Ordinal);
        var endifIndex = source.IndexOf("#endif", StringComparison.Ordinal);

        Assert.True(debugIndex >= 0, "Hisn.Watchdog/Program.cs must wrap HISN_USE_STUBS in #if DEBUG.");
        Assert.True(stubIndex > debugIndex, "HISN_USE_STUBS must appear inside #if DEBUG.");
        Assert.True(endifIndex > stubIndex, "#endif must close the #if DEBUG block after HISN_USE_STUBS.");
    }
}

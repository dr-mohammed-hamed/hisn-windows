using System.Globalization;
using Hisn.Core.Contracts;
using Hisn.Core.Engine;
using Hisn.Data.Database;
using Hisn.Data.Migrations;
using Hisn.Data.Repositories;
using Hisn.Ipc.Constants;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Implementations;
using Hisn.Service.Dns;
using Hisn.Service.HostedServices;
using Hisn.Service.Services;
using Hisn.Service.Shields;
using Hisn.Service.Strategies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace Hisn.Service;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.FromLogContext()
            .WriteTo.File(
                path: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Hisn", "logs", "service-.log"),
                formatProvider: CultureInfo.InvariantCulture,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14)
            .CreateLogger();

        try
        {
            var isTeardown = args.Any(a => string.Equals(a, "--teardown", StringComparison.OrdinalIgnoreCase));
            var isDryRun = args.Any(a => string.Equals(a, "--dry-run", StringComparison.OrdinalIgnoreCase));

            var host = Host.CreateDefaultBuilder(args)
                .UseWindowsService(options =>
                {
                    options.ServiceName = IpcConstants.ProtectionServiceName;
                })
                .UseSerilog()
                .ConfigureServices(services =>
                {
                    // Data Persistence (SQLite WAL)
                    services.AddSingleton<SqliteConnectionFactory>();
                    services.AddSingleton<ISchemaMigrator, SqliteSchemaMigrator>();
                    services.AddSingleton<IPolicyRepository, SqlitePolicyRepository>();
                    services.AddSingleton<IDiagnosticRepository, SqliteDiagnosticRepository>();

                    // Windows Platform Safe Gateways
                    var useStubs = string.Equals(
                        Environment.GetEnvironmentVariable("HISN_USE_STUBS"),
                        "true",
                        StringComparison.OrdinalIgnoreCase);

                    if (useStubs)
                    {
                        services.AddSingleton<ISafeWfpGateway, StubWfpGateway>();
                        services.AddSingleton<ISafeNetworkGateway, StubNetworkGateway>();
                        services.AddSingleton<ISafeBrowserPolicyGateway, StubBrowserPolicyGateway>();
                        services.AddSingleton<ISafeSystemAclGateway, StubSystemAclGateway>();
                        services.AddSingleton<IPlatformTamperMonitor, StubPlatformTamperMonitor>();
                        services.AddSingleton<ISafeIpcPipeFactory, StubIpcPipeFactory>();
                        services.AddSingleton<ISafeServiceControlGateway, StubServiceControlGateway>();
                        services.AddSingleton<ISafeProcessGuardGateway, StubProcessGuardGateway>();
                        services.AddSingleton<ISafeAppFirewallWfpGateway, StubAppFirewallWfpGateway>();
                        services.AddSingleton<ISafeAppSignatureVerifier, StubAppSignatureVerifier>();
                        services.AddSingleton<ISafeInstalledAppsDiscoveryGateway, StubInstalledAppsDiscoveryGateway>();
                    }
                    else
                    {
                        services.AddSingleton<ISafeWfpGateway, WindowsWfpGateway>();
                        services.AddSingleton<ISafeNetworkGateway, WindowsNetworkGateway>();
                        services.AddSingleton<ISafeBrowserPolicyGateway, WindowsBrowserPolicyGateway>();
                        services.AddSingleton<ISafeSystemAclGateway, WindowsSystemAclGateway>();
                        services.AddSingleton<IPlatformTamperMonitor, WindowsPlatformTamperMonitor>();
                        services.AddSingleton<ISafeIpcPipeFactory, WindowsIpcPipeFactory>();
                        services.AddSingleton<ISafeServiceControlGateway, WindowsServiceControlGateway>();
                        services.AddSingleton<ISafeProcessGuardGateway, WindowsProcessGuardGateway>();
                        services.AddSingleton<ISafeAppFirewallWfpGateway, WindowsAppFirewallWfpGateway>();
                        services.AddSingleton<ISafeAppSignatureVerifier, WindowsAppSignatureVerifier>();
                        services.AddSingleton<ISafeInstalledAppsDiscoveryGateway, WindowsInstalledAppsDiscoveryGateway>();
                    }

                    services.AddSingleton<IWindowsTeardownManager, SafeWindowsTeardownManager>();
                    services.AddSingleton<IOsEnvironmentAuditor, WindowsEnvironmentAuditor>();

                    // Core Domain & Protection Engine Services
                    services.AddSingleton<ITrustedTimeProvider, TrustedTimeProvider>();
                    services.AddSingleton<IGuardianAuthRepository, SqliteGuardianAuthRepository>();
                    services.AddSingleton<IProtectionTransitionGuard, DefaultProtectionTransitionGuard>();
                    services.AddSingleton<IBlackBoxRecorder, DefaultBlackBoxRecorder>();
                    services.AddSingleton<UpstreamDnsForwarder>();
                    services.AddSingleton<LocalDnsProxyServer>();
                    services.AddSingleton<IDnsProtectionStrategy, SystemAdapterDnsEngine>();
                    services.AddSingleton<IProtectionShield, DnsProtectionShield>();
                    services.AddSingleton<ProcessGuardShield>();
                    services.AddSingleton<IProtectionShield>(sp => sp.GetRequiredService<ProcessGuardShield>());
                    services.AddSingleton<AppFirewallShield>();
                    services.AddSingleton<IProtectionShield>(sp => sp.GetRequiredService<AppFirewallShield>());
                    services.AddSingleton<ProtectionEngine>();
                    services.AddSingleton<GuardianLockService>();
                    services.AddSingleton<DiagnosticsBundleExporter>();

                    if (!isTeardown)
                    {
                        // Hosted Background Services
                        services.AddHostedService<ProtectionOrchestratorService>();
                        services.AddHostedService<ProtectionSelfHealService>();
                        services.AddHostedService<NamedPipeServerHost>();
                        services.AddHostedService<WatchdogPeerMonitorService>();
                    }
                })
                .Build();

            if (isTeardown)
            {
                var teardown = host.Services.GetRequiredService<IWindowsTeardownManager>();
                if (isDryRun)
                {
                    Console.WriteLine($"Hisn Teardown Ready: {teardown.GetType().Name}");
                    return 0;
                }

                var results = await teardown.ExecuteFullTeardownAsync().ConfigureAwait(false);
                var clean = await teardown.VerifyCleanStateAsync().ConfigureAwait(false);
                var allSucceeded = results.All(r => r.Success) && clean;
                Log.Information("CLI teardown completed. AllSucceeded={AllSucceeded}, CleanState={Clean}", results.All(r => r.Success), clean);
                return allSucceeded ? 0 : 1;
            }

            // Ensure SQLite schema is migrated before any BackgroundService starts
            await host.Services.GetRequiredService<ISchemaMigrator>().MigrateAsync().ConfigureAwait(false);

            // Lock data directory ACLs to SYSTEM + Administrators BEFORE resolving IProtectionTransitionGuard (hmac.key)
            var dbPath = host.Services.GetRequiredService<SqliteConnectionFactory>().DatabasePath;
            var dataDir = Path.GetDirectoryName(dbPath);
            if (!string.IsNullOrWhiteSpace(dataDir))
            {
                var aclGateway = host.Services.GetRequiredService<ISafeSystemAclGateway>();
                var aclResult = await aclGateway.LockDirectoryPermissionsAsync(dataDir).ConfigureAwait(false);
                if (!aclResult.Success)
                {
                    Log.Warning("Failed to lock data directory ACLs on '{DataDir}': {Error}", dataDir, aclResult.ErrorMessage);
                }
            }

            _ = host.Services.GetRequiredService<IProtectionTransitionGuard>();

            await host.RunAsync().ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Hisn Protection Service terminated unexpectedly.");
            return 1;
        }
        finally
        {
            await Log.CloseAndFlushAsync().ConfigureAwait(false);
        }
    }
}

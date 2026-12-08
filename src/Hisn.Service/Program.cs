using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Hisn.Cloud.Contracts;
using Hisn.Cloud.Services;
using Hisn.Core.Contracts;
using Hisn.Core.Engine;
using Hisn.Data.Database;
using Hisn.Data.Migrations;
using Hisn.Data.Repositories;
using Hisn.Ipc.Constants;
using Hisn.Ipc.Dtos;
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
            var isPrepareUninstall = args.Any(a => string.Equals(a, "--prepare-uninstall", StringComparison.OrdinalIgnoreCase));
            var isApplyUpdate = args.Any(a => string.Equals(a, "--apply-update", StringComparison.OrdinalIgnoreCase));
            var isInstallUpdate = args.Any(a => string.Equals(a, "--install-update", StringComparison.OrdinalIgnoreCase));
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
#if DEBUG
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
                        services.AddSingleton<ISafeAppIconExtractorGateway, StubAppIconExtractorGateway>();
                        services.AddSingleton<ISafeUpdateApplierGateway, StubUpdateApplierGateway>();
                        services.AddSingleton<ISafeLockStateAnchorGateway, StubLockStateAnchorGateway>();
                        services.AddSingleton<ISafeCaptivePortalDetector, StubCaptivePortalDetector>();
                    }
                    else
#endif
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
                        services.AddSingleton<ISafeAppIconExtractorGateway, WindowsAppIconExtractorGateway>();
                        services.AddSingleton<ISafeUpdateApplierGateway, WindowsUpdateApplierGateway>();
                        services.AddSingleton<ISafeLockStateAnchorGateway, WindowsLockStateAnchorGateway>();
                        services.AddSingleton<ISafeCaptivePortalDetector, WindowsCaptivePortalDetector>();
                    }

                    services.AddSingleton<IWindowsTeardownManager>(sp => new SafeWindowsTeardownManager(
                        sp.GetRequiredService<ISafeWfpGateway>(),
                        sp.GetRequiredService<ISafeNetworkGateway>(),
                        sp.GetRequiredService<ISafeBrowserPolicyGateway>(),
                        sp.GetRequiredService<ISafeAppFirewallWfpGateway>(),
                        sp.GetRequiredService<ISafeSystemAclGateway>(),
                        AppContext.BaseDirectory,
                        Path.GetDirectoryName(sp.GetRequiredService<SqliteConnectionFactory>().DatabasePath),
                        sp.GetRequiredService<ISafeLockStateAnchorGateway>()));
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

                    // Self-Update & OTA Services
                    services.AddSingleton(_ => new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
                    services.AddSingleton<IOtaUpdater>(_ =>
                    {
                        var manifestUrl = Environment.GetEnvironmentVariable("HISN_OTA_MANIFEST_URL");
                        if (string.IsNullOrWhiteSpace(manifestUrl))
                        {
                            manifestUrl = CloudflareR2OtaUpdater.DefaultManifestUrl;
                        }

                        var otaHttpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                        return new CloudflareR2OtaUpdater(otaHttpClient, manifestUrl);
                    });
                    services.AddSingleton<ISignedUpdateVerifier, SignedUpdateVerifier>();
                    services.AddSingleton<SelfUpdateOrchestrator>();
                    services.AddSingleton<AtomicUpdateApplier>();

                    if (!isTeardown && !isPrepareUninstall && !isApplyUpdate && !isInstallUpdate)
                    {
                        // Hosted Background Services
                        services.AddHostedService<ProtectionOrchestratorService>();
                        services.AddSingleton<ProtectionSelfHealService>();
                        services.AddHostedService(sp => sp.GetRequiredService<ProtectionSelfHealService>());
                        services.AddHostedService<NamedPipeServerHost>();
                        services.AddSingleton<WatchdogPeerMonitorService>();
                        services.AddHostedService<WatchdogPeerMonitorService>(sp => sp.GetRequiredService<WatchdogPeerMonitorService>());
                        services.AddHostedService<CurfewScheduleHostedService>();
                        services.AddHostedService<OtaUpdateBackgroundService>();
                    }
                })
                .Build();

            if (isApplyUpdate)
            {
                if (!AtomicUpdateApplier.TryParseArgs(args, out var applierOptions) || applierOptions is null)
                {
                    await Console.Error.WriteLineAsync(
                        "Invalid --apply-update arguments. Expected: --apply-update --staging <dir> --target <dir> --backup <dir> --prev-version <v> --target-version <v>").ConfigureAwait(false);
                    return 1;
                }

                var applier = host.Services.GetRequiredService<AtomicUpdateApplier>();
                return await applier.RunAsync(applierOptions).ConfigureAwait(false);
            }

            if (isInstallUpdate)
            {
                if (!TryGetOptionValue(args, "--install-update", out var packagePath) || string.IsNullOrWhiteSpace(packagePath))
                {
                    await Console.Error.WriteLineAsync("Missing package path. Usage: --install-update <path-to-package.hisnup>").ConfigureAwait(false);
                    return 1;
                }

                var fullPackagePath = Path.GetFullPath(packagePath);
                if (!File.Exists(fullPackagePath))
                {
                    await Console.Error.WriteLineAsync($"Update package file not found: '{fullPackagePath}'.").ConfigureAwait(false);
                    return 1;
                }

                var updateResult = await TryApplyLocalUpdateViaPipeAsync(fullPackagePath).ConfigureAwait(false);
                if (updateResult is null)
                {
                    await Console.Error.WriteLineAsync("Failed to communicate with running HisnProtectionService via Named Pipe.").ConfigureAwait(false);
                    return 1;
                }

                if (!updateResult.Success)
                {
                    await Console.Error.WriteLineAsync($"Update rejected: {updateResult.Message}").ConfigureAwait(false);
                    return 1;
                }

                Console.WriteLine(updateResult.Message ?? $"Update to {updateResult.TargetVersion} initiated.");
                return 0;
            }

            if (isPrepareUninstall)
            {
                var teardown = host.Services.GetRequiredService<IWindowsTeardownManager>();
                if (isDryRun)
                {
                    Console.WriteLine($"Hisn Prepare-Uninstall Ready: {teardown.GetType().Name}");
                    return 0;
                }

                var forceDevTeardown = false;
#if DEBUG
                forceDevTeardown = args.Contains("--force-dev-teardown", StringComparer.OrdinalIgnoreCase);
#endif
                if (!forceDevTeardown)
                {
                    var pipeResult = await TryPrepareUninstallViaPipeAsync().ConfigureAwait(false);
                    if (pipeResult is not null)
                    {
                        if (!pipeResult.Success)
                        {
                            var hours = pipeResult.RemainingSeconds / 3600;
                            var minutes = (pipeResult.RemainingSeconds % 3600) / 60;
                            await Console.Error.WriteLineAsync(
                                $"Prepare-uninstall denied ({pipeResult.Status}). Remaining wait: {hours}h {minutes}m ({pipeResult.RemainingSeconds}s). {pipeResult.ErrorMessage}").ConfigureAwait(false);
                            Log.Warning("CLI prepare-uninstall denied via IPC. Status={Status}, RemainingSeconds={RemainingSeconds}", pipeResult.Status, pipeResult.RemainingSeconds);
                            return 2;
                        }

                        Log.Information("CLI prepare-uninstall completed via running LocalSystem service.");
                        return 0;
                    }
                }

                await host.Services.GetRequiredService<ISchemaMigrator>().MigrateAsync().ConfigureAwait(false);
                if (!forceDevTeardown)
                {
                    var guardianLock = host.Services.GetRequiredService<GuardianLockService>();
                    var auth = await guardianLock.VerifyUninstallAuthorizationAsync().ConfigureAwait(false);
                    if (!auth.Success)
                    {
                        var hours = auth.RemainingSeconds / 3600;
                        var minutes = (auth.RemainingSeconds % 3600) / 60;
                        await Console.Error.WriteLineAsync(
                            $"Prepare-uninstall denied ({auth.Status}). Remaining wait: {hours}h {minutes}m ({auth.RemainingSeconds}s). {auth.ErrorMessage}").ConfigureAwait(false);
                        Log.Warning("CLI prepare-uninstall denied. Status={Status}, RemainingSeconds={RemainingSeconds}", auth.Status, auth.RemainingSeconds);
                        return 2;
                    }
                }

                var aclResults = await teardown.ExecuteAclTeardownAsync().ConfigureAwait(false);
                var aclSucceeded = aclResults.All(r => r.Success);
                var watchdogStopped = true;
                if (aclSucceeded)
                {
                    var serviceControl = host.Services.GetRequiredService<ISafeServiceControlGateway>();
                    watchdogStopped = await serviceControl.StopServiceAsync(
                        IpcConstants.WatchdogServiceName,
                        TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                }

                Log.Information(
                    "CLI prepare-uninstall completed locally. AllSucceeded={AllSucceeded}, WatchdogStopped={WatchdogStopped}",
                    aclSucceeded,
                    watchdogStopped);
                return aclSucceeded && watchdogStopped ? 0 : 1;
            }

            if (isTeardown)
            {
                var teardown = host.Services.GetRequiredService<IWindowsTeardownManager>();
                if (isDryRun)
                {
                    Console.WriteLine($"Hisn Teardown Ready: {teardown.GetType().Name}");
                    return 0;
                }

                await host.Services.GetRequiredService<ISchemaMigrator>().MigrateAsync().ConfigureAwait(false);

                var authorized = false;
#if DEBUG
                if (args.Contains("--force-dev-teardown", StringComparer.OrdinalIgnoreCase))
                {
                    authorized = true;
                }
#endif
                GuardianLockService? guardianLock = null;
                if (!authorized)
                {
                    guardianLock = host.Services.GetRequiredService<GuardianLockService>();
                    var auth = await guardianLock.VerifyUninstallAuthorizationAsync().ConfigureAwait(false);
                    if (!auth.Success)
                    {
                        var hours = auth.RemainingSeconds / 3600;
                        var minutes = (auth.RemainingSeconds % 3600) / 60;
                        await Console.Error.WriteLineAsync(
                            $"Teardown denied ({auth.Status}). Remaining wait: {hours}h {minutes}m ({auth.RemainingSeconds}s). {auth.ErrorMessage}").ConfigureAwait(false);
                        Log.Warning("CLI teardown denied. Status={Status}, RemainingSeconds={RemainingSeconds}", auth.Status, auth.RemainingSeconds);
                        return 2;
                    }
                }

                var results = await teardown.ExecuteFullTeardownAsync().ConfigureAwait(false);
                var clean = await teardown.VerifyCleanStateAsync().ConfigureAwait(false);
                var allSucceeded = results.All(r => r.Success) && clean;

                if (allSucceeded && !authorized && guardianLock is not null)
                {
                    var claim = await guardianLock.TryClaimUninstallAuthorizationAsync().ConfigureAwait(false);
                    if (!claim.Success)
                    {
                        Log.Warning("CLI teardown succeeded but final authorization claim failed. Status={Status}", claim.Status);
                        allSucceeded = false;
                    }
                }

                Log.Information("CLI teardown completed. AllSucceeded={AllSucceeded}, CleanState={Clean}", results.All(r => r.Success), clean);
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                await Log.CloseAndFlushAsync().ConfigureAwait(false);
                return allSucceeded ? 0 : 1;
            }

            // Ensure SQLite schema is migrated before any BackgroundService starts
            await host.Services.GetRequiredService<ISchemaMigrator>().MigrateAsync().ConfigureAwait(false);

            if (!Environment.UserInteractive)
            {
                var aclGateway = host.Services.GetRequiredService<ISafeSystemAclGateway>();

                // Lock data directory ACLs to SYSTEM-only BEFORE resolving IProtectionTransitionGuard (hmac.key)
                var dbPath = host.Services.GetRequiredService<SqliteConnectionFactory>().DatabasePath;
                var dataDir = Path.GetDirectoryName(dbPath);
                if (!string.IsNullOrWhiteSpace(dataDir))
                {
                    var aclResult = await aclGateway.LockDirectoryPermissionsAsync(dataDir).ConfigureAwait(false);
                    if (!aclResult.Success)
                    {
                        Log.Warning("Failed to lock data directory ACLs on '{DataDir}': {Error}", dataDir, aclResult.ErrorMessage);
                    }
                }

                string[] serviceNames = [IpcConstants.ProtectionServiceName, IpcConstants.WatchdogServiceName];

                foreach (var svc in serviceNames)
                {
                    var svcAcl = await aclGateway.LockServiceSecurityDescriptorAsync(svc).ConfigureAwait(false);
                    if (!svcAcl.Success)
                    {
                        Log.Warning("Failed to lock Service ACL for '{Service}': {Error}", svc, svcAcl.ErrorMessage);
                    }
                }

                var installDirAcl = await aclGateway.LockInstallDirectoryAsync(AppContext.BaseDirectory).ConfigureAwait(false);
                if (!installDirAcl.Success)
                {
                    Log.Warning("Failed to lock install directory ACL: {Error}", installDirAcl.ErrorMessage);
                }

                var safeBootResult = await aclGateway.RegisterSafeBootServicesAsync(serviceNames).ConfigureAwait(false);
                if (!safeBootResult.Success)
                {
                    Log.Warning("Failed to register SafeBoot entries: {Error}", safeBootResult.ErrorMessage);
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

    private static readonly JsonSerializerOptions PipeJsonOptions = new() { PropertyNameCaseInsensitive = true };

    private static async Task<UnlockTokenResultDto?> TryPrepareUninstallViaPipeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", IpcConstants.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(IpcConstants.ConnectTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);

            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: true);

            var envelope = IpcEnvelope.Create<object?>(IpcConstants.CommandPrepareUninstall, null);
            await writer.WriteLineAsync(JsonSerializer.Serialize(envelope, PipeJsonOptions).AsMemory(), cancellationToken).ConfigureAwait(false);

            var responseLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            responseLine = responseLine?.TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(responseLine))
            {
                return null;
            }

            var response = JsonSerializer.Deserialize<IpcResponse<UnlockTokenResultDto>>(responseLine, PipeJsonOptions);

            if (response is null)
            {
                return null;
            }

            return response.Data ?? new UnlockTokenResultDto(response.Success, response.Success ? "Verified" : "PipeError", response.ErrorMessage, null, 0);
        }
        catch (TimeoutException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static bool TryGetOptionValue(string[] args, string optionName, out string? value)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], optionName, StringComparison.OrdinalIgnoreCase))
            {
                value = args[i + 1];
                return true;
            }
        }

        value = null;
        return false;
    }

    private static async Task<UpdateActionResultDto?> TryApplyLocalUpdateViaPipeAsync(
        string packagePath,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", IpcConstants.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(IpcConstants.ConnectTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);

            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: true);

            var envelope = IpcEnvelope.Create(IpcConstants.CommandApplyLocalUpdate, new ApplyLocalUpdateRequestDto(packagePath));
            await writer.WriteLineAsync(JsonSerializer.Serialize(envelope, PipeJsonOptions).AsMemory(), cancellationToken).ConfigureAwait(false);

            var responseLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            responseLine = responseLine?.TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(responseLine))
            {
                return null;
            }

            var response = JsonSerializer.Deserialize<IpcResponse<UpdateActionResultDto>>(responseLine, PipeJsonOptions);
            if (response is null)
            {
                return null;
            }

            return response.Data ?? new UpdateActionResultDto(response.Success, response.ErrorMessage, null, false);
        }
        catch (TimeoutException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}

using System.Globalization;
using Hisn.Ipc.Constants;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Implementations;
using Hisn.Watchdog.HostedServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace Hisn.Watchdog;

public static class Program
{
    public static async Task Main(string[] args)
    {
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.FromLogContext()
            .WriteTo.File(
                path: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Hisn", "logs", "watchdog-.log"),
                formatProvider: CultureInfo.InvariantCulture,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14)
            .CreateLogger();

        try
        {
            var host = Host.CreateDefaultBuilder(args)
                .UseWindowsService(options =>
                {
                    options.ServiceName = IpcConstants.WatchdogServiceName;
                })
                .UseSerilog()
                .ConfigureServices(services =>
                {
#if DEBUG
                    var useStubs = string.Equals(
                        Environment.GetEnvironmentVariable("HISN_USE_STUBS"),
                        "true",
                        StringComparison.OrdinalIgnoreCase);

                    if (useStubs)
                    {
                        services.AddSingleton<ISafeServiceControlGateway, StubServiceControlGateway>();
                    }
                    else
#endif
                    {
                        services.AddSingleton<ISafeServiceControlGateway, WindowsServiceControlGateway>();
                    }

                    services.AddHostedService<WatchdogMonitoringService>();
                })
                .Build();

            await host.RunAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Hisn Watchdog Service terminated unexpectedly.");
        }
        finally
        {
            await Log.CloseAndFlushAsync().ConfigureAwait(false);
        }
    }
}

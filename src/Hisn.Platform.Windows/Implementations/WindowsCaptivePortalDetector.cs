using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Hisn.Platform.Windows.Gateways;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hisn.Platform.Windows.Implementations;

public sealed class WindowsCaptivePortalDetector : ISafeCaptivePortalDetector, IDisposable
{
    private const string NcsiConnectTestUrl = "http://www.msftconnecttest.com/connecttest.txt";
    private const string ExpectedNcsiResponse = "Microsoft Connect Test";

    private readonly HttpClient _httpClient;
    private readonly ILogger<WindowsCaptivePortalDetector> _logger;

    public WindowsCaptivePortalDetector(ILogger<WindowsCaptivePortalDetector>? logger = null)
    {
        _logger = logger ?? NullLogger<WindowsCaptivePortalDetector>.Instance;
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false
        };
        _httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(3)
        };
    }

    public async Task<CaptivePortalState> DetectAsync(CancellationToken cancellationToken = default)
    {
        var gatewayIp = GetActiveDefaultIpv4Gateway();
        if (string.IsNullOrWhiteSpace(gatewayIp))
        {
            return new CaptivePortalState(false, null);
        }

        try
        {
            using var response = await _httpClient.GetAsync(
                NcsiConnectTestUrl,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                return new CaptivePortalState(true, gatewayIp);
            }

            if (response.StatusCode == HttpStatusCode.OK)
            {
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var reader = new StreamReader(stream);
                var buffer = new char[64];
                var read = await reader.ReadBlockAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                var body = new string(buffer, 0, read).Trim();
                if (read == buffer.Length || !string.Equals(body, ExpectedNcsiResponse, StringComparison.Ordinal))
                {
                    return new CaptivePortalState(true, gatewayIp);
                }

                return new CaptivePortalState(false, gatewayIp);
            }

            return new CaptivePortalState(false, gatewayIp);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogDebug(ex, "Captive portal NCSI probe did not complete.");
            return new CaptivePortalState(false, gatewayIp);
        }
    }

    internal static string? GetActiveDefaultIpv4Gateway()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                var props = nic.GetIPProperties();
                foreach (var gw in props.GatewayAddresses)
                {
                    if (gw.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.Any.Equals(gw.Address) &&
                        !IPAddress.Loopback.Equals(gw.Address))
                    {
                        return gw.Address.ToString();
                    }
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Ignore transient interface enumeration failures
        }

        return null;
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}

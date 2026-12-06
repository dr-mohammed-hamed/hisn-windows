using System.Buffers.Binary;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Hisn.Core.Contracts;
using Microsoft.Extensions.Logging;

namespace Hisn.Service.Services;

public sealed class TrustedTimeProvider : ITrustedTimeProvider, IDisposable
{
    private static readonly HttpRequestOptionsKey<IReadOnlyList<string>> FallbackIpsOptionKey = new("HisnTimeFallbackIps");

    private sealed record TimeEndpoint(Uri Uri, IReadOnlyList<string> FallbackIps);

    private static readonly TimeEndpoint[] TimeEndpoints =
    [
        new(
            new Uri("https://family.cloudflare-dns.com", UriKind.Absolute),
            ["1.1.1.3", "1.0.0.3", "2606:4700:4700::1113", "2606:4700:4700::1003"]),
        new(
            new Uri("https://www.cloudflare.com", UriKind.Absolute),
            ["104.16.132.229", "104.16.133.229"]),
        new(
            new Uri("https://www.microsoft.com", UriKind.Absolute),
            [])
    ];

    private static readonly string[] SntpHosts =
    [
        "time.cloudflare.com",
        "time.windows.com",
        "pool.ntp.org"
    ];

    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MaxAllowedClockSkew = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMilliseconds(2500);
    private static readonly TimeSpan SntpTimeout = TimeSpan.FromMilliseconds(2000);
    private const ulong NtpEpochOffsetSeconds = 2_208_988_800UL;

    private sealed record TimeAnchor(DateTimeOffset NetworkUtc, long TickCount64);

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ILogger<TrustedTimeProvider>? _logger;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private TimeAnchor? _anchor;

    public bool HasVerifiedNetworkTime => Volatile.Read(ref _anchor) is not null;

    public DateTimeOffset? LastVerifiedNetworkUtc => Volatile.Read(ref _anchor)?.NetworkUtc;

    public TrustedTimeProvider(ILogger<TrustedTimeProvider>? logger = null, HttpClient? httpClient = null)
    {
        _logger = logger;
        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                ConnectTimeout = RequestTimeout,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectCallback = ConnectWithDirectIpFallbackAsync
            };
            _httpClient = new HttpClient(handler)
            {
                Timeout = RequestTimeout
            };
            _ownsHttpClient = true;
        }
    }

    public async Task<DateTimeOffset> GetCurrentTimeUtcAsync(CancellationToken cancellationToken = default)
    {
        if (TryGetCachedNetworkTime(out var cachedTime))
        {
            return cachedTime;
        }

        await _refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (TryGetCachedNetworkTime(out cachedTime))
            {
                return cachedTime;
            }

            foreach (var endpoint in TimeEndpoints)
            {
                try
                {
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeoutCts.CancelAfter(RequestTimeout);

                    using var request = new HttpRequestMessage(HttpMethod.Head, endpoint.Uri);
                    if (endpoint.FallbackIps.Count > 0)
                    {
                        request.Options.Set(FallbackIpsOptionKey, endpoint.FallbackIps);
                    }
                    using var response = await _httpClient.SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead,
                        timeoutCts.Token).ConfigureAwait(false);

                    if (response.Headers.Date is { } serverDate)
                    {
                        var networkUtc = serverDate.ToUniversalTime();
                        Volatile.Write(ref _anchor, new TimeAnchor(networkUtc, Environment.TickCount64));
                        return networkUtc;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger?.LogDebug(ex, "Trusted time probe failed for {Endpoint}.", endpoint);
                }
            }

            var sntpUtc = await TryQuerySntpAsync(cancellationToken).ConfigureAwait(false);
            if (sntpUtc is { } verifiedSntpUtc)
            {
                Volatile.Write(ref _anchor, new TimeAnchor(verifiedSntpUtc, Environment.TickCount64));
                return verifiedSntpUtc;
            }

            if (Volatile.Read(ref _anchor) is { } priorAnchor)
            {
                var elapsedMs = Math.Max(0L, Environment.TickCount64 - priorAnchor.TickCount64);
                _logger?.LogWarning("TrustedTimeProvider could not refresh HTTPS time; advancing monotonically from prior network anchor.");
                return priorAnchor.NetworkUtc.AddMilliseconds(elapsedMs);
            }

            _logger?.LogWarning("TrustedTimeProvider could not reach HTTPS time endpoints and has no prior anchor; falling back to local UTC clock.");
            return DateTimeOffset.UtcNow;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task<bool> VerifyClockIntegrityAsync(CancellationToken cancellationToken = default)
    {
        var trustedUtc = await GetCurrentTimeUtcAsync(cancellationToken).ConfigureAwait(false);
        if (Volatile.Read(ref _anchor) is null)
        {
            // Offline with no prior network anchor: cannot assert tampering.
            return true;
        }

        var skew = (trustedUtc - DateTimeOffset.UtcNow).Duration();
        return skew <= MaxAllowedClockSkew;
    }

    private bool TryGetCachedNetworkTime(out DateTimeOffset timeUtc)
    {
        var anchor = Volatile.Read(ref _anchor);
        if (anchor is not null)
        {
            var elapsedMs = Environment.TickCount64 - anchor.TickCount64;
            if (elapsedMs >= 0 && elapsedMs < CacheDuration.TotalMilliseconds)
            {
                timeUtc = anchor.NetworkUtc.AddMilliseconds(elapsedMs);
                return true;
            }
        }

        timeUtc = default;
        return false;
    }

    private async Task<DateTimeOffset?> TryQuerySntpAsync(CancellationToken cancellationToken)
    {
        foreach (var host in SntpHosts)
        {
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(SntpTimeout);

                using var udp = new UdpClient();
                udp.Connect(host, 123);

                var request = new byte[48];
                request[0] = 0x1B; // LI = 0, VN = 3, Mode = 3 (Client)

                await udp.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
                var result = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);

                if (TryParseNtpResponse(result.Buffer, out var networkUtc))
                {
                    return networkUtc;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "SNTP time probe failed for {Host}.", host);
            }
        }

        return null;
    }

    internal static bool TryParseNtpResponse(ReadOnlySpan<byte> packet, out DateTimeOffset utc)
    {
        utc = default;
        if (packet.Length < 48)
        {
            return false;
        }

        var stratum = packet[1];
        if (stratum == 0)
        {
            // Kiss-o'-Death or unspecified stratum
            return false;
        }

        var intPart = BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(40, 4));
        var fracPart = BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(44, 4));

        if (intPart < NtpEpochOffsetSeconds)
        {
            return false;
        }

        var unixSeconds = intPart - NtpEpochOffsetSeconds;
        var milliseconds = (ulong)((fracPart * 1000.0) / 0x1_0000_0000L);

        try
        {
            var candidate = DateTimeOffset.FromUnixTimeSeconds((long)unixSeconds).AddMilliseconds(milliseconds);
            if (candidate.Year is < 2025 or > 2100)
            {
                return false;
            }

            utc = candidate;
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static async ValueTask<Stream> ConnectWithDirectIpFallbackAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var port = context.DnsEndPoint.Port > 0 ? context.DnsEndPoint.Port : 443;

        // 1. Try normal OS DNS first (works in normal operation and behind corporate proxies)
        try
        {
            var dnsSocket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await dnsSocket.ConnectAsync(context.DnsEndPoint.Host, port, cancellationToken).ConfigureAwait(false);
                return new NetworkStream(dnsSocket, ownsSocket: true);
            }
            catch
            {
                dnsSocket.Dispose();
                throw;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Fall through to direct-IP fallback when local DNS proxy (127.0.0.1:53) is stopped during --teardown
        }

        if (!context.InitialRequestMessage.Options.TryGetValue(FallbackIpsOptionKey, out var fallbackIps) ||
            fallbackIps.Count == 0)
        {
            throw new SocketException((int)SocketError.HostNotFound);
        }

        Exception? lastException = null;
        foreach (var rawIp in fallbackIps)
        {
            if (!IPAddress.TryParse(rawIp, out var ip))
            {
                continue;
            }

            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(ip, port), cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                socket.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                socket.Dispose();
                lastException = ex;
            }
        }

        throw lastException ?? new SocketException((int)SocketError.HostUnreachable);
    }

    public void Dispose()
    {
        _refreshLock.Dispose();
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}

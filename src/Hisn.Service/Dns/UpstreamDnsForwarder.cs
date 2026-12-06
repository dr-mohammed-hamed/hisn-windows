using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Hisn.Core.Models;
using Microsoft.Extensions.Logging;

namespace Hisn.Service.Dns;

public sealed class UpstreamDnsForwarder : IDisposable
{
    private const int MaxCacheEntries = 4096;
    private const long CacheTtlMs = 60_000;
    private static readonly TimeSpan UpstreamTimeout = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan UdpFallbackPerIpTimeout = TimeSpan.FromMilliseconds(750);
    private static readonly TimeSpan UdpFallbackTotalBudget = TimeSpan.FromMilliseconds(1800);
    private static readonly HttpRequestOptionsKey<IReadOnlyList<string>> TargetIpsOptionKey = new("HisnTargetDohIps");

    private sealed record CacheEntry(byte[] ResponseBytes, long ExpiresAtTick64);

    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HttpClient _dohHttpClient;
    private readonly ILogger<UpstreamDnsForwarder>? _logger;
    private long _cacheGeneration;

    public UpstreamDnsForwarder(ILogger<UpstreamDnsForwarder>? logger = null)
    {
        _logger = logger;

        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = UpstreamTimeout,
            ConnectCallback = ConnectDirectToEndpointIpAsync
        };

        _dohHttpClient = new HttpClient(handler)
        {
            Timeout = UpstreamTimeout
        };
    }

    public void ClearCache()
    {
        Interlocked.Increment(ref _cacheGeneration);
        _cache.Clear();
    }

    public async Task<byte[]?> ForwardAsync(
        byte[] queryPacket,
        DnsQuestion question,
        DnsEndpointConfig endpoint,
        bool useUpstreamDoh,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queryPacket);
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(endpoint);

        var generation = Volatile.Read(ref _cacheGeneration);
        var cacheKey = $"{question.QName}|{question.QType}|{question.QClass}|{endpoint.Provider}";
        var nowTick64 = Environment.TickCount64;

        if (_cache.TryGetValue(cacheKey, out var cached))
        {
            if (cached.ExpiresAtTick64 > nowTick64 && cached.ResponseBytes.Length >= 12)
            {
                return CloneWithTransactionId(cached.ResponseBytes, question.TransactionId);
            }

            _cache.TryRemove(cacheKey, out _);
        }

        byte[]? response = null;
        var hasUpstreamIps = endpoint.Ipv4Addresses.Count > 0 || endpoint.Ipv6Addresses.Count > 0;

        if (useUpstreamDoh && !string.IsNullOrWhiteSpace(endpoint.DohTemplateUri) && hasUpstreamIps)
        {
            response = await TryForwardDohAsync(queryPacket, question.TransactionId, endpoint, cancellationToken).ConfigureAwait(false);
        }

        if (response is null)
        {
            response = await TryForwardUdpAsync(queryPacket, question.TransactionId, endpoint, cancellationToken).ConfigureAwait(false);
        }

        if (response is { Length: >= 12 })
        {
            if (IsCacheableResponse(response) && Volatile.Read(ref _cacheGeneration) == generation)
            {
                if (_cache.Count >= MaxCacheEntries)
                {
                    PruneCache(nowTick64);
                }

                _cache[cacheKey] = new CacheEntry([.. response], nowTick64 + CacheTtlMs);
            }

            return CloneWithTransactionId(response, question.TransactionId);
        }

        return null;
    }

    private async Task<byte[]?> TryForwardDohAsync(
        byte[] queryPacket,
        ushort expectedTxId,
        DnsEndpointConfig endpoint,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(UpstreamTimeout);

            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint.DohTemplateUri);
            IReadOnlyList<string> targetIps = [.. endpoint.Ipv4Addresses, .. endpoint.Ipv6Addresses];
            request.Options.Set(TargetIpsOptionKey, targetIps);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-message"));

            var content = new ByteArrayContent(queryPacket);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/dns-message");
            request.Content = content;

            using var response = await _dohHttpClient.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger?.LogDebug("DoH upstream {Uri} returned HTTP {StatusCode}.", endpoint.DohTemplateUri, (int)response.StatusCode);
                return null;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(timeoutCts.Token).ConfigureAwait(false);
            return IsValidUpstreamResponse(bytes, expectedTxId) ? bytes : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "DoH upstream request failed for {Provider}; falling back to UDP.", endpoint.Provider);
            return null;
        }
    }

    private async Task<byte[]?> TryForwardUdpAsync(
        byte[] queryPacket,
        ushort expectedTxId,
        DnsEndpointConfig endpoint,
        CancellationToken cancellationToken)
    {
        using var budgetCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budgetCts.CancelAfter(UdpFallbackTotalBudget);

        foreach (var rawIp in endpoint.Ipv4Addresses.Concat(endpoint.Ipv6Addresses))
        {
            if (budgetCts.IsCancellationRequested)
            {
                break;
            }

            if (!IPAddress.TryParse(rawIp, out var ip))
            {
                continue;
            }

            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(budgetCts.Token);
                timeoutCts.CancelAfter(UdpFallbackPerIpTimeout);

                using var udpClient = new UdpClient(ip.AddressFamily);
                var remoteEp = new IPEndPoint(ip, 53);
                udpClient.Connect(remoteEp);
                await udpClient.SendAsync(queryPacket, timeoutCts.Token).ConfigureAwait(false);

                var receiveResult = await udpClient.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
                if (receiveResult.RemoteEndPoint.Equals(remoteEp) &&
                    IsValidUpstreamResponse(receiveResult.Buffer, expectedTxId))
                {
                    return receiveResult.Buffer;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (budgetCts.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "UDP upstream DNS forward failed for {Ip}:53.", rawIp);
            }
        }

        return null;
    }

    private static bool IsValidUpstreamResponse(byte[] responseBytes, ushort expectedTxId)
    {
        if (responseBytes.Length < 12)
        {
            return false;
        }

        var responseTxId = BinaryPrimitives.ReadUInt16BigEndian(responseBytes.AsSpan(0, 2));
        var flags = BinaryPrimitives.ReadUInt16BigEndian(responseBytes.AsSpan(2, 2));
        return responseTxId == expectedTxId && (flags & 0x8000) != 0;
    }

    private static bool IsCacheableResponse(byte[] responseBytes)
    {
        if (responseBytes.Length < 12)
        {
            return false;
        }

        var rcode = responseBytes[3] & 0x0F;
        return rcode is 0 or 3; // NOERROR (0) or NXDOMAIN (3)
    }

    private static async ValueTask<Stream> ConnectDirectToEndpointIpAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        if (!context.InitialRequestMessage.Options.TryGetValue(TargetIpsOptionKey, out var targetIps) ||
            targetIps.Count == 0)
        {
            throw new SocketException((int)SocketError.HostNotFound);
        }

        Exception? lastException = null;
        var port = context.DnsEndPoint.Port > 0 ? context.DnsEndPoint.Port : 443;

        foreach (var rawIp in targetIps)
        {
            if (!IPAddress.TryParse(rawIp, out var ip))
            {
                continue;
            }

            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };

            try
            {
                await socket.ConnectAsync(new IPEndPoint(ip, port), cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex)
            {
                socket.Dispose();
                lastException = ex;
            }
        }

        throw lastException ?? new SocketException((int)SocketError.HostUnreachable);
    }

    private void PruneCache(long nowTick64)
    {
        foreach (var pair in _cache)
        {
            if (pair.Value.ExpiresAtTick64 <= nowTick64)
            {
                _cache.TryRemove(pair.Key, out _);
            }
        }

        if (_cache.Count >= MaxCacheEntries)
        {
            _cache.Clear();
        }
    }

    private static byte[] CloneWithTransactionId(byte[] source, ushort transactionId)
    {
        var copy = new byte[source.Length];
        Buffer.BlockCopy(source, 0, copy, 0, source.Length);
        BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(0, 2), transactionId);
        return copy;
    }

    public void Dispose()
    {
        _dohHttpClient.Dispose();
    }
}

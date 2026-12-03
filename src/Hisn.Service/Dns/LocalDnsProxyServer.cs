using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Hisn.Core.Models;
using Microsoft.Extensions.Logging;

namespace Hisn.Service.Dns;

public sealed class LocalDnsProxyServer : IDisposable, IAsyncDisposable
{
    private const int MaxConcurrentQueries = 128;

    private readonly UpstreamDnsForwarder _forwarder;
    private readonly ILogger<LocalDnsProxyServer>? _logger;
    private readonly int _listenPort;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly SemaphoreSlim _queryConcurrencyGate = new(MaxConcurrentQueries, MaxConcurrentQueries);

    private DevicePolicyBundle _activePolicy = DevicePolicyBundle.Default;
    private UdpClient? _v4Client;
    private UdpClient? _v6Client;
    private TcpListener? _v4TcpListener;
    private TcpListener? _v6TcpListener;
    private CancellationTokenSource? _cts;
    private Task? _v4LoopTask;
    private Task? _v6LoopTask;
    private Task? _v4TcpLoopTask;
    private Task? _v6TcpLoopTask;
    private int _isRunning;
    private int _isIpv6Bound;
    private int _boundPort;
    private int _disposed;
    private long _totalQueries;
    private long _blockedQueries;

    public LocalDnsProxyServer(
        UpstreamDnsForwarder forwarder,
        ILogger<LocalDnsProxyServer>? logger = null,
        int listenPort = 53)
    {
        _forwarder = forwarder ?? throw new ArgumentNullException(nameof(forwarder));
        _logger = logger;
        _listenPort = listenPort;
    }

    public bool IsRunning => Volatile.Read(ref _isRunning) == 1;

    public bool IsIpv6Bound => Volatile.Read(ref _isIpv6Bound) == 1;

    public int BoundPort => Volatile.Read(ref _boundPort);

    public long TotalQueriesCount => Interlocked.Read(ref _totalQueries);

    public long BlockedQueriesCount => Interlocked.Read(ref _blockedQueries);

    public void UpdateRuntimePolicy(DevicePolicyBundle policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        var previous = Interlocked.Exchange(ref _activePolicy, policy);
        if (!Equals(previous, policy))
        {
            _forwarder.ClearCache();
        }
    }

    public async Task<bool> TryStartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) == 1)
            {
                return false;
            }

            if (IsRunning)
            {
                return true;
            }

            UdpClient? v4Client = null;
            UdpClient? v6Client = null;
            TcpListener? v4TcpListener = null;
            TcpListener? v6TcpListener = null;
            try
            {
                v4Client = new UdpClient(new IPEndPoint(IPAddress.Loopback, _listenPort));
                if (v4Client.Client.LocalEndPoint is not IPEndPoint boundEndpoint)
                {
                    v4Client.Dispose();
                    return false;
                }

                var actualPort = boundEndpoint.Port;

                v4TcpListener = new TcpListener(IPAddress.Loopback, actualPort);
                v4TcpListener.Start();

                try
                {
                    v6Client = new UdpClient(new IPEndPoint(IPAddress.IPv6Loopback, actualPort));
                    Volatile.Write(ref _isIpv6Bound, 1);
                }
                catch (SocketException ex)
                {
                    v6Client?.Dispose();
                    v6Client = null;
                    Volatile.Write(ref _isIpv6Bound, 0);
                    _logger?.LogDebug(ex, "IPv6 loopback DNS bind on port {Port} skipped; continuing with IPv4 loopback.", actualPort);
                }

                if (v6Client is not null)
                {
                    try
                    {
                        v6TcpListener = new TcpListener(IPAddress.IPv6Loopback, actualPort);
                        v6TcpListener.Start();
                    }
                    catch (SocketException ex)
                    {
                        v6TcpListener?.Stop();
                        v6TcpListener = null;
                        _logger?.LogDebug(ex, "IPv6 loopback TCP DNS bind on port {Port} skipped; continuing with IPv4 TCP.", actualPort);
                    }
                }

                _cts = new CancellationTokenSource();
                _v4Client = v4Client;
                _v6Client = v6Client;
                _v4TcpListener = v4TcpListener;
                _v6TcpListener = v6TcpListener;
                Volatile.Write(ref _boundPort, actualPort);
                Volatile.Write(ref _isRunning, 1);

                var token = _cts.Token;
                _v4LoopTask = Task.Run(() => RunReceiveLoopAsync(v4Client, token), CancellationToken.None);
                _v4TcpLoopTask = Task.Run(() => RunTcpAcceptLoopAsync(v4TcpListener, token), CancellationToken.None);
                if (v6Client is not null)
                {
                    _v6LoopTask = Task.Run(() => RunReceiveLoopAsync(v6Client, token), CancellationToken.None);
                }
                if (v6TcpListener is not null)
                {
                    _v6TcpLoopTask = Task.Run(() => RunTcpAcceptLoopAsync(v6TcpListener, token), CancellationToken.None);
                }

                _logger?.LogInformation(
                    "Local DNS Proxy Server started on 127.0.0.1:{Port} (IPv6Loopback={Ipv6Bound}).",
                    actualPort,
                    IsIpv6Bound);

                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                v4Client?.Dispose();
                v6Client?.Dispose();
                v4TcpListener?.Stop();
                v6TcpListener?.Stop();
                Volatile.Write(ref _isRunning, 0);
                Volatile.Write(ref _isIpv6Bound, 0);
                Volatile.Write(ref _boundPort, 0);
                _logger?.LogWarning(ex, "Could not bind Local DNS Proxy on 127.0.0.1:{Port}; falling back to direct Family DNS.", _listenPort);
                return false;
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) == 1)
        {
            return;
        }

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopInternalAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task StopInternalAsync()
    {
        Volatile.Write(ref _isRunning, 0);
        Volatile.Write(ref _isIpv6Bound, 0);
        Volatile.Write(ref _boundPort, 0);

        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
        }

        _v4Client?.Dispose();
        _v4Client = null;
        _v6Client?.Dispose();
        _v6Client = null;
        _v4TcpListener?.Stop();
        _v4TcpListener = null;
        _v6TcpListener?.Stop();
        _v6TcpListener = null;

        var tasks = new List<Task>(4);
        if (_v4LoopTask is not null)
        {
            tasks.Add(_v4LoopTask);
            _v4LoopTask = null;
        }
        if (_v6LoopTask is not null)
        {
            tasks.Add(_v6LoopTask);
            _v6LoopTask = null;
        }
        if (_v4TcpLoopTask is not null)
        {
            tasks.Add(_v4TcpLoopTask);
            _v4TcpLoopTask = null;
        }
        if (_v6TcpLoopTask is not null)
        {
            tasks.Add(_v6TcpLoopTask);
            _v6TcpLoopTask = null;
        }

        if (tasks.Count > 0)
        {
            try
            {
                await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore shutdown exceptions
            }
        }

        _cts?.Dispose();
        _cts = null;
    }

    private async Task RunReceiveLoopAsync(UdpClient client, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var result = await client.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                await _queryConcurrencyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await HandlePacketAsync(client, result.Buffer, result.RemoteEndPoint, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        ReleaseQueryGateSafely();
                    }
                }, CancellationToken.None);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                _logger?.LogDebug(ex, "Local DNS UDP receive error.");
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Unexpected error in Local DNS receive loop.");
            }
        }
    }

    private async Task HandlePacketAsync(
        UdpClient responder,
        byte[] packet,
        IPEndPoint remoteEndPoint,
        CancellationToken cancellationToken)
    {
        try
        {
            var responseBytes = await ProcessQueryPacketAsync(packet, cancellationToken).ConfigureAwait(false);
            if (responseBytes is { Length: >= 12 })
            {
                await responder.SendAsync(responseBytes, remoteEndPoint, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutting down
        }
        catch (ObjectDisposedException)
        {
            // Socket closed during shutdown
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Failed to handle DNS query packet from {RemoteEndPoint}.", remoteEndPoint);
        }
    }

    private async Task RunTcpAcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var tcpClient = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await _queryConcurrencyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    tcpClient.Dispose();
                    throw;
                }

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await HandleTcpClientAsync(tcpClient, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        ReleaseQueryGateSafely();
                    }
                }, CancellationToken.None);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                _logger?.LogDebug(ex, "Local DNS TCP accept error.");
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Unexpected error in Local DNS TCP accept loop.");
            }
        }
    }

    private async Task HandleTcpClientAsync(TcpClient tcpClient, CancellationToken cancellationToken)
    {
        using var client = tcpClient;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));

        try
        {
            var stream = client.GetStream();
            var lengthBuffer = new byte[2];
            await stream.ReadExactlyAsync(lengthBuffer, timeoutCts.Token).ConfigureAwait(false);

            var messageLength = BinaryPrimitives.ReadUInt16BigEndian(lengthBuffer);
            if (messageLength < 12 || messageLength > 4096)
            {
                return;
            }

            var queryPacket = new byte[messageLength];
            await stream.ReadExactlyAsync(queryPacket, timeoutCts.Token).ConfigureAwait(false);

            var responseBytes = await ProcessQueryPacketAsync(queryPacket, timeoutCts.Token).ConfigureAwait(false);
            if (responseBytes is { Length: >= 12 and <= ushort.MaxValue })
            {
                var responseLengthBuffer = new byte[2];
                BinaryPrimitives.WriteUInt16BigEndian(responseLengthBuffer, (ushort)responseBytes.Length);
                await stream.WriteAsync(responseLengthBuffer, timeoutCts.Token).ConfigureAwait(false);
                await stream.WriteAsync(responseBytes, timeoutCts.Token).ConfigureAwait(false);
                await stream.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || timeoutCts.IsCancellationRequested)
        {
            // Shutting down or client timed out
        }
        catch (EndOfStreamException)
        {
            // Client disconnected before completing message
        }
        catch (IOException)
        {
            // Client disconnected or network I/O interrupted
        }
        catch (SocketException)
        {
            // Socket closed or reset by peer
        }
        catch (ObjectDisposedException)
        {
            // Listener/client disposed during shutdown
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Failed to handle TCP DNS query.");
        }
    }

    private async Task<byte[]?> ProcessQueryPacketAsync(byte[] packet, CancellationToken cancellationToken)
    {
        if (packet.Length < 12)
        {
            return null;
        }

        // Reject response packets (QR=1) and multi-question smuggling packets (QDCOUNT != 1).
        var flags = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2, 2));
        var qdCount = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(4, 2));
        if ((flags & 0x8000) != 0 || qdCount != 1)
        {
            return null;
        }

        if (!DnsWireCodec.TryParseQuestion(packet, out var question))
        {
            return null;
        }

        Interlocked.Increment(ref _totalQueries);
        var policy = Volatile.Read(ref _activePolicy);
        var endpoint = DnsEndpointConfig.Resolve(policy.FamilyDnsProvider);

        byte[]? responseBytes;

        // 1. Allowlist Check FIRST: skips custom blocklist & forwards directly upstream.
        var isAllowlisted = policy.CustomAllowlist.Any(rule => DnsWireCodec.DomainMatchesRule(question.QName, rule));
        if (isAllowlisted)
        {
            responseBytes = await _forwarder.ForwardAsync(
                packet,
                question,
                endpoint,
                policy.EffectiveLocalDns.UseUpstreamDoh,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // 2. Custom Blocklist Check
            var isCustomBlocked = policy.CustomBlocklist.Any(rule => DnsWireCodec.DomainMatchesRule(question.QName, rule));
            if (isCustomBlocked)
            {
                Interlocked.Increment(ref _blockedQueries);
                responseBytes = DnsWireCodec.BuildSinkholeResponse(packet, question);
            }
            // 3. Universal SafeSearch VIP Check
            else if (policy.SafeSearchEnforced
                && policy.EffectiveLocalDns.EnforceUniversalSafeSearchDns
                && SafeSearchVipCatalog.TryGetVip(question.QName, question.QType, policy.YouTubeRestrictedLevel, out var vip))
            {
                responseBytes = DnsWireCodec.BuildStaticIpResponse(packet, question, vip);
            }
            // 4. Upstream Forward (DoH -> UDP fallback)
            else
            {
                responseBytes = await _forwarder.ForwardAsync(
                    packet,
                    question,
                    endpoint,
                    policy.EffectiveLocalDns.UseUpstreamDoh,
                    cancellationToken).ConfigureAwait(false);

                if (responseBytes is not null && DnsWireCodec.IsSinkholeResponse(responseBytes))
                {
                    Interlocked.Increment(ref _blockedQueries);
                }
            }
        }

        return responseBytes;
    }

    private void ReleaseQueryGateSafely()
    {
        if (Volatile.Read(ref _disposed) == 1)
        {
            return;
        }

        try
        {
            _queryConcurrencyGate.Release();
        }
        catch (ObjectDisposedException)
        {
            // Proxy disposed while an in-flight query was unwinding.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _lifecycleLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await StopInternalAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
            _lifecycleLock.Dispose();
            _queryConcurrencyGate.Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _lifecycleLock.Wait(CancellationToken.None);
        try
        {
            StopInternalAsync().GetAwaiter().GetResult();
        }
        finally
        {
            _lifecycleLock.Release();
            _lifecycleLock.Dispose();
            _queryConcurrencyGate.Dispose();
        }
    }
}

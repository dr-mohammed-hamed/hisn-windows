using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Hisn.Core.Contracts;
using Hisn.Core.Engine;
using Hisn.Core.Models;
using Hisn.Service.Dns;
using Hisn.Service.HostedServices;
using Hisn.Service.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Hisn.Tests.Service;

public sealed class CurfewScheduleHostedServiceTests
{
    private sealed class FakeTimeProvider(DateTimeOffset currentUtc) : ITrustedTimeProvider
    {
        public DateTimeOffset CurrentUtc { get; set; } = currentUtc;
        public bool HasVerifiedNetworkTime => true;
        public Task<DateTimeOffset> GetCurrentTimeUtcAsync(CancellationToken cancellationToken = default) => Task.FromResult(CurrentUtc);
        public Task<bool> VerifyClockIntegrityAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class NoOpRecorder : IBlackBoxRecorder
    {
        public Task RecordEventAsync(DiagnosticSeverity severity, string source, string message, string? metadataJson = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RecordTamperAttemptAsync(string source, string description, string? metadataJson = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Theory]
    [InlineData("22:00", "06:00", "23:30", true)]
    [InlineData("22:00", "06:00", "02:15", true)]
    [InlineData("22:00", "06:00", "22:00", true)]
    [InlineData("22:00", "06:00", "06:00", false)]
    [InlineData("22:00", "06:00", "14:00", false)]
    [InlineData("09:00", "17:00", "09:00", true)]
    [InlineData("09:00", "17:00", "12:30", true)]
    [InlineData("09:00", "17:00", "17:00", false)]
    [InlineData("09:00", "17:00", "20:00", false)]
    [InlineData("08:00", "08:00", "08:00", false)]
    public void IsWithinCurfewWindow_HandlesOvernightDaytimeAndBoundaryWindows(
        string startStr,
        string endStr,
        string nowStr,
        bool expected)
    {
        var start = TimeSpan.Parse(startStr, CultureInfo.InvariantCulture);
        var end = TimeSpan.Parse(endStr, CultureInfo.InvariantCulture);
        var now = TimeSpan.Parse(nowStr, CultureInfo.InvariantCulture);

        Assert.Equal(expected, CurfewScheduleHostedService.IsWithinCurfewWindow(now, start, end));
    }

    [Fact]
    public async Task CurfewActive_SinkholesGeneralTraffic_WhilePreservingProtectedLifeline()
    {
        var forwardedDomains = new List<string>();
        var sentinelIp = IPAddress.Parse("93.184.216.34");
        using var forwarder = new UpstreamDnsForwarder(NullLogger<UpstreamDnsForwarder>.Instance);
        await using var proxy = new LocalDnsProxyServer(
            forwarder,
            (pkt, q, _, _, _) =>
            {
                forwardedDomains.Add(q.QName);
                return Task.FromResult<byte[]?>(DnsWireCodec.BuildStaticIpResponse(pkt, q, sentinelIp));
            },
            NullLogger<LocalDnsProxyServer>.Instance,
            listenPort: 0);

        var policy = DevicePolicyBundle.Default with
        {
            CurfewConfig = new CurfewConfig(
                Enabled: true,
                StartTime: new TimeSpan(22, 0, 0),
                EndTime: new TimeSpan(6, 0, 0),
                GraceMinutes: 0)
        };
        proxy.UpdateRuntimePolicy(policy);

        var guard = new DefaultProtectionTransitionGuard(secretKey: RandomNumberGenerator.GetBytes(32));
        var recorder = new NoOpRecorder();
        using var engine = new ProtectionEngine([], guard, recorder, policy);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 23, 0, 0, TimeSpan.Zero));
        using var curfewService = new CurfewScheduleHostedService(
            engine,
            proxy,
            time,
            recorder,
            NullLogger<CurfewScheduleHostedService>.Instance,
            TimeSpan.FromSeconds(30),
            TimeZoneInfo.Utc);

        await curfewService.EvaluateOnceAsync();
        Assert.True(proxy.IsCurfewActive);

        Assert.True(await proxy.TryStartAsync());
        try
        {
            using var client = new UdpClient();
            var serverEp = new IPEndPoint(IPAddress.Loopback, proxy.BoundPort);

            // General domain must be sinkholed during curfew
            var generalQuery = DnsTestPacketBuilder.BuildQueryPacket("example.com", DnsWireCodec.TypeA, txId: 0x5101);
            await client.SendAsync(generalQuery, serverEp);
            var generalResp = (await client.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3))).Buffer;
            Assert.True(DnsWireCodec.IsSinkholeResponse(generalResp));

            // Protected runtime lifeline domain must still resolve upstream during curfew
            var lifelineQuery = DnsTestPacketBuilder.BuildQueryPacket("family.cloudflare-dns.com", DnsWireCodec.TypeA, txId: 0x5102);
            await client.SendAsync(lifelineQuery, serverEp);
            var lifelineResp = (await client.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3))).Buffer;
            Assert.False(DnsWireCodec.IsSinkholeResponse(lifelineResp));
            Assert.Equal(sentinelIp.GetAddressBytes(), lifelineResp[^4..]);
            Assert.Equal(["family.cloudflare-dns.com"], forwardedDomains);

            // Advance past 06:00 -> curfew ends
            time.CurrentUtc = new DateTimeOffset(2026, 6, 2, 6, 5, 0, TimeSpan.Zero);
            await curfewService.EvaluateOnceAsync();
            Assert.False(proxy.IsCurfewActive);
        }
        finally
        {
            await proxy.StopAsync();
        }
    }
}

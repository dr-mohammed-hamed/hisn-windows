using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Hisn.Core.Models;
using Hisn.Core.Validation;
using Hisn.Service.Dns;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Hisn.Tests;

public sealed class LocalDnsProxyServiceBlockingTests
{
    private static readonly IPAddress UpstreamSentinelIpv4 = IPAddress.Parse("93.184.216.34");

    private static Task<byte[]?> FakeUpstreamResponder(
        List<string> forwardedDomains,
        byte[] queryPacket,
        DnsQuestion question,
        DnsEndpointConfig endpoint,
        bool useUpstreamDoh,
        CancellationToken cancellationToken)
    {
        forwardedDomains.Add(question.QName);
        return Task.FromResult<byte[]?>(DnsWireCodec.BuildStaticIpResponse(queryPacket, question, UpstreamSentinelIpv4));
    }

    private static async Task<byte[]> QueryUdpAsync(int port, string domain, ushort txId)
    {
        using var client = new UdpClient();
        var serverEp = new IPEndPoint(IPAddress.Loopback, port);
        var query = DnsTestPacketBuilder.BuildQueryPacket(domain, DnsWireCodec.TypeA, txId: txId);
        await client.SendAsync(query, serverEp);
        var result = await client.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));
        return result.Buffer;
    }

    [Fact]
    public async Task BlockedServiceIds_TikTok_SinkholesCanonicalAndCdnDomains()
    {
        var forwardedDomains = new List<string>();
        using var forwarder = new UpstreamDnsForwarder(NullLogger<UpstreamDnsForwarder>.Instance);
        await using var proxy = new LocalDnsProxyServer(
            forwarder,
            (pkt, q, ep, doh, ct) => FakeUpstreamResponder(forwardedDomains, pkt, q, ep, doh, ct),
            NullLogger<LocalDnsProxyServer>.Instance,
            listenPort: 0);

        var policy = DevicePolicyBundle.Default with
        {
            BlockedServiceIds = ["tiktok"]
        };
        Assert.True(proxy.UpdateRuntimePolicy(policy));
        Assert.False(proxy.UpdateRuntimePolicy(policy));

        Assert.True(await proxy.TryStartAsync());
        try
        {
            var respTikTok = await QueryUdpAsync(proxy.BoundPort, "tiktok.com", txId: 0x1001);
            var respCdn = await QueryUdpAsync(proxy.BoundPort, "v16.tiktokcdn.com", txId: 0x1002);
            var respMusically = await QueryUdpAsync(proxy.BoundPort, "musical.ly", txId: 0x1003);

            Assert.True(DnsWireCodec.IsSinkholeResponse(respTikTok));
            Assert.True(DnsWireCodec.IsSinkholeResponse(respCdn));
            Assert.True(DnsWireCodec.IsSinkholeResponse(respMusically));
            Assert.Equal([0, 0, 0, 0], respTikTok[^4..]);
            Assert.Equal([0, 0, 0, 0], respCdn[^4..]);
            Assert.Equal([0, 0, 0, 0], respMusically[^4..]);
            Assert.Equal(3, proxy.BlockedQueriesCount);
            Assert.Empty(forwardedDomains);
        }
        finally
        {
            await proxy.StopAsync();
        }
    }

    [Fact]
    public async Task BlockedServiceIds_YouTube_SinkholesYouTubeAndGoogleVideo_WithoutBlockingGoogle()
    {
        var forwardedDomains = new List<string>();
        using var forwarder = new UpstreamDnsForwarder(NullLogger<UpstreamDnsForwarder>.Instance);
        await using var proxy = new LocalDnsProxyServer(
            forwarder,
            (pkt, q, ep, doh, ct) => FakeUpstreamResponder(forwardedDomains, pkt, q, ep, doh, ct),
            NullLogger<LocalDnsProxyServer>.Instance,
            listenPort: 0);

        var policy = DevicePolicyBundle.Default with
        {
            SafeSearchEnforced = false,
            BlockedServiceIds = ["youtube"]
        };
        proxy.UpdateRuntimePolicy(policy);

        Assert.True(await proxy.TryStartAsync());
        try
        {
            var respYouTube = await QueryUdpAsync(proxy.BoundPort, "youtube.com", txId: 0x2001);
            var respGoogleVideo = await QueryUdpAsync(proxy.BoundPort, "r3---sn-4g5e6ns7.googlevideo.com", txId: 0x2002);
            var respGoogle = await QueryUdpAsync(proxy.BoundPort, "google.com", txId: 0x2003);

            Assert.True(DnsWireCodec.IsSinkholeResponse(respYouTube));
            Assert.True(DnsWireCodec.IsSinkholeResponse(respGoogleVideo));
            Assert.False(DnsWireCodec.IsSinkholeResponse(respGoogle));
            Assert.Equal(UpstreamSentinelIpv4.GetAddressBytes(), respGoogle[^4..]);
            Assert.Equal(["google.com"], forwardedDomains);
            Assert.Equal(2, proxy.BlockedQueriesCount);
        }
        finally
        {
            await proxy.StopAsync();
        }
    }

    [Fact]
    public async Task ProtectedLifelineDomain_IsNeverSinkholed_EvenIfAddedToCustomBlocklist()
    {
        var forwardedDomains = new List<string>();
        using var forwarder = new UpstreamDnsForwarder(NullLogger<UpstreamDnsForwarder>.Instance);
        await using var proxy = new LocalDnsProxyServer(
            forwarder,
            (pkt, q, ep, doh, ct) => FakeUpstreamResponder(forwardedDomains, pkt, q, ep, doh, ct),
            NullLogger<LocalDnsProxyServer>.Instance,
            listenPort: 0);

        Assert.True(DomainInputAnalyzer.IsProtectedLifelineDomain("family.cloudflare-dns.com"));

        var policy = DevicePolicyBundle.Default with
        {
            CustomBlocklist = ["family.cloudflare-dns.com"]
        };
        proxy.UpdateRuntimePolicy(policy);

        Assert.True(await proxy.TryStartAsync());
        try
        {
            var resp = await QueryUdpAsync(proxy.BoundPort, "family.cloudflare-dns.com", txId: 0x3001);

            Assert.False(DnsWireCodec.IsSinkholeResponse(resp));
            Assert.Equal(UpstreamSentinelIpv4.GetAddressBytes(), resp[^4..]);
            Assert.Equal(["family.cloudflare-dns.com"], forwardedDomains);
            Assert.Equal(0, proxy.BlockedQueriesCount);
        }
        finally
        {
            await proxy.StopAsync();
        }
    }

    [Fact]
    public async Task LegacyWwwRuleInCustomBlocklist_NormalizesAndSinkholesRootAndSubdomains_WhilePreservingMDotCom()
    {
        Assert.Equal("instagram.com", DnsWireCodec.NormalizeDomainRule("www.instagram.com"));
        Assert.Equal("facebook.com", DnsWireCodec.NormalizeDomainRule("m.facebook.com"));
        Assert.Equal("m.com", DnsWireCodec.NormalizeDomainRule("m.com"));
        Assert.True(DnsWireCodec.DomainMatchesRule("instagram.com", "www.instagram.com"));
        Assert.True(DnsWireCodec.DomainMatchesRule("i.instagram.com", "www.instagram.com"));
        Assert.True(DnsWireCodec.DomainMatchesRule("facebook.com", "m.facebook.com"));
        Assert.False(DnsWireCodec.DomainMatchesRule("notm.com", "m.com"));

        var forwardedDomains = new List<string>();
        using var forwarder = new UpstreamDnsForwarder(NullLogger<UpstreamDnsForwarder>.Instance);
        await using var proxy = new LocalDnsProxyServer(
            forwarder,
            (pkt, q, ep, doh, ct) => FakeUpstreamResponder(forwardedDomains, pkt, q, ep, doh, ct),
            NullLogger<LocalDnsProxyServer>.Instance,
            listenPort: 0);

        var policy = DevicePolicyBundle.Default with
        {
            CustomBlocklist = ["www.instagram.com"]
        };
        proxy.UpdateRuntimePolicy(policy);

        Assert.True(await proxy.TryStartAsync());
        try
        {
            var respRoot = await QueryUdpAsync(proxy.BoundPort, "instagram.com", txId: 0x4001);
            var respSub = await QueryUdpAsync(proxy.BoundPort, "i.instagram.com", txId: 0x4002);

            Assert.True(DnsWireCodec.IsSinkholeResponse(respRoot));
            Assert.True(DnsWireCodec.IsSinkholeResponse(respSub));
            Assert.Equal(2, proxy.BlockedQueriesCount);
            Assert.Empty(forwardedDomains);
        }
        finally
        {
            await proxy.StopAsync();
        }
    }

    [Fact]
    public async Task CustomAllowlist_WwwRuleDoesNotWidenToApex_AndTakesPrecedenceOverBlockedServiceIds()
    {
        var forwardedDomains = new List<string>();
        using var forwarder = new UpstreamDnsForwarder(NullLogger<UpstreamDnsForwarder>.Instance);
        await using var proxy = new LocalDnsProxyServer(
            forwarder,
            (pkt, q, ep, doh, ct) => FakeUpstreamResponder(forwardedDomains, pkt, q, ep, doh, ct),
            NullLogger<LocalDnsProxyServer>.Instance,
            listenPort: 0);

        var policy = DevicePolicyBundle.Default with
        {
            SafeSearchEnforced = false,
            BlockedServiceIds = ["youtube"],
            CustomBlocklist = ["example.com"],
            CustomAllowlist = ["www.example.com", "youtu.be"]
        };
        proxy.UpdateRuntimePolicy(policy);

        Assert.True(await proxy.TryStartAsync());
        try
        {
            var respAllowedWww = await QueryUdpAsync(proxy.BoundPort, "www.example.com", txId: 0x5001);
            var respBlockedSub = await QueryUdpAsync(proxy.BoundPort, "bad.example.com", txId: 0x5002);
            var respAllowedYoutuBe = await QueryUdpAsync(proxy.BoundPort, "youtu.be", txId: 0x5003);
            var respBlockedYouTube = await QueryUdpAsync(proxy.BoundPort, "youtubei.googleapis.com", txId: 0x5004);

            Assert.False(DnsWireCodec.IsSinkholeResponse(respAllowedWww));
            Assert.True(DnsWireCodec.IsSinkholeResponse(respBlockedSub));
            Assert.False(DnsWireCodec.IsSinkholeResponse(respAllowedYoutuBe));
            Assert.True(DnsWireCodec.IsSinkholeResponse(respBlockedYouTube));
            Assert.Equal(["www.example.com", "youtu.be"], forwardedDomains);
        }
        finally
        {
            await proxy.StopAsync();
        }
    }

    [Fact]
    public async Task BlockedServiceIds_AaaaAndTcpAndCacheInvalidation_BehaveDeterministically()
    {
        var forwardedDomains = new List<string>();
        using var forwarder = new UpstreamDnsForwarder(NullLogger<UpstreamDnsForwarder>.Instance);
        await using var proxy = new LocalDnsProxyServer(
            forwarder,
            (pkt, q, ep, doh, ct) => FakeUpstreamResponder(forwardedDomains, pkt, q, ep, doh, ct),
            NullLogger<LocalDnsProxyServer>.Instance,
            listenPort: 0);

        var initialPolicy = DevicePolicyBundle.Default with
        {
            SafeSearchEnforced = false,
            CustomBlocklist = ["mozilla.cloudflare-dns.com"]
        };
        proxy.UpdateRuntimePolicy(initialPolicy);

        Assert.True(await proxy.TryStartAsync());
        try
        {
            // Initially discord.com is forwarded and cached (simulated via cache hit when policy unchanged),
            // while unfiltered DoH host mozilla.cloudflare-dns.com is sinkholed.
            var respMozillaDoh = await QueryUdpAsync(proxy.BoundPort, "mozilla.cloudflare-dns.com", txId: 0x6001);
            Assert.True(DnsWireCodec.IsSinkholeResponse(respMozillaDoh));

            var respDiscordBefore = await QueryUdpAsync(proxy.BoundPort, "discord.com", txId: 0x6002);
            Assert.False(DnsWireCodec.IsSinkholeResponse(respDiscordBefore));

            // Update policy to block discord: cache cleared, AAAA UDP and A TCP both sinkholed.
            Assert.True(proxy.UpdateRuntimePolicy(initialPolicy with { BlockedServiceIds = ["discord"] }));

            using var udp = new UdpClient();
            var aaaaQuery = DnsTestPacketBuilder.BuildQueryPacket("discord.com", DnsWireCodec.TypeAaaa, txId: 0x6003);
            await udp.SendAsync(aaaaQuery, new IPEndPoint(IPAddress.Loopback, proxy.BoundPort));
            var aaaaResp = (await udp.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3))).Buffer;
            Assert.True(DnsWireCodec.IsSinkholeResponse(aaaaResp));
            Assert.Equal(new byte[16], aaaaResp[^16..]);

            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, proxy.BoundPort);
            var stream = tcp.GetStream();
            var tcpQuery = DnsTestPacketBuilder.BuildQueryPacket("discord.gg", DnsWireCodec.TypeA, txId: 0x6004);
            var lenBuf = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(lenBuf, (ushort)tcpQuery.Length);
            await stream.WriteAsync(lenBuf);
            await stream.WriteAsync(tcpQuery);
            await stream.FlushAsync();

            var respLenBuf = new byte[2];
            await stream.ReadExactlyAsync(respLenBuf);
            var respLen = BinaryPrimitives.ReadUInt16BigEndian(respLenBuf);
            var tcpResp = new byte[respLen];
            await stream.ReadExactlyAsync(tcpResp);
            Assert.True(DnsWireCodec.IsSinkholeResponse(tcpResp));
        }
        finally
        {
            await proxy.StopAsync();
        }
    }

    [Fact]
    public void DnsWireCodec_RejectsCraftedLabelDelimiters_AndMultiQuestionSinkholeCheck()
    {
        var labelBytes = Encoding.ASCII.GetBytes("safe@evil.com");
        var packet = new List<byte>
        {
            0x12, 0x34, 0x01, 0x00,
            0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            (byte)labelBytes.Length
        };
        packet.AddRange(labelBytes);
        packet.AddRange([0x00, 0x00, 0x01, 0x00, 0x01]);

        Assert.False(DnsWireCodec.TryParseQuestion(packet.ToArray(), out _));

        var validQuery = DnsTestPacketBuilder.BuildQueryPacket("example.com", DnsWireCodec.TypeA, txId: 0x7777);
        var validQuestionOk = DnsWireCodec.TryParseQuestion(validQuery, out var validQuestion);
        Assert.True(validQuestionOk);
        var sinkhole = DnsWireCodec.BuildSinkholeResponse(validQuery, validQuestion!);
        Assert.True(DnsWireCodec.IsSinkholeResponse(sinkhole));

        // Corrupt QDCOUNT to 2; IsSinkholeResponse must return false instead of misaligning Answer offset.
        BinaryPrimitives.WriteUInt16BigEndian(sinkhole.AsSpan(4, 2), 2);
        Assert.False(DnsWireCodec.IsSinkholeResponse(sinkhole));
    }

    [Fact]
    public async Task SafeSearch_DuckDuckGo_RewritesUpstreamQueryToSafeDuckDuckGoAndRestoresResponseQName()
    {
        var forwardedDomains = new List<string>();
        using var forwarder = new UpstreamDnsForwarder(NullLogger<UpstreamDnsForwarder>.Instance);
        await using var proxy = new LocalDnsProxyServer(
            forwarder,
            (pkt, q, ep, doh, ct) => FakeUpstreamResponder(forwardedDomains, pkt, q, ep, doh, ct),
            NullLogger<LocalDnsProxyServer>.Instance,
            listenPort: 0);

        proxy.UpdateRuntimePolicy(DevicePolicyBundle.Default);

        Assert.True(await proxy.TryStartAsync());
        try
        {
            var resp = await QueryUdpAsync(proxy.BoundPort, "duckduckgo.com", txId: 0x4101);

            Assert.Equal(["safe.duckduckgo.com"], forwardedDomains);
            Assert.True(DnsWireCodec.TryParseQuestion(resp, out var respQuestion));
            Assert.Equal("duckduckgo.com", respQuestion!.QName);
            Assert.Equal(0x4101, respQuestion.TransactionId);
            Assert.Equal(UpstreamSentinelIpv4.GetAddressBytes(), resp[^4..]);
        }
        finally
        {
            await proxy.StopAsync();
        }
    }

    [Fact]
    public async Task SafeSearch_BraveSearch_RewritesUpstreamQueryToForceSafeBrave()
    {
        var forwardedDomains = new List<string>();
        using var forwarder = new UpstreamDnsForwarder(NullLogger<UpstreamDnsForwarder>.Instance);
        await using var proxy = new LocalDnsProxyServer(
            forwarder,
            (pkt, q, ep, doh, ct) => FakeUpstreamResponder(forwardedDomains, pkt, q, ep, doh, ct),
            NullLogger<LocalDnsProxyServer>.Instance,
            listenPort: 0);

        proxy.UpdateRuntimePolicy(DevicePolicyBundle.Default);

        Assert.True(await proxy.TryStartAsync());
        try
        {
            var resp = await QueryUdpAsync(proxy.BoundPort, "search.brave.com", txId: 0x4102);

            Assert.Equal(["forcesafe.search.brave.com"], forwardedDomains);
            Assert.True(DnsWireCodec.TryParseQuestion(resp, out var respQuestion));
            Assert.Equal("search.brave.com", respQuestion!.QName);
            Assert.Equal(0x4102, respQuestion.TransactionId);
            Assert.Equal(UpstreamSentinelIpv4.GetAddressBytes(), resp[^4..]);
        }
        finally
        {
            await proxy.StopAsync();
        }
    }

    [Fact]
    public async Task SafeSearch_Disabled_ForwardsDuckDuckGoUnmodified()
    {
        var forwardedDomains = new List<string>();
        using var forwarder = new UpstreamDnsForwarder(NullLogger<UpstreamDnsForwarder>.Instance);
        await using var proxy = new LocalDnsProxyServer(
            forwarder,
            (pkt, q, ep, doh, ct) => FakeUpstreamResponder(forwardedDomains, pkt, q, ep, doh, ct),
            NullLogger<LocalDnsProxyServer>.Instance,
            listenPort: 0);

        var policy = DevicePolicyBundle.Default with
        {
            SafeSearchEnforced = false
        };
        proxy.UpdateRuntimePolicy(policy);

        Assert.True(await proxy.TryStartAsync());
        try
        {
            var resp = await QueryUdpAsync(proxy.BoundPort, "duckduckgo.com", txId: 0x4103);

            Assert.Equal(["duckduckgo.com"], forwardedDomains);
            Assert.True(DnsWireCodec.TryParseQuestion(resp, out var respQuestion));
            Assert.Equal("duckduckgo.com", respQuestion!.QName);
            Assert.Equal(UpstreamSentinelIpv4.GetAddressBytes(), resp[^4..]);
        }
        finally
        {
            await proxy.StopAsync();
        }
    }
}

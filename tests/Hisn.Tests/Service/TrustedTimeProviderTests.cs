using System.Buffers.Binary;
using Hisn.Service.Services;
using Xunit;

namespace Hisn.Tests.Service;

public class TrustedTimeProviderTests
{
    [Fact]
    public void ParseNtpTransmitTimestamp_ReturnsAccurateUtcDateTime()
    {
        var expectedUtc = new DateTimeOffset(2026, 12, 6, 15, 30, 0, TimeSpan.Zero);
        var unixSeconds = (ulong)expectedUtc.ToUnixTimeSeconds();
        var ntpSeconds = (uint)(unixSeconds + 2_208_988_800UL);

        var packet = new byte[48];
        packet[0] = 0x1C; // VN=3, Mode=4 (Server)
        packet[1] = 2;    // Stratum 2
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(40, 4), ntpSeconds);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(44, 4), 0x8000_0000u); // +500ms

        var ok = TrustedTimeProvider.TryParseNtpResponse(packet, out var parsed);
        Assert.True(ok);
        Assert.Equal(expectedUtc.AddMilliseconds(500), parsed);
    }

    [Fact]
    public void ParseNtpTransmitTimestamp_RejectsKissOfDeathStratumZeroOrTruncatedPacket()
    {
        var shortPacket = new byte[32];
        Assert.False(TrustedTimeProvider.TryParseNtpResponse(shortPacket, out _));

        var expectedUtc = new DateTimeOffset(2026, 12, 6, 15, 30, 0, TimeSpan.Zero);
        var ntpSeconds = (uint)((ulong)expectedUtc.ToUnixTimeSeconds() + 2_208_988_800UL);

        var kodPacket = new byte[48];
        kodPacket[0] = 0x1C;
        kodPacket[1] = 0; // Stratum 0 -> Kiss-o'-Death
        BinaryPrimitives.WriteUInt32BigEndian(kodPacket.AsSpan(40, 4), ntpSeconds);
        Assert.False(TrustedTimeProvider.TryParseNtpResponse(kodPacket, out _));

        var pre2025Packet = new byte[48];
        pre2025Packet[0] = 0x1C;
        pre2025Packet[1] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(pre2025Packet.AsSpan(40, 4), 2_208_988_800u + 1_000_000u); // 1970
        Assert.False(TrustedTimeProvider.TryParseNtpResponse(pre2025Packet, out _));
    }
}

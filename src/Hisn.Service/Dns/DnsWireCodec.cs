using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Hisn.Core.Validation;

namespace Hisn.Service.Dns;

public sealed record DnsQuestion(
    ushort TransactionId,
    string QName,
    ushort QType,
    ushort QClass,
    int QuestionEndOffset);

public static class DnsWireCodec
{
    public const ushort TypeA = 1;
    public const ushort TypeAaaa = 28;
    public const ushort TypeHttps = 65;

    private const int DnsHeaderLength = 12;
    private const int MaxDomainNameLength = 255;
    private const int MaxCompressionJumps = 16;

    public static bool TryParseQuestion(ReadOnlySpan<byte> packet, [NotNullWhen(true)] out DnsQuestion? question)
    {
        question = null;

        if (packet.Length < DnsHeaderLength)
        {
            return false;
        }

        var transactionId = BinaryPrimitives.ReadUInt16BigEndian(packet[0..2]);
        var qdCount = BinaryPrimitives.ReadUInt16BigEndian(packet[4..6]);
        if (qdCount < 1)
        {
            return false;
        }

        var pos = DnsHeaderLength;
        var nameEndOffset = -1;
        var jumped = false;
        var jumps = 0;
        var sb = new StringBuilder(64);

        while (true)
        {
            if (pos < 0 || pos >= packet.Length)
            {
                return false;
            }

            var len = packet[pos];
            if (len == 0)
            {
                if (!jumped)
                {
                    nameEndOffset = pos + 1;
                }
                break;
            }

            var tag = len & 0xC0;
            if (tag == 0xC0)
            {
                if (pos + 1 >= packet.Length)
                {
                    return false;
                }

                if (!jumped)
                {
                    nameEndOffset = pos + 2;
                    jumped = true;
                }

                if (++jumps > MaxCompressionJumps)
                {
                    return false;
                }

                var pointer = ((len & 0x3F) << 8) | packet[pos + 1];
                if (pointer < DnsHeaderLength || pointer >= packet.Length)
                {
                    return false;
                }

                pos = pointer;
                continue;
            }

            if (tag != 0)
            {
                return false;
            }

            if (pos + 1 + len > packet.Length)
            {
                return false;
            }

            if (sb.Length > 0)
            {
                if (sb.Length + 1 + len > MaxDomainNameLength)
                {
                    return false;
                }

                sb.Append('.');
            }
            else if (len > MaxDomainNameLength)
            {
                return false;
            }

            for (var i = 0; i < len; i++)
            {
                var b = packet[pos + 1 + i];
                if (b <= 0x20 || b >= 0x7F || b is (byte)'.' or (byte)'/' or (byte)'?' or (byte)'#' or (byte)'@' or (byte)':')
                {
                    return false;
                }

                var ch = (char)b;
                if (ch is >= 'A' and <= 'Z')
                {
                    ch = (char)(ch + 32);
                }
                sb.Append(ch);
            }

            pos += 1 + len;
        }

        if (nameEndOffset < 0 || nameEndOffset + 4 > packet.Length)
        {
            return false;
        }

        var qType = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(nameEndOffset, 2));
        var qClass = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(nameEndOffset + 2, 2));
        var questionEndOffset = nameEndOffset + 4;

        question = new DnsQuestion(
            TransactionId: transactionId,
            QName: sb.ToString().TrimEnd('.'),
            QType: qType,
            QClass: qClass,
            QuestionEndOffset: questionEndOffset);

        return true;
    }

    public static byte[] BuildSinkholeResponse(ReadOnlySpan<byte> queryPacket, DnsQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);

        return question.QType switch
        {
            TypeA => BuildSingleIpResponse(queryPacket, question, IPAddress.Any, ttlSeconds: 60),
            TypeAaaa => BuildSingleIpResponse(queryPacket, question, IPAddress.IPv6Any, ttlSeconds: 60),
            _ => BuildNoDataResponse(queryPacket, question)
        };
    }

    public static byte[] BuildStaticIpResponse(
        ReadOnlySpan<byte> queryPacket,
        DnsQuestion question,
        IPAddress ipAddress,
        uint ttlSeconds = 300)
    {
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(ipAddress);

        if (question.QType == TypeA && ipAddress.AddressFamily == AddressFamily.InterNetwork)
        {
            return BuildSingleIpResponse(queryPacket, question, ipAddress, ttlSeconds);
        }

        if (question.QType == TypeAaaa && ipAddress.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return BuildSingleIpResponse(queryPacket, question, ipAddress, ttlSeconds);
        }

        return BuildNoDataResponse(queryPacket, question);
    }

    public static byte[] BuildQueryPacketWithRewrittenQName(
        ReadOnlySpan<byte> originalQuery,
        DnsQuestion question,
        string targetQName)
    {
        ArgumentNullException.ThrowIfNull(question);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetQName);

        var trimmedTarget = targetQName.Trim().TrimEnd('.');
        var labels = trimmedTarget.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length == 0)
        {
            throw new ArgumentException("Target QNAME must contain at least one label.", nameof(targetQName));
        }

        var encodedNameLength = 1; // terminating 0-length label
        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63)
            {
                throw new ArgumentException($"Invalid DNS label length in '{targetQName}'.", nameof(targetQName));
            }

            encodedNameLength += 1 + label.Length;
        }

        var packet = new byte[DnsHeaderLength + encodedNameLength + 4];
        if (originalQuery.Length >= DnsHeaderLength)
        {
            originalQuery[..DnsHeaderLength].CopyTo(packet);
        }
        else
        {
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0, 2), question.TransactionId);
            packet[2] = 0x01; // RD=1
            packet[3] = 0x00;
        }

        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(4, 2), 1); // QDCOUNT = 1
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(6, 2), 0); // ANCOUNT = 0
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(8, 2), 0); // NSCOUNT = 0
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(10, 2), 0); // ARCOUNT = 0

        var offset = DnsHeaderLength;
        foreach (var label in labels)
        {
            packet[offset++] = (byte)label.Length;
            for (var i = 0; i < label.Length; i++)
            {
                packet[offset++] = (byte)label[i];
            }
        }

        packet[offset++] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(offset, 2), question.QType);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(offset + 2, 2), question.QClass == 0 ? (ushort)1 : question.QClass);
        return packet;
    }

    public static byte[] RewriteResponseQuestionToOriginal(
        ReadOnlySpan<byte> upstreamResponse,
        ReadOnlySpan<byte> originalQuery,
        DnsQuestion originalQuestion)
    {
        ArgumentNullException.ThrowIfNull(originalQuestion);

        if (upstreamResponse.Length < DnsHeaderLength
            || originalQuery.Length < originalQuestion.QuestionEndOffset
            || originalQuestion.QuestionEndOffset <= DnsHeaderLength
            || !TryParseQuestion(upstreamResponse, out var upstreamQuestion))
        {
            return upstreamResponse.ToArray();
        }

        var originalQuestionLength = originalQuestion.QuestionEndOffset - DnsHeaderLength;
        var anCount = BinaryPrimitives.ReadUInt16BigEndian(upstreamResponse[6..8]);

        using var ms = new MemoryStream(upstreamResponse.Length + originalQuestionLength);
        Span<byte> header = stackalloc byte[DnsHeaderLength];
        upstreamResponse[..DnsHeaderLength].CopyTo(header);
        BinaryPrimitives.WriteUInt16BigEndian(header[0..2], originalQuestion.TransactionId);
        BinaryPrimitives.WriteUInt16BigEndian(header[4..6], 1); // QDCOUNT = 1
        BinaryPrimitives.WriteUInt16BigEndian(header[8..10], 0); // NSCOUNT = 0
        BinaryPrimitives.WriteUInt16BigEndian(header[10..12], 0); // ARCOUNT = 0
        ms.Write(header);

        ms.Write(originalQuery.Slice(DnsHeaderLength, originalQuestionLength));

        var offset = upstreamQuestion.QuestionEndOffset;
        ushort writtenAnswers = 0;
        Span<byte> rrHeader = stackalloc byte[10];
        Span<byte> pointer = [0xC0, 0x0C];

        for (var i = 0; i < anCount && offset < upstreamResponse.Length; i++)
        {
            if (!TrySkipName(upstreamResponse, ref offset) || offset + 10 > upstreamResponse.Length)
            {
                break;
            }

            var rrType = BinaryPrimitives.ReadUInt16BigEndian(upstreamResponse.Slice(offset, 2));
            var rdLength = BinaryPrimitives.ReadUInt16BigEndian(upstreamResponse.Slice(offset + 8, 2));
            if (offset + 10 + rdLength > upstreamResponse.Length)
            {
                break;
            }

            // Copy only terminal address records (A / AAAA) whose RDATA contains raw IP bytes.
            // Records such as CNAME can embed 0xC0xx compression pointers that would break after question rewriting.
            var isCopyableAddressRecord =
                (rrType == TypeA && rdLength == 4) ||
                (rrType == TypeAaaa && rdLength == 16);

            if (isCopyableAddressRecord)
            {
                ms.Write(pointer);
                upstreamResponse.Slice(offset, 10).CopyTo(rrHeader);
                ms.Write(rrHeader);
                ms.Write(upstreamResponse.Slice(offset + 10, rdLength));
                writtenAnswers++;
            }

            offset += 10 + rdLength;
        }

        var result = ms.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(6, 2), writtenAnswers);
        return result;
    }

    public static bool DomainMatchesRule(
        string domain,
        string rule,
        bool stripRuleCommonSubdomains = true)
    {
        var normalizedDomain = NormalizeDomainRule(domain, stripCommonSubdomains: false);
        var normalizedRule = NormalizeDomainRule(rule, stripCommonSubdomains: stripRuleCommonSubdomains);

        if (normalizedDomain.Length == 0 || normalizedRule.Length == 0)
        {
            return false;
        }

        return normalizedDomain.Equals(normalizedRule, StringComparison.Ordinal)
            || normalizedDomain.EndsWith("." + normalizedRule, StringComparison.Ordinal);
    }

    public static string NormalizeDomainRule(string? input, bool stripCommonSubdomains = true)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var normalized = DomainInputAnalyzer.NormalizeDomain(
            input,
            out _,
            out _,
            stripCommonSubdomains: stripCommonSubdomains);
        return normalized.Trim('.').Trim();
    }

    public static bool IsSinkholeResponse(ReadOnlySpan<byte> responsePacket)
    {
        if (responsePacket.Length < DnsHeaderLength)
        {
            return false;
        }

        var qdCount = BinaryPrimitives.ReadUInt16BigEndian(responsePacket[4..6]);
        if (qdCount != 1)
        {
            return false;
        }

        var anCount = BinaryPrimitives.ReadUInt16BigEndian(responsePacket[6..8]);
        if (anCount == 0)
        {
            return false;
        }

        if (!TryParseQuestion(responsePacket, out var question))
        {
            return false;
        }

        var offset = question.QuestionEndOffset;
        for (var i = 0; i < anCount && offset < responsePacket.Length; i++)
        {
            if (!TrySkipName(responsePacket, ref offset) || offset + 10 > responsePacket.Length)
            {
                return false;
            }

            var rrType = BinaryPrimitives.ReadUInt16BigEndian(responsePacket.Slice(offset, 2));
            var rdLength = BinaryPrimitives.ReadUInt16BigEndian(responsePacket.Slice(offset + 8, 2));
            offset += 10;

            if (offset + rdLength > responsePacket.Length)
            {
                return false;
            }

            if (rrType == TypeA && rdLength == 4)
            {
                var rdata = responsePacket.Slice(offset, 4);
                if (rdata[0] == 0 && rdata[1] == 0 && rdata[2] == 0 && rdata[3] == 0)
                {
                    return true;
                }
            }
            else if (rrType == TypeAaaa && rdLength == 16)
            {
                var rdata = responsePacket.Slice(offset, 16);
                var allZero = true;
                for (var b = 0; b < 16; b++)
                {
                    if (rdata[b] != 0)
                    {
                        allZero = false;
                        break;
                    }
                }

                if (allZero)
                {
                    return true;
                }
            }

            offset += rdLength;
        }

        return false;
    }

    private static bool TrySkipName(ReadOnlySpan<byte> packet, ref int offset)
    {
        var safety = 0;
        while (offset < packet.Length && safety++ < 128)
        {
            var len = packet[offset];
            if (len == 0)
            {
                offset++;
                return true;
            }

            if ((len & 0xC0) == 0xC0)
            {
                if (offset + 2 > packet.Length)
                {
                    return false;
                }

                offset += 2;
                return true;
            }

            if ((len & 0xC0) != 0)
            {
                return false;
            }

            offset += 1 + len;
        }

        return false;
    }

    private static byte[] BuildSingleIpResponse(
        ReadOnlySpan<byte> queryPacket,
        DnsQuestion question,
        IPAddress ipAddress,
        uint ttlSeconds)
    {
        var questionLength = question.QuestionEndOffset - DnsHeaderLength;
        if (questionLength <= 0 || queryPacket.Length < question.QuestionEndOffset)
        {
            return BuildNoDataResponse(queryPacket, question);
        }

        var addrBytes = ipAddress.GetAddressBytes();
        var answerLength = 2 + 2 + 2 + 4 + 2 + addrBytes.Length;
        var response = new byte[DnsHeaderLength + questionLength + answerLength];

        WriteHeader(response, question.TransactionId, answerCount: 1);
        queryPacket.Slice(DnsHeaderLength, questionLength).CopyTo(response.AsSpan(DnsHeaderLength));

        var ansOffset = DnsHeaderLength + questionLength;
        response[ansOffset] = 0xC0;
        response[ansOffset + 1] = 0x0C;
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(ansOffset + 2, 2), question.QType);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(ansOffset + 4, 2), question.QClass == 0 ? (ushort)1 : question.QClass);
        BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(ansOffset + 6, 4), ttlSeconds);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(ansOffset + 10, 2), (ushort)addrBytes.Length);
        addrBytes.CopyTo(response.AsSpan(ansOffset + 12));

        return response;
    }

    private static byte[] BuildNoDataResponse(ReadOnlySpan<byte> queryPacket, DnsQuestion question)
    {
        var questionLength = Math.Max(0, question.QuestionEndOffset - DnsHeaderLength);
        if (queryPacket.Length < question.QuestionEndOffset)
        {
            questionLength = 0;
        }

        var response = new byte[DnsHeaderLength + questionLength];
        WriteHeader(response, question.TransactionId, answerCount: 0);
        if (questionLength > 0)
        {
            queryPacket.Slice(DnsHeaderLength, questionLength).CopyTo(response.AsSpan(DnsHeaderLength));
        }

        return response;
    }

    private static void WriteHeader(byte[] response, ushort transactionId, ushort answerCount)
    {
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(0, 2), transactionId);
        // Flags: QR=1, RD=1, RA=1, RCODE=0 (0x8180)
        response[2] = 0x81;
        response[3] = 0x80;
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(4, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(6, 2), answerCount);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(8, 2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(10, 2), 0);
    }
}

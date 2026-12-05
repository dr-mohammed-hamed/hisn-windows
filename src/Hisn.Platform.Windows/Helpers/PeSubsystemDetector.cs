using System.Buffers.Binary;

namespace Hisn.Platform.Windows.Helpers;

internal enum PeExecutableSubsystem
{
    Unknown = 0,
    WindowsGui = 2,
    WindowsCui = 3
}

internal static class PeSubsystemDetector
{
    private const ushort DosMagic = 0x5A4D; // "MZ"
    private const uint PeSignature = 0x00004550; // "PE\0\0"
    private const ushort Pe32OptionalMagic = 0x010B;
    private const ushort Pe32PlusOptionalMagic = 0x020B;
    private const int SubsystemOffsetInOptionalHeader = 68;

    public static PeExecutableSubsystem Detect(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return PeExecutableSubsystem.Unknown;
        }

        try
        {
            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 512,
                useAsync: false);

            return DetectFromStream(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return PeExecutableSubsystem.Unknown;
        }
    }

    internal static PeExecutableSubsystem DetectFromStream(Stream stream)
    {
        if (stream is null || !stream.CanRead || !stream.CanSeek || stream.Length < 64)
        {
            return PeExecutableSubsystem.Unknown;
        }

        Span<byte> dosHeader = stackalloc byte[64];
        stream.Position = 0;
        if (stream.Read(dosHeader) < 64)
        {
            return PeExecutableSubsystem.Unknown;
        }

        if (BinaryPrimitives.ReadUInt16LittleEndian(dosHeader[..2]) != DosMagic)
        {
            return PeExecutableSubsystem.Unknown;
        }

        var peHeaderOffset = BinaryPrimitives.ReadInt32LittleEndian(dosHeader.Slice(60, 4));
        if (peHeaderOffset < 64 || (long)peHeaderOffset + 24 + SubsystemOffsetInOptionalHeader + 2 > stream.Length)
        {
            return PeExecutableSubsystem.Unknown;
        }

        Span<byte> peAndOptionalHeader = stackalloc byte[24 + SubsystemOffsetInOptionalHeader + 2];
        stream.Position = peHeaderOffset;
        if (stream.Read(peAndOptionalHeader) < peAndOptionalHeader.Length)
        {
            return PeExecutableSubsystem.Unknown;
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(peAndOptionalHeader[..4]) != PeSignature)
        {
            return PeExecutableSubsystem.Unknown;
        }

        var optionalMagic = BinaryPrimitives.ReadUInt16LittleEndian(peAndOptionalHeader.Slice(24, 2));
        if (optionalMagic is not (Pe32OptionalMagic or Pe32PlusOptionalMagic))
        {
            return PeExecutableSubsystem.Unknown;
        }

        var subsystem = BinaryPrimitives.ReadUInt16LittleEndian(
            peAndOptionalHeader.Slice(24 + SubsystemOffsetInOptionalHeader, 2));

        return subsystem switch
        {
            2 => PeExecutableSubsystem.WindowsGui,
            3 => PeExecutableSubsystem.WindowsCui,
            _ => PeExecutableSubsystem.Unknown
        };
    }
}

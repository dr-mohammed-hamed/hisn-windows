using System.Security.Cryptography;
using System.Text.Json;
using Hisn.Core.Models;
using Hisn.Core.Security;
using Xunit;

namespace Hisn.Core.Tests;

public class SelfControlKeyFormatTests
{
    [Fact]
    public void CreateNewKeyFile_ProducesValidParseable256BitKey()
    {
        var fixedNow = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var (keyId, serialized) = SelfControlKeyFormat.CreateNewKeyFile(fixedNow);

        Assert.False(string.IsNullOrWhiteSpace(keyId));
        Assert.Equal(16, keyId.Length);

        var ok = SelfControlKeyFormat.TryParse(serialized, out var parsed, out var errorCode);
        Assert.True(ok);
        Assert.Null(errorCode);
        Assert.NotNull(parsed);
        try
        {
            Assert.Equal(keyId, parsed.KeyId);
            Assert.Equal(SelfControlKeyFormat.SecretLengthBytes, parsed.SecretBytes.Length);
            Assert.Equal(fixedNow, parsed.CreatedAtUtc);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(parsed.SecretBytes);
        }
    }

    [Fact]
    public void TryParse_RejectsEmptyOversizedCorruptOrWrongVersion()
    {
        Assert.False(SelfControlKeyFormat.TryParse(null, out _, out var emptyErr));
        Assert.Equal("KeyFileEmpty", emptyErr);

        Assert.False(SelfControlKeyFormat.TryParse("   ", out _, out var blankErr));
        Assert.Equal("KeyFileEmpty", blankErr);

        var oversized = new string('a', SelfControlKeyFormat.MaxFileSizeBytes + 1);
        Assert.False(SelfControlKeyFormat.TryParse(oversized, out _, out var sizeErr));
        Assert.Equal("KeyFileTooLarge", sizeErr);

        Assert.False(SelfControlKeyFormat.TryParse("{not-json", out _, out var corruptErr));
        Assert.Equal("KeyFileInvalidFormat", corruptErr);

        var wrongVersionJson = JsonSerializer.Serialize(new
        {
            format = SelfControlKeyFormat.FormatIdentifier,
            version = 99,
            keyId = "abcdef0123456789",
            secretBase64 = Convert.ToBase64String(new byte[32]),
            createdAtUtc = DateTimeOffset.UtcNow
        });
        Assert.False(SelfControlKeyFormat.TryParse(wrongVersionJson, out _, out var versionErr));
        Assert.Equal("KeyFileInvalidFormat", versionErr);

        var wrongFormatJson = JsonSerializer.Serialize(new
        {
            format = "other-format",
            version = 1,
            keyId = "abcdef0123456789",
            secretBase64 = Convert.ToBase64String(new byte[32]),
            createdAtUtc = DateTimeOffset.UtcNow
        });
        Assert.False(SelfControlKeyFormat.TryParse(wrongFormatJson, out _, out var formatErr));
        Assert.Equal("KeyFileInvalidFormat", formatErr);
    }

    [Fact]
    public void TryParse_RejectsWrongSecretLength()
    {
        var shortSecretJson = JsonSerializer.Serialize(new
        {
            format = SelfControlKeyFormat.FormatIdentifier,
            version = SelfControlKeyFormat.CurrentVersion,
            keyId = "abcdef0123456789",
            secretBase64 = Convert.ToBase64String(new byte[16]),
            createdAtUtc = DateTimeOffset.UtcNow
        });

        Assert.False(SelfControlKeyFormat.TryParse(shortSecretJson, out var parsed, out var errorCode));
        Assert.Null(parsed);
        Assert.Equal("KeyFileInvalidFormat", errorCode);
    }

    [Fact]
    public void ContentMatchesKeyId_ReturnsTrueOnlyForMatchingKey()
    {
        var (keyId, serialized) = SelfControlKeyFormat.CreateNewKeyFile();

        Assert.True(SelfControlKeyFormat.ContentMatchesKeyId(serialized, keyId));
        Assert.True(SelfControlKeyFormat.ContentMatchesKeyId(serialized, keyId.ToUpperInvariant()));
        Assert.False(SelfControlKeyFormat.ContentMatchesKeyId(serialized, "0000000000000000"));
        Assert.False(SelfControlKeyFormat.ContentMatchesKeyId(serialized, ""));
        Assert.False(SelfControlKeyFormat.ContentMatchesKeyId("invalid", keyId));
    }
}

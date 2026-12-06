using System.Security.Cryptography;
using System.Text.Json;
using Hisn.Core.Models;

namespace Hisn.Core.Security;

public static class SelfControlKeyFormat
{
    public const string FileExtension = ".hisnkey";
    public const string FormatIdentifier = "hisn-self-control-key";
    public const int CurrentVersion = 1;
    public const int SecretLengthBytes = 32; // 256-bit CSPRNG secret
    public const int MaxFileSizeBytes = 4096;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public static (string KeyId, string SerializedContent) CreateNewKeyFile(DateTimeOffset? createdAtUtc = null)
    {
        var keyId = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        var secret = RandomNumberGenerator.GetBytes(SecretLengthBytes);
        try
        {
            var doc = new SelfControlKeyFileDocument(
                Format: FormatIdentifier,
                Version: CurrentVersion,
                KeyId: keyId,
                SecretBase64: Convert.ToBase64String(secret),
                CreatedAtUtc: (createdAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime());

            return (keyId, JsonSerializer.Serialize(doc, SerializerOptions));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    public static bool TryParse(string? rawContent, out ParsedSelfControlKey? parsed, out string? errorCode)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            errorCode = "KeyFileEmpty";
            return false;
        }

        if (rawContent.Length > MaxFileSizeBytes)
        {
            errorCode = "KeyFileTooLarge";
            return false;
        }

        SelfControlKeyFileDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize<SelfControlKeyFileDocument>(rawContent.Trim(), SerializerOptions);
        }
        catch (JsonException)
        {
            errorCode = "KeyFileInvalidFormat";
            return false;
        }

        if (doc is null ||
            !string.Equals(doc.Format, FormatIdentifier, StringComparison.Ordinal) ||
            doc.Version != CurrentVersion ||
            string.IsNullOrWhiteSpace(doc.KeyId) ||
            doc.KeyId.Length is < 8 or > 64 ||
            string.IsNullOrWhiteSpace(doc.SecretBase64))
        {
            errorCode = "KeyFileInvalidFormat";
            return false;
        }

        byte[] secretBytes;
        try
        {
            secretBytes = Convert.FromBase64String(doc.SecretBase64.Trim());
        }
        catch (FormatException)
        {
            errorCode = "KeyFileInvalidFormat";
            return false;
        }

        if (secretBytes.Length != SecretLengthBytes)
        {
            CryptographicOperations.ZeroMemory(secretBytes);
            errorCode = "KeyFileInvalidFormat";
            return false;
        }

        parsed = new ParsedSelfControlKey(doc.KeyId.Trim(), secretBytes, doc.CreatedAtUtc);
        errorCode = null;
        return true;
    }

    public static bool ContentMatchesKeyId(string? rawContent, string expectedKeyId)
    {
        if (string.IsNullOrWhiteSpace(expectedKeyId) || !TryParse(rawContent, out var parsed, out _) || parsed is null)
        {
            return false;
        }

        try
        {
            return string.Equals(parsed.KeyId, expectedKeyId.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(parsed.SecretBytes);
        }
    }
}

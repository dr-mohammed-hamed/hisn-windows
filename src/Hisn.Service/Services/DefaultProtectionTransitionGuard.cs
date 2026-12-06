using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Hisn.Core.Contracts;
using Hisn.Core.Models;
using Hisn.Data.Database;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Service.Services;

public sealed class DefaultProtectionTransitionGuard : IProtectionTransitionGuard
{
    private readonly object _syncRoot = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _consumedTokens = new();
    private readonly byte[] _secretKey;
    private readonly long _anchorTick64;
    private readonly DateTimeOffset _anchorUtc;
    private long _transitionUntilTicks;
    private int _activeTransitionCount;

    private const string HmacPurpose = "HisnTransitionHmacKey";

    public DefaultProtectionTransitionGuard(
        SqliteConnectionFactory? connectionFactory = null,
        byte[]? secretKey = null,
        ISafeLockStateAnchorGateway? anchorGateway = null)
    {
        _anchorTick64 = Environment.TickCount64;
        _anchorUtc = DateTimeOffset.UtcNow;

        if (secretKey is not null)
        {
            if (secretKey.Length != 32)
            {
                throw new ArgumentException("HMAC secret key must be 32 bytes.", nameof(secretKey));
            }

            _secretKey = [.. secretKey];
        }
        else
        {
            var dbPath = connectionFactory?.DatabasePath ?? SqliteConnectionFactory.GetDefaultDatabasePath();
            var directory = Path.GetDirectoryName(dbPath) ?? AppContext.BaseDirectory;
            _secretKey = LoadOrCreateSecretKey(Path.Combine(directory, "hmac.key"), anchorGateway);
        }
    }

    public bool IsTransitionActive
    {
        get
        {
            var nowTicks = Environment.TickCount64;
            lock (_syncRoot)
            {
                return _activeTransitionCount > 0 || nowTicks < _transitionUntilTicks;
            }
        }
    }

    public TimeSpan SettleWindow => TimeSpan.FromSeconds(5);

    public IDisposable BeginTransition(string reason, TimeSpan? customWindow = null)
    {
        var duration = customWindow ?? SettleWindow;
        var candidateUntil = Environment.TickCount64 + Math.Max(0, (long)duration.TotalMilliseconds);
        lock (_syncRoot)
        {
            _activeTransitionCount++;
            if (candidateUntil > _transitionUntilTicks)
            {
                _transitionUntilTicks = candidateUntil;
            }
        }

        return new TransitionScope(this);
    }

    public ProtectionTransitionToken IssueSignedToken(string initiator, string reason, TimeSpan validity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(initiator);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        var tokenId = Guid.NewGuid();
        var monotonicNowUtc = GetMonotonicUtcNow();
        var wallUtc = DateTimeOffset.UtcNow;
        var issuedAtUtc = wallUtc > monotonicNowUtc ? wallUtc : monotonicNowUtc;
        var expiresAtUtc = issuedAtUtc.Add(validity);
        var signature = ComputeSignature(tokenId, initiator, reason, issuedAtUtc, expiresAtUtc);

        return new ProtectionTransitionToken(
            TokenId: tokenId,
            Initiator: initiator,
            Reason: reason,
            IssuedAtUtc: issuedAtUtc,
            ExpiresAtUtc: expiresAtUtc,
            Signature: signature);
    }

    public bool ValidateTransitionToken(ProtectionTransitionToken token, DateTimeOffset currentTimeUtc)
    {
        ArgumentNullException.ThrowIfNull(token);

        if (_consumedTokens.ContainsKey(token.TokenId))
        {
            return false;
        }

        var monotonicNowUtc = GetMonotonicUtcNow();
        var effectiveNowUtc = currentTimeUtc > monotonicNowUtc ? currentTimeUtc : monotonicNowUtc;

        if (token.IsExpired(effectiveNowUtc) ||
            token.IssuedAtUtc > effectiveNowUtc.AddMinutes(1) ||
            string.IsNullOrWhiteSpace(token.Signature))
        {
            return false;
        }

        Span<byte> providedSignature = stackalloc byte[32];
        if (!Convert.TryFromBase64String(token.Signature, providedSignature, out var bytesWritten) || bytesWritten != 32)
        {
            return false;
        }

        var payload = BuildPayload(token.TokenId, token.Initiator, token.Reason, token.IssuedAtUtc, token.ExpiresAtUtc);
        Span<byte> expectedSignature = stackalloc byte[32];
        HMACSHA256.HashData(_secretKey, Encoding.UTF8.GetBytes(payload), expectedSignature);

        return CryptographicOperations.FixedTimeEquals(providedSignature, expectedSignature);
    }

    public bool TryConsumeTransitionToken(ProtectionTransitionToken token, DateTimeOffset currentTimeUtc)
    {
        if (!ValidateTransitionToken(token, currentTimeUtc))
        {
            return false;
        }

        PruneExpiredConsumedTokens(currentTimeUtc);
        return _consumedTokens.TryAdd(token.TokenId, token.ExpiresAtUtc);
    }

    public string ComputeDataHmacBase64(string canonicalPayload)
    {
        ArgumentNullException.ThrowIfNull(canonicalPayload);
        var hash = HMACSHA256.HashData(_secretKey, Encoding.UTF8.GetBytes(canonicalPayload));
        return Convert.ToBase64String(hash);
    }

    public bool VerifyDataHmacBase64(string canonicalPayload, string? expectedHmacBase64)
    {
        ArgumentNullException.ThrowIfNull(canonicalPayload);
        if (string.IsNullOrWhiteSpace(expectedHmacBase64))
        {
            return false;
        }

        Span<byte> provided = stackalloc byte[32];
        if (!Convert.TryFromBase64String(expectedHmacBase64, provided, out var bytesWritten) || bytesWritten != 32)
        {
            return false;
        }

        Span<byte> expected = stackalloc byte[32];
        HMACSHA256.HashData(_secretKey, Encoding.UTF8.GetBytes(canonicalPayload), expected);
        return CryptographicOperations.FixedTimeEquals(provided, expected);
    }

    private void PruneExpiredConsumedTokens(DateTimeOffset nowUtc)
    {
        if (_consumedTokens.Count < 64)
        {
            return;
        }

        foreach (var entry in _consumedTokens)
        {
            if (entry.Value <= nowUtc)
            {
                _consumedTokens.TryRemove(entry.Key, out _);
            }
        }
    }

    private DateTimeOffset GetMonotonicUtcNow()
    {
        var elapsedMs = Math.Max(0, Environment.TickCount64 - _anchorTick64);
        return _anchorUtc.AddMilliseconds(elapsedMs);
    }

    private string ComputeSignature(
        Guid tokenId,
        string initiator,
        string reason,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset expiresAtUtc)
    {
        var payload = BuildPayload(tokenId, initiator, reason, issuedAtUtc, expiresAtUtc);
        var hash = HMACSHA256.HashData(_secretKey, Encoding.UTF8.GetBytes(payload));
        return Convert.ToBase64String(hash);
    }

    private static string BuildPayload(
        Guid tokenId,
        string initiator,
        string reason,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset expiresAtUtc)
    {
        return $"{tokenId:N}|{initiator}|{reason}|{issuedAtUtc.ToUnixTimeSeconds()}|{expiresAtUtc.ToUnixTimeSeconds()}";
    }

    private static byte[] LoadOrCreateSecretKey(string keyPath, ISafeLockStateAnchorGateway? anchorGateway)
    {
        var directory = Path.GetDirectoryName(keyPath);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var dpapiKeyPath = keyPath + ".dpapi";
        if (anchorGateway is not null)
        {
            if (File.Exists(dpapiKeyPath))
            {
                var protectedBytes = File.ReadAllBytes(dpapiKeyPath);
                var unprotected = anchorGateway.UnprotectBytes(protectedBytes, HmacPurpose);
                if (unprotected is not { Length: 32 })
                {
                    throw new CryptographicException("Failed to decrypt existing HMAC key.");
                }

                return unprotected;
            }

            if (File.Exists(keyPath))
            {
                var legacyPlain = File.ReadAllBytes(keyPath);
                if (legacyPlain.Length == 32)
                {
                    var protectedLegacy = anchorGateway.ProtectBytes(legacyPlain, HmacPurpose);
                    File.WriteAllBytes(dpapiKeyPath, protectedLegacy);
                    try
                    {
                        File.Delete(keyPath);
                    }
                    catch
                    {
                        // Best-effort cleanup of legacy plaintext key
                    }

                    return legacyPlain;
                }
            }

            var generatedProtected = RandomNumberGenerator.GetBytes(32);
            var wrapped = anchorGateway.ProtectBytes(generatedProtected, HmacPurpose);
            File.WriteAllBytes(dpapiKeyPath, wrapped);
            return generatedProtected;
        }

        if (File.Exists(keyPath))
        {
            var existing = File.ReadAllBytes(keyPath);
            if (existing.Length == 32)
            {
                return existing;
            }
        }

        var generated = RandomNumberGenerator.GetBytes(32);
        File.WriteAllBytes(keyPath, generated);
        return generated;
    }

    private void EndTransition()
    {
        lock (_syncRoot)
        {
            if (_activeTransitionCount > 0)
            {
                _activeTransitionCount--;
            }
        }
    }

    private sealed class TransitionScope : IDisposable
    {
        private readonly DefaultProtectionTransitionGuard _guard;
        private int _disposed;

        public TransitionScope(DefaultProtectionTransitionGuard guard)
        {
            _guard = guard;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _guard.EndTransition();
            }
        }
    }
}

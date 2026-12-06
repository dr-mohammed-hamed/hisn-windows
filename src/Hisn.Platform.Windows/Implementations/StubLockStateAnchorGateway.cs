using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class StubLockStateAnchorGateway : ISafeLockStateAnchorGateway
{
    private static readonly byte[] Marker = "HSND"u8.ToArray();
    private readonly object _sync = new();
    private LockStateAnchorSnapshot? _snapshot;

    public int EnforceAclCalls { get; private set; }
    public int DeleteAnchorCalls { get; private set; }

    public byte[] ProtectBytes(byte[] plainBytes, string purpose)
    {
        ArgumentNullException.ThrowIfNull(plainBytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);

        var protectedBytes = new byte[Marker.Length + plainBytes.Length];
        Buffer.BlockCopy(Marker, 0, protectedBytes, 0, Marker.Length);
        Buffer.BlockCopy(plainBytes, 0, protectedBytes, Marker.Length, plainBytes.Length);
        return protectedBytes;
    }

    public byte[]? UnprotectBytes(byte[] protectedBytes, string purpose)
    {
        ArgumentNullException.ThrowIfNull(protectedBytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);

        if (protectedBytes.Length < Marker.Length ||
            !protectedBytes.AsSpan(0, Marker.Length).SequenceEqual(Marker))
        {
            return null;
        }

        var plainBytes = new byte[protectedBytes.Length - Marker.Length];
        Buffer.BlockCopy(protectedBytes, Marker.Length, plainBytes, 0, plainBytes.Length);
        return plainBytes;
    }

    public Task<LockStateAnchorSnapshot?> ReadAnchorAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            return Task.FromResult(_snapshot);
        }
    }

    public Task<ShieldResult> WriteAnchorAsync(LockStateAnchorSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            _snapshot = snapshot;
            return Task.FromResult(ShieldResult.Ok(nameof(StubLockStateAnchorGateway)));
        }
    }

    public Task<ShieldResult> EnforceAnchorAclAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            EnforceAclCalls++;
            return Task.FromResult(ShieldResult.Ok(nameof(StubLockStateAnchorGateway)));
        }
    }

    public Task<ShieldResult> DeleteAnchorForAuthorizedUninstallAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            _snapshot = null;
            DeleteAnchorCalls++;
            return Task.FromResult(ShieldResult.Ok(nameof(StubLockStateAnchorGateway)));
        }
    }
}

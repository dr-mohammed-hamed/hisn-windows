using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class StubAppFirewallWfpGateway : ISafeAppFirewallWfpGateway
{
    private readonly object _syncRoot = new();
    private bool _isRegistered;
    private string[] _immutableAllowPaths = [];
    private string[] _allowedPaths = [];
    private string[] _blockedPaths = [];
    private bool _blockNewAppsByDefault;

    public Task<ShieldResult> ApplyAppFirewallFiltersAsync(
        IReadOnlyList<string> immutableAllowPaths,
        IReadOnlyList<string> allowedPaths,
        IReadOnlyList<string> blockedPaths,
        bool blockNewAppsByDefault,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(immutableAllowPaths);
        ArgumentNullException.ThrowIfNull(allowedPaths);
        ArgumentNullException.ThrowIfNull(blockedPaths);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            _isRegistered = true;
            _immutableAllowPaths = [.. immutableAllowPaths];
            _allowedPaths = [.. allowedPaths];
            _blockedPaths = [.. blockedPaths];
            _blockNewAppsByDefault = blockNewAppsByDefault;
        }

        return Task.FromResult(ShieldResult.Ok("WFP-App-Firewall-Stub"));
    }

    public Task<ShieldResult> RemoveAppFirewallFiltersAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            _isRegistered = false;
            _immutableAllowPaths = [];
            _allowedPaths = [];
            _blockedPaths = [];
            _blockNewAppsByDefault = false;
        }

        return Task.FromResult(ShieldResult.Ok("WFP-App-Firewall-Stub"));
    }

    public Task<bool> AreAppFirewallFiltersRegisteredAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            return Task.FromResult(_isRegistered);
        }
    }

    public Task<bool> VerifyAppFirewallFiltersAsync(
        IReadOnlyList<string> immutableAllowPaths,
        IReadOnlyList<string> allowedPaths,
        IReadOnlyList<string> blockedPaths,
        bool blockNewAppsByDefault,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(immutableAllowPaths);
        ArgumentNullException.ThrowIfNull(allowedPaths);
        ArgumentNullException.ThrowIfNull(blockedPaths);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            var matches = _isRegistered
                && _blockNewAppsByDefault == blockNewAppsByDefault
                && _immutableAllowPaths.SequenceEqual(immutableAllowPaths, StringComparer.OrdinalIgnoreCase)
                && _allowedPaths.SequenceEqual(allowedPaths, StringComparer.OrdinalIgnoreCase)
                && _blockedPaths.SequenceEqual(blockedPaths, StringComparer.OrdinalIgnoreCase);
            return Task.FromResult(matches);
        }
    }
}

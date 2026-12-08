using Hisn.Core.Contracts;
using Hisn.Core.Models;

namespace Hisn.Core.Engine;

public sealed class ProtectionEngine : IDisposable
{
    private readonly IEnumerable<IProtectionShield> _shields;
    private readonly IProtectionTransitionGuard _transitionGuard;
    private readonly IBlackBoxRecorder _recorder;
    private readonly ITrustedTimeProvider? _trustedTimeProvider;
    private readonly SemaphoreSlim _policyLock = new(1, 1);
    private DevicePolicyBundle _currentPolicy;
    private int _bootstrapped;

    public ProtectionEngine(
        IEnumerable<IProtectionShield> shields,
        IProtectionTransitionGuard transitionGuard,
        IBlackBoxRecorder recorder,
        DevicePolicyBundle? initialPolicy = null,
        ITrustedTimeProvider? trustedTimeProvider = null)
    {
        _shields = shields ?? throw new ArgumentNullException(nameof(shields));
        _transitionGuard = transitionGuard ?? throw new ArgumentNullException(nameof(transitionGuard));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _currentPolicy = initialPolicy ?? DevicePolicyBundle.Default;
        _trustedTimeProvider = trustedTimeProvider;
    }

    public DevicePolicyBundle CurrentPolicy => Volatile.Read(ref _currentPolicy);

    public event EventHandler<DevicePolicyBundle>? PolicyChanged;

    public static bool IsWeakeningTransition(DevicePolicyBundle current, DevicePolicyBundle next)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(next);

        var currentNet = current.EffectiveNetworkShield;
        var nextNet = next.EffectiveNetworkShield;
        var currentBrowser = current.EffectiveBrowserShield;
        var nextBrowser = next.EffectiveBrowserShield;
        var currentCurfew = current.CurfewConfig ?? CurfewConfig.Default;
        var nextCurfew = next.CurfewConfig ?? CurfewConfig.Default;
        var currentWaqfa = current.WaqfaConfig ?? WaqfaConfig.Default;
        var nextWaqfa = next.WaqfaConfig ?? WaqfaConfig.Default;
        var currentLocalDns = current.EffectiveLocalDns;
        var nextLocalDns = next.EffectiveLocalDns;
        var currentProc = current.EffectiveProcessGuard;
        var nextProc = next.EffectiveProcessGuard;
        var currentAppFw = current.EffectiveAppFirewall;
        var nextAppFw = next.EffectiveAppFirewall;

        return (current.DnsProtectionMode != DnsProtectionMode.Off && next.DnsProtectionMode == DnsProtectionMode.Off)
            || (current.DnsProtectionMode == DnsProtectionMode.FamilyEnforced && next.DnsProtectionMode == DnsProtectionMode.Custom)
            || (current.FamilyDnsProvider != FamilyDnsProvider.Custom && next.FamilyDnsProvider == FamilyDnsProvider.Custom)
            || (current.BrowserIncognitoBlocked && !next.BrowserIncognitoBlocked)
            || (current.SafeSearchEnforced && !next.SafeSearchEnforced)
            || next.YouTubeRestrictedLevel < current.YouTubeRestrictedLevel
            || next.TamperProtectionLevel < current.TamperProtectionLevel
            || (currentCurfew.Enabled && !nextCurfew.Enabled)
            || (currentCurfew.Enabled && nextCurfew.Enabled &&
                (nextCurfew.GraceMinutes > currentCurfew.GraceMinutes
                 || nextCurfew.StartTime != currentCurfew.StartTime
                 || nextCurfew.EndTime != currentCurfew.EndTime))
            || (currentWaqfa.Enabled && !nextWaqfa.Enabled)
            || (currentWaqfa.Enabled && nextWaqfa.Enabled &&
                (nextWaqfa.SessionDurationMinutes > currentWaqfa.SessionDurationMinutes
                 || nextWaqfa.PauseDurationMinutes < currentWaqfa.PauseDurationMinutes
                 || (currentWaqfa.EnforceNonClosableOverlay && !nextWaqfa.EnforceNonClosableOverlay)))
            || (currentNet.BlockDirectDnsPort53 && !nextNet.BlockDirectDnsPort53)
            || (currentNet.BlockDnsOverTlsPort853 && !nextNet.BlockDnsOverTlsPort853)
            || (currentNet.BlockKnownPublicDohServers && !nextNet.BlockKnownPublicDohServers)
            || (currentNet.BlockCommonVpnPorts && !nextNet.BlockCommonVpnPorts)
            || (!currentNet.AllowPrivateLanSubnets && nextNet.AllowPrivateLanSubnets)
            || (currentNet.AutoHealNetworkChanges && !nextNet.AutoHealNetworkChanges)
            || (currentBrowser.EnforceDohDisabled && !nextBrowser.EnforceDohDisabled)
            || (currentBrowser.BlockGuestModeAndProfileCreation && !nextBrowser.BlockGuestModeAndProfileCreation)
            || (currentBrowser.ForceDirectProxy && !nextBrowser.ForceDirectProxy)
            || (currentBrowser.BlockKnownVpnExtensions && !nextBrowser.BlockKnownVpnExtensions)
            || (currentBrowser.BlockBraveTor && !nextBrowser.BlockBraveTor)
            || (currentBrowser.AutoHealRegistryTampering && !nextBrowser.AutoHealRegistryTampering)
            || (currentBrowser.BlockQuicProtocol && !nextBrowser.BlockQuicProtocol)
            || (currentLocalDns.Enabled && !nextLocalDns.Enabled)
            || (currentLocalDns.UseUpstreamDoh && !nextLocalDns.UseUpstreamDoh)
            || (currentLocalDns.EnforceUniversalSafeSearchDns && !nextLocalDns.EnforceUniversalSafeSearchDns)
            || (currentProc.Enabled && !nextProc.Enabled)
            || (currentProc.BlockTorBrowsers && !nextProc.BlockTorBrowsers)
            || (currentProc.BlockKnownBypassTools && !nextProc.BlockKnownBypassTools)
            || currentProc.CustomBlockedProcessNames.Except(nextProc.CustomBlockedProcessNames, StringComparer.OrdinalIgnoreCase).Any()
            || nextProc.AllowlistedProcessNames.Except(currentProc.AllowlistedProcessNames, StringComparer.OrdinalIgnoreCase).Any()
            || currentBrowser.CustomBlockedExtensionIds.Except(nextBrowser.CustomBlockedExtensionIds, StringComparer.OrdinalIgnoreCase).Any()
            || current.CustomBlocklist.Except(next.CustomBlocklist, StringComparer.OrdinalIgnoreCase).Any()
            || current.BlockedServiceIds.Except(next.BlockedServiceIds, StringComparer.OrdinalIgnoreCase).Any()
            || next.CustomAllowlist.Except(current.CustomAllowlist, StringComparer.OrdinalIgnoreCase).Any()
            || IsAppFirewallWeakening(currentAppFw, nextAppFw);
    }

    private static bool IsAppFirewallWeakening(AppFirewallConfig current, AppFirewallConfig next)
    {
        if ((current.Enabled && !next.Enabled) ||
            (current.BlockNewAppsByDefault && !next.BlockNewAppsByDefault) ||
            (current.EnforceSignaturePinning && !next.EnforceSignaturePinning))
        {
            return true;
        }

        var currentAllowedByPath = current.Rules
            .Where(static r => r.IsAllowed)
            .GroupBy(static r => r.NormalizedPath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static g => g.Key, static g => g.First(), StringComparer.OrdinalIgnoreCase);

        if (!next.BlockNewAppsByDefault)
        {
            var nextRulePaths = next.Rules
                .Select(static r => r.NormalizedPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (current.Rules.Any(r => !r.IsAllowed && !nextRulePaths.Contains(r.NormalizedPath)))
            {
                return true;
            }
        }

        foreach (var nextRule in next.Rules)
        {
            if (!nextRule.IsAllowed)
            {
                continue;
            }

            if (!currentAllowedByPath.TryGetValue(nextRule.NormalizedPath, out var currentRule))
            {
                return true;
            }

            if (current.EnforceSignaturePinning
                && !string.IsNullOrWhiteSpace(currentRule.PinnedPublisher)
                && !string.Equals(currentRule.PinnedPublisher, nextRule.PinnedPublisher, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public async Task ExecuteUnderPolicyLockAsync(
        Func<DevicePolicyBundle, CancellationToken, Task> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);

        await _policyLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await action(_currentPolicy, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _policyLock.Release();
        }
    }

    /// <summary>
    /// Applies the persisted startup policy once during service boot without treating
    /// deviations from <see cref="DevicePolicyBundle.Default"/> as unauthorized weakening.
    /// Subsequent calls throw <see cref="InvalidOperationException"/>.
    /// </summary>
    public async Task<IReadOnlyList<ShieldResult>> BootstrapPolicyAsync(
        DevicePolicyBundle persistedPolicy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(persistedPolicy);

        if (Interlocked.CompareExchange(ref _bootstrapped, 1, 0) != 0)
        {
            throw new InvalidOperationException("ProtectionEngine.BootstrapPolicyAsync may only be invoked once during startup.");
        }

        DevicePolicyBundle? updatedPolicy = null;
        await _policyLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Volatile.Write(ref _currentPolicy, persistedPolicy);
            updatedPolicy = persistedPolicy;
            using var transition = _transitionGuard.BeginTransition("BootstrapPolicy");
            return await ApplyShieldsCoreAsync(persistedPolicy, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _policyLock.Release();
            if (updatedPolicy is not null)
            {
                PolicyChanged?.Invoke(this, updatedPolicy);
            }
        }
    }

    public async Task<IReadOnlyList<ShieldResult>> ApplyPolicyAsync(
        DevicePolicyBundle newPolicy,
        ProtectionTransitionToken? token = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(newPolicy);

        DevicePolicyBundle? updatedPolicy = null;
        await _policyLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsWeakeningTransition(_currentPolicy, newPolicy) &&
                (token is null || !_transitionGuard.TryConsumeTransitionToken(token, await GetNowUtcAsync(cancellationToken).ConfigureAwait(false))))
            {
                await _recorder.RecordTamperAttemptAsync(
                    "ProtectionEngine",
                    "Blocked unauthorized attempt to weaken protection policy.",
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                return [ShieldResult.Fail("ProtectionEngine", "Unauthorized policy weakening requires a valid transition token.", errorCode: "TransitionTokenRequired")];
            }

            using var transition = _transitionGuard.BeginTransition("ApplyPolicy");
            var results = await ApplyShieldsCoreAsync(newPolicy, cancellationToken).ConfigureAwait(false);

            if (results.All(r => r.Success))
            {
                Volatile.Write(ref _currentPolicy, newPolicy);
                updatedPolicy = newPolicy;
            }

            return results;
        }
        finally
        {
            _policyLock.Release();
            if (updatedPolicy is not null)
            {
                PolicyChanged?.Invoke(this, updatedPolicy);
            }
        }
    }

    private async Task<IReadOnlyList<ShieldResult>> ApplyShieldsCoreAsync(
        DevicePolicyBundle targetPolicy,
        CancellationToken cancellationToken)
    {
        var results = new List<ShieldResult>();

        foreach (var shield in _shields)
        {
            try
            {
                var result = await shield.ApplyAsync(targetPolicy, cancellationToken).ConfigureAwait(false);
                results.Add(result);

                if (!result.Success)
                {
                    await _recorder.RecordEventAsync(
                        DiagnosticSeverity.Error,
                        shield.Name,
                        $"Failed to apply shield policy: {result.ErrorMessage}",
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var failure = ShieldResult.Fail(shield.Name, ex.Message);
                results.Add(failure);
                await _recorder.RecordEventAsync(
                    DiagnosticSeverity.Error,
                    shield.Name,
                    $"Unhandled exception applying shield: {ex}",
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }

        return results;
    }

    public async Task<IReadOnlyList<ShieldStatus>> GetShieldStatusesAsync(CancellationToken cancellationToken = default)
    {
        await _policyLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var statuses = new List<ShieldStatus>();
            foreach (var shield in _shields)
            {
                try
                {
                    var status = await shield.CheckStatusAsync(cancellationToken).ConfigureAwait(false);
                    statuses.Add(status);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    statuses.Add(new ShieldStatus(
                        ShieldName: shield.Name,
                        State: ShieldState.Error,
                        Details: ex.Message,
                        LastCheckedUtc: DateTimeOffset.UtcNow));
                }
            }

            return statuses.AsReadOnly();
        }
        finally
        {
            _policyLock.Release();
        }
    }

    public async Task<IReadOnlyList<ShieldResult>> RollbackAllAsync(
        ProtectionTransitionToken token,
        CancellationToken cancellationToken = default)
    {
        await _policyLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (token is null || !_transitionGuard.TryConsumeTransitionToken(token, await GetNowUtcAsync(cancellationToken).ConfigureAwait(false)))
            {
                await _recorder.RecordTamperAttemptAsync(
                    "ProtectionEngine",
                    "Blocked unauthorized emergency rollback attempt.",
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                return [ShieldResult.Fail("ProtectionEngine", "Unauthorized emergency rollback rejected.")];
            }

            using var transition = _transitionGuard.BeginTransition("EmergencyRollback");
            var results = new List<ShieldResult>();

            foreach (var shield in _shields)
            {
                try
                {
                    var result = await shield.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    results.Add(result);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    results.Add(ShieldResult.Fail(shield.Name, ex.Message));
                }
            }

            DevicePolicyBundle? updatedPolicy = null;
            if (results.All(r => r.Success))
            {
                updatedPolicy = _currentPolicy with
                {
                    DnsProtectionMode = DnsProtectionMode.Off,
                    AppFirewall = _currentPolicy.EffectiveAppFirewall with { Enabled = false },
                    Version = _currentPolicy.Version + 1,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                };
                Volatile.Write(ref _currentPolicy, updatedPolicy);
            }

            return results;
        }
        finally
        {
            _policyLock.Release();
            if (_currentPolicy is { DnsProtectionMode: DnsProtectionMode.Off } rolledBackPolicy)
            {
                PolicyChanged?.Invoke(this, rolledBackPolicy);
            }
        }
    }

    public void Dispose()
    {
        _policyLock.Dispose();
    }

    private Task<DateTimeOffset> GetNowUtcAsync(CancellationToken cancellationToken) =>
        _trustedTimeProvider is not null
            ? _trustedTimeProvider.GetCurrentTimeUtcAsync(cancellationToken)
            : Task.FromResult(DateTimeOffset.UtcNow);
}

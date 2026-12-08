using Hisn.Core.Contracts;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Data;
using Hisn.Platform.Windows.Gateways;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hisn.Service.Shields;

public sealed class AppFirewallShield : IProtectionShield
{
    private readonly ISafeAppFirewallWfpGateway _wfpGateway;
    private readonly ISafeAppSignatureVerifier _signatureVerifier;
    private readonly IBlackBoxRecorder? _recorder;
    private readonly ILogger<AppFirewallShield>? _logger;
    private readonly Func<IReadOnlyList<string>>? _immutablePathsProvider;

    private DevicePolicyBundle _activePolicy = DevicePolicyBundle.Default;
    private volatile bool _isActive;

    [ActivatorUtilitiesConstructor]
    public AppFirewallShield(
        ISafeAppFirewallWfpGateway wfpGateway,
        ISafeAppSignatureVerifier signatureVerifier,
        IBlackBoxRecorder? recorder = null,
        ILogger<AppFirewallShield>? logger = null)
        : this(wfpGateway, signatureVerifier, recorder, logger, immutablePathsProvider: null)
    {
    }

    internal AppFirewallShield(
        ISafeAppFirewallWfpGateway wfpGateway,
        ISafeAppSignatureVerifier signatureVerifier,
        IBlackBoxRecorder? recorder,
        ILogger<AppFirewallShield>? logger,
        Func<IReadOnlyList<string>>? immutablePathsProvider)
    {
        _wfpGateway = wfpGateway ?? throw new ArgumentNullException(nameof(wfpGateway));
        _signatureVerifier = signatureVerifier ?? throw new ArgumentNullException(nameof(signatureVerifier));
        _recorder = recorder;
        _logger = logger;
        _immutablePathsProvider = immutablePathsProvider;
    }

    public string Name => "AppFirewallShield";

    public (IReadOnlyList<string> ImmutablePaths, IReadOnlyList<string> AllowedPaths, IReadOnlyList<string> BlockedPaths) ResolveEffectiveLists(
        AppFirewallConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var (immutablePaths, allowedPaths, blockedPaths, _) = ResolveEffectiveListsCore(config);
        return (immutablePaths, allowedPaths, blockedPaths);
    }

    public bool HasPinnedRuleSignatureTampering(AppFirewallConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (!config.Enabled || !config.EnforceSignaturePinning)
        {
            return false;
        }

        foreach (var rule in config.Rules)
        {
            if (!rule.IsAllowed || string.IsNullOrWhiteSpace(rule.PinnedPublisher))
            {
                continue;
            }

            var normalizedPath = AppFirewallDefaults.ExpandAndNormalizePath(rule.NormalizedPath);
            if (string.IsNullOrEmpty(normalizedPath) ||
                normalizedPath.StartsWith("msix://", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var sig = _signatureVerifier.VerifyExecutable(normalizedPath);
            if (sig.Status == AppSignatureStatus.InvalidOrTampered ||
                !StringComparer.OrdinalIgnoreCase.Equals(sig.PublisherName, rule.PinnedPublisher))
            {
                return true;
            }
        }

        return false;
    }

    public async Task<ShieldResult> ApplyAsync(DevicePolicyBundle policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);

        Volatile.Write(ref _activePolicy, policy);
        var config = policy.EffectiveAppFirewall;
        var (immutablePaths, allowedPaths, blockedPaths, tamperFindings) = ResolveEffectiveListsCore(config);

        await RecordTamperFindingsAsync(tamperFindings, cancellationToken).ConfigureAwait(false);

        if (!config.Enabled || (blockedPaths.Count == 0 && !config.BlockNewAppsByDefault))
        {
            var removeResult = await _wfpGateway.RemoveAppFirewallFiltersAsync(cancellationToken).ConfigureAwait(false);
            _isActive = false;

            return removeResult.Success
                ? ShieldResult.Ok(Name)
                : ShieldResult.Fail(Name, removeResult.ErrorMessage ?? "Failed to remove AppFirewall WFP filters.", removeResult.ErrorCode);
        }

        var applyResult = await _wfpGateway.ApplyAppFirewallFiltersAsync(
            immutablePaths,
            allowedPaths,
            blockedPaths,
            config.BlockNewAppsByDefault,
            cancellationToken).ConfigureAwait(false);

        _isActive = applyResult.Success;

        return applyResult.Success
            ? ShieldResult.Ok(Name)
            : ShieldResult.Fail(Name, applyResult.ErrorMessage ?? "Failed to apply AppFirewall WFP filters.", applyResult.ErrorCode);
    }

    public async Task<ShieldStatus> CheckStatusAsync(CancellationToken cancellationToken = default)
    {
        var policy = Volatile.Read(ref _activePolicy);
        var config = policy.EffectiveAppFirewall;

        if (!config.Enabled)
        {
            return new ShieldStatus(
                ShieldName: Name,
                State: ShieldState.Disabled,
                Details: "Disabled by policy",
                LastCheckedUtc: DateTimeOffset.UtcNow);
        }

        var (immutablePaths, allowedPaths, blockedPaths) = ResolveEffectiveLists(config);
        if (blockedPaths.Count == 0 && !config.BlockNewAppsByDefault)
        {
            return new ShieldStatus(
                ShieldName: Name,
                State: ShieldState.Active,
                Details: $"Active (Passthrough: Allowed={allowedPaths.Count}, Blocked=0, BlockNewAppsByDefault=False)",
                LastCheckedUtc: DateTimeOffset.UtcNow);
        }

        var filtersOk = await _wfpGateway.VerifyAppFirewallFiltersAsync(
            immutablePaths,
            allowedPaths,
            blockedPaths,
            config.BlockNewAppsByDefault,
            cancellationToken).ConfigureAwait(false);

        var state = filtersOk
            ? ShieldState.Active
            : (_isActive ? ShieldState.Degraded : ShieldState.Inactive);

        var details = filtersOk
            ? $"Active (Allowed={allowedPaths.Count}, Blocked={blockedPaths.Count}, BlockNewAppsByDefault={config.BlockNewAppsByDefault})"
            : $"WFP filters out of sync (Allowed={allowedPaths.Count}, Blocked={blockedPaths.Count}, BlockNewAppsByDefault={config.BlockNewAppsByDefault})";

        return new ShieldStatus(
            ShieldName: Name,
            State: state,
            Details: details,
            LastCheckedUtc: DateTimeOffset.UtcNow);
    }

    public async Task<ShieldResult> RollbackAsync(CancellationToken cancellationToken = default)
    {
        _isActive = false;
        var result = await _wfpGateway.RemoveAppFirewallFiltersAsync(cancellationToken).ConfigureAwait(false);

        return result.Success
            ? ShieldResult.Ok(Name)
            : ShieldResult.Fail(Name, result.ErrorMessage ?? "Failed to remove AppFirewall WFP filters.", result.ErrorCode);
    }

    public async Task<ShieldResult> VerifyAndHealAsync(DevicePolicyBundle policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);

        var config = policy.EffectiveAppFirewall;
        var (immutablePaths, allowedPaths, blockedPaths, _) = ResolveEffectiveListsCore(config);

        if (!config.Enabled || (blockedPaths.Count == 0 && !config.BlockNewAppsByDefault))
        {
            if (await _wfpGateway.AreAppFirewallFiltersRegisteredAsync(cancellationToken).ConfigureAwait(false))
            {
                return await RollbackAsync(cancellationToken).ConfigureAwait(false);
            }

            return ShieldResult.Ok(Name);
        }

        var filtersOk = await _wfpGateway.VerifyAppFirewallFiltersAsync(
            immutablePaths,
            allowedPaths,
            blockedPaths,
            config.BlockNewAppsByDefault,
            cancellationToken).ConfigureAwait(false);

        if (filtersOk)
        {
            return ShieldResult.Ok(Name);
        }

        var healResult = await ApplyAsync(policy, cancellationToken).ConfigureAwait(false);
        if (_recorder is not null)
        {
            var message = healResult.Success
                ? "Detected modification or removal of AppFirewall WFP filters; filters were automatically restored."
                : $"Detected modification or removal of AppFirewall WFP filters; automatic restore failed: {healResult.ErrorMessage}";

            await _recorder.RecordTamperAttemptAsync(Name, message, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        return healResult;
    }

    private (
        IReadOnlyList<string> ImmutablePaths,
        IReadOnlyList<string> AllowedPaths,
        IReadOnlyList<string> BlockedPaths,
        IReadOnlyList<string> TamperFindings) ResolveEffectiveListsCore(AppFirewallConfig config)
    {
        var rawImmutablePaths = _immutablePathsProvider?.Invoke() ?? AppFirewallDefaults.ResolveExpandedImmutablePaths();
        var immutableSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var immutableList = new List<string>(rawImmutablePaths.Count);

        foreach (var rawPath in rawImmutablePaths)
        {
            var normalized = AppFirewallDefaults.ExpandAndNormalizePath(rawPath);
            if (!string.IsNullOrEmpty(normalized) && immutableSet.Add(normalized))
            {
                immutableList.Add(normalized);
            }
        }

        var allowedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allowedList = new List<string>();
        var blockedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var blockedList = new List<string>();
        var tamperFindings = new List<string>();

        foreach (var rule in config.Rules)
        {
            var normalizedPath = AppFirewallDefaults.ExpandAndNormalizePath(rule.NormalizedPath);
            if (string.IsNullOrEmpty(normalizedPath) || immutableSet.Contains(normalizedPath))
            {
                continue;
            }

            if (!rule.IsAllowed)
            {
                if (blockedSet.Add(normalizedPath))
                {
                    blockedList.Add(normalizedPath);
                }

                if (allowedSet.Remove(normalizedPath))
                {
                    allowedList.RemoveAll(p => StringComparer.OrdinalIgnoreCase.Equals(p, normalizedPath));
                }

                continue;
            }

            if (config.EnforceSignaturePinning &&
                !string.IsNullOrWhiteSpace(rule.PinnedPublisher) &&
                !normalizedPath.StartsWith("msix://", StringComparison.OrdinalIgnoreCase))
            {
                var sig = _signatureVerifier.VerifyExecutable(normalizedPath);
                if (sig.Status == AppSignatureStatus.InvalidOrTampered ||
                    !StringComparer.OrdinalIgnoreCase.Equals(sig.PublisherName, rule.PinnedPublisher))
                {
                    if (blockedSet.Add(normalizedPath))
                    {
                        blockedList.Add(normalizedPath);
                    }

                    if (allowedSet.Remove(normalizedPath))
                    {
                        allowedList.RemoveAll(p => StringComparer.OrdinalIgnoreCase.Equals(p, normalizedPath));
                    }

                    tamperFindings.Add(
                        $"Signature pinning verification failed for '{normalizedPath}'. " +
                        $"Expected publisher '{rule.PinnedPublisher}', observed status '{sig.Status}' and publisher '{sig.PublisherName ?? "<none>"}'.");
                    continue;
                }
            }

            if (!blockedSet.Contains(normalizedPath) && allowedSet.Add(normalizedPath))
            {
                allowedList.Add(normalizedPath);
            }
        }

        foreach (var entry in AppFirewallDefaults.DefaultAllowedWithWarningEntries)
        {
            var normalized = AppFirewallDefaults.ExpandAndNormalizePath(entry.RelativeOrExpandedPath);
            if (string.IsNullOrEmpty(normalized) ||
                immutableSet.Contains(normalized) ||
                blockedSet.Contains(normalized) ||
                !File.Exists(normalized))
            {
                continue;
            }

            if (allowedSet.Add(normalized))
            {
                allowedList.Add(normalized);
            }
        }

        return (immutableList, allowedList, blockedList, tamperFindings);
    }

    private async Task RecordTamperFindingsAsync(IReadOnlyList<string> tamperFindings, CancellationToken cancellationToken)
    {
        if (tamperFindings.Count == 0)
        {
            return;
        }

        foreach (var finding in tamperFindings)
        {
            _logger?.LogWarning("{Finding}", finding);
            if (_recorder is not null)
            {
                await _recorder.RecordTamperAttemptAsync(
                    Name,
                    finding,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }
    }
}

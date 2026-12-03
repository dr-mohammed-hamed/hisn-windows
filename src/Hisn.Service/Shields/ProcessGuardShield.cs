using Hisn.Core.Contracts;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Data;
using Hisn.Platform.Windows.Gateways;
using Microsoft.Extensions.Logging;

namespace Hisn.Service.Shields;

public sealed class ProcessGuardShield : IProtectionShield
{
    private readonly ISafeProcessGuardGateway _processGateway;
    private readonly IBlackBoxRecorder _recorder;
    private readonly ILogger<ProcessGuardShield>? _logger;
    private DevicePolicyBundle _activePolicy = DevicePolicyBundle.Default;
    private volatile bool _isActive;

    public ProcessGuardShield(
        ISafeProcessGuardGateway processGateway,
        IBlackBoxRecorder recorder,
        ILogger<ProcessGuardShield>? logger = null)
    {
        _processGateway = processGateway ?? throw new ArgumentNullException(nameof(processGateway));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _logger = logger;
    }

    public string Name => "ProcessGuardShield";

    public static bool EvaluateProcessNameAndPath(
        string processName,
        string? executablePath,
        ProcessGuardConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (!config.Enabled || string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        var normalizedName = NormalizeProcessName(processName);
        if (normalizedName.Length == 0)
        {
            return false;
        }

        if (config.AllowlistedProcessNames.Any(a =>
            string.Equals(NormalizeProcessName(a), normalizedName, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (config.BlockTorBrowsers)
        {
            if (KnownBypassProcesses.TorProcessNames.Contains(normalizedName, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(executablePath) &&
                executablePath.Contains("Tor Browser", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (config.BlockKnownBypassTools &&
            KnownBypassProcesses.BypassToolProcessNames.Contains(normalizedName, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        if (config.CustomBlockedProcessNames.Any(c =>
            string.Equals(NormalizeProcessName(c), normalizedName, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    public async Task<ShieldResult> ApplyAsync(DevicePolicyBundle policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);

        Volatile.Write(ref _activePolicy, policy);
        var shouldBeActive = policy.DnsProtectionMode != DnsProtectionMode.Off && policy.EffectiveProcessGuard.Enabled;
        _isActive = shouldBeActive;

        if (shouldBeActive)
        {
            await EnforceOnceAsync(policy, cancellationToken).ConfigureAwait(false);
        }

        return ShieldResult.Ok(Name);
    }

    public Task<ShieldStatus> CheckStatusAsync(CancellationToken cancellationToken = default)
    {
        var policy = Volatile.Read(ref _activePolicy);
        if (!policy.EffectiveProcessGuard.Enabled)
        {
            return Task.FromResult(new ShieldStatus(
                ShieldName: Name,
                State: ShieldState.Disabled,
                Details: "Disabled by policy",
                LastCheckedUtc: DateTimeOffset.UtcNow));
        }

        var active = _isActive && policy.DnsProtectionMode != DnsProtectionMode.Off;

        return Task.FromResult(new ShieldStatus(
            ShieldName: Name,
            State: active ? ShieldState.Active : ShieldState.Inactive,
            Details: active
                ? $"Active (Tor={policy.EffectiveProcessGuard.BlockTorBrowsers}, BypassTools={policy.EffectiveProcessGuard.BlockKnownBypassTools})"
                : "Inactive",
            LastCheckedUtc: DateTimeOffset.UtcNow));
    }

    public Task<ShieldResult> RollbackAsync(CancellationToken cancellationToken = default)
    {
        _isActive = false;
        return Task.FromResult(ShieldResult.Ok(Name));
    }

    public async Task<int> EnforceOnceAsync(DevicePolicyBundle policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);

        var config = policy.EffectiveProcessGuard;
        if (policy.DnsProtectionMode == DnsProtectionMode.Off || !config.Enabled)
        {
            return 0;
        }

        var killedCount = 0;
        var processes = _processGateway.GetRunningProcesses(cancellationToken);
        foreach (var proc in processes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!EvaluateProcessNameAndPath(proc.ProcessName, proc.ExecutablePath, config))
            {
                continue;
            }

            if (_processGateway.TryTerminateProcessTree(proc.ProcessId, out var error))
            {
                killedCount++;
                _logger?.LogWarning(
                    "ProcessGuardShield terminated blocked bypass process '{ProcessName}' (PID {Pid}).",
                    proc.ProcessName,
                    proc.ProcessId);
                await _recorder.RecordTamperAttemptAsync(
                    Name,
                    $"Terminated blocked bypass process '{proc.ProcessName}' (PID {proc.ProcessId}).",
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            else
            {
                _logger?.LogDebug(
                    "Could not terminate process '{ProcessName}' (PID {Pid}): {Error}.",
                    proc.ProcessName,
                    proc.ProcessId,
                    error);
            }
        }

        return killedCount;
    }

    private static string NormalizeProcessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var trimmed = name.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^4]
            : trimmed;
    }
}

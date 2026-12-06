using System.Collections.Immutable;
using Hisn.Core.Models;

namespace Hisn.Ipc.Dtos;

public sealed record ProtectionSnapshotDto(
    bool IsOverallProtected,
    DnsProtectionMode DnsMode,
    FamilyDnsProvider ActiveProvider,
    IReadOnlyList<ShieldStatus> ShieldStatuses,
    DevicePolicyBundle ActivePolicy,
    DateTimeOffset SnapshotTimeUtc,
    string ServiceVersion,
    long TotalDnsQueries = 0,
    long BlockedDnsQueries = 0,
    bool IsLocalDnsActive = false,
    SelfControlLockMode SelfControlLockMode = SelfControlLockMode.Off,
    bool HasPendingEmergencyReset = false)
{
    private readonly IReadOnlyList<ShieldStatus> _shieldStatuses = NormalizeStatuses(ShieldStatuses);

    public IReadOnlyList<ShieldStatus> ShieldStatuses
    {
        get => _shieldStatuses;
        init => _shieldStatuses = NormalizeStatuses(value);
    }

    public bool Equals(ProtectionSnapshotDto? other) =>
        other is not null
        && IsOverallProtected == other.IsOverallProtected
        && DnsMode == other.DnsMode
        && ActiveProvider == other.ActiveProvider
        && ShieldStatuses.SequenceEqual(other.ShieldStatuses)
        && Equals(ActivePolicy, other.ActivePolicy)
        && SnapshotTimeUtc == other.SnapshotTimeUtc
        && string.Equals(ServiceVersion, other.ServiceVersion, StringComparison.Ordinal)
        && TotalDnsQueries == other.TotalDnsQueries
        && BlockedDnsQueries == other.BlockedDnsQueries
        && IsLocalDnsActive == other.IsLocalDnsActive
        && SelfControlLockMode == other.SelfControlLockMode
        && HasPendingEmergencyReset == other.HasPendingEmergencyReset;

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(IsOverallProtected);
        hash.Add(DnsMode);
        hash.Add(ActiveProvider);
        hash.Add(ShieldStatuses.Count);
        foreach (var status in ShieldStatuses)
        {
            hash.Add(status);
        }
        hash.Add(ActivePolicy);
        hash.Add(SnapshotTimeUtc);
        hash.Add(ServiceVersion, StringComparer.Ordinal);
        hash.Add(TotalDnsQueries);
        hash.Add(BlockedDnsQueries);
        hash.Add(IsLocalDnsActive);
        hash.Add(SelfControlLockMode);
        hash.Add(HasPendingEmergencyReset);
        return hash.ToHashCode();
    }

    private static ImmutableArray<ShieldStatus> NormalizeStatuses(IReadOnlyList<ShieldStatus>? source)
    {
        if (source is null || source.Count == 0)
        {
            return ImmutableArray<ShieldStatus>.Empty;
        }

        return source is ImmutableArray<ShieldStatus> existing
            ? (existing.IsDefault ? ImmutableArray<ShieldStatus>.Empty : existing)
            : source.ToImmutableArray();
    }
}

public sealed record UninstallStatusDto(
    bool HasPendingUninstall,
    DateTimeOffset? RequestedAtUtc,
    DateTimeOffset? UnlockAtUtc,
    long RemainingSeconds,
    bool IsReadyToUninstall,
    bool ClockTamperDetected,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    int RequiredDelayHours = 48);

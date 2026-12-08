using System.Collections.Immutable;
using Hisn.Core.Models;

namespace Hisn.Ipc.Dtos;

public sealed record GetManagedAppsRequest(bool ForceRefresh = false);

public sealed record ManagedAppItemDto(
    string NormalizedPath,
    string DisplayName,
    AppTrustTier TrustTier,
    bool IsAllowed,
    bool IsRunning,
    AppSignatureStatus SignatureStatus,
    string? PublisherName,
    string? WarningReasonKey,
    AppCategory Category = AppCategory.DesktopApp,
    string? IconCachePath = null,
    string? PackageFamilyName = null);

public sealed record GetManagedAppsResponseDto
{
    private readonly ImmutableArray<ManagedAppItemDto> _apps = [];

    public GetManagedAppsResponseDto(
        bool blockNewAppsByDefault,
        IReadOnlyList<ManagedAppItemDto> apps)
    {
        BlockNewAppsByDefault = blockNewAppsByDefault;
        Apps = apps;
    }

    public bool BlockNewAppsByDefault { get; init; }

    public IReadOnlyList<ManagedAppItemDto> Apps
    {
        get => _apps;
        init => _apps = value is null ? [] : [.. value];
    }

    public bool Equals(GetManagedAppsResponseDto? other)
        => other is not null &&
           BlockNewAppsByDefault == other.BlockNewAppsByDefault &&
           _apps.SequenceEqual(other._apps);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(BlockNewAppsByDefault);
        foreach (var app in _apps)
        {
            hash.Add(app);
        }

        return hash.ToHashCode();
    }
}

public sealed record InspectAppFileRequest(string FilePath);

public sealed record InspectAppFileResponseDto(
    bool Success,
    ManagedAppItemDto? App,
    string? ErrorMessage);

public sealed record GetAppIconRequest(string NormalizedPath);

public sealed record GetAppIconResponseDto(
    bool Success,
    string? IconCachePath,
    string? ErrorMessage = null);

using System.Text;
using System.Text.Json;
using Hisn.Core.Models;

namespace Hisn.Core.Validation;

public sealed record PolicyBackupDocument(
    int SchemaVersion,
    DateTimeOffset ExportedAtUtc,
    DevicePolicyBundle Policy);

public static class PolicyBackupSerializer
{
    public const int CurrentSchemaVersion = 1;
    public const int MaxBackupSizeBytes = 2 * 1024 * 1024;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true
    };

    public static string Serialize(DevicePolicyBundle policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var document = new PolicyBackupDocument(CurrentSchemaVersion, DateTimeOffset.UtcNow, policy);
        return JsonSerializer.Serialize(document, SerializerOptions);
    }

    public static bool TryDeserialize(
        string? json,
        out DevicePolicyBundle? policy,
        out string? error)
    {
        policy = null;
        error = null;

        if (string.IsNullOrWhiteSpace(json))
        {
            error = "Backup file is empty.";
            return false;
        }

        if (Encoding.UTF8.GetByteCount(json) > MaxBackupSizeBytes)
        {
            error = "Backup file exceeds the 2 MB maximum size limit.";
            return false;
        }

        try
        {
            var document = JsonSerializer.Deserialize<PolicyBackupDocument>(json, SerializerOptions);
            if (document is null || document.Policy is null)
            {
                error = "Backup file does not contain a valid policy document.";
                return false;
            }

            if (document.SchemaVersion < 1 || document.SchemaVersion > CurrentSchemaVersion)
            {
                error = $"Unsupported policy backup schema version ({document.SchemaVersion}).";
                return false;
            }

            if (!ValidatePolicy(document.Policy, out error))
            {
                return false;
            }

            policy = document.Policy;
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Invalid JSON format: {ex.Message}";
            return false;
        }
    }

    private static bool ValidatePolicy(DevicePolicyBundle policy, out string? error)
    {
        if (!Enum.IsDefined(policy.DnsProtectionMode) ||
            !Enum.IsDefined(policy.FamilyDnsProvider) ||
            !Enum.IsDefined(policy.YouTubeRestrictedLevel) ||
            !Enum.IsDefined(policy.TamperProtectionLevel))
        {
            error = "Backup file contains an invalid enum value.";
            return false;
        }

        if (policy.CurfewConfig.GraceMinutes < 0 ||
            policy.WaqfaConfig.SessionDurationMinutes <= 0 ||
            policy.WaqfaConfig.PauseDurationMinutes <= 0)
        {
            error = "Backup file contains invalid curfew or waqfa timing values.";
            return false;
        }

        if (HasBlankEntries(policy.CustomBlocklist) ||
            HasBlankEntries(policy.CustomAllowlist) ||
            HasBlankEntries(policy.BlockedServiceIds) ||
            HasBlankEntries(policy.EffectiveBrowserShield.CustomBlockedExtensionIds) ||
            HasBlankEntries(policy.EffectiveProcessGuard.CustomBlockedProcessNames) ||
            HasBlankEntries(policy.EffectiveProcessGuard.AllowlistedProcessNames) ||
            policy.EffectiveAppFirewall.Rules.Any(static r => r is null || string.IsNullOrWhiteSpace(r.NormalizedPath)))
        {
            error = "Backup file contains empty or null policy entries.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool HasBlankEntries(IReadOnlyList<string> items) =>
        items.Any(static item => string.IsNullOrWhiteSpace(item));
}

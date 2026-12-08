using System.Security.Cryptography;
using Hisn.Core.Contracts;
using Hisn.Core.Engine;
using Hisn.Core.Models;
using Hisn.Service.Services;
using Xunit;

namespace Hisn.Tests;

public sealed class TransitionGuardAndEngineTests
{
    private static byte[] CreateTestKey() => RandomNumberGenerator.GetBytes(32);

    [Fact]
    public void TransitionGuard_ValidatesSignedToken_AndRejectsExpiredOrForged()
    {
        var guard = new DefaultProtectionTransitionGuard(secretKey: CreateTestKey());
        var validToken = guard.IssueSignedToken("Admin", "Maintenance", TimeSpan.FromMinutes(5));

        Assert.True(guard.ValidateTransitionToken(validToken, DateTimeOffset.UtcNow));
        Assert.False(guard.ValidateTransitionToken(validToken, DateTimeOffset.UtcNow.AddMinutes(10)));

        var forgedToken = validToken with { Signature = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) };
        Assert.False(guard.ValidateTransitionToken(forgedToken, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task ApplyPolicyAsync_AllowsStrengtheningWithoutToken()
    {
        var guard = new DefaultProtectionTransitionGuard(secretKey: CreateTestKey());
        var recorder = new SpyBlackBoxRecorder();
        var shield = new SpyProtectionShield();
        using var engine = new ProtectionEngine([shield], guard, recorder, DevicePolicyBundle.Default);

        var strengthened = DevicePolicyBundle.Default with
        {
            TamperProtectionLevel = TamperProtectionLevel.StrictGuardian,
            Version = 2
        };

        var results = await engine.ApplyPolicyAsync(strengthened, token: null);

        Assert.Single(results);
        Assert.True(results[0].Success);
        Assert.Equal(1, shield.ApplyCount);
        Assert.Equal(TamperProtectionLevel.StrictGuardian, engine.CurrentPolicy.TamperProtectionLevel);
    }

    [Fact]
    public async Task ApplyPolicyAsync_RejectsWeakeningWithoutToken_AndRecordsCriticalTamper()
    {
        var guard = new DefaultProtectionTransitionGuard(secretKey: CreateTestKey());
        var recorder = new SpyBlackBoxRecorder();
        var shield = new SpyProtectionShield();
        using var engine = new ProtectionEngine([shield], guard, recorder, DevicePolicyBundle.Default);

        var weakened = DevicePolicyBundle.Default with
        {
            DnsProtectionMode = DnsProtectionMode.Off,
            BrowserIncognitoBlocked = false
        };

        var results = await engine.ApplyPolicyAsync(weakened, token: null);

        Assert.Single(results);
        Assert.False(results[0].Success);
        Assert.Equal(0, shield.ApplyCount);
        Assert.Single(recorder.TamperEvents);
        Assert.Equal(DiagnosticSeverity.CriticalTamper, recorder.TamperEvents[0].Severity);
    }

    [Fact]
    public async Task ApplyPolicyAsync_AllowsWeakeningWithValidSignedToken()
    {
        var guard = new DefaultProtectionTransitionGuard(secretKey: CreateTestKey());
        var recorder = new SpyBlackBoxRecorder();
        var shield = new SpyProtectionShield();
        using var engine = new ProtectionEngine([shield], guard, recorder, DevicePolicyBundle.Default);

        var token = guard.IssueSignedToken("Guardian", "Temporary allow", TimeSpan.FromMinutes(5));
        var weakened = DevicePolicyBundle.Default with { DnsProtectionMode = DnsProtectionMode.Off };

        var results = await engine.ApplyPolicyAsync(weakened, token);

        Assert.Single(results);
        Assert.True(results[0].Success);
        Assert.Equal(1, shield.ApplyCount);
        Assert.Equal(DnsProtectionMode.Off, engine.CurrentPolicy.DnsProtectionMode);
    }

    [Fact]
    public async Task RollbackAllAsync_RejectsForgedToken_AndSucceedsWithValidToken()
    {
        var guard = new DefaultProtectionTransitionGuard(secretKey: CreateTestKey());
        var recorder = new SpyBlackBoxRecorder();
        var shield = new SpyProtectionShield();
        using var engine = new ProtectionEngine([shield], guard, recorder, DevicePolicyBundle.Default);

        var forged = ProtectionTransitionToken.Create("Attacker", "Bypass", TimeSpan.FromMinutes(5));
        var rejected = await engine.RollbackAllAsync(forged);

        Assert.Single(rejected);
        Assert.False(rejected[0].Success);
        Assert.Equal(0, shield.RollbackCount);
        Assert.Single(recorder.TamperEvents);

        var valid = guard.IssueSignedToken("Guardian", "Authorized rollback", TimeSpan.FromMinutes(5));
        var approved = await engine.RollbackAllAsync(valid);

        Assert.Single(approved);
        Assert.True(approved[0].Success);
        Assert.Equal(1, shield.RollbackCount);
    }

    [Fact]
    public async Task BootstrapPolicyAsync_AppliesPersistedPolicyWeakerThanDefault_WithoutToken_AndRejectsSecondCall()
    {
        var guard = new DefaultProtectionTransitionGuard(secretKey: CreateTestKey());
        var recorder = new SpyBlackBoxRecorder();
        var shield = new SpyProtectionShield();
        using var engine = new ProtectionEngine([shield], guard, recorder, initialPolicy: null);

        var persistedPolicy = DevicePolicyBundle.Default with
        {
            CustomAllowlist = ["example.com"],
            YouTubeRestrictedLevel = YouTubeRestrictedLevel.Moderate,
            DnsProtectionMode = DnsProtectionMode.FamilyEnforced
        };

        var results = await engine.BootstrapPolicyAsync(persistedPolicy);

        Assert.Single(results);
        Assert.True(results[0].Success);
        Assert.Equal(1, shield.ApplyCount);
        Assert.Empty(recorder.TamperEvents);
        Assert.Contains("example.com", engine.CurrentPolicy.CustomAllowlist);

        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.BootstrapPolicyAsync(persistedPolicy));

        var furtherWeakened = persistedPolicy with { DnsProtectionMode = DnsProtectionMode.Off };
        var rejected = await engine.ApplyPolicyAsync(furtherWeakened, token: null);
        Assert.Single(rejected);
        Assert.False(rejected[0].Success);
        Assert.Equal("TransitionTokenRequired", rejected[0].ErrorCode);
    }

    [Fact]
    public void TransitionGuard_TryConsumeTransitionToken_RejectsReplayOfSameToken()
    {
        var guard = new DefaultProtectionTransitionGuard(secretKey: CreateTestKey());
        var token = guard.IssueSignedToken("Guardian", "Single-use test", TimeSpan.FromMinutes(5));
        var now = DateTimeOffset.UtcNow;

        Assert.True(guard.TryConsumeTransitionToken(token, now));
        Assert.False(guard.TryConsumeTransitionToken(token, now));
        Assert.False(guard.ValidateTransitionToken(token, now));
    }

    [Fact]
    public async Task ProtectionEngine_RejectsReplayedToken_AcrossApplyAndRollback()
    {
        var guard = new DefaultProtectionTransitionGuard(secretKey: CreateTestKey());
        var recorder = new SpyBlackBoxRecorder();
        var shield = new SpyProtectionShield();
        using var engine = new ProtectionEngine([shield], guard, recorder, DevicePolicyBundle.Default);

        var token = guard.IssueSignedToken("Guardian", "Temporary weaken", TimeSpan.FromMinutes(5));
        var weakened = DevicePolicyBundle.Default with { DnsProtectionMode = DnsProtectionMode.Off };

        var firstApply = await engine.ApplyPolicyAsync(weakened, token);
        Assert.Single(firstApply);
        Assert.True(firstApply[0].Success);

        var replayedRollback = await engine.RollbackAllAsync(token);
        Assert.Single(replayedRollback);
        Assert.False(replayedRollback[0].Success);
        Assert.Equal(0, shield.RollbackCount);
        Assert.Single(recorder.TamperEvents);
    }

    [Fact]
    public void IsWeakeningTransition_BlockedServiceIds_RemovalIsWeakening_AdditionIsNot()
    {
        var basePolicy = DevicePolicyBundle.Default with
        {
            BlockedServiceIds = ["tiktok", "instagram"]
        };

        var addedService = basePolicy with
        {
            BlockedServiceIds = ["tiktok", "instagram", "youtube"]
        };

        var removedService = basePolicy with
        {
            BlockedServiceIds = ["tiktok"]
        };

        var caseDifferentSameServices = basePolicy with
        {
            BlockedServiceIds = ["TIKTOK", "INSTAGRAM"]
        };

        Assert.False(ProtectionEngine.IsWeakeningTransition(basePolicy, addedService));
        Assert.False(ProtectionEngine.IsWeakeningTransition(basePolicy, caseDifferentSameServices));
        Assert.True(ProtectionEngine.IsWeakeningTransition(basePolicy, removedService));
    }

    private sealed class SpyBlackBoxRecorder : IBlackBoxRecorder
    {
        public List<DiagnosticEvent> TamperEvents { get; } = [];

        public Task RecordEventAsync(
            DiagnosticSeverity severity,
            string source,
            string message,
            string? metadataJson = null,
            CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task RecordTamperAttemptAsync(
            string source,
            string description,
            string? forensicPayload = null,
            CancellationToken cancellationToken = default)
        {
            TamperEvents.Add(new DiagnosticEvent(0, DateTimeOffset.UtcNow, DiagnosticSeverity.CriticalTamper, source, description, forensicPayload));
            return Task.CompletedTask;
        }
    }

    private sealed class SpyProtectionShield : IProtectionShield
    {
        public string Name => "SpyShield";
        public int ApplyCount { get; private set; }
        public int RollbackCount { get; private set; }

        public Task<ShieldResult> ApplyAsync(DevicePolicyBundle policy, CancellationToken cancellationToken = default)
        {
            ApplyCount++;
            return Task.FromResult(ShieldResult.Ok(Name));
        }

        public Task<ShieldStatus> CheckStatusAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new ShieldStatus(Name, ShieldState.Active, "OK", DateTimeOffset.UtcNow));
        }

        public Task<ShieldResult> RollbackAsync(CancellationToken cancellationToken = default)
        {
            RollbackCount++;
            return Task.FromResult(ShieldResult.Ok(Name));
        }
    }
}

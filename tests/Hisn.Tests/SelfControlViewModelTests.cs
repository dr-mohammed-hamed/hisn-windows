using Hisn.Core.Models;
using Hisn.Ipc.Contracts;
using Hisn.Ipc.Dtos;
using Hisn.UI.Services;
using Hisn.UI.ViewModels;
using Xunit;

namespace Hisn.Tests;

public sealed class SelfControlViewModelTests
{
    [Fact]
    public async Task InstantSave_WrapsTechnicalErrorInLtrIsolates_WithoutBareLeadingDot_AndRevertsToggle()
    {
        const string technicalError = "WFP: WFP operation FwpmFilterCreateEnumHandle0 failed with error 0x80320004.";
        var ipcClient = new FakeIpcClient
        {
            UpdateHandler = (_, _) => [ShieldResult.Fail("DnsProtection", technicalError)]
        };
        var localizationService = new LocalizationService();
        using var viewModel = new SelfControlViewModel(ipcClient, localizationService);

        await viewModel.LoadPolicyCommand.ExecuteAsync(null);
        Assert.True(viewModel.IsIncognitoBlocked);

        viewModel.IsIncognitoBlocked = false;
        await viewModel.WaitForPendingSaveAsync();

        var expectedIsolated = $"\u2066{technicalError}\u2069";
        Assert.Contains(expectedIsolated, viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.False(viewModel.StatusMessage.StartsWith('.'));
        Assert.False(viewModel.StatusMessage.EndsWith('.'));
        Assert.True(viewModel.IsIncognitoBlocked);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task InstantSave_FallsBackToPolicySaveFailed_WhenErrorMessageIsEmptyOrWhitespace(string? errorMessage)
    {
        var ipcClient = new FakeIpcClient
        {
            UpdateHandler = (_, _) => [new ShieldResult(Success: false, ShieldName: "DnsProtection", ErrorMessage: errorMessage)]
        };
        var localizationService = new LocalizationService();
        using var viewModel = new SelfControlViewModel(ipcClient, localizationService);

        await viewModel.LoadPolicyCommand.ExecuteAsync(null);
        viewModel.IsIncognitoBlocked = false;
        await viewModel.WaitForPendingSaveAsync();

        Assert.Equal(localizationService.GetString("PolicySaveFailed"), viewModel.StatusMessage);
    }

    [Fact]
    public async Task ToggleQuickServiceCommand_TogglingOn_AddsServiceId_ClearsOverlappingAllowlist_AndPersistsImmediately()
    {
        var initialPolicy = DevicePolicyBundle.Default with
        {
            CustomAllowlist = ["tiktok.com", "vm.tiktok.com", "example.com"]
        };
        var ipcClient = new FakeIpcClient { ActivePolicy = initialPolicy };
        using var viewModel = new SelfControlViewModel(ipcClient, new LocalizationService());

        await viewModel.LoadPolicyCommand.ExecuteAsync(null);

        var tiktok = Assert.Single(viewModel.FeaturedServices, s => s.Id == "tiktok");
        Assert.False(tiktok.IsBlocked);

        await viewModel.ToggleQuickServiceCommand.ExecuteAsync(tiktok);

        Assert.Equal(1, ipcClient.PolicyUpdateCalls);
        Assert.NotNull(ipcClient.LastUpdatedPolicy);
        Assert.Contains("tiktok", ipcClient.LastUpdatedPolicy!.BlockedServiceIds);
        Assert.DoesNotContain("tiktok.com", ipcClient.LastUpdatedPolicy.CustomAllowlist);
        Assert.DoesNotContain("vm.tiktok.com", ipcClient.LastUpdatedPolicy.CustomAllowlist);
        Assert.Contains("example.com", ipcClient.LastUpdatedPolicy.CustomAllowlist);
        Assert.True(tiktok.IsBlocked);
        Assert.True(viewModel.ShowBrowserReloadHint);
    }

    [Fact]
    public async Task WeakeningMutation_TriggersGuardianLock_AndRollsBackWhenCancelled()
    {
        var initialPolicy = DevicePolicyBundle.Default with
        {
            BlockedServiceIds = ["tiktok"],
            CustomBlocklist = ["reddit.com"]
        };
        var ipcClient = new FakeIpcClient
        {
            ActivePolicy = initialPolicy,
            GuardianStatus = new GuardianStatusDto(
                HasPin: true,
                CooldownMinutes: 0,
                HasPendingUnlock: false,
                UnlockAtUtc: null,
                RemainingSeconds: 0,
                IsReadyToClaim: false,
                ClockTamperDetected: false),
            UpdateHandler = (_, token) =>
                token is null
                    ? [ShieldResult.Fail("Guardian", "Guardian unlock token required.", "TransitionTokenRequired")]
                    : [ShieldResult.Ok("Policy")],
            UnlockHandler = (pin, _) =>
                pin == "1234"
                    ? new UnlockTokenResultDto(true, "Unlocked", null, ProtectionTransitionToken.Create("Guardian", "test", TimeSpan.FromMinutes(5)), 0)
                    : new UnlockTokenResultDto(false, "InvalidPin", "Wrong PIN", null, 0)
        };

        using var viewModel = new SelfControlViewModel(ipcClient, new LocalizationService());
        await viewModel.LoadPolicyCommand.ExecuteAsync(null);

        // Case 1: Interactive dialog cancelled -> rolls back UI state immediately.
        var promptCalls = 0;
        viewModel.PromptGuardianAuthorizationAsync = (_, _) =>
        {
            promptCalls++;
            return Task.FromResult(new GuardianAuthorizationDialogResult(Confirmed: false, Pin: null));
        };

        var tiktok = Assert.Single(viewModel.FeaturedServices, s => s.Id == "tiktok");
        await viewModel.ToggleQuickServiceCommand.ExecuteAsync(tiktok);

        Assert.Equal(1, promptCalls);
        Assert.True(tiktok.IsBlocked);
        Assert.Contains("tiktok", ipcClient.ActivePolicy.BlockedServiceIds);

        // Case 2: Interactive dialog confirmed with valid PIN -> applies removal of blocked domain.
        viewModel.PromptGuardianAuthorizationAsync = (_, _) =>
            Task.FromResult(new GuardianAuthorizationDialogResult(Confirmed: true, Pin: "1234"));

        var redditItem = Assert.Single(viewModel.FilteredBlockedDomains, d => d.Domain == "reddit.com");
        await viewModel.RemoveBlockedItemCommand.ExecuteAsync(redditItem);

        Assert.DoesNotContain("reddit.com", ipcClient.LastUpdatedPolicy!.CustomBlocklist);
        Assert.DoesNotContain(viewModel.FilteredBlockedDomains, d => d.Domain == "reddit.com");
    }

    [Fact]
    public async Task WeakeningMutation_WithoutInteractiveDialog_StagesFallbackPrompt_AndRevertsUiUntilAuthorized()
    {
        var initialPolicy = DevicePolicyBundle.Default with
        {
            BlockedServiceIds = ["tiktok"]
        };
        var ipcClient = new FakeIpcClient
        {
            ActivePolicy = initialPolicy,
            GuardianStatus = new GuardianStatusDto(
                HasPin: true,
                CooldownMinutes: 0,
                HasPendingUnlock: false,
                UnlockAtUtc: null,
                RemainingSeconds: 0,
                IsReadyToClaim: false,
                ClockTamperDetected: false),
            UpdateHandler = (_, token) =>
                token is null
                    ? [ShieldResult.Fail("Guardian", "Guardian unlock token required.", "TransitionTokenRequired")]
                    : [ShieldResult.Ok("Policy")],
            UnlockHandler = (pin, _) =>
                pin == "9999"
                    ? new UnlockTokenResultDto(true, "Unlocked", null, ProtectionTransitionToken.Create("Guardian", "test", TimeSpan.FromMinutes(5)), 0)
                    : new UnlockTokenResultDto(false, "InvalidPin", "Wrong PIN", null, 0)
        };

        using var viewModel = new SelfControlViewModel(ipcClient, new LocalizationService());
        await viewModel.LoadPolicyCommand.ExecuteAsync(null);

        var tiktok = Assert.Single(viewModel.FeaturedServices, s => s.Id == "tiktok");
        await viewModel.ToggleQuickServiceCommand.ExecuteAsync(tiktok);

        Assert.True(viewModel.IsGuardianPromptVisible);
        Assert.True(viewModel.GuardianHasPin);
        Assert.True(tiktok.IsBlocked);

        viewModel.GuardianPinInput = "9999";
        await viewModel.AuthorizeAndSaveCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsGuardianPromptVisible);
        Assert.False(tiktok.IsBlocked);
        Assert.DoesNotContain("tiktok", ipcClient.LastUpdatedPolicy!.BlockedServiceIds);
    }

    [Theory]
    [InlineData("فيسبوك", "facebook")]
    [InlineData("https://www.instagram.com/reels/123", "instagram")]
    public async Task SubmitBlockedInputCommand_MatchesPlatformService_InsteadOfAddingRawUrl(
        string rawInput,
        string expectedServiceId)
    {
        var ipcClient = new FakeIpcClient();
        using var viewModel = new SelfControlViewModel(ipcClient, new LocalizationService());
        await viewModel.LoadPolicyCommand.ExecuteAsync(null);

        viewModel.NewBlockedDomain = rawInput;
        await viewModel.SubmitBlockedInputCommand.ExecuteAsync(null);

        Assert.Equal(1, ipcClient.PolicyUpdateCalls);
        Assert.Contains(expectedServiceId, ipcClient.LastUpdatedPolicy!.BlockedServiceIds);
        Assert.Empty(ipcClient.LastUpdatedPolicy.CustomBlocklist);
        Assert.Equal(string.Empty, viewModel.NewBlockedDomain);
    }

    [Fact]
    public async Task SubmitBlockedInputCommand_MissingTld_SuggestsDotCom_AndAcceptSuggestedDomainFixBlocksIt()
    {
        var ipcClient = new FakeIpcClient();
        using var viewModel = new SelfControlViewModel(ipcClient, new LocalizationService());
        await viewModel.LoadPolicyCommand.ExecuteAsync(null);

        viewModel.NewBlockedDomain = "example";
        await viewModel.SubmitBlockedInputCommand.ExecuteAsync(null);

        Assert.Equal(0, ipcClient.PolicyUpdateCalls);
        Assert.Equal("example.com", viewModel.SuggestedDomainFix);
        Assert.True(viewModel.HasSuggestedDomainFix);
        Assert.NotEmpty(viewModel.InlineValidationMessage);

        await viewModel.AcceptSuggestedDomainFixCommand.ExecuteAsync(null);

        Assert.Equal(1, ipcClient.PolicyUpdateCalls);
        Assert.Null(viewModel.SuggestedDomainFix);
        Assert.False(viewModel.HasSuggestedDomainFix);
        Assert.Contains("example.com", ipcClient.LastUpdatedPolicy!.CustomBlocklist);
    }

    [Theory]
    [InlineData("family.cloudflare-dns.com")]
    [InlineData("مرحبا")]
    public async Task SubmitBlockedInputCommand_ProtectedLifelineOrInvalidInput_ShowsValidationAndDoesNotCallIpc(string invalidInput)
    {
        var ipcClient = new FakeIpcClient();
        using var viewModel = new SelfControlViewModel(ipcClient, new LocalizationService());
        await viewModel.LoadPolicyCommand.ExecuteAsync(null);

        viewModel.NewBlockedDomain = invalidInput;
        await viewModel.SubmitBlockedInputCommand.ExecuteAsync(null);

        Assert.Equal(0, ipcClient.PolicyUpdateCalls);
        Assert.NotEmpty(viewModel.InlineValidationMessage);
    }

    [Fact]
    public async Task SubmitBlockedInputCommand_BatchPaste_AddsAllValidDomainsNewestFirst()
    {
        var initialPolicy = DevicePolicyBundle.Default with
        {
            CustomBlocklist = ["legacy.com"]
        };
        var ipcClient = new FakeIpcClient { ActivePolicy = initialPolicy };
        using var viewModel = new SelfControlViewModel(ipcClient, new LocalizationService());
        await viewModel.LoadPolicyCommand.ExecuteAsync(null);

        viewModel.NewBlockedDomain = "a.com, b.com\nc.com";
        await viewModel.SubmitBlockedInputCommand.ExecuteAsync(null);

        Assert.Equal(1, ipcClient.PolicyUpdateCalls);
        Assert.Equal(
            ["a.com", "b.com", "c.com", "legacy.com"],
            ipcClient.LastUpdatedPolicy!.CustomBlocklist);
        Assert.Equal(
            ["a.com", "b.com", "c.com", "legacy.com"],
            viewModel.FilteredBlockedDomains.Select(x => x.Domain).ToArray());
    }

    [Fact]
    public async Task SubmitBlockedInputCommand_NewlyAddedDomain_AppearsAtIndexZeroOfFilteredBlockedDomains()
    {
        var initialPolicy = DevicePolicyBundle.Default with
        {
            CustomBlocklist = ["older.com"],
            BlockedServiceIds = ["discord"]
        };
        var ipcClient = new FakeIpcClient { ActivePolicy = initialPolicy };
        using var viewModel = new SelfControlViewModel(ipcClient, new LocalizationService());
        await viewModel.LoadPolicyCommand.ExecuteAsync(null);

        viewModel.NewBlockedDomain = "https://www.newest.org/some/page";
        await viewModel.SubmitBlockedInputCommand.ExecuteAsync(null);

        Assert.NotEmpty(viewModel.FilteredBlockedDomains);
        Assert.Equal("newest.org", viewModel.FilteredBlockedDomains[0].Domain);
        Assert.Equal("older.com", viewModel.FilteredBlockedDomains[1].Domain);
        Assert.Contains(viewModel.FilteredBlockedDomains, item => item.IsServiceBundle && item.ServiceId == "discord");
    }

    [Fact]
    public async Task SubmitAllowedInputCommand_DuplicateDomain_ClearsInputAndPreservesValidationMessage()
    {
        var initialPolicy = DevicePolicyBundle.Default with
        {
            CustomAllowlist = ["example.com"]
        };
        var ipcClient = new FakeIpcClient { ActivePolicy = initialPolicy };
        using var viewModel = new SelfControlViewModel(ipcClient, new LocalizationService());
        await viewModel.LoadPolicyCommand.ExecuteAsync(null);

        viewModel.NewAllowedDomain = "https://www.example.com/page";
        await viewModel.SubmitAllowedInputCommand.ExecuteAsync(null);

        Assert.Equal(0, ipcClient.PolicyUpdateCalls);
        Assert.Equal(string.Empty, viewModel.NewAllowedDomain);
        Assert.NotEmpty(viewModel.AllowlistValidationMessage);
    }

    [Fact]
    public async Task SubmitAndRemoveAllowlist_UpdatesFilteredAllowedDomains()
    {
        var ipcClient = new FakeIpcClient { ActivePolicy = DevicePolicyBundle.Default };
        using var viewModel = new SelfControlViewModel(ipcClient, new LocalizationService());
        await viewModel.LoadPolicyCommand.ExecuteAsync(null);

        viewModel.NewAllowedDomain = "https://docs.example.org/guide";
        await viewModel.SubmitAllowedInputCommand.ExecuteAsync(null);

        Assert.Equal(1, ipcClient.PolicyUpdateCalls);
        Assert.Single(viewModel.FilteredAllowedDomains);
        Assert.Equal("docs.example.org", viewModel.FilteredAllowedDomains[0].Domain);

        await viewModel.RemoveAllowedDomainCommand.ExecuteAsync(viewModel.FilteredAllowedDomains[0]);
        Assert.Equal(2, ipcClient.PolicyUpdateCalls);
        Assert.Empty(viewModel.FilteredAllowedDomains);
    }

    [Fact]
    public async Task SelectSuggestion_And_RemoveExtendedServiceBundle_UpdatesPolicy()
    {
        var ipcClient = new FakeIpcClient { ActivePolicy = DevicePolicyBundle.Default };
        using var viewModel = new SelfControlViewModel(ipcClient, new LocalizationService());
        await viewModel.LoadPolicyCommand.ExecuteAsync(null);

        viewModel.NewBlockedDomain = "discord";
        var suggestion = viewModel.Suggestions.FirstOrDefault(s => s.Key == "discord");
        Assert.NotNull(suggestion);

        await viewModel.SelectSuggestionCommand.ExecuteAsync(suggestion);
        Assert.Contains("discord", ipcClient.ActivePolicy.BlockedServiceIds);

        var bundleItem = viewModel.FilteredBlockedDomains.Single(item => item.IsServiceBundle && item.ServiceId == "discord");
        await viewModel.RemoveBlockedItemCommand.ExecuteAsync(bundleItem);
        Assert.DoesNotContain("discord", ipcClient.ActivePolicy.BlockedServiceIds);
    }

    [Fact]
    public async Task EnableLocalDnsNowCommand_ReEnablesLocalDnsAndHidesWarning()
    {
        var initialPolicy = DevicePolicyBundle.Default with
        {
            LocalDns = LocalDnsConfig.Default with { Enabled = false }
        };
        var ipcClient = new FakeIpcClient { ActivePolicy = initialPolicy };
        using var viewModel = new SelfControlViewModel(ipcClient, new LocalizationService());
        await viewModel.LoadPolicyCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsLocalDnsDisabledWarningVisible);
        await viewModel.EnableLocalDnsNowCommand.ExecuteAsync(null);

        Assert.True(ipcClient.ActivePolicy.EffectiveLocalDns.Enabled);
        Assert.False(viewModel.IsLocalDnsDisabledWarningVisible);
    }

    [Fact]
    public async Task BlockedListSearchQuery_ClearsAutomatically_WhenListCountDropsToFiveOrLess()
    {
        var initialPolicy = DevicePolicyBundle.Default with
        {
            CustomBlocklist = ["a.com", "b.com", "c.com", "d.com", "e.com", "f.com"]
        };
        var ipcClient = new FakeIpcClient { ActivePolicy = initialPolicy };
        using var viewModel = new SelfControlViewModel(ipcClient, new LocalizationService());
        await viewModel.LoadPolicyCommand.ExecuteAsync(null);

        Assert.True(viewModel.ShowBlockedListSearch);
        viewModel.BlockedListSearchQuery = "f.com";
        Assert.Single(viewModel.FilteredBlockedDomains);

        await viewModel.RemoveBlockedItemCommand.ExecuteAsync(viewModel.FilteredBlockedDomains[0]);

        Assert.False(viewModel.ShowBlockedListSearch);
        Assert.Equal(string.Empty, viewModel.BlockedListSearchQuery);
        Assert.Equal(5, viewModel.FilteredBlockedDomains.Count);
    }

    [Fact]
    public async Task WaitForPendingSaveAsync_ChainsMultipleRapidPropertyChanges()
    {
        var ipcClient = new FakeIpcClient
        {
            ActivePolicy = DevicePolicyBundle.Default,
            UpdateDelay = TimeSpan.FromMilliseconds(25)
        };
        using var viewModel = new SelfControlViewModel(ipcClient, new LocalizationService());
        await viewModel.LoadPolicyCommand.ExecuteAsync(null);

        viewModel.IsBlockCommonVpnPorts = true;
        viewModel.IsSafeSearchEnforced = false;
        await viewModel.WaitForPendingSaveAsync();

        Assert.Equal(2, ipcClient.PolicyUpdateCalls);
        Assert.True(ipcClient.ActivePolicy.EffectiveNetworkShield.BlockCommonVpnPorts);
        Assert.False(ipcClient.ActivePolicy.SafeSearchEnforced);
    }

    [Fact]
    public async Task PersistMutation_InteractivePromptThrowsOperationCanceled_RollsBackViewModelState()
    {
        var ipcClient = new FakeIpcClient
        {
            ActivePolicy = DevicePolicyBundle.Default,
            GuardianStatus = new GuardianStatusDto(HasPin: true, CooldownMinutes: 0, HasPendingUnlock: false, UnlockAtUtc: null, RemainingSeconds: 0, IsReadyToClaim: false, ClockTamperDetected: false),
            UpdateHandler = (_, token) => token is null
                ? [ShieldResult.Fail("ProtectionEngine", "Token required", errorCode: "TransitionTokenRequired")]
                : [ShieldResult.Ok("Policy")]
        };

        using var viewModel = new SelfControlViewModel(ipcClient, new LocalizationService())
        {
            PromptGuardianAuthorizationAsync = (_, _) => throw new OperationCanceledException("Page unloaded")
        };
        await viewModel.LoadPolicyCommand.ExecuteAsync(null);

        viewModel.IsSafeSearchEnforced = false;
        await viewModel.WaitForPendingSaveAsync();

        Assert.True(viewModel.IsSafeSearchEnforced);
    }

    [Fact]
    public void PopularSiteCatalog_AllIconKeys_MapToValidSymbolRegularEnumValues()
    {
        foreach (var service in Hisn.Core.Catalog.PopularSiteCatalog.All)
        {
            Assert.True(
                Enum.TryParse<Wpf.Ui.Controls.SymbolRegular>(service.IconKey, ignoreCase: false, out _),
                $"Invalid IconKey '{service.IconKey}' on service '{service.Id}'.");
        }
    }

    private sealed class FakeIpcClient : IIpcClient
    {
        public DevicePolicyBundle ActivePolicy { get; set; } = DevicePolicyBundle.Default;

        public GuardianStatusDto? GuardianStatus { get; set; }

        public TimeSpan UpdateDelay { get; set; } = TimeSpan.Zero;

        public int PolicyUpdateCalls { get; private set; }

        public DevicePolicyBundle? LastUpdatedPolicy { get; private set; }

        public Func<DevicePolicyBundle, ProtectionTransitionToken?, IReadOnlyList<ShieldResult>>? UpdateHandler { get; set; }

        public Func<string?, string, UnlockTokenResultDto>? UnlockHandler { get; set; }

        public Task<bool> PingServiceAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<ProtectionSnapshotDto?> GetProtectionSnapshotAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ProtectionSnapshotDto?>(new ProtectionSnapshotDto(
                IsOverallProtected: true,
                DnsMode: DnsProtectionMode.FamilyEnforced,
                ActiveProvider: FamilyDnsProvider.CloudflareFamily,
                ShieldStatuses: [],
                ActivePolicy: ActivePolicy,
                SnapshotTimeUtc: DateTimeOffset.UtcNow,
                ServiceVersion: "1.0.0"));

        public async Task<IReadOnlyList<ShieldResult>> RequestPolicyUpdateAsync(
            DevicePolicyBundle policy,
            ProtectionTransitionToken? token = null,
            CancellationToken cancellationToken = default)
        {
            if (UpdateDelay > TimeSpan.Zero)
            {
                await Task.Delay(UpdateDelay, cancellationToken);
            }

            PolicyUpdateCalls++;
            LastUpdatedPolicy = policy;
            if (UpdateHandler is not null)
            {
                var results = UpdateHandler(policy, token);
                if (results.All(r => r.Success) && results.Count > 0)
                {
                    ActivePolicy = policy;
                }
                return results;
            }

            ActivePolicy = policy;
            return [ShieldResult.Ok("Policy")];
        }

        public Task<IReadOnlyList<ShieldResult>> RequestEmergencyRollbackAsync(
            string reason,
            ProtectionTransitionToken? transitionToken,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ShieldResult>>([]);

        public Task<GuardianStatusDto?> GetGuardianStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(GuardianStatus);

        public Task<SetGuardianLockResultDto> SetGuardianLockAsync(
            string? newPin,
            int cooldownMinutes,
            string? currentPin,
            ProtectionTransitionToken? transitionToken = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new SetGuardianLockResultDto(Success: true, Status: "Ok", ErrorMessage: null));

        public Task<UnlockTokenResultDto> RequestUnlockTokenAsync(
            string? pin,
            string reason,
            CancellationToken cancellationToken = default)
        {
            if (UnlockHandler is not null)
            {
                return Task.FromResult(UnlockHandler(pin, reason));
            }

            return Task.FromResult(new UnlockTokenResultDto(Success: false, Status: "Denied", ErrorMessage: null, Token: null, RemainingSeconds: 0));
        }

        public Task<DiagnosticsExportResultDto> ExportDiagnosticsAsync(
            string outputDirectory,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DiagnosticsExportResultDto(false, null, "Not implemented"));

        public Task<GetManagedAppsResponseDto?> GetManagedAppsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<GetManagedAppsResponseDto?>(null);

        public Task<InspectAppFileResponseDto> InspectAppFileAsync(
            string filePath,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new InspectAppFileResponseDto(false, null, "Not implemented"));

        public Task<UninstallStatusDto?> GetUninstallStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<UninstallStatusDto?>(null);

        public Task<UninstallStatusDto?> RequestUninstallAsync(string reason, CancellationToken cancellationToken = default) =>
            Task.FromResult<UninstallStatusDto?>(null);

        public Task<UninstallStatusDto?> CancelUninstallAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<UninstallStatusDto?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

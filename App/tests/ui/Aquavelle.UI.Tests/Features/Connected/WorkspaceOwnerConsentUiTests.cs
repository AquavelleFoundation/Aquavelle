// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using Aquavelle.Assistant.Core;
using Aquavelle.Platform.Contracts;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Assistant;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Shell;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Innvt.Framework.AI.Abstractions;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    private static bool IsOsxArm64Host =>
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    [AvaloniaFact]
    public async Task R917_WorkspaceOwnerConsentViewModel_StartsOff_HonorsViewTargets_And_RevokesOnSignOutAndDispose()
    {
        var clock = new Clock();
        var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var consentVm = new WorkspaceOwnerConsentViewModel(session, initialWorkspacePath: Path.Combine(_directory, "ws-ui-test"), initialWorkspaceLabel: "UI Workspace");

        Assert.Equal(WorkspaceOwnerConsentStatus.DefaultOff, consentVm.ConsentStatus);
        Assert.False(consentVm.IsConsentActive);
        Assert.False(consentVm.AllowNativeHostProbe);
        Assert.Equal(AppText.Get("ui.assistant.owner.consent.title"), consentVm.PromptTitle);
        Assert.Equal(AppText.Get("ui.assistant.owner.consent.explanation"), consentVm.SessionExplanation);

        // Clicking Allow while native probe opt-in is false fails closed without activating consent.
        consentVm.AllowForSessionCommand.Execute(null);
        Assert.Equal(WorkspaceOwnerConsentStatus.HostNotQualified, consentVm.ConsentStatus);
        Assert.False(consentVm.IsConsentActive);

        // Explicitly opt in on osx-arm64 with promoted Wave 1C-1 / Wave 2B native manifest.
        if (IsOsxArm64Host)
        {
            consentVm.AllowNativeHostProbe = true;
            consentVm.UseLinkedConnectedActor = true;
            consentVm.AllowForSessionCommand.Execute(null);
            Assert.Equal(WorkspaceOwnerConsentStatus.Active, consentVm.ConsentStatus);
            Assert.Equal(WorkspaceOwnerMode.LinkedConnectedSession, consentVm.ConsentMode);
            Assert.True(consentVm.IsConsentActive);
            Assert.True(consentVm.CurrentEpoch >= 1);

            // Connected profile switch invalidates linked consent lease automatically.
            session.ProfileChoice = session.Profiles[1];
            Assert.Equal(WorkspaceOwnerConsentStatus.InvalidatedByTransition, consentVm.ConsentStatus);
            Assert.False(consentVm.IsConsentActive);

            // Re-grant under new profile, then verify view binding & "Revoke access" / "Refresh native capabilities" targets.
            consentVm.AllowForSessionCommand.Execute(null);
            Assert.True(consentVm.IsConsentActive);

            using var review = new ActionReviewViewModel(session);
            using var ask = new ConnectedAssistantViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "r917-ask.json")), new NoFiles());
            ask.AttachWorkspaceOwnerConsent(consentVm);

            var view = new ConnectedAssistantView { DataContext = ask };
            var window = new Window { Content = view };
            window.Show();
            try
            {
                var allowBtn = view.FindControl<Button>("AllowSessionConsentAction");
                var denyBtn = view.FindControl<Button>("DenySessionConsentAction");
                var revokeBtn = view.FindControl<Button>("RevokeSessionConsentAction");
                var refreshCapsBtn = view.FindControl<Button>("RefreshNativeCapabilitiesAction");
                Assert.NotNull(allowBtn);
                Assert.NotNull(denyBtn);
                Assert.NotNull(revokeBtn);
                Assert.NotNull(refreshCapsBtn);

                var declarations = view.GetCommandTargetDeclarations();
                var revokeDecl = Assert.Single(declarations, item => ReferenceEquals(item.Target, revokeBtn));
                Assert.Same(consentVm.RevokeAccessCommand, revokeDecl.ReadCommand(ask));
                var refreshCapsDecl = Assert.Single(declarations, item => ReferenceEquals(item.Target, refreshCapsBtn));
                Assert.Same(consentVm.RefreshNativeCapabilitiesCommand, refreshCapsDecl.ReadCommand(ask));

                await consentVm.RefreshNativeCapabilitiesCommand.ExecuteAsync(null);
                Assert.True(consentVm.IsNativeV03Negotiated);
                Assert.Contains("0.3", consentVm.NativeCapabilitiesSummary, StringComparison.Ordinal);
                Assert.Contains("mock", consentVm.AvailableNativeProviders, StringComparison.Ordinal);
                Assert.True(consentVm.HasActiveNativeHost);

                consentVm.RevokeAccessCommand.Execute(null);
                await consentVm.DrainNativeHostAsync(TestContext.Current.CancellationToken);
                Assert.Equal(WorkspaceOwnerConsentStatus.Revoked, consentVm.ConsentStatus);
                Assert.False(consentVm.IsConsentActive);
                Assert.False(consentVm.HasActiveNativeHost);
                Assert.Equal(string.Empty, consentVm.NativeCapabilitiesSummary);
            }
            finally
            {
                window.Close();
            }
        }
    }

    [AvaloniaFact]
    public async Task R917_ConnectedAssistant_OfflineLocalPrompt_ExecutesWithoutClient_And_DisposesCleanly()
    {
        if (!IsOsxArm64Host)
            return;

        var clock = new Clock();
        var http = new Gateway();
        using var offlineSession = new CloudSessionViewModel(
            new Authorization(clock),
            Path.Combine(_directory, "offline-gateway.json"),
            uri => new HttpClient(http) { BaseAddress = uri },
            clock);
        Assert.Null(offlineSession.Client);
        Assert.False(offlineSession.IsSignedIn);

        await using var consentVm = new WorkspaceOwnerConsentViewModel(
            offlineSession,
            initialWorkspacePath: Path.Combine(_directory, "ws-offline-local"),
            initialWorkspaceLabel: "Offline Local Workspace",
            initialStateDirectory: Path.Combine(_directory, "state-offline-local"))
        {
            AllowNativeHostProbe = true,
            Provider = "mock",
        };

        consentVm.AllowForSessionCommand.Execute(null);
        Assert.True(consentVm.IsConsentActive, consentVm.Status);

        using var review = new ActionReviewViewModel(offlineSession);
        using var ask = new ConnectedAssistantViewModel(
            offlineSession,
            review,
            new AppLocaleService(Path.Combine(_directory, "r917-offline-ask.json")),
            new NoFiles());
        ask.AttachWorkspaceOwnerConsent(consentVm);

        // Attachments must be refused in offline local execution mode.
        ask.Prompt = "ping";
        ask.Attachments.Add(new MediaDto
        {
            Id = Guid.NewGuid(),
            FileName = "photo.png",
            ContentType = "image/png",
            SizeBytes = 128
        });
        var refusedAttachment = await ask.RunLocalConsentedPromptAsync(TestContext.Current.CancellationToken);
        Assert.False(refusedAttachment.Admitted);
        Assert.False(refusedAttachment.RuntimeOpenInvoked);
        Assert.Contains("attachment", refusedAttachment.Detail ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        ask.Attachments.Clear();
        var localRun = await ask.RunLocalConsentedPromptAsync(TestContext.Current.CancellationToken);
        Assert.True(localRun.Admitted, localRun.Detail);
        Assert.True(localRun.RuntimeOpenInvoked);
        Assert.True(localRun.LeaseRemainedCurrentAfterEntry);
        Assert.Equal("mock", localRun.Provider);
        Assert.Contains("Mock provider", localRun.OutputText, StringComparison.Ordinal);
        Assert.Contains("Mock provider", ask.Response, StringComparison.Ordinal);
        Assert.Contains("Local Ava", ask.RunProvenance, StringComparison.Ordinal);
        Assert.True(consentVm.HasActiveNativeHost);

        await consentVm.DisposeAsync();
        Assert.Equal(WorkspaceOwnerConsentStatus.Disposed, consentVm.ConsentStatus);
        Assert.False(consentVm.HasActiveNativeHost);
        Assert.Empty(await consentVm.Controller.DrainDetachedHostsAsync(TestContext.Current.CancellationToken));
    }

    [AvaloniaFact]
    public async Task R917_VisualEnvironment_InactivityAndPrivacyTransitions_RevokeConsent_And_DrainNativeHostDeadlockFree()
    {
        var clock = new Clock();
        var auth = new Authorization(clock);
        var gateway = new Gateway();
        using var transport = new LifecycleTransport(gateway);
        using var session = await CreateLifecycleSessionAsync(auth, clock, transport);
        var env = new ConsentVisualEnvironment();

        using var workspace = new PlatformWorkspace(
            new AppLocaleService(Path.Combine(_directory, "r917-env-locale.json")),
            session,
            new LifecycleLocal(),
            new LifecycleArchives(),
            new LifecycleArchiveFiles(),
            new NoFiles(),
            new LifecyclePlayback(ValueTask.CompletedTask),
            new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "r917-env-drafts")),
            visualEnvironment: env);

        var consent = workspace.LocalSessionConsent;
        consent.UpdateWorkspaceIncarnation(Path.Combine(_directory, "r917-env-ws"), "Environment Guard Workspace");
        consent.AllowNativeHostProbe = true;
        consent.Provider = "mock";

        // Inactive visual environment refuses new consent grant fail-closed.
        env.SetActive(false);
        consent.AllowForSessionCommand.Execute(null);
        Assert.False(consent.IsConsentActive);
        Assert.NotEqual(WorkspaceOwnerConsentStatus.Active, consent.ConsentStatus);

        env.SetActive(true);
        if (!IsOsxArm64Host)
            return;

        consent.AllowForSessionCommand.Execute(null);
        Assert.True(consent.IsConsentActive, consent.Status);
        var epochAfterGrant = consent.CurrentEpoch;

        await consent.RefreshNativeCapabilitiesCommand.ExecuteAsync(null);
        Assert.True(consent.HasActiveNativeHost);
        Assert.True(consent.IsNativeV03Negotiated);

        // Inactivity transition immediately revokes active consent and triggers deadlock-free DrainNativeHostAsync().
        env.SetActive(false);
        Assert.False(consent.IsConsentActive);
        Assert.Equal(WorkspaceOwnerConsentStatus.Revoked, consent.ConsentStatus);
        Assert.False(consent.HasActiveNativeHost);
        Assert.True(consent.CurrentEpoch > epochAfterGrant);
        Assert.Equal(string.Empty, consent.NativeCapabilitiesSummary);

        await consent.DrainNativeHostAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Empty(await consent.Controller.DrainDetachedHostsAsync(TestContext.Current.CancellationToken));

        // Reactivation never auto-re-grants consent.
        env.SetActive(true);
        Assert.False(consent.IsConsentActive);
        Assert.Equal(WorkspaceOwnerConsentStatus.Revoked, consent.ConsentStatus);

        // Re-grant, re-open native host, then lose privacy observation currentness -> immediately revokes & drains.
        consent.AllowForSessionCommand.Execute(null);
        Assert.True(consent.IsConsentActive);
        await consent.RefreshNativeCapabilitiesCommand.ExecuteAsync(null);
        Assert.True(consent.HasActiveNativeHost);

        env.SetObservationCurrent(false);
        Assert.False(consent.IsConsentActive);
        Assert.Equal(WorkspaceOwnerConsentStatus.Revoked, consent.ConsentStatus);
        Assert.False(consent.HasActiveNativeHost);

        await consent.DrainNativeHostAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Empty(await consent.Controller.DrainDetachedHostsAsync(TestContext.Current.CancellationToken));
    }

    [AvaloniaFact]
    public async Task R917_CloudSession_SignOut_ProfileSwitch_And_Quiescing_ViaPlatformWorkspace_InvalidateConsentAndDrainHost()
    {
        if (!IsOsxArm64Host)
            return;

        var clock = new Clock();
        var auth = new Authorization(clock);
        var gateway = new Gateway();
        using var transport = new LifecycleTransport(gateway);
        using var session = await CreateLifecycleSessionAsync(auth, clock, transport);
        var env = new ConsentVisualEnvironment();

        using var workspace = new PlatformWorkspace(
            new AppLocaleService(Path.Combine(_directory, "r917-session-locale.json")),
            session,
            new LifecycleLocal(),
            new LifecycleArchives(),
            new LifecycleArchiveFiles(),
            new NoFiles(),
            new LifecyclePlayback(ValueTask.CompletedTask),
            new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "r917-session-drafts")),
            visualEnvironment: env);

        var consent = workspace.LocalSessionConsent;
        consent.UpdateWorkspaceIncarnation(Path.Combine(_directory, "r917-session-ws"), "Session Lifecycle Workspace");
        consent.AllowNativeHostProbe = true;
        consent.UseLinkedConnectedActor = true;
        consent.Provider = "mock";

        consent.AllowForSessionCommand.Execute(null);
        Assert.True(consent.IsConsentActive, consent.Status);
        var epochBeforeSwitch = consent.CurrentEpoch;
        await consent.RefreshNativeCapabilitiesCommand.ExecuteAsync(null);
        Assert.True(consent.HasActiveNativeHost);

        // Profile switch invalidates linked consent epoch and drains native host cleanly.
        session.ProfileChoice = session.Profiles[1];
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while ((session.CurrentProfile?.Id != session.Profiles[1].Id ||
                session.IsChangingContext ||
                consent.ConsentStatus != WorkspaceOwnerConsentStatus.InvalidatedByTransition) &&
               DateTime.UtcNow < deadline)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(
            consent.ConsentStatus == WorkspaceOwnerConsentStatus.InvalidatedByTransition,
            $"Expected InvalidatedByTransition, got {consent.ConsentStatus}; current={session.CurrentProfile?.Id}; p1={session.Profiles[1].Id}; choice={session.ProfileChoice?.Id}; changing={session.IsChangingContext}; ready={session.IsContextReady}; switchPending={session.IsSwitchPending}; msg={session.Message}; opFail={session.OperationFailure?.ToString() ?? "null"}; hasDrafts={session.HasConnectedDrafts?.Invoke()}; draftFeatures={(workspace.Stream.HasDraft ? "Stream," : "")}{(workspace.Bloom.HasDraft ? "Bloom," : "")}{(workspace.Atlas.HasDraft ? "Atlas," : "")}{(workspace.Grove.HasDraft ? "Grove," : "")}{(workspace.Market.HasDraft ? "Market," : "")}{(workspace.Haven.HasDraft ? "Haven," : "")}{(workspace.People.HasDraft ? "People," : "")}{(workspace.Ask.HasDraft ? "Ask," : "")}{(workspace.Projects.HasDraft ? "Projects," : "")}{(workspace.Review.HasDraft ? "Review," : "")}{(workspace.Moderation.HasDraft ? "Moderation," : "")}{(workspace.Weather.HasDraft ? "Weather," : "")}");
        Assert.False(consent.IsConsentActive);
        Assert.False(consent.HasActiveNativeHost);
        Assert.True(consent.CurrentEpoch > epochBeforeSwitch);
        await consent.DrainNativeHostAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Empty(await consent.Controller.DrainDetachedHostsAsync(TestContext.Current.CancellationToken));

        // Grant LocalDeviceSession while signed in, open host, then sign out -> context-clear revokes & drains.
        consent.UseLinkedConnectedActor = false;
        consent.AllowForSessionCommand.Execute(null);
        Assert.True(consent.IsConsentActive);
        await consent.RefreshNativeCapabilitiesCommand.ExecuteAsync(null);
        Assert.True(consent.HasActiveNativeHost);

        await session.SignOutCommand.ExecuteAsync(null);
        Assert.False(session.IsSignedIn);
        Assert.False(consent.IsConsentActive);
        Assert.False(consent.HasActiveNativeHost);
        await consent.DrainNativeHostAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Empty(await consent.Controller.DrainDetachedHostsAsync(TestContext.Current.CancellationToken));

        // Re-grant, open host, then trigger ConfigureCommand (ConnectionWorkQuiescing) -> PlatformWorkspace revokes & drains.
        consent.AllowForSessionCommand.Execute(null);
        Assert.True(consent.IsConsentActive);
        await consent.RefreshNativeCapabilitiesCommand.ExecuteAsync(null);
        Assert.True(consent.HasActiveNativeHost);

        await session.ConfigureCommand.ExecuteAsync(null);
        Assert.False(consent.IsConsentActive);
        Assert.False(consent.HasActiveNativeHost);
        Assert.Empty(await consent.Controller.DrainDetachedHostsAsync(TestContext.Current.CancellationToken));
    }

    [AvaloniaFact]
    public async Task R917_WorkspaceOwnerConsentViewModel_AttachmentModality_RefusesBeforeSubmitRunAsync()
    {
        if (!IsOsxArm64Host)
            return;

        var clock = new Clock();
        var http = new Gateway();
        using var offlineSession = new CloudSessionViewModel(
            new Authorization(clock),
            Path.Combine(_directory, "modality-offline-gateway.json"),
            uri => new HttpClient(http) { BaseAddress = uri },
            clock);

        await using var consentVm = new WorkspaceOwnerConsentViewModel(
            offlineSession,
            initialWorkspacePath: Path.Combine(_directory, "ws-modality-test"),
            initialWorkspaceLabel: "Modality Test Workspace",
            initialStateDirectory: Path.Combine(_directory, "state-modality-test"))
        {
            AllowNativeHostProbe = true,
            Provider = "mock",
        };

        consentVm.AllowForSessionCommand.Execute(null);
        Assert.True(consentVm.IsConsentActive, consentVm.Status);

        var imageAttachment = new WorkspaceOwnerAttachmentInfo("sample.png", "image/png", 256);
        var refused = await consentVm.RunLocalConsentedTurnAsync(
            "Describe sample",
            attachments: [imageAttachment],
            ct: TestContext.Current.CancellationToken);
        Assert.Null(refused.RunId);
        Assert.Null(refused.Completion);
        Assert.Contains("text prompts only", refused.Detail ?? string.Empty, StringComparison.Ordinal);

        var allowed = await consentVm.RunLocalConsentedTurnAsync(
            "ping",
            ct: TestContext.Current.CancellationToken);
        Assert.True(allowed.Admitted, allowed.Detail);
        Assert.NotNull(allowed.Completion);
        Assert.True(allowed.Completion.Succeeded);
    }

    [AvaloniaFact]
    public async Task R917_R1027_WorkspaceOwnerConsentViewModel_UnifiedAiClient_EnforcesConsentAndCloudEgressBoundaries()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new Clock();
        var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        var profileDir = Path.Combine(_directory, "profile-unified-ui");
        var wsDir = Path.Combine(_directory, "ws-unified-ui");
        Directory.CreateDirectory(profileDir);
        var roleBinding = new Innvt.Framework.Abstractions.Lifecycle.CanonicalLocalInstanceRoleBinding(
            Innvt.Framework.Abstractions.Lifecycle.LocalInstanceRole.Test,
            Innvt.Framework.Abstractions.Lifecycle.LocalInstanceHostKind.Desktop,
            "aquavelle-ui-test",
            profileDir,
            ".instance.lock");

        await using var consentVm = new WorkspaceOwnerConsentViewModel(
            session,
            initialWorkspacePath: wsDir,
            initialWorkspaceLabel: "Unified UI Workspace",
            localInstanceRoleBinding: roleBinding)
        {
            AllowNativeHostProbe = true,
            Provider = "mock",
        };

        Assert.NotNull(consentVm.LocalModelCacheLocation);
        Assert.Equal(Path.Combine(profileDir, "ava-ai", "state"), consentVm.LocalModelCacheLocation.AvaStateDirectory);
        Assert.Equal(Path.Combine(profileDir, "ava-ai", "models"), consentVm.LocalModelCacheLocation.ModelsDirectory);
        Assert.Same(Innvt.Framework.AI.Abstractions.NullFailClosedCloudCredentialProvider.Instance, consentVm.CloudCredentialProvider);
        Assert.NotNull(consentVm.Intelligence);
        Assert.False(consentVm.AllowCloudAiEscalation);
        Assert.Equal(AiHardwareTier.DesktopUnifiedMemory, consentVm.ReportedHardwareTier);
        Assert.Equal(AiExecutionRoutingMode.Unspecified, consentVm.ActiveAiRoutingMode);

        // Unconsented state cannot opt into cloud escalation or run unified AI.
        consentVm.AllowCloudAiEscalation = true;
        Assert.False(consentVm.AllowCloudAiEscalation);
        Assert.Equal(AiExecutionRoutingMode.Unspecified, consentVm.ActiveAiRoutingMode);

        var unconsentedAvail = await consentVm.UnifiedAiClient.GetAvailabilityAsync(ct);
        Assert.False(unconsentedAvail.IsLocalAvaCoreReady);
        Assert.Equal(ProviderDiscoveryError.Unauthorized, unconsentedAvail.Error);

        var unconsentedChat = await consentVm.UnifiedAiClient.CompleteChatAsync(
            new AiChatRequest([new AiChatMessage(AiChatRole.User, "ping")], AiRoutingPolicy.OfflineOnlyDefault),
            ct);
        Assert.False(unconsentedChat.Succeeded);
        Assert.Equal("workspace_consent_required", unconsentedChat.ErrorCode);

        // System-1 guard works deterministically offline even before session consent.
        var secretSafety = await consentVm.UnifiedAiClient.EvaluateAsync(
            new AiSafetyCheckRequest("Leak sk-test-secret-1234", AiSafetyDirection.OutboundCloudPayload, AiBackendKind.CloudProvider),
            ct);
        Assert.Equal(AiSafetyAction.Block, secretSafety.Action);
        Assert.False(secretSafety.AllowsCloudEgress);

        if (!IsOsxArm64Host)
            return;

        // LocalDeviceSession stays OfflineOnly and refuses cloud escalation/routing fail-closed.
        consentVm.UseLinkedConnectedActor = false;
        consentVm.AllowForSessionCommand.Execute(null);
        Assert.True(consentVm.IsConsentActive, consentVm.Status);
        Assert.Equal(WorkspaceOwnerMode.LocalDeviceSession, consentVm.ConsentMode);
        Assert.Equal(AiExecutionRoutingMode.OfflineOnly, consentVm.ActiveAiRoutingMode);

        consentVm.AllowCloudAiEscalation = true;
        Assert.False(consentVm.AllowCloudAiEscalation);
        Assert.Equal(AiExecutionRoutingMode.OfflineOnly, consentVm.ActiveAiRoutingMode);

        var refusedCloudInLocal = await consentVm.UnifiedAiClient.CompleteChatAsync(
            new AiChatRequest([new AiChatMessage(AiChatRole.User, "hello")], AiRoutingPolicy.HybridWithPiiGuardDefault(allowCloudEgress: true)),
            ct);
        Assert.False(refusedCloudInLocal.Succeeded);
        Assert.Equal("cloud_egress_requires_linked_connected_consent", refusedCloudInLocal.ErrorCode);

        var liveAvail = await consentVm.UnifiedAiClient.GetAvailabilityAsync(ct);
        Assert.True(liveAvail.IsLocalAvaCoreReady, liveAvail.DiagnosticNote);
        Assert.False(liveAvail.IsCloudConfigured);
        Assert.False(liveAvail.LocalModels.IsDefaultOrEmpty);
        Assert.Contains(liveAvail.LocalModels, m => m.ModelId.Contains("gemma", StringComparison.OrdinalIgnoreCase));

        var liveLocalChat = await consentVm.UnifiedAiClient.CompleteChatAsync(
            new AiChatRequest([new AiChatMessage(AiChatRole.User, "ping")], AiRoutingPolicy.OfflineOnlyDefault),
            ct);
        Assert.True(liveLocalChat.Succeeded, liveLocalChat.ErrorMessage);
        Assert.Equal(AiBackendKind.LocalAvaCore, liveLocalChat.ExecutedBackend);
        Assert.Contains("Mock provider", liveLocalChat.Content, StringComparison.Ordinal);

        var liveDraft = await consentVm.Intelligence.DraftDocumentSummaryAsync(
            title: "Bog Orchid",
            body: "Observed fresh basal rosette in Sphagnum lawn.",
            ct: ct);
        Assert.True(liveDraft.Succeeded, liveDraft.ErrorMessage);
        Assert.Equal(AiBackendKind.LocalAvaCore, liveDraft.ExecutedBackend);
        Assert.Contains("Mock provider", liveDraft.DraftText, StringComparison.Ordinal);

        await consentVm.UnloadLocalBrainCommand.ExecuteAsync(null);
        Assert.Contains("Unloaded", consentVm.Status, StringComparison.Ordinal);

        // LinkedConnectedSession supports explicit opt-in cloud routing & resets cleanly on profile switch or revoke.
        consentVm.UseLinkedConnectedActor = true;
        consentVm.AllowForSessionCommand.Execute(null);
        Assert.True(consentVm.IsConsentActive, consentVm.Status);
        Assert.Equal(WorkspaceOwnerMode.LinkedConnectedSession, consentVm.ConsentMode);
        Assert.Equal(AiExecutionRoutingMode.OfflineOnly, consentVm.ActiveAiRoutingMode);

        consentVm.AllowCloudAiEscalation = true;
        Assert.True(consentVm.AllowCloudAiEscalation);
        Assert.Equal(AiExecutionRoutingMode.HybridWithPiiGuard, consentVm.ActiveAiRoutingMode);

        session.ProfileChoice = session.Profiles[1];
        Assert.False(consentVm.IsConsentActive);
        Assert.False(consentVm.AllowCloudAiEscalation);
        Assert.Equal(AiExecutionRoutingMode.Unspecified, consentVm.ActiveAiRoutingMode);

        await consentVm.DrainNativeHostAsync(ct);
        Assert.Empty(await consentVm.Controller.DrainDetachedHostsAsync(ct));
    }

    private sealed class ConsentVisualEnvironment : IVisualEnvironment
    {
        public VisualEnvironmentSnapshot Snapshot { get; private set; } = new() { IsObservationCurrent = true };
        public event EventHandler? Changed;

        public void Refresh() => Changed?.Invoke(this, EventArgs.Empty);

        public void SetActive(bool active)
        {
            Snapshot = Snapshot with { IsActive = active };
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void SetObservationCurrent(bool isCurrent)
        {
            Snapshot = Snapshot with { IsObservationCurrent = isCurrent };
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

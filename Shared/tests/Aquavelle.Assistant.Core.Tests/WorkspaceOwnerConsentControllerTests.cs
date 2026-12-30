// SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Innvt.Framework.AI.Ava;

namespace Aquavelle.Assistant.Core.Tests;

public sealed class WorkspaceOwnerConsentControllerTests
{
    private static bool IsOsxArm64Host =>
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    internal static AssistantConfigurationReviewSnapshot CreateSnapshot(WorkspaceIncarnation incarnation, string provider = "mock") =>
        new(
            workspacePath: incarnation.WorkspacePath,
            workspaceLabel: incarnation.WorkspaceLabel,
            destination: "local-ava-session",
            profileLabel: incarnation.WorkspaceLabel,
            role: "workspace-notes",
            provider: provider,
            instructions: "Summarize local notes.",
            narrowingJson: "{\"scope\":\"workspace\"}",
            changedFields: ["Provider", "Instructions"]);

    private static AvaNativeManifest CreateManifest(bool runtimeOpenQualified = true, bool lifetimeQualified = true) =>
        new(
            Schema: AvaNativeManifest.ExpectedSchema,
            AbiVersion: 1,
            ProtocolVersion: 1,
            MetadataVersion: "0.2",
            PackageVersion: "0.1.0",
            TargetTriple: "aarch64-apple-darwin",
            Architecture: "arm64",
            Rid: "osx-arm64",
            MinimumOs: "14.0",
            LibraryFilename: "libava_mobile_ffi.dylib",
            ArtifactPath: "osx-arm64/libava_mobile_ffi.dylib",
            InstallName: "@rpath/libava_mobile_ffi.dylib",
            LibraryBytes: 24_029_104L,
            LibrarySha256: "007891771774a8afee3128181b3e44d0f31ad2960939b5541913065b6bc1f6ac",
            ExportedSymbols:
            [
                "ava_abi_version", "ava_runtime_open", "ava_submit", "ava_next_event",
                "ava_cancel", "ava_buffer_release", "ava_runtime_shutdown", "ava_runtime_close",
                "ava_memkernel_open", "ava_memkernel_upsert", "ava_memkernel_query",
                "ava_memkernel_build_brief", "ava_memkernel_ingest_report",
                "ava_memkernel_snapshot", "ava_memkernel_close",
                "ava_firecrawl_scrape", "ava_firecrawl_crawl",
                "ava_firecrawl_map", "ava_firecrawl_extract_to_memkernel"
            ],
            QualificationStage: runtimeOpenQualified && lifetimeQualified ? "bounded-engine-lifetime" : "loader-and-ABI",
            RuntimeOpenQualified: runtimeOpenQualified,
            BoundedEngineLifetimeQualified: lifetimeQualified,
            LoaderSmokeVerified: true);

    internal static AvaNativeIntakeReport CreateProbeReport(bool qualified) =>
        new(
            Status: qualified ? AvaNativeIntakeStatus.RuntimeOpenQualifiedReady : AvaNativeIntakeStatus.LoaderAndAbiVerifiedRuntimeHeld,
            IsEnabledByDefault: false,
            RuntimeOpenInvoked: false,
            LibraryReleasedCleanly: true,
            ObservedAbiVersion: 1,
            Manifest: CreateManifest(runtimeOpenQualified: qualified, lifetimeQualified: qualified),
            StagedBinaryPath: "/tmp/libava_mobile_ffi.dylib",
            Detail: qualified ? "Qualified." : "Unqualified.");

    private static WorkspaceOwnerConsentController CreateControllerWithFakeProbe(
        bool qualified = true,
        bool allowSmokeSuccess = true,
        Action? onSmokeCalled = null)
    {
        return new WorkspaceOwnerConsentController(
            probeRunner: (allowLoaderProbe, _) => allowLoaderProbe
                ? CreateProbeReport(qualified)
                : AvaNativeIntakeProbe.Probe(allowLoaderProbe: false),
            smokeRunner: (_, statePath, workspacePath, _) =>
            {
                onSmokeCalled?.Invoke();
                return new AvaNativeSmokeProbeResult(
                    GateStatus: AvaNativeIntakeStatus.RuntimeOpenQualifiedReady,
                    IsEnabledByDefault: false,
                    RuntimeOpenInvoked: allowSmokeSuccess,
                    IsPinnedForProcessLifetime: allowSmokeSuccess,
                    LibraryReleasedAfterOpen: false,
                    Manifest: CreateManifest(),
                    SmokeReport: new AvaRuntimeSmokeReport(
                        Succeeded: allowSmokeSuccess,
                        FailureStep: allowSmokeSuccess ? null : "run_submit",
                        FailureReason: allowSmokeSuccess ? null : "failed",
                        OpenStatus: AvaStatus.Ok,
                        ShutdownStatus: AvaStatus.Ok,
                        CloseStatus: AvaStatus.Ok,
                        WorkspaceId: "ws-1",
                        SessionId: "sess-1",
                        RunId: "run-1",
                        StreamedEventCount: 1,
                        SawTerminalRunEvent: true,
                        IsOwnershipUnresolved: false,
                        UnresolvedBufferIds: Array.Empty<ulong>()),
                    Detail: allowSmokeSuccess ? "OK" : "Failed");
            });
    }

    [Fact]
    public void Controller_IsOffByDefault_And_FailsClosedOnUnqualifiedHostOrMissingActor()
    {
        Assert.False(WorkspaceOwnerConsentController.DefaultEnabled);

        using var controller = CreateControllerWithFakeProbe(qualified: true);
        Assert.Equal(WorkspaceOwnerConsentStatus.DefaultOff, controller.CurrentStatus);
        Assert.Equal(WorkspaceOwnerMode.None, controller.CurrentMode);
        Assert.False(controller.IsActive);
        Assert.False(controller.GrantsInferenceAuthority);
        Assert.False(controller.GrantsRemoteTransmissionAuthority);
        Assert.False(controller.GrantsAgeOrGuardianAuthority);

        var incarnation = new WorkspaceIncarnation("/tmp/aquavelle-ws-1", "Field Notes");
        var snapshot = CreateSnapshot(incarnation);

        Assert.False(controller.TryAuthorizeOperation("op-1", incarnation, snapshot, out var unconsented, out _));
        Assert.Null(unconsented);

        var notNow = controller.DenyForNow();
        Assert.False(notNow.Succeeded);
        Assert.Equal(WorkspaceOwnerConsentStatus.DeniedNotNow, notNow.Status);

        var probeDisabled = controller.TryGrantSessionConsent(
            WorkspaceOwnerMode.LocalDeviceSession, incarnation, snapshot, allowNativeHostProbe: false);
        Assert.False(probeDisabled.Succeeded);
        Assert.Equal(WorkspaceOwnerConsentStatus.HostNotQualified, probeDisabled.Status);

        var missingActor = controller.TryGrantSessionConsent(
            WorkspaceOwnerMode.LinkedConnectedSession, incarnation, snapshot, connectedActor: null, allowNativeHostProbe: true);
        Assert.False(missingActor.Succeeded);

        using var unqualifiedController = CreateControllerWithFakeProbe(qualified: false);
        var held = unqualifiedController.TryGrantSessionConsent(
            WorkspaceOwnerMode.LocalDeviceSession, incarnation, snapshot, allowNativeHostProbe: true);
        Assert.False(held.Succeeded);
        Assert.Equal(WorkspaceOwnerConsentStatus.HostNotQualified, held.Status);
        Assert.Null(held.Binding);
    }

    [Fact]
    public async Task SessionConsent_Revoke_WorkspaceReopen_ABA_And_ConnectedSignOut_EnforceEpochFencing()
    {
        var smokeCount = 0;
        await using var controller = CreateControllerWithFakeProbe(qualified: true, onSmokeCalled: () => smokeCount++);
        var incarnationA1 = new WorkspaceIncarnation("/tmp/aquavelle-ws-aba", "Greenhouse");
        var snapshot1 = CreateSnapshot(incarnationA1);

        var grant1 = controller.TryGrantSessionConsent(
            WorkspaceOwnerMode.LocalDeviceSession, incarnationA1, snapshot1, allowNativeHostProbe: true);
        Assert.True(grant1.Succeeded);
        Assert.Equal(WorkspaceOwnerConsentStatus.Active, grant1.Status);
        Assert.NotNull(grant1.Binding);
        Assert.True(grant1.Binding.IsLeaseCurrent());
        Assert.False(grant1.Binding.GrantsInferenceAuthority);
        Assert.False(grant1.Binding.GrantsRemoteTransmissionAuthority);
        Assert.False(grant1.Binding.GrantsAgeOrGuardianAuthority);

        var smokeOk = controller.TryRunConsentedMockSmoke(grant1.Binding, "/tmp/state", "/tmp/workspace");
        Assert.True(smokeOk.Admitted);
        Assert.Equal(1, smokeCount);

        // Changed configuration is refused under active enrollment without re-consent.
        var editedSnapshot = CreateSnapshot(incarnationA1, provider: "other-local");
        Assert.False(controller.TryAuthorizeOperation("op-edited", incarnationA1, editedSnapshot, out _, out _));

        // Clicking "Not now" never promotes unapproved configuration.
        var declined = controller.DenyForNow();
        Assert.False(declined.Succeeded);

        // Revoke synchronously invalidates existing leases before returning, and same-data re-grant cannot revive old lease (A-B-A).
        var revoked = controller.RevokeAccess();
        Assert.True(revoked.Succeeded);
        Assert.Equal(WorkspaceOwnerConsentStatus.Revoked, controller.CurrentStatus);
        Assert.False(grant1.Binding.IsLeaseCurrent());

        var blockedAfterRevoke = controller.TryRunConsentedMockSmoke(grant1.Binding, "/tmp/state", "/tmp/workspace");
        Assert.False(blockedAfterRevoke.Admitted);
        Assert.Equal(1, smokeCount);

        var blockedCapsAfterRevoke = await controller.TryQueryNativeCapabilitiesAsync(grant1.Binding, "/tmp/state");
        Assert.False(blockedCapsAfterRevoke.Admitted);
        Assert.False(blockedCapsAfterRevoke.RuntimeOpenInvoked);
        Assert.Null(blockedCapsAfterRevoke.Capabilities);

        var blockedTurnAfterRevoke = await controller.TryRunConsentedManagedTurnAsync(grant1.Binding, "/tmp/state", "/tmp/workspace", "ping");
        Assert.False(blockedTurnAfterRevoke.Admitted);
        Assert.False(blockedTurnAfterRevoke.RuntimeOpenInvoked);
        Assert.Null(blockedTurnAfterRevoke.RunId);

        var grant2 = controller.TryGrantSessionConsent(
            WorkspaceOwnerMode.LocalDeviceSession, incarnationA1, snapshot1, allowNativeHostProbe: true);
        Assert.True(grant2.Succeeded);
        Assert.True(grant2.Epoch > grant1.Epoch);
        Assert.False(grant1.Binding.IsLeaseCurrent());
        Assert.True(grant2.Binding!.IsLeaseCurrent());

        // Reopening the exact SAME path with a new WorkspaceIncarnation invalidates prior lease.
        var incarnationA2 = new WorkspaceIncarnation("/tmp/aquavelle-ws-aba", "Greenhouse");
        controller.NotifyWorkspaceChanged(incarnationA2);
        Assert.Equal(WorkspaceOwnerConsentStatus.InvalidatedByTransition, controller.CurrentStatus);
        Assert.False(grant2.Binding.IsLeaseCurrent());

        // Connected actor switch / sign-out invalidates LinkedConnectedSession while preserving pure LocalDeviceSession.
        var actor = new ConnectedOwnerActor(Guid.NewGuid(), Guid.NewGuid(), new Uri("https://gateway.example"), 1, 1);
        var linkedSnap = CreateSnapshot(incarnationA2);
        var linkedGrant = controller.TryGrantSessionConsent(
            WorkspaceOwnerMode.LinkedConnectedSession, incarnationA2, linkedSnap, connectedActor: actor, allowNativeHostProbe: true);
        Assert.True(linkedGrant.Succeeded);
        Assert.True(linkedGrant.Binding!.IsLeaseCurrent());

        controller.NotifyConnectedContextChanged(null);
        Assert.False(linkedGrant.Binding.IsLeaseCurrent());
        Assert.Equal(WorkspaceOwnerConsentStatus.InvalidatedByTransition, controller.CurrentStatus);

        var localOnly = controller.TryGrantSessionConsent(
            WorkspaceOwnerMode.LocalDeviceSession, incarnationA2, linkedSnap, allowNativeHostProbe: true);
        Assert.True(localOnly.Succeeded);
        controller.NotifyConnectedContextChanged(actor);
        Assert.True(localOnly.Binding!.IsLeaseCurrent());
    }

    [Fact]
    public void LiveOptIn_TryRunConsentedMockSmoke_OnOsxArm64_RequiresActiveConsent_And_ExecutesAbi1Smoke()
    {
        if (!IsOsxArm64Host)
            return;

        using var controller = new WorkspaceOwnerConsentController();
        var tempRoot = Path.Combine(Path.GetTempPath(), "aquavelle-r917-live-" + Guid.NewGuid().ToString("N"));
        try
        {
            var stateDir = Path.Combine(tempRoot, "state");
            var workspaceDir = Path.Combine(tempRoot, "workspace");
            Directory.CreateDirectory(stateDir);
            Directory.CreateDirectory(workspaceDir);

            var incarnation = new WorkspaceIncarnation(workspaceDir, "Consented Live Workspace");
            var snapshot = CreateSnapshot(incarnation);

            var granted = controller.TryGrantSessionConsent(
                WorkspaceOwnerMode.LocalDeviceSession, incarnation, snapshot, allowNativeHostProbe: true);
            Assert.True(granted.Succeeded, granted.Detail);
            Assert.NotNull(granted.Binding);

            var live = controller.TryRunConsentedMockSmoke(granted.Binding, stateDir, workspaceDir);
            Assert.True(live.Admitted, live.Detail);
            Assert.True(live.RuntimeOpenInvoked);
            Assert.True(live.LeaseRemainedCurrentAfterEntry);
            Assert.NotNull(live.ProbeSmoke?.SmokeReport);
            Assert.True(live.ProbeSmoke.SmokeReport.Succeeded);
            Assert.Equal(AvaStatus.Ok, live.ProbeSmoke.SmokeReport.OpenStatus);
            Assert.Equal(AvaStatus.Ok, live.ProbeSmoke.SmokeReport.ShutdownStatus);
            Assert.Equal(AvaStatus.Ok, live.ProbeSmoke.SmokeReport.CloseStatus);
            Assert.False(live.ProbeSmoke.SmokeReport.IsOwnershipUnresolved);

            controller.RevokeAccess();
            var refused = controller.TryRunConsentedMockSmoke(granted.Binding, stateDir, workspaceDir);
            Assert.False(refused.Admitted);
            Assert.False(refused.RuntimeOpenInvoked);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task LiveOptIn_QueryCapabilities_RunManagedTurn_RefuseUnknownProvider_And_DrainOnRevokeTransitionDispose_OnOsxArm64()
    {
        if (!IsOsxArm64Host)
            return;

        var tempRoot = Path.Combine(Path.GetTempPath(), "aquavelle-r917-managed-" + Guid.NewGuid().ToString("N"));
        try
        {
            var stateDir = Path.Combine(tempRoot, "state");
            var workspaceDir = Path.Combine(tempRoot, "workspace");
            Directory.CreateDirectory(stateDir);
            Directory.CreateDirectory(workspaceDir);

            await using var controller = new WorkspaceOwnerConsentController();
            var incarnation1 = new WorkspaceIncarnation(workspaceDir, "Managed Live Workspace");
            var snapshot1 = CreateSnapshot(incarnation1, provider: "mock");

            var granted = controller.TryGrantSessionConsent(
                WorkspaceOwnerMode.LocalDeviceSession, incarnation1, snapshot1, allowNativeHostProbe: true);
            Assert.True(granted.Succeeded, granted.Detail);
            Assert.NotNull(granted.Binding);

            var caps = await controller.TryQueryNativeCapabilitiesAsync(granted.Binding, stateDir);
            Assert.True(caps.Admitted, caps.Detail);
            Assert.Equal(WorkspaceOwnerConsentStatus.Active, caps.ConsentStatus);
            Assert.True(caps.RuntimeOpenInvoked);
            Assert.True(caps.LeaseRemainedCurrentAfterEntry);
            Assert.NotNull(caps.Capabilities);
            Assert.NotNull(caps.Capabilities.EvaCapabilitiesProtocol);
            Assert.True(caps.Capabilities.EvaCapabilitiesProtocol.SupportsV03);
            Assert.Equal(AvaCapabilitiesProtocolConstants.NegotiatedNativeSchemaId, caps.Capabilities.EvaCapabilitiesProtocol.NegotiatedNativeSchema);
            Assert.NotNull(controller.LastNativeCapabilities);
            Assert.True(controller.HasActiveManagedHost);

            var streamedEvents = new List<AvaManagedRunEvent>();
            var turn = await controller.TryRunConsentedManagedTurnAsync(
                granted.Binding,
                stateDir,
                workspaceDir,
                "ping",
                onEvent: streamedEvents.Add);
            Assert.True(turn.Admitted, turn.Detail);
            Assert.Equal(WorkspaceOwnerConsentStatus.Active, turn.ConsentStatus);
            Assert.True(turn.RuntimeOpenInvoked);
            Assert.True(turn.LeaseRemainedCurrentAfterEntry);
            Assert.Equal("mock", turn.Provider);
            Assert.False(string.IsNullOrWhiteSpace(turn.WorkspaceId));
            Assert.False(string.IsNullOrWhiteSpace(turn.SessionId));
            Assert.False(string.IsNullOrWhiteSpace(turn.RunId));
            Assert.Contains("Mock provider", turn.OutputText, StringComparison.Ordinal);
            Assert.NotNull(turn.Completion);
            Assert.True(turn.Completion.Succeeded, turn.Completion.ErrorMessage);
            Assert.True(turn.Completion.SawTerminalRunEvent);
            Assert.True(turn.Completion.SawOperationFinished);
            Assert.NotEmpty(streamedEvents);

            // Revoke drains managed host cleanly and invalidates prior lease & cached capabilities.
            var revoke = controller.RevokeAccess();
            Assert.True(revoke.Succeeded);
            Assert.False(granted.Binding.IsLeaseCurrent());
            Assert.False(controller.HasActiveManagedHost);
            Assert.Null(controller.LastNativeCapabilities);

            var revokeDrain = await controller.DrainDetachedHostsAsync();
            var revokeReport = Assert.Single(revokeDrain);
            Assert.True(revokeReport.Succeeded, revokeReport.ErrorMessage);
            Assert.False(revokeReport.IsOwnershipUnresolved);

            var refusedAfterRevoke = await controller.TryRunConsentedManagedTurnAsync(
                granted.Binding,
                stateDir,
                workspaceDir,
                "after-revoke");
            Assert.False(refusedAfterRevoke.Admitted);
            Assert.False(refusedAfterRevoke.RuntimeOpenInvoked);

            // Unknown / unbundled provider must be refused without fabricating model weights.
            var unlistedSnapshot = CreateSnapshot(incarnation1, provider: "unlisted-model");
            var unlistedGrant = controller.TryGrantSessionConsent(
                WorkspaceOwnerMode.LocalDeviceSession, incarnation1, unlistedSnapshot, allowNativeHostProbe: true);
            Assert.True(unlistedGrant.Succeeded, unlistedGrant.Detail);
            Assert.NotNull(unlistedGrant.Binding);

            var unlistedCaps = await controller.TryQueryNativeCapabilitiesAsync(unlistedGrant.Binding, stateDir);
            Assert.True(unlistedCaps.Admitted);
            Assert.True(unlistedCaps.RuntimeOpenInvoked);
            Assert.Null(unlistedCaps.Capabilities);
            Assert.Contains("unlisted-model", unlistedCaps.Detail ?? string.Empty, StringComparison.Ordinal);

            var unlistedTurn = await controller.TryRunConsentedManagedTurnAsync(
                unlistedGrant.Binding,
                stateDir,
                workspaceDir,
                "should-refuse");
            Assert.True(unlistedTurn.Admitted);
            Assert.Null(unlistedTurn.RunId);
            Assert.Null(unlistedTurn.Completion);
            Assert.Equal(string.Empty, unlistedTurn.OutputText);
            Assert.Contains("unlisted-model", unlistedTurn.Detail ?? string.Empty, StringComparison.Ordinal);

            // Workspace transition drains managed host cleanly and invalidates prior lease.
            var incarnation2 = new WorkspaceIncarnation(workspaceDir, "Reopened Workspace");
            controller.NotifyWorkspaceChanged(incarnation2);
            Assert.False(unlistedGrant.Binding.IsLeaseCurrent());
            Assert.False(controller.HasActiveManagedHost);
            var transitionDrain = await controller.DrainDetachedHostsAsync();
            var transitionReport = Assert.Single(transitionDrain);
            Assert.True(transitionReport.Succeeded, transitionReport.ErrorMessage);
            Assert.False(transitionReport.IsOwnershipUnresolved);

            // None-bundled provider refuses run execution cleanly, and DisposeAsync drains active host cleanly.
            var noneBundledSnapshot = CreateSnapshot(incarnation2, provider: "none-bundled");
            var noneBundledGrant = controller.TryGrantSessionConsent(
                WorkspaceOwnerMode.LocalDeviceSession, incarnation2, noneBundledSnapshot, allowNativeHostProbe: true);
            Assert.True(noneBundledGrant.Succeeded);
            Assert.NotNull(noneBundledGrant.Binding);

            var noneBundledCaps = await controller.TryQueryNativeCapabilitiesAsync(noneBundledGrant.Binding, stateDir);
            Assert.True(noneBundledCaps.Admitted);
            Assert.NotNull(noneBundledCaps.Capabilities);
            Assert.True(controller.HasActiveManagedHost);

            var noneBundledTurn = await controller.TryRunConsentedManagedTurnAsync(
                noneBundledGrant.Binding,
                stateDir,
                workspaceDir,
                "should-not-fabricate");
            Assert.True(noneBundledTurn.Admitted);
            Assert.Null(noneBundledTurn.RunId);
            Assert.Null(noneBundledTurn.Completion);
            Assert.Contains("none-bundled", noneBundledTurn.Detail ?? string.Empty, StringComparison.Ordinal);

            await controller.DisposeAsync();
            Assert.Equal(WorkspaceOwnerConsentStatus.Disposed, controller.CurrentStatus);
            Assert.False(controller.HasActiveManagedHost);
            Assert.Null(controller.LastNativeCapabilities);
            Assert.False(noneBundledGrant.Binding.IsLeaseCurrent());
            Assert.Empty(await controller.DrainDetachedHostsAsync());
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task V03Descriptors_ModalityMismatch_And_ByteLimitExceeded_RefuseBeforeSubmitRunAsync()
    {
        using var fakeApi = new FakeManagedAvaApi(() => BuildV03CapabilitiesJson(new('a', 64), "llama-fixture", contextRequestBytes: 256));
        await using var controller = CreateFakeHostController(fakeApi);

        var tempRoot = Path.Combine(Path.GetTempPath(), "aquavelle-r917-v03-align-" + Guid.NewGuid().ToString("N"));
        try
        {
            var stateDir = Path.Combine(tempRoot, "state");
            var workspaceDir = Path.Combine(tempRoot, "workspace");
            Directory.CreateDirectory(stateDir);
            Directory.CreateDirectory(workspaceDir);

            var incarnation = new WorkspaceIncarnation(workspaceDir, "V03 Alignment Workspace");
            var textOnlySnap = CreateSnapshot(incarnation, provider: "local");
            var textOnlyGrant = controller.TryGrantSessionConsent(
                WorkspaceOwnerMode.LocalDeviceSession, incarnation, textOnlySnap, allowNativeHostProbe: true);
            Assert.True(textOnlyGrant.Succeeded);

            // Image attachment against vision=false provider must fail before SubmitRunAsync.
            var imageAttachment = new WorkspaceOwnerAttachmentInfo("leaf.png", "image/png", 128);
            var refusedImageTurn = await controller.TryRunConsentedManagedTurnAsync(
                textOnlyGrant.Binding!,
                stateDir,
                workspaceDir,
                "Inspect this photo",
                attachments: [imageAttachment]);
            Assert.Null(refusedImageTurn.RunId);
            Assert.Null(refusedImageTurn.Completion);
            Assert.Contains("vision=false", refusedImageTurn.Detail ?? string.Empty, StringComparison.Ordinal);
            Assert.Equal(0, fakeApi.RunSubmitCount);

            // Prompt exceeding declared context_request_bytes must fail before SubmitRunAsync.
            var oversizedTurn = await controller.TryRunConsentedManagedTurnAsync(
                textOnlyGrant.Binding!,
                stateDir,
                workspaceDir,
                new string('x', 512));
            Assert.Null(oversizedTurn.RunId);
            Assert.Null(oversizedTurn.Completion);
            Assert.Contains("context_request_bytes", oversizedTurn.Detail ?? string.Empty, StringComparison.Ordinal);
            Assert.Equal(0, fakeApi.RunSubmitCount);

            // Provider advertising vision=true still refuses image attachments cleanly before SubmitRunAsync when Protocol v1 is text-only.
            var visionSnap = CreateSnapshot(incarnation, provider: "vision-local");
            var visionGrant = controller.TryGrantSessionConsent(
                WorkspaceOwnerMode.LocalDeviceSession, incarnation, visionSnap, allowNativeHostProbe: true);
            Assert.True(visionGrant.Succeeded);

            var visionAttachmentRefused = await controller.TryRunConsentedManagedTurnAsync(
                visionGrant.Binding!,
                stateDir,
                workspaceDir,
                "Inspect this photo",
                attachments: [imageAttachment]);
            Assert.Null(visionAttachmentRefused.RunId);
            Assert.Null(visionAttachmentRefused.Completion);
            Assert.Contains("text prompts only", visionAttachmentRefused.Detail ?? string.Empty, StringComparison.Ordinal);
            Assert.Equal(0, fakeApi.RunSubmitCount);

            // Valid text-only prompt within declared limit succeeds through SubmitRunAsync.
            var localTurnGrant = controller.TryGrantSessionConsent(
                WorkspaceOwnerMode.LocalDeviceSession, incarnation, textOnlySnap, allowNativeHostProbe: true);
            Assert.True(localTurnGrant.Succeeded);

            var validTurn = await controller.TryRunConsentedManagedTurnAsync(
                localTurnGrant.Binding!,
                stateDir,
                workspaceDir,
                "ping");
            Assert.True(validTurn.Admitted, validTurn.Detail);
            Assert.NotNull(validTurn.Completion);
            Assert.True(validTurn.Completion.Succeeded);
            Assert.Equal("fake-run-1", validTurn.RunId);
            Assert.Equal("Fake response", validTurn.OutputText);
            Assert.Equal(1, fakeApi.RunSubmitCount);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task V03Descriptors_MissingV03OrInvalidProvenance_RefuseCapabilitiesAndTurnBeforeSubmit()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "aquavelle-r917-v03-invalid-" + Guid.NewGuid().ToString("N"));
        try
        {
            var stateDir = Path.Combine(tempRoot, "state");
            var workspaceDir = Path.Combine(tempRoot, "workspace");
            Directory.CreateDirectory(stateDir);
            Directory.CreateDirectory(workspaceDir);

            const string v02OnlyJson = """
            {
              "providers": {
                "local": { "tools": false, "vision": false, "structured_output": false, "streaming": true }
              },
              "tools": ["file_read"],
              "task_delegate_scope": "actual_task_bound_normal_run_with_family_policy_review",
              "desktop_automation": false,
              "process_execution": false,
              "autonomy": "supervised"
            }
            """;

            using var v02Api = new FakeManagedAvaApi(() => v02OnlyJson);
            await using var controller = CreateFakeHostController(v02Api);
            var incarnation = new WorkspaceIncarnation(workspaceDir, "Invalid Capabilities Workspace");
            var snap = CreateSnapshot(incarnation, provider: "local");
            var grant = controller.TryGrantSessionConsent(
                WorkspaceOwnerMode.LocalDeviceSession, incarnation, snap, allowNativeHostProbe: true);
            Assert.True(grant.Succeeded);

            var caps = await controller.TryQueryNativeCapabilitiesAsync(grant.Binding!, stateDir);
            Assert.Null(caps.Capabilities);
            Assert.Null(controller.LastNativeCapabilities);
            Assert.Contains("0.3", caps.Detail ?? string.Empty, StringComparison.Ordinal);

            var turn = await controller.TryRunConsentedManagedTurnAsync(grant.Binding!, stateDir, workspaceDir, "ping");
            Assert.Null(turn.RunId);
            Assert.Null(turn.Completion);
            Assert.Equal(0, v02Api.RunSubmitCount);

            // Null descriptor ("unknown": null) selected as provider must also fail closed before SubmitRunAsync.
            using var nullDescApi = new FakeManagedAvaApi(() => BuildV03CapabilitiesJson(new('b', 64), "llama-fixture"));
            await using var nullDescController = CreateFakeHostController(nullDescApi);
            var unknownGrant = nullDescController.TryGrantSessionConsent(
                WorkspaceOwnerMode.LocalDeviceSession, incarnation, CreateSnapshot(incarnation, provider: "unknown"), allowNativeHostProbe: true);
            Assert.True(unknownGrant.Succeeded);

            var unknownCaps = await nullDescController.TryQueryNativeCapabilitiesAsync(unknownGrant.Binding!, stateDir);
            Assert.Null(unknownCaps.Capabilities);
            Assert.Contains("null or missing 0.3 descriptor", unknownCaps.Detail ?? string.Empty, StringComparison.Ordinal);

            var unknownTurn = await nullDescController.TryRunConsentedManagedTurnAsync(unknownGrant.Binding!, stateDir, workspaceDir, "ping");
            Assert.Null(unknownTurn.RunId);
            Assert.Equal(0, nullDescApi.RunSubmitCount);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task V03DescriptorRefresh_FingerprintOrModelDrift_InvalidatesEpoch_DrainsHost_And_RefusesStaleBinding()
    {
        var currentFingerprint = new string('1', 64);
        var currentModelId = "llama-fixture-v1";
        using var fakeApi = new FakeManagedAvaApi(() => BuildV03CapabilitiesJson(currentFingerprint, currentModelId));
        await using var controller = CreateFakeHostController(fakeApi);

        var tempRoot = Path.Combine(Path.GetTempPath(), "aquavelle-r917-v03-drift-" + Guid.NewGuid().ToString("N"));
        try
        {
            var stateDir = Path.Combine(tempRoot, "state");
            var workspaceDir = Path.Combine(tempRoot, "workspace");
            Directory.CreateDirectory(stateDir);
            Directory.CreateDirectory(workspaceDir);

            var incarnation = new WorkspaceIncarnation(workspaceDir, "Refresh Drift Workspace");
            var snap = CreateSnapshot(incarnation, provider: "local");
            var grant1 = controller.TryGrantSessionConsent(
                WorkspaceOwnerMode.LocalDeviceSession, incarnation, snap, allowNativeHostProbe: true);
            Assert.True(grant1.Succeeded);
            var bindingEpoch1 = grant1.Binding!;

            var initialCaps = await controller.TryQueryNativeCapabilitiesAsync(bindingEpoch1, stateDir);
            Assert.True(initialCaps.Admitted, initialCaps.Detail);
            Assert.NotNull(initialCaps.Capabilities);
            Assert.Equal(grant1.Epoch, controller.LastNativeCapabilitiesEpoch);
            Assert.True(controller.HasActiveManagedHost);

            // Simulate descriptor refresh drift (changed fingerprint and model_id).
            currentFingerprint = new string('9', 64);
            currentModelId = "llama-fixture-v2";

            var driftedRefresh = await controller.TryQueryNativeCapabilitiesAsync(bindingEpoch1, stateDir);
            Assert.False(driftedRefresh.Admitted);
            Assert.False(driftedRefresh.LeaseRemainedCurrentAfterEntry);
            Assert.Null(driftedRefresh.Capabilities);
            Assert.Equal(WorkspaceOwnerConsentStatus.InvalidatedByTransition, controller.CurrentStatus);
            Assert.True(controller.CurrentEpoch > grant1.Epoch);
            Assert.False(bindingEpoch1.IsLeaseCurrent());
            Assert.False(controller.HasActiveManagedHost);
            Assert.Null(controller.LastNativeCapabilities);
            Assert.Null(controller.LastNativeCapabilitiesEpoch);

            var drainReports = await controller.DrainDetachedHostsAsync();
            var closedReport = Assert.Single(drainReports);
            Assert.True(closedReport.Succeeded, closedReport.ErrorMessage);
            Assert.False(closedReport.IsOwnershipUnresolved);

            // Stale binding from invalidated epoch 1 must be refused before runtime_open.
            var openCountBefore = fakeApi.RuntimeOpenCount;
            var staleTurn = await controller.TryRunConsentedManagedTurnAsync(bindingEpoch1, stateDir, workspaceDir, "ping");
            Assert.False(staleTurn.Admitted);
            Assert.False(staleTurn.RuntimeOpenInvoked);
            Assert.Equal(openCountBefore, fakeApi.RuntimeOpenCount);
            Assert.Equal(0, fakeApi.RunSubmitCount);

            // Re-grant at epoch 3, verify initial capabilities, then drift right before turn -> turn refused without SubmitRunAsync.
            var grant2 = controller.TryGrantSessionConsent(
                WorkspaceOwnerMode.LocalDeviceSession, incarnation, snap, allowNativeHostProbe: true);
            Assert.True(grant2.Succeeded);
            Assert.True(grant2.Epoch > grant1.Epoch);

            var caps2 = await controller.TryQueryNativeCapabilitiesAsync(grant2.Binding!, stateDir);
            Assert.True(caps2.Admitted);
            Assert.NotNull(caps2.Capabilities);

            currentFingerprint = new string('e', 64);
            var driftedTurn = await controller.TryRunConsentedManagedTurnAsync(grant2.Binding!, stateDir, workspaceDir, "ping");
            Assert.False(driftedTurn.Admitted);
            Assert.False(driftedTurn.LeaseRemainedCurrentAfterEntry);
            Assert.Null(driftedTurn.RunId);
            Assert.Equal(0, fakeApi.RunSubmitCount);
            Assert.Equal(WorkspaceOwnerConsentStatus.InvalidatedByTransition, controller.CurrentStatus);
            Assert.False(grant2.Binding!.IsLeaseCurrent());
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task TryGrantSessionConsent_HostNotQualifiedAfterActiveConsent_AdvancesEpochClearsCapabilitiesAndDetachesHost()
    {
        var allowQualified = true;
        using var fakeApi = new FakeManagedAvaApi(() => BuildV03CapabilitiesJson(new string('2', 64), "llama-fixture"));
        await using var controller = new WorkspaceOwnerConsentController(
            probeRunner: (allowLoaderProbe, _) => allowLoaderProbe && allowQualified
                ? CreateProbeReport(qualified: true)
                : CreateProbeReport(qualified: false),
            smokeRunner: (_, _, _, _) => throw new NotSupportedException(),
            hostOpener: (options, ct) => AvaManagedSessionHost.OpenAsync(fakeApi, options, ct));

        var tempRoot = Path.Combine(Path.GetTempPath(), $"aq-host-fail-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var stateDir = Path.Combine(tempRoot, "state");
            var workspaceDir = Path.Combine(tempRoot, "workspace");
            Directory.CreateDirectory(stateDir);
            Directory.CreateDirectory(workspaceDir);

            var incarnation = new WorkspaceIncarnation(workspaceDir, "Requalify Workspace");
            var snap = CreateSnapshot(incarnation, provider: "local");
            var grant1 = controller.TryGrantSessionConsent(
                WorkspaceOwnerMode.LocalDeviceSession, incarnation, snap, allowNativeHostProbe: true);
            Assert.True(grant1.Succeeded);

            var caps = await controller.TryQueryNativeCapabilitiesAsync(grant1.Binding!, stateDir);
            Assert.True(caps.Admitted, caps.Detail);
            Assert.NotNull(controller.LastNativeCapabilities);
            Assert.Equal(grant1.Epoch, controller.LastNativeCapabilitiesEpoch);
            Assert.True(controller.HasActiveManagedHost);

            allowQualified = false;
            var failedGrant = controller.TryGrantSessionConsent(
                WorkspaceOwnerMode.LocalDeviceSession, incarnation, snap, allowNativeHostProbe: true);
            Assert.False(failedGrant.Succeeded);
            Assert.Equal(WorkspaceOwnerConsentStatus.HostNotQualified, failedGrant.Status);
            Assert.True(controller.CurrentEpoch > grant1.Epoch);
            Assert.Equal(controller.CurrentEpoch, failedGrant.Epoch);
            Assert.False(grant1.Binding!.IsLeaseCurrent());
            Assert.Null(controller.LastNativeCapabilities);
            Assert.Null(controller.LastNativeCapabilitiesEpoch);
            Assert.False(controller.HasActiveManagedHost);

            var drained = await controller.DrainDetachedHostsAsync();
            var closedReport = Assert.Single(drained);
            Assert.True(closedReport.Succeeded, closedReport.ErrorMessage);
            Assert.False(closedReport.IsOwnershipUnresolved);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    internal static WorkspaceOwnerConsentController CreateFakeHostController(FakeManagedAvaApi api) =>
        new(
            probeRunner: (allowLoaderProbe, _) => allowLoaderProbe
                ? CreateProbeReport(qualified: true)
                : AvaNativeIntakeProbe.Probe(allowLoaderProbe: false),
            smokeRunner: (_, _, _, _) => throw new NotSupportedException(),
            hostOpener: (options, ct) => AvaManagedSessionHost.OpenAsync(api, options, ct));

    internal static string BuildV03CapabilitiesJson(string localFingerprint, string localModelId, ulong contextRequestBytes = 1024)
    {
        var visionFingerprint = new string('5', 64);
        return $$"""
        {
          "providers": {
            "local": { "tools": false, "vision": false, "structured_output": false, "streaming": true },
            "vision-local": { "tools": false, "vision": true, "structured_output": false, "streaming": true },
            "unknown": { "tools": false, "vision": false, "structured_output": false, "streaming": true }
          },
          "tools": ["file_read"],
          "task_delegate_scope": "actual_task_bound_normal_run_with_family_policy_review",
          "desktop_automation": false,
          "process_execution": false,
          "autonomy": "supervised",
          "provider_descriptors": {
            "unknown": null,
            "local": {
              "kind": "legacy",
              "fingerprint": "{{localFingerprint}}",
              "snapshot": {
                "descriptor_version": 1,
                "adapter_revision": "ava-http-json-stream-v2",
                "identity": { "backend": "http", "kind": "ollama", "model": "{{localModelId}}" },
                "capabilities": { "tools": false, "vision": false, "structured_output": false, "streaming": true },
                "declared_limits": {
                  "context_request_bytes": { "value": {{contextRequestBytes}}, "provenance": "http-owner" },
                  "output_tokens": { "value": 256, "provenance": "http-owner" }
                }
              }
            },
            "vision-local": {
              "kind": "legacy",
              "fingerprint": "{{visionFingerprint}}",
              "snapshot": {
                "descriptor_version": 1,
                "adapter_revision": "ava-http-json-stream-v2",
                "identity": { "backend": "http", "kind": "ollama", "model": "llava-fixture" },
                "capabilities": { "tools": false, "vision": true, "structured_output": false, "streaming": true },
                "declared_limits": {
                  "context_request_bytes": { "value": 4096, "provenance": "http-owner" },
                  "output_tokens": { "value": 256, "provenance": "http-owner" }
                }
              }
            }
          },
          "eva_capabilities_protocol": {
            "supported_versions": [[0, 2], [0, 3]],
            "default_version": [0, 2],
            "negotiated_native_schema": "urn:eva:proposal:provider-capabilities:0.3",
            "profiles": {
              "unknown": {
                "binding_kind": null,
                "descriptor_kind": null,
                "fingerprint": null,
                "capabilities": { "tools": false, "vision": false, "structured_output": false, "streaming": true },
                "declared_limits": { "context_request_bytes": null, "output_tokens": null }
              },
              "local": {
                "binding_kind": "model",
                "descriptor_kind": "legacy",
                "fingerprint": "{{localFingerprint}}",
                "provider_kind": "ollama",
                "model_id": "{{localModelId}}",
                "capabilities": { "tools": false, "vision": false, "structured_output": false, "streaming": true },
                "declared_limits": {
                  "context_request_bytes": { "value": {{contextRequestBytes}}, "provenance": "http-owner" },
                  "output_tokens": { "value": 256, "provenance": "http-owner" }
                }
              },
              "vision-local": {
                "binding_kind": "model",
                "descriptor_kind": "legacy",
                "fingerprint": "{{visionFingerprint}}",
                "provider_kind": "ollama",
                "model_id": "llava-fixture",
                "capabilities": { "tools": false, "vision": true, "structured_output": false, "streaming": true },
                "declared_limits": {
                  "context_request_bytes": { "value": 4096, "provenance": "http-owner" },
                  "output_tokens": { "value": 256, "provenance": "http-owner" }
                }
              }
            }
          }
        }
        """;
    }

    internal sealed class FakeManagedAvaApi(Func<string> capabilitiesJsonProvider) : IAvaNativeApi, IDisposable
    {
        private sealed class HandleState
        {
            public ConcurrentQueue<byte[]> Events { get; } = new();
            public volatile bool Shutdown;
            public volatile bool Closed;
        }

        private readonly ConcurrentDictionary<ulong, HandleState> _handles = new();
        private readonly ConcurrentDictionary<ulong, nint> _allocatedBuffers = new();
        private long _nextHandle;
        private long _nextOpId;
        private long _nextBufferId;
        private int _runtimeOpenCount;
        private int _runSubmitCount;

        public AvaModuleGeneration Generation { get; } = new(1);
        public bool IsPinnedForProcessLifetime => false;
        public int RuntimeOpenCount => Volatile.Read(ref _runtimeOpenCount);
        public int RunSubmitCount => Volatile.Read(ref _runSubmitCount);
        public ConcurrentQueue<string> SubmittedJsonPayloads { get; } = new();

        public uint AbiVersion() => AvaAbiConstants.ExpectedAbiVersion;

        public AvaStatus RuntimeOpen(ReadOnlySpan<byte> utf8Path, out ulong handle)
        {
            Interlocked.Increment(ref _runtimeOpenCount);
            handle = (ulong)Interlocked.Increment(ref _nextHandle);
            _handles[handle] = new HandleState();
            return AvaStatus.Ok;
        }

        public AvaStatus Submit(ulong handle, ReadOnlySpan<byte> utf8Json, out ulong operation)
        {
            if (handle == 0 || !_handles.TryGetValue(handle, out var state) || state.Closed || state.Shutdown)
            {
                operation = 0;
                return AvaStatus.Closed;
            }

            operation = (ulong)Interlocked.Increment(ref _nextOpId);
            SubmittedJsonPayloads.Enqueue(Encoding.UTF8.GetString(utf8Json));
            using var doc = JsonDocument.Parse(utf8Json.ToArray());
            var root = doc.RootElement;
            var reqId = root.GetProperty("id").GetString()!;
            var method = root.GetProperty("command").GetProperty("method").GetString()!;

            switch (method)
            {
                case "hello":
                    EnqueueResponse(state, operation, reqId, """{"protocol_version":1}""");
                    EnqueueFinished(state, operation, reqId);
                    break;
                case "capabilities_list":
                    EnqueueResponse(state, operation, reqId, capabilitiesJsonProvider());
                    EnqueueFinished(state, operation, reqId);
                    break;
                case "workspace_open":
                    EnqueueResponse(state, operation, reqId, """{"workspace_id":"fake-ws-1"}""");
                    EnqueueFinished(state, operation, reqId);
                    break;
                case "session_create":
                    EnqueueResponse(state, operation, reqId, """{"session_id":"fake-sess-1"}""");
                    EnqueueFinished(state, operation, reqId);
                    break;
                case "run_submit":
                    Interlocked.Increment(ref _runSubmitCount);
                    EnqueueResponse(state, operation, reqId, """{"run_id":"fake-run-1"}""");
                    EnqueueEvent(state, operation, 1, "provider.event", """{"event":{"type":"text_delta","delta":"Fake response"}}""");
                    EnqueueEvent(state, operation, 2, "run.finished", """{"status":"completed"}""");
                    EnqueueFinished(state, operation, reqId);
                    break;
                default:
                    EnqueueResponse(state, operation, reqId, "{}");
                    EnqueueFinished(state, operation, reqId);
                    break;
            }

            return AvaStatus.Ok;
        }

        public AvaStatus NextEvent(ulong handle, uint timeoutMs, out AvaNativeBuffer buffer)
        {
            if (handle == 0 || !_handles.TryGetValue(handle, out var state) || state.Closed)
            {
                buffer = default;
                return AvaStatus.Closed;
            }

            if (state.Events.TryDequeue(out var payload))
            {
                var id = (ulong)Interlocked.Increment(ref _nextBufferId);
                var ptr = Marshal.AllocHGlobal(payload.Length);
                Marshal.Copy(payload, 0, ptr, payload.Length);
                _allocatedBuffers[id] = ptr;
                buffer = new AvaNativeBuffer(id, ptr, (ulong)payload.Length);
                return AvaStatus.Ok;
            }

            if (state.Shutdown)
            {
                buffer = default;
                return AvaStatus.Closed;
            }

            Thread.Sleep(5);
            buffer = default;
            return AvaStatus.Empty;
        }

        public AvaStatus Cancel(ulong handle, ulong operation) => AvaStatus.Ok;

        public AvaStatus BufferRelease(ulong bufferId)
        {
            if (_allocatedBuffers.TryRemove(bufferId, out var ptr) && ptr != IntPtr.Zero)
                Marshal.FreeHGlobal(ptr);
            return AvaStatus.Ok;
        }

        public AvaStatus RuntimeShutdown(ulong handle)
        {
            if (_handles.TryGetValue(handle, out var state))
                state.Shutdown = true;
            return AvaStatus.Ok;
        }

        public AvaStatus RuntimeClose(ulong handle)
        {
            if (_handles.TryGetValue(handle, out var state))
                state.Closed = true;
            return AvaStatus.Ok;
        }

        public void Dispose()
        {
            foreach (var kv in _allocatedBuffers)
            {
                if (_allocatedBuffers.TryRemove(kv.Key, out var ptr) && ptr != IntPtr.Zero)
                    Marshal.FreeHGlobal(ptr);
            }
        }

        private static void EnqueueResponse(HandleState state, ulong operationId, string requestId, string resultJson)
        {
            var envelope = $$"""
            {
              "version": 1,
              "kind": "response",
              "operation_id": {{operationId}},
              "response": {
                "version": 1,
                "id": "{{requestId}}",
                "result": {{resultJson}}
              }
            }
            """;
            state.Events.Enqueue(Encoding.UTF8.GetBytes(envelope));
        }

        private static void EnqueueEvent(HandleState state, ulong operationId, long sequence, string kind, string dataJson)
        {
            var envelope = $$"""
            {
              "version": 1,
              "kind": "event",
              "operation_id": {{operationId}},
              "event": {
                "sequence": {{sequence}},
                "kind": "{{kind}}",
                "data": {{dataJson}}
              }
            }
            """;
            state.Events.Enqueue(Encoding.UTF8.GetBytes(envelope));
        }

        private static void EnqueueFinished(HandleState state, ulong operationId, string requestId)
        {
            var envelope = $$"""
            {
              "version": 1,
              "kind": "operation_finished",
              "operation_id": {{operationId}},
              "request_id": "{{requestId}}",
              "cancel_requested": false
            }
            """;
            state.Events.Enqueue(Encoding.UTF8.GetBytes(envelope));
        }
    }
}

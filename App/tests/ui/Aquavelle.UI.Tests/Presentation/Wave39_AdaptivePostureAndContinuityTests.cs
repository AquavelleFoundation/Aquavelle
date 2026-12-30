// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Aquavelle contributors.
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Assistant.Core;
using Aquavelle.Domain.Enums;
using Aquavelle.Presentation.Assistant;
using Aquavelle.Presentation.Design;
using Aquavelle.Presentation.Platform;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Presentation.Shell;
using Aquavelle.UI.Platform;
using Aquavelle.UI.Shell;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Abstractions.Presentation;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Core.Layout;
using Innvt.Framework.Core.Lifecycle;

namespace Aquavelle.UI.Tests.Presentation;

public sealed class Wave39_AdaptivePostureAndContinuityTests
{
    [AvaloniaFact]
    public void WorkspaceShell_DefaultAndNonReceivedSnapshots_StayFailClosedStandardWithoutSynthesizingHinge()
    {
        using var shell = new TestPostureShell();

        Assert.Equal(CapabilityKnowledgeKind.Unknown, shell.CurrentWindowRegionSnapshot.Knowledge);
        Assert.Equal(AdaptivePostureMode.Unknown, shell.ResolvedPostureMode);
        Assert.Equal(AdaptiveNavigationLayoutKind.SinglePaneCompact, shell.ResolvedNavigationLayoutKind);
        Assert.False(shell.CurrentNavigationPlan.IsPostureKnown);
        Assert.True(shell.CurrentNavigationPlan.PreservesActiveTaskCustody);
        Assert.False(shell.AvoidsHingeOcclusion);
        Assert.Equal(ShellDeviceProfile.Standard, shell.DeviceProfile);
        Assert.Equal(0d, shell.FoldableHingeGap);

        var interaction = new AdaptivePreservedInteractionState(
            SelectionId: "proj-42",
            DraftRevisionToken: "draft-rev-7",
            CaretOffset: 12,
            ScrollOffset: 96.5,
            LogicalFocusKey: "workspace.title",
            ActiveOperationToken: "save-op-3");

        var missing = new WindowRegionSnapshot(
            CapabilityKnowledgeKind.Missing,
            920,
            700,
            1,
            ReadOnlySpan<WindowReservedRegion>.Empty);

        var plan = shell.ApplyWindowRegionSnapshot(missing, interaction);
        Assert.Equal(AdaptivePostureMode.Unknown, plan.ResolvedPosture);
        Assert.False(plan.IsPostureKnown);
        Assert.Same(interaction, shell.PreservedInteractionState);
        Assert.Same(interaction, plan.PreservedState);
        Assert.Equal(ShellDeviceProfile.Standard, shell.DeviceProfile);
        Assert.Equal(0d, shell.FoldableHingeGap);
    }

    [AvaloniaFact]
    public void WorkspaceShell_BookTabletopAndSpatialSnapshots_SwitchProfileAndPreserveInteractionStateReference()
    {
        using var shell = new TestPostureShell();
        var preserved = new AdaptivePreservedInteractionState(
            SelectionId: "proj-9",
            DraftRevisionToken: "rev-11",
            CaretOffset: 5,
            ScrollOffset: 140d,
            LogicalFocusKey: "entry.notes",
            ActiveOperationToken: "pending-sync-1");

        var book = new WindowRegionSnapshot(
            CapabilityKnowledgeKind.Received,
            920,
            700,
            generation: 4,
            new WindowReservedRegion[]
            {
                new(WindowReservedRegionKind.HingeOrFold, WindowRegionOcclusionKind.Separating, 448, 0, 24, 700),
            });

        var bookPlan = shell.ApplyWindowRegionSnapshot(book, preserved);
        Assert.Equal(AdaptivePostureMode.Book, bookPlan.ResolvedPosture);
        Assert.Equal(AdaptiveNavigationLayoutKind.DualPaneFoldAware, bookPlan.LayoutKind);
        Assert.True(shell.AvoidsHingeOcclusion);
        Assert.Equal(448d, bookPlan.PrimaryPaneMinWidth);
        Assert.Equal(448d, bookPlan.SecondaryPaneMinWidth);
        Assert.Equal(ShellDeviceProfile.Foldable, shell.DeviceProfile);
        Assert.Equal(24d, shell.FoldableHingeGap);
        Assert.Equal(DeviceFormFactorClass.FoldableDualPane, shell.CurrentFormFactor);
        Assert.Same(preserved, shell.PreservedInteractionState);

        // Stale monotonic generation is rejected without clobbering active plan or interaction custody.
        var stale = new WindowRegionSnapshot(
            CapabilityKnowledgeKind.Received,
            390,
            844,
            generation: 3,
            ReadOnlySpan<WindowReservedRegion>.Empty);
        var ignored = shell.ApplyWindowRegionSnapshot(stale);
        Assert.Equal(AdaptivePostureMode.Book, ignored.ResolvedPosture);
        Assert.Equal(4, shell.CurrentWindowRegionSnapshot.Generation);
        Assert.Same(preserved, shell.PreservedInteractionState);

        // Tabletop posture retains exact minor hinge axis without discarding preserved state.
        var tabletop = new WindowRegionSnapshot(
            CapabilityKnowledgeKind.Received,
            700,
            900,
            generation: 5,
            new WindowReservedRegion[]
            {
                new(WindowReservedRegionKind.HingeOrFold, WindowRegionOcclusionKind.Separating, 0, 440, 700, 20),
            });
        var tabletopPlan = shell.ApplyWindowRegionSnapshot(tabletop);
        Assert.Equal(AdaptivePostureMode.Tabletop, tabletopPlan.ResolvedPosture);
        Assert.Equal(AdaptiveNavigationLayoutKind.DualPaneFoldAware, tabletopPlan.LayoutKind);
        Assert.Equal(ShellDeviceProfile.Foldable, shell.DeviceProfile);
        Assert.Equal(20d, shell.FoldableHingeGap);
        Assert.Same(preserved, tabletopPlan.PreservedState);

        // Spatial overlay maps cleanly to SpatialWindow and clears hinge gap.
        var spatial = new WindowRegionSnapshot(
            CapabilityKnowledgeKind.Received,
            1200,
            800,
            generation: 6,
            new WindowReservedRegion[]
            {
                new(WindowReservedRegionKind.FloatingOverlay, WindowRegionOcclusionKind.None, 24, 24, 160, 44),
            });
        var spatialPlan = shell.ApplyWindowRegionSnapshot(spatial);
        Assert.Equal(AdaptivePostureMode.SpatialWindow, spatialPlan.ResolvedPosture);
        Assert.Equal(AdaptiveNavigationLayoutKind.SpatialFloating, spatialPlan.LayoutKind);
        Assert.Equal(ShellDeviceProfile.Spatial, shell.DeviceProfile);
        Assert.Equal(0d, shell.FoldableHingeGap);
        Assert.Same(preserved, spatialPlan.PreservedState);

        // Standard resizable desktop clears Spatial/Foldable overrides cleanly.
        var desktop = new WindowRegionSnapshot(
            CapabilityKnowledgeKind.Received,
            1280,
            800,
            generation: 7,
            ReadOnlySpan<WindowReservedRegion>.Empty);
        var desktopPlan = shell.ApplyWindowRegionSnapshot(desktop);
        Assert.Equal(AdaptivePostureMode.ResizableDesktop, desktopPlan.ResolvedPosture);
        Assert.Equal(AdaptiveNavigationLayoutKind.ThreeColumnExpanded, desktopPlan.LayoutKind);
        Assert.Equal(ShellDeviceProfile.Standard, shell.DeviceProfile);
        Assert.Equal(0d, shell.FoldableHingeGap);
        Assert.Same(preserved, desktopPlan.PreservedState);
    }

    [AvaloniaFact]
    public void WorkspaceShell_AttachWindowRegionSource_ObservesUpdatesAndUnsubscribesCleanlyOnDispose()
    {
        var source = new FakeWindowRegionSnapshotSource(
            new WindowRegionSnapshot(CapabilityKnowledgeKind.Received, 1280, 800, 1, ReadOnlySpan<WindowReservedRegion>.Empty));

        using var shell = new TestPostureShell(source);
        Assert.Equal(1, source.SubscriberCount);
        Assert.Equal(AdaptivePostureMode.ResizableDesktop, shell.ResolvedPostureMode);

        source.Publish(new WindowRegionSnapshot(
            CapabilityKnowledgeKind.Received,
            920,
            700,
            2,
            new WindowReservedRegion[]
            {
                new(WindowReservedRegionKind.HingeOrFold, WindowRegionOcclusionKind.Separating, 448, 0, 24, 700),
            }));
        Assert.Equal(AdaptivePostureMode.Book, shell.ResolvedPostureMode);
        Assert.Equal(ShellDeviceProfile.Foldable, shell.DeviceProfile);

        shell.Dispose();
        Assert.Equal(0, source.SubscriberCount);

        source.Publish(new WindowRegionSnapshot(CapabilityKnowledgeKind.Unknown, 0, 0, 3, ReadOnlySpan<WindowReservedRegion>.Empty));
        Assert.Equal(AdaptivePostureMode.Book, shell.ResolvedPostureMode);
    }

    [AvaloniaFact]
    public void AquavelleContinuityAdapter_EnforcesFrameworkHandoffAndTransportRoutingCustody()
    {
        using var shell = new TestPostureShell();
        shell.ApplyWindowRegionSnapshot(
            new WindowRegionSnapshot(CapabilityKnowledgeKind.Received, 1280, 800, 1, ReadOnlySpan<WindowReservedRegion>.Empty),
            new AdaptivePreservedInteractionState(SelectionId: "project-77", DraftRevisionToken: "rev-8"));

        var handoff = new CrossDeviceContinuityHandoffCoordinator();
        var routing = new ContinuityTransportRoutingCoordinator();
        var adapter = new AquavelleContinuityAdapter(handoff, routing);
        var nowUtc = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

        var forbidden = adapter.PrepareWorkspaceHandoff(
            shell,
            nowUtc,
            offerId: "offer-bad",
            replayNonce: "nonce-bad",
            transfersNativeHandle: true);
        Assert.Equal(ContinuityHandoffState.UnknownOutcome, forbidden.State);
        Assert.NotNull(forbidden.FirstFailure);
        Assert.False(forbidden.WasOriginalOperationRetired);

        var prepared = adapter.PrepareWorkspaceHandoff(
            shell,
            nowUtc,
            lifetime: TimeSpan.FromMinutes(2),
            offerId: "offer-1",
            replayNonce: "nonce-1");
        Assert.Equal(ContinuityHandoffState.OfferPrepared, prepared.State);
        Assert.False(prepared.WasOriginalOperationRetired);

        var replayed = adapter.PrepareWorkspaceHandoff(
            shell,
            nowUtc,
            offerId: "offer-2",
            replayNonce: "nonce-1");
        Assert.Equal(ContinuityHandoffState.SupersededByEpoch, replayed.State);

        var foreign = adapter.TryAcceptWorkspaceHandoff(
            "offer-1",
            new ContinuityRecipientIdentity("watch-1", "acct-other", IsAuthenticated: true, IsSameOwnerAccount: false),
            nowUtc.AddSeconds(5));
        Assert.Equal(ContinuityHandoffState.AwaitingRecipientAuthentication, foreign.State);

        var locked = adapter.TryAcceptWorkspaceHandoff(
            "offer-1",
            new ContinuityRecipientIdentity("watch-1", "acct-1", IsAuthenticated: true, IsSameOwnerAccount: true),
            nowUtc.AddSeconds(10),
            isDeviceLocked: true);
        Assert.Equal(ContinuityHandoffState.RefusedLocked, locked.State);

        var offline = adapter.TryAcceptWorkspaceHandoff(
            "offer-1",
            new ContinuityRecipientIdentity("watch-1", "acct-1", IsAuthenticated: true, IsSameOwnerAccount: true),
            nowUtc.AddSeconds(12),
            isOffline: true);
        Assert.Equal(ContinuityHandoffState.RefusedOffline, offline.State);

        var accepted = adapter.TryAcceptWorkspaceHandoff(
            "offer-1",
            new ContinuityRecipientIdentity("watch-1", "acct-1", IsAuthenticated: true, IsSameOwnerAccount: true),
            nowUtc.AddSeconds(20));
        Assert.Equal(ContinuityHandoffState.AcceptedByRecipient, accepted.State);
        Assert.False(accepted.WasOriginalOperationRetired);

        var expiredPrep = adapter.PrepareWorkspaceHandoff(
            shell,
            nowUtc.AddMinutes(3),
            offerId: "offer-3",
            replayNonce: "nonce-3");
        Assert.Equal(ContinuityHandoffState.OfferPrepared, expiredPrep.State);
        var unknownErr = new InvalidOperationException("watch transport dropped");
        var unknown = adapter.MarkUnknownOutcome("offer-3", unknownErr);
        Assert.Equal(ContinuityHandoffState.UnknownOutcome, unknown.State);
        Assert.Same(unknownErr, unknown.FirstFailure);
        Assert.False(unknown.WasOriginalOperationRetired);

        var nonceOnlyRoute = adapter.RegisterRouteCandidate(
            new ContinuityTransportRouteCandidate("route-0", "", 1, "watch-1", "acct-1", ContainsPrivateProjection: true),
            usedNonceOnlyWithoutIssuer: true);
        Assert.Equal(ContinuityTransportRoutePhase.RefusedForeignOrStale, nonceOnlyRoute.Phase);

        var registered = adapter.RegisterRouteCandidate(
            new ContinuityTransportRouteCandidate("route-1", "watchos-wcsession", 1, "watch-1", "acct-1", ContainsPrivateProjection: true));
        Assert.Equal(ContinuityTransportRoutePhase.RouteCandidateRegistered, registered.Phase);
        Assert.False(registered.CanRevealPrivateProjection);

        var lockedRoute = adapter.TryAcceptRoute(
            "route-1",
            "watchos-wcsession",
            1,
            new ContinuityRecipientIdentity("watch-1", "acct-1", IsAuthenticated: true, IsSameOwnerAccount: true),
            isDeviceUnlocked: false);
        Assert.Equal(ContinuityTransportRoutePhase.AcceptedByAuthenticatedRecipient, lockedRoute.Phase);
        Assert.False(lockedRoute.CanRevealPrivateProjection);

        // Stale or already-consumed candidate generation cannot be re-accepted without a fresh candidate.
        var replayedAccept = adapter.TryAcceptRoute(
            "route-1",
            "watchos-wcsession",
            1,
            new ContinuityRecipientIdentity("watch-1", "acct-1", IsAuthenticated: true, IsSameOwnerAccount: true),
            isDeviceUnlocked: true);
        Assert.Equal(ContinuityTransportRoutePhase.RefusedForeignOrStale, replayedAccept.Phase);
        Assert.False(replayedAccept.CanRevealPrivateProjection);

        var registeredGen2 = adapter.RegisterRouteCandidate(
            new ContinuityTransportRouteCandidate("route-1", "watchos-wcsession", 2, "watch-1", "acct-1", ContainsPrivateProjection: true));
        Assert.Equal(ContinuityTransportRoutePhase.RouteCandidateRegistered, registeredGen2.Phase);

        var unlockedRoute = adapter.TryAcceptRoute(
            "route-1",
            "watchos-wcsession",
            2,
            new ContinuityRecipientIdentity("watch-1", "acct-1", IsAuthenticated: true, IsSameOwnerAccount: true),
            isDeviceUnlocked: true);
        Assert.True(unlockedRoute.CanRevealPrivateProjection);
        Assert.False(unlockedRoute.WasOriginalAppOwnerRetired);

        var cleanupErr = new IOException("session cleanup threw");
        var failedRetire = adapter.RetireRoute("route-1", () => throw cleanupErr);
        Assert.Equal(ContinuityTransportRoutePhase.HeldCleanupFailure, failedRetire.Phase);
        Assert.Same(cleanupErr, failedRetire.FirstFailure);
        Assert.False(failedRetire.WasOriginalAppOwnerRetired);
    }

    [AvaloniaFact]
    public void AquavelleSurfaceCapabilityCatalog_CoversAllEightAreasAcrossAllEightSurfacesHonestly()
    {
        var mappings = AquavelleSurfaceCapabilityCatalog.Mappings;
        Assert.Equal(64, mappings.Count);
        Assert.All(mappings, mapping =>
        {
            Assert.False(string.IsNullOrWhiteSpace(mapping.SurfaceLabel));
            Assert.False(string.IsNullOrWhiteSpace(mapping.Rationale));
        });

        foreach (var nativeSurface in new[] { "Desktop", "PhoneAndTablet", "Foldable" })
        {
            var rows = AquavelleSurfaceCapabilityCatalog.GetForSurface(nativeSurface);
            Assert.Equal(8, rows.Count);
            Assert.All(rows, row =>
            {
                Assert.Equal(AquavelleSurfaceCapabilityMode.NativeFull, row.Mode);
                Assert.True(row.PreservesLocalOnlyOperation);
                Assert.False(row.RequiresActiveCompanion);
            });
        }

        Assert.Equal(
            AquavelleSurfaceCapabilityMode.CompanionReadOnlyGlance,
            AquavelleSurfaceCapabilityCatalog.Find(AquavelleProductArea.LocalWorkspace, "AppleWatch")?.Mode);
        Assert.Equal(
            AquavelleSurfaceCapabilityMode.CompanionReadOnlyGlance,
            AquavelleSurfaceCapabilityCatalog.Find(AquavelleProductArea.LocalWorkspace, "WearOs")?.Mode);
        Assert.Equal(
            AquavelleSurfaceCapabilityMode.DeliberateHandoff,
            AquavelleSurfaceCapabilityCatalog.Find(AquavelleProductArea.ProfileAndAssistant, "AppleWatch")?.Mode);
        Assert.Equal(
            AquavelleSurfaceCapabilityMode.UnsupportedPendingQualification,
            AquavelleSurfaceCapabilityCatalog.Find(AquavelleProductArea.LocalWorkspace, "VisionOs")?.Mode);
        Assert.Equal(
            AquavelleSurfaceCapabilityMode.UnsupportedPendingQualification,
            AquavelleSurfaceCapabilityCatalog.Find(AquavelleProductArea.LocalWorkspace, "AndroidXr")?.Mode);
        Assert.Equal(
            AquavelleSurfaceCapabilityMode.DeliberateHandoff,
            AquavelleSurfaceCapabilityCatalog.Find(AquavelleProductArea.LocalWorkspace, "AndroidEyewear")?.Mode);
    }

    private sealed class FakeWindowRegionSnapshotSource : IWindowRegionSnapshotSource
    {
        private WindowRegionSnapshot _current;

        public FakeWindowRegionSnapshotSource(WindowRegionSnapshot initial) => _current = initial;

        public WindowRegionSnapshot CurrentSnapshot => _current;

        public event EventHandler? SnapshotChanged;

        public int SubscriberCount => SnapshotChanged?.GetInvocationList().Length ?? 0;

        public void Publish(WindowRegionSnapshot next)
        {
            _current = next;
            SnapshotChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class TestPostureShell : WorkspaceShellViewModel
    {
        public TestPostureShell(IWindowRegionSnapshotSource? regionSource = null)
            : base(
                new AppearanceViewModel(new NoopPreferenceStore(), new NoopVisualEnvironment()),
                new AdaptivePostureNavigationPlanner(),
                regionSource)
        {
            Modules =
            [
                new("home", "Home", "Home view", new TextBlock { Text = "Home" }, "home"),
                new("workspace", "Workspace", "Local workspace", new TextBlock { Text = "Workspace" }, "project"),
            ];
            Assistant = new AssistantPanelViewModel(new AquavelleAssistant(new CapabilityRegistry([])));
            SelectedModule = Modules[0];
        }

        public override string ProductLabel => "Aquavelle";
        public override string ContextLabel => "Local";
    }

    private sealed class NoopPreferenceStore : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult(new PresentationPreferences());

        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class NoopVisualEnvironment : IVisualEnvironment
    {
        public VisualEnvironmentSnapshot Snapshot { get; } = new(false, false, false, true, string.Empty);
        public event EventHandler? Changed { add { } remove { } }
        public void Refresh() { }
        public void SetActive(bool active) { }
    }
}

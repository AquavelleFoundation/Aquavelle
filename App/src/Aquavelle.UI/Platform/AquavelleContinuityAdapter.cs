// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Aquavelle contributors.
using Aquavelle.Application.DTOs;
using Aquavelle.Presentation.Shell;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Abstractions.Presentation;
using Innvt.Framework.Core.Lifecycle;

namespace Aquavelle.UI.Platform;

/// <summary>
/// Thin product continuity consumer bridging Aquavelle workspace state onto Framework
/// <see cref="ICrossDeviceContinuityHandoffCoordinator"/> and <see cref="ContinuityTransportRoutingCoordinator"/>
/// without duplicating handoff rules or retiring original operations automatically (<c>R1111</c>).
/// </summary>
public sealed class AquavelleContinuityAdapter
{
    private readonly ICrossDeviceContinuityHandoffCoordinator _handoffCoordinator;
    private readonly ContinuityTransportRoutingCoordinator _routingCoordinator;
    private long _monotonicEpoch;

    public AquavelleContinuityAdapter(
        ICrossDeviceContinuityHandoffCoordinator handoffCoordinator,
        ContinuityTransportRoutingCoordinator routingCoordinator)
    {
        ArgumentNullException.ThrowIfNull(handoffCoordinator);
        ArgumentNullException.ThrowIfNull(routingCoordinator);
        _handoffCoordinator = handoffCoordinator;
        _routingCoordinator = routingCoordinator;
    }

    public ContinuityHandoffState CurrentState => _handoffCoordinator.State;
    public long CurrentEpoch => _handoffCoordinator.CurrentEpoch;
    public ContinuityHandoffOffer? ActiveOffer => _handoffCoordinator.ActiveOffer;
    public ContinuityTransportRoutePhase RoutePhase => _routingCoordinator.Phase;
    public long HighestRouteGeneration => _routingCoordinator.HighestGeneration;

    public ContinuityHandoffReceipt PrepareWorkspaceHandoff(
        WorkspaceShellViewModel shell,
        DateTimeOffset nowUtc,
        TimeSpan? lifetime = null,
        string? selectionId = null,
        string? draftSummaryToken = null,
        string? cursorAnchor = null,
        string? offerId = null,
        string? replayNonce = null,
        bool transfersNativeHandle = false,
        bool authorizesPrivilegedAction = false)
    {
        ArgumentNullException.ThrowIfNull(shell);
        if (nowUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("Continuity timestamps require UTC offset zero.", nameof(nowUtc));

        var effectiveLifetime = lifetime ?? LocalProjectGlance.MaximumLifetime;
        if (effectiveLifetime <= TimeSpan.Zero || effectiveLifetime > LocalProjectGlance.MaximumLifetime)
            effectiveLifetime = LocalProjectGlance.MaximumLifetime;

        var resolvedSelection = selectionId ?? shell.PreservedInteractionState.SelectionId;
        var resolvedToken = draftSummaryToken ?? shell.PreservedInteractionState.DraftRevisionToken;
        if (!shell.TryCreateContinuityEnvelope(nowUtc, out var envelope, resolvedSelection, cursorAnchor)
            || envelope is null)
        {
            return new ContinuityHandoffReceipt(
                ContinuityHandoffState.RefusedAuthExpired,
                offerId,
                _handoffCoordinator.CurrentEpoch,
                "invalid_workspace_continuity_envelope",
                WasOriginalOperationRetired: false,
                FirstFailure: null);
        }

        var nextEpoch = Math.Max(_handoffCoordinator.CurrentEpoch, _monotonicEpoch) + 1;
        _monotonicEpoch = nextEpoch;
        var offer = new ContinuityHandoffOffer(
            OfferId: string.IsNullOrWhiteSpace(offerId) ? Guid.NewGuid().ToString("N") : offerId,
            AppId: envelope.AppId,
            RouteKey: envelope.RouteKey,
            MonotonicEpoch: nextEpoch,
            ReplayNonce: string.IsNullOrWhiteSpace(replayNonce) ? Guid.NewGuid().ToString("N") : replayNonce,
            CreatedAtUtc: nowUtc,
            ExpiresAtUtc: nowUtc.Add(effectiveLifetime),
            SelectionId: resolvedSelection,
            DraftSummaryToken: resolvedToken,
            TransfersNativeHandle: transfersNativeHandle,
            AuthorizesPrivilegedAction: authorizesPrivilegedAction);

        return _handoffCoordinator.PrepareOffer(offer, nowUtc);
    }

    public ContinuityHandoffReceipt PrepareOfferDirect(ContinuityHandoffOffer offer, DateTimeOffset nowUtc) =>
        _handoffCoordinator.PrepareOffer(offer, nowUtc);

    public ContinuityHandoffReceipt TryAcceptWorkspaceHandoff(
        string offerId,
        ContinuityRecipientIdentity recipient,
        DateTimeOffset nowUtc,
        bool isDeviceLocked = false,
        bool isOffline = false,
        bool isAuthExpired = false) =>
        _handoffCoordinator.TryAccept(
            offerId,
            recipient,
            nowUtc,
            isDeviceLocked,
            isOffline,
            isAuthExpired);

    public ContinuityHandoffReceipt CancelHandoff(string offerId) =>
        _handoffCoordinator.Cancel(offerId);

    public ContinuityHandoffReceipt MarkReconnecting(string offerId) =>
        _handoffCoordinator.MarkReconnecting(offerId);

    public ContinuityHandoffReceipt MarkUnknownOutcome(string offerId, Exception? failure = null) =>
        _handoffCoordinator.MarkUnknownOutcome(offerId, failure);

    public ContinuityTransportRouteReceipt RegisterRouteCandidate(
        ContinuityTransportRouteCandidate candidate,
        bool usedNonceOnlyWithoutIssuer = false) =>
        _routingCoordinator.RegisterRouteCandidate(candidate, usedNonceOnlyWithoutIssuer);

    public ContinuityTransportRouteReceipt TryAcceptRoute(
        string routeId,
        string transportIssuerId,
        long sessionGeneration,
        ContinuityRecipientIdentity recipient,
        bool isDeviceUnlocked) =>
        _routingCoordinator.TryAcceptRoute(
            routeId,
            transportIssuerId,
            sessionGeneration,
            recipient,
            isDeviceUnlocked);

    public ContinuityTransportRouteReceipt RetireRoute(string routeId, Action? ownerCleanupAction = null) =>
        _routingCoordinator.RetireRoute(routeId, ownerCleanupAction);
}

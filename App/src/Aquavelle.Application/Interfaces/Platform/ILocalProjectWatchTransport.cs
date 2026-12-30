// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors.
using Aquavelle.Application.DTOs;
using Innvt.Framework.Core.Localization;
namespace Aquavelle.Application.Interfaces.Platform;

// Product-owned proposed port, not a selected/public Innvt Framework contract.
public enum LocalWatchSendOutcome { AcceptedInMemory, Refused, Unavailable, CancelledBeforeSend, Unknown }
public sealed record LocalWatchSendResult(LocalWatchSendOutcome Outcome, Exception? Failure = null);
// Opaque, adapter-issued exact reviewed recipient. A profile/device ID supplied by
// a caller cannot construct transport authority; adapters must verify their issuer.
public enum LocalWatchPlatform { AppleWatch = 1, WearOs = 2 }
public enum LocalWatchDeliveryRoute { AppleWatchConnectivity = 1, GoogleWearDataLayer = 2 }
// Display metadata only, not transport authority or approval. The adapter owns
// its opaque recipient and binds these exact facts to the original native target.
public sealed record LocalWatchRecipientReview(LocalWatchPlatform Platform, string NativeName,
    string NodeReference, LocalWatchDeliveryRoute Route)
{
    public bool IsSupported => NativeName is not null && NodeReference is not null
        && UnicodeTextLimits.Fits(NativeName, 200, 800) && UnicodeTextLimits.Fits(NodeReference, 256, 1_024)
        && (Platform == LocalWatchPlatform.AppleWatch && Route == LocalWatchDeliveryRoute.AppleWatchConnectivity
            && NativeName.Length == 0 && NodeReference.Length == 0
            || Platform == LocalWatchPlatform.WearOs && Route == LocalWatchDeliveryRoute.GoogleWearDataLayer
            && !string.IsNullOrWhiteSpace(NodeReference));
}
public interface ILocalWatchRecipient { LocalWatchRecipientReview Review { get; } }
public interface ILocalProjectWatchTransport
{
    // A pure declaration: inspecting the route must not discover nodes, activate
    // a platform session or contact a provider. Original route choice precedes preparation.
    LocalWatchDeliveryRoute DeliveryRoute { get; }
    bool IsAvailable { get; }
    // Explicit user entry only; independent application startup never activates a companion transport.
    Task<ILocalWatchRecipient?> PrepareRecipientAsync(CancellationToken cancellationToken);
    bool IsRecipientCurrent(ILocalWatchRecipient recipient);
    // Called only after the phone's exact copy/recipient/expiry review. The callback
    // checks original phone scope; it never transfers a Task or grants watch mutation.
    Task<LocalWatchSendResult> SendAsync(ILocalWatchRecipient recipient, LocalProjectGlance copy, Func<bool> originalScopeCurrent,
        Func<bool> originalHandoffCurrent, Func<bool> continueOriginalWorkspace, CancellationToken cancellationToken);
}

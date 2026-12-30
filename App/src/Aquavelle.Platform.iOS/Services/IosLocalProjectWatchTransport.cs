// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors.
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces.Platform;
using Avalonia.Threading;
using Foundation;
using UIKit;
using WatchConnectivity;
using System.Diagnostics;
using System.Text;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.Platform.iOS.Services;

// Product companion adapter. Private content is ONLY an original incoming
// request's reply, never a fresh default-counterpart SendMessage(Data).
public sealed class IosLocalProjectWatchTransport : WCSessionDelegate, ILocalProjectWatchTransport
{
    private readonly object _nativeGate = new();
    private WCSession? _session;
    private NSObject? _inactiveObserver;
    private ActivationOwner? _activation;
    private SendOwner? _activeSend;
    private ContinuationOwner? _activeContinuation;
    private Guid _nativeGeneration = Guid.NewGuid(), _reviewEpoch = Guid.NewGuid(), _displayEpoch = Guid.NewGuid();
    private bool _disposed, _incomingClosed, _nativeReleased, _sending;
    private int _incomingOwners;
    private Grant? _grant;
    private volatile Grant? _handoff; // UI retirement is visible at native continuation admission.
    internal Exception? ActivationFailure { get; private set; }
    internal Exception? LastNativeFailure { get; private set; }
    internal bool HasUnsettledNativeAttempt
    { get { lock (_nativeGate) return _activation is { Callback.Task.IsCompleted: false } || _activeSend is not null || _incomingOwners != 0; } }
    private sealed record PreparedRecipient(IosLocalProjectWatchTransport Issuer, WCSession Session,
        string PairDirectory, Guid NativeGeneration, Guid ReviewEpoch) : ILocalWatchRecipient
    {
        public LocalWatchRecipientReview Review { get; } = new(LocalWatchPlatform.AppleWatch, "", "", LocalWatchDeliveryRoute.AppleWatchConnectivity);
    }
    private sealed record Grant(LocalProjectGlance Copy, PreparedRecipient Recipient, Guid DisplayEpoch,
        long StartedAt, TimeSpan Remaining, CancellationToken Cancellation, Func<bool> Current, Func<bool> HandoffCurrent, Func<bool> Continue);
    // A synchronous native invocation throw is not fabricated callback settlement.
    // Retain the original task/native inputs until the actual callback arrives.
    private class NativeAttempt<T>
    {
        internal readonly TaskCompletionSource<T> Callback = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Entered, Returned, CallbackObserved;
        internal Exception? InvocationFailure, CallbackFailure;
        internal Exception? Failure => Join(InvocationFailure, CallbackFailure);
    }
    // Product-local facts for one real Avalonia dispatcher invocation. This
    // record neither owns a native reply nor invents task/permission settlement.
    private sealed class OriginalUiDispatch
    {
        internal bool Entered, Returned, Settled;
        internal DispatcherOperation? Operation;
        internal Task? Observation;
    }
    private sealed class ActivationOwner : NativeAttempt<bool>
    {
        internal readonly OriginalUiDispatch Dispatch = new();
        internal bool UiClaimed, UiHandled, UiActivated, UiFinalized;
    }
    private sealed class SendOwner(Grant grant)
    {
        internal readonly Grant Grant = grant;
        internal readonly NativeAttempt<(bool Accepted, string? Nonce)> Offer = new();
        internal readonly List<IDisposable> Inputs = [];
        internal readonly TaskCompletionSource Drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool InboxClosed, IncomingReserved, RequestConsumed, PrivateReplyEntered;
        internal IncomingOwner? OriginalIncoming;
        internal int Incoming;
        internal Guid? Nonce;
        internal Exception? ReplyFailure;
    }
    private sealed class IncomingOwner(WCSession session, Guid generation, SendOwner send, Guid nonce, WCSessionReplyDataHandler reply)
    {
        internal readonly WCSession Session = session;
        internal readonly Guid Generation = generation;
        internal readonly SendOwner Send = send;
        internal readonly Guid Nonce = nonce;
        internal readonly WCSessionReplyDataHandler Reply = reply;
        internal readonly OriginalUiDispatch Dispatch = new();
        internal bool Claimed, ReplySettled, Settled;
        internal Exception? Failure;
    }
    // This original incoming request is independent of the already settled send.
    // At most one joins native disposal; no arbitrary request/native input queue.
    private sealed class ContinuationOwner(WCSession session, Guid generation, Grant grant, WCSessionReplyHandler reply)
    {
        internal readonly WCSession Session = session;
        internal readonly Guid Generation = generation;
        internal readonly Grant Grant = grant;
        internal readonly WCSessionReplyHandler Reply = reply;
        internal readonly OriginalUiDispatch Dispatch = new();
        internal bool Claimed, ReplySettled, Settled;
        internal Exception? Failure;
    }
    private static Exception? Join(Exception? first, Exception? next) => first is null ? next
        : next is null ? first : new AggregateException("Native operation encountered several failures.", first, next);

    private void DispatchOriginal(OriginalUiDispatch original, Action action, Action refuse,
        Action<Exception> recordFailure, Action settled)
    {
        try
        {
            var dispatcher = Dispatcher.UIThread;
            lock (_nativeGate) original.Entered = true;
            var operation = dispatcher.InvokeAsync(action);
            lock (_nativeGate) { original.Operation = operation; original.Returned = true; }
            var observation = ObserveOriginalDispatchAsync(original, operation.GetTask(), refuse, recordFailure, settled);
            lock (_nativeGate) original.Observation = observation;
        }
        catch (Exception error)
        {
            recordFailure(error);
            try { refuse(); } catch (Exception refusalFailure) { recordFailure(refusalFailure); }
            lock (_nativeGate)
            {
                // Enqueueing may precede an invocation throw. Neither a missing
                // returned handle nor failed GetTask can settle an entered owner.
                if (!original.Entered) original.Settled = true;
            }
            settled(); // Each native caller separately checks its own work AND dispatch.
        }
    }
    private async Task ObserveOriginalDispatchAsync(OriginalUiDispatch original, Task actualTask, Action refuse,
        Action<Exception> recordFailure, Action settled)
    {
        try { await actualTask.ConfigureAwait(false); }
        catch (Exception error)
        {
            recordFailure(error); // The actual original dispatcher failure precedes refusal cleanup.
            try { refuse(); } catch (Exception refusalFailure) { recordFailure(refusalFailure); }
        }
        finally
        {
            lock (_nativeGate) original.Settled = true;
            settled();
        }
    }

    public async Task<ILocalWatchRecipient?> PrepareRecipientAsync(CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_nativeGate)
            if (_disposed || _sending || _incomingOwners != 0 || _activation is { Callback.Task.IsCompleted: false }) return null;
        if (cancellationToken.IsCancellationRequested || !WCSession.IsSupported) return null;
        if (_session is null)
        {
            var original = WCSession.DefaultSession;
            if (original.Delegate is not null) return null; // Never replace another session owner.
            lock (_nativeGate) _session = original;
            original.Delegate = this;
        }
        _inactiveObserver ??= UIApplication.Notifications.ObserveWillResignActive((_, _) => RetirePresentation());
        if (_session.ActivationState != WCSessionActivationState.Activated)
        {
            var attempt = new ActivationOwner();
            lock (_nativeGate)
            {
                if (_sending || _incomingOwners != 0 || _activation is { Callback.Task.IsCompleted: false }) return null;
                _activation = attempt; // Publish the immutable original callback owner before native entry.
                attempt.Entered = true;
                try { _session.ActivateSession(); attempt.Returned = true; }
                catch (Exception error) { attempt.InvocationFailure = error; ActivationFailure = Join(ActivationFailure, error); }
            }
            var activated = await attempt.Callback.Task; // Cancellation never substitutes for original settlement.
            ActivationFailure = Join(ActivationFailure, attempt.CallbackFailure);
            if (!activated || attempt.Failure is not null || cancellationToken.IsCancellationRequested) return null;
        }
        RetirePresentation();
        lock (_nativeGate)
        {
            if (!AvailableUnderGate() || cancellationToken.IsCancellationRequested
                || _session!.WatchDirectoryUrl?.AbsoluteString is not { Length: > 0 } pair) return null;
            return new PreparedRecipient(this, _session, pair, _nativeGeneration, _reviewEpoch);
        }
    }
    public LocalWatchDeliveryRoute DeliveryRoute => LocalWatchDeliveryRoute.AppleWatchConnectivity;
    public bool IsAvailable { get { lock (_nativeGate) return AvailableUnderGate(); } }
    private bool AvailableUnderGate() => !_disposed && _session is
        { ActivationState: WCSessionActivationState.Activated, Paired: true, WatchAppInstalled: true, Reachable: true }
        && UIApplication.SharedApplication.ApplicationState == UIApplicationState.Active;
    public bool IsRecipientCurrent(ILocalWatchRecipient recipient)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_nativeGate) return recipient is PreparedRecipient target && RecipientUnderGate(target, requireReview: true, requireReachable: true);
    }
    private bool RecipientUnderGate(PreparedRecipient target, bool requireReview, bool requireReachable) => !_disposed
        && ReferenceEquals(target.Issuer, this) && ReferenceEquals(_session, target.Session)
        && target.NativeGeneration == _nativeGeneration && (!requireReview || target.ReviewEpoch == _reviewEpoch)
        && target.Session.ActivationState == WCSessionActivationState.Activated && target.Session.Paired && target.Session.WatchAppInstalled
        && (!requireReachable || target.Session.Reachable)
        && string.Equals(target.Session.WatchDirectoryUrl?.AbsoluteString, target.PairDirectory, StringComparison.Ordinal);
    private void RetirePresentation()
    {
        Dispatcher.UIThread.VerifyAccess();
        _reviewEpoch = Guid.NewGuid(); _displayEpoch = Guid.NewGuid(); _grant = null;
    }
    private void RetireNativeAtEntry(WCSession session)
    {
        // Native callbacks retire routing admission BEFORE any UI dispatch. This is
        // a local generation guard, not a claim of OS pairing atomicity or erasure.
        lock (_nativeGate) if (ReferenceEquals(session, _session)) _nativeGeneration = Guid.NewGuid();
    }
    private bool IsCurrent(Grant grant, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || grant.Cancellation.IsCancellationRequested || !ReferenceEquals(_grant, grant) || grant.DisplayEpoch != _displayEpoch
            || grant.Copy.ExpiresAt <= DateTimeOffset.UtcNow || Stopwatch.GetElapsedTime(grant.StartedAt) >= grant.Remaining
            || UIApplication.SharedApplication.ApplicationState != UIApplicationState.Active) return false;
        lock (_nativeGate) if (!RecipientUnderGate(grant.Recipient, true, true)) return false;
        if (!grant.Current()) return false;
        lock (_nativeGate) return ReferenceEquals(_grant, grant) && grant.DisplayEpoch == _displayEpoch
            && RecipientUnderGate(grant.Recipient, true, true);
    }
    public async Task<LocalWatchSendResult> SendAsync(ILocalWatchRecipient recipient, LocalProjectGlance copy,
        Func<bool> originalScopeCurrent, Func<bool> originalHandoffCurrent, Func<bool> continueOriginalWorkspace, CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (cancellationToken.IsCancellationRequested) return new(LocalWatchSendOutcome.CancelledBeforeSend);
        if (_sending || recipient is not PreparedRecipient target || !IsRecipientCurrent(target)) return new(LocalWatchSendOutcome.Refused);
        var remaining = copy.ExpiresAt - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero || remaining > LocalProjectGlance.MaximumLifetime) return new(LocalWatchSendOutcome.Refused);
        _sending = true; _displayEpoch = Guid.NewGuid(); _handoff = null;
        var grant = new Grant(copy, target, _displayEpoch, Stopwatch.GetTimestamp(), remaining, cancellationToken,
            originalScopeCurrent, originalHandoffCurrent, continueOriginalWorkspace);
        var owner = new SendOwner(grant); _grant = grant;
        lock (_nativeGate) _activeSend = owner;
        var result = new LocalWatchSendResult(LocalWatchSendOutcome.Refused);
        try
        {
            if (IsCurrent(grant, cancellationToken))
            {
                T Own<T>(T value) where T : IDisposable { owner.Inputs.Add(value); return value; }
                var kindKey = Own(new NSString("kind")); var transferKey = Own(new NSString("transfer"));
                var kind = Own(new NSString("aquavelle.glance.offer.v1")); var transfer = Own(new NSString(copy.TransferId.ToString("D")));
                var acceptedKey = Own(new NSString("accepted")); var nonceKey = Own(new NSString("nonce"));
                var offer = Own(new NSDictionary<NSString, NSObject>([kindKey, transferKey], [kind, transfer]));
                lock (_nativeGate)
                {
                    if (RecipientUnderGate(target, true, true))
                    {
                        owner.Offer.Entered = true;
                        try
                        {
                            target.Session.SendMessage(offer, reply =>
                            {
                                try
                                {
                                    var accepted = reply[acceptedKey] as NSNumber; var nonce = reply[nonceKey] as NSString;
                                    owner.Offer.Callback.TrySetResult((reply.Count == 2 && accepted?.BoolValue == true,
                                        nonce?.Length == 36 ? nonce.ToString() : null));
                                }
                                catch (Exception error) { owner.Offer.CallbackFailure = error; owner.Offer.Callback.TrySetResult((false, null)); }
                            }, error => { owner.Offer.CallbackFailure = new NSErrorException(error); owner.Offer.Callback.TrySetResult((false, null)); });
                            owner.Offer.Returned = true;
                        }
                        catch (Exception error) { owner.Offer.InvocationFailure = error; LastNativeFailure = error; }
                    }
                }
                if (owner.Offer.Entered)
                {
                    var receipt = await owner.Offer.Callback.Task;
                    var matches = owner.Nonce is { } nonce && receipt.Nonce == nonce.ToString("D");
                    result = new(owner.PrivateReplyEntered
                        ? owner.Offer.Failure is not null || owner.ReplyFailure is not null || !IsCurrent(grant, cancellationToken)
                            ? LocalWatchSendOutcome.Unknown : receipt.Accepted && matches
                                ? LocalWatchSendOutcome.AcceptedInMemory : LocalWatchSendOutcome.Refused
                        : owner.Offer.Failure is not null ? LocalWatchSendOutcome.Unavailable : LocalWatchSendOutcome.Refused);
                }
            }
        }
        catch (Exception error)
        {
            // Errors before native entry have no unresolved callback. Entered
            // operations above never leave their original callback task early.
            result = new(owner.PrivateReplyEntered ? LocalWatchSendOutcome.Unknown : LocalWatchSendOutcome.Refused, error);
        }
        finally
        {
            lock (_nativeGate)
            {
                owner.InboxClosed = true;
                if (owner.Incoming == 0) owner.Drained.TrySetResult();
            }
            await owner.Drained.Task; // An offer error cannot abandon an already admitted incoming reply.
        }
        try
        {
            var failure = Join(result.Failure, Join(owner.Offer.Failure, owner.ReplyFailure));
            // The incoming owner publishes its original failure only after both
            // UI operation and reply work settle. An earlier offer receipt may
            // have preceded that publication; choose the terminal outcome now.
            if (owner.PrivateReplyEntered && (owner.Offer.Failure is not null || owner.ReplyFailure is not null))
                result = result with { Outcome = LocalWatchSendOutcome.Unknown };
            try
            {
                if (result.Outcome == LocalWatchSendOutcome.AcceptedInMemory && !IsCurrent(grant, cancellationToken))
                    result = result with { Outcome = LocalWatchSendOutcome.Unknown };
            }
            catch (Exception error) { failure = Join(failure, error); result = result with { Outcome = LocalWatchSendOutcome.Unknown }; }
            var cleanup = new PresentationCleanup(failure);
            for (var i = owner.Inputs.Count - 1; i >= 0; i--) { var input = owner.Inputs[i]; cleanup.Attempt(input.Dispose); }
            try { cleanup.ThrowIfFailed(); }
            catch (Exception error) { failure = error; }
            if (result.Outcome != LocalWatchSendOutcome.AcceptedInMemory && ReferenceEquals(_handoff, grant)) _handoff = null;
            return result with { Failure = failure };
        }
        finally
        {
            // Retain the exact original owner through input cleanup, diagnostic
            // construction and the terminal result. Reentrant admission sees busy.
            lock (_nativeGate) { if (ReferenceEquals(_activeSend, owner)) _activeSend = null; _sending = false; }
            if (ReferenceEquals(_grant, grant) && (grant.DisplayEpoch != _displayEpoch || cancellationToken.IsCancellationRequested
                || copy.ExpiresAt <= DateTimeOffset.UtcNow)) _grant = null;
        }
    }
    public override void DidReceiveMessageData(WCSession session, NSData messageData, WCSessionReplyDataHandler replyHandler)
    {
        // The native callback stack owns the borrowed incoming data/reply. Parse
        // only a bounded content-free request before deciding private admission.
        Guid transfer = default, nonce = default; Exception? failure = null;
        var valid = false;
        try
        {
            if (messageData.Length == 72)
            {
                var request = messageData.ToArray();
                if (request.All(value => value <= 0x7f))
                {
                    var first = Encoding.ASCII.GetString(request, 0, 36); var second = Encoding.ASCII.GetString(request, 36, 36);
                    valid = Guid.TryParseExact(first, "D", out transfer) && transfer != Guid.Empty && transfer.ToString("D") == first
                        && Guid.TryParseExact(second, "D", out nonce) && nonce != Guid.Empty && nonce.ToString("D") == second;
                }
            }
        }
        catch (Exception error) { failure = error; }
        IncomingOwner? incoming = null;
        lock (_nativeGate)
        {
            // Closure and native release reservation share this same gate. At most
            // one exact incoming request joins a send; refusals do not accumulate
            // UI posts or native input objects in an unresolved original offer.
            if (!_incomingClosed && valid && _activeSend is { InboxClosed: false, IncomingReserved: false } send
                && transfer == send.Grant.Copy.TransferId && ReferenceEquals(session, send.Grant.Recipient.Session)
                && RecipientUnderGate(send.Grant.Recipient, false, true))
            {
                send.IncomingReserved = true; send.Incoming++; _incomingOwners++;
                incoming = new(session, _nativeGeneration, send, nonce, replyHandler);
                send.OriginalIncoming = incoming; // Strong custody even when an entered dispatch returns no handle.
            }
        }
        if (incoming is null)
        {
            // Closed/invalid/nonselected request: exact synchronous reply-stack
            // boundary, no session/native-wrapper/UI/private-state access.
            var refusal = RefuseOriginal(replyHandler, failure);
            lock (_nativeGate) LastNativeFailure = Join(LastNativeFailure, refusal);
            return;
        }
        var original = incoming;
        DispatchOriginal(original.Dispatch, () => AnswerOriginalRequest(original), () => RefuseIncoming(original),
            error => RecordIncomingFailure(original, error), () => { lock (_nativeGate) FinishIncomingUnderGate(original); });
    }
    private static Exception? RefuseOriginal(WCSessionReplyDataHandler reply, Exception? originalFailure = null)
    {
        NSData? refusal = null; Exception? failure = originalFailure;
        try { refusal = NSData.FromArray([0]); reply(refusal); }
        catch (Exception error) { failure = Join(failure, error); }
        var cleanup = new PresentationCleanup(failure); cleanup.Attempt(() => refusal?.Dispose());
        try { cleanup.ThrowIfFailed(); return null; } catch (Exception error) { return error; }
    }
    private void FinishIncoming(IncomingOwner incoming, Exception? failure)
    {
        lock (_nativeGate)
        {
            if (incoming.ReplySettled) return;
            incoming.ReplySettled = true; incoming.Failure = Join(incoming.Failure, failure);
            FinishIncomingUnderGate(incoming);
        }
    }
    private void FinishIncomingUnderGate(IncomingOwner incoming)
    {
        if (incoming.Settled || !incoming.ReplySettled || !incoming.Dispatch.Settled) return;
        incoming.Settled = true;
        incoming.Send.ReplyFailure = Join(incoming.Send.ReplyFailure, incoming.Failure);
        if (ReferenceEquals(incoming.Send.OriginalIncoming, incoming)) incoming.Send.OriginalIncoming = null;
        _incomingOwners--;
        if (--incoming.Send.Incoming == 0 && incoming.Send.InboxClosed) incoming.Send.Drained.TrySetResult();
    }
    private void RecordIncomingFailure(IncomingOwner incoming, Exception error)
    {
        lock (_nativeGate)
        {
            if (incoming.Settled) LastNativeFailure = Join(LastNativeFailure, error);
            else incoming.Failure = Join(incoming.Failure, error);
        }
    }
    private bool ClaimIncoming(IncomingOwner incoming)
    {
        lock (_nativeGate)
        {
            if (incoming.Claimed || incoming.Settled) return false;
            incoming.Claimed = true; return true;
        }
    }
    private void RefuseIncoming(IncomingOwner incoming)
    {
        if (ClaimIncoming(incoming)) FinishIncoming(incoming, RefuseOriginal(incoming.Reply));
    }
    private void AnswerOriginalRequest(IncomingOwner incoming)
    {
        if (!ClaimIncoming(incoming)) return;
        var owner = incoming.Send; NSData? wire = null; Exception? failure = null;
        var replyEntered = false;
        try
        {
            var grant = owner.Grant;
            var accepted = !owner.RequestConsumed && IsCurrent(grant, CancellationToken.None);
            if (accepted)
            {
                // One-use request is consumed even if native reply later fails. The
                // exact incoming reply owner is the ONLY route for private bytes.
                owner.RequestConsumed = true; owner.Nonce = incoming.Nonce;
                wire = NSData.FromArray(grant.Copy.BindRecipient(incoming.Nonce)); owner.Inputs.Add(wire);
                if (!IsCurrent(grant, CancellationToken.None)) accepted = false;
            }
            if (!accepted) { replyEntered = true; failure = RefuseOriginal(incoming.Reply); return; }
            lock (_nativeGate)
            {
                if (_incomingClosed || incoming.Generation != _nativeGeneration || owner.InboxClosed
                    || !ReferenceEquals(_activeSend, owner) || !ReferenceEquals(incoming.Session, grant.Recipient.Session)
                    || !RecipientUnderGate(grant.Recipient, true, true))
                {
                    accepted = false;
                }
                if (accepted)
                {
                    owner.PrivateReplyEntered = true; _handoff = grant; replyEntered = true;
                    incoming.Reply(wire!); // Exact original counterpart request, never a fresh private send.
                }
            }
            if (!accepted) { replyEntered = true; failure = RefuseOriginal(incoming.Reply); }
        }
        catch (Exception error)
        {
            failure = Join(failure, error);
            if (!replyEntered)
            {
                // A preparation/validation failure still attempts one explicit
                // refusal. A native reply invocation that threw is never retried.
                replyEntered = true; failure = RefuseOriginal(incoming.Reply, failure);
            }
        }
        finally
        {
            FinishIncoming(incoming, failure);
        }
    }
    public override void DidReceiveMessage(WCSession session, NSDictionary<NSString, NSObject> message, WCSessionReplyHandler replyHandler)
    {
        bool closed;
        lock (_nativeGate) closed = _incomingClosed;
        if (closed)
        {
            // A late callback after native release uses only its exact reply
            // stack, never the released session, UI or private workspace state.
            var refusal = ReplyContinuation(replyHandler, "refused");
            lock (_nativeGate) LastNativeFailure = Join(LastNativeFailure, refusal);
            return;
        }
        var valid = ReadContinuation(message, out var transfer, out var failure);
        ContinuationOwner? incoming = null;
        lock (_nativeGate)
        {
            if (!_incomingClosed && valid && _activeContinuation is null && _handoff is { } grant
                && transfer == grant.Copy.TransferId && ReferenceEquals(session, grant.Recipient.Session)
                && RecipientUnderGate(grant.Recipient, false, true))
            {
                incoming = new(session, _nativeGeneration, grant, replyHandler);
                _activeContinuation = incoming; _incomingOwners++;
            }
        }
        if (incoming is null)
        {
            var refusal = ReplyContinuation(replyHandler, "refused", failure);
            lock (_nativeGate) LastNativeFailure = Join(LastNativeFailure, refusal);
            return;
        }
        var original = incoming;
        DispatchOriginal(original.Dispatch, () => AnswerContinuation(original), () => RefuseContinuation(original),
            error => RecordContinuationFailure(original, error), () => { lock (_nativeGate) FinishContinuationUnderGate(original); });
    }
    private void RecordContinuationFailure(ContinuationOwner original, Exception error)
    {
        lock (_nativeGate)
        {
            if (original.Settled) LastNativeFailure = Join(LastNativeFailure, error);
            else original.Failure = Join(original.Failure, error);
        }
    }
    private void RefuseContinuation(ContinuationOwner original)
    {
        if (ClaimContinuation(original)) FinishContinuationReply(original, ReplyContinuation(original.Reply, "refused"));
    }
    private static bool ReadContinuation(NSDictionary<NSString, NSObject> message, out Guid transfer, out Exception? failure)
    {
        transfer = default; failure = null; bool valid = false;
        NSString? kindKey = null, transferKey = null;
        try
        {
            if (message.Count == 2)
            {
                kindKey = new NSString("kind"); transferKey = new NSString("transfer");
                var kind = message[kindKey] as NSString; var token = message[transferKey] as NSString;
                var raw = token?.Length == 36 ? token.ToString() : null;
                valid = kind is { Length: 28 } && kind.ToString() == "aquavelle.glance.continue.v1"
                    && raw is not null && Guid.TryParseExact(raw, "D", out transfer)
                    && transfer != Guid.Empty && transfer.ToString("D") == raw;
            }
        }
        catch (Exception error) { failure = error; }
        var cleanup = new PresentationCleanup(failure);
        cleanup.Attempt(() => transferKey?.Dispose()); cleanup.Attempt(() => kindKey?.Dispose());
        try { cleanup.ThrowIfFailed(); } catch (Exception error) { failure = error; valid = false; }
        return valid;
    }
    private bool ClaimContinuation(ContinuationOwner original)
    {
        lock (_nativeGate)
        {
            if (original.Claimed || original.Settled) return false;
            original.Claimed = true; return true;
        }
    }
    private void AnswerContinuation(ContinuationOwner original)
    {
        if (!ClaimContinuation(original)) return;
        var result = "refused"; Exception? failure = null; var actionEntered = false;
        try
        {
            Dispatcher.UIThread.VerifyAccess();
            var grant = original.Grant;
            var current = UIApplication.SharedApplication.ApplicationState == UIApplicationState.Active
                && grant.Copy.ExpiresAt > DateTimeOffset.UtcNow && Stopwatch.GetElapsedTime(grant.StartedAt) < grant.Remaining
                && grant.HandoffCurrent();
            lock (_nativeGate)
            {
                current = current && !_incomingClosed && ReferenceEquals(_activeContinuation, original)
                    && ReferenceEquals(_handoff, grant) && original.Generation == _nativeGeneration
                    && ReferenceEquals(original.Session, grant.Recipient.Session)
                    && RecipientUnderGate(grant.Recipient, false, true);
                if (current) _handoff = null; // Consume BEFORE the exact original navigation, including failures.
            }
            if (current && grant.HandoffCurrent())
            {
                actionEntered = true;
                // False can follow actual navigation and a failed postcheck;
                // after entering the callback it cannot prove refusal.
                result = grant.Continue() ? "opened" : "unknown";
            }
        }
        catch (Exception error) { failure = error; result = actionEntered ? "unknown" : "refused"; }
        // This reports the actual original Main continuation result. A transport
        // acknowledgement alone never means the project opened; no task mutates.
        try { failure = ReplyContinuation(original.Reply, result, failure); }
        finally { FinishContinuationReply(original, failure); }
    }
    private static Exception? ReplyContinuation(WCSessionReplyHandler reply, string result, Exception? originalFailure = null)
    {
        NSString? key = null, value = null; NSDictionary<NSString, NSObject>? response = null;
        Exception? failure = originalFailure;
        try
        {
            key = new NSString("result"); value = new NSString(result);
            response = new NSDictionary<NSString, NSObject>([key], [value]);
            reply(response); // Exactly one content-free response to this counterpart request.
        }
        catch (Exception error) { failure = Join(failure, error); }
        var cleanup = new PresentationCleanup(failure);
        cleanup.Attempt(() => response?.Dispose()); cleanup.Attempt(() => value?.Dispose()); cleanup.Attempt(() => key?.Dispose());
        try { cleanup.ThrowIfFailed(); return null; } catch (Exception error) { return error; }
    }
    private void FinishContinuationReply(ContinuationOwner original, Exception? failure)
    {
        lock (_nativeGate)
        {
            if (original.ReplySettled) return;
            original.ReplySettled = true; original.Failure = Join(original.Failure, failure);
            FinishContinuationUnderGate(original);
        }
    }
    private void FinishContinuationUnderGate(ContinuationOwner original)
    {
        if (original.Settled || !original.ReplySettled || !original.Dispatch.Settled) return;
        original.Settled = true;
        LastNativeFailure = Join(LastNativeFailure, original.Failure);
        if (ReferenceEquals(_activeContinuation, original)) _activeContinuation = null;
        // Both the actual original UI operation and native reply/input cleanup
        // have settled. Disposal never observes a falsely idle callback owner.
        _incomingOwners--;
    }
    public override void ActivationDidComplete(WCSession session, WCSessionActivationState activationState, NSError? error)
    {
        ActivationOwner? original;
        lock (_nativeGate)
        {
            original = ReferenceEquals(session, _session) ? _activation : null;
            if (original is null || original.CallbackObserved) return;
            original.CallbackObserved = true;
            _nativeGeneration = Guid.NewGuid();
            try { original.CallbackFailure = error is null ? null : new NSErrorException(error); }
            catch (Exception wrappingFailure) { original.CallbackFailure = wrappingFailure; }
        }
        DispatchOriginal(original.Dispatch, () => CompleteActivationUi(original, activationState), () => RefuseActivationUi(original),
            failure => RecordActivationFailure(original, failure), () => { lock (_nativeGate) FinishActivationUnderGate(original); });
    }
    private bool ClaimActivationUi(ActivationOwner original)
    {
        lock (_nativeGate)
        {
            if (original.UiClaimed || original.UiFinalized) return false;
            original.UiClaimed = true; return true;
        }
    }
    private void CompleteActivationUi(ActivationOwner original, WCSessionActivationState activationState)
    {
        if (!ClaimActivationUi(original)) return;
        try
        {
            RetirePresentation(); _handoff = null;
            lock (_nativeGate) original.UiActivated = !_disposed && activationState == WCSessionActivationState.Activated
                && original.CallbackFailure is null;
        }
        catch (Exception error) { RecordActivationFailure(original, error); }
        finally
        {
            lock (_nativeGate) { original.UiHandled = true; FinishActivationUnderGate(original); }
        }
    }
    private void RefuseActivationUi(ActivationOwner original)
    {
        if (!ClaimActivationUi(original)) return;
        lock (_nativeGate) { original.UiHandled = true; original.UiActivated = false; FinishActivationUnderGate(original); }
    }
    private void RecordActivationFailure(ActivationOwner original, Exception error)
    {
        lock (_nativeGate)
        {
            if (original.UiFinalized) ActivationFailure = Join(ActivationFailure, error);
            else original.CallbackFailure = Join(original.CallbackFailure, error);
        }
    }
    private static void FinishActivationUnderGate(ActivationOwner original)
    {
        if (original.UiFinalized || !original.CallbackObserved || !original.UiHandled || !original.Dispatch.Settled) return;
        original.UiFinalized = true;
        // The actual native activation callback arrived, and its actual original
        // UI operation has settled. No cancellation/timeout stands in for either.
        original.Callback.TrySetResult(original.UiActivated && original.CallbackFailure is null);
    }
    private void NativeRetired(WCSession session)
    {
        lock (_nativeGate) if (_incomingClosed) return;
        RetireNativeAtEntry(session);
        try { Dispatcher.UIThread.Post(() => { if (!_disposed) { RetirePresentation(); _handoff = null; } }); }
        catch (Exception postingFailure) { lock (_nativeGate) LastNativeFailure = Join(LastNativeFailure, postingFailure); }
    }
    public override void DidBecomeInactive(WCSession session) => NativeRetired(session);
    public override void DidDeactivate(WCSession session) => NativeRetired(session); // Never activate another Watch automatically.
    public override void SessionWatchStateDidChange(WCSession session) => NativeRetired(session);
    public override void SessionReachabilityDidChange(WCSession session)
    {
        lock (_nativeGate) if (_incomingClosed) return;
        if (!session.Reachable) NativeRetired(session); // Availability only; never infer remote phone/watch lock.
    }
    protected override void Dispose(bool disposing)
    {
        if (!disposing) { base.Dispose(false); return; }
        bool pending;
        lock (_nativeGate)
        {
            // Close admission atomically with deciding/reserving release. Later
            // native callbacks can only use their independent refusal stack; they
            // never queue UI work or touch this released native wrapper/session.
            _incomingClosed = true; _disposed = true; _nativeGeneration = Guid.NewGuid();
            pending = _activation is { Callback.Task.IsCompleted: false } || _activeSend is not null || _incomingOwners != 0;
            if (!pending && _nativeReleased) return;
            if (!pending) _nativeReleased = true;
        }
        RetirePresentation(); _handoff = null;
        if (pending)
        {
            // Preserve the delegate/native wrapper and original callbacks. The
            // application command owner must join them; disposal is no substitute.
            throw new InvalidOperationException("Original Watch native callbacks remain unsettled.");
        }
        var cleanup = new PresentationCleanup();
        // The application owner joins its original commands before disposal.
        cleanup.Attempt(() => _inactiveObserver?.Dispose());
        cleanup.Attempt(() => { if (_session is not null && ReferenceEquals(_session.Delegate, this)) _session.Delegate = null; });
        cleanup.Attempt(() => base.Dispose(disposing)); cleanup.ThrowIfFailed();
    }
}

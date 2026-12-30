// SPDX-License-Identifier: MPL-2.0
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Features.Connected;

public partial class CloudSessionViewModel
{
    // Actual App producers already admitted by their original owner. This roster adds no admission,
    // retry, cancellation owner or replacement Task; it permits a resumable connection to join them.
    private sealed class ConnectionWork(object receiver, bool credentialBearing)
    {
        internal object Receiver { get; } = receiver;
        internal bool CredentialBearing { get; } = credentialBearing;
        internal Task? Actual;
        internal bool Settled;
        internal Exception? ObserverFailure;
    }
    private readonly object _connectionWorkGate = new();
    private readonly List<ConnectionWork> _connectionWork = [];
    private readonly AsyncLocal<ConnectionWork?> _insideConnectionWork = new();
    internal event EventHandler? ConnectionWorkCancelling;
    internal event Action? RequireConnectionTransitionAdmission;
    internal event Action<ConnectionModeOperation>? ConnectionWorkQuiescing;
    internal event Action? ConnectionWorkResumed;

    internal Task TrackConnectionWork(object receiver, Func<Task> producer, bool credentialBearing = false)
    {
        if (_connectionBlocked && _insideConnectionWork.Value is not { Settled: false }
            && !_insideModePreservation.Value && !_restoringDeliberateConnection.Value)
            throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.connection.local.only"));
        var entry = new ConnectionWork(receiver, credentialBearing);
        lock (_connectionWorkGate) _connectionWork.Add(entry); // Before the original producer/borrowed callback.
        var previous = _insideConnectionWork.Value; _insideConnectionWork.Value = entry;
        Task actual;
        try
        {
            actual = producer() ?? throw new InvalidOperationException("The original connected producer returned no Task.");
            lock (_connectionWorkGate) entry.Actual = actual;
        }
        catch
        {
            lock (_connectionWorkGate) { _connectionWork.Remove(entry); entry.Settled = true; }
            throw; // The original admission still owns its genuine before-Task abandonment.
        }
        finally { _insideConnectionWork.Value = previous; }
        try
        {
            // The continuation holds accounting only and never a token result or borrowed UI callback.
            Task Observe() => actual.ContinueWith(_ => ReleaseConnectionWork(entry), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            if (ExecutionContext.IsFlowSuppressed()) _ = Observe();
            else { using (ExecutionContext.SuppressFlow()) _ = Observe(); }
        }
        catch (Exception error)
        {
            // Do not turn an already returned running Task into a synchronous producer failure.
            entry.ObserverFailure = error;
            RecordConnectionTrackingFailure(error);
            if (actual.IsCompleted) ReleaseConnectionWork(entry);
        }
        return actual;
    }
    internal Task<T> TrackConnectionWork<T>(object receiver, Func<Task<T>> producer, bool credentialBearing = false)
    {
        Task<T>? actual = null;
        TrackConnectionWork(receiver, (Func<Task>)(() => actual = producer()), credentialBearing);
        return actual!;
    }
    private void ReleaseConnectionWork(ConnectionWork entry)
    {
        lock (_connectionWorkGate)
        {
            entry.Settled = true; entry.Actual = null;
            _connectionWork.Remove(entry);
        }
    }
    private void RecordConnectionTrackingFailure(Exception error)
    {
        OperationFailure ??= error;
        try { OperationDiagnostic?.Invoke(error); }
        catch (Exception later) { OperationFailure = new AggregateException(OperationFailure, later); }
    }
    internal Task PreserveStoppedConnectionDrafts(Func<Task> originalPreserve)
    {
        // Only the existing Workspace terminal sequence calls this after its actual parent joins.
        // A local-only choice must not break that original final encrypted-draft write.
        if (!_stopping || _disposed) throw ModeChanged();
        var previous = _insideModePreservation.Value; _insideModePreservation.Value = true;
        try { return originalPreserve(); }
        finally { _insideModePreservation.Value = previous; }
    }
    private void RequireOutsideConnectionWork()
    {
        // A caller cannot await the connection transition from a parent that the transition must join.
        if (_insideConnectionWork.Value is { Settled: false })
            throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.connection.wait.original.work"));
        var callbacks = RequireConnectionTransitionAdmission?.GetInvocationList();
        if (callbacks is not null) foreach (Action callback in callbacks) callback();
    }
    internal ConnectionModeOperation? CaptureCurrentPlaybackMode()
    {
        var mode = LastConnectionMode;
        if (mode is not { BlockCommitted: true, Complete: false } || !ModeOwnerCurrent(mode)) return null;
        try { return mode.SourceCurrent?.Invoke() == true ? mode : null; }
        catch (Exception error) { mode.RecordFailure(this, error); return null; }
    }
    private void CaptureConnectionWork(ConnectionModeOperation operation)
    {
        lock (_connectionWorkGate)
        {
            foreach (var entry in _connectionWork)
            {
                if (entry.Settled) continue;
                if (entry.Actual is not { } actual)
                {
                    operation.RecordUnreceivedTask(entry, entry.Receiver);
                    continue;
                }
                operation.RetainChild(entry.Receiver, actual, entry.CredentialBearing);
                if (entry.ObserverFailure is { } error) operation.RecordFailure(entry.Receiver, error);
            }
        }
    }
    private async Task QuiesceConnectionWorkAsync(ConnectionModeOperation operation, Func<bool> current)
    {
        // Caller committed its temporary block first. No permanent CloseAdmission is used here.
        CaptureConnectionWork(operation);
        var quiescing = ConnectionWorkQuiescing?.GetInvocationList();
        if (quiescing is not null)
            foreach (Action<ConnectionModeOperation> callback in quiescing)
            {
                if (!current()) { operation.RecordFailure(this, ModeChanged()); break; }
                try { callback(operation); }
                catch (Exception error) { operation.RecordFailure(callback, error); }
            }
        var cancelling = ConnectionWorkCancelling?.GetInvocationList();
        if (cancelling is not null)
            foreach (EventHandler callback in cancelling)
            {
                if (!current()) { operation.RecordFailure(this, ModeChanged()); break; }
                try { callback(this, EventArgs.Empty); }
                catch (Exception error) { operation.RecordFailure(callback, error); }
            }
        // Never recapture work from a callback's newer actor as if it belonged to this transition.
        if (current()) CaptureConnectionWork(operation);
        await JoinRetainedConnectionWorkAsync(operation);
    }
    private async Task JoinRetainedConnectionWorkAsync(ConnectionModeOperation operation)
    {
        operation.WorkJoined = false;
        while (true)
        {
            // Already joined credential handles may have been deliberately released by initialization.
            var children = operation.Children.Where(child => !child.Joined && child.Actual is not null)
                .Select(child => (Child: child, Actual: child.Actual!)).ToArray();
            if (children.Length == 0) break;
            try { await Task.WhenAll(children.Select(item => item.Actual)); }
            catch { /* Observe every retained original below, in original roster order. */ }
            foreach (var item in children)
            {
                try { await item.Actual; item.Child.Returned = true; }
                catch (Exception error) { operation.RecordFailure(item.Child.Receiver, error); }
                finally { item.Child.Joined = item.Actual.IsCompleted; }
            }
            // Actual callbacks during those awaits can retain another original child of this same mode.
        }
        operation.WorkJoined = operation.UnreceivedTaskCount == 0 && operation.Children.All(child => child.Joined);
        operation.ThrowIfFailed();
    }
    private void ResumeConnectionWork(ConnectionModeOperation operation, Func<bool> current)
    {
        if (!operation.WorkJoined || operation.UnreceivedTaskCount != 0)
            throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.connection.wait.original.work"));
        var callbacks = ConnectionWorkResumed?.GetInvocationList();
        if (callbacks is not null)
            foreach (Action callback in callbacks)
            {
                RequireConnectionCurrent(current, CancellationToken.None);
                callback();
                RequireConnectionCurrent(current, CancellationToken.None);
            }
    }
}

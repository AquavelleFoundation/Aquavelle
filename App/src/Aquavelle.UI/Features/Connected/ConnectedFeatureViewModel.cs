// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Client;
using Innvt.Framework.Avalonia.Presentation;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Text.Json.Nodes;
using Innvt.Framework.Core.Lifetime;

namespace Aquavelle.UI.Features.Connected;

#pragma warning disable MVVMTK0034
public abstract partial class ConnectedFeatureViewModel : ObservableObject, IDisposable
{
    private CancellationTokenSource _context = new();
    private bool _disposed;
    private bool _stopping;
    private bool _stopInitiated;
    private readonly OperationAdmission _operations = new(16);
    // The real request caller may still hold captured values during admission/Busy callbacks.
    // These passive call scopes end only in the original whole-call finally; no Task state implies return.
    private readonly object _requestBorrowGate = new();
    private RequestBorrow? _requestBorrows;
    private sealed class RequestBorrow(RequestBorrow? previous)
    { internal RequestBorrow? Previous = previous; }
    internal bool HasRequestBorrow { get { lock (_requestBorrowGate) return _requestBorrows is not null; } }
    private RequestBorrow BeginRequestBorrow()
    {
        lock (_requestBorrowGate)
        {
            var borrow = new RequestBorrow(_requestBorrows);
            _requestBorrows = borrow; return borrow;
        }
    }
    private void EndRequestBorrow(RequestBorrow borrow)
    {
        lock (_requestBorrowGate)
        {
            RequestBorrow? child = null, current = _requestBorrows;
            while (current is not null && !ReferenceEquals(current, borrow)) { child = current; current = current.Previous; }
            if (current is null) return;
            if (child is null) _requestBorrows = borrow.Previous; else child.Previous = borrow.Previous;
            borrow.Previous = null;
        }
    }
    internal Exception? OperationFailure { get; private set; }
    internal Action<Exception>? OperationDiagnostic { get; set; }
    protected ConnectedFeatureViewModel(CloudSessionViewModel session)
    {
        Session = session; session.ContextChanged += OnContextChanged;
        session.ConnectionWorkCancelling += CancelOriginalConnectionWork;
        session.ConnectionWorkResumed += ResumeOriginalConnectionWork;
        session.PropertyChanging += ReadActorChanging; PropertyChanging += ReadInputChanging;
    }
    private object _readView = new(), _readActor = new();
    private ulong _readActorEpoch;
    private Exception? _readIdentityFailure;
    private bool _readActorFailed;
    private readonly Dictionary<string, object> _readInputs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ulong> _readInputEpochs = new(StringComparer.Ordinal);
    private (ReadPublication Read, string Name)? _ownedReadChanging;
    private ClearValueChange? _ownedClearChanging;
    private sealed class ClearValueChange(string name, object revision)
    { internal string Name { get; } = name; internal object Revision = revision; }
    private void ReadActorChanging(object? sender, System.ComponentModel.PropertyChangingEventArgs args)
    {
        if (args.PropertyName is not (nameof(Session.Account) or nameof(Session.CurrentProfile))) return;
        _readActor = new();
        try { _readActorEpoch = checked(_readActorEpoch + 1); }
        catch (Exception error) { _readIdentityFailure ??= error; _readActorFailed = true; }
        // Pure source-owned backing retirement precedes later borrowed actor notifications.
        RetireMediaUploadReview();
        RetirePrivatePresentation();
    }
    private void ReadInputChanging(object? sender, System.ComponentModel.PropertyChangingEventArgs args)
    {
        if (args.PropertyName is not { } name || !_readInputs.ContainsKey(name)) return;
        var next = new object(); _readInputs[name] = next;
        try { _readInputEpochs[name] = checked(_readInputEpochs[name] + 1); }
        catch (Exception error) { _readIdentityFailure ??= error; }
        if (_ownedReadChanging is { } owned && owned.Name == name)
        {
            _ownedReadChanging = null; // only this actual notification, never a nested later setter
            owned.Read.AcceptOwnedChanging(this, name, next);
        }
        if (_ownedClearChanging is { } clear && clear.Name == name)
        { _ownedClearChanging = null; clear.Revision = next; }
    }
    private object ReadInput(string name)
    {
        if (!_readInputs.TryGetValue(name, out var value))
        { _readInputs.Add(name, value = new()); _readInputEpochs.Add(name, 0); }
        return value;
    }
    protected CancellationToken ContextToken => _disposed ? CancellationToken.None : _context.Token;
    protected internal bool IsDisposed => _disposed || _stopping;
    public CloudSessionViewModel Session { get; }
    public virtual bool HasDraft => false;
    public virtual IEnumerable<System.Collections.Specialized.INotifyCollectionChanged> DraftCollections => [];
    public virtual JsonObject CaptureDraft() => new();
    public virtual void RestoreDraft(JsonObject draft) { }
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _status = Aquavelle.UI.Localization.AppText.Get("ui.refresh.to.browse.this.area.local.work.is.independent.of.the.gateway");
    public virtual void ClearPrivateContext() { }
    // No notifications, cancellation, cleanup or asynchronous work belongs in this hook.
    // Opted-in owners install their actual safe backing root before borrowed retirement.
    protected virtual void RetirePrivatePresentation() { }
    protected virtual void RetireContextPresentation() { }
    private void OnContextChanged(object? sender, EventArgs args)
    {
        // Admitted Session transitions still clear private views during logical stopping.
        if (_disposed) return;
        var cleanup = new PresentationCleanup();
        RetireMediaUploadReview();
        cleanup.Attempt(RetirePrivatePresentation);
        cleanup.Attempt(RetireContextPresentation);
        var previous = _context; _context = new(); _busyPublication = null;
        var clear = BeginReadRetirement(); var busyContext = _context; var busyActor = _readActor;
        cleanup.Attempt(previous.Cancel); cleanup.Attempt(previous.Dispose);
        // A direct nested view clear does not acquire a new Busy owner. Only this
        // actual new context/actor, still without a replacement request, may retire it.
        bool OwnsBusyClear() => ReferenceEquals(_context, busyContext) && ReferenceEquals(_readActor, busyActor) && _busyPublication is null;
        if (_isBusy && OwnsBusyClear())
        {
            cleanup.Attempt(() => OnPropertyChanging(nameof(IsBusy)));
            if (OwnsBusyClear()) { _isBusy = false; cleanup.Attempt(() => OnPropertyChanged(nameof(IsBusy))); }
        }
        if (clear.Current)
        {
            _pendingContextClear = clear;
            try { cleanup.Attempt(ClearPrivateContext); }
            finally { if (ReferenceEquals(_pendingContextClear, clear)) _pendingContextClear = null; }
        }
        clear.Value(nameof(Status), _status,
            Aquavelle.UI.Localization.AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"),
            () => _status = Aquavelle.UI.Localization.AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"));
        cleanup.Attempt(clear.ThrowIfFailed);
        cleanup.ThrowIfFailed();
    }
    private void CancelOriginalConnectionWork(object? sender, EventArgs args)
    { if (!_disposed) _context.Cancel(); } // Request cancellation; Session separately joins each original full Task.
    private void ResumeOriginalConnectionWork()
    {
        if (IsDisposed || !_context.IsCancellationRequested) return;
        var original = _context;
        _context = new(); _readView = new(); _readActor = new(); _busyPublication = null;
        // Original full Tasks are already joined. Retire their exact base identities without clearing raw drafts.
        try { _readActorEpoch = checked(_readActorEpoch + 1); }
        catch (Exception error) { _readIdentityFailure ??= error; _readActorFailed = true; throw; }
        original.Dispose();
    }
    protected Task AdmitOperation(Func<Task> producer, Action? capacityRefused = null) =>
        !Session.AcceptsConnectedWork ? Task.CompletedTask :
        StartOwned(_operations, () => Session.TrackConnectionWork(this, producer), RecordOperationFailure,
            () => { if (!IsDisposed) (capacityRefused ?? (() => Status = Aquavelle.UI.Localization.AppText.Get("retry")))(); });
    internal static Task StartOwned(OperationAdmission admission, Func<Task> producer,
        Action<Exception> bindingFailed, Action? refused = null)
    {
        if (!admission.TryReserve(out var reservation)) { refused?.Invoke(); return Task.CompletedTask; }
        Task actual;
        try { actual = producer(); }
        catch { reservation.AbandonBeforeTask(); throw; }
        try { reservation.Bind(actual); }
        catch (Exception error)
        {
            var failures = new PresentationCleanup(error);
            failures.Attempt(() => bindingFailed(error));
            return ObserveBindingFailureAsync(actual, failures);
        }
        return actual;
    }
    private static async Task ObserveBindingFailureAsync(Task actual, PresentationCleanup failures)
    {
        try { await actual; }
        catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        failures.ThrowIfFailed();
    }
    private void RecordOperationFailure(Exception error)
    { OperationFailure ??= error; OperationDiagnostic?.Invoke(error); }
    internal void SealInteractiveAdmission()
    { RetireMediaUploadReview(); _stopping = true; _operations.CloseAdmission(); }
    internal virtual Task BeginStop(PresentationCleanup failures)
    {
        if (!_disposed && !_stopInitiated) failures.Attempt(RetirePrivatePresentation);
        SealInteractiveAdmission();
        if (_stopInitiated) return _operations.CloseAdmission();
        _stopInitiated = true;
        var settled = _operations.CloseAdmission();
        if (!_disposed) failures.Attempt(_context.Cancel);
        return settled;
    }
    // A real request publication belongs to this captured feature context. It grants no server authority.
    internal sealed class FeaturePublication(ConnectedFeatureViewModel owner)
    {
        internal CancellationTokenSource Context { get; } = owner._context;
        internal CancellationToken Token { get; } = owner._disposed ? CancellationToken.None : owner._context.Token;
        internal PlatformClient? Client { get; } = owner.Session.Client;
        internal object? Account { get; } = owner.Session.Account;
        internal object? Profile { get; } = owner.Session.CurrentProfile;
        internal long ContextVersion { get; } = owner.Session.ContextVersion;
        internal object ReadActor { get; } = owner._readActor;
    }
    private FeaturePublication? _busyPublication;
    internal FeaturePublication CapturePublication() => new(this);
    internal bool IsCurrentPublication(FeaturePublication publication) => !IsDisposed && !_readActorFailed
        && ReferenceEquals(_readActor, publication.ReadActor)
        && ReferenceEquals(_context, publication.Context) && !publication.Token.IsCancellationRequested
        && publication.ContextVersion == Session.ContextVersion && ReferenceEquals(publication.Client, Session.Client)
        && ReferenceEquals(publication.Account, Session.Account) && ReferenceEquals(publication.Profile, Session.CurrentProfile);
    internal bool TryPublishStatus(FeaturePublication publication, string value, Func<bool>? current = null,
        Action? ownedChanging = null)
    {
        bool Current() => IsCurrentPublication(publication) && (current?.Invoke() ?? true);
        if (!Current()) return false;
        if (_status == value) return Current();
        // An actual captured read may own this one notice; default publishers retain their original path.
        if (ownedChanging is null) OnPropertyChanging(nameof(Status));
        else ownedChanging();
        if (!Current()) return false;
        _status = value;
        OnPropertyChanged(nameof(Status));
        return Current();
    }
    internal bool TryEnterBusy(FeaturePublication publication, Func<bool>? current = null)
    {
        bool Current() => IsCurrentPublication(publication) && (current?.Invoke() ?? true);
        if (_isBusy || !Current()) return false;
        // Reserve the actual publication before Changing: a reentrant newer request may replace it.
        _busyPublication = publication;
        OnPropertyChanging(nameof(IsBusy));
        if (!ReferenceEquals(_busyPublication, publication) || !Current()) return false;
        _isBusy = true;
        OnPropertyChanged(nameof(IsBusy));
        return ReferenceEquals(_busyPublication, publication) && Current();
    }
    internal void ReleaseBusy(FeaturePublication publication)
    {
        // Selection/raw edits may invalidate a reader without transferring this busy ownership.
        bool Owns() => !IsDisposed && ReferenceEquals(_context, publication.Context)
            && ReferenceEquals(_busyPublication, publication);
        if (!Owns()) return;
        if (!_isBusy) { _busyPublication = null; return; }
        var cleanup = new PresentationCleanup();
        cleanup.Attempt(() => OnPropertyChanging(nameof(IsBusy)));
        if (Owns())
        {
            _isBusy = false;
            _busyPublication = null;
            cleanup.Attempt(() => OnPropertyChanged(nameof(IsBusy)));
        }
        cleanup.ThrowIfFailed();
    }
    // A read retains its actual feature context, declared input revisions and result view.
    // Product callers capture wire operands before calling StartRead; names are bounded by those callers.
    internal sealed class ReadPublication
    {
        private readonly ConnectedFeatureViewModel owner;
        private readonly object view;
        private FeaturePublication? originalBusy;
        private readonly List<(ConnectedFeatureViewModel Owner, string Name, object Revision)> inputs = [];
        private readonly List<(object Original, Func<object> Current)> rows = [];
        internal FeaturePublication Publication { get; }
        internal Task? OriginalRequest { get; set; }
        internal Func<bool>? TargetCurrent { get; set; }
        internal ReadPublication(ConnectedFeatureViewModel owner, params string[] names)
        {
            this.owner = owner; view = owner._readView; Publication = owner.CapturePublication();
            foreach (var name in names) Watch(owner, name);
        }
        internal void Watch(ConnectedFeatureViewModel source, string name) => inputs.Add((source, name, source.ReadInput(name)));
        internal void WatchRows(object original, Func<object> current) => rows.Add((original, current));
        internal bool Current => owner._readIdentityFailure is null && owner.IsCurrentPublication(Publication)
            && ReferenceEquals(view, owner._readView)
            && (originalBusy is null || owner._isBusy && ReferenceEquals(originalBusy, owner._busyPublication))
            && inputs.All(item => item.Owner._readIdentityFailure is null && ReferenceEquals(item.Revision, item.Owner.ReadInput(item.Name)))
            && rows.All(item => ReferenceEquals(item.Original, item.Current()))
            && (TargetCurrent?.Invoke() ?? true);
        // Called only at the original admitted action's synchronous entry, before its first
        // wrapper await. Retain the actual Busy publication once; never capture a replacement.
        internal bool RetainOriginalBusyOwner()
        {
            if (originalBusy is not null) return Current;
            if (!Current || !owner._isBusy || owner._busyPublication is not { } actual
                || !owner.IsCurrentPublication(actual)) return false;
            originalBusy = actual;
            return Current;
        }
        internal void AcceptOwnedChanging(ConnectedFeatureViewModel source, string name, object revision)
        {
            for (var i = 0; i < inputs.Count; i++)
                if (ReferenceEquals(inputs[i].Owner, source) && inputs[i].Name == name) inputs[i] = (source, name, revision);
        }
        internal void OwnedInputTransition(string name)
        {
            Check(); var next = new object();
            owner.ReadInput(name); owner._readInputs[name] = next;
            try { owner._readInputEpochs[name] = checked(owner._readInputEpochs[name] + 1); }
            catch (Exception error) { owner._readIdentityFailure ??= error; }
            AcceptOwnedChanging(owner, name, next); Check();
        }
        internal static bool IsPresentationFailure(Exception error) => error is ReadPresentationFailure;
        // Let an actual owned resource-use body retain the raw observer failure before
        // its original cleanup joins. Re-mark only that fully settled outcome afterward.
        internal static Exception UnwrapPresentationFailure(Exception error) =>
            error is ReadPresentationFailure failure ? failure.Original : error;
        internal static Exception MarkPresentationFailure(Exception error) =>
            error is ReadPresentationFailure ? error : new ReadPresentationFailure(error);
        internal void Check() { if (!Current) throw new RetiredReadException(); }
        internal void Notify(string name) => Step(() => owner.OnPropertyChanged(name));
        internal void Step(Action action)
        {
            Check();
            try { action(); }
            catch (RetiredReadException) { throw; }
            catch (ReadPresentationFailure) { throw; }
            catch (Exception error) { throw new ReadPresentationFailure(error); }
            Check();
        }
        internal void Status(string value) => Step(() => owner.TryPublishStatus(Publication, value, () => Current));
        internal void Rows<T>(System.Collections.ObjectModel.ObservableCollection<T> rows, IEnumerable<T> values, bool clear = false)
        {
            if (clear) Step(rows.Clear);
            foreach (var value in values) Step(() => rows.Add(value));
        }
        // ObservablePublication brackets this raw notifier with its own original-root
        // policy. Do not inject a synthetic retired-read exception inside that port.
        internal void NotifyBackingChanging(string name)
        {
            owner._ownedReadChanging = (this, name);
            try { owner.OnPropertyChanging(name); }
            finally { owner._ownedReadChanging = null; }
        }
        internal void Changing(string name)
        {
            Check(); owner._ownedReadChanging = (this, name);
            try { Step(() => owner.OnPropertyChanging(name)); }
            finally { owner._ownedReadChanging = null; }
            Check();
        }
        internal void Value<T>(string name, T previous, T value, Action commit, Action? changing = null, Action? changed = null)
        {
            Check(); if (EqualityComparer<T>.Default.Equals(previous, value)) return;
            if (changing is not null) Step(changing);
            Changing(name); Step(commit);
            if (changed is not null) Step(changed);
            Step(() => owner.OnPropertyChanged(name));
        }
    }
    private sealed class RetiredReadException : Exception { }
    // Only opted-in read publication callbacks use this marker. The original
    // exception is rethrown by the original admitted request, ahead of later cleanup.
    private sealed class ReadPresentationFailure(Exception original) : Exception(null, original)
    { internal Exception Original { get; } = original; }
    private protected ReadPublication CaptureRead(params string[] names) => new(this, names);
    private protected Task StartRead(ReadPublication read, Func<ReadPublication, PlatformClient, CancellationToken, Task> body, bool authenticated = false,
        Func<string?>? presentationFailureStatus = null, bool retainOriginalBusyOwner = false)
    {
        var requestBorrow = BeginRequestBorrow();
        try
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                var actual = RequestAsync(async (client, token) =>
                {
                    if (retainOriginalBusyOwner && !read.RetainOriginalBusyOwner()) return;
                    await entered.Task;
                    if (!read.Current || !ReferenceEquals(client, read.Publication.Client) || token != read.Publication.Token) return;
                    try { await body(read, client, token); }
                    catch (RetiredReadException) { }
                }, authenticated, () => read.Current, presentationFailureStatus);
                read.OriginalRequest = actual; return actual;
            }
            finally { entered.TrySetResult(); }
        }
        finally { EndRequestBorrow(requestBorrow); }
    }
    // Mandatory clear may continue after a notification throws, but never after a newer clear/actor owns the view.
    private ReadRetirement? _pendingContextClear;
    // Sample before BeginReadRetirement consumes this actual base-owned parent.
    protected bool HasPendingContextClear => _pendingContextClear is not null;
    protected ReadRetirement BeginReadRetirement()
    {
        _readView = new(); var child = new ReadRetirement(this);
        if (_pendingContextClear is { } original)
        {
            _pendingContextClear = null;
            original.AcceptOwnedChild(_readView, child); // actual first child retirement, before its callbacks
        }
        return child;
    }
    protected sealed class ReadRetirement(ConnectedFeatureViewModel owner)
    {
        private object view = owner._readView;
        private readonly object actor = owner._readActor;
        private readonly CancellationTokenSource context = owner._context;
        private readonly PresentationCleanup failures = new();
        private ReadRetirement? child;
        private readonly Dictionary<string, object> valueRevisions = new(StringComparer.Ordinal);
        internal void WatchValues(params string[] names)
        { foreach (var name in names) valueRevisions[name] = owner.ReadInput(name); }
        internal Func<bool>? TargetCurrent { get; set; }
        private bool ViewCurrent => ReferenceEquals(view, owner._readView) && ReferenceEquals(actor, owner._readActor)
            && ReferenceEquals(context, owner._context);
        internal bool Current => ViewCurrent && (TargetCurrent?.Invoke() ?? true) && (child?.Current ?? true);
        internal void AcceptOwnedChild(object actual, ReadRetirement originalChild)
        { if (ReferenceEquals(actor, owner._readActor) && ReferenceEquals(context, owner._context)) { view = actual; child = originalChild; } }
        internal void Step(Action action) { if (Current) failures.Attempt(action); }
        internal void Notify(string name) => Step(() => owner.OnPropertyChanged(name));
        internal void ViewStep(Action action) { if (ViewCurrent) failures.Attempt(action); }
        internal void NotifyView(string name) => ViewStep(() => owner.OnPropertyChanged(name));
        internal void Property(string name, Action commit)
        {
            // A new raw editor does not own an old result collection. Its handover
            // remains owned by the exact clear view/actor, independently of raw fields.
            if (ViewCurrent) failures.Attempt(() => owner.OnPropertyChanging(name));
            if (ViewCurrent) failures.Attempt(commit);
            if (ViewCurrent) failures.Attempt(() => owner.OnPropertyChanged(name));
        }
        internal void Value<T>(string name, T previous, T value, Action commit, Action? changing = null, Action? changed = null, bool viewOnly = false)
        {
            bool Owns() => viewOnly ? ViewCurrent : Current;
            void Attempt(Action action) { if (Owns()) failures.Attempt(action); }
            if (!Owns() || EqualityComparer<T>.Default.Equals(previous, value)) return;
            var expected = valueRevisions.TryGetValue(name, out var original) ? original : owner.ReadInput(name);
            if (!ReferenceEquals(expected, owner.ReadInput(name))) return;
            var change = new ClearValueChange(name, expected);
            if (changing is not null) Attempt(changing);
            if (!Owns() || !ReferenceEquals(change.Revision, owner.ReadInput(name))) return;
            owner._ownedClearChanging = change;
            try { Attempt(() => owner.OnPropertyChanging(name)); }
            finally { if (ReferenceEquals(owner._ownedClearChanging, change)) owner._ownedClearChanging = null; }
            if (!Owns() || !ReferenceEquals(change.Revision, owner.ReadInput(name))) return;
            valueRevisions[name] = change.Revision; Attempt(commit);
            if (changed is not null) Attempt(changed);
            Attempt(() => owner.OnPropertyChanged(name));
        }
        internal void ThrowIfFailed() => failures.ThrowIfFailed();
    }
    protected Task RequestAsync(Func<PlatformClient, CancellationToken, Task> action, bool authenticated = false,
        Func<bool>? current = null, Func<string?>? presentationFailureStatus = null) => IsDisposed ? Task.CompletedTask
            : AdmitOperation(() => RequestCoreAsync(action, authenticated, current, presentationFailureStatus));
    private async Task RequestCoreAsync(Func<PlatformClient, CancellationToken, Task> action, bool authenticated,
        Func<bool>? current, Func<string?>? presentationFailureStatus)
    {
        var requestBorrow = BeginRequestBorrow();
        try
        {
            if (IsDisposed || IsBusy) return;
            var publication = CapturePublication();
            bool Current() => IsCurrentPublication(publication) && (current?.Invoke() ?? true);
            if (!Current()) return;
            if (Session.IsChangingContext || (authenticated || Session.IsSignedIn) && !Session.IsContextReady)
            { TryPublishStatus(publication, Aquavelle.UI.Localization.AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"), current); return; }
            if (publication.Client is not { } client)
            { TryPublishStatus(publication, Aquavelle.UI.Localization.AppText.Get("ui.configure.a.gateway.in.profile.local.projects.remain.available"), current); return; }
            if (authenticated && (!Session.IsSignedIn || Session.CurrentProfile is null))
            { TryPublishStatus(publication, Aquavelle.UI.Localization.AppText.Get("ui.sign.in.and.select.a.profile.for.this.action"), current); return; }
            var ct = publication.Token;
            var cleanup = new PresentationCleanup(); var busyReturned = false;
            try
            {
                var entered = TryEnterBusy(publication, current); busyReturned = true;
                if (entered && Current()) await action(client, ct);
            }
            catch (Exception error) when (!busyReturned)
            { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            catch (ReadPresentationFailure failure)
            {
                cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure.Original).Throw());
                // Resolve the opt-in policy inside the same ordered cleanup: a normal returned
                // DTO may survive a later display failure. Currentness and all other catches stay unchanged.
                cleanup.Attempt(() => TryPublishStatus(publication, presentationFailureStatus?.Invoke()
                    ?? Aquavelle.UI.Localization.AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), current));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (PlatformApiException ex)
            { cleanup.Attempt(() => TryPublishStatus(publication, ex.Problem.Detail ?? ex.Problem.Title, current)); }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException or NotSupportedException)
            { cleanup.Attempt(() => TryPublishStatus(publication, ex.Message, current)); }
            catch (Exception)
            { cleanup.Attempt(() => TryPublishStatus(publication, Aquavelle.UI.Localization.AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), current)); }
            finally { cleanup.Attempt(() => ReleaseBusy(publication)); }
            cleanup.ThrowIfFailed();
        }
        finally { EndRequestBorrow(requestBorrow); }
    }
    public virtual void Dispose()
    {
        if (_disposed) return; _disposed = true; _stopping = true; RetireMediaUploadReview();
        var cleanup = new PresentationCleanup();
        cleanup.Attempt(RetirePrivatePresentation);
        cleanup.Attempt(() => _operations.CloseAdmission());
        cleanup.Attempt(() => Session.ContextChanged -= OnContextChanged);
        cleanup.Attempt(() => Session.ConnectionWorkCancelling -= CancelOriginalConnectionWork);
        cleanup.Attempt(() => Session.ConnectionWorkResumed -= ResumeOriginalConnectionWork);
        cleanup.Attempt(() => Session.PropertyChanging -= ReadActorChanging);
        cleanup.Attempt(() => PropertyChanging -= ReadInputChanging);
        cleanup.Attempt(_context.Cancel); cleanup.Attempt(_context.Dispose);
        cleanup.ThrowIfFailed();
    }
}

#pragma warning restore MVVMTK0034

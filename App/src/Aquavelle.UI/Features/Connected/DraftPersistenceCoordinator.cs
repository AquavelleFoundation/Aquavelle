// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Collections.Specialized;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Avalonia.Presentation;
using System.Text.Json.Nodes;

namespace Aquavelle.UI.Features.Connected;

/// <summary>Coalesces edits into encrypted device drafts and drains writes before changing acting context.</summary>
public sealed class DraftPersistenceCoordinator : IDisposable
{
    private readonly CloudSessionViewModel _session;
    private readonly ConnectedDraftStore _store;
    private readonly IReadOnlyDictionary<string, ConnectedFeatureViewModel> _features;
    // Exact product subscription targets; unlike PresentationSubscriptions this existing
    // coordinator has no Dispatcher.UIThread precondition. No generic event engine is copied.
    private sealed class FeatureBinding(ConnectedFeatureViewModel feature)
    {
        internal ConnectedFeatureViewModel Feature { get; } = feature;
        internal bool Current;
        internal bool PropertyAttached;
        internal PropertyChangedEventHandler PropertyHandler = null!;
        internal readonly List<(INotifyCollectionChanged Target, NotifyCollectionChangedEventHandler Handler)> Collections = [];
    }
    private readonly Dictionary<ConnectedFeatureViewModel, FeatureBinding> _bindings = new(ReferenceEqualityComparer.Instance);
    private readonly List<FeatureBinding> _bindingCustody = [];
    private readonly SemaphoreSlim _queue = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private long _requested;
    private bool _disposed;
    private bool _automaticClosed;
    private bool _automaticRunning;
    private DraftSnapshot? _pending;
    private long _draftInputRevision;
    private Task _automaticTask = Task.CompletedTask;
    private Task _automaticObserver = Task.CompletedTask;
    private readonly OperationAdmission _automatic = new(1);
    private readonly OperationAdmission _explicit = new(8);
    internal Exception? OperationFailure { get; private set; }
    internal Action<Exception>? OperationDiagnostic { get; set; }
    // Lifetime custody is at most FIRST and latest; each has at most two borrowed errors.
    private bool _hasAutomaticFirstFailure;
    internal AutomaticFailureReceipt? FirstAutomaticFailure { get; private set; }
    internal AutomaticFailureReceipt? CurrentAutomaticFailure { get; private set; }
    internal IReadOnlyList<Exception> AutomaticFailures => CurrentAutomaticFailure?.Errors ?? [];
    internal IReadOnlyList<AutomaticFailureReceipt> AutomaticFailureReceipts => FirstAutomaticFailure is not { } first
        ? [] : ReferenceEquals(first, CurrentAutomaticFailure) ? [first] : [first, CurrentAutomaticFailure!];
    internal Task AutomaticCompletionTask => _automaticTask;
    internal Task? AutomaticSnapshotTask { get; private set; }
    internal Task? AutomaticStoreWriteTask { get; private set; }
    internal Task? FailedAutomaticSnapshotTask => FirstAutomaticFailure?.SnapshotTask;
    internal Task? FailedAutomaticStoreWriteTask => FirstAutomaticFailure?.StoreWriteTask;
    internal sealed class AutomaticFailureReceipt(Task? snapshotTask, Task? storeWriteTask, Exception primary)
    {
        // Null is an original no-Task-return fact, never filled from a later invocation.
        internal Task? SnapshotTask { get; } = snapshotTask;
        internal Task? StoreWriteTask { get; } = storeWriteTask;
        internal bool SnapshotTaskReturned { get; } = snapshotTask is not null;
        internal bool StoreWriteTaskReturned { get; } = storeWriteTask is not null;
        internal Exception Primary { get; } = primary;
        internal Exception? DiagnosticFailure { get; set; }
        internal Exception? StatusFailure { get; set; }
        internal IReadOnlyList<Exception> Errors
        {
            get
            {
                var diagnostic = DiagnosticFailure; var status = StatusFailure;
                return diagnostic is null ? status is null ? [Primary] : [Primary, status]
                    : status is null ? [Primary, diagnostic] : [Primary, diagnostic, status];
            }
        }
    }
    private sealed class AutomaticWriteInvocation
    {
        internal Task? SnapshotTask;
        internal Task? StoreWriteTask;
        internal AutomaticFailureReceipt? Failure;
    }
    private sealed class AutomaticInvocation
    {
        internal AutomaticWriteInvocation? CurrentWrite;
        internal bool TerminalDeliveryStarted;
    }
    private void RecordOperationFailure(Exception error)
    { OperationFailure ??= error; OperationDiagnostic?.Invoke(error); }
    private void ReportAutomaticFailure(AutomaticInvocation invocation, Exception error, bool terminal = false)
    {
        // Retain the caught FIRST before either borrowed publication. A terminal observer
        // must not deliver a failure already reported by this original automatic operation.
        OperationFailure ??= error;
        if (terminal)
        {
            if (invocation.TerminalDeliveryStarted) return;
            invocation.TerminalDeliveryStarted = true;
            if (ReferenceEquals(invocation.CurrentWrite?.Failure?.Primary, error)) return;
        }
        var write = invocation.CurrentWrite;
        var receipt = new AutomaticFailureReceipt(write?.SnapshotTask, write?.StoreWriteTask, error);
        if (write is not null) write.Failure = receipt;
        if (!_hasAutomaticFirstFailure)
        {
            _hasAutomaticFirstFailure = true;
            FirstAutomaticFailure = receipt;
        }
        CurrentAutomaticFailure = receipt;
        try { OperationDiagnostic?.Invoke(error); }
        catch (Exception diagnosticError) { receipt.DiagnosticFailure = diagnosticError; }
        try
        {
            if (!_disposed && !_automaticClosed)
                _session.Message = Aquavelle.UI.Localization.AppText.Get("ui.private.draft.storage.needs.attention.keep.this.editor.open.or");
        }
        catch (Exception statusError) { receipt.StatusFailure = statusError; }
    }
    private readonly AsyncLocal<bool> _insideOriginalDraftWork = new();
    private int _snapshotCallbacks;
    private bool _automaticConnectionPaused;
    private Task OriginalDraftWork(Func<Task> producer)
    {
        var previous = _insideOriginalDraftWork.Value; _insideOriginalDraftWork.Value = true;
        try { return _session.TrackConnectionWork(this, producer); }
        finally { _insideOriginalDraftWork.Value = previous; }
    }
    private void RequireOutsideDraftWork()
    {
        if (_insideOriginalDraftWork.Value || _snapshotCallbacks != 0)
            throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.connection.wait.original.work"));
    }
    private void PauseAutomaticConnectionWork(CloudSessionViewModel.ConnectionModeOperation operation)
    {
        _automaticConnectionPaused = true;
        operation.RetainChild(this, _automaticTask);
        operation.RetainChild(this, _automaticObserver);
    }
    private void ResumeAutomaticConnectionWork()
    { _automaticConnectionPaused = false; }
    private Task AdmitExplicit(Func<Task> producer) => ConnectedFeatureViewModel.StartOwned(_explicit,
        () => OriginalDraftWork(producer), RecordOperationFailure,
        () => throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.private.draft.storage.needs.attention.keep.this.editor.open.or")));
    internal void SealAutomaticAdmission()
    { _automaticClosed = true; _automatic.CloseAdmission(); }
    internal Task CloseAutomatic()
    {
        _automaticClosed = true;
        return Task.WhenAll(_automatic.CloseAdmission(), _automaticTask, _automaticObserver);
    }
    internal Task CloseExplicit() => _explicit.CloseAdmission();
    private sealed record DraftSnapshot(string Gateway, Guid Account, Guid Profile, long Context, long Revision,
        long InputRevision, IReadOnlyDictionary<string, JsonObject> Drafts);
    public DraftPersistenceCoordinator(CloudSessionViewModel session, ConnectedDraftStore store, IReadOnlyDictionary<string, ConnectedFeatureViewModel> features)
    {
        _session = session; _store = store; _features = features;
        try
        {
            foreach (var feature in new HashSet<ConnectedFeatureViewModel>(features.Values, ReferenceEqualityComparer.Instance)) BindFeature(feature);
        }
        catch (Exception first)
        {
            var cleanup = new PresentationCleanup(first);
            foreach (var binding in _bindingCustody.ToArray()) DetachBinding(binding, cleanup);
            cleanup.ThrowIfFailed(); throw;
        }
        session.RequireConnectionTransitionAdmission += RequireOutsideDraftWork;
        session.ConnectionWorkQuiescing += PauseAutomaticConnectionWork;
        session.ConnectionWorkResumed += ResumeAutomaticConnectionWork;
        session.PreserveDraftsAsync = PreserveAsync;
        session.RestoreDraftsAsync = RestoreAsync;
        session.ClearConnectedDraftsAsync = ClearAsync;
        foreach (var pair in features)
        {
            if (pair.Value is ActionReviewViewModel review) review.PersistBeforeEffectAsync = ct => PersistFeatureAsync(pair.Key, review, ct);
            if (pair.Value is Aquavelle.UI.Features.Assistant.ConnectedAssistantViewModel assistant) assistant.PersistRecoveryAsync = ct => PersistFeatureAsync(pair.Key, assistant, ct);
        }
    }
    private bool OwnsBinding(FeatureBinding binding) => !_disposed && binding.Current
        && _bindings.TryGetValue(binding.Feature, out var current) && ReferenceEquals(current, binding);
    private void DetachBinding(FeatureBinding binding, PresentationCleanup cleanup)
    {
        binding.Current = false; // before any borrowed event removal
        if (binding.PropertyAttached)
            cleanup.Attempt(() => { binding.Feature.PropertyChanged -= binding.PropertyHandler; binding.PropertyAttached = false; });
        foreach (var original in binding.Collections.ToArray())
            cleanup.Attempt(() => { original.Target.CollectionChanged -= original.Handler; binding.Collections.Remove(original); });
        if (!binding.PropertyAttached && binding.Collections.Count == 0) _bindingCustody.Remove(binding);
    }
    private bool SameCurrentRoster(FeatureBinding binding)
    {
        if (!OwnsBinding(binding)) return false;
        // The virtual roster is a borrowed read; a nested handover cannot bless this old binding.
        var actual = binding.Feature.DraftCollections.ToArray();
        if (!OwnsBinding(binding) || actual.Length != binding.Collections.Count) return false;
        for (var i = 0; i < actual.Length; i++)
            if (!ReferenceEquals(actual[i], binding.Collections[i].Target)) return false;
        return OwnsBinding(binding);
    }
    private void BindFeature(ConnectedFeatureViewModel feature, FeatureBinding? expected = null)
    {
        if (_disposed || expected is not null && !OwnsBinding(expected)) return;
        if (_bindings.TryGetValue(feature, out var previous))
        {
            var cleanup = new PresentationCleanup(); DetachBinding(previous, cleanup); cleanup.ThrowIfFailed();
            if (_disposed || _bindings.TryGetValue(feature, out var after) && !ReferenceEquals(previous, after)) return;
        }
        var binding = new FeatureBinding(feature); _bindings[feature] = binding; _bindingCustody.Add(binding);
        binding.Current = true;
        try
        {
            var targets = feature.DraftCollections.ToArray();
            if (!OwnsBinding(binding)) return;
            binding.PropertyHandler = (sender, args) => Changed(binding, sender, args);
            binding.PropertyAttached = true; // retain exact removal before original add
            feature.PropertyChanged += binding.PropertyHandler;
            foreach (var target in targets)
            {
                if (!OwnsBinding(binding)) break;
                NotifyCollectionChangedEventHandler handler = (sender, args) => CollectionChanged(binding, target, sender, args);
                binding.Collections.Add((target, handler));
                target.CollectionChanged += handler;
            }
            if (OwnsBinding(binding) && SameCurrentRoster(binding)) return;
        }
        catch (Exception first)
        {
            var cleanup = new PresentationCleanup(first); DetachBinding(binding, cleanup); cleanup.ThrowIfFailed(); throw;
        }
        var retired = new PresentationCleanup(); DetachBinding(binding, retired); retired.ThrowIfFailed();
    }
    private void Changed(FeatureBinding binding, object? sender, PropertyChangedEventArgs args)
    {
        if (!OwnsBinding(binding) || !ReferenceEquals(sender, binding.Feature)) return;
        if (args.PropertyName is null or "" or nameof(ConnectedFeatureViewModel.DraftCollections))
        {
            // A complete all-properties notice also includes this exact feature's collection handover.
            BindFeature(binding.Feature, binding);
            if (!_bindings.TryGetValue(binding.Feature, out var rebound) || !SameCurrentRoster(rebound)) return;
        }
        else if (!SameCurrentRoster(binding)) return; // even before deferred handover notification
        if (_automaticClosed || _disposed || !_session.IsContextReady || _session.IsChangingContext
            || args.PropertyName is "Status" or "IsBusy"
            or nameof(Aquavelle.UI.Features.Community.CommunityViewModel.CanApproveMessage)
            or nameof(ActionReviewViewModel.CanApproveCurrentAction)) return;
        _draftInputRevision = checked(_draftInputRevision + 1);
        if (!_automaticConnectionPaused) QueueSnapshot();
    }
    private void CollectionChanged(FeatureBinding binding, INotifyCollectionChanged target, object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, target) || !SameCurrentRoster(binding)) return;
        if (!_automaticClosed && !_disposed && _session.IsContextReady && !_session.IsChangingContext)
        {
            _draftInputRevision = checked(_draftInputRevision + 1);
            if (!_automaticConnectionPaused) QueueSnapshot();
        }
    }
    private DraftSnapshot? CaptureSnapshot()
    {
        if (_disposed || !_session.IsContextReady || _session.IsChangingContext
            || _session.Account is not { } account || _session.CurrentProfile is not { } profile) return null;
        var gateway = _session.ConfiguredGateway; var context = _session.ContextVersion;
        var inputRevision = _draftInputRevision;
        Dictionary<string, JsonObject> snapshots;
        _snapshotCallbacks++;
        try { snapshots = _features.ToDictionary(pair => pair.Key, pair => pair.Value.CaptureDraft()); }
        finally { _snapshotCallbacks--; }
        if (_disposed || !_session.IsContextReady || _session.IsChangingContext || context != _session.ContextVersion
            || account.AccountId != _session.Account?.AccountId || profile.Id != _session.CurrentProfile?.Id
            || gateway != _session.ConfiguredGateway || inputRevision != _draftInputRevision) return null;
        return new(gateway, account.AccountId, profile.Id, context, ++_requested, inputRevision, snapshots);
    }
    private void QueueSnapshot()
    {
        // Bound one captured pending edit, never recapture an old actor's text after a transition.
        try { _pending = CaptureSnapshot(); }
        catch (Exception)
        {
            if (!_disposed && !_automaticClosed) _session.Message = Aquavelle.UI.Localization.AppText.Get("ui.private.draft.storage.needs.attention.keep.this.editor.open.or");
            return;
        }
        if (_pending is null || _automaticRunning || _automaticClosed) return;
        _automaticRunning = true;
        var invocation = new AutomaticInvocation();
        _automaticTask = ConnectedFeatureViewModel.StartOwned(_automatic, () => OriginalDraftWork(() => SavePendingAsync(invocation)),
            error => ReportAutomaticFailure(invocation, error, terminal: true),
            () =>
            {
                _automaticRunning = false;
                var error = new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.private.draft.storage.needs.attention.keep.this.editor.open.or"));
                ReportAutomaticFailure(invocation, error, terminal: true);
            });
        _automaticObserver = ObserveAutomaticAsync(invocation, _automaticTask);
    }
    private async Task SavePendingAsync(AutomaticInvocation invocation)
    {
        try
        {
            while (_pending is { } snapshot)
            {
                _pending = null;
                AutomaticStoreWriteTask = null;
                var write = new AutomaticWriteInvocation();
                invocation.CurrentWrite = write;
                try
                {
                    var actual = WriteSnapshotAsync(snapshot, _lifetime.Token, automaticWrite: write);
                    write.SnapshotTask = actual;
                    AutomaticSnapshotTask = actual;
                    await actual;
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
                catch (Exception error)
                {
                    ReportAutomaticFailure(invocation, error);
                }
            }
        }
        finally { _automaticRunning = false; }
    }
    private async Task ObserveAutomaticAsync(AutomaticInvocation invocation, Task actual)
    {
        try { await actual; }
        catch (Exception error) { ReportAutomaticFailure(invocation, error, terminal: true); }
    }
    public Task PreserveAsync(CancellationToken ct) => AdmitExplicit(() => PreserveCoreAsync(ct, allowColdKeyStorageAccess: true));
    internal Task PreserveForShutdownAsync(CancellationToken ct) => AdmitExplicit(() => PreserveCoreAsync(ct, allowColdKeyStorageAccess: false));
    private async Task PreserveCoreAsync(CancellationToken ct, bool allowColdKeyStorageAccess)
    {
        if (_disposed || !_session.IsContextReady || _session.IsChangingContext
            || _session.Account is null || _session.CurrentProfile is null) return;
        var snapshot = CaptureSnapshot() ?? throw PreservationRefused();
        await WriteSnapshotAsync(snapshot, ct, requireCurrent: true, allowColdKeyStorageAccess: allowColdKeyStorageAccess);
    }
    private static InvalidOperationException PreservationRefused() => new(Aquavelle.UI.Localization.AppText.Get(
        "ui.private.draft.storage.needs.attention.keep.this.editor.open.or"));
    private void RequireCurrentSnapshot(DraftSnapshot snapshot, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_disposed || !_session.IsContextReady || _session.IsChangingContext
            || snapshot.Context != _session.ContextVersion || snapshot.Revision != _requested || snapshot.InputRevision != _draftInputRevision
            || snapshot.Gateway != _session.ConfiguredGateway || snapshot.Account != _session.Account?.AccountId
            || snapshot.Profile != _session.CurrentProfile?.Id) throw PreservationRefused();
    }
    private async Task WriteSnapshotAsync(DraftSnapshot snapshot, CancellationToken ct, bool requireCurrent = false,
        AutomaticWriteInvocation? automaticWrite = null, bool allowColdKeyStorageAccess = true)
    {
        await _queue.WaitAsync(ct);
        try
        {
            // Journal/purge invalidation also supersedes the pump's captured pending snapshot.
            // Explicit preservation must refuse that skip before the caller clears the editor.
            if (requireCurrent) RequireCurrentSnapshot(snapshot, ct);
            else if (snapshot.Revision != _requested) return;
            foreach (var pair in snapshot.Drafts)
            {
                var actual = allowColdKeyStorageAccess
                    ? _store.WriteAsync(snapshot.Gateway, snapshot.Account, snapshot.Profile, pair.Key, pair.Value, ct)
                    : _store.WriteForShutdownAsync(snapshot.Gateway, snapshot.Account, snapshot.Profile, pair.Key, pair.Value, ct);
                if (automaticWrite is not null)
                { automaticWrite.StoreWriteTask = actual; AutomaticStoreWriteTask = actual; }
                await actual;
                if (requireCurrent) RequireCurrentSnapshot(snapshot, ct);
            }
        }
        finally { _queue.Release(); }
    }
    private Task PersistFeatureAsync(string key, ConnectedFeatureViewModel feature, CancellationToken ct) =>
        AdmitExplicit(() => PersistFeatureCoreAsync(key, feature, ct));
    private async Task PersistFeatureCoreAsync(string key, ConnectedFeatureViewModel feature, CancellationToken ct)
    {
        if (_disposed || !_session.IsContextReady || _session.IsChangingContext
            || _session.Account is not { } account || _session.CurrentProfile is not { } profile)
            throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.sign.in.before.recording.an.action.approval"));
        var gateway = _session.ConfiguredGateway; var context = _session.ContextVersion;
        ++_requested; // Earlier queued editor snapshots cannot overwrite this effect journal.
        await _queue.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (_disposed || !_session.IsContextReady || _session.IsChangingContext || context != _session.ContextVersion)
                throw new OperationCanceledException(ct);
            var snapshot = feature.CaptureDraft();
            if (_disposed || !_session.IsContextReady || _session.IsChangingContext || context != _session.ContextVersion
                || account.AccountId != _session.Account?.AccountId || profile.Id != _session.CurrentProfile?.Id)
                throw new OperationCanceledException(ct);
            await _store.WriteAsync(gateway, account.AccountId, profile.Id, key, snapshot, ct);
        }
        finally { _queue.Release(); }
    }
    private Task RestoreAsync(CancellationToken ct) => AdmitExplicit(() => RestoreCoreAsync(ct));
    private async Task RestoreCoreAsync(CancellationToken ct)
    {
        if (_session.Account is not { } account || _session.CurrentProfile is not { } profile) return;
        var gateway = _session.ConfiguredGateway; var version = _session.ContextVersion;
        foreach (var pair in _features)
        {
            JsonObject? draft = await _store.ReadAsync(gateway, account.AccountId, profile.Id, pair.Key, ct);
            ct.ThrowIfCancellationRequested();
            if (_disposed || version != _session.ContextVersion) return;
            if (draft is not null) pair.Value.RestoreDraft(draft);
        }
    }
    private Task ClearAsync(string gateway, Guid account, CancellationToken ct) => AdmitExplicit(() => ClearCoreAsync(gateway, account, ct));
    private async Task ClearCoreAsync(string gateway, Guid account, CancellationToken ct)
    {
        ++_requested;
        await _queue.WaitAsync(ct);
        try { await _store.ClearAccountAsync(gateway, account, ct); }
        finally { _queue.Release(); }
    }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true; _automaticClosed = true;
        var cleanup = new PresentationCleanup();
        foreach (var binding in _bindingCustody) binding.Current = false;
        cleanup.Attempt(() => _automatic.CloseAdmission()); cleanup.Attempt(() => _explicit.CloseAdmission());
        foreach (var binding in _bindingCustody.ToArray()) DetachBinding(binding, cleanup);
        foreach (var review in _features.Values.OfType<ActionReviewViewModel>()) cleanup.Attempt(() => review.PersistBeforeEffectAsync = null);
        foreach (var assistant in _features.Values.OfType<Aquavelle.UI.Features.Assistant.ConnectedAssistantViewModel>()) cleanup.Attempt(() => assistant.PersistRecoveryAsync = null);
        cleanup.Attempt(_lifetime.Cancel); cleanup.Attempt(_lifetime.Dispose);
        cleanup.Attempt(() => _session.RequireConnectionTransitionAdmission -= RequireOutsideDraftWork);
        cleanup.Attempt(() => _session.ConnectionWorkQuiescing -= PauseAutomaticConnectionWork);
        cleanup.Attempt(() => _session.ConnectionWorkResumed -= ResumeAutomaticConnectionWork);
        cleanup.Attempt(() => _session.PreserveDraftsAsync = null);
        cleanup.Attempt(() => _session.RestoreDraftsAsync = null);
        cleanup.Attempt(() => _session.ClearConnectedDraftsAsync = null);
        cleanup.ThrowIfFailed();
    }
}

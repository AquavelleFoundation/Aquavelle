// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Aquavelle.Presentation.Preferences;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Recovery;

/// <summary>Bounded same-original memory custody, not a conditional store or native cleanup owner.</summary>
internal sealed class AppearanceFormRecoveryStoreBridge(IPresentationPreferenceStore originalStore)
    : IPresentationPreferenceStore, IAppearancePendingSaveCapture, IDisposable
{
    private AppearanceViewModel? _owner;
    private FormRecoverySession<AppearanceRawForm>? _session;
    private FormRecoveryRetentionScope? _retentionScope;
    private FormRecoveryRetentionScope.HistoryUseIdentity? _historyUse;
    private FormRecoverySession<AppearanceRawForm>? _acceptedSession;
    private FormRecoverySession<AppearanceRawForm>.OwnedInputStamp? _acceptedStamp;
    private PresentationPreferences? _acceptedValues;
    private readonly List<SaveInvocation> _saves = new(16);
    private readonly List<FormRecoverySession<AppearanceRawForm>.CaptureAdmission> _capturePrefixes = new(16);
    private bool _closed, _retiring, _disposed;
    internal IPresentationPreferenceStore OriginalStore { get; } = originalStore
        ?? throw new ArgumentNullException(nameof(originalStore));
    internal FormRecoverySession<AppearanceRawForm> Session => _session
        ?? throw new InvalidOperationException("The original appearance editor has not been attached.");
    internal FormRecoveryRetentionScope RetentionScope => _retentionScope
        ?? throw new InvalidOperationException("The original appearance family has not been attached.");
    internal IReadOnlyList<SaveInvocation> Saves => _saves.AsReadOnly();
    internal IReadOnlyList<Task> CoalescedTasks => Array.AsReadOnly(_saves
        .GroupBy(work => work.CoalescerIdentity, ReferenceEqualityComparer.Instance)
        .Select(group => group.First().CoalescerTask).OfType<Task>().ToArray());
    internal Task<PresentationPreferences>? OriginalLoadTask { get; private set; }
    internal PresentationPreferences? OriginalLoadedPreferences { get; private set; }
    internal Exception? OriginalLoadFailure { get; private set; }
    internal Exception? InputFailure { get; private set; }
    internal Exception? FirstInputFailure { get; private set; }
    internal Exception? ClosedSnapshotFailure { get; private set; }

    internal void Attach(AppearanceViewModel originalOwner)
    {
        ArgumentNullException.ThrowIfNull(originalOwner);
        if (_owner is not null || _closed || !originalOwner.IsLoading)
            throw new InvalidOperationException("Attach once, before the original appearance initialization.");
        var raw = Copy(originalOwner);
        var values = Values(raw); // Independent four-value cache allocated before installing the raw root.
        _owner = originalOwner; // Failed/unreceived setup stays with this original owner; never attach a replacement.
        _retentionScope = new(16, 1, originalOwner);
        _historyUse = _retentionScope.CreateHistoryUseIdentity(originalOwner);
        _session = new(originalOwner, raw, originalStore: null, maximumVersion: long.MaxValue,
            retentionPolicy: new(16, 1), retentionScope: _retentionScope,
            sameOriginalFamilyRoot: originalOwner, originalHistoryUseIdentity: _historyUse);
        _acceptedSession = _session;
        if (!_session.TryGetOwnedInputStamp(out var stamp))
            throw new InvalidOperationException("The original appearance input stamp is missing.");
        _acceptedValues = values; _acceptedStamp = stamp;
        originalOwner.PropertyChanged += OnInputChanged;
        originalOwner.InteractiveAdmissionSealed += OnOriginalSeal;
    }
    private static AppearanceRawForm Copy(AppearanceViewModel owner) =>
        new(owner.Appearance, owner.Material, owner.ReduceMotion, owner.ShowCompanion);
    private static PresentationPreferences Values(AppearanceRawForm raw) =>
        new(raw.Appearance, raw.Material, raw.ReduceMotion, raw.ShowCompanion);
    private FormRecoverySession<AppearanceRawForm>.OwnedInputStamp AcceptedInputStamp()
    {
        var stable = Session;
        if (!ReferenceEquals(stable, _acceptedSession) || _acceptedValues is null || _acceptedStamp is not { } accepted
            || !stable.TryGetOwnedInputStamp(out var current) || current.InputVersion != accepted.InputVersion)
            throw new InvalidOperationException("The exact accepted appearance input is unavailable.");
        // Attach installs this one session; this bridge is its only production input accepter.
        // Common capture/Task/history bookkeeping may issue a new stamp with the same raw input
        // version. That version is nonwrapping within this exact session, never cross-session authority.
        _acceptedStamp = current;
        return current;
    }
    private static bool Matches(AppearanceRawForm raw, PresentationPreferences value) =>
        raw.Appearance == value.Appearance && raw.Material == value.Material
        && raw.ReduceMotion == value.ReduceMotion && raw.ShowCompanion == value.ShowCompanion;
    private void CaptureLiveInput(bool required)
    {
        try
        {
            if (_closed) throw new InvalidOperationException("The original appearance input is closed.");
            var next = Copy(_owner ?? throw new InvalidOperationException("The original appearance editor is missing."));
            _ = AcceptedInputStamp();
            if (!Matches(next, _acceptedValues!))
            {
                var values = Values(next); // No allocation or callback after successful acceptance, only assignments.
                var stamp = Session.AcceptOwnedInput(next);
                _acceptedValues = values; _acceptedStamp = stamp;
            }
            InputFailure = null;
        }
        catch (Exception error) { FirstInputFailure ??= error; InputFailure = error; if (required) throw; }
    }
    private void OnInputChanged(object? sender, PropertyChangedEventArgs change)
    {
        if (ReferenceEquals(sender, _owner) && change.PropertyName is nameof(AppearanceViewModel.Appearance)
            or nameof(AppearanceViewModel.Material) or nameof(AppearanceViewModel.ReduceMotion)
            or nameof(AppearanceViewModel.ShowCompanion)) CaptureLiveInput(required: false);
    }
    private void OnOriginalSeal(object? sender, EventArgs args)
    {
        if (_closed || !ReferenceEquals(sender, _owner)) return;
        _closed = true; Session.CloseInput();
        _owner!.PropertyChanged -= OnInputChanged;
        _owner.InteractiveAdmissionSealed -= OnOriginalSeal;
        // Existing admitted full/store/observer returns still bind after the input seal.
    }
    public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default)
    {
        _ = Session;
        if (_closed) throw new InvalidOperationException("The original appearance input is closed.");
        Task<PresentationPreferences> actual;
        try { actual = OriginalStore.LoadAsync(ct); OriginalLoadTask = actual; }
        catch (Exception error) { OriginalLoadFailure ??= error; throw; }
        return ObserveLoadAsync(actual);
    }
    private async Task<PresentationPreferences> ObserveLoadAsync(Task<PresentationPreferences> actual)
    {
        try { var value = await actual; OriginalLoadedPreferences = value; return value; }
        catch (Exception error) { OriginalLoadFailure ??= error; throw; }
    }

    public bool TryCapturePendingAppearanceSave(PresentationPreferences preferences,
        Func<CancellationToken, Task>? originalCoalescerSave, out Func<CancellationToken, Task>? captured)
    {
        captured = null;
        var owner = _owner ?? throw new InvalidOperationException("The original appearance editor is missing.");
        var input = owner.OriginalAppearanceInputIdentity;
        CaptureLiveInput(required: true);
        RetireCompletedSaves();
        if (!ReferenceEquals(owner.OriginalAppearanceInputIdentity, input))
            throw new InvalidOperationException("The original appearance input changed before admission; keep current choices.");
        CaptureLiveInput(required: true);
        var accepted = AcceptedInputStamp();
        if (_acceptedValues!.Appearance != preferences.Appearance || _acceptedValues.Material != preferences.Material
            || _acceptedValues.ReduceMotion != preferences.ReduceMotion || _acceptedValues.ShowCompanion != preferences.ShowCompanion)
            throw new InvalidOperationException("The original appearance request and raw input differ; keep current choices.");
        var first = originalCoalescerSave is null ? null : Find(originalCoalescerSave);
        if (first is not null && !first.OwnsCoalescerObserver)
            throw new InvalidOperationException("The original first coalescer capture is required.");
        if (!Session.TryGetOwnedInputStamp(out var current) || !ReferenceEquals(accepted, current))
            throw new InvalidOperationException("The original appearance input changed before capture.");
        if (!Session.TryAdmitSubmission(out var admission)) return false;
        _capturePrefixes.Add(admission!);
        SaveInvocation? work = null;
        try
        {
            Session.BeginReceiverConstruction(admission!);
            work = new(Session, OriginalStore, owner, preferences, first);
            _saves.Add(work); work.Admission = admission; // Before fallible common capture or closure exposure.
            work.Action = Session.CaptureSubmission(admission!, work);
            _capturePrefixes.Remove(admission!);
            ReadCapturedInputOnce(work);
            work.Facts = Session.PrepareReturnFacts(work.Action, first is null ? 4 : 2);
            Session.RegisterRequiredReturn(work.Facts, 0, OriginalStore, FormRecoveryReturnKind.ActualTask);
            Session.RegisterRequiredReturn(work.Facts, 1, work, FormRecoveryReturnKind.ActualTask);
            if (first is null)
            {
                Session.RegisterRequiredReturn(work.Facts, 2, owner, FormRecoveryReturnKind.ActualTask);
                Session.RegisterRequiredReturn(work.Facts, 3, owner, FormRecoveryReturnKind.ActualTask);
            }
            else if (first.CoalescerTask is { } full) Session.RetainActionTask(work.Action, full);
            var original = work;
            work.Invoke = ct => EnterOriginalSave(original, ct);
            if (first is null)
            {
                // The actual coalescer call follows this prepared first receiver. Its
                // complete child roster is registered before that producer can enter.
                Session.BeginOriginalProducer(work.Facts); work.ProducerEntered = true;
            }
            captured = work.Invoke;
            return true;
        }
        catch (Exception error)
        {
            FirstInputFailure ??= error; InputFailure = error;
            if (work is not null) { work.FirstFailure ??= error; work.OriginalFailure ??= error; }
            if (work?.Action is { }) RecordFailure(work, Session, error);
            else
            {
                try { Session.RecordConstructionFailure(admission!, (object?)work ?? this, error); }
                catch (Exception bookkeeping)
                { if (work is not null) work.BookkeepingFailure ??= bookkeeping; InputFailure = bookkeeping; }
            }
            throw; // Attempted prefix stays charged; false means ONLY real capacity refusal.
        }
    }
    // The successful synchronous reader ends every source-owned raw/snapshot use before the
    // invoke closure or original producer is published. Failed/unreceived reads stay charged;
    // no absence of raw aliases in retained failure or Task graphs is inferred.
    private void ReadCapturedInputOnce(SaveInvocation work)
    {
        if (!ReferenceEquals(work.Session, Session) || !ReferenceEquals(work.Owner, _owner)
            || work.InputReadReturned || work.InputReadKnownFailedReturned || work.InputReadBorrow is not null)
            throw new InvalidOperationException("The original appearance input reader is once-only.");
        if (!Session.TryBorrowCapturedSnapshot(work.Action, work.Owner, work, out var borrow))
            throw new InvalidOperationException("The exact original appearance capture is unavailable.");
        work.InputReadBorrow = borrow; // Actual issued cell retained before the first snapshot getter.
        try
        {
            if (!Matches(borrow.Snapshot.ImmutablePayload.ImmutableRawInput, work.ParsedPreferences))
                throw new InvalidOperationException("The submitted appearance values differ from their original request.");
            // Matches has returned; the retained request contains only independent preference values.
            if (!Session.TryReturnSnapshotBorrow(borrow, work.Owner, work))
                throw new InvalidOperationException("The original appearance input reader remains held.");
            work.InputReadReturned = true; work.InputReadBorrow = null;
        }
        catch (Exception error)
        {
            work.InputReadFailure ??= error; work.FirstFailure ??= error;
            try { Session.RecordSnapshotBorrowFailure(borrow, work, error); }
            catch (Exception bookkeeping) { RecordBookkeeping(work, bookkeeping); }
            throw; // No failed read or uncertain final use is acknowledged or refunded automatically.
        }
    }
    private SaveInvocation Find(Func<CancellationToken, Task> captured) =>
        _saves.FirstOrDefault(work => ReferenceEquals(work.Invoke, captured))
            ?? throw new InvalidOperationException("The exact retained original appearance capture is required.");
    private void RecordFailure(SaveInvocation work, object receiver, Exception error)
    {
        work.FirstFailure ??= error;
        try { Session.RecordActionFailure(work.Action, receiver, error); }
        catch (Exception bookkeeping) { work.BookkeepingFailure ??= bookkeeping; }
    }
    private void RecordBookkeeping(SaveInvocation work, Exception error)
    { work.BookkeepingFailure ??= error; work.FirstFailure ??= error; InputFailure = error; }

    public void RetainOriginalCoalescedTask(Func<CancellationToken, Task> firstSave, Task actual)
    {
        var first = Find(firstSave);
        if (!first.OwnsCoalescerObserver || first.CoalescerTask is not null && !ReferenceEquals(first.CoalescerTask, actual))
            throw new InvalidOperationException("The original appearance coalescer Task cannot change.");
        first.CoalescerTask = actual; // Direct actual before common bookkeeping and borrowed event callbacks.
        foreach (var work in _saves.Where(work => ReferenceEquals(work.CoalescerIdentity, first.CoalescerIdentity)))
        {
            work.CoalescerTask = actual;
            if (work.Action is null) continue;
            try { Session.RetainActionTask(work.Action, actual); }
            catch (Exception error) { RecordBookkeeping(work, error); }
        }
    }
    public void BeginOriginalCoalescedAdmission(Func<CancellationToken, Task> firstSave)
    {
        var first = Find(firstSave);
        try { Session.BeginRequiredReturn(first.Facts!, 3); }
        catch (Exception error) { RecordBookkeeping(first, error); }
    }
    public void RetainOriginalCoalescedAdmission(Func<CancellationToken, Task> firstSave, Task actual)
    {
        var first = Find(firstSave);
        if (first.AdmissionReturnTask is null || ReferenceEquals(first.AdmissionReturnTask, actual))
            foreach (var work in _saves.Where(work => ReferenceEquals(work.CoalescerIdentity, first.CoalescerIdentity)))
                work.AdmissionReturnTask = actual; // Distinct original return; may be a binding-failure envelope.
        // A conflicting second return never overwrites the direct original; the
        // common slot retains its actual conflict and leaves this prefix held.
        try { Session.RetainRequiredTask(first.Facts!, 3, actual); }
        catch (Exception error) { RecordBookkeeping(first, error); }
    }
    public void BeginOriginalCoalescedObservation(Func<CancellationToken, Task> firstSave)
    {
        var first = Find(firstSave);
        try { Session.BeginRequiredReturn(first.Facts!, 2); }
        catch (Exception error) { RecordBookkeeping(first, error); }
    }
    public void RetainOriginalCoalescedObservation(Func<CancellationToken, Task> firstSave, Task actual)
    {
        var first = Find(firstSave);
        if (first.ObserverTask is not null && !ReferenceEquals(first.ObserverTask, actual))
            throw new InvalidOperationException("The original appearance observer Task cannot change.");
        foreach (var work in _saves.Where(work => ReferenceEquals(work.CoalescerIdentity, first.CoalescerIdentity)))
            work.ObserverTask = actual; // Same actually received parent observer, not a declared duplicate child call.
        try { Session.RetainRequiredTask(first.Facts!, 2, actual); }
        catch (Exception error) { RecordBookkeeping(first, error); }
    }
    public void RetainOriginalCoalescedFailure(Func<CancellationToken, Task> firstSave, Exception original)
    {
        var first = Find(firstSave);
        foreach (var work in _saves.Where(work => ReferenceEquals(work.CoalescerIdentity, first.CoalescerIdentity)))
        { work.CoalescerFailure ??= original; work.CoalescerOutcomeFailure = original; RecordFailure(work, first.Owner, original); }
    }
    public void AcknowledgeOriginalSavedPreferences(Func<CancellationToken, Task> captured, PresentationPreferences baseline)
    {
        var work = Find(captured);
        if (!work.OriginalReturnObserved || !ReferenceEquals(work.ParsedPreferences, baseline)
            || !ReferenceEquals(work.Owner.OriginalSavedPreferences, baseline))
            throw new InvalidOperationException("The actual original appearance baseline acknowledgement changed.");
        work.SavedBaselineAcknowledgement = baseline; // Source sets backing before this call and every borrowed notice.
    }
    public void RetainOriginalAppearanceHandledFailure(Func<CancellationToken, Task> captured, Exception actualHandledFailure)
    {
        var work = Find(captured);
        // This reports only the actual original Persist catch, not known failure,
        // no effect, baseline acknowledgement or retirement permission.
        if (!ReferenceEquals(work.FirstFailure, actualHandledFailure)) RecordFailure(work, work.Owner, actualHandledFailure);
        if (ReferenceEquals(work.OriginalFailure, actualHandledFailure) || ReferenceEquals(work.BookkeepingFailure, actualHandledFailure))
            work.ParentHandledFailure = actualHandledFailure;
    }
    public IReadOnlyList<(Task ActualTask, Exception? OriginalHandledFailure)> CaptureOriginalAppearanceStopTasks()
    {
        // Native C16 ownership already retains these exact original return values.
        // The read-only bounded copy invokes no producer, join, retry or retirement.
        var actual = new List<(Task ActualTask, Exception? OriginalHandledFailure)>(_saves.Count * 5);
        foreach (var work in _saves)
        {
            if (work.CoalescerTask is { } full) actual.Add((full, null));
            if (work.AdmissionReturnTask is { } admission) actual.Add((admission, null));
            if (work.ObserverTask is { } observer) actual.Add((observer, null));
            if (work.OriginalStoreTask is { } store) actual.Add((store, work.ParentHandledFailure));
            if (work.BridgeTask is { } bridge) actual.Add((bridge, work.ParentHandledFailure));
        }
        return actual.AsReadOnly();
    }
    public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default)
    {
        if (!TryCapturePendingAppearanceSave(preferences, null, out var captured))
            throw new InvalidOperationException("Earlier appearance work remains held; no new store call was entered.");
        var work = Find(captured!); work.LegacyDirect = true;
        // Direct legacy bridge callers have no coalescer/observer/baseline ACK. Keep
        // that exact prefix held; do not fabricate the missing parent/full facts.
        return captured!(ct);
    }
    private Task EnterOriginalSave(SaveInvocation work, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref work.InvocationEntered, 1) != 0)
        {
            var error = new InvalidOperationException("The original queued appearance save cannot be entered twice.");
            RecordFailure(work, work, error); throw error;
        }
        try
        {
            if (!work.ProducerEntered) { Session.BeginOriginalProducer(work.Facts!); work.ProducerEntered = true; }
            Session.BeginRequiredReturn(work.Facts!, 0);
        }
        catch (Exception error) { RecordFailure(work, Session, error); throw; }
        Task actual;
        try { actual = work.OriginalStore.SaveAsync(work.ParsedPreferences, ct); work.OriginalStoreTask = actual; }
        catch (Exception error) { work.OriginalFailure ??= error; RecordFailure(work, work.OriginalStore, error); throw; }
        try { Session.RetainRequiredTask(work.Facts!, 0, actual); }
        catch (Exception error) { RecordBookkeeping(work, error); }
        try { Session.BeginRequiredReturn(work.Facts!, 1); }
        catch (Exception error) { RecordBookkeeping(work, error); }
        var envelope = ObserveSaveAsync(work, actual); work.BridgeTask = envelope;
        try { Session.RetainRequiredTask(work.Facts!, 1, envelope); }
        catch (Exception error) { RecordBookkeeping(work, error); }
        return envelope;
    }
    private async Task ObserveSaveAsync(SaveInvocation work, Task actual)
    {
        try { await actual; }
        catch (Exception error) { work.OriginalFailure ??= error; RecordFailure(work, work.OriginalStore, error); throw; }
        work.OriginalReturnObserved = true;
        try { Session.ObserveActionReturn(work.Action, null); }
        catch (Exception error) { RecordBookkeeping(work, error); }
        if (work.BookkeepingFailure is { } failure) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private bool CycleClean(SaveInvocation first)
    {
        if (first.LegacyDirect || first.CoalescerFailure is not null || first.CoalescerTask is not { IsCompletedSuccessfully: true } full
            || first.ObserverTask is not { IsCompletedSuccessfully: true } observer
            || first.AdmissionReturnTask is not { IsCompletedSuccessfully: true } admission) return false;
        full.GetAwaiter().GetResult(); admission.GetAwaiter().GetResult(); observer.GetAwaiter().GetResult();
        foreach (var work in _saves.Where(work => ReferenceEquals(work.CoalescerIdentity, first.CoalescerIdentity)))
        {
            if (work.FirstFailure is not null || work.BookkeepingFailure is not null || work.Action is null || work.Facts is null
                || work.OriginalStoreTask is not { IsCompletedSuccessfully: true } store
                || work.BridgeTask is not { IsCompletedSuccessfully: true } bridge || !work.OriginalReturnObserved
                || !work.InputReadReturned || work.InputReadKnownFailedReturned || work.InputReadBorrow is not null
                || !ReferenceEquals(work.SavedBaselineAcknowledgement, work.ParsedPreferences)) return false;
            store.GetAwaiter().GetResult(); bridge.GetAwaiter().GetResult();
        }
        return true;
    }
    private void RetireCompletedSaves()
    {
        if (_closed || _retiring || _owner is null) return;
        _retiring = true;
        try
        {
            // Original capture order is also the actual serial baseline-ACK order.
            // Parent links end explicitly after the whole cycle returned; never reverse
            // that ACK order merely to manufacture a more convenient history entry.
            foreach (var work in _saves.ToArray())
            {
                if (!CycleClean(work) || work.Facts is not { } facts) continue;
                AppearanceViewModel.OriginalAppearanceBorrowRelease? borrowed = null;
                (SaveInvocation Child, SaveInvocation Parent, Func<CancellationToken, Task>? FirstCapture)[] parents = [];
                var parentsCut = false;
                void RestoreUncut()
                {
                    if (work.Action.IsExplicitlyRetired) return;
                    if (parentsCut)
                        foreach (var link in parents)
                        {
                            if (link.Child.Parent is null) link.Child.Parent = link.Parent;
                            if (link.Child.OriginalFirstCapture is null) link.Child.OriginalFirstCapture = link.FirstCapture;
                        }
                    if (borrowed is not null) _owner.RestoreUncutOriginalAppearanceBorrow(borrowed);
                }
                try
                {
                    if (!Session.ObserveRequiredReturn(facts, 0, null) || !Session.ObserveRequiredReturn(facts, 1, null)
                        || work.OwnsCoalescerObserver && (!Session.ObserveRequiredReturn(facts, 2, null) || !Session.ObserveRequiredReturn(facts, 3, null))
                        || !Session.ObserveFullReturn(facts, work.CoalescerTask!)) continue;
                    if (!Session.TryPrepareResolvedRetirement(facts, _owner, FormRecoveryResolution.KnownReturn,
                        work.OriginalStoreTask!, work.SavedBaselineAcknowledgement!, null, Array.Empty<FormRecoveryFailure>(), out var prepared)) continue;
                    work.RetirementPreparation = prepared;
                    parents = _saves.Where(other => ReferenceEquals(other.CoalescerIdentity, work.CoalescerIdentity) && other.Parent is not null)
                        .Select(other => (other, other.Parent!, other.OriginalFirstCapture)).ToArray();
                    work.ParentBorrowPreparation = parents;
                    var originalFirst = work.OwnsCoalescerObserver ? work : work.Parent;
                    var firstCapture = originalFirst?.Invoke ?? work.OriginalFirstCapture;
                    // A later sibling may use the same actual completed source-borrow
                    // receipt. It contains no old delegate/Task and recreates no frame.
                    borrowed = work.SettledCycleBorrow ?? (firstCapture is null ? null
                        : _owner.PrepareOriginalAppearanceBorrowRelease(firstCapture, work.CoalescerTask!, work.ObserverTask!));
                    work.BorrowPreparation = borrowed;
                    if (borrowed is null || !CycleClean(work)
                        || parents.Any(link => !ReferenceEquals(link.Child.Parent, link.Parent))) continue;
                    parentsCut = true;
                    foreach (var link in parents) { link.Child.Parent = null; link.Child.OriginalFirstCapture = null; }
                    if (!_owner.ReleaseOriginalAppearanceBorrow(borrowed)) { RestoreUncut(); continue; }
                    if (!Session.ConfirmOriginalBorrowRelease(prepared!, _owner) || !Session.TryCommitRetirement(prepared!, out var receipt))
                    { RestoreUncut(); continue; }
                    work.RetirementReceipt = receipt;
                    _owner.CompleteOriginalAppearanceBorrowRelease(borrowed);
                    foreach (var sibling in _saves.Where(other => ReferenceEquals(other.CoalescerIdentity, work.CoalescerIdentity)))
                        sibling.SettledCycleBorrow = borrowed;
                    _saves.Remove(work); work.ParentBorrowPreparation = null;
                }
                catch (Exception error) { RestoreUncut(); RecordBookkeeping(work, error); }
            }
        }
        finally { _retiring = false; }
    }

    internal sealed class SaveInvocation
    {
        internal SaveInvocation(FormRecoverySession<AppearanceRawForm> session, IPresentationPreferenceStore originalStore,
            AppearanceViewModel owner, PresentationPreferences preferences, SaveInvocation? first)
        {
            Session = session; OriginalStore = originalStore; Owner = owner; ParsedPreferences = preferences;
            Parent = first; OwnsCoalescerObserver = first is null; CoalescerIdentity = first?.CoalescerIdentity ?? new object();
            CoalescerTask = first?.CoalescerTask; AdmissionReturnTask = first?.AdmissionReturnTask; ObserverTask = first?.ObserverTask;
            CoalescerFailure = first?.CoalescerFailure; CoalescerOutcomeFailure = first?.CoalescerOutcomeFailure;
            OriginalFirstCapture = first?.Invoke;
        }
        internal FormRecoverySession<AppearanceRawForm> Session { get; }
        internal IPresentationPreferenceStore OriginalStore { get; }
        internal AppearanceViewModel Owner { get; }
        internal PresentationPreferences ParsedPreferences { get; }
        internal SaveInvocation? Parent { get; set; }
        internal bool OwnsCoalescerObserver { get; }
        internal object CoalescerIdentity { get; }
        internal Func<CancellationToken, Task>? OriginalFirstCapture { get; set; }
        internal (SaveInvocation Child, SaveInvocation Parent, Func<CancellationToken, Task>? FirstCapture)[]? ParentBorrowPreparation { get; set; }
        internal AppearanceViewModel.OriginalAppearanceBorrowRelease? SettledCycleBorrow { get; set; }
        internal Func<CancellationToken, Task>? Invoke { get; set; }
        internal FormRecoverySession<AppearanceRawForm>.CaptureAdmission? Admission { get; set; }
        internal FormRecoverySession<AppearanceRawForm>.OriginalAction Action { get; set; } = null!;
        internal FormRecoverySession<AppearanceRawForm>.ReturnFacts? Facts { get; set; }
        internal FormRecoverySession<AppearanceRawForm>.RetirementPreparation? RetirementPreparation { get; set; }
        internal FormRecoveryRetirementReceipt? RetirementReceipt { get; set; }
        internal AppearanceViewModel.OriginalAppearanceBorrowRelease? BorrowPreparation { get; set; }
        internal Task? CoalescerTask { get; set; }
        internal Task? ObserverTask { get; set; }
        internal Task? AdmissionReturnTask { get; set; }
        internal Task? OriginalStoreTask { get; set; }
        internal Task? BridgeTask { get; set; }
        internal bool ProducerEntered { get; set; }
        internal int InvocationEntered;
        internal bool LegacyDirect { get; set; }
        internal bool OriginalReturnObserved { get; set; }
        internal FormRecoverySession<AppearanceRawForm>.SnapshotBorrow? InputReadBorrow { get; set; }
        internal bool InputReadReturned { get; set; }
        internal bool InputReadKnownFailedReturned { get; set; }
        internal Exception? InputReadFailure { get; set; }
        internal PresentationPreferences? SavedBaselineAcknowledgement { get; set; }
        internal Exception? OriginalFailure { get; set; }
        internal Exception? ParentHandledFailure { get; set; }
        internal Exception? FirstFailure { get; set; }
        internal Exception? CoalescerFailure { get; set; }
        internal Exception? CoalescerOutcomeFailure { get; set; }
        internal Exception? BookkeepingFailure { get; set; }
    }

    internal bool TryAcknowledgeAppearanceInputReadFailure(SaveInvocation work,
        Exception exactFirstFailure, FormRecoveryFailure[] exactOrderedFailures)
    {
        if (work is null || !ReferenceEquals(work.Session, _session) || !ReferenceEquals(work.Owner, _owner))
            return false;
        return OrderedFailureReaderCustody.TryAcknowledgeFailedBorrow(
            work.Session, work.Owner, work, work.InputReadBorrow,
            work.InputReadReturned, work.InputReadKnownFailedReturned,
            work.InputReadFailure, exactFirstFailure, exactOrderedFailures,
            () => { work.InputReadKnownFailedReturned = true; work.InputReadBorrow = null; });
    }

    internal bool TryRelinquishClosedAppearanceInput(out FormRecoveryClosedSnapshotReceipt? receipt)
    {
        receipt = null;
        return _owner is { } owner && _session is { } session
            && session.TryGetOwnedInputStamp(out var exactCurrent)
            && session.TryRelinquishClosedInput(owner, exactCurrent, out receipt);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_owner is { } owner)
        {
            owner.PropertyChanged -= OnInputChanged;
            owner.InteractiveAdmissionSealed -= OnOriginalSeal;
        }
        if (_session is { } session)
        {
            _closed = true;
            session.CloseInput();
            try { TryRelinquishClosedAppearanceInput(out _); }
            catch (Exception error) { ClosedSnapshotFailure ??= error; }
        }
    }
}

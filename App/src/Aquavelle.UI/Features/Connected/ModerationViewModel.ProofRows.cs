// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using Aquavelle.Platform.Contracts;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Lifetime;

namespace Aquavelle.UI.Features.Connected;

public partial class ModerationViewModel
{
    private readonly ObservablePublication<ObservableCollection<ListingProofReviewChoice>> _proofRows;
    private object? _proofBinding;
    private sealed class ListingProofCollection : ObservableCollection<ListingProofReviewChoice>
    {
        private Action<Action, ListingProofReviewChoice?>? publish;
        internal void Attach(Action<Action, ListingProofReviewChoice?> original) => publish = original;
        internal void Detach() => publish = null;
        private void Mutate(Action original, ListingProofReviewChoice? prospective = null)
        { var current = publish; if (current is null) original(); else current(original, prospective); }
        protected override void InsertItem(int index, ListingProofReviewChoice item)
        { CheckReentrancy(); Mutate(() => base.InsertItem(index, item), item); }
        protected override void RemoveItem(int index)
        { CheckReentrancy(); _ = this[index]; Mutate(() => base.RemoveItem(index)); }
        protected override void SetItem(int index, ListingProofReviewChoice item)
        { CheckReentrancy(); _ = this[index]; Mutate(() => base.SetItem(index, item), item); }
        protected override void MoveItem(int oldIndex, int newIndex)
        { CheckReentrancy(); _ = this[oldIndex]; Mutate(() => base.MoveItem(oldIndex, newIndex)); }
        protected override void ClearItems() { CheckReentrancy(); Mutate(base.ClearItems); }
        internal void ClearOriginalSelectedOwner() => base.ClearItems();
    }
    // The choice holds only this exact member notification loan. Pure retirement drops its VM;
    // later remover custody can still remove the actual delegate without retaining that VM.
    private sealed class ProofMembership(ModerationViewModel original, ListingProofReviewChoice choice)
    {
        private ModerationViewModel? owner = original;
        internal void Retire() => owner = null;
        internal void Changing(ListingProofReviewChoice.AcceptedAttempt attempt)
        {
            if (owner is not { } current || current._proofBinding is null
                || !current.ListingProof.Any(item => ReferenceEquals(item, choice))) return;
            var rows = current.ListingProof; var binding = current._proofBinding;
            var actor = current._reviewActorRevision; var scope = current._reviewScope;
            var token = current.ContextToken; var live = !current.IsDisposed;
            current.AdvanceReviewInput(); var input = current._reviewInputVersion;
            var cohort = current._proofRows.Begin(current);
            var publisher = current.Session.OriginalPresentationPublisher;
            attempt.Receive(() => ReferenceEquals(owner, current) && ReferenceEquals(binding, current._proofBinding)
                && ReferenceEquals(rows, current.ListingProof) && current._proofRows.IsCurrent(current, cohort)
                && input == current._reviewInputVersion && actor == current._reviewActorRevision
                && ReferenceEquals(scope, current._reviewScope) && token == current.ContextToken
                && (!live || !current.IsDisposed)
                && rows.Any(item => ReferenceEquals(item, choice)), publisher);
        }
    }
    private void BindProofRows(ListingProofCollection rows)
    {
        var binding = new object(); _proofBinding = binding;
        try
        {
            rows.Attach((original, prospective) => PublishProofMutation(rows, binding, original, prospective));
            rows.CollectionChanged += OnReviewProofCollectionChanged;
            _proofRows.Begin(this);
        }
        catch { _reviewEpochFailed = true; RetireProofInputs(); throw; }
    }
    private void InstallProofRows(ListingProofCollection rows)
    {
        _readListingProof = rows;
        _proofRows.Retire(this, rows);
        BindProofRows(rows);
    }
    private void RetireProofInputs()
    {
        _proofBinding = null;
        _readListingProof.Detach();
        foreach (var membership in _reviewProofMembers.Values) membership.Retire();
    }
    private void DetachProofRows(ListingProofCollection rows)
    {
        RetireProofInputs();
        var cleanup = new PresentationCleanup();
        cleanup.Attempt(() => rows.CollectionChanged -= OnReviewProofCollectionChanged);
        foreach (var pair in _reviewProofMembers.ToArray())
        {
            pair.Value.Retire();
            cleanup.Attempt(() => pair.Key.OriginalAcceptedChanging -= pair.Value.Changing);
        }
        _reviewProofMembers.Clear();
        cleanup.ThrowIfFailed();
    }
    private void ReceiveProofMembership(ListingProofReviewChoice choice)
    {
        try
        {
            if (_reviewProofMembers.ContainsKey(choice)) return;
            var membership = new ProofMembership(this, choice);
            _reviewProofMembers.Add(choice, membership); // Retain before exact private accessor.
            choice.OriginalAcceptedChanging += membership.Changing;
        }
        catch { _reviewEpochFailed = true; RetireProofInputs(); throw; }
    }
    private void ReleaseAbsentProofMembers()
    {
        if (_proofBinding is null) return;
        try
        {
            foreach (var pair in _reviewProofMembers.Where(pair =>
                !ListingProof.Any(choice => ReferenceEquals(choice, pair.Key))).ToArray())
            {
                pair.Value.Retire();
                pair.Key.OriginalAcceptedChanging -= pair.Value.Changing;
                _reviewProofMembers.Remove(pair.Key);
            }
        }
        catch { _reviewEpochFailed = true; RetireProofInputs(); throw; }
    }
    private void ReconcileProofMembership()
    {
        if (_proofBinding is null) return; // Retired aliases must not reacquire a VM notification loan.
        for (var i = 0; i < ListingProof.Count; i++)
            if (ListingProof[i] is null) throw new NullReferenceException(); // Original post-backing invalid-member error.
        ReleaseAbsentProofMembers();
        foreach (var choice in ListingProof) ReceiveProofMembership(choice); // Reference dictionary deduplicates positions.
    }
    private void RunOriginalProofMutation(Action original)
    {
        try { original(); }
        catch (Exception first)
        {
            // Retain actual body FIRST. A pre-CollectionChanged failure/partial Move may
            // leave a prospective/old member absent; release only those actual loans.
            var failures = new PresentationCleanup(first);
            failures.Attempt(ReleaseAbsentProofMembers);
            failures.ThrowIfFailed();
            throw;
        }
    }
    private void PublishOriginalProofInput(Action original)
    {
        var publisher = Session.OriginalPresentationPublisher;
        if (publisher is null) original(); else publisher(original);
    }
    private void PublishProofMutation(ListingProofCollection rows, object binding, Action original,
        ListingProofReviewChoice? prospective)
    {
        if (!ReferenceEquals(binding, _proofBinding) || !ReferenceEquals(rows, _readListingProof))
        { original(); return; }
        var actor = _reviewActorRevision; var scope = _reviewScope; var token = ContextToken;
        var live = !IsDisposed; var input = _reviewInputVersion;
        var cohort = _proofRows.Begin(this);
        PublishOriginalProofInput(() =>
        {
            if (!ReferenceEquals(binding, _proofBinding) || !ReferenceEquals(rows, ListingProof)
                || !_proofRows.IsCurrent(this, cohort) || input != _reviewInputVersion
                || actor != _reviewActorRevision || !ReferenceEquals(scope, _reviewScope)
                || token != ContextToken || live && IsDisposed)
                throw new InvalidOperationException("Later original proof input superseded this pending roster mutation.");
            // The choice is not current merely because its hook is retained. Its guard
            // checks actual reference membership, including inside the first BCL notice.
            if (prospective is not null) ReceiveProofMembership(prospective);
            RunOriginalProofMutation(original); // Once; no notification/body replay.
        });
    }
    // This one automatic clear is inside SetReviewSelectionCore's already-entered original
    // Main publisher. Do not attempt a second shell BeginChange from that same callback.
    // External collection aliases still enter the five public overrides, even during a notice.
    private void ClearSelectedProofRows()
    {
        _proofRows.Begin(this);
        RunOriginalProofMutation(_readListingProof.ClearOriginalSelectedOwner);
    }
    private void PublishProofPolicy(ListingEligibilityDto? value)
    {
        if (EqualityComparer<ListingEligibilityDto?>.Default.Equals(_listingEligibility, value)) return;
        var previous = _listingEligibility; var input = _reviewInputVersion;
        var actor = _reviewActorRevision; var scope = _reviewScope; var token = ContextToken;
        var live = !IsDisposed;
        bool Current() => input == _reviewInputVersion && ReferenceEquals(previous, _listingEligibility)
            && actor == _reviewActorRevision && ReferenceEquals(scope, _reviewScope) && token == ContextToken
            && (!live || !IsDisposed);
        PublishOriginalProofInput(() =>
        {
            if (!Current()) return;
            OnListingEligibilityChanging(value); input = _reviewInputVersion;
            OnPropertyChanging(nameof(ListingEligibility));
            if (!Current()) return;
            _listingEligibility = value; OnPropertyChanged(nameof(ListingEligibility));
        });
    }
    internal (ObservableCollection<ListingProofReviewChoice> Rows, object? Cohort) CaptureProofRows()
    {
        ReconcileProofMembership();
        if (_proofBinding is null || _reviewEpochFailed)
            throw new InvalidOperationException("The original proof input roster is closed.");
        if (ListingProof.Any(choice => choice.IsAcceptedInputEntered))
            throw new InvalidOperationException("An original proof input is still publishing.");
        var cohort = _proofRows.Capture(this)
            ?? throw new InvalidOperationException("The original proof publication cohort is closed.");
        return (ListingProof, cohort);
    }
    internal bool IsCurrentProofRows(ObservableCollection<ListingProofReviewChoice> rows, object? cohort) =>
        !IsDisposed && !_reviewEpochFailed && _proofBinding is not null
        && ReferenceEquals(rows, ListingProof) && _proofRows.IsCurrent(this, cohort)
        && !rows.Any(choice => choice.IsAcceptedInputEntered);
    internal bool IsCurrentProofRow(ObservableCollection<ListingProofReviewChoice> rows, object? cohort,
        int index, ListingProofReviewChoice choice) => IsCurrentProofRows(rows, cohort)
        && index >= 0 && index < rows.Count && ReferenceEquals(rows[index], choice);
    internal void ToggleOriginalProof(ObservableCollection<ListingProofReviewChoice> rows, object? cohort,
        int index, ListingProofReviewChoice choice)
    {
        if (!IsCurrentProofRow(rows, cohort, index, choice)) return;
        choice.Accepted = !choice.Accepted;
    }
}

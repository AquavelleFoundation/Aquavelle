// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using Aquavelle.Platform.Contracts;

namespace Aquavelle.UI.Features.Content;

public partial class DocumentsViewModel
{
    // Only this product roster overrides BCL mutation. No UI/domain permission is derived
    // from the hook: unbound prepared copies and retired public aliases remain mutable.
    private sealed class TutorialStepCollection : ObservableCollection<TutorialStepDto>
    {
        private Action<Action>? _publishMutation;
        internal TutorialStepCollection() { }
        internal TutorialStepCollection(IEnumerable<TutorialStepDto> rows) : base(rows) { }
        internal void AttachMutationPublisher(Action<Action> publisher)
        {
            if (_publishMutation is not null) throw new InvalidOperationException("The original tutorial roster is already bound.");
            _publishMutation = publisher;
        }
        internal void ClearMutationPublisher() => _publishMutation = null;
        private void Mutate(Action original)
        {
            var publisher = _publishMutation;
            if (publisher is null) original(); else publisher(original);
        }
        protected override void InsertItem(int index, TutorialStepDto item)
        { CheckReentrancy(); Mutate(() => base.InsertItem(index, item)); }
        protected override void RemoveItem(int index)
        { CheckReentrancy(); _ = this[index]; Mutate(() => base.RemoveItem(index)); }
        protected override void SetItem(int index, TutorialStepDto item)
        { CheckReentrancy(); _ = this[index]; Mutate(() => base.SetItem(index, item)); }
        protected override void MoveItem(int oldIndex, int newIndex)
        {
            CheckReentrancy(); _ = this[oldIndex];
            // Do not prevalidate newIndex: BCL preserves an entered remove before a failed insert.
            Mutate(() => base.MoveItem(oldIndex, newIndex));
        }
        protected override void ClearItems()
        { CheckReentrancy(); Mutate(base.ClearItems); }
    }

    private TutorialStepCollection? _tutorialMutationRows;
    private void ClearTutorialMutationPublisher()
    {
        var original = _tutorialMutationRows; _tutorialMutationRows = null;
        original?.ClearMutationPublisher(); // No callback; releases this added owner closure.
    }
    private void PublishOriginalTutorialInput(Action original)
    {
        var publisher = Session.OriginalPresentationPublisher;
        if (publisher is null) original(); else publisher(original);
    }
    private void PublishTutorialMutation(TutorialStepCollection rows, object binding, Action original)
    {
        if (!ReferenceEquals(binding, _editorCollectionBinding) || !ReferenceEquals(rows, _tutorialMutationRows)
            || !ReferenceEquals(rows, EditorValue.TutorialSteps))
        { original(); return; } // An already-detached alias is ordinary original non-UI collection input.
        var input = _inputRevision; var actor = _actorPublicationRevision; var generation = _editorGeneration;
        var identity = _editorValues.ValueIdentity; var stamp = _editorValues.Begin(this);
        PublishOriginalTutorialInput(() =>
        {
            if (!ReferenceEquals(binding, _editorCollectionBinding) || !ReferenceEquals(rows, _tutorialMutationRows)
                || !ReferenceEquals(rows, EditorValue.TutorialSteps) || !_editorValues.IsCurrent(this, stamp)
                || !_editorValues.IsCurrentValue(this, identity) || input != _inputRevision
                || actor != _actorPublicationRevision || generation != _editorGeneration)
                throw new InvalidOperationException("Later original tutorial input superseded the pending collection mutation.");
            original(); // Once; base errors/partial backing and the original single raw notice remain original.
        });
    }

    internal (ObservableCollection<TutorialStepDto> Rows, object? Cohort) CaptureTutorialRows() =>
        (EditorValue.TutorialSteps, _editorValues.Capture(this));
    internal bool IsCurrentTutorialRows(ObservableCollection<TutorialStepDto> rows, object? cohort) =>
        !IsDisposed && _editorValues.IsCurrent(this, cohort) && ReferenceEquals(rows, EditorValue.TutorialSteps);
    internal bool IsCurrentTutorialRow(ObservableCollection<TutorialStepDto> rows, object? cohort,
        int index, TutorialStepDto row) => IsCurrentTutorialRows(rows, cohort)
        && index >= 0 && index < rows.Count && ReferenceEquals(rows[index], row);
}

// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using Aquavelle.Platform.Contracts;
using CommunityToolkit.Mvvm.Input;

namespace Aquavelle.UI.Features.Content;

public partial class DocumentsViewModel
{
    private static EditorPresentation PrepareLegacyStepRemoval(EditorPresentation entry, TutorialStepDto step)
    {
        if (entry.TutorialSteps.Count == 0) return entry;
        var rows = new TutorialStepCollection(entry.TutorialSteps);
        rows.Remove(step); // Preserve the legacy first record-value match, including an equal nonmember selection.
        for (var index = 0; index < rows.Count; index++) rows[index] = rows[index] with { Order = index + 1 };
        return entry with { TutorialSteps = rows }; // Legacy selection is retained literally, including a removed row.
    }
    private int TutorialStepIndex(TutorialStepDto? step)
    {
        if (IsDisposed || IsBusy || !IsEditing || !IsShowcase || step is null) return -1;
        var rows = TutorialSteps;
        for (var index = 0; index < rows.Count; index++)
            if (ReferenceEquals(rows[index], step)) return index;
        return -1;
    }
    private bool CanMoveSelectedStepEarlier(TutorialStepDto? step) => TutorialStepIndex(step ?? SelectedStep) > 0;
    private bool CanMoveSelectedStepLater(TutorialStepDto? step)
    {
        var index = TutorialStepIndex(step ?? SelectedStep);
        return index >= 0 && index < TutorialSteps.Count - 1;
    }
    private bool CanRemoveTutorialStep(TutorialStepDto? step) => TutorialStepIndex(step) >= 0;
    [RelayCommand(CanExecute = nameof(CanMoveSelectedStepEarlier))]
    private void MoveSelectedStepEarlier(TutorialStepDto? step) => ChangeTutorialSteps(step ?? SelectedStep, -1, false);
    [RelayCommand(CanExecute = nameof(CanMoveSelectedStepLater))]
    private void MoveSelectedStepLater(TutorialStepDto? step) => ChangeTutorialSteps(step ?? SelectedStep, 1, false);
    [RelayCommand(CanExecute = nameof(CanRemoveTutorialStep))]
    private void RemoveTutorialStep(TutorialStepDto? step) => ChangeTutorialSteps(step, 0, true);

    private void NotifyTutorialStepCommands()
    {
        if (IsDisposed || _editorValues is null) return;
        var identity = _editorValues.ValueIdentity; var input = _inputRevision; var publication = CapturePublication();
        foreach (var command in new IRelayCommand[] { MoveSelectedStepEarlierCommand, MoveSelectedStepLaterCommand, RemoveTutorialStepCommand })
        {
            if (!IsCurrentPublication(publication) || !_editorValues.IsCurrentValue(this, identity) || input != _inputRevision) return;
            command.NotifyCanExecuteChanged();
        }
    }
    private void ChangeTutorialSteps(TutorialStepDto? step, int direction, bool remove)
    {
        var index = TutorialStepIndex(step);
        if (index < 0 || !remove && (index + direction < 0 || index + direction >= TutorialSteps.Count)) return;
        PublishRawRowEdit(entry =>
        {
            // The clicked row is an exact member of this original root, not an equal DTO from another list.
            var ordered = entry.TutorialSteps.ToList();
            if (!ReferenceEquals(ordered[index], step)) return entry;
            if (remove) ordered.RemoveAt(index);
            else (ordered[index], ordered[index + direction]) = (ordered[index + direction], ordered[index]);
            var selected = remove && ReferenceEquals(entry.SelectedStep, step) ? null : entry.SelectedStep;
            var rows = new TutorialStepCollection();
            for (var position = 0; position < ordered.Count; position++)
            {
                var original = ordered[position];
                var next = original.Order == position + 1 ? original : original with { Order = position + 1 };
                rows.Add(next);
                if (ReferenceEquals(entry.SelectedStep, original)) selected = next;
            }
            return entry with { TutorialSteps = rows, SelectedStep = selected };
        }, [nameof(DraftCollections), nameof(TutorialSteps), nameof(SelectedStep)]);
    }
}

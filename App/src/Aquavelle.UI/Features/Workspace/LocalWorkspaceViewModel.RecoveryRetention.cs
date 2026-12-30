// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Features.Workspace;

public partial class LocalWorkspaceViewModel
{
    // Both producers share the same session's sixteen charged attempts, not sixteen each.
    private readonly List<LocalSaveOperation> _saveCustody = new(16);
    private readonly List<SavedCreateCheck> _checkCustody = new(16);
    private readonly HashSet<SavedCreateCheck> _knownFailedCheckReads = new(ReferenceEqualityComparer.Instance);
    private object? _workspaceResetBorrow;
    private bool _retiringWorkspaceSubmissions;
    private object _workspaceFeedbackInput = new();
    internal Exception? ClosedSnapshotFailure { get; private set; }

    private bool PublishWorkspaceCapacityFeedback()
    {
        var raw = CurrentInputStamp();
        var state = ReadResetState(); var feedback = _workspaceFeedbackInput; var message = Message;
        var save = LastSaveOperation; var check = LastSavedCreateCheck;
        var requested = _requestedCreate; var selection = SelectedSavedCreate;
        var lists = _resetLists.ValueIdentity; var reset = _workspaceResetBorrow;
        var capture = FormCaptureFailure; var bookkeeping = FormBookkeepingFailure;
        bool Current() => CanReserveWorkspaceBusy() && ResetStateMatches(state)
            && RawInputStillCurrent(FormRecovery, raw)
            && ReferenceEquals(_workspaceFeedbackInput, feedback) && Message == message
            && ReferenceEquals(LastSaveOperation, save) && ReferenceEquals(LastSavedCreateCheck, check)
            && ReferenceEquals(_requestedCreate, requested) && ReferenceEquals(SelectedSavedCreate, selection)
            && ReferenceEquals(_resetLists.ValueIdentity, lists) && ReferenceEquals(_workspaceResetBorrow, reset)
            && ReferenceEquals(FormCaptureFailure, capture) && ReferenceEquals(FormBookkeepingFailure, bookkeeping);
        var next = AppText.Get("ui.local.workspace.custody.full");
        if (!Current()) return false;
        if (Message == next) return true;
        // Preserve this Message owner's generated Changing/Changed hook order and no-op rule.
        OnMessageChanging(next); feedback = _workspaceFeedbackInput;
        OnPropertyChanging(nameof(Message));
        if (!Current()) return false;
#pragma warning disable MVVMTK0034
        _message = next;
#pragma warning restore MVVMTK0034
        OnMessageChanged(next); feedback = _workspaceFeedbackInput; message = next;
        if (!Current()) return false;
        OnPropertyChanged(nameof(Message));
        return Current();
    }

    private LocalSaveOperation? CaptureBoundedWorkspaceSave(bool entry, out bool capacityRefused)
    {
        capacityRefused = false;
        var inputStamp = CurrentInputStamp();
        FormRecoverySession<LocalWorkspaceRawForm>.CaptureAdmission? admission;
        try
        {
            if (!FormRecovery.TryAdmitSubmission(out admission)) { capacityRefused = true; return null; }
        }
        catch (Exception error)
        { FirstFormCaptureFailure ??= error; FormCaptureFailure = error; return null; }
        LocalSaveOperation? operation = null;
        try
        {
            FormRecovery.BeginReceiverConstruction(admission!);
            operation = new(service, FormRecovery, inputStamp, entry, _projectContext, _entryContext);
            _saveCustody.Add(operation); // Retain the constructed prefix before fallible common capture.
            operation.CaptureAdmission = admission;
            operation.Frame = FormRecovery.CaptureSubmission(admission!, operation);
            ReadWorkspaceSaveInputOnce(operation);
            operation.RequiredReturns = FormRecovery.PrepareReturnFacts(operation.Frame, 3);
            FormRecovery.RegisterRequiredReturn(operation.RequiredReturns, 0, operation, FormRecoveryReturnKind.ActualTask);
            FormRecovery.RegisterRequiredReturn(operation.RequiredReturns, 1, operation, FormRecoveryReturnKind.ActualTask);
            FormRecovery.RegisterRequiredReturn(operation.RequiredReturns, 2, operation.OriginalService, FormRecoveryReturnKind.ActualTask);
            return operation;
        }
        catch (Exception error)
        {
            FirstFormCaptureFailure ??= error; FormCaptureFailure = error;
            if (operation?.Frame is { }) RecordSaveFailure(operation, this, error);
            else
            {
                if (operation is not null) { operation.FirstFailureReceiver ??= FormRecovery; operation.FirstFailure ??= error; }
                try { FormRecovery.RecordConstructionFailure(admission!, (object?)operation ?? this, error); }
                catch (Exception bookkeeping)
                {
                    if (operation is not null) RecordBookkeepingFailure(operation, bookkeeping);
                    else
                    {
                        FormBookkeepingFailure ??= bookkeeping;
                        try { RecordOperationFailure(bookkeeping); }
                        catch (Exception diagnostic) { FormBookkeepingDiagnosticFailure ??= diagnostic; }
                    }
                }
            }
            return null;
        }
    }

    private SavedCreateCheck? CaptureBoundedSavedCreateCheck(LocalSaveOperation save,
        FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp input,
        Func<bool> originalContext, out bool capacityRefused)
    {
        capacityRefused = false;
        FormRecoverySession<LocalWorkspaceRawForm>.CaptureAdmission? admission;
        try
        {
            if (!FormRecovery.TryAdmitSubmission(out admission)) { capacityRefused = true; return null; }
        }
        catch (Exception error)
        { FirstFormCaptureFailure ??= error; FormCaptureFailure = error; return null; }
        SavedCreateCheck? check = null;
        try
        {
            FormRecovery.BeginReceiverConstruction(admission!);
            check = new(save, FormRecovery, input, originalContext, _resetLists.Value, SelectedSavedCreate);
            _checkCustody.Add(check);
            check.CaptureAdmission = admission;
            check.Frame = FormRecovery.CaptureSubmission(admission!, check);
            ReadSavedCreateInputOnce(check);
            check.RequiredReturns = FormRecovery.PrepareReturnFacts(check.Frame, 2);
            FormRecovery.RegisterRequiredReturn(check.RequiredReturns, 0, check, FormRecoveryReturnKind.ActualTask);
            FormRecovery.RegisterRequiredReturn(check.RequiredReturns, 1, service, FormRecoveryReturnKind.ActualTask);
            return check;
        }
        catch (Exception error)
        {
            FirstFormCaptureFailure ??= error; FormCaptureFailure = error;
            if (check?.Frame is { }) RecordCheckFailure(check, this, error);
            else
            {
                if (check is not null) check.FirstFailure ??= error;
                try { FormRecovery.RecordConstructionFailure(admission!, (object?)check ?? this, error); }
                catch (Exception bookkeeping)
                { if (check is not null) check.BookkeepingFailure ??= bookkeeping; FormBookkeepingFailure ??= bookkeeping; }
            }
            return null;
        }
    }

    // Each original parent receives and returns its own captured child synchronously.
    // Only root-free values reach later validator/Busy/Action/Task.Run/row publication code.
    private void ReadWorkspaceSaveInputOnce(LocalSaveOperation save)
    {
        if (!ReferenceEquals(save.OriginalRecovery, FormRecovery) || save.InputReadReturned
            || save.InputReadKnownFailedReturned || save.InputReadBorrow is not null)
            throw new InvalidOperationException("The original workspace save reader is once-only.");
        if (!FormRecovery.TryBorrowCapturedSnapshot(save.Frame, this, save, out var borrow))
            throw new InvalidOperationException("The exact original workspace capture is unavailable.");
        save.InputReadBorrow = borrow;
        try
        {
            var values = CopyWorkspaceValues(borrow.Snapshot, save.ExpectedInputStamp);
            save.SubmittedValues = values;
            if (!FormRecovery.TryReturnSnapshotBorrow(borrow, this, save))
                throw new InvalidOperationException("The original workspace save reader remains held.");
            save.InputReadReturned = true; save.InputReadBorrow = null;
            save.ExpectedCurrentProjectId = values.CurrentProjectId;
            save.ExpectedEditingProjectId = values.EditingProjectId;
            save.ExpectedEditingEntryId = values.EditingEntryId;
        }
        catch (Exception error)
        {
            save.InputReadFailure ??= error;
            if (save.FirstFailure is null) { save.FirstFailureReceiver = save; save.FirstFailure = error; }
            try { FormRecovery.RecordSnapshotBorrowFailure(borrow, save, error); }
            catch (Exception bookkeeping) { RecordBookkeepingFailure(save, bookkeeping); }
            throw;
        }
    }
    private void ReadSavedCreateInputOnce(SavedCreateCheck check)
    {
        if (!ReferenceEquals(check.OriginalRecovery, FormRecovery) || check.InputReadReturned
            || IsSavedCreateInputReadKnownFailedReturned(check) || check.InputReadBorrow is not null)
            throw new InvalidOperationException("The original saved-item reader is once-only.");
        if (!FormRecovery.TryBorrowCapturedSnapshot(check.Frame, this, check, out var borrow))
            throw new InvalidOperationException("The exact original saved-item capture is unavailable.");
        check.InputReadBorrow = borrow;
        try
        {
            check.InputValues = CopyWorkspaceValues(borrow.Snapshot, check.InputStamp);
            if (!FormRecovery.TryReturnSnapshotBorrow(borrow, this, check))
                throw new InvalidOperationException("The original saved-item reader remains held.");
            check.InputReadReturned = true; check.InputReadBorrow = null;
        }
        catch (Exception error)
        {
            check.InputReadFailure ??= error; check.FirstFailure ??= error;
            try { FormRecovery.RecordSnapshotBorrowFailure(borrow, check, error); }
            catch (Exception bookkeeping) { check.BookkeepingFailure ??= bookkeeping; FormBookkeepingFailure ??= bookkeeping; }
            throw;
        }
    }
    private static LocalWorkspaceSaveValues CopyWorkspaceValues(FormRecoverySnapshot<LocalWorkspaceRawForm> snapshot,
        FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp input)
    {
        if (snapshot.InputVersion != input.InputVersion)
            throw new InvalidOperationException("The original admitted workspace raw changed before capture.");
        var raw = snapshot.ImmutablePayload.ImmutableRawInput;
        return new(raw.CurrentProjectId, raw.EditingProjectId, raw.EditingEntryId,
            raw.ProjectTitle, raw.ProjectDescription, raw.EntryTitle, raw.EntryBody, raw.EntryKind, raw.IsCompleted);
    }

    private static bool SaveTaskReturned(Task actual, LocalSaveOperation save, object returned)
    {
        if (!actual.IsCompletedSuccessfully) return false;
        return save.IsEntry
            ? actual is Task<WorkspaceEntryDto> entry && ReferenceEquals(entry.GetAwaiter().GetResult(), returned)
            : actual is Task<LocalProjectDto> project && ReferenceEquals(project.GetAwaiter().GetResult(), returned);
    }
    private static bool ReadTaskReturned(Task actual, SavedCreateCheck check, object returned)
    {
        if (!actual.IsCompletedSuccessfully) return false;
        return check.OriginalSave.IsEntry
            ? actual is Task<IReadOnlyList<WorkspaceEntryDto>> entries && ReferenceEquals(entries.GetAwaiter().GetResult(), returned)
            : actual is Task<IReadOnlyList<LocalProjectDto>> projects && ReferenceEquals(projects.GetAwaiter().GetResult(), returned);
    }
    private static bool JoinedPostSaveRead(LocalSaveOperation save)
    {
        if (!save.PostSaveReadEntered)
            return save.PostSaveReadTask is null && save.PostSaveReadWorkerTask is null && save.OriginalPostSaveReadTask is null
                && save.ActualPostSaveRows is null && !save.PostSaveReadSkipped;
        if (save.PostSaveReadTask is not { IsCompletedSuccessfully: true } full || save.ActualPostSaveRows is not { } rows) return false;
        full.GetAwaiter().GetResult(); // Join only the actual already-terminal original method Task.
        if (save.PostSaveReadSkipped)
            return save.PostSaveReadWorkerTask is null && save.OriginalPostSaveReadTask is null;
        return save.PostSaveReadWorkerTask is { IsCompletedSuccessfully: true } worker
            && save.OriginalPostSaveReadTask is { IsCompletedSuccessfully: true } original
            && ReferenceEquals(worker.GetAwaiter().GetResult(), rows) && ReferenceEquals(original.GetAwaiter().GetResult(), rows);
    }
    private bool WorkspaceRetirementUnborrowed() => !_disposed && !_stopping && !IsBusy
        && _workspaceBusyOwner is null && _workspaceResetBorrow is null && _deleteOperationOwner is null && _deleteBusyOwner is null;
    private bool SaveHasDependentCheckOrAttempt(LocalSaveOperation save) =>
        _checkCustody.Any(check => ReferenceEquals(check.OriginalSave, save))
        || _saveCustody.Any(other => ReferenceEquals(other.PriorUnresolvedCreate, save));

    private void RetireCompletedWorkspaceSubmissions()
    {
        if (_retiringWorkspaceSubmissions || !WorkspaceRetirementUnborrowed()) return;
        _retiringWorkspaceSubmissions = true;
        try
        {
            for (var index = 0; index < _saveCustody.Count; index++)
            {
                var save = _saveCustody[index];
                if (save.FirstFailure is not null || save.BookkeepingFailure is not null || save.OpeningCleanupFailure is not null
                    || !save.InputReadReturned || save.InputReadKnownFailedReturned || save.InputReadBorrow is not null
                    || save.RequiredReturns is not { } facts || !save.ReturnObserved || save.ActualReturnedValue is not { } returned
                    || save.SavedBaselineAcknowledgement is not { } acknowledgement || !ReferenceEquals(acknowledgement, returned)
                    || save.ActualFullTask is not { IsCompletedSuccessfully: true } full || save.ActionTask is not { IsCompletedSuccessfully: true } action
                    || save.ActualServiceTask is not { IsCompletedSuccessfully: true } worker
                    || save.OriginalServiceTask is not { IsCompletedSuccessfully: true } original || SaveHasDependentCheckOrAttempt(save)) continue;
                var clearedLatest = false; var clearedProject = false; var clearedEntry = false; var clearedRequested = false;
                void RestoreUncutLinks()
                {
                    if (save.Frame.IsExplicitlyRetired) return;
                    if (clearedLatest && LastSaveOperation is null) LastSaveOperation = save;
                    if (clearedProject && _projectCreate is null) _projectCreate = save;
                    if (clearedEntry && _entryCreate is null) _entryCreate = save;
                    if (clearedRequested && _requestedCreate is null) _requestedCreate = save;
                }
                try
                {
                    full.GetAwaiter().GetResult(); action.GetAwaiter().GetResult();
                    if (!SaveTaskReturned(worker, save, returned) || !SaveTaskReturned(original, save, returned) || !JoinedPostSaveRead(save)) continue;
                    if (!FormRecovery.ObserveRequiredReturn(facts, 0, null) || !FormRecovery.ObserveRequiredReturn(facts, 1, returned)
                        || !FormRecovery.ObserveRequiredReturn(facts, 2, returned) || !FormRecovery.ObserveFullReturn(facts, full)) continue;
                    if (!FormRecovery.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn, returned,
                        acknowledgement, null, Array.Empty<FormRecoveryFailure>(), out var prepared)) continue;
                    save.RetirementPreparation = prepared;
                    if (!WorkspaceRetirementUnborrowed() || SaveHasDependentCheckOrAttempt(save)) continue;
                    // Only exact clean links are released; unknown/create reconciliation links remain held.
                    if (ReferenceEquals(LastSaveOperation, save)) { LastSaveOperation = null; clearedLatest = true; }
                    if (ReferenceEquals(_projectCreate, save)) { _projectCreate = null; clearedProject = true; }
                    if (ReferenceEquals(_entryCreate, save)) { _entryCreate = null; clearedEntry = true; }
                    if (ReferenceEquals(_requestedCreate, save)) { _requestedCreate = null; clearedRequested = true; }
                    if (!FormRecovery.ConfirmOriginalBorrowRelease(prepared!, this) || !FormRecovery.TryCommitRetirement(prepared!, out var receipt))
                    { RestoreUncutLinks(); continue; }
                    save.RetirementReceipt = receipt;
                    _saveCustody.RemoveAt(index--);
                }
                catch (Exception error) { RestoreUncutLinks(); RecordBookkeepingFailure(save, error); }
            }
            for (var index = 0; index < _checkCustody.Count; index++)
            {
                var check = _checkCustody[index];
                // Current immutable view, synchronous Reset, and a later save's explicit choice
                // remain actual borrows even if the old check's currentness marker was retired.
                if (ReferenceEquals(SavedCreateItems.Check, check) || _saveCustody.Any(save => ReferenceEquals(save.ExplicitCreateCheck, check))
                    || check.FirstFailure is not null || check.BookkeepingFailure is not null
                    || !check.InputReadReturned || IsSavedCreateInputReadKnownFailedReturned(check)
                    || check.InputReadBorrow is not null || check.RequiredReturns is not { } facts
                    || !check.ReadReturned || !check.Published || check.ActualReturnedRows is not { } returned
                    || check.PublishedAcknowledgement is not SavedCreateView acknowledgement || !ReferenceEquals(acknowledgement.Check, check)
                    || check.ActualFullTask is not { IsCompletedSuccessfully: true } full
                    || check.WorkerTask is not { IsCompletedSuccessfully: true } worker || check.OriginalReadTask is not { IsCompletedSuccessfully: true } original) continue;
                var clearedLatest = false;
                void RestoreUncutLatest()
                { if (clearedLatest && LastSavedCreateCheck is null && !check.Frame.IsExplicitlyRetired) LastSavedCreateCheck = check; }
                try
                {
                    full.GetAwaiter().GetResult();
                    if (!ReadTaskReturned(worker, check, returned) || !ReadTaskReturned(original, check, returned)) continue;
                    if (!FormRecovery.ObserveRequiredReturn(facts, 0, returned) || !FormRecovery.ObserveRequiredReturn(facts, 1, returned)
                        || !FormRecovery.ObserveFullReturn(facts, full)) continue;
                    if (!FormRecovery.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn, returned,
                        acknowledgement, null, Array.Empty<FormRecoveryFailure>(), out var prepared)) continue;
                    check.RetirementPreparation = prepared;
                    if (!WorkspaceRetirementUnborrowed() || ReferenceEquals(SavedCreateItems.Check, check)
                        || _saveCustody.Any(save => ReferenceEquals(save.ExplicitCreateCheck, check))) continue;
                    if (ReferenceEquals(LastSavedCreateCheck, check)) { LastSavedCreateCheck = null; clearedLatest = true; }
                    if (!FormRecovery.ConfirmOriginalBorrowRelease(prepared!, this) || !FormRecovery.TryCommitRetirement(prepared!, out var receipt))
                    { RestoreUncutLatest(); continue; }
                    check.RetirementReceipt = receipt;
                    _checkCustody.RemoveAt(index--);
                }
                catch (Exception error) { RestoreUncutLatest(); check.BookkeepingFailure ??= error; RecordCheckFailure(check, this, error); }
            }
        }
        finally { _retiringWorkspaceSubmissions = false; }
    }

    internal bool IsSavedCreateInputReadKnownFailedReturned(SavedCreateCheck? check) =>
        check is not null && _knownFailedCheckReads.Contains(check);

    internal bool TryAcknowledgeWorkspaceSaveInputReadFailure(LocalSaveOperation save,
        Exception exactFirstFailure, FormRecoveryFailure[] exactOrderedFailures)
    {
        if (save is null) return false;
        return OrderedFailureReaderCustody.TryAcknowledgeFailedBorrow(
            save.OriginalRecovery, this, save, save.InputReadBorrow,
            save.InputReadReturned, save.InputReadKnownFailedReturned,
            save.InputReadFailure, exactFirstFailure, exactOrderedFailures,
            () => { save.InputReadKnownFailedReturned = true; save.InputReadBorrow = null; });
    }

    internal bool TryAcknowledgeSavedCreateInputReadFailure(SavedCreateCheck check,
        Exception exactFirstFailure, FormRecoveryFailure[] exactOrderedFailures)
    {
        if (check is null) return false;
        return OrderedFailureReaderCustody.TryAcknowledgeFailedBorrow(
            check.OriginalRecovery, this, check, check.InputReadBorrow,
            check.InputReadReturned, IsSavedCreateInputReadKnownFailedReturned(check),
            check.InputReadFailure, exactFirstFailure, exactOrderedFailures,
            () => { _knownFailedCheckReads.Add(check); check.InputReadBorrow = null; });
    }

    internal bool TryRelinquishClosedWorkspaceInput(out FormRecoveryClosedSnapshotReceipt? receipt)
    {
        receipt = null;
        return FormRecovery.TryGetOwnedInputStamp(out var exactCurrent)
            && FormRecovery.TryRelinquishClosedInput(this, exactCurrent, out receipt);
    }
}

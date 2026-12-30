// SPDX-License-Identifier: MPL-2.0
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;
using Aquavelle.UI.Recovery;

namespace Aquavelle.UI.Features.Profile;

public partial class LocalProfileViewModel
{
    // The same original Save owner retains at most the session's sixteen charged attempts.
    // This includes displaced uncertain operations; LastSaveOperation is only the latest UI link.
    private readonly List<ProfileSaveOperation> _saveCustody = new(16);
    internal Exception? ClosedSnapshotFailure { get; private set; }

    // Only the newly owned capacity notice consumes this identity. Actual unequal feedback
    // writes retire it before their generated Changing callbacks; manual commits retire it too.
    private object _profileFeedbackInput = new();
    private bool PublishProfileCapacityFeedback()
    {
        if (!FormRecovery.TryGetOwnedInputStamp(out var raw)) return false;
        var feedback = _profileFeedbackInput; var baseline = _savedBaselineIdentity;
        var saving = _savingOwner; var discard = _profileDiscardBorrow;
        var captureFailure = FormCaptureFailure; var bookkeepingFailure = FormBookkeepingFailure;
        var name = DisplayName; var currency = PreferredCurrency; var expectedMessage = SaveMessage;
        bool Current() => !_disposed && !_stopping && !IsSaving
            && FormRecovery.TryGetOwnedInputStamp(out var current) && ReferenceEquals(current, raw)
            && ReferenceEquals(_profileFeedbackInput, feedback) && ReferenceEquals(_savedBaselineIdentity, baseline)
            && ReferenceEquals(_savingOwner, saving) && ReferenceEquals(_profileDiscardBorrow, discard)
            && ReferenceEquals(FormCaptureFailure, captureFailure) && ReferenceEquals(FormBookkeepingFailure, bookkeepingFailure)
            && DisplayName == name && PreferredCurrency == currency && SaveMessage == expectedMessage;
        var value = Aquavelle.UI.Localization.AppText.Get("ui.local.profile.save.custody.full");
        if (!Current()) return false;
        if (SaveMessage == value) return true; // Preserve actual same-value notice suppression.
        OnPropertyChanging(nameof(SaveMessage));
        if (!Current()) return false;
#pragma warning disable MVVMTK0034
        _saveMessage = value;
#pragma warning restore MVVMTK0034
        OnSaveMessageChanged(value); // Existing pure partial hook precedes Changed, as in the generated setter.
        feedback = _profileFeedbackInput; expectedMessage = value;
        if (!Current()) return false;
        OnPropertyChanged(nameof(SaveMessage));
        return Current(); // A later callback wins; no additional feedback/input write follows it.
    }

    private ProfileSaveOperation? CaptureBoundedProfileSave(out bool capacityRefused)
    {
        capacityRefused = false; // Presentation only; this is no predecessor outcome or retirement authority.
        FormRecoverySession<LocalProfileRawForm>.CaptureAdmission? admission;
        FormRecoverySession<LocalProfileRawForm>.OwnedInputStamp? capturedInput;
        try
        {
            if (!FormRecovery.TryGetOwnedInputStamp(out capturedInput))
                throw new InvalidOperationException("The original local profile input stamp is unavailable.");
            if (!FormRecovery.TryAdmitSubmission(out admission)) { capacityRefused = true; return null; }
        }
        catch (Exception error)
        { FirstFormCaptureFailure ??= error; FormCaptureFailure = error; return null; }

        ProfileSaveOperation? operation = null;
        try
        {
            // No borrowed callback between this ticket and the actual receiver constructor.
            // CaptureSubmission uses the ticket's raw capture, retaining newer editable raw input.
            FormRecovery.BeginReceiverConstruction(admission!);
            operation = new ProfileSaveOperation(_profiles, FormRecovery, capturedInput!);
            _saveCustody.Add(operation); // Caller retains the constructed receiver BEFORE fallible common capture.
            operation.CaptureAdmission = admission; // Exact attempted ticket remains owned even if capture/reporting fails.
            operation.Frame = FormRecovery.CaptureSubmission(admission!, operation);
            LastSaveOperation = operation;
            ReadProfileInputOnce(operation);
            operation.RequiredReturns = FormRecovery.PrepareReturnFacts(operation.Frame, 2);
            FormRecovery.RegisterRequiredReturn(operation.RequiredReturns, 0, operation, FormRecoveryReturnKind.ActualTask);
            FormRecovery.RegisterRequiredReturn(operation.RequiredReturns, 1, operation.OriginalService, FormRecoveryReturnKind.ActualTask);
            return operation;
        }
        catch (Exception error)
        {
            FirstFormCaptureFailure ??= error; FormCaptureFailure = error;
            if (operation?.Frame is { }) RecordSaveFailure(operation, this, error);
            else
            {
                // Keep the exact constructed prefix/error locally before fallible common reporting.
                // No returned frame/Task is invented and the attempted ticket is never reused.
                if (operation is not null)
                { operation.FirstFailureReceiver ??= FormRecovery; operation.FirstFailure ??= error; }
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

    // A normal synchronous reader ends raw/snapshot use before any original producer or
    // Task.Run closure is exposed. Failed/unreceived reads retain their actual charged cell.
    private void ReadProfileInputOnce(ProfileSaveOperation operation)
    {
        if (!ReferenceEquals(operation.OriginalRecovery, FormRecovery) || operation.InputReadReturned
            || operation.InputReadKnownFailedReturned || operation.InputReadBorrow is not null)
            throw new InvalidOperationException("The original local profile reader is once-only.");
        if (!FormRecovery.TryBorrowCapturedSnapshot(operation.Frame, this, operation, out var borrow))
            throw new InvalidOperationException("The exact original local profile capture is unavailable.");
        operation.InputReadBorrow = borrow; // Received cell before any fallible snapshot/raw getter.
        try
        {
            operation.SubmittedValues = CopyProfileValues(borrow.Snapshot, operation.ExpectedInputStamp);
            if (!FormRecovery.TryReturnSnapshotBorrow(borrow, this, operation))
                throw new InvalidOperationException("The original local profile reader remains held.");
            operation.InputReadReturned = true; operation.InputReadBorrow = null;
        }
        catch (Exception error)
        {
            operation.InputReadFailure ??= error;
            if (operation.FirstFailure is null)
            { operation.FirstFailureReceiver = operation; operation.FirstFailure = error; }
            try { FormRecovery.RecordSnapshotBorrowFailure(borrow, operation, error); }
            catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
            throw; // No failed final use, original failure ACK or capacity return is invented.
        }
    }
    private static LocalProfileSaveValues CopyProfileValues(FormRecoverySnapshot<LocalProfileRawForm> snapshot,
        FormRecoverySession<LocalProfileRawForm>.OwnedInputStamp expected)
    {
        if (snapshot.InputVersion != expected.InputVersion)
            throw new InvalidOperationException("The admitted original local profile raw changed before capture.");
        var raw = snapshot.ImmutablePayload.ImmutableRawInput;
        return new(raw.DisplayName, raw.PreferredCurrency); // Immutable string/enum only, no snapshot/history/session back-reference.
    }

    private void RetireCompletedProfileSaves()
    {
        // Discard retains its exact Save reference across borrowed notifications. A nested Save
        // may proceed, but cannot cut that borrow. Unknown predecessors remain in this owner list.
        if (_profileDiscardBorrow is not null) return;
        for (var index = 0; index < _saveCustody.Count; index++)
        {
            var operation = _saveCustody[index];
            if (ReferenceEquals(_savingOwner, operation) || operation.FirstFailure is not null ||
                operation.BookkeepingFailure is not null || operation.OpeningCleanupFailure is not null ||
                !operation.InputReadReturned || operation.InputReadKnownFailedReturned || operation.InputReadBorrow is not null ||
                operation.RequiredReturns is not { } facts || !operation.ReturnObserved ||
                operation.ActualReturnedValue is not { } returned ||
                operation.SavedBaselineAcknowledgement is not { } acknowledgement ||
                operation.ActualFullTask is not { IsCompletedSuccessfully: true } full ||
                operation.ActualServiceTask is not { IsCompletedSuccessfully: true } worker ||
                operation.OriginalServiceTask is not { IsCompletedSuccessfully: true } original) continue;
            var clearedLatest = false;
            void RestoreUncutLatest()
            {
                if (clearedLatest && LastSaveOperation is null && !operation.Frame.IsExplicitlyRetired)
                { LastSaveOperation = operation; clearedLatest = false; }
            }
            try
            {
                // These are actual joins of the three already-terminal original Tasks. No pending
                // Task is synchronously blocked, and no observer/TCS is supplied as a full Task.
                full.GetAwaiter().GetResult();
                if (!ReferenceEquals(worker.GetAwaiter().GetResult(), returned) ||
                    !ReferenceEquals(original.GetAwaiter().GetResult(), returned)) continue;
                if (!FormRecovery.ObserveRequiredReturn(facts, 0, returned) ||
                    !FormRecovery.ObserveRequiredReturn(facts, 1, returned) ||
                    !FormRecovery.ObserveFullReturn(facts, full)) continue;
                // The real service returned its saved profile and this host accepted that exact
                // saved baseline before UI notices. SavingReleased alone is not this acknowledgement.
                if (!FormRecovery.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn,
                    returned, acknowledgement, null, Array.Empty<FormRecoveryFailure>(), out var preparation)) continue;
                operation.RetirementPreparation = preparation; // Retain before releasing product links.
                if (_profileDiscardBorrow is not null || ReferenceEquals(_savingOwner, operation)) continue;
                var wasLatest = ReferenceEquals(LastSaveOperation, operation);
                if (wasLatest) { LastSaveOperation = null; clearedLatest = true; }
                if (!FormRecovery.ConfirmOriginalBorrowRelease(preparation!, this) ||
                    !FormRecovery.TryCommitRetirement(preparation!, out var receipt))
                {
                    RestoreUncutLatest();
                    continue;
                }
                operation.RetirementReceipt = receipt; // Rootless identity/ordinal only.
                _saveCustody.RemoveAt(index--);
            }
            catch (Exception bookkeeping)
            {
                RestoreUncutLatest(); // Preserve the original link before borrowed diagnostics when the cut did not happen.
                RecordBookkeepingFailure(operation, bookkeeping);
            }
        }
    }

    internal bool TryAcknowledgeProfileInputReadFailure(ProfileSaveOperation operation,
        Exception exactFirstFailure, FormRecoveryFailure[] exactOrderedFailures)
    {
        if (operation is null) return false;
        return OrderedFailureReaderCustody.TryAcknowledgeFailedBorrow(
            operation.OriginalRecovery, this, operation, operation.InputReadBorrow,
            operation.InputReadReturned, operation.InputReadKnownFailedReturned,
            operation.InputReadFailure, exactFirstFailure, exactOrderedFailures,
            () => { operation.InputReadKnownFailedReturned = true; operation.InputReadBorrow = null; });
    }

    internal bool TryRelinquishClosedProfileInput(out FormRecoveryClosedSnapshotReceipt? receipt)
    {
        receipt = null;
        return FormRecovery.TryGetOwnedInputStamp(out var exactCurrent)
            && FormRecovery.TryRelinquishClosedInput(this, exactCurrent, out receipt);
    }
}

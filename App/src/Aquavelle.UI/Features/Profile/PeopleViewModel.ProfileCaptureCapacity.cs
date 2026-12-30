// SPDX-License-Identifier: MPL-2.0
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Features.Profile;

public partial class PeopleViewModel
{
    private static readonly FormRecoveryRetentionPolicy ProfileSaveRetention = new(16, 1);
    // One original People profile-save family, independent of fresh private editor/session epochs.
    private readonly FormRecoveryRetentionScope _profileSaveRetentionScope;
    internal FormRecoveryRetentionScope ProfileSaveRetentionScope => _profileSaveRetentionScope;
    private ProfileCapturePrefix? _profileCaptureHead, _profileAdmissionFailure;
    internal ProfileCapturePrefix? ProfileCaptureHead => _profileCaptureHead;
    internal ProfileCapturePrefix? ProfileAdmissionFailure => _profileAdmissionFailure;

    // Actual Product call prefix; it retains facts and grants no quota, acknowledgement or retirement.
    internal sealed class ProfileCapturePrefix(FormRecoverySession<ConnectedProfileRawForm> recovery,
        FormRecoverySession<ConnectedProfileRawForm>.OwnedInputStamp inputStamp, ProfileDraftValues values, ProfileCapturePrefix? previous)
    {
        internal FormRecoverySession<ConnectedProfileRawForm> Recovery { get; } = recovery;
        internal FormRecoverySession<ConnectedProfileRawForm>.OwnedInputStamp InputStamp { get; } = inputStamp;
        internal ProfileDraftValues Values { get; } = values;
        internal ProfileCapturePrefix? Previous { get; set; } = previous;
        internal FormRecoverySession<ConnectedProfileRawForm>.CaptureAdmission? Admission;
        internal ProfileSaveWork? Work;
        internal Exception? FirstFailure, BookkeepingFailure;
    }

    private ProfileSaveWork? CaptureProfileSave(FormRecoverySession<ConnectedProfileRawForm> recovery,
        ProfileDraftValues values, Func<FormRecoverySession<ConnectedProfileRawForm>.OwnedInputStamp, ProfileSaveWork> construct,
        FeaturePublication publication, Func<bool> current)
    {
        if (RefuseProfileSaveAdmissionFailure(publication, current)) return null;
        if (!ReferenceEquals(_profileAcceptedSession, recovery) || !ReferenceEquals(_profileAcceptedValues, values)
            || _profileAcceptedStamp is not { } acceptedInput || !recovery.TryGetOwnedInputStamp(out var input)
            || acceptedInput.InputVersion != input.InputVersion)
            throw new InvalidOperationException("The original People accepted values are unavailable.");
        var prefix = new ProfileCapturePrefix(recovery, input, values, _profileCaptureHead);
        _profileCaptureHead = prefix; // Root-free attempted values/stamp/session FIRST, before common admission.
        bool accepted;
        try
        {
            accepted = recovery.TryAdmitSubmission(out var admitted);
            prefix.Admission = admitted; // Actual returned ticket before construction/capture/list/report.
        }
        catch (Exception error)
        {
            prefix.FirstFailure = error; _profileAdmissionFailure = prefix;
            ProfileCaptureFailure = error;
            throw; // Only the initial real admission failure follows its original outward path.
        }
        if (!accepted)
        {
            _profileCaptureHead = prefix.Previous; // Pure refusal returned no ticket/charge.
            PublishProfileSaveCaptureFeedback(recovery, publication, current, AppText.Get("ui.form.custody.full"));
            return null;
        }
        var admission = prefix.Admission!;
        try
        {
            recovery.BeginReceiverConstruction(admission);
            prefix.Work = construct(prefix.InputStamp); // Returned receiver FIRST, before common capture or original list.
            prefix.Work.Action = recovery.CaptureSubmission(admission, prefix.Work);
            ReadProfileInputOnce(prefix);
            prefix.Work.PatchReturns = recovery.PrepareReturnFacts(prefix.Work.Action, 1);
            // PATCH is absent only on a source-owned local refusal; every real Send still marks entry first.
            recovery.RegisterOptionalReturn(prefix.Work.PatchReturns, 0, prefix.Work.Client, FormRecoveryReturnKind.ActualTask);
            _profileSaves.Add(prefix.Work);
            return prefix.Work;
        }
        catch (Exception error)
        {
            prefix.FirstFailure = error; ProfileCaptureFailure = error;
            var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(error);
            if (prefix.Work is { Action: { } } work)
                failures.Attempt(() =>
                {
                    try { work.Fail(this, error); }
                    catch (Exception bookkeeping) { prefix.BookkeepingFailure ??= bookkeeping; throw; }
                });
            else if (admission.ReceiverConstructionAttempted)
                failures.Attempt(() =>
                {
                    try { recovery.RecordConstructionFailure(admission, (object?)prefix.Work ?? prefix, error); }
                    catch (Exception bookkeeping) { prefix.BookkeepingFailure ??= bookkeeping; throw; }
                });
            failures.ThrowIfFailed();
            throw;
        }
    }

    private void ReadProfileInputOnce(ProfileCapturePrefix prefix)
    {
        var work = prefix.Work!;
        if (!ReferenceEquals(work.Recovery, prefix.Recovery) || !ReferenceEquals(work.Recovery, _profileRecovery)
            || work.InputReadReturned || work.InputReadBorrow is not null || !ReferenceEquals(work.InputStamp, prefix.InputStamp)
            || !ReferenceEquals(work.Values, prefix.Values))
            throw new InvalidOperationException("The original People captured reader is once-only.");
        if (!work.Recovery.TryBorrowCapturedSnapshot(work.Action, this, work, out var borrow))
            throw new InvalidOperationException("The original People capture was not received.");
        work.InputReadBorrow = borrow; // Before first snapshot/raw getter.
        try
        {
            CheckAdmittedProfileValues(borrow.Snapshot, work.InputStamp, prefix.Values);
            if (!work.Recovery.TryReturnSnapshotBorrow(borrow, this, work))
                throw new InvalidOperationException("The original People reader remains held.");
            work.InputReadReturned = true; work.InputReadBorrow = null;
        }
        catch (Exception error)
        {
            work.InputReadFailure ??= error;
            try { work.InputReadFailureReportingFailure = work.Fail(work, error); }
            catch (Exception bookkeeping) { work.InputReadFailureReportingFailure = bookkeeping; }
            prefix.BookkeepingFailure ??= work.InputReadFailureReportingFailure;
            try { work.Recovery.RecordSnapshotBorrowFailure(borrow, work, error); }
            catch (Exception bookkeeping)
            {
                work.InputReadBorrowFailure ??= bookkeeping; prefix.BookkeepingFailure ??= bookkeeping;
                work.InputReadBorrowReportingFailure = work.HoldRetirementFailure(bookkeeping);
            }
            throw;
        }
    }
    private static void CheckAdmittedProfileValues(FormRecoverySnapshot<ConnectedProfileRawForm> snapshot,
        FormRecoverySession<ConnectedProfileRawForm>.OwnedInputStamp input, ProfileDraftValues accepted)
    {
        if (snapshot.InputVersion != input.InputVersion || CopyProfileValues(snapshot.ImmutablePayload.ImmutableRawInput) != accepted)
            throw new InvalidOperationException("The original People captured values differ from its accepted prefix.");
    }

    private bool RefuseProfileSaveAdmissionFailure(FeaturePublication publication, Func<bool> current)
    {
        if (_profileAdmissionFailure is not { } held) return false;
        ProfileCaptureFailure ??= held.FirstFailure; // Preserve a distinct current raw-copy error.
        PublishProfileSaveCaptureFeedback(_profileRecovery, publication, current, AppText.Get("ui.form.custody.held"));
        return true; // Same retained prefix, no repeated throw, new prefix or admission probe.
    }

    private void PublishProfileSaveCaptureFeedback(FormRecoverySession<ConnectedProfileRawForm>? recovery,
        FeaturePublication publication, Func<bool> current, string notice)
    {
        var feedback = CaptureRead(nameof(Status), nameof(IsBusy));
        var snapshot = recovery is not null && recovery.TryGetOwnedInputStamp(out var captured) ? captured : null;
        var editor = _profileEditor; var input = _profileInput;
        bool Current() => feedback.Current && current() && !IsDisposed && !_profileInputClosed && !IsBusy && !_profileSaveAdmitted
            && ReferenceEquals(recovery, _profileRecovery) && (recovery is null || snapshot is not null
                && recovery.TryGetOwnedInputStamp(out var stillCurrent) && ReferenceEquals(snapshot, stillCurrent))
            && ReferenceEquals(editor, _profileEditor) && ReferenceEquals(input, _profileInput);
        if (!Current()) return;
        TryPublishStatus(publication, notice, Current, () => feedback.NotifyBackingChanging(nameof(Status)));
    }

    internal bool TryAcknowledgeProfileInputReadFailure(ProfileSaveWork work,
        Exception exactFirstFailure, FormRecoveryFailure[] exactOrderedFailures)
    {
        if (work is null) return false;
        return OrderedFailureReaderCustody.TryAcknowledgeFailedBorrow(
            work.Recovery, this, work, work.InputReadBorrow,
            work.InputReadReturned, work.InputReadKnownFailedReturned,
            work.InputReadFailure, exactFirstFailure, exactOrderedFailures,
            () => { work.InputReadKnownFailedReturned = true; work.InputReadBorrow = null; });
    }

    internal bool TryRelinquishClosedProfileInput(out FormRecoveryClosedSnapshotReceipt? receipt)
    {
        receipt = null;
        return _profileRecovery is { } recovery
            && recovery.TryGetOwnedInputStamp(out var exactCurrent)
            && recovery.TryRelinquishClosedInput(this, exactCurrent, out receipt);
    }
}

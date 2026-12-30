// SPDX-License-Identifier: MPL-2.0
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Features.Projects;

public partial class CloudProjectsViewModel
{
    private static readonly FormRecoveryRetentionPolicy ProjectRetention = new(16, 1);
    // One original feature family survives every editor/privacy epoch. Settlement and reset do not refund it.
    private readonly FormRecoveryRetentionScope _projectRetentionScope;
    internal FormRecoveryRetentionScope ProjectRetentionScope => _projectRetentionScope;
    private ProjectCapturePrefix? _projectCaptureHead, _projectAdmissionFailure;
    internal ProjectCapturePrefix? ProjectCaptureHead => _projectCaptureHead;
    internal ProjectCapturePrefix? ProjectAdmissionFailure => _projectAdmissionFailure;

    // This is the actual Product call prefix, including a constructor that never returned.
    // It owns no quota and makes no retirement decision; the public common scope owns the charge.
    internal sealed class ProjectCapturePrefix(FormRecoverySession<ConnectedProjectRawForm> recovery,
        FormRecoverySession<ConnectedProjectRawForm>.OwnedInputStamp inputStamp, ProjectDraftValues values, ProjectCapturePrefix? previous)
    {
        internal FormRecoverySession<ConnectedProjectRawForm> Recovery { get; } = recovery;
        internal FormRecoverySession<ConnectedProjectRawForm>.OwnedInputStamp InputStamp { get; } = inputStamp;
        internal ProjectDraftValues Values { get; } = values;
        internal ProjectCapturePrefix? Previous { get; set; } = previous;
        internal FormRecoverySession<ConnectedProjectRawForm>.CaptureAdmission? Admission;
        internal ProjectSubmission? Work;
        internal Exception? FirstFailure, BookkeepingFailure;
    }

    private ProjectSubmission? CaptureProjectSubmission(FormRecoverySession<ConnectedProjectRawForm> recovery,
        ProjectDraftValues values, Func<FormRecoverySession<ConnectedProjectRawForm>.OwnedInputStamp, ProjectSubmission> construct,
        FeaturePublication publication, Func<bool> current)
    {
        if (RefuseProjectAdmissionFailure(publication, current)) return null;
        if (!ReferenceEquals(_projectAcceptedSession, recovery) || !ReferenceEquals(_projectAcceptedValues, values)
            || _projectAcceptedStamp is not { } acceptedInput || !recovery.TryGetOwnedInputStamp(out var input)
            || acceptedInput.InputVersion != input.InputVersion)
            throw new InvalidOperationException("The original connected project accepted values are unavailable.");
        var prefix = new ProjectCapturePrefix(recovery, input, values, _projectCaptureHead);
        _projectCaptureHead = prefix; // Independent values/stamp/session BEFORE a possibly throwing TryAdmit.
        bool accepted;
        try
        {
            accepted = recovery.TryAdmitSubmission(out var admitted);
            prefix.Admission = admitted; // Exact returned ticket FIRST, before construction or collectors.
        }
        catch (Exception error)
        {
            prefix.FirstFailure = error;
            _projectAdmissionFailure = prefix; // No returned ticket: keep ONE actual failed-admission prefix across epochs.
            CaptureFailure = error;
            throw;
        }
        if (!accepted)
        {
            _projectCaptureHead = prefix.Previous; // Pure common refusal returned no ticket or charge.
            PublishProjectCaptureFeedback(recovery, publication, current, AppText.Get("ui.form.custody.full"));
            return null;
        }
        var admission = prefix.Admission!;
        try
        {
            recovery.BeginReceiverConstruction(admission);
            prefix.Work = construct(prefix.InputStamp); // Exact returned work FIRST, before capture/read/lists.
            prefix.Work.Action = recovery.CaptureSubmission(admission, prefix.Work);
            ReadProjectInputOnce(prefix);
            if (prefix.Work.Kind == SaveKind.Project)
            {
                prefix.Work.CleanProjectReturns = recovery.PrepareReturnFacts(prefix.Work.Action, 1);
                recovery.RegisterRequiredReturn(prefix.Work.CleanProjectReturns, 0, prefix.Work.OriginalClient, FormRecoveryReturnKind.ActualTask);
            }
            if (prefix.Work.Kind is SaveKind.Open or SaveKind.Media) _transfers.Add(prefix.Work);
            else _submissions.Add(prefix.Work);
            return prefix.Work;
        }
        catch (Exception error)
        {
            prefix.FirstFailure = error; CaptureFailure = error; // Raw A stays rooted even if reporting itself fails.
            var failures = new PresentationCleanup(error);
            if (prefix.Work is { Action: { } } work)
                failures.Attempt(() =>
                {
                    try { work.RecordFailure(this, error); }
                    catch (Exception bookkeeping) { prefix.BookkeepingFailure ??= bookkeeping; throw; }
                });
            else if (admission.ReceiverConstructionAttempted)
                failures.Attempt(() =>
                {
                    try { recovery.RecordConstructionFailure(admission, (object?)prefix.Work ?? prefix, error); }
                    catch (Exception bookkeeping) { prefix.BookkeepingFailure ??= bookkeeping; throw; }
                });
            // No success/fault/cancel/reset path returns this original charge.
            failures.ThrowIfFailed();
            throw;
        }
    }

    private void ReadProjectInputOnce(ProjectCapturePrefix prefix)
    {
        var work = prefix.Work!;
        if (!ReferenceEquals(work.Recovery, prefix.Recovery) || !ReferenceEquals(work.Recovery, _recovery)
            || work.InputReadReturned || work.InputReadBorrow is not null || !ReferenceEquals(work.InputStamp, prefix.InputStamp)
            || !ReferenceEquals(work.Values, prefix.Values))
            throw new InvalidOperationException("The original connected project reader is once-only.");
        if (!work.Recovery.TryBorrowCapturedSnapshot(work.Action, this, work, out var borrow))
            throw new InvalidOperationException("The original connected project capture was not received.");
        work.InputReadBorrow = borrow; // Actual child FIRST, before every snapshot/raw getter.
        try
        {
            CheckAdmittedProjectValues(borrow.Snapshot, work.InputStamp, prefix.Values);
            if (!work.Recovery.TryReturnSnapshotBorrow(borrow, this, work))
                throw new InvalidOperationException("The original connected project reader remains held.");
            work.InputReadReturned = true; work.InputReadBorrow = null;
        }
        catch (Exception error)
        {
            work.InputReadFailure ??= error;
            try { work.InputReadFailureReportingFailure = work.RecordFailure(work, error); }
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
    private static void CheckAdmittedProjectValues(FormRecoverySnapshot<ConnectedProjectRawForm> snapshot,
        FormRecoverySession<ConnectedProjectRawForm>.OwnedInputStamp input, ProjectDraftValues accepted)
    {
        var observed = snapshot.ImmutablePayload.ImmutableRawInput.ObservationTime;
        if (snapshot.InputVersion != input.InputVersion || CopyProjectValues(snapshot.ImmutablePayload.ImmutableRawInput) != accepted
            || observed?.Ticks != accepted.ObservationTime?.Ticks || observed?.Offset != accepted.ObservationTime?.Offset)
            throw new InvalidOperationException("The original connected project captured values differ from its prefix.");
    }

    private bool RefuseProjectAdmissionFailure(FeaturePublication publication, Func<bool> current)
    {
        if (_projectAdmissionFailure is not { } held) return false;
        CaptureFailure ??= held.FirstFailure;
        PublishProjectCaptureFeedback(_recovery, publication, current, AppText.Get("ui.form.custody.held"));
        return true; // Same actual failed prefix: no rethrow, replacement prefix or admission probe.
    }

    private void PublishProjectCaptureFeedback(FormRecoverySession<ConnectedProjectRawForm>? recovery,
        FeaturePublication publication, Func<bool> current, string notice)
    {
        var feedback = CaptureRead(nameof(Status), nameof(IsBusy));
        var snapshot = recovery is not null && recovery.TryGetOwnedInputStamp(out var capturedCurrent) ? capturedCurrent : null;
        var editor = _editorFrame; var taskEditor = _taskFrame;
        var projectInput = _projectInput; var taskInput = _taskInput; var observationInput = _observationInput;
        bool Current() => feedback.Current && current() && !IsDisposed && !_formInputClosed && !IsBusy && !_saveAdmitted
            && ReferenceEquals(recovery, _recovery)
            && (recovery is null ? snapshot is null : recovery.TryGetOwnedInputStamp(out var activeCurrent) && ReferenceEquals(snapshot, activeCurrent))
            && ReferenceEquals(editor, _editorFrame) && ReferenceEquals(taskEditor, _taskFrame)
            && ReferenceEquals(projectInput, _projectInput) && ReferenceEquals(taskInput, _taskInput)
            && ReferenceEquals(observationInput, _observationInput);
        if (!Current()) return;
        TryPublishStatus(publication, notice, Current,
            () => feedback.NotifyBackingChanging(nameof(Status)));
    }

    internal bool TryAcknowledgeProjectInputReadFailure(ProjectSubmission work,
        Exception exactFirstFailure, FormRecoveryFailure[] exactOrderedFailures)
    {
        if (work is null) return false;
        return OrderedFailureReaderCustody.TryAcknowledgeFailedBorrow(
            work.Recovery, this, work, work.InputReadBorrow,
            work.InputReadReturned, work.InputReadKnownFailedReturned,
            work.InputReadFailure, exactFirstFailure, exactOrderedFailures,
            () => { work.InputReadKnownFailedReturned = true; work.InputReadBorrow = null; });
    }

    internal bool TryRelinquishClosedProjectInput(out FormRecoveryClosedSnapshotReceipt? receipt)
    {
        receipt = null;
        return _recovery is { } recovery
            && recovery.TryGetOwnedInputStamp(out var exactCurrent)
            && recovery.TryRelinquishClosedInput(this, exactCurrent, out receipt);
    }
}

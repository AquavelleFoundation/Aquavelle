// SPDX-License-Identifier: MPL-2.0
using System.Runtime.ExceptionServices;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Localization;

public partial class LanguageViewModel
{
    // One existing form session owns C16/H1. These are actual Product references,
    // including attempted prefixes, not a second admission or recovery engine.
    private readonly List<LanguageSaveOperation> _languageSaveCustody = new(16);
    private readonly List<FormRecoverySession<LanguageRawForm>.CaptureAdmission> _languageCapturePrefixes = new(16);
    private readonly List<InitialLocaleEditor> _initialLanguageBorrows = new();
    private object? _languageDiscardBorrow;
    private bool _retiringLanguageSaves;

    private LanguageSaveOperation? CaptureBoundedLanguageSave(out bool capacityRefused)
    {
        capacityRefused = false;
        // Preserve the existing invalid-raw command fault: no empty submitted form
        // or service call is invented. Its attempted constructor prefix stays charged.
        var rawAccepted = CaptureRawInput();
        var rawFailure = rawAccepted ? null : FormCaptureFailure;
        FormRecoverySession<LanguageRawForm>.CaptureAdmission? admission;
        try
        {
            if (!FormRecovery.TryAdmitSubmission(out admission)) { capacityRefused = true; return null; }
            _languageCapturePrefixes.Add(admission!);
        }
        catch (Exception error)
        { FirstFormCaptureFailure ??= error; FormCaptureFailure = error; return null; }
        LanguageSaveOperation? operation = null;
        try
        {
            FormRecovery.BeginReceiverConstruction(admission!);
            operation = new(this, LastFormSave);
            _languageSaveCustody.Add(operation); // Actual partial receiver before fallible common capture.
            operation.CaptureAdmission = admission;
            if (rawFailure is not null) ExceptionDispatchInfo.Capture(rawFailure).Throw();
            operation.Frame = FormRecovery.CaptureSubmission(admission!, operation);
            _languageCapturePrefixes.Remove(admission!); // The captured frame now owns that exact prefix.
            ReadLanguageInputOnce(operation);
            operation.RequiredReturns = FormRecovery.PrepareReturnFacts(operation.Frame, 2);
            // The actual service exists now. The not-yet-created receipt is NOT a receiver.
            FormRecovery.RegisterRequiredReturn(operation.RequiredReturns, 0, operation.OriginalService, FormRecoveryReturnKind.ActualTask);
            FormRecovery.RegisterRequiredReturn(operation.RequiredReturns, 1, operation.OriginalService, FormRecoveryReturnKind.ActualTask);
            return operation;
        }
        catch (Exception error)
        {
            FirstFormCaptureFailure ??= error; FormCaptureFailure = error;
            if (operation is not null)
            {
                operation.CaptureFailure = error;
                operation.FirstFailureReceiver ??= FormRecovery; operation.FirstFailure ??= error;
            }
            if (operation?.Frame is { }) RecordFormFailure(operation, FormRecovery, error);
            else
            {
                try { FormRecovery.RecordConstructionFailure(admission!, (object?)operation ?? this, error); }
                catch (Exception bookkeeping)
                {
                    if (operation is not null) RecordBookkeepingFailure(operation, bookkeeping);
                    else
                    {
                        FormBookkeepingFailure ??= bookkeeping;
                        try { RecordOperationFailure(bookkeeping); }
                        catch (Exception diagnostic) { FormDiagnosticFailure ??= diagnostic; }
                    }
                }
            }
            // If the real receiver exists, retain its SAME original error-unwind Task.
            // SaveCore checks CaptureFailure before receipt/service/producer entry.
            return operation;
        }
    }

    // Successful synchronous projection ends actual raw/snapshot reads and returns the
    // exact captured child before the existing entered barrier or original producer runs.
    // Failed/unreceived borrows remain charged on their original operation.
    private void ReadLanguageInputOnce(LanguageSaveOperation original)
    {
        if (!ReferenceEquals(original.OriginalOwner, this) || !ReferenceEquals(original.OriginalRecovery, FormRecovery)
            || original.InputReadReturned || original.InputReadKnownFailedReturned || original.InputReadBorrow is not null)
            throw new InvalidOperationException("The original language reader is once-only.");
        if (!FormRecovery.TryBorrowCapturedSnapshot(original.Frame!, this, original, out var borrow))
            throw new InvalidOperationException("The exact original language capture is unavailable.");
        original.InputReadBorrow = borrow; // Received before any fallible snapshot/raw getter.
        try
        {
            original.SubmittedValues = CopyLanguageValues(borrow.Snapshot);
            if (!FormRecovery.TryReturnSnapshotBorrow(borrow, this, original))
                throw new InvalidOperationException("The original language reader remains held.");
            original.InputReadReturned = true; original.InputReadBorrow = null;
        }
        catch (Exception error)
        {
            original.InputReadFailure ??= error;
            if (original.FirstFailure is null)
            { original.FirstFailureReceiver = original; original.FirstFailure = error; }
            try { FormRecovery.RecordSnapshotBorrowFailure(borrow, original, error); }
            catch (Exception bookkeeping) { RecordBookkeepingFailure(original, bookkeeping); }
            throw;
        }
    }
    private static LanguageSaveValues CopyLanguageValues(FormRecoverySnapshot<LanguageRawForm> snapshot)
    {
        var raw = snapshot.ImmutablePayload.ImmutableRawInput;
        // These seven immutable nullable strings carry no raw/snapshot/history/session/Task
        // back-reference. Original normalization/null faults stay in SaveCore after its barrier.
        return new(raw.UiLanguage, raw.ContentLanguage, raw.FormattingCulture,
            raw.CountryCode, raw.Currency, raw.TimeZone, raw.UnitSystem);
    }

    private void BeginOriginalLanguageWrite(LanguageSaveOperation original, LocalePreferenceSaveReceipt receipt)
    {
        if (!ReferenceEquals(original.OriginalOwner, this) || !ReferenceEquals(original.OriginalService, receipt.Service)
            || !ReferenceEquals(original.Receipt, receipt) || !ReferenceEquals(receipt.OriginalLanguageWrite, original))
            throw new InvalidOperationException("The original Language write receiver changed; retain this attempted save.");
        try { FormRecovery.BeginRequiredReturn(original.RequiredReturns!, 1); }
        catch (Exception error) { RecordBookkeepingFailure(original, error); throw; }
    }
    private void RetainOriginalLanguageWrite(LanguageSaveOperation original, LocalePreferenceSaveReceipt receipt, Task actual)
    {
        // The actual service has already retained its returned write Task. Never abandon
        // that already-entered original write because supplemental bookkeeping failed.
        try
        {
            if (!ReferenceEquals(original.Receipt, receipt) || !ReferenceEquals(receipt.WriteTask, actual)
                || !ReferenceEquals(receipt.OriginalLanguageWrite, original))
                throw new InvalidOperationException("The original Language write Task changed; retain both original owners.");
            FormRecovery.RetainRequiredTask(original.RequiredReturns!, 1, actual);
        }
        catch (Exception error) { RecordBookkeepingFailure(original, error); }
    }

    private bool LanguageRetirementUnborrowed() => !_stopping && !IsSaving
        && _languageDiscardBorrow is null && _initialLanguageBorrows.Count == 0
        && _languageSaveCustody.All(original => original.ActualCommandTask is { IsCompleted: true });

    private static bool JoinedLanguagePreferenceRead(LocalePreferenceSaveReceipt receipt)
    {
        if (receipt.PreferenceRead is not { } read) return receipt.PreferenceReadTask is null;
        if (!ReferenceEquals(read.Service, receipt.Service) || !ReferenceEquals(receipt.PreferenceReadTask, read.FullTask)
            || read.FullTask is not { IsCompletedSuccessfully: true } full
            || read.BodyTask is not { IsCompletedSuccessfully: true } body || read.BytesRead is not { } bytes
            || read.BodyFailure is not null || read.CloseFailure is not null || read.CarrierFailure is not null
            || read.ReturnedFailure is not null || read.Stream is null || !read.OpenEntered || !read.OpenReturned
            || !read.CloseAttempted || !read.CloseReturned || read.CloseTask is not { IsCompletedSuccessfully: true } close) return false;
        if (!ReferenceEquals(full.GetAwaiter().GetResult(), bytes) || !ReferenceEquals(body.GetAwaiter().GetResult(), bytes)) return false;
        close.GetAwaiter().GetResult(); // Actual original once-close, not a fabricated completed obligation.
        return true;
    }

    private void RetireCompletedLanguageSaves()
    {
        if (_retiringLanguageSaves || !LanguageRetirementUnborrowed()) return;
        _retiringLanguageSaves = true;
        try
        {
            for (var index = 0; index < _languageSaveCustody.Count; index++)
            {
                var original = _languageSaveCustody[index];
                if (ReferenceEquals(LastFormSave, original) || original.Frame is not { } frame
                    || original.RequiredReturns is not { } facts || original.FirstFailure is not null
                    || original.CaptureFailure is not null || original.BookkeepingFailure is not null
                    || !original.InputReadReturned || original.InputReadKnownFailedReturned || original.InputReadBorrow is not null
                    || !original.ServiceReturnObserved || original.Receipt is not { } receipt
                    || !ReferenceEquals(original.ActualReturnedReceipt, receipt)
                    || !ReferenceEquals(original.SavedPreferenceAcknowledgement, receipt)
                    || ReferenceEquals(LastPreferenceSave, receipt) || !receipt.FileCommitted || !receipt.ApplicationCompleted
                    || receipt.FirstFailure is not null || receipt.BodyFailure is not null || receipt.ApplyFailure is not null
                    || receipt.CleanupFailure is not null || receipt.PresentationFailures.Count != 0 || receipt.ReconciliationFailures.Count != 0
                    || original.ActualCommandTask is not { IsCompletedSuccessfully: true } full
                    || original.OriginalServiceTask is not { IsCompletedSuccessfully: true } serviceTask
                    || !ReferenceEquals(receipt.CommandTask, full) || !ReferenceEquals(receipt.ServiceTask, serviceTask)
                    || receipt.WriteTask is not { IsCompletedSuccessfully: true } write) continue;
                (LanguageSaveOperation Next, LanguageSaveOperation? Previous)[] formLinks = [];
                (LocalePreferenceSaveReceipt Next, LocalePreferenceSaveReceipt? Previous)[] receiptLinks = [];
                var linksCut = false;
                void RestoreUncutLinks()
                {
                    if (!linksCut || frame.IsExplicitlyRetired) return;
                    foreach (var link in formLinks)
                        if (ReferenceEquals(link.Next.Previous, original.Previous)) link.Next.Previous = link.Previous;
                    foreach (var link in receiptLinks)
                        if (ReferenceEquals(link.Next.Previous, receipt.Previous)) link.Next.Previous = link.Previous;
                }
                try
                {
                    // Whole-return observers run only at this later genuine entry.
                    full.GetAwaiter().GetResult(); serviceTask.GetAwaiter().GetResult(); write.GetAwaiter().GetResult();
                    if (!JoinedLanguagePreferenceRead(receipt)) continue;
                    var actualReceipts = _languageSaveCustody.Where(item => item.Receipt is not null)
                        .Select(item => item.Receipt!).ToArray();
                    if (!Locale.CanReleaseLanguageReceipt(receipt, actualReceipts)) continue;
                    formLinks = _languageSaveCustody.Where(item => ReferenceEquals(item.Previous, original))
                        .Select(item => (item, item.Previous)).ToArray();
                    receiptLinks = actualReceipts.Where(item => ReferenceEquals(item.Previous, receipt))
                        .Select(item => (item, item.Previous)).ToArray();
                    if (!FormRecovery.ObserveRequiredReturn(facts, 0, null) || !FormRecovery.ObserveRequiredReturn(facts, 1, null)
                        || !FormRecovery.ObserveFullReturn(facts, full)) continue;
                    if (!FormRecovery.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn, receipt,
                        receipt, null, Array.Empty<FormRecoveryFailure>(), out var prepared)) continue;
                    original.RetirementPreparation = prepared; // Before any real Product link/borrow release.
                    if (!LanguageRetirementUnborrowed() || ReferenceEquals(LastFormSave, original)
                        || ReferenceEquals(LastPreferenceSave, receipt) || !Locale.CanReleaseLanguageReceipt(receipt, actualReceipts)
                        || formLinks.Any(link => !ReferenceEquals(link.Next.Previous, link.Previous))
                        || receiptLinks.Any(link => !ReferenceEquals(link.Next.Previous, link.Previous))) continue;
                    linksCut = true;
                    foreach (var link in formLinks) link.Next.Previous = original.Previous;
                    foreach (var link in receiptLinks) link.Next.Previous = receipt.Previous;
                    if (!FormRecovery.ConfirmOriginalBorrowRelease(prepared!, this)
                        || !FormRecovery.TryCommitRetirement(prepared!, out var retired))
                    { RestoreUncutLinks(); continue; }
                    original.RetirementReceipt = retired;
                    _languageSaveCustody.RemoveAt(index--);
                }
                catch (Exception error)
                {
                    RestoreUncutLinks(); // Preserve uncaptured/uncut ownership BEFORE borrowed diagnostics.
                    RecordBookkeepingFailure(original, error);
                }
            }
        }
        finally { _retiringLanguageSaves = false; }
    }

    internal bool TryAcknowledgeLanguageInputReadFailure(LanguageSaveOperation operation,
        Exception exactFirstFailure, FormRecoveryFailure[] exactOrderedFailures)
    {
        if (operation is null) return false;
        return OrderedFailureReaderCustody.TryAcknowledgeFailedBorrow(
            operation.OriginalRecovery, this, operation, operation.InputReadBorrow,
            operation.InputReadReturned, operation.InputReadKnownFailedReturned,
            operation.InputReadFailure, exactFirstFailure, exactOrderedFailures,
            () => { operation.InputReadKnownFailedReturned = true; operation.InputReadBorrow = null; });
    }

    internal bool TryRelinquishClosedLanguageInput(out FormRecoveryClosedSnapshotReceipt? receipt)
    {
        receipt = null;
        return FormRecovery.TryGetOwnedInputStamp(out var exactCurrent)
            && FormRecovery.TryRelinquishClosedInput(this, exactCurrent, out receipt);
    }
}

// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Features.Content;

public partial class DocumentsViewModel
{
    private static readonly FormRecoveryRetentionPolicy ContentRetention = new(16, 1);
    private readonly FormRecoveryRetentionScope _contentRetentionScope;
    internal FormRecoveryRetentionScope ContentRetentionScope => _contentRetentionScope;
    internal ContentInputValues? AcceptedContentValues => _contentAcceptedValues;
    // Every field/container here is independently owned scalar data, never a raw snapshot lease.
    internal sealed class ContentMediaValues(ContentEditorMediaRaw raw)
    {
        internal Guid Id { get; } = raw.Id;
        internal long Revision { get; } = raw.Revision;
        internal string? FileName { get; } = raw.FileName;
        internal string? ContentType { get; } = raw.ContentType;
        internal long SizeBytes { get; } = raw.SizeBytes;
        internal string? Url { get; } = raw.Url;
        internal string? Status { get; } = raw.Status;
        internal string? PosterUrl { get; } = raw.PosterUrl;
        internal IReadOnlyList<MediaRenditionDto> Renditions { get; } = new System.Collections.ObjectModel.ReadOnlyCollection<MediaRenditionDto>(raw.Renditions.Select(row => row with { }).ToArray());
        internal IReadOnlyList<CaptionDto> Captions { get; } = new System.Collections.ObjectModel.ReadOnlyCollection<CaptionDto>(raw.Captions.Select(row => row with { }).ToArray());
    }
    internal sealed class ContentInputValues(ContentEditorRawForm raw)
    {
        internal ContentEditorRawFields Fields { get; } = raw.Fields with { };
        internal IReadOnlyList<ContentMediaValues> UploadedMedia { get; } = new System.Collections.ObjectModel.ReadOnlyCollection<ContentMediaValues>(raw.UploadedMedia.Select(row => new ContentMediaValues(row)).ToArray());
        internal IReadOnlyList<TutorialStepDto> TutorialSteps { get; } = new System.Collections.ObjectModel.ReadOnlyCollection<TutorialStepDto>(raw.TutorialSteps.Select(row => row with { }).ToArray());
        internal IReadOnlyList<TaxonMappingDto> TaxonMappings { get; } = new System.Collections.ObjectModel.ReadOnlyCollection<TaxonMappingDto>(raw.TaxonMappings.Select(row => row with { }).ToArray());
        internal IReadOnlyList<SourceDto> ExistingSources { get; } = new System.Collections.ObjectModel.ReadOnlyCollection<SourceDto>(raw.ExistingSources.Select(row => row with { }).ToArray());
        internal ContentMediaValues? PendingStepMedia { get; } = raw.PendingStepMedia is null ? null : new(raw.PendingStepMedia);
        internal bool HasPendingDetail => new[] { Fields.StepTitle, Fields.StepInstructions, Fields.MappingSource,
            Fields.MappingDataset, Fields.MappingVersion, Fields.MappingTaxonId, Fields.MappingUrl }
            .Any(value => !string.IsNullOrWhiteSpace(value)) || PendingStepMedia is not null;
        internal string EditorFingerprint()
        {
            var f = Fields;
            var values = new System.Text.Json.Nodes.JsonArray();
            foreach (var value in new[] { f.Kind, f.Title, f.Summary, f.Body, f.Language, f.Tags, f.Visibility,
                f.SourceUrl, f.SourceTitle, f.SourceLicense, f.SourceAuthor, f.SourceIdentifier, f.SourceVersion,
                f.SourceExternalVersion, f.SourceLanguage, f.SourceRightsUrl, f.SourcePublicationDate,
                f.SourceCorrectionStatus, f.ResearchMethod, f.EvidenceKind, f.Applicability, f.Doi,
                f.ResearchRetracted.ToString(), f.InventionStage, f.KnowledgeTopic, f.ScientificName, f.Synonyms,
                f.Region, f.Season, f.Environment, f.Scale, f.Setting, f.ChangeNote, f.LinkedProjectId?.ToString() }) values.Add(value);
            foreach (var item in UploadedMedia) values.Add(item.Id.ToString());
            foreach (var item in TutorialSteps) values.Add(new System.Text.Json.Nodes.JsonArray(item.Order, item.Title, item.Instructions, item.MediaId?.ToString()));
            foreach (var item in TaxonMappings) values.Add(new System.Text.Json.Nodes.JsonArray(item.Source, item.Dataset, item.Version, item.TaxonId, item.Url));
            return values.ToJsonString();
        }
    }
    private static bool SameContentTime(DateTimeOffset left, DateTimeOffset right) => left.Ticks == right.Ticks && left.Offset == right.Offset;
    private static bool SameContentTime(DateTimeOffset? left, DateTimeOffset? right) => left is { } value
        ? right is { } observed && SameContentTime(value, observed) : right is null;
    private static bool SameContentMedia(ContentMediaValues? left, ContentMediaValues? right) => left is null ? right is null
        : right is not null && left.Id == right.Id && left.Revision == right.Revision && left.FileName == right.FileName
            && left.ContentType == right.ContentType && left.SizeBytes == right.SizeBytes && left.Url == right.Url
            && left.Status == right.Status && left.PosterUrl == right.PosterUrl
            && left.Renditions.SequenceEqual(right.Renditions) && left.Captions.SequenceEqual(right.Captions);
    private static bool SameContentValues(ContentInputValues left, ContentInputValues right)
    {
        if (left.Fields != right.Fields || !SameContentTime(left.Fields.SourceRetrievedAtUtc, right.Fields.SourceRetrievedAtUtc)
            || !left.TutorialSteps.SequenceEqual(right.TutorialSteps) || !left.TaxonMappings.SequenceEqual(right.TaxonMappings)
            || !SameContentMedia(left.PendingStepMedia, right.PendingStepMedia) || left.UploadedMedia.Count != right.UploadedMedia.Count
            || left.ExistingSources.Count != right.ExistingSources.Count) return false;
        for (var index = 0; index < left.UploadedMedia.Count; index++)
            if (!SameContentMedia(left.UploadedMedia[index], right.UploadedMedia[index])) return false;
        for (var index = 0; index < left.ExistingSources.Count; index++)
            if (left.ExistingSources[index] != right.ExistingSources[index]
                || !SameContentTime(left.ExistingSources[index].RetrievedAtUtc, right.ExistingSources[index].RetrievedAtUtc)) return false;
        return true;
    }
    private sealed record ContentHistoryDomain(long Editor, long Actor, CancellationToken Token, long Context,
        Aquavelle.Platform.Client.PlatformClient? Client, object? Account, object? Profile,
        FormRecoveryRetentionScope.HistoryUseIdentity Use);
    private ContentHistoryDomain? _contentHistoryDomain;
    private FormRecoverySession<ContentEditorRawForm>? _contentAcceptedSession;
    private FormRecoverySession<ContentEditorRawForm>.OwnedInputStamp? _contentAcceptedStamp;
    private ContentInputValues? _contentAcceptedValues;
    private ContentHistoryDomain PrepareContentHistoryDomain()
    {
        if (_contentHistoryDomain is { } old && old.Editor == _editorGeneration && old.Actor == _actorPublicationRevision
            && old.Token == ContextToken && old.Context == Session.ContextVersion && ReferenceEquals(old.Client, Session.Client)
            && ReferenceEquals(old.Account, Session.Account) && ReferenceEquals(old.Profile, Session.CurrentProfile)) return old;
        var next = new ContentHistoryDomain(_editorGeneration, _actorPublicationRevision, ContextToken, Session.ContextVersion,
            Session.Client, Session.Account, Session.CurrentProfile, _contentRetentionScope.CreateHistoryUseIdentity(this));
        var previous = _formRecovery;
        previous?.CloseInput(); // Never accept a new domain through a closed previous session after failure.
        _formRecovery = null; _contentHistoryDomain = next;
        _contentAcceptedSession = null; _contentAcceptedStamp = null; _contentAcceptedValues = null;
        if (previous is not null) RelinquishContentEditable(previous);
        return next;
    }
    private void RelinquishContentEditable(FormRecoverySession<ContentEditorRawForm> recovery)
    {
        try
        {
            if (recovery.TryGetOwnedInputStamp(out var stamp) && recovery.TryRelinquishClosedInput(this, stamp, out _)
                && ReferenceEquals(_contentAcceptedSession, recovery))
            { _contentAcceptedSession = null; _contentAcceptedStamp = null; _contentAcceptedValues = null; _contentHistoryDomain = null; }
        }
        catch (Exception error) { ClosedSnapshotFailure ??= error; }
    }
    internal sealed class ContentCapturePrefix(FormRecoverySession<ContentEditorRawForm> recovery,
        FormRecoverySession<ContentEditorRawForm>.OwnedInputStamp? stamp, ContentInputValues? values)
    {
        internal FormRecoverySession<ContentEditorRawForm> OriginalRecovery { get; } = recovery;
        internal FormRecoverySession<ContentEditorRawForm>.OwnedInputStamp? InputStamp { get; } = stamp;
        internal ContentInputValues? Values { get; } = values;
        internal FormRecoverySession<ContentEditorRawForm>.CaptureAdmission? Admission;
        internal ContentEditorSubmission? Operation;
        internal FormRecoverySession<ContentEditorRawForm>.SnapshotBorrow? InputReadBorrow;
        internal bool InputReadAttempted, InputReadReturned, InputReadKnownFailedReturned;
        internal Exception? FirstFailure, InputReadFailure, InputReadReportingFailure, InputReadBorrowFailure;
    }
    private ContentCapturePrefix? _contentAdmissionFailure;
    private void ReadContentInputOnce(ContentEditorSubmission operation)
    {
        var prefix = operation.CapturePrefix;
        if (prefix.InputReadAttempted || prefix.InputReadBorrow is not null || prefix.InputReadReturned
            || prefix.InputReadKnownFailedReturned
            || !ReferenceEquals(prefix.Operation, operation) || operation.Frame is not { } frame
            || prefix.InputStamp is not { } stamp || operation.SubmittedValues is not { } values
            || !ReferenceEquals(values, prefix.Values)) throw new InvalidOperationException("The original Content reader is once-only.");
        prefix.InputReadAttempted = true;
        var recovery = operation.OriginalRecovery;
        if (!recovery.TryBorrowCapturedSnapshot(frame, this, operation, out var borrow))
            throw new InvalidOperationException("The original Content captured reader was not received.");
        prefix.InputReadBorrow = borrow; // Retain the actual returned child BEFORE Snapshot/raw getters.
        try
        {
            var snapshot = borrow.Snapshot;
            if (snapshot.InputVersion != stamp.InputVersion || snapshot.SubmissionVersion != stamp.SubmissionVersion
                || !SameContentValues(new ContentInputValues(snapshot.ImmutablePayload.ImmutableRawInput), values))
                throw new InvalidOperationException("The original Content captured values differ.");
            if (!recovery.TryReturnSnapshotBorrow(borrow, this, operation))
                throw new InvalidOperationException("The original Content reader remains held.");
            prefix.InputReadReturned = true; prefix.InputReadBorrow = null;
        }
        catch (Exception error)
        {
            prefix.InputReadFailure ??= error;
            try { recovery.RecordSnapshotBorrowFailure(borrow, operation, error); }
            catch (Exception bookkeeping) { prefix.InputReadBorrowFailure ??= bookkeeping; RecordBookkeepingFailure(operation, bookkeeping); }
            try { RecordEditorFailure(operation, operation, error); }
            catch (Exception reporting) { prefix.InputReadReportingFailure ??= reporting; RecordBookkeepingFailure(operation, reporting); }
            throw;
        }
    }

    private readonly List<ContentCapturePrefix> _contentCapturePrefixes = new(16);
    private readonly List<ContentEditorSubmission> _contentSubmissions = new(16);
    internal IReadOnlyList<ContentEditorSubmission> ContentSubmissions => _contentSubmissions.AsReadOnly();
    private object? _contentEditorBorrow;
    private bool _retiringContentSubmissions;

    private void PublishContentCapacityFeedback() => PublishContentCaptureFeedback("ui.content.form.custody.full");
    private void PublishContentCaptureFeedback(string key)
    {
        var read = CaptureEditorReceiver(); read.Watch(this, nameof(Status));
        var original = read.TargetCurrent; var recovery = _formRecovery;
        var input = recovery is not null && recovery.TryGetOwnedInputStamp(out var stamp) ? stamp : null;
        var last = LastEditorSubmission; var value = _editorValues.ValueIdentity; var borrow = _contentEditorBorrow;
        read.TargetCurrent = () => (original?.Invoke() ?? true) && !IsBusy && !_contentInputClosed
            && ReferenceEquals(recovery, _formRecovery) && (recovery is null ? input is null
                : recovery.TryGetOwnedInputStamp(out var current) && ReferenceEquals(input, current))
            && ReferenceEquals(last, LastEditorSubmission) && _editorValues.IsCurrentValue(this, value)
            && ReferenceEquals(borrow, _contentEditorBorrow);
        TryPublishStatus(read.Publication, AppText.Get(key), () => read.Current,
            () => read.NotifyBackingChanging(nameof(Status)));
    }
    private ContentEditorSubmission? CaptureBoundedContentSubmission(FeaturePublication publication, bool correction,
        out bool capacityRefused)
    {
        capacityRefused = false;
        var copied = CaptureRawInput(); var copyFailure = copied ? null : FormCaptureFailure;
        var recovery = _formRecovery ?? throw (copyFailure ?? new InvalidOperationException("The original Content session was not received."));
        recovery.TryGetOwnedInputStamp(out var stamp);
        var values = copied && ReferenceEquals(_contentAcceptedSession, recovery) && _contentAcceptedStamp is { } accepted
            && stamp is not null && accepted.InputVersion == stamp.InputVersion ? _contentAcceptedValues : null;
        if (copied && values is null) throw new InvalidOperationException("The original Content accepted values are unavailable.");
        var prefix = new ContentCapturePrefix(recovery, stamp, values);
        _contentCapturePrefixes.Add(prefix); // Exact session/stamp/independent values before admission.
        FormRecoverySession<ContentEditorRawForm>.CaptureAdmission? admission;
        try
        {
            if (!recovery.TryAdmitSubmission(out admission))
            { _contentCapturePrefixes.Remove(prefix); capacityRefused = true; return null; }
            prefix.Admission = admission;
        }
        catch (Exception error)
        { prefix.FirstFailure ??= error; _contentAdmissionFailure = prefix; FirstFormCaptureFailure ??= error; FormCaptureFailure = error; throw; }
        ContentEditorSubmission? operation = null;
        try
        {
            recovery.BeginReceiverConstruction(admission!);
            operation = new(this, recovery, prefix, publication, correction, LastEditorSubmission);
            prefix.Operation = operation;
            _contentSubmissions.Add(operation); LastEditorSubmission = operation;
            operation.CaptureAdmission = admission;
            operation.CorrectionSelection.TargetCurrent = () => SameEditorContext(operation) && ReferenceEquals(operation.CorrectionRows, Corrections);
            // Preserve the original attempted-command chronology: real charged receiver/full fault,
            // no stale submitted values/frame/request when the complete raw copy failed.
            if (copyFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(copyFailure).Throw();
            operation.SubmittedValues = values;
            operation.Frame = recovery.CaptureSubmission(admission!, operation);
            _contentCapturePrefixes.Remove(prefix); // The actual returned operation now owns its prefix.
            ReadContentInputOnce(operation);
            operation.RequiredReturns = recovery.PrepareReturnFacts(operation.Frame, 2);
            recovery.RegisterRequiredReturn(operation.RequiredReturns, 0, operation, FormRecoveryReturnKind.ActualTask);
            recovery.RegisterRequiredReturn(operation.RequiredReturns, 1, operation.OriginalClient ?? (object)this, FormRecoveryReturnKind.ActualTask);
            return operation;
        }
        catch (Exception error)
        {
            prefix.FirstFailure ??= error;
            FirstFormCaptureFailure ??= error; FormCaptureFailure = error;
            if (operation is not null) operation.CaptureFailure = error;
            if (operation?.Frame is null)
            {
                try { recovery.RecordConstructionFailure(admission!, (object?)operation ?? this, error); }
                catch (Exception bookkeeping)
                { if (operation is not null) RecordBookkeepingFailure(operation, bookkeeping); else FormBookkeepingFailure ??= bookkeeping; }
            }
            if (operation is null) throw;
            return operation; // Preserve the genuine original full fault/unwind path.
        }
    }

    private bool ContentRetirementUnborrowed() => !IsDisposed && !IsBusy && _contentEditorBorrow is null;
    private void RetireCompletedContentSubmissions()
    {
        if (_retiringContentSubmissions || !ContentRetirementUnborrowed()) return;
        _retiringContentSubmissions = true;
        try
        {
            for (var index = 0; index < _contentSubmissions.Count; index++)
            {
                var operation = _contentSubmissions[index];
                if (!operation.CapturePrefix.InputReadReturned || operation.CapturePrefix.InputReadBorrow is not null
                    || operation.CapturePrefix.InputReadKnownFailedReturned
                    || ReferenceEquals(operation, LastEditorSubmission) || operation.Frame is not { } frame
                    || operation.RequiredReturns is not { } facts || operation.FirstFailure is not null
                    || operation.BookkeepingFailure is not null || operation.CaptureFailure is not null
                    || !operation.SendReturnObserved || !operation.ResponseAccepted || operation.ActualReturnedDto is not { } dto
                    || !ReferenceEquals(operation.DomainAcknowledgement, dto)
                    || operation.IsCorrection && dto is not KnowledgeCorrectionProposalDto
                    || !operation.IsCorrection && (dto is not ContentDocumentDto || !operation.BaselineAdopted)
                    || ReferenceEquals(_editingSnapshot, dto) || ReferenceEquals(SelectedCorrection, dto)
                    || operation.ActualFullTask is not { IsCompletedSuccessfully: true } full
                    || operation.CommandTask is not { IsCompletedSuccessfully: true } command
                    || operation.OriginalRequestTask is not { IsCompletedSuccessfully: true } request
                    || operation.OriginalSendTask is not { IsCompletedSuccessfully: true } send) continue;
                var children = _contentSubmissions.Where(item => ReferenceEquals(item.Previous, operation)).ToArray();
                var predecessor = operation.Previous; var rewired = false;
                void RestoreUncutLinks()
                {
                    if (!rewired || frame.IsExplicitlyRetired) return;
                    foreach (var child in children)
                        if (ReferenceEquals(child.Previous, predecessor)) child.Previous = operation;
                    rewired = false;
                }
                try
                {
                    full.GetAwaiter().GetResult(); command.GetAwaiter().GetResult(); request.GetAwaiter().GetResult();
                    object originalReturn;
                    if (operation.IsCorrection && send is Task<KnowledgeCorrectionProposalDto> proposalTask)
                        originalReturn = proposalTask.GetAwaiter().GetResult();
                    else if (!operation.IsCorrection && send is Task<ContentDocumentDto> documentTask)
                        originalReturn = documentTask.GetAwaiter().GetResult();
                    else continue;
                    if (!ReferenceEquals(originalReturn, dto)) continue;
                    if (!operation.OriginalRecovery.ObserveRequiredReturn(facts, 0, null) || !operation.OriginalRecovery.ObserveRequiredReturn(facts, 1, dto)
                        || !operation.OriginalRecovery.ObserveFullReturn(facts, full)) continue;
                    if (!operation.OriginalRecovery.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn, dto,
                        operation.DomainAcknowledgement, null, Array.Empty<FormRecoveryFailure>(), out var prepared)) continue;
                    operation.RetirementPreparation = prepared;
                    if (!ContentRetirementUnborrowed() || ReferenceEquals(LastEditorSubmission, operation)
                        || ReferenceEquals(_editingSnapshot, dto) || ReferenceEquals(SelectedCorrection, dto)
                        || operation.FirstFailure is not null || operation.BookkeepingFailure is not null) continue;
                    foreach (var child in children) child.Previous = predecessor;
                    rewired = true;
                    if (!operation.OriginalRecovery.ConfirmOriginalBorrowRelease(prepared!, this)
                        || !operation.OriginalRecovery.TryCommitRetirement(prepared!, out var receipt))
                    { RestoreUncutLinks(); continue; }
                    operation.RetirementReceipt = receipt; _contentSubmissions.RemoveAt(index--);
                }
                catch (Exception error)
                {
                    RestoreUncutLinks(); RecordBookkeepingFailure(operation, error);
                    try { OperationDiagnostic?.Invoke(error); }
                    catch (Exception diagnostic) { FormDiagnosticFailure ??= diagnostic; }
                }
            }
        }
        finally { _retiringContentSubmissions = false; }
    }

    internal bool TryAcknowledgeContentInputReadFailure(ContentCapturePrefix prefix,
        Exception exactFirstFailure, FormRecoveryFailure[] exactOrderedFailures)
    {
        if (prefix is null) return false;
        return OrderedFailureReaderCustody.TryAcknowledgeFailedBorrow(
            prefix.OriginalRecovery, this, prefix.Operation, prefix.InputReadBorrow,
            prefix.InputReadReturned, prefix.InputReadKnownFailedReturned,
            prefix.InputReadFailure, exactFirstFailure, exactOrderedFailures,
            () => { prefix.InputReadKnownFailedReturned = true; prefix.InputReadBorrow = null; });
    }

    internal bool TryAcknowledgeContentInputReadFailure(ContentEditorSubmission operation,
        Exception exactFirstFailure, FormRecoveryFailure[] exactOrderedFailures)
    {
        if (operation is null) return false;
        return TryAcknowledgeContentInputReadFailure(operation.CapturePrefix, exactFirstFailure, exactOrderedFailures);
    }

    internal bool TryRelinquishClosedContentInput(out FormRecoveryClosedSnapshotReceipt? receipt)
    {
        receipt = null;
        return _formRecovery is { } recovery
            && recovery.TryGetOwnedInputStamp(out var exactCurrent)
            && recovery.TryRelinquishClosedInput(this, exactCurrent, out receipt);
    }
}

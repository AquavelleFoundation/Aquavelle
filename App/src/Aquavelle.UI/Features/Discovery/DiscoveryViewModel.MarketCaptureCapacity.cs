// SPDX-License-Identifier: MPL-2.0
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Features.Discovery;

public partial class DiscoveryViewModel
{
    private static readonly FormRecoveryRetentionPolicy MarketRetention = new(16, 1);
    private readonly FormRecoveryRetentionScope _marketRetentionScope;
    internal FormRecoveryRetentionScope MarketRetentionScope => _marketRetentionScope;
    private MarketCapturePrefix? _marketCaptureHead, _marketAdmissionFailure;
    internal MarketCapturePrefix? MarketCaptureHead => _marketCaptureHead;
    internal MarketCapturePrefix? MarketAdmissionFailure => _marketAdmissionFailure;

    // Independently owned values for the shared Market Save/eligibility family; no raw-owned containers.
    internal sealed record MarketUploadValues(Guid Id, long Revision, string? FileName, string? ContentType,
        long SizeBytes, string? Url, string? Status, string? PosterUrl,
        IReadOnlyList<Aquavelle.Platform.Contracts.MediaRenditionDto?>? Renditions,
        IReadOnlyList<Aquavelle.Platform.Contracts.CaptionDto?>? Captions)
    {
        internal IEnumerable<string?> Text()
        {
            yield return FileName; yield return ContentType; yield return Url; yield return Status; yield return PosterUrl;
            foreach (var row in Renditions ?? []) { yield return row?.Kind; yield return row?.Url; yield return row?.ContentType; }
            foreach (var row in Captions ?? [])
            { yield return row?.Language; yield return row?.Quality; yield return row?.Url; yield return row?.TranscriptUrl; yield return row?.Status; }
        }
    }
    internal sealed record MarketDraftValues(string? Name, string? Description, string? Category, string? CountryCode,
        string? Region, string? PriceText, string? Currency, string? Tags, string? Availability,
        string? ProductName, string? ScientificName, string? RegulatoryIdentifier, string? ProofKind,
        string? ProofDescription, string? ProofObservedUtc, string? ProofExpiresUtc, bool IsEditing,
        Guid? EditingId, long? Revision, long? ProofRevision, MarketListingContextFacts Context,
        IReadOnlyList<MarketListingProofFacts?> Proof, MarketUploadValues? UploadedProof, MarketListingProofFacts? SelectedProof);
    private sealed record MarketHistoryDomain(object Editor, long Actor, CancellationToken Token,
        Aquavelle.Platform.Client.PlatformClient? Client, Aquavelle.Platform.Contracts.AccountDto? Account,
        Aquavelle.Platform.Contracts.ProfileDto? Profile, long ContextVersion, string Gateway,
        FormRecoveryRetentionScope.HistoryUseIdentity Use);
    private MarketHistoryDomain? _marketHistoryDomain;
    private FormRecoverySession<MarketListingRawForm>? _marketAcceptedSession;
    private FormRecoverySession<MarketListingRawForm>.OwnedInputStamp? _marketAcceptedStamp;
    private MarketDraftValues? _marketAcceptedValues;
    private MarketHistoryDomain PrepareMarketHistoryDomain()
    {
        if (_marketHistoryDomain is { } current && ReferenceEquals(current.Editor, _marketEditorScope)
            && current.Actor == _marketActorRevision && current.Token == ContextToken
            && ReferenceEquals(current.Client, Session.Client) && ReferenceEquals(current.Account, Session.Account)
            && ReferenceEquals(current.Profile, Session.CurrentProfile) && current.ContextVersion == Session.ContextVersion
            && current.Gateway == Session.ConfiguredGateway) return current;
        var next = new MarketHistoryDomain(_marketEditorScope, _marketActorRevision, ContextToken,
            Session.Client, Session.Account, Session.CurrentProfile, Session.ContextVersion, Session.ConfiguredGateway,
            _marketRetentionScope.CreateHistoryUseIdentity(this));
        var previous = _marketRecovery;
        previous?.CloseInput(); // No fallback to an old history-use domain if close/construction fails.
        _marketRecovery = null; _marketHistoryDomain = next;
        _marketAcceptedSession = null; _marketAcceptedStamp = null; _marketAcceptedValues = null;
        if (previous is not null)
        {
            try
            {
                if (previous.TryGetOwnedInputStamp(out var closed)) previous.TryRelinquishClosedInput(this, closed, out _);
            }
            catch (Exception error) { MarketClosedSnapshotFailure ??= error; }
        }
        return next;
    }
    private static MarketListingProofFacts? CopyMarketProof(MarketListingProofFacts? row) => row is null ? null
        : new(row.Kind, row.MediaId, row.Description, row.ObservedAtUtc, row.ExpiresAtUtc);
    private static MarketUploadValues? CopyMarketUpload(MarketUploadedProofFacts? value) => value is null ? null
        : new(value.Id, value.Revision, value.FileName, value.ContentType, value.SizeBytes, value.Url, value.Status, value.PosterUrl,
            value.Renditions is null ? null : Array.AsReadOnly(value.Renditions.Select(row => row is null ? null
                : new Aquavelle.Platform.Contracts.MediaRenditionDto(row.Kind, row.Url, row.ContentType,
                    row.Width, row.Height, row.Bitrate)).ToArray()),
            value.Captions is null ? null : Array.AsReadOnly(value.Captions.Select(row => row is null ? null
                : new Aquavelle.Platform.Contracts.CaptionDto(row.Language, row.Quality, row.Url, row.TranscriptUrl)
                    { Id = row.Id, Status = row.Status, SourceRevision = row.SourceRevision }).ToArray()));
    private static MarketDraftValues CopyMarketValues(MarketListingRawForm raw) => new(raw.Name, raw.Description,
        raw.Category, raw.CountryCode, raw.Region, raw.PriceText, raw.Currency, raw.Tags, raw.Availability,
        raw.ProductName, raw.ScientificName, raw.RegulatoryIdentifier, raw.ProofKind, raw.ProofDescription,
        raw.ProofObservedUtc, raw.ProofExpiresUtc, raw.IsEditing, raw.EditingId, raw.Revision, raw.ProofRevision,
        new(raw.Context.AccountId, raw.Context.ProfileId, raw.Context.Gateway, raw.Context.ContextVersion,
            raw.Context.EditorGeneration, raw.Context.ActorPublicationRevision, raw.Context.NumberCulture, raw.Context.ContentLanguage),
        Array.AsReadOnly(raw.Proof.Select(CopyMarketProof).ToArray()), CopyMarketUpload(raw.UploadedProof), CopyMarketProof(raw.SelectedProof));
    private static bool SameMarketTime(DateTimeOffset left, DateTimeOffset right) => left.Ticks == right.Ticks && left.Offset == right.Offset;
    private static bool SameMarketTime(DateTimeOffset? left, DateTimeOffset? right) => left is { } value
        ? right is { } observed && SameMarketTime(value, observed) : right is null;
    private static bool SameMarketProof(MarketListingProofFacts? left, MarketListingProofFacts? right) => left is null
        ? right is null : right is not null && left.Kind == right.Kind && left.MediaId == right.MediaId
            && left.Description == right.Description && SameMarketTime(left.ObservedAtUtc, right.ObservedAtUtc)
            && SameMarketTime(left.ExpiresAtUtc, right.ExpiresAtUtc);
    private static bool SameMarketUpload(MarketUploadValues? left, MarketUploadValues? right)
    {
        if (left is null) return right is null;
        if (right is null || left.Id != right.Id || left.Revision != right.Revision || left.FileName != right.FileName
            || left.ContentType != right.ContentType || left.SizeBytes != right.SizeBytes || left.Url != right.Url
            || left.Status != right.Status || left.PosterUrl != right.PosterUrl) return false;
        if (left.Renditions is null ? right.Renditions is not null : right.Renditions is null
            || !left.Renditions.SequenceEqual(right.Renditions)) return false;
        return left.Captions is null ? right.Captions is null : right.Captions is not null && left.Captions.SequenceEqual(right.Captions);
    }
    private static bool SameMarketValues(MarketDraftValues left, MarketDraftValues right)
    {
        if (left.Name != right.Name || left.Description != right.Description || left.Category != right.Category
            || left.CountryCode != right.CountryCode || left.Region != right.Region || left.PriceText != right.PriceText
            || left.Currency != right.Currency || left.Tags != right.Tags || left.Availability != right.Availability
            || left.ProductName != right.ProductName || left.ScientificName != right.ScientificName
            || left.RegulatoryIdentifier != right.RegulatoryIdentifier || left.ProofKind != right.ProofKind
            || left.ProofDescription != right.ProofDescription || left.ProofObservedUtc != right.ProofObservedUtc
            || left.ProofExpiresUtc != right.ProofExpiresUtc || left.IsEditing != right.IsEditing || left.EditingId != right.EditingId
            || left.Revision != right.Revision || left.ProofRevision != right.ProofRevision || left.Context != right.Context
            || left.Proof.Count != right.Proof.Count || !SameMarketUpload(left.UploadedProof, right.UploadedProof)
            || !SameMarketProof(left.SelectedProof, right.SelectedProof)) return false;
        for (var i = 0; i < left.Proof.Count; i++) if (!SameMarketProof(left.Proof[i], right.Proof[i])) return false;
        return true;
    }

    // Actual Market save/query call prefix, not another capacity counter or a fabricated returned work.
    internal sealed class MarketCapturePrefix(FormRecoverySession<MarketListingRawForm> recovery,
        FormRecoverySession<MarketListingRawForm>.OwnedInputStamp inputStamp, MarketDraftValues values, MarketCapturePrefix? previous)
    {
        internal FormRecoverySession<MarketListingRawForm> Recovery { get; } = recovery;
        internal FormRecoverySession<MarketListingRawForm>.OwnedInputStamp InputStamp { get; } = inputStamp;
        internal MarketDraftValues Values { get; } = values;
        internal FormRecoverySession<MarketListingRawForm>.SnapshotBorrow? InputReadBorrow;
        internal bool InputReadAttempted, InputReadReturned, InputReadKnownFailedReturned;
        internal Exception? InputReadFailure, InputReadFailureReportingFailure, InputReadBorrowFailure, InputReadBorrowReportingFailure;
        internal MarketCapturePrefix? Previous { get; set; } = previous;
        internal FormRecoverySession<MarketListingRawForm>.CaptureAdmission? Admission;
        internal object? Work;
        internal FormRecoverySession<MarketListingRawForm>.OriginalAction? Action;
        internal Exception? FirstFailure, BookkeepingFailure;
    }

    private MarketCapturePrefix? AdmitMarketCapture(FormRecoverySession<MarketListingRawForm> recovery,
        MarketDraftValues values, FeaturePublication publication, Func<bool> current)
    {
        if (RefuseMarketAdmissionFailure(publication, current)) return null;
        if (!ReferenceEquals(_marketAcceptedSession, recovery) || !ReferenceEquals(_marketAcceptedValues, values)
            || _marketAcceptedStamp is not { } acceptedInput || !recovery.TryGetOwnedInputStamp(out var input)
            || acceptedInput.InputVersion != input.InputVersion)
            throw new InvalidOperationException("The original Market accepted values are unavailable.");
        var prefix = new MarketCapturePrefix(recovery, input, values, _marketCaptureHead);
        _marketCaptureHead = prefix; // Independent values/stamp/session before potentially throwing admission.
        bool accepted;
        try
        {
            accepted = recovery.TryAdmitSubmission(out var admitted);
            prefix.Admission = admitted; // Returned ticket FIRST, before constructor/capture/list/report.
        }
        catch (Exception error)
        {
            prefix.FirstFailure = error; _marketAdmissionFailure = prefix;
            FirstMarketCaptureFailure ??= error; MarketCaptureFailure = error;
            throw; // Preserve the initial original no-producer failure/status path.
        }
        if (accepted) return prefix;
        _marketCaptureHead = prefix.Previous; // Pure false return produced no ticket/charge.
        PublishMarketCaptureFeedback(recovery, publication, current, AppText.Get("ui.form.custody.full"));
        return null;
    }

    private MarketListingSubmission? CaptureMarketListing(FormRecoverySession<MarketListingRawForm> recovery,
        MarketDraftValues values, Func<FormRecoverySession<MarketListingRawForm>.OwnedInputStamp, MarketListingSubmission> construct, FeaturePublication publication, Func<bool> current)
    {
        var prefix = AdmitMarketCapture(recovery, values, publication, current);
        if (prefix is null) return null;
        try
        {
            recovery.BeginReceiverConstruction(prefix.Admission!);
            var work = construct(prefix.InputStamp); prefix.Work = work; // Actual returned receiver FIRST.
            prefix.Action = recovery.CaptureSubmission(prefix.Admission!, work);
            work.Action = prefix.Action; work.CapturePrefix = prefix;
            ReadMarketInputOnce(prefix, work.RecordFailure);
            if (work.OriginalClient is { } client)
            {
                work.CleanSaveReturns = recovery.PrepareReturnFacts(work.Action, 1);
                recovery.RegisterRequiredReturn(work.CleanSaveReturns, 0, client, FormRecoveryReturnKind.ActualTask);
            }
            _marketSubmissions.Add(work);
            return work;
        }
        catch (Exception error) { RetainMarketCaptureFailure(prefix, error); throw; }
    }

    private MarketEligibilityRead? CaptureMarketEligibility(FormRecoverySession<MarketListingRawForm> recovery,
        MarketDraftValues values, Func<FormRecoverySession<MarketListingRawForm>.OwnedInputStamp, MarketEligibilityRead> construct, FeaturePublication publication, Func<bool> current)
    {
        var prefix = AdmitMarketCapture(recovery, values, publication, current);
        if (prefix is null) return null;
        try
        {
            recovery.BeginReceiverConstruction(prefix.Admission!);
            var work = construct(prefix.InputStamp); prefix.Work = work; // Separate original eligibility work, same Market funding.
            prefix.Action = recovery.CaptureSubmission(prefix.Admission!, work);
            work.Action = prefix.Action; work.CapturePrefix = prefix;
            ReadMarketInputOnce(prefix, work.RecordFailure);
            if (work.OriginalClient is { } client)
            {
                work.CleanQueryReturns = recovery.PrepareReturnFacts(work.Action, 1);
                recovery.RegisterRequiredReturn(work.CleanQueryReturns, 0, client, FormRecoveryReturnKind.ActualTask);
            }
            _marketEligibilityReads.Add(work);
            return work;
        }
        catch (Exception error) { RetainMarketCaptureFailure(prefix, error); throw; }
    }

    private void ReadMarketInputOnce(MarketCapturePrefix prefix, Func<object, Exception, Exception?> report)
    {
        if (!ReferenceEquals(prefix.Recovery, _marketRecovery) || prefix.Action is null || prefix.Work is null
            || prefix.InputReadAttempted || prefix.InputReadBorrow is not null || prefix.InputReadReturned)
            throw new InvalidOperationException("The original Market reader is once-only.");
        var exactReceiver = prefix.Work switch
        {
            MarketListingSubmission save => ReferenceEquals(save.CapturePrefix, prefix) && ReferenceEquals(save.InputStamp, prefix.InputStamp)
                && ReferenceEquals(save.Values, prefix.Values) && ReferenceEquals(save.Action, prefix.Action),
            MarketEligibilityRead query => ReferenceEquals(query.CapturePrefix, prefix) && ReferenceEquals(query.InputStamp, prefix.InputStamp)
                && ReferenceEquals(query.Values, prefix.Values) && ReferenceEquals(query.Action, prefix.Action),
            _ => false
        };
        if (!exactReceiver) throw new InvalidOperationException("The original Market reader receiver differs.");
        prefix.InputReadAttempted = true;
        if (!prefix.Recovery.TryBorrowCapturedSnapshot(prefix.Action, this, prefix.Work, out var borrow))
            throw new InvalidOperationException("The original Market captured input was not received.");
        prefix.InputReadBorrow = borrow;
        try
        {
            var snapshot = borrow.Snapshot;
            if (snapshot.InputVersion != prefix.InputStamp.InputVersion
                || !SameMarketValues(CopyMarketValues(snapshot.ImmutablePayload.ImmutableRawInput), prefix.Values))
                throw new InvalidOperationException("The original Market captured values differ from its prefix.");
            if (!prefix.Recovery.TryReturnSnapshotBorrow(borrow, this, prefix.Work))
                throw new InvalidOperationException("The original Market reader remains held.");
            prefix.InputReadReturned = true; prefix.InputReadBorrow = null;
        }
        catch (Exception error)
        {
            prefix.InputReadFailure ??= error;
            try { prefix.InputReadFailureReportingFailure = report(prefix.Work, error); }
            catch (Exception reporting) { prefix.InputReadFailureReportingFailure = reporting; }
            prefix.BookkeepingFailure ??= prefix.InputReadFailureReportingFailure;
            try { prefix.Recovery.RecordSnapshotBorrowFailure(borrow, prefix.Work, error); }
            catch (Exception bookkeeping)
            {
                prefix.InputReadBorrowFailure ??= bookkeeping; prefix.BookkeepingFailure ??= bookkeeping;
                try { prefix.InputReadBorrowReportingFailure = report(prefix.Recovery, bookkeeping); }
                catch (Exception reporting) { prefix.InputReadBorrowReportingFailure = reporting; }
            }
            throw;
        }
    }

    private void RetainMarketCaptureFailure(MarketCapturePrefix prefix, Exception error)
    {
        prefix.FirstFailure = error;
        FirstMarketCaptureFailure ??= error; MarketCaptureFailure = error; // Raw FIRST before optional collector/report.
        var failures = new PresentationCleanup(error);
        if (prefix.Action is not null)
            failures.Attempt(() =>
            {
                try
                {
                    if (prefix.Work is MarketListingSubmission save) save.RecordFailure(this, error);
                    else if (prefix.Work is MarketEligibilityRead query) query.RecordFailure(this, error);
                }
                catch (Exception bookkeeping) { prefix.BookkeepingFailure ??= bookkeeping; throw; }
            });
        else if (prefix.Admission!.ReceiverConstructionAttempted)
            failures.Attempt(() =>
            {
                try { prefix.Recovery.RecordConstructionFailure(prefix.Admission!, prefix.Work ?? prefix, error); }
                catch (Exception bookkeeping) { prefix.BookkeepingFailure ??= bookkeeping; throw; }
            });
        failures.ThrowIfFailed();
    }

    private bool RefuseMarketAdmissionFailure(FeaturePublication publication, Func<bool> current)
    {
        if (_marketAdmissionFailure is not { } held) return false;
        MarketCaptureFailure ??= held.FirstFailure; // Do not replace/hide a current raw-copy failure B.
        PublishMarketCaptureFeedback(_marketRecovery, publication, current, AppText.Get("ui.form.custody.held"));
        return true; // No repeated throw, new prefix or admission probe across fresh privacy epochs.
    }

    private void PublishMarketCaptureFeedback(FormRecoverySession<MarketListingRawForm>? recovery,
        FeaturePublication publication, Func<bool> current, string notice)
    {
        var feedback = CaptureRead(nameof(Status), nameof(IsBusy));
        var snapshot = recovery is not null && recovery.TryGetOwnedInputStamp(out var capturedCurrent) ? capturedCurrent : null;
        var editor = _marketEditorScope; var input = _marketInputRevision;
        bool Current() => IsMarket && feedback.Current && current() && !IsDisposed && !_marketMemoryClosed && !_marketGenerationFailed && !IsBusy
            && ReferenceEquals(recovery, _marketRecovery) && (recovery is null ? snapshot is null
                : recovery.TryGetOwnedInputStamp(out var activeCurrent) && ReferenceEquals(snapshot, activeCurrent))
            && ReferenceEquals(editor, _marketEditorScope) && input == _marketInputRevision;
        if (!Current()) return;
        TryPublishStatus(publication, notice, Current, () => feedback.NotifyBackingChanging(nameof(Status)));
    }

    internal bool TryAcknowledgeMarketInputReadFailure(MarketCapturePrefix prefix,
        Exception exactFirstFailure, FormRecoveryFailure[] exactOrderedFailures)
    {
        if (prefix is null) return false;
        return OrderedFailureReaderCustody.TryAcknowledgeFailedBorrow(
            prefix.Recovery, this, prefix.Work, prefix.InputReadBorrow,
            prefix.InputReadReturned, prefix.InputReadKnownFailedReturned,
            prefix.InputReadFailure, exactFirstFailure, exactOrderedFailures,
            () => { prefix.InputReadKnownFailedReturned = true; prefix.InputReadBorrow = null; });
    }

    internal bool TryRelinquishClosedMarketInput(out FormRecoveryClosedSnapshotReceipt? receipt)
    {
        receipt = null;
        return IsMarket && _marketRecovery is { } recovery
            && recovery.TryGetOwnedInputStamp(out var exactCurrent)
            && recovery.TryRelinquishClosedInput(this, exactCurrent, out receipt);
    }
}

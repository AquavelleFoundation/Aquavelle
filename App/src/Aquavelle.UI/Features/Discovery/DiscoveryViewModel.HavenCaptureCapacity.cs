// SPDX-License-Identifier: MPL-2.0
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Features.Discovery;

public partial class DiscoveryViewModel
{
    private static readonly FormRecoveryRetentionPolicy HavenRetention = new(16, 1);
    private readonly FormRecoveryRetentionScope _havenRetentionScope;
    internal FormRecoveryRetentionScope HavenRetentionScope => _havenRetentionScope;

    // Haven has its own exact value/domain owner; publication keeps its whole issued-stamp fence.
    internal sealed record HavenDraftValues(string? Name, string? Description, string? CountryCode, string? Region,
        string? ExperienceType, string? WildlifePolicy, bool NoZooOrCaptiveEntertainment, string? Accessibility,
        string? VisitorGuidance, string? EvidenceCriterion, string? EvidenceDescription, string? EvidenceUrl,
        string? EvidenceLicense, string? PriceText, string? Currency, string? Tags, string? Availability, string? Category,
        bool IsEditing, Guid? EditingId, long? Revision, HavenPlaceCoordinateFacts Coordinates,
        HavenPlaceContextFacts Context, IReadOnlyList<HavenPlaceEvidenceFacts?> Evidence);
    private sealed record HavenHistoryDomain(object Editor, long Actor, CancellationToken Token,
        Aquavelle.Platform.Client.PlatformClient? Client, Aquavelle.Platform.Contracts.AccountDto? Account,
        Aquavelle.Platform.Contracts.ProfileDto? Profile, long ContextVersion, string Gateway,
        FormRecoveryRetentionScope.HistoryUseIdentity Use);
    private HavenHistoryDomain? _havenHistoryDomain;
    private FormRecoverySession<HavenPlaceRawForm>? _havenAcceptedSession;
    private FormRecoverySession<HavenPlaceRawForm>.OwnedInputStamp? _havenAcceptedStamp;
    private HavenDraftValues? _havenAcceptedValues;
    private HavenHistoryDomain PrepareHavenHistoryDomain()
    {
        if (_havenHistoryDomain is { } current && ReferenceEquals(current.Editor, _havenEditorScope)
            && current.Actor == _havenActorRevision && current.Token == ContextToken
            && ReferenceEquals(current.Client, Session.Client) && ReferenceEquals(current.Account, Session.Account)
            && ReferenceEquals(current.Profile, Session.CurrentProfile) && current.ContextVersion == Session.ContextVersion
            && current.Gateway == Session.ConfiguredGateway) return current;
        var next = new HavenHistoryDomain(_havenEditorScope, _havenActorRevision, ContextToken,
            Session.Client, Session.Account, Session.CurrentProfile, Session.ContextVersion, Session.ConfiguredGateway,
            _havenRetentionScope.CreateHistoryUseIdentity(this));
        var previous = _havenRecovery;
        previous?.CloseInput();
        _havenRecovery = null; _havenHistoryDomain = next;
        _havenAcceptedSession = null; _havenAcceptedStamp = null; _havenAcceptedValues = null;
        if (previous is not null)
        {
            try
            {
                if (previous.TryGetOwnedInputStamp(out var closed)) previous.TryRelinquishClosedInput(this, closed, out _);
            }
            catch (Exception error) { HavenClosedSnapshotFailure ??= error; }
        }
        return next;
    }
    private static HavenDraftValues CopyHavenValues(HavenPlaceRawForm raw) => new(raw.Name, raw.Description,
        raw.CountryCode, raw.Region, raw.ExperienceType, raw.WildlifePolicy, raw.NoZooOrCaptiveEntertainment,
        raw.Accessibility, raw.VisitorGuidance, raw.EvidenceCriterion, raw.EvidenceDescription, raw.EvidenceUrl,
        raw.EvidenceLicense, raw.PriceText, raw.Currency, raw.Tags, raw.Availability, raw.Category,
        raw.IsEditing, raw.EditingId, raw.Revision,
        new(raw.Coordinates.Latitude, raw.Coordinates.Longitude, raw.Coordinates.SensitiveCoordinates),
        new(raw.Context.AccountId, raw.Context.ProfileId, raw.Context.Gateway, raw.Context.ContextVersion,
            raw.Context.EditorGeneration, raw.Context.ActorPublicationRevision, raw.Context.ContentLanguage),
        Array.AsReadOnly(raw.Evidence.Select(row => row is null ? null : new HavenPlaceEvidenceFacts(row.Id,
            row.Criterion, row.Description, row.SourceUrl, row.License, row.ObservedAtUtc, row.ExpiresAtUtc)).ToArray()));
    private static bool SameHavenCoordinate(double? left, double? right) => left is { } value
        ? right is { } observed && BitConverter.DoubleToInt64Bits(value) == BitConverter.DoubleToInt64Bits(observed) : right is null;
    private static bool SameHavenTime(DateTimeOffset left, DateTimeOffset right) => left.Ticks == right.Ticks && left.Offset == right.Offset;
    private static bool SameHavenTime(DateTimeOffset? left, DateTimeOffset? right) => left is { } value
        ? right is { } observed && SameHavenTime(value, observed) : right is null;
    private static bool SameHavenValues(HavenDraftValues left, HavenDraftValues right)
    {
        if (left.Name != right.Name || left.Description != right.Description || left.CountryCode != right.CountryCode
            || left.Region != right.Region || left.ExperienceType != right.ExperienceType || left.WildlifePolicy != right.WildlifePolicy
            || left.NoZooOrCaptiveEntertainment != right.NoZooOrCaptiveEntertainment || left.Accessibility != right.Accessibility
            || left.VisitorGuidance != right.VisitorGuidance || left.EvidenceCriterion != right.EvidenceCriterion
            || left.EvidenceDescription != right.EvidenceDescription || left.EvidenceUrl != right.EvidenceUrl
            || left.EvidenceLicense != right.EvidenceLicense || left.PriceText != right.PriceText || left.Currency != right.Currency
            || left.Tags != right.Tags || left.Availability != right.Availability || left.Category != right.Category
            || left.IsEditing != right.IsEditing || left.EditingId != right.EditingId || left.Revision != right.Revision
            || left.Context != right.Context || left.Coordinates.SensitiveCoordinates != right.Coordinates.SensitiveCoordinates
            || !SameHavenCoordinate(left.Coordinates.Latitude, right.Coordinates.Latitude)
            || !SameHavenCoordinate(left.Coordinates.Longitude, right.Coordinates.Longitude)
            || left.Evidence.Count != right.Evidence.Count) return false;
        for (var i = 0; i < left.Evidence.Count; i++)
        {
            var a = left.Evidence[i]; var b = right.Evidence[i];
            if (a is null ? b is not null : b is null || a.Id != b.Id || a.Criterion != b.Criterion || a.Description != b.Description
                || a.SourceUrl != b.SourceUrl || a.License != b.License || !SameHavenTime(a.ObservedAtUtc, b.ObservedAtUtc)
                || !SameHavenTime(a.ExpiresAtUtc, b.ExpiresAtUtc)) return false;
        }
        return true;
    }

    // Passive actual roots; the common Scope alone owns admission and capacity.
    internal sealed class HavenCapturePrefix(FormRecoverySession<HavenPlaceRawForm> recovery,
        FormRecoverySession<HavenPlaceRawForm>.OwnedInputStamp inputStamp, HavenDraftValues values, HavenCapturePrefix? previous)
    {
        internal FormRecoverySession<HavenPlaceRawForm> Recovery { get; } = recovery;
        internal FormRecoverySession<HavenPlaceRawForm>.OwnedInputStamp InputStamp { get; } = inputStamp;
        internal HavenDraftValues Values { get; } = values;
        internal FormRecoverySession<HavenPlaceRawForm>.SnapshotBorrow? InputReadBorrow;
        internal bool InputReadAttempted, InputReadReturned, InputReadKnownFailedReturned;
        internal Exception? InputReadFailure, InputReadFailureReportingFailure, InputReadBorrowFailure, InputReadBorrowReportingFailure;
        internal HavenCapturePrefix? Previous { get; set; } = previous;
        internal FormRecoverySession<HavenPlaceRawForm>.CaptureAdmission? Admission;
        internal HavenPlaceSubmission? Work;
        internal Exception? FirstFailure;
        internal Exception? BookkeepingFailure;
    }
    private HavenCapturePrefix? _havenCaptureOwners, _havenAdmissionFailure;

    private HavenPlaceSubmission? CaptureBoundedHavenSubmission(FeaturePublication publication, HavenDraftValues values, out bool capacityRefused)
    {
        capacityRefused = false;
        if (_havenAdmissionFailure is not null) return null; // No fresh prefix or probe after an unreturned admission.
        var recovery = _havenRecovery!;
        if (!ReferenceEquals(_havenAcceptedSession, recovery) || !ReferenceEquals(_havenAcceptedValues, values)
            || _havenAcceptedStamp is not { } accepted || !recovery.TryGetOwnedInputStamp(out var input)
            || accepted.InputVersion != input.InputVersion)
            throw new InvalidOperationException("The original Haven accepted values are unavailable.");
        var prefix = new HavenCapturePrefix(recovery, input, values, _havenCaptureOwners);
        _havenCaptureOwners = prefix; // Independent values/stamp/session before common admission.
        var admissionReturned = false;
        try
        {
            var admitted = recovery.TryAdmitSubmission(out prefix.Admission);
            admissionReturned = true;
            if (!admitted)
            {
                if (ReferenceEquals(_havenCaptureOwners, prefix)) _havenCaptureOwners = prefix.Previous;
                capacityRefused = true; return null; // Only this actual uncharged preparation is removed.
            }
            var admission = prefix.Admission!;
            recovery.BeginReceiverConstruction(admission);
            var work = new HavenPlaceSubmission(publication, recovery, prefix.InputStamp, prefix.Values,
                Session.Client, Session.Account, Session.CurrentProfile, _havenEditorScope, _editingPlace, ContextToken, Fingerprint());
            prefix.Work = work; // Direct actual work before common capture, list insertion or reporting.
            work.CaptureAdmission = admission;
            work.Action = recovery.CaptureSubmission(admission, work);
            work.CapturePrefix = prefix;
            ReadHavenInputOnce(prefix);
            if (work.OriginalClient is { } client)
            {
                work.CleanSaveReturns = recovery.PrepareReturnFacts(work.Action, 1);
                recovery.RegisterRequiredReturn(work.CleanSaveReturns, 0, client, FormRecoveryReturnKind.ActualTask);
            }
            _havenSubmissions.Add(work);
            return work;
        }
        catch (Exception error)
        {
            prefix.FirstFailure ??= error; // Raw original FIRST before every fallible report/collector.
            if (!admissionReturned) _havenAdmissionFailure = prefix;
            var work = prefix.Work;
            work?.RecordFailure(recovery, error);
            if (prefix.Admission is { } admission && work?.Action is null)
            {
                try { recovery.RecordConstructionFailure(admission, (object?)work ?? this, error); }
                catch (Exception bookkeeping)
                {
                    prefix.BookkeepingFailure ??= bookkeeping;
                    work?.RecordFailure(recovery, bookkeeping);
                }
            }
            throw;
        }
    }

    private void ReadHavenInputOnce(HavenCapturePrefix prefix)
    {
        var work = prefix.Work!;
        if (!ReferenceEquals(prefix.Recovery, _havenRecovery) || !ReferenceEquals(work.CapturePrefix, prefix)
            || !ReferenceEquals(work.InputStamp, prefix.InputStamp) || !ReferenceEquals(work.Values, prefix.Values)
            || prefix.InputReadAttempted || prefix.InputReadBorrow is not null || prefix.InputReadReturned)
            throw new InvalidOperationException("The original Haven reader is once-only.");
        prefix.InputReadAttempted = true;
        if (!prefix.Recovery.TryBorrowCapturedSnapshot(work.Action, this, work, out var borrow))
            throw new InvalidOperationException("The original Haven captured input was not received.");
        prefix.InputReadBorrow = borrow;
        try
        {
            var snapshot = borrow.Snapshot;
            if (snapshot.InputVersion != prefix.InputStamp.InputVersion
                || !SameHavenValues(CopyHavenValues(snapshot.ImmutablePayload.ImmutableRawInput), prefix.Values))
                throw new InvalidOperationException("The original Haven captured values differ from its prefix.");
            if (!prefix.Recovery.TryReturnSnapshotBorrow(borrow, this, work))
                throw new InvalidOperationException("The original Haven reader remains held.");
            prefix.InputReadReturned = true; prefix.InputReadBorrow = null;
        }
        catch (Exception error)
        {
            prefix.InputReadFailure ??= error;
            try { prefix.InputReadFailureReportingFailure = work.RecordFailure(work, error); }
            catch (Exception reporting) { prefix.InputReadFailureReportingFailure = reporting; }
            prefix.BookkeepingFailure ??= prefix.InputReadFailureReportingFailure;
            try { prefix.Recovery.RecordSnapshotBorrowFailure(borrow, work, error); }
            catch (Exception bookkeeping)
            {
                prefix.InputReadBorrowFailure ??= bookkeeping; prefix.BookkeepingFailure ??= bookkeeping;
                try { prefix.InputReadBorrowReportingFailure = work.RecordFailure(prefix.Recovery, bookkeeping); }
                catch (Exception reporting) { prefix.InputReadBorrowReportingFailure = reporting; }
            }
            throw;
        }
    }

    private bool RefuseHavenAdmissionFailure(FeaturePublication publication, Func<bool> current)
    {
        if (_havenAdmissionFailure is not { } held) return false;
        FirstHavenCaptureFailure ??= held.FirstFailure;
        HavenCaptureFailure ??= held.FirstFailure; // Keep a distinct genuine current copy error B.
        PublishHavenCaptureFeedback(publication, current, AppText.Get("ui.form.custody.held"));
        return true; // No repeated throw, previous actor detail, raw recopy or new admission probe.
    }

    private void PublishHavenCaptureFeedback(FeaturePublication publication, Func<bool> current, string notice)
    {
        var feedback = CaptureRead(nameof(Status), nameof(IsBusy), nameof(IsEditing), nameof(Name), nameof(Description),
            nameof(CountryCode), nameof(Region), nameof(ExperienceType), nameof(WildlifePolicy), nameof(NoZooOrCaptiveEntertainment),
            nameof(Accessibility), nameof(VisitorGuidance), nameof(EvidenceCriterion), nameof(EvidenceDescription),
            nameof(EvidenceUrl), nameof(EvidenceLicense), nameof(PriceText), nameof(Currency), nameof(Tags), nameof(Availability),
            nameof(Category), nameof(Place));
        feedback.WatchRows(DraftEvidence, () => DraftEvidence);
        var recovery = _havenRecovery;
        var snapshot = recovery is not null && recovery.TryGetOwnedInputStamp(out var capturedCurrent) ? capturedCurrent : null;
        var editor = _havenEditorScope; var generation = _havenEditorGeneration; var actor = _havenActorRevision;
        var editingPlace = _editingPlace; var id = _editingId; var revision = _revision;
        var captureFailure = HavenCaptureFailure;
        bool Current() => feedback.Current && current() && !IsDisposed && !_havenMemoryClosed && !_havenGenerationFailed
            && !IsBusy && ReferenceEquals(recovery, _havenRecovery) && (recovery is null ? snapshot is null
                : recovery.TryGetOwnedInputStamp(out var activeCurrent) && ReferenceEquals(snapshot, activeCurrent))
            && ReferenceEquals(editor, _havenEditorScope) && generation == _havenEditorGeneration && actor == _havenActorRevision
            && ReferenceEquals(editingPlace, _editingPlace) && id == _editingId && revision == _revision
            && ReferenceEquals(captureFailure, HavenCaptureFailure);
        if (!Current()) return;
        TryPublishStatus(publication, notice, Current, () => feedback.NotifyBackingChanging(nameof(Status)));
    }

    internal bool TryAcknowledgeHavenInputReadFailure(HavenCapturePrefix prefix,
        Exception exactFirstFailure, FormRecoveryFailure[] exactOrderedFailures)
    {
        if (prefix is null) return false;
        return OrderedFailureReaderCustody.TryAcknowledgeFailedBorrow(
            prefix.Recovery, this, prefix.Work, prefix.InputReadBorrow,
            prefix.InputReadReturned, prefix.InputReadKnownFailedReturned,
            prefix.InputReadFailure, exactFirstFailure, exactOrderedFailures,
            () => { prefix.InputReadKnownFailedReturned = true; prefix.InputReadBorrow = null; });
    }

    internal bool TryRelinquishClosedHavenInput(out FormRecoveryClosedSnapshotReceipt? receipt)
    {
        receipt = null;
        return !IsMarket && _havenRecovery is { } recovery
            && recovery.TryGetOwnedInputStamp(out var exactCurrent)
            && recovery.TryRelinquishClosedInput(this, exactCurrent, out receipt);
    }
}

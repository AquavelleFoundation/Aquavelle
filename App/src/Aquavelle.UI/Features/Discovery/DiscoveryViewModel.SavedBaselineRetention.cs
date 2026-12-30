// SPDX-License-Identifier: MPL-2.0
using System.Text;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;
using Innvt.Framework.Abstractions.Recovery;

namespace Aquavelle.UI.Features.Discovery;

public partial class DiscoveryViewModel
{
    private object? _marketSaveSetupBorrow, _havenSaveSetupBorrow, _discoveryEditorBorrow;
    private bool _retiringMarketSaves, _retiringHavenSaves;

    // These are the original whole-call/read owners, not a Task-derived release grant.
    private bool SavedBaselineCutAvailable() => !IsDisposed && !IsBusy && !HasRequestBorrow
        && Session.IsContextReady && !Session.IsChangingContext && OperationFailure is null && Session.OperationFailure is null
        && _marketSaveSetupBorrow is null && _havenSaveSetupBorrow is null && _discoveryEditorBorrow is null;

    private static string SavedText(string value) => value.Trim().Normalize(NormalizationForm.FormC);
    private static string? SavedOptionalText(string? value) => string.IsNullOrWhiteSpace(value) ? null : SavedText(value);
    private static string SavedLanguage(string value) => LocaleRules.NormalizeLanguageTag(SavedText(value));
    private static InvalidDataException RejectedSavedBaseline() => new(AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"));
    private static bool SavedIdentity(Guid id, long revision, Guid? target, long? expected) => id != Guid.Empty && revision > 0
        && (target is null ? revision == 1 : id == target && expected is > 0 && revision - 1 == expected);

    // Compare the response to this actual request. Server eligibility/curation/legal policy stays on Server.
    private static void RequireReturnedMarketBaseline(MarketListingSubmission work, ListingDto item)
    {
        try
        {
            var input = work.ParsedRequest ?? throw RejectedSavedBaseline();
            if (!SavedIdentity(item.Id, item.Revision, work.Values.EditingId, input.ExpectedRevision)
                || work.OriginalProfile is not { Id: var actor } || actor == Guid.Empty || item.OwnerProfileId != actor
                || item.Title != SavedText(input.Title) || item.Description != SavedText(input.Description)
                || item.Category != input.Category || item.CountryCode != input.CountryCode.ToUpperInvariant()
                || item.Region != SavedText(input.Region) || item.Price != input.Price || item.Currency != input.Currency
                || item.Language != SavedLanguage(input.Language) || item.Availability != input.Availability
                || item.Status != "draft" || item.Eligibility != "pending-review" || item.Product is null || input.Product is null
                || item.Product.Name != SavedText(input.Product.Name)
                || item.Product.ScientificName != SavedOptionalText(input.Product.ScientificName)
                || item.Product.RegulatoryIdentifier != SavedOptionalText(input.Product.RegulatoryIdentifier)
                || item.Tags is null || input.Tags is null
                || !item.Tags.SequenceEqual(input.Tags.Select(SavedText).Distinct(StringComparer.OrdinalIgnoreCase)))
                throw RejectedSavedBaseline();
        }
        catch { work.ResponseRejected = true; throw; }
    }

    private static void RequireReturnedHavenBaseline(HavenPlaceSubmission work, PlaceDto item)
    {
        try
        {
            var input = work.ParsedRequest ?? throw RejectedSavedBaseline();
            if (!SavedIdentity(item.Id, item.Revision, work.Values.EditingId, input.ExpectedRevision)
                || work.OriginalProfile is not { Id: var actor } || actor == Guid.Empty || item.HostProfileId != actor
                || item.Name != SavedText(input.Name) || item.Description != SavedText(input.Description)
                || item.CountryCode != input.CountryCode.ToUpperInvariant() || item.Region != SavedText(input.Region)
                || item.Latitude != input.Latitude || item.Longitude != input.Longitude
                || item.Latitude is { } latitude && !double.IsFinite(latitude)
                || item.Longitude is { } longitude && !double.IsFinite(longitude)
                || item.SensitiveCoordinates != input.SensitiveCoordinates || item.ExperienceType != input.ExperienceType
                || item.WildlifePolicy != SavedText(input.WildlifePolicy)
                || item.NoZooOrCaptiveEntertainment != input.NoZooOrCaptiveEntertainment
                || item.Accessibility != SavedText(input.Accessibility) || item.VisitorGuidance != SavedText(input.VisitorGuidance)
                || item.Language != SavedLanguage(input.Language) || item.Status != "draft"
                || item.CurationStatus != "pending-review" || item.CurationReason is null
                || !SavedEvidenceMatches(input.Evidence, item.Evidence)) throw RejectedSavedBaseline();
        }
        catch { work.ResponseRejected = true; throw; }
    }

    // Npgsql10's PgTimestamp wire conversion drops sub-microsecond ticks relative to 2000-01-01.
    // https://github.com/npgsql/npgsql/blob/v10.0.3/src/Npgsql/Internal/Converters/Temporal/PgTimestamp.cs
    private static long SavedEvidenceTicks(DateTimeOffset value)
    {
        var ticks = value.UtcTicks;
        if (ticks == DateTimeOffset.MinValue.UtcTicks || ticks == DateTimeOffset.MaxValue.UtcTicks) return ticks;
        const long postgresEpoch = 630822816000000000L;
        return (ticks - postgresEpoch) / 10 * 10 + postgresEpoch;
    }
    private static bool SavedEvidenceTime(DateTimeOffset expected, DateTimeOffset actual) => actual.UtcTicks == SavedEvidenceTicks(expected);
    private static bool SavedEvidenceTime(DateTimeOffset? expected, DateTimeOffset? actual) => expected is { } value
        ? actual is { } received && SavedEvidenceTime(value, received) : actual is null;
    private static bool SavedEvidenceMatches(PlaceEvidenceDto[]? submitted, PlaceEvidenceDto[]? received)
    {
        if (submitted is null || received is null || submitted.Length == 0 || submitted.Length != received.Length
            || received.Any(row => row is null || row.Id == Guid.Empty)
            || received.Select(row => row.Id).Distinct().Count() != received.Length) return false;
        var matched = new bool[received.Length];
        foreach (var row in submitted)
        {
            if (row is null) return false;
            var found = false;
            for (var index = 0; index < received.Length; index++)
            {
                if (matched[index]) continue;
                var value = received[index];
                if (value.Criterion != row.Criterion || value.Description != SavedText(row.Description)
                    || value.SourceUrl != new Uri(row.SourceUrl, UriKind.Absolute).AbsoluteUri || value.License != SavedText(row.License)
                    || !SavedEvidenceTime(row.ObservedAtUtc, value.ObservedAtUtc)
                    || !SavedEvidenceTime(row.ExpiresAtUtc, value.ExpiresAtUtc)) continue;
                matched[index] = true; found = true; break;
            }
            if (!found) return false;
        }
        return true;
    }

    private static bool SharesListingValue(ListingDto? value, ListingDto original) => value is not null
        && (ReferenceEquals(value, original) || original.Product is not null && ReferenceEquals(value.Product, original.Product)
            || original.Tags is { Length: > 0 } && ReferenceEquals(value.Tags, original.Tags));
    private static bool SharesPlaceValue(PlaceDto? value, PlaceDto original) => value is not null
        && (ReferenceEquals(value, original) || original.Evidence is { Length: > 0 } && ReferenceEquals(value.Evidence, original.Evidence)
            || value.Evidence is { Length: > 0 } && original.Evidence is { Length: > 0 }
                && value.Evidence.Any(row => original.Evidence.Any(prior => ReferenceEquals(prior, row))));

    private bool BorrowsReturnedMarket(MarketListingSubmission work, ListingDto returned) =>
        ReferenceEquals(SaveDraftCommand.ExecutionTask, work.CommandTask)
        || _editingId == returned.Id && _revision == returned.Revision
        || SharesListingValue(Listing, returned) || Listings.Any(value => SharesListingValue(value, returned))
        || _marketSubmissions.Any(other => !ReferenceEquals(other, work) && SharesListingValue(other.ReturnedValue, returned));
    private bool BorrowsReturnedHaven(HavenPlaceSubmission work, PlaceDto returned) =>
        ReferenceEquals(SaveDraftCommand.ExecutionTask, work.CommandTask)
        || _editingId == returned.Id && _revision == returned.Revision
        || SharesPlaceValue(Place, returned) || SharesPlaceValue(_editingPlace, returned)
        || Places.Any(value => SharesPlaceValue(value, returned))
        || DraftEvidence.Any(row => returned.Evidence.Any(prior => ReferenceEquals(prior, row)))
        || _havenSubmissions.Any(other => !ReferenceEquals(other, work)
            && (SharesPlaceValue(other.ReturnedValue, returned) || SharesPlaceValue(other.OriginalEditingPlace, returned)
                || SharesPlaceValue(other.ExpectedEditingPlace, returned)));

    private bool MarketSaveCutAvailable() => IsMarket && !_marketMemoryClosed && SavedBaselineCutAvailable()
        && !_marketSubmissions.Any(work => work.ProducerTask is { IsCompleted: false } || work.CommandTask is { IsCompleted: false })
        && !_marketEligibilityReads.Any(work => work.ProducerTask is { IsCompleted: false })
        && LoadEligibilityCommand.ExecutionTask is not { IsCompleted: false };
    private bool HavenSaveCutAvailable() => IsHaven && !_havenMemoryClosed && SavedBaselineCutAvailable()
        && !_havenSubmissions.Any(work => work.ProducerTask is { IsCompleted: false } || work.CommandTask is { IsCompleted: false });

    // Exact actual return observations; the status checks only keep this UI cutpoint nonblocking.
    private static bool JoinCleanMarketSave(MarketListingSubmission work, out ListingDto returned)
    {
        returned = null!;
        if (!work.CapturePrefix.InputReadReturned || work.CapturePrefix.InputReadBorrow is not null
            || work.FirstFailure is not null || work.BookkeepingFailure is not null || work.ResponseRejected
            || !work.ReturnObserved || work.ReturnedValue is not { } value || !ReferenceEquals(work.SavedBaselineAcknowledgement, value)
            || work.CleanSaveReturns is null || work.ProducerTask is not { IsCompletedSuccessfully: true } full
            || work.CommandTask is not { IsCompletedSuccessfully: true } command || work.SendTask is not { IsCompletedSuccessfully: true } send) return false;
        full.GetAwaiter().GetResult(); command.GetAwaiter().GetResult();
        if (!ReferenceEquals(send.GetAwaiter().GetResult(), value)) return false;
        RequireReturnedMarketBaseline(work, value); returned = value; return true;
    }
    private static bool JoinCleanHavenSave(HavenPlaceSubmission work, out PlaceDto returned)
    {
        returned = null!;
        if (!work.CapturePrefix.InputReadReturned || work.CapturePrefix.InputReadBorrow is not null
            || work.FirstFailure is not null || work.BookkeepingFailure is not null || work.ResponseRejected
            || !work.ReturnObserved || work.ReturnedValue is not { } value || !ReferenceEquals(work.SavedBaselineAcknowledgement, value)
            || work.CleanSaveReturns is null || work.ProducerTask is not { IsCompletedSuccessfully: true } full
            || work.CommandTask is not { IsCompletedSuccessfully: true } command || work.SendTask is not { IsCompletedSuccessfully: true } send) return false;
        full.GetAwaiter().GetResult(); command.GetAwaiter().GetResult();
        if (!ReferenceEquals(send.GetAwaiter().GetResult(), value)) return false;
        RequireReturnedHavenBaseline(work, value); returned = value; return true;
    }

    private void ReleaseConsumedHavenInputBorrows()
    {
        foreach (var work in _havenSubmissions)
        {
            if (work.OriginalEditingPlace is null) continue;
            try
            {
                if (!JoinCleanHavenSave(work, out var returned) || !HavenSaveCutAvailable()
                    || !ReferenceEquals(work.ExpectedEditingPlace, returned)) continue;
                // The parsed request consumed independent Values.Coordinates, then a validated newer baseline
                // replaced ExpectedEditingPlace. Only this ended input pointer is cut. Current command,
                // Values, ExpectedEditingPlace and the borrower's own retained frame are untouched.
                work.ReleaseConsumedEditingPlace();
            }
            catch (Exception error) { work.RecordFailure(this, error); }
        }
    }

    // Later deliberate Save is the consumer; no task continuation/reset/clear calls either method.
    private void RetireCompletedMarketSaves()
    {
        if (_retiringMarketSaves || !MarketSaveCutAvailable()) return;
        _retiringMarketSaves = true;
        try
        {
            for (var index = 0; index < _marketSubmissions.Count; index++)
            {
                var work = _marketSubmissions[index];
                MarketCapturePrefix? child = null, prefix = _marketCaptureHead;
                while (prefix is not null && !ReferenceEquals(prefix.Work, work)) { child = prefix; prefix = prefix.Previous; }
                if (prefix is null || prefix.FirstFailure is not null || prefix.BookkeepingFailure is not null) continue;
                var predecessor = prefix.Previous; var rewired = false;
                void RestoreUncutPrefix()
                {
                    if (!rewired || work.Action.IsExplicitlyRetired) return;
                    if (child is null) _marketCaptureHead = prefix; else child.Previous = prefix;
                    rewired = false;
                }
                try
                {
                    if (!JoinCleanMarketSave(work, out var returned) || BorrowsReturnedMarket(work, returned)) continue;
                    var facts = work.CleanSaveReturns!;
                    if (!work.Recovery.ObserveRequiredReturn(facts, 0, returned)
                        || !work.Recovery.ObserveFullReturn(facts, work.ProducerTask!)
                        || !work.Recovery.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn,
                            returned, work.SavedBaselineAcknowledgement!, null, Array.Empty<FormRecoveryFailure>(), out var prepared)) continue;
                    if (!MarketSaveCutAvailable() || BorrowsReturnedMarket(work, returned)
                        || work.FirstFailure is not null || work.BookkeepingFailure is not null) continue;
                    if (child is null) _marketCaptureHead = predecessor; else child.Previous = predecessor;
                    rewired = true;
                    if (!work.Recovery.ConfirmOriginalBorrowRelease(prepared!, this) || !work.Recovery.TryCommitRetirement(prepared!, out _))
                    { RestoreUncutPrefix(); continue; }
                    _marketSubmissions.RemoveAt(index--);
                }
                catch (Exception error)
                { RestoreUncutPrefix(); work.RecordFailure(this, error); prefix.BookkeepingFailure ??= work.BookkeepingFailure; }
            }
        }
        finally { _retiringMarketSaves = false; }
    }

    private void RetireCompletedHavenSaves()
    {
        if (_retiringHavenSaves || !HavenSaveCutAvailable()) return;
        _retiringHavenSaves = true;
        try
        {
            ReleaseConsumedHavenInputBorrows();
            for (var index = 0; index < _havenSubmissions.Count; index++)
            {
                var work = _havenSubmissions[index];
                HavenCapturePrefix? child = null, prefix = _havenCaptureOwners;
                while (prefix is not null && !ReferenceEquals(prefix.Work, work)) { child = prefix; prefix = prefix.Previous; }
                if (prefix is null || prefix.FirstFailure is not null || prefix.BookkeepingFailure is not null) continue;
                var predecessor = prefix.Previous; var rewired = false;
                void RestoreUncutPrefix()
                {
                    if (!rewired || work.Action.IsExplicitlyRetired) return;
                    if (child is null) _havenCaptureOwners = prefix; else child.Previous = prefix;
                    rewired = false;
                }
                try
                {
                    if (!JoinCleanHavenSave(work, out var returned) || BorrowsReturnedHaven(work, returned)) continue;
                    var facts = work.CleanSaveReturns!;
                    if (!work.Recovery.ObserveRequiredReturn(facts, 0, returned)
                        || !work.Recovery.ObserveFullReturn(facts, work.ProducerTask!)
                        || !work.Recovery.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn,
                            returned, work.SavedBaselineAcknowledgement!, null, Array.Empty<FormRecoveryFailure>(), out var prepared)) continue;
                    if (!HavenSaveCutAvailable() || BorrowsReturnedHaven(work, returned)
                        || work.FirstFailure is not null || work.BookkeepingFailure is not null) continue;
                    if (child is null) _havenCaptureOwners = predecessor; else child.Previous = predecessor;
                    rewired = true;
                    if (!work.Recovery.ConfirmOriginalBorrowRelease(prepared!, this) || !work.Recovery.TryCommitRetirement(prepared!, out _))
                    { RestoreUncutPrefix(); continue; }
                    _havenSubmissions.RemoveAt(index--);
                }
                catch (Exception error)
                { RestoreUncutPrefix(); work.RecordFailure(this, error); prefix.BookkeepingFailure ??= work.BookkeepingFailure; }
            }
        }
        finally { _retiringHavenSaves = false; }
    }
}

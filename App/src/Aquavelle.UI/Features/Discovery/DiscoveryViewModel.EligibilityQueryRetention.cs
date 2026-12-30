// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Innvt.Framework.Abstractions.Recovery;

namespace Aquavelle.UI.Features.Discovery;

public partial class DiscoveryViewModel
{
    private object? _marketEligibilitySetupBorrow;
    private object _marketEligibilityPublicationInput = new();
    private bool _retiringEligibilityQueries;
    private static string EligibilityResultJson(ListingEligibilityDto result) =>
        JsonSerializer.Serialize(result, DraftJsonContext.Default.ListingEligibilityDto);

    private static void RejectEligibilityResponse(MarketEligibilityRead work)
    {
        work.ResponseRejected = true; // Before error localization/allocation or any result/proof mutation.
        throw new InvalidDataException(AppText.Get("ui.market.proof.revision.changed"));
    }
    private static void RequireReturnedEligibilityShape(MarketEligibilityRead work, ListingEligibilityDto result)
    {
        if (work.Values.EditingId is not { } id || id == Guid.Empty || work.Values.Revision is not > 0
            || result.ListingId != id || result.ListingRevision != work.Values.Revision
            || result.Outcome is null || result.Reason is null
            || result.RequiredEvidenceKinds is null || result.RequiredEvidenceKinds.Length > 20
            || result.RequiredEvidenceKinds.Any(kind => kind is null)
            || result.Evidence is null || result.Evidence.Length > 20
            || result.Evidence.Any(row => row is null || row.Id == Guid.Empty || row.MediaId == Guid.Empty
                || row.Kind is null || row.Description is null)
            || result.Evidence.Select(row => row.Id).Distinct().Count() != result.Evidence.Length
            || result.PolicySources is null || result.PolicySources.Length > 10
            || result.PolicySources.Any(row => row is null || row.Url is null || row.Title is null || row.License is null))
            RejectEligibilityResponse(work);
        // This acknowledges received data only. Policy choice, duplicates, freshness, expired proof,
        // dates/rounding, outcome labels and legal/publication approval remain Server facts/authority.
    }
    private static bool SharesEligibilityValue(ListingEligibilityDto? current, ListingEligibilityDto returned) => current is not null
        && (ReferenceEquals(current, returned)
            || current.RequiredEvidenceKinds is { Length: > 0 } kinds && ReferenceEquals(kinds, returned.RequiredEvidenceKinds)
            || current.Evidence is { Length: > 0 } evidence && (ReferenceEquals(evidence, returned.Evidence)
                || evidence.Any(row => row is not null && returned.Evidence.Any(old => ReferenceEquals(old, row))))
            || current.PolicySources is { Length: > 0 } sources && (ReferenceEquals(sources, returned.PolicySources)
                || sources.Any(row => row is not null && returned.PolicySources.Any(old => ReferenceEquals(old, row)))));
    private bool BorrowsEligibilityResult(MarketEligibilityRead work, ListingEligibilityDto returned) =>
        ReferenceEquals(LoadEligibilityCommand.ExecutionTask, work.CommandTask)
        || SharesEligibilityValue(Eligibility, returned)
        || _marketEligibilityReads.Any(other => !ReferenceEquals(other, work) && SharesEligibilityValue(other.ReturnedValue, returned));

    private bool EligibilityQueryCutAvailable() => IsMarket && _marketEligibilitySetupBorrow is null && MarketSaveCutAvailable()
        && !_marketEligibilityReads.Any(work => work.CommandTask is { IsCompleted: false });

    // Only a later explicit reload calls this. Already-entered/unprepared and unknown frames stay held.
    private void RetireCompletedEligibilityQueries()
    {
        if (_retiringEligibilityQueries || !EligibilityQueryCutAvailable()) return;
        _retiringEligibilityQueries = true;
        try
        {
            for (var index = 0; index < _marketEligibilityReads.Count; index++)
            {
                var work = _marketEligibilityReads[index];
                if (!work.CapturePrefix.InputReadReturned || work.CapturePrefix.InputReadBorrow is not null
                    || work.FirstFailure is not null || work.BookkeepingFailure is not null || work.ResponseRejected
                    || !work.ReturnObserved || work.ReturnedValue is not { } returned
                    || !ReferenceEquals(work.InstalledResultAcknowledgement, returned) || work.InstalledProofBaseline is null
                    || work.ValidatedResultJson is null || work.CleanQueryReturns is not { } facts
                    || work.ProducerTask is not { IsCompletedSuccessfully: true } full
                    || work.CommandTask is not { IsCompletedSuccessfully: true } command
                    || work.QueryTask is not { IsCompletedSuccessfully: true } query
                    || BorrowsEligibilityResult(work, returned)) continue;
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
                    full.GetAwaiter().GetResult(); command.GetAwaiter().GetResult();
                    if (!ReferenceEquals(query.GetAwaiter().GetResult(), returned)
                        || work.ValidatedResultJson != EligibilityResultJson(returned)) continue;
                    RequireReturnedEligibilityShape(work, returned);
                    if (!work.Recovery.ObserveRequiredReturn(facts, 0, returned)
                        || !work.Recovery.ObserveFullReturn(facts, full)
                        || !work.Recovery.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn,
                            returned, work.InstalledResultAcknowledgement!, null, Array.Empty<FormRecoveryFailure>(), out var prepared)) continue;
                    if (!EligibilityQueryCutAvailable() || BorrowsEligibilityResult(work, returned)
                        || work.FirstFailure is not null || work.BookkeepingFailure is not null
                        || work.ValidatedResultJson != EligibilityResultJson(returned)) continue;
                    if (child is null) _marketCaptureHead = predecessor; else child.Previous = predecessor;
                    rewired = true;
                    if (!work.Recovery.ConfirmOriginalBorrowRelease(prepared!, this)
                        || !work.Recovery.TryCommitRetirement(prepared!, out _))
                    { RestoreUncutPrefix(); continue; }
                    _marketEligibilityReads.RemoveAt(index--);
                }
                catch (Exception error) { RestoreUncutPrefix(); work.HoldRetirementFailure(error); }
            }
        }
        finally { _retiringEligibilityQueries = false; }
    }
}

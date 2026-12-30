// SPDX-License-Identifier: MPL-2.0
using System.Text;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;
using Innvt.Framework.Abstractions.Recovery;

namespace Aquavelle.UI.Features.Community;

public partial class CommunityViewModel
{
    private object? _postSetupBorrow;
    private bool _retiringPostSaves;

    // Exact reached Server post contract; raw tolerance precedes Trim/NFC and the final text limit.
    // Keep the submitted editor/raw literal. This is not publication, membership or family authority.
    private static string NormalizeSubmittedPostBody(string? raw)
    {
        raw ??= "";
        if (!UnicodeLimits.Fits(raw, 5100, 20400))
            throw new ArgumentException(AppText.Get("ui.the.post.exceeds.its.character.or.byte.limit"));
        var normalized = raw.Trim().Normalize(NormalizationForm.FormC);
        if (normalized.Length == 0 || normalized.Contains('\0') || !UnicodeLimits.Fits(normalized, 5000, 20000))
            throw new ArgumentException(AppText.Get("ui.the.post.exceeds.its.character.or.byte.limit"));
        return normalized;
    }
    private static string NormalizeSubmittedPostLanguage(string? raw)
    {
        raw ??= "";
        if (!UnicodeLimits.Fits(raw, 355, 912)) throw new ArgumentException(AppText.Get("ui.the.post.exceeds.its.character.or.byte.limit"));
        var normalized = raw.Trim().Normalize(NormalizationForm.FormC);
        if (normalized.Length == 0 || normalized.Contains('\0') || !UnicodeLimits.Fits(normalized, 255, 512)
            || !LocaleRules.IsWellFormedLanguageTag(normalized))
            throw new ArgumentException(AppText.Get("ui.the.post.exceeds.its.character.or.byte.limit"));
        return LocaleRules.NormalizeLanguageTag(normalized);
    }
    private static void RejectReturnedPostBaseline(CommunitySubmission work)
    {
        work.PostResponseRejected = true; // Before fallible localization/allocation or any saved-result catch.
        throw new InvalidDataException(AppText.Get("ui.save.this.exact.draft.before.publication"));
    }
    private static void RequireReturnedPostBaseline(CommunitySubmission work, PostDto returned)
    {
        var raw = work.Values;
        var validRevision = work.PostTargetId is { } target
            ? returned.Id == target && work.PostExpectedRevision is > 0 && returned.Revision > 0
                && returned.Revision - 1 == work.PostExpectedRevision
                && work.PostOriginalCreatedAt is { } created && returned.CreatedAtUtc.UtcTicks == PersistedPostTimeTicks(created)
            : returned.Id != Guid.Empty && returned.Revision == 1;
        if (returned.Id == Guid.Empty || !validRevision || returned.OwnerProfileId != work.OriginalProfile?.Id
            || returned.OwnerProfileId == Guid.Empty || returned.GroupId != raw.GroupId
            || returned.ChannelId != raw.ChannelId || returned.ReplyToId != raw.ReplyToId
            || returned.GroupId == Guid.Empty || returned.ChannelId == Guid.Empty
            || returned.Status != "draft" || work.NormalizedPostBody is null || returned.Body != work.NormalizedPostBody
            || work.NormalizedPostLanguage is null || returned.Language != work.NormalizedPostLanguage)
            RejectReturnedPostBaseline(work);
    }
    // Actual Npgsql10.0.3 wire precision, including signed pre-2000 division and default infinity extrema.
    // The initial POST can return its unrounded live entity; a later PUT reads the persisted instant.
    // https://github.com/npgsql/npgsql/blob/v10.0.3/src/Npgsql/Internal/Converters/Temporal/PgTimestamp.cs
    private static long PersistedPostTimeTicks(DateTimeOffset value)
    {
        var ticks = value.UtcTicks;
        if (ticks == DateTimeOffset.MinValue.UtcTicks || ticks == DateTimeOffset.MaxValue.UtcTicks) return ticks;
        const long postgresEpoch = 630822816000000000L;
        return (ticks - postgresEpoch) / 10 * 10 + postgresEpoch;
    }
    private async Task<PostDto> SendPostAsync(CommunitySubmission work, HttpMethod method, string path, object input)
    {
        work.ParsedRequest = input; RequireOriginalCommunityDestination(work);
        work.PostTargetId = method == HttpMethod.Put ? work.ExpectedDraft!.Id : null;
        work.PostExpectedRevision = input is PostRevisionInput revision ? revision.ExpectedRevision : null;
        work.PostOriginalCreatedAt = method == HttpMethod.Put ? work.ExpectedDraft!.CreatedAtUtc : null;
        try { if (work.CleanPostReturns is { } facts) work.Recovery.BeginRequiredReturn(facts, 0); }
        catch (Exception error) { work.RecordFailure(work.Recovery, error); throw; }
        Task<PostDto> send;
        try { send = work.OriginalClient!.SendAsync<PostDto>(method, path, input, work.OriginalToken); }
        catch (Exception error) { work.RecordFailure(work.OriginalClient!, error); throw; }
        work.SendTask = send; work.PostSendTask = send; // Direct custody before any fallible common bind.
        work.BindPostSend();
        PostDto? returned = null;
        try { returned = await send; }
        catch (Exception error) { work.ObservePostSendFailure(error); }
        if (work.PostSendFailure is null) work.ObserveReturn(returned!); // Exact DTO first, before reports/currentness.
        work.ReportJoinedPostSendFailures();
        if (work.PostSendFailure is { } failure)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return returned!;
    }
    private bool PostRetirementUnborrowed() => !IsDisposed && !_communityClosed && !_communityCountersFailed
        && !IsBusy && _postSetupBorrow is null && _privatePresentationClear is null && !HasRequestBorrow
        // A different live Post request can still hold its earlier ExpectedDraft in its original async stack.
        && !_communitySubmissions.Any(work => work.Kind == CommunityAction.Post
            && (work.ProducerTask is { IsCompleted: false } || work.OriginalRequestTask is { IsCompleted: false }));
    private bool BorrowsReturnedPost(CommunitySubmission work, PostDto returned) => work.PostPublicationBorrowed
        || ReferenceEquals(SavePostDraftCommand.ExecutionTask, work.CommandTask)
        || ReferenceEquals(_draft, returned) || _draft is { } current && current.Id == returned.Id && current.Revision == returned.Revision
        || ReferenceEquals(SelectedPost, returned) || ReferenceEquals(SelectedDraft, returned)
        || Posts.Any(item => ReferenceEquals(item, returned)) || Drafts.Any(item => ReferenceEquals(item, returned))
        || _communitySubmissions.Any(other => !ReferenceEquals(other, work)
            && (ReferenceEquals(other.ExpectedDraft, returned) || ReferenceEquals(other.ReturnedValue, returned)));

    // Only a later deliberate private Post save consumes these original returns.
    // Every other kind, query, publication transfer and failed/unknown original stays held.
    private void RetireCompletedPostSaves()
    {
        if (_retiringPostSaves || !PostRetirementUnborrowed()) return;
        _retiringPostSaves = true;
        try
        {
            for (var index = 0; index < _communitySubmissions.Count; index++)
            {
                var work = _communitySubmissions[index];
                if (work.Kind != CommunityAction.Post || !work.InputReadReturned || work.InputReadBorrow is not null
                    || work.InputReadFailure is not null || work.InputReadBorrowFailure is not null
                    || work.FirstFailure is not null || work.BookkeepingFailure is not null
                    || work.DiagnosticFailure is not null || work.PostResponseRejected || !work.BaselineAdopted
                    || !work.ReturnObserved || work.ReturnedValue is not PostDto returned
                    || !ReferenceEquals(work.SavedPostBaselineAcknowledgement, returned) || work.CleanPostReturns is not { } facts
                    || work.ProducerTask is not { IsCompletedSuccessfully: true } full
                    || work.CommandTask is not { IsCompletedSuccessfully: true } command
                    || work.OriginalRequestTask is not { IsCompletedSuccessfully: true } request
                    || work.PostSendTask is not { IsCompletedSuccessfully: true } send
                    || !ReferenceEquals(work.SendTask, send) || BorrowsReturnedPost(work, returned)) continue;
                CommunityCapturePrefix? child = null, prefix = _communityCaptureOwners;
                while (prefix is not null && !ReferenceEquals(prefix.Work, work)) { child = prefix; prefix = prefix.Previous; }
                if (prefix is null || prefix.FirstFailure is not null || prefix.BookkeepingFailure is not null) continue;
                var predecessor = prefix.Previous; var rewired = false;
                void RestoreUncutPrefix()
                {
                    if (!rewired || work.Action.IsExplicitlyRetired) return;
                    if (child is null) _communityCaptureOwners = prefix; else child.Previous = prefix;
                    rewired = false;
                }
                try
                {
                    request.GetAwaiter().GetResult(); full.GetAwaiter().GetResult(); command.GetAwaiter().GetResult();
                    if (!ReferenceEquals(send.GetAwaiter().GetResult(), returned)) continue;
                    if (!work.Recovery.ObserveRequiredReturn(facts, 0, returned)
                        || !work.Recovery.ObserveFullReturn(facts, full)
                        || !work.Recovery.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn,
                            returned, work.SavedPostBaselineAcknowledgement!, null, Array.Empty<FormRecoveryFailure>(), out var prepared)) continue;
                    if (!PostRetirementUnborrowed() || BorrowsReturnedPost(work, returned) || work.FirstFailure is not null
                        || work.BookkeepingFailure is not null || work.DiagnosticFailure is not null) continue;
                    if (child is null) _communityCaptureOwners = predecessor; else child.Previous = predecessor;
                    rewired = true;
                    if (!work.Recovery.ConfirmOriginalBorrowRelease(prepared!, this)
                        || !work.Recovery.TryCommitRetirement(prepared!, out _))
                    { RestoreUncutPrefix(); continue; }
                    _communitySubmissions.RemoveAt(index--);
                }
                catch (Exception error) { RestoreUncutPrefix(); work.HoldPostRetirementFailure(error); }
            }
        }
        finally { _retiringPostSaves = false; }
    }
}

// SPDX-License-Identifier: MPL-2.0
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Features.Community;

public partial class CommunityViewModel
{
    private static readonly FormRecoveryRetentionPolicy CommunityRetention = new(16, 1);
    private readonly FormRecoveryRetentionScope _communityRetentionScope;
    internal FormRecoveryRetentionScope CommunityRetentionScope => _communityRetentionScope;

    // Passive actual roots only. The common Scope is the sole admission/quota owner.
    private sealed class CommunityCapturePrefix(FormRecoverySession<CommunityRawForm> recovery,
        FormRecoverySession<CommunityRawForm>.OwnedInputStamp inputStamp, CommunityDraftValues values, CommunityCapturePrefix? previous)
    {
        internal FormRecoverySession<CommunityRawForm> Recovery { get; } = recovery;
        internal FormRecoverySession<CommunityRawForm>.OwnedInputStamp InputStamp { get; } = inputStamp;
        internal CommunityDraftValues Values { get; } = values;
        internal CommunityCapturePrefix? Previous { get; set; } = previous;
        internal FormRecoverySession<CommunityRawForm>.CaptureAdmission? Admission;
        internal CommunitySubmission? Work;
        internal Exception? FirstFailure;
        internal Exception? BookkeepingFailure;
    }
    private CommunityCapturePrefix? _communityCaptureOwners, _communityAdmissionFailure;

    private CommunitySubmission? CaptureBoundedCommunitySubmission(CommunityAction kind, FeaturePublication publication,
        out bool capacityRefused)
    {
        capacityRefused = false;
        if (_communityAdmissionFailure is not null) return null; // No new prefix or probe after an unreturned admission.
        var recovery = _communityRecovery!;
        if (!ReferenceEquals(_communityAcceptedSession, recovery) || _communityAcceptedValues is not { } values
            || _communityAcceptedStamp is not { } accepted || !recovery.TryGetOwnedInputStamp(out var input)
            || accepted.InputVersion != input.InputVersion || _communityHistoryDomain is not { } domain
            || !CommunityHistoryDomainCurrent(domain))
            throw new InvalidOperationException("The original Community accepted values are unavailable.");
        var prefix = new CommunityCapturePrefix(recovery, input, values, _communityCaptureOwners);
        _communityCaptureOwners = prefix; // Independent values/issued stamp/session before a possibly throwing common admission.
        var admissionReturned = false;
        try
        {
            var admitted = recovery.TryAdmitSubmission(out prefix.Admission);
            admissionReturned = true;
            if (!admitted)
            {
                // Actual false retained no ticket/frame/receiver. Remove only this uncharged preparation.
                if (ReferenceEquals(_communityCaptureOwners, prefix)) _communityCaptureOwners = prefix.Previous;
                capacityRefused = true; return null;
            }
            var admission = prefix.Admission!;
            recovery.BeginReceiverConstruction(admission);
            var work = new CommunitySubmission(this, publication, kind, recovery,
                prefix.InputStamp, prefix.Values, _communityEditor,
                Session.Client, Session.Account, Session.CurrentProfile, ContextToken, Conversation, People.Selected);
            prefix.Work = work; // Direct actual receiver before common capture, list insertion or diagnostics.
            work.CaptureAdmission = admission;
            work.Action = recovery.CaptureSubmission(admission, work);
            ReadCommunityInputOnce(prefix);
            if (kind == CommunityAction.Post && work.OriginalClient is { } client)
            {
                work.CleanPostReturns = recovery.PrepareReturnFacts(work.Action, 1);
                recovery.RegisterRequiredReturn(work.CleanPostReturns, 0, client, FormRecoveryReturnKind.ActualTask);
            }
            _communitySubmissions.Add(work);
            return work;
        }
        catch (Exception error)
        {
            prefix.FirstFailure ??= error; // Raw original FIRST before every fallible report or collector.
            if (!admissionReturned) _communityAdmissionFailure = prefix;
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

    private void ReadCommunityInputOnce(CommunityCapturePrefix prefix)
    {
        var work = prefix.Work!;
        if (!ReferenceEquals(work.Recovery, prefix.Recovery) || !ReferenceEquals(work.Recovery, _communityRecovery)
            || work.InputReadReturned || work.InputReadBorrow is not null || !ReferenceEquals(work.InputStamp, prefix.InputStamp)
            || !ReferenceEquals(work.Values, prefix.Values))
            throw new InvalidOperationException("The original Community reader is once-only.");
        if (!work.Recovery.TryBorrowCapturedSnapshot(work.Action, this, work, out var borrow))
            throw new InvalidOperationException("The original Community capture was not received.");
        work.InputReadBorrow = borrow; // Actual child FIRST, before every snapshot/raw getter.
        try
        {
            CheckAdmittedCommunityValues(borrow.Snapshot, work.InputStamp, prefix.Values);
            if (!work.Recovery.TryReturnSnapshotBorrow(borrow, this, work))
                throw new InvalidOperationException("The original Community reader remains held.");
            work.InputReadReturned = true; work.InputReadBorrow = null;
        }
        catch (Exception error)
        {
            work.InputReadFailure ??= error; work.RecordFailure(work, error);
            try { work.Recovery.RecordSnapshotBorrowFailure(borrow, work, error); }
            catch (Exception bookkeeping)
            {
                work.InputReadBorrowFailure ??= bookkeeping; prefix.BookkeepingFailure ??= bookkeeping;
                work.RecordFailure(work.Recovery, bookkeeping);
            }
            throw;
        }
    }
    // This synchronous helper ends every captured raw read before returning the actual child.
    // Retained work uses only independently copied product values; failed/unreceived readers stay held.
    private static void CheckAdmittedCommunityValues(FormRecoverySnapshot<CommunityRawForm> snapshot,
        FormRecoverySession<CommunityRawForm>.OwnedInputStamp input, CommunityDraftValues expected)
    {
        var raw = snapshot.ImmutablePayload.ImmutableRawInput;
        if (snapshot.InputVersion != input.InputVersion || raw.GroupName != expected.GroupName
            || raw.GroupDescription != expected.GroupDescription || raw.Visibility != expected.Visibility
            || raw.ChannelName != expected.ChannelName || raw.ChannelDescription != expected.ChannelDescription
            || raw.PostBody != expected.PostBody || raw.MessageBody != expected.MessageBody || raw.InvitationRole != expected.InvitationRole
            || raw.IsReply != expected.IsReply || raw.GroupId != expected.GroupId || raw.GroupRevision != expected.GroupRevision
            || raw.ChannelId != expected.ChannelId || raw.ChannelRevision != expected.ChannelRevision
            || raw.DraftId != expected.DraftId || raw.DraftRevision != expected.DraftRevision
            || raw.ReplyToId != expected.ReplyToId || raw.RecipientId != expected.RecipientId
            || raw.Context.AccountId != expected.Context.AccountId || raw.Context.ProfileId != expected.Context.ProfileId
            || raw.Context.Gateway != expected.Context.Gateway || raw.Context.ContextVersion != expected.Context.ContextVersion
            || raw.Context.EditorGeneration != expected.Context.EditorGeneration || raw.Context.ActorRevision != expected.Context.ActorRevision
            || raw.Context.ContentLanguage != expected.Context.ContentLanguage || raw.DiscussionContext != expected.DiscussionContext
            || (expected.ProjectDiscussion is null ? raw.ProjectDiscussion is not null
                : raw.ProjectDiscussion is not { } project || !expected.ProjectDiscussion.Matches(project)))
            throw new InvalidOperationException("The original Community captured values differ from its prefix.");
    }

    private bool RefuseCommunityAdmissionFailure(FeaturePublication publication, Func<bool> current)
    {
        if (_communityAdmissionFailure is not { } held) return false;
        FirstCommunityCaptureFailure ??= held.FirstFailure;
        CommunityCaptureFailure ??= held.FirstFailure; // Preserve a genuine current copy error instead of hiding it.
        PublishCommunityCaptureFeedback(publication, current, AppText.Get("ui.form.custody.held"));
        return true; // Original failure stays internal: no repeated throw, raw error text, copy or admission probe.
    }

    private void PublishCommunityCaptureFeedback(FeaturePublication publication, Func<bool> current, string notice)
    {
        var feedback = CaptureRead(nameof(Status), nameof(IsBusy), nameof(GroupName), nameof(GroupDescription), nameof(Visibility),
            nameof(ChannelName), nameof(ChannelDescription), nameof(PostBody), nameof(MessageBody), nameof(InvitationRole),
            nameof(Group), nameof(Channel), nameof(IsReply), nameof(SelectedPost), nameof(Conversation),
            nameof(DiscussionContext), nameof(ProjectDiscussion), nameof(ProjectShareExpiry), nameof(ProjectAttachmentChoices));
        feedback.Watch(People, nameof(People.Selected));
        var recovery = _communityRecovery;
        var snapshot = recovery is not null && recovery.TryGetOwnedInputStamp(out var captured) ? captured : null;
        var editor = _communityEditor; var generation = _communityGeneration;
        var privacy = _privatePresentationInput; var discussion = _discussionInput;
        bool Current() => feedback.Current && current() && IsPresentationAlive && !_communityClosed && !_communityCountersFailed
            && !IsBusy && _privatePresentationClear is null && ReferenceEquals(privacy, _privatePresentationInput)
            && ReferenceEquals(recovery, _communityRecovery)
            && (recovery is null ? snapshot is null : snapshot is not null
                && recovery.TryGetOwnedInputStamp(out var actual) && ReferenceEquals(snapshot, actual))
            && ReferenceEquals(editor, _communityEditor) && generation == _communityGeneration
            && ReferenceEquals(discussion, _discussionInput);
        if (!Current()) return;
        TryPublishStatus(publication, notice, Current, () => feedback.NotifyBackingChanging(nameof(Status)));
    }

    internal bool TryAcknowledgeCommunityInputReadFailure(CommunitySubmission work,
        Exception exactFirstFailure, FormRecoveryFailure[] exactOrderedFailures)
    {
        if (work is null) return false;
        return OrderedFailureReaderCustody.TryAcknowledgeFailedBorrow(
            work.Recovery, this, work, work.InputReadBorrow,
            work.InputReadReturned, work.InputReadKnownFailedReturned,
            work.InputReadFailure, exactFirstFailure, exactOrderedFailures,
            () => { work.InputReadKnownFailedReturned = true; work.InputReadBorrow = null; });
    }

    internal bool TryRelinquishClosedCommunityInput(out FormRecoveryClosedSnapshotReceipt? receipt)
    {
        receipt = null;
        return _communityRecovery is { } recovery
            && recovery.TryGetOwnedInputStamp(out var exactCurrent)
            && recovery.TryRelinquishClosedInput(this, exactCurrent, out receipt);
    }
}

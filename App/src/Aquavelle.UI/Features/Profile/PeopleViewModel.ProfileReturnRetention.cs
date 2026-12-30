// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;
using Innvt.Framework.Abstractions.Recovery;

namespace Aquavelle.UI.Features.Profile;

public partial class PeopleViewModel
{
    private object? _profileSetupBorrow;
    private bool _retiringProfilePatches;

    private static void RequireReturnedProfileIdentity(ProfileSaveWork work, ProfileDto returned)
    {
        var expected = work.ParsedRequest?.ExpectedRevision;
        // The original Server PATCH checks the captured revision, increments once, then returns Map(profile).
        // Bio may be normalized by that owner. An overflowing/invalid/mismatched revision is not a baseline.
        if (returned.Id != Guid.Empty && returned.Id == work.Values.EditingProfileId && returned.Id == work.Profile.Id
            && work.Values.ExpectedRevision is > 0 && expected == work.Values.ExpectedRevision
            && returned.Revision > 0 && returned.Revision - 1 == expected) return;
        work.ResponseRejected = true; // Before localization/allocation and any saved-result feedback.
        throw new InvalidDataException(AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"));
    }

    private bool ProfilePatchRetirementUnborrowed() => !IsDisposed && !_profileInputClosed && !IsBusy
        && !_profileSaveAdmitted && _profileSetupBorrow is null && !HasRequestBorrow
        && !Session.IsBusy && Session.IsContextReady && !Session.IsChangingContext && !Session.HasProfilePresentationBorrow
        && !Picker.IsBusy && !Picker.HasSelectionSetupBorrow && !Picker.HasRequestBorrow;

    private static bool AccountBorrowsProfile(AccountDto? account, ProfileDto returned) =>
        account?.Profiles?.Any(profile => ReferenceEquals(profile, returned)) == true;

    private bool BorrowsReturnedProfile(ProfileSaveWork work, ProfileDto returned) =>
        ReferenceEquals(SaveProfileCommand.ExecutionTask, work.CommandTask)
        || _editingProfileId == returned.Id && _profileRevision == returned.Revision
            && _savedBio == returned.Bio && _savedPublic == returned.IsPublic
        || ReferenceEquals(Session.CurrentProfile, returned) || ReferenceEquals(Session.ProfileChoice, returned)
        || ReferenceEquals(Session.PendingProfile, returned) || Session.Profiles.Any(profile => ReferenceEquals(profile, returned))
        || AccountBorrowsProfile(Session.Account, returned) || Session.RetainsProfileValue(returned) || ReferenceEquals(PublicProfile, returned)
        || ReferenceEquals(Picker.Selected, returned) || Picker.People.Any(profile => ReferenceEquals(profile, returned))
        || _profileSaves.Any(other => !ReferenceEquals(other, work) && (ReferenceEquals(other.ReturnedValue, returned)
            || ReferenceEquals(other.Profile, returned) || AccountBorrowsProfile(other.Account, returned)))
        || _guardianReviews.Any(other => ReferenceEquals(other.Profile, returned) || AccountBorrowsProfile(other.Account, returned));

    // A later deliberate PATCH consumes only this actual validated baseline/return. No timer or Task-derived refund.
    private void RetireCompletedProfilePatches()
    {
        if (_retiringProfilePatches || !ProfilePatchRetirementUnborrowed()) return;
        _retiringProfilePatches = true;
        try
        {
            for (var index = 0; index < _profileSaves.Count; index++)
            {
                var work = _profileSaves[index];
                if (work.LocalRefusal is { } local)
                {
                    if (TryRetireProfileLocalRefusal(work, local)) _profileSaves.RemoveAt(index--);
                    continue;
                }
                if (work.FirstFailure is not null || work.BookkeepingFailure is not null || work.ResponseRejected
                    || !work.InputReadReturned || work.InputReadBorrow is not null
                    || !work.ReturnObserved || work.ReturnedValue is not { } returned
                    || !ReferenceEquals(work.SavedBaselineAcknowledgement, returned) || work.PatchReturns is not { } facts
                    || work.ProducerTask is not { IsCompletedSuccessfully: true } full
                    || work.CommandTask is not { IsCompletedSuccessfully: true } command
                    || work.SendTask is not { IsCompletedSuccessfully: true } send
                    || BorrowsReturnedProfile(work, returned)) continue;
                ProfileCapturePrefix? child = null, prefix = _profileCaptureHead;
                while (prefix is not null && !ReferenceEquals(prefix.Work, work)) { child = prefix; prefix = prefix.Previous; }
                if (prefix is null || prefix.FirstFailure is not null || prefix.BookkeepingFailure is not null) continue;
                var predecessor = prefix.Previous; var rewired = false;
                void RestoreUncutPrefix()
                {
                    if (!rewired || work.Action.IsExplicitlyRetired) return;
                    if (child is null) _profileCaptureHead = prefix;
                    else child.Previous = prefix;
                    rewired = false;
                }
                try
                {
                    full.GetAwaiter().GetResult(); command.GetAwaiter().GetResult();
                    if (!ReferenceEquals(send.GetAwaiter().GetResult(), returned)) continue;
                    if (!work.Recovery.ObserveRequiredReturn(facts, 0, returned)
                        || !work.Recovery.ObserveFullReturn(facts, full)
                        || !work.Recovery.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn,
                            returned, work.SavedBaselineAcknowledgement!, null, Array.Empty<FormRecoveryFailure>(), out var prepared)) continue;
                    if (!ProfilePatchRetirementUnborrowed() || BorrowsReturnedProfile(work, returned)
                        || work.FirstFailure is not null || work.BookkeepingFailure is not null) continue;
                    if (child is null) _profileCaptureHead = predecessor;
                    else child.Previous = predecessor;
                    rewired = true;
                    if (!work.Recovery.ConfirmOriginalBorrowRelease(prepared!, this)
                        || !work.Recovery.TryCommitRetirement(prepared!, out _))
                    { RestoreUncutPrefix(); continue; }
                    _profileSaves.RemoveAt(index--);
                }
                catch (Exception error)
                {
                    RestoreUncutPrefix();
                    if (work.HoldRetirementFailure(error) is { } reporting) prefix.BookkeepingFailure ??= reporting;
                    // Actual E/FIRST and any received reporting wrapper G remain separately rooted; no old error UI.
                }
            }
        }
        finally { _retiringProfilePatches = false; }
    }

    private bool ProfileLocalRefusalCurrent(ProfileSaveWork work, ProfileLocalRefusal local) =>
        !work.Token.IsCancellationRequested && ProfileContextCurrent(work) && IsCurrentPublication(work.Publication)
        && ReferenceEquals(local.WorkIdentity, work.LocalRefusalIdentity) && ReferenceEquals(work.LocalRefusal, local)
        && (!work.Values.IsEditing || work.Values.EditingProfileId != work.Profile.Id || work.Values.ExpectedRevision is null)
        && work.LocalRefusalStatusAccepted && ReferenceEquals(work.FirstFailure, local.Failure)
        && ReferenceEquals(work.FirstFailureReceiver, this) && work.Failures.Count == 1
        && ReferenceEquals(work.Failures[0], local.Failure)
        && work.InputReadReturned && work.InputReadBorrow is null && work.InputReadFailure is null
        && work.InputReadFailureReportingFailure is null && work.InputReadBorrowFailure is null
        && work.InputReadBorrowReportingFailure is null && work.BookkeepingFailure is null
        && work.RequiredSendBindingFailure is null && work.OriginalSendFailure is null
        && work.RequiredSendFailureReportingFailure is null && work.OriginalSendFailureReportingFailure is null
        && work.ReturnObservationReportingFailure is null && work.ParsedRequest is null && work.SendTask is null
        && !work.ReturnObserved && work.ReturnedValue is null && work.SavedBaselineAcknowledgement is null && !work.ResponseRejected
        && ProfileCaptureFailure is null && ProfileRecoveryDisplayFailure is null
        && OperationFailure is null && Session.OperationFailure is null;

    private bool TryRetireProfileLocalRefusal(ProfileSaveWork work, ProfileLocalRefusal local)
    {
        if (!ProfilePatchRetirementUnborrowed() || !ProfileLocalRefusalCurrent(work, local)
            || ReferenceEquals(SaveProfileCommand.ExecutionTask, work.CommandTask)
            || work.PatchReturns is not { } facts
            || work.ProducerTask is not Task<ProfileLocalRefusal?> { IsCompletedSuccessfully: true } full
            || work.CommandTask is not { IsCompletedSuccessfully: true } command) return false;
        ProfileCapturePrefix? child = null, prefix = _profileCaptureHead;
        while (prefix is not null && !ReferenceEquals(prefix.Work, work)) { child = prefix; prefix = prefix.Previous; }
        if (prefix is null || prefix.FirstFailure is not null || prefix.BookkeepingFailure is not null) return false;
        var predecessor = prefix.Previous; var rewired = false;
        void RestoreUncutPrefix()
        {
            if (!rewired || work.Action.IsExplicitlyRetired) return;
            if (child is null) _profileCaptureHead = prefix;
            else child.Previous = prefix;
            rewired = false;
        }
        try
        {
            // These are the real original Tasks, after all original callbacks and cleanup returned.
            if (!ReferenceEquals(full.GetAwaiter().GetResult(), local)) return false;
            command.GetAwaiter().GetResult();
            var originalFailures = work.Action.Failures;
            if (!ReferenceEquals(work.Action.FirstFailure, local.Failure) || !ReferenceEquals(work.Action.FirstFailureReceiver, this)
                || originalFailures.Count != 1 || !ReferenceEquals(originalFailures[0].OriginalReceiver, this)
                || !ReferenceEquals(originalFailures[0].Error, local.Failure)) return false;
            if (!ReferenceEquals(work.Action.ActualFullTask, full) || !ReferenceEquals(work.Action.OriginalReceiver, work)
                || !work.Recovery.ObserveFullReturn(facts, full)
                || !work.Recovery.TrySealOptionalAdmissionAfterFullReturn(facts, this, out var closure)
                || !work.Recovery.TryGetProvedOptionalNonEntry(facts, closure, 0, out var witness)) return false;
            work.LocalPatchNonentry = witness; // Exact common-issued call witness; no domain ACK is inferred here.
            if (!ProfilePatchRetirementUnborrowed() || !ProfileLocalRefusalCurrent(work, local)
                || ReferenceEquals(SaveProfileCommand.ExecutionTask, command)) return false;
            var acknowledgement = work.LocalRefusalAcknowledgement ??= new(work.LocalRefusalIdentity, local);
            if (!ReferenceEquals(acknowledgement.Outcome, local) || !ReferenceEquals(acknowledgement.WorkIdentity, work.LocalRefusalIdentity)
                || !work.Recovery.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownFailure,
                    local, acknowledgement, local.Failure, [new FormRecoveryFailure(this, local.Failure)], out var prepared)) return false;
            if (!ProfilePatchRetirementUnborrowed() || !ProfileLocalRefusalCurrent(work, local)
                || ReferenceEquals(SaveProfileCommand.ExecutionTask, command)) return false;
            if (child is null) _profileCaptureHead = predecessor;
            else child.Previous = predecessor;
            rewired = true;
            if (!work.Recovery.ConfirmOriginalBorrowRelease(prepared!, this)
                || !work.Recovery.TryCommitRetirement(prepared!, out _))
            { RestoreUncutPrefix(); return false; }
            return true;
        }
        catch (Exception error)
        {
            RestoreUncutPrefix();
            if (work.HoldRetirementFailure(error) is { } reporting) prefix.BookkeepingFailure ??= reporting;
            return false; // Exact original guard FIRST plus all later bookkeeping remain held.
        }
    }
}

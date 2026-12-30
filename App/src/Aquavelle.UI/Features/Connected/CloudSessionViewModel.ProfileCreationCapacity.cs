// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Features.Connected;

public partial class CloudSessionViewModel
{
    private static readonly FormRecoveryRetentionPolicy ProfileCreationRetention = new(16, 1);
    // One original Profile family across actual account/discard/success privacy epochs.
    // Closing input, raw editing, Task settlement and reset neither replace nor refund it.
    private FormRecoveryRetentionScope? _profileCreationRetentionScope;
    internal FormRecoveryRetentionScope ProfileCreationRetentionScope => _profileCreationRetentionScope
        ??= new(ProfileCreationRetention.MaximumUnresolvedFrames, ProfileCreationRetention.MaximumAcknowledgedHistory, this);
    private FormRecoveryRetentionScope.HistoryUseIdentity? _profileCreationHistoryUse;
    // Passive original roots, not a second quota. Prepare/root before even common admission.
    // Keep actual attempted values, receiver and FIRST before any fallible report/list.
    private sealed class ProfileCreationCapturePrefix(FormRecoverySession<ProfileCreationRawForm> session,
        FormRecoverySession<ProfileCreationRawForm>.OwnedInputStamp inputStamp, ProfileCreationDraftValues values)
    {
        internal FormRecoverySession<ProfileCreationRawForm> Session { get; } = session;
        // Independent values remain rooted even if admission fails before its own raw snapshot root.
        internal FormRecoverySession<ProfileCreationRawForm>.OwnedInputStamp InputStamp { get; } = inputStamp;
        internal ProfileCreationDraftValues Values { get; } = values;
        internal FormRecoverySession<ProfileCreationRawForm>.CaptureAdmission? Admission;
        internal CloudFormSubmission<ProfileCreationRawForm>? Work;
        internal Exception? FirstFailure;
        internal Exception? BookkeepingFailure;
    }
    private readonly List<ProfileCreationCapturePrefix> _profileCreationCaptureOwners
        = new(ProfileCreationRetention.MaximumUnresolvedFrames);
    private ProfileCreationCapturePrefix? _profileCreationAdmissionFailure;
    internal Exception? ProfileCaptureBookkeepingFailure { get; private set; }

    private CloudFormSubmission<ProfileCreationRawForm>? CaptureBoundedProfileCreationForm(out bool capacityRefused)
    {
        capacityRefused = false;
        // An original admission that did not return stays unknown across privacy epochs.
        // Do not make another probe or replace its prefix; raw editing/reset remains independent.
        if (_profileCreationAdmissionFailure is not null) return null;
        var session = _profileCreationRecovery!;
        if (!ReferenceEquals(_profileCreationAcceptedSession, session) || _profileCreationAcceptedValues is not { } values
            || _profileCreationAcceptedStamp is not { } accepted || !session.TryGetOwnedInputStamp(out var current)
            || accepted.InputVersion != current.InputVersion)
            throw new InvalidOperationException("The exact original Profile accepted values are unavailable.");
        var prefix = new ProfileCreationCapturePrefix(session, current, values);
        _profileCreationCaptureOwners.Add(prefix); // Passive roots before the common charge.
        var admissionReturned = false;
        try
        {
            var admitted = session.TryAdmitSubmission(out prefix.Admission);
            admissionReturned = true;
            if (!admitted)
            {
                // Exact false created no admission/frame/receiver. No charged owner is removed.
                _profileCreationCaptureOwners.Remove(prefix);
                capacityRefused = true; return null;
            }
            var admission = prefix.Admission!;
            session.BeginReceiverConstruction(admission);
            var work = new CloudFormSubmission<ProfileCreationRawForm>(session,
                prefix.InputStamp, Client ?? (object)this,
                Client, Account, _options, _sessionGeneration, ContextVersion, _authorityPublicationVersion,
                PreserveDraftsAsync, _profileCreationEpoch);
            prefix.Work = work; // Direct original before any later list/capture/diagnostic call.
            _profileCreationSubmissions.Add(work);
            work.CaptureAdmission = admission;
            work.Action = session.CaptureSubmission(admission, work);
            ReadProfileCreationInputOnce(work, prefix);
            // These are mandatory on a genuinely successful original creation. The selected
            // profile method encompasses its actual optional restore and transition cleanup.
            work.RequiredReturns = session.PrepareReturnFacts(work.Action, work.OriginalPreserveDrafts is null ? 3 : 4);
            session.RegisterRequiredReturn(work.RequiredReturns, 0, work, FormRecoveryReturnKind.ActualTask);
            session.RegisterRequiredReturn(work.RequiredReturns, 1, work.OriginalClient ?? (object)this, FormRecoveryReturnKind.ActualTask);
            session.RegisterRequiredReturn(work.RequiredReturns, 2, this, FormRecoveryReturnKind.ActualTask);
            if (work.OriginalPreserveDrafts is { } preserve)
                session.RegisterRequiredReturn(work.RequiredReturns, 3, preserve, FormRecoveryReturnKind.ActualTask);
            return work;
        }
        catch (Exception error)
        {
            prefix.FirstFailure ??= error; // Original raw reference before any fallible carrier/report.
            if (!admissionReturned) _profileCreationAdmissionFailure = prefix;
            var work = prefix.Work;
            work?.RecordFailure(error, session);
            if (prefix.Admission is { } admission && work?.Action is null)
            {
                try { session.RecordConstructionFailure(admission, (object?)work ?? this, error); }
                catch (Exception bookkeeping)
                {
                    prefix.BookkeepingFailure ??= bookkeeping;
                    ProfileCaptureBookkeepingFailure ??= bookkeeping;
                    work?.RecordFailure(bookkeeping, session);
                }
            }
            throw;
        }
    }

    private static ProfileCreationDraftValues CopyProfileCreationValues(ProfileCreationRawForm raw)
    {
        var context = raw.Context;
        var copiedContext = context is null ? null : new ProfileCreationContextValues(context.AccountId, context.CurrentProfileId,
            context.ConfiguredGateway, context.ContextVersion, context.SessionGeneration, context.AuthorityPublicationVersion,
            context.ProfileFormAccountId, context.ProfileFormGateway, context.ProfileFormRevision);
        return new(raw.Kind, raw.Name, raw.Bio, raw.Country, raw.Locale, raw.IsPublic, copiedContext);
    }
    private void ReadProfileCreationInputOnce(CloudFormSubmission<ProfileCreationRawForm> work, ProfileCreationCapturePrefix prefix)
    {
        if (!ReferenceEquals(work.Session, prefix.Session) || !ReferenceEquals(work.Session, _profileCreationRecovery)
            || work.ProfileInputReadReturned || work.ProfileInputReadBorrow is not null
            || work.ProfileInputStamp is not { } input || !ReferenceEquals(input, prefix.InputStamp))
            throw new InvalidOperationException("The original Profile captured reader is once-only.");
        if (!work.Session.TryBorrowCapturedSnapshot(work.Action, this, work, out var borrow))
            throw new InvalidOperationException("The exact original Profile capture was not received.");
        work.ProfileInputReadBorrow = borrow; // Retain before the first snapshot/raw getter.
        try
        {
            work.ProfileValues = CopyAdmittedProfileCreationValues(borrow.Snapshot, input, prefix.Values);
            if (!work.Session.TryReturnSnapshotBorrow(borrow, this, work))
                throw new InvalidOperationException("The original Profile reader remains held.");
            work.ProfileInputReadReturned = true; work.ProfileInputReadBorrow = null;
        }
        catch (Exception error)
        {
            work.ProfileInputReadFailure ??= error; work.RecordFailure(error, work);
            try { work.Session.RecordSnapshotBorrowFailure(borrow, work, error); }
            catch (Exception bookkeeping) { work.RecordFailure(bookkeeping, work.Session); }
            throw;
        }
    }
    private static ProfileCreationDraftValues CopyAdmittedProfileCreationValues(FormRecoverySnapshot<ProfileCreationRawForm> snapshot,
        FormRecoverySession<ProfileCreationRawForm>.OwnedInputStamp input, ProfileCreationDraftValues accepted)
    {
        if (snapshot.InputVersion != input.InputVersion)
            throw new InvalidOperationException("The original Profile raw version changed before capture.");
        var values = CopyProfileCreationValues(snapshot.ImmutablePayload.ImmutableRawInput);
        if (values != accepted)
            throw new InvalidOperationException("The original Profile captured values differ from its accepted prefix.");
        return values;
    }

    private void RetainProfileCreationRequiredTask(CloudFormSubmission<ProfileCreationRawForm> work, int index, Task actual)
    {
        try { work.Session.RetainRequiredTask(work.RequiredReturns!, index, actual); }
        catch (Exception error) { work.RecordFailure(error, work.Session); }
        // The original Task was already retained directly and is still awaited by its caller.
    }
    private bool ProfileCreationRetirementUnborrowed() => !_disposed && !_stopping && !IsBusy
        && _busyOperation is null && IsContextReady && !IsChangingContext && !HasProfilePresentationBorrow;
    private bool ProfileCreationResultBorrowed(CloudFormSubmission<ProfileCreationRawForm> work, ProfileDto returned) =>
        ReferenceEquals(_profileCreationCommandOwner, work) && ReferenceEquals(CreateProfileCommand.ExecutionTask, work.CommandTask)
        || ReferenceEquals(CurrentProfile, returned) || ReferenceEquals(ProfileChoice, returned)
        || ReferenceEquals(PendingProfile, returned) || Profiles.Any(profile => ReferenceEquals(profile, returned))
        || ProfileAccountContainsReference(Account, returned) || RetainsProfileValue(returned);
    private bool _retiringProfileCreations;
    private CloudFormSubmission<ProfileCreationRawForm>? _profileCreationCommandOwner;

    // Only a later deliberate creation considers old real successful outcomes. A fresh editor,
    // D01, success text, Task settlement or response alone never supplies the actual ready ACK.
    private void RetireCompletedProfileCreations()
    {
        if (_retiringProfileCreations || !ProfileCreationRetirementUnborrowed()) return;
        _retiringProfileCreations = true;
        try
        {
            for (var index = 0; index < _profileCreationSubmissions.Count; index++)
            {
                var work = _profileCreationSubmissions[index];
                if (ReferenceEquals(work.Session, _profileCreationRecovery) || work.FirstFailure is not null
                    || work.BookkeepingFailure is not null || !work.ProfileInputReadReturned || work.ProfileInputReadBorrow is not null
                    || work.RequiredReturns is not { } facts
                    || !work.ReturnObserved || work.ReturnedValue is not ProfileDto returned
                    || !ReferenceEquals(work.DomainAcknowledgement, returned)
                    || work.ProducerTask is not { IsCompletedSuccessfully: true } full
                    || work.CommandTask is not { IsCompletedSuccessfully: true } command
                    || work.BodyTask is not { IsCompletedSuccessfully: true } body
                    || work.RequestTask is not Task<ProfileDto> { IsCompletedSuccessfully: true } send
                    || work.ProfilePreservationEnvelopeTask is not { IsCompletedSuccessfully: true } preservation
                    || !work.ProfileSelectionEntered || work.ProfileSelectionTask is not { IsCompletedSuccessfully: true } selection
                    || ProfileCreationResultBorrowed(work, returned)) continue;
                var prefixIndex = _profileCreationCaptureOwners.FindIndex(prefix => ReferenceEquals(prefix.Work, work));
                if (prefixIndex < 0) continue;
                var prefix = _profileCreationCaptureOwners[prefixIndex];
                if (prefix.FirstFailure is not null || prefix.BookkeepingFailure is not null
                    || _profileCreationCaptureOwners.Any(other => !ReferenceEquals(other, prefix) && ReferenceEquals(other.Work, work))) continue;
                var prefixRemoved = false; var requestCleared = false; var commandOwnerCleared = false;
                void RestoreUncutRoots()
                {
                    if (work.Action.IsExplicitlyRetired) return;
                    if (prefixRemoved)
                    { _profileCreationCaptureOwners.Insert(Math.Min(prefixIndex, _profileCreationCaptureOwners.Count), prefix); prefixRemoved = false; }
                    if (requestCleared && ProfileCreationRequest is null) ProfileCreationRequest = send;
                    if (commandOwnerCleared && _profileCreationCommandOwner is null) _profileCreationCommandOwner = work;
                }
                try
                {
                    // These joins are actual already-terminal original returns, not substitute Tasks.
                    full.GetAwaiter().GetResult(); command.GetAwaiter().GetResult(); body.GetAwaiter().GetResult();
                    if (!ReferenceEquals(send.GetAwaiter().GetResult(), returned)) continue;
                    preservation.GetAwaiter().GetResult(); selection.GetAwaiter().GetResult();
                    if (work.OriginalPreserveDrafts is null)
                    { if (work.PreservationTask is not null) continue; }
                    else if (!JoinedOriginalVoidTask(work.PreservationTask)) continue;
                    if (work.ProfileRestoreEntered)
                    {
                        if (work.ProfileRestoreReceiver is null || !work.ProfileRestoreReturned
                            || !JoinedOriginalVoidTask(work.ProfileRestoreTask)) continue;
                    }
                    else if (work.ProfileRestoreReceiver is not null || work.ProfileRestoreTask is not null || work.ProfileRestoreReturned) continue;
                    if (!work.Session.ObserveRequiredReturn(facts, 0, null)
                        || !work.Session.ObserveRequiredReturn(facts, 1, returned)
                        || !work.Session.ObserveRequiredReturn(facts, 2, null)
                        || work.OriginalPreserveDrafts is not null && !work.Session.ObserveRequiredReturn(facts, 3, null)
                        || !work.Session.ObserveFullReturn(facts, full)
                        || !work.Session.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn,
                            returned, work.DomainAcknowledgement!, null, Array.Empty<FormRecoveryFailure>(), out var prepared)) continue;
                    work.RetirementPreparation = prepared;
                    if (!ProfileCreationRetirementUnborrowed() || ProfileCreationResultBorrowed(work, returned)
                        || work.FirstFailure is not null || work.BookkeepingFailure is not null) continue;
                    _profileCreationCaptureOwners.RemoveAt(prefixIndex); prefixRemoved = true;
                    if (ReferenceEquals(_profileCreationCommandOwner, work)) { _profileCreationCommandOwner = null; commandOwnerCleared = true; }
                    if (ReferenceEquals(ProfileCreationRequest, send)) { ProfileCreationRequest = null; requestCleared = true; }
                    if (!work.Session.ConfirmOriginalBorrowRelease(prepared!, this)
                        || !work.Session.TryCommitRetirement(prepared!, out var receipt))
                    { RestoreUncutRoots(); continue; }
                    work.RetirementReceipt = receipt;
                    _profileCreationSubmissions.RemoveAt(index--);
                }
                catch (Exception error)
                {
                    RestoreUncutRoots();
                    prefix.FirstFailure ??= error; prefix.BookkeepingFailure ??= error;
                    ProfileCaptureBookkeepingFailure ??= error; work.RecordFailure(error, work.Session);
                }
            }
        }
        finally { _retiringProfileCreations = false; }
    }

    private void PublishProfileCreationRefusalFeedback(Exception? heldFailure = null)
    {
        var session = _profileCreationRecovery;
        FormRecoverySession<ProfileCreationRawForm>.OwnedInputStamp? input = null;
        if (session is not null) session.TryGetOwnedInputStamp(out input);
        var epoch = _profileCreationEpoch; var revision = _newProfileRevision;
        var feedback = _connectionFormFeedbackInput; var message = Message;
        var generation = _sessionGeneration; var context = ContextVersion; var publication = _authorityPublicationVersion;
        var account = Account; var profile = CurrentProfile; var choice = ProfileChoice;
        var client = Client; var options = _options; var transport = _http;
        bool Current() => !_disposed && !_stopping && !IsBusy && _busyOperation is null
            && ReferenceEquals(_profileCreationRecovery, session)
            && (session is null ? input is null : session.TryGetOwnedInputStamp(out var currentInput) && ReferenceEquals(currentInput, input))
            && ReferenceEquals(_profileCreationEpoch, epoch) && _newProfileRevision == revision
            && ReferenceEquals(_connectionFormFeedbackInput, feedback) && Message == message
            && generation == _sessionGeneration && context == ContextVersion && publication == _authorityPublicationVersion
            && ReferenceEquals(Account, account) && ReferenceEquals(CurrentProfile, profile) && ReferenceEquals(ProfileChoice, choice)
            && ReferenceEquals(Client, client) && ReferenceEquals(_options, options) && ReferenceEquals(_http, transport);
        var next = AppText.Get(heldFailure is null ? "ui.form.custody.full" : "ui.form.custody.held");
        if (!Current() || Message == next) return;
        OnMessageChanging(next); feedback = _connectionFormFeedbackInput;
        OnPropertyChanging(nameof(Message));
        if (!Current()) return;
#pragma warning disable MVVMTK0034
        _message = next;
#pragma warning restore MVVMTK0034
        OnMessageChanged(next); feedback = _connectionFormFeedbackInput; message = next;
        if (Current()) OnPropertyChanged(nameof(Message));
    }

    internal bool TryAcknowledgeProfileCreationInputReadFailure(CloudFormSubmission<ProfileCreationRawForm> work,
        Exception exactFirstFailure, FormRecoveryFailure[] exactOrderedFailures)
    {
        if (work is null) return false;
        return OrderedFailureReaderCustody.TryAcknowledgeFailedBorrow(
            work.Session, this, work, work.ProfileInputReadBorrow,
            work.ProfileInputReadReturned, work.ProfileInputReadKnownFailedReturned,
            work.ProfileInputReadFailure, exactFirstFailure, exactOrderedFailures,
            () => { work.ProfileInputReadKnownFailedReturned = true; work.ProfileInputReadBorrow = null; });
    }

    internal bool TryRelinquishClosedProfileCreationInput(out FormRecoveryClosedSnapshotReceipt? receipt)
    {
        receipt = null;
        return _profileCreationRecovery is { } recovery
            && recovery.TryGetOwnedInputStamp(out var exactCurrent)
            && recovery.TryRelinquishClosedInput(this, exactCurrent, out receipt);
    }
}

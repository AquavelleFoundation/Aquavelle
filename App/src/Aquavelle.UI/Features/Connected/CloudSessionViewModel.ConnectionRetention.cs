// SPDX-License-Identifier: MPL-2.0
using Aquavelle.UI.Localization;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Features.Connected;

public partial class CloudSessionViewModel
{
    // Configure and deliberate Connect share the original stable Connection owner/session.
    // Its issued family/use identity supplies common memory custody/history, never account,
    // credential, domain ACK, task completion or physical-release authority.
    private readonly List<FormRecoverySession<ConnectionRawForm>.CaptureAdmission> _connectionCapturePrefixes = new(16);
    private object? _connectionDiscardBorrow;
    private bool _retiringConnectionForms;
    private object _connectionFormFeedbackInput = new();
    internal Exception? ConnectionCaptureBookkeepingFailure { get; private set; }
    internal Exception? ConnectionCaptureDiagnosticFailure { get; private set; }
    partial void OnMessageChanging(string value) => _connectionFormFeedbackInput = new();
    partial void OnMessageChanged(string value) => _connectionFormFeedbackInput = new();

    private void PublishConnectionCapacityFeedback()
    {
        var session = _connectionRecovery!;
        if (!session.TryGetOwnedInputStamp(out var input)) return;
        var editor = CaptureConnectionEditor(); var editorRevision = _connectionEditorRevision;
        var feedback = _connectionFormFeedbackInput; var message = Message; var discard = _connectionDiscardBorrow;
        var generation = _sessionGeneration; var context = ContextVersion; var publication = _authorityPublicationVersion;
        var account = Account; var profile = CurrentProfile; var client = Client; var options = _options; var transport = _http;
        var mode = LastConnectionMode; var modeInput = _connectionModeInput; var preparation = LastConnectionPreparation;
        bool Current() => !_disposed && !_stopping && !IsBusy && _busyOperation is null
            && ReferenceEquals(_connectionRecovery, session) && session.TryGetOwnedInputStamp(out var currentInput)
            && ReferenceEquals(currentInput, input)
            && CaptureConnectionEditor() == editor && _connectionEditorRevision == editorRevision
            && ReferenceEquals(_connectionFormFeedbackInput, feedback) && Message == message
            && ReferenceEquals(_connectionDiscardBorrow, discard) && generation == _sessionGeneration
            && context == ContextVersion && publication == _authorityPublicationVersion
            && ReferenceEquals(account, Account) && ReferenceEquals(profile, CurrentProfile) && ReferenceEquals(client, Client)
            && ReferenceEquals(options, _options) && ReferenceEquals(transport, _http)
            && ReferenceEquals(LastConnectionMode, mode) && ReferenceEquals(_connectionModeInput, modeInput)
            && ReferenceEquals(LastConnectionPreparation, preparation);
        var next = AppText.Get("ui.connection.form.custody.full");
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

    private CloudFormSubmission<ConnectionRawForm>? CaptureBoundedConnectionForm(ICloudAuthorizationService originalAuthorization, out bool capacityRefused)
    {
        capacityRefused = false;
        var session = _connectionRecovery!;
        if (!session.TryGetOwnedInputStamp(out var inputStamp))
            throw new InvalidOperationException("The original Connection input stamp is unavailable.");
        FormRecoverySession<ConnectionRawForm>.CaptureAdmission? admission;
        try
        {
            if (!session.TryAdmitSubmission(out admission)) { capacityRefused = true; return null; }
            _connectionCapturePrefixes.Add(admission!); // Exact original attempted prefix before external construction.
        }
        catch (Exception error) { ConnectionCaptureFailure = error; throw; }
        CloudFormSubmission<ConnectionRawForm>? work = null;
        try
        {
            session.BeginReceiverConstruction(admission!);
            work = new(session, inputStamp, originalAuthorization, Client, Account, _options,
                _sessionGeneration, ContextVersion, _authorityPublicationVersion, PreserveDraftsAsync);
            _connectionSubmissions.Add(work); // Caller retains its actual constructed prefix before fallible capture.
            work.CaptureAdmission = admission;
            work.Action = session.CaptureSubmission(admission!, work);
            _connectionCapturePrefixes.Remove(admission!);
            ReadConnectionInputOnce(work);
            work.RequiredReturns = session.PrepareReturnFacts(work.Action, 2);
            session.RegisterRequiredReturn(work.RequiredReturns, 0, work, FormRecoveryReturnKind.ActualTask);
            session.RegisterRequiredReturn(work.RequiredReturns, 1, this, FormRecoveryReturnKind.ActualTask);
            return work;
        }
        catch (Exception error)
        {
            ConnectionCaptureFailure = error;
            work?.RecordFailure(error, session); // Direct private FIRST survives even a prefix with no returned frame.
            if (work?.Action is null)
            {
                try { session.RecordConstructionFailure(admission!, (object?)work ?? this, error); }
                catch (Exception bookkeeping)
                {
                    if (work is not null) work.RecordFailure(bookkeeping, session);
                    else
                    {
                        ConnectionCaptureBookkeepingFailure ??= bookkeeping;
                        try { RecordOperationFailure(bookkeeping); }
                        catch (Exception diagnostic) { ConnectionCaptureDiagnosticFailure ??= diagnostic; }
                    }
                }
            }
            throw; // Original command catches/presents capture failure; no original producer/Task is invented.
        }
    }

    // A successful synchronous read ends before Mode/Busy callbacks or asynchronous body entry.
    // Failed/unreceived readers remain on the original charged parent, without a fallback value.
    private void ReadConnectionInputOnce(CloudFormSubmission<ConnectionRawForm> work)
    {
        if (!ReferenceEquals(work.Session, _connectionRecovery) || work.ConnectionInputReadReturned
            || work.ConnectionInputReadBorrow is not null || work.ConnectionInputStamp is not { } input)
            throw new InvalidOperationException("The original Connection reader is once-only.");
        if (!work.Session.TryBorrowCapturedSnapshot(work.Action, this, work, out var borrow))
            throw new InvalidOperationException("The exact original Connection capture is unavailable.");
        work.ConnectionInputReadBorrow = borrow; // Before the first snapshot/raw getter.
        try
        {
            work.ConnectionValues = CopyConnectionValues(borrow.Snapshot, input);
            if (!work.Session.TryReturnSnapshotBorrow(borrow, this, work))
                throw new InvalidOperationException("The original Connection reader remains held.");
            work.ConnectionInputReadReturned = true; work.ConnectionInputReadBorrow = null;
        }
        catch (Exception error)
        {
            work.ConnectionInputReadFailure ??= error; work.RecordFailure(error, work);
            try { work.Session.RecordSnapshotBorrowFailure(borrow, work, error); }
            catch (Exception bookkeeping) { work.RecordFailure(bookkeeping, work.Session); }
            throw;
        }
    }
    private static ConnectionDraftValues CopyConnectionValues(FormRecoverySnapshot<ConnectionRawForm> snapshot,
        FormRecoverySession<ConnectionRawForm>.OwnedInputStamp input)
    {
        if (snapshot.InputVersion != input.InputVersion)
            throw new InvalidOperationException("The admitted Connection raw changed before its original capture.");
        var raw = snapshot.ImmutablePayload.ImmutableRawInput;
        return new(raw.Gateway, raw.Issuer, raw.ClientId, raw.RedirectUri);
    }

    private Task StartConnectionFormSubmission(CloudFormSubmission<ConnectionRawForm> work,
        Func<CancellationToken, Task> originalBody)
    {
        var command = ConnectedFeatureViewModel.StartOwned(_operations, () =>
        {
            var actual = RunCoreAsync(ct =>
            {
                if (!work.OriginalProducerEntered)
                { work.Session.BeginOriginalProducer(work.RequiredReturns!); work.OriginalProducerEntered = true; }
                work.Session.BeginRequiredReturn(work.RequiredReturns!, 0);
                var body = originalBody(ct); work.BodyTask = body;
                try { work.Session.RetainRequiredTask(work.RequiredReturns!, 0, body); }
                catch (Exception error) { work.RecordFailure(error, work.Session); }
                return body;
            }, error => { work.ConnectionMode?.RecordFailure(this, error); work.RecordFailure(error, this); },
                () => work.ConnectionMode is null || ModePresentationCurrent(work.ConnectionMode),
                text => { if (work.ConnectionMode is { } mode) PublishModeMessage(mode, text); else Message = text; });
            if (work.ConnectionMode is { } mode && ReferenceEquals(mode.OriginalConnectForm, work)) mode.ProducerTask = actual;
            work.RetainProducer(actual);
            return actual;
        }, error => { work.ConnectionMode?.RecordFailure(this, error); work.RecordFailure(error, this); },
            () => { if (!_disposed && !_stopping) Message = AppText.Get("retry"); });
        work.CommandTask = command; // Retain a genuinely distinct original binding-failure wrapper if returned.
        return command;
    }

    private static bool JoinedOriginalVoidTask(Task? actual)
    {
        if (actual is not { IsCompletedSuccessfully: true }) return false;
        actual.GetAwaiter().GetResult(); return true;
    }
    private static bool JoinedOptionalOriginalVoidTask(Task? actual) => actual is null || JoinedOriginalVoidTask(actual);
    private bool ConnectionFormUnborrowed() => !_disposed && !_stopping && !IsBusy && _busyOperation is null
        && _connectionDiscardBorrow is null;

    private void RetireCompletedConnectionForms()
    {
        if (_retiringConnectionForms || !ConnectionFormUnborrowed()) return;
        _retiringConnectionForms = true;
        try
        {
            for (var index = 0; index < _connectionSubmissions.Count; index++)
            {
                var work = _connectionSubmissions[index];
                // Keep actual capture/accepted-ACK order across both producers; H1
                // must not become an older tuple merely because helpers ran by kind.
                if (work.ConnectTask is not null)
                {
                    if (TryRetireCompletedConnectForm(work)) _connectionSubmissions.RemoveAt(index--);
                    continue;
                }
                // This predicate remains Configure-only. Unfunded direct cleanup/Initialize
                // modes are not silently declared funded by Form submissions.
                if (ReferenceEquals(_connectionSubmissions.LastOrDefault(), work) || work.Action is not { } frame
                    || work.FirstFailure is not null || work.BookkeepingFailure is not null || !work.ReturnObserved
                    || !work.ConnectionInputReadReturned || work.ConnectionInputReadBorrow is not null
                    || work.RequiredReturns is not { } facts || work.ReturnedValue is not CloudConnectionOptions returned
                    || !ReferenceEquals(work.DomainAcknowledgement, returned)
                    || work.ConnectionPreparation is not { } preparation || !ReferenceEquals(preparation.Options, returned)
                    || !preparation.Prepared || !preparation.Published || !preparation.SettingsMoveEntered || !preparation.SettingsMoveReturned
                    || preparation.FirstFailure is not null || HasUnconfirmedCleanup(preparation)
                    || ReferenceEquals(LastConnectionPreparation, preparation)
                    || work.ConnectionMode is not { Complete: true, WorkJoined: true } mode || mode.FirstFailure is not null
                    || mode.UnreceivedTaskCount != 0 || mode.RequiresProcessExit || ReferenceEquals(LastConnectionMode, mode)
                    || ReferenceEquals(_connectionModeInput, mode.Identity)
                    || work.ProducerTask is not { IsCompletedSuccessfully: true } full
                    || work.CommandTask is not { IsCompletedSuccessfully: true } command
                    || work.BodyTask is not { IsCompletedSuccessfully: true } body
                    || preparation.SettingsWriteTask is not { IsCompletedSuccessfully: true } write) continue;
                var modeIndex = _connectionModes.FindIndex(item => ReferenceEquals(item, mode));
                if (modeIndex < 0) continue;
                var modeRemoved = false;
                void RestoreUncutMode()
                {
                    if (!modeRemoved || frame.IsExplicitlyRetired || _connectionModes.Any(item => ReferenceEquals(item, mode))) return;
                    _connectionModes.Insert(Math.Min(modeIndex, _connectionModes.Count), mode); modeRemoved = false;
                }
                try
                {
                    full.GetAwaiter().GetResult(); command.GetAwaiter().GetResult(); body.GetAwaiter().GetResult(); write.GetAwaiter().GetResult();
                    if (!JoinedOptionalOriginalVoidTask(work.PreservationTask)
                        || work.OriginalPreserveDrafts is not null && work.PreservationTask is null
                        || !JoinedOriginalVoidTask(work.QuiesceTask) || !JoinedOriginalVoidTask(work.AfterClearJoinTask)
                        || !JoinedOriginalVoidTask(work.BeforeResumeJoinTask) || !JoinedOriginalVoidTask(work.FinalJoinTask)
                        || !JoinedOptionalOriginalVoidTask(mode.InitialPreservationTask)
                        || !JoinedOptionalOriginalVoidTask(mode.FinalPreservationTask)) continue;
                    if ((work.OriginalOptions is not null) != preparation.SignOutEntered) continue;
                    if (!ReferenceEquals(mode.InitialPreservationTask, work.PreservationTask)
                        || (mode.OriginalPreserve is null) != (mode.FinalPreservationTask is null)) continue;
                    if (preparation.SignOutEntered && (!preparation.SignOutReturned || !ReferenceEquals(work.RequestTask, preparation.SignOutTask)
                        || !JoinedOriginalVoidTask(preparation.SignOutTask))) continue;
                    if (!preparation.SignOutEntered && (preparation.SignOutTask is not null || work.RequestTask is not null)) continue;
                    if (preparation.OriginalTransport is not null && (!preparation.PreviousDisposeEntered || !preparation.PreviousDisposeReturned)) continue;
                    // Credential children were joined by the four genuine retained compound
                    // methods before the original privacy release. Do not resurrect their
                    // token-bearing Tasks/values from flags or retain another diagnostic copy.
                    if (mode.Children.Any(child => !child.Joined || !child.Returned
                        || child.Actual is { } actual && !JoinedOriginalVoidTask(actual)
                        || child.Actual is null && !(child.CredentialBearing && child.ReferenceReleased))) continue;
                    if (!work.Session.ObserveRequiredReturn(facts, 0, null) || !work.Session.ObserveRequiredReturn(facts, 1, null)
                        || !work.Session.ObserveFullReturn(facts, full)) continue;
                    if (!work.Session.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn, returned,
                        returned, null, Array.Empty<FormRecoveryFailure>(), out var prepared)) continue;
                    work.RetirementPreparation = prepared;
                    if (!ConnectionFormUnborrowed() || ReferenceEquals(LastConnectionMode, mode)
                        || ReferenceEquals(LastConnectionPreparation, preparation) || ReferenceEquals(_connectionModeInput, mode.Identity)
                        || !mode.Complete || !mode.WorkJoined || mode.FirstFailure is not null || preparation.FirstFailure is not null) continue;
                    _connectionModes.RemoveAt(modeIndex); modeRemoved = true;
                    if (!work.Session.ConfirmOriginalBorrowRelease(prepared!, this)
                        || !work.Session.TryCommitRetirement(prepared!, out var receipt))
                    { RestoreUncutMode(); continue; }
                    work.RetirementReceipt = receipt;
                    _connectionSubmissions.RemoveAt(index--);
                }
                catch (Exception error)
                {
                    RestoreUncutMode(); work.RecordFailure(error, work.Session);
                    RecordConnectionTrackingFailure(error);
                }
            }
        }
        finally { _retiringConnectionForms = false; }
    }

    private Task StartBoundedConnect()
    {
        CloudFormSubmission<ConnectionRawForm>? work = null;
        try
        {
            RetireCompletedConnectionForms();
            if (_disposed || _stopping) return Task.CompletedTask;
            UpdateConnectionInput(required: true);
            work = CaptureBoundedConnectionForm(authorization, out var capacityRefused);
            if (work is null)
            {
                if (capacityRefused) PublishConnectionCapacityFeedback();
                return Task.CompletedTask; // No receiver/mode/producer was constructed; never report as full return evidence.
            }
            // The first admitted original effect is the existing mode publication,
            // including its borrowed callbacks. The required roster is already known.
            work.Session.BeginOriginalProducer(work.RequiredReturns!); work.OriginalProducerEntered = true;
            var mode = CaptureModeOperation(localOnly: false, requireUneditedConnection: true, originalConnectForm: work);
            if (IsBusy) { mode.AdmissionRefused = true; return Task.CompletedTask; } // Actual attempted prefix stays charged; no fake full Task.
            return StartConnectionFormSubmission(work, ct => ConnectBoundedFormAsync(work, ct));
        }
        catch (Exception error)
        {
            ConnectionCaptureFailure = error; work?.RecordFailure(error, this);
            if (work?.ConnectionMode is not null) return Task.CompletedTask; // Original capture already presented only while current.
            return RefuseFormCapture(error);
        }
    }
    private async Task ConnectBoundedFormAsync(CloudFormSubmission<ConnectionRawForm> work, CancellationToken ct)
    {
        var mode = work.ConnectionMode ?? throw ModeChanged(); mode.Busy = _busyOperation;
        RequireMode(mode, () => OriginalModeActor(mode) && OriginalFormContext(work), ct);
        RequireOutsideConnectionWork(); RequireConnectionCleanupReleased();
        var actual = ConnectSavedConnectionAsync(mode, ct); work.ConnectTask = actual;
        await actual;
        work.ObserveReturn(null); // Actual managed void return, never an invented Options/DTO result.
        if (!ModePresentationCurrent(mode) || !mode.Complete || mode.FirstFailure is not null
            || mode.Preparation is not { } preparation || !ReferenceEquals(mode.ReadySavedOptionsAcknowledgement, preparation.Options)
            || !ReferenceEquals(_options, preparation.Options) || !ReferenceEquals(Client, preparation.PreparedClient)
            || !ReferenceEquals(_http, preparation.ReturnedTransport) || _savedConnectionEditor != mode.Editor
            || HasConnectionDraft || !IsContextReady || IsChangingContext || !AcceptsConnectedWork) throw ModeChanged();
        work.DomainAcknowledgement = preparation.Options; // Exact accepted ready/file-backed tuple; no physical or authentication grant.
    }

    private bool TryRetireCompletedConnectForm(CloudFormSubmission<ConnectionRawForm> work)
    {
        // Called in the original combined capture order under the existing guard.
        if (work.ConnectTask is not { IsCompletedSuccessfully: true } connect
            || ReferenceEquals(_connectionSubmissions.LastOrDefault(), work) || work.Action is not { } frame
            || work.FirstFailure is not null || work.BookkeepingFailure is not null || !work.ReturnObserved || work.ReturnedValue is not null
            || !work.ConnectionInputReadReturned || work.ConnectionInputReadBorrow is not null
            || work.RequiredReturns is not { } facts || work.DomainAcknowledgement is not CloudConnectionOptions acknowledgement
            || work.ConnectionMode is not { Complete: true, WorkJoined: true, RequestedLocalOnly: false } mode
            || !ReferenceEquals(mode.OriginalConnectForm, work) || mode.FirstFailure is not null || mode.UnreceivedTaskCount != 0
            || mode.RequiresProcessExit || ReferenceEquals(LastConnectionMode, mode) || ReferenceEquals(_connectionModeInput, mode.Identity)
            || work.ConnectionPreparation is not null // Configure keeps its separate original predicate.
            || mode.Preparation is not { } preparation || !ReferenceEquals(preparation.Options, acknowledgement)
            || !ReferenceEquals(mode.ReadySavedOptionsAcknowledgement, acknowledgement)
            || !preparation.Prepared || !preparation.Published || preparation.FirstFailure is not null || HasUnconfirmedCleanup(preparation)
            || ReferenceEquals(LastConnectionPreparation, preparation)
            || !preparation.RestoreEntered || !preparation.RestoreTaskReceived || !preparation.RestoreTaskJoined || !preparation.RestoreReturned
            || preparation.RestoreResultWasNull is null || !preparation.RestoreTaskReferenceReleased || preparation.RestoreTask is not null
            || work.DirectInitializationTask is not { IsCompletedSuccessfully: true } initialization
            || work.ProducerTask is not { IsCompletedSuccessfully: true } full || !ReferenceEquals(mode.ProducerTask, full)
            || work.CommandTask is not { IsCompletedSuccessfully: true } command || work.BodyTask is not { IsCompletedSuccessfully: true } body
            || mode.SettingsWriteTask is not { IsCompletedSuccessfully: true } write
            || !mode.SettingsMoveEntered || !mode.SettingsMoveReturned || !mode.TemporaryCleanupEntered || !mode.TemporaryCleanupReturned) return false;
        var modeIndex = _connectionModes.FindIndex(item => ReferenceEquals(item, mode));
        if (modeIndex < 0) return false;
        var removed = false; var detached = false;
        void RestoreUncut()
        {
            if (frame.IsExplicitlyRetired) return;
            if (removed && !_connectionModes.Any(item => ReferenceEquals(item, mode)))
                _connectionModes.Insert(Math.Min(modeIndex, _connectionModes.Count), mode);
            if (detached && mode.OriginalConnectForm is null) mode.OriginalConnectForm = work;
            removed = detached = false;
        }
        try
        {
            full.GetAwaiter().GetResult(); command.GetAwaiter().GetResult(); body.GetAwaiter().GetResult(); connect.GetAwaiter().GetResult(); write.GetAwaiter().GetResult();
            if (!ReferenceEquals(initialization.GetAwaiter().GetResult(), preparation)
                || !JoinedOptionalOriginalVoidTask(mode.InitialPreservationTask) || !JoinedOptionalOriginalVoidTask(mode.FinalPreservationTask)
                || (mode.OriginalPreserve is null) != (mode.InitialPreservationTask is null)
                || (mode.OriginalPreserve is null) != (mode.FinalPreservationTask is null)) return false;
            if (preparation.InitializationPreservationEntered
                && (!preparation.InitializationPreservationReturned || !JoinedOriginalVoidTask(preparation.InitializationPreservationTask))) return false;
            if (!preparation.InitializationPreservationEntered && preparation.InitializationPreservationTask is not null) return false;
            if (preparation.RestoreResultWasNull == false && !JoinedOriginalVoidTask(mode.AccountLoadTask)
                || preparation.RestoreResultWasNull == true && mode.AccountLoadTask is not null) return false;
            if (preparation.OriginalTransport is not null && (!preparation.PreviousDisposeEntered || !preparation.PreviousDisposeReturned)) return false;
            if (mode.Children.Any(child => !child.Joined || !child.Returned
                || child.Actual is { } actual && !JoinedOriginalVoidTask(actual)
                || child.Actual is null && !(child.CredentialBearing && child.ReferenceReleased))) return false;
            if (!work.Session.ObserveRequiredReturn(facts, 0, null) || !work.Session.ObserveRequiredReturn(facts, 1, null)
                || !work.Session.ObserveFullReturn(facts, full)) return false;
            if (!work.Session.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn,
                connect, acknowledgement, null, Array.Empty<FormRecoveryFailure>(), out var prepared)) return false;
            work.RetirementPreparation = prepared;
            if (!ConnectionFormUnborrowed() || ReferenceEquals(LastConnectionMode, mode)
                || ReferenceEquals(LastConnectionPreparation, preparation) || ReferenceEquals(_connectionModeInput, mode.Identity)
                || mode.FirstFailure is not null || preparation.FirstFailure is not null || !mode.Complete || !mode.WorkJoined) return false;
            _connectionModes.RemoveAt(modeIndex); removed = true;
            mode.OriginalConnectForm = null; detached = true; // Actual same-mode reverse borrow ends before common commit.
            if (!work.Session.ConfirmOriginalBorrowRelease(prepared!, this) || !work.Session.TryCommitRetirement(prepared!, out var receipt))
            { RestoreUncut(); return false; }
            work.RetirementReceipt = receipt; return true;
        }
        catch (Exception error)
        {
            work.RecordFailure(error, work.Session); // Raw FIRST survives even a fallible pure-link restoration.
            Exception retained = error;
            try { RestoreUncut(); }
            catch (Exception later) { work.RecordFailure(later, this); retained = new AggregateException(error, later); }
            RecordConnectionTrackingFailure(retained); // Borrowed diagnostic follows the actual restore attempt.
        }
        return false;
    }

    internal bool TryRelinquishClosedConnectionInput(out FormRecoveryClosedSnapshotReceipt? receipt)
    {
        receipt = null;
        return _connectionRecovery is { } recovery
            && recovery.TryGetOwnedInputStamp(out var exactCurrent)
            && recovery.TryRelinquishClosedInput(this, exactCurrent, out receipt);
    }

    internal bool TryAcknowledgeConnectionInputReadFailure(CloudFormSubmission<ConnectionRawForm> work,
        Exception exactFirstFailure, FormRecoveryFailure[] exactOrderedFailures)
    {
        if (work is null) return false;
        return OrderedFailureReaderCustody.TryAcknowledgeFailedBorrow(
            work.Session, this, work, work.ConnectionInputReadBorrow,
            work.ConnectionInputReadReturned, work.ConnectionInputReadKnownFailedReturned,
            work.ConnectionInputReadFailure, exactFirstFailure, exactOrderedFailures,
            () => { work.ConnectionInputReadKnownFailedReturned = true; work.ConnectionInputReadBorrow = null; });
    }
}

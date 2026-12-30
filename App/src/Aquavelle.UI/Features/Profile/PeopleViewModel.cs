// SPDX-License-Identifier: MPL-2.0
using Aquavelle.UI.Platform;
using System.Collections.ObjectModel;
using System.Globalization;
using Aquavelle.UI.Recovery;
using Aquavelle.UI.Localization;
using Aquavelle.Platform.Client;
using Innvt.Framework.Core.Recovery;
using Innvt.Framework.Avalonia.Presentation;
using System.Text.Json.Nodes;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

#pragma warning disable MVVMTK0034 // Explicit original-context publications commit guarded backing fields.
namespace Aquavelle.UI.Features.Profile;

public partial class PeopleViewModel : ConnectedFeatureViewModel
{
    private SelectedStorageInputUse? _selectedInput;
    internal SelectedStorageInputUse? SelectedInputWork => _selectedInput;

    private readonly ILocalAttachmentFiles files;
    public PeopleViewModel(CloudSessionViewModel session, ILocalAttachmentFiles files) : base(session)
    {
        this.files = files;
        _profileSaveRetentionScope = new(ProfileSaveRetention.MaximumUnresolvedFrames, ProfileSaveRetention.MaximumAcknowledgedHistory, this);
        Picker = new(session);
        Session.PropertyChanging += ActorChanging;
        Session.PropertyChanged += ActorChanged;
        CaptureProfileInput();
    }
    private Guid? _editingProfileId;
    private object _profileEditor = new(), _profileInput = new();
    private long _profileEditorVersion, _actorVersion;
    private bool _profileInputClosed, _profileEpochFailed, _profileSaveAdmitted;
    private FormRecoverySession<ConnectedProfileRawForm>? _profileRecovery;
    internal sealed record ProfileDraftValues(string? Bio, bool IsPublic, Guid? EditingProfileId, long? ExpectedRevision,
        bool IsEditing, Guid? AccountId, Guid? ActingProfileId, string? Gateway, long ContextVersion, long EditorVersion);
    private sealed record ProfileHistoryDomain(object Editor, long ActorVersion, CancellationToken Token,
        PlatformClient? Client, AccountDto? Account, ProfileDto? Profile, long ContextVersion, string Gateway,
        FormRecoveryRetentionScope.HistoryUseIdentity Use);
    private ProfileHistoryDomain? _profileHistoryDomain;
    private FormRecoverySession<ConnectedProfileRawForm>? _profileAcceptedSession;
    private FormRecoverySession<ConnectedProfileRawForm>.OwnedInputStamp? _profileAcceptedStamp;
    private ProfileDraftValues? _profileAcceptedValues;
    private readonly List<ProfileSaveWork> _profileSaves = [];
    internal FormRecoverySession<ConnectedProfileRawForm>? ProfileRecovery => _profileRecovery;
    internal IReadOnlyList<ProfileSaveWork> ProfileSaves => _profileSaves.AsReadOnly();
    internal Exception? ProfileCaptureFailure { get; private set; }
    internal Exception? ProfileClosedSnapshotFailure { get; private set; }
    // Only the deliberate existing pre-PATCH guard constructs this exact local outcome.
    internal sealed record ProfileLocalRefusal(object WorkIdentity, ArgumentException Failure);
    internal sealed record ProfileLocalRefusalAcknowledgement(object WorkIdentity, ProfileLocalRefusal Outcome);
    internal sealed class ProfileSaveWork(FeaturePublication publication, FormRecoverySession<ConnectedProfileRawForm> recovery,
        FormRecoverySession<ConnectedProfileRawForm>.OwnedInputStamp inputStamp, ProfileDraftValues values,
        PlatformClient client, AccountDto account, ProfileDto profile,
        CancellationToken token, object editor, object input, long actorVersion)
    {
        internal FeaturePublication Publication { get; } = publication;
        internal FormRecoverySession<ConnectedProfileRawForm> Recovery { get; } = recovery;
        internal FormRecoverySession<ConnectedProfileRawForm>.OwnedInputStamp InputStamp { get; } = inputStamp;
        internal ProfileDraftValues Values { get; } = values;
        internal FormRecoverySession<ConnectedProfileRawForm>.SnapshotBorrow? InputReadBorrow { get; set; }
        internal bool InputReadReturned { get; set; }
        internal bool InputReadKnownFailedReturned { get; set; }
        internal Exception? InputReadFailure { get; set; }
        internal Exception? InputReadFailureReportingFailure { get; set; }
        internal Exception? InputReadBorrowFailure { get; set; }
        internal Exception? InputReadBorrowReportingFailure { get; set; }
        internal PlatformClient Client { get; } = client;
        internal AccountDto Account { get; } = account;
        internal ProfileDto Profile { get; } = profile;
        internal CancellationToken Token { get; } = token;
        internal object Editor { get; } = editor;
        internal object Input { get; } = input;
        internal long ActorVersion { get; } = actorVersion;
        internal FormRecoverySession<ConnectedProfileRawForm>.OriginalAction Action { get; set; } = null!;
        internal object LocalRefusalIdentity { get; } = new();
        internal ProfileLocalRefusal? LocalRefusal { get; set; }
        internal bool LocalRefusalStatusAccepted { get; set; }
        internal ProfileLocalRefusalAcknowledgement? LocalRefusalAcknowledgement { get; set; }
        internal FormRecoverySession<ConnectedProfileRawForm>.OptionalReturnNonEntryWitness? LocalPatchNonentry { get; set; }
        internal ProfileInput? ParsedRequest { get; set; }
        internal Task<ProfileDto>? SendTask { get; set; }
        internal Task? ProducerTask { get; private set; }
        internal Task? CommandTask { get; set; }
        internal FormRecoverySession<ConnectedProfileRawForm>.ReturnFacts? PatchReturns { get; set; }
        internal ProfileDto? SavedBaselineAcknowledgement { get; set; }
        internal bool ResponseRejected { get; set; }
        internal ProfileDto? ReturnedValue { get; private set; }
        internal bool ReturnObserved { get; private set; }
        internal Exception? FirstFailure { get; private set; }
        internal object? FirstFailureReceiver { get; private set; }
        internal Exception? BookkeepingFailure { get; private set; }
        internal Exception? RequiredSendBindingFailure { get; private set; }
        internal Exception? OriginalSendFailure { get; private set; }
        internal Exception? RequiredSendFailureReportingFailure { get; private set; }
        internal Exception? OriginalSendFailureReportingFailure { get; private set; }
        internal Exception? ReturnObservationReportingFailure { get; private set; }
        private readonly List<Exception> _failures = [];
        internal IReadOnlyList<Exception> Failures => _failures.AsReadOnly();
        internal void RetainProducer(Task actual)
        {
            ProducerTask = actual;
            try { Recovery.RetainActionTask(Action, actual); }
            catch (Exception error) { BookkeepingFailure ??= error; }
        }
        internal void BindRequiredSend()
        {
            try { if (PatchReturns is { } facts) Recovery.RetainRequiredTask(facts, 0, SendTask!); }
            catch (Exception error)
            {
                // Direct facts only: no collector/report callback may escape before the received Send is joined.
                RequiredSendBindingFailure = error; BookkeepingFailure ??= error;
                FirstFailure ??= error; FirstFailureReceiver ??= Recovery;
            }
        }
        internal void ObserveOriginalSendFailure(Exception error)
        {
            OriginalSendFailure = error;
            FirstFailure ??= error; FirstFailureReceiver ??= Client;
        }
        internal void ReportJoinedSendFailures()
        {
            // The actual Send is already joined. Report E then F, retaining each real reporting failure separately.
            if (RequiredSendBindingFailure is { } binding)
            {
                try { RequiredSendFailureReportingFailure = Fail(Recovery, binding); }
                catch (Exception reporting) { RequiredSendFailureReportingFailure = reporting; BookkeepingFailure ??= reporting; }
            }
            if (OriginalSendFailure is { } send)
            {
                try { OriginalSendFailureReportingFailure = Fail(Client, send); }
                catch (Exception reporting) { OriginalSendFailureReportingFailure = reporting; BookkeepingFailure ??= reporting; }
            }
        }
        internal void ObserveReturn(ProfileDto actual)
        {
            ReturnedValue = actual; ReturnObserved = true;
            try { Recovery.ObserveActionReturn(Action, actual); }
            catch (Exception error) { ReturnObservationReportingFailure = error; BookkeepingFailure ??= error; }
        }
        internal Exception? Fail(object receiver, Exception error)
        {
            FirstFailure ??= error; FirstFailureReceiver ??= receiver;
            if (_failures.Any(previous => ReferenceEquals(previous, error))) return null;
            _failures.Add(error);
            try { Recovery.RecordActionFailure(Action, receiver, error); }
            catch (Exception bookkeeping) { BookkeepingFailure ??= bookkeeping; return bookkeeping; }
            return null;
        }
        internal Exception? HoldRetirementFailure(Exception error)
        {
            BookkeepingFailure ??= error;
            try { return Fail(this, error); }
            catch (Exception reporting) { return reporting; }
        }
    }
    private void ActorChanging(object? sender, System.ComponentModel.PropertyChangingEventArgs args)
    {
        if (args.PropertyName is not (nameof(Session.Account) or nameof(Session.CurrentProfile))) return;
        try { _actorVersion = checked(_actorVersion + 1); }
        catch (Exception error) { _profileEpochFailed = true; ProfileCaptureFailure = error; }
    }
    private void ActorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is not (nameof(Session.Account) or nameof(Session.CurrentProfile))) return;
        CaptureProfileInput(); RefreshProfileRecoveryDetails(notifyRetired: true);
    }
    private void NewProfileEditor() => NewProfileEditor(null);
    private void NewProfileEditor(Action<object>? recordOwnedEditor)
    {
        RetireProfileRecoveryDetails();
        var previous = _profileRecovery;
        previous?.CloseInput(); _profileRecovery = null; _profileHistoryDomain = null;
        _profileAcceptedSession = null; _profileAcceptedStamp = null; _profileAcceptedValues = null;
        if (previous is not null)
        {
            try
            {
                if (previous.TryGetOwnedInputStamp(out var exactClosedCurrent))
                    previous.TryRelinquishClosedInput(this, exactClosedCurrent, out _);
            }
            catch (Exception error) { ProfileClosedSnapshotFailure ??= error; }
            // Optional own-root disposition cannot block privacy clearing or replace raw/producer FIRST.
            // Original actions/captures/Tasks/errors/ACKs and shared charges keep their actual owners.
        }
        _profileEditor = new(); _profileInput = new(); recordOwnedEditor?.Invoke(_profileEditor);
        if (!_profileEpochFailed) ProfileCaptureFailure = null;
        try { _profileEditorVersion = checked(_profileEditorVersion + 1); }
        catch (Exception error) { _profileEpochFailed = true; ProfileCaptureFailure = error; }
    }
    private void SetProfileRaw<T>(ref T field, T value, string property)
    {
        if (IsDisposed || _profileInputClosed || EqualityComparer<T>.Default.Equals(field, value)) return;
        var editor = _profileEditor; var input = _profileInput; var actor = _actorVersion;
        var context = Session.ContextVersion; var token = ContextToken;
        try
        {
            OnPropertyChanging(property);
            if (IsDisposed || _profileInputClosed || !ReferenceEquals(editor, _profileEditor)
                || !ReferenceEquals(input, _profileInput) || actor != _actorVersion
                || context != Session.ContextVersion || token != ContextToken) return;
            field = value; _profileInput = new(); CaptureProfileInput(); OnPropertyChanged(property);
        }
        finally
        {
            if (ReferenceEquals(editor, _profileEditor) && actor == _actorVersion
                && context == Session.ContextVersion && token == ContextToken) RefreshProfileRecoveryDetails();
        }
    }
    public string Bio { get => _bio; set => SetProfileRaw(ref _bio, value, nameof(Bio)); }
    public bool IsPublic { get => _isPublic; set => SetProfileRaw(ref _isPublic, value, nameof(IsPublic)); }
    public bool IsEditingProfile { get => _isEditingProfile; set => SetProfileRaw(ref _isEditingProfile, value, nameof(IsEditingProfile)); }
    private bool ProfileHistoryDomainCurrent(ProfileHistoryDomain domain) => ReferenceEquals(domain.Editor, _profileEditor)
        && domain.ActorVersion == _actorVersion && domain.Token == ContextToken
        && ReferenceEquals(domain.Client, Session.Client) && ReferenceEquals(domain.Account, Session.Account)
        && ReferenceEquals(domain.Profile, Session.CurrentProfile) && domain.ContextVersion == Session.ContextVersion
        && domain.Gateway == Session.ConfiguredGateway;
    private ProfileHistoryDomain PrepareProfileHistoryDomain()
    {
        if (_profileHistoryDomain is { } current && ProfileHistoryDomainCurrent(current)) return current;
        // All fallible identity preparation precedes replacing or closing the old editable root.
        var next = new ProfileHistoryDomain(_profileEditor, _actorVersion, ContextToken, Session.Client, Session.Account,
            Session.CurrentProfile, Session.ContextVersion, Session.ConfiguredGateway,
            _profileSaveRetentionScope.CreateHistoryUseIdentity(this));
        var previous = _profileRecovery;
        previous?.CloseInput(); // If this throws, the old root/domain stay retained and cannot match the new actor.
        _profileRecovery = null; _profileHistoryDomain = next;
        _profileAcceptedSession = null; _profileAcceptedStamp = null; _profileAcceptedValues = null;
        if (previous is not null)
        {
            try
            {
                if (previous.TryGetOwnedInputStamp(out var exactClosedCurrent))
                    previous.TryRelinquishClosedInput(this, exactClosedCurrent, out _);
            }
            catch (Exception error) { ProfileClosedSnapshotFailure ??= error; }
        }
        return next;
    }
    private static ProfileDraftValues CopyProfileValues(ConnectedProfileRawForm raw) => new(raw.Bio, raw.IsPublic,
        raw.EditingProfileId, raw.ExpectedRevision, raw.IsEditing, raw.AccountId, raw.ActingProfileId,
        raw.Gateway, raw.ContextVersion, raw.EditorVersion);
    private ProfileDraftValues CaptureProfileInput(bool required = false)
    {
        try
        {
            if (IsDisposed || _profileInputClosed || _profileEpochFailed)
                throw new InvalidOperationException(AppText.Get("ui.save.or.discard.your.current.draft.first"));
            var raw = new ConnectedProfileRawForm(Bio, IsPublic, _editingProfileId, _profileRevision,
                IsEditingProfile, Session.Account?.AccountId, Session.CurrentProfile?.Id,
                Session.ConfiguredGateway, Session.ContextVersion, _profileEditorVersion);
            var values = CopyProfileValues(raw); // Before accepted raw replacement; the successful cache retains only independent values/stamp.
            var domain = PrepareProfileHistoryDomain();
            FormRecoverySession<ConnectedProfileRawForm>.OwnedInputStamp accepted;
            if (_profileRecovery is null)
            {
                _profileRecovery = new(this, raw, originalStore: null, maximumVersion: long.MaxValue,
                    retentionPolicy: ProfileSaveRetention, retentionScope: _profileSaveRetentionScope,
                    sameOriginalFamilyRoot: this, originalHistoryUseIdentity: domain.Use);
                if (!_profileRecovery.TryGetOwnedInputStamp(out var initial))
                    throw new InvalidOperationException("The original People input stamp was not received.");
                accepted = initial;
            }
            else accepted = _profileRecovery.AcceptOwnedInput(raw);
            _profileAcceptedSession = _profileRecovery; _profileAcceptedStamp = accepted; _profileAcceptedValues = values;
            ProfileCaptureFailure = null; return values;
        }
        catch (Exception error) { ProfileCaptureFailure = error; if (required) throw; return null!; }
    }
    internal void SealProfileMemoryInput() { RetireProfileRecoveryDetails(); _profileInputClosed = true; _profileRecovery?.CloseInput(); }
    private bool ProfileContextCurrent(ProfileSaveWork work) => !IsDisposed && !_profileInputClosed && !_profileEpochFailed
        && ReferenceEquals(work.Recovery, _profileRecovery) && ReferenceEquals(work.Editor, _profileEditor)
        && ReferenceEquals(work.Client, Session.Client) && ReferenceEquals(work.Account, Session.Account)
        && ReferenceEquals(work.Profile, Session.CurrentProfile) && work.Token == ContextToken
        && work.ActorVersion == _actorVersion && work.Values.ContextVersion == Session.ContextVersion
        && work.Values.Gateway == Session.ConfiguredGateway && work.Values.EditingProfileId == _editingProfileId
        && Session.IsContextReady && !Session.IsChangingContext;
    private void RequireProfileContext(ProfileSaveWork work)
    {
        work.Token.ThrowIfCancellationRequested();
        if (!ProfileContextCurrent(work)) throw new InvalidOperationException(AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"));
    }
    private Task StartProfileSave()
    {
        if (IsDisposed || _profileInputClosed || IsBusy || _profileSaveAdmitted) return Task.CompletedTask;
        var publication = CapturePublication();
        var originalActor = _actorVersion; var originalEditor = _profileEditor;
        bool CurrentEntry() => IsCurrentPublication(publication) && !_profileInputClosed
            && originalActor == _actorVersion && ReferenceEquals(originalEditor, _profileEditor);
        if (RefuseProfileSaveAdmissionFailure(publication, CurrentEntry)) return Task.CompletedTask;
        if (!Session.IsContextReady || Session.IsChangingContext)
        { TryPublishStatus(publication, AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"), CurrentEntry); return Task.CompletedTask; }
        if (Session.Client is not { } client)
        { TryPublishStatus(publication, AppText.Get("ui.configure.a.gateway.in.profile.local.projects.remain.available"), CurrentEntry); return Task.CompletedTask; }
        if (Session.Account is not { } account || Session.CurrentProfile is not { } profile)
        { TryPublishStatus(publication, AppText.Get("ui.sign.in.and.select.a.profile.for.this.action"), CurrentEntry); return Task.CompletedTask; }
        RetireCompletedProfilePatches();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previousBorrow = _profileSetupBorrow; _profileSetupBorrow = new object();
        ProfileSaveWork? enteredWork = null;
        try
        {
            var command = AdmitOperation(() =>
            {
                var values = CaptureProfileInput(required: true);
                if (!CurrentEntry()) return Task.CompletedTask;
                var recovery = _profileRecovery!;
                var work = CaptureProfileSave(recovery, values, stamp => new ProfileSaveWork(publication, recovery, stamp, values, client, account, profile,
                    ContextToken, _profileEditor, _profileInput, _actorVersion), publication, CurrentEntry);
                if (work is null) return Task.CompletedTask;
                enteredWork = work;
                try { if (work.PatchReturns is { } facts) recovery.BeginOriginalProducer(facts); }
                catch (Exception error) { work.Fail(this, error); throw; }
                _profileSaveAdmitted = true;
                var actual = ProfileSaveCoreAsync(work, gate.Task); work.RetainProducer(actual); return actual;
            }, () => TryPublishStatus(publication, AppText.Get("retry"), CurrentEntry));
            if (enteredWork is not null) enteredWork.CommandTask = command;
            return command;
        }
        catch (Exception error) { ProfileCaptureFailure = error; throw; }
        finally
        {
            try { gate.TrySetResult(); }
            finally { _profileSetupBorrow = previousBorrow; }
        }
    }
    private async Task<ProfileLocalRefusal?> ProfileSaveCoreAsync(ProfileSaveWork work, Task entry)
    {
        await entry;
        var opening = true; Exception? unhandled = null;
        try
        {
            var busyEntered = TryEnterBusy(work.Publication, () => ProfileContextCurrent(work));
            opening = false; RequireProfileContext(work);
            if (!busyEntered) return null;
            var raw = work.Values;
            if (!raw.IsEditing || raw.EditingProfileId != work.Profile.Id || raw.ExpectedRevision is null)
            {
                var refusal = new ArgumentException(AppText.Get("ui.open.your.current.profile.for.editing.first"));
                work.LocalRefusal = new(work.LocalRefusalIdentity, refusal); // Only after that exact guard exception was constructed.
                throw refusal;
            }
            work.ParsedRequest = new ProfileInput(work.Profile.Kind, work.Profile.DisplayName, raw.Bio!,
                work.Profile.CountryCode, work.Profile.Locale, raw.IsPublic, raw.ExpectedRevision);
            RequireProfileContext(work);
            try { if (work.PatchReturns is { } entering) work.Recovery.BeginRequiredReturn(entering, 0); }
            catch (Exception error) { work.Fail(work.Recovery, error); throw; }
            Task<ProfileDto> send;
            try
            {
                send = work.Client.SendAsync<ProfileDto>(HttpMethod.Patch,
                    $"api/v1/identity/profiles/{raw.EditingProfileId:D}", work.ParsedRequest, work.Token);
                work.SendTask = send;
            }
            catch (Exception error) { work.Fail(work.Client, error); throw; }
            work.BindRequiredSend();
            try { work.ObserveReturn(await send); }
            catch (Exception error) { work.ObserveOriginalSendFailure(error); }
            work.ReportJoinedSendFailures();
            if (work.OriginalSendFailure is { } sendFailure)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(sendFailure).Throw();
            RequireProfileContext(work);
            var updated = work.ReturnedValue!;
            RequireReturnedProfileIdentity(work, updated);
            // Real committed baseline/revision precede borrowed callbacks. Later raw stays current.
            _profileRevision = updated.Revision; _savedBio = updated.Bio; _savedPublic = updated.IsPublic;
            work.SavedBaselineAcknowledgement = updated; // Same validated revision/baseline actually installed.
            BindProfileRecoveryBaseline(work.Publication);
            if (ReferenceEquals(work.Input, _profileInput))
            {
                SetProfileReturn(ref _bio, updated.Bio, nameof(Bio), work);
                SetProfileReturn(ref _isPublic, updated.IsPublic, nameof(IsPublic), work);
            }
            if (ProfileContextCurrent(work))
            { CaptureProfileInput(); TryPublishStatus(work.Publication, AppText.Get("ui.profile.saved.refresh.account.to.load.its.updated.revision"), () => ProfileContextCurrent(work)); }
        }
        catch (Exception error)
        {
            work.Fail(this, error);
            if (opening) unhandled = error;
            else if (ProfileContextCurrent(work) && !work.Token.IsCancellationRequested)
            {
                try
                {
                    var accepted = TryPublishStatus(work.Publication, work.ReturnObserved && !work.ResponseRejected && work.ReturnedValue?.Id == work.Values.EditingProfileId
                        ? AppText.Get("ui.profile.saved.refresh.account.to.load.its.updated.revision") + " " + AppText.Get("ui.save.or.discard.your.current.draft.first")
                        : error is PlatformApiException api ? api.Problem.Detail ?? api.Problem.Title
                        : error is ArgumentException or InvalidDataException or NotSupportedException ? error.Message
                        : AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), () => ProfileContextCurrent(work));
                    if (work.LocalRefusal is { } refusal && ReferenceEquals(refusal.Failure, error))
                        work.LocalRefusalStatusAccepted = accepted;
                }
                catch (Exception publication) { work.Fail(this, publication); unhandled = publication; }
            }
        }
        finally
        {
            _profileSaveAdmitted = false;
            if (!IsDisposed && work.Token == ContextToken)
            {
                try { ReleaseBusy(work.Publication); }
                catch (Exception cleanup) { work.Fail(this, cleanup); unhandled = unhandled is null ? cleanup : new AggregateException(unhandled, cleanup); }
            }
            if (ProfileContextCurrent(work)) RefreshProfileRecoveryDetails();
            if (unhandled is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(unhandled).Throw();
        }
        // Actual method return after its original status/Busy/display finally, never an observer envelope.
        return work.LocalRefusal is { } local && ProfileLocalRefusalCurrent(work, local) ? local : null;
    }
    private void SetProfileReturn<T>(ref T field, T value, string property, ProfileSaveWork work)
    {
        if (!ProfileContextCurrent(work) || !ReferenceEquals(work.Input, _profileInput) || EqualityComparer<T>.Default.Equals(field, value)) return;
        OnPropertyChanging(property);
        if (!ProfileContextCurrent(work) || !ReferenceEquals(work.Input, _profileInput)) return;
        field = value; CaptureProfileInput(); OnPropertyChanged(property);
    }
    private long? _profileRevision;
    private string _savedBio = "";
    private bool _savedPublic;
    private bool _isEditingProfile;
    public override bool HasDraft => ProfileCaptureFailure is not null && !ReferenceEquals(ProfileCaptureFailure, _profileAdmissionFailure?.FirstFailure) || _profileSaves.Any(work => ReferenceEquals(work.Editor, _profileEditor) && work.BookkeepingFailure is not null) || IsEditingProfile && (Bio != _savedBio || IsPublic != _savedPublic);

    // One current read-only projection, separate from original form/work custody and saved drafts.
    public sealed record ProfileRecoveryDisplay(string SavedBio, bool SavedIsPublic, bool FieldsChanged)
    {
        public bool HasSavedBio => !string.IsNullOrEmpty(SavedBio);
        public string SavedVisibility => SavedIsPublic ? "public" : "private";
    }
    private ProfileRecoveryDisplay? _profileRecoveryDetails;
    private FeaturePublication? _profileRecoveryBaselinePublication;
    private object? _profileRecoveryBaselineEditor;
    private long _profileRecoveryBaselineActor;
    internal Exception? ProfileRecoveryDisplayFailure { get; private set; }
    public ProfileRecoveryDisplay? ProfileRecoveryDetails => ProfileRecoveryBaselineCurrent()
        && _profileRecoveryDetails is { } value && value.SavedBio == _savedBio && value.SavedIsPublic == _savedPublic
        && value.FieldsChanged == (Bio != _savedBio || IsPublic != _savedPublic) ? value : null;
    public bool HasProfileRecoveryDetails => ProfileRecoveryDetails is not null;
    protected override void RetirePrivatePresentation() => RetireProfileRecoveryDetails();
    private void RetireProfileRecoveryDetails()
    {
        // Pure safe-root denial precedes borrowed actor/context/closure callbacks.
        _profileRecoveryDetails = null; _profileRecoveryBaselinePublication = null; _profileRecoveryBaselineEditor = null;
    }
    private bool ProfileRecoveryBaselineCurrent() => !IsDisposed && !_profileInputClosed && !_profileEpochFailed
        && IsEditingProfile && _editingProfileId is { } id && id != Guid.Empty && _profileRevision is > 0
        && Session.CurrentProfile?.Id == id && Session.IsContextReady && !Session.IsChangingContext
        && _profileRecoveryBaselinePublication is { } publication && IsCurrentPublication(publication)
        && ReferenceEquals(_profileRecoveryBaselineEditor, _profileEditor) && _profileRecoveryBaselineActor == _actorVersion;
    private void BindProfileRecoveryBaseline(FeaturePublication? publication = null)
    {
        RetireProfileRecoveryDetails();
        try
        {
            _profileRecoveryBaselinePublication = publication ?? CapturePublication();
            _profileRecoveryBaselineEditor = _profileEditor; _profileRecoveryBaselineActor = _actorVersion;
        }
        catch (Exception error) { ProfileRecoveryDisplayFailure ??= error; }
    }
    private void RefreshProfileRecoveryDetails(bool notifyRetired = false)
    {
        var priorBorrow = _profileSetupBorrow; var previous = _profileRecoveryDetails;
        ProfileRecoveryDisplay? next = null;
        try
        {
            _profileSetupBorrow = new object();
            var editor = _profileEditor; var input = _profileInput; var actor = _actorVersion;
            var baseline = _profileRecoveryBaselinePublication;
            var read = CaptureRead(nameof(Bio), nameof(IsPublic), nameof(IsEditingProfile),
                nameof(ProfileRecoveryDetails), nameof(HasProfileRecoveryDetails));
            read.TargetCurrent = () => ReferenceEquals(editor, _profileEditor) && ReferenceEquals(input, _profileInput)
                && actor == _actorVersion && ReferenceEquals(baseline, _profileRecoveryBaselinePublication);
            if (!read.Current) return;
            next = ProfileRecoveryBaselineCurrent() ? new(_savedBio, _savedPublic, Bio != _savedBio || IsPublic != _savedPublic) : null;
            if (Equals(previous, next) && !notifyRetired) return;
            if (!Equals(previous, next))
            {
                read.NotifyBackingChanging(nameof(ProfileRecoveryDetails)); if (!read.Current) return;
                read.NotifyBackingChanging(nameof(HasProfileRecoveryDetails)); if (!read.Current) return;
                _profileRecoveryDetails = next;
            }
            foreach (var name in new[] { nameof(ProfileRecoveryDetails), nameof(HasProfileRecoveryDetails) })
            {
                if (!read.Current || !ReferenceEquals(next, _profileRecoveryDetails)) return;
                OnPropertyChanged(name);
            }
        }
        catch (Exception error)
        {
            // Optional display callbacks/allocation never replace an original PATCH/raw/cleanup FIRST.
            ProfileRecoveryDisplayFailure ??= error;
            if (ReferenceEquals(previous, _profileRecoveryDetails) || ReferenceEquals(next, _profileRecoveryDetails))
                _profileRecoveryDetails = null;
        }
        finally { _profileSetupBorrow = priorBorrow; }
    }
    public PeoplePickerViewModel Picker { get; }
    public string[] MemberRoles { get; } = ["viewer", "editor", "manager"];
    [ObservableProperty] private MemberDto? _member;
    [ObservableProperty] private MediaDto? _evidenceMedia;
    private ObservableCollection<ProfileInvitationDto> _readTeamInvitations = [];
    public ObservableCollection<ProfileInvitationDto> TeamInvitations => _readTeamInvitations;
    [ObservableProperty] private ProfileInvitationDto? _teamInvitation;
    private ObservableCollection<ContentDocumentDto> _readPortfolio = [];
    public ObservableCollection<ContentDocumentDto> Portfolio => _readPortfolio;
    private ObservableCollection<MemberDto> _readMembers = [];
    public ObservableCollection<MemberDto> Members => _readMembers;
    private ObservableCollection<PreparedActionDto> _readGuardianActions = [];
    public ObservableCollection<PreparedActionDto> GuardianActions => _readGuardianActions;
    private PreparedActionDto? _guardianAction;
    private object _guardianSelection = new();
    private readonly TimeProvider _guardianClock = TimeProvider.System;
    internal PeopleViewModel(CloudSessionViewModel session, ILocalAttachmentFiles files, TimeProvider guardianClock)
        : this(session, files) { _guardianClock = guardianClock ?? throw new ArgumentNullException(nameof(guardianClock)); }
    public PreparedActionDto? GuardianAction { get => _guardianAction; set => SetGuardianAction(value); }
    public string GuardianArguments => GuardianAction?.Arguments.GetRawText() ?? "";
    private bool SetGuardianAction(PreparedActionDto? value, GuardianReviewWork? review = null)
    {
        if (review is not null && !GuardianSelectionCurrent(review)) return false;
        if (ReferenceEquals(_guardianAction, value)) return true;
        var selection = _guardianSelection; var actor = _actorVersion;
        var context = Session.ContextVersion; var token = ContextToken;
        OnPropertyChanging(nameof(GuardianAction));
        // A callback may publish B (or B then A), or replace the actor before this backing write.
        if (!ReferenceEquals(selection, _guardianSelection) || actor != _actorVersion
            || context != Session.ContextVersion || token != ContextToken
            || review is not null && !GuardianSelectionCurrent(review)) return false;
        _guardianAction = value; var published = new object(); _guardianSelection = published;
        OnPropertyChanged(nameof(GuardianArguments)); OnPropertyChanged(nameof(GuardianAction));
        return ReferenceEquals(published, _guardianSelection) && ReferenceEquals(value, _guardianAction)
            && actor == _actorVersion && context == Session.ContextVersion && token == ContextToken;
    }
    private ObservableCollection<FamilyChildDto> _readChildren = [];
    public ObservableCollection<FamilyChildDto> Children => _readChildren;
    private ObservableCollection<GuardianVerificationDto> _readVerifications = [];
    public ObservableCollection<GuardianVerificationDto> Verifications => _readVerifications;
    private ProfileDto? _publicProfile;
    private static readonly System.ComponentModel.PropertyChangingEventArgs PublicProfileChangingArgs = new(nameof(PublicProfile));
    private static readonly System.ComponentModel.PropertyChangedEventArgs PublicProfileChangedArgs = new(nameof(PublicProfile));
    public ProfileDto? PublicProfile
    {
        get => _publicProfile;
        set
        {
            if (EqualityComparer<ProfileDto?>.Default.Equals(_publicProfile, value)) return;
            var previousBorrow = _profileSetupBorrow; _profileSetupBorrow = new object();
            try
            {
                var previous = _publicProfile;
                OnPublicProfileChanging(value); OnPublicProfileChanging(previous, value);
                OnPropertyChanging(PublicProfileChangingArgs);
                _publicProfile = value;
                OnPublicProfileChanged(value); OnPublicProfileChanged(previous, value);
                OnPropertyChanged(PublicProfileChangedArgs);
            }
            finally { _profileSetupBorrow = previousBorrow; }
        }
    }
    // Same Toolkit8.4.2 generated partial-hook contract, with the complete real setter borrow scoped above.
    partial void OnPublicProfileChanging(ProfileDto? value);
    partial void OnPublicProfileChanging(ProfileDto? oldValue, ProfileDto? newValue);
    partial void OnPublicProfileChanged(ProfileDto? value);
    partial void OnPublicProfileChanged(ProfileDto? oldValue, ProfileDto? newValue);
    [ObservableProperty] private FamilyChildDto? _child;
    [ObservableProperty] private GuardianVerificationDto? _verification;
    private string _bio = "";
    private bool _isPublic;
    [ObservableProperty] private string _memberRole = "viewer";
    [ObservableProperty] private string _childLogin = "";
    [ObservableProperty] private string _childPassword = "";
    [ObservableProperty] private string _childRecoveryPassword = "";
    [ObservableProperty] private string _childName = "";
    [ObservableProperty] private string _childBirthDate = "";
    [ObservableProperty] private string _consentPurpose = "education";
    [ObservableProperty] private bool _consentGranted;
    [ObservableProperty] private string _verificationMethod = "";
    public string[] ConsentPurposes { get; } = ["education", "community", "messaging", "hosted-ai"];
    [RelayCommand] private Task FindProfileAsync()
    {
        var selected = Picker.Selected; var read = CaptureRead(); read.Watch(Picker, nameof(Picker.Selected));
        read.WatchRows(Portfolio, () => Portfolio);
        return StartRead(read, async (current, client, ct) =>
        {
            var id = selected?.Id ?? throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.search.for.and.select.the.intended.profile.first"));
            var profile = await client.GetAsync<ProfileDto>($"api/v1/identity/profiles/{id:D}/public", ct);
            current.Check();
            var portfolio = await client.GetAsync<Page<ContentDocumentDto>>($"api/v1/content/profiles/{id:D}/portfolio", ct);
            current.Value(nameof(PublicProfile), _publicProfile, profile, () => _publicProfile = profile);
            current.Rows(Portfolio, portfolio.Items, true);
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.public.profile.and.portfolio.loaded"));
        });
    }
    [RelayCommand] private Task FollowAsync() => FollowAsync(true);
    [RelayCommand] private Task UnfollowAsync() => FollowAsync(false);
    private Task FollowAsync(bool follow)
    {
        if (IsDisposed) return Task.CompletedTask;
        var profile = PublicProfile; var selected = Picker.Selected;
        var read = CaptureRead(nameof(PublicProfile));
        if (profile is null) read.Watch(Picker, nameof(Picker.Selected));
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            var id = profile?.Id ?? selected?.Id ?? throw new ArgumentException(AppText.Get("ui.search.for.and.select.the.intended.profile.first"));
            await client.SendAsync(follow ? HttpMethod.Post : HttpMethod.Delete, $"api/v1/identity/profiles/{id:D}/follow", null, ct);
            returned = true;
            current.Status(AppText.Get(follow ? "ui.following.profile" : "ui.profile.unfollowed"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task SaveProfileAsync() => StartProfileSave();
    [RelayCommand] private Task ResetChildPasswordAsync()
    {
        if (IsDisposed)
        {
            var stopped = new PresentationCleanup(); ClearChildRecoveryPassword(stopped);
            stopped.ThrowIfFailed(); return Task.CompletedTask;
        }
        var child = Child; var password = ChildRecoveryPassword;
        var read = CaptureRead(nameof(Child), nameof(ChildRecoveryPassword));
        return AdmitOperation(() => ResetChildPasswordCoreAsync(read, child, password), () =>
        {
            var refused = new PresentationCleanup(); ClearChildRecoveryPassword(refused);
            refused.Attempt(() => TryPublishStatus(read.Publication, AppText.Get("retry"), () => read.Current));
            refused.ThrowIfFailed();
        });
    }
    private void ClearChildRecoveryPassword(PresentationCleanup failures)
    {
        if (_childRecoveryPassword == "") return;
        // This explicit sensitive-field cleanup is mandatory even after stopping or a failed observer.
        failures.Attempt(() => OnPropertyChanging(nameof(ChildRecoveryPassword)));
        _childRecoveryPassword = "";
        failures.Attempt(() => OnPropertyChanged(nameof(ChildRecoveryPassword)));
    }
    private async Task ResetChildPasswordCoreAsync(ReadPublication read, FamilyChildDto? child, string password)
    {
        var failures = new PresentationCleanup(); var returned = false;
        try
        {
            await StartRead(read, async (current, client, ct) =>
            {
                if (child is null) throw new ArgumentException(AppText.Get("ui.select.the.child.whose.password.you.are.replacing"));
                if (string.IsNullOrWhiteSpace(password)) throw new ArgumentException(AppText.Get("ui.enter.the.child.s.new.password"));
                await client.SendAsync(HttpMethod.Post, $"api/v1/identity/family/children/{child.AccountId:D}/password",
                    new GuardianChildPasswordInput(password), ct);
                returned = true;
                current.Status(AppText.Get("ui.child.password.replaced.sessions.revoked"));
            }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
        }
        catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        finally { password = ""; ClearChildRecoveryPassword(failures); }
        failures.ThrowIfFailed();
    }
    private void LoadProfileEditor(string bio, bool isPublic, long? revision, Guid? id, bool editing,
        bool committedBaseline, string savedBio, bool savedPublic)
    {
        var previousBorrow = _profileSetupBorrow; _profileSetupBorrow = new object();
        try
        {
            var account = Session.Account; var profile = Session.CurrentProfile; var client = Session.Client;
            var actor = _actorVersion; var context = Session.ContextVersion; var token = ContextToken;
            var keepKnownBaseline = ProfileRecoveryBaselineCurrent();
            NewProfileEditor();
            var editor = _profileEditor; var input = _profileInput;
            _editingProfileId = id; _profileRevision = revision;
            if (committedBaseline) { _savedBio = savedBio; _savedPublic = savedPublic; }
            bool Current() => !IsDisposed && !_profileInputClosed && ReferenceEquals(editor, _profileEditor)
                && ReferenceEquals(input, _profileInput) && actor == _actorVersion && context == Session.ContextVersion
                && token == ContextToken && ReferenceEquals(account, Session.Account)
                && ReferenceEquals(profile, Session.CurrentProfile) && ReferenceEquals(client, Session.Client);
            if (Current() && (committedBaseline || keepKnownBaseline)) BindProfileRecoveryBaseline();
            SetLoadedProfileField(ref _isEditingProfile, editing, nameof(IsEditingProfile), Current);
            SetLoadedProfileField(ref _bio, bio, nameof(Bio), Current);
            SetLoadedProfileField(ref _isPublic, isPublic, nameof(IsPublic), Current);
            if (Current()) { CaptureProfileInput(); RefreshProfileRecoveryDetails(); }
        }
        finally { _profileSetupBorrow = previousBorrow; }
    }
    private void SetLoadedProfileField<T>(ref T field, T value, string property, Func<bool> current)
    {
        if (!current() || EqualityComparer<T>.Default.Equals(field, value)) return;
        OnPropertyChanging(property);
        if (!current()) return;
        field = value; CaptureProfileInput(); OnPropertyChanged(property);
    }
    [RelayCommand] private void EditCurrentProfile()
    {
        if (IsDisposed || _profileInputClosed) return;
        if (HasDraft) { Status = AppText.Get("ui.save.or.discard.your.current.draft.first"); return; }
        if (Session.CurrentProfile is not { } profile) return;
        LoadProfileEditor(profile.Bio, profile.IsPublic, profile.Revision, profile.Id, true,
            committedBaseline: true, profile.Bio, profile.IsPublic);
    }
    [RelayCommand] private void DiscardProfileDraft()
    {
        if (IsDisposed || _profileInputClosed) return;
        LoadProfileEditor(_savedBio, _savedPublic, _profileRevision, _editingProfileId,
            IsEditingProfile, committedBaseline: false, _savedBio, _savedPublic);
    }
    [RelayCommand] private Task LoadMembersAsync()
    {
        var profile = Session.CurrentProfile; var read = CaptureRead();
        read.WatchRows(Members, () => Members);
        return StartRead(read, async (current, client, ct) =>
        {
            if (profile is null) return;
            var members = await client.GetAsync<MemberDto[]>($"api/v1/identity/profiles/{profile.Id:D}/members", ct);
            current.Rows(Members, members, true);
        }, true);
    }
    [RelayCommand] private Task AddMemberAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var profile = Session.CurrentProfile; var selected = Picker.Selected; var role = MemberRole;
        var read = CaptureRead(nameof(MemberRole)); read.Watch(Picker, nameof(Picker.Selected));
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (profile is null) return;
            var id = selected?.Id ?? throw new ArgumentException(AppText.Get("ui.search.for.and.select.the.intended.profile.first"));
            await client.SendAsync<ProfileInvitationDto>(HttpMethod.Post, $"api/v1/identity/profiles/{profile.Id:D}/invitations", new ProfileInvitationInput(id, role), ct);
            returned = true;
            current.Status(AppText.Get("ui.team.invitation.sent.membership.begins.only.after.the.recipient.accepts"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task RemoveMemberAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var profile = Session.CurrentProfile; var member = Member;
        var read = CaptureRead(nameof(Member)); var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (profile is null) return;
            var id = member?.AccountId ?? throw new ArgumentException(AppText.Get("ui.select.the.team.member.to.remove"));
            await client.SendAsync(HttpMethod.Delete, $"api/v1/identity/profiles/{profile.Id:D}/members/{id:D}", null, ct);
            returned = true; current.Status(AppText.Get("ui.membership.removed"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task LoadFamilyAsync()
    {
        var read = CaptureRead();
        read.WatchRows(Children, () => Children);
        return StartRead(read, async (current, client, ct) =>
        {
            var family = await client.GetAsync<FamilyDto>("api/v1/identity/family", ct);
            current.Rows(Children, family.Children, true);
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.family.policy.loaded.guardian.approval.never.overrides.provider.or.adult"));
        }, true);
    }
    [RelayCommand] private Task CreateChildAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var birthDate = ChildBirthDate; var login = ChildLogin; var password = ChildPassword; var name = ChildName;
        var country = Session.CurrentProfile?.CountryCode ?? ""; var language = Session.CurrentProfile?.Locale ?? "en";
        var read = CaptureRead(nameof(ChildBirthDate), nameof(ChildLogin), nameof(ChildPassword), nameof(ChildName));
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (!DateOnly.TryParseExact(birthDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                throw new ArgumentException(AppText.Get("ui.use.a.birth.date.in.yyyy.mm.dd.format"));
            await client.SendAsync(HttpMethod.Post, "api/v1/identity/family/children", new ChildInput(login, password, name, date, country, language), ct);
            returned = true;
            current.Value(nameof(ChildPassword), _childPassword, "", () => _childPassword = "");
            current.Status(AppText.Get("ui.child.enrolment.submitted.approved.guardian.verification.is.required.refresh.family"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task SaveConsentAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var child = Child; var purpose = ConsentPurpose; var granted = ConsentGranted;
        var read = CaptureRead(nameof(Child), nameof(ConsentPurpose), nameof(ConsentGranted)); var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (child is null) return;
            var revision = child.Consents.FirstOrDefault(item => item.Purpose == purpose)?.Revision ?? 0;
            await client.SendAsync<ConsentDto>(HttpMethod.Put, $"api/v1/identity/family/children/{child.AccountId:D}/consents", new ConsentInput(purpose, granted, revision), ct);
            returned = true;
            current.Status(AppText.Get("ui.consent.saved.refresh.family.before.making.another.consent.change"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task LoadGuardianActionsAsync()
    {
        var child = Child; var read = CaptureRead(nameof(Child));
        read.WatchRows(GuardianActions, () => GuardianActions);
        return StartRead(read, async (current, client, ct) =>
        {
            if (child is null) return;
            var page = await client.GetAsync<Page<PreparedActionDto>>($"api/v1/identity/family/children/{child.AccountId:D}/actions", ct);
            current.Rows(GuardianActions, page.Items, true);
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.review.the.child.s.exact.current.proposal.guardian.approval.permits"));
        }, true);
    }
    [RelayCommand] private Task ApproveChildActionAsync() => ReviewChildActionAsync(true);
    [RelayCommand] private Task DeclineChildActionAsync() => ReviewChildActionAsync(false);
    private readonly List<GuardianReviewWork> _guardianReviews = [];
    private bool _guardianReviewAdmitted;
    internal IReadOnlyList<GuardianReviewWork> GuardianReviews => _guardianReviews.AsReadOnly();
    /// <summary>Original live proposal/token and tasks; never a portable form payload or execution receipt.</summary>
    internal sealed class GuardianReviewWork(FeaturePublication publication, PreparedActionDto proposal, bool approved, PlatformClient client,
        AccountDto account, ProfileDto profile, CancellationToken token, long contextVersion,
        string gateway, long actorVersion, object selection)
    {
        internal FeaturePublication Publication { get; } = publication;
        internal PreparedActionDto Proposal { get; } = proposal;
        internal bool Approved { get; } = approved;
        internal PlatformClient Client { get; } = client;
        internal AccountDto Account { get; } = account;
        internal ProfileDto Profile { get; } = profile;
        internal CancellationToken Token { get; } = token;
        internal long ContextVersion { get; } = contextVersion;
        internal string Gateway { get; } = gateway;
        internal long ActorVersion { get; } = actorVersion;
        internal object Selection { get; } = selection;
        internal GuardianActionReviewInput? Request { get; set; }
        internal Task? ProducerTask { get; set; }
        internal Task? SendTask { get; set; }
        internal bool ReturnObserved { get; set; }
        internal Exception? FirstFailure { get; private set; }
        internal object? FirstFailureReceiver { get; private set; }
        private readonly List<Exception> _failures = [];
        internal IReadOnlyList<Exception> Failures => _failures.AsReadOnly();
        internal void Fail(object receiver, Exception error)
        {
            FirstFailure ??= error; FirstFailureReceiver ??= receiver;
            if (!_failures.Any(previous => ReferenceEquals(previous, error))) _failures.Add(error);
        }
    }
    private bool GuardianContextCurrent(GuardianReviewWork work) => !IsDisposed && !_profileEpochFailed
        && ReferenceEquals(work.Client, Session.Client) && ReferenceEquals(work.Account, Session.Account)
        && ReferenceEquals(work.Profile, Session.CurrentProfile) && work.Token == ContextToken
        && work.ContextVersion == Session.ContextVersion && work.Gateway == Session.ConfiguredGateway
        && work.ActorVersion == _actorVersion && Session.IsSignedIn && Session.IsContextReady && !Session.IsChangingContext;
    private bool GuardianSelectionCurrent(GuardianReviewWork work) => GuardianContextCurrent(work)
        && ReferenceEquals(work.Selection, _guardianSelection) && ReferenceEquals(work.Proposal, _guardianAction);
    private void RequireGuardianContext(GuardianReviewWork work)
    {
        work.Token.ThrowIfCancellationRequested();
        if (!GuardianContextCurrent(work)) throw new InvalidOperationException(AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"));
        if (work.Proposal.ExpiresAtUtc <= _guardianClock.GetUtcNow())
            throw new ArgumentException(AppText.Get("ui.load.a.current.unexpired.child.proposal"));
    }
    private static string GuardianReviewStatus(GuardianReviewWork work) => work.Approved
        ? AppText.Get("ui.guardian.permission.recorded.for.this.exact.payload.the.child.must.still.explicitly.approve")
        : AppText.Get("ui.proposal.declined.no.effect.was.executed");
    private Task ReviewChildActionAsync(bool approved)
    {
        if (IsDisposed || IsBusy || _guardianReviewAdmitted) return Task.CompletedTask;
        var publication = CapturePublication();
        var originalActor = _actorVersion;
        bool CurrentEntry() => IsCurrentPublication(publication) && !_profileEpochFailed
            && originalActor == _actorVersion;
        if (Session.IsChangingContext || !Session.IsContextReady)
        { TryPublishStatus(publication, AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"), CurrentEntry); return Task.CompletedTask; }
        if (Session.Client is not { } client)
        { TryPublishStatus(publication, AppText.Get("ui.configure.a.gateway.in.profile.local.projects.remain.available"), CurrentEntry); return Task.CompletedTask; }
        if (!Session.IsSignedIn || Session.Account is not { } account || Session.CurrentProfile is not { } profile)
        { TryPublishStatus(publication, AppText.Get("ui.sign.in.and.select.a.profile.for.this.action"), CurrentEntry); return Task.CompletedTask; }
        if (GuardianAction is not { } proposal || proposal.ExpiresAtUtc <= _guardianClock.GetUtcNow())
        { TryPublishStatus(publication, AppText.Get("ui.load.a.current.unexpired.child.proposal"), CurrentEntry); return Task.CompletedTask; }
        // Selection changes affect later presentation, never the clicked proposal's authenticated Send.
        var work = new GuardianReviewWork(publication, proposal, approved, client, account, profile, ContextToken,
            Session.ContextVersion, Session.ConfiguredGateway, _actorVersion, _guardianSelection);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try { return AdmitOperation(() =>
        {
            _guardianReviews.Add(work); _guardianReviewAdmitted = true;
            var actual = ReviewGuardianCoreAsync(work, entered.Task);
            work.ProducerTask = actual; // Direct original full task before any borrowed busy callback.
            return actual;
        }, () => TryPublishStatus(publication, AppText.Get("retry"), CurrentEntry)); }
        finally { entered.TrySetResult(); }
    }
    private async Task ReviewGuardianCoreAsync(GuardianReviewWork work, Task entered)
    {
        await entered;
        var opening = true; Exception? unhandled = null;
        try
        {
            var busyEntered = TryEnterBusy(work.Publication, () => GuardianContextCurrent(work));
            opening = false;
            RequireGuardianContext(work);
            if (!busyEntered) return;
            work.Request = new(work.Approved, work.Proposal.PayloadSha256);
            RequireGuardianContext(work); // Fresh scope/expiry immediately before the original transmission.
            try
            {
                work.SendTask = work.Client.SendAsync(HttpMethod.Post,
                    $"api/v1/identity/family/actions/{work.Proposal.Id:D}/review", work.Request, work.Token);
                await work.SendTask;
                work.ReturnObserved = true; // This no-result Send completed; it is not the child's effect execution.
            }
            catch (Exception error) { work.Fail(work.Client, error); throw; }
            work.Token.ThrowIfCancellationRequested();
            if (!GuardianContextCurrent(work)) return;
            // Record equality cannot identify which original proposal was reviewed.
            for (var i = 0; i < GuardianActions.Count; i++)
                if (ReferenceEquals(GuardianActions[i], work.Proposal)) { GuardianActions.RemoveAt(i); break; }
            // Removal/pre-write callbacks may select B or B then A. Never clear that later selection.
            if (SetGuardianAction(null, work) && GuardianContextCurrent(work)) TryPublishStatus(work.Publication, GuardianReviewStatus(work), () => GuardianContextCurrent(work));
        }
        catch (Exception error)
        {
            work.Fail(this, error);
            if (opening) unhandled = error;
            else if (GuardianContextCurrent(work) && !work.Token.IsCancellationRequested)
            {
                try
                {
                    TryPublishStatus(work.Publication, work.ReturnObserved ? GuardianReviewStatus(work)
                        : error is PlatformApiException api ? api.Problem.Detail ?? api.Problem.Title
                        : error is ArgumentException or InvalidDataException or NotSupportedException ? error.Message
                        : AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), () => GuardianContextCurrent(work));
                }
                catch (Exception publication) { work.Fail(this, publication); unhandled = publication; }
            }
        }
        finally
        {
            _guardianReviewAdmitted = false;
            if (!IsDisposed && work.Token == ContextToken)
            {
                try { ReleaseBusy(work.Publication); }
                catch (Exception cleanup) { work.Fail(this, cleanup); unhandled = unhandled is null ? cleanup : new AggregateException(unhandled, cleanup); }
            }
            if (unhandled is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(unhandled).Throw();
        }
    }
    [RelayCommand] private Task SubmitVerificationAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var evidence = EvidenceMedia; var method = VerificationMethod;
        var read = CaptureRead(nameof(EvidenceMedia), nameof(VerificationMethod), nameof(Verification)); var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            var id = evidence?.Id ?? throw new ArgumentException(AppText.Get("ui.choose.and.upload.your.verification.evidence.first"));
            var result = await client.SendAsync<GuardianVerificationDto>(HttpMethod.Post, "api/v1/identity/family/verification", new GuardianVerificationInput(id, method), ct);
            returned = true;
            current.Value(nameof(Verification), _verification, result, () => _verification = result);
            current.Status(AppText.Get("ui.guardian.verification.submitted.for.operator.review.submission.is.not.approval"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task LoadVerificationsAsync()
    {
        var read = CaptureRead();
        read.WatchRows(Verifications, () => Verifications);
        return StartRead(read, async (current, client, ct) =>
        {
            var records = await client.GetAsync<GuardianVerificationDto[]>("api/v1/identity/family/verification", ct);
            current.Rows(Verifications, records, true);
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.your.verification.decisions.are.shown.as.returned.by.the.operator"));
        }, true);
    }
    [RelayCommand] private Task ChooseEvidenceAsync()
    {
        if (IsDisposed || IsBusy) return Task.CompletedTask;
        var editor = _profileEditor; var originalFiles = files;
        var uploadRecipients=CaptureReviewedMediaUpload();
        var read = CaptureRead(nameof(EvidenceMedia)); read.TargetCurrent = () => ReferenceEquals(editor, _profileEditor);
        WatchMediaUploadReview(read);
        SelectedStorageInputUse? work = _selectedInput; var hasKnownResult = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if(uploadRecipients is null){current.Status(AppText.Get("ui.media.recipients.refresh.required"));return;}
            var presentationFailed = false;
            try
            {
                work = SelectedStorageInputUse.Begin(ref _selectedInput);
                await work.UseAttachmentAsync(originalFiles, ct, async file =>
                {
                    ct.ThrowIfCancellationRequested(); current.Check();
                    var type = Path.GetExtension(file.FileName).ToLowerInvariant() switch { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".pdf" => "application/pdf", _ => throw new ArgumentException(AppText.Get("ui.choose.png.jpeg.or.pdf.verification.evidence")) };
                    var request = client.UploadMediaAsync(file.Stream, file.FileName, type, ct, purpose: "guardian-verification", reviewedRecipients: uploadRecipients); work.RequestTask = request;
                    var media = await request; work.ActualReturnedValue = media; hasKnownResult = true; ct.ThrowIfCancellationRequested();
                    try
                    {
                        current.Value(nameof(EvidenceMedia), _evidenceMedia, media, () => _evidenceMedia = media);
                        current.Status(AppText.Get("ui.private.evidence.uploaded.for.the.operator.review.uploading.does.not"));
                    }
                    catch (Exception error) when (ReadPublication.IsPresentationFailure(error))
                    { presentationFailed = true; System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ReadPublication.UnwrapPresentationFailure(error)).Throw(); }
                });
            }
            catch (Exception error) when (presentationFailed || work is { ActualReturnedValue: not null, HasUnknownCleanup: true } && ReferenceEquals(error, work.OutcomeFailure))
            {
                // Only this normal return or this exact retained cleanup refusal supplies known-result wording.
                if (work is { ActualReturnedValue: not null, HasUnknownCleanup: true } && ReferenceEquals(error, work.OutcomeFailure)) hasKnownResult = true;
                throw ReadPublication.MarkPresentationFailure(error);
            }
        }, true, presentationFailureStatus: () => hasKnownResult ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    public Task OpenProfileAsync(Guid id)
    {
        var read = CaptureRead();
        read.WatchRows(Portfolio, () => Portfolio);
        return StartRead(read, async (current, client, ct) =>
        {
            var profile = await client.GetAsync<ProfileDto>($"api/v1/identity/profiles/{id:D}/public", ct);
            current.Check();
            var portfolio = await client.GetAsync<Page<ContentDocumentDto>>($"api/v1/content/profiles/{id:D}/portfolio", ct);
            current.Value(nameof(PublicProfile), _publicProfile, profile, () => _publicProfile = profile);
            current.Rows(Portfolio, portfolio.Items, true);
        });
    }
    [RelayCommand] private Task LoadTeamInvitationsAsync()
    {
        var read = CaptureRead();
        read.WatchRows(TeamInvitations, () => TeamInvitations);
        return StartRead(read, async (current, client, ct) =>
        {
            var page = await client.GetAsync<Page<ProfileInvitationDto>>("api/v1/identity/invitations", ct);
            current.Rows(TeamInvitations, page.Items, true);
        }, true);
    }
    [RelayCommand] private Task AcceptTeamInvitationAsync() => RespondTeamAsync("accept");
    [RelayCommand] private Task DeclineTeamInvitationAsync() => RespondTeamAsync("decline");
    private Task RespondTeamAsync(string response)
    {
        if (IsDisposed) return Task.CompletedTask;
        var invitation = TeamInvitation; var rows = TeamInvitations;
        var clicked = CaptureRead(nameof(TeamInvitation));
        var rowsPublication = CaptureRead(); rowsPublication.WatchRows(rows, () => TeamInvitations);
        var returned = false;
        return StartRead(clicked, async (current, client, ct) =>
        {
            if (invitation is null) return;
            await client.SendAsync<ProfileInvitationDto>(HttpMethod.Post, $"api/v1/identity/invitations/{invitation.Id:D}/{response}", null, ct);
            returned = true;
            // The acknowledged original row may be removed even after another row is selected.
            rowsPublication.Step(() => rows.Remove(invitation));
            if (clicked.Current) clicked.Status(AppText.Get("ui.invitation.response.saved.refresh.account.to.load.new.profile.access"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    public override JsonObject CaptureDraft() => new()
    { ["version"] = 1, ["editingProfile"] = IsEditingProfile, ["bio"] = Bio, ["public"] = IsPublic,
        ["revision"] = _profileRevision, ["savedBio"] = _savedBio, ["savedPublic"] = _savedPublic };
    public override void RestoreDraft(JsonObject draft)
    {
        if (draft["version"]?.GetValue<int>() != 1) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.this.private.profile.draft.needs.a.newer.app.version"));
        if (IsDisposed || _profileInputClosed) throw new InvalidOperationException(AppText.Get("ui.save.or.discard.your.current.draft.first"));
        var bio = draft["bio"]?.GetValue<string>() ?? ""; var isPublic = draft["public"]?.GetValue<bool>() ?? false;
        var revision = draft["revision"]?.GetValue<long>(); var savedBio = draft["savedBio"]?.GetValue<string>() ?? "";
        var savedPublic = draft["savedPublic"]?.GetValue<bool>() ?? false; var editing = draft["editingProfile"]?.GetValue<bool>() ?? false;
        LoadProfileEditor(bio, isPublic, revision, Session.CurrentProfile?.Id, editing,
            committedBaseline: true, savedBio, savedPublic);
    }
    internal override Task BeginStop(PresentationCleanup failures) { failures.Attempt(SealProfileMemoryInput); return SelectedStorageInputUse.JoinOriginalStopAsync(Task.WhenAll(base.BeginStop(failures), Picker.BeginStop(failures)), failures, () => _selectedInput); }
    public override void Dispose()
    {
        var cleanup = new PresentationCleanup(); cleanup.Attempt(SealProfileMemoryInput);
        cleanup.Attempt(() =>
        {
            try { TryRelinquishClosedProfileInput(out _); }
            catch (Exception error) { ProfileClosedSnapshotFailure ??= error; }
        });
        cleanup.Attempt(() => Session.PropertyChanging -= ActorChanging);
        cleanup.Attempt(() => Session.PropertyChanged -= ActorChanged);
        cleanup.Attempt(Picker.Dispose); cleanup.Attempt(base.Dispose); cleanup.ThrowIfFailed();
    }
    public override void ClearPrivateContext()
    {
        var previousBorrow = _profileSetupBorrow; _profileSetupBorrow = new object();
        try
        {
            var clear = BeginReadRetirement();
            clear.WatchValues(nameof(PublicProfile), nameof(Child), nameof(Verification), nameof(Member), nameof(TeamInvitation), nameof(GuardianAction), nameof(EvidenceMedia), nameof(ProfileRecoveryDetails), nameof(HasProfileRecoveryDetails)); object? clearEditor = null;
            clear.Step(() => NewProfileEditor(actual => clearEditor = actual));
            clear.TargetCurrent = () => clearEditor is not null && ReferenceEquals(clearEditor, _profileEditor);
            clear.Step(() => { _editingProfileId = null; _bio = ""; _isPublic = _isEditingProfile = false;
                _profileRevision = null; _savedBio = ""; _savedPublic = false; });
            ClearMediaUploadReview(clear);
            clear.Step(Picker.ClearPrivateContext);
            clear.Property(nameof(Members), () => _readMembers = []);
            clear.Property(nameof(Children), () => _readChildren = []);
            clear.Property(nameof(Verifications), () => _readVerifications = []);
            clear.Property(nameof(Portfolio), () => _readPortfolio = []);
            clear.Property(nameof(TeamInvitations), () => _readTeamInvitations = []);
            clear.Property(nameof(GuardianActions), () => _readGuardianActions = []);
            clear.Value(nameof(PublicProfile), _publicProfile, (ProfileDto?)null, () => _publicProfile = null, viewOnly: true);
            clear.Value(nameof(Child), _child, (FamilyChildDto?)null, () => _child = null, viewOnly: true);
            clear.Value(nameof(Verification), _verification, (GuardianVerificationDto?)null, () => _verification = null, viewOnly: true);
            clear.Value(nameof(ChildRecoveryPassword), _childRecoveryPassword, "", () => _childRecoveryPassword = "");
            clear.Value(nameof(ChildPassword), _childPassword, "", () => _childPassword = "");
            clear.Value(nameof(ChildLogin), _childLogin, "", () => _childLogin = "");
            clear.Value(nameof(ChildName), _childName, "", () => _childName = "");
            clear.Value(nameof(ChildBirthDate), _childBirthDate, "", () => _childBirthDate = "");
            clear.Value(nameof(VerificationMethod), _verificationMethod, "", () => _verificationMethod = "");
            clear.Value(nameof(ConsentPurpose), _consentPurpose, "education", () => _consentPurpose = "education");
            clear.Value(nameof(ConsentGranted), _consentGranted, false, () => _consentGranted = false);
            clear.Value(nameof(MemberRole), _memberRole, "viewer", () => _memberRole = "viewer");
            clear.Value(nameof(EvidenceMedia), _evidenceMedia, (MediaDto?)null, () => _evidenceMedia = null, viewOnly: true);
            clear.Value(nameof(Member), _member, (MemberDto?)null, () => _member = null, viewOnly: true);
            clear.Value(nameof(TeamInvitation), _teamInvitation, (ProfileInvitationDto?)null, () => _teamInvitation = null, viewOnly: true);
            clear.Value(nameof(GuardianAction), _guardianAction, (PreparedActionDto?)null,
                () => { _guardianAction = null; _guardianSelection = new(); }, changed: () => OnPropertyChanged(nameof(GuardianArguments)), viewOnly: true);
            clear.Notify(nameof(Bio)); clear.Notify(nameof(IsPublic)); clear.Notify(nameof(IsEditingProfile));
            clear.Notify(nameof(ProfileRecoveryDetails)); clear.Notify(nameof(HasProfileRecoveryDetails));
            if (clear.Current && !IsDisposed && !_profileInputClosed) clear.Step(() => CaptureProfileInput());
            clear.ThrowIfFailed();
        }
        finally { _profileSetupBorrow = previousBorrow; }
    }
}

#pragma warning restore MVVMTK0034

// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Client;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Core.Recovery;
using Innvt.Framework.Avalonia.Presentation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

#pragma warning disable MVVMTK0034 // Explicit original-context publications commit guarded backing fields.
namespace Aquavelle.UI.Features.Projects;

/// <summary>Explicit connected project work; no local project is copied or uploaded implicitly.</summary>
public partial class CloudProjectsViewModel : ConnectedFeatureViewModel
{
    private readonly AppLocaleService locale;
    private readonly ILocalAttachmentFiles files;
    private readonly IWorkspaceArchiveFiles? _archiveFiles;
    public CloudProjectsViewModel(CloudSessionViewModel session, AppLocaleService locale,
        ILocalAttachmentFiles files, IWorkspaceArchiveFiles? archiveFiles = null) : base(session)
    {
        this.locale = locale; this.files = files; _archiveFiles = archiveFiles; _language = locale.Preferences.ContentLanguage;
        _projectRetentionScope = new(ProjectRetention.MaximumUnresolvedFrames, ProjectRetention.MaximumAcknowledgedHistory, this);
        Session.PropertyChanging += OnActorChanging;
        Session.PropertyChanged += OnActorChanged;
        locale.Changed += OnLocaleChanged;
        CaptureInput();
    }
    private Guid? _editingId;
    private long? _revision;
    private ProjectDto? _savedProject;
    private Guid? _editingTaskId;
    private string _savedTask = "";
    private string _saved = "";
    private string? _cursor;
    private ObservableCollection<ProjectDto> _readProjects = [];
    public ObservableCollection<ProjectDto> Projects => _readProjects;
    public ObservableCollection<ProjectTaskDto> Tasks { get; } = [];
    public ObservableCollection<ManualObservationDto> Observations { get; } = [];
    public ObservableCollection<MediaDto> Media { get; } = [];
    public override bool HasDraft => _taskIdentityHeld || CaptureFailure is not null && !ReferenceEquals(CaptureFailure, _projectAdmissionFailure?.FirstFailure) || _submissions.Concat(_transfers).Any(work =>
        ReferenceEquals(work.OriginalEditor, _editorFrame) && work.BookkeepingFailure is not null)
        || IsEditing && Fingerprint() != _saved || TaskFingerprint() != _savedTask || !string.IsNullOrWhiteSpace(ObservationSubject) || !string.IsNullOrWhiteSpace(ObservationValue) || !string.IsNullOrWhiteSpace(ObservationUnit) || !string.IsNullOrWhiteSpace(ObservationNotes);
    private ProjectDto? _selected;
    private static readonly System.ComponentModel.PropertyChangingEventArgs SelectedChangingArgs = new(nameof(Selected));
    private static readonly System.ComponentModel.PropertyChangedEventArgs SelectedChangedArgs = new(nameof(Selected));
    public ProjectDto? Selected
    {
        get => _selected;
        set
        {
            if (EqualityComparer<ProjectDto?>.Default.Equals(_selected, value)) return;
            var previousBorrow = _projectSetupBorrow; _projectSetupBorrow = new object();
            try
            {
                var previous = _selected;
                OnSelectedChanging(value); OnSelectedChanging(previous, value);
                OnPropertyChanging(SelectedChangingArgs);
                _selected = value;
                OnSelectedChanged(value); OnSelectedChanged(previous, value);
                OnPropertyChanged(SelectedChangedArgs);
            }
            finally { _projectSetupBorrow = previousBorrow; }
        }
    }
    // Preserve the pinned Toolkit8.4.2 partial-hook contract through the complete actual setter.
    partial void OnSelectedChanging(ProjectDto? value);
    partial void OnSelectedChanging(ProjectDto? oldValue, ProjectDto? newValue);
    partial void OnSelectedChanged(ProjectDto? value);
    partial void OnSelectedChanged(ProjectDto? oldValue, ProjectDto? newValue);
    private ProjectTaskDto? _selectedTask;
    private static readonly System.ComponentModel.PropertyChangingEventArgs SelectedTaskChangingArgs = new(nameof(SelectedTask));
    private static readonly System.ComponentModel.PropertyChangedEventArgs SelectedTaskChangedArgs = new(nameof(SelectedTask));
    public ProjectTaskDto? SelectedTask
    {
        get => _selectedTask;
        set
        {
            if (EqualityComparer<ProjectTaskDto?>.Default.Equals(_selectedTask, value)) return;
            var previousBorrow = _projectSetupBorrow; _projectSetupBorrow = new object();
            try
            {
                var previous = _selectedTask;
                OnSelectedTaskChanging(value); OnSelectedTaskChanging(previous, value);
                OnPropertyChanging(SelectedTaskChangingArgs);
                _selectedTask = value;
                OnSelectedTaskChanged(value); OnSelectedTaskChanged(previous, value);
                OnPropertyChanged(SelectedTaskChangedArgs);
            }
            finally { _projectSetupBorrow = previousBorrow; }
        }
    }
    // Preserve the pinned Toolkit8.4.2 partial-hook contract through the complete actual setter.
    partial void OnSelectedTaskChanging(ProjectTaskDto? value);
    partial void OnSelectedTaskChanging(ProjectTaskDto? oldValue, ProjectTaskDto? newValue);
    partial void OnSelectedTaskChanged(ProjectTaskDto? value);
    partial void OnSelectedTaskChanged(ProjectTaskDto? oldValue, ProjectTaskDto? newValue);
    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private bool _hasMore;
    private string _name = "", _description = "", _notes = "", _plan = "";
    private string _language;
    private string _taskTitle = "", _observationSubject = "", _observationValue = "", _observationUnit = "", _observationNotes = "";
    private bool _taskCompleted;
    private object _editorFrame = new(), _taskFrame = new();
    private object _projectInput = new(), _taskInput = new(), _observationInput = new();
    private long _editorVersion, _actorVersion;
    private bool _formInputClosed, _epochFailed, _taskIdentityHeld, _saveAdmitted;
    private FormRecoverySession<ConnectedProjectRawForm>? _recovery;
    internal sealed record ProjectDraftValues(Guid? ProjectId, long? ExpectedRevision, Guid? TaskId,
        bool IsEditing, string? Name, string? Description, string? Notes, string? Plan, string? Language,
        string? TaskTitle, bool TaskCompleted, string? ObservationSubject, string? ObservationValue,
        string? ObservationUnit, string? ObservationNotes, string? FormattingCulture, string? ContentLanguage,
        DateTimeOffset? ObservationTime, Guid? AccountId, Guid? ProfileId, string? Gateway,
        long ContextVersion, long EditorVersion);
    private sealed record ProjectHistoryDomain(object Editor, long ActorVersion, CancellationToken Token,
        PlatformClient? Client, AccountDto? Account, ProfileDto? Profile, long ContextVersion, string Gateway,
        FormRecoveryRetentionScope.HistoryUseIdentity Use);
    private ProjectHistoryDomain? _projectHistoryDomain;
    private FormRecoverySession<ConnectedProjectRawForm>? _projectAcceptedSession;
    private FormRecoverySession<ConnectedProjectRawForm>.OwnedInputStamp? _projectAcceptedStamp;
    private ProjectDraftValues? _projectAcceptedValues;
    private readonly List<ProjectSubmission> _submissions = [];
    private readonly List<ProjectSubmission> _transfers = [];
    internal IReadOnlyList<ProjectSubmission> Transfers => _transfers.AsReadOnly();
    internal FormRecoverySession<ConnectedProjectRawForm>? Recovery => _recovery;
    internal IReadOnlyList<ProjectSubmission> Submissions => _submissions.AsReadOnly();
    internal Exception? CaptureFailure { get; private set; }
    internal Exception? ClosedSnapshotFailure { get; private set; }
    internal bool TaskIdentityHeld => _taskIdentityHeld;
    internal enum SaveKind { Project, Task, Observation, Open, Media }

    /// <summary>Original live work is retained separately from raw, portable input facts.</summary>
    internal sealed class ProjectSubmission(FeaturePublication publication, FormRecoverySession<ConnectedProjectRawForm> recovery,
        FormRecoverySession<ConnectedProjectRawForm>.OwnedInputStamp inputStamp, ProjectDraftValues values,
        SaveKind kind, PlatformClient client, AccountDto account,
        ProfileDto profile, CancellationToken token, object editor, object taskEditor,
        object projectInput, object taskInput, object observationInput, long actorVersion,
        CultureInfo culture, Guid[] previousTaskIds, string savedProjectFingerprint)
    {
        internal FeaturePublication Publication { get; } = publication;
        internal FormRecoverySession<ConnectedProjectRawForm> Recovery { get; } = recovery;
        internal FormRecoverySession<ConnectedProjectRawForm>.OwnedInputStamp InputStamp { get; } = inputStamp;
        internal ProjectDraftValues Values { get; } = values;
        internal FormRecoverySession<ConnectedProjectRawForm>.SnapshotBorrow? InputReadBorrow { get; set; }
        internal bool InputReadReturned { get; set; }
        internal bool InputReadKnownFailedReturned { get; set; }
        internal Exception? InputReadFailure { get; set; }
        internal Exception? InputReadFailureReportingFailure { get; set; }
        internal Exception? InputReadBorrowFailure { get; set; }
        internal Exception? InputReadBorrowReportingFailure { get; set; }
        internal SaveKind Kind { get; } = kind;
        internal PlatformClient OriginalClient { get; } = client;
        internal AccountDto OriginalAccount { get; } = account;
        internal ProfileDto OriginalProfile { get; } = profile;
        internal CancellationToken OriginalToken { get; } = token;
        internal object OriginalEditor { get; } = editor;
        internal object OriginalTaskEditor { get; } = taskEditor;
        internal object OriginalProjectInput { get; } = projectInput;
        internal object OriginalTaskInput { get; } = taskInput;
        internal object OriginalObservationInput { get; } = observationInput;
        internal long ActorVersion { get; } = actorVersion;
        internal CultureInfo OriginalCulture { get; } = culture;
        internal IReadOnlyList<Guid> PreviousTaskIds { get; } = Array.AsReadOnly(previousTaskIds);
        internal string SavedProjectFingerprint { get; } = savedProjectFingerprint;
        internal FormRecoverySession<ConnectedProjectRawForm>.OriginalAction Action { get; set; } = null!;
        internal object? ParsedRequest { get; set; }
        internal Task<ProjectDto>? SendTask { get; set; }
        internal Guid TargetProjectId { get; init; }
        internal Task<ProjectDto>? GetTask { get; set; }
        internal Task<ChosenAttachment?>? PickerTask { get; set; }
        internal ChosenAttachment? ChosenFile { get; set; }
        internal bool PickerReturnObserved { get; set; }
        internal MediaUploadRecipientDto? ReviewedUploadRecipients { get; init; }
        internal Func<bool>? UploadReviewCurrent { get; init; }
        internal Task<MediaDto>? UploadTask { get; set; }
        internal MediaDto? UploadedMedia { get; set; }
        internal bool UploadReturnObserved { get; set; }
        internal string? AttachmentPath { get; set; }
        internal bool CleanupAttempted { get; set; }
        internal Exception? CleanupFailure { get; set; }
        internal Task? ProducerTask { get; private set; }
        internal Task? CommandTask { get; set; }
        internal FormRecoverySession<ConnectedProjectRawForm>.ReturnFacts? CleanProjectReturns { get; set; }
        internal ProjectDto? SavedBaselineAcknowledgement { get; set; }
        internal ProjectDto? ReturnedValue { get; private set; }
        internal ProjectTaskDto? AttributedReturnedTask { get; set; }
        internal bool ReturnObserved { get; private set; }
        internal bool ResponseRejected { get; set; }
        internal InvalidDataException? ResponseIdentityFailure { get; set; }
        internal Exception? FirstFailure { get; private set; }
        internal object? FirstFailureReceiver { get; private set; }
        internal Exception? BookkeepingFailure { get; private set; }
        internal Exception? RequiredSendBindingFailure { get; private set; }
        internal Exception? RequiredSendFailure { get; private set; }
        internal Exception? BindingFailureReportingFailure { get; private set; }
        internal Exception? SendFailureReportingFailure { get; private set; }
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
            try { if (CleanProjectReturns is { } facts) Recovery.RetainRequiredTask(facts, 0, SendTask!); }
            catch (Exception error)
            {
                // Only direct holders before the actual received Send has been joined.
                RequiredSendBindingFailure = error; BookkeepingFailure ??= error;
                FirstFailure ??= error; FirstFailureReceiver ??= Recovery;
            }
        }
        internal void ReportRequiredSendFailures(Exception? sendFailure)
        {
            RequiredSendFailure ??= sendFailure; // Direct F before a fallible E/F reporter can run.
            if (RequiredSendBindingFailure is { } binding)
            {
                try { BindingFailureReportingFailure ??= RecordFailure(Recovery, binding); }
                catch (Exception reporting) { BindingFailureReportingFailure ??= reporting; BookkeepingFailure ??= reporting; }
            }
            if (sendFailure is not null)
            {
                try { SendFailureReportingFailure ??= RecordFailure(OriginalClient, sendFailure); }
                catch (Exception reporting) { SendFailureReportingFailure ??= reporting; BookkeepingFailure ??= reporting; }
            }
        }
        internal void ObserveReturn(ProjectDto actual)
        {
            ReturnedValue = actual; ReturnObserved = true;
            try { Recovery.ObserveActionReturn(Action, actual); }
            catch (Exception error) { ReturnObservationReportingFailure ??= error; BookkeepingFailure ??= error; }
        }
        internal Exception? RecordFailure(object receiver, Exception error)
        {
            FirstFailure ??= error; FirstFailureReceiver ??= receiver;
            if (_failures.Any(prior => ReferenceEquals(prior, error))) return null;
            _failures.Add(error);
            try { Recovery.RecordActionFailure(Action, receiver, error); }
            catch (Exception bookkeeping) { BookkeepingFailure ??= bookkeeping; return bookkeeping; }
            return null;
        }
        internal Exception? HoldRetirementFailure(Exception error)
        {
            BookkeepingFailure ??= error;
            try { return RecordFailure(this, error); }
            catch (Exception later) { return later; }
        }
    }

    private void OnActorChanging(object? sender, System.ComponentModel.PropertyChangingEventArgs args)
    {
        if (args.PropertyName is not (nameof(Session.Account) or nameof(Session.CurrentProfile))) return;
        try { _actorVersion = checked(_actorVersion + 1); }
        catch (Exception error) { _epochFailed = true; CaptureFailure = error; }
    }
    private void OnLocaleChanged(object? sender, EventArgs args) => CaptureInput();
    private void OnActorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    { if (args.PropertyName is nameof(Session.Account) or nameof(Session.CurrentProfile)) CaptureInput(); }
    private object InputIdentity(SaveKind kind) => kind switch
    { SaveKind.Project => _projectInput, SaveKind.Task => _taskInput, _ => _observationInput };
    private void SetRaw<T>(ref T field, T value, string property, SaveKind kind)
    {
        if (IsDisposed || _formInputClosed || EqualityComparer<T>.Default.Equals(field, value)) return;
        var editor = _editorFrame; var input = InputIdentity(kind); var actor = _actorVersion;
        var context = Session.ContextVersion; var token = ContextToken;
        OnPropertyChanging(property);
        if (IsDisposed || _formInputClosed || !ReferenceEquals(editor, _editorFrame)
            || !ReferenceEquals(input, InputIdentity(kind)) || actor != _actorVersion
            || context != Session.ContextVersion || token != ContextToken) return;
        field = value;
        switch (kind) { case SaveKind.Project: _projectInput = new(); break; case SaveKind.Task: _taskInput = new(); break; default: _observationInput = new(); break; }
        CaptureInput();
        OnPropertyChanged(property);
    }
    private void AdvanceEditor() => AdvanceEditor(null);
    private void AdvanceEditor(Action<object>? recordOwnedEditor)
    {
        var previous = _recovery;
        previous?.CloseInput(); _recovery = null; _projectHistoryDomain = null;
        _projectAcceptedSession = null; _projectAcceptedStamp = null; _projectAcceptedValues = null;
        if (previous is not null)
        {
            try
            {
                if (previous.TryGetOwnedInputStamp(out var exactClosedCurrent))
                    previous.TryRelinquishClosedInput(this, exactClosedCurrent, out _);
            }
            catch (Exception error) { ClosedSnapshotFailure ??= error; }
            // Only the replaced session's own editable roots are optional. Original work/raw/
            // Tasks/errors/ACKs and shared family charges remain with their actual owners.
        }
        _editorFrame = new(); _taskFrame = new(); _taskIdentityHeld = false; recordOwnedEditor?.Invoke(_editorFrame);
        if (!_epochFailed) CaptureFailure = _projectAdmissionFailure?.FirstFailure;
        _projectInput = new(); _taskInput = new(); _observationInput = new();
        try { _editorVersion = checked(_editorVersion + 1); }
        catch (Exception error) { _epochFailed = true; CaptureFailure = error; }
    }
    // Only the universal original actor/editor operands identify this history-use domain.
    // Task frame, target/revision, raw identity, locale and media review retain their kind-specific owners.
    private bool ProjectHistoryDomainCurrent(ProjectHistoryDomain domain) => ReferenceEquals(domain.Editor, _editorFrame)
        && domain.ActorVersion == _actorVersion && domain.Token == ContextToken
        && ReferenceEquals(domain.Client, Session.Client) && ReferenceEquals(domain.Account, Session.Account)
        && ReferenceEquals(domain.Profile, Session.CurrentProfile) && domain.ContextVersion == Session.ContextVersion
        && domain.Gateway == Session.ConfiguredGateway;
    private ProjectHistoryDomain PrepareProjectHistoryDomain()
    {
        if (_projectHistoryDomain is { } current && ProjectHistoryDomainCurrent(current)) return current;
        var next = new ProjectHistoryDomain(_editorFrame, _actorVersion, ContextToken, Session.Client, Session.Account,
            Session.CurrentProfile, Session.ContextVersion, Session.ConfiguredGateway,
            _projectRetentionScope.CreateHistoryUseIdentity(this));
        var previous = _recovery;
        previous?.CloseInput(); // Actual common close marks only the old editable input; no user callback or fallback.
        _recovery = null; _projectHistoryDomain = next;
        _projectAcceptedSession = null; _projectAcceptedStamp = null; _projectAcceptedValues = null;
        if (previous is not null)
        {
            try
            {
                if (previous.TryGetOwnedInputStamp(out var closed))
                    previous.TryRelinquishClosedInput(this, closed, out _);
            }
            catch (Exception error) { ClosedSnapshotFailure ??= error; }
        }
        return next;
    }
    private static ProjectDraftValues CopyProjectValues(ConnectedProjectRawForm raw) => new(raw.ProjectId,
        raw.ExpectedRevision, raw.TaskId, raw.IsEditing, raw.Name, raw.Description, raw.Notes, raw.Plan,
        raw.Language, raw.TaskTitle, raw.TaskCompleted, raw.ObservationSubject, raw.ObservationValue,
        raw.ObservationUnit, raw.ObservationNotes, raw.FormattingCulture, raw.ContentLanguage,
        raw.ObservationTime, raw.AccountId, raw.ProfileId, raw.Gateway, raw.ContextVersion, raw.EditorVersion);
    private ProjectDraftValues CaptureInput(bool required = false, DateTimeOffset? observationTime = null)
    {
        try
        {
            if (IsDisposed || _formInputClosed || _epochFailed)
                throw new InvalidOperationException(AppText.Get("ui.save.or.discard.the.current.draft.first"));
            var raw = new ConnectedProjectRawForm(_editingId, _revision, _editingTaskId, IsEditing,
                Name, Description, Notes, Plan, Language, TaskTitle, TaskCompleted,
                ObservationSubject, ObservationValue, ObservationUnit, ObservationNotes,
                locale.FormattingCulture.Name, locale.Preferences.ContentLanguage, observationTime,
                Session.Account?.AccountId, Session.CurrentProfile?.Id, Session.ConfiguredGateway,
                Session.ContextVersion, _editorVersion);
            var values = CopyProjectValues(raw); // Preallocate independent values before changing accepted input.
            var domain = PrepareProjectHistoryDomain();
            FormRecoverySession<ConnectedProjectRawForm>.OwnedInputStamp accepted;
            if (_recovery is null)
            {
                _recovery = new(this, raw, originalStore: null, maximumVersion: long.MaxValue,
                    retentionPolicy: ProjectRetention, retentionScope: _projectRetentionScope,
                    sameOriginalFamilyRoot: this, originalHistoryUseIdentity: domain.Use);
                if (!_recovery.TryGetOwnedInputStamp(out var initial))
                    throw new InvalidOperationException("The original connected project input stamp was not received.");
                accepted = initial;
            }
            else accepted = _recovery.AcceptOwnedInput(raw);
            _projectAcceptedSession = _recovery; _projectAcceptedStamp = accepted; _projectAcceptedValues = values;
            CaptureFailure = _projectAdmissionFailure?.FirstFailure; return values;
        }
        catch (Exception error) { CaptureFailure = error; if (required) throw; return null!; }
    }
    internal void SealFormInput()
    {
        _formInputClosed = true;
        _recovery?.CloseInput();
        SealProtectedExportPassword();
    }
    internal override Task BeginStop(PresentationCleanup failures)
    {
        failures.Attempt(() => ClearProtectedExportPassword(failures));
        SealFormInput();
        return base.BeginStop(failures);
    }
    public override void Dispose()
    {
        var cleanup = new PresentationCleanup();
        cleanup.Attempt(() => ClearProtectedExportPassword(cleanup));
        cleanup.Attempt(SealFormInput);
        cleanup.Attempt(() =>
        {
            try { TryRelinquishClosedProjectInput(out _); }
            catch (Exception error) { ClosedSnapshotFailure ??= error; }
        });
        cleanup.Attempt(() => Session.PropertyChanging -= OnActorChanging);
        cleanup.Attempt(() => Session.PropertyChanged -= OnActorChanged);
        cleanup.Attempt(() => locale.Changed -= OnLocaleChanged);
        cleanup.Attempt(base.Dispose); cleanup.ThrowIfFailed();
    }
    private bool OriginalActor(ProjectSubmission work) => !IsDisposed && !_formInputClosed && !_epochFailed
        && ReferenceEquals(work.OriginalClient, Session.Client) && ReferenceEquals(work.OriginalAccount, Session.Account)
        && ReferenceEquals(work.OriginalProfile, Session.CurrentProfile) && work.OriginalToken == ContextToken
        && work.ActorVersion == _actorVersion && work.Values.ContextVersion == Session.ContextVersion
        && work.Values.Gateway == Session.ConfiguredGateway && Session.IsContextReady && !Session.IsChangingContext;
    private bool OriginalContext(ProjectSubmission work) => OriginalActor(work)
        && ReferenceEquals(work.Recovery, _recovery) && ReferenceEquals(work.OriginalEditor, _editorFrame)
        && (work.Kind != SaveKind.Media || work.UploadReviewCurrent?.Invoke() == true)
        && (work.Kind != SaveKind.Open || ReferenceEquals(work.OriginalProjectInput, _projectInput)
            && ReferenceEquals(work.OriginalTaskInput, _taskInput) && ReferenceEquals(work.OriginalObservationInput, _observationInput)
            && ReferenceEquals(work.OriginalTaskEditor, _taskFrame));
    private void RequireOriginalContext(ProjectSubmission work)
    {
        work.OriginalToken.ThrowIfCancellationRequested();
        if (!OriginalContext(work)) throw new InvalidOperationException(AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"));
    }
    private Task StartSave(SaveKind kind)
    {
        if (IsDisposed || _formInputClosed || IsBusy || _saveAdmitted) return Task.CompletedTask;
        var publication = CapturePublication();
        var originalActor = _actorVersion; var originalEditor = _editorFrame;
        bool CurrentEntry() => IsCurrentPublication(publication) && !_formInputClosed
            && originalActor == _actorVersion && ReferenceEquals(originalEditor, _editorFrame);
        if (RefuseProjectAdmissionFailure(publication, CurrentEntry)) return Task.CompletedTask;
        if (Session.IsChangingContext || !Session.IsContextReady)
        { TryPublishStatus(publication, AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"), CurrentEntry); return Task.CompletedTask; }
        if (Session.Client is not { } client)
        { TryPublishStatus(publication, AppText.Get("ui.configure.a.gateway.in.profile.local.projects.remain.available"), CurrentEntry); return Task.CompletedTask; }
        if (Session.Account is not { } account || Session.CurrentProfile is not { } profile)
        { TryPublishStatus(publication, AppText.Get("ui.sign.in.and.select.a.profile.for.this.action"), CurrentEntry); return Task.CompletedTask; }
        if (kind == SaveKind.Task && _taskIdentityHeld)
        { TryPublishStatus(publication, AppText.Get("ui.save.or.discard.the.task.draft.first"), CurrentEntry); return Task.CompletedTask; }
        if (kind == SaveKind.Project) RetireCompletedProjectSaves();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previousBorrow = _projectSetupBorrow; _projectSetupBorrow = new object();
        ProjectSubmission? enteredWork = null;
        try
        {
            var command = AdmitOperation(() =>
            {
                var culture = CultureInfo.ReadOnly((CultureInfo)locale.FormattingCulture.Clone());
                var values = CaptureInput(required: true, observationTime: kind == SaveKind.Observation ? DateTimeOffset.UtcNow : null);
                if (!CurrentEntry()) return Task.CompletedTask;
                var recovery = _recovery!;
                var work = CaptureProjectSubmission(recovery, values, stamp => new ProjectSubmission(publication, recovery, stamp, values, kind, client, account, profile, ContextToken,
                    _editorFrame, _taskFrame, _projectInput, _taskInput, _observationInput, _actorVersion,
                    culture, _savedProject?.Tasks.Select(task => task.Id).ToArray() ?? [], _saved), publication, CurrentEntry);
                if (work is null) return Task.CompletedTask;
                enteredWork = work;
                try { if (work.CleanProjectReturns is { } facts) recovery.BeginOriginalProducer(facts); }
                catch (Exception error) { work.RecordFailure(this, error); throw; }
                _saveAdmitted = true;
                var actual = SaveCoreAsync(work, gate.Task);
                work.RetainProducer(actual); return actual;
            }, () => TryPublishStatus(publication, AppText.Get("retry"), CurrentEntry));
            if (enteredWork is not null) enteredWork.CommandTask = command;
            return command;
        }
        catch (Exception error) { CaptureFailure = error; throw; }
        finally
        {
            try { gate.TrySetResult(); }
            finally { _projectSetupBorrow = previousBorrow; }
        }
    }
    private async Task SaveCoreAsync(ProjectSubmission work, Task entry)
    {
        await entry;
        var opening = true;
        Exception? unhandled = null;
        try
        {
            var busyEntered = TryEnterBusy(work.Publication, () => OriginalContext(work));
            opening = false;
            if (work.OriginalToken.IsCancellationRequested || !OriginalActor(work))
                RequireOriginalContext(work);
            if (!busyEntered) return;
            var raw = work.Values;
            object request; string path; HttpMethod method = HttpMethod.Post;
            switch (work.Kind)
            {
                case SaveKind.Project:
                    RequireText(raw.Name!, 200, 800); RequireText(raw.Description!, 2000, 8000);
                    RequireText(raw.Notes!, 20000, 80000); RequireText(raw.Plan!, 20000, 80000);
                    request = new ProjectInput(raw.Name!, raw.Description!, raw.Notes!, raw.Plan!, raw.Language!, raw.ExpectedRevision);
                    method = raw.ProjectId is null ? HttpMethod.Post : HttpMethod.Put;
                    path = raw.ProjectId is { } id ? $"api/v1/app-services/projects/{id:D}" : "api/v1/app-services/projects";
                    break;
                case SaveKind.Task:
                    if (!CanAddSubmittedItem(work)) return;
                    RequireText(raw.TaskTitle!, 200, 800);
                    request = new ProjectTaskDto(raw.TaskId ?? Guid.Empty, raw.TaskTitle!, raw.TaskCompleted,
                        raw.TaskId is { } taskId && taskId != Guid.Empty ? raw.ExpectedRevision : null);
                    path = $"api/v1/app-services/projects/{raw.ProjectId:D}/tasks";
                    break;
                default:
                    if (!CanAddSubmittedItem(work)) return;
                    RequireText(raw.ObservationSubject!, 200, 800); RequireText(raw.ObservationNotes!, 2000, 8000); RequireText(raw.ObservationUnit!, 64, 256);
                    double? value = null;
                    if (!string.IsNullOrWhiteSpace(raw.ObservationValue))
                    {
                        if (!double.TryParse(raw.ObservationValue, NumberStyles.Float, work.OriginalCulture, out var number) || !double.IsFinite(number))
                            throw new ArgumentException(AppText.Get("ui.enter.a.finite.observation.value.using.your.chosen.number.format"));
                        value = number;
                    }
                    request = new ManualObservationDto(Guid.Empty, raw.ObservationSubject!, value, raw.ObservationUnit!, raw.ObservationNotes!, raw.ObservationTime!.Value);
                    path = $"api/v1/app-services/projects/{raw.ProjectId:D}/observations";
                    break;
            }
            work.ParsedRequest = request; RequireOriginalContext(work);
            try { if (work.CleanProjectReturns is { } entering) work.Recovery.BeginRequiredReturn(entering, 0); }
            catch (Exception error) { work.RecordFailure(work.Recovery, error); throw; }
            Task<ProjectDto> send;
            try { send = work.OriginalClient.SendAsync<ProjectDto>(method, path, request, work.OriginalToken); }
            catch (Exception error) { work.RecordFailure(work.OriginalClient, error); throw; }
            work.SendTask = send;
            work.BindRequiredSend(); // A rejected common binding cannot skip joining the actual received child.
            ProjectDto returned;
            try { returned = await send; }
            catch (Exception error) { work.ReportRequiredSendFailures(error); throw; }
            work.ObserveReturn(returned); // Direct known return precedes optional diagnostics and publication.
            work.ReportRequiredSendFailures(null);
            RequireOriginalContext(work);
            AdoptCommittedProject(work);
            if (!OriginalContext(work)) return;
            if (work.Kind == SaveKind.Task) AdoptCommittedTask(work);
            else if (work.Kind == SaveKind.Observation && ReferenceEquals(work.OriginalObservationInput, _observationInput))
            {
                SetReturnedObservation(ref _observationSubject, nameof(ObservationSubject), work);
                SetReturnedObservation(ref _observationValue, nameof(ObservationValue), work);
                SetReturnedObservation(ref _observationUnit, nameof(ObservationUnit), work);
                SetReturnedObservation(ref _observationNotes, nameof(ObservationNotes), work);
            }
            if (!OriginalContext(work)) return;
            TryPublishStatus(work.Publication, AppText.Get(work.Kind switch
            {
                SaveKind.Project => "ui.project.saved.to.this.gateway.profile.local.work.was.not",
                SaveKind.Task => _taskIdentityHeld ? "ui.save.or.discard.the.task.draft.first" : "ui.task.saved.to.the.connected.project",
                _ => "ui.manual.observation.saved.with.its.actual.observation.time"
            }), () => OriginalContext(work));
        }
        catch (Exception error)
        {
            work.RecordFailure(this, error);
            if (opening) unhandled = error;
            else if (OriginalContext(work) && !work.OriginalToken.IsCancellationRequested)
            {
                try
                {
                    TryPublishStatus(work.Publication, work.ReturnObserved && !work.ResponseRejected
                        ? AppText.Get("ui.project.saved.to.this.gateway.profile.local.work.was.not") + " " + AppText.Get("ui.save.or.discard.the.current.draft.first")
                        : error is PlatformApiException api ? api.Problem.Detail ?? api.Problem.Title
                        : error is ArgumentException or InvalidDataException or NotSupportedException ? error.Message
                        : AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), () => OriginalContext(work));
                }
                catch (Exception publication) { work.RecordFailure(this, publication); unhandled = publication; }
            }
        }
        finally
        {
            _saveAdmitted = false;
            if (!IsDisposed && work.OriginalToken == ContextToken)
            {
                try { ReleaseBusy(work.Publication); }
                catch (Exception cleanup)
                {
                    work.RecordFailure(this, cleanup);
                    unhandled = unhandled is null ? cleanup : new AggregateException(unhandled, cleanup);
                }
            }
            if (unhandled is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(unhandled).Throw();
        }
    }
    private bool CanAddSubmittedItem(ProjectSubmission work)
    {
        if (work.Values.ProjectId is null || work.Values.IsEditing && ProjectFingerprint(work.Values) != work.SavedProjectFingerprint)
        { TryPublishStatus(work.Publication, AppText.Get("ui.save.project.changes.before.adding.a.task.observation.or.media"), () => OriginalContext(work)); return false; }
        return true;
    }
    private static string ProjectFingerprint(ProjectDraftValues raw) => new JsonArray(raw.Name, raw.Description, raw.Notes, raw.Plan, raw.Language).ToJsonString();
    private static string ProjectFingerprint(ProjectDto item) => new JsonArray(item.Name, item.Description, item.Notes, item.Plan, item.Language).ToJsonString();
    private static string TaskFingerprint(ProjectTaskDto task) => string.IsNullOrEmpty(task.Title) && !task.Completed ? "" : new JsonArray(task.Title, task.Completed).ToJsonString();
    private InvalidDataException RejectProjectResponse(ProjectSubmission work)
    {
        work.ResponseRejected = true; // Before localization/allocation or any success feedback can run.
        var error = new InvalidDataException(AppText.Get("ui.project.response.identity.mismatch"));
        work.ResponseIdentityFailure = error; return error;
    }
    private void RequireReturnedProjectIdentity(ProjectSubmission work, ProjectDto item)
    {
        var target = work.Kind is SaveKind.Open or SaveKind.Media ? work.TargetProjectId : work.Values.ProjectId;
        // These original routes are profile-scoped, including another account's authorized team
        // membership. This is the captured selected ProfileId, never AccountId/personal ownership.
        if (item.Id == Guid.Empty || target is { } requested && item.Id != requested
            || item.OwnerProfileId != work.OriginalProfile.Id || item.Revision <= 0)
            throw RejectProjectResponse(work);
        // Child DTOs expose no parent field. Validate their actual identities without inventing one.
        if (item.Tasks is null || item.Observations is null || item.Media is null
            || item.Tasks.Any(row => row is null || row.Id == Guid.Empty)
            || item.Observations.Any(row => row is null || row.Id == Guid.Empty)
            || item.Media.Any(row => row is null || row.Id == Guid.Empty)
            || item.Tasks.Select(row => row.Id).Distinct().Count() != item.Tasks.Length
            || item.Observations.Select(row => row.Id).Distinct().Count() != item.Observations.Length
            || item.Media.Select(row => row.Id).Distinct().Count() != item.Media.Length)
            throw RejectProjectResponse(work);
        var compareAndSwap = work.Kind == SaveKind.Project && work.Values.ProjectId is not null
            || work.Kind == SaveKind.Task && work.ParsedRequest is ProjectTaskDto updatedTask && updatedTask.Id != Guid.Empty;
        var expected = work.ParsedRequest switch
        { ProjectInput project => project.ExpectedRevision, ProjectTaskDto submittedTask => submittedTask.ExpectedRevision, _ => null };
        if (compareAndSwap)
        {
            // Current Save/Task service locks the expected parent revision and increments once.
            if (expected is not { } revision || revision <= 0 || item.Revision - 1 != revision)
                throw RejectProjectResponse(work);
        }
        else if (work.Kind != SaveKind.Open && work.Values.ExpectedRevision is > 0
            && item.Revision <= work.Values.ExpectedRevision.Value)
            throw RejectProjectResponse(work); // Append/attach may legitimately skip concurrent revisions.
        if (work.Kind == SaveKind.Task && work.ParsedRequest is ProjectTaskDto submitted && submitted.Id != Guid.Empty
            && (item.Tasks is null || item.Tasks.Count(row => row is not null && row.Id == submitted.Id) != 1))
            throw RejectProjectResponse(work);
        if (work.Kind == SaveKind.Media && (work.UploadedMedia is not { } media || media.Id == Guid.Empty
            || item.Media is null || item.Media.Count(row => row is not null && row.Id == media.Id) != 1))
            throw RejectProjectResponse(work);
    }
    private void AdoptCommittedProject(ProjectSubmission work)
    {
        if (!OriginalContext(work)) return;
        var item = work.ReturnedValue!;
        RequireReturnedProjectIdentity(work, item); // Retained DTO is literal; no wrong target becomes a baseline.
        if (work.Kind == SaveKind.Open)
            { _editingTaskId = null; _savedTask = ""; _taskIdentityHeld = false; }
        // Direct committed facts precede borrowed publication, even when later text is still dirty.
        _editingId = item.Id; _revision = item.Revision; _savedProject = item; _saved = ProjectFingerprint(item);
        if (work.Kind == SaveKind.Project) work.SavedBaselineAcknowledgement = item; // Same validated baseline actually installed above.
        if (work.Kind == SaveKind.Task) AdoptCommittedTaskFacts(work);
        if (ReferenceEquals(work.OriginalProjectInput, _projectInput))
        {
            var input = _projectInput;
            SetReturnedProject(ref _name, item.Name, nameof(Name), work, input);
            SetReturnedProject(ref _description, item.Description, nameof(Description), work, input);
            SetReturnedProject(ref _notes, item.Notes, nameof(Notes), work, input);
            SetReturnedProject(ref _plan, item.Plan, nameof(Plan), work, input);
            SetReturnedProject(ref _language, item.Language, nameof(Language), work, input);
        }
        if (!OriginalContext(work)) return;
        if (!ReferenceEquals(Selected, item))
        {
            OnPropertyChanging(nameof(Selected));
            if (!OriginalContext(work)) return;
            // The original project owner performs a context-fenced returned commit or clears private backing state before borrowed notifications.
            _selected = item; OnPropertyChanged(nameof(Selected));
        }
        if (!OriginalContext(work)) return;
        ReplaceRows(Tasks, item.Tasks, work); ReplaceRows(Observations, item.Observations, work); ReplaceRows(Media, item.Media, work);
        if (!OriginalContext(work)) return;
        if (!IsEditing)
        {
            OnPropertyChanging(nameof(IsEditing));
            if (!OriginalContext(work)) return;
            // The original project owner performs a context-fenced returned commit or clears private backing state before borrowed notifications.
            _isEditing = true; OnPropertyChanged(nameof(IsEditing));
        }
        if (!OriginalContext(work)) return;
        OnPropertyChanged(nameof(HasSavedProject));
        if (!OriginalContext(work)) return;
        var index = Projects.ToList().FindIndex(row => row.Id == item.Id);
        if (index >= 0) Projects[index] = item; else Projects.Insert(0, item);
        if (OriginalContext(work)) CaptureInput();
    }
    private void SetReturnedProject(ref string field, string value, string property, ProjectSubmission work, object input)
    {
        if (!OriginalContext(work) || !ReferenceEquals(input, _projectInput) || field == value) return;
        OnPropertyChanging(property);
        if (!OriginalContext(work) || !ReferenceEquals(input, _projectInput)) return;
        field = value; CaptureInput(); OnPropertyChanged(property);
    }
    private void SetReturnedObservation(ref string field, string property, ProjectSubmission work)
    {
        if (!OriginalContext(work) || !ReferenceEquals(work.OriginalObservationInput, _observationInput) || field == "") return;
        OnPropertyChanging(property);
        if (!OriginalContext(work) || !ReferenceEquals(work.OriginalObservationInput, _observationInput)) return;
        field = ""; CaptureInput(); OnPropertyChanged(property);
    }
    private void ReplaceRows<T>(ObservableCollection<T> rows, IEnumerable<T> values, ProjectSubmission work)
    {
        if (!OriginalContext(work)) return; rows.Clear();
        foreach (var value in values) { if (!OriginalContext(work)) return; rows.Add(value); }
    }
    private void AdoptCommittedTaskFacts(ProjectSubmission work)
    {
        if (!OriginalContext(work) || !ReferenceEquals(work.OriginalTaskEditor, _taskFrame)) return;
        var submitted = (ProjectTaskDto)work.ParsedRequest!;
        var candidates = work.ReturnedValue!.Tasks.Where(task => submitted.Id != Guid.Empty
            ? task.Id == submitted.Id
            : !work.PreviousTaskIds.Contains(task.Id) && task.Title == submitted.Title && task.Completed == submitted.Completed).ToArray();
        if (candidates.Length != 1 || candidates[0].Id == Guid.Empty)
        { _taskIdentityHeld = true; return; }
        var task = candidates[0]; work.AttributedReturnedTask = task;
        _editingTaskId = task.Id; _savedTask = TaskFingerprint(task); _taskIdentityHeld = false;
    }
    private void AdoptCommittedTask(ProjectSubmission work)
    {
        if (!OriginalContext(work) || !ReferenceEquals(work.OriginalTaskEditor, _taskFrame)
            || work.AttributedReturnedTask is not { } task) return;
        if (ReferenceEquals(work.OriginalTaskInput, _taskInput))
        {
            ClearSubmittedTaskField(ref _taskTitle, "", nameof(TaskTitle), work);
            ClearSubmittedTaskField(ref _taskCompleted, false, nameof(TaskCompleted), work);
            if (OriginalContext(work) && ReferenceEquals(work.OriginalTaskEditor, _taskFrame)
                && ReferenceEquals(work.OriginalTaskInput, _taskInput))
            {
                var resetFrame = new object(); _taskFrame = resetFrame; _editingTaskId = null; _savedTask = "";
                OnPropertyChanging(nameof(SelectedTask));
                if (!OriginalContext(work) || !ReferenceEquals(resetFrame, _taskFrame)) return;
                // The original project owner performs a context-fenced returned commit or clears private backing state before borrowed notifications.
                _selectedTask = null; OnPropertyChanged(nameof(SelectedTask));
                if (OriginalContext(work)) CaptureInput();
            }
        }
        else
        {
            OnPropertyChanging(nameof(SelectedTask));
            if (!OriginalContext(work) || !ReferenceEquals(work.OriginalTaskEditor, _taskFrame)) return;
            // The original project owner performs a context-fenced returned commit or clears private backing state before borrowed notifications.
            _selectedTask = task; OnPropertyChanged(nameof(SelectedTask));
            if (OriginalContext(work)) CaptureInput();
        }
    }
    private void ClearSubmittedTaskField<T>(ref T field, T value, string property, ProjectSubmission work)
    {
        if (!OriginalContext(work) || !ReferenceEquals(work.OriginalTaskEditor, _taskFrame)
            || !ReferenceEquals(work.OriginalTaskInput, _taskInput) || EqualityComparer<T>.Default.Equals(field, value)) return;
        OnPropertyChanging(property);
        if (!OriginalContext(work) || !ReferenceEquals(work.OriginalTaskEditor, _taskFrame)
            || !ReferenceEquals(work.OriginalTaskInput, _taskInput)) return;
        field = value; CaptureInput(); OnPropertyChanged(property);
    }
    public string Name { get => _name; set => SetRaw(ref _name, value, nameof(Name), SaveKind.Project); }
    public string Description { get => _description; set => SetRaw(ref _description, value, nameof(Description), SaveKind.Project); }
    public string Notes { get => _notes; set => SetRaw(ref _notes, value, nameof(Notes), SaveKind.Project); }
    public string Plan { get => _plan; set => SetRaw(ref _plan, value, nameof(Plan), SaveKind.Project); }
    public string Language { get => _language; set => SetRaw(ref _language, value, nameof(Language), SaveKind.Project); }
    public string TaskTitle { get => _taskTitle; set => SetRaw(ref _taskTitle, value, nameof(TaskTitle), SaveKind.Task); }
    public bool TaskCompleted { get => _taskCompleted; set => SetRaw(ref _taskCompleted, value, nameof(TaskCompleted), SaveKind.Task); }
    public string ObservationSubject { get => _observationSubject; set => SetRaw(ref _observationSubject, value, nameof(ObservationSubject), SaveKind.Observation); }
    public string ObservationValue { get => _observationValue; set => SetRaw(ref _observationValue, value, nameof(ObservationValue), SaveKind.Observation); }
    public string ObservationUnit { get => _observationUnit; set => SetRaw(ref _observationUnit, value, nameof(ObservationUnit), SaveKind.Observation); }
    public string ObservationNotes { get => _observationNotes; set => SetRaw(ref _observationNotes, value, nameof(ObservationNotes), SaveKind.Observation); }
    public bool HasSavedProject => _editingId is not null;
    [RelayCommand] public Task RefreshAsync() => LoadAsync(false);
    [RelayCommand] private Task MoreAsync() => LoadAsync(true);
    private Task LoadAsync(bool append)
    {
        var cursor = _cursor; var read = CaptureRead();
        read.WatchRows(Projects, () => Projects);
        return StartRead(read, async (current, client, ct) =>
        {
            var page = await client.GetAsync<Page<ProjectDto>>("api/v1/app-services/projects?limit=20" + (append && cursor is not null ? "&cursor=" + Uri.EscapeDataString(cursor) : ""), ct);
            current.Check(); if (!append) current.Step(Projects.Clear);
            foreach (var item in page.Items)
            { current.Check(); if (!Projects.Any(row => row.Id == item.Id)) current.Step(() => Projects.Add(item)); }
            current.Step(() => _cursor = page.NextCursor);
            current.Value(nameof(HasMore), _hasMore, _cursor is not null, () => _hasMore = _cursor is not null);
            current.Status(Projects.Count == 0 ? Aquavelle.UI.Localization.AppText.Get("ui.no.connected.projects.yet.projects.on.this.device.remain.separate") : Aquavelle.UI.Localization.AppText.Get("ui.connected.projects.loaded.for.this.acting.profile"));
        }, true);
    }
    [RelayCommand] private Task ReviewExportScopeAsync()
    {
        if (IsDisposed || _formInputClosed || IsBusy) return Task.CompletedTask;
        var read = CaptureRead(nameof(Selected));
        if (Selected is not { } selected)
        { read.Status(AppText.Get("ui.project.export.choose.saved")); return Task.CompletedTask; }
        var profileId = Session.CurrentProfile?.Id;
        var accountId = Session.Account?.AccountId;
        read.WatchRows(Projects, () => Projects);
        read.TargetCurrent = () => !_formInputClosed && ReferenceEquals(Selected, selected)
            && Projects.Any(item => ReferenceEquals(item, selected));
        return StartRead(read, async (current, client, ct) =>
        {
            var result = await client.PreviewProjectExportAsync(selected.Id, selected.Revision, ct);
            current.Check();
            if (result.ProjectId != selected.Id || result.OwnerProfileId != profileId || result.Revision != selected.Revision
                || result.TaskCount is < 0 or > 100 || result.ObservationCount is < 0 or > 100
                || result.Media is null || result.Media.Length > 20 || result.ProtectedDownloadAvailable)
                throw new InvalidDataException(AppText.Get("ui.project.export.scope.incompatible"));
            // Consume the existing saved-value producer only after the same original preview
            // and read context are admitted. This is still a review, never a protected file/save.
            var snapshot = await client.ReadProjectExportSnapshotAsync(selected.Id, selected.Revision, ct);
            current.Check(); ct.ThrowIfCancellationRequested();
            if (snapshot.AccountId != accountId || snapshot.OwnerProfileId != profileId
                || snapshot.ProjectId != selected.Id || snapshot.Revision != selected.Revision
                || snapshot.Format != ProjectSnapshotInspector.Format || snapshot.SchemaVersion != 1
                || snapshot.UpdatedAtUtc.Ticks != result.UpdatedAtUtc.Ticks
                || snapshot.UpdatedAtUtc.Offset != result.UpdatedAtUtc.Offset)
                throw new InvalidDataException(AppText.Get("ui.project.export.snapshot.incompatible"));
            ProjectSnapshotInspection inspected;
            // The non-expandable stream cannot grow beyond the producer's existing2MiB bound.
            // Its original owned buffer is cleared on writer, schema, currentness and cancel failure.
            var plaintext = new byte[ProjectExportSnapshotDto.MaximumPlaintextUtf8Bytes];
            try
            {
                using var encoded = new MemoryStream(plaintext, writable: true);
                encoded.SetLength(0);
                try { JsonSerializer.Serialize(encoded, snapshot, PlatformJsonContext.Default.ProjectExportSnapshotDto); }
                catch (NotSupportedException error)
                { throw new InvalidDataException(AppText.Get("ui.project.export.snapshot.bound"), error); }
                ct.ThrowIfCancellationRequested(); current.Check();
                try { inspected = ProjectSnapshotInspector.Inspect(plaintext.AsMemory(0, checked((int)encoded.Length))); }
                catch (InvalidDataException error)
                { throw new InvalidDataException(AppText.Get("ui.project.export.snapshot.validation.failed"), error); }
                if (inspected.TaskCount != result.TaskCount || inspected.ObservationCount != result.ObservationCount
                    || inspected.AttachmentMetadataCount != result.Media.Length
                    || !snapshot.Project.Media.SequenceEqual(result.Media))
                    throw new InvalidDataException(AppText.Get("ui.project.export.snapshot.coverage.changed"));
            }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(plaintext); }
            // No retained snapshot/buffer, raw edit, saved baseline or destination is published.
            current.Check();
            current.Status(AppText.Format("ui.project.export.scope.received", inspected.ClaimedProjectId, inspected.ClaimedRevision,
                inspected.TaskCount, inspected.ObservationCount, inspected.AttachmentMetadataCount));
        }, true);
    }
    public Task OpenProjectAsync(Guid id) => StartTransfer(SaveKind.Open, id);
    [RelayCommand] public void NewProject()
    {
        var previousBorrow = _projectSetupBorrow; _projectSetupBorrow = new object();
        try
        {
            if (IsDisposed || _formInputClosed) return;
            if (HasDraft) { Status = Aquavelle.UI.Localization.AppText.Get("ui.save.or.discard.this.connected.draft.first"); return; }
            AdvanceEditor();
            _editingId = null; _revision = null; _savedProject = null; Selected = null; Name = Description = Notes = Plan = "";
            Language = locale.Preferences.ContentLanguage; ResetTask(); Tasks.Clear(); Observations.Clear(); Media.Clear();
            IsEditing = true; _saved = Fingerprint(); OnPropertyChanged(nameof(HasSavedProject));
        }
        finally { _projectSetupBorrow = previousBorrow; }
    }
    [RelayCommand] private void EditSelected()
    {
        var previousBorrow = _projectSetupBorrow; _projectSetupBorrow = new object();
        try
        {
            if (IsDisposed || _formInputClosed) return;
            if (HasDraft) { Status = Aquavelle.UI.Localization.AppText.Get("ui.save.or.discard.your.current.connected.draft.before.opening.another"); return; }
            if (Selected is { } item) { ResetTask(); Apply(item); }
        }
        finally { _projectSetupBorrow = previousBorrow; }
    }
    private void Apply(ProjectDto item)
    {
        var previousBorrow = _projectSetupBorrow; _projectSetupBorrow = new object();
        try
        {
            AdvanceEditor();
            _editingId = item.Id; _revision = item.Revision; _savedProject = item; Selected = item;
            Name = item.Name; Description = item.Description; Notes = item.Notes; Plan = item.Plan; Language = item.Language;
            Tasks.Clear(); foreach (var row in item.Tasks) Tasks.Add(row);
            Observations.Clear(); foreach (var row in item.Observations) Observations.Add(row);
            Media.Clear(); foreach (var row in item.Media) Media.Add(row);
            IsEditing = true; _saved = Fingerprint(); OnPropertyChanged(nameof(HasSavedProject));
            var index = Projects.ToList().FindIndex(row => row.Id == item.Id); if (index >= 0) Projects[index] = item; else Projects.Insert(0, item);
        }
        finally { _projectSetupBorrow = previousBorrow; }
    }
    [RelayCommand] private Task SaveAsync() => StartSave(SaveKind.Project);
    [RelayCommand] private void DiscardDraft()
    {
        var previousBorrow = _projectSetupBorrow; _projectSetupBorrow = new object();
        try
        {
            if (IsDisposed || _formInputClosed) return;
            AdvanceEditor();
            if (_editingId is not null && _savedProject is { } saved) Apply(saved); else { IsEditing = false; Name = Description = Notes = Plan = ""; }
            TaskTitle = ObservationSubject = ObservationValue = ObservationUnit = ObservationNotes = ""; SelectedTask = null; _editingTaskId = null; TaskCompleted = false; _savedTask = TaskFingerprint();
            Status = Aquavelle.UI.Localization.AppText.Get("ui.connected.editor.drafts.discarded.saved.projects.remain");
        }
        finally { _projectSetupBorrow = previousBorrow; }
    }
    [RelayCommand] private void EditTask()
    {
        var previousBorrow = _projectSetupBorrow; _projectSetupBorrow = new object();
        try
        {
            if (IsDisposed || _formInputClosed) return; if (!_taskIdentityHeld && TaskFingerprint() != _savedTask) { Status = Aquavelle.UI.Localization.AppText.Get("ui.save.or.discard.the.task.draft.before.opening.another.task"); return; } if (SelectedTask is { } task) { _taskFrame = new(); _taskIdentityHeld = false; _editingTaskId = task.Id; TaskTitle = task.Title; TaskCompleted = task.Completed; _savedTask = TaskFingerprint(); }
        }
        finally { _projectSetupBorrow = previousBorrow; }
    }
    [RelayCommand] private void NewTask() {
        var previousBorrow = _projectSetupBorrow; _projectSetupBorrow = new object();
        try
        {
            if (IsDisposed || _formInputClosed) return; if (_taskIdentityHeld || TaskFingerprint() != _savedTask) { Status = Aquavelle.UI.Localization.AppText.Get("ui.save.or.discard.the.task.draft.first"); return; } ResetTask();
        }
        finally { _projectSetupBorrow = previousBorrow; }
    }
    private void ResetTask() {
        var previousBorrow = _projectSetupBorrow; _projectSetupBorrow = new object();
        try
        {
            _taskFrame = new(); _taskIdentityHeld = false; SelectedTask = null; _editingTaskId = null; TaskTitle = ""; TaskCompleted = false; _savedTask = TaskFingerprint();
        }
        finally { _projectSetupBorrow = previousBorrow; }
    }
    [RelayCommand] private Task SaveTaskAsync() => StartSave(SaveKind.Task);
    [RelayCommand] private Task AddObservationAsync() => StartSave(SaveKind.Observation);
    [RelayCommand] private Task AttachMediaAsync() => StartTransfer(SaveKind.Media, _editingId ?? Guid.Empty);
    private Task StartTransfer(SaveKind kind, Guid targetProject)
    {
        if (IsDisposed || _formInputClosed || IsBusy || _saveAdmitted) return Task.CompletedTask;
        var reviewedUpload=kind==SaveKind.Media?CaptureReviewedMediaUpload():null;
        var uploadCurrent=kind==SaveKind.Media?CaptureMediaUploadReviewCurrent():null;
        var publication = CapturePublication();
        var originalActor = _actorVersion; var originalEditor = _editorFrame;
        bool CurrentBaseEntry() => IsCurrentPublication(publication) && !_formInputClosed
            && originalActor == _actorVersion && ReferenceEquals(originalEditor, _editorFrame);
        bool CurrentEntry() => CurrentBaseEntry() && (kind!=SaveKind.Media || uploadCurrent?.Invoke()==true);
        if (RefuseProjectAdmissionFailure(publication, CurrentBaseEntry)) return Task.CompletedTask;
        if(kind==SaveKind.Media && reviewedUpload is null)
        { TryPublishStatus(publication,AppText.Get("ui.media.recipients.refresh.required"));return Task.CompletedTask; }
        if (Session.IsChangingContext || !Session.IsContextReady)
        { TryPublishStatus(publication, AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"), CurrentEntry); return Task.CompletedTask; }
        if (Session.Client is not { } client)
        { TryPublishStatus(publication, AppText.Get("ui.configure.a.gateway.in.profile.local.projects.remain.available"), CurrentEntry); return Task.CompletedTask; }
        if (Session.Account is not { } account || Session.CurrentProfile is not { } profile)
        { TryPublishStatus(publication, AppText.Get("ui.sign.in.and.select.a.profile.for.this.action"), CurrentEntry); return Task.CompletedTask; }
        if (kind == SaveKind.Open && HasDraft)
        { TryPublishStatus(publication, AppText.Get("ui.save.or.discard.your.current.draft.first"), CurrentEntry); return Task.CompletedTask; }
        if (kind == SaveKind.Media && !CanAddItem(publication, CurrentEntry) || targetProject == Guid.Empty) return Task.CompletedTask;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            return AdmitOperation(() =>
            {
                var values = CaptureInput(required: true);
                if (!CurrentEntry()) return Task.CompletedTask;
                var recovery = _recovery!;
                var work = CaptureProjectSubmission(recovery, values, stamp => new ProjectSubmission(publication, recovery, stamp, values, kind, client, account, profile, ContextToken,
                    _editorFrame, _taskFrame, _projectInput, _taskInput, _observationInput, _actorVersion,
                    CultureInfo.ReadOnly((CultureInfo)locale.FormattingCulture.Clone()), [], _saved)
                    { TargetProjectId = targetProject, ReviewedUploadRecipients=reviewedUpload, UploadReviewCurrent=uploadCurrent }, publication, CurrentEntry);
                if (work is null) return Task.CompletedTask;
                _saveAdmitted = true;
                var actual = TransferCoreAsync(work, gate.Task);
                work.RetainProducer(actual); return actual;
            }, () => TryPublishStatus(publication, AppText.Get("retry"), CurrentEntry));
        }
        catch (Exception error) { CaptureFailure = error; throw; }
        finally { gate.TrySetResult(); }
    }
    private async Task TransferCoreAsync(ProjectSubmission work, Task entry)
    {
        await entry;
        var opening = true;
        Exception? unhandled = null;
        try
        {
            var busyEntered = TryEnterBusy(work.Publication, () => OriginalContext(work));
            opening = false;
            RequireOriginalContext(work);
            if (!busyEntered) return;
            if (work.Kind == SaveKind.Open)
            {
                try
                {
                    work.GetTask = work.OriginalClient.GetAsync<ProjectDto>($"api/v1/app-services/projects/{work.TargetProjectId:D}", work.OriginalToken);
                    work.ObserveReturn(await work.GetTask);
                }
                catch (Exception error) { work.RecordFailure(work.OriginalClient, error); throw; }
                RequireOriginalContext(work);
                // OriginalContext also fences every raw group and task editor for a pending open.
                // Known returned project is retained even when newer input prevents publication.
                AdoptCommittedProject(work);
                if (!OriginalContext(work)) return;
                ClearSubmittedTaskField(ref _taskTitle, "", nameof(TaskTitle), work);
                ClearSubmittedTaskField(ref _taskCompleted, false, nameof(TaskCompleted), work);
                if (!OriginalContext(work)) return;
                OnPropertyChanging(nameof(SelectedTask));
                if (!OriginalContext(work)) return;
                // The original project owner performs a context-fenced returned commit or clears private backing state before borrowed notifications.
                _selectedTask = null; OnPropertyChanged(nameof(SelectedTask));
                SetReturnedObservation(ref _observationSubject, nameof(ObservationSubject), work);
                SetReturnedObservation(ref _observationValue, nameof(ObservationValue), work);
                SetReturnedObservation(ref _observationUnit, nameof(ObservationUnit), work);
                SetReturnedObservation(ref _observationNotes, nameof(ObservationNotes), work);
                if (!OriginalContext(work)) return;
                AdvanceEditor();
                var returnedEditor = _editorFrame;
                CaptureInput();
                TryPublishStatus(work.Publication, AppText.Get("ui.linked.project.loaded"),
                    () => OriginalActor(work) && ReferenceEquals(returnedEditor, _editorFrame));
            }
            else
            {
                try
                {
                    work.PickerTask = files.ChooseAttachmentAsync(work.OriginalToken);
                    work.ChosenFile = await work.PickerTask; work.PickerReturnObserved = true;
                }
                catch (Exception error) { work.RecordFailure(files, error); throw; }
                if (work.ChosenFile is not { } file) return;
                RequireOriginalContext(work);
                var type = Path.GetExtension(file.FileName).ToLowerInvariant() switch
                { ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".mp4" => "video/mp4", _ => throw new ArgumentException(AppText.Get("ui.choose.png.jpeg.or.mp4.project.media")) };
                try
                {
                    work.UploadTask = work.OriginalClient.UploadMediaAsync(file.Stream, file.FileName, type, work.OriginalToken, reviewedRecipients: work.ReviewedUploadRecipients);
                    work.UploadedMedia = await work.UploadTask; work.UploadReturnObserved = true;
                }
                catch (Exception error) { work.RecordFailure(work.OriginalClient, error); throw; }
                RequireOriginalContext(work);
                if (work.UploadedMedia.Id == Guid.Empty) throw RejectProjectResponse(work);
                work.AttachmentPath = $"api/v1/app-services/projects/{work.TargetProjectId:D}/media/{work.UploadedMedia.Id:D}";
                try
                {
                    work.SendTask = work.OriginalClient.SendAsync<ProjectDto>(HttpMethod.Post, work.AttachmentPath, null, work.OriginalToken);
                    work.ObserveReturn(await work.SendTask);
                }
                catch (Exception error) { work.RecordFailure(work.OriginalClient, error); throw; }
                RequireOriginalContext(work);
                // Same editor adopts its real revision/baseline. Later raw input is never reset.
                AdoptCommittedProject(work);
                if (OriginalContext(work)) TryPublishStatus(work.Publication, AppText.Get("ui.chosen.file.uploaded.and.attached.to.this.connected.project.local"), () => OriginalContext(work));
            }
        }
        catch (Exception error)
        {
            work.RecordFailure(this, error);
            if (opening) unhandled = error;
            else if (OriginalContext(work) && !work.OriginalToken.IsCancellationRequested)
            {
                try
                {
                    TryPublishStatus(work.Publication, work.Kind == SaveKind.Media && work.ReturnObserved && !work.ResponseRejected
                        ? AppText.Get("ui.chosen.file.uploaded.and.attached.to.this.connected.project.local") + " " + AppText.Get("ui.save.or.discard.the.current.draft.first")
                        : error is PlatformApiException api ? api.Problem.Detail ?? api.Problem.Title
                        : error is ArgumentException or InvalidDataException or NotSupportedException ? error.Message
                        : AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), () => OriginalContext(work));
                }
                catch (Exception publication) { work.RecordFailure(this, publication); unhandled = publication; }
            }
        }
        finally
        {
            // The exact chosen handle is retained and its original disposal is attempted once.
            // Failed cleanup is not native settlement, permission to retry, or a replacement return.
            if (work.ChosenFile is { } file)
            {
                work.CleanupAttempted = true;
                try { await file.DisposeAsync(); }
                catch (Exception cleanup)
                {
                    work.CleanupFailure = cleanup; work.RecordFailure(file, cleanup);
                    var first = unhandled ?? work.FirstFailure;
                    unhandled = first is null || ReferenceEquals(first, cleanup) ? cleanup : new AggregateException(first, cleanup);
                }
            }
            _saveAdmitted = false;
            if (!IsDisposed && work.OriginalToken == ContextToken)
            {
                try { ReleaseBusy(work.Publication); }
                catch (Exception cleanup)
                { work.RecordFailure(this, cleanup); unhandled = unhandled is null ? cleanup : new AggregateException(unhandled, cleanup); }
            }
            // Also fault a pending early-return path when its owned cleanup failed.
            if (unhandled is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(unhandled).Throw();
        }
    }
    private bool CanAddItem(FeaturePublication? publication = null, Func<bool>? current = null)
    {
        if (_taskIdentityHeld || _editingId is null || IsEditing && Fingerprint() != _saved)
        {
            var message = AppText.Get("ui.save.project.changes.before.adding.a.task.observation.or.media");
            if (publication is null) Status = message;
            else TryPublishStatus(publication, message, current);
            return false;
        }
        return true;
    }
    private string Fingerprint() => new JsonArray(Name, Description, Notes, Plan, Language).ToJsonString();
    private string TaskFingerprint() => string.IsNullOrEmpty(TaskTitle) && !TaskCompleted ? "" : new JsonArray(TaskTitle, TaskCompleted).ToJsonString();
    private static void RequireText(string value, int characters, int bytes)
    { if (!UnicodeLimits.Fits(value, characters, bytes)) throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.this.text.exceeds.the.field.s.character.or.byte.limit")); }
    public override JsonObject CaptureDraft() => new()
    {
        ["version"] = 1, ["id"] = _editingId?.ToString(), ["revision"] = _revision,
        ["isEditing"] = IsEditing, ["saved"] = _saved, ["name"] = Name, ["description"] = Description,
        ["notes"] = Notes, ["plan"] = Plan, ["language"] = Language,
        ["taskTitle"] = TaskTitle, ["taskCompleted"] = TaskCompleted, ["taskId"] = _editingTaskId?.ToString(), ["savedTask"] = _savedTask,
        ["subject"] = ObservationSubject, ["value"] = ObservationValue, ["unit"] = ObservationUnit, ["observationNotes"] = ObservationNotes,
        ["project"] = JsonSerializer.SerializeToNode(_savedProject, DraftJsonContext.Default.ProjectDto),
        ["task"] = JsonSerializer.SerializeToNode(SelectedTask, DraftJsonContext.Default.ProjectTaskDto)
    };
    public override void RestoreDraft(JsonObject draft)
    {
        var previousBorrow = _projectSetupBorrow; _projectSetupBorrow = new object();
        try
        {
            if (IsDisposed || _formInputClosed) throw new InvalidOperationException(AppText.Get("ui.save.or.discard.the.current.draft.first"));
            if (draft["version"]?.GetValue<int>() != 1) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.this.project.draft.requires.a.newer.app"));
            AdvanceEditor();
            var project = draft["project"]?.Deserialize(DraftJsonContext.Default.ProjectDto); if (project is not null) Apply(project);
            _editingId = Guid.TryParse(draft["id"]?.GetValue<string>(), out var id) ? id : null; _revision = draft["revision"]?.GetValue<long>();
            IsEditing = draft["isEditing"]?.GetValue<bool>() ?? false; _saved = draft["saved"]?.GetValue<string>() ?? "";
            Name = draft["name"]?.GetValue<string>() ?? ""; Description = draft["description"]?.GetValue<string>() ?? "";
            Notes = draft["notes"]?.GetValue<string>() ?? ""; Plan = draft["plan"]?.GetValue<string>() ?? ""; Language = draft["language"]?.GetValue<string>() ?? "und";
            TaskTitle = draft["taskTitle"]?.GetValue<string>() ?? ""; TaskCompleted = draft["taskCompleted"]?.GetValue<bool>() ?? false;
            SelectedTask = draft["task"]?.Deserialize(DraftJsonContext.Default.ProjectTaskDto);
            _editingTaskId = Guid.TryParse(draft["taskId"]?.GetValue<string>(), out var taskId) ? taskId : null; _savedTask = draft["savedTask"]?.GetValue<string>() ?? "";
            ObservationSubject = draft["subject"]?.GetValue<string>() ?? ""; ObservationValue = draft["value"]?.GetValue<string>() ?? "";
            ObservationUnit = draft["unit"]?.GetValue<string>() ?? ""; ObservationNotes = draft["observationNotes"]?.GetValue<string>() ?? "";
            OnPropertyChanged(nameof(HasSavedProject));
        }
        finally { _projectSetupBorrow = previousBorrow; }
    }
    public override void ClearPrivateContext()
    {
        var previousBorrow = _projectSetupBorrow; _projectSetupBorrow = new object();
        try
        {
            var clear = BeginReadRetirement();
            object? clearFrame = null; clear.Step(() => AdvanceEditor(actual => clearFrame = actual));
            clear.TargetCurrent = () => clearFrame is not null && ReferenceEquals(clearFrame, _editorFrame);
            clear.Step(() =>
            {
            _editingId = null; _revision = null; _savedProject = null; _cursor = null;
            // Private-context reset clears original selected project/task backing state before any borrowed observers can fail or reenter.
            _selected = null; _selectedTask = null; _editingTaskId = null; _savedTask = "";
            // Private-context reset commits original admission/editor flags together before its explicit guarded notifications.
            _hasMore = _isEditing = _taskCompleted = false;
            _name = _description = _notes = _plan = _taskTitle = _observationSubject = _observationValue = _observationUnit = _observationNotes = "";
            // Private backing input is cleared even during logical stop, before borrowed observers.
            });
            ClearMediaUploadReview(clear);
            ClearProtectedExportPassword(clear);
            clear.Property(nameof(Projects), () => _readProjects = []);
            var cleanup = new PresentationCleanup();
            foreach (var property in new[] { nameof(Selected), nameof(SelectedTask), nameof(HasMore), nameof(IsEditing), nameof(TaskCompleted),
                nameof(Name), nameof(Description), nameof(Notes), nameof(Plan), nameof(TaskTitle), nameof(ObservationSubject),
                nameof(ObservationValue), nameof(ObservationUnit), nameof(ObservationNotes), nameof(HasSavedProject) })
            {
                if (!clear.Current || !ReferenceEquals(clearFrame, _editorFrame)) break;
                cleanup.Attempt(() => OnPropertyChanged(property));
            }
            if (clear.Current && ReferenceEquals(clearFrame, _editorFrame)) cleanup.Attempt(Tasks.Clear);
            if (clear.Current && ReferenceEquals(clearFrame, _editorFrame)) cleanup.Attempt(Observations.Clear);
            if (clear.Current && ReferenceEquals(clearFrame, _editorFrame)) cleanup.Attempt(Media.Clear);
            cleanup.Attempt(clear.ThrowIfFailed);
            if (clear.Current && ReferenceEquals(clearFrame, _editorFrame) && !IsDisposed && !_formInputClosed) CaptureInput();
            cleanup.ThrowIfFailed();
        }
        finally { _projectSetupBorrow = previousBorrow; }
    }
}

#pragma warning restore MVVMTK0034

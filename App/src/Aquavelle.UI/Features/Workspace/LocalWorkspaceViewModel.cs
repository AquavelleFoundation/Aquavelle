// SPDX-License-Identifier: MPL-2.0
using Aquavelle.UI.Platform;
using Aquavelle.UI.Localization;
using System.Collections.ObjectModel;
using Aquavelle.Application.DTOs;
using Aquavelle.UI.Features.Connected;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Avalonia.Presentation;
using Aquavelle.Application.Interfaces;
using Aquavelle.Domain.Enums;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Core.Recovery;
using Innvt.Framework.Abstractions.Recovery;

namespace Aquavelle.UI.Features.Workspace;

public partial class LocalWorkspaceViewModel : ObservableObject, IDisposable
{
    private SelectedStorageInputUse? _selectedInput;
    internal SelectedStorageInputUse? SelectedInputWork => _selectedInput;

    private readonly ILocalWorkspaceService service;
    private readonly ILocalAttachmentFiles files;
    internal FormRecoverySession<LocalWorkspaceRawForm> FormRecovery { get; }
    private readonly FormRecoveryRetentionScope _workspaceRetentionScope;
    private readonly FormRecoveryRetentionScope.HistoryUseIdentity _workspaceHistoryUse;
    internal FormRecoveryRetentionScope WorkspaceRetentionScope => _workspaceRetentionScope;
    internal Exception? FormCaptureFailure { get; private set; }
    internal Exception? FirstFormCaptureFailure { get; private set; }
    internal Exception? FormBookkeepingFailure { get; private set; }
    internal Exception? FormBookkeepingDiagnosticFailure { get; private set; }
    internal LocalSaveOperation? LastSaveOperation { get; private set; }
    internal sealed record LocalWorkspaceSaveValues(Guid? CurrentProjectId, Guid? EditingProjectId, Guid? EditingEntryId,
        string? ProjectTitle, string? ProjectDescription, string? EntryTitle, string? EntryBody,
        WorkspaceEntryKind EntryKind, bool IsCompleted);
    internal sealed class LocalSaveOperation(ILocalWorkspaceService originalService,
        FormRecoverySession<LocalWorkspaceRawForm> originalRecovery,
        FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp inputStamp, bool entry,
        long projectContext, long entryContext)
    {
        internal ILocalWorkspaceService OriginalService { get; } = originalService;
        internal FormRecoverySession<LocalWorkspaceRawForm> OriginalRecovery { get; } = originalRecovery;
        internal LocalWorkspaceSaveValues? SubmittedValues { get; set; }
        internal FormRecoverySession<LocalWorkspaceRawForm>.SnapshotBorrow? InputReadBorrow { get; set; }
        internal bool InputReadReturned { get; set; }
        internal bool InputReadKnownFailedReturned { get; set; }
        internal Exception? InputReadFailure { get; set; }
        internal bool IsEntry { get; } = entry;
        internal long ProjectContext { get; } = projectContext;
        internal long EntryContext { get; } = entryContext;
        internal Guid? ExpectedCurrentProjectId { get; set; }
        internal Guid? ExpectedEditingProjectId { get; set; }
        internal Guid? ExpectedEditingEntryId { get; set; }
        internal FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp ExpectedInputStamp { get; set; } = inputStamp;
        internal FormRecoverySession<LocalWorkspaceRawForm>.OriginalAction Frame { get; set; } = null!;
        internal FormRecoverySession<LocalWorkspaceRawForm>.CaptureAdmission? CaptureAdmission { get; set; }
        internal FormRecoverySession<LocalWorkspaceRawForm>.ReturnFacts? RequiredReturns { get; set; }
        internal FormRecoverySession<LocalWorkspaceRawForm>.RetirementPreparation? RetirementPreparation { get; set; }
        internal FormRecoveryRetirementReceipt? RetirementReceipt { get; set; }
        internal object? SavedBaselineAcknowledgement { get; set; }
        internal Task? ActionTask { get; set; }
        internal Task? PostSaveReadTask { get; set; }
        internal Task<IReadOnlyList<WorkspaceEntryDto>>? PostSaveReadWorkerTask { get; set; }
        internal Task<IReadOnlyList<WorkspaceEntryDto>>? OriginalPostSaveReadTask { get; set; }
        internal IReadOnlyList<WorkspaceEntryDto>? ActualPostSaveRows { get; set; }
        internal bool PostSaveReadSkipped { get; set; }
        internal bool PostSaveReadEntered { get; set; }
        internal Task? ActualServiceTask { get; set; }
        internal Task? OriginalServiceTask { get; set; }
        internal Task? ActualFullTask { get; set; }
        private int _serviceInvocationEntered;
        internal bool ServiceInvocationEntered => Volatile.Read(ref _serviceInvocationEntered) != 0;
        internal void EnterServiceInvocation() => Volatile.Write(ref _serviceInvocationEntered, 1);
        internal bool ReturnObserved { get; set; }
        internal object? ActualReturnedValue { get; set; }
        internal object? FirstFailureReceiver { get; set; }
        internal Exception? FirstFailure { get; set; }
        internal Exception? OpeningCleanupFailure { get; set; }
        internal Exception? PrecommitValidationFailure { get; set; }
        internal string? ValidationMessageKey { get; set; }
        internal LocalSaveOperation? PriorUnresolvedCreate { get; set; }
        internal SavedCreateCheck? ExplicitCreateCheck { get; set; }
        internal Exception? BookkeepingFailure { get; set; }
    }
    public LocalWorkspaceViewModel(ILocalWorkspaceService service, ILocalAttachmentFiles files, ILocalProjectWatchTransport? watchTransport = null)
    {
        this.service = service; this.files = files; _watchTransport = watchTransport;
        _resetLists = new(this, new([], []));
        _workspaceRetentionScope = new(16, 1, this);
        _workspaceHistoryUse = _workspaceRetentionScope.CreateHistoryUseIdentity(this);
        FormRecovery = new(this, CopyRawInput(), originalStore: null, maximumVersion: long.MaxValue,
            retentionPolicy: new(16, 1), retentionScope: _workspaceRetentionScope,
            sameOriginalFamilyRoot: this, originalHistoryUseIdentity: _workspaceHistoryUse);
    }
    private LocalWorkspaceRawForm CopyRawInput() => new(CurrentProject?.Id, _editingProjectId, _editingEntryId,
        ProjectTitle, ProjectDescription, EntryTitle, EntryBody, EntryKind, IsCompleted);
    private bool CaptureRawInput(LocalDeleteOperation? ownedDelete = null)
    {
        _saveOutcomePublication = null;
        RetireReset();
        if (ownedDelete is null) RetireDelete();
        if (_disposed || _stopping) return false;
        try { FormRecovery.AcceptOwnedInput(CopyRawInput()); FormCaptureFailure = null; return true; }
        catch (Exception error) { FirstFormCaptureFailure ??= error; FormCaptureFailure = error; return false; }
    }
    private bool SaveStillCurrent(LocalSaveOperation operation) => !_disposed && !_stopping &&
        FormCaptureFailure is null && FormBookkeepingFailure is null &&
        RawInputStillCurrent(operation.OriginalRecovery, operation.ExpectedInputStamp);
    private bool RawInputStillCurrent(FormRecoverySession<LocalWorkspaceRawForm> original,
        FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp input) => ReferenceEquals(FormRecovery, original)
        && FormRecovery.TryGetOwnedInputStamp(out var current) && current.InputVersion == input.InputVersion;
    // One get-only Session, sole production owned acceptances, no Resume/replacement and
    // nonwrapping common InputVersion: bookkeeping may replace a stamp without replacing raw.
    private FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp CurrentInputStamp()
    {
        if (!FormRecovery.TryGetOwnedInputStamp(out var current))
            throw new InvalidOperationException("The original workspace input stamp is unavailable.");
        return current;
    }
    private bool SaveContextStillCurrent(LocalSaveOperation operation) => !_disposed && !_stopping &&
        _projectContext == operation.ProjectContext && _editingProjectId == operation.ExpectedEditingProjectId &&
        CurrentProject?.Id == operation.ExpectedCurrentProjectId &&
        (!operation.IsEntry || (_entryContext == operation.EntryContext && _editingEntryId == operation.ExpectedEditingEntryId));
    private bool AdoptSavedProject(LocalSaveOperation operation, LocalProjectDto saved)
    {
        if (!SaveContextStillCurrent(operation)) return false;
        RetireReset();
        OnPropertyChanging(nameof(CurrentProject));
        if (!SaveContextStillCurrent(operation)) return false;
        var rawWasCurrent = SaveStillCurrent(operation);
        var identityChanged = _editingProjectId != saved.Id || CurrentProject?.Id != saved.Id;
        // Commit the original context's identity and baseline together before borrowed callbacks.
        // SubmittedValues retains its original (possibly null) IDs; later raw fields stay intact.
        // The original local save commits returned project identity with its baseline before borrowed callbacks; submitted raw IDs remain separate.
#pragma warning disable MVVMTK0034
        _currentProject = saved; _editingProjectId = saved.Id;
#pragma warning restore MVVMTK0034
        _savedProjectTitle = saved.Title; _savedProjectDescription = saved.Description;
        operation.ExpectedCurrentProjectId = saved.Id; operation.ExpectedEditingProjectId = saved.Id;
        operation.SavedBaselineAcknowledgement = saved; // Exact returned identity and baseline committed before borrowed notices.
        if (identityChanged)
        {
            if (!CaptureRawInput()) return false;
            if (rawWasCurrent) operation.ExpectedInputStamp = CurrentInputStamp();
        }
        OnPropertyChanged(nameof(CurrentProject));
        if (!SaveContextStillCurrent(operation)) return false;
        OnPropertyChanged(nameof(HasCurrentProject));
        if (!SaveContextStillCurrent(operation)) return false;
        OnPropertyChanged(nameof(HasProjectDraft));
        return SaveContextStillCurrent(operation);
    }
    private bool AdoptSavedEntry(LocalSaveOperation operation, WorkspaceEntryDto saved)
    {
        if (!SaveContextStillCurrent(operation)) return false;
        RetireReset();
        var rawWasCurrent = SaveStillCurrent(operation);
        var identityChanged = _editingEntryId != saved.Id;
        _editingEntryId = saved.Id; _savedEntryTitle = saved.Title; _savedEntryBody = saved.Body;
        _savedCompletion = saved.IsCompleted; _savedKind = saved.Kind;
        operation.ExpectedEditingEntryId = saved.Id;
        operation.SavedBaselineAcknowledgement = saved; // Exact returned identity and baseline committed before borrowed notices.
        if (identityChanged)
        {
            if (!CaptureRawInput()) return false;
            if (rawWasCurrent) operation.ExpectedInputStamp = CurrentInputStamp();
        }
        OnPropertyChanged(nameof(CanChooseKind));
        if (!SaveContextStillCurrent(operation)) return false;
        OnPropertyChanged(nameof(HasSavedEntry));
        if (!SaveContextStillCurrent(operation)) return false;
        OnPropertyChanged(nameof(HasEntryDraft));
        return SaveContextStillCurrent(operation);
    }
    private void RecordBookkeepingFailure(LocalSaveOperation operation, Exception error)
    {
        operation.BookkeepingFailure ??= error; FormBookkeepingFailure ??= error;
        try { RecordOperationFailure(error); }
        catch (Exception diagnostic) { FormBookkeepingDiagnosticFailure ??= diagnostic; }
    }
    private void RecordSaveFailure(LocalSaveOperation operation, object receiver, Exception error)
    {
        if (operation.FirstFailure is null)
        { operation.FirstFailureReceiver = receiver; operation.FirstFailure = error; }
        try { FormRecovery.RecordActionFailure(operation.Frame, receiver, error); }
        catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
    }
    private void ObserveSaveReturn(LocalSaveOperation operation, object returned)
    {
        operation.ActualReturnedValue = returned; operation.ReturnObserved = true;
        try { FormRecovery.ObserveActionReturn(operation.Frame, returned); }
        catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
    }
    private bool AdvanceSaveInput(LocalSaveOperation operation)
    {
        if (!CaptureRawInput()) return false;
        operation.ExpectedInputStamp = CurrentInputStamp();
        return true;
    }
    private bool PublishSavedField(LocalSaveOperation operation, string property, Action write, params string[] dependent)
    {
        if (!SaveStillCurrent(operation)) return false;
        OnPropertyChanging(property);
        if (!SaveStillCurrent(operation)) return false;
        write();
        if (!AdvanceSaveInput(operation)) return false;
        OnPropertyChanged(property);
        foreach (var name in dependent)
        { if (!SaveStillCurrent(operation)) return false; OnPropertyChanged(name); }
        return SaveStillCurrent(operation);
    }
    private bool PublishSavedNotification(LocalSaveOperation operation, string property)
    { if (!SaveStillCurrent(operation)) return false; OnPropertyChanged(property); return SaveStillCurrent(operation); }
    private readonly CancellationTokenSource _lifetime = new();
    private Guid? _editingProjectId;
    private Guid? _editingEntryId;
    private long _projectContext, _entryContext;
    [ObservableProperty] private bool _isProjectDeleteOpen;
    [ObservableProperty] private bool _isAttachmentDeleteOpen;
    private bool _disposed;
    private bool _stopping;
    private bool _stopInitiated;
    private readonly OperationAdmission _operations = new(4);
    internal Exception? OperationFailure { get; private set; }
    internal Action<Exception>? OperationDiagnostic { get; set; }
    private void RecordOperationFailure(Exception error)
    { OperationFailure ??= error; OperationDiagnostic?.Invoke(error); }
    internal void SealInteractiveAdmission()
    { RetireReset(); RetireDelete(); LastDeleteOperation = null; _stopping = true; FormRecovery.CloseInput(); _operations.CloseAdmission(); }
    internal Task BeginStop(PresentationCleanup failures)
    {
        SealInteractiveAdmission();
        if (_stopInitiated) return SelectedStorageInputUse.JoinOriginalStopAsync(_operations.CloseAdmission(), failures, () => _selectedInput);
        _stopInitiated = true;
        var settled = _operations.CloseAdmission();
        if (!_disposed) failures.Attempt(_lifetime.Cancel);
        return SelectedStorageInputUse.JoinOriginalStopAsync(settled, failures, () => _selectedInput);
    }
    private string _savedProjectTitle = string.Empty, _savedProjectDescription = string.Empty;
    private string _savedEntryTitle = string.Empty, _savedEntryBody = string.Empty;
    private bool _savedCompletion;
    private WorkspaceEntryKind _savedKind;
    public ObservableCollection<LocalProjectDto> Projects { get; } = [];
    public ObservableCollection<WorkspaceEntryDto> Entries => _resetLists.Value.Entries;
    public ObservableCollection<LocalAttachmentDto> Attachments => _resetLists.Value.Attachments;
    public WorkspaceEntryKind[] Kinds { get; } = Enum.GetValues<WorkspaceEntryKind>();
    [ObservableProperty] private LocalProjectDto? _projectChoice;
    [ObservableProperty] private LocalProjectDto? _currentProject;
    [ObservableProperty] private WorkspaceEntryDto? _entryChoice;
    [ObservableProperty] private LocalAttachmentDto? _attachmentChoice;
    [ObservableProperty] private string _projectTitle = string.Empty;
    [ObservableProperty] private string _projectDescription = string.Empty;
    [ObservableProperty] private string _entryTitle = string.Empty;
    [ObservableProperty] private string _entryBody = string.Empty;
    [ObservableProperty] private WorkspaceEntryKind _entryKind;
    [ObservableProperty] private bool _isCompleted;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _message = Aquavelle.UI.Localization.AppText.Get("ui.local.work.stays.on.this.device.publishing.is.a.separate.action");
    [ObservableProperty] private bool _isDeleteConfirmationOpen;
    public bool HasProjectDraft => ProjectTitle != _savedProjectTitle || ProjectDescription != _savedProjectDescription;
    public bool HasEntryDraft => EntryTitle != _savedEntryTitle || EntryBody != _savedEntryBody || IsCompleted != _savedCompletion || EntryKind != _savedKind;
    public bool HasCurrentProject => CurrentProject is not null;
    public bool IsTask => EntryKind == WorkspaceEntryKind.Task;
    public bool CanChooseKind => _editingEntryId is null;
    public bool HasSavedEntry => _editingEntryId is not null;

    partial void OnCurrentProjectChanged(LocalProjectDto? value)
    { _projectContext++; _entryContext++; CaptureRawInput(); OnPropertyChanged(nameof(HasCurrentProject)); NotifyReconciliation(); }
    partial void OnEntryKindChanged(WorkspaceEntryKind value) { CaptureRawInput(); if (value != WorkspaceEntryKind.Task) IsCompleted = false; OnPropertyChanged(nameof(IsTask)); OnPropertyChanged(nameof(HasEntryDraft)); NotifyReconciliation(); }
    partial void OnProjectTitleChanged(string value) { CaptureRawInput(); OnPropertyChanged(nameof(HasProjectDraft)); NotifyReconciliation(); }
    partial void OnProjectDescriptionChanged(string value) { CaptureRawInput(); OnPropertyChanged(nameof(HasProjectDraft)); NotifyReconciliation(); }
    partial void OnEntryTitleChanged(string value) { CaptureRawInput(); OnPropertyChanged(nameof(HasEntryDraft)); NotifyReconciliation(); }
    partial void OnEntryBodyChanged(string value) { CaptureRawInput(); OnPropertyChanged(nameof(HasEntryDraft)); NotifyReconciliation(); }
    partial void OnIsCompletedChanged(bool value) { CaptureRawInput(); OnPropertyChanged(nameof(HasEntryDraft)); NotifyReconciliation(); }

    [RelayCommand] public Task RefreshAsync() => RunAsync(async ct =>
    {
        var projects = await Task.Run(() => service.GetProjectsAsync(ct), ct);
        ct.ThrowIfCancellationRequested();
        Projects.Clear(); foreach (var project in projects) Projects.Add(project);
        if (CurrentProject is { } current)
        {
            var replacement = projects.FirstOrDefault(item => item.Id == current.Id);
            if (replacement is null) { CurrentProject = null; Entries.Clear(); }
            else { CurrentProject = replacement; await LoadEntriesAsync(ct); }
        }
        Message = projects.Count == 0 ? Aquavelle.UI.Localization.AppText.Get("ui.create.your.first.local.project") : Aquavelle.UI.Localization.AppText.Count("count.localProjects", projects.Count);
    });

    [RelayCommand] private Task OpenProjectAsync() => RunAsync(async ct =>
    {
        if (HasProjectDraft || HasEntryDraft) { Message = Aquavelle.UI.Localization.AppText.Get("ui.save.or.discard.your.draft.before.opening.another.project"); return; }
        if (ProjectChoice is null) { Message = Aquavelle.UI.Localization.AppText.Get("ui.choose.a.project"); return; }
        CurrentProject = ProjectChoice;
        RememberProject(ProjectChoice);
        ClearEntry();
        await LoadEntriesAsync(ct);
        Message = Aquavelle.UI.Localization.AppText.Get("ui.project.opened.on.this.device");
    });

    [RelayCommand] private Task SaveProjectAsync() => RunSaveAsync(false, SaveProjectCoreAsync);
    private async Task SaveProjectCoreAsync(LocalSaveOperation operation, CancellationToken ct)
    {
        var input = operation.SubmittedValues
            ?? throw new InvalidOperationException("The original workspace values were not received.");
        FormRecovery.BeginRequiredReturn(operation.RequiredReturns!, 1);
        var child = Task.Run(() =>
        {
            FormRecovery.BeginRequiredReturn(operation.RequiredReturns!, 2);
            operation.EnterServiceInvocation(); // Actual call seam, including a synchronous service throw.
            var original = operation.OriginalService.SaveProjectAsync(input.EditingProjectId,
                input.ProjectTitle!, input.ProjectDescription!, ct);
            operation.OriginalServiceTask = original;
            try { FormRecovery.RetainRequiredTask(operation.RequiredReturns!, 2, original); }
            catch (Exception error) { RecordBookkeepingFailure(operation, error); }
            return original;
        }, ct);
        operation.ActualServiceTask = child;
        try { FormRecovery.RetainRequiredTask(operation.RequiredReturns!, 1, child); }
        catch (Exception error) { RecordBookkeepingFailure(operation, error); }
        var saved = await child;
        ObserveSaveReturn(operation, saved);
        if (!AdoptSavedProject(operation, saved)) { ShowSavedDraftMessage(false); return; }
        ct.ThrowIfCancellationRequested();
        if (!SaveStillCurrent(operation)) { ShowSavedDraftMessage(false); return; }
        var index = Projects.ToList().FindIndex(item => item.Id == saved.Id);
        if (index >= 0) Projects[index] = saved; else Projects.Insert(0, saved);
        // The admitted local save owner commits the original returned identity or uses PublishSavedField after its callback/revision fence.
#pragma warning disable MVVMTK0034
        if (!PublishSavedField(operation, nameof(ProjectChoice), () => _projectChoice = saved)) return;
#pragma warning restore MVVMTK0034
        // The admitted local save owner commits the original returned identity or uses PublishSavedField after its callback/revision fence.
#pragma warning disable MVVMTK0034
        if (!PublishSavedField(operation, nameof(ProjectTitle), () => _projectTitle = saved.Title, nameof(HasProjectDraft))) return;
#pragma warning restore MVVMTK0034
        // The admitted local save owner commits the original returned identity or uses PublishSavedField after its callback/revision fence.
#pragma warning disable MVVMTK0034
        if (!PublishSavedField(operation, nameof(ProjectDescription), () => _projectDescription = saved.Description, nameof(HasProjectDraft))) return;
#pragma warning restore MVVMTK0034
        operation.PostSaveReadEntered = true;
        var postSaveRead = LoadSavedEntriesAsync(ct, operation);
        operation.PostSaveReadTask = postSaveRead;
        await postSaveRead;
        if (SaveStillCurrent(operation)) Message = Aquavelle.UI.Localization.AppText.Get("ui.project.saved.on.this.device");
    }

    [RelayCommand] private Task EditEntryAsync() => RunAsync(async ct =>
    {
        if (HasEntryDraft) { Message = Aquavelle.UI.Localization.AppText.Get("ui.save.or.discard.the.current.entry.first"); return; }
        if (EntryChoice is null) { Message = Aquavelle.UI.Localization.AppText.Get("ui.choose.an.entry"); return; }
        RetireDelete();
        _entryContext++;
        _editingEntryId = EntryChoice.Id; EntryKind = EntryChoice.Kind;
        _savedKind = EntryChoice.Kind;
        EntryTitle = _savedEntryTitle = EntryChoice.Title; EntryBody = _savedEntryBody = EntryChoice.Body;
        IsCompleted = _savedCompletion = EntryChoice.IsCompleted;
        OnPropertyChanged(nameof(HasEntryDraft));
        OnPropertyChanged(nameof(CanChooseKind));
        OnPropertyChanged(nameof(HasSavedEntry));
        CaptureRawInput();
        await LoadAttachmentsAsync(ct);
    });

    [RelayCommand] private Task SaveEntryAsync() => RunSaveAsync(true, SaveEntryCoreAsync);
    private async Task SaveEntryCoreAsync(LocalSaveOperation operation, CancellationToken ct)
    {
        var input = operation.SubmittedValues
            ?? throw new InvalidOperationException("The original workspace values were not received.");
        FormRecovery.BeginRequiredReturn(operation.RequiredReturns!, 1);
        var child = Task.Run(() =>
        {
            FormRecovery.BeginRequiredReturn(operation.RequiredReturns!, 2);
            operation.EnterServiceInvocation(); // Actual call seam, including a synchronous service throw.
            var original = operation.OriginalService.SaveEntryAsync(input.EditingEntryId, input.CurrentProjectId!.Value,
                input.EntryKind, input.EntryTitle!, input.EntryBody!, input.IsCompleted, ct);
            operation.OriginalServiceTask = original;
            try { FormRecovery.RetainRequiredTask(operation.RequiredReturns!, 2, original); }
            catch (Exception error) { RecordBookkeepingFailure(operation, error); }
            return original;
        }, ct);
        operation.ActualServiceTask = child;
        try { FormRecovery.RetainRequiredTask(operation.RequiredReturns!, 1, child); }
        catch (Exception error) { RecordBookkeepingFailure(operation, error); }
        var entry = await child;
        ObserveSaveReturn(operation, entry);
        if (!AdoptSavedEntry(operation, entry)) { ShowSavedDraftMessage(true); return; }
        ct.ThrowIfCancellationRequested();
        if (!SaveStillCurrent(operation)) { ShowSavedDraftMessage(true); return; }
        // The admitted local save owner commits the original returned identity or uses PublishSavedField after its callback/revision fence.
#pragma warning disable MVVMTK0034
        if (!PublishSavedField(operation, nameof(EntryTitle), () => _entryTitle = entry.Title, nameof(HasEntryDraft))) return;
#pragma warning restore MVVMTK0034
        // The admitted local save owner commits the original returned identity or uses PublishSavedField after its callback/revision fence.
#pragma warning disable MVVMTK0034
        if (!PublishSavedField(operation, nameof(EntryBody), () => _entryBody = entry.Body, nameof(HasEntryDraft))) return;
#pragma warning restore MVVMTK0034
        // The admitted local save owner commits the original returned identity or uses PublishSavedField after its callback/revision fence.
#pragma warning disable MVVMTK0034
        if (!PublishSavedField(operation, nameof(IsCompleted), () => _isCompleted = entry.IsCompleted, nameof(HasEntryDraft))) return;
#pragma warning restore MVVMTK0034
        if (!PublishSavedNotification(operation, nameof(CanChooseKind))) return;
        if (!PublishSavedNotification(operation, nameof(HasSavedEntry))) return;
        operation.PostSaveReadEntered = true;
        var postSaveRead = LoadSavedEntriesAsync(ct, operation);
        operation.PostSaveReadTask = postSaveRead;
        await postSaveRead;
        if (SaveStillCurrent(operation)) Message = Aquavelle.UI.Localization.AppText.Get("ui.entry.saved.on.this.device");
    }

    private void ShowSavedDraftMessage(bool entry)
    {
        if (_disposed || _stopping) return;
        Message = Aquavelle.UI.Localization.AppText.Get(entry ? "ui.entry.saved.on.this.device" : "ui.project.saved.on.this.device") + " " +
            Aquavelle.UI.Localization.AppText.Get("ui.save.or.discard.your.current.draft.first");
    }
    private Task RunSaveAsync(bool entry, Func<LocalSaveOperation, CancellationToken, Task> action, SavedCreateCheck? deliberateNew = null)
    {
        if (_disposed || _stopping) return Task.CompletedTask;
        LocalSaveOperation? operation = null;
        return ConnectedFeatureViewModel.StartOwned(_operations, () =>
        {
            if (!CanReserveWorkspaceBusy()) return Task.CompletedTask;
            RetireCompletedWorkspaceSubmissions();
            if (!CanReserveWorkspaceBusy()) return Task.CompletedTask;
            var unresolved = CurrentCreate(entry);
            if (unresolved is not null)
            {
                if (!UnresolvedCreateCurrent(unresolved)) return Task.CompletedTask;
                if (deliberateNew is null || !CanCreateAfterCheck(deliberateNew, unresolved))
                { ShowCreateReconciliation(unresolved); return Task.CompletedTask; }
            }
            else if (deliberateNew is not null) return Task.CompletedTask;
            if (entry && CurrentProject is null) { Message = Aquavelle.UI.Localization.AppText.Get("ui.open.or.save.a.project.first"); return Task.CompletedTask; }
            if (!CaptureRawInput()) { Message = Aquavelle.UI.Localization.AppText.Get("retry"); return Task.CompletedTask; }
            var admitted = CaptureBoundedWorkspaceSave(entry, out var capacityRefused);
            if (admitted is null)
            {
                if (capacityRefused) PublishWorkspaceCapacityFeedback();
                else Message = AppText.Get("retry");
                return Task.CompletedTask;
            }
            admitted.PriorUnresolvedCreate = deliberateNew?.OriginalSave;
            admitted.ExplicitCreateCheck = deliberateNew;
            operation = admitted;
            LastSaveOperation = operation;
            RetainCreate(operation);
            var actual = RunSaveCoreAsync(ct => action(operation, ct), operation);
            operation.ActualFullTask = actual;
            try { FormRecovery.RetainActionTask(operation.Frame, actual); }
            catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
            return actual;
        }, error =>
        {
            if (operation is not null) RecordSaveFailure(operation, _operations, error);
            RecordOperationFailure(error);
        }, () => { if (!_disposed && !_stopping) Message = Aquavelle.UI.Localization.AppText.Get("retry"); });
    }

    [RelayCommand] private Task AttachAsync() => RunAsync(async ct =>
    {
        if (_editingEntryId is not { } id) { Message = Aquavelle.UI.Localization.AppText.Get("ui.save.the.entry.first"); return; }
        var work = SelectedStorageInputUse.Begin(ref _selectedInput);
        await work.UseAttachmentAsync(files, ct, async chosen =>
        {
            var request = Task.Run(() => { var actual = service.AddAttachmentAsync(id, chosen.FileName, chosen.ContentType, chosen.Stream, ct); work.UnderlyingServiceTask = actual; return actual; }, ct);
            work.RequestTask = request; work.ActualReturnedValue = await request;
            ct.ThrowIfCancellationRequested(); await LoadAttachmentsAsync(ct);
            Message = Aquavelle.UI.Localization.AppText.Get("ui.file.attached.on.this.device.it.has.not.been.uploaded");
        });
    });
    [RelayCommand] private Task ExportAttachmentAsync() => RunAsync(async ct =>
    {
        if (AttachmentChoice is not { } attachment) { Message = Aquavelle.UI.Localization.AppText.Get("ui.choose.an.attachment"); return; }
        // Finish the existing-store read before selecting a destination. A stale attachment or
        // cancelled/failed read must never open and truncate a user's existing file.
        using var completedContent = new MemoryStream();
        try
        {
            await Task.Run(() => service.CopyAttachmentAsync(attachment.Id, completedContent, ct), ct);
            ct.ThrowIfCancellationRequested();
            completedContent.Position = 0;
            var result = await files.SaveAttachmentAsync(attachment.FileName, completedContent, ct);
            if (!result.Saved)
            { if (!_disposed && !_stopping) Message = Aquavelle.UI.Localization.AppText.Get("ui.export.cancelled"); return; }
            if (result.CleanupFailure is { } cleanupFailure)
            {
                try { RecordOperationFailure(cleanupFailure); }
                catch (Exception diagnosticFailure) { OperationFailure = new AggregateException(OperationFailure ?? cleanupFailure, diagnosticFailure); }
            }
            // The adapter owns the commit point; later cancellation cannot undo a completed save.
            if (_disposed || _stopping) return;
            Message = Aquavelle.UI.Localization.AppText.Get(result.CleanupFailure is null
                ? "ui.attachment.saved.to.your.chosen.destination"
                : "ui.attachment.export.saved.cleanup.warning");
        }
        catch (Exception exportFailure) when (exportFailure is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // RunCoreAsync presents the local error; retain its original diagnostic as well.
            try { RecordOperationFailure(exportFailure); }
            catch (Exception diagnosticFailure) { OperationFailure = new AggregateException(OperationFailure ?? exportFailure, diagnosticFailure); }
            throw;
        }
    });
    private async Task LoadAttachmentsAsync(CancellationToken ct)
    {
        var items = _editingEntryId is { } id ? await Task.Run(() => service.GetAttachmentsAsync(id, ct), ct) : [];
        ct.ThrowIfCancellationRequested(); Attachments.Clear(); foreach (var item in items) Attachments.Add(item);
    }

    private sealed record DeleteConfirmation(LocalDeleteKind Kind, Guid? Id, string DisplayName, long ProjectContext, long EntryContext,
        Guid? CurrentProjectId, Guid? EditingProjectId, Guid? EditingEntryId);
    internal enum LocalDeleteKind { Project, Entry, Attachment }
    internal sealed class LocalDeleteOperation
    {
        private int _retired;
        internal bool IsRetired => Volatile.Read(ref _retired) != 0;
        internal void Retire() => Volatile.Write(ref _retired, 1);
        internal LocalDeleteKind Kind { get; init; }
        internal Guid TargetId { get; init; }
        internal ILocalWorkspaceService OriginalService { get; init; } = null!;
        internal Task? ActualFullTask { get; set; }
        internal Task? AdmissionTask { get; set; }
        internal Task? WorkerTask { get; set; }
        internal Task? UnderlyingServiceTask { get; set; }
        internal bool ServiceEntered { get; set; }
        internal bool ReturnObserved { get; set; }
        internal Exception? FirstFailure { get; set; }
        internal Exception? PresentationFailure { get; set; }
        internal Exception? BusyCleanupFailure { get; set; }
        internal Exception? OutcomeFailure { get; set; }
        internal object? ExpectedConfirmation { get; set; }
        internal bool ExpectedOpen { get; set; } = true;
        internal long ProjectContext { get; set; }
        internal long EntryContext { get; set; }
        internal Guid? CurrentProjectId { get; set; }
        internal Guid? EditingProjectId { get; set; }
        internal Guid? EditingEntryId { get; set; }
        internal Guid? OriginalParentProjectId { get; init; }
        internal Guid? OriginalParentEntryId { get; init; }
        internal FormRecoverySession<LocalWorkspaceRawForm> OriginalRecovery { get; init; } = null!;
        internal FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp OriginalInputStamp { get; init; } = null!;
        internal FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp ExpectedInputStamp { get; set; } = null!;
        internal LocalProjectDto? OriginalProjectChoice { get; init; }
        internal WorkspaceEntryDto? OriginalEntryChoice { get; init; }
        internal LocalAttachmentDto? OriginalAttachmentChoice { get; init; }
    }
    private DeleteConfirmation? _projectDeletion, _entryDeletion, _attachmentDeletion;
    private LocalDeleteOperation? _activeDelete;
    private LocalDeleteOperation? _deleteOperationOwner;
    private LocalDeleteOperation? _deleteBusyOwner;
    internal LocalDeleteOperation? LastDeleteOperation { get; private set; }
    public string ProjectDeleteTargetName => DeleteTargetName(LocalDeleteKind.Project);
    public string EntryDeleteTargetName => DeleteTargetName(LocalDeleteKind.Entry);
    public string AttachmentDeleteTargetName => DeleteTargetName(LocalDeleteKind.Attachment);
    private string DeleteTargetName(LocalDeleteKind kind) => Confirmation(kind) is { Id: not null } intent ? intent.DisplayName : string.Empty;
    private static string DeleteTargetNameProperty(LocalDeleteKind kind) => kind switch
    { LocalDeleteKind.Project => nameof(ProjectDeleteTargetName), LocalDeleteKind.Entry => nameof(EntryDeleteTargetName), _ => nameof(AttachmentDeleteTargetName) };
    private DeleteConfirmation? Confirmation(LocalDeleteKind kind) => kind switch
    { LocalDeleteKind.Project => _projectDeletion, LocalDeleteKind.Entry => _entryDeletion, _ => _attachmentDeletion };
    private bool ConfirmationOpen(LocalDeleteKind kind) => kind switch
    { LocalDeleteKind.Project => IsProjectDeleteOpen, LocalDeleteKind.Entry => IsDeleteConfirmationOpen, _ => IsAttachmentDeleteOpen };
    private void RetireDelete()
    { _activeDelete?.Retire(); _activeDelete = null; }
    // Only an unequal generated Busy write supersedes an owned receipt; equal writes remain no-ops.
    partial void OnIsBusyChanging(bool value)
    {
        _saveOutcomePublication = null;
        RetireReset(); _workspaceBusyOwner = null;
        if (_deleteBusyOwner is not null) { _deleteBusyOwner = null; RetireDelete(); }
    }
    partial void OnMessageChanging(string value)
    { _workspaceFeedbackInput = new(); _saveOutcomePublication = null; RetireReset(); RetireDelete(); }
    partial void OnMessageChanged(string value) => _workspaceFeedbackInput = new();
    partial void OnCurrentProjectChanging(LocalProjectDto? value) { RetireReset(); RetireDelete(); }
    partial void OnProjectTitleChanging(string value) { RetireReset(); RetireDelete(); }
    partial void OnProjectDescriptionChanging(string value) { RetireReset(); RetireDelete(); }
    partial void OnEntryTitleChanging(string value) { RetireReset(); RetireDelete(); }
    partial void OnEntryBodyChanging(string value) { RetireReset(); RetireDelete(); }
    partial void OnEntryKindChanging(WorkspaceEntryKind value) { RetireReset(); RetireDelete(); }
    partial void OnIsCompletedChanging(bool value) { RetireReset(); RetireDelete(); }

    private void InstallConfirmation(LocalDeleteKind kind, DeleteConfirmation intent)
    {
        switch (kind)
        {
            case LocalDeleteKind.Project: _projectDeletion = intent; break;
            case LocalDeleteKind.Entry: _entryDeletion = intent; break;
            default: _attachmentDeletion = intent; break;
        }
    }
    private void PublishConfirmationOpen(LocalDeleteKind kind, DeleteConfirmation intent, bool open)
    {
        bool Current() => !_disposed && !_stopping && ReferenceEquals(Confirmation(kind), intent);
        if (!Current() || ConfirmationOpen(kind) == open) return;
        var property = kind switch { LocalDeleteKind.Project => nameof(IsProjectDeleteOpen), LocalDeleteKind.Entry => nameof(IsDeleteConfirmationOpen), _ => nameof(IsAttachmentDeleteOpen) };
        OnPropertyChanging(property);
        if (!Current()) return;
#pragma warning disable MVVMTK0034
        switch (kind)
        {
            case LocalDeleteKind.Project: _isProjectDeleteOpen = open; break;
            case LocalDeleteKind.Entry: _isDeleteConfirmationOpen = open; break;
            default: _isAttachmentDeleteOpen = open; break;
        }
#pragma warning restore MVVMTK0034
        OnPropertyChanged(property);
    }
    private bool PublishConfirmationName(LocalDeleteKind kind, DeleteConfirmation intent, string previousName)
    {
        bool Current() => !_disposed && !_stopping && ReferenceEquals(Confirmation(kind), intent);
        if (!Current()) return false;
        if (DeleteTargetName(kind) != previousName) OnPropertyChanged(DeleteTargetNameProperty(kind));
        return Current();
    }
    private void RequestDeletion(LocalDeleteKind kind, Guid id, string displayName)
    {
        var previousName = DeleteTargetName(kind);
        RetireDelete();
        var confirmation = new DeleteConfirmation(kind, id, displayName, _projectContext, _entryContext,
            CurrentProject?.Id, _editingProjectId, _editingEntryId);
        InstallConfirmation(kind, confirmation);
        if (PublishConfirmationName(kind, confirmation, previousName)) PublishConfirmationOpen(kind, confirmation, true);
    }
    private void CancelDeletion(LocalDeleteKind kind)
    {
        var previousName = DeleteTargetName(kind);
        RetireDelete();
        // Null is a real new cancellation intent, not the old target with an equal Boolean.
        var cancellation = new DeleteConfirmation(kind, null, string.Empty, _projectContext, _entryContext,
            CurrentProject?.Id, _editingProjectId, _editingEntryId);
        InstallConfirmation(kind, cancellation);
        if (PublishConfirmationName(kind, cancellation, previousName)) PublishConfirmationOpen(kind, cancellation, false);
    }
    [RelayCommand] private void RequestDeleteEntry()
    {
        if (_disposed || _stopping) return;
        if (EntryChoice is not { } entry) { Message = AppText.Get("ui.choose.the.saved.entry.to.delete"); return; }
        RequestDeletion(LocalDeleteKind.Entry, entry.Id, entry.Title);
    }
    [RelayCommand] private void CancelDelete() { if (!_disposed && !_stopping) CancelDeletion(LocalDeleteKind.Entry); }
    [RelayCommand] private Task ConfirmDeleteEntryAsync() => ConfirmDeletion(LocalDeleteKind.Entry);
    [RelayCommand] private void RequestDeleteProject()
    {
        if (_disposed || _stopping) return;
        if (ProjectChoice is not { } project) { Message = AppText.Get("ui.select.the.saved.project.to.delete"); return; }
        RequestDeletion(LocalDeleteKind.Project, project.Id, project.Title);
    }
    [RelayCommand] private void CancelDeleteProject() { if (!_disposed && !_stopping) CancelDeletion(LocalDeleteKind.Project); }
    [RelayCommand] private Task ConfirmDeleteProjectAsync() => ConfirmDeletion(LocalDeleteKind.Project);
    [RelayCommand] private void RequestDeleteAttachment()
    {
        if (_disposed || _stopping) return;
        if (AttachmentChoice is not { } attachment) { Message = AppText.Get("ui.select.the.attachment.to.delete"); return; }
        RequestDeletion(LocalDeleteKind.Attachment, attachment.Id, attachment.FileName);
    }
    [RelayCommand] private void CancelDeleteAttachment() { if (!_disposed && !_stopping) CancelDeletion(LocalDeleteKind.Attachment); }
    [RelayCommand] private Task ConfirmDeleteAttachmentAsync() => ConfirmDeletion(LocalDeleteKind.Attachment);

    private bool DeleteCurrent(LocalDeleteOperation work) => ReferenceEquals(_activeDelete, work) && DeleteContextCurrent(work);
    private bool DeleteContextCurrent(LocalDeleteOperation work) => !_disposed && !_stopping && !work.IsRetired
        && ReferenceEquals(Confirmation(work.Kind), work.ExpectedConfirmation)
        && ConfirmationOpen(work.Kind) == work.ExpectedOpen && FormCaptureFailure is null
        && _projectContext == work.ProjectContext && _entryContext == work.EntryContext
        && CurrentProject?.Id == work.CurrentProjectId && _editingProjectId == work.EditingProjectId && _editingEntryId == work.EditingEntryId
        && RawInputStillCurrent(work.OriginalRecovery, work.ExpectedInputStamp);
    private Task ConfirmDeletion(LocalDeleteKind kind)
    {
        if (_disposed || _stopping || IsBusy || _workspaceBusyOwner is not null || _deleteOperationOwner is not null || _deleteBusyOwner is not null || FormCaptureFailure is not null
            || !ConfirmationOpen(kind) || Confirmation(kind) is not { Id: { } targetId } intent) return Task.CompletedTask;
        if (intent.ProjectContext != _projectContext || intent.EntryContext != _entryContext || intent.CurrentProjectId != CurrentProject?.Id
            || intent.EditingProjectId != _editingProjectId || intent.EditingEntryId != _editingEntryId) return Task.CompletedTask;
        var originalInput = CurrentInputStamp();
        var work = new LocalDeleteOperation
        {
            Kind = kind, TargetId = targetId, OriginalService = service, ExpectedConfirmation = intent,
            ProjectContext = _projectContext, EntryContext = _entryContext, CurrentProjectId = CurrentProject?.Id,
            EditingProjectId = _editingProjectId, EditingEntryId = _editingEntryId,
            OriginalParentProjectId = CurrentProject?.Id, OriginalParentEntryId = _editingEntryId,
            OriginalRecovery = FormRecovery, OriginalInputStamp = originalInput, ExpectedInputStamp = originalInput,
            OriginalProjectChoice = ProjectChoice, OriginalEntryChoice = EntryChoice, OriginalAttachmentChoice = AttachmentChoice
        };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var admitted = ConnectedFeatureViewModel.StartOwned(_operations, () =>
            {
                if (IsBusy || _workspaceBusyOwner is not null || _deleteOperationOwner is not null || _deleteBusyOwner is not null || !DeleteContextCurrent(work)) return Task.CompletedTask;
                _deleteOperationOwner = work;
                _activeDelete = work; LastDeleteOperation = work;
                var actual = DeleteCoreAsync(work, entered.Task);
                work.ActualFullTask = actual; // The exact producer precedes Busy; reservation.Bind sees this same Task.
                return actual;
            }, RecordOperationFailure, () => { if (!_disposed && !_stopping) Message = AppText.Get("retry"); });
            work.AdmissionTask = admitted; // May be a distinct original binding-failure observer; never relabel it as the Core Task.
            return admitted;
        }
        finally { entered.TrySetResult(); }
    }
    private bool DeleteStep(LocalDeleteOperation work, Action action)
    { if (!DeleteCurrent(work)) return false; action(); return DeleteCurrent(work); }
    private bool DeleteScalar(LocalDeleteOperation work, string property, Action commit)
    {
        if (!DeleteCurrent(work)) return false;
        OnPropertyChanging(property); if (!DeleteCurrent(work)) return false;
        commit(); OnPropertyChanged(property); return DeleteCurrent(work);
    }
    // These are the actual guarded owned backing commits, not generated setter writes.
#pragma warning disable MVVMTK0034
    private bool DeleteMessage(LocalDeleteOperation work, string text) => Message == text ? DeleteCurrent(work)
        : DeleteScalar(work, nameof(Message), () => { _workspaceFeedbackInput = new(); _message = text; });
    private bool EnterDeleteBusy(LocalDeleteOperation work)
    {
        if (!DeleteCurrent(work) || IsBusy || _workspaceBusyOwner is not null || _deleteBusyOwner is not null) return false;
        _deleteBusyOwner = work;
        RetireReset();
        OnPropertyChanging(nameof(IsBusy));
        if (!ReferenceEquals(_deleteBusyOwner, work) || !DeleteCurrent(work)) return false;
        _isBusy = true; OnPropertyChanged(nameof(IsBusy));
        return ReferenceEquals(_deleteBusyOwner, work) && DeleteCurrent(work);
    }
    private void ReleaseDeleteBusy(LocalDeleteOperation work, PresentationCleanup failures)
    {
        if (!ReferenceEquals(_deleteBusyOwner, work)) return;
        if (!IsBusy) { _deleteBusyOwner = null; return; }
        void Notify(Action notification)
        {
            try { notification(); }
            catch (Exception error)
            {
                work.FirstFailure ??= error; work.BusyCleanupFailure ??= error;
                failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
            }
        }
        RetireReset();
        Notify(() => OnPropertyChanging(nameof(IsBusy)));
        if (!ReferenceEquals(_deleteBusyOwner, work)) return;
        _isBusy = false; _deleteBusyOwner = null; // Mandatory actual owned release, even when Changing failed.
        if (ReferenceEquals(_activeDelete, work)) { work.Retire(); _activeDelete = null; }
        if (ReferenceEquals(_deleteOperationOwner, work)) _deleteOperationOwner = null;
        Notify(() => OnPropertyChanged(nameof(IsBusy)));
    }
    private async Task DeleteCoreAsync(LocalDeleteOperation work, Task entered)
    {
        await entered;
        var failures = new PresentationCleanup();
        try
        {
            if (!EnterDeleteBusy(work) || !DeleteCurrent(work)) return;
            var ct = _lifetime.Token;
            var worker = Task.Run(async () =>
            {
                // No UI or shared FormRecovery getter is read on this worker.
                if (work.IsRetired) return;
                ct.ThrowIfCancellationRequested(); work.ServiceEntered = true;
                var actual = work.Kind switch
                {
                    LocalDeleteKind.Project => work.OriginalService.DeleteProjectAsync(work.TargetId, ct),
                    LocalDeleteKind.Entry => work.OriginalService.DeleteEntryAsync(work.TargetId, ct),
                    _ => work.OriginalService.DeleteAttachmentAsync(work.TargetId, ct)
                };
                work.UnderlyingServiceTask = actual;
                await actual.ConfigureAwait(false);
                work.ReturnObserved = true; // Normal producer return precedes cancellation and all presentation.
            }, ct);
            work.WorkerTask = worker; await worker;
            if (!work.ReturnObserved || !DeleteCurrent(work)) return;
            ct.ThrowIfCancellationRequested();
            await PublishDeletionAsync(work, ct);
        }
        catch (Exception error)
        {
            work.FirstFailure ??= error; if (work.ReturnObserved) work.PresentationFailure ??= error;
            failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
            failures.Attempt(() => DeleteMessage(work, work.ReturnObserved
                ? DeletedMessage(work) + " " + AppText.Get("ui.operation.response.received.presentation.failed")
                : AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft")));
        }
        finally
        {
            ReleaseDeleteBusy(work, failures);
            if (ReferenceEquals(_activeDelete, work)) { work.Retire(); _activeDelete = null; }
            if (ReferenceEquals(_deleteOperationOwner, work)) _deleteOperationOwner = null;
            // Ordinary local command failures are handled; retain the complete original ordered outcome.
            // A default ICommand.Execute must not rethrow these recoverable failures on the UI context.
            try { failures.ThrowIfFailed(); }
            catch (Exception error) { work.OutcomeFailure = error; }
        }
    }
    private bool CloseOriginalConfirmation(LocalDeleteOperation work)
    {
        var property = work.Kind switch { LocalDeleteKind.Project => nameof(IsProjectDeleteOpen), LocalDeleteKind.Entry => nameof(IsDeleteConfirmationOpen), _ => nameof(IsAttachmentDeleteOpen) };
        var previousName = DeleteTargetName(work.Kind);
        if (!DeleteScalar(work, property, () =>
        {
            switch (work.Kind)
            {
                case LocalDeleteKind.Project: _projectDeletion = null; _isProjectDeleteOpen = false; break;
                case LocalDeleteKind.Entry: _entryDeletion = null; _isDeleteConfirmationOpen = false; break;
                default: _attachmentDeletion = null; _isAttachmentDeleteOpen = false; break;
            }
            work.ExpectedConfirmation = null; work.ExpectedOpen = false;
        })) return false;
        return previousName == DeleteTargetName(work.Kind) ? DeleteCurrent(work)
            : DeleteStep(work, () => OnPropertyChanged(DeleteTargetNameProperty(work.Kind)));
    }
    private bool ClearDeletedEditor(LocalDeleteOperation work, bool project)
    {
        var properties = new List<string> { nameof(EntryTitle), nameof(EntryBody), nameof(IsCompleted), nameof(EntryKind) };
        if (ReferenceEquals(AttachmentChoice, work.OriginalAttachmentChoice) && AttachmentChoice is not null) properties.Add(nameof(AttachmentChoice));
        if (project) properties.InsertRange(0, [nameof(CurrentProject), nameof(ProjectTitle), nameof(ProjectDescription)]);
        foreach (var property in properties) { if (!DeleteCurrent(work)) return false; OnPropertyChanging(property); }
        if (!DeleteCurrent(work)) return false;
        _entryContext++; _editingEntryId = null;
        _entryTitle = _entryBody = _savedEntryTitle = _savedEntryBody = "";
        _isCompleted = _savedCompletion = false; _entryKind = _savedKind = WorkspaceEntryKind.Note;
        if (ReferenceEquals(AttachmentChoice, work.OriginalAttachmentChoice)) _attachmentChoice = null;
        if (project)
        {
            _projectContext++; _currentProject = null; _editingProjectId = null;
            _projectTitle = _projectDescription = _savedProjectTitle = _savedProjectDescription = "";
        }
        work.ProjectContext = _projectContext; work.EntryContext = _entryContext;
        work.CurrentProjectId = _currentProject?.Id; work.EditingProjectId = _editingProjectId; work.EditingEntryId = _editingEntryId;
        if (!CaptureRawInput(work)) return false;
        work.ExpectedInputStamp = CurrentInputStamp();
        foreach (var property in properties.Concat(new[] { nameof(HasCurrentProject), nameof(HasProjectDraft), nameof(HasEntryDraft), nameof(CanChooseKind), nameof(HasSavedEntry), nameof(IsTask) }))
        { if (!DeleteCurrent(work)) return false; OnPropertyChanged(property); }
        return DeleteStep(work, Attachments.Clear);
    }
    private Task PublishDeletionAsync(LocalDeleteOperation work, CancellationToken ct)
    {
        if (work.Kind == LocalDeleteKind.Project)
        {
            var row = Projects.FirstOrDefault(item => item.Id == work.TargetId);
            if (row is not null && !DeleteStep(work, () => Projects.Remove(row))) return Task.CompletedTask;
            if (work.CurrentProjectId == work.TargetId)
            { if (!ClearDeletedEditor(work, true) || !DeleteStep(work, Entries.Clear)) return Task.CompletedTask; }
            if (ReferenceEquals(ProjectChoice, work.OriginalProjectChoice) && ProjectChoice?.Id == work.TargetId
                && !DeleteScalar(work, nameof(ProjectChoice), () => { _projectChoice = null; })) return Task.CompletedTask;
        }
        else if (work.Kind == LocalDeleteKind.Entry)
        {
            if (work.EditingEntryId == work.TargetId && !ClearDeletedEditor(work, false)) return Task.CompletedTask;
            var row = Entries.FirstOrDefault(item => item.Id == work.TargetId);
            if (row is not null && !DeleteStep(work, () => Entries.Remove(row))) return Task.CompletedTask;
            if (ReferenceEquals(EntryChoice, work.OriginalEntryChoice) && EntryChoice?.Id == work.TargetId
                && !DeleteScalar(work, nameof(EntryChoice), () => { _entryChoice = null; })) return Task.CompletedTask;
        }
        else
        {
            var row = Attachments.FirstOrDefault(item => item.Id == work.TargetId);
            if (row is not null && !DeleteStep(work, () => Attachments.Remove(row))) return Task.CompletedTask;
            if (ReferenceEquals(AttachmentChoice, work.OriginalAttachmentChoice) && AttachmentChoice?.Id == work.TargetId
                && !DeleteScalar(work, nameof(AttachmentChoice), () => { _attachmentChoice = null; })) return Task.CompletedTask;
        }
        if (!CloseOriginalConfirmation(work)) return Task.CompletedTask;
        DeleteMessage(work, DeletedMessage(work));
        return Task.CompletedTask;
    }
    private static string DeletedMessage(LocalDeleteOperation work) => AppText.Get(work.Kind switch
    {
        LocalDeleteKind.Project => "ui.the.selected.local.project.and.its.entries.attachments.were.deleted",
        LocalDeleteKind.Entry => "ui.the.selected.entry.was.deleted.from.this.device",
        _ => "ui.the.selected.local.attachment.was.deleted"
    });
#pragma warning restore MVVMTK0034
    private async Task LoadSavedEntriesAsync(CancellationToken ct, LocalSaveOperation save)
    {
        var projectId = CurrentProject?.Id;
        IReadOnlyList<WorkspaceEntryDto> entries;
        if (projectId is null) { save.PostSaveReadSkipped = true; entries = Array.Empty<WorkspaceEntryDto>(); }
        else
        {
            var worker = Task.Run(() =>
            {
                var original = save.OriginalService.GetEntriesAsync(projectId.Value, ct);
                save.OriginalPostSaveReadTask = original; return original;
            }, ct);
            save.PostSaveReadWorkerTask = worker;
            entries = await worker;
        }
        save.ActualPostSaveRows = entries; // Actual read return precedes every currentness/publication fence.
        ct.ThrowIfCancellationRequested();
        if (!SaveStillCurrent(save)) return;
        Entries.Clear();
        foreach (var entry in entries)
        { if (!SaveStillCurrent(save)) return; Entries.Add(entry); }
    }
    private async Task LoadEntriesAsync(CancellationToken ct)
    {
        var entries = CurrentProject is null ? [] : await Task.Run(() => service.GetEntriesAsync(CurrentProject.Id, ct), ct);
        ct.ThrowIfCancellationRequested();
        Entries.Clear(); foreach (var entry in entries) Entries.Add(entry);
    }
    private void RememberProject(LocalProjectDto project)
    {
        RetireDelete();
        _projectContext++;
        _editingProjectId = project.Id; ProjectTitle = _savedProjectTitle = project.Title;
        ProjectDescription = _savedProjectDescription = project.Description;
        CaptureRawInput();
        OnPropertyChanged(nameof(HasProjectDraft));
    }
    private void ClearEntry()
    {
        RetireDelete();
        _entryContext++;
        _editingEntryId = null; EntryTitle = EntryBody = _savedEntryTitle = _savedEntryBody = string.Empty;
        Attachments.Clear(); AttachmentChoice = null;
        IsCompleted = _savedCompletion = false; EntryKind = WorkspaceEntryKind.Note;
        _savedKind = EntryKind;
        CaptureRawInput();
        OnPropertyChanged(nameof(HasEntryDraft));
        OnPropertyChanged(nameof(CanChooseKind));
        OnPropertyChanged(nameof(HasSavedEntry));
    }
    private Task RunAsync(Func<CancellationToken, Task> action) => _disposed || _stopping
        ? Task.CompletedTask : ConnectedFeatureViewModel.StartOwned(_operations, () => RunCoreAsync(action),
            RecordOperationFailure, () => { if (!_disposed && !_stopping) Message = Aquavelle.UI.Localization.AppText.Get("retry"); });
    // One pending notice belongs to the original save, not to a released/null Busy owner.
    private LocalSaveOperation? _saveOutcomePublication;
    private Action? PrepareSaveOutcomeNotice(LocalSaveOperation save, WorkspaceBusyOperation busy)
    {
        if (!ReferenceEquals(_workspaceBusyOwner, busy) || !ReferenceEquals(LastSaveOperation, save) ||
            !SaveContextStillCurrent(save)) return null;
        var input = CurrentInputStamp();
        var message = Message; var lists = _resetLists.ValueIdentity;
        var deletion = LastDeleteOperation; var deleteOwner = _deleteOperationOwner;
        var deleteBusy = _deleteBusyOwner; var selected = _selectedInput;
        // App service DTO success is distinct from the common managed return receipt.
        var key = save.ReturnObserved ? "ui.local.save.completed.view.update.incomplete" :
            save.ServiceInvocationEntered ? "ui.local.save.outcome.unknown" : "ui.local.save.not.started";
        var validationKey = save.PrecommitValidationFailure is not null && !save.ServiceInvocationEntered
            ? save.ValidationMessageKey : null;
        bool Current() => ReferenceEquals(_saveOutcomePublication, save) &&
            ReferenceEquals(LastSaveOperation, save) && SaveContextStillCurrent(save) &&
            RawInputStillCurrent(FormRecovery, input) &&
            ReferenceEquals(_resetLists.ValueIdentity, lists) && Message == message &&
            ReferenceEquals(LastDeleteOperation, deletion) && ReferenceEquals(_deleteOperationOwner, deleteOwner) &&
            ReferenceEquals(_deleteBusyOwner, deleteBusy) && ReferenceEquals(_selectedInput, selected) &&
            (_workspaceBusyOwner is null || ReferenceEquals(_workspaceBusyOwner, busy));
        _saveOutcomePublication = save;
        return () =>
        {
            if (!Current()) return;
            var intended = AppText.Get(key);
            if (validationKey is not null) intended += " " + AppText.Get(validationKey);
            if (!Current() || Message == intended) return;
            RetireReset(); RetireDelete();
            OnPropertyChanging(nameof(Message));
            if (!Current()) return;
#pragma warning disable MVVMTK0034
            _workspaceFeedbackInput = new(); _message = intended;
#pragma warning restore MVVMTK0034
            OnPropertyChanged(nameof(Message));
        };
    }
    private async Task RunSaveCoreAsync(Func<CancellationToken, Task> action, LocalSaveOperation save)
    {
        var busy = new WorkspaceBusyOperation(); var failures = new PresentationCleanup();
        var openingFailed = false;
        try
        {
            try { if (!TryEnterWorkspaceBusy(busy)) return; }
            catch (Exception error)
            {
                // Preserve this original pre-service failure and attempt every owned release.
                openingFailed = true;
                failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
                failures.Attempt(() => RecordSaveFailure(save, this, error));
                return;
            }
            try
            {
                ValidateBeforeLocalSave(save);
                FormRecovery.BeginOriginalProducer(save.RequiredReturns!);
                FormRecovery.BeginRequiredReturn(save.RequiredReturns!, 0);
                var actualAction = action(_lifetime.Token); save.ActionTask = actualAction;
                try { FormRecovery.RetainRequiredTask(save.RequiredReturns!, 0, actualAction); }
                catch (Exception error) { RecordBookkeepingFailure(save, error); }
                await actualAction;
            }
            catch (OperationCanceledException error) when (_disposed || _lifetime.IsCancellationRequested)
            { RecordSaveFailure(save, save.ReturnObserved ? this : save.OriginalServiceTask ?? save.ActualServiceTask ?? (object)save, error); }
            catch (Exception error)
            { RecordSaveFailure(save, save.ReturnObserved ? this : save.OriginalServiceTask ?? save.ActualServiceTask ?? (object)save, error); }
        }
        catch (Exception error)
        { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        finally
        {
            Action? outcome = null;
            void AttemptNotice(Action observe)
            {
                try { observe(); }
                catch (Exception error)
                {
                    failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
                    failures.Attempt(() => RecordSaveFailure(save, this, error));
                }
            }
            // Capture before release callbacks, even when the only failure occurs during release.
            AttemptNotice(() => outcome = PrepareSaveOutcomeNotice(save, busy));
            ReleaseWorkspaceBusy(busy, failures, error =>
            {
                if (openingFailed) save.OpeningCleanupFailure ??= error;
                RecordSaveFailure(save, this, error);
            });
            try { if (save.FirstFailure is not null) AttemptNotice(() => outcome?.Invoke()); }
            finally { if (ReferenceEquals(_saveOutcomePublication, save)) _saveOutcomePublication = null; }
            AttemptNotice(() => ShowCreateReconciliation(save, force: true));
            failures.ThrowIfFailed();
        }
    }
    private async Task RunCoreAsync(Func<CancellationToken, Task> action)
    {
        var busy = new WorkspaceBusyOperation(); var failures = new PresentationCleanup();
        try
        {
            if (!TryEnterWorkspaceBusy(busy)) return;
            try { await action(_lifetime.Token); }
            catch (OperationCanceledException) when (_disposed || _lifetime.IsCancellationRequested) { }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            { if (!_disposed && !_stopping) Message = ex.Message.Split(" (Parameter", StringSplitOptions.None)[0]; }
            catch (Exception) { if (!_disposed && !_stopping) Message = Aquavelle.UI.Localization.AppText.Get("ui.this.local.operation.could.not.finish.try.again.refreshing.will"); }
        }
        catch (Exception error)
        { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        finally
        {
            ReleaseWorkspaceBusy(busy, failures);
            failures.ThrowIfFailed();
        }
    }
    public void Dispose()
    {
        if (_disposed) return;
        RetireReset(); RetireDelete(); LastDeleteOperation = null;
        _disposed = true; _stopping = true;
        FormRecovery.CloseInput();
        _operations.CloseAdmission(); _lifetime.Cancel(); _lifetime.Dispose();
    }
}

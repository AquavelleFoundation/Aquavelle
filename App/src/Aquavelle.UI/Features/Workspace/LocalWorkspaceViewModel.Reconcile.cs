// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Domain.Entities;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Core.Recovery;
using Innvt.Framework.Abstractions.Recovery;

namespace Aquavelle.UI.Features.Workspace;

public partial class LocalWorkspaceViewModel
{
    public sealed class SavedCreateCandidate
    {
        internal SavedCreateCandidate(LocalProjectDto project) => Project = project;
        internal SavedCreateCandidate(WorkspaceEntryDto entry) => Entry = entry;
        public LocalProjectDto? Project { get; }
        public WorkspaceEntryDto? Entry { get; }
        public bool IsEntry => Entry is not null;
        public Guid Id => Entry?.Id ?? Project!.Id;
        public Guid? ProjectId => Entry?.ProjectId;
        public string Title => Entry?.Title ?? Project!.Title;
        public string Text => Entry?.Body ?? Project!.Description;
        public DateTime CreatedAtUtc => Entry?.CreatedAtUtc ?? Project!.CreatedAtUtc;
        public DateTime UpdatedAtUtc => Entry?.UpdatedAtUtc ?? Project!.UpdatedAtUtc;
    }
    public sealed class SavedCreateView
    {
        internal static SavedCreateView Empty { get; } = new(null, Array.AsReadOnly(Array.Empty<SavedCreateCandidate>()));
        internal SavedCreateView(SavedCreateCheck? check, IReadOnlyList<SavedCreateCandidate> rows)
        { Check = check; Rows = rows; }
        internal SavedCreateCheck? Check { get; }
        public IReadOnlyList<SavedCreateCandidate> Rows { get; }
        public bool HasRows => Rows.Count != 0;
    }
    internal sealed class SavedCreateCheck(LocalSaveOperation originalSave,
        FormRecoverySession<LocalWorkspaceRawForm> originalRecovery,
        FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp input,
        Func<bool> originalContext, object originalLists, object? originalSelection)
    {
        internal LocalSaveOperation OriginalSave { get; } = originalSave;
        internal FormRecoverySession<LocalWorkspaceRawForm> OriginalRecovery { get; } = originalRecovery;
        internal FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp InputStamp { get; } = input;
        internal LocalWorkspaceSaveValues? InputValues { get; set; }
        internal FormRecoverySession<LocalWorkspaceRawForm>.SnapshotBorrow? InputReadBorrow { get; set; }
        internal bool InputReadReturned { get; set; }
        internal Exception? InputReadFailure { get; set; }
        internal Func<bool> OriginalContext { get; } = originalContext;
        internal object OriginalLists { get; } = originalLists;
        internal object? ExpectedSelection { get; set; } = originalSelection;
        internal string ExpectedMessage { get; set; } = "";
        internal object Stamp { get; set; } = null!;
        internal object? PreparedLists { get; set; }
        internal FormRecoverySession<LocalWorkspaceRawForm>.OriginalAction Frame { get; set; } = null!;
        internal FormRecoverySession<LocalWorkspaceRawForm>.CaptureAdmission? CaptureAdmission { get; set; }
        internal FormRecoverySession<LocalWorkspaceRawForm>.ReturnFacts? RequiredReturns { get; set; }
        internal FormRecoverySession<LocalWorkspaceRawForm>.RetirementPreparation? RetirementPreparation { get; set; }
        internal FormRecoveryRetirementReceipt? RetirementReceipt { get; set; }
        internal object? PublishedAcknowledgement { get; set; }
        internal Task? ActualFullTask { get; set; }
        internal Task? WorkerTask { get; set; }
        internal Task? OriginalReadTask { get; set; }
        internal object? ActualReturnedRows { get; set; }
        internal bool ReadReturned { get; set; }
        internal bool Published { get; set; }
        internal object? ReadBusyOwner { get; set; }
        internal bool Retired { get; set; }
        internal bool ContinuationCommitted { get; set; }
        internal SavedCreateCandidate? ContinuedWith { get; set; }
        internal Exception? FirstFailure { get; set; }
        internal Exception? BookkeepingFailure { get; set; }
    }
    // Actual original creates are retained per editor kind, independent of the latest
    // unrelated operation. These are the existing action receivers, not reservations.
    private LocalSaveOperation? _projectCreate, _entryCreate;
    private LocalSaveOperation? _requestedCreate;
    internal SavedCreateCheck? LastSavedCreateCheck { get; private set; }
    [ObservableProperty] private SavedCreateCandidate? _selectedSavedCreate;
    public SavedCreateView SavedCreateItems => _resetLists.Value.Reconciliation ?? SavedCreateView.Empty;
    public bool HasCreateReconciliation => _requestedCreate is { } save && UnresolvedCreateCurrent(save);
    public bool ReconciliationKnownSaved => HasCreateReconciliation && _requestedCreate!.ReturnObserved;
    public bool ReconciliationUnknown => HasCreateReconciliation && !_requestedCreate!.ReturnObserved;
    public Guid? KnownSavedCreateId => _requestedCreate?.ActualReturnedValue switch
    { LocalProjectDto project => project.Id, WorkspaceEntryDto entry => entry.Id, _ => null };
    public bool HasFreshSavedCreateCheck => SavedCreateItems.Check is { } check && PublishedCheckCurrent(check);

    partial void OnSelectedSavedCreateChanging(SavedCreateCandidate? value)
    {
        RetireReset();
        if (LastSavedCreateCheck is { Published: false } pending) pending.Retired = true;
    }
    private bool CreateContextCurrent(LocalSaveOperation save) => SaveContextStillCurrent(save) &&
        (save.IsEntry ? save.SubmittedValues!.EditingEntryId is null && _editingEntryId is null :
            save.SubmittedValues!.EditingProjectId is null && _editingProjectId is null);
    private LocalSaveOperation? CurrentCreate(bool entry)
    {
        var latest = entry ? _entryCreate : _projectCreate;
        if (latest is null || !CreateContextCurrent(latest)) return null;
        // An original full Task not yet returned blocks a reentrant second create,
        // even before the worker has actually entered the service.
        if (latest.ServiceInvocationEntered || latest.ActualFullTask?.IsCompleted != true) return latest;
        return latest.PriorUnresolvedCreate is { } prior && prior.ServiceInvocationEntered && CreateContextCurrent(prior) ? prior : null;
    }
    private LocalSaveOperation? CurrentCreateOutcome(bool entry)
    {
        var latest = entry ? _entryCreate : _projectCreate;
        if (latest is null || !CreateContextCurrent(latest)) return null;
        // Presentation retains the prior received outcome even before a new unentered
        // attempt's full Task reference has returned. CurrentCreate still blocks work.
        var outcome = latest.ServiceInvocationEntered ? latest : latest.PriorUnresolvedCreate;
        return outcome is not null && CreateContextCurrent(outcome) && outcome.ServiceInvocationEntered &&
            (outcome.ReturnObserved ? (outcome.IsEntry ? outcome.ActualReturnedValue is WorkspaceEntryDto : outcome.ActualReturnedValue is LocalProjectDto) : outcome.FirstFailure is not null)
            ? outcome : null;
    }
    private bool UnresolvedCreateCurrent(LocalSaveOperation save) => ReferenceEquals(CurrentCreateOutcome(save.IsEntry), save);
    private void RetainCreate(LocalSaveOperation save)
    {
        if (save.IsEntry ? save.SubmittedValues!.EditingEntryId is not null : save.SubmittedValues!.EditingProjectId is not null) return;
        if (save.IsEntry) _entryCreate = save; else _projectCreate = save;
    }
    private void RetireSavedCreateCheck()
    { if (LastSavedCreateCheck is { } check) check.Retired = true; }
    private void ShowCreateReconciliation(LocalSaveOperation save, bool force = false)
    {
        var current = CurrentCreateOutcome(save.IsEntry);
        if (current is not null && UnresolvedCreateCurrent(current)) _requestedCreate = current;
        else if (_requestedCreate is not null && !UnresolvedCreateCurrent(_requestedCreate))
        {
            _requestedCreate = null;
            foreach (var candidate in new[] { CurrentCreateOutcome(false), CurrentCreateOutcome(true) })
                if (candidate is not null && UnresolvedCreateCurrent(candidate)) { _requestedCreate = candidate; break; }
        }
        NotifyReconciliation(force);
    }
    private void NotifyReconciliation(bool force = false)
    {
        if (_requestedCreate is null && !force) return;
        if (_requestedCreate is not null && !UnresolvedCreateCurrent(_requestedCreate)) _requestedCreate = null;
        // No backing/raw write follows these borrowed notifications.
        OnPropertyChanged(nameof(HasCreateReconciliation));
        OnPropertyChanged(nameof(ReconciliationKnownSaved));
        OnPropertyChanged(nameof(ReconciliationUnknown));
        OnPropertyChanged(nameof(KnownSavedCreateId));
        OnPropertyChanged(nameof(HasFreshSavedCreateCheck));
    }
    private void ValidateBeforeLocalSave(LocalSaveOperation save)
    {
        var raw = save.SubmittedValues!;
        try
        {
            if (save.IsEntry) WorkspaceEntry.Validate(raw.EntryKind, raw.EntryTitle!, raw.EntryBody!, raw.IsCompleted);
            else LocalProject.Validate(raw.ProjectTitle!, raw.ProjectDescription!);
        }
        catch (ArgumentException error)
        {
            // This is the direct, pure canonical validator BEFORE worker/call entry.
            // No classification of an exception from an entered service occurs here.
            save.PrecommitValidationFailure = error;
            save.ValidationMessageKey = (save.IsEntry, error.ParamName) switch
            {
                (false, "title") => "ui.local.validation.project.name",
                (false, "description") => "ui.local.validation.project.description",
                (true, "title") => "ui.local.validation.entry.title",
                (true, "body") => "ui.local.validation.entry.body",
                (true, "kind") => "ui.local.validation.entry.kind",
                (true, "isCompleted") => "ui.local.validation.entry.completion",
                _ => "ui.local.validation.draft"
            };
            throw;
        }
    }
    private bool ReadCheckCurrent(SavedCreateCheck check) => !check.Retired && check.BookkeepingFailure is null &&
        ReferenceEquals(LastSavedCreateCheck, check) && ReferenceEquals(_requestedCreate, check.OriginalSave) &&
        UnresolvedCreateCurrent(check.OriginalSave) && ReferenceEquals(CurrentCreate(check.OriginalSave.IsEntry), check.OriginalSave) && check.OriginalContext() &&
        RawInputStillCurrent(check.OriginalRecovery, check.InputStamp) &&
        (check.Published || ReferenceEquals(_workspaceBusyOwner, check.ReadBusyOwner) && IsBusy) &&
        (check.Published || ReferenceEquals(SelectedSavedCreate, check.ExpectedSelection)) && _resetLists.IsCurrent(this, check.Stamp) &&
        (ReferenceEquals(_resetLists.Value, check.OriginalLists) || ReferenceEquals(_resetLists.Value, check.PreparedLists));
    private bool PublishedCheckCurrent(SavedCreateCheck check) => check.Published && check.FirstFailure is null && check.BookkeepingFailure is null &&
        ReadCheckCurrent(check) && ReferenceEquals(SavedCreateItems.Check, check);
    private void RecordCheckFailure(SavedCreateCheck check, object receiver, Exception error)
    {
        check.FirstFailure ??= error;
        try { FormRecovery.RecordActionFailure(check.Frame, receiver, error); }
        catch (Exception bookkeeping) { check.BookkeepingFailure ??= bookkeeping; }
    }
    private void ReconciliationMessage(SavedCreateCheck check, string key, bool fromRead = false)
    {
        var input = check.InputStamp; var message = check.ExpectedMessage;
        var busy = _workspaceBusyOwner; var busyValue = IsBusy;
        bool ContextCurrent() => !check.Retired && ReferenceEquals(LastSavedCreateCheck, check) &&
            ReferenceEquals(_requestedCreate, check.OriginalSave) && UnresolvedCreateCurrent(check.OriginalSave) &&
            check.OriginalContext() && RawInputStillCurrent(check.OriginalRecovery, input) &&
            Message == message && ReferenceEquals(_workspaceBusyOwner, busy) && IsBusy == busyValue &&
            (!fromRead || ReferenceEquals(busy, check.ReadBusyOwner) && busyValue);
        if (!ContextCurrent()) return;
        // The existing local-message marker is retired by generated Message/raw/Busy
        // changes, including a callback's A→B→A write. It names this original save.
        _saveOutcomePublication = check.OriginalSave;
        bool Current() => ReferenceEquals(_saveOutcomePublication, check.OriginalSave) && ContextCurrent();
        try
        {
            var next = AppText.Get(key);
            if (!Current() || next == message) return;
            RetireReset(); RetireDelete();
            OnPropertyChanging(nameof(Message));
            if (!Current()) return;
#pragma warning disable MVVMTK0034
            _workspaceFeedbackInput = new(); _message = next; check.ExpectedMessage = next;
#pragma warning restore MVVMTK0034
            OnPropertyChanged(nameof(Message));
        }
        finally { if (ReferenceEquals(_saveOutcomePublication, check.OriginalSave)) _saveOutcomePublication = null; }
    }

    [RelayCommand] private Task CheckSavedCreateAsync()
    {
        if (_disposed || _stopping) return Task.CompletedTask;
        SavedCreateCheck? check = null;
        return ConnectedFeatureViewModel.StartOwned(_operations, () =>
        {
            if (!CanReserveWorkspaceBusy() || _requestedCreate is not { } save || !UnresolvedCreateCurrent(save)) return Task.CompletedTask;
            if (save.ActualFullTask?.IsCompleted != true || !ReferenceEquals(CurrentCreate(save.IsEntry), save)) return Task.CompletedTask;
            if (FormCaptureFailure is not null || FormBookkeepingFailure is not null) return Task.CompletedTask;
            RetireCompletedWorkspaceSubmissions();
            if (!CanReserveWorkspaceBusy() || !ReferenceEquals(_requestedCreate, save) || !UnresolvedCreateCurrent(save)) return Task.CompletedTask;
            var state = ReadResetState(); var input = CurrentInputStamp();
            var admitted = CaptureBoundedSavedCreateCheck(save, input, () => ResetStateMatches(state), out var capacityRefused);
            if (admitted is null)
            {
                if (capacityRefused) PublishWorkspaceCapacityFeedback();
                else Message = AppText.Get("retry");
                return Task.CompletedTask;
            }
            admitted.ExpectedMessage = Message;
            RetireReset(); admitted.Stamp = _resetLists.Begin(this);
            LastSavedCreateCheck = check = admitted;
            var actual = RunSavedCreateCheckAsync(admitted); admitted.ActualFullTask = actual;
            try { FormRecovery.RetainActionTask(admitted.Frame, actual); }
            catch (Exception error) { admitted.BookkeepingFailure ??= error; RecordCheckFailure(admitted, actual, error); }
            return actual;
        }, error =>
        {
            if (check is not null) RecordCheckFailure(check, _operations, error);
            RecordOperationFailure(error);
        });
    }
    private async Task RunSavedCreateCheckAsync(SavedCreateCheck check)
    {
        var busy = new WorkspaceBusyOperation(); check.ReadBusyOwner = busy;
        var failures = new PresentationCleanup();
        try
        {
            if (!TryEnterWorkspaceBusy(busy) || !ReadCheckCurrent(check)) return;
            var ct = _lifetime.Token;
            FormRecovery.BeginOriginalProducer(check.RequiredReturns!);
            FormRecovery.BeginRequiredReturn(check.RequiredReturns!, 0);
            IReadOnlyList<SavedCreateCandidate> candidates;
            if (check.OriginalSave.IsEntry)
            {
                var projectId = check.InputValues!.CurrentProjectId!.Value;
                var worker = Task.Run(() =>
                {
                    FormRecovery.BeginRequiredReturn(check.RequiredReturns!, 1);
                    var actual = service.GetEntriesAsync(projectId, ct); check.OriginalReadTask = actual;
                    try { FormRecovery.RetainRequiredTask(check.RequiredReturns!, 1, actual); }
                    catch (Exception error) { check.BookkeepingFailure ??= error; RecordCheckFailure(check, actual, error); }
                    return actual;
                }, ct);
                check.WorkerTask = worker;
                try { FormRecovery.RetainRequiredTask(check.RequiredReturns!, 0, worker); }
                catch (Exception error) { check.BookkeepingFailure ??= error; RecordCheckFailure(check, worker, error); }
                var rows = await worker;
                check.ActualReturnedRows = rows; check.ReadReturned = true;
                FormRecovery.ObserveActionReturn(check.Frame, rows);
                var count = rows.Count; RequireReadCurrent(check); var copy = new SavedCreateCandidate[count]; var ids = new HashSet<Guid>();
                for (var i = 0; i < count; i++)
                {
                    var row = rows[i]; RequireReadCurrent(check);
                    if (row is null || row.Id == Guid.Empty || row.ProjectId != projectId || !ids.Add(row.Id)) throw new InvalidDataException("The actual saved entry list is inconsistent.");
                    copy[i] = new(row);
                }
                candidates = Array.AsReadOnly(copy);
            }
            else
            {
                var worker = Task.Run(() =>
                {
                    FormRecovery.BeginRequiredReturn(check.RequiredReturns!, 1);
                    var actual = service.GetProjectsAsync(ct); check.OriginalReadTask = actual;
                    try { FormRecovery.RetainRequiredTask(check.RequiredReturns!, 1, actual); }
                    catch (Exception error) { check.BookkeepingFailure ??= error; RecordCheckFailure(check, actual, error); }
                    return actual;
                }, ct);
                check.WorkerTask = worker;
                try { FormRecovery.RetainRequiredTask(check.RequiredReturns!, 0, worker); }
                catch (Exception error) { check.BookkeepingFailure ??= error; RecordCheckFailure(check, worker, error); }
                var rows = await worker;
                check.ActualReturnedRows = rows; check.ReadReturned = true;
                FormRecovery.ObserveActionReturn(check.Frame, rows);
                var count = rows.Count; RequireReadCurrent(check); var copy = new SavedCreateCandidate[count]; var ids = new HashSet<Guid>();
                for (var i = 0; i < count; i++)
                {
                    var row = rows[i]; RequireReadCurrent(check);
                    if (row is null || row.Id == Guid.Empty || !ids.Add(row.Id)) throw new InvalidDataException("The actual saved project list is inconsistent.");
                    copy[i] = new(row);
                }
                candidates = Array.AsReadOnly(copy);
            }
            RequireReadCurrent(check);
            var preparedView = new SavedCreateView(check, candidates);
            var names = new[] { nameof(SavedCreateItems), nameof(SelectedSavedCreate), nameof(HasFreshSavedCreateCheck) }; var index = 0;
            _resetLists.TryPublish(this, check.Stamp, current =>
            {
                if (!ReferenceEquals(current, check.OriginalLists)) throw new InvalidOperationException("The original local list root changed.");
                var prepared = new WorkspaceLists(current.Entries, current.Attachments, preparedView); check.PreparedLists = prepared; return prepared;
            }, names, () => ReadCheckCurrent(check), (_, _) => false,
            name =>
            {
                OnPropertyChanging(name);
                if (++index == names.Length && ReadCheckCurrent(check))
                {
#pragma warning disable MVVMTK0034
                    _selectedSavedCreate = null; check.ExpectedSelection = null;
#pragma warning restore MVVMTK0034
                }
            }, OnPropertyChanged);
            check.Published = ReadCheckCurrent(check) && ReferenceEquals(_resetLists.Value, check.PreparedLists);
            if (check.Published)
            {
                check.PublishedAcknowledgement = preparedView; // This actual immutable read view was published by the original owner.
                OnPropertyChanged(nameof(HasFreshSavedCreateCheck)); ReconciliationMessage(check, "ui.local.reconcile.choose.saved", fromRead: true);
            }
        }
        catch (Exception error)
        {
            RecordCheckFailure(check, check.OriginalReadTask ?? check.WorkerTask ?? (object)this, error);
            ReconciliationMessage(check, "ui.local.reconcile.read.failed", fromRead: true);
        }
        finally
        {
            ReleaseWorkspaceBusy(busy, failures, error => RecordCheckFailure(check, this, error));
            try { OnPropertyChanged(nameof(HasFreshSavedCreateCheck)); }
            catch (Exception error)
            {
                RecordCheckFailure(check, this, error);
                failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
            }
            failures.ThrowIfFailed();
        }
    }
    private void RequireReadCurrent(SavedCreateCheck check)
    { if (!ReadCheckCurrent(check)) throw new InvalidOperationException("The original saved-item check changed; keep the current draft."); }

    private bool ChoiceCurrent(SavedCreateCheck check, SavedCreateCandidate candidate, object lists) =>
        !check.Retired && ReferenceEquals(LastSavedCreateCheck, check) && ReferenceEquals(_requestedCreate, check.OriginalSave) &&
        UnresolvedCreateCurrent(check.OriginalSave) && check.OriginalContext() &&
        RawInputStillCurrent(check.OriginalRecovery, check.InputStamp) &&
        ReferenceEquals(_resetLists.Value, lists) && ReferenceEquals(SelectedSavedCreate, candidate) &&
        SavedCreateItems.Rows.Any(row => ReferenceEquals(row, candidate));

    [RelayCommand] private void ContinueSavedCreate()
    {
        if (!CanReserveWorkspaceBusy() || SavedCreateItems.Check is not { } check || !PublishedCheckCurrent(check)) return;
        var selected = SelectedSavedCreate;
        if (selected is null || !SavedCreateItems.Rows.Any(row => ReferenceEquals(row, selected)))
        { ReconciliationMessage(check, "ui.local.reconcile.select.saved"); return; }
        if (check.OriginalSave.ReturnObserved && selected.Id != KnownSavedCreateId)
        { ReconciliationMessage(check, "ui.local.reconcile.known.id.required"); return; }
        if (selected.Entry is { } entry && entry.Kind != EntryKind)
        { ReconciliationMessage(check, "ui.local.reconcile.kind.differs"); return; }
        var lists = _resetLists.Value;
        try { ResetWorkspace(check.OriginalSave.IsEntry ? 5 : 4, check, selected, () => ChoiceCurrent(check, selected, lists)); }
        catch (Exception error) { RecordCheckFailure(check, this, error); throw; }
    }
    [RelayCommand] private Task CreateNewAfterCheckAsync()
    {
        if (SavedCreateItems.Check is not { } check || check.OriginalSave.ReturnObserved || !PublishedCheckCurrent(check)) return Task.CompletedTask;
        return check.OriginalSave.IsEntry ? RunSaveAsync(true, SaveEntryCoreAsync, check) : RunSaveAsync(false, SaveProjectCoreAsync, check);
    }
    private bool CanCreateAfterCheck(SavedCreateCheck check, LocalSaveOperation unresolved) =>
        !unresolved.ReturnObserved && ReferenceEquals(check.OriginalSave, unresolved) && PublishedCheckCurrent(check);
    private ResetState ReconciledReset(ResetState before, SavedCreateCandidate candidate)
    {
        if (candidate.Project is { } project)
            return before with
            {
                Raw = before.Raw with { EditingProjectId = project.Id },
                Context = before.Context with { CurrentProject = project, ProjectVersion = unchecked(before.Context.ProjectVersion + 2), EntryVersion = unchecked(before.Context.EntryVersion + 1) },
                Baseline = before.Baseline with { ProjectTitle = project.Title, ProjectDescription = project.Description }
            };
        var entry = candidate.Entry!;
        return before with
        {
            Raw = before.Raw with { EditingEntryId = entry.Id },
            Context = before.Context with { EntryVersion = unchecked(before.Context.EntryVersion + 1) },
            Baseline = before.Baseline with { EntryTitle = entry.Title, EntryBody = entry.Body, Kind = entry.Kind, Completion = entry.IsCompleted }
        };
    }
}

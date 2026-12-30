// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Runtime.ExceptionServices;
using Aquavelle.Application.DTOs;
using Aquavelle.Domain.Enums;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Core.Recovery;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Features.Workspace;

public partial class LocalWorkspaceViewModel
{
    // These getters' backing references are handed over together. Old collection aliases
    // remain their holders' mutable collections; a reset neither clears nor reuses them.
    private sealed record WorkspaceLists(ObservableCollection<WorkspaceEntryDto> Entries,
        ObservableCollection<LocalAttachmentDto> Attachments, SavedCreateView? Reconciliation = null);
    private readonly ObservablePublication<WorkspaceLists> _resetLists;
    private object? _resetIdentity;
    private void RetireReset() => _resetIdentity = null;
    partial void OnProjectChoiceChanging(LocalProjectDto? value) { RetireReset(); RetireSavedCreateCheck(); }
    partial void OnProjectChoiceChanged(LocalProjectDto? value) => NotifyReconciliation();
    partial void OnEntryChoiceChanging(WorkspaceEntryDto? value) { RetireReset(); RetireSavedCreateCheck(); }
    partial void OnEntryChoiceChanged(WorkspaceEntryDto? value) => NotifyReconciliation();
    partial void OnAttachmentChoiceChanging(LocalAttachmentDto? value) { RetireReset(); RetireSavedCreateCheck(); }
    partial void OnAttachmentChoiceChanged(LocalAttachmentDto? value) => NotifyReconciliation();

    // The live copy intentionally has no raw-form size validation. A complete explicit
    // reset can repair two invalid target fields without first accepting either old one.
    private sealed record ResetRaw(Guid? EditingProjectId, Guid? EditingEntryId,
        string ProjectTitle, string ProjectDescription, string EntryTitle, string EntryBody,
        WorkspaceEntryKind EntryKind, bool IsCompleted);
    private sealed record ResetContext(LocalProjectDto? CurrentProject, LocalProjectDto? ProjectChoice,
        WorkspaceEntryDto? EntryChoice, LocalAttachmentDto? AttachmentChoice,
        long ProjectVersion, long EntryVersion);
    private sealed record ResetBaseline(string ProjectTitle, string ProjectDescription,
        string EntryTitle, string EntryBody, WorkspaceEntryKind Kind, bool Completion);
    private sealed record ResetState(ResetRaw Raw, ResetContext Context, ResetBaseline Baseline);
    private sealed class WorkspaceReset(object identity, object stamp, ResetState before,
        WorkspaceLists lists, object? listIdentity, FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp form,
        object? save, object? delete,
        object? deleteOwner, object? workspaceBusyOwner, object? selectedInput, bool busy, string message,
        Exception? captureFailure, Exception? bookkeepingFailure)
    {
        internal object Identity { get; } = identity;
        internal object Stamp { get; } = stamp;
        internal ResetState Expected { get; set; } = before;
        internal WorkspaceLists Lists { get; } = lists;
        internal object? ListIdentity { get; } = listIdentity;
        internal WorkspaceLists? PreparedLists { get; set; }
        internal bool BackingCommitted { get; set; }
        internal Func<bool>? AdmissionCurrent { get; set; }
        internal FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp Form { get; set; } = form;
        internal object? Save { get; } = save;
        internal object? Delete { get; } = delete;
        internal object? DeleteOwner { get; } = deleteOwner;
        internal object? WorkspaceBusyOwner { get; } = workspaceBusyOwner;
        internal object? SelectedInput { get; } = selectedInput;
        internal bool Busy { get; } = busy;
        internal string Message { get; set; } = message;
        internal Exception? CaptureFailure { get; set; } = captureFailure;
        internal Exception? BookkeepingFailure { get; } = bookkeepingFailure;
    }
    private sealed record ResetNotice(string Property, bool Changing, string[] Derived);

    private ResetState ReadResetState() => new(
        new(_editingProjectId, _editingEntryId, ProjectTitle, ProjectDescription,
            EntryTitle, EntryBody, EntryKind, IsCompleted),
        new(CurrentProject, ProjectChoice, EntryChoice, AttachmentChoice, _projectContext, _entryContext),
        new(_savedProjectTitle, _savedProjectDescription, _savedEntryTitle, _savedEntryBody, _savedKind, _savedCompletion));

    private bool ResetStateMatches(ResetState state)
    {
        var raw = state.Raw; var context = state.Context; var saved = state.Baseline;
        return _editingProjectId == raw.EditingProjectId && _editingEntryId == raw.EditingEntryId &&
            ProjectTitle == raw.ProjectTitle && ProjectDescription == raw.ProjectDescription &&
            EntryTitle == raw.EntryTitle && EntryBody == raw.EntryBody && EntryKind == raw.EntryKind && IsCompleted == raw.IsCompleted &&
            ReferenceEquals(CurrentProject, context.CurrentProject) && ReferenceEquals(ProjectChoice, context.ProjectChoice) &&
            ReferenceEquals(EntryChoice, context.EntryChoice) && ReferenceEquals(AttachmentChoice, context.AttachmentChoice) &&
            _projectContext == context.ProjectVersion && _entryContext == context.EntryVersion &&
            _savedProjectTitle == saved.ProjectTitle && _savedProjectDescription == saved.ProjectDescription &&
            _savedEntryTitle == saved.EntryTitle && _savedEntryBody == saved.EntryBody &&
            _savedKind == saved.Kind && _savedCompletion == saved.Completion;
    }
    private bool ResetCurrent(WorkspaceReset reset)
    {
        if (_disposed || _stopping || !ReferenceEquals(_resetIdentity, reset.Identity) ||
            !_resetLists.IsCurrent(this, reset.Stamp) || !FormRecovery.TryGetOwnedInputStamp(out var current)
            || !ReferenceEquals(current, reset.Form) ||
            !ReferenceEquals(FormCaptureFailure, reset.CaptureFailure) || !ReferenceEquals(FormBookkeepingFailure, reset.BookkeepingFailure) ||
            !ReferenceEquals(LastSaveOperation, reset.Save) || !ReferenceEquals(LastDeleteOperation, reset.Delete) ||
            !ReferenceEquals(_deleteOperationOwner, reset.DeleteOwner) || !ReferenceEquals(_workspaceBusyOwner, reset.WorkspaceBusyOwner) ||
            !ReferenceEquals(_selectedInput, reset.SelectedInput) ||
            IsBusy != reset.Busy || Message != reset.Message || !ResetStateMatches(reset.Expected) ||
            (!reset.BackingCommitted && reset.AdmissionCurrent is not null && !reset.AdmissionCurrent())) return false;
        var lists = _resetLists.Value;
        // Only this exact private candidate can be recognized after the common backing
        // commit. No callback's resulting state or replacement root is adopted here.
        return ReferenceEquals(lists, reset.Lists) && ReferenceEquals(_resetLists.ValueIdentity, reset.ListIdentity) ||
            reset.BackingCommitted && ReferenceEquals(lists, reset.PreparedLists);
    }

    [RelayCommand] private void NewProject()
    {
        if (_disposed || _stopping) return;
        if (HasProjectDraft || HasEntryDraft) { Message = AppText.Get("ui.save.or.discard.your.current.draft.first"); return; }
        ResetWorkspace(0);
    }
    [RelayCommand] private void NewEntry()
    {
        if (_disposed || _stopping) return;
        if (HasEntryDraft) { Message = AppText.Get("ui.save.or.discard.the.current.entry.first"); return; }
        ResetWorkspace(1);
    }
    [RelayCommand] private void DiscardProject()
    { if (!_disposed && !_stopping) ResetWorkspace(2); }
    [RelayCommand] private void DiscardEntry()
    { if (!_disposed && !_stopping) ResetWorkspace(3); }

    private ResetState IntendedReset(ResetState before, int kind)
    {
        var raw = before.Raw; var context = before.Context; var saved = before.Baseline;
        if (kind == 2) raw = raw with { ProjectTitle = saved.ProjectTitle, ProjectDescription = saved.ProjectDescription };
        else if (kind == 3) raw = raw with { EntryTitle = saved.EntryTitle, EntryBody = saved.EntryBody,
            EntryKind = saved.Kind, IsCompleted = raw.EntryKind != saved.Kind && saved.Kind != WorkspaceEntryKind.Task ? false : saved.Completion };
        else
        {
            raw = raw with { EditingEntryId = null, EntryTitle = "", EntryBody = "", EntryKind = WorkspaceEntryKind.Note, IsCompleted = false };
            context = context with { AttachmentChoice = null, EntryVersion = unchecked(context.EntryVersion + 1) };
            saved = saved with { EntryTitle = "", EntryBody = "", Kind = WorkspaceEntryKind.Note, Completion = false };
            if (kind == 0)
            {
                var changingProject = context.CurrentProject is not null;
                raw = raw with { EditingProjectId = null, ProjectTitle = "", ProjectDescription = "" };
                context = context with { CurrentProject = null, ProjectChoice = null, EntryChoice = null,
                    ProjectVersion = unchecked(context.ProjectVersion + (changingProject ? 2 : 1)),
                    EntryVersion = unchecked(context.EntryVersion + (changingProject ? 1 : 0)) };
                saved = saved with { ProjectTitle = "", ProjectDescription = "" };
            }
        }
        return new(raw, context, saved);
    }

    private void ResetWorkspace(int kind, SavedCreateCheck? reconciliation = null,
        SavedCreateCandidate? candidate = null, Func<bool>? admissionCurrent = null)
    {
        // The original synchronous reset borrows Save/check references across notifications.
        // Its independent nested scope survives retirement of the currentness marker.
        var previousBorrow = _workspaceResetBorrow; _workspaceResetBorrow = new object();
        try { ResetWorkspaceCore(kind, reconciliation, candidate, admissionCurrent); }
        finally { _workspaceResetBorrow = previousBorrow; }
    }
    private void ResetWorkspaceCore(int kind, SavedCreateCheck? reconciliation,
        SavedCreateCandidate? candidate, Func<bool>? admissionCurrent)
    {
        if (kind >= 4 && (reconciliation is null || candidate is null || admissionCurrent?.Invoke() != true)) return;
        var before = ReadResetState();
        var intended = kind >= 4 ? ReconciledReset(before, candidate!) : IntendedReset(before, kind);
        var identity = new object(); _resetIdentity = identity;
        var stamp = _resetLists.Begin(this);
        var reset = new WorkspaceReset(identity, stamp, before, _resetLists.Value, _resetLists.ValueIdentity,
            CurrentInputStamp(), LastSaveOperation, LastDeleteOperation, _deleteOperationOwner, _workspaceBusyOwner, _selectedInput,
            IsBusy, Message, FormCaptureFailure, FormBookkeepingFailure) { AdmissionCurrent = admissionCurrent };
        var failures = new PresentationCleanup();
        var receivers = new List<INotifyCollectionChanged>(4);
        NotifyCollectionChangedEventHandler changed = (sender, _) =>
        {
            // Only this invocation may retire itself. Old listeners cannot retire B,
            // and an unexposed/retired list is not the current root's publication.
            if (!ReferenceEquals(_resetIdentity, identity)) return;
            var current = _resetLists.Value;
            if (ReferenceEquals(sender, current.Entries) || ReferenceEquals(sender, current.Attachments)) RetireReset();
        };
        void Listen(INotifyCollectionChanged receiver)
        {
            foreach (var retained in receivers) if (ReferenceEquals(retained, receiver)) return;
            receivers.Add(receiver); receiver.CollectionChanged += changed;
        }
        try
        {
            Listen(reset.Lists.Entries); Listen(reset.Lists.Attachments);
            // Validate the complete final tuple early, retaining the old live snapshot
            // throughout borrowed Changing calls. Accept it only at the actual commit.
            LocalWorkspaceRawForm complete;
            try
            {
                var raw = intended.Raw;
                complete = new LocalWorkspaceRawForm(intended.Context.CurrentProject?.Id,
                    raw.EditingProjectId, raw.EditingEntryId, raw.ProjectTitle, raw.ProjectDescription,
                    raw.EntryTitle, raw.EntryBody, raw.EntryKind, raw.IsCompleted);
            }
            catch (Exception error)
            { FirstFormCaptureFailure ??= error; FormCaptureFailure = error; return; }
            if (!ResetCurrent(reset)) return;
            var capture = kind < 2 || before.Raw != intended.Raw || FormCaptureFailure is not null;
            // The original New/changed raw setters retired delete presentation before
            // their first borrowed observer. This does not cancel or replace its Task.
            if (kind < 2 || before.Raw != intended.Raw) RetireDelete();
            var notices = ResetNotices(before, intended, kind);
            if (notices.Count != 0)
            {
                var old = reset.Lists;
                var prepared = new WorkspaceLists(kind == 0 ? new() : old.Entries, kind < 2 ? new() : old.Attachments);
                reset.PreparedLists = prepared;
                Listen(prepared.Entries); Listen(prepared.Attachments);
                var index = 0; var changedIndex = 0;
                _resetLists.TryPublish(this, stamp,
                    current => ReferenceEquals(current, old) ? prepared : throw new InvalidOperationException("The original reset list root changed."),
                    notices.Select(notice => notice.Property).ToArray(), () => ResetCurrent(reset), (_, _) => false,
                    property =>
                    {
                        var notice = notices[index++];
                        if (notice.Changing) OnPropertyChanging(property);
                        if (index == notices.Count && AcceptResetInput(reset, complete, capture))
                        {
                            // All borrowed Changing calls have returned. The complete raw,
                            // baseline and owned selection nulls commit before the cell's
                            // list-root handover, with no borrowed call between them.
                            CommitResetState(intended);
                            if (reconciliation is not null)
                            {
                                reconciliation.ContinuationCommitted = true; reconciliation.ContinuedWith = candidate;
                                _requestedCreate = null;
#pragma warning disable MVVMTK0034
                                _selectedSavedCreate = null;
#pragma warning restore MVVMTK0034
                            }
                            reset.Expected = intended; reset.BackingCommitted = true;
                        }
                    },
                    property =>
                    {
                        if (!ResetCurrent(reset)) return;
                        if (changedIndex == 0)
                        {
                            // The whole backing tuple is already committed. One complete
                            // all-properties event lets every binding read the current tuple
                            // before a nonthrowing callback can retire the named-notice tail.
                            OnPropertyChanged(string.Empty);
                            if (!ResetCurrent(reset)) return;
                        }
                        var notice = notices[changedIndex++];
                        foreach (var name in notice.Derived)
                        { if (!ResetCurrent(reset)) return; OnPropertyChanged(name); }
                        if (ResetCurrent(reset)) OnPropertyChanged(property);
                    });
            }
            else if (!AcceptResetInput(reset, complete, capture)) return;
            if (!ResetCurrent(reset)) return;
            if (kind == 2) ResetMessage(reset, AppText.Get(intended.Raw.EditingProjectId is null
                ? "ui.the.unsaved.project.draft.is.cleared"
                : "ui.the.saved.project.is.restored.in.the.editor"));
            else if (kind == 3) ResetMessage(reset, AppText.Get(intended.Raw.EditingEntryId is null
                ? "ui.the.unsaved.entry.draft.is.cleared"
                : "ui.your.saved.entry.is.restored.in.the.editor"));
            else if (kind >= 4) ResetMessage(reset, AppText.Get("ui.local.reconcile.continued"));
        }
        catch (Exception error) { failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
        finally
        {
            foreach (var receiver in receivers) failures.Attempt(() => receiver.CollectionChanged -= changed);
            if (ReferenceEquals(_resetIdentity, identity)) _resetIdentity = null;
            failures.ThrowIfFailed();
        }
    }

    private bool AcceptResetInput(WorkspaceReset reset, LocalWorkspaceRawForm complete, bool capture)
    {
        if (!ResetCurrent(reset)) return false;
        // A clean equal Discard had no generated raw setter effect. Preserve that input
        // identity; explicit New and failed-capture repair still require real acceptance.
        if (!capture) return true;
        try
        {
            reset.Form = FormRecovery.AcceptOwnedInput(complete);
            FormCaptureFailure = null; reset.CaptureFailure = null;
            return true;
        }
        catch (Exception error)
        { FirstFormCaptureFailure ??= error; FormCaptureFailure = error; RetireReset(); return false; }
    }

    private static List<ResetNotice> ResetNotices(ResetState before, ResetState after, int kind)
    {
        var notices = new List<ResetNotice>();
        void Field(bool changed, string property, params string[] derived)
        { if (changed) notices.Add(new(property, true, derived)); }
        Field(!ReferenceEquals(before.Context.CurrentProject, after.Context.CurrentProject), nameof(CurrentProject), nameof(HasCurrentProject));
        Field(!ReferenceEquals(before.Context.ProjectChoice, after.Context.ProjectChoice), nameof(ProjectChoice));
        Field(!ReferenceEquals(before.Context.EntryChoice, after.Context.EntryChoice), nameof(EntryChoice));
        Field(before.Raw.ProjectTitle != after.Raw.ProjectTitle, nameof(ProjectTitle), nameof(HasProjectDraft));
        Field(before.Raw.ProjectDescription != after.Raw.ProjectDescription, nameof(ProjectDescription), nameof(HasProjectDraft));
        Field(before.Raw.EntryTitle != after.Raw.EntryTitle, nameof(EntryTitle), nameof(HasEntryDraft));
        Field(before.Raw.EntryBody != after.Raw.EntryBody, nameof(EntryBody), nameof(HasEntryDraft));
        Field(before.Raw.IsCompleted != after.Raw.IsCompleted, nameof(IsCompleted), nameof(HasEntryDraft));
        Field(before.Raw.EntryKind != after.Raw.EntryKind, nameof(EntryKind), nameof(IsTask), nameof(HasEntryDraft));
        Field(!ReferenceEquals(before.Context.AttachmentChoice, after.Context.AttachmentChoice), nameof(AttachmentChoice));
        if (kind == 0) notices.Add(new(nameof(Entries), true, []));
        if (kind < 2)
        {
            notices.Add(new(nameof(Attachments), true, []));
            notices.Add(new(nameof(HasEntryDraft), false, []));
            notices.Add(new(nameof(CanChooseKind), false, []));
            notices.Add(new(nameof(HasSavedEntry), false, []));
            if (kind == 0) notices.Add(new(nameof(HasProjectDraft), false, []));
        }
        if (kind >= 4)
        {
            foreach (var property in new[] { nameof(HasProjectDraft), nameof(HasEntryDraft), nameof(CanChooseKind),
                nameof(HasSavedEntry), nameof(SavedCreateItems), nameof(SelectedSavedCreate), nameof(HasCreateReconciliation),
                nameof(ReconciliationKnownSaved), nameof(ReconciliationUnknown), nameof(KnownSavedCreateId), nameof(HasFreshSavedCreateCheck) })
                notices.Add(new(property, false, []));
        }
        return notices;
    }

#pragma warning disable MVVMTK0034
    private void CommitResetState(ResetState state)
    {
        var raw = state.Raw; var context = state.Context; var saved = state.Baseline;
        _editingProjectId = raw.EditingProjectId; _editingEntryId = raw.EditingEntryId;
        _projectTitle = raw.ProjectTitle; _projectDescription = raw.ProjectDescription;
        _entryTitle = raw.EntryTitle; _entryBody = raw.EntryBody; _entryKind = raw.EntryKind; _isCompleted = raw.IsCompleted;
        _currentProject = context.CurrentProject; _projectChoice = context.ProjectChoice;
        _entryChoice = context.EntryChoice; _attachmentChoice = context.AttachmentChoice;
        _projectContext = context.ProjectVersion; _entryContext = context.EntryVersion;
        _savedProjectTitle = saved.ProjectTitle; _savedProjectDescription = saved.ProjectDescription;
        _savedEntryTitle = saved.EntryTitle; _savedEntryBody = saved.EntryBody; _savedKind = saved.Kind; _savedCompletion = saved.Completion;
    }
    private void ResetMessage(WorkspaceReset reset, string value)
    {
        if (!ResetCurrent(reset) || Message == value) return;
        OnPropertyChanging(nameof(Message));
        if (!ResetCurrent(reset)) return;
        RetireDelete(); _workspaceFeedbackInput = new(); _message = value; reset.Message = value;
        OnPropertyChanged(nameof(Message));
    }
#pragma warning restore MVVMTK0034
}

// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.UI.Features.Workspace;
using Innvt.Framework.Core.Recovery;
using Aquavelle.UI.Recovery;
using Aquavelle.UI.Localization;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Workspace;

// Actual App commands, complete managed service Tasks and borrowed notification seams.
// These source cases do not enter a production database, provider or file picker.
public sealed class LocalWorkspaceSaveOutcomeTests
{
    private const string Saved = "ui.local.save.completed.view.update.incomplete";
    private const string Unknown = "ui.local.save.outcome.unknown";
    private const string NotStarted = "ui.local.save.not.started";

    [AvaloniaTheory]
    [InlineData(false, false, "argument")] [InlineData(false, true, "argument")]
    [InlineData(true, false, "argument")] [InlineData(true, true, "argument")]
    [InlineData(false, false, "unsupported")] [InlineData(false, true, "unsupported")]
    [InlineData(true, false, "unsupported")] [InlineData(true, true, "unsupported")]
    [InlineData(false, false, "io")] [InlineData(false, true, "io")]
    [InlineData(true, false, "io")] [InlineData(true, true, "io")]
    public async Task AnEnteredServiceFailureCannotBeClassifiedAsNotSavedFromItsExceptionType(
        bool entry, bool synchronous, string kind)
    {
        var h = await Host.OpenAsync(entry); Exception? first = null;
        try
        {
            Exception error = kind switch
            {
                "argument" => new ArgumentException("Synthetic exception after an unknown commit"),
                "unsupported" => new NotSupportedException("Synthetic late failure"),
                _ => new IOException("Synthetic transaction or disposal failure")
            };
            h.Store.SaveError = error; h.Store.SynchronousThrow = synchronous;
            var full = h.Start(); await full;
            var work = h.Work;
            Assert.True(work.ServiceInvocationEntered); Assert.False(work.ReturnObserved);
            Assert.Null(work.ActualReturnedValue); Assert.Equal(1, h.Store.Saves);
            Assert.Same(error, work.FirstFailure); Assert.Same(error, work.Frame.FirstFailure);
            Assert.Equal(work.SubmittedValues, ReadRaw(h.Vm));
            Assert.Equal(work.ExpectedInputStamp.InputVersion, InputStamp(h.Vm).InputVersion);
            Assert.Same(full, work.ActualFullTask); Assert.Same(full, work.Frame.ActualFullTask);
            Assert.Equal(AppText.Get(Unknown), h.Vm.Message); Assert.False(h.Vm.IsBusy);
            Assert.Equal(synchronous, work.OriginalServiceTask is null);
            h.Accept(error);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task AReceivedSavedDtoRemainsSavedWhenLaterPresentationOrRefreshThrows(bool entry, bool refresh)
    {
        var h = await Host.OpenAsync(entry); Exception? first = null;
        var later = new ArgumentException("Synthetic post-save view failure"); var fired = false;
        PropertyChangingEventHandler observer = (_, args) =>
        {
            var target = entry ? nameof(h.Vm.EntryTitle) : nameof(h.Vm.CurrentProject);
            if (refresh || fired || args.PropertyName != target || h.Vm.LastSaveOperation?.ReturnObserved != true) return;
            fired = true; throw later;
        };
        h.Vm.PropertyChanging += observer;
        try
        {
            if (refresh) h.Store.ReadAfterSaveError = later;
            var full = h.Start(); await full; var work = h.Work;
            Assert.True(refresh || fired); Assert.True(work.ServiceInvocationEntered); Assert.True(work.ReturnObserved);
            Assert.Same(h.Store.ReturnedValue, work.ActualReturnedValue);
            Assert.Same(work.ActualReturnedValue, work.Frame.ActualReturnedValue);
            Assert.True(work.OriginalServiceTask!.IsCompletedSuccessfully);
            Assert.Same(later, work.FirstFailure); Assert.Same(later, work.Frame.FirstFailure);
            Assert.Equal(AppText.Get(Saved), h.Vm.Message); Assert.Equal(1, h.Store.Saves);
            Assert.Same(full, work.ActualFullTask); Assert.False(h.Vm.IsBusy); h.Accept(later);
        }
        catch (Exception error) { first = error; }
        finally { h.Vm.PropertyChanging -= observer; await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task AReleaseOnlyFailurePublishesTheKnownSavedOutcomeAndKeepsTheOriginalFailure(bool entry, bool changed)
    {
        var h = await Host.OpenAsync(entry); Exception? first = null;
        var release = new IOException("Synthetic Busy release failure"); var fired = false;
        void Fail()
        {
            if (fired || h.Vm.LastSaveOperation?.ReturnObserved != true) return;
            fired = true; throw release;
        }
        PropertyChangingEventHandler before = (_, args) =>
        { if (!changed && args.PropertyName == nameof(h.Vm.IsBusy) && h.Vm.IsBusy) Fail(); };
        PropertyChangedEventHandler after = (_, args) =>
        { if (changed && args.PropertyName == nameof(h.Vm.IsBusy) && !h.Vm.IsBusy) Fail(); };
        h.Vm.PropertyChanging += before; h.Vm.PropertyChanged += after;
        try
        {
            var full = h.Start(); Assert.Same(release, await h.FailureAsync(full));
            Assert.True(fired); Assert.True(h.Work.ReturnObserved); Assert.True(h.Work.ServiceInvocationEntered);
            Assert.Equal(AppText.Get(Saved), h.Vm.Message); Assert.Same(release, h.Work.FirstFailure);
            Assert.Same(release, h.Work.Frame.FirstFailure); Assert.Single(h.Work.Frame.Failures);
            Assert.Same(h.Store.ReturnedValue, h.Work.ActualReturnedValue);
            Assert.False(h.Vm.IsBusy); Assert.Equal(1, h.Store.Saves);
        }
        catch (Exception error) { first = error; }
        finally { h.Vm.PropertyChanging -= before; h.Vm.PropertyChanged -= after; await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task AnOpeningFailureIsProvablyBeforeServiceInvocation(bool entry, bool changed)
    {
        var h = await Host.OpenAsync(entry); Exception? first = null;
        var opening = new IOException("Synthetic opening observer failure"); var fired = false;
        void Fail() { if (fired) return; fired = true; throw opening; }
        PropertyChangingEventHandler before = (_, args) =>
        { if (!changed && args.PropertyName == nameof(h.Vm.IsBusy) && !h.Vm.IsBusy) Fail(); };
        PropertyChangedEventHandler after = (_, args) =>
        { if (changed && args.PropertyName == nameof(h.Vm.IsBusy) && h.Vm.IsBusy) Fail(); };
        h.Vm.PropertyChanging += before; h.Vm.PropertyChanged += after;
        try
        {
            var full = h.Start(); Assert.Same(opening, await h.FailureAsync(full));
            Assert.True(fired); Assert.False(h.Work.ServiceInvocationEntered); Assert.False(h.Work.ReturnObserved);
            Assert.Null(h.Work.OriginalServiceTask); Assert.Null(h.Work.ActualServiceTask);
            Assert.Equal(AppText.Get(NotStarted), h.Vm.Message); Assert.Equal(0, h.Store.Saves);
            Assert.Same(opening, h.Work.FirstFailure); Assert.False(h.Vm.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { h.Vm.PropertyChanging -= before; h.Vm.PropertyChanged -= after; await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task LaterRawEditsSurviveAnEnteredUnknownOutcome(bool entry)
    {
        var h = await Host.OpenAsync(entry); Exception? first = null;
        try
        {
            h.Store.HoldSave = true;
            var error = new IOException("Synthetic unknown save result"); h.Store.SaveError = error;
            var full = h.Start(); await Wait(h.Store.Started.Task);
            if (entry) h.Vm.EntryTitle = "Newer unsaved entry"; else h.Vm.ProjectTitle = "Newer unsaved project";
            var raw = InputStamp(h.Vm);
            h.Store.Release(); await full;
            Assert.Equal(raw.InputVersion, InputStamp(h.Vm).InputVersion);
            Assert.Equal(entry ? "Newer unsaved entry" : "Newer unsaved project", entry ? h.Vm.EntryTitle : h.Vm.ProjectTitle);
            Assert.True(entry ? h.Vm.HasEntryDraft : h.Vm.HasProjectDraft);
            Assert.Equal(AppText.Get(Unknown), h.Vm.Message); Assert.Same(error, h.Work.FirstFailure);
            Assert.Equal(1, h.Store.Saves); h.Accept(error);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task OutcomeChangingCannotOverwriteNewRawInputOrAnAbaEditorContext(bool entry, bool context)
    {
        var h = await Host.OpenAsync(entry); Exception? first = null;
        var release = new IOException("Synthetic release failure"); var released = false; var entered = false;
        PropertyChangedEventHandler after = (_, args) =>
        {
            if (args.PropertyName != nameof(h.Vm.IsBusy) || h.Vm.IsBusy || released || h.Vm.LastSaveOperation?.ReturnObserved != true) return;
            released = true; throw release;
        };
        PropertyChangingEventHandler before = (_, args) =>
        {
            if (!released || entered || args.PropertyName != nameof(h.Vm.Message)) return;
            entered = true;
            if (context) { var old = h.Vm.CurrentProject; h.Vm.CurrentProject = null; h.Vm.CurrentProject = old; }
            else if (entry) h.Vm.EntryTitle = "Callback newer entry"; else h.Vm.ProjectTitle = "Callback newer project";
            h.Vm.Message = "Newer editor message";
        };
        h.Vm.PropertyChanged += after; h.Vm.PropertyChanging += before;
        try
        {
            Assert.Same(release, await h.FailureAsync(h.Start()));
            Assert.True(entered); Assert.Equal("Newer editor message", h.Vm.Message);
            if (!context) Assert.Equal(entry ? "Callback newer entry" : "Callback newer project", entry ? h.Vm.EntryTitle : h.Vm.ProjectTitle);
            Assert.True(h.Work.ReturnObserved); Assert.Same(h.Store.ReturnedValue, h.Work.ActualReturnedValue);
            Assert.Equal(1, h.Store.Saves); Assert.Same(release, h.Work.FirstFailure);
        }
        catch (Exception error) { first = error; }
        finally { h.Vm.PropertyChanged -= after; h.Vm.PropertyChanging -= before; await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ANewReadOwnerDuringReleaseRetiresTheOldSaveNotice(bool entry)
    {
        var h = await Host.OpenAsync(entry); Exception? first = null;
        var release = new IOException("Synthetic old release observer"); var entered = false; Task? newer = null;
        PropertyChangingEventHandler before = (_, args) =>
        {
            if (args.PropertyName != nameof(h.Vm.IsBusy) || !h.Vm.IsBusy || entered || h.Vm.LastSaveOperation?.ReturnObserved != true) return;
            entered = true; h.Vm.IsBusy = false; h.Vm.Message = "New read owns this editor";
            h.Store.HoldRead = true; newer = h.Vm.RefreshCommand.ExecuteAsync(null); h.Tasks.Add(newer);
            throw release;
        };
        h.Vm.PropertyChanging += before;
        try
        {
            Assert.Same(release, await h.FailureAsync(h.Start())); await Wait(h.Store.ReadStarted.Task);
            Assert.NotNull(newer); Assert.False(newer!.IsCompleted); Assert.True(h.Vm.IsBusy);
            Assert.Equal("New read owns this editor", h.Vm.Message); Assert.True(h.Work.ReturnObserved);
            Assert.Equal(1, h.Store.Saves); h.Store.Release(); await newer;
        }
        catch (Exception error) { first = error; }
        finally { h.Vm.PropertyChanging -= before; await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task OutcomeObserverFailureKeepsTheEarlierCleanupFailureAndTheSavedReceipt(bool entry)
    {
        var h = await Host.OpenAsync(entry); Exception? first = null;
        var release = new IOException("Synthetic original release failure"); var notice = new ArgumentException("Synthetic later outcome listener"); var released = false;
        PropertyChangedEventHandler after = (_, args) =>
        {
            if (args.PropertyName != nameof(h.Vm.IsBusy) || h.Vm.IsBusy || released || h.Vm.LastSaveOperation?.ReturnObserved != true) return;
            released = true; throw release;
        };
        PropertyChangingEventHandler before = (_, args) =>
        { if (released && args.PropertyName == nameof(h.Vm.Message)) throw notice; };
        h.Vm.PropertyChanged += after; h.Vm.PropertyChanging += before;
        try
        {
            var errors = Assert.IsType<AggregateException>(await h.FailureAsync(h.Start()));
            Assert.Collection(errors.InnerExceptions, x => Assert.Same(release, x), x => Assert.Same(notice, x));
            Assert.Same(release, h.Work.FirstFailure); Assert.Same(release, h.Work.Frame.FirstFailure);
            Assert.Collection(h.Work.Frame.Failures, x => Assert.Same(release, x.Error), x => Assert.Same(notice, x.Error));
            Assert.True(h.Work.ReturnObserved); Assert.Same(h.Store.ReturnedValue, h.Work.ActualReturnedValue);
            Assert.False(h.Vm.IsBusy); Assert.Equal(1, h.Store.Saves);
        }
        catch (Exception error) { first = error; }
        finally { h.Vm.PropertyChanged -= after; h.Vm.PropertyChanging -= before; await h.FinishAsync(first); }
    }

    private static FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp InputStamp(LocalWorkspaceViewModel vm)
    {
        Assert.True(vm.FormRecovery.TryGetOwnedInputStamp(out var stamp)); return stamp!;
    }
    private static LocalWorkspaceViewModel.LocalWorkspaceSaveValues ReadRaw(LocalWorkspaceViewModel vm)
    {
        var reader = new object(); var recovery = vm.FormRecovery;
        Assert.True(recovery.TryBorrowCurrentSnapshot(vm, reader, out var borrow));
        LocalWorkspaceViewModel.LocalWorkspaceSaveValues values;
        try
        {
            var input = borrow!.Snapshot.ImmutablePayload.ImmutableRawInput;
            values = new(input.CurrentProjectId, input.EditingProjectId, input.EditingEntryId,
                input.ProjectTitle, input.ProjectDescription, input.EntryTitle, input.EntryBody, input.EntryKind, input.IsCompleted);
        }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, vm, reader)); return values;
    }
    private static Task Wait(Task task) => task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    private sealed class Host(bool entry, Store store, LocalWorkspaceViewModel vm)
    {
        internal Store Store { get; } = store;
        internal LocalWorkspaceViewModel Vm { get; } = vm;
        internal List<Task> Tasks { get; } = [];
        private readonly HashSet<Exception> _accepted = new(ReferenceEqualityComparer.Instance);
        internal LocalWorkspaceViewModel.LocalSaveOperation Work => Vm.LastSaveOperation!;
        internal static async Task<Host> OpenAsync(bool entry)
        {
            var store = new Store(); var vm = new LocalWorkspaceViewModel(store, new NoFiles());
            try
            {
                await vm.RefreshCommand.ExecuteAsync(null); vm.ProjectChoice = store.Project;
                await vm.OpenProjectCommand.ExecuteAsync(null);
                if (entry) { vm.EntryChoice = store.Entry; await vm.EditEntryCommand.ExecuteAsync(null); }
                if (entry) vm.EntryTitle = "  Submitted entry  "; else vm.ProjectTitle = "  Submitted project  ";
                return new(entry, store, vm);
            }
            catch { vm.Dispose(); throw; }
        }
        internal Task Start()
        {
            var full = entry ? Vm.SaveEntryCommand.ExecuteAsync(null) : Vm.SaveProjectCommand.ExecuteAsync(null);
            Tasks.Add(full); return full;
        }
        internal void Accept(Exception error)
        {
            _accepted.Add(error);
            if (error is AggregateException all) foreach (var inner in all.InnerExceptions) Accept(inner);
        }
        internal async Task<Exception> FailureAsync(Task actual)
        {
            try { await actual; }
            catch (Exception error) { Accept(error); return error; }
            throw new InvalidOperationException("The synthetic operation unexpectedly returned without its expected failure.");
        }
        internal async Task FinishAsync(Exception? first)
        {
            var failures = new PresentationCleanup(first); Store.Release();
            var tasks = new List<Task>(Tasks);
            foreach (var actual in new[] { Vm.LastSaveOperation?.ActualFullTask, Vm.LastSaveOperation?.ActualServiceTask,
                Vm.LastSaveOperation?.OriginalServiceTask, Vm.RefreshCommand.ExecutionTask })
                if (actual is not null && !tasks.Any(x => ReferenceEquals(x, actual))) tasks.Add(actual);
            foreach (var actual in tasks)
            {
                try { await actual; }
                catch (Exception error)
                { if (!_accepted.Contains(error)) failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
            }
            failures.Attempt(Vm.Dispose); failures.ThrowIfFailed();
        }
    }

    private sealed class Store : ILocalWorkspaceService
    {
        internal LocalProjectDto Project { get; } = new(Guid.NewGuid(), "Original project", "Original description", DateTime.UtcNow, DateTime.UtcNow);
        internal WorkspaceEntryDto Entry { get; }
        internal Store() => Entry = new(Guid.NewGuid(), Project.Id, WorkspaceEntryKind.Task, "Original entry", "Original body", false, DateTime.UtcNow, DateTime.UtcNow);
        internal bool HoldSave { get; set; }
        internal bool HoldRead { get; set; }
        internal bool SynchronousThrow { get; set; }
        internal Exception? SaveError { get; set; }
        internal Exception? ReadAfterSaveError { get; set; }
        internal int Saves { get; private set; }
        internal object? ReturnedValue { get; private set; }
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<LocalProjectDto> _project = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<WorkspaceEntryDto> _entry = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<IReadOnlyList<LocalProjectDto>> _read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default)
        {
            Saves++; ReturnedValue = Project with { Title = title.Trim(), Description = description.Trim() }; Started.TrySetResult();
            if (SynchronousThrow && SaveError is { } synchronous) ExceptionDispatchInfo.Capture(synchronous).Throw();
            if (HoldSave) return _project.Task;
            return SaveError is { } error ? Task.FromException<LocalProjectDto>(error) : Task.FromResult((LocalProjectDto)ReturnedValue!);
        }
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool completed, CancellationToken ct = default)
        {
            Saves++; ReturnedValue = Entry with { Title = title.Trim(), Body = body.Trim(), Kind = kind, IsCompleted = completed }; Started.TrySetResult();
            if (SynchronousThrow && SaveError is { } synchronous) ExceptionDispatchInfo.Capture(synchronous).Throw();
            if (HoldSave) return _entry.Task;
            return SaveError is { } error ? Task.FromException<WorkspaceEntryDto>(error) : Task.FromResult((WorkspaceEntryDto)ReturnedValue!);
        }
        internal void Release()
        {
            if (HoldSave && ReturnedValue is LocalProjectDto project)
            {
                if (SaveError is { } error) _project.TrySetException(error); else _project.TrySetResult(project);
            }
            if (HoldSave && ReturnedValue is WorkspaceEntryDto entry)
            {
                if (SaveError is { } error) _entry.TrySetException(error); else _entry.TrySetResult(entry);
            }
            _read.TrySetResult([Project]);
        }
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default)
        { if (HoldRead) { ReadStarted.TrySetResult(); return _read.Task; } return Task.FromResult<IReadOnlyList<LocalProjectDto>>([Project]); }
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid id, CancellationToken ct = default) =>
            Saves > 0 && ReadAfterSaveError is { } error ? Task.FromException<IReadOnlyList<WorkspaceEntryDto>>(error) : Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>([Entry]);
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid id, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalAttachmentDto>>([]);
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid id, string fileName, string contentType, Stream source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid id, Stream destination, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
    }
    private sealed class NoFiles : ILocalAttachmentFiles
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string name, Stream content, CancellationToken ct = default) => throw new NotSupportedException();
    }
}

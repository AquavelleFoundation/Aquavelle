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
using Avalonia.Headless.XUnit;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Workspace;

// Actual public commands, original managed service Tasks and real notification callbacks.
// No production database, provider, file picker, keychain or device activation.
public sealed class LocalWorkspaceBusyOwnershipTests
{
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task CurrentOrdinaryOrSaveOwnsBusyUntilItsOriginalServiceReturnsAndEqualWritesAreNoOps(bool save)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Hold(save); var actual = h.Start(save); await Wait(h.Entered(save));
            Assert.True(h.Vm.IsBusy); Assert.False(actual.IsCompleted); var input = InputStamp(h.Vm);
            var original = h.Original(save); Assert.NotNull(original); Assert.False(original!.IsCompleted);
            var notices = 0;
            PropertyChangingEventHandler changing = (_, args) => { if (args.PropertyName == nameof(h.Vm.IsBusy)) notices++; };
            PropertyChangedEventHandler changed = (_, args) => { if (args.PropertyName == nameof(h.Vm.IsBusy)) notices++; };
            h.Vm.PropertyChanging += changing; h.Vm.PropertyChanged += changed;
            try { h.Vm.IsBusy = true; Assert.Equal(0, notices); }
            finally { h.Vm.PropertyChanging -= changing; h.Vm.PropertyChanged -= changed; }
            var work = h.Vm.LastSaveOperation;
            var refused = save ? h.Vm.RefreshCommand.ExecuteAsync(null) : h.Vm.SaveProjectCommand.ExecuteAsync(null);
            h.Tasks.Add(refused); await refused;
            Assert.True(h.Vm.IsBusy); Assert.Same(input, InputStamp(h.Vm)); Assert.Same(work, h.Vm.LastSaveOperation);
            Assert.Equal(save ? 0 : 1, h.Store.Reads); Assert.Equal(save ? 1 : 0, h.Store.Saves);
            h.Store.ReleaseAll(); await actual;
            Assert.False(h.Vm.IsBusy); Assert.True(original.IsCompletedSuccessfully); Assert.True(actual.IsCompletedSuccessfully);
            if (save)
            {
                Assert.NotNull(work); Assert.Same(actual, work!.ActualFullTask); Assert.Same(original, work.OriginalServiceTask);
                Assert.True(work.ReturnObserved); Assert.True(work.Frame.OriginalReturnObserved);
                Assert.Same(h.Store.LastSaved, work.ActualReturnedValue); Assert.False(h.Vm.HasProjectDraft);
            }
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(true)] [InlineData(false)]
    public async Task OrdinaryOpeningChangingOrChangedFailureNeverEntersTheServiceAndReleasesItsOwnReceipt(bool changing)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            var original = new InvalidOperationException("original ordinary opening observer"); var fired = false;
            h.WatchBusy(changing, () =>
            { if (fired || h.Vm.IsBusy == changing) return; fired = true; throw original; });
            var actual = h.Vm.RefreshCommand.ExecuteAsync(null); h.Tasks.Add(actual);
            Assert.Same(original, await h.FailureAsync(actual)); Assert.True(fired);
            Assert.False(h.Vm.IsBusy); Assert.Equal(0, h.Store.Reads); Assert.Equal(0, h.Store.Saves); Assert.Equal(0, h.Store.Deletes);
            var next = h.Vm.RefreshCommand.ExecuteAsync(null); h.Tasks.Add(next); await next;
            Assert.Equal(1, h.Store.Reads); Assert.False(h.Vm.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ReleaseChangingFailureStillCommitsFalseAndCannotRelabelAnAlreadyReturnedSave(bool save)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Hold(save); var actual = h.Start(save); await Wait(h.Entered(save));
            var originalTask = h.Original(save); var release = new InvalidOperationException("original false Changing observer"); var fired = false;
            h.WatchBusy(true, () => { if (fired || !h.Vm.IsBusy) return; fired = true; throw release; });
            h.Store.ReleaseAll(); Assert.Same(release, await h.FailureAsync(actual));
            Assert.True(fired); Assert.False(h.Vm.IsBusy); Assert.True(originalTask!.IsCompletedSuccessfully);
            if (save)
            {
                var work = Assert.IsType<LocalWorkspaceViewModel.LocalSaveOperation>(h.Vm.LastSaveOperation);
                Assert.True(work.ReturnObserved); Assert.True(work.Frame.OriginalReturnObserved);
                Assert.Same(h.Store.LastSaved, work.Frame.ActualReturnedValue); Assert.Same(release, work.FirstFailure);
                Assert.Same(release, work.Frame.FirstFailure); Assert.Null(work.OpeningCleanupFailure);
                Assert.Same(originalTask, work.OriginalServiceTask);
            }
            var before = h.Store.Reads; var next = h.Vm.RefreshCommand.ExecuteAsync(null); h.Tasks.Add(next); await next;
            Assert.Equal(before + 1, h.Store.Reads); Assert.False(h.Vm.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task UnequalBusyABAAndNewActualOwnerDuringOpeningOrReleaseCannotBeClearedByTheOldSave(bool releasing)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Store.HoldRead = true; h.Store.HoldSave = true; Task? newer = null; var fired = false;
            void Replace()
            {
                if (fired || h.Vm.IsBusy != releasing) return; fired = true;
                if (!releasing) h.Vm.IsBusy = true;
                h.Vm.IsBusy = false; // Genuine unequal generated writes retire A, even when the Boolean returns to its old value.
                newer = h.Vm.RefreshCommand.ExecuteAsync(null); h.Tasks.Add(newer);
            }
            if (!releasing) h.WatchBusy(true, Replace);
            var older = h.Start(true); var work = Assert.IsType<LocalWorkspaceViewModel.LocalSaveOperation>(h.Vm.LastSaveOperation);
            if (releasing)
            { await Wait(h.Store.SaveEntered.Task); h.WatchBusy(true, Replace); h.Store.ReleaseSave(); }
            await older; Assert.True(fired); Assert.NotNull(newer); await Wait(h.Store.ReadEntered.Task);
            Assert.Same(older, work.ActualFullTask); Assert.True(h.Vm.IsBusy); Assert.False(newer!.IsCompleted);
            Assert.Equal(releasing ? 1 : 0, h.Store.Saves); Assert.Equal(1, h.Store.Reads);
            Assert.Equal(releasing, work.ReturnObserved);
            if (!releasing) { Assert.Null(work.OriginalServiceTask); Assert.Null(work.ActualServiceTask); }
            h.Store.ReleaseRead(); await newer; Assert.False(h.Vm.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task OriginalOrdinaryReservationAndActualPreBusyDeleteCannotAdmitEachOther(bool ordinaryFirst)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Vm.RequestDeleteEntryCommand.Execute(null);
            if (ordinaryFirst)
            {
                h.Store.HoldRead = true; Task? refused = null; var fired = false;
                h.WatchBusy(true, () =>
                {
                    if (fired || h.Vm.IsBusy) return; fired = true;
                    var input = InputStamp(h.Vm);
                    h.Vm.IsBusy = false; // Equal before the backing commit must retain the real ordinary reservation.
                    var refusedOrdinary = h.Vm.RefreshCommand.ExecuteAsync(null); h.Tasks.Add(refusedOrdinary);
                    var refusedSave = h.Vm.SaveProjectCommand.ExecuteAsync(null); h.Tasks.Add(refusedSave);
                    Assert.Null(h.Vm.LastSaveOperation); Assert.Same(input, InputStamp(h.Vm));
                    refused = h.Vm.ConfirmDeleteEntryCommand.ExecuteAsync(null); h.Tasks.Add(refused);
                    Assert.Null(h.Vm.LastDeleteOperation);
                });
                var original = h.Start(false); await Wait(h.Store.ReadEntered.Task); Assert.True(fired); await refused!;
                Assert.Equal(0, h.Store.Deletes); Assert.True(h.Vm.IsBusy);
                h.Store.ReleaseRead(); await original; Assert.False(h.Vm.IsBusy);
            }
            else
            {
                h.Store.HoldDelete = true;
                var original = h.Vm.ConfirmDeleteEntryCommand.ExecuteAsync(null); h.Tasks.Add(original);
                var work = Assert.IsType<LocalWorkspaceViewModel.LocalDeleteOperation>(h.Vm.LastDeleteOperation); h.Deletes.Add(work);
                Assert.False(h.Vm.IsBusy); Assert.False(work.ServiceEntered); Assert.NotNull(work.ActualFullTask);
                var refused = h.Vm.RefreshCommand.ExecuteAsync(null); h.Tasks.Add(refused); await refused;
                Assert.Equal(0, h.Store.Reads); Assert.Same(original, work.ActualFullTask); Assert.Same(original, work.AdmissionTask);
                await Wait(h.Store.DeleteEntered.Task); Assert.True(h.Vm.IsBusy); Assert.Equal(1, h.Store.Deletes);
                h.Store.ReleaseDelete(); await original; Assert.True(work.ReturnObserved); Assert.False(h.Vm.IsBusy);
            }
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaFact]
    public async Task ActualOrdinaryAdmissionDuringResetChangingRetiresTheOlderResetEvenAfterBusyReturnsToFalse()
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Vm.ProjectTitle = "Reset draft A"; var input = InputStamp(h.Vm);
            h.Store.HoldRead = true; var fired = false; Task? actual = null;
            PropertyChangingEventHandler start = (_, args) =>
            {
                if (fired || args.PropertyName != nameof(h.Vm.ProjectTitle)) return; fired = true;
                actual = h.Vm.RefreshCommand.ExecuteAsync(null); h.Tasks.Add(actual);
                Assert.True(h.Vm.IsBusy); h.Vm.IsBusy = false;
            };
            h.Vm.PropertyChanging += start; h.Detach.Add(() => h.Vm.PropertyChanging -= start);
            h.Vm.DiscardProjectCommand.Execute(null);
            Assert.True(fired); Assert.False(h.Vm.IsBusy); Assert.Same(input, InputStamp(h.Vm));
            Assert.Equal("Reset draft A", h.Vm.ProjectTitle);
            await Wait(h.Store.ReadEntered.Task); Assert.False(actual!.IsCompleted);
            h.Store.ReleaseRead(); await actual; Assert.Equal("Reset draft A", h.Vm.ProjectTitle); Assert.False(h.Vm.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task StopRetainsTheOriginalPendingTaskAndReleasesItsOwnBusyAfterTheProducerReturns(bool save)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Hold(save); var actual = h.Start(save); await Wait(h.Entered(save));
            var original = h.Original(save); var work = h.Vm.LastSaveOperation;
            var failures = new PresentationCleanup(); var stop = h.Vm.BeginStop(failures); h.Tasks.Add(stop); failures.ThrowIfFailed();
            Assert.False(actual.IsCompleted); Assert.False(stop.IsCompleted); Assert.False(original!.IsCompleted);
            h.Store.ReleaseAll(); await actual; await stop;
            Assert.False(h.Vm.IsBusy); Assert.True(original.IsCompletedSuccessfully);
            if (save)
            { Assert.NotNull(work); Assert.True(work!.ReturnObserved); Assert.True(work.Frame.OriginalReturnObserved); Assert.Same(original, work.OriginalServiceTask); }
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaFact]
    public async Task UnknownOriginalSaveFailureStaysUnknownWhenTheLaterBusyReleaseAlsoFails()
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            var original = new InvalidOperationException("original service did not return a DTO");
            var release = new InvalidOperationException("later Busy release observer");
            h.Store.SaveError = original; h.Store.HoldSave = true;
            var actual = h.Start(true); await Wait(h.Store.SaveEntered.Task); var fired = false;
            h.WatchBusy(true, () => { if (fired || !h.Vm.IsBusy) return; fired = true; throw release; });
            var work = Assert.IsType<LocalWorkspaceViewModel.LocalSaveOperation>(h.Vm.LastSaveOperation);
            h.Store.ReleaseSave(); Assert.Same(release, await h.FailureAsync(actual));
            Assert.Same(original, await h.FailureAsync(work.OriginalServiceTask!));
            Assert.False(h.Vm.IsBusy); Assert.False(work.ReturnObserved); Assert.Null(work.ActualReturnedValue);
            Assert.False(work.Frame.OriginalReturnObserved); Assert.Null(work.Frame.ActualReturnedValue);
            Assert.Same(original, work.FirstFailure); Assert.Same(original, work.Frame.FirstFailure);
            Assert.Same(work.OriginalServiceTask, work.FirstFailureReceiver); Assert.Same(work.OriginalServiceTask, work.Frame.FirstFailureReceiver);
            Assert.Equal(2, work.Frame.Failures.Count); Assert.Null(work.OpeningCleanupFailure); Assert.Equal(1, h.Store.Saves);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    private static FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp InputStamp(LocalWorkspaceViewModel vm)
    {
        Assert.True(vm.FormRecovery.TryGetOwnedInputStamp(out var stamp)); return stamp!;
    }
    private static Task Wait(Task task) => task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

    private sealed class Host
    {
        internal Store Store { get; } = new();
        internal LocalWorkspaceViewModel Vm { get; }
        internal List<Task?> Tasks { get; } = [];
        internal List<Action> Detach { get; } = [];
        internal List<LocalWorkspaceViewModel.LocalSaveOperation> Saves { get; } = [];
        internal List<LocalWorkspaceViewModel.LocalDeleteOperation> Deletes { get; } = [];
        private readonly HashSet<Exception> _observed = new(ReferenceEqualityComparer.Instance);
        private Host() => Vm = new(Store, new NoFiles());
        internal static async Task<Host> OpenAsync()
        {
            var h = new Host();
            try
            {
                var read = h.Vm.RefreshCommand.ExecuteAsync(null); h.Tasks.Add(read); await read;
                h.Vm.ProjectChoice = h.Store.Project;
                var open = h.Vm.OpenProjectCommand.ExecuteAsync(null); h.Tasks.Add(open); await open;
                h.Vm.EntryChoice = h.Store.Entry;
                var edit = h.Vm.EditEntryCommand.ExecuteAsync(null); h.Tasks.Add(edit); await edit;
                Assert.False(h.Vm.IsBusy); Assert.False(h.Vm.HasProjectDraft); Assert.False(h.Vm.HasEntryDraft);
                h.Store.ResetGatesAndCounts(); return h;
            }
            catch (Exception first) { await h.FinishAsync(first); throw; }
        }
        internal void Hold(bool save) { if (save) Store.HoldSave = true; else Store.HoldRead = true; }
        internal Task Entered(bool save) => save ? Store.SaveEntered.Task : Store.ReadEntered.Task;
        internal Task? Original(bool save) => save ? Store.LastSaveTask : Store.LastReadTask;
        internal Task Start(bool save)
        {
            if (save) Vm.ProjectTitle = "Submitted synthetic save";
            var actual = save ? Vm.SaveProjectCommand.ExecuteAsync(null) : Vm.RefreshCommand.ExecuteAsync(null);
            Tasks.Add(actual); Retain(); return actual;
        }
        internal void WatchBusy(bool changing, Action action)
        {
            if (changing)
            {
                PropertyChangingEventHandler listener = (_, args) => { if (args.PropertyName == nameof(Vm.IsBusy)) action(); };
                Vm.PropertyChanging += listener; Detach.Add(() => Vm.PropertyChanging -= listener);
            }
            else
            {
                PropertyChangedEventHandler listener = (_, args) => { if (args.PropertyName == nameof(Vm.IsBusy)) action(); };
                Vm.PropertyChanged += listener; Detach.Add(() => Vm.PropertyChanged -= listener);
            }
        }
        internal async Task<Exception> FailureAsync(Task actual)
        {
            var error = await Record.ExceptionAsync(() => actual); Assert.NotNull(error); _observed.Add(error!); return error!;
        }
        private void Retain()
        {
            if (Vm.LastSaveOperation is { } save && !Saves.Contains(save)) Saves.Add(save);
            if (Vm.LastDeleteOperation is { } delete && !Deletes.Contains(delete)) Deletes.Add(delete);
            Tasks.AddRange([Vm.RefreshCommand.ExecutionTask, Vm.OpenProjectCommand.ExecutionTask, Vm.EditEntryCommand.ExecutionTask,
                Vm.SaveProjectCommand.ExecutionTask, Vm.SaveEntryCommand.ExecutionTask, Vm.ConfirmDeleteEntryCommand.ExecutionTask]);
        }
        internal async Task FinishAsync(Exception? first)
        {
            Retain(); var selected = Vm.SelectedInputWork;
            var cleanup = new PresentationCleanup(first); var seen = new HashSet<Exception>(_observed, ReferenceEqualityComparer.Instance);
            if (first is not null) seen.Add(first); var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            cleanup.Attempt(Store.ReleaseAll); // Release every independent gate BEFORE the original full/worker/service joins.
            Task? stop = null; cleanup.Attempt(() => stop = Vm.BeginStop(cleanup)); Tasks.Add(stop);
            async Task Join(Task? task)
            {
                if (task is null || !joined.Add(task)) return;
                try { await task; }
                catch (Exception error) { if (seen.Add(error)) cleanup.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
            }
            foreach (var task in Tasks) await Join(task);
            foreach (var work in Saves) { await Join(work.ActualFullTask); await Join(work.ActualServiceTask); await Join(work.OriginalServiceTask); }
            foreach (var work in Deletes) { await Join(work.ActualFullTask); await Join(work.AdmissionTask); await Join(work.WorkerTask); await Join(work.UnderlyingServiceTask); }
            await Join(Store.LastReadTask); await Join(Store.LastSaveTask); await Join(Store.LastDeleteTask);
            await Join(selected?.UseTask); await Join(selected?.PickerTask); await Join(selected?.BodyTask); await Join(selected?.RequestTask);
            foreach (var detach in Detach) cleanup.Attempt(detach);
            cleanup.Attempt(Vm.Dispose); cleanup.ThrowIfFailed();
        }
    }

    private sealed class Store : ILocalWorkspaceService
    {
        private readonly object _gate = new();
        internal LocalProjectDto Project { get; } = new(Guid.NewGuid(), "Project A", "Details A", DateTime.UnixEpoch, DateTime.UnixEpoch);
        internal WorkspaceEntryDto Entry { get; }
        internal bool HoldRead { get; set; }
        internal bool HoldSave { get; set; }
        internal bool HoldDelete { get; set; }
        internal int Reads { get; private set; }
        internal int Saves { get; private set; }
        internal int Deletes { get; private set; }
        internal Exception? SaveError { get; set; }
        internal LocalProjectDto? LastSaved { get; private set; }
        internal Task? LastReadTask { get; private set; }
        internal Task? LastSaveTask { get; private set; }
        internal Task? LastDeleteTask { get; private set; }
        internal TaskCompletionSource ReadEntered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource SaveEntered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource DeleteEntered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<IReadOnlyList<LocalProjectDto>> _read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<LocalProjectDto> _save = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource _delete = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _readReleased, _saveReleased, _deleteReleased;
        internal Store() => Entry = new(Guid.NewGuid(), Project.Id, WorkspaceEntryKind.Task, "Entry A", "Body A", false, DateTime.UnixEpoch, DateTime.UnixEpoch);
        internal void ResetGatesAndCounts()
        {
            lock (_gate)
            {
                Reads = Saves = Deletes = 0; LastReadTask = LastSaveTask = LastDeleteTask = null;
                ReadEntered = new(TaskCreationOptions.RunContinuationsAsynchronously); SaveEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                DeleteEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _read = new(TaskCreationOptions.RunContinuationsAsynchronously); _save = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _delete = new(TaskCreationOptions.RunContinuationsAsynchronously); _readReleased = _saveReleased = _deleteReleased = false;
            }
        }
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default)
        {
            lock (_gate)
            {
                Reads++; var actual = HoldRead && !_readReleased ? _read.Task : Task.FromResult<IReadOnlyList<LocalProjectDto>>([Project]);
                LastReadTask = actual; ReadEntered.TrySetResult(); return actual;
            }
        }
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default)
        {
            lock (_gate)
            {
                Saves++; var saved = Project with { Title = title.Trim(), Description = description.Trim() }; LastSaved = saved;
                var actual = HoldSave && !_saveReleased ? _save.Task : SaveError is { } error
                    ? Task.FromException<LocalProjectDto>(error) : Task.FromResult(saved);
                LastSaveTask = actual; SaveEntered.TrySetResult(); return actual;
            }
        }
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default)
        {
            lock (_gate)
            { Deletes++; var actual = HoldDelete && !_deleteReleased ? _delete.Task : Task.CompletedTask; LastDeleteTask = actual; DeleteEntered.TrySetResult(); return actual; }
        }
        internal void ReleaseRead() { lock (_gate) { _readReleased = true; _read.TrySetResult([Project]); } }
        internal void ReleaseSave()
        {
            lock (_gate)
            {
                _saveReleased = true;
                if (SaveError is { } error && ReferenceEquals(LastSaveTask, _save.Task)) _save.TrySetException(error);
                else _save.TrySetResult(LastSaved ?? Project);
            }
        }
        internal void ReleaseDelete() { lock (_gate) { _deleteReleased = true; _delete.TrySetResult(); } }
        internal void ReleaseAll() { ReleaseRead(); ReleaseSave(); ReleaseDelete(); }
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>(projectId == Project.Id ? [Entry] : []);
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalAttachmentDto>>([]);
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool completed, CancellationToken ct = default) =>
            throw new NotSupportedException("Only the public project save is selected by this Busy fixture.");
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException("No project delete in this fixture.");
        public Task DeleteAttachmentAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException("No attachment delete in this fixture.");
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid id, string name, string type, Stream stream, CancellationToken ct = default) => throw new NotSupportedException("No attachment import.");
        public Task CopyAttachmentAsync(Guid id, Stream stream, CancellationToken ct = default) => throw new NotSupportedException("No attachment export.");
    }
    private sealed class NoFiles : ILocalAttachmentFiles
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => throw new NotSupportedException("No picker in this fixture.");
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string name, Stream stream, CancellationToken ct = default) => throw new NotSupportedException("No export in this fixture.");
    }
}

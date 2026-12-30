// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts;
using Aquavelle.Assistant.Core;
using Aquavelle.Domain.Enums;
using Aquavelle.Presentation.Assistant;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Presentation.Shell;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Platform;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Layout;

namespace Aquavelle.UI.Tests.Presentation;

// Actual product factory and stock controls; only synthetic memory archive/files are supplied.
public sealed class WorkspaceRecoveryCommandPublicationTests
{
    [AvaloniaTheory]
    [InlineData(390)] [InlineData(1100)]
    public async Task FiveCurrentTargetsUseStockPolicyAndOldRecoveryAbaCannotClearNewInput(double width)
    {
        var h = Host.Open(width); Exception? first = null;
        try
        {
            var view = h.View;
            foreach (var name in Names)
            {
                Assert.IsType<PresentationCommandSlot>(Find<Button>(view, name).Command);
                Assert.Null(Find<Button>(view, name).CommandParameter);
            }
            Assert.NotSame(Find<Button>(view, "ClearRecoveryAction").Command,
                Find<Button>(view, "CancelRestoreAction").Command);
            var button = Find<Button>(view, "ClearRecoveryAction");
            var old = Assert.IsType<PresentationCommandSlot>(button.Command);
            h.Vm.Password = "synthetic recovery input";
            Assert.True(button.IsEffectivelyEnabled); Assert.True(old.CanExecute(null));
            Assert.False(old.CanExecute(new object())); old.Execute(new object());
            Assert.Equal("synthetic recovery input", h.Vm.Password);
            button.IsEnabled = false; h.LayoutBoundary();
            Assert.False(button.IsEffectivelyEnabled); Assert.False(old.CanExecute(null)); old.Execute(null);
            Assert.Equal("synthetic recovery input", h.Vm.Password);
            button.IsEnabled = true; h.LayoutBoundary();
            Assert.Same(old, button.Command); Assert.True(button.IsEffectivelyEnabled);
            new ButtonAutomationPeer(button).Invoke(); Settle(h.Window); Assert.Empty(h.Vm.Password);
            h.Model.SelectedModule = h.Model.Modules[1]; Settle(h.Window);
            h.Model.SelectedModule = h.Model.Modules[0]; Settle(h.Window);
            h.Vm.Password = "later synthetic input";
            Assert.NotSame(view, h.View); Assert.Same(h.Vm, h.View.DataContext);
            Assert.False(old.CanExecute(null)); old.Execute(null);
            Assert.Equal("later synthetic input", h.Vm.Password);
            var current = Find<Button>(h.View, "ClearRecoveryAction");
            Assert.True(current.IsEffectivelyEnabled); new ButtonAutomationPeer(current).Invoke();
            Assert.Empty(h.Vm.Password); Assert.Equal(0, h.Operations.Previews);
            Assert.Equal(0, h.Operations.Exports); Assert.Equal(0, h.Operations.Restores);
        }
        catch (Exception error) { first = error; }
        await Finish(h, first);
    }

    [AvaloniaFact]
    public async Task RetiringRecoveryUiRetainsOriginalPreviewAndSelectedInputTasksThroughClose()
    {
        var h = Host.Open(1100); Exception? first = null; Task? original = null;
        SelectedStorageInputUse? work = null;
        try
        {
            h.Vm.Password = "synthetic archive password";
            var button = Find<Button>(h.View, "PreviewAction");
            var old = Assert.IsType<PresentationCommandSlot>(button.Command);
            Assert.True(button.IsEffectivelyEnabled); new ButtonAutomationPeer(button).Invoke();
            original = Assert.IsAssignableFrom<Task>(h.Vm.PreviewCommand.ExecutionTask);
            await h.Operations.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            work = Assert.IsType<SelectedStorageInputUse>(h.Vm.SelectedInputWork);
            Assert.False(original.IsCompleted); Assert.False(work.RequestTask!.IsCompleted);
            h.Model.SelectedModule = h.Model.Modules[1]; Settle(h.Window);
            Assert.False(old.CanExecute(null)); old.Execute(null);
            Assert.Equal(1, h.Operations.Previews); Assert.False(original.IsCompleted);
            h.Operations.Release(); await original;
            Assert.Same(original, h.Vm.PreviewCommand.ExecutionTask);
            Assert.Same(h.Operations.OriginalPreviewTask, work.UnderlyingServiceTask);
            Assert.Same(h.Operations.Preview, work.ActualReturnedValue);
            Assert.Same(h.Operations.Input, work.SelectedReceiver);
            Assert.True(work.CloseAttempted); Assert.True(work.CloseReturned);
            Assert.True(work.UseTask!.IsCompletedSuccessfully); Assert.True(work.RequestTask!.IsCompletedSuccessfully);
            Assert.Null(work.FirstFailure); Assert.Null(work.OutcomeFailure);
            Assert.True(h.Vm.HasPreview); Assert.False(h.Vm.IsBusy); Assert.Empty(h.Vm.Password);
            Assert.Equal(1, h.Operations.Previews); Assert.Equal(0, h.Operations.Restores);
        }
        catch (Exception error) { first = error; }
        await Finish(h, first, original, work);
    }

    // R1064: actual maintained stock shell/module/owned target path; no connection or password is supplied. UNRUN.
    [AvaloniaTheory]
    [InlineData(390)] [InlineData(1100)]
    public async Task LocalSnapshotInspectionUsesActualOwnedTargetsAndOldSlotCannotRepeatAfterViewABA(double width)
    {
        var h = Host.Open(width); Exception? first = null; Task? original = null;
        try
        {
            var view = h.View; var button = Find<Button>(view, "InspectProjectSnapshotAction");
            var old = Assert.IsType<PresentationCommandSlot>(button.Command);
            Assert.IsType<PresentationCommandSlot>(Find<Button>(view, "ClearSnapshotInspectionAction").Command);
            foreach (var name in Names) Assert.IsType<PresentationCommandSlot>(Find<Button>(view, name).Command);
            Assert.Empty(h.Vm.Password); Assert.True(button.IsEffectivelyEnabled);
            new ButtonAutomationPeer(button).Invoke();
            original = Assert.IsAssignableFrom<Task>(h.Vm.InspectProjectSnapshotCommand.ExecutionTask); await original;
            Assert.True(h.Vm.HasSnapshotInspection); Assert.Equal(1, h.Vm.SnapshotInspection!.TaskCount);
            Assert.Empty(h.Vm.Password); Assert.False(h.Vm.HasPreview); Assert.Equal(1, h.Operations.SnapshotPicks);
            Assert.Equal(0, h.Operations.Previews); Assert.Equal(0, h.Operations.Exports); Assert.Equal(0, h.Operations.Restores);
            Assert.False(h.Operations.SnapshotInput.CanRead);
            h.Model.SelectedModule = h.Model.Modules[1]; Settle(h.Window);
            h.Model.SelectedModule = h.Model.Modules[0]; Settle(h.Window);
            Assert.False(old.CanExecute(null)); old.Execute(null); Assert.Equal(1, h.Operations.SnapshotPicks);
            var current = Find<Button>(h.View, "ClearSnapshotInspectionAction");
            new ButtonAutomationPeer(current).Invoke(); Assert.False(h.Vm.HasSnapshotInspection);
        }
        catch (Exception error) { first = error; }
        await Finish(h, first, original);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task MountedInvalidFileAndCloseOutcomeAreObservedWithoutAsyncVoidUiRethrow(bool closeFails)
    {
        var h = Host.Open(390); Exception? first = null; Exception? expected = null; Exception? expectedBody = null; Task? original = null;
        var closeFailure = new IOException("synthetic selected close");
        try
        {
            h.Operations.SnapshotInput = closeFails ? new SnapshotCloseFailure(closeFailure)
                : new MemoryStream("AQVBACK1"u8.ToArray(), writable: false);
            var button = Find<Button>(h.View, "InspectProjectSnapshotAction");
            Assert.IsType<PresentationCommandSlot>(button.Command);
            new ButtonAutomationPeer(button).Invoke(); // Actual common ICommand.Execute path, not only ExecuteAsync.
            original = Assert.IsAssignableFrom<Task>(h.Vm.InspectProjectSnapshotCommand.ExecutionTask);
            expected = await Assert.ThrowsAnyAsync<Exception>(() => original);
            var selected = Assert.IsType<SelectedStorageInputUse>(h.Vm.SelectedInputWork);
            Assert.IsType<InvalidDataException>(selected.FirstFailure);
            if (closeFails)
            {
                var ordered = Assert.IsType<SelectedStorageInputCleanupException>(expected);
                Assert.Same(selected.FirstFailure, ordered.BodyFailure);
                Assert.Same(closeFailure, Assert.Single(ordered.CleanupFailures));
                expectedBody = ordered.BodyFailure; // Only this already-asserted raw A is an expected nested-task outcome.
            }
            else Assert.Same(selected.FirstFailure, expected);
            Assert.Same(original, h.Vm.InspectProjectSnapshotCommand.ExecutionTask);
            Settle(h.Window); // A default async-void AwaitAndThrowIfFailed would escape this mounted UI boundary.
            Assert.False(h.Vm.HasSnapshotInspection); Assert.False(h.Vm.IsBusy);
            Assert.Equal(1, h.Operations.SnapshotPicks); Assert.Equal(0, h.Operations.Previews);
        }
        catch (Exception error) { first = error; }
        await Finish(h, first, original, expectedOutcome: expected, expectedBodyFailure: expectedBody);
    }
    private sealed class SnapshotCloseFailure(Exception failure) : MemoryStream("AQVBACK1"u8.ToArray(), writable: false)
    {
        public override ValueTask DisposeAsync() => new(Task.FromException(failure));
    }

    private static readonly string[] Names =
        ["ClearRecoveryAction", "ExportAction", "PreviewAction", "RestoreAction", "CancelRestoreAction"];
    private static T Find<T>(Control root, string name) where T : Control => root.FindControl<T>(name)
        ?? throw new InvalidOperationException("Missing actual recovery target: " + name);
    private static void Settle(Window window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    private static async Task Finish(Host h, Exception? first, Task? original = null, SelectedStorageInputUse? work = null, Exception? expectedOutcome = null, Exception? expectedBodyFailure = null)
    {
        var failures = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
        work ??= h.Vm.SelectedInputWork; // Capture actual admitted work even if Invoke/assertion threw first.
        Task?[] full = [original, h.Vm.PreviewCommand.ExecutionTask, h.Vm.ExportCommand.ExecutionTask,
            h.Vm.RestoreCommand.ExecutionTask, h.Vm.InspectProjectSnapshotCommand.ExecutionTask];
        failures.Attempt(h.Operations.Release); // Every held gate is released before any original join.
        var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        var observed = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        if (first is not null) observed.Add(first);
        if (expectedOutcome is not null) observed.Add(expectedOutcome);
        if (expectedBodyFailure is not null) observed.Add(expectedBodyFailure);
        async Task Join(Task? task)
        {
            if (task is null || !joined.Add(task)) return;
            try { await task; }
            catch (Exception error)
            { if (observed.Add(error)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        foreach (var task in full) await Join(task);
        if (work is not null)
            foreach (var task in new[] { work.PickerTask, work.BodyTask, work.RequestTask,
                work.UnderlyingServiceTask, work.ReadTask, work.UseTask }) await Join(task);
        failures.Attempt(h.Window.Close); failures.Attempt(h.Model.Dispose); failures.Attempt(h.Vm.Dispose);
        failures.ThrowIfFailed();
    }
    private sealed class Host
    {
        internal Operations Operations { get; } = new();
        internal WorkspaceRecoveryViewModel Vm { get; }
        internal Model Model { get; }
        internal WorkspaceShell Shell { get; } = new();
        internal Window Window { get; }
        internal WorkspaceRecoveryView View => Shell.GetVisualDescendants().OfType<WorkspaceRecoveryView>().Single();
        private Host(double width)
        { Vm = new(Operations, Operations, Operations); Model = new(Vm); Window = new() { Width = width, Height = 800, Content = Shell }; }
        internal static Host Open(double width)
        {
            var h = new Host(width);
            try
            {
                h.Shell.PublishSource(h.Model, moduleViewFactory: Aquavelle.UI.ViewLocator.CreateOwnedModule);
                h.Window.Show(); Settle(h.Window);
                Assert.True(Find<AdaptiveShell>(h.Shell, "ShellFrame").IsLayoutCurrent);
                Assert.Same(h.Vm, h.View.DataContext); return h;
            }
            catch (Exception error)
            {
                var failures = new PresentationCleanup(error);
                failures.Attempt(h.Operations.Release); failures.Attempt(h.Window.Close);
                failures.Attempt(h.Model.Dispose); failures.Attempt(h.Vm.Dispose); failures.ThrowIfFailed(); throw;
            }
        }
        internal void LayoutBoundary() { Window.Height += 1; Settle(Window); }
    }
    private sealed class Model : WorkspaceShellViewModel
    {
        internal Model(WorkspaceRecoveryViewModel recovery) : base(new AppearanceViewModel(new Preferences(), new ManualVisualEnvironment()))
        {
            Modules = [new("recovery", "Recovery", "Synthetic memory only", recovery, "project"),
                new("other", "Other", "Other original", new TextBlock { Text = "Other" }, "home")];
            Assistant = new AssistantPanelViewModel(new AquavelleAssistant(new CapabilityRegistry([]))); SelectedModule = Modules[0];
        }
        public override string ProductLabel => "Recovery command source fixture";
        public override string ContextLabel => "No production archives";
    }
    private sealed class Preferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences value, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class Operations : IWorkspaceArchiveService, IWorkspaceArchiveFiles, ILocalAttachmentFiles
    {
        internal MemoryStream Input { get; } = new([1, 2, 3], writable: false);
        internal Stream SnapshotInput { get; set; } = new MemoryStream(Aquavelle.UI.Tests.Features.Workspace.LocalProjectSnapshotInspectionTests.ProducerBytes(), writable: false);
        internal int SnapshotPicks { get; private set; }
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default)
        { SnapshotPicks++; return Task.FromResult<ChosenAttachment?>(new("selected.json", "application/json", SnapshotInput)); }
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string name, Stream source, CancellationToken ct = default) => throw new NotSupportedException();
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<WorkspaceRestorePreview> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<WorkspaceRestorePreview> OriginalPreviewTask => response.Task;
        internal WorkspaceRestorePreview Preview { get; } = new(new WorkspaceArchive(1, DateTime.UnixEpoch,
            new AppProfileDto(Guid.Empty, "Synthetic", Currency.USD, DateTime.UnixEpoch), [], []), 0, 0);
        internal int Previews { get; private set; }
        internal int Exports { get; private set; }
        internal int Restores { get; private set; }
        internal void Release() => response.TrySetResult(Preview);
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default)
        { Previews++; Entered.TrySetResult(); return response.Task; }
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => Task.FromResult<Stream?>(Input);
        public Task ExportAsync(Stream destination, string password, CancellationToken ct = default)
        { Exports++; throw new NotSupportedException("No export belongs to these actions."); }
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool preferences, CancellationToken ct = default)
        { Restores++; throw new NotSupportedException("No restore belongs to these actions."); }
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream source, CancellationToken ct = default) => throw new NotSupportedException();
    }
}

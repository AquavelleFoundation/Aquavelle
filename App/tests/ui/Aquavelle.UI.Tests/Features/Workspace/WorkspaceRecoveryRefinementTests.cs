// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Assistant.Core;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Presentation.Assistant;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Presentation.Shell;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Shell;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Layout;
using Innvt.Framework.Core.Localization;
using Aquavelle.Presentation.Design;

namespace Aquavelle.UI.Tests.Features.Workspace;

public sealed class WorkspaceRecoveryRefinementTests
{
    [AvaloniaFact]
    public async Task R1088_WorkspaceRecoveryView_PrimaryInspect_QuietClear_TwoSharedDisclosures_And_EncryptedControlsBelow()
    {
        var files = new InspectionFiles();
        var archives = new IdleArchives();
        var vm = new WorkspaceRecoveryViewModel(archives, archives, files) { Password = "existing recovery phrase" };
        var model = new TestShellModel(vm);
        var shell = new WorkspaceShell();
        var window = new Window { Width = 1100, Height = 900, Content = shell };
        Exception? first = null;
        Task? execution = null;
        try
        {
            shell.PublishSource(model, moduleViewFactory: Aquavelle.UI.ViewLocator.CreateOwnedModule);
            window.Show();
            Settle(window);

            var view = shell.GetVisualDescendants().OfType<WorkspaceRecoveryView>().Single();
            Assert.Same(vm, view.DataContext);

            var inspect = view.FindControl<Button>("InspectProjectSnapshotAction")!;
            var clearInspection = view.FindControl<Button>("ClearSnapshotInspectionAction")!;
            var export = view.FindControl<Button>("ExportAction")!;
            var preview = view.FindControl<Button>("PreviewAction")!;
            var clearRecovery = view.FindControl<Button>("ClearRecoveryAction")!;
            var restore = view.FindControl<Button>("RestoreAction")!;
            var cancelRestore = view.FindControl<Button>("CancelRestoreAction")!;

            Assert.Contains("primary", inspect.Classes);
            var inspectLabel = inspect.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.ActionLabel>().Single();
            Assert.Equal("folder", inspectLabel.IconId);
            Assert.DoesNotContain("primary", clearInspection.Classes);

            // Real encrypted backup/restore controls remain present below snapshot inspection.
            Assert.NotNull(export);
            Assert.NotNull(preview);
            Assert.NotNull(clearRecovery);
            Assert.NotNull(restore);
            Assert.NotNull(cancelRestore);

            var visuals = view.GetVisualDescendants().ToList();
            Assert.True(visuals.IndexOf(inspect) < visuals.IndexOf(export));
            Assert.True(visuals.IndexOf(clearInspection) < visuals.IndexOf(export));

            var expanders = view.GetLogicalDescendants().OfType<Expander>().ToArray();
            Assert.Equal(2, expanders.Length);
            Assert.All(expanders, e => Assert.False(e.IsExpanded));
            Assert.Contains(expanders[0].GetLogicalDescendants().OfType<TextBlock>(),
                tb => tb.Text == AppText.Get("ui.project.snapshot.inspection.disclosure"));

            var detailBlocks = expanders[1].GetLogicalDescendants().OfType<Aquavelle.Presentation.Controls.ResourceTextBlock>().ToArray();
            Assert.Equal(5, detailBlocks.Length);
            Assert.Contains(expanders[1].GetLogicalDescendants().OfType<TextBlock>(),
                tb => tb.Text == AppText.Get("ui.project.snapshot.inspection.limits"));

            var outerBlocks = view.GetLogicalDescendants().OfType<Aquavelle.Presentation.Controls.ResourceTextBlock>()
                .Where(block => !detailBlocks.Contains(block))
                .ToArray();
            Assert.Equal(2, outerBlocks.Length);

            new ButtonAutomationPeer(inspect).Invoke();
            execution = Assert.IsAssignableFrom<Task>(vm.InspectProjectSnapshotCommand.ExecutionTask);
            await execution;
            Settle(window);

            Assert.True(vm.HasSnapshotInspection);
            Assert.Equal("untrusted-snapshot.aqv", vm.SnapshotInspectionFileName);
            Assert.Equal("حديقة", vm.SnapshotInspection!.ClaimedProjectName);
            Assert.Equal(1, vm.SnapshotInspection.TaskCount);
            Assert.Equal(1, vm.SnapshotInspection.ObservationCount);
            Assert.Equal(1, vm.SnapshotInspection.AttachmentMetadataCount);
            Assert.False(vm.HasPreview);
            Assert.Equal("existing recovery phrase", vm.Password);

            Assert.All(outerBlocks, block => Assert.True(block.IsEffectivelyVisible));
            Assert.False(expanders[1].IsExpanded);
            Assert.All(detailBlocks, block => Assert.False(block.IsEffectivelyVisible));

            expanders[1].IsExpanded = true;
            Settle(window);
            Assert.All(detailBlocks, block => Assert.True(block.IsEffectivelyVisible));

            new ButtonAutomationPeer(clearInspection).Invoke();
            Settle(window);
            Assert.False(vm.HasSnapshotInspection);
            Assert.Equal(string.Empty, vm.SnapshotInspectionFileName);
        }
        catch (Exception error)
        {
            first = error;
        }
        finally
        {
            var failures = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
            if (execution is not null)
            {
                try { await execution; }
                catch (Exception error) { failures.Attempt(() => throw error); }
            }
            failures.Attempt(window.Close);
            failures.Attempt(model.Dispose);
            failures.Attempt(vm.Dispose);
            failures.ThrowIfFailed();
        }
    }

    [Fact]
    public async Task R1088_WorkspaceRecovery_BoundedCapacityRefusal_PreservesRawPasswordAndRecoversAfterSettlement()
    {
        var archives = new HeldArchives();
        var files = new InspectionFiles();
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files)
        {
            Password = "keep my raw recovery password"
        };

        var admitted = new List<Task>(4);
        try
        {
            for (var i = 0; i < 4; i++)
            {
                var task = vm.ExportCommand.ExecuteAsync(null);
                admitted.Add(task);
                await archives.Entered[i].Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                vm.IsBusy = false;
            }

            Assert.Equal(4, archives.Calls);
            Assert.All(admitted, task => Assert.False(task.IsCompleted));

            // 5th concurrent admission is refused at OperationAdmission(4) without entering ExportAsync.
            await vm.ExportCommand.ExecuteAsync(null);
            Assert.Equal(4, archives.Calls);
            Assert.Equal(AppText.Get("retry"), vm.Message);
            Assert.Equal("keep my raw recovery password", vm.Password);
            Assert.Null(vm.OperationFailure);

            // InspectProjectSnapshotCommand shares the same OperationAdmission(4) and refuses cleanly too.
            vm.Message = "before inspection refusal";
            await vm.InspectProjectSnapshotCommand.ExecuteAsync(null);
            Assert.Equal(0, files.Picks);
            Assert.Equal(AppText.Get("retry"), vm.Message);
            Assert.Equal("keep my raw recovery password", vm.Password);
            Assert.False(vm.HasSnapshotInspection);
            Assert.Null(vm.OperationFailure);

            archives.Release.TrySetResult();
            await Task.WhenAll(admitted);

            // After settlement, capacity recovers and normal inspection succeeds with raw password preserved.
            await vm.InspectProjectSnapshotCommand.ExecuteAsync(null);
            Assert.Equal(1, files.Picks);
            Assert.True(vm.HasSnapshotInspection);
            Assert.Equal(1, vm.SnapshotInspection!.TaskCount);
            Assert.Equal("keep my raw recovery password", vm.Password);
            Assert.Null(vm.OperationFailure);
        }
        finally
        {
            archives.Release.TrySetResult();
            if (admitted.Count > 0) await Task.WhenAll(admitted);
        }
    }

    [AvaloniaTheory]
    [InlineData(390, 1)]
    [InlineData(390, 3)]
    [InlineData(1100, 1)]
    public async Task R1088_WorkspaceRecoveryView_States_Bounds_RtlIsolation_And_ArchiveHandoff(double width, double fontScale)
    {
        var files = new ConfigurableInspectionFiles();
        var archives = new ConfigurableArchives();
        var vm = new WorkspaceRecoveryViewModel(archives, archives, files) { Password = "existing recovery phrase" };
        var model = new TestShellModel(vm, fontScale);
        var shell = new WorkspaceShell();
        var window = new Window { Width = width, Height = 900, Content = shell };
        Exception? first = null;
        Task? execution = null;
        Task? exportTask = null;
        Task? previewTask = null;
        TaskCompletionSource<ChosenAttachment?>? heldPick = null;
        try
        {
            shell.PublishSource(model, moduleViewFactory: Aquavelle.UI.ViewLocator.CreateOwnedModule);
            window.Show();
            Settle(window);

            var view = shell.GetVisualDescendants().OfType<WorkspaceRecoveryView>().Single();
            var scroller = shell.FindControl<ScrollViewer>("ContentScroller")!;
            Assert.Same(vm, view.DataContext);
            Assert.True(view.Bounds.Width <= scroller.Viewport.Width + 1);

            var inspect = view.FindControl<Button>("InspectProjectSnapshotAction")!;
            var clearInspection = view.FindControl<Button>("ClearSnapshotInspectionAction")!;
            var export = view.FindControl<Button>("ExportAction")!;
            var preview = view.FindControl<Button>("PreviewAction")!;
            var clearRecovery = view.FindControl<Button>("ClearRecoveryAction")!;
            var passwordBox = view.GetVisualDescendants().OfType<TextBox>()
                .Single(box => AutomationProperties.GetName(box) == AppText.Get("ui.recovery.password.at.least.twelve.characters"));
            var passwordLabel = view.GetVisualDescendants().OfType<TextBlock>()
                .Single(tb => tb.Text == AppText.Get("ui.recovery.password"));
            var liveMessage = view.GetVisualDescendants().OfType<LiveTextBlock>().Single();

            Assert.Equal(new Thickness(0, 0, 8, 8), inspect.Margin);
            Assert.Equal(new Thickness(0, 0, 8, 8), clearInspection.Margin);
            Assert.Equal(AppText.Get("ui.project.snapshot.inspection.clear"), AutomationProperties.GetName(clearInspection));
            Assert.Equal(TextWrapping.Wrap, passwordLabel.TextWrapping);

            AssertWithinHorizontalViewport(liveMessage, scroller);
            AssertWithinHorizontalViewport(passwordLabel, scroller);
            AssertWithinHorizontalViewport(passwordBox, scroller);
            if (fontScale == 1)
            {
                AssertWithinHorizontalViewport(inspect, scroller);
                AssertWithinHorizontalViewport(clearInspection, scroller);
                AssertWithinHorizontalViewport(export, scroller);
                AssertWithinHorizontalViewport(preview, scroller);
                AssertWithinHorizontalViewport(clearRecovery, scroller);
            }

            // 1. Empty collapsed state + "About local inspection" expander toggle.
            Assert.False(vm.HasSnapshotInspection);
            Assert.False(vm.IsBusy);
            Assert.False(vm.HasPreview);
            var expanders = view.GetLogicalDescendants().OfType<Expander>().ToArray();
            Assert.Equal(2, expanders.Length);
            Assert.All(expanders, e => Assert.False(e.IsExpanded));
            var disclosureText = expanders[0].GetLogicalDescendants().OfType<TextBlock>()
                .Single(tb => tb.Text == AppText.Get("ui.project.snapshot.inspection.disclosure"));
            Assert.False(disclosureText.IsEffectivelyVisible);
            expanders[0].IsExpanded = true;
            Settle(window);
            Assert.True(disclosureText.IsEffectivelyVisible);
            AssertWithinHorizontalViewport(expanders[0], scroller);
            AssertWithinHorizontalViewport(disclosureText, scroller);
            expanders[0].IsExpanded = false;
            Settle(window);
            Assert.False(disclosureText.IsEffectivelyVisible);

            // 2. Loading (IsBusy = true, progress visible while picker held) + Picker cancel (null).
            heldPick = new TaskCompletionSource<ChosenAttachment?>(TaskCreationOptions.RunContinuationsAsynchronously);
            files.NextPick = _ => heldPick.Task;
            new ButtonAutomationPeer(inspect).Invoke();
            execution = Assert.IsAssignableFrom<Task>(vm.InspectProjectSnapshotCommand.ExecutionTask);
            Settle(window);

            Assert.True(vm.IsBusy);
            Assert.False(inspect.IsEffectivelyEnabled);
            var progress = view.GetVisualDescendants().OfType<ProgressBar>().Single();
            var busyBorder = Assert.IsType<Border>(progress.FindAncestorOfType<Border>());
            Assert.True(busyBorder.IsEffectivelyVisible);
            var staticLoading = busyBorder.GetVisualDescendants().OfType<TextBlock>()
                .Single(tb => tb.Classes.Contains("innvt-loading-static"));
            Assert.True(progress.IsEffectivelyVisible || staticLoading.IsEffectivelyVisible);
            AssertWithinHorizontalViewport(busyBorder, scroller);

            heldPick.TrySetResult(null);
            await execution;
            Settle(window);

            Assert.False(vm.IsBusy);
            Assert.False(vm.HasSnapshotInspection);
            Assert.Equal(AppText.Get("ui.project.snapshot.inspection.cancelled"), vm.Message);
            Assert.Equal("existing recovery phrase", vm.Password);

            // 3. Error (> 2 MiB & invalid JSON -> ui.project.snapshot.inspection.failed, raw Password preserved).
            files.NextPick = _ => Task.FromResult<ChosenAttachment?>(
                new ChosenAttachment("broken.aqv", "application/json", new MemoryStream("{invalid-json"u8.ToArray(), writable: false)));
            new ButtonAutomationPeer(inspect).Invoke();
            execution = Assert.IsAssignableFrom<Task>(vm.InspectProjectSnapshotCommand.ExecutionTask);
            await Assert.ThrowsAnyAsync<Exception>(() => execution);
            execution = null;
            Settle(window);
            Assert.False(vm.IsBusy);
            Assert.False(vm.HasSnapshotInspection);
            Assert.Equal(AppText.Get("ui.project.snapshot.inspection.failed"), vm.Message);
            Assert.Equal("existing recovery phrase", vm.Password);

            var oversized = new byte[ProjectSnapshotInspector.MaximumUtf8Bytes + 1];
            Array.Fill(oversized, (byte)' ');
            LocalProjectSnapshotInspectionTests.ProducerBytes().CopyTo(oversized, 0);
            files.NextPick = _ => Task.FromResult<ChosenAttachment?>(
                new ChosenAttachment("oversized.aqv", "application/json", new MemoryStream(oversized, writable: false)));
            new ButtonAutomationPeer(inspect).Invoke();
            execution = Assert.IsAssignableFrom<Task>(vm.InspectProjectSnapshotCommand.ExecutionTask);
            await Assert.ThrowsAsync<InvalidDataException>(() => execution);
            execution = null;
            Settle(window);
            Assert.False(vm.IsBusy);
            Assert.False(vm.HasSnapshotInspection);
            Assert.Equal(AppText.Get("ui.project.snapshot.inspection.failed"), vm.Message);
            Assert.Equal("existing recovery phrase", vm.Password);

            // 4. Success ("Project file details" expand/collapse, RTL isolation, and ClearSnapshotInspectionAction).
            files.NextPick = _ => Task.FromResult<ChosenAttachment?>(
                new ChosenAttachment("untrusted-snapshot.aqv", "application/json",
                    new MemoryStream(LocalProjectSnapshotInspectionTests.ProducerBytes(), writable: false)));
            new ButtonAutomationPeer(inspect).Invoke();
            execution = Assert.IsAssignableFrom<Task>(vm.InspectProjectSnapshotCommand.ExecutionTask);
            await execution;
            Settle(window);

            Assert.True(vm.HasSnapshotInspection);
            Assert.Equal(AppText.Get("ui.project.snapshot.inspection.received"), vm.Message);
            var detailBlocks = expanders[1].GetLogicalDescendants().OfType<Aquavelle.Presentation.Controls.ResourceTextBlock>().ToArray();
            var outerBlocks = view.GetLogicalDescendants().OfType<Aquavelle.Presentation.Controls.ResourceTextBlock>()
                .Where(block => !detailBlocks.Contains(block))
                .ToArray();
            Assert.Equal(2, outerBlocks.Length);
            Assert.Contains(LocaleRules.IsolateDisplaySegment("حديقة"), outerBlocks[1].Text ?? string.Empty);
            Assert.All(outerBlocks, block => AssertWithinHorizontalViewport(block, scroller));
            Assert.False(expanders[1].IsExpanded);
            Assert.All(detailBlocks, block => Assert.False(block.IsEffectivelyVisible));

            expanders[1].IsExpanded = true;
            Settle(window);
            Assert.All(detailBlocks, block =>
            {
                Assert.True(block.IsEffectivelyVisible);
                AssertWithinHorizontalViewport(block, scroller);
            });
            AssertWithinHorizontalViewport(expanders[1], scroller);

            expanders[1].IsExpanded = false;
            Settle(window);
            Assert.All(detailBlocks, block => Assert.False(block.IsEffectivelyVisible));

            clearInspection.BringIntoView();
            Settle(window);
            AssertWithinVerticalViewport(clearInspection, scroller);
            new ButtonAutomationPeer(clearInspection).Invoke();
            Settle(window);
            Assert.False(vm.HasSnapshotInspection);
            Assert.Equal(AppText.Get("ui.project.snapshot.inspection.cleared"), vm.Message);

            // 5. Re-inspect and verify handoff from inspected snapshot to ExportAction / PreviewAction.
            new ButtonAutomationPeer(inspect).Invoke();
            execution = Assert.IsAssignableFrom<Task>(vm.InspectProjectSnapshotCommand.ExecutionTask);
            await execution;
            Settle(window);
            Assert.True(vm.HasSnapshotInspection);
            Assert.Equal("existing recovery phrase", vm.Password);

            export.BringIntoView();
            Settle(window);
            AssertWithinVerticalViewport(export, scroller);
            Assert.True(export.IsEffectivelyVisible);
            Assert.True(export.IsEffectivelyEnabled);
            new ButtonAutomationPeer(export).Invoke();
            exportTask = Assert.IsAssignableFrom<Task>(vm.ExportCommand.ExecutionTask);
            await exportTask;
            Settle(window);
            Assert.Equal(1, archives.Exports);
            Assert.Equal(string.Empty, vm.Password);

            vm.Password = "existing recovery phrase";
            Settle(window);
            preview.BringIntoView();
            Settle(window);
            AssertWithinVerticalViewport(preview, scroller);
            Assert.True(preview.IsEffectivelyVisible);
            Assert.True(preview.IsEffectivelyEnabled);
            new ButtonAutomationPeer(preview).Invoke();
            previewTask = Assert.IsAssignableFrom<Task>(vm.PreviewCommand.ExecutionTask);
            await previewTask;
            Settle(window);
            Assert.Equal(1, archives.Previews);
            Assert.True(vm.HasPreview);
            AssertWithinHorizontalViewport(liveMessage, scroller);
        }
        catch (Exception error)
        {
            first = error;
        }
        finally
        {
            heldPick?.TrySetResult(null);
            var failures = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
            foreach (var pending in new[] { execution, exportTask, previewTask })
            {
                if (pending is null) continue;
                try { await pending; }
                catch (Exception error) { failures.Attempt(() => throw error); }
            }
            failures.Attempt(window.Close);
            failures.Attempt(model.Dispose);
            failures.Attempt(vm.Dispose);
            failures.ThrowIfFailed();
        }
    }

    private static void AssertWithinHorizontalViewport(Control control, Control viewport)
    {
        var point = control.TranslatePoint(default, viewport)
            ?? throw new InvalidOperationException("The control is detached.");
        Assert.InRange(point.X, -1, viewport.Bounds.Width);
        Assert.InRange(point.X + control.Bounds.Width, 0, viewport.Bounds.Width + 1);
    }

    private static void AssertWithinVerticalViewport(Control control, Control viewport)
    {
        var point = control.TranslatePoint(default, viewport)
            ?? throw new InvalidOperationException("The control is detached.");
        Assert.InRange(point.Y, -1, viewport.Bounds.Height);
        Assert.InRange(point.Y + control.Bounds.Height, 0, viewport.Bounds.Height + 1);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private sealed class TestShellModel : WorkspaceShellViewModel
    {
        internal TestShellModel(WorkspaceRecoveryViewModel recovery, double fontScale = 1)
            : base(new AppearanceViewModel(new NullPreferences(), new ManualVisualEnvironment()))
        {
            BodyFontSize = DesignMetrics.FontBody * fontScale;
            Modules =
            [
                new("recovery", "Recovery", "Synthetic memory only", recovery, "project"),
                new("other", "Other", "Other original", new TextBlock { Text = "Other" }, "home")
            ];
            Assistant = new AssistantPanelViewModel(new AquavelleAssistant(new CapabilityRegistry([])));
            SelectedModule = Modules[0];
        }

        public override string ProductLabel => "Recovery refinement test";
        public override string ContextLabel => "Memory only";
    }

    private sealed class NullPreferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences value, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class InspectionFiles : ILocalAttachmentFiles
    {
        internal int Picks { get; private set; }

        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default)
        {
            Picks++;
            var stream = new MemoryStream(LocalProjectSnapshotInspectionTests.ProducerBytes(), writable: false);
            return Task.FromResult<ChosenAttachment?>(new ChosenAttachment("untrusted-snapshot.aqv", "application/json", stream));
        }

        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string name, Stream source, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class IdleArchives : IWorkspaceArchiveService, IWorkspaceArchiveFiles
    {
        public Task ExportAsync(Stream destination, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool preferences, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class HeldArchives : IWorkspaceArchiveService, IWorkspaceArchiveFiles
    {
        private int _calls;
        internal int Calls => Volatile.Read(ref _calls);
        internal TaskCompletionSource[] Entered { get; } =
            [new(TaskCreationOptions.RunContinuationsAsynchronously),
             new(TaskCreationOptions.RunContinuationsAsynchronously),
             new(TaskCreationOptions.RunContinuationsAsynchronously),
             new(TaskCreationOptions.RunContinuationsAsynchronously)];
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task ExportAsync(Stream destination, string password, CancellationToken ct = default)
        {
            var slot = Interlocked.Increment(ref _calls) - 1;
            if (slot >= 0 && slot < Entered.Length) Entered[slot].TrySetResult();
            await Release.Task.WaitAsync(ct);
        }

        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream source, CancellationToken ct = default)
            => Task.FromResult(new WorkspaceArchiveExportResult(false));

        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool preferences, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class ConfigurableInspectionFiles : ILocalAttachmentFiles
    {
        internal int Picks { get; private set; }
        internal Func<CancellationToken, Task<ChosenAttachment?>>? NextPick { get; set; }

        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default)
        {
            Picks++;
            if (NextPick is { } pick) return pick(ct);
            var stream = new MemoryStream(LocalProjectSnapshotInspectionTests.ProducerBytes(), writable: false);
            return Task.FromResult<ChosenAttachment?>(new ChosenAttachment("untrusted-snapshot.aqv", "application/json", stream));
        }

        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string name, Stream source, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class ConfigurableArchives : IWorkspaceArchiveService, IWorkspaceArchiveFiles
    {
        internal int Exports { get; private set; }
        internal int Previews { get; private set; }

        public Task ExportAsync(Stream destination, string password, CancellationToken ct = default)
        {
            Exports++;
            destination.Write("synthetic-archive"u8);
            return Task.CompletedTask;
        }

        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream source, CancellationToken ct = default)
            => Task.FromResult(new WorkspaceArchiveExportResult(true));

        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default)
            => Task.FromResult<Stream?>(new MemoryStream("synthetic-archive"u8.ToArray(), writable: false));

        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default)
        {
            Previews++;
            return Task.FromResult(new WorkspaceRestorePreview(
                new WorkspaceArchive(1, DateTime.UtcNow,
                    new AppProfileDto(Guid.NewGuid(), "Local user", Currency.INR, DateTime.UtcNow), [], []),
                1, 2));
        }

        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool preferences, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    [AvaloniaFact]
    public async Task R1060_WorkspaceRecovery_RepeatedExactInspect_IsIdempotent_And_CancelOrInvalidStillClears()
    {
        var files = new InspectionFiles();
        var archives = new ConfigurableArchives();
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files);

        await vm.InspectProjectSnapshotCommand.ExecuteAsync(null);
        var first = vm.SnapshotInspection;
        Assert.NotNull(first);
        Assert.True(vm.HasSnapshotInspection);
        Assert.Equal("untrusted-snapshot.aqv", vm.SnapshotInspectionFileName);

        await vm.InspectProjectSnapshotCommand.ExecuteAsync(null);
        var second = vm.SnapshotInspection;
        Assert.Same(first, second);
        Assert.Same(first, vm.SelectedInputWork!.ActualReturnedValue);
        Assert.Equal("untrusted-snapshot.aqv", vm.SnapshotInspectionFileName);
        Assert.Equal(2, files.Picks);

        var configurable = new ConfigurableInspectionFiles();
        using var vm2 = new WorkspaceRecoveryViewModel(archives, archives, configurable);
        configurable.NextPick = _ => Task.FromResult<ChosenAttachment?>(
            new ChosenAttachment("untrusted-snapshot.aqv", "application/json",
                new MemoryStream(LocalProjectSnapshotInspectionTests.ProducerBytes(), writable: false)));
        await vm2.InspectProjectSnapshotCommand.ExecuteAsync(null);
        Assert.True(vm2.HasSnapshotInspection);

        configurable.NextPick = _ => Task.FromResult<ChosenAttachment?>(null);
        await vm2.InspectProjectSnapshotCommand.ExecuteAsync(null);
        Assert.False(vm2.HasSnapshotInspection);
        Assert.Empty(vm2.SnapshotInspectionFileName);
        Assert.Equal(2, configurable.Picks);
    }

    [AvaloniaFact]
    public async Task R1060_PlatformWorkspace_BeginStop_And_Dispose_Drains_Recovery_And_Inspection_Custody()
    {
        var temp = Path.Combine(Path.GetTempPath(), "aquavelle-r1060-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var archives = new ConfigurableArchives();
        var files = new InspectionFiles();
        using var session = new CloudSessionViewModel(new DrainAuthorization(), Path.Combine(temp, "session.json"));
        var workspace = new PlatformWorkspace(
            new AppLocaleService(Path.Combine(temp, "lang.json")),
            session,
            new DrainWorkspaceService(),
            archives,
            archives,
            files,
            new DrainPlayback(),
            new ConnectedDraftStore(new DrainSecureStorage(), Path.Combine(temp, "drafts")));
        try
        {
            await workspace.Recovery.InspectProjectSnapshotCommand.ExecuteAsync(null);
            Assert.True(workspace.Recovery.HasSnapshotInspection);
            Assert.NotNull(workspace.Recovery.SelectedInputWork);

            var cleanup = new PresentationCleanup();
            await workspace.BeginStop(cleanup);
            cleanup.ThrowIfFailed();
            workspace.Dispose();

            Assert.False(workspace.Recovery.HasSnapshotInspection);
            Assert.Null(workspace.Recovery.SnapshotInspection);
            Assert.Empty(workspace.Recovery.SnapshotInspectionFileName);
            Assert.Null(workspace.Recovery.SelectedInputWork);
        }
        finally
        {
            workspace.Dispose();
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    [AvaloniaTheory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public void R829_R1088_WorkspaceRecoveryView_PreservesPrimaryInspectAndTwoExpandersAcrossThemeMaterialAndDirection(
        bool darkTheme, bool solidMaterial, bool rtl)
    {
        using var vm = new WorkspaceRecoveryViewModel(new IdleArchives(), new IdleArchives(), new InspectionFiles());
        var view = new WorkspaceRecoveryView
        {
            DataContext = vm,
            FlowDirection = rtl ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight
        };
        var window = new Window
        {
            Width = 900,
            Height = 850,
            RequestedThemeVariant = darkTheme ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light,
            Content = new Aquavelle.Presentation.Controls.GlassSurface { IsSolid = solidMaterial, Child = view }
        };
        try
        {
            window.Show();
            Settle(window);

            var inspect = view.FindControl<Button>("InspectProjectSnapshotAction")!;
            var clear = view.FindControl<Button>("ClearSnapshotInspectionAction")!;
            Assert.Contains("primary", inspect.Classes);
            Assert.DoesNotContain("primary", clear.Classes);
            Assert.Equal(2, view.GetLogicalDescendants().OfType<Expander>().Count());
            Assert.Equal(rtl ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight, view.FlowDirection);
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class DrainAuthorization : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class DrainSecureStorage : ISecureStorageService
    {
        private readonly Dictionary<string, string> _values = [];
        public Task<string?> GetAsync(string key) => Task.FromResult(_values.GetValueOrDefault(key));
        public Task SetAsync(string key, string value) { _values[key] = value; return Task.CompletedTask; }
        public Task<bool> RemoveAsync(string key) => Task.FromResult(_values.Remove(key));
    }

    private sealed class DrainPlayback : IMediaPlayback
    {
        public MediaPlaybackAvailability Availability => new(false, "Unused in recovery drain test");
        public Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class DrainWorkspaceService : ILocalWorkspaceService
    {
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalProjectDto>>([]);
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default)
            => Task.FromResult(new LocalProjectDto(id ?? Guid.NewGuid(), title, description, DateTime.UtcNow, DateTime.UtcNow));
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>([]);
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool isCompleted, CancellationToken ct = default)
            => Task.FromResult(new WorkspaceEntryDto(id ?? Guid.NewGuid(), projectId, kind, title, body, isCompleted, DateTime.UtcNow, DateTime.UtcNow));
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalAttachmentDto>>([]);
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string fileName, string contentType, Stream source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid attachmentId, Stream destination, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid attachmentId, CancellationToken ct = default) => Task.CompletedTask;
    }
}

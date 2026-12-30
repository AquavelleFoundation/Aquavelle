// SPDX-License-Identifier: MPL-2.0
using System.Windows.Input;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Assistant.Core;
using Aquavelle.Domain.Enums;
using Aquavelle.Presentation.Assistant;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Presentation.Shell;
using Aquavelle.UI.Features.Workspace;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Layout;

namespace Aquavelle.UI.Tests.Presentation;

// Real product factory, local VM and stock Button targets. No production database/keychain/device/app activation.
public sealed class LocalWorkspaceCommandPublicationTests
{
    [AvaloniaTheory]
    [InlineData(390)] [InlineData(1100)]
    public async Task CurrentStockButtonUsesOriginalLocalCommandAndAllTwentyThreeTargetsAreIssued(double width)
    {
        var h = await Host.OpenAsync(width); Exception? first = null;
        try
        {
            var view = h.View;
            foreach (var name in TargetNames)
            {
                var target = Find<Button>(view, name);
                Assert.IsType<PresentationCommandSlot>(target.Command);
                Assert.Null(target.CommandParameter);
            }
            var button = Find<Button>(view, "NewProjectAction");
            var slot = Assert.IsType<PresentationCommandSlot>(button.Command);
            Assert.NotSame(h.Vm.NewProjectCommand, slot);
            Assert.NotNull(h.Vm.CurrentProject);
            Assert.True(h.Frame.IsLayoutCurrent); Assert.True(button.IsEffectivelyEnabled);
            Assert.True(slot.CanExecute(button.CommandParameter));
            new ButtonAutomationPeer(button).Invoke(); Settle(h.Window);
            Assert.Null(h.Vm.CurrentProject); Assert.Empty(h.Vm.ProjectTitle);
            Assert.Empty(h.Service.Deletes);
        }
        catch (Exception error) { first = error; }
        await Finish(h, first);
    }

    [AvaloniaTheory]
    [InlineData(390)] [InlineData(1100)]
    public async Task SameStockButtonRecoversOwnAndRealAncestorPolicyWithoutSourceChurn(double width)
    {
        var h = await Host.OpenAsync(width); Exception? first = null;
        try
        {
            var button = Find<Button>(h.View, "RequestDeleteProjectAction");
            var ancestor = Assert.IsAssignableFrom<Control>(button.FindAncestorOfType<InputElement>());
            var slot = Assert.IsType<PresentationCommandSlot>(button.Command);
            Assert.True(button.IsEffectivelyEnabled); Assert.True(slot.CanExecute(null));
            button.IsEnabled = false; h.LayoutBoundary();
            Assert.Same(slot, button.Command); Assert.False(button.IsEffectivelyEnabled);
            Assert.False(slot.CanExecute(null)); slot.Execute(null); Assert.False(h.Vm.IsProjectDeleteOpen);
            button.IsEnabled = true; h.LayoutBoundary();
            Assert.Same(slot, button.Command); Assert.True(button.IsEffectivelyEnabled); Assert.True(slot.CanExecute(null));
            ancestor.IsEnabled = false; h.LayoutBoundary();
            Assert.Same(slot, button.Command); Assert.True(button.IsEnabled); Assert.False(button.IsEffectivelyEnabled);
            Assert.False(slot.CanExecute(null)); slot.Execute(null); Assert.False(h.Vm.IsProjectDeleteOpen);
            ancestor.IsEnabled = true; h.LayoutBoundary();
            Assert.Same(slot, button.Command); Assert.True(button.IsEffectivelyEnabled); Assert.True(slot.CanExecute(null));
            new ButtonAutomationPeer(button).Invoke(); Settle(h.Window);
            Assert.True(h.Vm.IsProjectDeleteOpen); Assert.Equal(h.Service.Project.Title, h.Vm.ProjectDeleteTargetName);
        }
        catch (Exception error) { first = error; }
        await Finish(h, first);
    }

    [AvaloniaFact]
    public async Task ActualOverlayRefusesPrimaryLocalActionAndClosingRestoresCurrentButton()
    {
        var h = await Host.OpenAsync(390); Exception? first = null;
        try
        {
            var old = Assert.IsType<PresentationCommandSlot>(Find<Button>(h.View, "RequestDeleteProjectAction").Command);
            h.Model.OpenAssistantCommand.Execute(null); Settle(h.Window);
            Assert.Equal(ShellPanePresentation.Overlay, h.Frame.AssistantPresentation);
            Assert.False(old.CanExecute(null)); old.Execute(null);
            var blocked = Assert.IsType<PresentationCommandSlot>(Find<Button>(h.View, "RequestDeleteProjectAction").Command);
            Assert.False(blocked.CanExecute(null)); blocked.Execute(null); Assert.False(h.Vm.IsProjectDeleteOpen);
            h.Model.CloseAssistantCommand.Execute(null); Settle(h.Window);
            var current = Find<Button>(h.View, "RequestDeleteProjectAction");
            Assert.True(current.IsEffectivelyEnabled); Assert.True(current.Command!.CanExecute(null));
            new ButtonAutomationPeer(current).Invoke(); Settle(h.Window);
            Assert.True(h.Vm.IsProjectDeleteOpen);
        }
        catch (Exception error) { first = error; }
        await Finish(h, first);
    }

    [AvaloniaTheory]
    [InlineData(390)] [InlineData(1100)]
    public async Task ActualModuleAbaRetiresOldTargetButKeepsOriginalLocalVm(double width)
    {
        var h = await Host.OpenAsync(width); Exception? first = null;
        try
        {
            var oldView = h.View;
            var old = Assert.IsType<PresentationCommandSlot>(Find<Button>(oldView, "RequestDeleteProjectAction").Command);
            h.Model.SelectedModule = h.Model.Modules[1]; Settle(h.Window);
            Assert.False(old.CanExecute(null)); old.Execute(null); Assert.False(h.Vm.IsProjectDeleteOpen);
            h.Model.SelectedModule = h.Model.Modules[0]; Settle(h.Window);
            var current = Find<Button>(h.View, "RequestDeleteProjectAction");
            Assert.NotSame(oldView, h.View); Assert.Same(h.Vm, h.View.DataContext);
            Assert.NotSame(old, current.Command); Assert.False(old.CanExecute(null));
            old.Execute(null); Assert.False(h.Vm.IsProjectDeleteOpen);
            Assert.True(current.IsEffectivelyEnabled); new ButtonAutomationPeer(current).Invoke(); Settle(h.Window);
            Assert.True(h.Vm.IsProjectDeleteOpen);
        }
        catch (Exception error) { first = error; }
        await Finish(h, first);
    }

    [AvaloniaTheory]
    [InlineData(390)] [InlineData(1100)]
    public async Task OrdinaryButtonKeepsOriginalFullDeleteTasksWhenItsUiIsRetired(double width)
    {
        var h = await Host.OpenAsync(width); Exception? first = null;
        Task? original = null; LocalWorkspaceViewModel.LocalDeleteOperation? work = null;
        try
        {
            new ButtonAutomationPeer(Find<Button>(h.View, "RequestDeleteProjectAction")).Invoke(); Settle(h.Window);
            h.Service.HoldDelete = true;
            var confirm = Find<Button>(h.View, "ConfirmDeleteProjectAction");
            var old = Assert.IsType<PresentationCommandSlot>(confirm.Command);
            Assert.True(confirm.IsEffectivelyEnabled); new ButtonAutomationPeer(confirm).Invoke(); Settle(h.Window);
            original = Assert.IsAssignableFrom<Task>(h.Vm.ConfirmDeleteProjectCommand.ExecutionTask);
            await Wait(h.Service.DeleteEntered.Task);
            work = Assert.IsType<LocalWorkspaceViewModel.LocalDeleteOperation>(h.Vm.LastDeleteOperation);
            Assert.Same(original, work.AdmissionTask); Assert.Same(original, work.ActualFullTask);
            Assert.Same(h.Service, work.OriginalService); Assert.False(original.IsCompleted);
            h.Model.SelectedModule = h.Model.Modules[1]; Settle(h.Window);
            Assert.False(old.CanExecute(null)); old.Execute(null);
            Assert.Single(h.Service.Deletes); Assert.False(original.IsCompleted);
            h.Service.ReleaseDelete(); await original;
            Assert.Same(h.Service.LastDeleteTask, work.UnderlyingServiceTask);
            Assert.True(work.WorkerTask!.IsCompletedSuccessfully); Assert.True(work.ReturnObserved);
            Assert.Null(work.FirstFailure); Assert.Null(work.OutcomeFailure); Assert.False(h.Vm.IsBusy);
            Assert.Equal(h.Service.Project.Id, Assert.Single(h.Service.Deletes));
        }
        catch (Exception error) { first = error; }
        await Finish(h, first, original, work?.ActualFullTask, work?.WorkerTask, work?.UnderlyingServiceTask);
    }

    [AvaloniaFact]
    public async Task SamePreviouslyUntypedModuleCanReceiveItsExplicitOriginalFactory()
    {
        var h = await Host.OpenAsync(1100, useFactory: false); Exception? first = null;
        try
        {
            var original = h.Model.CurrentModule;
            h.Shell.PublishSource(h.Model, moduleViewFactory: Aquavelle.UI.ViewLocator.CreateOwnedModule);
            Settle(h.Window);
            Assert.Same(original, h.Model.CurrentModule); Assert.Same(h.Vm, h.View.DataContext);
            var target = Find<Button>(h.View, "RequestDeleteProjectAction");
            Assert.IsType<PresentationCommandSlot>(target.Command); Assert.True(target.IsEffectivelyEnabled);
            new ButtonAutomationPeer(target).Invoke(); Settle(h.Window); Assert.True(h.Vm.IsProjectDeleteOpen);
        }
        catch (Exception error) { first = error; }
        await Finish(h, first);
    }

    [AvaloniaFact]
    public async Task CommonReceiverAndAllWrappersAreRetainedBeforeActualLocalDataContext()
    {
        var h = await Host.OpenAsync(1100, useFactory: false); Exception? first = null; var receivedSource = false;
        try
        {
            PresentationTemplatePublication<object>? retained = null;
            using var observer = StyledElement.DataContextProperty.Changed.Subscribe(new PropertyObserver(args =>
            {
                if (args.Sender is not LocalWorkspaceView view || !ReferenceEquals(view.DataContext, h.Vm)) return;
                Assert.NotNull(retained); Assert.Same(h.Vm, retained.OriginalSource);
                foreach (var name in TargetNames)
                {
                    var target = Find<Button>(view, name);
                    var slot = Assert.IsType<PresentationCommandSlot>(target.Command);
                    Assert.Null(target.CommandParameter); Assert.False(slot.CanExecute(null));
                }
                receivedSource = true;
            }));
            Action<PresentationTemplatePublication<object>>? Factory(object source)
            {
                var actualBuilder = Aquavelle.UI.ViewLocator.CreateOwnedModule(source);
                return actualBuilder is null ? null : publication =>
                {
                    retained = publication; // The Shell received this same common receiver before factory entry.
                    actualBuilder(publication);
                };
            }
            h.Shell.PublishSource(h.Model, moduleViewFactory: Factory); Settle(h.Window);
            Assert.True(receivedSource); Assert.Same(h.Vm, h.View.DataContext);
            Assert.True(Find<Button>(h.View, "NewProjectAction").IsEffectivelyEnabled);
        }
        catch (Exception error) { first = error; }
        await Finish(h, first);
    }

    [AvaloniaFact]
    public async Task ReentrantActualModuleSourceCannotPublishItsRetiredLocalFactory()
    {
        var h = await Host.OpenAsync(1100, useFactory: false); Exception? first = null;
        var factories = 0; var localSources = 0; PresentationTemplatePublication<object>? received = null;
        try
        {
            using var observer = StyledElement.DataContextProperty.Changed.Subscribe(new PropertyObserver(args =>
            {
                if (args.Sender is LocalWorkspaceView view && ReferenceEquals(view.DataContext, h.Vm)) localSources++;
            }));
            Action<PresentationTemplatePublication<object>>? Factory(object source)
            {
                var actualBuilder = Aquavelle.UI.ViewLocator.CreateOwnedModule(source);
                return actualBuilder is null ? null : publication =>
                {
                    received = publication; factories++;
                    h.Model.SelectedModule = h.Model.Modules[1]; // Actual parent source setter while its publisher is entered.
                    actualBuilder(publication);
                };
            }
            Assert.Throws<InvalidOperationException>(() => h.Shell.PublishSource(h.Model, moduleViewFactory: Factory));
            Assert.NotNull(received); Assert.Equal(1, factories); Assert.Equal(0, localSources);
            Assert.Same(h.Model.Modules[1], h.Model.SelectedModule);
            h.Window.Height += 1; Settle(h.Window);
            Assert.Equal(1, factories); Assert.Equal(0, localSources); Assert.Empty(h.Service.Deletes);
        }
        catch (Exception error) { first = error; }
        await Finish(h, first);
    }

    [AvaloniaFact]
    public async Task ClosingUiAdmissionDoesNotReplaceLegitimateDirectLocalDomainCalls()
    {
        var h = await Host.OpenAsync(1100); Exception? first = null; Task? original = null;
        try
        {
            var old = Assert.IsType<PresentationCommandSlot>(Find<Button>(h.View, "RequestDeleteProjectAction").Command);
            h.Window.Content = null; Settle(h.Window);
            Assert.False(old.CanExecute(null)); old.Execute(null); Assert.False(h.Vm.IsProjectDeleteOpen);
            h.Vm.RequestDeleteProjectCommand.Execute(null); Assert.True(h.Vm.IsProjectDeleteOpen);
            original = h.Vm.ConfirmDeleteProjectCommand.ExecuteAsync(null); await original;
            Assert.Single(h.Service.Deletes); Assert.True(h.Vm.LastDeleteOperation!.ReturnObserved);
            Assert.Same(original, h.Vm.LastDeleteOperation.ActualFullTask);
        }
        catch (Exception error) { first = error; }
        await Finish(h, first, original);
    }

    [AvaloniaFact]
    public async Task ActualTargetObserverFailureKeepsRawFirstAndCannotReplayFromPhysicalLayout()
    {
        var h = await Host.OpenAsync(1100, useFactory: false); Exception? first = null;
        Button? target = null;
        try
        {
            var expected = new InvalidOperationException("actual local Command publication observer"); var entered = 0;
            using var observer = Button.CommandProperty.Changed.Subscribe(new PropertyObserver(args =>
            {
                if (args.Sender is not Button actual || actual.Name != "NewProjectAction" || actual.Command is null
                    || actual.FindAncestorOfType<LocalWorkspaceView>() is null) return;
                target = actual; entered++; throw expected;
            }));
            Assert.Same(expected, Assert.Throws<InvalidOperationException>(() =>
                h.Shell.PublishSource(h.Model, moduleViewFactory: Aquavelle.UI.ViewLocator.CreateOwnedModule)));
            Assert.Equal(1, entered); var partial = Assert.IsType<PresentationCommandSlot>(target!.Command);
            Assert.False(partial.CanExecute(null)); partial.Execute(null); Assert.NotNull(h.Vm.CurrentProject);
            observer.Dispose();
            h.Window.Height += 1; Settle(h.Window);
            Assert.Equal(1, entered); Assert.False(partial.CanExecute(null));
            Assert.Empty(h.Service.Deletes); Assert.NotNull(h.Vm.CurrentProject);
        }
        catch (Exception error) { first = error; }
        await Finish(h, first);
    }

    [AvaloniaFact]
    public async Task ForeignChildOnlyReattachStaysClosedWithoutOriginalOwnerRenewal()
    {
        var h = await Host.OpenAsync(1100); Exception? first = null;
        try
        {
            var view = h.View; var button = Find<Button>(view, "RequestDeleteProjectAction");
            var old = Assert.IsType<PresentationCommandSlot>(button.Command);
            var content = Find<ContentControl>(h.Shell, "ModuleContent");
            content.Content = new TextBlock { Text = "Foreign replacement" }; Settle(h.Window);
            Assert.False(old.CanExecute(null));
            content.Content = view; Settle(h.Window);
            Assert.Null(view.DataContext); Assert.Null(button.Command);
            Assert.False(old.CanExecute(null)); old.Execute(null); Assert.False(h.Vm.IsProjectDeleteOpen);
            // The common owned publication retired this exact child and cleared only its own source.
            // Bare reattachment does not repeat Build or adopt a newer parent generation.
        }
        catch (Exception error) { first = error; }
        await Finish(h, first);
    }

    private sealed class PropertyObserver(Action<AvaloniaPropertyChangedEventArgs> next)
        : IObserver<AvaloniaPropertyChangedEventArgs>
    {
        public void OnNext(AvaloniaPropertyChangedEventArgs value) => next(value);
        public void OnError(Exception error) => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        public void OnCompleted() { }
    }

    private static readonly string[] TargetNames =
    [
        "OpenProjectAction", "NewProjectAction", "RefreshAction", "RequestDeleteProjectAction", "ConfirmDeleteProjectAction",
        "CancelDeleteProjectAction", "SaveProjectAction", "DiscardProjectAction", "CheckSavedCreateAction", "ContinueSavedCreateAction", "CreateNewAfterCheckAction", "EditEntryAction", "NewEntryAction",
        "RequestDeleteEntryAction", "ConfirmDeleteEntryAction", "CancelDeleteAction", "SaveEntryAction", "DiscardEntryAction",
        "AttachAction", "ExportAttachmentAction", "RequestDeleteAttachmentAction", "ConfirmDeleteAttachmentAction", "CancelDeleteAttachmentAction"
    ];
    private static T Find<T>(Control root, string name) where T : Control => root.FindControl<T>(name)
        ?? throw new InvalidOperationException("Missing actual local target: " + name);
    private static void Settle(Window window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    private static Task Wait(Task task) => task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    private static async Task Finish(Host host, Exception? first, params Task?[] tasks)
    {
        var failures = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
        // An actual Button/Settle callback may throw after entry but before the test copied its work.
        // Capture the real existing waiters/receiver now; these getters start no operation.
        var work = host.Vm.LastDeleteOperation;
        Task?[] commands =
        [
            host.Vm.RefreshCommand.ExecutionTask, host.Vm.OpenProjectCommand.ExecutionTask,
            host.Vm.CheckSavedCreateCommand.ExecutionTask, host.Vm.CreateNewAfterCheckCommand.ExecutionTask,
            host.Vm.LastSavedCreateCheck?.ActualFullTask, host.Vm.LastSavedCreateCheck?.WorkerTask, host.Vm.LastSavedCreateCheck?.OriginalReadTask,
            host.Vm.SaveProjectCommand.ExecutionTask, host.Vm.EditEntryCommand.ExecutionTask,
            host.Vm.SaveEntryCommand.ExecutionTask, host.Vm.AttachCommand.ExecutionTask,
            host.Vm.ExportAttachmentCommand.ExecutionTask, host.Vm.ConfirmDeleteProjectCommand.ExecutionTask,
            host.Vm.ConfirmDeleteEntryCommand.ExecutionTask, host.Vm.ConfirmDeleteAttachmentCommand.ExecutionTask
        ];
        Task?[] retained = [.. tasks, work?.ActualFullTask, work?.AdmissionTask, .. commands,
            work?.WorkerTask, work?.UnderlyingServiceTask];
        failures.Attempt(host.Service.ReleaseDelete); // Release every held response before any original Task join.
        var observed = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        if (first is not null) observed.Add(first);
        var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        async Task JoinOriginal(Task? task)
        {
            if (task is null || !joined.Add(task)) return;
            try { await task; }
            catch (Exception error)
            { if (observed.Add(error)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        foreach (var task in retained) await JoinOriginal(task);
        // The exact Core may have assigned these factual child receivers after the initial snapshot.
        // It has now returned; keep their own original errors before disposing the VM/visual owner.
        await JoinOriginal(work?.WorkerTask); await JoinOriginal(work?.UnderlyingServiceTask);
        failures.Attempt(host.Window.Close); failures.Attempt(host.Model.Dispose); failures.Attempt(host.Vm.Dispose);
        failures.ThrowIfFailed();
    }
    private sealed class Host
    {
        internal Store Service { get; } = new();
        internal LocalWorkspaceViewModel Vm { get; }
        internal Model Model { get; }
        internal WorkspaceShell Shell { get; } = new();
        internal Window Window { get; }
        internal AdaptiveShell Frame => Find<AdaptiveShell>(Shell, "ShellFrame");
        internal LocalWorkspaceView View => Shell.GetVisualDescendants().OfType<LocalWorkspaceView>().Single();
        private Host(double width)
        { Vm = new(Service, new NoFiles()); Model = new(Vm); Window = new() { Width = width, Height = 800, Content = Shell }; }
        internal static async Task<Host> OpenAsync(double width, bool useFactory = true)
        {
            var h = new Host(width); Task? refresh = null, open = null;
            try
            {
                refresh = h.Vm.RefreshCommand.ExecuteAsync(null); await refresh;
                h.Vm.ProjectChoice = h.Service.Project; open = h.Vm.OpenProjectCommand.ExecuteAsync(null); await open;
                h.Shell.PublishSource(h.Model, moduleViewFactory: useFactory ? Aquavelle.UI.ViewLocator.CreateOwnedModule : null);
                h.Window.Show(); Settle(h.Window); Assert.True(h.Frame.IsLayoutCurrent);
                if (useFactory) Assert.Same(h.Vm, h.View.DataContext);
                return h;
            }
            catch (Exception first) { await Finish(h, first, refresh, open); throw; }
        }
        internal void LayoutBoundary() { Window.Height += 1; Settle(Window); Assert.True(Frame.IsLayoutCurrent); }
    }
    private sealed class Model : WorkspaceShellViewModel
    {
        internal Model(LocalWorkspaceViewModel local) : base(new AppearanceViewModel(new Preferences(), new ManualVisualEnvironment()))
        {
            Modules = [new("workspace", "Local", "Local original", local, "project"),
                new("other", "Other", "Other original", new TextBlock { Text = "Other" }, "home")];
            Assistant = new AssistantPanelViewModel(new AquavelleAssistant(new CapabilityRegistry([]))); SelectedModule = Modules[0];
        }
        public override string ProductLabel => "Local command source fixture";
        public override string ContextLabel => "No production local data";
    }
    private sealed class Preferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class Store : ILocalWorkspaceService
    {
        internal LocalProjectDto Project { get; } = new(Guid.NewGuid(), "Original local A", "", DateTime.UnixEpoch, DateTime.UnixEpoch);
        internal bool HoldDelete { get; set; }
        private bool deleted;
        internal List<Guid> Deletes { get; } = [];
        internal TaskCompletionSource DeleteEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task? LastDeleteTask { get; private set; }
        internal void ReleaseDelete() { if (Deletes.Count != 0) deleted = true; release.TrySetResult(); }
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LocalProjectDto>>(deleted ? [] : [Project]);
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>([]);
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalAttachmentDto>>([]);
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default)
        {
            Deletes.Add(id); LastDeleteTask = HoldDelete ? release.Task : Task.CompletedTask;
            if (!HoldDelete) deleted = true; DeleteEntered.TrySetResult(); return LastDeleteTask;
        }
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException("This flow selects a project.");
        public Task DeleteAttachmentAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException("This flow selects a project.");
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default) => throw new NotSupportedException("No save belongs to these actions.");
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool completed, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string name, string type, Stream stream, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid id, Stream stream, CancellationToken ct = default) => throw new NotSupportedException();
    }
    private sealed class NoFiles : ILocalAttachmentFiles
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string name, Stream stream, CancellationToken ct = default) => throw new NotSupportedException();
    }
}

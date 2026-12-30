// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Input;
using Aquavelle.Synthetic.Desktop;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Preview;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Preview;

// Actual generated product views and public head owner; fictional memory services only.
// These source cases do not certify production storage, native packaging or whole-App readiness.
public sealed class SyntheticPreviewHeadTests
{
    private static readonly string[] LocalNames = ["OpenProject", "NewProject", "Refresh", "RequestDeleteProject",
        "ConfirmDeleteProject", "CancelDeleteProject", "SaveProject", "DiscardProject", "CheckSavedCreate", "ContinueSavedCreate", "CreateNewAfterCheck", "PrepareWatchCopy", "SendWatchCopy", "CancelWatchCopy", "EditEntry", "NewEntry",
        "RequestDeleteEntry", "ConfirmDeleteEntry", "CancelDelete", "SaveEntry", "DiscardEntry", "Attach",
        "ExportAttachment", "RequestDeleteAttachment", "ConfirmDeleteAttachment", "CancelDeleteAttachment"];

    [AvaloniaFact]
    public async Task AllTwentyFourActualTargetsAreClosedAndWrappedBeforeTheFirstSourcePublication()
    {
        var h = new Host(); Exception? first = null; EventHandler? changed = null;
        try
        {
            Assert.Null(h.Welcome.DataContext); Assert.Null(h.Local.DataContext);
            Assert.Null(h.Welcome.Parent); Assert.Null(h.Local.Parent);
            foreach (var button in h.Targets()) { Assert.Null(button.Command); Assert.Null(button.CommandParameter); }
            var publications = 0;
            changed = (_, _) =>
            {
                publications++;
                var targets = h.Targets(); Assert.Equal(27, targets.Length);
                var receivers = h.Receivers(); Assert.Equal(27, receivers.Length);
                for (var index = 0; index < targets.Length; index++)
                {
                    var wrapper = Assert.IsType<PresentationCommandSlot>(targets[index].Command);
                    Assert.Same(receivers[index], wrapper); Assert.Null(targets[index].CommandParameter);
                    Assert.False(wrapper.CanExecute(null));
                }
                Assert.Same(h.Session.Welcome, h.Welcome.DataContext); Assert.Null(h.Local.DataContext);
            };
            h.Welcome.DataContextChanged += changed;
            Assert.True(h.Window.Prepare()); Assert.Equal(1, publications);
            Assert.Same(h.Session.Local, h.Local.DataContext);
            foreach (var button in h.Targets()) Assert.False(button.Command!.CanExecute(null));
            Assert.Null(h.Session.OriginalProfileStartupTask); Assert.Null(h.Session.OriginalLocalStartupTask);
        }
        catch (Exception error) { first = error; }
        finally { if (changed is not null) h.Welcome.DataContextChanged -= changed; await h.FinishAsync(first); }
    }

    [AvaloniaFact]
    public async Task CurrentAttachedStockButtonsKeepOriginalTasksAndRecoverFixedAvailabilityAfterGlobalReset()
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            Assert.True(h.Session.Profile.IsReady); Assert.True(h.Shell.IsLayoutCurrent);
            Assert.False(h.Welcome.IsVisible); Assert.True(h.Shell.IsVisible);
            var open = h.LocalButton("OpenProject"); var original = h.Session.Local.OpenProjectCommand;
            var wrapper = Assert.IsType<PresentationCommandSlot>(open.Command); Assert.NotSame(original, wrapper);
            h.Session.Local.ProjectChoice = h.Session.Local.Projects[0]; h.LayoutBoundary();
            Assert.True(open.IsEffectivelyEnabled); Assert.True(wrapper.CanExecute(null));
            new ButtonAutomationPeer(open).Invoke(); h.RetainEnteredWork();
            var actual = original.ExecutionTask; Assert.NotNull(actual); await actual!; h.LayoutBoundary();
            Assert.NotNull(h.Session.Local.CurrentProject); Assert.Equal(2, h.Session.Local.Entries.Count);
            Assert.Same(actual, original.ExecutionTask); Assert.True(actual!.IsCompletedSuccessfully);
            h.Session.Local.EntryChoice = h.Session.Local.Entries.First(entry => entry.Kind == Aquavelle.Domain.Enums.WorkspaceEntryKind.Note);
            h.LayoutBoundary(); var edit = h.LocalButton("EditEntry"); Assert.True(edit.IsEffectivelyEnabled);
            new ButtonAutomationPeer(edit).Invoke(); h.RetainEnteredWork();
            var editTask = h.Session.Local.EditEntryCommand.ExecutionTask; Assert.NotNull(editTask); await editTask!; h.LayoutBoundary();
            Assert.True(h.Session.Local.HasSavedEntry); Assert.Single(h.Session.Local.Attachments);
            h.Session.Local.AttachmentChoice = h.Session.Local.Attachments[0]; h.LayoutBoundary();
            var pickerBefore = h.Session.Local.SelectedInputWork;
            var attachBefore = h.Session.Local.AttachCommand.ExecutionTask; var exportBefore = h.Session.Local.ExportAttachmentCommand.ExecutionTask;
            Assert.Null(pickerBefore); Assert.Null(attachBefore); Assert.Null(exportBefore);
            foreach (var name in new[] { "Attach", "ExportAttachment" })
            {
                var unavailable = h.LocalButton(name); var closed = Assert.IsType<PresentationCommandSlot>(unavailable.Command);
                Assert.True(unavailable.IsEffectivelyVisible); Assert.False(unavailable.IsEffectivelyEnabled);
                Assert.False(closed.CanExecute(null)); closed.Execute(null);
            }
            Assert.Same(pickerBefore, h.Session.Local.SelectedInputWork);
            Assert.Same(attachBefore, h.Session.Local.AttachCommand.ExecutionTask); Assert.Same(exportBefore, h.Session.Local.ExportAttachmentCommand.ExecutionTask);
            var discard = h.LocalButton("DiscardProject"); var discardSlot = Assert.IsType<PresentationCommandSlot>(discard.Command);
            h.Session.Local.ProjectTitle = "Synthetic edited title"; h.LayoutBoundary();
            Assert.True(discard.IsEffectivelyEnabled); Assert.True(discardSlot.CanExecute(null));
            var notifications = 0; EventHandler availability = (_, _) => notifications++;
            discardSlot.CanExecuteChanged += availability;
            var global = false;
            System.ComponentModel.PropertyChangedEventHandler feedback = (_, args) =>
            {
                if (!string.IsNullOrEmpty(args.PropertyName) || global) return;
                global = true; h.Session.Local.Message = "Synthetic later feedback";
            };
            h.Session.Local.PropertyChanged += feedback;
            try
            {
                new ButtonAutomationPeer(discard).Invoke(); h.LayoutBoundary();
                Assert.True(global); Assert.False(h.Session.Local.HasProjectDraft);
                Assert.Equal("Synthetic later feedback", h.Session.Local.Message);
                Assert.Same(discardSlot, discard.Command); Assert.False(discard.IsEffectivelyEnabled);
                Assert.True(notifications > 0); // Original settled owner forwards the real global availability change.
            }
            finally { h.Session.Local.PropertyChanged -= feedback; discardSlot.CanExecuteChanged -= availability; }
            var ancestor = Assert.IsAssignableFrom<Control>(open.FindAncestorOfType<InputElement>());
            ancestor.IsEnabled = false; h.LayoutBoundary(); Assert.False(wrapper.CanExecute(null));
            ancestor.IsEnabled = true; h.LayoutBoundary();
            Assert.Same(wrapper, open.Command); Assert.True(open.IsEffectivelyEnabled); Assert.True(wrapper.CanExecute(null));
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaFact]
    public async Task HiddenDisabledWrongParameterAndRetiredSourceCannotEnterTheOriginalAction()
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Session.Local.ProjectChoice = h.Session.Local.Projects[0];
            var button = h.LocalButton("RequestDeleteProject"); var slot = Assert.IsType<PresentationCommandSlot>(button.Command);
            h.LayoutBoundary(); Assert.True(slot.CanExecute(null));
            var wrong = new object(); Assert.False(slot.CanExecute(wrong)); slot.Execute(wrong);
            Assert.False(h.Session.Local.IsProjectDeleteOpen);
            button.IsVisible = false; h.LayoutBoundary(); Assert.False(slot.CanExecute(null)); slot.Execute(null);
            button.IsVisible = true; button.IsEnabled = false; h.LayoutBoundary(); Assert.False(slot.CanExecute(null)); slot.Execute(null);
            button.IsEnabled = true; h.LayoutBoundary(); Assert.True(slot.CanExecute(null));
            h.Shell.AssistantIsOpen = true; Assert.False(h.Shell.IsLayoutCurrent);
            Assert.False(slot.CanExecute(null)); slot.Execute(null); // Real input retired the old physical layout.
            h.Shell.AssistantIsOpen = false; h.LayoutBoundary(); Assert.True(slot.CanExecute(null));
            Assert.False(h.Session.Local.IsProjectDeleteOpen);
            var oldSource = h.Local.DataContext; h.Local.DataContext = new object();
            Assert.False(slot.CanExecute(null)); slot.Execute(null); Assert.False(h.Session.Local.IsProjectDeleteOpen);
            h.LayoutBoundary(); var failure = Assert.IsAssignableFrom<Exception>(h.Window.PresentationFailure); h.Expected.Add(failure);
            h.Local.DataContext = oldSource; h.LayoutBoundary(); // Actual B -> A cannot reopen the failed owner.
            Assert.False(slot.CanExecute(null)); slot.Execute(null); Assert.False(h.Session.Local.IsProjectDeleteOpen);
            Assert.False(h.Window.Prepare());
            Assert.False(Assert.IsType<PresentationCommandSlot>(h.Receivers()[0]).CanExecute(null)); // Retired Welcome as well.
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ActualCommandSetterOrDataContextCallbackCanCloseBeforeAnyRawCommandExposure(bool sourceCallback)
    {
        var h = new Host(); Exception? first = null; var fired = false;
        EventHandler? source = null; EventHandler<AvaloniaPropertyChangedEventArgs>? target = null;
        try
        {
            if (sourceCallback)
            {
                source = (_, _) => { if (fired) return; fired = true; h.Window.RequestClose(); };
                h.Welcome.DataContextChanged += source;
            }
            else
            {
                var button = h.Targets()[0];
                target = (_, args) =>
                {
                    if (args.Property != Button.CommandProperty || button.Command is not PresentationCommandSlot wrapper || fired) return;
                    fired = true; Assert.Same(h.Receivers()[0], wrapper); Assert.False(wrapper.CanExecute(null));
                    Assert.Null(h.Welcome.DataContext); Assert.Null(h.Local.DataContext); h.Window.RequestClose();
                };
                button.PropertyChanged += target;
            }
            Assert.False(h.Window.Prepare()); Assert.True(fired);
            Assert.Null(h.Session.OriginalProfileStartupTask); Assert.Null(h.Session.OriginalLocalStartupTask);
            Assert.False(h.Window.Prepare());
            if (h.Window.PresentationFailure is { } failure) h.Expected.Add(failure);
            foreach (var button in h.Targets())
                if (button.Command is { } retained) { Assert.IsType<PresentationCommandSlot>(retained); Assert.False(retained.CanExecute(null)); }
        }
        catch (Exception error) { first = error; }
        finally
        {
            if (source is not null) h.Welcome.DataContextChanged -= source;
            if (target is not null) h.Targets()[0].PropertyChanged -= target;
            await h.FinishAsync(first);
        }
    }

    [AvaloniaFact]
    public async Task PartialSourceFailureRetainsOriginalGraphAndFirstFailureWithoutLayoutOrPrepareRetry()
    {
        var h = new Host(); Exception? first = null;
        var original = new InvalidOperationException("original synthetic DataContext observer");
        EventHandler failure = (_, _) => throw original;
        try
        {
            var local = h.Local; h.Local.DataContextChanged += failure;
            Assert.False(h.Window.Prepare());
            var retained = Assert.IsAssignableFrom<Exception>(h.Window.PresentationFailure);
            Assert.Same(original, First(retained)); h.Expected.Add(retained);
            var slots = Private<PresentationCommandSlot[]>(h.Window, "_localSlots");
            var scope = Private<PresentationCommandScope>(h.Window, "_localScope");
            Assert.True(scope.IsCleanupHeld); Assert.All(slots, slot => Assert.NotNull(slot));
            Assert.False(h.Window.Prepare()); h.Window.Start(); Settle(h.Window);
            Assert.Same(retained, h.Window.PresentationFailure); Assert.Same(local, h.Local);
            Assert.Same(slots, Private<PresentationCommandSlot[]>(h.Window, "_localSlots"));
            Assert.Same(scope, Private<PresentationCommandScope>(h.Window, "_localScope"));
            Assert.All(slots, slot => Assert.False(slot.CanExecute(null)));
            Assert.Null(h.Session.OriginalProfileStartupTask); Assert.Null(h.Session.OriginalLocalStartupTask);
        }
        catch (Exception error) { first = error; }
        finally { h.Local.DataContextChanged -= failure; await h.FinishAsync(first); }
    }

    [AvaloniaFact]
    public async Task DistinctHeadConstructsOnlyItsExplicitMemoryServicesAndNeverResolvesTheProductionHead()
    {
        var h = new Host(); Exception? first = null;
        try
        {
            var head = typeof(SyntheticPreviewWindow).Assembly;
            Assert.DoesNotContain(head.GetReferencedAssemblies(), reference => reference.Name is "Aquavelle.Infrastructure" or "Aquavelle.Platform.Desktop");
            Assert.Equal("Aquavelle.Synthetic.Desktop", head.GetName().Name);
            foreach (var value in new[] { Private<object>(h.Window, "_memory"), Private<object>(h.Session.Profile, "_database"),
                Private<object>(h.Session.Profile, "_profiles"), Private<object>(h.Session.Profile, "_accessibility"),
                Private<object>(h.Session.Local, "service"), Private<object>(h.Session.Local, "files") })
                Assert.Same(head, value.GetType().Assembly);
            var banner = h.Window.FindControl<TextBlock>("SyntheticBanner"); Assert.NotNull(banner);
            Assert.Contains("SYNTHETIC PREVIEW", banner!.Text); Assert.Contains("No real profile", banner.Text);
            Assert.Empty(h.Session.Local.Projects); Assert.False(h.Session.Profile.IsReady);
            Assert.Null(h.Session.OriginalAppearanceStartupTask); Assert.Null(h.Session.OriginalProfileStartupTask);
            Assert.Null(h.Session.OriginalLocalStartupTask); Assert.Null(h.Session.OriginalStopTask);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaFact]
    public async Task SyntheticPreviewRetainsFirstPresentationFailureThenAllowsExplicitWindowCloseWithoutForceQuit()
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        var closed = 0; h.Window.Closed += (_, _) => closed++;
        try
        {
            h.Local.DataContext = new object(); h.LayoutBoundary();
            var failure = Assert.IsAssignableFrom<Exception>(h.Window.PresentationFailure); h.Expected.Add(failure);

            h.Window.Close(); Dispatcher.UIThread.RunJobs();
            var closeTask = Assert.IsAssignableFrom<Task>(h.Window.OriginalCloseTask);
            var observation = Assert.IsAssignableFrom<Task>(h.Window.OriginalCloseObservationTask);
            await observation.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            Assert.False(h.Window.ExitAllowed); Assert.Equal(0, closed); Assert.True(h.Window.IsVisible);
            Assert.Same(failure, h.Window.PresentationFailure);

            h.Window.RequestClose(); Dispatcher.UIThread.RunJobs();
            Assert.Same(closeTask, h.Window.OriginalCloseTask); Assert.Same(observation, h.Window.OriginalCloseObservationTask);
            Assert.False(h.Window.ExitAllowed); Assert.Equal(0, closed);

            var sw = Stopwatch.StartNew(); h.Window.Close(); sw.Stop();
            Assert.True(sw.ElapsedMilliseconds < 200, $"Expected clean synthetic close in < 200 ms, took {sw.ElapsedMilliseconds} ms.");
            Assert.True(h.Window.ExitAllowed); Assert.Equal(1, closed); Assert.False(h.Window.IsVisible);
            Assert.Same(failure, h.Window.PresentationFailure); Assert.Same(closeTask, h.Window.OriginalCloseTask);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaFact]
    public async Task SyntheticApplicationRetainsFirstFailureThenAllowsExplicitShutdownRequestedQuitWithoutForceQuit()
    {
        using var desktop = new ClassicDesktopStyleApplicationLifetime();
        var exits = 0; desktop.Exit += (_, _) => exits++;
        var synthetic = new SyntheticApplication { ApplicationLifetime = desktop };
        synthetic.OnFrameworkInitializationCompleted();
        var window = Assert.IsType<SyntheticPreviewWindow>(desktop.MainWindow);
        var session = Private<SyntheticPreviewSession>(window, "_session");
        var local = Private<Control>(window, "_local");
        window.Show(); Settle(window);
        Exception? first = null; Exception? failure = null;
        try
        {
            await window.OriginalStartupObservationTask; Settle(window);
            await window.OriginalWelcomeAttachmentTask; await window.OriginalLocalAttachmentTask; Settle(window);
            Assert.Null(window.PresentationFailure);

            local.DataContext = new object(); window.Height += 1; Settle(window);
            failure = Assert.IsAssignableFrom<Exception>(window.PresentationFailure);

            Assert.False(desktop.TryShutdown()); Dispatcher.UIThread.RunJobs();
            var closeTask = Assert.IsAssignableFrom<Task>(window.OriginalCloseTask);
            var observation = Assert.IsAssignableFrom<Task>(window.OriginalCloseObservationTask);
            await observation.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            Assert.False(window.ExitAllowed); Assert.Equal(0, exits); Assert.True(window.IsVisible);
            Assert.Same(failure, window.PresentationFailure);

            var sw = Stopwatch.StartNew(); Assert.True(desktop.TryShutdown()); sw.Stop();
            Assert.True(sw.ElapsedMilliseconds < 200, $"Expected clean Cmd+Q/ShutdownRequested exit in < 200 ms, took {sw.ElapsedMilliseconds} ms.");
            Assert.True(window.ExitAllowed); Assert.Equal(1, exits);
            Assert.Same(failure, window.PresentationFailure); Assert.Same(closeTask, window.OriginalCloseTask);
        }
        catch (Exception error) { first = error; }
        finally
        {
            var cleanup = new PresentationCleanup(first);
            if (window.IsVisible) cleanup.Attempt(window.Hide);
            foreach (var task in new[] { window.OriginalStartupObservationTask, window.OriginalWelcomeAttachmentTask,
                window.OriginalLocalAttachmentTask, window.OriginalCloseTask, window.OriginalCloseObservationTask, session.OriginalStopTask })
            {
                if (task is null) continue;
                try { await task; }
                catch (Exception error) when (failure is not null && ReferenceEquals(First(error), failure)) { }
                catch (Exception error) { cleanup.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
            }
            cleanup.ThrowIfFailed();
        }
    }

    private static Exception First(Exception error) => error is AggregateException aggregate ? First(aggregate.InnerExceptions[0]) : error;
    private static T Private<T>(object owner, string name) where T : class => Assert.IsAssignableFrom<T>(
        owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(owner)
            ?? throw new InvalidOperationException("Missing exact original fixture receiver: " + name));
    private static void Settle(Window window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }

    private sealed class Host
    {
        internal SyntheticPreviewWindow Window { get; } = SyntheticPreviewWindow.CreateMemoryOnly();
        internal SyntheticPreviewSession Session => Private<SyntheticPreviewSession>(Window, "_session");
        internal Control Welcome => Private<Control>(Window, "_welcome");
        internal Control Local => Private<Control>(Window, "_local");
        internal AdaptiveShell Shell => Private<AdaptiveShell>(Window, "_shell");
        internal HashSet<Exception> Expected { get; } = new(ReferenceEqualityComparer.Instance);
        private readonly List<Task?> _tasks = [];
        private readonly List<LocalWorkspaceViewModel.LocalSaveOperation> _saves = [];
        private readonly List<LocalWorkspaceViewModel.LocalDeleteOperation> _deletes = [];
        internal Button LocalButton(string name) => Local.FindControl<Button>(name + "Action")
            ?? throw new InvalidOperationException("Missing generated exact target: " + name);
        internal Button[] Targets() => [Welcome.FindControl<Button>("InitializeProfileAction")
            ?? throw new InvalidOperationException("Missing generated Welcome target."), .. LocalNames.Select(LocalButton)];
        internal PresentationCommandSlot[] Receivers() => [.. Private<PresentationCommandSlot[]>(Window, "_welcomeSlots"),
            .. Private<PresentationCommandSlot[]>(Window, "_localSlots")];
        internal void LayoutBoundary() { Window.Height += 1; Settle(Window); }
        internal static async Task<Host> OpenAsync()
        {
            var h = new Host();
            try
            {
                Assert.True(h.Window.Prepare()); h.Window.Show(); Settle(h.Window);
                h.Window.Start(); h.RetainEnteredWork(); await h.Window.OriginalStartupObservationTask; Settle(h.Window);
                await h.Window.OriginalWelcomeAttachmentTask; await h.Window.OriginalLocalAttachmentTask; Settle(h.Window);
                Assert.Null(h.Window.PresentationFailure); Assert.Equal(2, h.Session.Local.Projects.Count); return h;
            }
            catch (Exception first) { await h.FinishAsync(first); throw; }
        }
        internal void RetainEnteredWork()
        {
            var vm = Session.Local; var save = vm.LastSaveOperation; var delete = vm.LastDeleteOperation;
            if (save is not null && !_saves.Contains(save)) _saves.Add(save);
            if (delete is not null && !_deletes.Contains(delete)) _deletes.Add(delete);
            _tasks.AddRange([Window.OriginalStartupObservationTask, Window.OriginalWelcomeAttachmentTask, Window.OriginalLocalAttachmentTask,
                Session.OriginalStartupTask, Session.OriginalProfileStartupTask, Session.OriginalAppearanceStartupTask, Session.OriginalLocalStartupTask,
                Session.Profile.InitializeCommand.ExecutionTask, Session.Profile.SaveCommand.ExecutionTask,
                vm.RefreshCommand.ExecutionTask, vm.OpenProjectCommand.ExecutionTask, vm.SaveProjectCommand.ExecutionTask,
                vm.CheckSavedCreateCommand.ExecutionTask, vm.CreateNewAfterCheckCommand.ExecutionTask,
                vm.LastSavedCreateCheck?.ActualFullTask, vm.LastSavedCreateCheck?.WorkerTask, vm.LastSavedCreateCheck?.OriginalReadTask,
                vm.EditEntryCommand.ExecutionTask, vm.SaveEntryCommand.ExecutionTask, vm.ConfirmDeleteProjectCommand.ExecutionTask,
                vm.ConfirmDeleteEntryCommand.ExecutionTask, vm.ConfirmDeleteAttachmentCommand.ExecutionTask,
                vm.AttachCommand.ExecutionTask, vm.ExportAttachmentCommand.ExecutionTask, vm.SelectedInputWork?.UseTask]);
        }
        internal async Task FinishAsync(Exception? first)
        {
            // Capture every actual entered owner before Close seals/clears latest caches, even after an Invoke/assertion throws.
            RetainEnteredWork(); var selected = Session.Local.SelectedInputWork;
            var cleanup = new PresentationCleanup(first); var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            var seen = new HashSet<Exception>(Expected, ReferenceEqualityComparer.Instance); if (first is not null) seen.Add(first);
            cleanup.Attempt(Window.RequestClose);
            _tasks.AddRange([Window.OriginalCloseTask, Window.OriginalCloseObservationTask, Session.OriginalStopTask]);
            async Task Join(Task? task)
            {
                if (task is null || !joined.Add(task)) return;
                try { await task; }
                catch (Exception error) { if (seen.Add(error)) cleanup.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
            }
            foreach (var task in _tasks) await Join(task);
            foreach (var work in _saves) { await Join(work.ActualFullTask); await Join(work.ActualServiceTask); await Join(work.OriginalServiceTask); }
            foreach (var work in _deletes) { await Join(work.ActualFullTask); await Join(work.AdmissionTask); await Join(work.WorkerTask); await Join(work.UnderlyingServiceTask); }
            await Join(selected?.PickerTask); await Join(selected?.BodyTask); await Join(selected?.RequestTask);
            // An intentionally failed owner remains failed; hide only the test window, without forcing ExitAllowed/retrying its graph.
            if (Window.IsVisible) cleanup.Attempt(Window.Hide);
            cleanup.ThrowIfFailed();
        }
    }
}

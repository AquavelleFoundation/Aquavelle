// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Assistant.Core;
using Aquavelle.Presentation.Assistant;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Presentation.Shell;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;
using AdaptiveShell = Innvt.Framework.Avalonia.Controls.AdaptiveShell;
using ShellPanePresentation = Innvt.Framework.Avalonia.Controls.ShellPanePresentation;

namespace Aquavelle.UI.Tests.Presentation;

public sealed class LocalAssistantCancelPublicationTests
{
    [AvaloniaTheory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task CurrentCancelUsesTheOriginalRunningTaskAndAnOldClosedVisitCannotCancelAfterReopen(double width)
    {
        var gate = new OriginalAction(); var model = new Model(gate); var shell = new WorkspaceShell();
        var window = new Window { Content = shell, Width = width, Height = 800 }; Task? actual = null;
        var command = model.Assistant.Actions[0].ExecuteCommand; Exception? first = null;
        try
        {
            shell.PublishSource(model); window.Show(); Settle(window);
            model.OpenAssistantCommand.Execute(null); Settle(window);
            var panel = Assert.Single(shell.GetVisualDescendants().OfType<AssistantPanel>());
            model.Assistant.SearchText = "Retained local action query";
            actual = command.ExecuteAsync(null);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); Settle(window);
            Assert.True(model.Assistant.IsRunning); Assert.False(actual.IsCompleted); Assert.Same(actual, command.ExecutionTask);
            var target = panel.FindControl<Button>("CancelLocalAction")!;
            var old = Assert.IsType<PresentationCommandSlot>(target.Command);
            Assert.True(target.IsEffectivelyVisible); Assert.True(target.IsEffectivelyEnabled); Assert.Null(target.CommandParameter);
            Assert.True(old.CanExecute(null));
            Assert.Equal(width < 1000 ? ShellPanePresentation.Overlay : ShellPanePresentation.Docked,
                shell.FindControl<AdaptiveShell>("ShellFrame")!.AssistantPresentation);
            model.CloseAssistantCommand.Execute(null); Settle(window);
            Assert.False(old.CanExecute(null)); old.Execute(null);
            Assert.False(gate.Token.IsCancellationRequested); Assert.False(actual.IsCompleted);
            model.OpenAssistantCommand.Execute(null); Settle(window);
            Assert.Same(panel, Assert.Single(shell.GetVisualDescendants().OfType<AssistantPanel>()));
            Assert.Equal("Retained local action query", model.Assistant.SearchText);
            var current = Assert.IsType<PresentationCommandSlot>(target.Command);
            Assert.NotSame(old, current); Assert.False(old.CanExecute(null)); old.Execute(null);
            Assert.False(gate.Token.IsCancellationRequested); Assert.True(current.CanExecute(null));
            new ButtonAutomationPeer(target).Invoke(); Settle(window);
            Assert.True(gate.Token.IsCancellationRequested); Assert.False(actual.IsCompleted); Assert.True(model.Assistant.IsRunning);
            gate.Returned.TrySetResult(CapabilityResult.Succeeded("Original receiver returned")); await actual; Settle(window);
            Assert.Same(actual, command.ExecutionTask); Assert.False(model.Assistant.IsRunning); Assert.Equal(1, gate.Calls);
        }
        catch (Exception error) { first = error; }
        finally
        {
            gate.Returned.TrySetResult(CapabilityResult.Succeeded("Original receiver released"));
            var failures = new PresentationCleanup(first); await Join(actual, command.ExecutionTask, failures, first);
            failures.Attempt(window.Close); failures.Attempt(model.Dispose); failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task NativeCancelClickCanRetireThePaneBeforeTheOriginalCancelAndStillLeavesTheRunningTaskOwned()
    {
        var gate = new OriginalAction(); var model = new Model(gate); var shell = new WorkspaceShell();
        var window = new Window { Content = shell, Width = 390, Height = 800 }; Task? actual = null;
        var command = model.Assistant.Actions[0].ExecuteCommand; Exception? first = null;
        try
        {
            shell.PublishSource(model); window.Show(); Settle(window); model.OpenAssistantCommand.Execute(null); Settle(window);
            var panel = Assert.Single(shell.GetVisualDescendants().OfType<AssistantPanel>());
            actual = command.ExecuteAsync(null);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); Settle(window);
            var target = panel.FindControl<Button>("CancelLocalAction")!;
            var old = Assert.IsType<PresentationCommandSlot>(target.Command); Assert.True(old.CanExecute(null));
            var entered = 0; EventHandler<RoutedEventArgs> close = (_, _) => { entered++; model.CloseAssistantCommand.Execute(null); };
            target.Click += close;
            try { new ButtonAutomationPeer(target).Invoke(); }
            finally { target.Click -= close; }
            Settle(window); Assert.Equal(1, entered); Assert.False(model.IsAssistantOpen);
            Assert.False(gate.Token.IsCancellationRequested); Assert.False(actual.IsCompleted); Assert.False(old.CanExecute(null));
            model.OpenAssistantCommand.Execute(null); Settle(window); old.Execute(null);
            Assert.Same(panel, Assert.Single(shell.GetVisualDescendants().OfType<AssistantPanel>()));
            Assert.False(gate.Token.IsCancellationRequested);
            Assert.True(Assert.IsType<PresentationCommandSlot>(target.Command).CanExecute(null));
            new ButtonAutomationPeer(target).Invoke(); Assert.True(gate.Token.IsCancellationRequested);
            Assert.False(actual.IsCompleted); gate.Returned.TrySetResult(CapabilityResult.Succeeded("Returned")); await actual;
            Assert.Equal(1, gate.Calls);
        }
        catch (Exception error) { first = error; }
        finally
        {
            gate.Returned.TrySetResult(CapabilityResult.Succeeded("Released")); var failures = new PresentationCleanup(first);
            await Join(actual, command.ExecutionTask, failures, first);
            failures.Attempt(window.Close); failures.Attempt(model.Dispose); failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task BorrowedOwnerReplacementCannotLetAnOldCancelAffectEitherOriginalOrNewRunningWork()
    {
        var oldGate = new OriginalAction(); var newGate = new OriginalAction(); var oldModel = new Model(oldGate); var currentModel = new Model(newGate);
        var shell = new WorkspaceShell(); var window = new Window { Content = shell, Width = 1440, Height = 800 };
        var oldCommand = oldModel.Assistant.Actions[0].ExecuteCommand; var currentCommand = currentModel.Assistant.Actions[0].ExecuteCommand;
        Task? oldTask = null; Task? currentTask = null; Exception? first = null;
        try
        {
            shell.PublishSource(oldModel); window.Show(); Settle(window); oldModel.OpenAssistantCommand.Execute(null); Settle(window);
            var panel = Assert.Single(shell.GetVisualDescendants().OfType<AssistantPanel>());
            oldTask = oldCommand.ExecuteAsync(null); await oldGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); Settle(window);
            var target = panel.FindControl<Button>("CancelLocalAction")!; var oldSlot = Assert.IsType<PresentationCommandSlot>(target.Command);
            Assert.True(oldSlot.CanExecute(null));
            shell.PublishSource(currentModel); Settle(window); currentModel.OpenAssistantCommand.Execute(null); Settle(window);
            currentTask = currentCommand.ExecuteAsync(null); await newGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); Settle(window);
            Assert.Same(panel, Assert.Single(shell.GetVisualDescendants().OfType<AssistantPanel>())); Assert.Same(currentModel.Assistant, panel.DataContext);
            Assert.False(oldSlot.CanExecute(null)); oldSlot.Execute(null);
            Assert.False(oldGate.Token.IsCancellationRequested); Assert.False(newGate.Token.IsCancellationRequested);
            Assert.False(oldTask.IsCompleted); Assert.False(currentTask.IsCompleted);
            Assert.True(Assert.IsType<PresentationCommandSlot>(target.Command).CanExecute(null));
            new ButtonAutomationPeer(target).Invoke();
            Assert.False(oldGate.Token.IsCancellationRequested); Assert.True(newGate.Token.IsCancellationRequested);
            Assert.False(oldTask.IsCompleted); Assert.False(currentTask.IsCompleted);
            oldGate.Returned.TrySetResult(CapabilityResult.Succeeded("Old returned")); newGate.Returned.TrySetResult(CapabilityResult.Succeeded("Current returned"));
            await oldTask; await currentTask; Assert.Same(oldTask, oldCommand.ExecutionTask); Assert.Same(currentTask, currentCommand.ExecutionTask);
        }
        catch (Exception error) { first = error; }
        finally
        {
            oldGate.Returned.TrySetResult(CapabilityResult.Succeeded("Old released")); newGate.Returned.TrySetResult(CapabilityResult.Succeeded("Current released"));
            var failures = new PresentationCleanup(first); await Join(oldTask, oldCommand.ExecutionTask, failures, first); await Join(currentTask, currentCommand.ExecutionTask, failures, first);
            failures.Attempt(window.Close); failures.Attempt(oldModel.Dispose); failures.Attempt(currentModel.Dispose); failures.ThrowIfFailed();
        }
    }

    private static async Task Join(Task? captured, Task? late, PresentationCleanup failures, Exception? first)
    {
        var tasks = new HashSet<Task>(ReferenceEqualityComparer.Instance); var errors = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        if (first is not null) errors.Add(first);
        foreach (var task in new[] { captured, late })
        {
            if (task is null || !tasks.Add(task)) continue;
            try { await task; }
            catch (Exception error) { if (errors.Add(error)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        }
    }
    private static void Settle(Window window) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    private sealed class OriginalAction
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<CapabilityResult> Returned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken Token { get; private set; }
        internal int Calls { get; private set; }
        internal Task<CapabilityResult> ExecuteAsync(CancellationToken ct)
        { Calls++; Token = ct; Entered.TrySetResult(); return Returned.Task; }
    }
    private sealed class Model : WorkspaceShellViewModel
    {
        internal Model(OriginalAction gate) : base(new AppearanceViewModel(new Preferences(), new ManualVisualEnvironment()))
        {
            Modules = [new("local", "Local", "Original local view", new TextBlock { Text = "Local" }, "home")];
            Assistant = new AssistantPanelViewModel(new AquavelleAssistant(new CapabilityRegistry([
                new DelegateCapabilityHandler(new("app.work", "Original local action", "One real held action"), () => CapabilityAvailability.Ready, gate.ExecuteAsync)])));
            SelectedModule = Modules[0];
        }
        public override string ProductLabel => "Original local publication fixture";
        public override string ContextLabel => "No provider or network";
    }
    private sealed class Preferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) => Task.CompletedTask;
    }
}

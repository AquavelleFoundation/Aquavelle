// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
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
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation.Peers;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Layout;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aquavelle.UI.Tests.Presentation;

// These are real product shell/owner calls. No generated command or shared-slot implementation is copied here.
public sealed class WorkspaceCommandPublicationTests
{
    [AvaloniaTheory]
    [InlineData(390)]
    [InlineData(1100)]
    public void CurrentShellNavigationAndAssistantUseTheOriginalLocalOperations(double width)
    {
        var host = new ShellHost(); Exception? first = null;
        try
        {
            host.Open(width);
            Assert.True(host.Frame.IsLayoutCurrent);
            var navigation = Assert.IsAssignableFrom<ICommand>(host.Navigation.ActivateCommand);
            Assert.True(navigation.CanExecute("second"));
            navigation.Execute("second"); Settle(host.Window);
            Assert.Same(host.Model.Modules[1], host.Model.SelectedModule);
            Assert.False(navigation.CanExecute("first")); // This exact publication retired with the original source setter.
            var entry = Find<Button>(host.Shell, width < 500 ? "CompactAssistantEntry" : "AssistantEntry");
            var open = Assert.IsAssignableFrom<ICommand>(entry.Command);
            Assert.True(open.CanExecute(entry.CommandParameter));
            Assert.True(entry.IsEffectivelyEnabled); // Actual stock Button cache, not only a direct slot query.
            new ButtonAutomationPeer(entry).Invoke(); Settle(host.Window);
            Assert.True(host.Model.IsAssistantOpen);
            Assert.Equal(ShellPanePresentation.Overlay, host.Frame.AssistantPresentation);
            Assert.False(Assert.IsAssignableFrom<ICommand>(host.Navigation.ActivateCommand).CanExecute("first"));
            var close = Assert.IsAssignableFrom<ICommand>(host.Frame.CloseAssistantOverlayCommand);
            Assert.True(close.CanExecute(null)); close.Execute(null); Settle(host.Window);
            Assert.False(host.Model.IsAssistantOpen);
            Assert.True(Assert.IsAssignableFrom<ICommand>(host.Navigation.ActivateCommand).CanExecute("first"));
        }
        catch (Exception error) { first = error; }
        Finish(first, host);
    }

    [AvaloniaTheory]
    [InlineData("SelectedModule", false)]
    [InlineData("SelectedModule", true)]
    [InlineData("BodyFontSize", false)]
    [InlineData("TextFlowDirection", false)]
    [InlineData("IsAssistantOpen", false)]
    public void OriginalChangingObserverCannotInvokeThePreviouslyPublishedCommands(string property, bool equal)
    {
        var host = new ShellHost(); Exception? first = null;
        PropertyChangingEventHandler? changing = null;
        try
        {
            host.Open(1100);
            var old = Assert.IsAssignableFrom<ICommand>(host.Navigation.ActivateCommand);
            var before = host.Model.SelectedModule; var callbacks = 0;
            changing = (_, args) =>
            {
                if (args.PropertyName != property) return;
                callbacks++;
                Assert.False(old.CanExecute("second")); old.Execute("second");
                Assert.Same(before, host.Model.SelectedModule);
            };
            host.Model.PropertyChanging += changing;
            switch (property)
            {
                case "SelectedModule": host.Model.SelectedModule = equal ? before : host.Model.Modules[1]; break;
                case "BodyFontSize": host.Model.BodyFontSize = 18; break;
                case "TextFlowDirection": host.Model.TextFlowDirection = Avalonia.Media.FlowDirection.RightToLeft; break;
                case "IsAssistantOpen": host.Model.IsAssistantOpen = true; break;
            }
            Settle(host.Window);
            Assert.Equal(equal ? 0 : 1, callbacks); // Original generator equality suppression is preserved.
            Assert.False(old.CanExecute("second")); // Even an equal attempt closed the old input cohort first.
            Assert.NotSame(old, host.Navigation.ActivateCommand);
        }
        catch (Exception error) { first = error; }
        finally { if (changing is not null) host.Model.PropertyChanging -= changing; }
        Finish(first, host);
    }

    [AvaloniaFact]
    public void PublicLayoutInputRetiresOldSlotsButPhysicalLayoutOutputsKeepTheRootClosePublication()
    {
        var host = new ShellHost(); Exception? first = null;
        try
        {
            host.Open(1100);
            var oldNavigation = Assert.IsAssignableFrom<ICommand>(host.Navigation.ActivateCommand);
            var originalClose = host.Frame.CloseAssistantOverlayCommand;
            host.Window.Width = 390; Settle(host.Window);
            Assert.True(host.Frame.IsLayoutCurrent); Assert.True(host.Model.IsCompact);
            Assert.Same(originalClose, host.Frame.CloseAssistantOverlayCommand); // No root clear/register/layout feedback loop.
            Assert.False(oldNavigation.CanExecute("second")); // Actual compact item projection has its own navigation child.
            var current = Assert.IsAssignableFrom<ICommand>(host.Navigation.ActivateCommand);
            host.Model.PublishLayoutState(true, NavigationLayout.BottomBar, false, 390, 1);
            Settle(host.Window);
            Assert.False(current.CanExecute("second"));
            Assert.NotSame(originalClose, host.Frame.CloseAssistantOverlayCommand); // Public arbitrary layout call is a new owner input.
            Assert.True(host.Frame.IsLayoutCurrent);
            Assert.True(Assert.IsAssignableFrom<ICommand>(host.Navigation.ActivateCommand).CanExecute("second"));
        }
        catch (Exception error) { first = error; }
        Finish(first, host);
    }

    [AvaloniaFact]
    public void OwnedLayoutOutputCanReceiveANewActualInputWithoutReopeningItsOlderCohort()
    {
        var host = new ShellHost(); Exception? first = null;
        PropertyChangedEventHandler? changed = null;
        try
        {
            host.Open(1100);
            var old = Assert.IsAssignableFrom<ICommand>(host.Navigation.ActivateCommand);
            var entered = false; ICommand? replacementClose = null;
            changed = (_, args) =>
            {
                if (entered || args.PropertyName != nameof(WorkspaceShellViewModel.IsCompact) || !host.Model.IsCompact) return;
                entered = true;
                host.Model.TextFlowDirection = Avalonia.Media.FlowDirection.RightToLeft;
                replacementClose = Assert.IsAssignableFrom<ICommand>(host.Frame.CloseAssistantOverlayCommand);
                Assert.False(old.CanExecute("second"));
            };
            host.Model.PropertyChanged += changed;
            host.Window.Width = 390; Settle(host.Window);
            Assert.True(entered); Assert.Equal(Avalonia.Media.FlowDirection.RightToLeft, host.Model.TextFlowDirection);
            Assert.True(host.Frame.IsLayoutCurrent);
            Assert.Same(replacementClose, host.Frame.CloseAssistantOverlayCommand);
            Assert.False(old.CanExecute("second"));
            Assert.True(Assert.IsAssignableFrom<ICommand>(host.Navigation.ActivateCommand).CanExecute("second"));
        }
        catch (Exception error) { first = error; }
        finally { if (changed is not null) host.Model.PropertyChanged -= changed; }
        Finish(first, host);
    }

    [AvaloniaFact]
    public void ReentrantSameSourceInputNeverRevivesTheQueuedOldNavigationCohort()
    {
        var host = new ShellHost(); Exception? first = null;
        PropertyChangedEventHandler? changed = null;
        try
        {
            host.Open(1100);
            var old = Assert.IsAssignableFrom<ICommand>(host.Navigation.ActivateCommand);
            var visited = false;
            changed = (_, args) =>
            {
                if (visited || args.PropertyName != nameof(WorkspaceShellViewModel.CurrentModule)) return;
                visited = true;
                host.Model.SelectedModule = host.Model.Modules[0]; // A -> B -> A inside B's actual Changed hook.
                Assert.False(old.CanExecute("second"));
            };
            host.Model.PropertyChanged += changed;
            var failure = Assert.Throws<InvalidOperationException>(() => host.Model.SelectedModule = host.Model.Modules[1]);
            Assert.Contains("callback is still entered", failure.Message);
            Settle(host.Window);
            Assert.True(visited); Assert.Same(host.Model.Modules[0], host.Model.SelectedModule);
            Assert.False(old.CanExecute("second"));
            // A genuinely reentrant Begin during an entered borrowed setter may hold cleanup; it is never auto-retried.
            var published = host.Navigation.ActivateCommand;
            if (published is not null) Assert.False(published.CanExecute("second"));
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => host.Model.Navigate("second")));
            Assert.Same(host.Model.Modules[1], host.Model.SelectedModule); // Held UI failure propagates, but the original setter still entered once.
        }
        catch (Exception error) { first = error; }
        finally { if (changed is not null) host.Model.PropertyChanged -= changed; }
        Finish(first, host);
    }

    [AvaloniaFact]
    public void OriginalSetterFaultStaysFirstAndNeverReexecutesItsBackingAssignmentOrOldCommand()
    {
        var host = new ShellHost(); Exception? first = null;
        PropertyChangingEventHandler? changing = null;
        try
        {
            host.Open(1100);
            var old = Assert.IsAssignableFrom<ICommand>(host.Navigation.ActivateCommand);
            var original = host.Model.SelectedModule; var failure = new InvalidOperationException("original changing");
            var calls = 0;
            changing = (_, args) =>
            {
                if (args.PropertyName != nameof(WorkspaceShellViewModel.SelectedModule)) return;
                calls++; throw failure;
            };
            host.Model.PropertyChanging += changing;
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => host.Model.SelectedModule = host.Model.Modules[1]));
            Assert.Equal(1, calls); Assert.Same(original, host.Model.SelectedModule);
            Assert.False(old.CanExecute("second")); old.Execute("second");
            Assert.Same(original, host.Model.SelectedModule);
            host.Model.PropertyChanging -= changing; changing = null;
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => host.Model.Navigate("second")));
            Assert.Same(host.Model.Modules[1], host.Model.SelectedModule); // No automatic UI retry can erase the held raw failure.
        }
        catch (Exception error) { first = error; }
        finally { if (changing is not null) host.Model.PropertyChanging -= changing; }
        Finish(first, host);
    }

    [AvaloniaFact]
    public void PartialActualButtonCommandPublicationRetainsFirstWithoutAutomaticLayoutRetry()
    {
        var host = new ShellHost(); var replacement = new TestWorkspace(); Exception? first = null;
        EventHandler<AvaloniaPropertyChangedEventArgs>? changed = null;
        Button? entry = null;
        try
        {
            host.Open(1100);
            var old = Assert.IsAssignableFrom<ICommand>(host.Navigation.ActivateCommand);
            entry = Find<Button>(host.Shell, "AssistantEntry");
            var failure = new InvalidOperationException("actual command target observer"); var entered = 0;
            changed = (_, args) =>
            {
                if (args.Property != Button.CommandProperty || entry.Command is null) return;
                entered++; throw failure;
            };
            entry.PropertyChanged += changed;
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => host.Model.SelectedModule = host.Model.Modules[1]));
            Assert.Equal(1, entered); Assert.Same(host.Model.Modules[1], host.Model.SelectedModule);
            Assert.False(old.CanExecute("first"));
            entry.PropertyChanged -= changed; changed = null;
            Settle(host.Window);
            Assert.Equal(1, entered);
            if (entry.Command is { } partial) Assert.False(partial.CanExecute(entry.CommandParameter));
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => host.Model.Navigate("first")));
            Assert.Same(host.Model.Modules[0], host.Model.SelectedModule); // Original domain setter entered despite held UI.
            var rootAssignments = 0;
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() =>
                host.Shell.PublishSource(replacement, () => rootAssignments++)));
            Assert.Equal(1, rootAssignments); Assert.Same(replacement, host.Shell.DataContext);
            Assert.True(replacement.Navigate("second")); // Refused B has no newly selected UI registration.
            Assert.Same(replacement.Modules[1], replacement.SelectedModule);
            Assert.False(old.CanExecute("first"));
        }
        catch (Exception error) { first = error; }
        finally { if (entry is not null && changed is not null) entry.PropertyChanged -= changed; }
        Finish(first, host, replacement);
    }

    [AvaloniaFact]
    public void UnknownEffectiveDataContextCannotAdmitAReplacementFromItsAfterEvent()
    {
        var host = new ShellHost(); var replacement = new TestWorkspace(); Exception? first = null;
        try
        {
            host.Open(1100);
            var old = Assert.IsAssignableFrom<ICommand>(host.Navigation.ActivateCommand);
            host.Shell.DataContext = replacement; Settle(host.Window);
            Assert.False(old.CanExecute("second"));
            Assert.False(host.Frame.IsEnabled);
            Assert.True(replacement.Navigate("second")); // Non-UI/local model remains usable.
            Assert.Same(replacement.Modules[1], replacement.SelectedModule);
            host.Shell.PublishSource(replacement); Settle(host.Window);
            Assert.True(host.Frame.IsLayoutCurrent);
            Assert.True(Assert.IsAssignableFrom<ICommand>(host.Navigation.ActivateCommand).CanExecute("first"));
        }
        catch (Exception error) { first = error; }
        Finish(first, host, replacement);
    }

    [AvaloniaFact]
    public void UnattachedSourceKeepsItsOriginalLocalSetterAndCompletesOnlyAfterActualAttachment()
    {
        var host = new ShellHost(); Exception? first = null;
        try
        {
            host.Prepare();
            Assert.True(host.Model.Navigate("second"));
            Assert.Same(host.Model.Modules[1], host.Model.SelectedModule);
            Assert.Null(host.Navigation.ActivateCommand);
            host.Open(1100);
            Assert.True(host.Frame.IsLayoutCurrent);
            Assert.True(Assert.IsAssignableFrom<ICommand>(host.Navigation.ActivateCommand).CanExecute("first"));
            host.Window.Content = null; Settle(host.Window);
            Assert.True(host.Model.Navigate("first")); // Detached pending UI cannot erase original navigation.
            host.Window.Content = host.Shell; Settle(host.Window);
            Assert.True(host.Frame.IsLayoutCurrent);
            Assert.True(Assert.IsAssignableFrom<ICommand>(host.Navigation.ActivateCommand).CanExecute("second"));
        }
        catch (Exception error) { first = error; }
        Finish(first, host);
    }

    [AvaloniaFact]
    public void EscapeRetainsTheOriginalBooleanAndLetsTheNextUnhandledEscapeBubble()
    {
        var host = new ShellHost(); Exception? first = null;
        try
        {
            host.Open(390);
            var open = Assert.IsAssignableFrom<ICommand>(Find<Button>(host.Shell, "CompactAssistantEntry").Command);
            open.Execute(null); Settle(host.Window);
            var close = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = host.Shell };
            host.Shell.RaiseEvent(close); Settle(host.Window);
            Assert.True(close.Handled); Assert.False(host.Model.IsAssistantOpen);
            var absent = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = host.Shell };
            host.Shell.RaiseEvent(absent);
            Assert.False(absent.Handled);
        }
        catch (Exception error) { first = error; }
        Finish(first, host);
    }

    [AvaloniaFact]
    public void ReplacingAnActualMainViewRetiresThePreviousPublisherAndItsLaterDetachCannotClearTheNewView()
    {
        var model = CreateMain();
        var firstWindow = new Window { Width = 1100, Height = 800 };
        var secondWindow = new Window { Width = 1100, Height = 800 }; Exception? first = null;
        try
        {
            var firstView = new MainView(model); firstWindow.Content = firstView;
            firstWindow.Show(); Settle(firstWindow);
            var firstShell = Find<WorkspaceShell>(firstView, "Workspace");
            var firstHome = Assert.Single(firstShell.GetVisualDescendants().OfType<Aquavelle.UI.Features.Home.HomeView>());
            var old = Assert.IsAssignableFrom<ICommand>(Find<Button>(firstHome, "OpenAppearanceAction").Command);
            var secondView = new MainView(model); secondWindow.Content = secondView;
            secondWindow.Show(); Settle(secondWindow);
            var secondShell = Find<WorkspaceShell>(secondView, "Workspace");
            var secondHome = Assert.Single(secondShell.GetVisualDescendants().OfType<Aquavelle.UI.Features.Home.HomeView>());
            var current = Assert.IsAssignableFrom<ICommand>(Find<Button>(secondHome, "OpenAppearanceAction").Command);
            Assert.False(old.CanExecute(null));
            firstWindow.Content = null; Settle(firstWindow); Settle(secondWindow);
            Assert.True(current.CanExecute(null));
            current.Execute(null); Settle(secondWindow);
            Assert.Equal("appearance", model.SelectedModule!.Id);
        }
        catch (Exception error) { first = error; }
        var cleanup = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
        cleanup.Attempt(firstWindow.Close); cleanup.Attempt(secondWindow.Close); cleanup.Attempt(model.Dispose);
        cleanup.ThrowIfFailed();
    }

    [AvaloniaTheory]
    [InlineData(390)]
    [InlineData(1100)]
    public void ActualFixedButtonKeepsOwnAndNearestAncestorPolicyAcrossSafeLayoutRefresh(double width)
    {
        var host = new ShellHost(); Exception? first = null;
        try
        {
            host.Open(width);
            var entry = Find<Button>(host.Shell, width < 500 ? "CompactAssistantEntry" : "AssistantEntry");
            var ancestor = Assert.IsAssignableFrom<Control>(entry.FindAncestorOfType<InputElement>());
            var open = Assert.IsAssignableFrom<ICommand>(entry.Command);
            var closeInput = host.Frame.CloseAssistantOverlayCommand;
            Assert.True(entry.IsEffectivelyEnabled); Assert.True(ancestor.IsEffectivelyEnabled);
            entry.IsEnabled = false; // A genuine target policy input, never a command-cache write.
            host.Window.Height += 1; Settle(host.Window);
            Assert.False(entry.IsEffectivelyEnabled); Assert.False(open.CanExecute(entry.CommandParameter));
            open.Execute(entry.CommandParameter); Assert.False(host.Model.IsAssistantOpen);
            Assert.Same(closeInput, host.Frame.CloseAssistantOverlayCommand);
            entry.IsEnabled = true;
            host.Window.Height += 1; Settle(host.Window);
            Assert.True(entry.IsEffectivelyEnabled); Assert.True(open.CanExecute(entry.CommandParameter));
            ancestor.IsEnabled = false; // The actual nearest visual InputElement parent must still refuse.
            host.Window.Height += 1; Settle(host.Window);
            Assert.True(entry.IsEnabled); Assert.False(entry.IsEffectivelyEnabled);
            Assert.False(open.CanExecute(entry.CommandParameter)); open.Execute(entry.CommandParameter);
            Assert.False(host.Model.IsAssistantOpen); Assert.Same(closeInput, host.Frame.CloseAssistantOverlayCommand);
            ancestor.IsEnabled = true;
            host.Window.Height += 1; Settle(host.Window);
            Assert.True(entry.IsEffectivelyEnabled); Assert.True(open.CanExecute(entry.CommandParameter));
            Assert.Same(closeInput, host.Frame.CloseAssistantOverlayCommand);
            new ButtonAutomationPeer(entry).Invoke(); Settle(host.Window);
            Assert.True(host.Model.IsAssistantOpen);
        }
        catch (Exception error) { first = error; }
        Finish(first, host);
    }

    private static MainViewModel CreateMain()
    {
        var profile = new LocalProfileViewModel(new AppInfo(), new Initialization(), new Profiles(), new Accessibility(),
            NullLogger<LocalProfileViewModel>.Instance);
        return new MainViewModel(profile, new AppearanceViewModel(new Preferences(), new ManualVisualEnvironment()));
    }
    private static T Find<T>(Control root, string name) where T : Control => root.FindControl<T>(name)
        ?? throw new InvalidOperationException("Missing original control: " + name);
    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
    }
    private static void Finish(Exception? first, ShellHost host, IDisposable? additional = null)
    {
        var cleanup = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
        cleanup.Attempt(host.Window.Close); cleanup.Attempt(host.Model.Dispose);
        if (additional is not null) cleanup.Attempt(additional.Dispose);
        cleanup.ThrowIfFailed();
    }
    private sealed class ShellHost
    {
        internal TestWorkspace Model { get; } = new();
        internal WorkspaceShell Shell { get; } = new();
        internal Window Window { get; }
        internal AdaptiveShell Frame => Find<AdaptiveShell>(Shell, "ShellFrame");
        internal NavigationBar Navigation => Find<NavigationBar>(Shell, "Destinations");
        internal ShellHost()
        {
            Window = new Window { Height = 800, Content = Shell };
        }
        private bool _prepared;
        internal void Prepare()
        {
            if (_prepared) return;
            _prepared = true; Shell.PublishSource(Model);
        }
        internal void Open(double width) { Prepare(); Window.Width = width; Window.Show(); Settle(Window); }
    }
    private sealed class TestWorkspace : WorkspaceShellViewModel
    {
        internal TestWorkspace() : base(new AppearanceViewModel(new Preferences(), new ManualVisualEnvironment()))
        {
            Modules = [new("first", "First", "First local view", new TextBlock { Text = "First" }, "home"),
                new("second", "Second", "Second local view", new TextBlock { Text = "Second" }, "profile")];
            Assistant = new AssistantPanelViewModel(new AquavelleAssistant(new CapabilityRegistry([])));
            SelectedModule = Modules[0];
        }
        public override string ProductLabel => "Aquavelle publication fixture";
        public override string ContextLabel => "Local source only";
    }
    private sealed class Preferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class Accessibility : IAccessibilityService
    {
        public double FontScale => 1;
        public event EventHandler? FontScaleChanged { add { } remove { } }
    }
    private sealed class AppInfo : IAppInfoService
    {
        public AppStatusDto GetStatus() => new("Aquavelle", "0.1.0", "/temporary/aquavelle.db");
    }
    private sealed class Initialization : IDatabaseInitializationService
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class Profiles : ILocalProfileService
    {
        private readonly AppProfileDto _profile = new(Guid.NewGuid(), "Local user", Currency.INR, DateTime.UtcNow);
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(_profile);
        public Task<AppProfileDto> SaveAsync(string displayName, Currency currency, CancellationToken ct = default) =>
            Task.FromResult(_profile with { DisplayName = displayName, PreferredCurrency = currency });
    }
}

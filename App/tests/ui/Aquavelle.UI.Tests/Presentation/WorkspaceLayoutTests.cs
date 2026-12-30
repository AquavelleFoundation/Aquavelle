// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Companion;
using Aquavelle.Presentation.Design;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Shell;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Innvt.Framework.Avalonia.Presentation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using AdaptiveShell = Innvt.Framework.Avalonia.Controls.AdaptiveShell;
using NavigationBar = Innvt.Framework.Avalonia.Controls.NavigationBar;
using ShellPanePresentation = Innvt.Framework.Avalonia.Controls.ShellPanePresentation;
using Innvt.Framework.Core.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aquavelle.UI.Tests.Presentation;

public sealed class WorkspaceLayoutTests
{
    [AvaloniaFact]
    public async Task WorkspaceNullProfileUsesTheSameOwnedViewAndOriginalSaveCommand()
    {
        var host = new LayoutHost(fontScale: 1); Task? opening = null; Task? command = null; Exception? first = null;
        try
        {
            Assert.Null(host.ViewModel.Workspace); opening = host.InitializeAsync(); await opening;
            Assert.True(host.ViewModel.Navigate("profile")); host.Open(390, 780);
            var view = Assert.Single(host.Shell.GetVisualDescendants().OfType<ProfileView>());
            Assert.Same(host.ViewModel.Profile, view.DataContext);
            var name = Find<TextBox>(view, "NameField"); name.Text = "Direct local profile change"; Settle(host.Window);
            var save = Find<Button>(view, "SaveProfile"); var slot = Assert.IsType<PresentationCommandSlot>(save.Command);
            Assert.True(save.IsEffectivelyEnabled); Assert.True(slot.CanExecute(null)); Assert.Null(save.CommandParameter);
            new ButtonAutomationPeer(save).Invoke(); Settle(host.Window);
            command = Assert.IsAssignableFrom<Task>(host.ViewModel.Profile.SaveCommand.ExecutionTask); await command;
            var work = Assert.IsType<LocalProfileViewModel.ProfileSaveOperation>(host.ViewModel.Profile.LastSaveOperation);
            Assert.True(work.ReturnObserved); Assert.True(work.ActualFullTask!.IsCompletedSuccessfully);
            Assert.Same(work.ActualReturnedValue, await work.ActualServiceTask!);
            Assert.Same(work.ActualReturnedValue, await work.OriginalServiceTask!);
            Assert.Equal("Direct local profile change", host.ViewModel.Profile.SavedDisplayName);
            Assert.Same(command, host.ViewModel.Profile.SaveCommand.ExecutionTask); Assert.False(host.ViewModel.Profile.IsDirty);
        }
        catch (Exception error) { first = error; }
        finally
        {
            var failures = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
            var work = host.ViewModel.Profile.LastSaveOperation;
            Task?[] tasks = [opening, command, host.ViewModel.Profile.InitializeCommand.ExecutionTask,
                host.ViewModel.Profile.SaveCommand.ExecutionTask, work?.ActualFullTask,
                work?.ActualServiceTask, work?.OriginalServiceTask];
            var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            var observed = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
            if (first is not null) observed.Add(first);
            async Task Join(Task? task)
            {
                if (task is null || !joined.Add(task)) return;
                try { await task; }
                catch (Exception error)
                { if (observed.Add(error)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            }
            foreach (var task in tasks) await Join(task);
            work ??= host.ViewModel.Profile.LastSaveOperation;
            // The original worker can receive its service Task after the first capture.
            foreach (var task in new[] { work?.ActualFullTask, work?.ActualServiceTask, work?.OriginalServiceTask })
                await Join(task);
            failures.Attempt(host.Window.Close); failures.Attempt(host.ViewModel.Dispose); failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task MaximumTextKeepsHomeScrollableAndNamedIconNavigationInOneBottomRow()
    {
        using var host = new LayoutHost(fontScale: 3);
        await host.InitializeAsync();
        host.Open(390, 780);

        var scroller = Find<ScrollViewer>(host.Shell, "ContentScroller");
        var header = Find<GlassSurface>(host.Shell, "HeaderChrome");
        var title = Find<TextBlock>(host.Shell, "TitleAnchor");
        var frame = Find<AdaptiveShell>(host.Shell, "ShellFrame");
        var help = Find<Button>(host.Shell, "CompactAssistantEntry");
        var navigation = Find<NavigationBar>(host.Shell, "Destinations");

        Assert.Equal(DesignMetrics.FontBody * 3, host.ViewModel.BodyFontSize);
        Assert.Equal(DesignMetrics.FontBody * 3, title.FontSize);
        Assert.Single(title.TextLayout.TextLines);
        Assert.Contains(scroller, header.GetVisualAncestors());
        Assert.True(frame.IsLayoutCurrent);
        Assert.Equal(NavigationLayout.BottomBar, frame.ResolvedNavigationLayout);
        Assert.Equal(3d, host.Shell.Resources["AquavelleAppliedFontScale"]);
        Assert.True(scroller.Viewport.Height > navigation.Bounds.Height);
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height);
        Assert.DoesNotContain(help.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible);
        Assert.Equal("Open Aquavelle local assistant", AutomationProperties.GetName(help));
        Assert.True(help.Bounds.Height >= 48);
        AssertWithinViewport(help, host.Window);

        var destinations = host.ViewModel.Modules.Select(module => Destination(navigation, module.Label)).ToArray();
        Assert.All(destinations, destination => Assert.Equal(destinations[0].Bounds.Y, destination.Bounds.Y));
        for (var index = 0; index < destinations.Length; index++)
        {
            var module = host.ViewModel.Modules[index];
            Assert.Equal(module.Label + (module.Id == navigation.SelectedId ? ", " + host.ViewModel.CurrentDestinationLabel : ""),
                AutomationProperties.GetName(destinations[index]));
            Assert.Equal(host.ViewModel.Modules[index].Label, ToolTip.GetTip(destinations[index]));
            Assert.True(destinations[index].Bounds.Width >= 48);
            Assert.True(destinations[index].Bounds.Height >= 48);
            AssertWithinViewport(destinations[index], navigation);
        }

        var version = host.Shell.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => text.Text == "Version 0.1.0");
        scroller.ScrollToEnd();
        Settle(host.Window);
        AssertWithinViewport(version, scroller);

        var helpBounds = help.Bounds;
        host.ViewModel.Appearance.ShowCompanion = false;
        Settle(host.Window);
        Assert.True(help.IsVisible);
        Assert.Equal(helpBounds, help.Bounds);
        var originalMark = help.GetVisualDescendants().OfType<CompanionView>().Single();
        Assert.True(originalMark.IsEffectivelyVisible);
        Assert.True(originalMark.ReduceMotion);
        Assert.False(originalMark.IsActive);
        Assert.Single(originalMark.GetVisualDescendants().OfType<BrandMarkView>());
        Assert.Empty(help.GetVisualDescendants().OfType<IconView>());
        Assert.False(Find<Button>(host.Shell, "AssistantEntry").IsVisible);
    }

    [AvaloniaFact]
    public async Task MaximumTextProfileActionsAndAssistantRemainReachableWhileResizeKeepsDraftAndDesktopDock()
    {
        using var host = new LayoutHost(fontScale: 3);
        await host.InitializeAsync();
        host.ViewModel.Navigate("profile");
        host.ViewModel.Profile.DisplayName = "Unsaved maximum-text draft";
        host.Open(390, 780);

        var profile = host.Shell.GetVisualDescendants().OfType<ProfileView>().Single();
        var save = Find<Button>(profile, "SaveProfile");
        var presenter = save.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(part => part.Name == "PART_ContentPresenter");
        var label = presenter.GetVisualDescendants().OfType<AccessText>().Single();
        Assert.Equal("Save", label.Text);
        Assert.Single(label.TextLayout.TextLines);
        Assert.Equal("Save on this device", AutomationProperties.GetName(save));
        Assert.Equal(presenter.Foreground, label.Foreground);
        Assert.Equal(presenter.Foreground, presenter.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.IconView>().Single().Foreground);
        Assert.True(label.Bounds.Width <= presenter.Bounds.Width);
        save.IsEnabled = false;
        Settle(host.Window);
        Assert.Equal(presenter.Foreground, label.Foreground);
        Assert.Equal(presenter.Foreground, presenter.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.IconView>().Single().Foreground);
        save.ClearValue(Control.IsEnabledProperty);
        Settle(host.Window);
        save.BringIntoView();
        Settle(host.Window);
        AssertWithinViewport(save, Find<ScrollViewer>(host.Shell, "ContentScroller"));

        host.ViewModel.OpenAssistantCommand.Execute(null);
        Settle(host.Window);
        var frame = Find<AdaptiveShell>(host.Shell, "ShellFrame");
        Assert.True(frame.IsLayoutCurrent); Assert.Equal(ShellPanePresentation.Overlay, frame.AssistantPresentation);
        var assistantHeader = Find<Grid>(host.Shell, "AssistantHeader");
        var close = Assert.Single(frame.GetVisualDescendants().OfType<Button>(),
            button => button.IsEffectivelyVisible && AutomationProperties.GetName(button) == host.ViewModel.CloseAssistantLabel);
        Assert.False(Find<Button>(host.Shell, "CloseAssistant").IsVisible);
        AssertWithinViewport(assistantHeader, host.Window);
        AssertWithinViewport(close, host.Window);
        Assert.True(close.Bounds.Width >= 48);
        Assert.True(close.Bounds.Height >= 48);
        Assert.Equal("Close pane", AutomationProperties.GetName(close));

        var assistantScroller = Assert.IsType<ScrollViewer>(Find<AssistantPanel>(host.Shell, "AssistantPanel").Content);
        var action = host.Shell.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == "Open Appearance");
        action.BringIntoView();
        Settle(host.Window);
        AssertWithinViewport(action, assistantScroller);
        Assert.True(host.ViewModel.NavigateFromAssistant("appearance"));
        Settle(host.Window);
        Assert.False(host.ViewModel.IsAssistantOpen);
        Assert.Equal("Unsaved maximum-text draft", host.ViewModel.Profile.DisplayName);

        host.Accessibility.SetScale(1);
        host.Window.Width = 1100;
        host.Window.Height = 800;
        Settle(host.Window);
        var header = Find<GlassSurface>(host.Shell, "HeaderChrome");
        Assert.DoesNotContain(Find<ScrollViewer>(host.Shell, "ContentScroller"), header.GetVisualAncestors());
        Assert.True(frame.IsLayoutCurrent); Assert.Equal(NavigationLayout.NavigationRail, frame.ResolvedNavigationLayout);
        Assert.True(Find<Button>(host.Shell, "AssistantEntry").IsVisible);
        Assert.Equal(DesignMetrics.FontHeading, Find<TextBlock>(host.Shell, "TitleAnchor").FontSize);
        Assert.Equal("Unsaved maximum-text draft", host.ViewModel.Profile.DisplayName);

        host.Window.Width = 1440;
        Settle(host.Window);
        host.ViewModel.OpenAssistantCommand.Execute(null);
        Settle(host.Window);
        Assert.True(host.ViewModel.CanDockAssistant);
        Assert.Equal(ShellPanePresentation.Docked, frame.AssistantPresentation);
        Assert.Same(Find<GlassSurface>(host.Shell, "AssistantRegion"), frame.AssistantContent);
        Assert.True(Find<ContentControl>(host.Shell, "ModuleContent").IsEnabled);
        Assert.True(Find<Button>(host.Shell, "CloseAssistant").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task MediumAndExpandedLayoutsKeepWholeBrandAndNamedIconRailsAtRequestedScaleAndPreserveNavigationDraft()
    {
        using var host = new LayoutHost(fontScale: 1);
        await host.InitializeAsync();
        var profile = host.ViewModel.Profile;
        var profileModule = host.ViewModel.Modules.Single(module => module.Id == "profile");
        var appearanceModule = host.ViewModel.Modules.Single(module => module.Id == "appearance");
        host.ViewModel.Navigate("profile");
        profile.DisplayName = "Retained rail draft";
        profile.PreferredCurrency = Currency.USD;
        host.Open(800, 390); // Landscape-sized viewport in the actual failing medium-width mode.

        var frame = Find<AdaptiveShell>(host.Shell, "ShellFrame");
        var navigation = Find<NavigationBar>(host.Shell, "Destinations");
        var header = Find<GlassSurface>(host.Shell, "HeaderChrome");
        var brand = header.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => text.Text == host.ViewModel.ProductLabel);

        foreach (var (width, height, scale, expanded) in new[]
        {
            (800d, 390d, 1d, false), (640d, 780d, 1d, false),
            (1600d, 780d, 2d, false), (2200d, 1000d, 2d, true)
        })
        {
            host.Window.Width = width;
            host.Window.Height = height;
            host.Accessibility.SetScale(scale);
            Settle(host.Window);
            Assert.False(host.ViewModel.IsCompact);
            Assert.Equal(expanded, host.ViewModel.IsExpanded);
            Assert.True(frame.IsLayoutCurrent); Assert.Equal(NavigationLayout.NavigationRail, frame.ResolvedNavigationLayout);
            Assert.Equal(DesignMetrics.SidebarWidth * scale, frame.NavigationRailWidth);
            Assert.Equal(scale, host.Shell.Resources["AquavelleAppliedFontScale"]);
            Assert.Equal(DesignMetrics.FontCaption * scale, brand.FontSize);
            Assert.True(brand.IsEffectivelyVisible);
            Assert.Single(brand.TextLayout.TextLines);
            Assert.True(brand.TextLayout.Width <= brand.Bounds.Width + 1);
            AssertWithinViewport(brand, header);

            for (var index = 0; index < host.ViewModel.Modules.Count; index++)
            {
                var module = host.ViewModel.Modules[index];
                var destination = Destination(navigation, module.Label);
                var icon = destination.GetVisualDescendants().OfType<IconView>().Single();
                Assert.Equal(module.Label + (module.Id == navigation.SelectedId ? ", " + host.ViewModel.CurrentDestinationLabel : ""), AutomationProperties.GetName(destination));
                Assert.Equal(module.Label, ToolTip.GetTip(destination));
                Assert.Equal(module.IconId, icon.IconId);
                Assert.True(icon.IsEffectivelyVisible);
                Assert.True(destination.Bounds.Height >= 48);
                AssertWithinViewport(icon, navigation);
                Assert.DoesNotContain(destination.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible);
            }

            // Activate the actual public shared Button route, including current-entry and host command fences.
            Destination(navigation, appearanceModule.Label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(host.Window);
            Assert.Same(host.ViewModel.Appearance, host.ViewModel.CurrentModule);
            Assert.Equal(appearanceModule.Id, navigation.SelectedId);
            Destination(navigation, profileModule.Label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(host.Window);
            Assert.Same(profile, host.ViewModel.CurrentModule);
            Assert.Equal("Retained rail draft", profile.DisplayName);
            Assert.Equal(Currency.USD, profile.PreferredCurrency);
            Assert.True(profile.IsDirty);
        }
        host.Accessibility.SetScale(1); host.Window.Width = 1440;
        host.ViewModel.Appearance.ShowCompanion = false;
        Settle(host.Window);
        var staticEntry = Find<Button>(host.Shell, "AssistantEntry");
        var originalMark = Assert.Single(staticEntry.GetVisualDescendants().OfType<CompanionView>());
        Assert.True(originalMark.IsEffectivelyVisible); Assert.True(originalMark.ReduceMotion); Assert.False(originalMark.IsActive);
        Assert.Single(originalMark.GetVisualDescendants().OfType<BrandMarkView>());
        Assert.Empty(staticEntry.GetVisualDescendants().OfType<IconView>());
        staticEntry.Command!.Execute(null); Settle(host.Window);
        Assert.True(host.ViewModel.IsAssistantOpen); Assert.Equal(ShellPanePresentation.Docked, frame.AssistantPresentation);
        Assert.Equal("Retained rail draft", profile.DisplayName);
    }

    [AvaloniaFact]
    public async Task KeyboardViewportShrinkRevealsNameWithoutRefocusingOrChangingDraft()
    {
        using var host = new LayoutHost(fontScale: 3);
        await host.InitializeAsync();
        host.ViewModel.Navigate("profile");
        host.ViewModel.Profile.DisplayName = "Single-focus keyboard draft";
        host.Open(390, 780);
        var profile = host.Shell.GetVisualDescendants().OfType<ProfileView>().Single();
        var name = Find<TextBox>(profile, "NameField");
        var scroller = Find<ScrollViewer>(host.Shell, "ContentScroller");
        var layout = Find<Grid>(host.Shell, "LayoutRoot");
        Assert.True(name.Focus(NavigationMethod.Tab));
        Settle(host.Window);
        AssertWithinViewport(name, scroller);
        var originalViewport = scroller.Viewport.Height;

        // Match the shell's native keyboard inset mutation after focus has already been processed.
        // This models reflow, not native keyboard notification delivery or touch gestures.
        layout.Margin = new Thickness(12, 12, 12, 312);
        Settle(host.Window);

        Assert.InRange(originalViewport - scroller.Viewport.Height, 299, 301);
        AssertWithinViewport(name, scroller);
        Assert.Same(name, host.Window.FocusManager?.GetFocusedElement());
        Assert.Equal("Single-focus keyboard draft", host.ViewModel.Profile.DisplayName);
        Assert.Equal("Single-focus keyboard draft", name.Text);
        Assert.True(host.ViewModel.Profile.IsDirty);
        Assert.Equal(DesignMetrics.FontBody * 3, name.FontSize);
    }

    [AvaloniaFact]
    public async Task InputPaneStateChangePreservesActiveModuleViewAndFocusedEditor()
    {
        using var host = new LayoutHost(fontScale: 1);
        await host.InitializeAsync();
        host.ViewModel.Navigate("profile");
        host.Open(390, 780);

        var profile = Assert.Single(host.Shell.GetVisualDescendants().OfType<ProfileView>());
        var name = Find<TextBox>(profile, "NameField");
        name.Text = "Preserved across InputPane";
        Assert.True(name.Focus(NavigationMethod.Pointer));
        Settle(host.Window);
        Assert.Same(name, host.Window.FocusManager?.GetFocusedElement());

        var onInputPaneChanged = typeof(WorkspaceShell).GetMethod(
            "OnInputPaneChanged",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing WorkspaceShell.OnInputPaneChanged.");

        onInputPaneChanged.Invoke(
            host.Shell,
            [null, new InputPaneStateEventArgs(InputPaneState.Open, default, new Rect(0, 480, 390, 300), TimeSpan.Zero, null)]);
        Settle(host.Window);

        Assert.Same(profile, Assert.Single(host.Shell.GetVisualDescendants().OfType<ProfileView>()));
        Assert.Same(name, host.Window.FocusManager?.GetFocusedElement());
        Assert.Equal("Preserved across InputPane", name.Text);
        Assert.Equal(new Thickness(12, 12, 12, 312), Find<Grid>(host.Shell, "LayoutRoot").Margin);

        onInputPaneChanged.Invoke(
            host.Shell,
            [null, new InputPaneStateEventArgs(InputPaneState.Closed, new Rect(0, 480, 390, 300), default, TimeSpan.Zero, null)]);
        Settle(host.Window);

        Assert.Same(profile, Assert.Single(host.Shell.GetVisualDescendants().OfType<ProfileView>()));
        Assert.Same(name, host.Window.FocusManager?.GetFocusedElement());
        Assert.Equal("Preserved across InputPane", name.Text);
        Assert.Equal(new Thickness(12), Find<Grid>(host.Shell, "LayoutRoot").Margin);
    }

    [AvaloniaFact]
    public async Task KeyboardReflowRevealsAssistantSearchAndIgnoresDetachedQueuedReveal()
    {
        using var host = new LayoutHost(fontScale: 3);
        await host.InitializeAsync();
        host.ViewModel.Navigate("profile");
        host.ViewModel.Profile.DisplayName = "Retained assistant keyboard draft";
        host.Open(390, 780);
        host.ViewModel.OpenAssistantCommand.Execute(null);
        Settle(host.Window);
        var panel = Find<AssistantPanel>(host.Shell, "AssistantPanel");
        var scroller = Assert.IsType<ScrollViewer>(panel.Content);
        var search = panel.GetVisualDescendants().OfType<TextBox>().Single();
        var layout = Find<Grid>(host.Shell, "LayoutRoot");
        host.ViewModel.Assistant.SearchText = "Check";
        Settle(host.Window);
        Assert.True(search.Focus(NavigationMethod.Tab));
        Settle(host.Window);
        AssertWithinViewport(search, scroller);
        var originalViewport = scroller.Viewport.Height;

        layout.Margin = new Thickness(12, 12, 12, 312);
        Settle(host.Window);

        Assert.InRange(originalViewport - scroller.Viewport.Height, 299, 301);
        AssertWithinViewport(search, scroller);
        Assert.Same(search, host.Window.FocusManager?.GetFocusedElement());
        Assert.Equal("Check", search.Text);
        Assert.Equal("Retained assistant keyboard draft", host.ViewModel.Profile.DisplayName);

        var lateRequests = 0;
        search.AddHandler(Control.RequestBringIntoViewEvent, (_, _) => lateRequests++);
        layout.Margin = new Thickness(12, 12, 12, 412);
        host.Window.UpdateLayout(); // Queue from completed viewport resize; do not drain it yet.
        Assert.True(scroller.Viewport.Height < originalViewport - 350);
        Assert.Equal(0, lateRequests);
        host.Window.Content = null;
        Settle(host.Window);
        Assert.Equal(0, lateRequests);
        Assert.Equal("Retained assistant keyboard draft", host.ViewModel.Profile.DisplayName);
    }

    [AvaloniaFact]
    public async Task AssistantEditorKeepsPreeditSeparateAndRetainsWholeCommittedUnicodeAtTheLimit()
    {
        using var host = new LayoutHost(fontScale: 1);
        await host.InitializeAsync(); host.Open(390, 780);
        host.ViewModel.OpenAssistantCommand.Execute(null); Settle(host.Window);
        var panel = Find<AssistantPanel>(host.Shell, "AssistantPanel");
        var search = Assert.Single(panel.GetVisualDescendants().OfType<TextBox>());
        Assert.Equal(0, search.MaxLength);
        Assert.True(search.Focus(NavigationMethod.Tab)); Settle(host.Window);
        var prefix = new string('x', 255);
        host.ViewModel.Assistant.SearchText = prefix; Settle(host.Window);
        search.CaretIndex = search.SelectionStart = search.SelectionEnd = prefix.Length;
        var request = new TextInputMethodClientRequestedEventArgs
        { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent, Source = search };
        search.RaiseEvent(request);
        var client = Assert.IsAssignableFrom<TextInputMethodClient>(request.Client);
        Assert.True(client.SupportsPreedit);
        client.SetPreeditText("e\u0301", 2); Settle(host.Window);
        Assert.Equal(prefix, search.Text);
        Assert.Equal(prefix, host.ViewModel.Assistant.SearchText);
        Assert.False(host.ViewModel.Assistant.HasSearchValidation);
        client.SetPreeditText(null);
        search.RaiseEvent(new TextInputEventArgs
        { RoutedEvent = InputElement.TextInputEvent, Source = search, Text = "e\u0301" }); Settle(host.Window);
        var committed = prefix + "e\u0301";
        Assert.Equal(committed, search.Text);
        Assert.Equal(committed, host.ViewModel.Assistant.SearchText);
        Assert.False(host.ViewModel.Assistant.HasSearchValidation);
        search.RaiseEvent(new TextInputEventArgs
        { RoutedEvent = InputElement.TextInputEvent, Source = search, Text = "🇮🇳" }); Settle(host.Window);
        Assert.Equal(committed + "🇮🇳", search.Text);
        Assert.Equal(search.Text, host.ViewModel.Assistant.SearchText);
        Assert.True(host.ViewModel.Assistant.HasSearchValidation);
        Assert.False(host.ViewModel.Assistant.HasNoMatches);
        Assert.Same(search, host.Window.FocusManager?.GetFocusedElement());
    }

    [AvaloniaFact]
    public async Task OneAssistantSurvivesMeasuredOverlayDockTransitionsAndBackOnlyClosesItsCurrentAttachedOwner()
    {
        using var host = new LayoutHost(fontScale: 1);
        await host.InitializeAsync(); host.ViewModel.Navigate("profile");
        host.ViewModel.Profile.DisplayName = "Persistent assistant route draft";
        host.Open(390, 780);
        var panel = Find<AssistantPanel>(host.Shell, "AssistantPanel");
        var frame = Find<AdaptiveShell>(host.Shell, "ShellFrame");
        var assistant = host.ViewModel.Assistant;
        host.ViewModel.OpenAssistantCommand.Execute(null); Settle(host.Window);
        Assert.Equal(ShellPanePresentation.Overlay, frame.AssistantPresentation);
        Assert.Same(panel, Find<AssistantPanel>(host.Shell, "AssistantPanel")); Assert.Same(assistant, panel.DataContext);
        Assert.False(Find<ContentControl>(host.Shell, "ModuleContent").IsEffectivelyEnabled);
        assistant.SearchText = "Retained assistant query";
        host.Window.Width = 1440; Settle(host.Window);
        Assert.Equal(ShellPanePresentation.Docked, frame.AssistantPresentation);
        Assert.True(Find<ContentControl>(host.Shell, "ModuleContent").IsEffectivelyEnabled);
        Assert.Same(panel, Find<AssistantPanel>(host.Shell, "AssistantPanel")); Assert.Same(assistant, panel.DataContext);
        host.Window.Width = 390; Settle(host.Window);
        Assert.Equal(ShellPanePresentation.Overlay, frame.AssistantPresentation);
        Assert.Equal("Retained assistant query", assistant.SearchText);
        var alreadyHandled = new RoutedEventArgs(TopLevel.BackRequestedEvent) { Handled = true };
        host.Window.RaiseEvent(alreadyHandled); Assert.True(host.ViewModel.IsAssistantOpen);
        var close = new RoutedEventArgs(TopLevel.BackRequestedEvent); host.Window.RaiseEvent(close); Settle(host.Window);
        Assert.True(close.Handled); Assert.False(host.ViewModel.IsAssistantOpen);
        Assert.Equal("Persistent assistant route draft", host.ViewModel.Profile.DisplayName);
        var unrelated = new RoutedEventArgs(TopLevel.BackRequestedEvent); host.Window.RaiseEvent(unrelated);
        Assert.False(unrelated.Handled);
        host.Window.Content = null; Settle(host.Window);
        host.ViewModel.OpenAssistantCommand.Execute(null);
        var detached = new RoutedEventArgs(TopLevel.BackRequestedEvent); host.Window.RaiseEvent(detached);
        Assert.False(detached.Handled); Assert.True(host.ViewModel.IsAssistantOpen);
        host.Window.Content = host.Shell; Settle(host.Window);
        Assert.Same(panel, Find<AssistantPanel>(host.Shell, "AssistantPanel")); Assert.Same(assistant, panel.DataContext);
        var reattached = new RoutedEventArgs(TopLevel.BackRequestedEvent); host.Window.RaiseEvent(reattached); Settle(host.Window);
        Assert.True(reattached.Handled); Assert.False(host.ViewModel.IsAssistantOpen);
    }

    [AvaloniaFact]
    public async Task CapturedPredecessorPropertyCallbackCannotApplyModalityOrFocusToAReplacementWorkspace()
    {
        using var first = new LayoutHost(fontScale: 3); using var second = new LayoutHost(fontScale: 2);
        await first.InitializeAsync(); await second.InitializeAsync();
        first.ViewModel.Profile.DisplayName = "Old borrowed draft";
        second.ViewModel.Profile.DisplayName = "Current borrowed draft";
        var replaced = false;
        // Register before shell attachment: the old multicast captures its callback before this source replacement.
        first.ViewModel.PropertyChanged += (_, change) =>
        {
            if (!replaced && change.PropertyName == nameof(first.ViewModel.IsAssistantOpen))
            { replaced = true; first.Shell.PublishSource(second.ViewModel, moduleViewFactory: Aquavelle.UI.ViewLocator.CreateOwnedModule); }
        };
        try
        {
            first.Open(390, 780);
            first.ViewModel.OpenAssistantCommand.Execute(null); Settle(first.Window);
            var frame = Find<AdaptiveShell>(first.Shell, "ShellFrame");
            Assert.True(replaced); Assert.True(first.ViewModel.IsAssistantOpen); Assert.False(second.ViewModel.IsAssistantOpen);
            Assert.Same(second.ViewModel, first.Shell.DataContext); Assert.True(frame.IsLayoutCurrent);
            Assert.True(Find<ContentControl>(first.Shell, "ModuleContent").IsEffectivelyEnabled);
            Assert.Same(second.ViewModel.Assistant, Find<AssistantPanel>(first.Shell, "AssistantPanel").DataContext);
            Assert.Equal(2d, first.Shell.Resources["AquavelleAppliedFontScale"]);
            Assert.Equal("Old borrowed draft", first.ViewModel.Profile.DisplayName);
            Assert.Equal("Current borrowed draft", second.ViewModel.Profile.DisplayName);
            var back = new RoutedEventArgs(TopLevel.BackRequestedEvent); first.Window.RaiseEvent(back);
            Assert.False(back.Handled); Assert.True(first.ViewModel.IsAssistantOpen);
        }
        finally { first.Window.Content = null; Settle(first.Window); } // Release borrowed replacement before its fixture disposes it.
    }

    [AvaloniaFact]
    public async Task FocusedEditorReturnsAfterModalOpenAndCloseWithoutChangingItsDraftOrBorrowedOwner()
    {
        using var host = new LayoutHost(fontScale: 1);
        await host.InitializeAsync(); host.ViewModel.Navigate("profile");
        host.ViewModel.Profile.DisplayName = "Retained focused editor draft";
        host.Open(390, 780);
        var profile = Assert.Single(host.Shell.GetVisualDescendants().OfType<ProfileView>());
        var editor = Find<TextBox>(profile, "NameField");
        Assert.True(editor.Focus(NavigationMethod.Tab)); Settle(host.Window);
        Assert.Same(editor, host.Window.FocusManager?.GetFocusedElement());
        host.ViewModel.OpenAssistantCommand.Execute(null); Settle(host.Window);
        var frame = Find<AdaptiveShell>(host.Shell, "ShellFrame");
        Assert.True(frame.IsLayoutCurrent); Assert.Equal(ShellPanePresentation.Overlay, frame.AssistantPresentation);
        Assert.False(editor.IsEffectivelyEnabled);
        var close = Assert.Single(frame.GetVisualDescendants().OfType<Button>(),
            button => button.IsEffectivelyVisible && AutomationProperties.GetName(button) == host.ViewModel.CloseAssistantLabel);
        Assert.Same(close, host.Window.FocusManager?.GetFocusedElement());
        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Settle(host.Window);
        Assert.False(host.ViewModel.IsAssistantOpen); Assert.True(editor.IsEffectivelyEnabled);
        Assert.Same(editor, host.Window.FocusManager?.GetFocusedElement());
        Assert.Same(host.ViewModel, host.Shell.DataContext);
        Assert.Equal("Retained focused editor draft", editor.Text);
        Assert.Equal("Retained focused editor draft", host.ViewModel.Profile.DisplayName);
        Assert.True(host.ViewModel.Profile.IsDirty);
    }

    private static Button Destination(NavigationBar bar, string label) => Assert.Single(bar.GetVisualDescendants().OfType<Button>(),
        button => Equals(ToolTip.GetTip(button), label));

    private static T Find<T>(Control control, string name) where T : Control =>
        control.FindControl<T>(name) ?? throw new InvalidOperationException("Missing control: " + name);

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void AssertWithinViewport(Control control, Control viewport)
    {
        var point = control.TranslatePoint(default, viewport)
            ?? throw new InvalidOperationException("The control is detached.");
        Assert.InRange(point.Y, -1, viewport.Bounds.Height);
        Assert.InRange(point.Y + control.Bounds.Height, 0, viewport.Bounds.Height + 1);
        Assert.InRange(point.X, -1, viewport.Bounds.Width);
        Assert.InRange(point.X + control.Bounds.Width, 0, viewport.Bounds.Width + 1);
    }

    private sealed class LayoutHost : IDisposable
    {
        public Accessibility Accessibility { get; }
        public MainViewModel ViewModel { get; }
        public WorkspaceShell Shell { get; }
        public Window Window { get; }

        public LayoutHost(double fontScale)
        {
            Accessibility = new Accessibility(fontScale);
            var profile = new LocalProfileViewModel(new AppInfo(), new Initialization(), new Profiles(), Accessibility,
                NullLogger<LocalProfileViewModel>.Instance);
            ViewModel = new MainViewModel(profile, new AppearanceViewModel(new Preferences(), new ManualVisualEnvironment()));
            Shell = new WorkspaceShell();
            Shell.PublishSource(ViewModel, moduleViewFactory: Aquavelle.UI.ViewLocator.CreateOwnedModule);
            Window = new Window { Content = Shell };
        }

        public Task InitializeAsync() => ViewModel.InitializeAsync();
        public void Open(double width, double height)
        {
            Window.Width = width;
            Window.Height = height;
            Window.Show();
            Settle(Window);
        }
        public void Dispose() { Window.Close(); ViewModel.Dispose(); }
    }

    private sealed class Accessibility(double scale) : IAccessibilityService
    {
        public double FontScale { get; private set; } = scale;
        public event EventHandler? FontScaleChanged;
        public void SetScale(double value) { FontScale = value; FontScaleChanged?.Invoke(this, EventArgs.Empty); }
    }
    private sealed class Preferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) => Task.CompletedTask;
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
        public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default) =>
            Task.FromResult(_profile with { DisplayName = displayName, PreferredCurrency = preferredCurrency });
    }
}

// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Presentation.Shell;
using Aquavelle.UI.Features.Assistant;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Features.Profile;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    [AvaloniaTheory] [InlineData("market")] [InlineData("haven")]
    public async Task CurrentDiscoveryAndReadonlyReviewChildrenUseOriginalCommandsAndOldVisitCannotAct(string route)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null;
        try
        {
            Assert.True(host.Main.Navigate(route)); host.Open();
            var source = route == "market" ? host.Workspace.Market : host.Workspace.Haven;
            var view = Assert.Single(host.Window.GetVisualDescendants().OfType<DiscoveryView>());
            Assert.Same(source, view.DataContext);
            var button = view.FindControl<Button>("NewDraftAction")!;
            var old = Assert.IsType<PresentationCommandSlot>(button.Command);
            Assert.True(old.CanExecute(null)); Assert.Null(button.CommandParameter);
            new ButtonAutomationPeer(button).Invoke(); Assert.True(source.IsEditing);
            var review = Assert.Single(view.GetLogicalDescendants().OfType<ActionReviewView>());
            Assert.Same(host.Workspace.Review, review.DataContext);
            foreach (var (target, _, _) in review.GetCommandTargetDeclarations())
            { Assert.IsType<PresentationCommandSlot>(target.Command); Assert.Null(target.CommandParameter);
                Assert.Null(BindingOperations.GetBindingExpressionBase(target, Button.CommandProperty)); }
            host.Workspace.Review.IsOpen = true; ProjectOwnedSettle(host.Window);
            var close = review.FindControl<Button>("CloseAction")!;
            Assert.True(Assert.IsType<PresentationCommandSlot>(close.Command).CanExecute(null));
            new ButtonAutomationPeer(close).Invoke(); Assert.False(host.Workspace.Review.IsOpen);
            Assert.True(host.Main.Navigate("about")); Assert.True(host.Main.Navigate(route)); ProjectOwnedSettle(host.Window);
            Assert.Same(source, host.Main.CurrentModule); Assert.False(old.CanExecute(null));
            source.IsEditing = false; old.Execute(null); Assert.False(source.IsEditing);
            var current = Assert.Single(host.Window.GetVisualDescendants().OfType<DiscoveryView>());
            Assert.NotSame(view, current); new ButtonAutomationPeer(current.FindControl<Button>("NewDraftAction")!).Invoke();
            Assert.True(source.IsEditing); Assert.Null(view.DataContext);
        }
        catch (Exception error) { first = error; }
        finally { var cleanup = new PresentationCleanup(first); await host.Finish(cleanup); cleanup.ThrowIfFailed(); }
    }

    [AvaloniaTheory] [InlineData("market")] [InlineData("haven")]
    public async Task EnteredDiscoveryNativeClickRetiresBeforeTheOriginalEditorPrepare(string route)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null;
        try
        {
            Assert.True(host.Main.Navigate(route)); host.Open();
            var source = route == "market" ? host.Workspace.Market : host.Workspace.Haven;
            var view = Assert.Single(host.Window.GetVisualDescendants().OfType<DiscoveryView>());
            var button = view.FindControl<Button>("NewDraftAction")!; var old = Assert.IsType<PresentationCommandSlot>(button.Command);
            Assert.True(old.CanExecute(null)); Assert.False(source.IsEditing); var clicks = 0;
            EventHandler<RoutedEventArgs> leave = (_, _) => { clicks++; Assert.True(host.Main.Navigate("about")); };
            button.Click += leave;
            try { new ButtonAutomationPeer(button).Invoke(); }
            finally { button.Click -= leave; }
            ProjectOwnedSettle(host.Window); Assert.Equal(1, clicks); Assert.False(source.IsEditing); Assert.False(old.CanExecute(null));
            Assert.True(host.Main.Navigate(route)); ProjectOwnedSettle(host.Window); old.Execute(null); Assert.False(source.IsEditing);
            Assert.NotSame(view, Assert.Single(host.Window.GetVisualDescendants().OfType<DiscoveryView>()));
        }
        catch (Exception error) { first = error; }
        finally { var cleanup = new PresentationCleanup(first); await host.Finish(cleanup); cleanup.ThrowIfFailed(); }
    }

    [AvaloniaFact]
    public async Task ProfileWeatherChildWaitsForItsRealExpansionAndRetainsOriginalReadTask()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var value = new WeatherAvailabilityDto(true, "available", "Original availability");
        using var response = PresentationJson(value, PlatformJsonContext.Default.WeatherAvailabilityDto);
        gateway.Route = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/weather/availability", StringComparison.Ordinal) ? Task.FromResult(response) : null;
        var host = new ProjectOwnedHost(session, _directory); Task? actual = null; Exception? first = null;
        try
        {
            Assert.True(host.Main.Navigate("profile")); host.Open();
            var hub = Assert.Single(host.Window.GetVisualDescendants().OfType<ProfileHubView>());
            var view = Assert.Single(hub.GetLogicalDescendants().OfType<WeatherView>());
            Assert.Same(host.Workspace.Weather, view.DataContext);
            var button = view.FindControl<Button>("CheckAvailabilityAction")!; var old = Assert.IsType<PresentationCommandSlot>(button.Command);
            Assert.False(old.CanExecute(null)); button.GetLogicalAncestors().OfType<Expander>().First().IsExpanded = true;
            ProjectOwnedSettle(host.Window); Assert.True(old.CanExecute(null));
            new ButtonAutomationPeer(button).Invoke(); actual = Assert.IsAssignableFrom<Task>(host.Workspace.Weather.CheckAvailabilityCommand.ExecutionTask);
            await actual; Assert.Same(actual, host.Workspace.Weather.CheckAvailabilityCommand.ExecutionTask); Assert.Equal(value, host.Workspace.Weather.Availability);
            Assert.True(host.Main.Navigate("about")); Assert.True(host.Main.Navigate("profile")); ProjectOwnedSettle(host.Window);
            Assert.False(old.CanExecute(null)); old.Execute(null); Assert.Same(actual, host.Workspace.Weather.CheckAvailabilityCommand.ExecutionTask);
            Assert.NotSame(view, Assert.Single(host.Window.GetVisualDescendants().OfType<ProfileHubView>()).GetLogicalDescendants().OfType<WeatherView>().Single());
        }
        catch (Exception error) { first = error; }
        finally { var cleanup = new PresentationCleanup(first); await ProjectOwnedJoin(actual, host.Workspace.Weather.CheckAvailabilityCommand.ExecutionTask, cleanup, first); await host.Finish(cleanup); cleanup.ThrowIfFailed(); }
    }

    [AvaloniaFact]
    public async Task AssistantCancelRemainsAvailableWhileBusyAndOldPresentationDoesNotCancelItsOriginalRun()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var host = new ProjectOwnedHost(session, _directory); var entered = PresentationSignal();
        var returned = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var created = new AssistantRunDto(Guid.NewGuid(), "queued", Guid.NewGuid());
        using var response = PresentationJson(created, PlatformJsonContext.Default.AssistantRunDto);
        CancellationToken originalToken = default; Task? run = null; Task? cancel = null; Exception? first = null;
        gateway.Route = (request, ct) =>
        {
            if (request.Method != HttpMethod.Post || !request.RequestUri!.AbsolutePath.EndsWith("/assistant/runs", StringComparison.Ordinal)) return null;
            originalToken = ct; entered.TrySetResult(); return returned.Task; // Actual handler deliberately retains its entered return across cancellation.
        };
        try
        {
            await host.Workspace.Ask.RefreshAsync(); host.Workspace.Ask.Prompt = "An explicit original run";
            Assert.True(host.Main.Navigate("ask")); host.Open();
            var view = Assert.Single(host.Window.GetVisualDescendants().OfType<ConnectedAssistantView>());
            var send = view.FindControl<Button>("RunAssistantAction")!;
            Assert.True(Assert.IsType<PresentationCommandSlot>(send.Command).CanExecute(null));
            new ButtonAutomationPeer(send).Invoke(); run = Assert.IsAssignableFrom<Task>(host.Workspace.Ask.RunAssistantCommand.ExecutionTask);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); ProjectOwnedSettle(host.Window);
            var button = view.FindControl<Button>("CancelRunAction")!; var old = Assert.IsType<PresentationCommandSlot>(button.Command);
            Assert.True(host.Workspace.Ask.IsBusy); Assert.True(host.Workspace.Ask.IsRunning); Assert.False(send.IsEffectivelyEnabled);
            Assert.True(button.IsEffectivelyVisible); Assert.True(button.IsEffectivelyEnabled); Assert.True(old.CanExecute(null));
            Assert.False(originalToken.IsCancellationRequested); Assert.False(run.IsCompleted);
            host.Window.Content = null; ProjectOwnedSettle(host.Window); old.Execute(null);
            Assert.False(old.CanExecute(null)); Assert.False(originalToken.IsCancellationRequested); Assert.False(run.IsCompleted);
            host.Window.Content = host.Shell; ProjectOwnedSettle(host.Window);
            var current = Assert.Single(host.Window.GetVisualDescendants().OfType<ConnectedAssistantView>());
            Assert.NotSame(view, current); Assert.Same(host.Workspace.Ask, current.DataContext);
            var currentCancel = current.FindControl<Button>("CancelRunAction")!;
            Assert.True(Assert.IsType<PresentationCommandSlot>(currentCancel.Command).CanExecute(null));
            new ButtonAutomationPeer(currentCancel).Invoke(); cancel = Assert.IsAssignableFrom<Task>(host.Workspace.Ask.CancelRunCommand.ExecutionTask);
            Assert.True(originalToken.IsCancellationRequested); Assert.False(run.IsCompleted); Assert.Same(run, host.Workspace.Ask.RunAssistantCommand.ExecutionTask);
            returned.TrySetResult(response); await run; await cancel; ProjectOwnedSettle(host.Window);
            Assert.False(host.Workspace.Ask.IsBusy); Assert.False(host.Workspace.Ask.IsRunning); Assert.False(old.CanExecute(null));
        }
        catch (Exception error) { first = error; }
        finally
        {
            returned.TrySetResult(response); var cleanup = new PresentationCleanup(first);
            await ProjectOwnedJoin(run, host.Workspace.Ask.RunAssistantCommand.ExecutionTask, cleanup, first);
            await ProjectOwnedJoin(cancel, host.Workspace.Ask.CancelRunCommand.ExecutionTask, cleanup, first);
            await host.Finish(cleanup); cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task LegacyModerationReviewKeepsItsOriginalCommandBindingsAndCloseBehavior()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var review = new ActionReviewViewModel(session);
        using var source = new ModerationViewModel(session, new NoPlayback()) { Review = review };
        var window = new Window { Width = 1440, Height = 1000, Content = new ViewLocator().Build(source) };
        Exception? first = null;
        try
        {
            review.IsOpen = true; window.Show(); ProjectOwnedSettle(window);
            var view = Assert.Single(window.GetVisualDescendants().OfType<ActionReviewView>());
            Assert.Same(review, view.DataContext);
            var close = view.FindControl<Button>("CloseAction")!;
            Assert.Same(review.CloseCommand, close.Command);
            Assert.NotNull(BindingOperations.GetBindingExpressionBase(close, Button.CommandProperty));
            new ButtonAutomationPeer(close).Invoke(); Assert.False(review.IsOpen);
        }
        catch (Exception error) { first = error; }
        finally { var cleanup = new PresentationCleanup(first); cleanup.Attempt(window.Close); cleanup.ThrowIfFailed(); }
    }

    // Existing seller/host case moved from the offline raw-view fixture, not an additional case.
    [AvaloniaFact]
    public async Task SellerAndHostProfileButtonsUseTheSelectedOwnerAndPreserveUnfinishedDrafts()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); var seller = Guid.NewGuid(); var owner = Guid.NewGuid();
        var opened = new List<Guid>(); Exception? first = null; Task? sellerTask = null; Task? hostTask = null;
        host.Workspace.Market.OpenPublicProfile = id => { opened.Add(id); return Task.CompletedTask; };
        host.Workspace.Haven.OpenPublicProfile = id => { opened.Add(id); return Task.CompletedTask; };
        try
        {
            host.Workspace.Market.NewDraft(); host.Workspace.Market.Name = "Retained listing draft";
            var listing = new ListingDto { Id = Guid.NewGuid(), OwnerProfileId = seller, Title = "Plant seller" };
            host.Workspace.Market.Listings.Add(listing); host.Workspace.Market.Listing = listing;
            Assert.True(host.Main.Navigate("market")); host.Open();
            var market = Assert.Single(host.Window.GetVisualDescendants().OfType<DiscoveryView>());
            var sellerButton = market.FindControl<Button>("OpenSellerAction")!;
            Assert.Equal("Open seller profile", ControlAutomationPeer.CreatePeerForElement(sellerButton)!.GetName());
            var listingRows = market.GetVisualDescendants().OfType<ListBox>().Single(rows => ReferenceEquals(rows.ItemsSource, host.Workspace.Market.Listings));
            Assert.Same(listing, listingRows.SelectedItem); Assert.True(host.Workspace.Market.HasSellerProfile); Assert.Null(sellerButton.CommandParameter);
            Assert.True(Assert.IsType<PresentationCommandSlot>(sellerButton.Command).CanExecute(null));
            new ButtonAutomationPeer(sellerButton).Invoke(); sellerTask = Assert.IsAssignableFrom<Task>(host.Workspace.Market.OpenSellerCommand.ExecutionTask); await sellerTask;
            Assert.Equal(seller, Assert.Single(opened)); Assert.Equal("Retained listing draft", host.Workspace.Market.Name);
            host.Workspace.Haven.NewDraft(); host.Workspace.Haven.Name = "Retained place draft";
            var place = new PlaceDto { Id = Guid.NewGuid(), HostProfileId = owner, Name = "Wetland host" };
            host.Workspace.Haven.Places.Add(place); host.Workspace.Haven.Place = place;
            Assert.True(host.Main.Navigate("haven")); ProjectOwnedSettle(host.Window);
            var haven = Assert.Single(host.Window.GetVisualDescendants().OfType<DiscoveryView>());
            var hostButton = haven.FindControl<Button>("OpenHostAction")!;
            Assert.Equal("Open host profile", ControlAutomationPeer.CreatePeerForElement(hostButton)!.GetName());
            var placeRows = haven.GetVisualDescendants().OfType<ListBox>().Single(rows => ReferenceEquals(rows.ItemsSource, host.Workspace.Haven.Places));
            Assert.Same(place, placeRows.SelectedItem); Assert.True(host.Workspace.Haven.HasHostProfile); Assert.Null(hostButton.CommandParameter);
            Assert.True(Assert.IsType<PresentationCommandSlot>(hostButton.Command).CanExecute(null));
            new ButtonAutomationPeer(hostButton).Invoke(); hostTask = Assert.IsAssignableFrom<Task>(host.Workspace.Haven.OpenHostCommand.ExecutionTask); await hostTask;
            Assert.Equal(new[] { seller, owner }, opened); Assert.Equal("Retained place draft", host.Workspace.Haven.Name);
            host.Workspace.Haven.Place = null; ProjectOwnedSettle(host.Window); Assert.False(hostButton.IsVisible);
            Assert.Same(sellerTask, host.Workspace.Market.OpenSellerCommand.ExecutionTask); Assert.Same(hostTask, host.Workspace.Haven.OpenHostCommand.ExecutionTask);
        }
        catch (Exception error) { first = error; }
        finally
        {
            var cleanup = new PresentationCleanup(first);
            await ProjectOwnedJoin(sellerTask, host.Workspace.Market.OpenSellerCommand.ExecutionTask, cleanup, first);
            await ProjectOwnedJoin(hostTask, host.Workspace.Haven.OpenHostCommand.ExecutionTask, cleanup, first);
            await host.Finish(cleanup); cleanup.ThrowIfFailed();
        }
    }

    private static (DiscoveryView View, Window Window, FixedConnectedFixtureOwner Owner) OwnedDiscoveryFixture(DiscoveryViewModel editor)
    {
        var owner = new FixedConnectedFixtureOwner(editor); var shell = new WorkspaceShell();
        var window = new Window { Width = 1000, Height = 900, Content = shell };
        try
        {
            shell.PublishSource(owner, moduleViewFactory: ViewLocator.CreateOwnedModule); window.Show(); ProjectOwnedSettle(window);
            var view = Assert.Single(window.GetVisualDescendants().OfType<DiscoveryView>());
            Assert.Same(editor, view.DataContext); Assert.True(Assert.Single(window.GetVisualDescendants().OfType<ConnectedContextHost>()).IsContextAdmitted);
            return (view, window, owner);
        }
        catch (Exception first)
        {
            var cleanup = new PresentationCleanup(first); cleanup.Attempt(window.Close); cleanup.Attempt(owner.Dispose); cleanup.ThrowIfFailed(); throw;
        }
    }
    private sealed class FixedConnectedFixtureOwner : WorkspaceShellViewModel
    {
        internal FixedConnectedFixtureOwner(DiscoveryViewModel original)
            : base(new AppearanceViewModel(new ProjectOwnedPreferences(), new ManualVisualEnvironment()))
        { Modules = [new("editor", "Original editor", "Original editor", original, "folder")]; Navigate("editor"); }
        public override string ProductLabel => "Aquavelle";
        public override string ContextLabel => "Original connected editor";
    }
}

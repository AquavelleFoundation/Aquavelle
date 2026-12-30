// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Home;
using Aquavelle.UI.Features.Profile;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    [AvaloniaTheory] [InlineData("atlas")] [InlineData("bloom")]
    public async Task FixedDocumentsAndSameOriginalReviewUseTheOwnedRouteAndOldVisitStaysRetired(string route)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null;
        try
        {
            Assert.True(host.Main.Navigate(route)); host.Open();
            var source = route == "atlas" ? host.Workspace.Atlas : host.Workspace.Bloom;
            var view = Assert.Single(host.Window.GetVisualDescendants().OfType<DocumentsView>());
            Assert.Same(source, view.DataContext);
            var button = view.FindControl<Button>("NewDocumentAction")!;
            var old = Assert.IsType<PresentationCommandSlot>(button.Command);
            Assert.True(old.CanExecute(null)); Assert.Null(button.CommandParameter);
            new ButtonAutomationPeer(button).Invoke(); Assert.True(source.IsEditing);
            var review = Assert.Single(view.GetLogicalDescendants().OfType<ActionReviewView>());
            Assert.Same(view.OwnedReview, review); Assert.Same(source.Review, review.DataContext);
            Assert.Null(BindingOperations.GetBindingExpressionBase(review, Control.DataContextProperty));
            host.Workspace.Review.IsOpen = true; ProjectOwnedSettle(host.Window);
            var close = review.FindControl<Button>("CloseAction")!;
            Assert.True(Assert.IsType<PresentationCommandSlot>(close.Command).CanExecute(null));
            new ButtonAutomationPeer(close).Invoke(); Assert.False(source.Review.IsOpen);
            Assert.True(host.Main.Navigate("about")); Assert.True(host.Main.Navigate(route)); ProjectOwnedSettle(host.Window);
            Assert.Same(source, host.Main.CurrentModule); Assert.False(old.CanExecute(null));
            source.IsEditing = false; old.Execute(null); Assert.False(source.IsEditing);
            var current = Assert.Single(host.Window.GetVisualDescendants().OfType<DocumentsView>());
            Assert.NotSame(view, current); new ButtonAutomationPeer(current.FindControl<Button>("NewDocumentAction")!).Invoke();
            Assert.True(source.IsEditing); Assert.Null(view.DataContext);
        }
        catch (Exception error) { first = error; }
        finally { var cleanup = new PresentationCleanup(first); await host.Finish(cleanup); cleanup.ThrowIfFailed(); }
    }

    [AvaloniaTheory] [InlineData("community")] [InlineData("moderation")]
    public async Task FixedCommunityAndModerationRefreshKeepTheirOriginalFullReadAcrossPresentationRetirement(string route)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var host = new ProjectOwnedHost(session, _directory); var entered = PresentationSignal();
        var returned = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var id = Guid.NewGuid(); var calls = 0; Task? actual = null; Exception? first = null;
        IAsyncRelayCommand original = route == "community" ? host.Workspace.Grove.RefreshCommand : host.Workspace.Moderation.RefreshCommand;
        using var response = route == "community"
            ? PresentationJson(new Page<GroupDto>([new(id, session.CurrentProfile!.Id, "Original group", "Description", "en", "public", 1, "member", []) { Status = "published" }], null, null), PlatformJsonContext.Default.GroupPage)
            : PresentationJson(new Page<ContentDocumentDto>([new() { Id = id, Kind = "news", Revision = 3, Title = "Original document", Body = "Original body" }], null, null), PlatformJsonContext.Default.DocumentPage);
        gateway.Route = (request, _) =>
        {
            var expected = route == "community" ? "/api/v1/community/groups" : "/api/v1/content/moderation/documents";
            if (request.RequestUri!.AbsolutePath != expected) return null;
            calls++; entered.TrySetResult(); return returned.Task;
        };
        try
        {
            if (route == "moderation") host.Workspace.Moderation.Queue = host.Workspace.Moderation.Queues[0];
            Assert.True(host.Main.Navigate(route)); host.Open();
            UserControl view = route == "community"
                ? Assert.Single(host.Window.GetVisualDescendants().OfType<CommunityView>())
                : Assert.Single(host.Window.GetVisualDescendants().OfType<ModerationView>());
            var button = view.FindControl<Button>("RefreshAction")!; var old = Assert.IsType<PresentationCommandSlot>(button.Command);
            Assert.True(old.CanExecute(null)); new ButtonAutomationPeer(button).Invoke();
            actual = Assert.IsAssignableFrom<Task>(original.ExecutionTask);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(actual.IsCompleted); Assert.Equal(1, calls);
            host.Window.Content = null; ProjectOwnedSettle(host.Window);
            Assert.False(old.CanExecute(null)); old.Execute(null); Assert.False(actual.IsCompleted); Assert.Equal(1, calls);
            host.Window.Content = host.Shell; ProjectOwnedSettle(host.Window);
            Assert.False(old.CanExecute(null)); Assert.Same(actual, original.ExecutionTask);
            returned.TrySetResult(response); await actual; ProjectOwnedSettle(host.Window);
            Assert.Same(actual, original.ExecutionTask); Assert.Equal(1, calls);
            if (route == "community") Assert.Equal(id, Assert.Single(host.Workspace.Grove.Groups).Id);
            else Assert.Equal(id, Assert.Single(host.Workspace.Moderation.Rows).Id);
            UserControl current = route == "community"
                ? Assert.Single(host.Window.GetVisualDescendants().OfType<CommunityView>())
                : Assert.Single(host.Window.GetVisualDescendants().OfType<ModerationView>());
            Assert.NotSame(view, current); Assert.True(Assert.IsType<PresentationCommandSlot>(current.FindControl<Button>("RefreshAction")!.Command).CanExecute(null));
        }
        catch (Exception error) { first = error; }
        finally
        {
            returned.TrySetResult(response); var cleanup = new PresentationCleanup(first);
            await ProjectOwnedJoin(actual, original.ExecutionTask, cleanup, first);
            await host.Finish(cleanup); cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaTheory] [InlineData("picker")] [InlineData("ingestion")]
    public async Task ConstructorOwnedPickerAndIngestionReuseTheOriginalLeafAndWaitForActualExpansion(string kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var host = new ProjectOwnedHost(session, _directory); var entered = PresentationSignal();
        var returned = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var person = new ProfileDto { Id = Guid.NewGuid(), DisplayName = "Original selected result" };
        var source = new KnowledgeSourceDto("crossref", "Crossref", "available", "metadata", "Original rights", null);
        using var response = kind == "picker"
            ? PresentationJson(new Page<ProfileDto>([person], null, null), PlatformJsonContext.Default.ProfilePage)
            : PresentationJson(new[] { source }, PlatformJsonContext.Default.KnowledgeSourceDtoArray);
        IAsyncRelayCommand original = kind == "picker" ? host.Workspace.Grove.People.SearchCommand : host.Workspace.Moderation.Ingestion.LoadSourcesCommand;
        Task? actual = null; Exception? first = null; var calls = 0;
        gateway.Route = (request, _) =>
        {
            var expected = kind == "picker" ? "/api/v1/identity/people" : "/api/v1/content/ingestion/sources";
            if (request.RequestUri!.AbsolutePath != expected) return null;
            calls++; entered.TrySetResult(); return returned.Task;
        };
        try
        {
            if (kind == "picker")
            {
                var group = new GroupDto(Guid.NewGuid(), session.CurrentProfile!.Id, "Original group", "Description", "en", "public", 1, "owner", []) { Status = "published" };
                host.Workspace.Grove.Groups.Add(group); host.Workspace.Grove.Group = group;
                host.Workspace.Grove.People.Query = "Original selected result";
            }
            var route = kind == "picker" ? "community" : "moderation";
            Assert.True(host.Main.Navigate(route)); host.Open();
            UserControl leaf;
            if (kind == "picker")
            {
                var parent = Assert.Single(host.Window.GetVisualDescendants().OfType<CommunityView>());
                leaf = Assert.Single(parent.GetLogicalDescendants().OfType<PeoplePickerView>());
                Assert.Same(parent.OwnedPeople, leaf); Assert.Same(host.Workspace.Grove.People, leaf.DataContext);
            }
            else
            {
                var parent = Assert.Single(host.Window.GetVisualDescendants().OfType<ModerationView>());
                leaf = Assert.Single(parent.GetLogicalDescendants().OfType<IngestionReviewView>());
                Assert.Same(parent.OwnedIngestion, leaf); Assert.Same(host.Workspace.Moderation.Ingestion, leaf.DataContext);
            }
            Assert.Null(BindingOperations.GetBindingExpressionBase(leaf, Control.DataContextProperty));
            var button = leaf.FindControl<Button>(kind == "picker" ? "SearchAction" : "LoadSourcesAction")!;
            var old = Assert.IsType<PresentationCommandSlot>(button.Command);
            Assert.False(old.CanExecute(null)); var expansion = leaf.GetLogicalAncestors().OfType<Expander>().First();
            expansion.IsExpanded = true; ProjectOwnedSettle(host.Window); Assert.True(old.CanExecute(null));
            new ButtonAutomationPeer(button).Invoke(); actual = Assert.IsAssignableFrom<Task>(original.ExecutionTask);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(actual.IsCompleted); returned.TrySetResult(response); await actual;
            Assert.Same(actual, original.ExecutionTask); Assert.Equal(1, calls);
            if (kind == "picker") Assert.Equal(person, Assert.Single(host.Workspace.Grove.People.People));
            else Assert.Equal(source, Assert.Single(host.Workspace.Moderation.Ingestion.Sources));
            Assert.True(host.Main.Navigate("about")); Assert.True(host.Main.Navigate(route)); ProjectOwnedSettle(host.Window);
            Assert.False(old.CanExecute(null)); old.Execute(null); Assert.Equal(1, calls); Assert.Same(actual, original.ExecutionTask);
        }
        catch (Exception error) { first = error; }
        finally
        {
            returned.TrySetResult(response); var cleanup = new PresentationCleanup(first);
            await ProjectOwnedJoin(actual, original.ExecutionTask, cleanup, first);
            await host.Finish(cleanup); cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task NativeDocumentsClickLeavingTheVisitOrOriginalActorCannotEnterNewDocument(bool changeActor)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null;
        try
        {
            Assert.True(host.Main.Navigate("bloom")); host.Open(); var source = host.Workspace.Bloom;
            var view = Assert.Single(host.Window.GetVisualDescendants().OfType<DocumentsView>());
            var button = view.FindControl<Button>("NewDocumentAction")!; var old = Assert.IsType<PresentationCommandSlot>(button.Command);
            Assert.False(source.IsEditing); Assert.True(old.CanExecute(null)); var clicks = 0;
            EventHandler<RoutedEventArgs> leave = (_, _) =>
            {
                clicks++;
                if (changeActor) session.CurrentProfile = session.Account!.Profiles[1];
                else Assert.True(host.Main.Navigate("about"));
            };
            button.Click += leave;
            try { new ButtonAutomationPeer(button).Invoke(); } finally { button.Click -= leave; }
            ProjectOwnedSettle(host.Window); Assert.Equal(1, clicks); Assert.False(source.IsEditing);
            if (!changeActor) Assert.True(host.Main.Navigate("bloom"));
            ProjectOwnedSettle(host.Window); old.Execute(null);
            Assert.False(old.CanExecute(null)); Assert.False(source.IsEditing);
        }
        catch (Exception error) { first = error; }
        finally { var cleanup = new PresentationCleanup(first); await host.Finish(cleanup); cleanup.ThrowIfFailed(); }
    }

    [AvaloniaFact]
    public async Task RawHomeStreamAndExistingPeoplePickerKeepTheirOriginalBindingRoutes()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null; Window? rawHomeWindow = null; Window? rawPeopleWindow = null;
        try
        {
            Assert.True(host.Main.Navigate("home")); host.Open();
            // This existing raw witness uses the genuine standalone route, not the owned shell position.
            var homeSource = Assert.IsType<HomeViewModel>(host.Main.CurrentModule);
            var rawHome = Assert.IsType<HomeView>(new ViewLocator().Build(homeSource)); rawHome.DataContext = homeSource;
            rawHomeWindow = new() { Content = rawHome, Width = 1440, Height = 1000 };
            rawHomeWindow.Show(); ProjectOwnedSettle(rawHomeWindow);
            var view = Assert.Single(rawHome.GetLogicalDescendants().OfType<DocumentsView>());
            Assert.Same(host.Workspace.Stream, view.DataContext);
            var button = view.FindControl<Button>("NewDocumentAction")!;
            Assert.Same(host.Workspace.Stream.NewDocumentCommand, button.Command);
            Assert.NotNull(BindingOperations.GetBindingExpressionBase(button, Button.CommandProperty));
            // This stream restricts kinds, but its original raw non-UI New command remains supported.
            new ButtonAutomationPeer(button).Invoke(); Assert.True(host.Workspace.Stream.IsEditing);
            Assert.NotNull(view.FindControl<ActionReviewView>("OriginalReview"));
            Assert.True(host.Main.Navigate("profile")); ProjectOwnedSettle(host.Window);
            // This same original raw leaf remains supported independently of the owned Hub child.
            var rawPeople = new PeopleView { DataContext = host.Workspace.People };
            rawPeopleWindow = new() { Content = rawPeople, Width = 1440, Height = 1000 };
            rawPeopleWindow.Show(); ProjectOwnedSettle(rawPeopleWindow);
            var picker = Assert.Single(rawPeople.GetLogicalDescendants().OfType<PeoplePickerView>());
            Assert.Same(host.Workspace.People.Picker, picker.DataContext);
            var search = picker.FindControl<Button>("SearchAction")!;
            Assert.Same(host.Workspace.People.Picker.SearchCommand, search.Command);
            Assert.NotNull(BindingOperations.GetBindingExpressionBase(search, Button.CommandProperty));
        }
        catch (Exception error) { first = error; }
        finally
        {
            var cleanup = new PresentationCleanup(first);
            if (rawPeopleWindow is not null) cleanup.Attempt(rawPeopleWindow.Close);
            if (rawHomeWindow is not null) cleanup.Attempt(rawHomeWindow.Close);
            await host.Finish(cleanup); cleanup.ThrowIfFailed();
        }
    }
}

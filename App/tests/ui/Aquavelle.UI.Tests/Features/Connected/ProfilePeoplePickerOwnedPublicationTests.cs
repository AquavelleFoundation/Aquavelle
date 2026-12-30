// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Profile;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    [AvaloniaFact]
    public async Task ProfilePickerKeepsItsOriginalNativeInputSelectedRowAndFullSearchAcrossTheVisit()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var host = new ProjectOwnedHost(session, _directory); var source = host.Workspace.People.Picker;
        var entered = PresentationSignal(); var returned = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var person = new ProfileDto { Id = Guid.NewGuid(), DisplayName = "Original selected profile", Bio = "Original result" };
        using var response = PresentationJson(new Page<ProfileDto>([person], null, null), PlatformJsonContext.Default.ProfilePage);
        Task? actual = null; Exception? first = null; var calls = 0; string? requestQuery = null; CancellationToken originalToken = default;
        gateway.Route = (request, ct) =>
        {
            if (request.Method != HttpMethod.Get || request.RequestUri!.AbsolutePath != "/api/v1/identity/people") return null;
            calls++; requestQuery = request.RequestUri.Query; originalToken = ct; entered.TrySetResult(); return returned.Task;
        };
        try
        {
            Assert.True(host.Main.Navigate("profile")); host.Open();
            var parent = Assert.Single(host.Window.GetVisualDescendants().OfType<PeopleView>());
            var view = Assert.Single(parent.GetLogicalDescendants().OfType<PeoplePickerView>());
            Assert.Same(parent.OwnedPicker, view); Assert.Same(source, view.DataContext);
            Assert.Null(BindingOperations.GetBindingExpressionBase(view, Control.DataContextProperty));
            var button = view.FindControl<Button>("SearchAction")!; var old = Assert.IsType<PresentationCommandSlot>(button.Command);
            Assert.Null(button.CommandParameter); Assert.Null(BindingOperations.GetBindingExpressionBase(button, Button.CommandProperty));
            Assert.False(old.CanExecute(null)); view.GetLogicalAncestors().OfType<Expander>().First().IsExpanded = true;
            ProjectOwnedSettle(host.Window); Assert.True(old.CanExecute(null));
            const string query = "தமிழ் & name/+";
            var queryBox = Assert.Single(view.GetLogicalDescendants().OfType<TextBox>()); queryBox.Text = query;
            ProjectOwnedSettle(host.Window); Assert.Equal(query, source.Query);
            new ButtonAutomationPeer(button).Invoke(); actual = Assert.IsAssignableFrom<Task>(source.SearchCommand.ExecutionTask);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal("?q=" + Uri.EscapeDataString(query) + "&limit=20", requestQuery);
            Assert.Equal(1, calls); Assert.False(actual.IsCompleted); Assert.False(originalToken.IsCancellationRequested);
            Assert.True(host.Main.Navigate("about")); Assert.True(host.Main.Navigate("profile")); ProjectOwnedSettle(host.Window);
            var currentParent = Assert.Single(host.Window.GetVisualDescendants().OfType<PeopleView>());
            var current = Assert.Single(currentParent.GetLogicalDescendants().OfType<PeoplePickerView>());
            Assert.NotSame(view, current); Assert.Same(source, current.DataContext); Assert.Same(currentParent.OwnedPicker, current);
            Assert.False(old.CanExecute(null)); old.Execute(null);
            Assert.Equal(1, calls); Assert.Same(actual, source.SearchCommand.ExecutionTask); Assert.False(actual.IsCompleted);
            Assert.False(originalToken.IsCancellationRequested); returned.TrySetResult(response); await actual; ProjectOwnedSettle(host.Window);
            Assert.Same(actual, source.SearchCommand.ExecutionTask); Assert.Equal(1, calls);
            var result = Assert.Single(source.People); Assert.Equal(person, result);
            current.GetLogicalAncestors().OfType<Expander>().First().IsExpanded = true; ProjectOwnedSettle(host.Window);
            var currentSlot = Assert.IsType<PresentationCommandSlot>(current.FindControl<Button>("SearchAction")!.Command);
            var rows = Assert.Single(current.GetLogicalDescendants().OfType<ListBox>());
            Assert.Same(source.People, rows.ItemsSource); rows.SelectedItem = result; ProjectOwnedSettle(host.Window);
            Assert.Same(result, source.Selected); Assert.Equal(person.Id, source.RequireSelection());
            Assert.Null(current.FindControl<Button>("SearchAction")!.Command); Assert.False(currentSlot.CanExecute(null));
            var selectedParent = Assert.Single(host.Window.GetVisualDescendants().OfType<PeopleView>());
            var selectedView = Assert.Single(selectedParent.GetLogicalDescendants().OfType<PeoplePickerView>());
            Assert.NotSame(current, selectedView); Assert.Same(source, selectedView.DataContext);
            selectedView.GetLogicalAncestors().OfType<Expander>().First().IsExpanded = true; ProjectOwnedSettle(host.Window);
            Assert.Same(result, Assert.Single(selectedView.GetLogicalDescendants().OfType<ListBox>()).SelectedItem);
            Assert.True(Assert.IsType<PresentationCommandSlot>(selectedView.FindControl<Button>("SearchAction")!.Command).CanExecute(null));
            Assert.False(old.CanExecute(null));
        }
        catch (Exception error) { first = error; }
        finally
        {
            returned.TrySetResult(response); var cleanup = new PresentationCleanup(first);
            await ProjectOwnedJoin(actual, source.SearchCommand.ExecutionTask, cleanup, first);
            await host.Finish(cleanup); cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task NativeProfilePickerClickCannotSearchAfterItsOriginalVisitOrActorRetires(bool changeActor)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var host = new ProjectOwnedHost(session, _directory); var source = host.Workspace.People.Picker;
        using var response = PresentationJson(new Page<ProfileDto>([], null, null), PlatformJsonContext.Default.ProfilePage);
        var calls = 0; Task? actual = null; Exception? first = null;
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath != "/api/v1/identity/people") return null;
            calls++; return Task.FromResult(response);
        };
        try
        {
            Assert.True(host.Main.Navigate("profile")); host.Open();
            var parent = Assert.Single(host.Window.GetVisualDescendants().OfType<PeopleView>());
            var view = Assert.Single(parent.GetLogicalDescendants().OfType<PeoplePickerView>());
            Assert.Same(source, view.DataContext); view.GetLogicalAncestors().OfType<Expander>().First().IsExpanded = true;
            ProjectOwnedSettle(host.Window); var query = Assert.Single(view.GetLogicalDescendants().OfType<TextBox>());
            query.Text = "Original native input"; ProjectOwnedSettle(host.Window); Assert.Equal(query.Text, source.Query);
            var button = view.FindControl<Button>("SearchAction")!; var old = Assert.IsType<PresentationCommandSlot>(button.Command);
            Assert.True(old.CanExecute(null)); Assert.Null(source.SearchCommand.ExecutionTask); var clicks = 0;
            EventHandler<RoutedEventArgs> retire = (_, _) =>
            {
                clicks++;
                if (changeActor) session.CurrentProfile = session.Profiles[1];
                else Assert.True(host.Main.Navigate("about"));
            };
            button.Click += retire;
            try { new ButtonAutomationPeer(button).Invoke(); actual = source.SearchCommand.ExecutionTask; }
            finally { button.Click -= retire; }
            ProjectOwnedSettle(host.Window); Assert.Equal(1, clicks); Assert.Equal(0, calls); Assert.Null(actual);
            Assert.False(old.CanExecute(null));
            if (!changeActor) Assert.True(host.Main.Navigate("profile"));
            ProjectOwnedSettle(host.Window); old.Execute(null);
            Assert.False(old.CanExecute(null)); Assert.Equal(0, calls); Assert.Null(source.SearchCommand.ExecutionTask);
        }
        catch (Exception error) { first = error; }
        finally
        {
            var cleanup = new PresentationCleanup(first);
            await ProjectOwnedJoin(actual, source.SearchCommand.ExecutionTask, cleanup, first);
            await host.Finish(cleanup); cleanup.ThrowIfFailed();
        }
    }
}

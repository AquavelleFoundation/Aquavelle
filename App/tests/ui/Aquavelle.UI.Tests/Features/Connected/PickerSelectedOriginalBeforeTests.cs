// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Localization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    [AvaloniaTheory] [InlineData("profile")] [InlineData("community")]
    public async Task ActualSelectedSourceClosesBothOwnedPickerPositionsBeforeTheOriginalRawNotification(string route)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null;
        try
        {
            if (route == "community")
            {
                var group = new GroupDto(Guid.NewGuid(), session.CurrentProfile!.Id, "Original group", "Description", "en", "public", 1, "owner", []) { Status = "published" };
                host.Workspace.Grove.Groups.Add(group); host.Workspace.Grove.Group = group;
            }
            Assert.True(host.Main.Navigate(route)); host.Open();
            var source = route == "profile" ? host.Workspace.People.Picker : host.Workspace.Grove.People;
            var view = Assert.Single(host.Window.GetVisualDescendants().OfType<PeoplePickerView>());
            view.GetLogicalAncestors().OfType<Expander>().First().IsExpanded = true; ProjectOwnedSettle(host.Window);
            var old = Assert.IsType<PresentationCommandSlot>(view.FindControl<Button>("SearchAction")!.Command);
            Assert.True(old.CanExecute(null)); var person = PickerBeforeProfile(); source.People.Add(person); var changing = 0;
            PropertyChangingEventHandler changingHandler = (_, args) =>
            {
                if (args.PropertyName != nameof(source.Selected)) return;
                changing++; Assert.Null(source.Selected); Assert.False(old.CanExecute(null)); old.Execute(null);
            };
            source.PropertyChanging += changingHandler;
            try
            {
                var rows = Assert.Single(view.GetLogicalDescendants().OfType<ListBox>());
                rows.SelectedItem = person; ProjectOwnedSettle(host.Window);
                Assert.Equal(1, changing); Assert.Same(person, source.Selected); Assert.False(old.CanExecute(null));
                var current = Assert.Single(host.Window.GetVisualDescendants().OfType<PeoplePickerView>());
                Assert.NotSame(view, current); Assert.Same(source, current.DataContext);
                current.GetLogicalAncestors().OfType<Expander>().First().IsExpanded = true; ProjectOwnedSettle(host.Window);
                Assert.Same(person, Assert.Single(current.GetLogicalDescendants().OfType<ListBox>()).SelectedItem);
                Assert.True(Assert.IsType<PresentationCommandSlot>(current.FindControl<Button>("SearchAction")!.Command).CanExecute(null));
                if (route == "community") Assert.Equal(person.Id, CommunityCurrentValues(host.Workspace.Grove).RecipientId);
            }
            finally { source.PropertyChanging -= changingHandler; }
        }
        catch (Exception error) { first = error; }
        finally { var failures = new PresentationCleanup(first); await host.Finish(failures); failures.ThrowIfFailed(); }
    }

    [AvaloniaTheory] [InlineData("selected-aba")] [InlineData("query-aba")] [InlineData("clear")]
    [InlineData("actor")] [InlineData("publisher")]
    public async Task OlderPickerInputCannotReviveAfterBorrowedSelectionQueryClearOrActorChange(string change)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var source = new PeoplePickerViewModel(session); var original = PickerBeforeProfile();
        var requested = PickerBeforeProfile(); source.Selected = original; source.Query = "  original raw query  "; var armed = true;
        source.PropertyChanging += (_, args) =>
        {
            if (!armed || args.PropertyName != nameof(source.Selected)) return;
            armed = false;
            if (change == "selected-aba") { source.Selected = PickerBeforeProfile(); source.Selected = original; }
            if (change == "query-aba") { source.Query = "newer query"; source.Query = "  original raw query  "; }
            if (change == "clear") { source.ClearPrivateContext(); source.Selected = original; }
            if (change == "actor") session.ProfileChoice = session.Profiles[1];
            if (change == "publisher") session.OriginalPresentationPublisher = input => input();
        };
        source.Selected = requested; Assert.NotSame(requested, source.Selected);
        if (change != "actor") Assert.Same(original, source.Selected);
        if (change == "clear" || change == "actor") Assert.Equal("", source.Query);
        else Assert.Equal("  original raw query  ", source.Query);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task InputFromActualRetirementCannotBeAdoptedAsTheOlderPickerOrigin(bool query)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var source = new PeoplePickerViewModel(session); var original = PickerBeforeProfile(); var newer = PickerBeforeProfile();
        source.Selected = original; var armed = true; var changing = 0;
        session.OriginalPresentationPublisher = input =>
        {
            if (armed) { armed = false; if (query) source.Query = "newer raw query"; else source.Selected = newer; }
            input();
        };
        source.PropertyChanging += (_, args) => { if (args.PropertyName == nameof(source.Selected)) changing++; };
        source.Selected = PickerBeforeProfile();
        Assert.Same(query ? original : newer, source.Selected); Assert.Equal(query ? 0 : 1, changing);
        Assert.Equal(query ? "newer raw query" : "", source.Query);
    }

    [AvaloniaFact]
    public async Task MandatoryPickerClearUsesItsOriginalRetirementAndDoesNotReenterTheMainPublisher()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var source = new PeoplePickerViewModel(session); var person = PickerBeforeProfile(); source.Selected = person; source.Query = " raw query "; source.People.Add(person);
        var published = 0; session.OriginalPresentationPublisher = original => { published++; original(); };
        source.ClearPrivateContext(); Assert.Null(source.Selected); Assert.Equal("", source.Query); Assert.Empty(source.People);
        Assert.Equal(0, published);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task PickerOriginalFailureAndDuplicateEntryKeepTheRawFirstWithoutRetry(bool afterCommit)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var source = new PeoplePickerViewModel(session); var person = PickerBeforeProfile(); var first = new IOException("original Picker failure"); var changes = 0;
        session.OriginalPresentationPublisher = original => { original(); original(); if (afterCommit) throw first; };
        source.PropertyChanging += (_, args) => { if (args.PropertyName == nameof(source.Selected)) { changes++; if (!afterCommit) throw first; } };
        Assert.Same(first, Assert.Throws<IOException>(() => source.Selected = person));
        session.OriginalPresentationPublisher = null;
        Assert.Equal(1, changes);
        if (afterCommit) Assert.Same(person, source.Selected); else Assert.Null(source.Selected);
    }

    [AvaloniaFact]
    public async Task StandalonePickerEqualityAndCommunityV1RestorePreserveTheExactRawProfileAndMessage()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "picker-before-locale.json")));
        var source = grove.People; var person = PickerBeforeProfile() with { DisplayName = "  raw name  ", Kind = "future-kind", Bio = " exact bio\n" };
        var changing = 0; source.PropertyChanging += (_, args) => { if (args.PropertyName == nameof(source.Selected)) changing++; };
        source.Selected = person; source.Selected = person with { }; Assert.Same(person, source.Selected); Assert.Equal(1, changing);
        Assert.Equal(person.Id, source.RequireSelection()); grove.MessageBody = "  retained message\n";
        var draft = grove.CaptureDraft(); grove.ClearPrivateContext(); grove.RestoreDraft(draft);
        Assert.Equal(person, source.Selected); Assert.Equal("  retained message\n", grove.MessageBody);
        Assert.Equal(person.Id, CommunityCurrentValues(grove).RecipientId);
        Assert.Equal(draft.ToJsonString(), grove.CaptureDraft().ToJsonString()); Assert.Null(session.OriginalPresentationPublisher);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task OriginalSearchTaskKeepsItsQueryAndSelectionDoesNotInventAnotherRead(bool changeQuery)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var source = new PeoplePickerViewModel(session); source.Query = "தமிழ் & raw/+";
        var person = PickerBeforeProfile(); var selected = PickerBeforeProfile(); var entered = PresentationSignal();
        var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var response = PresentationJson(new Page<ProfileDto>([person], null, null), PlatformJsonContext.Default.ProfilePage);
        var calls = 0; string? query = null; Task? actual = null; Exception? first = null;
        http.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath != "/api/v1/identity/people") return null;
            calls++; query = request.RequestUri.Query; entered.TrySetResult(); return release.Task;
        };
        try
        {
            actual = source.SearchCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Same(actual, source.SearchCommand.ExecutionTask); Assert.False(actual.IsCompleted);
            if (changeQuery) { source.Query = "newer"; source.Query = "தமிழ் & raw/+"; } else source.Selected = selected;
            Assert.False(actual.IsCompleted); release.TrySetResult(response); await actual;
            Assert.Equal(1, calls); Assert.Equal("?q=" + Uri.EscapeDataString("தமிழ் & raw/+") + "&limit=20", query);
            if (changeQuery) Assert.Empty(source.People);
            else { Assert.Same(selected, source.Selected); Assert.Equal(person, Assert.Single(source.People)); }
        }
        catch (Exception error) { first = error; }
        finally
        {
            release.TrySetResult(response); var failures = new PresentationCleanup(first);
            await ProjectOwnedJoin(actual, source.SearchCommand.ExecutionTask, failures, first); failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task PublicProfileReadKeepsTheOriginalTaskButCannotPublishAfterSelectedAba()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var owner = new PeopleViewModel(session, new NoFiles()); var original = PickerBeforeProfile(); owner.Picker.Selected = original;
        var entered = PresentationSignal(); var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var response = PresentationJson(original, PlatformJsonContext.Default.ProfileDto); var publicReads = 0; var portfolioReads = 0;
        Task? actual = null; Exception? first = null;
        http.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == $"/api/v1/identity/profiles/{original.Id:D}/public")
            { publicReads++; entered.TrySetResult(); return release.Task; }
            if (request.RequestUri.AbsolutePath.Contains("/portfolio", StringComparison.Ordinal)) portfolioReads++;
            return null;
        };
        try
        {
            actual = owner.FindProfileCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Same(actual, owner.FindProfileCommand.ExecutionTask);
            owner.Picker.Selected = PickerBeforeProfile(); owner.Picker.Selected = original;
            Assert.False(actual.IsCompleted); release.TrySetResult(response); await actual;
            Assert.Equal(1, publicReads); Assert.Equal(0, portfolioReads); Assert.Null(owner.PublicProfile); Assert.Same(original, owner.Picker.Selected);
        }
        catch (Exception error) { first = error; }
        finally
        {
            release.TrySetResult(response); var failures = new PresentationCleanup(first);
            await ProjectOwnedJoin(actual, owner.FindProfileCommand.ExecutionTask, failures, first); failures.ThrowIfFailed();
        }
    }

    private static ProfileDto PickerBeforeProfile() => new() { Id = Guid.NewGuid(), DisplayName = "Original Picker profile", Bio = "Original fixture profile" };
}

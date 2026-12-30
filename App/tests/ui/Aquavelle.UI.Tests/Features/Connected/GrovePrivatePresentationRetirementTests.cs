// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Modules.Chat;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// SOURCE ONLY / UNRUN. Actual product setters, mandatory clear and adapter are used
// with the maintained in-memory Session fixture. No native Chat layout is proved.
public sealed partial class CloudSessionTests
{
    private static GroveChatPresentation AttachPrivateRetirementAdapter(CommunityViewModel owner, AppLocaleService locale)
    {
        var view = new CommunityView();
        IDataTemplate Template(string key) => Assert.IsAssignableFrom<IDataTemplate>(view.Resources[key]);
        var adapter = new GroveChatPresentation(owner, locale, new ChatPresentationTemplates(Message: Template("GroveMessageTemplate"),
            Status: Template("GroveStatusTemplate"), Conversation: Template("GroveConversationTemplate"), Composer: Template("GroveFullComposerTemplate")));
        try { adapter.Attach(); adapter.UpdateLayout(844, 1, null); Assert.True(adapter.IsAdmitted); return adapter; }
        catch { adapter.Dispose(); throw; }
    }

    [AvaloniaTheory]
    [InlineData("Groups")] [InlineData("Conversations")] [InlineData("Messages")] [InlineData("Notifications")]
    public async Task GroveDirectClearRetiresBeforeOriginalChangingAndDoesNotReadmitMidClear(string property)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); var locale = new AppLocaleService(Path.Combine(_directory, "grove-direct-clear.json"));
        using var owner = new CommunityViewModel(session, review, locale); owner.MessageBody = "Original private draft";
        using var adapter = AttachPrivateRetirementAdapter(owner, locale); var old = Assert.IsType<GroveComposer>(adapter.Composer); var observed = false;
        PropertyChangingEventHandler changing = (_, e) =>
        {
            if (e.PropertyName != property) return;
            observed = true; Assert.False(old.IsCurrent); Assert.Equal("", old.MessageBody); Assert.False(old.RefreshCommand.CanExecute(null));
            adapter.UpdateLayout(844, 1, null); Assert.False(adapter.IsAdmitted); Assert.Null(adapter.Composer);
            old.MessageBody = "A stale composer must not write"; Assert.Equal("Original private draft", owner.MessageBody);
        };
        owner.PropertyChanging += changing;
        try { owner.ClearPrivateContext(); } finally { owner.PropertyChanging -= changing; }
        Assert.True(observed); Assert.False(old.IsCurrent); Assert.True(adapter.IsAdmitted); Assert.NotSame(old, adapter.Composer);
        Assert.Empty(owner.Conversations); Assert.Empty(owner.Messages); Assert.Empty(owner.People.People); Assert.Equal("", owner.MessageBody);
    }

    [AvaloniaTheory]
    [InlineData("People")] [InlineData("Selected")] [InlineData("Query")]
    public async Task GroveIndependentPickerClearKeepsAllMidClearRecipientsUnavailable(string property)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); var locale = new AppLocaleService(Path.Combine(_directory, "grove-picker-clear.json"));
        using var owner = new CommunityViewModel(session, review, locale);
        var person = new ProfileDto { Id = Guid.NewGuid(), DisplayName = "Original intended recipient" };
        owner.People.People.Add(person); owner.People.Selected = person; owner.People.Query = "Original query";
        using var adapter = AttachPrivateRetirementAdapter(owner, locale); var old = Assert.IsType<GroveComposer>(adapter.Composer); var observed = false;
        PropertyChangingEventHandler changing = (_, e) =>
        {
            if (e.PropertyName != property) return;
            observed = true; Assert.False(old.IsCurrent); Assert.Equal("", old.PeerName); Assert.False(old.SearchCommand.CanExecute(null));
            adapter.UpdateLayout(844, 1, null); Assert.False(adapter.IsAdmitted);
        };
        owner.People.PropertyChanging += changing;
        try { owner.People.ClearPrivateContext(); } finally { owner.People.PropertyChanging -= changing; }
        Assert.True(observed); Assert.Null(owner.People.Selected); Assert.Equal("", owner.People.Query); Assert.Empty(owner.People.People);
        Assert.False(old.IsCurrent); Assert.True(adapter.IsAdmitted); Assert.NotSame(old, adapter.Composer);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task GroveNestedMandatoryClearDoesNotReopenInsideTheOuterCall(bool pickerOnly)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); var locale = new AppLocaleService(Path.Combine(_directory, "grove-nested-clear.json"));
        using var owner = new CommunityViewModel(session, review, locale); using var adapter = AttachPrivateRetirementAdapter(owner, locale);
        var old = Assert.IsType<GroveComposer>(adapter.Composer); var nested = false;
        PropertyChangingEventHandler changing = (_, e) =>
        {
            if (nested || e.PropertyName != (pickerOnly ? "People" : "Groups")) return;
            nested = true;
            if (pickerOnly) owner.People.ClearPrivateContext(); else owner.ClearPrivateContext();
            adapter.UpdateLayout(844, 1, null); Assert.False(adapter.IsAdmitted); Assert.False(old.IsCurrent);
        };
        if (pickerOnly) owner.People.PropertyChanging += changing; else owner.PropertyChanging += changing;
        try { if (pickerOnly) owner.People.ClearPrivateContext(); else owner.ClearPrivateContext(); }
        finally { if (pickerOnly) owner.People.PropertyChanging -= changing; else owner.PropertyChanging -= changing; }
        Assert.True(nested); Assert.True(adapter.IsAdmitted); Assert.False(old.IsCurrent); Assert.NotSame(old, adapter.Composer);
    }

    [AvaloniaFact]
    public async Task GroveClearRetainsOriginalAndCompletionNotificationFailuresInOrder()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); var locale = new AppLocaleService(Path.Combine(_directory, "grove-failed-clear.json"));
        using var owner = new CommunityViewModel(session, review, locale); using var adapter = AttachPrivateRetirementAdapter(owner, locale);
        var old = Assert.IsType<GroveComposer>(adapter.Composer); var first = new InvalidOperationException("Original clear observer"); var later = new ApplicationException("Completion observer");
        PropertyChangingEventHandler changing = (_, e) => { if (e.PropertyName == nameof(owner.Groups)) throw first; };
        PropertyChangedEventHandler changed = (_, e) => { if (e.PropertyName == nameof(owner.PrivatePresentationInput)) throw later; };
        owner.PropertyChanging += changing; owner.PropertyChanged += changed;
        try
        {
            var failure = Assert.Throws<AggregateException>(owner.ClearPrivateContext);
            Assert.Collection(failure.InnerExceptions, error => Assert.Same(first, error), error => Assert.Same(later, error));
        }
        finally { owner.PropertyChanging -= changing; owner.PropertyChanged -= changed; }
        Assert.Empty(owner.Groups); Assert.Empty(owner.Conversations); Assert.Empty(owner.Messages); Assert.Empty(owner.People.People);
        adapter.UpdateLayout(844, 1, null); Assert.True(adapter.IsAdmitted); Assert.False(old.IsCurrent);
    }

    [AvaloniaTheory]
    [InlineData("recipient")] [InlineData("conversation")]
    public async Task GroveRefusedOriginalInputCannotReactivateTheRetainedSamePeerComposer(string input)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); var locale = new AppLocaleService(Path.Combine(_directory, "grove-refused-input.json"));
        using var owner = new CommunityViewModel(session, review, locale);
        var person = new ProfileDto { Id = Guid.NewGuid(), DisplayName = "Original recipient" };
        var peer = new ConversationDto(person.Id, person.DisplayName, "granted", ConnectedReadTime);
        if (input == "recipient") owner.People.Selected = person; else owner.Conversation = peer;
        using var adapter = AttachPrivateRetirementAdapter(owner, locale); var old = Assert.IsType<GroveComposer>(adapter.Composer);
        var originalPublisher = session.OriginalPresentationPublisher; session.OriginalPresentationPublisher = _ => { };
        try
        {
            if (input == "recipient") owner.People.Selected = person with { Id = Guid.NewGuid() };
            else owner.Conversation = peer with { ProfileId = Guid.NewGuid() };
        }
        finally { session.OriginalPresentationPublisher = originalPublisher; }
        Assert.Same(input == "recipient" ? person : null, owner.People.Selected);
        Assert.Same(input == "conversation" ? peer : null, owner.Conversation);
        Assert.False(old.IsCurrent); adapter.UpdateLayout(844, 1, null); Assert.True(adapter.IsAdmitted); Assert.False(old.IsCurrent);
    }

    [AvaloniaTheory]
    [InlineData("recipient")] [InlineData("conversation")]
    public async Task GroveThrowingOriginalChangingCannotReviveAnUncommittedSamePeerAttempt(string input)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); var locale = new AppLocaleService(Path.Combine(_directory, "grove-throwing-input.json"));
        using var owner = new CommunityViewModel(session, review, locale);
        var person = new ProfileDto { Id = Guid.NewGuid(), DisplayName = "Original recipient" };
        var peer = new ConversationDto(person.Id, person.DisplayName, "granted", ConnectedReadTime);
        if (input == "recipient") owner.People.Selected = person; else owner.Conversation = peer;
        using var adapter = AttachPrivateRetirementAdapter(owner, locale); var old = Assert.IsType<GroveComposer>(adapter.Composer); var first = new InvalidOperationException("Original input observer");
        PropertyChangingEventHandler changing = (_, e) =>
        {
            if (e.PropertyName != (input == "recipient" ? "Selected" : "Conversation")) return;
            Assert.False(old.IsCurrent); throw first;
        };
        if (input == "recipient") owner.People.PropertyChanging += changing; else owner.PropertyChanging += changing;
        try
        {
            var failure = Assert.Throws<InvalidOperationException>(() =>
            { if (input == "recipient") owner.People.Selected = person with { Id = Guid.NewGuid() }; else owner.Conversation = peer with { ProfileId = Guid.NewGuid() }; });
            Assert.Same(first, failure);
        }
        finally { if (input == "recipient") owner.People.PropertyChanging -= changing; else owner.PropertyChanging -= changing; }
        Assert.False(old.IsCurrent); adapter.UpdateLayout(844, 1, null); Assert.True(adapter.IsAdmitted); Assert.False(old.IsCurrent);
    }

    [AvaloniaFact]
    public async Task GroveActualActorAttemptRetiresBeforeBorrowedChangingEvenWhenItsWriteThrows()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); var locale = new AppLocaleService(Path.Combine(_directory, "grove-actor-input.json"));
        using var owner = new CommunityViewModel(session, review, locale); using var adapter = AttachPrivateRetirementAdapter(owner, locale);
        var old = Assert.IsType<GroveComposer>(adapter.Composer); var original = session.Account!; var first = new InvalidOperationException("Actor observer"); var observed = false;
        PropertyChangingEventHandler changing = (_, e) =>
        { if (e.PropertyName == nameof(session.Account)) { observed = true; Assert.Same(original, session.Account); Assert.False(old.IsCurrent); throw first; } };
        session.PropertyChanging += changing;
        try { Assert.Same(first, Assert.Throws<InvalidOperationException>(() => session.Account = original with { EmailVerified = !original.EmailVerified })); }
        finally { session.PropertyChanging -= changing; }
        Assert.True(observed); Assert.Same(original, session.Account); Assert.False(old.IsCurrent);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task GroveRetainedPickerStopOrDisposeClosesItsInputWhileCommunityRemainsAlive(bool dispose)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); var locale = new AppLocaleService(Path.Combine(_directory, "grove-child-lifetime.json"));
        using var owner = new CommunityViewModel(session, review, locale); owner.MessageBody = "Parent draft remains owned"; owner.People.Query = "Child query";
        using var adapter = AttachPrivateRetirementAdapter(owner, locale); var old = Assert.IsType<GroveComposer>(adapter.Composer);
        Assert.NotNull(owner.People.SelectedPresentationInput);
        if (dispose) owner.People.Dispose();
        else
        {
            var failures = new PresentationCleanup(); var actual = owner.People.BeginStop(failures);
            await actual; failures.ThrowIfFailed();
        }
        Assert.True(owner.IsPresentationAlive); Assert.Null(owner.People.SelectedPresentationInput); Assert.False(old.IsCurrent);
        Assert.False(old.SearchCommand.CanExecute(null)); Assert.False(old.PrepareCommand.CanExecute(null));
        old.MessageBody = "Closed old composer"; old.PeopleQuery = "Closed query";
        Assert.Equal("Parent draft remains owned", owner.MessageBody); Assert.Equal("Child query", owner.People.Query);
        adapter.UpdateLayout(844, 1, null); Assert.False(adapter.IsAdmitted); Assert.Null(adapter.Composer);
        owner.People.ClearPrivateContext(); // A new clear input cannot revive an actually stopped/disposed child.
        adapter.UpdateLayout(844, 1, null); Assert.Null(owner.People.SelectedPresentationInput); Assert.False(adapter.IsAdmitted); Assert.True(owner.IsPresentationAlive);
    }

    [AvaloniaFact]
    public async Task GroveSameRootPagingAndRawTypingKeepTheActualComposerAndDraft()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); var locale = new AppLocaleService(Path.Combine(_directory, "grove-same-input.json"));
        using var owner = new CommunityViewModel(session, review, locale); using var adapter = AttachPrivateRetirementAdapter(owner, locale);
        var original = Assert.IsType<GroveComposer>(adapter.Composer); var scope = adapter.PresentationScope;
        original.MessageBody = "Raw unsent text العربية"; original.PeopleQuery = "Same recipient search";
        owner.Conversations.Add(new(Guid.NewGuid(), "Additional same-root page", "granted", ConnectedReadTime));
        owner.People.People.Add(new() { Id = Guid.NewGuid(), DisplayName = "Additional same-root person" });
        Assert.Same(scope, adapter.PresentationScope); Assert.Same(original, adapter.Composer); Assert.True(original.IsCurrent);
        Assert.Equal("Raw unsent text العربية", owner.MessageBody); Assert.Equal(owner.MessageBody, original.MessageBody);
        Assert.Equal("Same recipient search", owner.People.Query); Assert.Equal(owner.People.Query, original.PeopleQuery);
        Assert.Single(original.People); Assert.Single(adapter.Conversations);
    }
}

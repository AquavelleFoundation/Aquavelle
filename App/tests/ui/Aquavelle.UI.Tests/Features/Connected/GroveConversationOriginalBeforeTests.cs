// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    [AvaloniaFact]
    public async Task ActualMainClosesTheOldCommunityRootBeforeOriginalConversationChanging()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null;
        try
        {
            Assert.True(host.Main.Navigate("community")); host.Open();
            var grove = host.Workspace.Grove;
            var view = Assert.Single(host.Window.GetVisualDescendants().OfType<CommunityView>());
            var old = Assert.IsType<PresentationCommandSlot>(view.FindControl<Button>("RefreshAction")!.Command);
            Assert.True(old.CanExecute(null)); var changing = 0;
            PropertyChangingEventHandler changingHandler = (_, args) =>
            {
                if (args.PropertyName != nameof(grove.Conversation)) return;
                changing++; Assert.Null(grove.Conversation); Assert.False(old.CanExecute(null)); old.Execute(null);
            };
            grove.PropertyChanging += changingHandler;
            try
            {
                var peer = OriginalBeforePeer(); grove.Conversation = peer;
                Assert.Equal(1, changing); Assert.Same(peer, grove.Conversation); Assert.False(old.CanExecute(null));
                ProjectOwnedSettle(host.Window);
                var current = Assert.Single(host.Window.GetVisualDescendants().OfType<CommunityView>());
                Assert.NotSame(view, current); Assert.Same(grove, current.DataContext);
                Assert.True(Assert.IsType<PresentationCommandSlot>(current.FindControl<Button>("RefreshAction")!.Command).CanExecute(null));
            }
            finally { grove.PropertyChanging -= changingHandler; }
        }
        catch (Exception error) { first = error; }
        finally { var failures = new PresentationCleanup(first); await host.Finish(failures); failures.ThrowIfFailed(); }
    }

    [AvaloniaTheory] [InlineData("publisher")] [InlineData("changing")] [InlineData("changed")]
    public async Task SupersededConversationCommandDoesNotReadTheNewerPeer(string phase)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "conversation-phase.json")));
        var selected = OriginalBeforePeer(); var newer = OriginalBeforePeer(); grove.Conversations.Add(selected); grove.Conversations.Add(newer);
        var reads = 0; http.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("/messages", StringComparison.Ordinal)) reads++;
            return null;
        };
        var armed = true;
        void NewerInput() { if (!armed) return; armed = false; grove.Conversation = newer; }
        if (phase == "publisher") session.OriginalPresentationPublisher = original => { NewerInput(); original(); };
        if (phase == "changing") grove.PropertyChanging += (_, args) => { if (args.PropertyName == nameof(grove.Conversation)) NewerInput(); };
        if (phase == "changed") grove.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(grove.Conversation)) NewerInput(); };
        await grove.SelectConversationCommand.ExecuteAsync(selected);
        Assert.Same(newer, grove.Conversation); Assert.Equal(0, reads); Assert.Null(grove.LoadedMessagePeer);
    }

    [AvaloniaTheory] [InlineData("message-aba")] [InlineData("conversation-aba")] [InlineData("restore")]
    [InlineData("actor")] [InlineData("publisher")]
    public async Task BorrowedChangingCannotMakeAnOlderSelectionCurrentAgain(string change)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "conversation-aba.json")));
        var original = OriginalBeforePeer(); var selected = OriginalBeforePeer(); var other = OriginalBeforePeer();
        grove.Conversation = original; grove.Conversations.Add(selected);
        var draft = grove.CaptureDraft(); var armed = true; var reads = 0;
        http.Route = (request, _) => { if (request.RequestUri!.AbsolutePath.Contains("/messages", StringComparison.Ordinal)) reads++; return null; };
        grove.PropertyChanging += (_, args) =>
        {
            if (!armed || args.PropertyName != nameof(grove.Conversation)) return;
            armed = false;
            if (change == "message-aba") { grove.MessageBody = "newer exact draft"; grove.MessageBody = ""; }
            if (change == "conversation-aba") { grove.Conversation = other; grove.Conversation = original; }
            if (change == "restore") grove.RestoreDraft(draft);
            if (change == "actor") session.ProfileChoice = session.Profiles[1];
            if (change == "publisher") session.OriginalPresentationPublisher = action => action();
        };
        await grove.SelectConversationCommand.ExecuteAsync(selected);
        Assert.NotSame(selected, grove.Conversation); Assert.Equal(0, reads);
        if (change != "actor") Assert.Equal(original.ProfileId, grove.Conversation!.ProfileId);
        Assert.Equal("", grove.MessageBody);
    }

    [AvaloniaFact]
    public async Task DuplicateOriginalEntryCannotDuplicateTheConversationCommitOrCapture()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "conversation-once.json")));
        var order = new List<string>(); var changing = 0; var changed = 0;
        session.OriginalPresentationPublisher = original => { order.Add("before"); original(); original(); order.Add("after"); };
        grove.PropertyChanging += (_, args) => { if (args.PropertyName == nameof(grove.Conversation)) { changing++; order.Add("changing"); } };
        grove.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(grove.Conversation)) { changed++; order.Add("changed"); } };
        var peer = OriginalBeforePeer(); grove.Conversation = peer;
        Assert.Equal(["before", "changing", "changed", "after"], order); Assert.Equal(1, changing); Assert.Equal(1, changed);
        Assert.Same(peer, grove.Conversation);
        Assert.Equal(peer.ProfileId, CommunityCurrentValues(grove).RecipientId);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task OriginalConversationFailureIsNotRetriedOrReplaced(bool afterCommit)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "conversation-error.json")));
        var failure = new IOException("original conversation source failure"); var entries = 0; var changes = 0;
        session.OriginalPresentationPublisher = original => { entries++; original(); if (afterCommit) throw failure; };
        grove.PropertyChanging += (_, args) => { if (args.PropertyName == nameof(grove.Conversation)) { changes++; if (!afterCommit) throw failure; } };
        var peer = OriginalBeforePeer();
        var observed = Assert.Throws<IOException>(() => grove.Conversation = peer);
        session.OriginalPresentationPublisher = null;
        Assert.Same(failure, observed); Assert.Equal(1, entries); Assert.Equal(1, changes);
        if (afterCommit) Assert.Same(peer, grove.Conversation); else Assert.Null(grove.Conversation);
    }

    [AvaloniaFact]
    public async Task StandaloneValueEqualityAndVersionOneDraftKeepTheirOriginalRawMeaning()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "conversation-raw.json")));
        Assert.Null(session.OriginalPresentationPublisher);
        var peer = OriginalBeforePeer(); var changing = 0; var changed = 0;
        grove.PropertyChanging += (_, args) => { if (args.PropertyName == nameof(grove.Conversation)) changing++; };
        grove.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(grove.Conversation)) changed++; };
        grove.Conversation = peer; grove.Conversation = peer with { };
        Assert.Same(peer, grove.Conversation); Assert.Equal(1, changing); Assert.Equal(1, changed);
        grove.MessageBody = "  exact raw message\nwith retained spacing  "; var draft = grove.CaptureDraft();
        grove.MessageBody = "later input"; grove.Conversation = null; grove.RestoreDraft(draft);
        Assert.Equal(peer, grove.Conversation); Assert.Equal("  exact raw message\nwith retained spacing  ", grove.MessageBody);
        Assert.Equal(draft.ToJsonString(), grove.CaptureDraft().ToJsonString());
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task CurrentOriginalSelectionRetainsItsFullReadTaskAndNeverRetargetsIt(bool equalRecord)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "conversation-task.json")));
        var original = OriginalBeforePeer(); var selected = equalRecord ? original with { } : original;
        if (equalRecord) grove.Conversation = original;
        grove.Conversations.Add(selected); var entered = PresentationSignal(); var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var paths = new List<string>(); Task? actual = null; Exception? first = null;
        using var response = PresentationJson(new Page<MessageDto>([], null, null), PlatformJsonContext.Default.MessagePage);
        http.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("/messages", StringComparison.Ordinal))
            { paths.Add(request.RequestUri.PathAndQuery); entered.TrySetResult(); return release.Task; }
            return null;
        };
        try
        {
            actual = grove.SelectConversationCommand.ExecuteAsync(selected);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Same(actual, grove.SelectConversationCommand.ExecutionTask); Assert.False(actual.IsCompleted);
            Assert.Same(original, grove.Conversation);
            grove.Conversation = OriginalBeforePeer(); // Retire the old read without retargeting its original HTTP Task.
            Assert.False(actual.IsCompleted); release.TrySetResult(response); await actual;
            Assert.Equal([$"/api/v1/community/conversations/{original.ProfileId:D}/messages?limit=20"], paths);
            Assert.Null(grove.LoadedMessagePeer); Assert.Empty(grove.Messages);
        }
        catch (Exception error) { first = error; }
        finally
        {
            release.TrySetResult(response); var failures = new PresentationCleanup(first);
            await ProjectOwnedJoin(actual, grove.SelectConversationCommand.ExecutionTask, failures, first); failures.ThrowIfFailed();
        }
    }

    private static ConversationDto OriginalBeforePeer() => new(Guid.NewGuid(), "Source fixture peer", "accepted", null);
}

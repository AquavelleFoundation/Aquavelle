// SPDX-License-Identifier: MPL-2.0
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Innvt.Framework.Modules.Chat;

namespace Aquavelle.UI.Tests.Features.Community;

/// <summary>Owned in-memory HTTP fixtures exercise the actual host commands; no live service or Chat UI is implied.</summary>
public sealed class GroveConversationBoundaryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-grove-boundary-" + Guid.NewGuid().ToString("N"));

    [AvaloniaFact] public async Task LatePeerPageKeepsAcceptedWindowAndCurrentDraft()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway);
        using var review = new ActionReviewViewModel(session); var locale = Locale();
        using var grove = new CommunityViewModel(session, review, locale);
        var peer = Peer(); var other = Peer(); var accepted = Message(gateway.ProfileId, peer.ProfileId, "Accepted earlier");
        gateway.Route = (_, _) => Task.FromResult(Json(new Page<MessageDto>([accepted], null, null), PlatformJsonContext.Default.MessagePage));
        grove.Conversation = peer; await grove.LoadMessagesCommand.ExecuteAsync(null); Assert.True(grove.HasCurrentMessageWindow);
        var started = Signal(); var released = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (_, _) => { started.TrySetResult(); return released.Task; };
        var pending = grove.LoadMessagesCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        grove.Conversation = other; grove.MessageBody = "The current unsent draft";
        released.SetResult(Json(new Page<MessageDto>([Message(gateway.ProfileId, peer.ProfileId, "Late result")], null, null), PlatformJsonContext.Default.MessagePage));
        await pending;
        Assert.Equal(accepted, Assert.Single(grove.Messages)); Assert.Equal(peer.ProfileId, grove.LoadedMessagePeer);
        Assert.Equal(other.ProfileId, grove.Conversation!.ProfileId); Assert.Equal("The current unsent draft", grove.MessageBody);
        Assert.False(grove.HasMoreMessages); Assert.False(grove.HasCurrentMessageWindow); Assert.False(grove.CanApproveMessage); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaFact] public async Task OpaqueOlderPageAccumulatesInTimeOrderAndRejectsForeignOrChangedMessagesAtomically()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale());
        var peer = Peer(); var at = DateTimeOffset.Parse("2026-01-01T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var recent = Message(gateway.ProfileId, peer.ProfileId, "Recent") with { CreatedAtUtc = at };
        var middle = Message(peer.ProfileId, gateway.ProfileId, "Middle") with { CreatedAtUtc = at.AddMinutes(-1) };
        var oldest = Message(gateway.ProfileId, peer.ProfileId, "Older") with { CreatedAtUtc = at.AddMinutes(-2) };
        var cursor = Convert.ToBase64String(Encoding.ASCII.GetBytes("offset:20"));
        var next = Convert.ToBase64String(Encoding.ASCII.GetBytes("offset:40")); var calls = 0;
        gateway.Route = (request, _) =>
        {
            Assert.Equal(gateway.ProfileId.ToString("D"), Assert.Single(request.Headers.GetValues("X-Aquavelle-Profile")));
            Assert.Contains("limit=20", request.RequestUri!.Query, StringComparison.Ordinal);
            var page = ++calls switch
            {
                1 => new Page<MessageDto>([recent, middle], cursor, null),
                2 => new Page<MessageDto>([oldest, middle with { Status = "read" }], next, null),
                3 => new Page<MessageDto>([Message(Guid.NewGuid(), peer.ProfileId, "Foreign participant")], null, null),
                _ => new Page<MessageDto>([oldest with { Body = "Changed immutable body" }], null, null)
            };
            if (calls == 2) Assert.Contains("cursor=" + Uri.EscapeDataString(cursor), request.RequestUri.Query, StringComparison.Ordinal);
            return Task.FromResult(Json(page, PlatformJsonContext.Default.MessagePage));
        };
        grove.Conversation = peer; grove.MessageBody = "Keep this draft";
        await grove.LoadMessagesCommand.ExecuteAsync(null); Assert.True(grove.HasMoreMessages);
        await grove.OlderMessagesCommand.ExecuteAsync(null);
        Assert.Equal(new[] { oldest.Id, middle.Id, recent.Id }, grove.Messages.Select(row => row.Id).ToArray());
        Assert.Equal("read", grove.Messages[1].Status); Assert.True(grove.HasMoreMessages);
        var accepted = grove.Messages.ToArray();
        await grove.OlderMessagesCommand.ExecuteAsync(null); Assert.Equal(accepted, grove.Messages.ToArray());
        await grove.OlderMessagesCommand.ExecuteAsync(null); Assert.Equal(accepted, grove.Messages.ToArray());
        Assert.True(grove.HasMoreMessages); Assert.Equal("Keep this draft", grove.MessageBody); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaFact] public async Task ProfileChangePreservesOldDraftBeforeCancellationAndRejectsLateOldProfilePage()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); var selected = Peer(); grove.Conversation = selected; grove.MessageBody = "Old profile draft";
        JsonObject? saved = null; session.PreserveDraftsAsync = _ => { saved = grove.CaptureDraft(); return Task.CompletedTask; };
        var started = Signal(); var released = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var peer = selected.ProfileId;
        gateway.Route = (_, _) => { started.TrySetResult(); return released.Task; };
        var pending = grove.LoadMessagesCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        session.ProfileChoice = session.Profiles[1];
        Assert.Equal(session.Profiles[1].Id, session.CurrentProfile!.Id); Assert.Empty(grove.Messages); Assert.Null(grove.LoadedMessagePeer);
        grove.MessageBody = "New profile draft";
        released.SetResult(Json(new Page<MessageDto>([Message(gateway.ProfileId, peer, "Old profile response")], null, null), PlatformJsonContext.Default.MessagePage));
        await pending;
        Assert.Equal("Old profile draft", saved!["MessageBody"]!.GetValue<string>());
        Assert.Empty(grove.Messages); Assert.Equal("New profile draft", grove.MessageBody); Assert.False(grove.CanApproveMessage);
    }

    [AvaloniaFact] public async Task BoundedConversationWindowStopsWithAnActualCursorAndRefreshStartsANewWindow()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); var calls = 0;
        gateway.Route = (request, _) =>
        {
            var query = request.RequestUri!.Query;
            var count = query.Contains("limit=16", StringComparison.Ordinal) ? 16 : 20;
            var cursor = Convert.ToBase64String(Encoding.ASCII.GetBytes("offset:" + (++calls * 20)));
            return Task.FromResult(Json(new Page<ConversationDto>(Enumerable.Range(0, count).Select(_ => Peer()).ToArray(), cursor, null), PlatformJsonContext.Default.ConversationPage));
        };
        await grove.LoadConversationsCommand.ExecuteAsync(null);
        for (var index = 0; index < 12; index++) await grove.MoreConversationsCommand.ExecuteAsync(null);
        Assert.Equal(256, grove.Conversations.Count); Assert.False(grove.HasMoreConversations);
        Assert.Equal(AppText.Get("ui.community.window.limit"), grove.Status);
        await grove.MoreConversationsCommand.ExecuteAsync(null); Assert.Equal(13, calls);
        await grove.LoadConversationsCommand.ExecuteAsync(null);
        Assert.Equal(20, grove.Conversations.Count); Assert.True(grove.HasMoreConversations); Assert.Equal(14, calls);
    }

    [AvaloniaFact] public async Task ConfirmedBlockResetsOnlyThePresentationWindowAndMessageApprovalBinding()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); var peer = Peer(); grove.Conversation = peer;
        var cursor = Convert.ToBase64String(Encoding.ASCII.GetBytes("offset:20"));
        gateway.Route = (request, _) => Task.FromResult(Json(new Page<MessageDto>([Message(gateway.ProfileId, peer.ProfileId, "Earlier")], cursor, null), PlatformJsonContext.Default.MessagePage));
        await grove.LoadMessagesCommand.ExecuteAsync(null); Assert.True(grove.HasMoreMessages);
        grove.MessageBody = "Keep this reviewed draft";
        gateway.Route = async (request, ct) => Json(Preparation(gateway.ProfileId, await ReadMessage(request, ct)), PlatformJsonContext.Default.PreparedActionDto);
        await grove.PrepareMessageCommand.ExecuteAsync(null); Assert.True(grove.CanApproveMessage); var exact = review.CurrentMessageReview;
        gateway.Route = (request, _) =>
        {
            Assert.Equal($"/api/v1/community/blocks/{peer.ProfileId:D}", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        };
        await grove.BlockCommand.ExecuteAsync(null);
        Assert.Empty(grove.Messages); Assert.Null(grove.LoadedMessagePeer); Assert.False(grove.HasMoreMessages); Assert.False(grove.CanApproveMessage);
        Assert.Equal(exact, review.CurrentMessageReview); Assert.True(review.IsOpen); Assert.Equal("Keep this reviewed draft", grove.MessageBody);
        await grove.ApproveMessageCommand.ExecuteAsync(null); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaFact] public async Task ChangedPreparationAndEditorLanguageCannotApproveCachedMessageOrAnotherCommunityAction()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var locale = Locale(); using var grove = new CommunityViewModel(session, review, locale); var peer = Peer();
        grove.Conversation = peer; grove.MessageBody = "Prepared first";
        var started = Signal(); var released = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = async (request, ct) =>
        {
            _ = await ReadMessage(request, ct); started.TrySetResult();
            return await released.Task;
        };
        var pending = grove.PrepareMessageCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        grove.MessageBody = "Edited while preparing";
        released.SetResult(Json(Preparation(gateway.ProfileId, new(peer.ProfileId, "Prepared first", "en")), PlatformJsonContext.Default.PreparedActionDto));
        await pending; Assert.False(review.IsOpen); Assert.False(grove.CanApproveMessage);
        gateway.Route = async (request, ct) => Json(Preparation(gateway.ProfileId, await ReadMessage(request, ct)), PlatformJsonContext.Default.PreparedActionDto);
        await grove.PrepareMessageCommand.ExecuteAsync(null); Assert.True(grove.CanApproveMessage);
        var exact = review.CurrentMessageReview!;
        await locale.SaveAsync(locale.Preferences with { ContentLanguage = "ta" }, TestContext.Current.CancellationToken);
        Assert.False(grove.CanApproveMessage); Assert.Equal(exact, review.CurrentMessageReview); Assert.True(review.IsOpen);
        await grove.ApproveMessageCommand.ExecuteAsync(null); Assert.Equal(0, gateway.Executions);
        review.CloseCommand.Execute(null); await grove.PrepareMessageCommand.ExecuteAsync(null); Assert.True(grove.CanApproveMessage);
        review.Present("community", Preparation(gateway.ProfileId, new(peer.ProfileId, grove.MessageBody, "ta")) with { CapabilityId = "community.group.publish" });
        Assert.Null(review.CurrentMessageReview); Assert.False(grove.CanApproveMessage);
        await grove.ApproveMessageCommand.ExecuteAsync(null); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaFact] public async Task GuardedApprovalUsesExistingJournalAndLostOutcomeSurvivesLanguageChangeAndRestoreWithoutResend()
    {
        var gateway = new Gateway { LoseResponse = true }; using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var locale = Locale(); using var grove = new CommunityViewModel(session, review, locale);
        var peer = Peer(); grove.Conversation = peer; grove.MessageBody = "  Cafe\u0301 🌱\n  ";
        gateway.Route = async (request, ct) => Json(Preparation(gateway.ProfileId, await ReadMessage(request, ct)), PlatformJsonContext.Default.PreparedActionDto);
        JsonObject? journal = null;
        review.PersistBeforeEffectAsync = _ => { journal = review.CaptureDraft(); Assert.Equal(0, gateway.Executions); return Task.CompletedTask; };
        await grove.PrepareMessageCommand.ExecuteAsync(null); Assert.True(grove.CanApproveMessage);
        Assert.Equal("Café 🌱", review.CurrentMessageReview!.Body);
        await grove.ApproveMessageCommand.ExecuteAsync(null);
        Assert.Equal(1, gateway.Executions); Assert.Equal("unknown", review.Receipt!.Status);
        Assert.Equal(Guid.Parse(journal!["idempotency"]!.GetValue<string>()), gateway.Idempotency);
        var receipt = review.Receipt; await locale.SaveAsync(locale.Preferences with { ContentLanguage = "ml" }, TestContext.Current.CancellationToken);
        Assert.Same(receipt, review.Receipt); Assert.False(grove.CanApproveMessage);
        await grove.ApproveMessageCommand.ExecuteAsync(null); Assert.Equal(1, gateway.Executions);
        journal!.Remove("messageGuardRequired"); // Legacy attempted records have no Grove/Ask origin discriminator.
        using var restoredReview = new ActionReviewViewModel(session); restoredReview.RestoreDraft(journal!);
        using var restoredGrove = new CommunityViewModel(session, restoredReview, locale); restoredGrove.RestoreDraft(grove.CaptureDraft());
        Assert.Equal(grove.MessageBody, restoredGrove.MessageBody); Assert.Equal(peer.ProfileId, restoredGrove.Conversation!.ProfileId);
        Assert.False(restoredGrove.CanApproveMessage); Assert.True(restoredReview.CurrentMessageReview!.HasBeenAttempted);
        await restoredGrove.ApproveMessageCommand.ExecuteAsync(null); await restoredReview.ApproveCommand.ExecuteAsync(null);
        Assert.Equal(1, gateway.Executions);
        await restoredReview.CheckReceiptCommand.ExecuteAsync(null); Assert.Equal("succeeded", restoredReview.Receipt!.Status);
        Assert.Equal(1, gateway.Executions); Assert.Equal(1, gateway.ReceiptReads);
    }

    [AvaloniaTheory] [InlineData("recipient")] [InlineData("body")] [InlineData("capability")]
    public async Task PreparationMustIdentifyExactCurrentMessageBeforeReviewIsPresented(string mismatch)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); grove.Conversation = Peer(); grove.MessageBody = "Keep the exact message";
        gateway.Route = async (request, ct) =>
        {
            var input = await ReadMessage(request, ct);
            if (mismatch == "recipient") input = input with { RecipientProfileId = Guid.NewGuid() };
            if (mismatch == "body") input = input with { Body = "Different approved text" };
            var action = Preparation(gateway.ProfileId, input);
            if (mismatch == "capability") action = action with { CapabilityId = "community.post.publish" };
            return Json(action, PlatformJsonContext.Default.PreparedActionDto);
        };
        await grove.PrepareMessageCommand.ExecuteAsync(null);
        Assert.False(review.IsOpen); Assert.False(grove.CanApproveMessage); Assert.Equal("Keep the exact message", grove.MessageBody);
        await grove.ApproveMessageCommand.ExecuteAsync(null); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaTheory] [InlineData("body")] [InlineData("language")] [InlineData("recipient")] [InlineData("block")]
    public async Task ActualGenericApproveCommandCannotBypassChangedGroveMessageAdmission(string change)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var locale = Locale(); using var grove = new CommunityViewModel(session, review, locale);
        grove.Conversation = Peer(); grove.MessageBody = "The exact reviewed message";
        gateway.Route = async (request, ct) => Json(Preparation(gateway.ProfileId, await ReadMessage(request, ct)), PlatformJsonContext.Default.PreparedActionDto);
        var journalWrites = 0; review.PersistBeforeEffectAsync = _ => { journalWrites++; return Task.CompletedTask; };
        await grove.PrepareMessageCommand.ExecuteAsync(null); var identity = review.CurrentMessageReview;
        Assert.True(review.CanApproveCurrentAction); Assert.True(review.ApproveCommand.CanExecute(null));
        if (change == "body") grove.MessageBody = "Edited after review";
        if (change == "language") await locale.SaveAsync(locale.Preferences with { ContentLanguage = "ta" }, TestContext.Current.CancellationToken);
        if (change == "recipient") grove.Conversation = Peer();
        if (change == "block")
        {
            gateway.Route = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            await grove.BlockCommand.ExecuteAsync(null);
        }
        Assert.True(review.CanApprove); Assert.False(review.CanApproveCurrentAction); Assert.False(review.ApproveCommand.CanExecute(null));
        await review.ApproveCommand.ExecuteAsync(null);
        Assert.Equal(0, gateway.Executions); Assert.Equal(0, journalWrites); Assert.Equal(identity, review.CurrentMessageReview);
        Assert.True(review.IsOpen); Assert.Null(review.Receipt);
    }

    [AvaloniaFact] public async Task EditorChangeDuringJournalAwaitKeepsExactReviewAndRecordsKnownUnsentWithoutTransport()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); grove.Conversation = Peer(); grove.MessageBody = "Reviewed before journal";
        gateway.Route = async (request, ct) => Json(Preparation(gateway.ProfileId, await ReadMessage(request, ct)), PlatformJsonContext.Default.PreparedActionDto);
        await grove.PrepareMessageCommand.ExecuteAsync(null); var identity = review.CurrentMessageReview;
        var started = Signal(); var released = Signal(); var journals = new List<JsonObject>();
        review.PersistBeforeEffectAsync = async ct =>
        {
            journals.Add(review.CaptureDraft());
            if (journals.Count == 1) { started.TrySetResult(); await released.Task.WaitAsync(ct); }
        };
        var approval = review.ApproveCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        grove.MessageBody = "Edited while the encrypted journal was saving"; released.TrySetResult(); await approval;
        Assert.Equal(0, gateway.Executions); Assert.Null(review.Receipt); Assert.Equal(identity, review.CurrentMessageReview);
        Assert.False(review.CanApproveCurrentAction); Assert.Equal("Edited while the encrypted journal was saving", grove.MessageBody);
        Assert.Equal(2, journals.Count); Assert.True(journals[0]["attempted"]!.GetValue<bool>()); Assert.False(journals[1]["attempted"]!.GetValue<bool>());
        Assert.Equal(journals[0]["idempotency"]!.GetValue<string>(), journals[1]["idempotency"]!.GetValue<string>());
        Assert.True(journals[1]["messageGuardRequired"]!.GetValue<bool>()); Assert.False(review.CaptureDraft()["attempted"]!.GetValue<bool>());
    }

    [AvaloniaFact] public async Task FailedKnownUnsentJournalDoesNotClaimDurableRollbackOrAllowRestoredResend()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); grove.Conversation = Peer(); grove.MessageBody = "Reviewed before journal";
        gateway.Route = async (request, ct) => Json(Preparation(gateway.ProfileId, await ReadMessage(request, ct)), PlatformJsonContext.Default.PreparedActionDto);
        await grove.PrepareMessageCommand.ExecuteAsync(null);
        var started = Signal(); var released = Signal(); JsonObject? durable = null; var writes = 0;
        review.PersistBeforeEffectAsync = async ct =>
        {
            if (++writes > 1) throw new IOException("Synthetic known-unsent journal failure");
            durable = review.CaptureDraft(); started.TrySetResult(); await released.Task.WaitAsync(ct);
        };
        var approval = review.ApproveCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        grove.MessageBody = "Edited while saving"; released.TrySetResult(); await approval;
        Assert.Equal(2, writes); Assert.Equal(0, gateway.Executions); Assert.Null(review.Receipt); Assert.False(review.CanApproveCurrentAction);
        Assert.True(durable!["attempted"]!.GetValue<bool>());
        using var restored = new ActionReviewViewModel(session); restored.RestoreDraft(durable!);
        Assert.Equal("unknown", restored.Receipt!.Status); Assert.False(restored.CanApproveCurrentAction);
        await restored.ApproveCommand.ExecuteAsync(null); Assert.Equal(0, gateway.Executions);
        Assert.Equal(durable!["idempotency"]!.GetValue<string>(), restored.CaptureDraft()["idempotency"]!.GetValue<string>());
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task GuardedAndAmbiguousLegacyUnattemptedReviewsNeedFreshPresentationAfterRestart(bool legacy)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); grove.Conversation = Peer(); grove.MessageBody = "Preserved reviewed message";
        gateway.Route = async (request, ct) => Json(Preparation(gateway.ProfileId, await ReadMessage(request, ct)), PlatformJsonContext.Default.PreparedActionDto);
        await grove.PrepareMessageCommand.ExecuteAsync(null); var saved = review.CaptureDraft();
        if (legacy) saved.Remove("messageGuardRequired");
        var preparation = saved["preparation"]!.Deserialize(PlatformJsonContext.Default.PreparedActionDto)!;
        using var restored = new ActionReviewViewModel(session); restored.RestoreDraft(saved);
        Assert.True(restored.CanApprove); Assert.False(restored.CanApproveCurrentAction); Assert.False(restored.ApproveCommand.CanExecute(null));
        await restored.ApproveCommand.ExecuteAsync(null); Assert.Equal(0, gateway.Executions); Assert.Null(restored.Receipt);
        Assert.Equal(preparation.Id, restored.CurrentMessageReview!.ActionId); Assert.Equal(preparation.PayloadSha256, restored.PayloadIdentity);
        Assert.Equal(saved["idempotency"]!.GetValue<string>(), restored.CaptureDraft()["idempotency"]!.GetValue<string>());
        // A fresh explicit Ask review has independent arguments, rather than inventing legacy origin.
        restored.Present("community", preparation); restored.PersistBeforeEffectAsync = _ => Task.CompletedTask;
        Assert.True(restored.CanApproveCurrentAction); Assert.False(restored.CaptureDraft()["messageGuardRequired"]!.GetValue<bool>());
        await restored.ApproveCommand.ExecuteAsync(null); Assert.Equal(1, gateway.Executions);
    }

    [AvaloniaFact] public async Task CurrentIndependentAskMessageJournalKeepsExplicitAdmissionAcrossRestore()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        review.Present("community", Preparation(gateway.ProfileId, new(Peer().ProfileId, "Independent Ask proposal", "en")));
        var saved = review.CaptureDraft(); Assert.False(saved["messageGuardRequired"]!.GetValue<bool>());
        using var restored = new ActionReviewViewModel(session); restored.RestoreDraft(saved);
        Assert.True(restored.CanApproveCurrentAction); restored.PersistBeforeEffectAsync = _ => Task.CompletedTask;
        await restored.ApproveCommand.ExecuteAsync(null);
        Assert.Equal(1, gateway.Executions); Assert.Equal("succeeded", restored.Receipt!.Status);
    }

    [AvaloniaTheory]
    [InlineData("community", "community.group.publish")] [InlineData("community", "community.post.publish")]
    [InlineData("content", "content.document.publish")] [InlineData("app-services", "market.listing.publish")]
    [InlineData("app-services", "haven.place.publish")] [InlineData("app-services", "integration.command")]
    public async Task NewNonMessageReviewReplacesOnlyTheOldScopedGuardAndKeepsGenericApproval(string area, string capability)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); grove.Conversation = Peer(); grove.MessageBody = "A previous Grove draft";
        gateway.Route = async (request, ct) => Json(Preparation(gateway.ProfileId, await ReadMessage(request, ct)), PlatformJsonContext.Default.PreparedActionDto);
        await grove.PrepareMessageCommand.ExecuteAsync(null); grove.MessageBody = "Edited old Grove draft";
        Assert.False(review.CanApproveCurrentAction);
        var unrelated = Preparation(gateway.ProfileId, new(Peer().ProfileId, "Synthetic unrelated preparation", "en")) with { CapabilityId = capability };
        review.Present(area, unrelated); review.PersistBeforeEffectAsync = _ => Task.CompletedTask;
        Assert.Null(review.CurrentMessageReview); Assert.True(review.CanApproveCurrentAction); Assert.False(grove.CanApproveMessage);
        await review.ApproveCommand.ExecuteAsync(null);
        Assert.Equal(1, gateway.Executions); Assert.Equal(unrelated.Id, review.Receipt!.ActionId); Assert.Equal("succeeded", review.Receipt!.Status);
        Assert.Equal("Edited old Grove draft", grove.MessageBody);
    }

    private AppLocaleService Locale() => new(Path.Combine(_directory, Guid.NewGuid().ToString("N") + "-locale.json"));

    [AvaloniaFact] public async Task ChannelsContinueWithExactGroupRevisionAndPreserveEveryAdmittedRow()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale());
        var id = Guid.NewGuid(); var rows = Enumerable.Range(0, 35).Select(index => GroveChannel(id, "Channel " + index)).ToArray();
        var first = "opaque-first"; var second = "opaque-second"; var group = GroveGroup(gateway.ProfileId, id, rows[..10], first);
        grove.Group = group; grove.PostBody = "Keep this local discussion draft"; var calls = 0;
        gateway.Route = (request, _) =>
        {
            Assert.Equal($"/api/v1/community/groups/{id:D}/channels", request.RequestUri!.AbsolutePath);
            Assert.Contains("expectedRevision=7", request.RequestUri.Query, StringComparison.Ordinal);
            Assert.Contains("limit=20", request.RequestUri.Query, StringComparison.Ordinal);
            Assert.Contains("cursor=" + Uri.EscapeDataString(++calls == 1 ? first : second), request.RequestUri.Query, StringComparison.Ordinal);
            return Task.FromResult(Json(calls == 1 ? new Page<ChannelDto>(rows[10..30], second, null) : new Page<ChannelDto>(rows[30..], null, null), PlatformJsonContext.Default.ChannelPage));
        };
        await grove.MoreChannelsCommand.ExecuteAsync(null); Assert.True(grove.HasMoreChannels);
        await grove.MoreChannelsCommand.ExecuteAsync(null); Assert.False(grove.HasMoreChannels);
        await grove.MoreChannelsCommand.ExecuteAsync(null); Assert.Equal(2, calls);
        Assert.Equal(rows, grove.Channels.ToArray()); Assert.Same(group, grove.Group);
        Assert.Equal("Keep this local discussion draft", grove.PostBody); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaTheory] [InlineData(HttpStatusCode.Unauthorized)] [InlineData(HttpStatusCode.Forbidden)] [InlineData(HttpStatusCode.NotFound)] [InlineData(HttpStatusCode.Conflict)]
    public async Task ChannelDenialCannotBeRevivedByCachedReselectionOrAFreshDifferentProjection(HttpStatusCode denial)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); var id = Guid.NewGuid();
        var original = GroveChannel(id, "Previously admitted"); var held = GroveGroup(gateway.ProfileId, id, [original], "first");
        grove.Group = held; grove.PostBody = "Keep the editor";
        gateway.Route = (_, _) => Task.FromResult(Problem(HttpStatusCode.ServiceUnavailable));
        await grove.MoreChannelsCommand.ExecuteAsync(null);
        Assert.Equal(original, Assert.Single(grove.Channels)); Assert.True(grove.HasMoreChannels);
        gateway.Route = (_, _) => Task.FromResult(Problem(denial)); await grove.MoreChannelsCommand.ExecuteAsync(null);
        Assert.Empty(grove.Channels); Assert.Null(grove.Channel); Assert.False(grove.HasMoreChannels); Assert.Equal("Keep the editor", grove.PostBody);
        grove.Group = null; grove.Group = held; Assert.Empty(grove.Channels);
        var freshRow = original with { Name = "Fresh authorized projection" };
        var fresh = held with { Channels = [freshRow] };
        gateway.Route = (request, _) => { Assert.Equal($"/api/v1/community/groups/{id:D}", request.RequestUri!.AbsolutePath); return Task.FromResult(Json(fresh, PlatformJsonContext.Default.GroupDto)); };
        await grove.ReloadChannelsCommand.ExecuteAsync(null);
        Assert.Equal(freshRow, Assert.Single(grove.Channels)); Assert.True(grove.HasMoreChannels);
        grove.Group = null; grove.Group = held; Assert.Empty(grove.Channels); Assert.False(grove.HasMoreChannels);
        Assert.Equal("Keep the editor", grove.PostBody); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task LateChannelSuccessOrDenialCannotRetargetANewGroup(bool denied)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale());
        var oldId = Guid.NewGuid(); var old = GroveGroup(gateway.ProfileId, oldId, [GroveChannel(oldId, "Old")], "first");
        var newId = Guid.NewGuid(); var currentRow = GroveChannel(newId, "Current"); var current = GroveGroup(gateway.ProfileId, newId, [currentRow], "current-cursor");
        grove.Group = old; var started = Signal(); var released = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (_, _) => { started.TrySetResult(); return released.Task; };
        var pending = grove.MoreChannelsCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        grove.Group = current; grove.PostBody = "New group draft";
        released.SetResult(denied ? Problem(HttpStatusCode.Forbidden) : Json(new Page<ChannelDto>([GroveChannel(oldId, "Late")], null, null), PlatformJsonContext.Default.ChannelPage));
        await pending;
        Assert.Same(current, grove.Group); Assert.Equal(currentRow, Assert.Single(grove.Channels)); Assert.True(grove.HasMoreChannels);
        Assert.Equal("New group draft", grove.PostBody); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaFact] public async Task ProfileChangeCancelsOldChannelDenialWithoutClearingTheNewProfileWindow()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); var oldId = Guid.NewGuid();
        grove.Group = GroveGroup(gateway.ProfileId, oldId, [GroveChannel(oldId, "Old profile")], "first");
        var started = Signal(); var released = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (_, _) => { started.TrySetResult(); return released.Task; };
        var pending = grove.MoreChannelsCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        session.ProfileChoice = session.Profiles[1]; var id = Guid.NewGuid(); var row = GroveChannel(id, "New profile");
        var current = GroveGroup(session.CurrentProfile!.Id, id, [row], "new"); grove.Group = current; grove.PostBody = "New profile draft";
        released.SetResult(Problem(HttpStatusCode.Forbidden)); await pending;
        Assert.Same(current, grove.Group); Assert.Equal(row, Assert.Single(grove.Channels)); Assert.True(grove.HasMoreChannels);
        Assert.Equal("New profile draft", grove.PostBody);
    }

    [AvaloniaFact] public async Task ChannelCreationRefreshesTheRealGroupRevisionBeforeAnyFurtherContinuation()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); var id = Guid.NewGuid();
        var preview = Enumerable.Range(0, 10).Select(index => GroveChannel(id, "Existing " + index)).ToArray();
        var held = GroveGroup(gateway.ProfileId, id, preview, "old-cursor"); var fresh = held with { Revision = 8, ChannelsNextCursor = "new-cursor" };
        var created = GroveChannel(id, "New channel"); grove.Group = held; grove.ChannelName = created.Name; grove.PostBody = "Keep this post";
        var routes = new List<string>(); gateway.Route = (request, _) =>
        {
            routes.Add(request.Method.Method + " " + request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Post) return Task.FromResult(Json(created, PlatformJsonContext.Default.ChannelDto));
            if (!request.RequestUri.AbsolutePath.EndsWith("/channels", StringComparison.Ordinal)) return Task.FromResult(Json(fresh, PlatformJsonContext.Default.GroupDto));
            Assert.Contains("expectedRevision=8", request.RequestUri.Query, StringComparison.Ordinal);
            Assert.Contains("cursor=new-cursor", request.RequestUri.Query, StringComparison.Ordinal);
            return Task.FromResult(Json(new Page<ChannelDto>([created], null, null), PlatformJsonContext.Default.ChannelPage));
        };
        await grove.CreateChannelCommand.ExecuteAsync(null);
        Assert.Equal(8, grove.Group!.Revision); Assert.Equal(created, grove.Channel); Assert.Equal("", grove.ChannelName);
        Assert.Equal("Keep this post", grove.PostBody); Assert.True(grove.HasMoreChannels);
        await grove.MoreChannelsCommand.ExecuteAsync(null);
        Assert.Single(grove.Channels, row => row.Id == created.Id); Assert.False(grove.HasMoreChannels);
        Assert.Equal(new[] { $"POST /api/v1/community/groups/{id:D}/channels", $"GET /api/v1/community/groups/{id:D}", $"GET /api/v1/community/groups/{id:D}/channels" }, routes);
        grove.Group = null; grove.Group = held; Assert.Empty(grove.Channels);
    }

    [AvaloniaFact] public async Task SavedPostDraftCanFindItsOriginalChannelBeyondTheGroupPreview()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); var id = Guid.NewGuid();
        var preview = Enumerable.Range(0, 10).Select(index => GroveChannel(id, "Preview " + index)).ToArray();
        var target = GroveChannel(id, "Original draft channel"); var group = GroveGroup(gateway.ProfileId, id, preview, "first");
        var draft = new PostDto(Guid.NewGuid(), id, target.Id, gateway.ProfileId, "Original saved draft", "en", null, 3, DateTimeOffset.UtcNow, "draft");
        grove.SelectedDraft = draft; var channelReads = 0;
        gateway.Route = (request, _) =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/channels", StringComparison.Ordinal)) return Task.FromResult(Json(group, PlatformJsonContext.Default.GroupDto));
            channelReads++; Assert.Contains("expectedRevision=7", request.RequestUri.Query, StringComparison.Ordinal);
            return Task.FromResult(Json(new Page<ChannelDto>([target], "later", null), PlatformJsonContext.Default.ChannelPage));
        };
        await grove.EditDraftCommand.ExecuteAsync(null);
        Assert.Equal(1, channelReads); Assert.Equal(target, grove.Channel); Assert.Equal(draft.Body, grove.PostBody);
        Assert.Contains(target, grove.Channels); Assert.True(grove.HasMoreChannels); Assert.Equal(0, gateway.Executions);
        using var restored = new CommunityViewModel(session, review, Locale()); restored.RestoreDraft(grove.CaptureDraft());
        Assert.Equal(target, restored.Channel); Assert.Equal(draft.Body, restored.PostBody); Assert.Contains(target, restored.Channels);
    }

    [AvaloniaFact] public async Task CommittedChannelCreationCannotReuseOldContinuationWhenTheGroupRefreshFails()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); var id = Guid.NewGuid();
        var held = GroveGroup(gateway.ProfileId, id, [GroveChannel(id, "Previously loaded")], "old-cursor");
        var created = GroveChannel(id, "Created"); var posts = 0; var reads = 0;
        grove.Group = held; grove.ChannelName = created.Name; grove.PostBody = "Keep this editor";
        gateway.Route = (request, _) =>
        {
            if (request.Method == HttpMethod.Post) { posts++; return Task.FromResult(Json(created, PlatformJsonContext.Default.ChannelDto)); }
            reads++; return Task.FromResult(Problem(HttpStatusCode.ServiceUnavailable));
        };
        await grove.CreateChannelCommand.ExecuteAsync(null);
        Assert.Equal(1, posts); Assert.Equal(1, reads); Assert.Empty(grove.Channels); Assert.False(grove.HasMoreChannels);
        Assert.Equal("", grove.ChannelName); Assert.Equal("Keep this editor", grove.PostBody);
        await grove.MoreChannelsCommand.ExecuteAsync(null); Assert.Equal(1, reads);
        grove.Group = null; grove.Group = held; Assert.Empty(grove.Channels);
        var fresh = held with { Revision = 8, Channels = [created], ChannelsNextCursor = null };
        gateway.Route = (_, _) => Task.FromResult(Json(fresh, PlatformJsonContext.Default.GroupDto));
        await grove.ReloadChannelsCommand.ExecuteAsync(null);
        Assert.Equal(created, Assert.Single(grove.Channels)); Assert.Equal(8, grove.Group!.Revision); Assert.Equal(1, posts);
    }

    [AvaloniaFact] public async Task InvalidChannelPageCannotPartiallyAppendOrChangeItsRetryCursor()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); var id = Guid.NewGuid();
        var original = GroveChannel(id, "Admitted"); grove.Group = GroveGroup(gateway.ProfileId, id, [original], "first");
        var valid = GroveChannel(id, "Valid row"); var foreign = GroveChannel(Guid.NewGuid(), "Foreign group");
        gateway.Route = (_, _) => Task.FromResult(Json(new Page<ChannelDto>([valid, foreign], "next", null), PlatformJsonContext.Default.ChannelPage));
        await grove.MoreChannelsCommand.ExecuteAsync(null);
        Assert.Equal(original, Assert.Single(grove.Channels)); Assert.True(grove.HasMoreChannels);
        gateway.Route = (request, _) =>
        {
            Assert.Contains("cursor=first", request.RequestUri!.Query, StringComparison.Ordinal);
            return Task.FromResult(Json(new Page<ChannelDto>([valid], null, null), PlatformJsonContext.Default.ChannelPage));
        };
        await grove.MoreChannelsCommand.ExecuteAsync(null);
        Assert.Equal(new[] { original, valid }, grove.Channels.ToArray()); Assert.False(grove.HasMoreChannels);
    }

    [AvaloniaFact] public async Task DenialScopeCapacityFailsClosedUntilAnActualFreshGroupRead()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale());
        var firstId = Guid.NewGuid(); var first = GroveGroup(gateway.ProfileId, firstId, [GroveChannel(firstId, "Held")], "first");
        gateway.Route = (_, _) => Task.FromResult(Problem(HttpStatusCode.Forbidden));
        for (var index = 0; index < 65; index++)
        {
            var id = Guid.NewGuid(); grove.Group = index == 0 ? first : GroveGroup(gateway.ProfileId, id, [GroveChannel(id, "Held " + index)], "first");
            await grove.ReloadChannelsCommand.ExecuteAsync(null);
        }
        grove.Group = first; Assert.Empty(grove.Channels); Assert.False(grove.HasMoreChannels);
        var fresh = first with { Channels = [first.Channels[0] with { Name = "Fresh" }] };
        gateway.Route = (_, _) => Task.FromResult(Json(fresh, PlatformJsonContext.Default.GroupDto));
        await grove.ReloadChannelsCommand.ExecuteAsync(null); Assert.Equal("Fresh", Assert.Single(grove.Channels).Name);
        grove.Group = null; grove.Group = first; Assert.Empty(grove.Channels);
    }

    [AvaloniaFact] public async Task NotificationPagesReplaceOnlyOneActualPageAndRefreshItsCursor()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); grove.MessageBody = "Keep this original raw draft";
        var first = Notice("First"); var second = Notice("Second"); var newest = Notice("Newest"); var reads = new List<string>();
        gateway.Route = (request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method); Assert.Equal("/api/v1/community/notifications", request.RequestUri!.AbsolutePath);
            reads.Add(request.RequestUri.Query);
            return Task.FromResult(NoticePage(reads.Count == 1 ? first : reads.Count < 4 ? second : newest, reads.Count == 1 ? "bmV4dA==" : null));
        };
        var originalRows = grove.Notifications;
        await grove.LoadNotificationsCommand.ExecuteAsync(null); Assert.Equal(first.Id, Assert.Single(grove.Notifications).Id);
        Assert.True(grove.HasMoreNotifications); Assert.True(grove.IsFirstNotificationPage);
        await grove.NextNotificationsCommand.ExecuteAsync(null); Assert.Equal(second.Id, Assert.Single(grove.Notifications).Id);
        Assert.False(grove.IsFirstNotificationPage); Assert.False(grove.HasMoreNotifications);
        await grove.LoadNotificationsCommand.ExecuteAsync(null); Assert.Contains("cursor=bmV4dA%3D%3D", reads[2], StringComparison.Ordinal);
        await grove.FirstNotificationsCommand.ExecuteAsync(null); Assert.Equal(newest.Id, Assert.Single(grove.Notifications).Id);
        Assert.DoesNotContain("cursor=", reads[0], StringComparison.Ordinal); Assert.DoesNotContain("cursor=", reads[3], StringComparison.Ordinal);
        Assert.Same(originalRows, grove.Notifications); Assert.Equal("Keep this original raw draft", grove.MessageBody); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task FailedOrInvalidNotificationContinuationKeepsActualRowsAndRetryCursor(bool invalid)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); var first = Notice("Accepted");
        gateway.Route = (_, _) => Task.FromResult(NoticePage(first, "bmV4dA==")); await grove.LoadNotificationsCommand.ExecuteAsync(null);
        var rows = grove.Notifications; var bad = Notice("Duplicate"); grove.MessageBody = "Newer raw text";
        gateway.Route = (_, _) => Task.FromResult(invalid
            ? Json(new Page<NotificationDto>([bad, bad], null, null), PlatformJsonContext.Default.NotificationPage)
            : Problem(HttpStatusCode.ServiceUnavailable));
        await grove.NextNotificationsCommand.ExecuteAsync(null);
        Assert.Same(rows, grove.Notifications); Assert.Equal(first.Id, Assert.Single(rows).Id); Assert.True(grove.HasMoreNotifications);
        gateway.Route = (request, _) =>
        {
            Assert.Contains("cursor=bmV4dA%3D%3D", request.RequestUri!.Query, StringComparison.Ordinal);
            return Task.FromResult(NoticePage(Notice("Retried"), null));
        };
        await grove.NextNotificationsCommand.ExecuteAsync(null); Assert.Equal("Retried", Assert.Single(rows).Summary);
        Assert.Equal("Newer raw text", grove.MessageBody); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaFact] public async Task LiveReadyRecoversNewestPageChangedKeepsCurrentPageAndHeartbeatDoesNotFetch()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale(), new ManualVisualEnvironment()); using var events = new NotificationEvents();
        var first = Notice("First"); var later = Notice("Later page"); var recovered = Notice("After offline change"); var changed = Notice("Changed current page");
        var reads = new List<string>(); var streamCount = 0;
        gateway.Route = (request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            if (request.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal)) { streamCount++; return Task.FromResult(EventResponse(events)); }
            Assert.Equal("/api/v1/community/notifications", request.RequestUri.AbsolutePath); reads.Add(request.RequestUri.Query);
            return Task.FromResult(NoticePage(reads.Count switch { 1 => first, 2 => later, 3 => recovered, 4 => later, _ => changed }, reads.Count is 1 or 3 ? "bmV4dA==" : null));
        };
        await grove.LoadNotificationsCommand.ExecuteAsync(null); await grove.NextNotificationsCommand.ExecuteAsync(null);
        var ready = Signal(); var change = Signal();
        System.ComponentModel.PropertyChangedEventHandler published = (_, args) =>
        {
            if (args.PropertyName != nameof(grove.HasMoreNotifications)) return;
            if (grove.Notifications.SingleOrDefault()?.Id == recovered.Id) ready.TrySetResult();
            if (grove.Notifications.SingleOrDefault()?.Id == changed.Id) change.TrySetResult();
        };
        grove.PropertyChanged += published; var watch = grove.WatchUpdatesCommand.ExecuteAsync(null); Exception? firstFailure = null;
        try
        {
            events.Emit(new(1, "notifications", null, "ready")); await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal(recovered.Id, Assert.Single(grove.Notifications).Id); Assert.True(grove.IsFirstNotificationPage); Assert.DoesNotContain("cursor=", reads[2], StringComparison.Ordinal);
            await grove.NextNotificationsCommand.ExecuteAsync(null); Assert.False(grove.IsFirstNotificationPage);
            events.Emit(new(2, "heartbeat", null, "ready")); events.Emit(new(3, "notifications", null, "changed"));
            await change.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal(5, reads.Count); Assert.Contains("cursor=bmV4dA%3D%3D", reads[4], StringComparison.Ordinal); Assert.Equal(1, streamCount);
            Assert.False(grove.IsFirstNotificationPage); Assert.Equal(changed.Id, Assert.Single(grove.Notifications).Id); Assert.Equal(0, gateway.Executions);
        }
        catch (Exception error) { firstFailure = error; }
        finally { grove.PropertyChanged -= published; await SettleNotificationWatch(grove, events, watch, firstFailure); }
        Assert.True(events.Closed); Assert.False(grove.IsWatchingUpdates);
    }

    [AvaloniaFact] public async Task StoppedOldProfilePageCannotPublishIntoANewProfileOrOverwriteItsDraft()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale(), new ManualVisualEnvironment()); using var events = new NotificationEvents();
        var entered = Signal(); var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal)) return Task.FromResult(EventResponse(events));
            Assert.Equal("/api/v1/community/notifications", request.RequestUri.AbsolutePath); entered.TrySetResult(); return release.Task;
        };
        var watch = grove.WatchUpdatesCommand.ExecuteAsync(null); Exception? firstFailure = null; var original = session.CurrentProfile;
        try
        {
            events.Emit(new(1, "notifications", null, "ready")); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            session.ProfileChoice = session.Profiles[1]; session.ProfileChoice = original;
            var current = Notice("Current scope"); grove.Notifications.Add(current); grove.MessageBody = "Current raw draft";
            release.TrySetResult(NoticePage(Notice("Late old scope"), "bmV4dA==")); await watch.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal(current.Id, Assert.Single(grove.Notifications).Id); Assert.Equal("Current raw draft", grove.MessageBody);
            Assert.False(grove.HasMoreNotifications); Assert.True(grove.IsFirstNotificationPage); Assert.Equal(0, gateway.Executions);
        }
        catch (Exception error) { firstFailure = error; }
        finally { release.TrySetResult(NoticePage(Notice("Cleanup only late response"), null)); await SettleNotificationWatch(grove, events, watch, firstFailure); }
    }

    [AvaloniaFact] public async Task ExplicitNotificationAcknowledgementRetiresAnOlderLivePageWithoutFetchingMessages()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale(), new ManualVisualEnvironment()); using var events = new NotificationEvents();
        var selected = Notice("Original unread"); grove.Notifications.Add(selected); grove.Notification = selected;
        var entered = Signal(); var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var posts = 0;
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal)) return Task.FromResult(EventResponse(events));
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal($"/api/v1/community/notifications/{selected.Id:D}/read", request.RequestUri.AbsolutePath); posts++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            Assert.Equal("/api/v1/community/notifications", request.RequestUri.AbsolutePath); entered.TrySetResult(); return release.Task;
        };
        var watch = grove.WatchUpdatesCommand.ExecuteAsync(null); Exception? firstFailure = null;
        try
        {
            events.Emit(new(1, "notifications", null, "ready")); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await grove.MarkReadCommand.ExecuteAsync(null); Assert.Empty(grove.Notifications);
            release.TrySetResult(NoticePage(selected, null)); events.Complete(); await watch.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Empty(grove.Notifications); Assert.Equal(1, posts); Assert.Equal(0, gateway.Executions);
        }
        catch (Exception error) { firstFailure = error; }
        finally { release.TrySetResult(NoticePage(selected, null)); await SettleNotificationWatch(grove, events, watch, firstFailure); }
    }

    [AvaloniaFact] public async Task LivePageFailureRetainsOriginalErrorAndSettlesReaderBeforeWatchingFlagRelease()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale(), new ManualVisualEnvironment()); using var events = new NotificationEvents();
        var retained = Notice("Earlier accepted"); grove.Notifications.Add(retained); grove.MessageBody = "Keep draft";
        var raw = new HttpRequestException("Synthetic page read failed"); var released = false;
        gateway.Route = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal)
            ? Task.FromResult(EventResponse(events)) : Task.FromException<HttpResponseMessage>(raw);
        System.ComponentModel.PropertyChangedEventHandler release = (_, args) =>
        { if (args.PropertyName == nameof(grove.IsWatchingUpdates) && !grove.IsWatchingUpdates) { Assert.True(events.Closed); released = true; } };
        grove.PropertyChanged += release; var watch = grove.WatchUpdatesCommand.ExecuteAsync(null); Exception? firstFailure = null; Exception? observed = null;
        try
        {
            events.Emit(new(1, "notifications", null, "ready")); observed = await Assert.ThrowsAsync<HttpRequestException>(() => watch);
            Assert.Same(raw, observed); Assert.Same(raw, grove.FirstUpdatesFailure); Assert.True(released);
            Assert.Equal(retained.Id, Assert.Single(grove.Notifications).Id); Assert.Equal("Keep draft", grove.MessageBody);
        }
        catch (Exception error) { firstFailure = error; }
        finally { grove.PropertyChanged -= release; await SettleNotificationWatch(grove, events, watch, firstFailure, observed); }
    }

    [AvaloniaFact] public async Task ThrowingFinalWatchingChangingStillReleasesTheSettledOriginalWatch()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale(), new ManualVisualEnvironment()); using var events = new NotificationEvents();
        gateway.Route = (request, _) =>
        {
            Assert.EndsWith("/notifications/events", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            return Task.FromResult(EventResponse(events));
        };
        var raw = new InvalidOperationException("Synthetic final Changing failed"); var finalChanges = 0;
        System.ComponentModel.PropertyChangingEventHandler changing = (_, args) =>
        {
            if (args.PropertyName != nameof(grove.IsWatchingUpdates) || !grove.IsWatchingUpdates) return;
            Assert.True(events.Closed); finalChanges++; throw raw;
        };
        grove.PropertyChanging += changing; var watch = grove.WatchUpdatesCommand.ExecuteAsync(null); Exception? firstFailure = null; Exception? observed = null;
        try
        {
            events.Complete(); observed = await Assert.ThrowsAsync<InvalidOperationException>(() => watch);
            Assert.Same(raw, observed); Assert.Same(raw, grove.FirstUpdatesFailure); Assert.Equal(1, finalChanges);
            Assert.True(events.Closed); Assert.False(grove.IsWatchingUpdates);
        }
        catch (Exception error) { firstFailure = error; }
        finally { grove.PropertyChanging -= changing; await SettleNotificationWatch(grove, events, watch, firstFailure, observed); }
    }

    [AvaloniaFact] public async Task NotificationCollectionCallbackFailureRetainsRawFirstAndActualPartialPrefix()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); var first = Notice("First new row"); var second = Notice("Unreached row");
        gateway.Route = (_, _) => Task.FromResult(Json(new Page<NotificationDto>([first, second], "bmV4dA==", null), PlatformJsonContext.Default.NotificationPage));
        var raw = new InvalidOperationException("Synthetic first row observer failed");
        System.Collections.Specialized.NotifyCollectionChangedEventHandler observer = (_, args) =>
        { if (args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add) throw raw; };
        var originalRows = grove.Notifications; originalRows.CollectionChanged += observer;
        try
        {
            Assert.Same(raw, await Assert.ThrowsAsync<InvalidOperationException>(() => grove.LoadNotificationsCommand.ExecuteAsync(null)));
            Assert.Same(originalRows, grove.Notifications); Assert.Equal(first.Id, Assert.Single(originalRows).Id);
            Assert.False(grove.HasMoreNotifications); Assert.True(grove.IsFirstNotificationPage); Assert.False(grove.IsBusy);
        }
        finally { originalRows.CollectionChanged -= observer; }
    }

    [AvaloniaFact] public async Task ActualNotificationPageButtonsRetainOriginalCommandTargetsOutsideChatTemplates()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); var view = new CommunityView();
        var targets = view.GetCommandTargetDeclarations();
        Assert.Same(grove.FirstNotificationsCommand, Assert.Single(targets, row => row.Target.Name == "FirstNotificationsAction").ReadCommand(grove));
        Assert.Same(grove.NextNotificationsCommand, Assert.Single(targets, row => row.Target.Name == "NextNotificationsAction").ReadCommand(grove));
        Assert.Same(grove.LoadNotificationsCommand, Assert.Single(targets, row => row.Target.Name == "LoadNotificationsAction").ReadCommand(grove));
        Assert.Same(grove.WatchUpdatesCommand, Assert.Single(targets, row => row.Target.Name == "WatchUpdatesAction").ReadCommand(grove));
        Assert.Same(grove.WatchUpdatesCancelCommand, Assert.Single(targets, row => row.Target.Name == "WatchUpdatesCancelAction").ReadCommand(grove));
    }


    [AvaloniaFact] public async Task LiveListenWithoutHostActivityIsUnavailableButManualPagesAndDraftsRemainUsable()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); var requests = 0;
        grove.MessageBody = "Keep local entered text";
        gateway.Route = (request, _) => { requests++; Assert.EndsWith("/notifications", request.RequestUri!.AbsolutePath, StringComparison.Ordinal); return Task.FromResult(NoticePage(Notice("Manual page"), null)); };
        await grove.WatchUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(0, requests); Assert.False(grove.IsWatchingUpdates); Assert.Contains("unavailable in this app session", grove.UpdatesMessage, StringComparison.Ordinal);
        await grove.LoadNotificationsCommand.ExecuteAsync(null); Assert.Equal("Manual page", Assert.Single(grove.Notifications).Summary);
        Assert.Equal("Keep local entered text", grove.MessageBody); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task InactiveNativeListenAndHideDuringSubscriptionEnterNoReader(bool hideDuringSubscription)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var environment = new NotificationEnvironment();
        if (hideDuringSubscription) environment.OnSubscribe = () => environment.SetActive(false); else environment.SetActive(false);
        using var grove = new CommunityViewModel(session, review, Locale(), environment); var requests = 0;
        gateway.Route = (_, _) => { requests++; throw new InvalidOperationException("Inactive Listen must not enter transport."); };
        await grove.WatchUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(0, requests); Assert.False(grove.IsWatchingUpdates); Assert.Equal(0, environment.ListenerCount);
        Assert.Contains("app was inactive", grove.UpdatesMessage, StringComparison.Ordinal);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task InactiveWatchRetainsItsOriginalPageAndDoesNotResumeUntilDeliberateListen(bool reactivateBeforeReturn)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var environment = new NotificationEnvironment(); using var grove = new CommunityViewModel(session, review, Locale(), environment);
        using var events = new NotificationEvents(); using var resumedEvents = new NotificationEvents();
        var pageEntered = Signal(); var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pageReads = 0; var streamReads = 0; CancellationToken pageToken = default; Task? resumed = null; Exception? first = null;
        var retained = Notice("Retained current page"); grove.Notifications.Add(retained); grove.MessageBody = "Current raw draft";
        gateway.Route = (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal))
            { streamReads++; return Task.FromResult(EventResponse(streamReads == 1 ? events : resumedEvents)); }
            Assert.Equal("/api/v1/community/notifications", request.RequestUri.AbsolutePath); pageReads++;
            if (pageReads == 1) { pageToken = token; pageEntered.TrySetResult(); return pending.Task; }
            Assert.DoesNotContain("cursor=", request.RequestUri.Query, StringComparison.Ordinal);
            return Task.FromResult(NoticePage(Notice("Recovered first page"), null));
        };
        var original = grove.WatchUpdatesCommand.ExecuteAsync(null);
        try
        {
            events.Emit(new(1, "notifications", null, "ready")); await pageEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            environment.SetActive(false); Assert.True(pageToken.IsCancellationRequested); Assert.False(original.IsCompleted); Assert.True(grove.IsWatchingUpdates);
            if (reactivateBeforeReturn) environment.SetActive(true);
            events.Emit(new(2, "notifications", null, "changed"));
            pending.TrySetResult(NoticePage(Notice("Late original page"), null)); await original.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(events.Closed); Assert.False(grove.IsWatchingUpdates); Assert.Equal(retained.Id, Assert.Single(grove.Notifications).Id);
            Assert.Equal("Current raw draft", grove.MessageBody); Assert.Equal(1, streamReads); Assert.Equal(1, pageReads); Assert.Equal(0, environment.ListenerCount);
            environment.SetActive(true); Assert.Equal(1, streamReads); Assert.Equal(1, pageReads);
            var recovered = Signal(); System.ComponentModel.PropertyChangedEventHandler accepted = (_, args) =>
            { if (args.PropertyName == nameof(grove.HasMoreNotifications) && grove.Notifications.SingleOrDefault()?.Summary == "Recovered first page") recovered.TrySetResult(); };
            grove.PropertyChanged += accepted;
            try
            {
                resumed = grove.WatchUpdatesCommand.ExecuteAsync(null); resumedEvents.Emit(new(1, "notifications", null, "ready"));
                await recovered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                Assert.Equal(2, streamReads); Assert.Equal(2, pageReads); Assert.True(grove.IsFirstNotificationPage); Assert.Equal("Current raw draft", grove.MessageBody);
            }
            finally { grove.PropertyChanged -= accepted; }
        }
        catch (Exception error) { first = error; }
        finally
        {
            pending.TrySetResult(NoticePage(Notice("Cleanup response"), null));
            var cleanup = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(first);
            try { await SettleNotificationWatch(grove, events, original, null); } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            if (resumed is not null) try { await SettleNotificationWatch(grove, resumedEvents, resumed, null); } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaFact] public async Task SpentActivityHandlerCannotCancelANewerExplicitListen()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var environment = new NotificationEnvironment(); using var grove = new CommunityViewModel(session, review, Locale(), environment);
        using var firstEvents = new NotificationEvents(); using var nextEvents = new NotificationEvents(); var count = 0; CancellationToken nextToken = default;
        gateway.Route = (request, token) => { Assert.EndsWith("/events", request.RequestUri!.AbsolutePath, StringComparison.Ordinal); count++; if (count == 2) nextToken = token; return Task.FromResult(EventResponse(count == 1 ? firstEvents : nextEvents)); };
        var firstRead = grove.WatchUpdatesCommand.ExecuteAsync(null); var old = environment.Handlers.Single(); Task? nextRead = null; Exception? failure = null;
        try
        {
            firstEvents.Complete(); await firstRead.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); Assert.Equal(0, environment.ListenerCount);
            nextRead = grove.WatchUpdatesCommand.ExecuteAsync(null); Assert.Equal(2, count); Assert.True(grove.IsWatchingUpdates);
            environment.SetSnapshotOnly(false); old(environment, EventArgs.Empty);
            Assert.False(nextToken.IsCancellationRequested); Assert.True(grove.IsWatchingUpdates); Assert.Equal(2, count);
            environment.SetActive(true); Assert.Equal(2, count);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            var cleanup = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(failure);
            try { await SettleNotificationWatch(grove, firstEvents, firstRead, null); } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            if (nextRead is not null) try { await SettleNotificationWatch(grove, nextEvents, nextRead, null); } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.ThrowIfFailed();
        }
    }


    [AvaloniaTheory] [InlineData(true)] [InlineData(false)]
    public async Task BackgroundActivityCallbackReturnPrecedesOriginalSourceDisposalAndFlagRelease(bool cancelBeforeUnsubscribe)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var environment = new NotificationEnvironment(); using var grove = new CommunityViewModel(session, review, Locale(), environment); using var events = new NotificationEvents();
        var pageEntered = Signal(); var cancelEntered = Signal(); var subscriptionRemoved = Signal();
        using var allowCancelReturn = new ManualResetEventSlim(); var raw = new InvalidOperationException("Original activity cancellation observer failed");
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var unsubscribeFailure = new InvalidOperationException("Original subscription removal failed");
        CancellationTokenRegistration registration = default; Task? background = null; Exception? failure = null; Exception? observed = null;
        environment.OnRemove = () => { subscriptionRemoved.TrySetResult(); throw unsubscribeFailure; };
        gateway.Route = (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal)) return Task.FromResult(EventResponse(events));
            Assert.Equal("/api/v1/community/notifications", request.RequestUri.AbsolutePath);
            registration = events.LastToken.Register(() => { cancelEntered.TrySetResult(); allowCancelReturn.Wait(); throw raw; });
            pageEntered.TrySetResult(); return pending.Task;
        };
        var original = grove.WatchUpdatesCommand.ExecuteAsync(null);
        try
        {
            events.Emit(new(1, "notifications", null, "ready")); await pageEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (cancelBeforeUnsubscribe) allowCancelReturn.Set();
            background = Task.Run(() => environment.SetActive(false));
            await cancelEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (cancelBeforeUnsubscribe) await background.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            pending.TrySetResult(NoticePage(Notice("Late inactive response"), null));
            await subscriptionRemoved.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (!cancelBeforeUnsubscribe)
            {
                Assert.False(original.IsCompleted); Assert.False(background.IsCompleted); Assert.True(grove.IsWatchingUpdates); Assert.False(events.Closed);
                allowCancelReturn.Set();
            }
            await background.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            observed = await Assert.ThrowsAsync<AggregateException>(() => original);
            var ordered = ((AggregateException)observed).InnerExceptions; Assert.Equal(2, ordered.Count);
            var cancelFailure = Assert.IsType<AggregateException>(ordered[cancelBeforeUnsubscribe ? 0 : 1]);
            Assert.Contains(raw, cancelFailure.Flatten().InnerExceptions);
            Assert.Same(unsubscribeFailure, ordered[cancelBeforeUnsubscribe ? 1 : 0]);
            Assert.Same(ordered[0], grove.FirstUpdatesFailure); Assert.False(grove.IsWatchingUpdates); Assert.True(events.Closed); Assert.Empty(grove.Notifications);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            allowCancelReturn.Set(); pending.TrySetResult(NoticePage(Notice("Cleanup response"), null));
            var cleanup = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(failure);
            if (background is not null) try { await background.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.Attempt(registration.Dispose);
            try { await SettleNotificationWatch(grove, events, original, null, observed); } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.ThrowIfFailed();
        }
    }

    // Cached activity and event boundary only; the real Watch/SDK owns every request and cancellation.
    private sealed class NotificationEnvironment : IVisualEnvironment
    {
        private VisualEnvironmentSnapshot snapshot = new(); private EventHandler? changed;
        public VisualEnvironmentSnapshot Snapshot => Volatile.Read(ref snapshot);
        public Action? OnSubscribe { get; set; }
        public Action? OnRemove { get; set; }
        public int ListenerCount => changed?.GetInvocationList().Length ?? 0;
        public EventHandler[] Handlers => changed?.GetInvocationList().Cast<EventHandler>().ToArray() ?? [];
        public event EventHandler? Changed { add { changed += value; OnSubscribe?.Invoke(); } remove { changed -= value; OnRemove?.Invoke(); } }
        public void Refresh() => changed?.Invoke(this, EventArgs.Empty);
        public void SetSnapshotOnly(bool active) => Volatile.Write(ref snapshot, Snapshot with { IsActive = active });
        public void SetActive(bool active) { SetSnapshotOnly(active); Refresh(); }
    }

    private static NotificationDto Notice(string summary) => new(Guid.NewGuid(), "fixture", summary, "inbox", null, DateTimeOffset.UtcNow, false);
    private static HttpResponseMessage NoticePage(NotificationDto row, string? cursor) =>
        Json(new Page<NotificationDto>([row], cursor, null), PlatformJsonContext.Default.NotificationPage);
    [AvaloniaFact]
    public async Task ResumableDisconnectJoinsTheOriginalListenPageAndStreamCleanupBeforeDisposingTheOldConnection()
    {
        var gateway = new Gateway(); var transports = new List<NotificationModeTransport>();
        using var session = new CloudSessionViewModel(new Authorization(), Path.Combine(_directory, "mode-gateway.json"), uri =>
        { var actual = new NotificationModeTransport(gateway, uri); transports.Add(actual); return actual; })
        { Gateway = "https://gateway.example/", Issuer = "https://gateway.example", ClientId = "native", RedirectUri = "http://127.0.0.1:54123/oauth/callback" };
        await session.ConfigureCommand.ExecuteAsync(null); await session.SignInCommand.ExecuteAsync(null);
        using var review = new ActionReviewViewModel(session); using var grove = new CommunityViewModel(session, review, Locale(), new ManualVisualEnvironment());
        using var events = new NotificationEvents(); var pageEntered = Signal(); var page = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken pageToken = default; var requests = 0;
        gateway.Route = (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal)) return Task.FromResult(EventResponse(events));
            Assert.Equal("/api/v1/community/notifications", request.RequestUri.AbsolutePath);
            requests++; pageToken = token; pageEntered.TrySetResult(); return page.Task;
        };
        var original = grove.WatchUpdatesCommand.ExecuteAsync(null); Task? disconnect = null; Exception? first = null;
        try
        {
            events.Emit(new(1, "notifications", null, "ready")); await pageEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            disconnect = session.DisconnectCommand.ExecuteAsync(null);
            Assert.True(pageToken.IsCancellationRequested); Assert.False(original.IsCompleted); Assert.False(disconnect.IsCompleted);
            Assert.Equal(0, transports[0].Disposals); Assert.Equal(1, requests); Assert.Equal(0, gateway.Executions);
            page.TrySetResult(NoticePage(Notice("Late old actor"), null)); await original; await disconnect;
            Assert.True(events.Closed); Assert.False(grove.IsWatchingUpdates); Assert.True(session.LastConnectionMode!.Complete);
            Assert.Contains(session.LastConnectionMode.Children, child => ReferenceEquals(child.Actual, original) && child.Joined && child.Returned);
            Assert.Equal(1, transports[0].Disposals); Assert.Empty(grove.Notifications); Assert.Equal(0, gateway.Executions);
        }
        catch (Exception error) { first = error; }
        finally
        {
            page.TrySetResult(NoticePage(Notice("Cleanup response"), null));
            await SettleNotificationWatch(grove, events, original, first);
            if (disconnect is not null) await disconnect;
        }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task UnconfirmedBlockSurfacesUncertaintyKeepsConversationStateAndAllowsDeliberateRepeat(bool nonCallerCancellation)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale()); var peer = Peer(); grove.Conversation = peer;
        var cursor = Convert.ToBase64String(Encoding.ASCII.GetBytes("offset:20"));
        gateway.Route = (_, _) => Task.FromResult(Json(new Page<MessageDto>([Message(gateway.ProfileId, peer.ProfileId, "Earlier")], cursor, null), PlatformJsonContext.Default.MessagePage));
        await grove.LoadMessagesCommand.ExecuteAsync(null); Assert.True(grove.HasMoreMessages);
        grove.MessageBody = "Keep this reviewed draft";
        gateway.Route = async (request, ct) => Json(Preparation(gateway.ProfileId, await ReadMessage(request, ct)), PlatformJsonContext.Default.PreparedActionDto);
        await grove.PrepareMessageCommand.ExecuteAsync(null); Assert.True(grove.CanApproveMessage); var exact = review.CurrentMessageReview;
        var blockAttempts = 0;
        gateway.Route = (request, _) =>
        {
            Assert.Equal($"/api/v1/community/blocks/{peer.ProfileId:D}", request.RequestUri!.AbsolutePath);
            blockAttempts++;
            return Task.FromException<HttpResponseMessage>(nonCallerCancellation
                ? new OperationCanceledException("HttpClient request timed out before confirmation")
                : new HttpRequestException("Connection lost before block confirmation"));
        };
        await grove.BlockCommand.ExecuteAsync(null);
        Assert.Equal(1, blockAttempts);
        Assert.Equal(AppText.Get("ui.profile.block.confirmation.unavailable"), grove.Status);
        Assert.Single(grove.Messages); Assert.Equal(peer.ProfileId, grove.LoadedMessagePeer);
        Assert.True(grove.HasMoreMessages); Assert.True(grove.HasCurrentMessageWindow);
        Assert.True(grove.CanApproveMessage); Assert.Equal(exact, review.CurrentMessageReview);
        Assert.True(review.IsOpen); Assert.Equal("Keep this reviewed draft", grove.MessageBody);

        gateway.Route = (request, _) =>
        {
            Assert.Equal($"/api/v1/community/blocks/{peer.ProfileId:D}", request.RequestUri!.AbsolutePath);
            blockAttempts++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        };
        await grove.BlockCommand.ExecuteAsync(null);
        Assert.Equal(2, blockAttempts);
        Assert.Equal(AppText.Get("ui.profile.blocked"), grove.Status);
        Assert.Empty(grove.Messages); Assert.Null(grove.LoadedMessagePeer);
        Assert.False(grove.HasMoreMessages); Assert.False(grove.CanApproveMessage);
    }

    [AvaloniaFact] public async Task HistoricalConsentCopyDistinguishesEarlierRecordedConsentFromCurrentState()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var locale = Locale(); using var grove = new CommunityViewModel(session, review, locale);
        var granted = new ConversationDto(Guid.NewGuid(), "Granted peer", "granted", null);
        var required = new ConversationDto(Guid.NewGuid(), "Required peer", "not-granted", null);
        gateway.Route = (_, _) => Task.FromResult(Json(new Page<ConversationDto>([granted, required], null, null), PlatformJsonContext.Default.ConversationPage));
        await grove.LoadConversationsCommand.ExecuteAsync(null);

        Assert.Equal("Earlier recipient consent recorded", AppText.Get("ui.community.consent.granted"));
        var view = new CommunityView();
        IDataTemplate Template(string key) => Assert.IsAssignableFrom<IDataTemplate>(view.Resources[key]);
        using var adapter = new GroveChatPresentation(grove, locale, new ChatPresentationTemplates(
            Message: Template("GroveMessageTemplate"), Status: Template("GroveStatusTemplate"),
            Conversation: Template("GroveConversationTemplate"), Composer: Template("GroveFullComposerTemplate")));
        adapter.Attach();
        adapter.UpdateLayout(844, 1, null);
        Assert.True(adapter.IsAdmitted);
        var rows = adapter.Conversations.Cast<GroveConversationRow>().ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Equal("Earlier recipient consent recorded", rows[0].DetailText);
        Assert.Equal(AppText.Get("ui.community.consent.not.granted"), rows[1].DetailText);
    }

    [AvaloniaFact] public async Task NotificationsListBoxHasAccessibleNameAndNotificationButtonsWrapText()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale());
        var view = new CommunityView { DataContext = grove };
        var window = new Window { Width = 800, Height = 900, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var notificationsExpander = view.GetLogicalDescendants().OfType<Expander>()
                .Single(expander => expander.GetLogicalDescendants().OfType<ListBox>().Any(list => ReferenceEquals(list.ItemsSource, grove.Notifications)));
            notificationsExpander.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();

            var notificationsList = Assert.Single(view.GetLogicalDescendants().OfType<ListBox>(),
                list => ReferenceEquals(list.ItemsSource, grove.Notifications));
            Assert.Equal(AppText.Get("ui.notifications"), AutomationProperties.GetName(notificationsList));

            foreach (var name in new[] { "LoadNotificationsAction", "FirstNotificationsAction", "NextNotificationsAction", "WatchUpdatesAction", "WatchUpdatesCancelAction" })
            {
                var button = view.FindControl<Button>(name);
                Assert.NotNull(button);
                var label = Assert.IsType<AccessText>(button.Content);
                Assert.Equal(TextWrapping.Wrap, label.TextWrapping);
            }
        }
        finally
        {
            window.Close();
            view.DataContext = null;
        }
    }
    private sealed class NotificationModeTransport : HttpClient
    {
        internal int Disposals;
        internal NotificationModeTransport(Gateway gateway, Uri uri) : base(gateway, disposeHandler: false) { BaseAddress = uri; }
        protected override void Dispose(bool disposing) { if (disposing) Disposals++; base.Dispose(disposing); }
    }

    private static HttpResponseMessage EventResponse(NotificationEvents events)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(events) };
        response.Content.Headers.ContentType = new("text/event-stream"); return response;
    }
    private static async Task SettleNotificationWatch(CommunityViewModel grove, NotificationEvents events, Task original, Exception? first, Exception? alreadyObserved = null)
    {
        var cleanup = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(first);
        cleanup.Attempt(grove.WatchUpdatesCommand.Cancel); cleanup.Attempt(events.Complete);
        try { await original.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); }
        catch (Exception error) { if (!ReferenceEquals(error, first) && !ReferenceEquals(error, alreadyObserved)) cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        cleanup.ThrowIfFailed();
    }
    // Controlled bytes exercise the real PlatformClient SSE/response lifetime; no notification policy lives in this port.
    private sealed class NotificationEvents : Stream
    {
        private readonly System.Threading.Channels.Channel<byte[]> chunks = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
        private byte[]? current; private int offset;
        public bool Closed { get; private set; }
        public CancellationToken LastToken { get; private set; }
        public void Emit(PlatformUpdateDto update) => chunks.Writer.TryWrite(Encoding.UTF8.GetBytes("data: " + JsonSerializer.Serialize(update, PlatformJsonContext.Default.PlatformUpdateDto) + "\n\n"));
        public void Complete() => chunks.Writer.TryComplete();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            LastToken = cancellationToken;
            if (buffer.Length == 0) return 0;
            while (current is null || offset == current.Length)
            {
                if (!await chunks.Reader.WaitToReadAsync(cancellationToken)) return 0;
                if (!chunks.Reader.TryRead(out current)) continue;
                offset = 0;
            }
            var length = Math.Min(buffer.Length, current.Length - offset); current.AsMemory(offset, length).CopyTo(buffer); offset += length; return length;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { } public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException(); public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { Closed = true; Complete(); } base.Dispose(disposing); }
    }

    private static ChannelDto GroveChannel(Guid groupId, string name) => new(Guid.NewGuid(), groupId, name, "Fixture channel", 1);
    private static GroupDto GroveGroup(Guid owner, Guid id, ChannelDto[] rows, string? cursor) =>
        new(id, owner, "Synthetic group", "Fixture group", "en", "public", 7, "owner", rows) { ChannelsNextCursor = cursor };
    private static HttpResponseMessage Problem(HttpStatusCode status)
    {
        var response = Json(new PlatformProblem { Status = (int)status, Code = "fixture", Detail = "Synthetic service response" }, PlatformJsonContext.Default.PlatformProblem);
        response.StatusCode = status; return response;
    }
    private async Task<CloudSessionViewModel> SessionAsync(Gateway handler)
    {
        var session = new CloudSessionViewModel(new Authorization(), Path.Combine(_directory, Guid.NewGuid().ToString("N") + "-gateway.json"),
            uri => new HttpClient(handler) { BaseAddress = uri })
        { Gateway = "https://gateway.example/", Issuer = "https://gateway.example", ClientId = "native", RedirectUri = "http://127.0.0.1:54123/oauth/callback" };
        await session.ConfigureCommand.ExecuteAsync(null); await session.SignInCommand.ExecuteAsync(null);
        Assert.True(session.IsSignedIn); Assert.True(session.Policy.CanMessage); return session;
    }
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static ConversationDto Peer() => new(Guid.NewGuid(), "Synthetic consenting peer", "granted", null);
    private static MessageDto Message(Guid sender, Guid recipient, string body) => new(Guid.NewGuid(), sender, recipient, body, "en", "available", DateTimeOffset.UtcNow);
    private static async Task<MessageInput> ReadMessage(HttpRequestMessage request, CancellationToken ct) =>
        JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.MessageInput)!;
    private static PreparedActionDto Preparation(Guid profile, MessageInput input)
    {
        var exact = input with { Body = input.Body.Trim().Normalize(NormalizationForm.FormC), Language = LocaleRules.NormalizeLanguageTag(input.Language) };
        return new() { Id = Guid.NewGuid(), OwnerProfileId = profile, CapabilityId = "community.message.send", Summary = "Send this exact synthetic message",
            PayloadSha256 = new string('a', 64), ApprovalToken = "fixture-only-approval", ResourceId = exact.RecipientProfileId,
            Arguments = JsonSerializer.SerializeToElement(exact, PlatformJsonContext.Default.MessageInput), ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(10) };
    }
    private static HttpResponseMessage Json<T>(T value, JsonTypeInfo<T> type) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value, type), Encoding.UTF8, "application/json") };
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    private sealed class Authorization : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult(new CloudSessionTokens("fixture-only", null, DateTimeOffset.UtcNow.AddHours(1)));
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => Task.FromResult(tokens);
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class Gateway : HttpMessageHandler
    {
        private readonly AccountDto _account = new() { AccountId = Guid.NewGuid(), AgeBand = "adult", EmailVerified = true,
            FamilyPolicy = new() { IsMinor = false, CanMessage = true },
            Profiles = [new() { Id = Guid.NewGuid(), DisplayName = "Synthetic personal" }, new() { Id = Guid.NewGuid(), DisplayName = "Synthetic farm" }] };
        public Guid ProfileId => _account.Profiles[0].Id;
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? Route { get; set; }
        public bool LoseResponse { get; init; }
        public int Executions { get; private set; } public int ReceiptReads { get; private set; } public Guid Idempotency { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/me", StringComparison.Ordinal)) return Json(_account, PlatformJsonContext.Default.AccountDto);
            if (path.EndsWith("/execute", StringComparison.Ordinal))
            {
                var approval = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.ApprovalRequest)!;
                Idempotency = approval.IdempotencyKey; Executions++;
                if (LoseResponse) throw new HttpRequestException("Fixture response loss after the synthetic committed effect");
            }
            if (path.EndsWith("/execute", StringComparison.Ordinal) || path.EndsWith("/receipt", StringComparison.Ordinal))
            {
                if (path.EndsWith("/receipt", StringComparison.Ordinal)) ReceiptReads++;
                return Json(new ActionReceiptDto { ActionId = Guid.Parse(path.Split('/')[5]), Status = "succeeded", Message = "Synthetic committed effect" }, PlatformJsonContext.Default.ActionReceiptDto);
            }
            return await (Route?.Invoke(request, ct) ?? throw new InvalidOperationException("Unexpected fixture route: " + path));
        }
    }

    [AvaloniaFact]
    public async Task R1022_MarkReadCommand_Positive_RemovesSelectedNotification_AndPreservesRawDrafts()
    {
        var gateway = new Gateway();
        using var session = await SessionAsync(gateway);
        using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale());
        var selected = Notice("Selected inbox notice");
        var kept = Notice("Other notice");
        grove.Notifications.Add(selected);
        grove.Notifications.Add(kept);
        grove.Notification = selected;
        grove.MessageBody = "Unsaved private message draft";
        grove.PostBody = "Unsaved group post draft";

        var ackCount = 0;
        string? ackPath = null;
        gateway.Route = (request, _) =>
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/read", StringComparison.Ordinal))
            {
                ackCount++;
                ackPath = request.RequestUri.AbsolutePath;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            return null!;
        };

        await grove.MarkReadCommand.ExecuteAsync(null);
        Assert.Equal(1, ackCount);
        Assert.Equal($"/api/v1/community/notifications/{selected.Id:D}/read", ackPath);
        Assert.Same(kept, Assert.Single(grove.Notifications));
        Assert.Equal("Unsaved private message draft", grove.MessageBody);
        Assert.Equal("Unsaved group post draft", grove.PostBody);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task R1022_MarkReadCommand_RefusesStaleProfileABA_AndNotificationSelectionABA(bool profileAba)
    {
        var gateway = new Gateway();
        using var session = await SessionAsync(gateway);
        using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale());
        var selected = Notice("Profile A notification");
        grove.Notifications.Add(selected);
        grove.Notification = selected;
        var entered = Signal();
        var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (request, _) =>
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/read", StringComparison.Ordinal))
            {
                entered.TrySetResult();
                return release.Task;
            }
            return null!;
        };

        var original = grove.MarkReadCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (profileAba)
            {
                session.CurrentProfile = session.Account!.Profiles[1];
                grove.ClearPrivateContext();
                session.CurrentProfile = session.Account.Profiles[0];
                grove.Notifications.Add(selected);
                grove.Notification = selected;
            }
            else
            {
                grove.Notification = null;
                grove.Notification = selected;
            }

            release.TrySetResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            await original;
            if (profileAba)
            {
                Assert.Same(selected, Assert.Single(grove.Notifications));
            }
            else
            {
                Assert.Empty(grove.Notifications);
            }
        }
        finally
        {
            release.TrySetResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            await original;
        }
    }

    [AvaloniaFact]
    public async Task R1022_MarkReadCommand_FailedAcknowledgement_PreservesRowAndRawDraftsWithoutAutoResend()
    {
        var gateway = new Gateway();
        using var session = await SessionAsync(gateway);
        using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale());
        var selected = Notice("Retryable unread notice");
        grove.Notifications.Add(selected);
        grove.Notification = selected;
        grove.MessageBody = "Preserved direct draft";
        grove.PostBody = "Preserved group draft";
        grove.GroupName = "Preserved group name";
        grove.ChannelName = "Preserved channel name";
        var calls = 0;
        gateway.Route = (request, _) =>
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/read", StringComparison.Ordinal))
            {
                calls++;
                return Task.FromResult(Problem(HttpStatusCode.InternalServerError));
            }
            return null!;
        };

        await grove.MarkReadCommand.ExecuteAsync(null);
        Assert.Equal(1, calls);
        Assert.Same(selected, Assert.Single(grove.Notifications));
        Assert.Equal("Preserved direct draft", grove.MessageBody);
        Assert.Equal("Preserved group draft", grove.PostBody);
        Assert.Equal("Preserved group name", grove.GroupName);
        Assert.Equal("Preserved channel name", grove.ChannelName);
    }

    [AvaloniaFact]
    public async Task R157_CommunityGroupEducationalModeration_LoadsPseudonymousQueue_ValidatesReason_AndReviewsExactRevision()
    {
        var gateway = new Gateway();
        using var session = await SessionAsync(gateway);
        using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale());
        var groupId = Guid.NewGuid();
        var postId = Guid.NewGuid();
        var group = new GroupDto(groupId, Guid.NewGuid(), "River Ecology", "Field observations", "en", "public", 3, "moderator", []) { Status = "published" };
        var pendingPost = new PostDto(postId, groupId, Guid.NewGuid(), Guid.NewGuid(), "Needs safety review", "en", null, 5, DateTimeOffset.UtcNow, "draft")
        { Author = new("Field observer", true, null) };
        grove.Groups.Add(group);
        grove.Group = group;
        Assert.True(grove.CanReviewGroupPosts);

        var loadCalls = 0;
        var reviewCalls = 0;
        ModerationInput? postedReview = null;
        gateway.Route = async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == $"/api/v1/community/groups/{groupId:D}/review-posts")
            {
                loadCalls++;
                return Json(new Page<PostDto>([pendingPost], null, null), PlatformJsonContext.Default.PostPage);
            }
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == $"/api/v1/community/groups/{groupId:D}/posts/{postId:D}/review")
            {
                reviewCalls++;
                postedReview = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.ModerationInput);
                return reviewCalls == 1
                    ? Problem(HttpStatusCode.Conflict)
                    : new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            return Problem(HttpStatusCode.BadRequest);
        };

        await grove.LoadReviewPostsCommand.ExecuteAsync(null);
        Assert.Equal(1, loadCalls);
        var loadedPost = Assert.Single(grove.ReviewPosts);
        Assert.Equal(pendingPost, loadedPost);
        grove.SelectedReviewPost = loadedPost;
        grove.PostReviewDecision = "approved";
        grove.PostReviewReason = "   ";
        await grove.ReviewGroupPostCommand.ExecuteAsync(null);
        Assert.Equal(0, reviewCalls);

        grove.PostReviewReason = "Verified seasonal accuracy.";
        await grove.ReviewGroupPostCommand.ExecuteAsync(null);
        Assert.Equal(1, reviewCalls);
        Assert.Equal("Verified seasonal accuracy.", grove.PostReviewReason);
        Assert.Same(loadedPost, Assert.Single(grove.ReviewPosts));

        await grove.ReviewGroupPostCommand.ExecuteAsync(null);
        Assert.Equal(2, reviewCalls);
        Assert.Equal("approved", postedReview!.Decision);
        Assert.Equal("Verified seasonal accuracy.", postedReview.Reason);
        Assert.Equal(5, postedReview.ExpectedRevision);
        Assert.Empty(grove.ReviewPosts);
        Assert.Null(grove.SelectedReviewPost);
        Assert.Empty(grove.PostReviewReason);
    }

    [AvaloniaTheory]
    [InlineData("minor")]
    [InlineData("member")]
    public async Task R157_CommunityGroupEducationalModeration_RefusesMinorOrNonModeratorBeforeHttp(string restriction)
    {
        var gateway = new Gateway();
        using var session = await SessionAsync(gateway);
        if (restriction == "minor")
            session.Account = session.Account! with { FamilyPolicy = new() { IsMinor = true, CanMessage = true } };
        using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale());
        var groupId = Guid.NewGuid();
        var group = new GroupDto(groupId, Guid.NewGuid(), "Restricted group", "Notes", "en", "public", 1,
            restriction == "member" ? "member" : "moderator", []) { Status = "published" };
        grove.Groups.Add(group);
        grove.Group = group;
        Assert.False(grove.CanReviewGroupPosts);

        var calls = 0;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(Problem(HttpStatusCode.Forbidden)); };
        await grove.LoadReviewPostsCommand.ExecuteAsync(null);
        Assert.Equal(0, calls);
        Assert.Empty(grove.ReviewPosts);
        Assert.Equal(AppText.Get("ui.group.post.reviews.forbidden"), grove.Status);
    }

    [AvaloniaFact]
    public async Task R157_CommunityView_MountsGroupPostReviewControlsBoundToViewModel()
    {
        var gateway = new Gateway();
        using var session = await SessionAsync(gateway);
        using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, Locale());
        var group = new GroupDto(Guid.NewGuid(), gateway.ProfileId, "Hosted group", "Rules", "en", "public", 1, "owner", []) { Status = "published" };
        grove.Groups.Add(group);
        grove.Group = group;

        var view = new CommunityView { DataContext = grove };
        var window = new Window { Width = 1000, Height = 900, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var load = view.FindControl<Button>("LoadReviewPostsAction");
            var submit = view.FindControl<Button>("SubmitGroupPostReviewAction");
            var list = view.FindControl<ListBox>("GroupReviewPostsList");
            Assert.NotNull(load);
            Assert.NotNull(submit);
            Assert.NotNull(list);
            Assert.Same(grove.LoadReviewPostsCommand, load!.Command);
            Assert.Same(grove.ReviewGroupPostCommand, submit!.Command);
            Assert.Same(grove.ReviewPosts, list!.ItemsSource);
        }
        finally
        {
            window.Close();
            view.DataContext = null;
        }
    }
}

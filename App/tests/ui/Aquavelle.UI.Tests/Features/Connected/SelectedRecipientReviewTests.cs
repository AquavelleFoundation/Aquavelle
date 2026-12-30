// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.Presentation.Controls;
using Aquavelle.UI.Features.Connected;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;

namespace Aquavelle.UI.Tests.Features.Connected;

// Actual Grove caller/review/root/bindings with owned synthetic HTTP only. ALL11 CASES UNRUN.
public sealed partial class CloudSessionTests
{
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task OriginalConversationOrSelectedPersonNameIsCapturedBeforeBusyAndBoundBesideTheExactId(bool person)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        var id = Guid.NewGuid(); const string name = "Original selected recipient שָׁלוֹם";
        var conversation = new ConversationDto(id, name, "not-granted", null);
        var profile = new ProfileDto { Id = id, DisplayName = name, IsPublic = true };
        if (person) { grove.People.People.Add(profile); grove.People.Selected = profile; }
        else { grove.Conversations.Add(conversation); grove.Conversation = conversation; }
        grove.MessageBody = "original"; var sawBusy = false; var sends = 0; MessageInput? sent = null;
        PropertyChangedEventHandler busy = (_, args) =>
        {
            if (args.PropertyName != nameof(grove.IsBusy) || !grove.IsBusy) return;
            sawBusy = true; var work = Assert.Single(grove.CommunitySubmissions);
            Assert.Equal(new PreparedRecipientContext(id, name), work.OriginalRecipientContext);
            if (person) Assert.Same(profile, work.OriginalRecipient); else Assert.Same(conversation, work.OriginalConversation);
        };
        grove.PropertyChanged += busy;
        gateway.Route = async (request, ct) =>
        {
            sends++; Assert.EndsWith("/messages/prepare", request.RequestUri!.AbsolutePath);
            sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.MessageInput);
            return PresentationJson(GroveMessageAction(session, id), PlatformJsonContext.Default.PreparedActionDto);
        };
        Task? original = null; Exception? first = null;
        try
        {
            original = grove.PrepareMessageCommand.ExecuteAsync(null); await original;
            Assert.True(sawBusy); Assert.Equal(1, sends); Assert.Equal(id, sent!.RecipientProfileId); Assert.Equal("original", sent.Body);
            var work = Assert.Single(grove.CommunitySubmissions); Assert.Same(original, work.ProducerTask); Assert.Same(original, work.Action.ActualFullTask);
            Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue);
            var display = review.Display; Assert.True(display.HasRecipientDisplayName); Assert.Equal(name, display.RecipientDisplayName); Assert.Equal(id, display.DestinationId);
            if (person) grove.People.Selected = profile with { DisplayName = "Later selected name" };
            else grove.Conversation = conversation with { DisplayName = "Later selected name" };
            Assert.Same(display, review.Display); Assert.Equal(name, review.Display.RecipientDisplayName); Assert.False(grove.CanApproveMessage);
            ReadableWindow(review, (view, _) =>
            {
                var label = ReadableControl<ResourceTextBlock>(view, "ReviewedRecipientName");
                Assert.True(label.IsEffectivelyVisible); Assert.Contains(name, label.Text!);
                Assert.False(ReadableControl<ResourceTextBlock>(view, "ReviewedDestinationKind").IsEffectivelyVisible);
                Assert.Equal(id.ToString(), ReadableControl<TextBlock>(view, "ReviewedDestinationId").Text);
                Assert.True(ReadableControl<TextBlock>(view, "ReviewedDestinationId").IsEffectivelyVisible);
            });
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => grove.PropertyChanged -= busy); }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task BusyDestinationAbaCannotPublishTheOriginalNameOrSendANewPreparation(bool person)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        var id = Guid.NewGuid(); var conversation = new ConversationDto(id, "Original name", "not-granted", null);
        var profile = new ProfileDto { Id = id, DisplayName = "Original name", IsPublic = true };
        if (person) { grove.People.People.Add(profile); grove.People.Selected = profile; }
        else { grove.Conversations.Add(conversation); grove.Conversation = conversation; }
        grove.MessageBody = "original"; var changed = false; var sends = 0;
        PropertyChangedEventHandler busy = (_, args) =>
        {
            if (changed || args.PropertyName != nameof(grove.IsBusy) || !grove.IsBusy) return;
            changed = true;
            if (person) { grove.People.Selected = profile with { DisplayName = "Later name" }; grove.People.Selected = profile; }
            else { grove.Conversation = conversation with { DisplayName = "Later name" }; grove.Conversation = conversation; }
        };
        grove.PropertyChanged += busy;
        gateway.Route = (_, _) => { sends++; return Task.FromResult(PresentationJson(GroveMessageAction(session, id), PlatformJsonContext.Default.PreparedActionDto)); };
        Task? original = null; Exception? first = null;
        try
        {
            original = grove.PrepareMessageCommand.ExecuteAsync(null); await original;
            Assert.True(changed); Assert.Equal(0, sends); Assert.False(review.IsOpen); Assert.False(review.Display.HasRecipientDisplayName);
            Assert.Null(review.Display.RecipientDisplayName); Assert.Equal("original", grove.MessageBody);
            var work = Assert.Single(grove.CommunitySubmissions); Assert.Equal("Original name", work.OriginalRecipientContext!.Value.DisplayName);
            Assert.Same(original, work.ProducerTask); Assert.Same(original, work.Action.ActualFullTask); Assert.Null(work.SendTask);
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => grove.PropertyChanged -= busy); }
    }

    [AvaloniaTheory] [InlineData("missing")] [InlineData("mismatch")] [InlineData("invalid-name")] [InlineData("other-schema")]
    public async Task OptionalNameNeverOverridesTheExactPreparationOrMakesOtherSchemaNamesAppear(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session);
        var action = ReadablePreparation(session, boundary == "other-schema" ? "market.enquiry.send" : "community.message.send");
        PreparedRecipientContext? selected = boundary == "missing" ? null : new(action.ResourceId!.Value, "Original source name");
        if (boundary == "mismatch") selected = new(Guid.NewGuid(), "Other source name");
        if (boundary == "invalid-name") selected = new(action.ResourceId!.Value, "Invalid\0name");
        Assert.NotNull(review.PresentOwned(ReadableArea(action.CapabilityId), action, presentationCurrent: () => true, recipientContext: selected));
        Assert.True(review.Display.HasReadableMessage); Assert.False(review.Display.HasRecipientDisplayName); Assert.Null(review.Display.RecipientDisplayName);
        Assert.Equal(action.ResourceId, review.Display.DestinationId); Assert.Equal(ReadableBody, review.Display.Body);
        Assert.Equal(action.Arguments.GetRawText(), review.Display.Arguments); Assert.True(review.CanApproveCurrentAction);
        ReadableWindow(review, (view, _) =>
        {
            Assert.False(ReadableControl<ResourceTextBlock>(view, "ReviewedRecipientName").IsEffectivelyVisible);
            Assert.True(ReadableControl<ResourceTextBlock>(view, "ReviewedDestinationKind").IsEffectivelyVisible);
            Assert.Equal(action.ResourceId!.Value.ToString(), ReadableControl<TextBlock>(view, "ReviewedDestinationId").Text);
        });
    }

    [AvaloniaFact]
    public async Task UnknownCloseRetainsOriginalNameButJournalRestoreAndUnequalDisplayEditsCannotInventIt()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var action = ReadablePreparation(session, "community.message.send");
        const string name = "Original selected peer, private context";
        Assert.NotNull(review.PresentOwned("community", action, presentationCurrent: () => true, recipientContext: new(action.ResourceId!.Value, name)));
        var display = review.Display; var sends = 0; var journals = 0;
        review.PersistBeforeEffectAsync = _ => { journals++; return Task.CompletedTask; };
        gateway.Route = (_, _) => { sends++; throw new HttpRequestException("Original uncertain transport"); };
        var original = review.ApproveCommand.ExecuteAsync(null); await original;
        var operation = review.LastApprovalOperation!; Assert.Same(original, operation.ActualFullTask); Assert.NotNull(operation.SendTask);
        Assert.Equal(1, sends); Assert.True(journals >= 1); Assert.Same(display, review.Display); Assert.True(review.Display.HasRecipientDisplayName);
        var journal = review.CaptureDraft(); Assert.DoesNotContain(name, journal.ToJsonString());
        review.CloseCommand.Execute(null); Assert.True(review.IsOpen); Assert.Same(display, review.Display);
        using var restored = new ActionReviewViewModel(session); restored.RestoreDraft(journal);
        Assert.True(restored.Display.HasReadableMessage); Assert.False(restored.Display.HasRecipientDisplayName); Assert.Null(restored.Display.RecipientDisplayName);
        Assert.Equal(action.ResourceId, restored.Display.DestinationId); Assert.False(restored.CanApproveCurrentAction); Assert.Equal(1, sends);
        review.Summary = review.Summary; Assert.Same(display, review.Display);
        ReadableWindow(review, (view, window) =>
        {
            review.Summary += " different public display"; ReadableSettle(window);
            Assert.False(review.Display.HasRecipientDisplayName); Assert.False(ReadableControl<ResourceTextBlock>(view, "ReviewedRecipientName").IsEffectivelyVisible);
            review.ClearPrivateContext(); ReadableSettle(window);
            Assert.Null(review.Display.RecipientDisplayName); Assert.Equal("", review.Display.Body);
        });
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task FirstDisplayHandoverCannotLeaveANameFromTheRetiredReviewAfterNestedPresentOrClear(bool clear)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var first = ReadablePreparation(session, "community.message.send");
        var next = ReadablePreparation(session, "community.message.send"); var changed = false;
        PropertyChangedEventHandler replacing = (_, args) =>
        {
            if (changed || args.PropertyName != nameof(review.Display)) return;
            changed = true;
            if (clear) review.ClearPrivateContext();
            else review.PresentOwned("community", next, presentationCurrent: () => true, recipientContext: new(next.ResourceId!.Value, "Newer selected peer"));
        };
        ReadableWindow(review, (view, window) =>
        {
            review.PropertyChanged += replacing;
            try
            {
                Assert.Null(review.PresentOwned("community", first, presentationCurrent: () => true, recipientContext: new(first.ResourceId!.Value, "Retired selected peer")));
                ReadableSettle(window); Assert.True(changed); Assert.All(view.GetVisualDescendants().OfType<TextBlock>(), value => Assert.DoesNotContain("Retired selected peer", value.Text ?? ""));
                Assert.Same(review.Display, view.FindControl<ContentControl>("PreparedReviewDisplay")!.Content);
                if (clear) { Assert.Null(review.Display.RecipientDisplayName); Assert.False(review.IsOpen); }
                else { Assert.Equal("Newer selected peer", review.Display.RecipientDisplayName); Assert.Equal(next.ResourceId, review.Display.DestinationId); }
            }
            finally { review.PropertyChanged -= replacing; }
        });
    }
}

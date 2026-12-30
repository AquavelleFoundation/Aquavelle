// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Localization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;

namespace Aquavelle.UI.Tests.Features.Connected;

// Existing actual Session/HTTP/form/adapter owners. SOURCE ONLY: all cases UNRUN.
public sealed partial class CloudSessionTests
{
    private static PublishedDiscussionContextDto DiscussionPreview(string kind = DiscussionContextKinds.BloomTutorial) =>
        new(new(kind, Guid.NewGuid(), 7), "Exact published context 🌱", "ta-IN");
    private static ContentDocumentDto DiscussionDocument(PublishedDiscussionContextDto context) => new()
    {
        Id = context.Reference.ResourceId, Revision = context.Reference.SourceRevision, Title = context.Title, Language = context.Language,
        Kind = context.Reference.Kind == DiscussionContextKinds.AtlasEntry ? "knowledge" : "showcase", Status = "published", Visibility = "public",
        Body = "Actual source fixture", Showcase = context.Reference.Kind == DiscussionContextKinds.BloomTutorial ? new("tutorial", "idea", null, null, []) : null,
        Knowledge = context.Reference.Kind == DiscussionContextKinds.AtlasEntry ? new("method", null, [], "", "", "", "", "", "", []) : null
    };
    private static PreparedActionDto DiscussionPreparation(CloudSessionViewModel session, PublishedDiscussionContextDto context, Guid recipient, string body) => new()
    {
        Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id, CapabilityId = "community.message.context.send",
        ResourceId = context.Reference.ResourceId, ResourceRevision = context.Reference.SourceRevision, Summary = "Review exact context message",
        Arguments = JsonSerializer.SerializeToElement(new ContextMessageArguments(recipient, body, "en", context), PlatformJsonContext.Default.ContextMessageArguments),
        PayloadSha256 = new('a', 64), ApprovalToken = new('b', 64), ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(10)
    };
    private static HttpResponseMessage DiscussionJson<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value, type), System.Text.Encoding.UTF8, "application/json") };

    [AvaloniaFact]
    public async Task ChoosingRemovingAndRefusingContextRetiresOriginalComposerBeforeBorrowedCallbacksAndKeepsRawText()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); var locale = new AppLocaleService(Path.Combine(_directory, "discussion.json"));
        using var owner = new CommunityViewModel(session, review, locale); using var adapter = AttachPrivateRetirementAdapter(owner, locale);
        var old = adapter.Composer!; var context = DiscussionPreview(); var called = false;
        session.OriginalPresentationPublisher = original => { called = true; Assert.False(old.IsCurrent); original(); original(); };
        Assert.True(owner.TryPublishDiscussionContext(context, true)); Assert.True(called); Assert.Same(context, owner.DiscussionContext);
        owner.MessageBody = "  Keep raw newer 🌱 text\n "; var raw = owner.CaptureDraft();
        adapter.UpdateLayout(844, 1, null); var selected = adapter.Composer!;
        session.OriginalPresentationPublisher = original => { Assert.False(selected.IsCurrent); original(); };
        Assert.False(owner.TryPublishDiscussionContext(DiscussionPreview(), true)); Assert.Same(context, owner.DiscussionContext);
        Assert.Equal(raw["MessageBody"]!.GetValue<string>(), owner.MessageBody);
        owner.RemoveDiscussionContextCommand.Execute(null); Assert.Null(owner.DiscussionContext);
        Assert.Equal(raw["MessageBody"]!.GetValue<string>(), owner.MessageBody);
        owner.ClearPrivateContext(); owner.RestoreDraft(raw);
        Assert.Equal(context, owner.DiscussionContext); Assert.Equal(raw["MessageBody"]!.GetValue<string>(), owner.MessageBody);
        var legacy = raw.DeepClone().AsObject(); legacy["version"] = 1; legacy.Remove("discussionContext"); owner.ClearPrivateContext(); owner.RestoreDraft(legacy);
        Assert.Null(owner.DiscussionContext); Assert.False(owner.CaptureDraft().ContainsKey("discussionContext"));
    }

    [AvaloniaFact]
    public async Task ContextPublisherCannotSwallowOriginalFailureOrReplaceItsRawNestedAggregate()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var review = new ActionReviewViewModel(session); using var owner = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "discussion-error.json")));
        var first = new AggregateException(new IOException("Raw first")); var later = new ApplicationException("Later publisher");
        PropertyChangingEventHandler fail = (_, e) => { if (e.PropertyName == nameof(owner.DiscussionContext)) throw first; };
        owner.PropertyChanging += fail;
        try
        {
            session.OriginalPresentationPublisher = original => { try { original(); } catch { } throw later; };
            var envelope = Assert.Throws<AggregateException>(() => owner.TryPublishDiscussionContext(DiscussionPreview(), true));
            Assert.Collection(envelope.InnerExceptions, error => Assert.Same(first, error), error => Assert.Same(later, error)); Assert.Null(owner.DiscussionContext);
            var actual = new AggregateException(first, later);
            session.OriginalPresentationPublisher = original => { try { original(); } catch { } throw actual; };
            Assert.Same(actual, Assert.Throws<AggregateException>(() => owner.TryPublishDiscussionContext(DiscussionPreview(), true)));
        }
        finally { owner.PropertyChanging -= fail; session.OriginalPresentationPublisher = null; }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ExactContextPreparationKeepsOriginalTaskAndRefusesAChangedOrABAContext(bool aba)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var owner = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "discussion-prepare.json")));
        var context = DiscussionPreview(); var recipient = new ProfileDto { Id = Guid.NewGuid(), DisplayName = "Original recipient" };
        Assert.True(owner.TryPublishDiscussionContext(context, true)); owner.People.Selected = recipient; owner.MessageBody = "Original raw text";
        var returned = DiscussionPreparation(session, context, recipient.Id, owner.MessageBody);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var released = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (request, _) => { Assert.EndsWith("/community/messages/context/prepare", request.RequestUri!.AbsolutePath); entered.SetResult(); return released.Task; };
        var actual = owner.PrepareMessageCommand.ExecuteAsync(null); await entered.Task;
        owner.RemoveDiscussionContextCommand.Execute(null);
        if (aba) Assert.True(owner.TryPublishDiscussionContext(context, false));
        released.SetResult(DiscussionJson(returned, PlatformJsonContext.Default.PreparedActionDto)); await actual;
        var work = Assert.Single(owner.CommunitySubmissions); Assert.True(work.ReturnObserved); Assert.Same(actual, work.ProducerTask);
        Assert.Equal("Original raw text", owner.MessageBody); Assert.False(owner.CanApproveMessage); Assert.False(review.IsOpen);
        Assert.Equal(context, work.Values.DiscussionContext);
    }

    [AvaloniaFact]
    public async Task ARefusedNewContextAttemptPermanentlyRetiresTheExactCurrentReviewEvenWithIdenticalRawValues()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var owner = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "discussion-refused.json")));
        var context = DiscussionPreview(); var recipient = new ProfileDto { Id = Guid.NewGuid(), DisplayName = "Original recipient" };
        Assert.True(owner.TryPublishDiscussionContext(context, true)); owner.People.Selected = recipient; owner.MessageBody = "Exact original text";
        var prepared = DiscussionPreparation(session, context, recipient.Id, owner.MessageBody); var calls = 0;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(DiscussionJson(prepared, PlatformJsonContext.Default.PreparedActionDto)); };
        await owner.PrepareMessageCommand.ExecuteAsync(null); Assert.True(owner.CanApproveMessage); Assert.True(review.CanApproveCurrentAction);
        Assert.False(owner.TryPublishDiscussionContext(DiscussionPreview(), true));
        Assert.Same(context, owner.DiscussionContext); Assert.Equal("Exact original text", owner.MessageBody);
        Assert.False(owner.CanApproveMessage); Assert.False(review.CanApproveCurrentAction);
        await owner.ApproveMessageCommand.ExecuteAsync(null); Assert.Equal(1, calls);
    }

    [AvaloniaFact]
    public async Task ContextReviewShowsActualTupleAndCannotApproveWithoutItsOriginalHostGuard()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var review = new ActionReviewViewModel(session); var context = DiscussionPreview();
        var prepared = DiscussionPreparation(session, context, Guid.NewGuid(), "Actual reviewed body");
        review.Present("community", prepared); Assert.False(review.CanApproveCurrentAction);
        Assert.True(review.Display.HasReadableMessage); Assert.Equal(context, review.Display.DiscussionContext);
        var current = true; var handoff = review.PresentOwned("community", prepared, message => message.DiscussionContext == context && current, () => current);
        Assert.NotNull(handoff); Assert.True(review.CanApproveCurrentAction); current = false; Assert.False(review.CanApproveCurrentAction);
        var restored = review.CaptureDraft(); using var reopened = new ActionReviewViewModel(session); reopened.RestoreDraft(restored);
        Assert.False(reopened.CanApproveCurrentAction); Assert.Equal(context, reopened.Display.DiscussionContext);
        var wrong = prepared with { ResourceRevision = context.Reference.SourceRevision + 1 };
        Assert.Null(ActionReviewViewModel.DescribeMessage(wrong, session.Account!.AccountId));
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ReceivedContextOpenUsesOnlyOriginalMessageIdAndLateSelectionCannotOpenAReader(bool aba)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var owner = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "discussion-open.json")));
        var context = DiscussionPreview(); var original = new MessageDto(Guid.NewGuid(), Guid.NewGuid(), session.CurrentProfile!.Id, "Retained message", "en", "available", DateTimeOffset.UtcNow)
        { Context = new(context.Reference, "available", context.Title, context.Language) };
        owner.Messages.Add(original); owner.ContextMessage = original; var opened = 0;
        owner.OpenDiscussionDocument = (_, _) => { opened++; return true; };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var released = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (request, _) => { Assert.Equal($"/api/v1/community/messages/{original.Id:D}/context", request.RequestUri!.AbsolutePath); started.SetResult(); return released.Task; };
        var actual = owner.OpenMessageContextCommand.ExecuteAsync(null); await started.Task;
        owner.ContextMessage = null; if (aba) owner.ContextMessage = original;
        released.SetResult(DiscussionJson(DiscussionDocument(context), PlatformJsonContext.Default.ContentDocumentDto)); await actual;
        Assert.Equal(0, opened); Assert.Same(original, Assert.Single(owner.Messages)); Assert.Equal("available", original.Status);
    }

    [AvaloniaFact]
    public async Task ActualDocumentEntryAndReaderUseExactSnapshotWithoutReplacingAnExistingDraft()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); var locale = new AppLocaleService(Path.Combine(_directory, "discussion-reader.json"));
        using var documents = new DocumentsViewModel(session, review, locale, new NoFiles(), new NoPlayback(), ["showcase"]);
        var context = DiscussionPreview(); var snapshot = DiscussionDocument(context); documents.Selected = snapshot;
        var chosen = 0; documents.OfferDiscussionContext = (actual, current) => { Assert.True(current()); Assert.Equal(context, actual); chosen++; return true; };
        gateway.Route = (request, _) => { Assert.Contains($"/discussion-contexts/{snapshot.Id:D}", request.RequestUri!.AbsolutePath); return Task.FromResult(DiscussionJson(context, PlatformJsonContext.Default.PublishedDiscussionContextDto)); };
        await documents.DiscussSelectedCommand.ExecuteAsync(null); Assert.Equal(1, chosen); Assert.Same(snapshot, documents.Selected);
        documents.NewDocument(); documents.Title = "Unfinished original draft"; Assert.True(documents.HasDraft);
        Assert.False(documents.TryOpenDiscussionDocument(snapshot, () => true)); Assert.Equal("Unfinished original draft", documents.Title);
    }

    [AvaloniaFact]
    public async Task NewFixedActionsAreDeclaredBeforeSourceAndHaveNoDynamicRowCommandDependency()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway()); using var review = new ActionReviewViewModel(session);
        var locale = new AppLocaleService(Path.Combine(_directory, "discussion-fixed.json"));
        using var community = new CommunityViewModel(session, review, locale);
        var view = new CommunityView(); var targets = view.PrepareOwnedCommandTargets();
        Assert.Null(view.DataContext); Assert.Contains(targets, target => target.Target.Name == "RemoveDiscussionContextAction" && ReferenceEquals(target.ReadCommand(community), community.RemoveDiscussionContextCommand));
        Assert.Contains(targets, target => target.Target.Name == "OpenMessageContextAction" && ReferenceEquals(target.ReadCommand(community), community.OpenMessageContextCommand));
        using var documents = new DocumentsViewModel(session, review, locale, new NoFiles(), new NoPlayback(), ["knowledge"]);
        var reader = new DocumentsView(); var readerTargets = reader.PrepareOwnedCommandTargets(); Assert.Null(reader.DataContext);
        Assert.Contains(readerTargets, target => target.Target.Name == "DiscussSelectedAction" && ReferenceEquals(target.ReadCommand(documents), documents.DiscussSelectedCommand));
        Assert.All(targets, target => Assert.Null(target.Target.Command));
        Assert.All(readerTargets, target => Assert.Null(target.Target.Command));
    }
}

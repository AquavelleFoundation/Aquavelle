// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Discovery;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Original commands and actual Display bindings with owned synthetic transport only. ALL19 CASES UNRUN.
public sealed partial class CloudSessionTests
{
    private static ListingDto ResourceListing(Guid actor) => new()
    {
        Id = Guid.NewGuid(), OwnerProfileId = actor, Revision = 7, Status = "draft", Title = "Saved listing 🌱",
        Description = ReadableBody, Product = new("Saved product", "Saved species", "Saved registration"),
        CountryCode = "IN", Region = "Saved region", Category = "plants", Price = 99999999999998.99m,
        Currency = "INR", Language = "en", Tags = ["Saved topic"], Availability = "limited", Eligibility = "approved"
    };
    private static PlaceDto ResourcePlace(Guid actor) => new()
    {
        Id = Guid.NewGuid(), HostProfileId = actor, Revision = 7, Status = "draft", Name = "Saved place 🌱",
        Description = ReadableBody, CountryCode = "IN", Region = "Saved region", ExperienceType = "nature-place",
        Latitude = 11.25, Longitude = 76.5, SensitiveCoordinates = true, WildlifePolicy = "Saved wildlife policy",
        NoZooOrCaptiveEntertainment = true, Accessibility = "Saved accessibility", VisitorGuidance = "Saved guidance",
        Language = "en", CurationStatus = "approved", CurationReason = "Saved curation reason",
        Evidence = [new(Guid.NewGuid(), "animal-welfare", "Saved evidence", "https://evidence.invalid/original", "CC-BY-4.0", DateTimeOffset.UnixEpoch, null)]
    };
    private static PreparedActionDto ResourcePreparation(CloudSessionViewModel session, string kind, Guid id, long revision) => new()
    {
        Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id,
        CapabilityId = kind switch { "listing" => "market.listing.publish", "place" => "haven.place.publish", _ => "community." + kind + ".publish" },
        ResourceId = id, ResourceRevision = revision, Summary = "Original exact preparation",
        Arguments = JsonSerializer.SerializeToElement(new Dictionary<string, object> { [kind + "Id"] = id, ["expectedRevision"] = revision }),
        PayloadSha256 = new('a', 64), ApprovalToken = "synthetic", ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(10)
    };
    private static string ResourceArea(string kind) => kind is "listing" or "place" ? "app-services" : "community";
    private sealed class SavedResourceCase(ConnectedFeatureViewModel feature, Func<Task> prepare, Guid id, long revision,
        Action mutateAliases, Action inputAba) : IDisposable
    {
        public ConnectedFeatureViewModel Feature { get; } = feature;
        public Func<Task> Prepare { get; } = prepare;
        public Guid Id { get; } = id;
        public long Revision { get; } = revision;
        public Action MutateAliases { get; } = mutateAliases;
        public Action InputAba { get; } = inputAba;
        public void Dispose() => Feature.Dispose();
    }
    private async Task<SavedResourceCase> ResourceCaller(string kind, CloudSessionViewModel session, ActionReviewViewModel review, Gateway gateway)
    {
        if (kind is "listing" or "place")
        {
            var editor = kind == "listing" ? MarketEditor(session, review) : HavenEditor(session, review);
            try
            {
                var listing = ResourceListing(session.CurrentProfile!.Id); var place = ResourcePlace(session.CurrentProfile.Id);
                if (kind == "listing") editor.Listing = listing; else editor.Place = place;
                editor.EditSelectedCommand.Execute(null); Assert.False(editor.HasDraft);
                return new(editor, () => editor.PreparePublicationCommand.ExecuteAsync(null), kind == "listing" ? listing.Id : place.Id, 7,
                    () => { if (kind == "listing") listing.Tags[0] = "Later aliased topic"; else place.Evidence[0] = place.Evidence[0] with { Description = "Later aliased evidence" }; },
                    () => { var before = editor.Name; editor.Name = "Later editor name"; editor.Name = before; });
            }
            catch { editor.Dispose(); throw; }
        }
        var grove = GroveEditor(session, review);
        try
        {
            GroveDestination(grove, session);
            if (kind == "group")
            {
                var group = grove.Group! with { OwnerProfileId = Guid.NewGuid(), Name = "Saved private group", Description = ReadableBody,
                    Visibility = "private", MembershipRole = "moderator", ChannelsNextCursor = "received-page-continuation" };
                grove.Group = group;
                return new(grove, () => grove.PrepareGroupCommand.ExecuteAsync(null), group.Id, group.Revision,
                    () => group.Channels[0] = group.Channels[0] with { Name = "Later aliased channel" },
                    () => { grove.Group = group with { Name = "Later group" }; grove.Group = group; });
            }
            var post = GrovePost(grove, session, ReadableBody.Trim()) with { Author = new("Saved credited author", true, null) };
            grove.PostBody = post.Body;
            gateway.Route = (_, _) => Task.FromResult(PresentationJson(post, PlatformJsonContext.Default.PostDto));
            var originalSave = grove.SavePostDraftCommand.ExecuteAsync(null); await originalSave;
            var work = Assert.Single(grove.CommunitySubmissions); Assert.Same(originalSave, work.ProducerTask);
            Assert.Equal(post.Body, work.Values.PostBody);
            return new(grove, () => grove.PreparePostCommand.ExecuteAsync(null), post.Id, post.Revision,
                () => grove.Group!.Channels[0] = grove.Group.Channels[0] with { Name = "Later parent channel, not inferred post data" },
                () => { var before = grove.PostBody; grove.PostBody = "Later post editor"; grove.PostBody = before; });
        }
        catch { grove.Dispose(); throw; }
    }
    private static string ResourceValue(IEnumerable<PublicationReviewField> fields, string key) => Assert.Single(fields, field => field.Key == key).Value;

    [AvaloniaTheory] [InlineData("listing")] [InlineData("place")] [InlineData("group")] [InlineData("post")]
    public async Task FourOriginalPublicationCommandsFreezeKnownSavedValuesBeforeBusyAndBindReadonlyProgressiveDetails(string kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var originalCase = await ResourceCaller(kind, session, review, gateway);
        var action = ResourcePreparation(session, kind, originalCase.Id, originalCase.Revision); var busy = false; var sends = 0;
        PropertyChangingEventHandler borrower = (_, args) =>
        { if (!busy && args.PropertyName == nameof(originalCase.Feature.IsBusy)) { busy = true; originalCase.MutateAliases(); } };
        originalCase.Feature.PropertyChanging += borrower;
        gateway.Route = async (request, ct) =>
        {
            sends++; Assert.StartsWith("/api/v1/" + ResourceArea(kind) + "/", request.RequestUri!.AbsolutePath);
            Assert.EndsWith("/prepare-publication", request.RequestUri.AbsolutePath);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal(originalCase.Revision, body.RootElement.GetProperty("expectedRevision").GetInt64());
            return PresentationJson(action, PlatformJsonContext.Default.PreparedActionDto);
        };
        Task? original = null; Exception? first = null;
        try
        {
            original = originalCase.Prepare(); await original;
            Assert.True(busy); Assert.Equal(1, sends); Assert.True(review.CanApproveCurrentAction);
            var snapshot = Assert.IsType<SavedResourceDisplay>(review.Display.Resource);
            Assert.Equal(kind, snapshot.Kind); Assert.Equal(originalCase.Id, snapshot.ResourceId); Assert.Equal(originalCase.Revision, snapshot.Revision);
            Assert.Equal(kind == "post" ? ReadableBody.Trim() : ReadableBody, snapshot.Body); Assert.Equal(session.CurrentProfile!.Id, review.Display.FromProfileId);
            if (kind == "listing")
            { Assert.Equal("99999999999998.99", ResourceValue(snapshot.PrimaryFields, "ui.review.resource.price")); Assert.Equal("Saved topic", ResourceValue(snapshot.Fields, "ui.tags")); Assert.Equal("Saved product", ResourceValue(snapshot.Fields, "ui.product.name")); }
            if (kind == "place")
            { Assert.Equal("Saved evidence", Assert.Single(snapshot.Items).Body); Assert.Equal("11.25", ResourceValue(snapshot.Fields, "ui.latitude.decimal.degrees")); Assert.Contains(snapshot.PrimaryFields, field => field.Key == "ui.review.resource.coordinates.private"); }
            if (kind == "group")
            { Assert.NotEqual(session.CurrentProfile.Id, snapshot.OwnerProfileId); Assert.Equal("private", ResourceValue(snapshot.PrimaryFields, "ui.group.visibility")); Assert.Equal("channel", Assert.Single(snapshot.Items).Title); Assert.True(snapshot.HasMoreChannels); }
            if (kind == "post")
            { Assert.Equal("Saved credited author", ResourceValue(snapshot.Fields, "ui.review.resource.author")); Assert.Empty(snapshot.Items); }
            Assert.Throws<NotSupportedException>(() => ((IList<PublicationReviewField>)snapshot.Fields).Clear());
            ReadableWindow(review, (view, window) =>
            {
                Assert.Same(snapshot, ReadableControl<ContentControl>(view, "SavedResourceContent").Content);
                Assert.Equal(kind == "post" ? ReadableBody.Trim() : ReadableBody, ReadableControl<SelectableTextBlock>(view, "SavedResourceBody").Text);
                Assert.True(ReadableControl<SelectableTextBlock>(view, "SavedResourceBody").IsEffectivelyVisible);
                var technical = ReadableControl<Expander>(view, "OptionalTechnicalDetails"); Assert.False(technical.IsExpanded);
                Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(), control => control.IsEffectivelyVisible
                    && (control.Text == snapshot.ResourceId.ToString() || control.Text == review.Display.FromProfileId.ToString()));
                var bodyScroll = ReadableControl<SelectableTextBlock>(view, "SavedResourceBody").GetVisualAncestors().OfType<ScrollViewer>().First();
                Assert.Equal(300d, bodyScroll.MaxHeight);
                Assert.False(ReadableControl<TextBox>(view, "RequiredRawArguments").IsEffectivelyVisible);
                var savedDetails = ReadableControl<Expander>(view, "SavedResourceDetails"); Assert.False(savedDetails.IsExpanded);
                savedDetails.IsExpanded = true; technical.IsExpanded = true; ReadableSettle(window);
                var actorId = ReadableControl<TextBlock>(view, "SavedResourceActorId");
                var resourceId = ReadableControl<TextBlock>(view, "SavedResourceId");
                Assert.Equal(review.Display.FromProfileId.ToString(), actorId.Text); Assert.True(actorId.IsEffectivelyVisible);
                Assert.Equal(snapshot.ResourceId.ToString(), resourceId.Text); Assert.True(resourceId.IsEffectivelyVisible);
                Assert.Contains(technical, actorId.GetVisualAncestors()); Assert.Contains(technical, resourceId.GetVisualAncestors());
                var raw = ReadableControl<TextBox>(view, "OptionalRawArguments"); Assert.True(raw.IsReadOnly); Assert.Equal(action.Arguments.GetRawText(), raw.Text);
            });
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => originalCase.Feature.PropertyChanging -= borrower); }
    }

    [AvaloniaTheory] [InlineData("missing")] [InlineData("service")] [InlineData("capability")] [InlineData("resource")]
    [InlineData("revision")] [InlineData("extra")] [InlineData("type")] [InlineData("duplicate")]
    public async Task OptionalResourceProjectionRequiresExactClosedReturnedSchemaAndNeverChangesRawApproval(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var row = ResourceListing(session.CurrentProfile!.Id);
        var saved = boundary == "missing" ? null : SavedResourceDisplay.CaptureListing(row, row.Id, row.Revision, session.CurrentProfile.Id);
        var action = ResourcePreparation(session, "listing", row.Id, row.Revision); var area = "app-services";
        if (boundary == "service") area = "community";
        if (boundary == "capability") action = action with { CapabilityId = "other.resource.publish" };
        if (boundary == "resource") action = action with { ResourceId = Guid.NewGuid() };
        if (boundary == "revision") action = action with { ResourceRevision = row.Revision + 1 };
        if (boundary == "extra") action = ReadableArguments(action, "{\"listingId\":\"" + row.Id + "\",\"expectedRevision\":7,\"audience\":\"public\"}");
        if (boundary == "type") action = ReadableArguments(action, "{\"listingId\":\"" + row.Id + "\",\"expectedRevision\":\"7\"}");
        if (boundary == "duplicate") action = ReadableArguments(action, "{\"listingId\":\"" + row.Id + "\",\"listingId\":\"" + row.Id + "\",\"expectedRevision\":7}");
        Assert.NotNull(review.PresentOwned(area, action, presentationCurrent: () => true, savedResource: saved));
        Assert.Null(review.Display.Resource); Assert.True(review.Display.ShowRawArguments); Assert.Equal(action.Arguments.GetRawText(), review.Arguments);
        Assert.True(review.CanApproveCurrentAction);
        ReadableWindow(review, (view, _) =>
        { Assert.True(ReadableControl<TextBox>(view, "RequiredRawArguments").IsEffectivelyVisible); Assert.False(ReadableControl<ContentControl>(view, "SavedResourceContent").IsEffectivelyVisible); });
    }

    [AvaloniaTheory] [InlineData("input-aba")] [InlineData("actor-aba")] [InlineData("group-aba")] [InlineData("stop")]
    public async Task OriginalPendingResourcePreparationCannotPublishAcrossLaterInputActorOrStoppedOwner(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var kind = boundary == "input-aba" ? "listing" : boundary == "actor-aba" ? "place" : boundary == "group-aba" ? "group" : "post";
        using var originalCase = await ResourceCaller(kind, session, review, gateway);
        var action = ResourcePreparation(session, kind, originalCase.Id, originalCase.Revision);
        using var reply = PresentationJson(action, PlatformJsonContext.Default.PreparedActionDto); var entered = PresentationSignal(); var response = MarketResponse();
        gateway.Route = (_, _) => { entered.TrySetResult(); return response.Task; }; Task? original = null; Task? stopped = null; Exception? first = null;
        var stopFailures = new PresentationCleanup();
        try
        {
            original = originalCase.Prepare(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (boundary == "actor-aba") { var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor; }
            else if (boundary == "stop") stopped = originalCase.Feature.BeginStop(stopFailures);
            else originalCase.InputAba();
            response.TrySetResult(reply); await original;
            Assert.False(review.IsOpen); Assert.Null(review.Display.Resource);
        }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetResult(reply);
            var failures = new PresentationCleanup(first);
            if (original is not null) try { await original; } catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            if (stopped is not null) try { await stopped; } catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            failures.Attempt(stopFailures.ThrowIfFailed); failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task UnknownResourceReviewRetainsOriginalSnapshotButRestoreUnequalAliasesAndClearCannotKeepPrivateProjection()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var row = ResourcePlace(session.CurrentProfile!.Id);
        var action = ResourcePreparation(session, "place", row.Id, row.Revision); var saved = SavedResourceDisplay.CapturePlace(row, row.Id, row.Revision, session.CurrentProfile.Id);
        Assert.NotNull(review.PresentOwned("app-services", action, presentationCurrent: () => true, savedResource: saved));
        var display = review.Display; review.PersistBeforeEffectAsync = _ => Task.CompletedTask; var sends = 0;
        gateway.Route = (_, _) => { sends++; throw new HttpRequestException("Original uncertain transport"); };
        var original = review.ApproveCommand.ExecuteAsync(null); await original;
        Assert.Same(original, review.LastApprovalOperation!.ActualFullTask); Assert.Equal(1, sends); Assert.Same(saved, review.Display.Resource);
        review.CloseCommand.Execute(null); Assert.True(review.IsOpen); Assert.Same(display, review.Display);
        var journal = review.CaptureDraft(); Assert.DoesNotContain("Saved evidence", journal.ToJsonString()); Assert.DoesNotContain(ReadableBody, journal.ToJsonString());
        using var restored = new ActionReviewViewModel(session); restored.RestoreDraft(journal);
        Assert.Null(restored.Display.Resource); Assert.True(restored.Display.ShowRawArguments); Assert.False(restored.CanApproveCurrentAction);
        review.Summary = review.Summary; Assert.Same(display, review.Display);
        ReadableWindow(review, (view, window) =>
        {
            review.Summary += " public display edit"; ReadableSettle(window); Assert.Null(review.Display.Resource);
            Assert.False(ReadableControl<ContentControl>(view, "SavedResourceContent").IsEffectivelyVisible);
            review.ClearPrivateContext(); ReadableSettle(window); Assert.Null(review.Display.Resource);
            Assert.Same(review.Display, view.FindControl<ContentControl>("PreparedReviewDisplay")!.Content);
            Assert.All(view.GetVisualDescendants().OfType<SelectableTextBlock>(), value => Assert.DoesNotContain("Saved evidence", value.Text ?? ""));
        });
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task FirstDisplayHandoverRetiresResourceSubtreeBeforeNestedReviewOrPrivateClear(bool clear)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var row = ResourceListing(session.CurrentProfile!.Id);
        var action = ResourcePreparation(session, "listing", row.Id, row.Revision); var nextRow = row with { Id = Guid.NewGuid(), Description = "Newer saved body" };
        var next = ResourcePreparation(session, "listing", nextRow.Id, nextRow.Revision); var changed = false;
        PropertyChangedEventHandler borrower = (_, args) =>
        {
            if (changed || args.PropertyName != nameof(review.Display)) return; changed = true;
            if (clear) review.ClearPrivateContext();
            else review.PresentOwned("app-services", next, presentationCurrent: () => true,
                savedResource: SavedResourceDisplay.CaptureListing(nextRow, nextRow.Id, nextRow.Revision, session.CurrentProfile.Id));
        };
        ReadableWindow(review, (view, window) =>
        {
            review.PropertyChanged += borrower;
            try
            {
                Assert.Null(review.PresentOwned("app-services", action, presentationCurrent: () => true,
                    savedResource: SavedResourceDisplay.CaptureListing(row, row.Id, row.Revision, session.CurrentProfile.Id)));
                ReadableSettle(window); Assert.True(changed); Assert.Same(review.Display, view.FindControl<ContentControl>("PreparedReviewDisplay")!.Content);
                if (clear) { Assert.Null(review.Display.Resource); Assert.False(review.IsOpen); }
                else { Assert.Equal(nextRow.Id, review.Display.Resource!.ResourceId); Assert.Equal("Newer saved body", ReadableControl<SelectableTextBlock>(view, "SavedResourceBody").Text); }
                Assert.All(view.GetVisualDescendants().OfType<SelectableTextBlock>(), value => Assert.NotEqual(ReadableBody, value.Text));
            }
            finally { review.PropertyChanged -= borrower; }
        });
    }
}

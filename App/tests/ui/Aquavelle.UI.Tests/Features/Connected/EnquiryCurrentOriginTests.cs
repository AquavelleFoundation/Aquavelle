// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Collections.Specialized;
using System.Net;
using Aquavelle.Platform.Client;
using Aquavelle.UI.Localization;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Discovery;
using Avalonia.Headless.XUnit;

namespace Aquavelle.UI.Tests.Features.Connected;

// Existing Gateway and actual original loader/commands; all new cases UNRUN/uncompiled.
// Synthetic pages/data supply no real Server permission, historical revision or delivery result.
public sealed partial class CloudSessionTests
{
    [AvaloniaTheory]
    [InlineData(true, false)] [InlineData(true, true)] [InlineData(false, false)] [InlineData(false, true)]
    public async Task EnquiryOriginOpensCurrentResourceForTheExactAcceptedSenderOrRecipientRow(bool market, bool ownerIsSender)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        var target = await R1141AcceptEnquiry(editor, session, http, ownerIsSender); var owner = ownerIsSender ? target.Sender : target.Recipient; var calls = 0;
        var raw = editor.CaptureDraft().ToJsonString(); var listing = editor.Listing; var place = editor.Place;
        http.Route = (request, _) => { calls++; Assert.Equal(R1141Path(market, target.Resource), request.RequestUri!.AbsolutePath); Assert.Equal(HttpMethod.Get, request.Method); return Task.FromResult(R1141Reply(market, target.Resource, owner)); };
        await editor.OpenEnquiryOriginCommand.ExecuteAsync(null);
        var shown = Assert.IsType<DiscoveryViewModel.EnquiryOriginDisplay>(editor.CurrentEnquiryOrigin);
        Assert.Equal(target.Resource, shown.ResourceId); Assert.Equal(owner, shown.OwnerProfileId); Assert.Equal(7, shown.CurrentRevision);
        Assert.Equal("Current received name", shown.Name); Assert.True(editor.HasEnquiryOrigin); Assert.Equal(1, calls);
        Assert.Same(listing, editor.Listing); Assert.Same(place, editor.Place); Assert.Equal(raw, editor.CaptureDraft().ToJsonString()); Assert.False(review.IsOpen);
    }

    [AvaloniaTheory] [InlineData(true)] [InlineData(false)]
    public async Task EnquiryOriginRejectsAnOutOfCollectionSameIdentitySelectionBeforeAnyGet(bool market)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        await R1141AcceptEnquiry(editor, session, http, false);
        if (market) editor.Enquiry = editor.Enquiry! with { Body = "Unaccepted replacement" }; else editor.PlaceEnquiry = editor.PlaceEnquiry! with { Body = "Unaccepted replacement" };
        var calls = 0; http.Route = (_, _) => { calls++; throw new IOException("No source request is permitted"); };
        await editor.OpenEnquiryOriginCommand.ExecuteAsync(null); Assert.Equal(0, calls); Assert.Null(editor.CurrentEnquiryOrigin);
    }

    [AvaloniaTheory]
    [InlineData(true, "id")] [InlineData(false, "id")] [InlineData(true, "owner")] [InlineData(false, "owner")]
    [InlineData(true, "empty-owner")] [InlineData(false, "empty-owner")] [InlineData(true, "revision")] [InlineData(false, "revision")]
    [InlineData(true, "name")] [InlineData(false, "name")] [InlineData(true, "description")] [InlineData(false, "description")]
    public async Task EnquiryOriginRejectsWrongIdentityParticipantVersionOrMalformedPresentation(bool market, string fault)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        var t = await R1141AcceptEnquiry(editor, session, http, false); var raw = editor.CaptureDraft().ToJsonString();
        http.Route = (_, _) => Task.FromResult(R1141Reply(market, fault == "id" ? Guid.NewGuid() : t.Resource,
            fault == "owner" ? Guid.NewGuid() : fault == "empty-owner" ? Guid.Empty : t.Recipient,
            revision: fault == "revision" ? 0 : 7, name: fault == "name" ? null : "Current received name", description: fault == "description" ? null : "Current received details"));
        await editor.OpenEnquiryOriginCommand.ExecuteAsync(null);
        Assert.Null(editor.CurrentEnquiryOrigin); Assert.False(editor.HasEnquiryOrigin); Assert.Equal(raw, editor.CaptureDraft().ToJsonString());
    }

    [AvaloniaTheory] [InlineData(true)] [InlineData(false)]
    public async Task EnquiryOriginPendingRealGetCannotPublishAfterSelectionA_B_A(bool market)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        var t = await R1141AcceptEnquiry(editor, session, http, false); var started = PresentationSignal(); var response = MarketResponse();
        http.Route = (_, _) => { started.TrySetResult(); return response.Task; }; var original = editor.OpenEnquiryOriginCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (market) { var a = editor.Enquiry; editor.Enquiry = null; editor.Enquiry = a; }
            else { var a = editor.PlaceEnquiry; editor.PlaceEnquiry = null; editor.PlaceEnquiry = a; }
            editor.Status = "Newer selection feedback"; Assert.False(original.IsCompleted);
        }
        finally { response.TrySetResult(R1141Reply(market, t.Resource, t.Recipient)); await original; }
        Assert.Null(editor.CurrentEnquiryOrigin); Assert.Equal("Newer selection feedback", editor.Status);
    }

    [AvaloniaTheory] [InlineData(true)] [InlineData(false)]
    public async Task EnquiryOriginPendingRealGetCannotPublishAfterActualCollectionRemovalAndReaddition(bool market)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        var t = await R1141AcceptEnquiry(editor, session, http, false); var started = PresentationSignal(); var response = MarketResponse();
        http.Route = (_, _) => { started.TrySetResult(); return response.Task; }; var original = editor.OpenEnquiryOriginCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (market) { var a = editor.Enquiry!; editor.Enquiries.Remove(a); editor.Enquiries.Add(a); }
            else { var a = editor.PlaceEnquiry!; editor.PlaceEnquiries.Remove(a); editor.PlaceEnquiries.Add(a); }
            editor.Status = "Newer collection feedback"; Assert.False(original.IsCompleted);
        }
        finally { response.TrySetResult(R1141Reply(market, t.Resource, t.Recipient)); await original; }
        Assert.Null(editor.CurrentEnquiryOrigin); Assert.Equal("Newer collection feedback", editor.Status);
    }

    [AvaloniaTheory] [InlineData(true)] [InlineData(false)]
    public async Task EnquiryOriginPendingRealGetRemainsJoinedAfterExplicitClose(bool market)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        var t = await R1141AcceptEnquiry(editor, session, http, false); var started = PresentationSignal(); var response = MarketResponse();
        http.Route = (_, _) => { started.TrySetResult(); return response.Task; }; var original = editor.OpenEnquiryOriginCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            editor.CloseEnquiryOriginCommand.Execute(null); editor.Status = "Closed current details"; Assert.False(original.IsCompleted);
        }
        finally { response.TrySetResult(R1141Reply(market, t.Resource, t.Recipient)); await original; }
        Assert.Null(editor.CurrentEnquiryOrigin); Assert.Equal("Closed current details", editor.Status);
    }

    [AvaloniaTheory] [InlineData(true)] [InlineData(false)]
    public async Task EnquiryOriginActualActorA_B_AAndPrivateClearKeepTheReturnedOldResourceUnpublished(bool market)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        var t = await R1141AcceptEnquiry(editor, session, http, false); var started = PresentationSignal(); var response = MarketResponse();
        http.Route = (_, _) => { started.TrySetResult(); return response.Task; }; var original = editor.OpenEnquiryOriginCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var account = session.Account!; session.Account = account with { AccountId = Guid.NewGuid() }; session.Account = account;
            editor.ClearPrivateContext(); Assert.Null(editor.CurrentEnquiryOrigin);
        }
        finally { response.TrySetResult(R1141Reply(market, t.Resource, t.Recipient)); await original; }
        Assert.Null(editor.CurrentEnquiryOrigin); Assert.False(editor.HasEnquiryOrigin);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task EnquiryOriginActualPublicationObserverCloseAndThrowPreservesSafeSourceAndNewerFeedback(bool changed)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = MarketEditor(session, review);
        var t = await R1141AcceptEnquiry(editor, session, http, false); http.Route = (_, _) => Task.FromResult(R1141Reply(true, t.Resource, t.Recipient));
        var original = new IOException("Actual origin observer failed"); var fired = false;
        void Observe(string? name)
        {
            if (fired || name != nameof(editor.CurrentEnquiryOrigin)) return;
            // Opening first notifies a safe empty cell. Only fault an actual incoming display.
            if (changed && !editor.HasEnquiryOrigin) return;
            if (!changed && editor.HasEnquiryOrigin) return;
            fired = true; editor.CloseEnquiryOriginCommand.Execute(null); editor.Status = "Newer observer feedback"; throw original;
        }
        PropertyChangingEventHandler changing = (_, args) => Observe(args.PropertyName); PropertyChangedEventHandler didChange = (_, args) => Observe(args.PropertyName);
        if (changed) editor.PropertyChanged += didChange; else editor.PropertyChanging += changing;
        Exception? outcome;
        try { outcome = await Record.ExceptionAsync(() => editor.OpenEnquiryOriginCommand.ExecuteAsync(null)); }
        finally { if (changed) editor.PropertyChanged -= didChange; else editor.PropertyChanging -= changing; }
        Assert.True(fired); Assert.Null(editor.CurrentEnquiryOrigin); Assert.Same(original, outcome); Assert.Equal("Newer observer feedback", editor.Status);
    }

    [AvaloniaFact]
    public async Task EnquiryOriginRepeatedReadsPreserveTheActualMarketProofQueryRawDraftAndScope16Custody()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = MarketEditor(session, review); PrepareMarketEligibilityEditor(editor, session);
        http.Route = (_, _) => Task.FromResult(PresentationJson(MarketEligibilityResult(editor.Listing!), PlatformJsonContext.Default.ListingEligibilityDto));
        await editor.LoadEligibilityCommand.ExecuteAsync(null); var query = Assert.Single(editor.MarketEligibilityReads); var eligibility = editor.Eligibility;
        var t = await R1141AcceptEnquiry(editor, session, http, false); editor.EnquiryBody = "Unsent enquiry"; editor.ReplyBody = "Unsent reply"; editor.Name += " dirty";
        var raw = editor.CaptureDraft().ToJsonString(); var charged = editor.MarketRetentionScope.ChargedCustodyFrames; var listing = editor.Listing; var proof = Assert.Single(editor.ListingProof);
        http.Route = (_, _) => Task.FromResult(R1141Reply(true, t.Resource, t.Recipient));
        for (var i = 0; i < 32; i++) await editor.OpenEnquiryOriginCommand.ExecuteAsync(null);
        Assert.Same(eligibility, editor.Eligibility); Assert.Same(listing, editor.Listing); Assert.Same(proof, Assert.Single(editor.ListingProof));
        Assert.Same(query, Assert.Single(editor.MarketEligibilityReads)); Assert.False(query.Action.IsExplicitlyRetired);
        Assert.Equal(charged, editor.MarketRetentionScope.ChargedCustodyFrames); Assert.Equal(raw, editor.CaptureDraft().ToJsonString()); Assert.False(review.IsOpen);
        editor.CloseEnquiryOriginCommand.Execute(null); Assert.Null(editor.CurrentEnquiryOrigin); Assert.Equal(raw, editor.CaptureDraft().ToJsonString());
    }

    [AvaloniaTheory]
    [InlineData(true, 404)] [InlineData(false, 404)] [InlineData(true, 503)] [InlineData(false, 503)]
    public async Task EnquiryOriginUnavailableCurrentResourceDoesNotDiscardTheEnquiryOrReply(bool market, int status)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        await R1141AcceptEnquiry(editor, session, http, false); editor.ReplyBody = "Keep this unsent reply"; var raw = editor.CaptureDraft().ToJsonString(); var selected = editor.Enquiry; var selectedPlace = editor.PlaceEnquiry;
        http.Route = (_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/problem+json") });
        await editor.OpenEnquiryOriginCommand.ExecuteAsync(null);
        Assert.Null(editor.CurrentEnquiryOrigin); Assert.Same(selected, editor.Enquiry); Assert.Same(selectedPlace, editor.PlaceEnquiry); Assert.Equal(raw, editor.CaptureDraft().ToJsonString());
    }

    [AvaloniaTheory] [InlineData(true)] [InlineData(false)]
    public async Task EnquiryOriginUnrelatedActualCollectionAppendKeepsTheExactSelectedRowAndCard(bool market)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        var t = await R1141AcceptEnquiry(editor, session, http, false); http.Route = (_, _) => Task.FromResult(R1141Reply(market, t.Resource, t.Recipient));
        await editor.OpenEnquiryOriginCommand.ExecuteAsync(null); var original = editor.CurrentEnquiryOrigin; Assert.NotNull(original);
        // Actual ObservableCollection Add, not a claim that MoreEnquiries' clear/re-add is uninterrupted membership.
        if (market) editor.Enquiries.Add(editor.Enquiry! with { Id = Guid.NewGuid(), Body = "Unrelated appended row" });
        else editor.PlaceEnquiries.Add(editor.PlaceEnquiry! with { Id = Guid.NewGuid(), Body = "Unrelated appended row" });
        Assert.Same(original, editor.CurrentEnquiryOrigin); Assert.True(editor.HasEnquiryOrigin);
        editor.CloseEnquiryOriginCommand.Execute(null); Assert.Null(editor.CurrentEnquiryOrigin);
    }

    [AvaloniaTheory] [InlineData(true)] [InlineData(false)]
    public async Task EnquiryOriginOlderCollectionCallbackCannotRetireANewerActualSelectedRowPublication(bool market)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        var t = await R1141AcceptEnquiry(editor, session, http, false, extraRow: true); var fired = false; Task? nested = null;
        http.Route = (request, _) => Task.FromResult(R1141Reply(market, Guid.Parse(request.RequestUri!.Segments[^1]), t.Recipient));
        NotifyCollectionChangedEventHandler earlier = (_, args) =>
        {
            if (fired || args.Action != NotifyCollectionChangedAction.Add) return; fired = true;
            if (market) editor.Enquiry = editor.Enquiries[1]; else editor.PlaceEnquiry = editor.PlaceEnquiries[1];
            nested = editor.OpenEnquiryOriginCommand.ExecuteAsync(null);
        };
        var rows = (INotifyCollectionChanged)(market ? (object)editor.Enquiries : editor.PlaceEnquiries);
        rows.CollectionChanged += earlier; // Real earlier source subscriber precedes the origin’s original subscription.
        try
        {
            await editor.OpenEnquiryOriginCommand.ExecuteAsync(null);
            if (market) editor.Enquiries.Add(editor.Enquiry! with { Id = Guid.NewGuid() });
            else editor.PlaceEnquiries.Add(editor.PlaceEnquiry! with { Id = Guid.NewGuid() });
            Assert.True(fired); Assert.NotNull(nested); await nested!;
            var expected = market ? editor.Enquiry!.ListingId : editor.PlaceEnquiry!.PlaceId;
            Assert.Equal(expected, editor.CurrentEnquiryOrigin!.ResourceId); Assert.True(editor.HasEnquiryOrigin);
        }
        finally { rows.CollectionChanged -= earlier; }
    }

    [AvaloniaTheory] [InlineData(true)] [InlineData(false)]
    public async Task EnquiryOriginClearNotificationCannotOverwriteTheNewerRawEditorCreatedByItsObserver(bool market)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        var t = await R1141AcceptEnquiry(editor, session, http, false); http.Route = (_, _) => Task.FromResult(R1141Reply(market, t.Resource, t.Recipient));
        await editor.OpenEnquiryOriginCommand.ExecuteAsync(null); Assert.True(editor.HasEnquiryOrigin); var fired = false;
        PropertyChangedEventHandler observer = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(editor.CurrentEnquiryOrigin) || editor.HasEnquiryOrigin) return; fired = true;
            editor.NewDraft(); editor.Name = "Newer raw editor from actual clear observer";
        };
        editor.PropertyChanged += observer;
        try { editor.ClearPrivateContext(); }
        finally { editor.PropertyChanged -= observer; }
        Assert.True(fired); Assert.True(editor.IsEditing); Assert.Equal("Newer raw editor from actual clear observer", editor.Name);
        Assert.Null(editor.CurrentEnquiryOrigin); Assert.False(editor.HasEnquiryOrigin);
    }

    [AvaloniaTheory]
    [InlineData(true, false, "draft", "pending-review", true, false)]
    [InlineData(true, false, "withdrawn", "approved", true, false)]
    [InlineData(true, false, "published", "review-required", true, false)]
    [InlineData(false, false, "draft", "approved", true, false)]
    [InlineData(false, false, "published", "pending-review", true, false)]
    [InlineData(false, false, "published", "approved", false, false)]
    [InlineData(true, true, "draft", "pending-review", true, true)]
    [InlineData(true, true, "withdrawn", "review-required", true, true)]
    [InlineData(false, true, "draft", "pending-review", false, true)]
    [InlineData(false, true, "withdrawn", "restricted", false, true)]
    public async Task EnquiryOriginMatchesOnlyTheVisibleOwnerVersusNonownerCurrentGetContract(bool market, bool own, string status, string approval, bool noZoo, bool accepted)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        var t = await R1141AcceptEnquiry(editor, session, http, false); var owner = own ? session.CurrentProfile!.Id : t.Recipient;
        var raw = editor.CaptureDraft().ToJsonString();
        http.Route = (_, _) => Task.FromResult(R1141Reply(market, t.Resource, owner, status: status, approval: approval, noZoo: noZoo));
        await editor.OpenEnquiryOriginCommand.ExecuteAsync(null);
        Assert.Equal(accepted, editor.HasEnquiryOrigin); Assert.Equal(raw, editor.CaptureDraft().ToJsonString());
        if (accepted) Assert.Equal(owner, editor.CurrentEnquiryOrigin!.OwnerProfileId);
        else Assert.Equal(AppText.Get("ui.enquiry.origin.unavailable"), editor.Status);
        Assert.False(review.IsOpen); // No fresh reply/block/policy authorization is supplied by this current read.
    }

    [AvaloniaTheory]
    [InlineData(true, 403, false)] [InlineData(false, 403, false)] [InlineData(true, 403, true)] [InlineData(false, 403, true)]
    [InlineData(true, 404, false)] [InlineData(false, 404, false)] [InlineData(true, 404, true)] [InlineData(false, 404, true)]
    [InlineData(true, 503, false)] [InlineData(false, 503, false)] [InlineData(true, 503, true)] [InlineData(false, 503, true)]
    public async Task EnquiryOriginActualProblemTitleOrDetailStaysOutOfStatusWhileTheOriginalApiErrorIsRetained(bool market, int status, bool detail)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        await R1141AcceptEnquiry(editor, session, http, false); editor.ReplyBody = "Keep unsent reply"; var raw = editor.CaptureDraft().ToJsonString();
        http.Route = (_, _) => Task.FromResult(R1141PrivateProblem(status, detail));
        var original = editor.OpenEnquiryOriginCommand.ExecuteAsync(null); await original;
        Assert.True(original.IsCompletedSuccessfully); // Existing API-refusal policy is status-only, not a newly faulted outer Task.
        Assert.Null(editor.CurrentEnquiryOrigin); Assert.Equal(AppText.Get("ui.enquiry.origin.unavailable"), editor.Status);
        Assert.DoesNotContain("PRIVATE", editor.Status, StringComparison.Ordinal); Assert.Equal(raw, editor.CaptureDraft().ToJsonString());
        var actual = Assert.IsType<PlatformApiException>(editor.EnquiryOriginApiFailure); Assert.Same(actual, editor.EnquiryOriginFailure);
        Assert.Equal((HttpStatusCode)status, actual.StatusCode); Assert.Equal("PRIVATE RESOURCE TITLE", actual.Problem.Title);
        Assert.Equal(detail ? "PRIVATE RESOURCE DETAILS" : null, actual.Problem.Detail);
    }

    [AvaloniaTheory] [InlineData(true)] [InlineData(false)]
    public async Task EnquiryOriginLateActualApiRefusalAfterCloseCannotReplaceNewerFeedback(bool market)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        await R1141AcceptEnquiry(editor, session, http, false); var started = PresentationSignal(); var response = MarketResponse();
        http.Route = (_, _) => { started.TrySetResult(); return response.Task; }; var original = editor.OpenEnquiryOriginCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            editor.CloseEnquiryOriginCommand.Execute(null); editor.Status = "Newer closed feedback"; Assert.False(original.IsCompleted);
        }
        finally { response.TrySetResult(R1141PrivateProblem(403, true)); await original; }
        Assert.Null(editor.CurrentEnquiryOrigin); Assert.Equal("Newer closed feedback", editor.Status);
        Assert.Equal("PRIVATE RESOURCE DETAILS", Assert.IsType<PlatformApiException>(editor.EnquiryOriginApiFailure).Problem.Detail);
    }

    [AvaloniaTheory]
    [InlineData(true, "ta")] [InlineData(false, "ta")] [InlineData(true, "ar")] [InlineData(false, "ar")]
    [InlineData(true, "zh-hans")] [InlineData(false, "zh-hans")] [InlineData(true, "x-aquavell")] [InlineData(false, "x-aquavell")]
    public async Task EnquiryOriginCopiesTheReturnedSourceLanguageWithoutChangingTheRawWorkspace(bool market, string language)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        var t = await R1141AcceptEnquiry(editor, session, http, false); var raw = editor.CaptureDraft().ToJsonString(); var profile = session.CurrentProfile;
        http.Route = (_, _) => Task.FromResult(R1141Reply(market, t.Resource, t.Recipient, language: language));
        await editor.OpenEnquiryOriginCommand.ExecuteAsync(null);
        Assert.Equal(language, editor.CurrentEnquiryOrigin!.Language); Assert.Equal(raw, editor.CaptureDraft().ToJsonString()); Assert.Same(profile, session.CurrentProfile);
    }

    [AvaloniaTheory]
    [InlineData(true, "empty-name")] [InlineData(false, "empty-name")] [InlineData(true, "blank-description")] [InlineData(false, "blank-description")]
    [InlineData(true, "nul-name")] [InlineData(false, "nul-name")] [InlineData(true, "nul-description")] [InlineData(false, "nul-description")]
    [InlineData(true, "name-graphemes")] [InlineData(false, "name-graphemes")] [InlineData(true, "description-graphemes")] [InlineData(false, "description-graphemes")]
    [InlineData(true, "name-bytes")] [InlineData(false, "name-bytes")] [InlineData(true, "description-bytes")] [InlineData(false, "description-bytes")]
    [InlineData(true, "untrimmed-name")] [InlineData(false, "untrimmed-name")] [InlineData(true, "unnormalized-description")] [InlineData(false, "unnormalized-description")]
    [InlineData(true, "language-invalid")] [InlineData(false, "language-invalid")] [InlineData(true, "language-case")] [InlineData(false, "language-case")]
    [InlineData(true, "language-empty")] [InlineData(false, "language-empty")] [InlineData(true, "language-nul")] [InlineData(false, "language-nul")]
    public async Task EnquiryOriginRejectsMalformedDisplayedUnicodeOrLanguageWithoutRewritingTheReceivedData(bool market, string fault)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        var t = await R1141AcceptEnquiry(editor, session, http, false); var raw = editor.CaptureDraft().ToJsonString();
        var name = fault switch { "empty-name" => "", "nul-name" => "private\0name", "name-graphemes" => new string('a', 201), "name-bytes" => "a" + new string('\u0338', 400), "untrimmed-name" => " Leading name", _ => "Current received name" };
        var description = fault switch { "blank-description" => "   ", "nul-description" => "private\0description", "description-graphemes" => new string('a', 10001), "description-bytes" => "a" + new string('\u0338', 20000), "unnormalized-description" => "e\u0301", _ => "Current received details" };
        var language = fault switch { "language-invalid" => "not a tag", "language-case" => "en-US", "language-empty" => "", "language-nul" => "en\0", _ => "und" };
        http.Route = (_, _) => Task.FromResult(R1141Reply(market, t.Resource, t.Recipient, name: name, description: description, language: language));
        await editor.OpenEnquiryOriginCommand.ExecuteAsync(null);
        Assert.Null(editor.CurrentEnquiryOrigin); Assert.Equal(AppText.Get("ui.enquiry.origin.unavailable"), editor.Status); Assert.Equal(raw, editor.CaptureDraft().ToJsonString());
    }

    [AvaloniaTheory] [InlineData(true)] [InlineData(false)]
    public async Task EnquiryOriginAcceptsTheExactCanonicalGraphemeAndUtf8DisplayBoundaries(bool market)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        var t = await R1141AcceptEnquiry(editor, session, http, false); var name = string.Concat(Enumerable.Repeat("🌿", 200)); var description = string.Concat(Enumerable.Repeat("🌿", 10000));
        http.Route = (_, _) => Task.FromResult(R1141Reply(market, t.Resource, t.Recipient, name: name, description: description));
        await editor.OpenEnquiryOriginCommand.ExecuteAsync(null);
        Assert.Equal(name, editor.CurrentEnquiryOrigin!.Name); Assert.Equal(description, editor.CurrentEnquiryOrigin.Description);
    }

    private static HttpResponseMessage R1141PrivateProblem(int status, bool detail) => new((HttpStatusCode)status)
    {
        Content = new StringContent("{\"title\":\"PRIVATE RESOURCE TITLE\",\"status\":" + status.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + (detail ? ",\"detail\":\"PRIVATE RESOURCE DETAILS\"}" : "}"), System.Text.Encoding.UTF8, "application/problem+json")
    };

    private static string R1141Path(bool market, Guid resource) => $"/api/v1/app-services/{(market ? "listings" : "places")}/{resource:D}";
    private static HttpResponseMessage R1141Reply(bool market, Guid id, Guid owner, long revision = 7, string? name = "Current received name", string? description = "Current received details", string? language = "und", string status = "published", string approval = "approved", bool noZoo = true) => market
        ? PresentationJson(new ListingDto { Id = id, OwnerProfileId = owner, Title = name!, Description = description!, Revision = revision, Language = language!, Status = status, Eligibility = approval, Category = "supplies", Region = "Current region", Product = new("Current product", null, null) }, PlatformJsonContext.Default.ListingDto)
        : PresentationJson(new PlaceDto { Id = id, HostProfileId = owner, Name = name!, Description = description!, Revision = revision, Language = language!, Status = status, CurationStatus = approval, NoZooOrCaptiveEntertainment = noZoo, CountryCode = "IN", Region = "Current region", ExperienceType = "nature-place", WildlifePolicy = "Current wildlife policy", Accessibility = "Current access facts", VisitorGuidance = "Current visitor guidance", Evidence = HavenCatalog.CurationCriteria.Select(criterion => new PlaceEvidenceDto(Guid.NewGuid(), criterion, "Current evidence", "https://example.invalid/evidence", "Synthetic fixture rights", DateTimeOffset.UtcNow, null)).ToArray() }, PlatformJsonContext.Default.PlaceDto);
    private static async Task<(Guid Resource, Guid Sender, Guid Recipient)> R1141AcceptEnquiry(DiscoveryViewModel editor, CloudSessionViewModel session, Gateway http, bool ownerIsSender, bool extraRow = false)
    {
        var actor = session.CurrentProfile!.Id; var other = Guid.NewGuid(); var resource = Guid.NewGuid();
        // Real App page acceptance is used; legacy hash-empty sent metadata requests no synthetic delivery acknowledgement.
        var row = new EnquiryDto(Guid.NewGuid(), resource, ownerIsSender ? other : actor, ownerIsSender ? actor : other, "Accepted enquiry", "sent", DateTimeOffset.UnixEpoch);
        EnquiryDto[] accepted = extraRow ? [row, row with { Id = Guid.NewGuid(), ListingId = Guid.NewGuid(), Body = "Second accepted row" }] : [row];
        http.Route = (request, _) => Task.FromResult(editor.IsMarket
            ? PresentationJson(new Page<EnquiryDto>(accepted, null, null), PlatformJsonContext.Default.EnquiryPage)
            : PresentationJson(new Page<PlaceEnquiryDto>(accepted.Select(item => new PlaceEnquiryDto(item.Id, item.ListingId, item.SenderProfileId, item.RecipientProfileId, item.Body, "available", item.CreatedAtUtc)).ToArray(), null, null), PlatformJsonContext.Default.PlaceEnquiryPage));
        await editor.LoadEnquiriesCommand.ExecuteAsync(null);
        Assert.Equal(extraRow ? 2 : 1, editor.IsMarket ? editor.Enquiries.Count : editor.PlaceEnquiries.Count);
        if (editor.IsMarket) editor.Enquiry = editor.Enquiries[0]; else editor.PlaceEnquiry = editor.PlaceEnquiries[0];
        return (resource, row.SenderProfileId, row.RecipientProfileId);
    }
}

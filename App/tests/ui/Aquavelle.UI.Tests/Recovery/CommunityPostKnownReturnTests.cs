// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Avalonia.Headless.XUnit;

namespace Aquavelle.UI.Tests.Features.Connected;

// Maintained real commands/setters and existing Session/Gateway fixture. Authored UNRUN.
// Honest synthetic wire replies establish no Server state or physical memory/runtime result.
public sealed partial class CloudSessionTests
{
    [AvaloniaFact]
    public async Task GroveThirtyTwoHonestPrivatePostSavesUseValidatedPutBaselineAndOnlyLaterReleaseOlderReturns()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session);
        var calls = 0; CommunityViewModel.CommunitySubmission? first = null;
        http.Route = (request, _) => { calls++; return R1132PostReply(grove, session, request); };
        for (var index = 0; index < 32; index++)
        {
            var raw = index == 0 ? "  Cafe\u0301  " : "  private post " + index + "  "; grove.PostBody = raw;
            var prior = grove.CaptureDraft()["draft"]?.Deserialize(PlatformJsonContext.Default.PostDto);
            var command = grove.SavePostDraftCommand.ExecuteAsync(null); await command;
            var work = grove.CommunitySubmissions.Last(); first ??= work;
            Assert.Same(command, work.CommandTask); Assert.Same(command, work.ProducerTask); Assert.Same(command, work.Action.ActualFullTask);
            Assert.Same(work.PostSendTask, work.SendTask); Assert.NotSame(work.OriginalRequestTask, work.ProducerTask);
            Assert.True(work.OriginalRequestTask!.IsCompletedSuccessfully); Assert.True(work.PostSendTask!.IsCompletedSuccessfully);
            var returned = await work.PostSendTask;
            Assert.Same(returned, work.ReturnedValue); Assert.Same(returned, work.SavedPostBaselineAcknowledgement);
            Assert.True(work.BaselineAdopted); Assert.False(work.PostResponseRejected); Assert.Null(work.FirstFailure);
            Assert.Equal(raw, grove.PostBody); Assert.Equal(raw, work.Values.PostBody);
            Assert.Equal(raw.Trim().Normalize(NormalizationForm.FormC), returned.Body);
            if (prior is null) { Assert.IsType<PostInput>(work.ParsedRequest); Assert.Equal(1, returned.Revision); }
            else { Assert.Equal(prior.Id, returned.Id); Assert.Equal(prior.Revision, Assert.IsType<PostRevisionInput>(work.ParsedRequest).ExpectedRevision); Assert.Equal(prior.Revision + 1, returned.Revision); }
            Assert.Equal(Math.Min(index + 1, 2), grove.CommunityRetentionScope.ChargedCustodyFrames);
            Assert.Equal(Math.Min(index + 1, 2), grove.CommunitySubmissions.Count);
            Assert.Equal(index < 2 ? 0 : 1, grove.CommunityRetentionScope.AcknowledgedHistoryCount);
            AssertCommunityCapturedValues(work);
        }
        Assert.Equal(32, calls); Assert.True(first!.Action.IsExplicitlyRetired); Assert.Equal("  Cafe\u0301  ", first.Values.PostBody);
        Assert.False(review.IsOpen); Assert.False(grove.CanApproveMessage);
    }

    [AvaloniaTheory]
    [InlineData("id")] [InlineData("revision")] [InlineData("owner")] [InlineData("group")]
    [InlineData("channel")] [InlineData("reply")] [InlineData("body")] [InlineData("language")]
    [InlineData("status")] [InlineData("created")]
    public async Task GroveRejectedPutResponsePreservesPreviousBaselineOriginalRawAndNoFalseSavedStatus(string mismatch)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session);
        http.Route = (request, _) => R1132PostReply(grove, session, request);
        grove.PostBody = "first"; await grove.SavePostDraftCommand.ExecuteAsync(null);
        var before = grove.CaptureDraft()["draft"]!.ToJsonString(); var prior = Assert.Single(grove.CommunitySubmissions);
        grove.PostBody = "  new submitted body  "; var calls = 0;
        http.Route = (request, _) => Reply(request);
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            calls++; var response = await R1132PostReply(grove, session, request);
            var returned = (await response.Content.ReadFromJsonAsync(PlatformJsonContext.Default.PostDto))!; response.Dispose();
            returned = mismatch switch
            {
                "id" => returned with { Id = Guid.NewGuid() }, "revision" => returned with { Revision = returned.Revision + 1 },
                "owner" => returned with { OwnerProfileId = Guid.NewGuid() }, "group" => returned with { GroupId = Guid.NewGuid() },
                "channel" => returned with { ChannelId = Guid.NewGuid() }, "reply" => returned with { ReplyToId = Guid.NewGuid() },
                "body" => returned with { Body = "wrong body" }, "language" => returned with { Language = "ta" },
                "status" => returned with { Status = "published" }, _ => returned with { CreatedAtUtc = returned.CreatedAtUtc.AddTicks(10) }
            };
            return PresentationJson(returned, PlatformJsonContext.Default.PostDto);
        }
        await grove.SavePostDraftCommand.ExecuteAsync(null); var work = grove.CommunitySubmissions.Last();
        Assert.Equal(1, calls); Assert.True(work.ReturnObserved); Assert.True(work.PostResponseRejected);
        Assert.False(work.BaselineAdopted); Assert.Null(work.SavedPostBaselineAcknowledgement);
        Assert.Equal(before, grove.CaptureDraft()["draft"]!.ToJsonString()); Assert.Equal("  new submitted body  ", grove.PostBody);
        Assert.Equal("  new submitted body  ", work.Values.PostBody); Assert.NotNull(work.FirstFailure);
        Assert.NotEqual(AppText.Get("ui.post.saved.as.a.private.draft.review.before.publication"), grove.Status);
        Assert.DoesNotContain(AppText.Get("ui.post.saved.as.a.private.draft.review.before.publication"), grove.Status);
        Assert.False(prior.Action.IsExplicitlyRetired); Assert.False(work.Action.IsExplicitlyRetired); Assert.False(review.IsOpen);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task GroveNewPostRequiresANonemptyIdentityAndFirstRevision(bool emptyIdentity)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session); grove.PostBody = "new post";
        var returned = GrovePost(grove, session, "new post") with { Id = emptyIdentity ? Guid.Empty : Guid.NewGuid(), Revision = emptyIdentity ? 1 : 2 };
        http.Route = (_, _) => Task.FromResult(PresentationJson(returned, PlatformJsonContext.Default.PostDto));
        await grove.SavePostDraftCommand.ExecuteAsync(null); var work = Assert.Single(grove.CommunitySubmissions);
        Assert.True(work.PostResponseRejected); Assert.False(work.BaselineAdopted); Assert.Null(work.SavedPostBaselineAcknowledgement);
        Assert.Null(grove.CaptureDraft()["draft"]); Assert.Equal("new post", grove.PostBody);
    }

    [AvaloniaTheory]
    [InlineData("padded", true)] [InlineData("nfc", true)] [InlineData("emoji", true)]
    [InlineData("graphemes", false)] [InlineData("raw", false)] [InlineData("bytes", false)]
    [InlineData("nul", false)] [InlineData("empty", false)]
    public async Task GrovePostUsesServerRawToleranceThenTrimNfcAndIndependentGraphemeAndByteLimits(string kind, bool accepted)
    {
        var raw = kind switch
        {
            "padded" => new string(' ', 100) + new string('x', 5000), "nfc" => " " + string.Concat(Enumerable.Repeat("e\u0301", 5000)) + " ",
            "emoji" => string.Concat(Enumerable.Repeat("\U0001F331", 5000)), "graphemes" => new string('x', 5001),
            "raw" => new string(' ', 101) + new string('x', 5000),
            "bytes" => string.Concat(Enumerable.Repeat("\U0001F331", 5000)) + "\u0301", "nul" => "leaf\0water", _ => "   "
        };
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session); grove.PostBody = raw; var calls = 0;
        http.Route = (request, _) => { calls++; return R1132PostReply(grove, session, request); };
        await grove.SavePostDraftCommand.ExecuteAsync(null); var work = Assert.Single(grove.CommunitySubmissions);
        Assert.Equal(raw, work.Values.PostBody); Assert.Equal(raw, grove.PostBody); Assert.Equal(accepted ? 1 : 0, calls);
        Assert.Equal(accepted, work.BaselineAdopted); Assert.Equal(accepted, work.ReturnObserved);
        if (accepted) { Assert.Equal(raw.Trim().Normalize(NormalizationForm.FormC), Assert.IsType<PostDto>(work.ReturnedValue).Body); Assert.Same(work.ReturnedValue, work.SavedPostBaselineAcknowledgement); }
        else { Assert.Null(work.SendTask); Assert.Null(work.SavedPostBaselineAcknowledgement); Assert.NotNull(work.FirstFailure); }
    }

    [AvaloniaTheory]
    [InlineData("selected-post")] [InlineData("selected-draft")] [InlineData("posts")] [InlineData("drafts")]
    public async Task GroveExactSelectedAndCollectionPostAliasesRemainHeldUntilActuallyReleased(string alias)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session);
        http.Route = (request, _) => R1132PostReply(grove, session, request); var first = await R1132TwoPostSaves(grove); var returned = Assert.IsType<PostDto>(first.ReturnedValue);
        switch (alias) { case "selected-post": grove.SelectedPost = returned; break; case "selected-draft": grove.SelectedDraft = returned; break; case "posts": grove.Posts.Add(returned); break; default: grove.Drafts.Add(returned); break; }
        grove.PostBody = "third"; await grove.SavePostDraftCommand.ExecuteAsync(null); Assert.False(first.Action.IsExplicitlyRetired);
        grove.SelectedPost = null; grove.SelectedDraft = null; grove.Posts.Clear(); grove.Drafts.Clear();
        grove.PostBody = "later explicit after actual alias release"; await grove.SavePostDraftCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaTheory]
    [InlineData("post", false)] [InlineData("post", true)] [InlineData("draft", false)] [InlineData("draft", true)]
    public async Task GroveWholeIncomingPostSetterKeepsItsActualFinalCallbackBorrowed(string target, bool changed)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session);
        http.Route = (request, _) => R1132PostReply(grove, session, request); var first = await R1132TwoPostSaves(grove); var returned = Assert.IsType<PostDto>(first.ReturnedValue);
        var property = target == "post" ? nameof(grove.SelectedPost) : nameof(grove.SelectedDraft); var fired = false; Task? nested = null;
        void Borrowed(string? name)
        {
            if (fired || name != property) return; fired = true;
            grove.SelectedPost = null; grove.SelectedDraft = null; grove.DiscardPostCommand.Execute(null); grove.PostBody = "nested during original setter";
            nested = grove.SavePostDraftCommand.ExecuteAsync(null); Assert.False(first.Action.IsExplicitlyRetired);
        }
        PropertyChangingEventHandler changing = (_, args) => Borrowed(args.PropertyName); PropertyChangedEventHandler didChange = (_, args) => Borrowed(args.PropertyName);
        if (changed) grove.PropertyChanged += didChange; else grove.PropertyChanging += changing;
        try { if (target == "post") grove.SelectedPost = returned; else grove.SelectedDraft = returned; }
        finally { if (changed) grove.PropertyChanged -= didChange; else grove.PropertyChanging -= changing; }
        Assert.True(fired); Assert.NotNull(nested); await nested!; Assert.False(first.Action.IsExplicitlyRetired);
        grove.SelectedPost = null; grove.SelectedDraft = null; grove.DiscardPostCommand.Execute(null); grove.PostBody = "later explicit after setter return";
        await grove.SavePostDraftCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task GroveActualReportReadKeepsItsCapturedPostBorrowThroughBothBusyEdges(bool release)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session);
        http.Route = (request, _) => R1132PostReply(grove, session, request); var first = await R1132TwoPostSaves(grove); grove.SelectedPost = Assert.IsType<PostDto>(first.ReturnedValue);
        grove.ReportReason = "safety"; grove.ReportDetails = "Observed report details";
        var fired = false; Task? nested = null;
        http.Route = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/report")
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException("Actual report observation did not return")) : R1132PostReply(grove, session, request);
        void Borrowed(string? name)
        {
            if (fired || name != nameof(grove.IsBusy) || grove.IsBusy) return; fired = true;
            Assert.True(grove.HasRequestBorrow); grove.SelectedPost = null; grove.DiscardPostCommand.Execute(null); grove.PostBody = "nested during original read";
            nested = grove.SavePostDraftCommand.ExecuteAsync(null); Assert.False(first.Action.IsExplicitlyRetired);
        }
        PropertyChangingEventHandler changing = (_, args) => Borrowed(args.PropertyName); PropertyChangedEventHandler changed = (_, args) => Borrowed(args.PropertyName);
        if (release) grove.PropertyChanged += changed; else grove.PropertyChanging += changing;
        try { await grove.ReportPostCommand.ExecuteAsync(null); }
        finally { if (release) grove.PropertyChanged -= changed; else grove.PropertyChanging -= changing; }
        Assert.True(fired); Assert.NotNull(nested); await nested!; Assert.False(first.Action.IsExplicitlyRetired); Assert.False(grove.HasRequestBorrow);
        grove.PostBody = "later explicit after actual read returned"; await grove.SavePostDraftCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaFact]
    public async Task GroveCopiedDraftConcurrencyTupleIsDenialOnlyUntilANewerActualPutBaselineIsInstalled()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session);
        http.Route = (request, _) => R1132PostReply(grove, session, request);
        grove.PostBody = "first"; await grove.SavePostDraftCommand.ExecuteAsync(null); var first = Assert.Single(grove.CommunitySubmissions); var snapshot = grove.CaptureDraft();
        grove.PostBody = "second"; await grove.SavePostDraftCommand.ExecuteAsync(null); grove.RestoreDraft(snapshot);
        var copied = grove.CaptureDraft()["draft"]!.Deserialize(PlatformJsonContext.Default.PostDto)!; Assert.NotSame(first.ReturnedValue, copied);
        grove.PostBody = "third using restored exact tuple"; await grove.SavePostDraftCommand.ExecuteAsync(null);
        Assert.False(first.Action.IsExplicitlyRetired); var actual = grove.CommunitySubmissions.Last();
        Assert.Equal(copied.Revision, Assert.IsType<PostRevisionInput>(actual.ParsedRequest).ExpectedRevision); Assert.Same(actual.ReturnedValue, actual.SavedPostBaselineAcknowledgement);
        grove.PostBody = "later explicit after newer genuine installed revision"; await grove.SavePostDraftCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaTheory]
    [InlineData("discard")] [InlineData("restore")] [InlineData("clear")]
    public async Task GroveOriginalDiscardRestoreAndMandatoryClearKeepTheirWholeCallbackBorrow(string operation)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session);
        http.Route = (request, _) => R1132PostReply(grove, session, request);
        grove.PostBody = "first"; await grove.SavePostDraftCommand.ExecuteAsync(null); var first = Assert.Single(grove.CommunitySubmissions); var snapshot = grove.CaptureDraft();
        grove.PostBody = "second"; await grove.SavePostDraftCommand.ExecuteAsync(null);
        var fired = false; Task? nested = null;
        PropertyChangedEventHandler callback = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(grove.PostBody)) return; fired = true;
            grove.ClearPrivateContext(); GroveDestination(grove, session); grove.PostBody = "nested inside actual " + operation;
            nested = grove.SavePostDraftCommand.ExecuteAsync(null); Assert.False(first.Action.IsExplicitlyRetired);
        };
        grove.PropertyChanged += callback;
        try { if (operation == "discard") grove.DiscardPostCommand.Execute(null); else if (operation == "restore") grove.RestoreDraft(snapshot); else grove.ClearPrivateContext(); }
        finally { grove.PropertyChanged -= callback; }
        Assert.True(fired); Assert.NotNull(nested); await nested!; Assert.False(first.Action.IsExplicitlyRetired);
        // Reentry may supersede the nested actor/destination before Send; no success is manufactured.
        grove.ClearPrivateContext(); GroveDestination(grove, session); grove.PostBody = "later explicit after whole original owner returned";
        await grove.SavePostDraftCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task GroveRealPublicationHandoffKeepsItsRetainedDraftDelegateHeldAfterTheReadAndViewClose(bool normalizedRaw)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session);
        http.Route = (request, _) => R1132PostReply(grove, session, request); grove.PostBody = normalizedRaw ? "  Cafe\u0301  " : "first";
        var originalRaw = grove.PostBody;
        await grove.SavePostDraftCommand.ExecuteAsync(null); var first = Assert.Single(grove.CommunitySubmissions); var saved = Assert.IsType<PostDto>(first.ReturnedValue);
        var preparation = HandoffPreparation(session) with
        {
            CapabilityId = "community.post.publish", ResourceId = saved.Id, ResourceRevision = saved.Revision,
            Arguments = JsonSerializer.SerializeToElement(new { postId = saved.Id, expectedRevision = saved.Revision })
        };
        http.Route = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/prepare-publication")
            ? Task.FromResult(PresentationJson(preparation, PlatformJsonContext.Default.PreparedActionDto)) : R1132PostReply(grove, session, request);
        await grove.PreparePostCommand.ExecuteAsync(null);
        Assert.True(first.PostPublicationBorrowed); Assert.True(review.IsOpen); Assert.False(grove.HasRequestBorrow);
        Assert.Equal(originalRaw, grove.PostBody); Assert.Equal(originalRaw.Trim().Normalize(NormalizationForm.FormC), saved.Body);
        review.IsOpen = false; // This real view-state setter retains ReviewState.PresentationCurrent.
        grove.PostBody = "second"; await grove.SavePostDraftCommand.ExecuteAsync(null);
        grove.PostBody = "third"; await grove.SavePostDraftCommand.ExecuteAsync(null);
        Assert.False(first.Action.IsExplicitlyRetired); Assert.Contains(first, grove.CommunitySubmissions);
        Assert.Same(saved, first.SavedPostBaselineAcknowledgement); Assert.False(grove.CanApproveMessage);
        Assert.Equal(3, grove.CommunityRetentionScope.ChargedCustodyFrames);
    }

    [AvaloniaFact]
    public async Task GroveActualPendingPostSendAndNestedRequestStayInsideTheirProducerUntilTheRealLateReturn()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session); grove.PostBody = "original pending";
        var started = PresentationSignal(); var reply = GroveResponse(); var returned = GrovePost(grove, session, "original pending"); var calls = 0;
        http.Route = (_, _) => { calls++; started.TrySetResult(); return reply.Task; };
        var actual = grove.SavePostDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); var work = Assert.Single(grove.CommunitySubmissions);
            await WaitUntilAssignedAsync(() => work.PostSendTask is not null && work.SendTask is not null && work.OriginalRequestTask is not null && work.ProducerTask is not null, actual);
            Assert.Same(work.PostSendTask, work.SendTask); Assert.False(work.SendTask!.IsCompleted); Assert.False(work.OriginalRequestTask!.IsCompleted);
            Assert.False(work.ProducerTask!.IsCompleted); Assert.False(actual.IsCompleted); Assert.Null(work.PostSendBindingFailure);
            grove.ClearPrivateContext(); Assert.False(work.Action.IsExplicitlyRetired); Assert.Equal(1, calls);
        }
        finally { reply.TrySetResult(PresentationJson(returned, PlatformJsonContext.Default.PostDto)); await actual; }
        var completed = Assert.Single(grove.CommunitySubmissions); Assert.True(completed.ReturnObserved); Assert.True(completed.PostSendTask!.IsCompletedSuccessfully);
        Assert.True(completed.OriginalRequestTask!.IsCompletedSuccessfully); Assert.False(completed.BaselineAdopted); Assert.Null(completed.SavedPostBaselineAcknowledgement);
        Assert.Null(grove.CaptureDraft()["draft"]); Assert.False(completed.Action.IsExplicitlyRetired); Assert.False(review.IsOpen);
    }

    [AvaloniaTheory]
    [InlineData("after-epoch")] [InlineData("before-epoch")] [InlineData("infinity")]
    public async Task GroveHonestPutKeepsTheActualPersistedCreatedInstantAtSignedProviderPrecision(string kind)
    {
        var epoch = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var original = kind == "after-epoch" ? epoch.AddTicks(19) : kind == "before-epoch" ? epoch.AddTicks(-19) : DateTimeOffset.MaxValue;
        var persisted = kind == "after-epoch" ? epoch.AddTicks(10) : kind == "before-epoch" ? epoch.AddTicks(-10) : DateTimeOffset.MaxValue;
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session);
        http.Route = (request, _) => Reply(request);
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            var response = await R1132PostReply(grove, session, request); var value = (await response.Content.ReadFromJsonAsync(PlatformJsonContext.Default.PostDto))!; response.Dispose();
            return PresentationJson(value with { CreatedAtUtc = request.Method == HttpMethod.Put ? persisted : original }, PlatformJsonContext.Default.PostDto);
        }
        grove.PostBody = "first"; await grove.SavePostDraftCommand.ExecuteAsync(null); grove.PostBody = "second"; await grove.SavePostDraftCommand.ExecuteAsync(null);
        var work = grove.CommunitySubmissions.Last(); Assert.True(work.BaselineAdopted); Assert.False(work.PostResponseRejected);
        Assert.Equal(persisted, Assert.IsType<PostDto>(work.ReturnedValue).CreatedAtUtc); Assert.Same(work.ReturnedValue, work.SavedPostBaselineAcknowledgement);
    }

    [AvaloniaFact]
    public async Task GroveRestoredEmptyPutTargetCannotAcquireABaselineFromAMatchingMalformedReply()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session);
        var original = GrovePost(grove, session, "previous") with { Id = Guid.Empty };
        var snapshot = grove.CaptureDraft(); snapshot["draft"] = JsonSerializer.SerializeToNode(original, PlatformJsonContext.Default.PostDto);
        grove.RestoreDraft(snapshot); grove.PostBody = "submitted"; var before = grove.CaptureDraft()["draft"]!.ToJsonString();
        http.Route = (request, _) =>
        {
            Assert.Equal(HttpMethod.Put, request.Method); Assert.EndsWith(Guid.Empty.ToString("D"), request.RequestUri!.AbsolutePath);
            return Task.FromResult(PresentationJson(original with { Body = "submitted", Revision = original.Revision + 1 }, PlatformJsonContext.Default.PostDto));
        };
        await grove.SavePostDraftCommand.ExecuteAsync(null); var work = Assert.Single(grove.CommunitySubmissions);
        Assert.True(work.ReturnObserved); Assert.True(work.PostResponseRejected); Assert.False(work.BaselineAdopted);
        Assert.Null(work.SavedPostBaselineAcknowledgement); Assert.Equal(Guid.Empty, work.PostTargetId);
        Assert.Equal(before, grove.CaptureDraft()["draft"]!.ToJsonString()); Assert.Equal("submitted", grove.PostBody);
        Assert.DoesNotContain(AppText.Get("ui.post.saved.as.a.private.draft.review.before.publication"), grove.Status);
    }

    [AvaloniaFact]
    public async Task GroveActualChannelAdditionCallbackKeepsItsCapturedDraftBorrowAfterARealCapacityRefusalReplacesTheCommand()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        var sends = 0; http.Route = (request, _) => { sends++; return R1132PostReply(grove, session, request); };
        // Genuine existing no-destination commands consume custody but enter no Send; no quota is changed by the test.
        for (var index = 0; index < 15; index++) await grove.SavePostDraftCommand.ExecuteAsync(null);
        Assert.Equal(0, sends); Assert.Equal(15, grove.CommunityRetentionScope.ChargedCustodyFrames);
        Assert.All(grove.CommunitySubmissions, work => { Assert.Null(work.SendTask); Assert.False(work.ReturnObserved); Assert.Null(work.ExpectedDraft); });
        GroveDestination(grove, session); grove.PostBody = "actual sixteenth saved draft"; await grove.SavePostDraftCommand.ExecuteAsync(null);
        var saved = grove.CommunitySubmissions.Last(); Assert.True(saved.BaselineAdopted); Assert.Same(saved.ReturnedValue, saved.SavedPostBaselineAcknowledgement);
        await grove.SavePostDraftCommand.ExecuteAsync(null); // Real Scope16 refusal returns a different generated command envelope.
        Assert.NotSame(saved.CommandTask, grove.SavePostDraftCommand.ExecutionTask); Assert.Equal(16, grove.CommunitySubmissions.Count);
        Assert.Equal(1, sends); Assert.False(saved.Action.IsExplicitlyRetired);
        var previousRows = grove.Channels; var changedChannel = grove.Channel! with { Name = "Changed actual channel preview" };
        previousRows.Clear(); var fired = false; Task? nested = null;
        System.Collections.Specialized.NotifyCollectionChangedEventHandler callback = (_, args) =>
        {
            if (fired || args.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Add) return; fired = true;
            grove.ClearPrivateContext(); GroveDestination(grove, session); grove.PostBody = "nested while original channel hook still owns saved draft";
            nested = grove.SavePostDraftCommand.ExecuteAsync(null); Assert.False(saved.Action.IsExplicitlyRetired);
        };
        previousRows.CollectionChanged += callback;
        try { grove.Channel = changedChannel; }
        finally { previousRows.CollectionChanged -= callback; }
        Assert.True(fired); Assert.NotNull(nested); await nested!; Assert.False(saved.Action.IsExplicitlyRetired);
        Assert.Equal(1, sends); Assert.Equal(16, grove.CommunityRetentionScope.ChargedCustodyFrames);
        grove.PostBody = "later explicit after actual channel hook returned"; await grove.SavePostDraftCommand.ExecuteAsync(null);
        Assert.True(saved.Action.IsExplicitlyRetired); Assert.Equal(2, sends); Assert.Equal(16, grove.CommunityRetentionScope.ChargedCustodyFrames);
    }

    private static async Task<CommunityViewModel.CommunitySubmission> R1132TwoPostSaves(CommunityViewModel grove)
    {
        grove.PostBody = "first"; await grove.SavePostDraftCommand.ExecuteAsync(null); var first = Assert.Single(grove.CommunitySubmissions);
        grove.PostBody = "second"; await grove.SavePostDraftCommand.ExecuteAsync(null); Assert.Equal(2, grove.CommunitySubmissions.Count);
        Assert.False(first.Action.IsExplicitlyRetired); return first;
    }
    private static async Task<HttpResponseMessage> R1132PostReply(CommunityViewModel grove, CloudSessionViewModel session, HttpRequestMessage request)
    {
        var work = grove.CommunitySubmissions.Last(); var put = request.Method == HttpMethod.Put;
        var update = put ? await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.PostRevisionInput) : null;
        var create = put ? null : await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.PostInput);
        var body = update?.Body ?? create!.Body; var language = update?.Language ?? create!.Language;
        return PresentationJson(new PostDto(put ? Guid.Parse(request.RequestUri!.Segments.Last()) : Guid.NewGuid(),
            create?.GroupId ?? work.Values.GroupId!.Value, create?.ChannelId ?? work.Values.ChannelId!.Value, session.CurrentProfile!.Id,
            body.Trim().Normalize(NormalizationForm.FormC), LocaleRules.NormalizeLanguageTag(language.Trim().Normalize(NormalizationForm.FormC)),
            create?.ReplyToId ?? work.Values.ReplyToId, put ? checked(update!.ExpectedRevision + 1) : 1, DateTimeOffset.UnixEpoch, "draft"), PlatformJsonContext.Default.PostDto);
    }
}

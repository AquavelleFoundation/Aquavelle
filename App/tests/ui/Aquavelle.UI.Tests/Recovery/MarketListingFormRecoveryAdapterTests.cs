// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;

namespace Aquavelle.UI.Tests.Features.Connected;

// Actual original editor/HTTP tasks, using the existing isolated session harness.
// All source cases are UNRUN; neither returned DTOs nor memory copies certify native effects/recovery.
public sealed partial class CloudSessionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("\ud800")]
    public void MarketRawCopyKeepsNullWhitespaceAndIncompleteText(string? text)
    {
        var raw = MarketRaw(text);
        Assert.Equal(text, raw.Name); Assert.Equal(text, raw.Description); Assert.Equal(text, raw.PriceText);
        Assert.Equal(text, raw.Tags); Assert.Equal(text, raw.ProofObservedUtc);
        Assert.Equal("unknown availability", raw.Availability); Assert.Equal("invalid culture", raw.Context.NumberCulture);
        Assert.Equal(-1, raw.Revision); Assert.Equal(-2, raw.ProofRevision);
    }

    [Fact] public void MarketProofAndUploadMetadataAreBoundedImmutableCopies()
    {
        var id = Guid.NewGuid(); var observed = DateTimeOffset.UtcNow;
        var proof = new[] { new ListingEvidenceInput("unknown kind", id, "  unnormalized  ", observed, null) };
        var renditions = new[] { new MediaRenditionDto("original", "https://example.test/a", "bad/type", -1, null, null) };
        var captions = new[] { new CaptionDto("bad language", "unknown quality", "original", null) { Id = id, Status = "unknown", SourceRevision = -2 } };
        var uploaded = new MediaDto { Id = id, Revision = -3, FileName = "  proof  ", Status = "unknown status", Renditions = renditions, Captions = captions };
        var raw = MarketRaw("draft", proof, uploaded);
        proof[0] = proof[0] with { Description = "changed array" };
        renditions[0] = renditions[0] with { Url = "changed array" };
        captions[0] = captions[0] with { Language = "changed array" };
        Assert.Equal("  unnormalized  ", raw.Proof[0]!.Description);
        Assert.Equal("https://example.test/a", raw.UploadedProof!.Renditions![0]!.Url);
        Assert.Equal("bad language", raw.UploadedProof.Captions![0]!.Language);
        Assert.Equal(-3, raw.UploadedProof.Revision);
        Assert.Throws<NotSupportedException>(() => ((IList<MarketListingProofFacts?>)raw.Proof)[0] = null);
        Assert.Throws<NotSupportedException>(() => ((IList<MediaRenditionDto?>)raw.UploadedProof.Renditions!)[0] = null);
        var nullable = MarketRaw(null, [null!], new MediaDto { Renditions = null!, Captions = null! });
        Assert.Null(Assert.Single(nullable.Proof)); Assert.Null(nullable.UploadedProof!.Renditions);
        Assert.Null(nullable.UploadedProof.Captions);
        var half = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits);
        Assert.Throws<ArgumentException>(() => new MarketUploadedProofFacts(new MediaDto { FileName = half + "x" }));
        Assert.Throws<ArgumentException>(() => new MarketListingRawForm(half, null, null, null, null, null, null, null,
            null, null, null, null, null, null, null, null, false, null, null, null,
            new(null, null, null, 0, 0, 0, null, null), [], new MediaDto { FileName = half }));
        Assert.Throws<ArgumentException>(() => MarketRaw(null, [], new MediaDto
        { Renditions = Enumerable.Repeat(renditions[0], MarketListingRawForm.MaximumProofFacts + 1).ToArray() }));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarketRawFieldOrAggregateRefusalKeepsLiveInputAndPreventsBusyOrSend(bool aggregate)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); market.NewDraft();
        var text = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + (aggregate ? 0 : 1));
        market.Name = text; if (aggregate) { market.Description = text; market.Tags = "third field"; }
        var posts = 0; var busy = 0;
        http.Route = (request, _) => { if (MarketListingRequest(request)) posts++; return null; };
        PropertyChangedEventHandler observe = (_, args) => { if (args.PropertyName == nameof(market.IsBusy)) busy++; };
        market.PropertyChanged += observe;
        try { await market.SaveDraftCommand.ExecuteAsync(null); }
        finally { market.PropertyChanged -= observe; }
        Assert.Same(text, market.Name); Assert.True(market.HasDraft);
        Assert.IsType<ArgumentException>(market.MarketCaptureFailure); Assert.Empty(market.MarketSubmissions);
        Assert.Equal(0, posts); Assert.Equal(0, busy);
    }

    [AvaloniaFact] public async Task MarketProofCountRefusalDoesNotTruncateOrSendThePreviousCopy()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); market.NewDraft(); market.Name = "Live proof draft";
        for (var i = 0; i <= MarketListingRawForm.MaximumProofFacts; i++)
            market.ListingProof.Add(new("kind", Guid.NewGuid(), "proof", DateTimeOffset.UtcNow, null));
        var posts = 0; http.Route = (request, _) => { if (MarketListingRequest(request)) posts++; return null; };
        await market.SaveDraftCommand.ExecuteAsync(null);
        Assert.Equal(MarketListingRawForm.MaximumProofFacts + 1, market.ListingProof.Count);
        Assert.Equal("Live proof draft", market.Name); Assert.Equal(0, posts); Assert.Empty(market.MarketSubmissions);
        Assert.IsType<ArgumentException>(market.MarketCaptureFailure);
    }

    [AvaloniaFact] public async Task MarketVersionRefusalHoldsNewTextInsteadOfSubmittingTheOldSnapshot()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review, maximumVersion: 1); market.NewDraft();
        var prior = MarketStamp(market.MarketRecovery!); market.Name = "Newest live input";
        await market.SaveDraftCommand.ExecuteAsync(null);
        Assert.Same(prior, MarketStamp(market.MarketRecovery!)); Assert.Equal("Newest live input", market.Name);
        Assert.NotNull(market.MarketCaptureFailure); Assert.Empty(market.MarketSubmissions); Assert.False(market.IsBusy);
    }

    [AvaloniaFact] public async Task MarketSaveFreezesRawRequestAndRealTasksBeforeBusyEdits()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); FillMarket(market);
        var evidence = new ListingEvidenceInput("original kind", Guid.NewGuid(), " original proof ", DateTimeOffset.UtcNow, null);
        market.ListingProof.Add(evidence); market.ProofDescription = "Uncommitted proof text";
        ListingInput? sent = null; var response = MarketResponse(); var started = PresentationSignal();
        http.Route = (request, ct) => MarketListingRequest(request) ? ReadAsync(request, ct) : null;
        async Task<HttpResponseMessage> ReadAsync(HttpRequestMessage request, CancellationToken ct)
        { sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.ListingInput); started.TrySetResult(); return await response.Task; }
        PropertyChangedEventHandler edit = (_, args) =>
        {
            if (args.PropertyName != nameof(market.IsBusy) || !market.IsBusy) return;
            var work = Assert.Single(market.MarketSubmissions);
            Assert.Same(work.ProducerTask, work.Action.ActualFullTask); Assert.NotNull(work.ProducerTask);
            market.Name = "Later live name"; market.PriceText = "invalid later price"; market.Tags = "later tags";
            market.ProductName = "Later product"; market.ProofDescription = "Later proof editor"; market.ListingProof.Clear();
        };
        market.PropertyChanged += edit; var actual = market.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(market.MarketSubmissions);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.SendTask is not null, actual);
            var raw = work.Values;
            Assert.Equal(" Original listing ", raw.Name); Assert.Equal("12.50", raw.PriceText); Assert.Equal(" alpha, beta ", raw.Tags);
            Assert.Equal("Original product", raw.ProductName); Assert.Equal("Uncommitted proof text", raw.ProofDescription);
            Assert.Equal(evidence.Description, Assert.Single(raw.Proof)!.Description);
            Assert.Equal(raw.Name, sent!.Title); Assert.Equal(12.50m, sent.Price); Assert.Equal(new[] { "alpha", "beta" }, sent.Tags);
            Assert.Equal(raw.ProductName, sent.Product!.Name); Assert.Single(sent.EligibilityEvidence);
            Assert.Same(actual, work.ProducerTask); Assert.Same(session.Client, work.OriginalClient);
            var send = work.SendTask!; Assert.False(send.IsCompleted);
            response.TrySetResult(PresentationJson(MarketReturned(session), PlatformJsonContext.Default.ListingDto)); await actual;
            Assert.Same(await send, work.ReturnedValue); Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue);
            Assert.True(work.ReturnObserved); Assert.True(work.ResponseRejected); Assert.Null(work.SavedBaselineAcknowledgement); Assert.False(work.Action.IsExplicitlyRetired); Assert.Equal("Later live name", market.Name); Assert.True(market.HasDraft);
        }
        finally { market.PropertyChanged -= edit; response.TrySetCanceled(); await actual; }
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task MarketEmptyPriceRetainsRawButSubmitsOriginalNullablePrice(string? price)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); FillMarketForSave(market); market.PriceText = price!;
        http.Route = (request, _) => MarketListingRequest(request) ? R1130MarketSavedResponseAsync(request, session.CurrentProfile!.Id) : null;
        await market.SaveDraftCommand.ExecuteAsync(null);
        var work = Assert.Single(market.MarketSubmissions); Assert.Equal(price, work.Values.PriceText);
        Assert.Null(work.ParsedRequest!.Price); Assert.True(work.ReturnObserved);
    }

    [AvaloniaTheory]
    [InlineData("not a price")]
    [InlineData("\ud800")]
    public async Task MarketInvalidPriceKeepsRawAndOriginalValidationFailureWithoutSending(string price)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); FillMarket(market); market.PriceText = price;
        var posts = 0; http.Route = (request, _) => { if (MarketListingRequest(request)) posts++; return null; };
        await market.SaveDraftCommand.ExecuteAsync(null);
        var work = Assert.Single(market.MarketSubmissions); Assert.Equal(price, work.Values.PriceText); Assert.Equal(price, market.PriceText);
        Assert.IsType<ArgumentException>(work.FirstFailure); Assert.Null(work.SendTask); Assert.False(work.ReturnObserved); Assert.Equal(0, posts);
    }

    [AvaloniaTheory]
    [InlineData("profile")]
    [InlineData("same-account")]
    [InlineData("account")]
    public async Task MarketBusyActorChangeRefusesTheFrozenOriginalBeforeServiceEntry(string change)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); FillMarket(market); var account = session.Account; var posts = 0;
        http.Route = (request, _) => { if (MarketListingRequest(request)) posts++; return null; };
        PropertyChangedEventHandler switchActor = (_, args) =>
        {
            if (args.PropertyName != nameof(market.IsBusy) || !market.IsBusy) return;
            if (change == "profile") session.CurrentProfile = session.Profiles[1];
            else session.Account = session.Account! with { AccountId = change == "account" ? Guid.NewGuid() : session.Account!.AccountId, DisplayName = "New publication" };
        };
        market.PropertyChanged += switchActor;
        try { await market.SaveDraftCommand.ExecuteAsync(null); }
        finally { market.PropertyChanged -= switchActor; }
        var work = Assert.Single(market.MarketSubmissions);
        Assert.Same(account, work.OriginalAccount); Assert.Equal(" Original listing ", work.Values.Name);
        Assert.Null(work.SendTask); Assert.NotNull(work.FirstFailure); Assert.Equal(0, posts);
    }

    [AvaloniaTheory]
    [InlineData(false, false)] [InlineData(true, false)]
    [InlineData(false, true)] [InlineData(true, true)]
    public async Task MarketActorA_B_AStillRefusesOldSendOrLatePublication(bool profile, bool afterSend)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); FillMarket(market);
        var response = MarketResponse(); var started = PresentationSignal(); var calls = 0;
        var account = session.Account; var originalProfile = session.CurrentProfile;
        void Republish()
        {
            if (profile) { session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = originalProfile; }
            else { session.Account = account! with { DisplayName = "Same account intermediate publication" }; session.Account = account; }
        }
        http.Route = (request, _) => { if (!MarketListingRequest(request)) return null; calls++; started.TrySetResult(); return response.Task; };
        PropertyChangedEventHandler observer = (_, args) =>
        { if (!afterSend && args.PropertyName == nameof(market.IsBusy) && market.IsBusy) Republish(); };
        market.PropertyChanged += observer; var actual = market.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            if (afterSend)
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                Republish(); response.TrySetResult(PresentationJson(MarketReturned(session), PlatformJsonContext.Default.ListingDto));
            }
            await actual; var work = Assert.Single(market.MarketSubmissions);
            Assert.Same(account, session.Account); Assert.Same(originalProfile, session.CurrentProfile);
            Assert.True(MarketCurrentValues(market, market.MarketRecovery!).Context.ActorPublicationRevision
                > work.Values.Context.ActorPublicationRevision);
            Assert.Null(market.Listing); Assert.Null(MarketCurrentValues(market, market.MarketRecovery!).EditingId);
            Assert.Equal(afterSend ? 1 : 0, calls); Assert.Equal(afterSend, work.ReturnObserved); Assert.True(market.HasDraft);
            if (!afterSend) { Assert.Null(work.SendTask); Assert.NotNull(work.FirstFailure); }
        }
        finally { market.PropertyChanged -= observer; response.TrySetCanceled(); await actual; }
    }

    [AvaloniaFact] public async Task MarketRawCopyRefusalOutsideEditingCannotCountAsResolvedDeparture()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); Assert.False(market.IsEditing);
        var raw = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1); market.Name = raw;
        var lastGood = MarketStamp(market.MarketRecovery!); var calls = 0;
        http.Route = (request, _) => { if (MarketListingRequest(request)) calls++; return null; };
        await market.SaveDraftCommand.ExecuteAsync(null);
        Assert.True(market.HasDraft); Assert.Same(raw, market.Name); Assert.Same(lastGood, MarketStamp(market.MarketRecovery!));
        Assert.NotNull(market.MarketCaptureFailure); Assert.Empty(market.MarketSubmissions); Assert.Equal(0, calls);
        market.ClearPrivateContext(); Assert.Equal("", market.Name); Assert.False(market.HasDraft);
        Assert.Null(market.MarketCaptureFailure); Assert.NotNull(market.FirstMarketCaptureFailure);
    }

    [AvaloniaFact] public async Task MarketCommittedBaselineAndNewIdAreAdoptedWithoutReplacingLaterInput()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); FillMarketForSave(market);
        var response = MarketResponse(); var started = PresentationSignal(); var returned = MarketReturned(session); var calls = 0;
        http.Route = (request, _) =>
        { if (!MarketListingRequest(request)) return null; calls++; started.TrySetResult(); return calls == 1 ? response.Task : R1130MarketSavedResponseAsync(request, session.CurrentProfile!.Id); };
        var actual = market.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            market.Name = "Newer live edit";
            response.TrySetResult(PresentationJson(MarketReply(market.MarketSubmissions[0], returned.Id), PlatformJsonContext.Default.ListingDto)); await actual;
            var first = Assert.Single(market.MarketSubmissions); Assert.Null(first.Values.EditingId); Assert.Null(first.ParsedRequest!.ExpectedRevision);
            Assert.Equal("Newer live edit", market.Name); Assert.True(market.HasDraft);
            Assert.Equal(returned.Id, MarketCurrentValues(market, market.MarketRecovery!).EditingId);
            Assert.Equal(returned.Revision, MarketCurrentValues(market, market.MarketRecovery!).ProofRevision);
            await market.SaveDraftCommand.ExecuteAsync(null);
            var second = market.MarketSubmissions[1]; Assert.Equal(returned.Id, second.Values.EditingId);
            Assert.Equal(returned.Revision, second.ParsedRequest!.ExpectedRevision); Assert.Equal("Newer live edit", second.ParsedRequest.Title);
            Assert.Equal(2, calls); Assert.False(market.HasDraft);
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaFact] public async Task MarketResetA_B_AKeepsLateReturnOnlyInTheOriginalWorkHistory()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); FillMarket(market); var response = MarketResponse(); var started = PresentationSignal();
        http.Route = (request, _) => { if (!MarketListingRequest(request)) return null; started.TrySetResult(); return response.Task; };
        var actual = market.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(market.MarketSubmissions); var old = work.Recovery;
            market.DiscardDraftCommand.Execute(null); market.NewDraft(); market.Name = "B";
            market.DiscardDraftCommand.Execute(null); market.NewDraft(); market.Name = "A new editor";
            var current = market.MarketRecovery; response.TrySetResult(PresentationJson(MarketReturned(session), PlatformJsonContext.Default.ListingDto)); await actual;
            Assert.True(work.ReturnObserved); Assert.NotSame(old, current); Assert.Same(current, market.MarketRecovery);
            Assert.Equal("A new editor", market.Name); Assert.Null(market.Listing); Assert.Null(MarketCurrentValues(market, current!).EditingId);
            Assert.True(market.HasDraft); Assert.Throws<InvalidOperationException>(() => old.AcceptOwnedInput(MarketRawCopy(work.Values)));
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarketOpeningPublicationFirstRetainsTheFaultedOriginalAndAllowsALaterExplicitSave(bool changing)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); FillMarketForSave(market); var original = new InvalidOperationException("Original busy observer"); var posts = 0;
        http.Route = (request, _) => { if (!MarketListingRequest(request)) return null; posts++; return R1130MarketSavedResponseAsync(request, session.CurrentProfile!.Id); };
        PropertyChangedEventHandler changed = (_, args) => { if (args.PropertyName == nameof(market.IsBusy) && market.IsBusy) throw original; };
        PropertyChangingEventHandler before = (_, args) => { if (args.PropertyName == nameof(market.IsBusy) && !market.IsBusy) throw original; };
        if (changing) market.PropertyChanging += before; else market.PropertyChanged += changed;
        Task? actual = null;
        try { Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() => actual = market.SaveDraftCommand.ExecuteAsync(null))); }
        finally { market.PropertyChanging -= before; market.PropertyChanged -= changed; }
        var work = Assert.Single(market.MarketSubmissions); Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
        Assert.Same(original, work.FirstFailure); Assert.Same(market, work.FirstFailureReceiver); Assert.Equal(0, posts); Assert.False(market.IsBusy);
        await market.SaveDraftCommand.ExecuteAsync(null); Assert.Equal(1, posts); Assert.Equal(2, market.MarketSubmissions.Count);
    }

    [AvaloniaTheory]
    [InlineData("generic")]
    [InlineData("argument")]
    [InlineData("cancel")]
    public async Task MarketKnownReturnedSaveHasTruthfulFeedbackDespiteAPresentationFailure(string kind)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); FillMarketForSave(market);
        Exception original = kind == "argument" ? new ArgumentException("Borrowed publication") : kind == "cancel"
            ? new OperationCanceledException("Borrowed publication") : new InvalidOperationException("Borrowed publication");
        var returned = MarketReturned(session);
        http.Route = (request, _) => MarketListingRequest(request) ? R1130MarketSavedResponseAsync(request, session.CurrentProfile!.Id, createdId: returned.Id) : null;
        PropertyChangingEventHandler observer = (_, args) => { if (args.PropertyName == nameof(market.Listing)) throw original; };
        market.PropertyChanging += observer;
        try { await market.SaveDraftCommand.ExecuteAsync(null); }
        finally { market.PropertyChanging -= observer; }
        var work = Assert.Single(market.MarketSubmissions); Assert.True(work.ReturnObserved); Assert.Same(original, work.FirstFailure);
        Assert.Equal(returned.Id, MarketCurrentValues(market, market.MarketRecovery!).EditingId);
        Assert.Equal(AppText.Get("ui.draft.saved.to.the.server.publication.and.curation.are.separate") + " " + AppText.Get("ui.save.or.discard.the.current.draft.first"), market.Status);
        Assert.Null(market.Listing); Assert.False(market.IsBusy);
    }

    [AvaloniaFact] public async Task MarketSendFirstSurvivesASecondaryStatusObserverFailure()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); FillMarket(market);
        var original = new HttpRequestException("Original Send failure"); var secondary = new InvalidOperationException("Status observer failed");
        http.Route = (request, _) => MarketListingRequest(request) ? Task.FromException<HttpResponseMessage>(original) : null;
        PropertyChangedEventHandler observer = (_, args) => { if (args.PropertyName == nameof(market.Status)) throw secondary; };
        market.PropertyChanged += observer;
        try { Assert.Same(secondary, await Assert.ThrowsAsync<InvalidOperationException>(() => market.SaveDraftCommand.ExecuteAsync(null))); }
        finally { market.PropertyChanged -= observer; }
        var work = Assert.Single(market.MarketSubmissions); Assert.Same(original, work.FirstFailure); Assert.Same(work.OriginalClient, work.FirstFailureReceiver);
        Assert.Contains(work.Action.Failures, row => ReferenceEquals(row.Error, secondary)); Assert.False(work.ReturnObserved);
        Assert.NotNull(work.SendTask); Assert.False(market.IsBusy); Assert.True(market.HasDraft);
    }

    [AvaloniaFact] public async Task MarketKnownReturnAndActualTaskSurviveFallibleCommonBookkeeping()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); FillMarketForSave(market); var returned = MarketReturned(session);
        http.Route = (request, _) =>
        {
            if (!MarketListingRequest(request)) return null;
            var work = Assert.Single(market.MarketSubmissions);
            work.Recovery.ObserveActionReturn(work.Action, returned with { Id = Guid.NewGuid() });
            return R1130MarketSavedResponseAsync(request, session.CurrentProfile!.Id, createdId: returned.Id);
        };
        var actual = market.SaveDraftCommand.ExecuteAsync(null); await actual;
        var original = Assert.Single(market.MarketSubmissions);
        Assert.Same(actual, original.ProducerTask); Assert.Same(actual, original.Action.ActualFullTask);
        Assert.Equal(returned.Id, original.ReturnedValue!.Id); Assert.True(original.ReturnObserved); Assert.NotNull(original.BookkeepingFailure);
        var posts = market.MarketSubmissions.Count; await market.SaveDraftCommand.ExecuteAsync(null);
        Assert.Equal(posts, market.MarketSubmissions.Count); Assert.NotNull(market.MarketCaptureFailure);
    }

    [AvaloniaFact] public async Task MarketClosedIntakeJoinsTheEnteredOriginalButCannotAdmitAnotherSave()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); FillMarket(market); var response = MarketResponse(); var started = PresentationSignal(); var calls = 0;
        http.Route = (request, _) => { if (!MarketListingRequest(request)) return null; calls++; started.TrySetResult(); return response.Task; };
        var actual = market.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(market.MarketSubmissions);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null, actual);
            market.CloseMarketMemoryInput();
            Assert.True(work.Recovery.TryGetOwnedInputStamp(out _)); Assert.Null(market.MarketClosedSnapshotFailure);
            market.Name = "Post-seal live text"; await market.SaveDraftCommand.ExecuteAsync(null);
            Assert.Equal(1, calls); Assert.False(actual.IsCompleted); Assert.Same(actual, work.ProducerTask);
            response.TrySetResult(PresentationJson(MarketReturned(session), PlatformJsonContext.Default.ListingDto)); await actual;
            Assert.True(work.ReturnObserved); Assert.Equal("Post-seal live text", market.Name); Assert.Null(market.Listing);
            Assert.Single(market.MarketSubmissions); Assert.Throws<InvalidOperationException>(() => work.Recovery.AcceptOwnedInput(MarketRawCopy(work.Values)));
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaFact] public async Task MarketOriginalWorkspaceSealClosesTheSameParticipantWithoutReplacingPendingWork()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http);
        using var main = await DepartureMainAsync(session, new DeparturePreferences());
        var market = main.Workspace!.Market; FillMarket(market);
        var original = market.MarketRecovery; var response = MarketResponse(); var started = PresentationSignal();
        http.Route = (request, _) => { if (!MarketListingRequest(request)) return null; started.TrySetResult(); return response.Task; };
        var actual = market.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(market.MarketSubmissions);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null, actual);
            main.Workspace.SealInteractiveAdmission();
            Assert.Same(original, work.Recovery); Assert.Same(actual, work.ProducerTask); Assert.False(actual.IsCompleted);
            Assert.Throws<InvalidOperationException>(() => original!.AcceptOwnedInput(MarketRawCopy(work.Values)));
            response.TrySetResult(PresentationJson(MarketReturned(session), PlatformJsonContext.Default.ListingDto)); await actual;
            Assert.True(work.ReturnObserved); Assert.Null(market.Listing); Assert.Same(actual, work.ProducerTask);
            Assert.False(original!.HasCurrentCheckpoint);
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [AvaloniaFact] public async Task HavenLegacySaveAndMarketJsonDraftsRemainIndependentOfTheNewMemoryParticipant()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "haven-memory-language.json")), false);
        FillHavenForSave(haven); haven.Name = "Nature draft";
        http.Route = (request, _) => request.RequestUri!.AbsolutePath == "/api/v1/app-services/places"
            ? R1130HavenSavedResponseAsync(request, session.CurrentProfile!.Id) : null;
        await haven.SaveDraftCommand.ExecuteAsync(null); Assert.Null(haven.MarketRecovery); Assert.Empty(haven.MarketSubmissions); Assert.NotNull(haven.Place);
        using var market = MarketEditor(session, review); FillMarket(market); market.ProofDescription = "Unfinished proof";
        var json = market.CaptureDraft(); Assert.Equal(market.Name, json["Name"]!.GetValue<string>());
        Assert.Equal("Unfinished proof", json["ProofDescription"]!.GetValue<string>());
        Assert.False(json.ContainsKey("producerTask")); Assert.False(json.ContainsKey("formRecovery"));
        market.ClearPrivateContext(); Assert.Equal("", market.Name);
        market.RestoreDraft(json); Assert.Equal(" Original listing ", market.Name); Assert.Equal("Unfinished proof", market.ProofDescription);
    }

    [AvaloniaTheory]
    [InlineData("name")] [InlineData("price")] [InlineData("proof-text")]
    public async Task MarketPendingEligibilityKeepsLaterScalarAndProofEditorInput(string field)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var listing = market.Listing!; var result = MarketEligibilityResult(listing); var started = PresentationSignal(); var response = MarketResponse();
        http.Route = (request, _) => MarketEligibilityRequest(request) ? Pending() : null;
        Task<HttpResponseMessage> Pending() { started.TrySetResult(); return response.Task; }
        var actual = market.LoadEligibilityCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (field == "name") market.Name = "Newest listing text";
            else if (field == "price") market.PriceText = "not-yet-a-price";
            else market.ProofDescription = "Uncommitted proof text";
            response.TrySetResult(PresentationJson(result, PlatformJsonContext.Default.ListingEligibilityDto)); await actual;
            Assert.Equal(field == "name" ? "Newest listing text" : listing.Title, market.Name);
            if (field == "price") Assert.Equal("not-yet-a-price", market.PriceText);
            if (field == "proof-text") Assert.Equal("Uncommitted proof text", market.ProofDescription);
            Assert.Empty(market.ListingProof); Assert.Null(market.Eligibility); Assert.True(market.HasDraft);
            Assert.Null(market.CaptureDraft()["proofRevision"]);
            var work = Assert.Single(market.MarketEligibilityReads);
            Assert.Same(actual, work.ProducerTask); Assert.True(work.ReturnObserved);
            Assert.Same(work.QueryTask!.Result, work.ReturnedValue); Assert.Equal(listing.Title, work.Values.Name);
            // Only a new explicit reload may accept proof against the now-frozen later input.
            http.Route = (request, _) => MarketEligibilityRequest(request)
                ? Task.FromResult(PresentationJson(result, PlatformJsonContext.Default.ListingEligibilityDto)) : null;
            await market.LoadEligibilityCommand.ExecuteAsync(null);
            Assert.Equal(2, market.MarketEligibilityReads.Count);
            Assert.Equal(result.Evidence[0].MediaId, Assert.Single(market.ListingProof).MediaId);
            if (field == "name") Assert.Equal("Newest listing text", market.Name);
            if (field == "price") Assert.Equal("not-yet-a-price", market.PriceText);
            if (field == "proof-text") Assert.Equal("Uncommitted proof text", market.ProofDescription);
            Assert.True(market.HasDraft);
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaTheory]
    [InlineData("scalar-aba")] [InlineData("proof-add")] [InlineData("proof-aba")]
    public async Task MarketPendingEligibilityFencesScalarAndProofEpochsEvenAfterA_B_A(string change)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var listing = market.Listing!; var result = MarketEligibilityResult(listing); var started = PresentationSignal(); var response = MarketResponse();
        http.Route = (request, _) => MarketEligibilityRequest(request) ? Pending() : null;
        Task<HttpResponseMessage> Pending() { started.TrySetResult(); return response.Task; }
        var actual = market.LoadEligibilityCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var local = new ListingEvidenceInput("local", Guid.NewGuid(), "New proof", DateTimeOffset.UtcNow, null);
            if (change == "scalar-aba") { market.Name = "Intermediate"; market.Name = listing.Title; }
            else { market.ListingProof.Add(local); if (change == "proof-aba") market.ListingProof.Remove(local); }
            response.TrySetResult(PresentationJson(result, PlatformJsonContext.Default.ListingEligibilityDto)); await actual;
            if (change == "proof-add") Assert.Same(local, Assert.Single(market.ListingProof)); else Assert.Empty(market.ListingProof);
            Assert.Null(market.Eligibility); Assert.Null(market.CaptureDraft()["proofRevision"]);
            Assert.True(Assert.Single(market.MarketEligibilityReads).ReturnObserved);
            Assert.Equal(listing.Title, market.Name);
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaTheory]
    [InlineData("reset")] [InlineData("profile-aba")] [InlineData("account-aba")]
    public async Task MarketPendingEligibilityCannotPublishAcrossOriginalEditorOrActorEpoch(string change)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var listing = market.Listing!; var result = MarketEligibilityResult(listing); var started = PresentationSignal(); var response = MarketResponse();
        http.Route = (request, _) => MarketEligibilityRequest(request) ? Pending() : null;
        Task<HttpResponseMessage> Pending() { started.TrySetResult(); return response.Task; }
        var actual = market.LoadEligibilityCommand.ExecuteAsync(null); var account = session.Account; var profile = session.CurrentProfile;
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (change == "reset") { market.ClearPrivateContext(); market.Listing = listing; market.EditSelectedCommand.Execute(null); }
            else if (change == "profile-aba") { session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = profile; }
            else { session.Account = account! with { DisplayName = "Intermediate authority" }; session.Account = account; }
            response.TrySetResult(PresentationJson(result, PlatformJsonContext.Default.ListingEligibilityDto)); await actual;
            Assert.Empty(market.ListingProof); Assert.Null(market.Eligibility); Assert.Null(market.CaptureDraft()["proofRevision"]);
            var work = Assert.Single(market.MarketEligibilityReads);
            Assert.True(work.ReturnObserved); Assert.Same(work.QueryTask!.Result, work.ReturnedValue);
            Assert.Same(account, work.OriginalAccount); Assert.Same(profile, work.OriginalProfile);
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaFact] public async Task MarketCleanEligibilityAcceptsRealProofAndAllowsTheOriginalNextSave()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var listing = market.Listing!; var result = MarketEligibilityResult(listing);
        http.Route = (request, _) => MarketEligibilityRequest(request)
            ? Task.FromResult(PresentationJson(result, PlatformJsonContext.Default.ListingEligibilityDto))
            : MarketListingRequest(request) ? R1130MarketSavedResponseAsync(request, session.CurrentProfile!.Id) : null;
        var actual = market.LoadEligibilityCommand.ExecuteAsync(null); await actual;
        var work = Assert.Single(market.MarketEligibilityReads);
        Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.CommandTask); Assert.Same(work.QueryTask!.Result, market.Eligibility);
        Assert.Same(work.ReturnedValue, work.InstalledResultAcknowledgement); Assert.NotNull(work.CleanQueryReturns);
        Assert.NotNull(work.ValidatedResultJson); Assert.NotNull(work.InstalledProofBaseline); Assert.False(work.ResponseRejected);
        Assert.Equal(result.Reason, market.Status); Assert.False(market.HasDraft);
        Assert.Equal(result.Evidence[0].MediaId, Assert.Single(market.ListingProof).MediaId);
        Assert.Equal(listing.Revision, market.CaptureDraft()["proofRevision"]!.GetValue<long>());
        await market.SaveDraftCommand.ExecuteAsync(null);
        var save = Assert.Single(market.MarketSubmissions); Assert.True(save.ReturnObserved);
        Assert.Equal(result.Evidence[0].MediaId, Assert.Single(save.ParsedRequest!.EligibilityEvidence).MediaId);
        Assert.Equal(listing.Revision, save.ParsedRequest.ExpectedRevision); Assert.False(market.HasDraft);
    }

    [AvaloniaFact] public async Task MarketDirtyEligibilityBaselineUsesCommittedScalarsAndLoadedServerProof()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var listing = market.Listing!; var result = MarketEligibilityResult(listing); market.Name = "New unsaved text";
        http.Route = (request, _) => MarketEligibilityRequest(request) ? Task.FromResult(PresentationJson(result, PlatformJsonContext.Default.ListingEligibilityDto)) : null;
        await market.LoadEligibilityCommand.ExecuteAsync(null);
        Assert.Equal("New unsaved text", market.Name); Assert.True(market.HasDraft);
        var baseline = System.Text.Json.Nodes.JsonNode.Parse(market.CaptureDraft()["saved"]!.GetValue<string>())!.AsArray();
        Assert.Equal(listing.Title, baseline[0]!.GetValue<string>());
        Assert.Equal(result.Evidence[0].MediaId.ToString(), baseline[17]!.AsArray()[1]!.GetValue<string>());
        market.Name = listing.Title; Assert.False(market.HasDraft); // Only the later scalar edit was unsaved.
    }

    [AvaloniaFact] public async Task MarketRestoredV1WithoutProofCountProvenanceKeepsItsExactBaseline()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var original = MarketEditor(session, review); PrepareMarketEligibilityEditor(original, session);
        var listing = original.Listing!; var draft = original.CaptureDraft(); var baseline = draft["saved"]!.GetValue<string>();
        using var restored = MarketEditor(session, review); restored.RestoreDraft(draft);
        var result = MarketEligibilityResult(listing);
        http.Route = (request, _) => MarketEligibilityRequest(request) ? Task.FromResult(PresentationJson(result, PlatformJsonContext.Default.ListingEligibilityDto)) : null;
        await restored.LoadEligibilityCommand.ExecuteAsync(null);
        Assert.Equal(baseline, restored.CaptureDraft()["saved"]!.GetValue<string>());
        Assert.Equal(1, restored.CaptureDraft()["version"]!.GetValue<int>()); Assert.True(restored.HasDraft);
        Assert.Equal(result.Evidence[0].MediaId, Assert.Single(restored.ListingProof).MediaId);
        Assert.Null(Assert.Single(restored.MarketEligibilityReads).InstalledResultAcknowledgement); // Original v1 proof baseline has no provenance.
        Assert.Equal(draft.Select(pair => pair.Key).OrderBy(key => key), restored.CaptureDraft().Select(pair => pair.Key).OrderBy(key => key));
    }

    [AvaloniaTheory]
    [InlineData("eligibility-changing")] [InlineData("eligibility-changed")] [InlineData("proof-clear")]
    public async Task MarketEligibilityPublicationCannotOverwriteReentrantInput(string point)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var result = MarketEligibilityResult(market.Listing!); var local = new ListingEvidenceInput("local", Guid.NewGuid(), "Reentrant proof", DateTimeOffset.UtcNow, null);
        http.Route = (request, _) => MarketEligibilityRequest(request) ? Task.FromResult(PresentationJson(result, PlatformJsonContext.Default.ListingEligibilityDto)) : null;
        PropertyChangingEventHandler changing = (_, args) => { if (point == "eligibility-changing" && args.PropertyName == nameof(market.Eligibility)) market.Name = "Reentrant text"; };
        PropertyChangedEventHandler changed = (_, args) => { if (point == "eligibility-changed" && args.PropertyName == nameof(market.Eligibility)) market.Name = "Reentrant text"; };
        System.Collections.Specialized.NotifyCollectionChangedEventHandler collection = (_, args) =>
        { if (point == "proof-clear" && args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) market.ListingProof.Add(local); };
        market.PropertyChanging += changing; market.PropertyChanged += changed; market.ListingProof.CollectionChanged += collection;
        try { await market.LoadEligibilityCommand.ExecuteAsync(null); }
        finally { market.PropertyChanging -= changing; market.PropertyChanged -= changed; market.ListingProof.CollectionChanged -= collection; }
        if (point == "proof-clear") Assert.Same(local, Assert.Single(market.ListingProof));
        else { Assert.Equal("Reentrant text", market.Name); Assert.Empty(market.ListingProof); }
        Assert.True(market.HasDraft); Assert.Null(market.CaptureDraft()["proofRevision"]);
        Assert.True(Assert.Single(market.MarketEligibilityReads).ReturnObserved);
        Assert.Null(Assert.Single(market.MarketEligibilityReads).InstalledResultAcknowledgement);
    }

    [AvaloniaFact] public async Task MarketEligibilityQueryFirstAndOriginalTasksSurviveARealReadFailure()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var original = new HttpRequestException("Original eligibility query");
        http.Route = (request, _) => MarketEligibilityRequest(request) ? Task.FromException<HttpResponseMessage>(original) : null;
        var actual = market.LoadEligibilityCommand.ExecuteAsync(null); await actual;
        var work = Assert.Single(market.MarketEligibilityReads);
        Assert.Same(actual, work.ProducerTask); Assert.Same(original, work.FirstFailure); Assert.Same(session.Client, work.FirstFailureReceiver);
        Assert.True(work.QueryTask!.IsFaulted); Assert.False(work.ReturnObserved); Assert.Empty(market.ListingProof);
        Assert.Same(original, work.OriginalQueryFailure); Assert.Null(work.QueryBindingFailure); Assert.Null(work.InstalledResultAcknowledgement);
        Assert.Null(work.QueryBindingReportingFailure); Assert.Null(work.OriginalQueryReportingFailure);
    }

    [AvaloniaFact] public async Task MarketEligibilityEpochIncludesFailedRawCaptureAndRestoredText()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var listing = market.Listing!; var started = PresentationSignal(); var response = MarketResponse();
        http.Route = (request, _) => MarketEligibilityRequest(request) ? Pending() : null;
        Task<HttpResponseMessage> Pending() { started.TrySetResult(); return response.Task; }
        var actual = market.LoadEligibilityCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            market.Name = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1);
            Assert.NotNull(market.MarketCaptureFailure); market.Name = listing.Title; Assert.Null(market.MarketCaptureFailure);
            response.TrySetResult(PresentationJson(MarketEligibilityResult(listing), PlatformJsonContext.Default.ListingEligibilityDto)); await actual;
            Assert.Equal(listing.Title, market.Name); Assert.Empty(market.ListingProof); Assert.Null(market.Eligibility);
            Assert.True(Assert.Single(market.MarketEligibilityReads).ReturnObserved);
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task MarketEligibilityBusyReentryCannotQueryTheOldInputOrActor(bool actor)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var calls = 0; http.Route = (request, _) => { if (MarketEligibilityRequest(request)) calls++; return null; };
        PropertyChangedEventHandler reentry = (_, args) =>
        {
            if (args.PropertyName != nameof(market.IsBusy) || !market.IsBusy) return;
            if (actor) { var original = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = original; }
            else market.Name = "Edited before query entry";
        };
        market.PropertyChanged += reentry;
        try { await market.LoadEligibilityCommand.ExecuteAsync(null); }
        finally { market.PropertyChanged -= reentry; }
        Assert.Equal(0, calls); var work = Assert.Single(market.MarketEligibilityReads);
        Assert.NotNull(work.ProducerTask); Assert.Null(work.QueryTask); Assert.False(work.ReturnObserved);
    }

    [AvaloniaTheory]
    [InlineData(false, "new")]
    [InlineData(false, "selected")]
    [InlineData(true, "same")]
    [InlineData(true, "other")]
    public async Task MarketPendingSaveCannotAdoptIdsOrBaselineIntoSameOwnerRestoredDraft(bool existing, string restoredEditor)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review);
        ListingDto? basis = null;
        if (existing)
        {
            PrepareMarketEligibilityEditor(market, session); basis = market.Listing!;
            http.Route = (request, _) => MarketEligibilityRequest(request)
                ? Task.FromResult(PresentationJson(MarketEligibilityResult(basis), PlatformJsonContext.Default.ListingEligibilityDto)) : null;
            await market.LoadEligibilityCommand.ExecuteAsync(null);
            market.Description = "Old submitted edit";
        }
        else FillMarket(market);
        var response = MarketResponse(); var started = PresentationSignal(); ListingInput? sent = null; var calls = 0;
        var returned = MarketReturned(session) with { Id = basis?.Id ?? Guid.NewGuid(), Revision = (basis?.Revision ?? 0) + 1 };
        http.Route = (request, ct) => MarketListingRequest(request) ? Send(request, ct) : null;
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            calls++; Assert.Equal(existing ? HttpMethod.Put : HttpMethod.Post, request.Method);
            Assert.Equal(existing ? $"/api/v1/app-services/listings/{basis!.Id:D}" : "/api/v1/app-services/listings", request.RequestUri!.AbsolutePath);
            sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.ListingInput);
            started.TrySetResult(); return await response.Task;
        }
        var actual = market.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(market.MarketSubmissions); var originalRecovery = work.Recovery;
            var originalSelected = market.Listing;
            using var restoredSource = MarketEditor(session, review);
            Guid? restoredId = null; long? restoredRevision = null;
            if (restoredEditor == "new") FillMarket(restoredSource);
            else
            {
                var restoredBasis = MarketReturned(session) with { Id = restoredEditor == "same" ? basis!.Id : Guid.NewGuid(),
                    Revision = restoredEditor == "same" ? basis!.Revision : 31, Title = "Restored committed listing",
                    Description = "Restored committed description", Price = 23.5m, Tags = ["restored-basis"],
                    Product = new("Restored product", "Restored species", "Restored registration") };
                restoredSource.Listing = restoredBasis; restoredSource.EditSelectedCommand.Execute(null);
                restoredId = restoredBasis.Id; restoredRevision = restoredBasis.Revision;
            }
            restoredSource.Name = "Restored unsent listing"; restoredSource.PriceText = "unfinished price";
            restoredSource.ProofDescription = "Restored uncommitted proof editor";
            var proof = new ListingEvidenceInput("local restored proof", Guid.NewGuid(), "Restored proof", DateTimeOffset.UtcNow, null);
            restoredSource.ListingProof.Add(proof);
            var snapshot = restoredSource.CaptureDraft(); market.RestoreDraft(snapshot);
            var expectedDraft = market.CaptureDraft().ToJsonString(); var restoredRecovery = market.MarketRecovery!;
            var restoredCurrent = MarketStamp(restoredRecovery); var restoredRaw = MarketCurrentValues(market, restoredRecovery);
            Assert.Equal(snapshot.ToJsonString(), expectedDraft); Assert.NotSame(originalRecovery, restoredRecovery);
            Assert.Equal(restoredId, restoredRaw.EditingId); Assert.Equal(restoredRevision, restoredRaw.Revision);
            Assert.Equal("Restored unsent listing", restoredRaw.Name); Assert.Equal("unfinished price", restoredRaw.PriceText);
            Assert.Equal(proof.MediaId, Assert.Single(restoredRaw.Proof)!.MediaId);
            Assert.True(market.HasDraft); Assert.Throws<InvalidOperationException>(() => originalRecovery.AcceptOwnedInput(MarketRawCopy(work.Values)));
            response.TrySetResult(PresentationJson(returned, PlatformJsonContext.Default.ListingDto)); await actual;
            Assert.Equal(work.Values.Name, sent!.Title); Assert.Equal(work.Values.Revision, sent.ExpectedRevision);
            Assert.Equal(work.Values.Description, sent.Description);
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
            Assert.Same(await work.SendTask!, work.ReturnedValue); Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue);
            Assert.True(work.ReturnObserved); Assert.Equal(returned.Id, work.ReturnedValue!.Id); Assert.Null(work.FirstFailure);
            Assert.Equal(expectedDraft, market.CaptureDraft().ToJsonString()); Assert.Same(originalSelected, market.Listing);
            Assert.Same(restoredRecovery, market.MarketRecovery);
            AssertMarketValues(restoredRaw, MarketCurrentValues(market, restoredRecovery));
            Assert.Equal(restoredCurrent.InputVersion, MarketStamp(restoredRecovery).InputVersion);
            ReadMarketCurrent(market, restoredRecovery, current => Assert.Empty(current.ImmutablePayload.Submissions));
            Assert.Equal(proof.MediaId, Assert.Single(market.ListingProof).MediaId); Assert.True(market.HasDraft);
            Assert.Equal(1, calls); Assert.Single(market.MarketSubmissions); Assert.False(market.IsBusy);
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarketPendingEligibilityCannotReplaceSameOwnerRestoredProofAndEditor(bool sameId)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var basis = market.Listing!; var result = MarketEligibilityResult(basis);
        var response = MarketResponse(); var started = PresentationSignal(); var calls = 0;
        http.Route = (request, _) => MarketEligibilityRequest(request) ? Read(request) : null;
        Task<HttpResponseMessage> Read(HttpRequestMessage request)
        {
            calls++; Assert.Equal($"/api/v1/app-services/listings/{basis.Id:D}/eligibility", request.RequestUri!.AbsolutePath);
            started.TrySetResult(); return response.Task;
        }
        var actual = market.LoadEligibilityCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(market.MarketEligibilityReads); var originalRecovery = work.Recovery;
            using var restoredSource = MarketEditor(session, review);
            var restoredBasis = basis with { Id = sameId ? basis.Id : Guid.NewGuid(), Title = "Restored committed listing" };
            restoredSource.Listing = restoredBasis; restoredSource.EditSelectedCommand.Execute(null);
            restoredSource.Name = "Restored unsent scalar"; restoredSource.ProofDescription = "Restored proof editor";
            var proof = new ListingEvidenceInput("local restored proof", Guid.NewGuid(), "Restored proof", DateTimeOffset.UtcNow, null);
            restoredSource.ListingProof.Add(proof);
            var snapshot = restoredSource.CaptureDraft(); market.RestoreDraft(snapshot);
            var expectedDraft = market.CaptureDraft().ToJsonString(); var restoredRecovery = market.MarketRecovery!;
            var restoredCurrent = MarketStamp(restoredRecovery); var restoredRaw = MarketCurrentValues(market, restoredRecovery);
            Assert.Equal(snapshot.ToJsonString(), expectedDraft); Assert.NotSame(originalRecovery, restoredRecovery);
            Assert.Equal(restoredBasis.Id, restoredRaw.EditingId); Assert.Equal(restoredBasis.Revision, restoredRaw.Revision);
            Assert.Throws<InvalidOperationException>(() => originalRecovery.AcceptOwnedInput(MarketRawCopy(work.Values)));
            response.TrySetResult(PresentationJson(result, PlatformJsonContext.Default.ListingEligibilityDto)); await actual;
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
            Assert.Same(await work.QueryTask!, work.ReturnedValue); Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue);
            Assert.True(work.ReturnObserved); Assert.Equal(basis.Id, work.ReturnedValue!.ListingId); Assert.Null(work.FirstFailure);
            Assert.Equal(expectedDraft, market.CaptureDraft().ToJsonString()); Assert.Same(basis, market.Listing);
            Assert.Null(market.Eligibility); Assert.Equal(proof.MediaId, Assert.Single(market.ListingProof).MediaId);
            Assert.Same(restoredRecovery, market.MarketRecovery);
            AssertMarketValues(restoredRaw, MarketCurrentValues(market, restoredRecovery));
            Assert.Equal(restoredCurrent.InputVersion, MarketStamp(restoredRecovery).InputVersion);
            ReadMarketCurrent(market, restoredRecovery, current => Assert.Empty(current.ImmutablePayload.Submissions));
            Assert.True(market.HasDraft); Assert.False(market.IsBusy); Assert.Equal(1, calls);
            Assert.Single(market.MarketEligibilityReads); Assert.Empty(market.MarketSubmissions);
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaTheory]
    [InlineData("1.230000000000000000000000000001")]
    [InlineData("0.000000000000000000000000000001")]
    [InlineData("-0.000000000000000000000000000001")]
    [InlineData("99999999999999.000000000000000000000001")]
    [InlineData("99999999999999.01")]
    public async Task MarketOriginalOverprecisionPriceIsRetainedWithoutSendingRoundedValue(string price)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); FillMarket(market); market.PriceText = price;
        var posts = 0; http.Route = (request, _) => { if (MarketListingRequest(request)) posts++; return null; };

        await market.SaveDraftCommand.ExecuteAsync(null);

        var work = Assert.Single(market.MarketSubmissions);
        Assert.Equal(price, work.Values.PriceText); Assert.Equal(price, market.PriceText);
        Assert.IsType<ArgumentException>(work.FirstFailure); Assert.Null(work.ParsedRequest); Assert.Null(work.SendTask);
        Assert.False(work.ReturnObserved); Assert.Equal(0, posts); Assert.True(market.HasDraft);
    }

    [AvaloniaTheory]
    [InlineData("en-IN", "1,23,456.7800", "123456.7800")]
    [InlineData("de-DE", "1.234,5000", "1234.5000")]
    [InlineData("fr-FR", "1\u202f234,50", "1234.50")]
    [InlineData("en-US", "  +1,234.5000 ", "1234.5000")]
    public async Task MarketExactPriceUsesOriginalRegionalCultureAndRawInputAcrossBusyEdits(string culture, string price, string expected)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        var locale = new AppLocaleService(Path.Combine(_directory, "market-exact-price-language.json"));
        await locale.SaveAsync(locale.Preferences with { FormattingCulture = culture });
        using var market = new DiscoveryViewModel(session, review, locale, true); FillMarketForSave(market); market.PriceText = price;
        ListingInput? sent = null; var posts = 0;
        http.Route = (request, ct) => MarketListingRequest(request) ? Receive(request, ct) : null;
        async Task<HttpResponseMessage> Receive(HttpRequestMessage request, CancellationToken ct)
        {
            posts++;
            sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.ListingInput);
            return PresentationJson(R1130MarketSavedDto(sent!, session.CurrentProfile!.Id, Guid.NewGuid(), 1), PlatformJsonContext.Default.ListingDto);
        }
        PropertyChangedEventHandler edit = (_, args) =>
        {
            if (args.PropertyName != nameof(market.IsBusy) || !market.IsBusy) return;
            var original = Assert.Single(market.MarketSubmissions);
            Assert.Equal(culture, original.OriginalNumberCulture.Name);
            Assert.True(original.OriginalNumberCulture.IsReadOnly);
            market.PriceText = "Later unfinished price";
        };
        var ambient = CultureInfo.CurrentCulture;
        market.PropertyChanged += edit;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            await market.SaveDraftCommand.ExecuteAsync(null);
            var work = Assert.Single(market.MarketSubmissions);
            Assert.Equal(price, work.Values.PriceText);
            Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), sent!.Price);
            Assert.Equal(decimal.GetBits(decimal.Parse(expected, CultureInfo.InvariantCulture)), decimal.GetBits(sent.Price!.Value));
            Assert.True(work.ReturnObserved); Assert.Equal(1, posts);
            Assert.Equal("Later unfinished price", market.PriceText); Assert.True(market.HasDraft);
        }
        finally { CultureInfo.CurrentCulture = ambient; market.PropertyChanged -= edit; }
    }

    private static bool MarketEligibilityRequest(HttpRequestMessage request) => request.Method == HttpMethod.Get
        && request.RequestUri!.AbsolutePath.StartsWith("/api/v1/app-services/listings/", StringComparison.Ordinal)
        && request.RequestUri.AbsolutePath.EndsWith("/eligibility", StringComparison.Ordinal);
    private static void PrepareMarketEligibilityEditor(DiscoveryViewModel market, CloudSessionViewModel session)
    {
        market.Listing = MarketReturnedForSave(session) with { Title = "Committed listing", Description = "Committed description",
            Price = 12.5m, Tags = ["baseline"], Product = new("Committed product", "Committed species", "Committed registration") };
        market.EditSelectedCommand.Execute(null); Assert.False(market.HasDraft);
    }
    private static ListingEligibilityDto MarketEligibilityResult(ListingDto listing) => new(listing.Id, listing.Revision,
        "eligible", "Actual server policy reason", "policy", "1", ["owner-proof"],
        [new(Guid.NewGuid(), "owner-proof", Guid.NewGuid(), "Accepted server proof", DateTimeOffset.UtcNow, null)], []);

    private DiscoveryViewModel MarketEditor(CloudSessionViewModel session, ActionReviewViewModel review, long maximumVersion = long.MaxValue) =>
        new(session, review, new AppLocaleService(Path.Combine(_directory, "market-memory-language.json")), true, null, maximumVersion);
    // Positive fixture setup only. Raw/invalid helpers below remain deliberately literal.
    private static void FillMarketForSave(DiscoveryViewModel market)
    { FillMarket(market); market.Category = "supplies"; market.Region = "Original region"; }
    private static ListingDto MarketReturnedForSave(CloudSessionViewModel session) => R1130MarketSavedDto(
        new ListingInput("Original listing", "Original description", "supplies", "IN", "Original region", 12.50m,
            "INR", "en", ["alpha", "beta"]) { Product = new("Original product", "Original species", "Original registration") },
        session.CurrentProfile!.Id, Guid.NewGuid(), 1);
    private static ListingDto MarketReply(DiscoveryViewModel.MarketListingSubmission work, Guid? createdId = null) =>
        R1130MarketSavedDto(work.ParsedRequest!, work.OriginalProfile!.Id, work.Values.EditingId ?? createdId ?? Guid.NewGuid(),
            work.Values.EditingId is null ? 1 : checked(work.ParsedRequest!.ExpectedRevision!.Value + 1));
    private static void FillMarket(DiscoveryViewModel market)
    {
        market.NewDraft(); market.Name = " Original listing "; market.Description = "Original description";
        market.PriceText = "12.50"; market.Tags = " alpha, beta "; market.ProductName = "Original product";
        market.ScientificName = "Original species"; market.RegulatoryIdentifier = "Original registration";
    }
    private static bool MarketListingRequest(HttpRequestMessage request) => request.Method != HttpMethod.Get
        && request.RequestUri!.AbsolutePath.StartsWith("/api/v1/app-services/listings", StringComparison.Ordinal);
    private static ListingDto MarketReturned(CloudSessionViewModel session) => new()
    { Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id, Revision = 1, Title = "Original listing", Status = "draft" };
    private static TaskCompletionSource<HttpResponseMessage> MarketResponse() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static MarketListingRawForm MarketRaw(string? text, IEnumerable<ListingEvidenceInput>? proof = null, MediaDto? upload = null) =>
        new(text, text, "unknown category", "wrong country", "region", text, "wrong currency", text, "unknown availability",
            text, text, text, "unknown proof", text, text, text, true, Guid.Empty, -1, -2,
            new(Guid.Empty, Guid.Empty, "invalid gateway", -5, -6, -7, "invalid culture", "invalid language"), proof ?? [], upload);
    private static Innvt.Framework.Core.Recovery.FormRecoverySession<MarketListingRawForm>.OwnedInputStamp MarketStamp(
        Innvt.Framework.Core.Recovery.FormRecoverySession<MarketListingRawForm> recovery)
    { Assert.True(recovery.TryGetOwnedInputStamp(out var stamp)); return stamp!; }
    private static DiscoveryViewModel.MarketDraftValues MarketValueCopy(MarketListingRawForm r) => new(r.Name, r.Description,
        r.Category, r.CountryCode, r.Region, r.PriceText, r.Currency, r.Tags, r.Availability, r.ProductName,
        r.ScientificName, r.RegulatoryIdentifier, r.ProofKind, r.ProofDescription, r.ProofObservedUtc, r.ProofExpiresUtc,
        r.IsEditing, r.EditingId, r.Revision, r.ProofRevision,
        new(r.Context.AccountId, r.Context.ProfileId, r.Context.Gateway, r.Context.ContextVersion, r.Context.EditorGeneration,
            r.Context.ActorPublicationRevision, r.Context.NumberCulture, r.Context.ContentLanguage),
        Array.AsReadOnly(r.Proof.Select(p => p is null ? null : new MarketListingProofFacts(p.Kind, p.MediaId, p.Description,
            p.ObservedAtUtc, p.ExpiresAtUtc)).ToArray()),
        r.UploadedProof is not { } u ? null : new(u.Id, u.Revision, u.FileName, u.ContentType, u.SizeBytes, u.Url, u.Status, u.PosterUrl,
            u.Renditions is null ? null : Array.AsReadOnly(u.Renditions.Select(p => p is null ? null
                : new MediaRenditionDto(p.Kind, p.Url, p.ContentType, p.Width, p.Height, p.Bitrate)).ToArray()),
            u.Captions is null ? null : Array.AsReadOnly(u.Captions.Select(p => p is null ? null
                : new CaptionDto(p.Language, p.Quality, p.Url, p.TranscriptUrl) { Id = p.Id, Status = p.Status, SourceRevision = p.SourceRevision }).ToArray())),
        r.SelectedProof is not { } s ? null : new(s.Kind, s.MediaId, s.Description, s.ObservedAtUtc, s.ExpiresAtUtc));
    private static MarketListingRawForm MarketRawCopy(DiscoveryViewModel.MarketDraftValues r) => new(r.Name, r.Description,
        r.Category, r.CountryCode, r.Region, r.PriceText, r.Currency, r.Tags, r.Availability, r.ProductName,
        r.ScientificName, r.RegulatoryIdentifier, r.ProofKind, r.ProofDescription, r.ProofObservedUtc, r.ProofExpiresUtc,
        r.IsEditing, r.EditingId, r.Revision, r.ProofRevision,
        new(r.Context.AccountId, r.Context.ProfileId, r.Context.Gateway, r.Context.ContextVersion, r.Context.EditorGeneration,
            r.Context.ActorPublicationRevision, r.Context.NumberCulture, r.Context.ContentLanguage),
        r.Proof.Select(p => p is null ? null! : new ListingEvidenceInput(p.Kind!, p.MediaId, p.Description!, p.ObservedAtUtc, p.ExpiresAtUtc)),
        r.UploadedProof is not { } u ? null : new MediaDto { Id = u.Id, Revision = u.Revision, FileName = u.FileName!, ContentType = u.ContentType!,
            SizeBytes = u.SizeBytes, Url = u.Url!, Status = u.Status!, PosterUrl = u.PosterUrl,
            Renditions = u.Renditions?.Select(p => p is null ? null! : new MediaRenditionDto(p.Kind, p.Url, p.ContentType, p.Width, p.Height, p.Bitrate)).ToArray()!,
            Captions = u.Captions?.Select(p => p is null ? null! : new CaptionDto(p.Language, p.Quality, p.Url, p.TranscriptUrl)
                { Id = p.Id, Status = p.Status, SourceRevision = p.SourceRevision }).ToArray()! },
        r.SelectedProof is not { } s ? null : new(s.Kind!, s.MediaId, s.Description!, s.ObservedAtUtc, s.ExpiresAtUtc));
    private static void ReadMarketCurrent(DiscoveryViewModel editor,
        Innvt.Framework.Core.Recovery.FormRecoverySession<MarketListingRawForm> recovery,
        Action<Innvt.Framework.Abstractions.Recovery.FormRecoverySnapshot<MarketListingRawForm>> assertion)
    {
        var reader = new object(); Assert.True(recovery.TryBorrowCurrentSnapshot(editor, reader, out var borrow));
        try { assertion(borrow!.Snapshot); }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception later) { throw new AggregateException(error, later); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, editor, reader));
    }
    private static DiscoveryViewModel.MarketDraftValues MarketCurrentValues(DiscoveryViewModel editor,
        Innvt.Framework.Core.Recovery.FormRecoverySession<MarketListingRawForm> recovery)
    {
        DiscoveryViewModel.MarketDraftValues? values = null;
        ReadMarketCurrent(editor, recovery, snapshot => values = MarketValueCopy(snapshot.ImmutablePayload.ImmutableRawInput));
        return values!;
    }
    private static void AssertMarketValues(DiscoveryViewModel.MarketDraftValues expected, DiscoveryViewModel.MarketDraftValues actual)
    {
        Assert.Equal(expected with { Proof = actual.Proof, UploadedProof = actual.UploadedProof, SelectedProof = actual.SelectedProof }, actual);
        Assert.Equal(expected.Proof.Count, actual.Proof.Count);
        for (var i = 0; i < expected.Proof.Count; i++) AssertMarketProof(expected.Proof[i], actual.Proof[i]);
        AssertMarketProof(expected.SelectedProof, actual.SelectedProof);
        if (expected.UploadedProof is not { } u) { Assert.Null(actual.UploadedProof); return; }
        var v = Assert.IsType<DiscoveryViewModel.MarketUploadValues>(actual.UploadedProof);
        Assert.Equal(u with { Renditions = v.Renditions, Captions = v.Captions }, v);
        if (u.Renditions is null) Assert.Null(v.Renditions); else { Assert.NotNull(v.Renditions); Assert.Equal(u.Renditions, v.Renditions); }
        if (u.Captions is null) Assert.Null(v.Captions); else { Assert.NotNull(v.Captions); Assert.Equal(u.Captions, v.Captions); }
    }
    private static void AssertMarketProof(MarketListingProofFacts? expected, MarketListingProofFacts? actual)
    {
        if (expected is null) { Assert.Null(actual); return; }
        Assert.NotNull(actual); Assert.Equal(expected, actual);
        Assert.Equal(expected.ObservedAtUtc.Ticks, actual.ObservedAtUtc.Ticks); Assert.Equal(expected.ObservedAtUtc.Offset, actual.ObservedAtUtc.Offset);
        Assert.Equal(expected.ExpiresAtUtc?.Ticks, actual.ExpiresAtUtc?.Ticks); Assert.Equal(expected.ExpiresAtUtc?.Offset, actual.ExpiresAtUtc?.Offset);
    }
    private static void AssertMarketCapturedValues(DiscoveryViewModel editor, DiscoveryViewModel.MarketCapturePrefix prefix)
    {
        Assert.True(prefix.InputReadReturned); Assert.Null(prefix.InputReadBorrow); Assert.Null(prefix.InputReadFailure);
        var receiver = new object(); var recovery = prefix.Recovery;
        Assert.True(recovery.TryBorrowCapturedSnapshot(prefix.Action!, editor, receiver, out var borrow));
        try
        {
            Assert.Equal(prefix.InputStamp.InputVersion, borrow!.Snapshot.InputVersion);
            var raw = borrow.Snapshot.ImmutablePayload.ImmutableRawInput;
            AssertMarketValues(prefix.Values, MarketValueCopy(raw));
            Assert.NotSame(raw.Context, prefix.Values.Context); Assert.NotSame(raw.Proof, prefix.Values.Proof);
            for (var i = 0; i < raw.Proof.Count; i++) if (raw.Proof[i] is not null) Assert.NotSame(raw.Proof[i], prefix.Values.Proof[i]);
            if (raw.SelectedProof is not null) Assert.NotSame(raw.SelectedProof, prefix.Values.SelectedProof);
            if (raw.UploadedProof is not null)
            {
                Assert.NotSame(raw.UploadedProof, prefix.Values.UploadedProof);
                if (raw.UploadedProof.Renditions is not null)
                {
                    Assert.NotSame(raw.UploadedProof.Renditions, prefix.Values.UploadedProof!.Renditions);
                    for (var i = 0; i < raw.UploadedProof.Renditions.Count; i++) if (raw.UploadedProof.Renditions[i] is not null)
                        Assert.NotSame(raw.UploadedProof.Renditions[i], prefix.Values.UploadedProof.Renditions![i]);
                }
                if (raw.UploadedProof.Captions is not null)
                {
                    Assert.NotSame(raw.UploadedProof.Captions, prefix.Values.UploadedProof!.Captions);
                    for (var i = 0; i < raw.UploadedProof.Captions.Count; i++) if (raw.UploadedProof.Captions[i] is not null)
                        Assert.NotSame(raw.UploadedProof.Captions[i], prefix.Values.UploadedProof.Captions![i]);
                }
            }
        }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, receiver, error); }
            catch (Exception later) { throw new AggregateException(error, later); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, editor, receiver));
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net.Http.Json;
using System.Text;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Avalonia.Headless.XUnit;

namespace Aquavelle.UI.Tests.Features.Connected;

// Existing CloudSessionTests/Gateway and real generated Market commands. Authored UNRUN.
// Synthetic results establish no real eligibility, market permission, commit or native cleanup.
public sealed partial class CloudSessionTests
{
    // R1211/R1212: actual Product capture/body/return paths; maintained source definitions remain UNRUN.
    [AvaloniaTheory]
    [InlineData(true, "account")] [InlineData(true, "profile")]
    [InlineData(false, "account")] [InlineData(false, "profile")]
    public async Task OwnedDiscoveryActorOnlyAbaChangesHistoryUseWithoutReplacingItsRawEditor(bool marketKind, string actor)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var account = session.Account!; var profile = session.CurrentProfile!; using var review = new ActionReviewViewModel(session);
        using var editor = marketKind ? MarketEditor(session, review) : HavenEditor(session, review);
        if (marketKind) R1130FillMarket(editor); else R1130FillHaven(editor);
        var id = Guid.NewGuid(); var sends = 0;
        http.Route = (request, _) =>
        {
            if (marketKind ? !MarketListingRequest(request) : !HavenSaveRequest(request)) return null;
            sends++; return marketKind ? R1130MarketSavedResponseAsync(request, profile.Id, createdId: id)
                : R1130HavenSavedResponseAsync(request, profile.Id, createdId: id);
        };
        for (var i = 0; i < 3; i++) { editor.Name = "actual history " + i; await editor.SaveDraftCommand.ExecuteAsync(null); }
        var draft = editor.CaptureDraft().ToJsonString();
        if (marketKind)
        {
            var previous = editor.MarketRecovery!; var values = MarketCurrentValues(editor, previous);
            var scope = editor.MarketRetentionScope; var charges = scope.ChargedCustodyFrames; var held = editor.MarketSubmissions.ToArray();
            Assert.Equal(1, scope.AcknowledgedHistoryCount); ReadMarketCurrent(editor, previous, current => Assert.Single(current.ImmutablePayload.Submissions));
            if (actor == "account") { session.Account = account with { AccountId = Guid.NewGuid() }; session.Account = account; }
            else { session.CurrentProfile = profile with { Id = Guid.NewGuid() }; session.CurrentProfile = profile; }
            Assert.Equal(draft, editor.CaptureDraft().ToJsonString()); Assert.NotSame(previous, editor.MarketRecovery);
            Assert.False(previous.TryGetOwnedInputStamp(out _)); Assert.Same(scope, editor.MarketRetentionScope);
            Assert.Equal(charges, scope.ChargedCustodyFrames); Assert.Equal(1, scope.AcknowledgedHistoryCount);
            Assert.Equal(values.Context.EditorGeneration, MarketCurrentValues(editor, editor.MarketRecovery!).Context.EditorGeneration);
            ReadMarketCurrent(editor, editor.MarketRecovery!, current => Assert.Empty(current.ImmutablePayload.Submissions));
            Assert.All(held, work => { Assert.Contains(editor.MarketSubmissions, row => ReferenceEquals(row, work)); AssertMarketCapturedValues(editor, work.CapturePrefix); });
        }
        else
        {
            var previous = editor.HavenRecovery!; var values = HavenCurrentValues(editor, previous);
            var scope = editor.HavenRetentionScope; var charges = scope.ChargedCustodyFrames; var held = editor.HavenSubmissions.ToArray();
            Assert.Equal(1, scope.AcknowledgedHistoryCount); ReadHavenCurrent(editor, previous, current => Assert.Single(current.ImmutablePayload.Submissions));
            if (actor == "account") { session.Account = account with { AccountId = Guid.NewGuid() }; session.Account = account; }
            else { session.CurrentProfile = profile with { Id = Guid.NewGuid() }; session.CurrentProfile = profile; }
            Assert.Equal(draft, editor.CaptureDraft().ToJsonString()); Assert.NotSame(previous, editor.HavenRecovery);
            Assert.False(previous.TryGetOwnedInputStamp(out _)); Assert.Same(scope, editor.HavenRetentionScope);
            Assert.Equal(charges, scope.ChargedCustodyFrames); Assert.Equal(1, scope.AcknowledgedHistoryCount);
            Assert.Equal(values.Context.EditorGeneration, HavenCurrentValues(editor, editor.HavenRecovery!).Context.EditorGeneration);
            ReadHavenCurrent(editor, editor.HavenRecovery!, current => Assert.Empty(current.ImmutablePayload.Submissions));
            Assert.All(held, work => { Assert.Contains(editor.HavenSubmissions, row => ReferenceEquals(row, work)); AssertHavenCapturedValues(editor, work); });
        }
        Assert.Equal(3, sends);
    }

    [AvaloniaTheory]
    [InlineData(true, "account")] [InlineData(true, "profile")]
    [InlineData(false, "account")] [InlineData(false, "profile")]
    public async Task OwnedDiscoveryRawCopyFailureAfterActorAbaNeverSubmitsThePreviousDomainValues(bool marketKind, string actor)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var account = session.Account!; var profile = session.CurrentProfile!; using var review = new ActionReviewViewModel(session);
        using var editor = marketKind ? MarketEditor(session, review) : HavenEditor(session, review);
        if (marketKind) R1130FillMarket(editor); else R1130FillHaven(editor);
        var original = new HttpRequestException("Original unknown Discovery save");
        http.Route = (_, _) => Task.FromException<HttpResponseMessage>(original); await editor.SaveDraftCommand.ExecuteAsync(null);
        var oldMarket = editor.MarketRecovery; var oldHaven = editor.HavenRecovery;
        var scope = marketKind ? editor.MarketRetentionScope : editor.HavenRetentionScope; var charge = scope.ChargedCustodyFrames;
        var invalid = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1); editor.Name = invalid;
        if (actor == "account") { session.Account = account with { AccountId = Guid.NewGuid() }; session.Account = account; }
        else { session.CurrentProfile = profile with { Id = Guid.NewGuid() }; session.CurrentProfile = profile; }
        var sends = 0; http.Route = (_, _) => { sends++; throw new InvalidOperationException("No fallback send is permitted"); };
        await editor.SaveDraftCommand.ExecuteAsync(null); Assert.Equal(0, sends); Assert.Same(invalid, editor.Name);
        Assert.Equal(charge, scope.ChargedCustodyFrames);
        if (marketKind)
        {
            var work = Assert.Single(editor.MarketSubmissions); Assert.Same(original, work.FirstFailure);
            Assert.IsType<ArgumentException>(editor.MarketCaptureFailure); Assert.Same(oldMarket, editor.MarketRecovery);
            editor.Name = "valid new actor listing"; Assert.NotSame(oldMarket, editor.MarketRecovery);
            Assert.False(oldMarket!.TryGetOwnedInputStamp(out _)); ReadMarketCurrent(editor, editor.MarketRecovery!, current => Assert.Empty(current.ImmutablePayload.Submissions));
            AssertMarketCapturedValues(editor, work.CapturePrefix); Assert.Same(original, work.FirstFailure); Assert.False(work.Action.IsExplicitlyRetired);
        }
        else
        {
            var work = Assert.Single(editor.HavenSubmissions); Assert.Same(original, work.FirstFailure);
            Assert.IsType<ArgumentException>(editor.HavenCaptureFailure); Assert.Same(oldHaven, editor.HavenRecovery);
            editor.Name = "valid new actor place"; Assert.NotSame(oldHaven, editor.HavenRecovery);
            Assert.False(oldHaven!.TryGetOwnedInputStamp(out _)); ReadHavenCurrent(editor, editor.HavenRecovery!, current => Assert.Empty(current.ImmutablePayload.Submissions));
            AssertHavenCapturedValues(editor, work); Assert.Same(original, work.FirstFailure); Assert.False(work.Action.IsExplicitlyRetired);
        }
        Assert.Equal(charge, scope.ChargedCustodyFrames);
    }

    [AvaloniaFact]
    public async Task OwnedMarketCapturedValuesCopySelectedProofUploadNullsAndTimestampRepresentationBeforeBusy()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); FillMarket(market);
        var observed = new DateTimeOffset(2026, 10, 28, 7, 30, 0, TimeSpan.FromHours(5.5)).AddTicks(7);
        var proof = new ListingEvidenceInput("original", Guid.NewGuid(), "  exact proof  ", observed, observed.AddTicks(13));
        market.ListingProof.Add(proof); market.SelectedProof = proof;
        var renditions = new MediaRenditionDto[] { new("source", "original", "bad/type", -1, null, null), null! };
        var captions = new CaptionDto[] { new("unknown", "unknown", "original", null) { Id = Guid.NewGuid(), Status = "pending", SourceRevision = -3 }, null! };
        var upload = new MediaDto { Id = proof.MediaId, Revision = -2, FileName = "  copied  ", Status = "processing", Renditions = renditions, Captions = captions };
        market.UploadedProof = upload; var checkedAtEntry = false;
        http.Route = (request, _) => MarketListingRequest(request) ? R1130MarketSavedResponseAsync(request, session.CurrentProfile!.Id) : null;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (args.PropertyName != nameof(market.IsBusy) || market.IsBusy) return;
            checkedAtEntry = true; var work = Assert.Single(market.MarketSubmissions); AssertMarketCapturedValues(market, work.CapturePrefix);
            renditions[0] = renditions[0] with { Url = "later" }; captions[0] = captions[0] with { Language = "later" };
        };
        market.PropertyChanging += changing;
        try { await market.SaveDraftCommand.ExecuteAsync(null); }
        finally { market.PropertyChanging -= changing; }
        var captured = Assert.Single(market.MarketSubmissions).Values; Assert.True(checkedAtEntry);
        Assert.Equal(observed.Ticks, captured.SelectedProof!.ObservedAtUtc.Ticks); Assert.Equal(observed.Offset, captured.SelectedProof.ObservedAtUtc.Offset);
        Assert.Equal(observed.AddTicks(13).Ticks, captured.Proof[0]!.ExpiresAtUtc!.Value.Ticks);
        Assert.Equal(observed.Offset, captured.Proof[0]!.ExpiresAtUtc!.Value.Offset);
        Assert.Equal("original", captured.UploadedProof!.Renditions![0]!.Url); Assert.Null(captured.UploadedProof.Renditions[1]);
        Assert.Equal("unknown", captured.UploadedProof.Captions![0]!.Language); Assert.Null(captured.UploadedProof.Captions[1]);
        Assert.Equal(-3, captured.UploadedProof.Captions[0]!.SourceRevision); Assert.Equal("processing", captured.UploadedProof.Status);
    }

    [AvaloniaFact]
    public async Task OwnedHavenCapturedCoordinatesKeepSignedZeroNanPayloadAndEvidenceOffsetBeforeProducer()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review);
        var latitude = BitConverter.Int64BitsToDouble(unchecked((long)0x7ff8000000000042UL));
        var longitude = BitConverter.Int64BitsToDouble(unchecked((long)0x8000000000000000UL));
        var time = new DateTimeOffset(2026, 10, 28, 7, 30, 0, TimeSpan.FromHours(5.5)).AddTicks(7);
        var place = ResourcePlace(session.CurrentProfile!.Id) with { Latitude = latitude, Longitude = longitude,
            Evidence = [HavenEvidenceForSave() with { ObservedAtUtc = time, ExpiresAtUtc = time.AddTicks(13) }] };
        haven.Place = place; haven.EditSelectedCommand.Execute(null); var checkedAtEntry = false;
        http.Route = (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("Synthetic source case"));
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (args.PropertyName != nameof(haven.IsBusy) || haven.IsBusy) return;
            checkedAtEntry = true; AssertHavenCapturedValues(haven, Assert.Single(haven.HavenSubmissions));
        };
        haven.PropertyChanging += changing;
        try { await haven.SaveDraftCommand.ExecuteAsync(null); }
        finally { haven.PropertyChanging -= changing; }
        var captured = Assert.Single(haven.HavenSubmissions).Values; Assert.True(checkedAtEntry);
        Assert.Equal(BitConverter.DoubleToInt64Bits(latitude), BitConverter.DoubleToInt64Bits(captured.Coordinates.Latitude!.Value));
        Assert.Equal(BitConverter.DoubleToInt64Bits(longitude), BitConverter.DoubleToInt64Bits(captured.Coordinates.Longitude!.Value));
        Assert.Equal(time.Ticks, captured.Evidence[0]!.ObservedAtUtc.Ticks); Assert.Equal(time.Offset, captured.Evidence[0]!.ObservedAtUtc.Offset);
        Assert.Equal(time.AddTicks(13).Ticks, captured.Evidence[0]!.ExpiresAtUtc!.Value.Ticks);
        Assert.Equal(time.Offset, captured.Evidence[0]!.ExpiresAtUtc!.Value.Offset);
    }


    [AvaloniaTheory]
    [InlineData("save")] [InlineData("eligibility")]
    public async Task MarketFamilySeventeenthSaveOrEligibilityAcrossPrivacyEpochsKeepsDraftAndEntersNoProducer(string kind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        await FillMarketFamilyAsync(market, session, http, 16);
        PrepareMarketFamilyAttempt(market, session, kind, 16); market.Name = "  seventeenth private listing 🪴  ";
        market.PriceText = "unfinished price"; market.ProofDescription = "unfinished proof note";
        var before = market.CaptureDraft().ToJsonString(); var recovery = market.MarketRecovery; var head = market.MarketCaptureHead;
        var saves = market.MarketSubmissions.Count; var queries = market.MarketEligibilityReads.Count; var calls = 0; var busy = 0;
        http.Route = (_, _) => { calls++; throw new InvalidOperationException("Full custody must precede request entry"); };
        PropertyChangedEventHandler observer = (_, args) => { if (args.PropertyName == nameof(market.IsBusy)) busy++; };
        market.PropertyChanged += observer;
        try { await MarketFamilyCommand(market, kind); }
        finally { market.PropertyChanged -= observer; }
        Assert.Equal(before, market.CaptureDraft().ToJsonString()); Assert.Same(recovery, market.MarketRecovery);
        Assert.Equal(saves, market.MarketSubmissions.Count); Assert.Equal(queries, market.MarketEligibilityReads.Count);
        Assert.Equal(8, saves); Assert.Equal(8, queries); Assert.Equal(16, market.MarketRetentionScope.ChargedCustodyFrames);
        Assert.Same(head, market.MarketCaptureHead); Assert.Equal(0, calls); Assert.Equal(0, busy);
        Assert.Equal(AppText.Get("ui.form.custody.full"), market.Status);
        market.Name = "still editable after refusal"; Assert.Equal("still editable after refusal", market.Name);
        market.ClearPrivateContext(); market.NewDraft(); Assert.True(market.IsEditing);
        market.Name = "reopened private editor"; Assert.Equal("reopened private editor", market.Name);
        Assert.Equal(16, market.MarketRetentionScope.ChargedCustodyFrames);
    }

    [AvaloniaTheory]
    [InlineData("save", "success")] [InlineData("save", "fault")] [InlineData("save", "cancel")]
    [InlineData("eligibility", "success")] [InlineData("eligibility", "fault")] [InlineData("eligibility", "cancel")]
    public async Task MarketFamilySettlementAloneHoldsCurrentWorkAndOnlyLaterCleanSaveOrQueryMayRetireOlderReturns(string kind, string settlement)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        var fault = new IOException("Original Market busy observer"); var cancelled = new OperationCanceledException(new CancellationToken(true)); var calls = 0;
        http.Route = (request, _) =>
        {
            if (MarketListingRequest(request)) { calls++; return R1130MarketSavedResponseAsync(request, session.CurrentProfile!.Id); }
            if (MarketEligibilityRequest(request)) { calls++; return Task.FromResult(PresentationJson(MarketEligibilityResult(market.Listing!) with { Evidence = [] }, PlatformJsonContext.Default.ListingEligibilityDto)); }
            return null;
        };
        PropertyChangingEventHandler observer = (_, args) =>
        {
            if (args.PropertyName != nameof(market.IsBusy) || market.IsBusy || settlement == "success") return;
            if (settlement == "cancel") throw cancelled; throw fault;
        };
        market.PropertyChanging += observer;
        try
        {
            for (var index = 0; index < 16; index++)
            {
                PrepareMarketFamilyAttempt(market, session, kind, index, qualifiedSave: kind == "save" && settlement == "success");
                var actual = MarketFamilyCommand(market, kind); var error = await Record.ExceptionAsync(() => actual);
                if (kind == "save")
                {
                    var work = market.MarketSubmissions.Last(); Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
                    if (settlement == "success") Assert.True(work.ReturnObserved); else Assert.Same(settlement == "fault" ? fault : cancelled, work.FirstFailure);
                }
                else
                {
                    var work = market.MarketEligibilityReads.Last(); Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.CommandTask); Assert.Same(actual, work.Action.ActualFullTask);
                    if (settlement == "success") Assert.True(work.ReturnObserved); else Assert.Same(settlement == "fault" ? fault : cancelled, work.FirstFailure);
                }
                if (settlement == "success") { Assert.Null(error); Assert.True(actual.IsCompletedSuccessfully); }
                else if (settlement == "fault") { Assert.Same(fault, error); Assert.True(actual.IsFaulted); }
                else { Assert.Same(cancelled, error); Assert.True(actual.IsCanceled); }
                Assert.Equal(settlement == "success" ? Math.Min(index + 1, 2) : index + 1,
                    market.MarketRetentionScope.ChargedCustodyFrames);
            }
        }
        finally { market.PropertyChanging -= observer; }
        PrepareMarketFamilyAttempt(market, session, kind, 16, qualifiedSave: kind == "save" && settlement == "success"); await MarketFamilyCommand(market, kind);
        var cleanOriginals = settlement == "success";
        Assert.Equal(cleanOriginals ? 2 : 16, market.MarketSubmissions.Count + market.MarketEligibilityReads.Count);
        Assert.Equal(cleanOriginals ? 2 : 16, market.MarketRetentionScope.ChargedCustodyFrames);
        Assert.Equal(cleanOriginals ? 17 : 0, calls);
    }

    [AvaloniaTheory]
    [InlineData("save")] [InlineData("eligibility")]
    public async Task MarketRealNullProofFingerprintConstructorFailureRetainsRawTicketAndFirstAfterClear(string kind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        PrepareMarketFamilyAttempt(market, session, kind, 0); var initial = 0;
        if (kind == "eligibility")
        {
            http.Route = (request, _) => MarketEligibilityRequest(request)
                ? Task.FromResult(PresentationJson(MarketEligibilityResult(market.Listing!) with { Evidence = [] }, PlatformJsonContext.Default.ListingEligibilityDto)) : null;
            await market.LoadEligibilityCommand.ExecuteAsync(null); initial = 1;
        }
        market.ListingProof.Add(null!); // The real raw copy accepts null; original Fingerprint dereferences it.
        market.ProofDescription = "  constructor raw A 🪴  "; var original = market.MarketRecovery; var calls = 0;
        http.Route = (_, _) => { calls++; throw new InvalidOperationException("Constructor prefix must precede a new request"); };
        await MarketFamilyCommand(market, kind);
        var prefix = Assert.IsType<DiscoveryViewModel.MarketCapturePrefix>(market.MarketCaptureHead);
        var rawA = Assert.IsType<NullReferenceException>(prefix.FirstFailure);
        Assert.Same(rawA, market.MarketCaptureFailure); Assert.Same(original, prefix.Recovery); Assert.Null(prefix.Work); Assert.Null(prefix.Action);
        AssertMarketValues(prefix.Values, MarketCurrentValues(market, prefix.Recovery)); Assert.Null(Assert.Single(prefix.Values.Proof));
        Assert.Equal("  constructor raw A 🪴  ", prefix.Values.ProofDescription); Assert.NotNull(prefix.Admission);
        Assert.True(prefix.Admission.ReceiverConstructionAttempted); Assert.Same(rawA, prefix.Admission.FirstConstructionFailure);
        Assert.Empty(market.MarketSubmissions); Assert.Equal(initial, market.MarketEligibilityReads.Count); Assert.Equal(0, calls);
        Assert.Equal(initial + 1, market.MarketRetentionScope.ChargedCustodyFrames);
        market.ClearPrivateContext(); market.NewDraft(); market.Name = "later editable listing";
        Assert.True(market.IsEditing); Assert.NotSame(original, market.MarketRecovery); Assert.Same(prefix, market.MarketCaptureHead);
        Assert.Same(rawA, prefix.FirstFailure); Assert.Null(Assert.Single(prefix.Values.Proof)); Assert.Equal("later editable listing", market.Name);
        Assert.Equal(initial + 1, market.MarketRetentionScope.ChargedCustodyFrames);
    }

    [AvaloniaTheory]
    [InlineData("save")] [InlineData("eligibility")]
    public async Task MarketFamilyPendingOriginalTaskAndLateDtoStayWithOriginalEpoch(string kind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        PrepareMarketFamilyAttempt(market, session, kind, 0); market.ProofDescription = "old pending proof note";
        var draft = market.CaptureDraft(); var started = PresentationSignal(); var reply = MarketResponse();
        using var response = kind == "save" ? PresentationJson(MarketReturned(session), PlatformJsonContext.Default.ListingDto)
            : PresentationJson(MarketEligibilityResult(market.Listing!) with { Evidence = [] }, PlatformJsonContext.Default.ListingEligibilityDto);
        http.Route = (request, _) => MarketListingRequest(request) || MarketEligibilityRequest(request) ? Pending() : null;
        Task<HttpResponseMessage> Pending() { started.TrySetResult(); return reply.Task; }
        var actual = MarketFamilyCommand(market, kind); DiscoveryViewModel.MarketCapturePrefix? prefix = null;
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            prefix = market.MarketCaptureHead!; Assert.False(actual.IsCompleted);
            market.RestoreDraft(draft); market.Name = "new epoch listing"; market.ProofDescription = "new epoch proof"; market.Status = "new epoch status";
            Assert.NotSame(prefix.Recovery, market.MarketRecovery); Assert.Equal("old pending proof note", prefix.Values.ProofDescription);
            Assert.Equal(1, market.MarketRetentionScope.ChargedCustodyFrames);
        }
        finally { reply.TrySetResult(response); await actual; }
        Assert.NotNull(prefix); AssertMarketCapturedValues(market, prefix);
        if (kind == "save")
        {
            var work = Assert.IsType<DiscoveryViewModel.MarketListingSubmission>(prefix.Work);
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask); Assert.True(work.ReturnObserved); Assert.NotNull(work.ReturnedValue);
        }
        else
        {
            var work = Assert.IsType<DiscoveryViewModel.MarketEligibilityRead>(prefix.Work);
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask); Assert.True(work.ReturnObserved); Assert.NotNull(work.ReturnedValue);
        }
        Assert.Equal("new epoch listing", market.Name); Assert.Equal("new epoch proof", market.ProofDescription); Assert.Equal("new epoch status", market.Status);
        Assert.Equal(1, market.MarketRetentionScope.ChargedCustodyFrames);
    }

    [AvaloniaTheory]
    [InlineData("status")] [InlineData("raw-aba")] [InlineData("failed-copy")]
    [InlineData("actor-aba")] [InlineData("editor")] [InlineData("busy-aba")]
    public async Task MarketCapacityFeedbackCannotOverwriteNewerStatusOrRawActorAndBusyEpochs(string change)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        await FillMarketFamilyAsync(market, session, http, 16); PrepareMarketFamilyAttempt(market, session, "save", 16);
        var original = session.CurrentProfile; var called = false; var calls = 0; string? callbackStatus = null;
        market.Status = "existing current status";
        http.Route = (_, _) => { calls++; throw new InvalidOperationException("No new request at capacity"); };
        PropertyChangingEventHandler observer = (_, args) =>
        {
            if (called || args.PropertyName != nameof(market.Status)) return; called = true;
            if (change == "raw-aba") { market.Name = "intervening"; market.Name = " Original listing "; }
            if (change == "failed-copy") market.Name = new string('b', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1);
            if (change == "actor-aba") { session.CurrentProfile = session.Profiles.First(profile => !ReferenceEquals(profile, original)); session.CurrentProfile = original; market.Name = "new actor raw"; }
            if (change == "editor") { market.ClearPrivateContext(); market.NewDraft(); market.Name = "new editor raw"; }
            if (change == "busy-aba") { market.IsBusy = true; market.IsBusy = false; }
            if (change == "status") market.Status = "newer owner status";
            callbackStatus = market.Status; // Each other row isolates its own currentness fence.
        };
        market.PropertyChanging += observer;
        try { await market.SaveDraftCommand.ExecuteAsync(null); }
        finally { market.PropertyChanging -= observer; }
        Assert.True(called); Assert.NotNull(callbackStatus); Assert.Equal(callbackStatus, market.Status);
        Assert.NotEqual(AppText.Get("ui.form.custody.full"), market.Status); Assert.Equal(0, calls);
        Assert.Equal(16, market.MarketSubmissions.Count + market.MarketEligibilityReads.Count); Assert.Equal(16, market.MarketRetentionScope.ChargedCustodyFrames);
        if (change == "failed-copy") { Assert.IsType<ArgumentException>(market.MarketCaptureFailure); Assert.True(market.HasDraft); }
        if (change == "actor-aba") Assert.Equal("new actor raw", market.Name);
        if (change == "editor") Assert.Equal("new editor raw", market.Name);
    }

    [AvaloniaFact]
    public async Task MarketRawCopyRefusalChargesNothingAndKeepsCurrentErrorUntilValidInput()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); FillMarket(market);
        var text = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1); market.Name = text;
        await market.SaveDraftCommand.ExecuteAsync(null);
        Assert.Same(text, market.Name); Assert.IsType<ArgumentException>(market.MarketCaptureFailure); Assert.True(market.HasDraft);
        Assert.Null(market.MarketCaptureHead); Assert.Empty(market.MarketSubmissions); Assert.Equal(0, market.MarketRetentionScope.ChargedCustodyFrames);
        market.Name = "valid newer input"; Assert.Null(market.MarketCaptureFailure);
        http.Route = (request, _) => MarketListingRequest(request) ? Task.FromException<HttpResponseMessage>(new HttpRequestException("Original request failure")) : null;
        await market.SaveDraftCommand.ExecuteAsync(null);
        Assert.Equal(1, market.MarketRetentionScope.ChargedCustodyFrames); Assert.Equal("valid newer input", Assert.Single(market.MarketSubmissions).Values.Name);
    }

    [AvaloniaFact]
    public async Task MarketFullFamilyStillAllowsOriginalReadOnlyRefreshAndAnotherIndependentEditor()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        await FillMarketFamilyAsync(market, session, http, 16); var before = market.CaptureDraft().ToJsonString(); var calls = 0;
        http.Route = (request, _) =>
        {
            if (request.Method != HttpMethod.Get || !request.RequestUri!.AbsolutePath.EndsWith("/listings", StringComparison.Ordinal)) return null;
            calls++; return Task.FromException<HttpResponseMessage>(new HttpRequestException("Original read-only list failure"));
        };
        await market.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(1, calls); Assert.Equal(before, market.CaptureDraft().ToJsonString()); Assert.Equal(16, market.MarketRetentionScope.ChargedCustodyFrames);
        using var other = MarketEditor(session, review); FillMarket(other);
        http.Route = (request, _) => MarketListingRequest(request) ? Task.FromException<HttpResponseMessage>(new HttpRequestException("Other editor request")) : null;
        await other.SaveDraftCommand.ExecuteAsync(null);
        Assert.NotSame(market.MarketRetentionScope, other.MarketRetentionScope); Assert.Single(other.MarketSubmissions);
        Assert.Equal(1, other.MarketRetentionScope.ChargedCustodyFrames); Assert.Equal(16, market.MarketRetentionScope.ChargedCustodyFrames);
    }

    private static Task MarketFamilyCommand(DiscoveryViewModel market, string kind) => kind == "save"
        ? market.SaveDraftCommand.ExecuteAsync(null) : market.LoadEligibilityCommand.ExecuteAsync(null);

    private static void PrepareMarketFamilyAttempt(DiscoveryViewModel market, CloudSessionViewModel session, string kind, int index, bool qualifiedSave = false)
    {
        market.ClearPrivateContext();
        if (index % 4 == 1) market.RestoreDraft(market.CaptureDraft());
        else if (index % 4 == 2) market.DiscardDraftCommand.Execute(null);
        else if (index % 4 == 3) session.CurrentProfile = session.Profiles[index % session.Profiles.Count];
        if (kind == "save") { if (qualifiedSave) R1130FillMarket(market); else FillMarket(market); }
        else PrepareMarketEligibilityEditor(market, session);
    }

    private static async Task FillMarketFamilyAsync(DiscoveryViewModel market, CloudSessionViewModel session, Gateway http, int count)
    {
        http.Route = (request, _) => MarketListingRequest(request) || MarketEligibilityRequest(request)
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException("Original retained Market request failure")) : null;
        for (var index = 0; index < count; index++)
        {
            var kind = index % 2 == 0 ? "save" : "eligibility"; PrepareMarketFamilyAttempt(market, session, kind, index);
            await MarketFamilyCommand(market, kind);
            if (kind == "save") { var work = market.MarketSubmissions.Last(); Assert.NotNull(work.SendTask); Assert.NotNull(work.FirstFailure); }
            else { var work = market.MarketEligibilityReads.Last(); Assert.NotNull(work.QueryTask); Assert.NotNull(work.FirstFailure); }
        }
    }


    // R1130: actual later Save consumes installed identity/revision; all rows UNRUN.
    [AvaloniaFact]
    public async Task MarketThirtyTwoHonestPutSavesKeepOnlyCurrentBorrowedReturnsCharged()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); R1130FillMarket(market);
        var actor = session.CurrentProfile!.Id; var calls = 0; DiscoveryViewModel.MarketListingSubmission? first = null;
        http.Route = (request, _) => { if (!MarketListingRequest(request)) return null; calls++; return R1130MarketSavedResponseAsync(request, actor); };
        for (var index = 0; index < 32; index++)
        {
            market.Name = " Clean listing " + index + " "; await market.SaveDraftCommand.ExecuteAsync(null);
            var work = market.MarketSubmissions.Last(); first ??= work;
            Assert.Same(work.ReturnedValue, work.SavedBaselineAcknowledgement); Assert.False(work.ResponseRejected); Assert.Null(work.FirstFailure);
            Assert.Equal<long?>(index == 0 ? null : index, work.ParsedRequest!.ExpectedRevision); Assert.Equal(index + 1, work.ReturnedValue!.Revision);
            Assert.Equal(work.Values.Name, market.Name); Assert.False(market.HasDraft); Assert.False(work.Action.IsExplicitlyRetired);
            Assert.Equal(Math.Min(index + 1, 2), market.MarketRetentionScope.ChargedCustodyFrames);
            if (index >= 2) Assert.True(first.Action.IsExplicitlyRetired);
        }
        Assert.Equal(32, calls); Assert.Equal(2, market.MarketSubmissions.Count); Assert.Empty(market.MarketEligibilityReads);
        ReadMarketCurrent(market, market.MarketRecovery!, current => Assert.Single(current.ImmutablePayload.Submissions));
        Assert.Equal(1, market.MarketRetentionScope.AcknowledgedHistoryCount);
    }

    [AvaloniaTheory]
    [InlineData("id")] [InlineData("owner")] [InlineData("revision")] [InlineData("title")]
    [InlineData("tags")] [InlineData("product")]
    public async Task MarketRejectedDtoKeepsPriorBaselineRawAndUnknownCustody(string field)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); R1130FillMarket(market);
        var actor = session.CurrentProfile!.Id;
        http.Route = (request, _) => MarketListingRequest(request) ? R1130MarketSavedResponseAsync(request, actor) : null;
        await market.SaveDraftCommand.ExecuteAsync(null); var original = market.Listing; var before = market.CaptureDraft(); market.Name = " New unsubmitted raw ";
        http.Route = (request, _) => MarketListingRequest(request) ? R1130MarketSavedResponseAsync(request, actor, value => field switch
        {
            "id" => value with { Id = Guid.NewGuid() }, "owner" => value with { OwnerProfileId = Guid.NewGuid() },
            "revision" => value with { Revision = value.Revision + 1 }, "title" => value with { Title = "Wrong normalized value" },
            "tags" => value with { Tags = ["different"] }, _ => value with { Product = null }
        }) : null;
        await market.SaveDraftCommand.ExecuteAsync(null); var rejected = market.MarketSubmissions.Last(); var after = market.CaptureDraft();
        Assert.True(rejected.ReturnObserved); Assert.True(rejected.ResponseRejected); Assert.Null(rejected.SavedBaselineAcknowledgement);
        Assert.IsType<InvalidDataException>(rejected.FirstFailure); Assert.Same(original, market.Listing); Assert.Equal(" New unsubmitted raw ", market.Name);
        foreach (var key in new[] { "editorId", "revision", "saved" }) Assert.Equal(before[key]?.ToJsonString(), after[key]?.ToJsonString());
        Assert.DoesNotContain(AppText.Get("ui.draft.saved.to.the.server.publication.and.curation.are.separate"), market.Status);
        http.Route = (request, _) => MarketListingRequest(request) ? R1130MarketSavedResponseAsync(request, actor) : null;
        await market.SaveDraftCommand.ExecuteAsync(null); await market.SaveDraftCommand.ExecuteAsync(null);
        Assert.False(rejected.Action.IsExplicitlyRetired); Assert.NotNull(rejected.Values); Assert.NotNull(rejected.ReturnedValue);
    }

    [AvaloniaTheory]
    [InlineData("dto")] [InlineData("product")] [InlineData("tags")]
    public async Task MarketSelectedCollectionAndNestedAliasesHoldAnOtherwiseCleanReturn(string alias)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); R1130FillMarket(market);
        var actor = session.CurrentProfile!.Id; http.Route = (request, _) => MarketListingRequest(request) ? R1130MarketSavedResponseAsync(request, actor) : null;
        await market.SaveDraftCommand.ExecuteAsync(null); var first = market.MarketSubmissions.Last(); var returned = first.ReturnedValue!;
        var borrowed = alias switch
        {
            "dto" => returned, "product" => returned with { Id = Guid.NewGuid(), Tags = returned.Tags.ToArray() },
            _ => returned with { Id = Guid.NewGuid(), Product = returned.Product! with { Name = returned.Product!.Name } }
        };
        market.Listings.Add(borrowed);
        for (var index = 0; index < 4; index++) { market.Name = "Later clean listing " + index; await market.SaveDraftCommand.ExecuteAsync(null); }
        Assert.False(first.Action.IsExplicitlyRetired); Assert.Contains(borrowed, market.Listings);
        market.Listings.Remove(borrowed); await market.SaveDraftCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaFact]
    public async Task MarketScalarInstalledBaselineSurvivesCurrentTaskReplacementByANoSendEntry()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); R1130FillMarket(market);
        var actor = session.CurrentProfile!.Id; var sends = 0;
        http.Route = (request, _) => { if (!MarketListingRequest(request)) return null; sends++; return R1130MarketSavedResponseAsync(request, actor); };
        await market.SaveDraftCommand.ExecuteAsync(null); await market.SaveDraftCommand.ExecuteAsync(null); var installed = market.MarketSubmissions.Last();
        market.IsBusy = true; try { await market.SaveDraftCommand.ExecuteAsync(null); } finally { market.IsBusy = false; }
        var noSend = market.MarketSubmissions.Last(); Assert.Null(noSend.SendTask); Assert.Null(noSend.SavedBaselineAcknowledgement);
        Assert.NotSame(installed.CommandTask, market.SaveDraftCommand.ExecutionTask); market.Listing = null;
        await market.SaveDraftCommand.ExecuteAsync(null); Assert.False(installed.Action.IsExplicitlyRetired); Assert.Equal(3, sends);
        await market.SaveDraftCommand.ExecuteAsync(null); Assert.True(installed.Action.IsExplicitlyRetired); Assert.False(noSend.Action.IsExplicitlyRetired);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task MarketWholeIncomingSetterBorrowIncludesItsFinalChangedCallback(bool changed)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); R1130FillMarket(market);
        var actor = session.CurrentProfile!.Id; http.Route = (request, _) => MarketListingRequest(request) ? R1130MarketSavedResponseAsync(request, actor) : null;
        await market.SaveDraftCommand.ExecuteAsync(null); var first = market.MarketSubmissions.Last(); await market.SaveDraftCommand.ExecuteAsync(null); var second = market.Listing;
        var fired = false; Task? nested = null;
        void Borrowed()
        {
            if (fired) return; fired = true;
            if (changed) market.Listing = second;
            nested = market.SaveDraftCommand.ExecuteAsync(null); Assert.False(first.Action.IsExplicitlyRetired);
            if (changed) market.Listing = first.ReturnedValue;
        }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed && e.PropertyName == nameof(market.Listing)) Borrowed(); };
        PropertyChangedEventHandler didChange = (_, e) => { if (changed && e.PropertyName == nameof(market.Listing)) Borrowed(); };
        market.PropertyChanging += changing; market.PropertyChanged += didChange;
        try { market.Listing = first.ReturnedValue; Assert.True(fired); }
        finally { market.PropertyChanging -= changing; market.PropertyChanged -= didChange; if (nested is not null) await nested; }
        Assert.False(first.Action.IsExplicitlyRetired); await market.SaveDraftCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaFact]
    public async Task MarketActualPublicationReadBorrowSurvivesCoarseBusyResetAndEndsOnlyAtItsOriginalReturn()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); R1130FillMarket(market);
        var actor = session.CurrentProfile!.Id; http.Route = (request, _) => MarketListingRequest(request) ? R1130MarketSavedResponseAsync(request, actor) : null;
        await market.SaveDraftCommand.ExecuteAsync(null); var first = market.MarketSubmissions.Last(); await market.SaveDraftCommand.ExecuteAsync(null);
        var entered = PresentationSignal(); var response = MarketResponse();
        http.Route = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/prepare-publication", StringComparison.Ordinal) ? Pending()
            : MarketListingRequest(request) ? R1130MarketSavedResponseAsync(request, actor) : null;
        Task<HttpResponseMessage> Pending() { entered.TrySetResult(); return response.Task; }
        var read = market.PreparePublicationCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); Assert.True(market.HasRequestBorrow);
            market.IsBusy = false; market.Name = "New text during old read"; await market.SaveDraftCommand.ExecuteAsync(null);
            Assert.False(first.Action.IsExplicitlyRetired); Assert.True(market.HasRequestBorrow);
        }
        finally { response.TrySetResult(new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden)); await read; }
        Assert.False(market.HasRequestBorrow); Assert.False(first.Action.IsExplicitlyRetired);
        await market.SaveDraftCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired); Assert.False(review.IsOpen);
    }

    [AvaloniaTheory]
    [InlineData(true)] [InlineData(false)]
    public async Task DiscoveryHonestPostIgnoresAnUnrelatedRestoredExpectedRevision(bool marketKind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = marketKind ? MarketEditor(session, review) : HavenEditor(session, review);
        if (marketKind) R1130FillMarket(editor); else R1130FillHaven(editor);
        var draft = editor.CaptureDraft(); draft["editorId"] = null; draft["revision"] = "12"; editor.RestoreDraft(draft); var actor = session.CurrentProfile!.Id;
        http.Route = (request, _) => marketKind && MarketListingRequest(request) ? R1130MarketSavedResponseAsync(request, actor)
            : !marketKind && HavenSaveRequest(request) ? R1130HavenSavedResponseAsync(request, actor) : null;
        await editor.SaveDraftCommand.ExecuteAsync(null);
        if (marketKind) { var work = editor.MarketSubmissions.Last(); Assert.Null(work.Values.EditingId); Assert.Equal(12, work.ParsedRequest!.ExpectedRevision); Assert.Equal(1, work.ReturnedValue!.Revision); Assert.Same(work.ReturnedValue, work.SavedBaselineAcknowledgement); }
        else { var work = editor.HavenSubmissions.Last(); Assert.Null(work.Values.EditingId); Assert.Equal(12, work.ParsedRequest!.ExpectedRevision); Assert.Equal(1, work.ReturnedValue!.Revision); Assert.Same(work.ReturnedValue, work.SavedBaselineAcknowledgement); }
    }

    // Local HTTP fixture data only: no production policy, Gateway repair or actual Server claim.
    private static ListingDto R1130MarketSavedDto(ListingInput input, Guid owner, Guid id, long revision) => new()
        {
            Id = id,
            OwnerProfileId = owner, Revision = revision,
            Title = input.Title.Trim().Normalize(NormalizationForm.FormC), Description = input.Description.Trim().Normalize(NormalizationForm.FormC),
            Category = input.Category, CountryCode = input.CountryCode.ToUpperInvariant(), Region = input.Region.Trim().Normalize(NormalizationForm.FormC),
            Price = input.Price, Currency = input.Currency, Language = LocaleRules.NormalizeLanguageTag(input.Language.Trim().Normalize(NormalizationForm.FormC)),
            Tags = input.Tags.Select(value => value.Trim().Normalize(NormalizationForm.FormC)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            Availability = input.Availability, Status = "draft", Eligibility = "pending-review",
            Product = new(input.Product!.Name.Trim().Normalize(NormalizationForm.FormC),
                string.IsNullOrWhiteSpace(input.Product.ScientificName) ? null : input.Product.ScientificName.Trim().Normalize(NormalizationForm.FormC),
                string.IsNullOrWhiteSpace(input.Product.RegulatoryIdentifier) ? null : input.Product.RegulatoryIdentifier.Trim().Normalize(NormalizationForm.FormC))
        };

    private static async Task<HttpResponseMessage> R1130MarketSavedResponseAsync(HttpRequestMessage request, Guid owner,
        Func<ListingDto, ListingDto>? change = null, Guid? createdId = null)
    {
        var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ListingInput,
            TestContext.Current.CancellationToken))!;
        var update = request.Method == HttpMethod.Put;
        var reply = R1130MarketSavedDto(input, owner,
            update ? Guid.Parse(request.RequestUri!.Segments.Last()) : createdId ?? Guid.NewGuid(),
            update ? checked(input.ExpectedRevision!.Value + 1) : 1);
        if (change is not null) reply = change(reply); // Explicit bad wire values stay bad.
        return PresentationJson(reply, PlatformJsonContext.Default.ListingDto);
    }

    private static void R1130FillMarket(DiscoveryViewModel market)
    {
        market.NewDraft(); market.Name = " Clean listing "; market.Description = " Complete description ";
        market.Category = "supplies"; market.Region = " Region "; market.PriceText = "12.50";
        market.Tags = " alpha,ALPHA, beta "; market.ProductName = " Product ";
        market.ScientificName = "  "; market.RegulatoryIdentifier = " Registration ";
    }

}

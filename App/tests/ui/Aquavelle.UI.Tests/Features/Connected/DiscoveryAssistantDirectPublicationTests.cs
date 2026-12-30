// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Assistant;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Localization;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Authored public-command source only: UNRUN_NOT_PARSED_NOT_COMPILED.
// The existing Gateway and original persistence Tasks are synthetic managed seams;
// no server effect, native operation or durable rollback/recovery is established.
public sealed partial class CloudSessionTests
{
    private static readonly string[] DirectDiscoveryNames =
    ["market-publication", "haven-publication", "market-enquiry", "haven-enquiry", "market-reply", "haven-reply", "haven-report"];
    public static IEnumerable<object[]> DirectDiscoveryCases() => DirectDiscoveryNames.Select(x => new object[] { x });
    public static IEnumerable<object[]> DirectDiscoveryObserverCases() => DirectDiscoveryNames.SelectMany(x =>
        new[] { new object[] { x, false }, new object[] { x, true } });
    private sealed class DirectDiscoveryCase(DiscoveryViewModel editor) : IDisposable
    {
        internal DiscoveryViewModel Editor { get; } = editor;
        internal required Func<Task> Submit { get; init; }
        internal required string Path { get; init; }
        internal required Action InputAba { get; init; }
        internal required Action<JsonElement> AssertBody { get; init; }
        internal required PreparedActionDto Preparation { get; init; }
        internal bool IsReport { get; init; }
        internal HttpResponseMessage Reply() => IsReport ? new(HttpStatusCode.NoContent)
            : PresentationJson(Preparation, PlatformJsonContext.Default.PreparedActionDto);
        public void Dispose() => Editor.Dispose();
    }
    private DirectDiscoveryCase DirectDiscoveryFixture(string name, CloudSessionViewModel session, ActionReviewViewModel review)
    {
        var market = name.StartsWith("market-", StringComparison.Ordinal);
        var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        var target = Guid.NewGuid(); var actor = session.CurrentProfile!.Id; var other = Guid.NewGuid();
        var listing = MarketReturned(session) with { Id = target, Revision = 7 };
        var place = HavenReturned(session) with { Id = target, Revision = 7 };
        editor.Listing = market ? listing : null; editor.Place = market ? null : place;
        var preparation = new PreparedActionDto
        {
            Id = Guid.NewGuid(), OwnerProfileId = actor, ResourceId = target, ResourceRevision = 7,
            CapabilityId = market ? "market.fixture.publication" : "haven.fixture.publication",
            Summary = "Original synthetic exact preparation", PayloadSha256 = new('b', 64),
            Arguments = JsonSerializer.SerializeToElement(new { body = "Original synthetic content" }),
            ApprovalToken = "synthetic-token", ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(10)
        };
        if (name.EndsWith("publication", StringComparison.Ordinal))
        {
            editor.EditSelectedCommand.Execute(null); Assert.False(editor.HasDraft);
            var originalName = editor.Name;
            return new(editor)
            {
                Submit = () => editor.PreparePublicationCommand.ExecuteAsync(null),
                Path = $"/api/v1/app-services/{(market ? "listings" : "places")}/{target:D}/prepare-publication",
                InputAba = () => MutationAba(originalName, "Later unsaved name", x => editor.Name = x),
                AssertBody = body => Assert.Equal(7, body.GetProperty("expectedRevision").GetInt64()), Preparation = preparation
            };
        }
        if (name.EndsWith("enquiry", StringComparison.Ordinal))
        {
            editor.EnquiryBody = "Original exact enquiry";
            return new(editor)
            {
                Submit = () => editor.PrepareEnquiryCommand.ExecuteAsync(null),
                Path = $"/api/v1/app-services/{(market ? "listings" : "places")}/{target:D}/prepare-enquiry",
                InputAba = () => MutationAba(editor.EnquiryBody, "Later enquiry", x => editor.EnquiryBody = x),
                AssertBody = body => { Assert.Equal("Original exact enquiry", body.GetProperty("body").GetString()); Assert.Equal(7, body.GetProperty("expectedRevision").GetInt64()); },
                Preparation = preparation
            };
        }
        if (name.EndsWith("reply", StringComparison.Ordinal))
        {
            editor.Enquiry = market ? new(target, other, actor, other, "Incoming", "sent", ConnectedReadTime) : null;
            editor.PlaceEnquiry = market ? null : new(target, other, actor, other, "Incoming", "sent", ConnectedReadTime);
            editor.ReplyBody = "Original exact reply";
            return new(editor)
            {
                Submit = () => editor.PrepareReplyCommand.ExecuteAsync(null),
                Path = $"/api/v1/app-services/{(market ? "enquiries" : "place-enquiries")}/{target:D}/prepare-reply",
                InputAba = () => MutationAba(editor.ReplyBody, "Later reply", x => editor.ReplyBody = x),
                AssertBody = body => Assert.Equal("Original exact reply", body.GetProperty("body").GetString()), Preparation = preparation
            };
        }
        editor.ReportReason = "safety";
        editor.ReportDetails = "Original exact report details";
        return new(editor)
        {
            Submit = () => editor.ReportPlaceCommand.ExecuteAsync(null), Path = $"/api/v1/app-services/places/{target:D}/report",
            InputAba = () => MutationAba(editor.ReportReason, "other", x => editor.ReportReason = x),
            AssertBody = body => { Assert.Equal("safety", body.GetProperty("reason").GetString()); Assert.Equal("Original exact report details", body.GetProperty("details").GetString()); },
            Preparation = preparation, IsReport = true
        };
    }
    private static void DirectDiscoveryAssertReturned(DirectDiscoveryCase f, ActionReviewViewModel review)
    {
        if (f.IsReport) Assert.Equal(AppText.Get("ui.place.reported.for.curation.review"), f.Editor.Status);
        else { Assert.True(review.IsOpen); Assert.Equal(f.Preparation.PayloadSha256, review.PayloadIdentity); }
        Assert.False(f.Editor.IsBusy);
    }
    private static JsonObject DirectSeparateDraft(ConnectedAssistantViewModel editor, Guid run)
    {
        var draft = editor.CaptureDraft(); draft["run"] = run.ToString(); draft["needsRecovery"] = true;
        editor.RestoreDraft(draft); return draft;
    }

    [AvaloniaTheory] [MemberData(nameof(DirectDiscoveryCases))]
    public async Task DiscoveryDirectCurrentCommandsRetainClickedWireInputsAndNormalResults(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = DirectDiscoveryFixture(name, session, review);
        var calls = 0;
        gateway.Route = (request, _) =>
        {
            calls++; Assert.Equal(HttpMethod.Post, request.Method); Assert.Equal(f.Path, request.RequestUri!.AbsolutePath);
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult()); f.AssertBody(body.RootElement);
            return Task.FromResult(f.Reply());
        };
        Task? original = null; Exception? first = null;
        try { original = f.Submit(); await original; Assert.Equal(1, calls); DirectDiscoveryAssertReturned(f, review); }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { }); }
    }

    [AvaloniaTheory] [MemberData(nameof(DirectDiscoveryObserverCases))]
    public async Task DiscoveryDirectBusyInputAbaCannotDispatchAnOldSubmission(string name, bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = DirectDiscoveryFixture(name, session, review);
        var calls = 0; var switched = false;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); };
        void Switch(string? property, bool selectedPhase)
        {
            if (switched || property != nameof(f.Editor.IsBusy) || !selectedPhase) return;
            switched = true; f.InputAba(); f.Editor.Status = "New editor warning";
        }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed) Switch(e.PropertyName, !f.Editor.IsBusy); };
        PropertyChangedEventHandler onChanged = (_, e) => { if (changed) Switch(e.PropertyName, f.Editor.IsBusy); };
        f.Editor.PropertyChanging += changing; f.Editor.PropertyChanged += onChanged;
        Task? original = null; Exception? first = null;
        try
        {
            original = f.Submit(); await original;
            Assert.True(switched); Assert.Equal(0, calls); Assert.False(f.Editor.IsBusy); Assert.False(review.IsOpen); Assert.Equal("New editor warning", f.Editor.Status);
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { f.Editor.PropertyChanging -= changing; f.Editor.PropertyChanged -= onChanged; }); }
    }

    [AvaloniaTheory] [MemberData(nameof(DirectDiscoveryCases))]
    public async Task DiscoveryDirectDeferredInputAbaCannotPresentOrOverwriteLaterStatus(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = DirectDiscoveryFixture(name, session, review);
        using var reply = f.Reply(); var entered = PresentationSignal();
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0;
        gateway.Route = (_, _) => { calls++; entered.TrySetResult(); return response.Task; };
        Task? original = null; Exception? first = null;
        try
        {
            original = f.Submit(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            f.InputAba(); f.Editor.Status = "Later exact editor";
            response.TrySetResult(reply); await original;
            Assert.Equal(1, calls); Assert.False(review.IsOpen); Assert.Equal("Later exact editor", f.Editor.Status); Assert.False(f.Editor.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleMutation(first, original, () => { }); }
    }

    [AvaloniaTheory] [MemberData(nameof(DirectDiscoveryCases))]
    public async Task DiscoveryDirectActualProfileAbaCannotPublishAnOldResponse(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = DirectDiscoveryFixture(name, session, review);
        using var reply = f.Reply(); var entered = PresentationSignal();
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0;
        gateway.Route = (_, _) => { calls++; entered.TrySetResult(); return response.Task; };
        Task? original = null; Exception? first = null;
        try
        {
            original = f.Submit(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var originalActor = session.ProfileChoice; session.ProfileChoice = session.Profiles[1]; session.ProfileChoice = originalActor;
            f.Editor.Status = "Later original-looking actor";
            response.TrySetResult(reply); await original;
            Assert.Equal(1, calls); Assert.False(review.IsOpen); Assert.Equal("Later original-looking actor", f.Editor.Status); Assert.False(f.Editor.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleMutation(first, original, () => { }); }
    }

    [AvaloniaTheory] [MemberData(nameof(DirectDiscoveryCases))]
    public async Task DiscoveryDirectRestoredEqualDraftStillOwnsANewEditor(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = DirectDiscoveryFixture(name, session, review);
        var snapshot = f.Editor.CaptureDraft(); using var reply = f.Reply(); var entered = PresentationSignal();
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (_, _) => { entered.TrySetResult(); return response.Task; };
        Task? original = null; Exception? first = null;
        try
        {
            original = f.Submit(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            f.Editor.DiscardDraftCommand.Execute(null); f.Editor.RestoreDraft(snapshot); f.Editor.Status = "Restored editor owns this view";
            response.TrySetResult(reply); await original;
            Assert.False(review.IsOpen); Assert.Equal("Restored editor owns this view", f.Editor.Status); Assert.False(f.Editor.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleMutation(first, original, () => { }); }
    }

    [AvaloniaTheory] [MemberData(nameof(DirectDiscoveryObserverCases))]
    public async Task DiscoveryDirectReturnedResultKeepsRawPublicationFailureAndFactualStatus(string name, bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = DirectDiscoveryFixture(name, session, review);
        var failure = new IOException("Original returned-result observer"); var thrown = false; var calls = 0;
        var publisher = f.IsReport ? (ConnectedFeatureViewModel)f.Editor : review;
        var property = f.IsReport ? nameof(f.Editor.Status) : nameof(review.Summary);
        void Fail(string? nameOfProperty) { if (nameOfProperty == property && !thrown) { thrown = true; throw failure; } }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed) Fail(e.PropertyName); };
        PropertyChangedEventHandler onChanged = (_, e) => { if (changed) Fail(e.PropertyName); };
        publisher.PropertyChanging += changing; publisher.PropertyChanged += onChanged;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); };
        Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = f.Submit(); observed = await Assert.ThrowsAsync<IOException>(() => original); Assert.Same(failure, observed);
            Assert.True(thrown); Assert.Equal(1, calls); Assert.False(f.Editor.IsBusy);
            Assert.Equal(AppText.Get("ui.operation.response.received.presentation.failed"), f.Editor.Status);
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { publisher.PropertyChanging -= changing; publisher.PropertyChanged -= onChanged; }, observed); }
    }

    [AvaloniaFact]
    public async Task HavenActualRawCollectionCopyFailureRetiresThePendingSavedPublication()
    {
        const long maximumVersion = 64;
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review, maximumVersion);
        var place = HavenReturned(session); haven.Place = place; haven.EditSelectedCommand.Execute(null);
        Assert.False(haven.HasDraft); Assert.NotNull(haven.HavenRecovery);
        // Genuine existing version facility: empty Reset consumes versions while raw content/fingerprint stays saved.
        for (var version = HavenStamp(haven.HavenRecovery!).InputVersion; version < maximumVersion; version++)
        {
            haven.DraftEvidence.Clear(); Assert.Null(haven.HavenCaptureFailure);
            Assert.Equal(version + 1, HavenStamp(haven.HavenRecovery!).InputVersion);
        }
        Assert.Equal(maximumVersion, HavenStamp(haven.HavenRecovery!).InputVersion); Assert.False(haven.HasDraft);
        var accepted = HavenStamp(haven.HavenRecovery!);
        var action = new PreparedActionDto
        {
            Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id, ResourceId = place.Id, ResourceRevision = place.Revision,
            CapabilityId = "haven.fixture.publication", Summary = "Original saved place", PayloadSha256 = new('a', 64),
            Arguments = JsonSerializer.SerializeToElement(new { name = place.Name }), ApprovalToken = "synthetic",
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(5)
        };
        using var reply = PresentationJson(action, PlatformJsonContext.Default.PreparedActionDto);
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0;
        gateway.Route = (_, _) => { calls++; entered.TrySetResult(); return response.Task; };
        Task? original = null; Exception? first = null;
        try
        {
            original = haven.PreparePublicationCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            haven.DraftEvidence.Add(HavenEvidence());
            Assert.NotNull(haven.HavenCaptureFailure); Assert.Same(accepted, HavenStamp(haven.HavenRecovery!)); Assert.Single(haven.DraftEvidence);
            haven.Status = "The actual raw-copy failure owns this view";
            response.TrySetResult(reply); await original;
            Assert.Equal(1, calls); Assert.False(review.IsOpen); Assert.True(haven.HasDraft); Assert.False(haven.IsBusy);
            Assert.Equal("The actual raw-copy failure owns this view", haven.Status);
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleMutation(first, original, () => { }); }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task DiscoveryUnsavedRefusalCannotBorrowKnownResultWording(bool market)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = DirectDiscoveryFixture(market ? "market-publication" : "haven-publication", session, review);
        f.Editor.Name = "Unsubmitted draft"; var failure = new IOException("Original refusal observer"); var once = false; var calls = 0;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); };
        PropertyChangingEventHandler handler = (_, e) => { if (e.PropertyName == nameof(f.Editor.Status) && !once) { once = true; throw failure; } };
        f.Editor.PropertyChanging += handler; Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = f.Submit(); observed = await Assert.ThrowsAsync<IOException>(() => original); Assert.Same(failure, observed);
            Assert.Equal(0, calls); Assert.False(review.IsOpen); Assert.True(f.Editor.HasDraft);
            Assert.NotEqual(AppText.Get("ui.operation.response.received.presentation.failed"), f.Editor.Status);
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => f.Editor.PropertyChanging -= handler, observed); }
    }

    [AvaloniaFact]
    public async Task SeparateUsesCapturedPersistenceAndOriginalTaskUntilItsNormalReturn()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var run = Guid.NewGuid(); DirectSeparateDraft(editor, run); var entered = PresentationSignal(); var release = PresentationSignal();
        var originalCalls = 0; var replacementCalls = 0; JsonObject? saved = null;
        editor.PersistRecoveryAsync = _ => { originalCalls++; saved = editor.CaptureDraft(); entered.TrySetResult(); return release.Task; };
        PropertyChangingEventHandler changing = (_, e) =>
        {
            if (e.PropertyName == nameof(editor.IsBusy) && !editor.IsBusy)
                editor.PersistRecoveryAsync = _ => { replacementCalls++; throw new IOException("Must not call a later receiver"); };
        };
        editor.PropertyChanging += changing; Task? original = null; Exception? first = null;
        try
        {
            original = editor.StartSeparateRequestCommand.ExecuteAsync(null);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(original.IsCompleted); Assert.True(editor.IsBusy); Assert.False(editor.NeedsRecovery); Assert.Null(editor.CaptureDraft()["run"]);
            Assert.NotNull(saved); Assert.Null(saved!["run"]); Assert.False(saved["needsRecovery"]!.GetValue<bool>());
            release.TrySetResult(); await original;
            Assert.Equal(1, originalCalls); Assert.Equal(0, replacementCalls); Assert.False(editor.IsBusy); Assert.False(editor.NeedsRecovery);
            Assert.Equal(AppText.Get("ui.assistant.separate.request.ready"), editor.Status); Assert.Equal(0, gateway.RunRequests);
        }
        catch (Exception error) { first = error; }
        finally { release.TrySetResult(); await SettleMutation(first, original, () => editor.PropertyChanging -= changing); }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task SeparateBusyOriginalEditorAbaRefusesBeforePersistence(bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var originalRun = Guid.NewGuid(); var snapshot = DirectSeparateDraft(editor, originalRun); var calls = 0; var transitioned = false;
        editor.PersistRecoveryAsync = _ => { calls++; return Task.CompletedTask; };
        void Retire(string? property, bool selectedPhase)
        {
            if (property != nameof(editor.IsBusy) || transitioned || !selectedPhase) return;
            transitioned = true; editor.ClearDraftCommand.Execute(null); editor.RestoreDraft(snapshot); editor.Status = "Restored before persistence";
        }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed) Retire(e.PropertyName, !editor.IsBusy); };
        PropertyChangedEventHandler onChanged = (_, e) => { if (changed) Retire(e.PropertyName, editor.IsBusy); };
        editor.PropertyChanging += changing; editor.PropertyChanged += onChanged;
        Task? original = null; Exception? first = null;
        try
        {
            original = editor.StartSeparateRequestCommand.ExecuteAsync(null); await original;
            Assert.True(transitioned); Assert.Equal(0, calls); Assert.True(editor.NeedsRecovery); Assert.False(editor.IsBusy);
            Assert.Equal(originalRun.ToString(), editor.CaptureDraft()["run"]!.GetValue<string>()); Assert.Equal("Restored before persistence", editor.Status);
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { editor.PropertyChanging -= changing; editor.PropertyChanged -= onChanged; }); }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task SeparateRecoveryPublicationCannotResumeAfterClearAndRestore(bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        DirectSeparateDraft(editor, Guid.NewGuid()); var laterRun = Guid.NewGuid(); var calls = 0; var transitioned = false;
        editor.PersistRecoveryAsync = _ => { calls++; return Task.CompletedTask; };
        void Retire(string? property)
        {
            if (property != nameof(editor.NeedsRecovery) || transitioned) return;
            transitioned = true; editor.ClearPrivateContext(); DirectSeparateDraft(editor, laterRun); editor.Status = "Later recovery owns this view";
        }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed) Retire(e.PropertyName); };
        PropertyChangedEventHandler onChanged = (_, e) => { if (changed) Retire(e.PropertyName); };
        editor.PropertyChanging += changing; editor.PropertyChanged += onChanged;
        Task? original = null; Exception? first = null;
        try
        {
            original = editor.StartSeparateRequestCommand.ExecuteAsync(null); await original;
            Assert.True(transitioned); Assert.Equal(0, calls); Assert.True(editor.NeedsRecovery);
            Assert.Equal(laterRun.ToString(), editor.CaptureDraft()["run"]!.GetValue<string>()); Assert.Equal("Later recovery owns this view", editor.Status);
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { editor.PropertyChanging -= changing; editor.PropertyChanged -= onChanged; }); }
    }

    [AvaloniaFact]
    public async Task SeparateActualPersistenceFailureRestoresOnlyOriginalStillOwnedRecoveryAndRawFirst()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var run = Guid.NewGuid(); DirectSeparateDraft(editor, run); var failure = new IOException("Original persistence may have partially written");
        editor.PersistRecoveryAsync = _ => Task.FromException(failure); Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = editor.StartSeparateRequestCommand.ExecuteAsync(null); observed = await Assert.ThrowsAsync<IOException>(() => original); Assert.Same(failure, observed);
            Assert.True(editor.NeedsRecovery); Assert.Equal(run.ToString(), editor.CaptureDraft()["run"]!.GetValue<string>()); Assert.False(editor.IsBusy);
            Assert.Equal(AppText.Get("ui.assistant.recovery.required"), editor.Status); Assert.Equal(0, gateway.RunRequests);
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { }, observed); }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task SeparatePendingFailureCannotRestoreOverNewEditorOrActor(bool actorAba)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        DirectSeparateDraft(editor, Guid.NewGuid()); var laterRun = Guid.NewGuid(); var entered = PresentationSignal(); var persistence = PresentationSignal();
        editor.PersistRecoveryAsync = _ => { entered.TrySetResult(); return persistence.Task; };
        var failure = new IOException("Original pending persistence"); Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = editor.StartSeparateRequestCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (actorAba) { var actor = session.ProfileChoice; session.ProfileChoice = session.Profiles[1]; session.ProfileChoice = actor; }
            else editor.ClearPrivateContext();
            DirectSeparateDraft(editor, laterRun); editor.Status = "New recovery status";
            persistence.TrySetException(failure); observed = await Assert.ThrowsAsync<IOException>(() => original); Assert.Same(failure, observed);
            Assert.True(editor.NeedsRecovery); Assert.Equal(laterRun.ToString(), editor.CaptureDraft()["run"]!.GetValue<string>()); Assert.Equal("New recovery status", editor.Status);
        }
        catch (Exception error) { first = error; }
        finally { persistence.TrySetResult(); await SettleMutation(first, original, () => { }, observed); }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task SeparateNormalPersistenceIsNotRolledBackByFinalStatusFailure(bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        DirectSeparateDraft(editor, Guid.NewGuid()); var calls = 0; var failure = new IOException("After normal persistence return"); var thrown = false;
        editor.PersistRecoveryAsync = _ => { calls++; return Task.CompletedTask; };
        void Fail(string? property) { if (property == nameof(editor.Status) && !thrown) { thrown = true; throw failure; } }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed) Fail(e.PropertyName); };
        PropertyChangedEventHandler onChanged = (_, e) => { if (changed) Fail(e.PropertyName); };
        editor.PropertyChanging += changing; editor.PropertyChanged += onChanged;
        Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = editor.StartSeparateRequestCommand.ExecuteAsync(null); observed = await Assert.ThrowsAsync<IOException>(() => original); Assert.Same(failure, observed);
            Assert.Equal(1, calls); Assert.True(thrown); Assert.False(editor.NeedsRecovery); Assert.Null(editor.CaptureDraft()["run"]);
            Assert.Equal(AppText.Get("ui.assistant.separate.request.ready"), editor.Status); Assert.False(editor.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { editor.PropertyChanging -= changing; editor.PropertyChanged -= onChanged; }, observed); }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task SeparateRollbackCallbackFailureStaysAfterOriginalPersistenceFailure(bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        DirectSeparateDraft(editor, Guid.NewGuid()); var nestedFirst = new IOException("Original nested persistence A"); var nestedSecond = new IOException("Original nested persistence B");
        var firstFailure = new AggregateException(nestedFirst, nestedSecond); var later = new IOException("Later owned rollback observer");
        var failed = false; editor.PersistRecoveryAsync = _ => { failed = true; return Task.FromException(firstFailure); };
        void Fail(string? property) { if (failed && property == nameof(editor.NeedsRecovery)) throw later; }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed) Fail(e.PropertyName); };
        PropertyChangedEventHandler onChanged = (_, e) => { if (changed) Fail(e.PropertyName); };
        editor.PropertyChanging += changing; editor.PropertyChanged += onChanged;
        Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = editor.StartSeparateRequestCommand.ExecuteAsync(null); var result = await Assert.ThrowsAsync<AggregateException>(() => original); observed = result;
            Assert.Equal(2, result.InnerExceptions.Count); Assert.Same(firstFailure, result.InnerExceptions[0]); Assert.Same(later, result.InnerExceptions[1]);
            Assert.Equal(2, firstFailure.InnerExceptions.Count); Assert.Same(nestedFirst, firstFailure.InnerExceptions[0]); Assert.Same(nestedSecond, firstFailure.InnerExceptions[1]);
            Assert.Equal(changed, editor.NeedsRecovery); Assert.False(editor.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { editor.PropertyChanging -= changing; editor.PropertyChanged -= onChanged; }, observed); }
    }

    [AvaloniaFact]
    public async Task EnrollmentCurrentResultKeepsOriginalTokenAndFinalStatus()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var selected = ConnectorSelectionFixture(editor); var expires = DateTimeOffset.UtcNow.AddMinutes(5); var calls = 0;
        gateway.Route = (request, _) =>
        {
            calls++; Assert.Equal(ConnectorSelectionPath("enrollment", selected.A.Id), request.RequestUri!.AbsolutePath);
            return Task.FromResult(PresentationJson(new EdgeEnrollmentDto(selected.A.Id, "Original synthetic token", expires), PlatformJsonContext.Default.EdgeEnrollmentDto));
        };
        Task? original = null; Exception? first = null;
        try
        {
            original = editor.PrepareEnrollmentCommand.ExecuteAsync(null); await original;
            Assert.Equal(1, calls); Assert.Equal("Original synthetic token", editor.EnrollmentToken); Assert.False(editor.RevealEnrollment);
            Assert.Equal(AppText.Format("ui.one.use.edge.enrollment.prepared.expires.0.existing.edge.credentials.are.revoked.by", AppText.Value(expires, "u")), editor.Status);
            Assert.Null(editor.LastConnectorOperation!.FirstFailure); Assert.True(editor.LastConnectorOperation.ActualFullTask!.IsCompleted); Assert.False(editor.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { }); }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task EnrollmentFinalStatusCallbackCannotRestoreOldContextOrToken(bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review); var selected = ConnectorSelectionFixture(editor);
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reply = ConnectorSelectionReply("enrollment", selected.A, session.CurrentProfile!.Id);
        gateway.Route = (_, _) => { entered.TrySetResult(); return response.Task; }; var transitioned = false;
        void Retire(string? property)
        {
            if (property != nameof(editor.Status) || transitioned) return;
            transitioned = true; session.ProfileChoice = session.Profiles[1]; editor.Status = "New profile enrollment status";
        }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed) Retire(e.PropertyName); };
        PropertyChangedEventHandler onChanged = (_, e) => { if (changed) Retire(e.PropertyName); };
        editor.PropertyChanging += changing; editor.PropertyChanged += onChanged; Task? original = null; Exception? first = null;
        try
        {
            original = editor.PrepareEnrollmentCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = editor.LastConnectorOperation!; response.TrySetResult(reply); await original;
            Assert.True(transitioned); Assert.Equal("New profile enrollment status", editor.Status); Assert.Equal("", editor.EnrollmentToken);
            Assert.IsType<EdgeEnrollmentDto>(work.ActualReturnedValue); Assert.True(work.ActualFullTask!.IsCompleted); Assert.False(editor.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleMutation(first, original, () => { editor.PropertyChanging -= changing; editor.PropertyChanged -= onChanged; }); }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task EnrollmentFinalStatusFailureRetainsRawFirstAndKnownResultForThatInvocation(bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review); var selected = ConnectorSelectionFixture(editor);
        gateway.Route = (_, _) => Task.FromResult(ConnectorSelectionReply("enrollment", selected.A, session.CurrentProfile!.Id));
        var failure = new IOException("Original enrollment final status observer"); var thrown = false;
        void Fail(string? property) { if (property == nameof(editor.Status) && !thrown) { thrown = true; throw failure; } }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed) Fail(e.PropertyName); };
        PropertyChangedEventHandler onChanged = (_, e) => { if (changed) Fail(e.PropertyName); };
        editor.PropertyChanging += changing; editor.PropertyChanged += onChanged;
        Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = editor.PrepareEnrollmentCommand.ExecuteAsync(null); observed = await Assert.ThrowsAsync<IOException>(() => original); Assert.Same(failure, observed);
            Assert.True(thrown); Assert.Same(failure, editor.LastConnectorOperation!.FirstFailure);
            Assert.IsType<EdgeEnrollmentDto>(editor.LastConnectorOperation.ActualReturnedValue);
            Assert.Equal(AppText.Get("ui.operation.response.received.presentation.failed"), editor.Status); Assert.False(editor.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { editor.PropertyChanging -= changing; editor.PropertyChanged -= onChanged; }, observed); }
    }
}

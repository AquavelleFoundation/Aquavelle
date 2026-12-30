// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;

namespace Aquavelle.UI.Tests.Features.Connected;

// Actual Haven command/session/HTTP source cases using the existing isolated session harness.
// All cases are UNRUN. Memory, DTO return and managed joins grant no curation/native/persistent authority.
public sealed partial class CloudSessionTests
{
    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("  ")] [InlineData("\ud800")]
    public void HavenRawKeepsNullableUnfinishedTextAndPlainCoordinateFacts(string? text)
    {
        var raw = HavenRaw(text);
        Assert.Equal(text, raw.Name); Assert.Equal(text, raw.Description); Assert.Equal(text, raw.CountryCode);
        Assert.Equal(text, raw.EvidenceUrl); Assert.Equal(text, raw.EvidenceLicense); Assert.Equal(text, raw.PriceText);
        Assert.Equal("unknown experience", raw.ExperienceType); Assert.Equal(-2, raw.Revision);
        Assert.True(double.IsNaN(raw.Coordinates.Latitude!.Value)); Assert.True(double.IsPositiveInfinity(raw.Coordinates.Longitude!.Value));
        Assert.False(raw.Coordinates.SensitiveCoordinates); Assert.Equal(-5, raw.Context.ActorPublicationRevision);
    }

    [Fact] public void HavenEvidenceCopiesEveryScalarWithoutSharingMutableArraysOrTruncating()
    {
        var row = new PlaceEvidenceDto(Guid.NewGuid(), "unknown criterion", "  description  ", "unfinished URL", "unknown license", DateTimeOffset.UtcNow, DateTimeOffset.MinValue);
        var rows = new[] { row }; var raw = HavenRaw(null, rows);
        rows[0] = row with { Description = "Changed array" };
        var copied = Assert.Single(raw.Evidence)!;
        Assert.Equal(row.Id, copied.Id); Assert.Equal(row.Criterion, copied.Criterion); Assert.Equal(row.Description, copied.Description);
        Assert.Equal(row.SourceUrl, copied.SourceUrl); Assert.Equal(row.License, copied.License);
        Assert.Equal(row.ObservedAtUtc, copied.ObservedAtUtc); Assert.Equal(row.ExpiresAtUtc, copied.ExpiresAtUtc);
        Assert.Throws<NotSupportedException>(() => ((IList<HavenPlaceEvidenceFacts?>)raw.Evidence)[0] = null);
        Assert.Null(Assert.Single(HavenRaw(null, [null!]).Evidence));
        Assert.Throws<ArgumentException>(() => HavenRaw(null, Enumerable.Repeat(row, HavenPlaceRawForm.MaximumEvidenceFacts + 1)));
        var half = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits);
        Assert.Throws<ArgumentException>(() => HavenRaw(half + "x"));
        Assert.Throws<ArgumentException>(() => HavenRaw(null, [row with { Description = half }, row with { Description = half, SourceUrl = "overflow" }]));
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task HavenRawSizeRefusalKeepsLiveTextAndPreventsBusyOrOriginalSend(bool aggregate)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); haven.NewDraft();
        var text = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + (aggregate ? 0 : 1));
        haven.Name = text; if (aggregate) { haven.Description = text; haven.EvidenceLicense = "overflow"; }
        var calls = 0; var busy = 0;
        http.Route = (request, _) => { if (HavenSaveRequest(request)) calls++; return null; };
        PropertyChangedEventHandler observer = (_, args) => { if (args.PropertyName == nameof(haven.IsBusy)) busy++; };
        haven.PropertyChanged += observer;
        try { await haven.SaveDraftCommand.ExecuteAsync(null); }
        finally { haven.PropertyChanged -= observer; }
        Assert.Same(text, haven.Name); Assert.True(haven.HasDraft); Assert.IsType<ArgumentException>(haven.HavenCaptureFailure);
        Assert.Empty(haven.HavenSubmissions); Assert.Equal(0, calls); Assert.Equal(0, busy);
    }

    [AvaloniaFact] public async Task HavenEvidenceCountRefusalKeepsAllOriginalRowsWithoutSendingAPreviousCopy()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); FillHaven(haven);
        for (var i = 0; i <= HavenPlaceRawForm.MaximumEvidenceFacts; i++) haven.DraftEvidence.Add(HavenEvidence());
        var calls = 0; http.Route = (request, _) => { if (HavenSaveRequest(request)) calls++; return null; };
        await haven.SaveDraftCommand.ExecuteAsync(null);
        Assert.Equal(HavenPlaceRawForm.MaximumEvidenceFacts + 1, haven.DraftEvidence.Count);
        Assert.Equal(" Original nature place ", haven.Name); Assert.True(haven.HasDraft);
        Assert.IsType<ArgumentException>(haven.HavenCaptureFailure); Assert.Empty(haven.HavenSubmissions); Assert.Equal(0, calls);
    }

    [AvaloniaFact] public async Task HavenVersionRefusalDoesNotReinterpretTheLastAcceptedRawAsNewInput()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review, 1); haven.NewDraft();
        var prior = HavenStamp(haven.HavenRecovery!); haven.Name = "Newest input";
        await haven.SaveDraftCommand.ExecuteAsync(null);
        Assert.Same(prior, HavenStamp(haven.HavenRecovery!)); Assert.Equal("Newest input", haven.Name);
        Assert.NotNull(haven.HavenCaptureFailure); Assert.Empty(haven.HavenSubmissions); Assert.False(haven.IsBusy);
    }

    [AvaloniaFact] public async Task HavenRawRefusalOutsideEditingCannotCountAsResolvedDeparture()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); Assert.False(haven.IsEditing);
        var live = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1); var prior = HavenStamp(haven.HavenRecovery!);
        haven.Name = live; await haven.SaveDraftCommand.ExecuteAsync(null);
        Assert.Same(live, haven.Name); Assert.Same(prior, HavenStamp(haven.HavenRecovery!)); Assert.True(haven.HasDraft);
        Assert.NotNull(haven.HavenCaptureFailure); Assert.Empty(haven.HavenSubmissions);
        haven.ClearPrivateContext(); Assert.Equal("", haven.Name); Assert.False(haven.HasDraft);
        Assert.Null(haven.HavenCaptureFailure); Assert.NotNull(haven.FirstHavenCaptureFailure);
    }

    [AvaloniaFact] public async Task HavenSaveFreezesCompleteRawEvidenceAndRealProducerBeforeBusyCallbacks()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); FillHaven(haven);
        var evidence = HavenEvidence(); haven.DraftEvidence.Add(evidence); haven.EvidenceDescription = "Unfinished evidence text";
        var response = HavenResponse(); var started = PresentationSignal(); PlaceInput? sent = null;
        http.Route = (request, ct) => HavenSaveRequest(request) ? Send(request, ct) : null;
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        { sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.PlaceInput); started.TrySetResult(); return await response.Task; }
        PropertyChangedEventHandler edit = (_, args) =>
        {
            if (args.PropertyName != nameof(haven.IsBusy) || !haven.IsBusy) return;
            var work = Assert.Single(haven.HavenSubmissions); Assert.NotNull(work.ProducerTask); Assert.Same(work.ProducerTask, work.Action.ActualFullTask);
            haven.Name = "Later live name"; haven.CountryCode = "later country"; haven.WildlifePolicy = "Later policy";
            haven.EvidenceDescription = "Later unfinished evidence"; haven.DraftEvidence.Clear();
        };
        haven.PropertyChanged += edit; var actual = haven.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(haven.HavenSubmissions);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.SendTask is not null, actual);
            Assert.Same(actual, work.ProducerTask);
            Assert.Same(session.Client, work.OriginalClient); Assert.Equal("in", work.Values.CountryCode);
            Assert.Equal("Unfinished evidence text", work.Values.EvidenceDescription); Assert.Equal(evidence.Id, Assert.Single(work.Values.Evidence)!.Id);
            Assert.Equal(" Original nature place ", sent!.Name); Assert.Equal("IN", sent.CountryCode);
            Assert.Equal("Original wildlife policy", sent.WildlifePolicy); Assert.Equal(evidence, Assert.Single(sent.Evidence));
            Assert.True(sent.NoZooOrCaptiveEntertainment); Assert.True(sent.SensitiveCoordinates);
            var send = work.SendTask!; Assert.False(send.IsCompleted);
            response.TrySetResult(PresentationJson(HavenReturned(session), PlatformJsonContext.Default.PlaceDto)); await actual;
            Assert.Same(await send, work.ReturnedValue); Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue); Assert.True(work.ReturnObserved); Assert.True(work.ResponseRejected); Assert.Null(work.SavedBaselineAcknowledgement); Assert.False(work.Action.IsExplicitlyRetired);
            Assert.Equal("Later live name", haven.Name); Assert.Equal("Later unfinished evidence", haven.EvidenceDescription);
            Assert.Empty(haven.DraftEvidence); Assert.True(haven.HasDraft);
        }
        finally { haven.PropertyChanged -= edit; response.TrySetCanceled(); await actual; }
    }

    [AvaloniaFact] public async Task HavenEditingCoordinatesAndRevisionComeFromTheOriginalSelectedPlace()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review);
        var selected = HavenReturnedForSave(session) with { Latitude = 12.5, Longitude = 73.25, SensitiveCoordinates = false, Revision = 7, Evidence = [HavenEvidenceForSave()] };
        haven.Place = selected; haven.EditSelectedCommand.Execute(null); haven.Name = "Edited title";
        http.Route = (request, _) => HavenSaveRequest(request) ? R1130HavenSavedResponseAsync(request, session.CurrentProfile!.Id) : null;
        await haven.SaveDraftCommand.ExecuteAsync(null); var work = Assert.Single(haven.HavenSubmissions);
        Assert.Same(selected, work.OriginalEditingPlace); Assert.Equal(selected.Id, work.Values.EditingId); Assert.Equal(7, work.Values.Revision);
        Assert.Equal(7, work.ParsedRequest!.ExpectedRevision); Assert.Equal(12.5, work.ParsedRequest.Latitude); Assert.Equal(73.25, work.ParsedRequest.Longitude);
        Assert.False(work.ParsedRequest.SensitiveCoordinates); Assert.Equal(selected.Evidence[0], Assert.Single(work.ParsedRequest.Evidence));
        Assert.True(work.ReturnObserved); Assert.False(haven.HasDraft);
    }

    [AvaloniaFact] public async Task HavenSameEditorCommitAdoptsReturnedIdAndSubmittedBaselineWithoutReplacingNewerText()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); FillHavenForSave(haven);
        var response = HavenResponse(); var started = PresentationSignal(); var returned = HavenReturned(session); var calls = 0;
        http.Route = (request, _) => { if (!HavenSaveRequest(request)) return null; calls++; started.TrySetResult();
            return calls == 1 ? response.Task : R1130HavenSavedResponseAsync(request, session.CurrentProfile!.Id); };
        var actual = haven.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            haven.Name = "Later live edit"; response.TrySetResult(PresentationJson(HavenReply(haven.HavenSubmissions[0], returned.Id), PlatformJsonContext.Default.PlaceDto)); await actual;
            var first = Assert.Single(haven.HavenSubmissions); Assert.Null(first.Values.EditingId); Assert.Null(first.ParsedRequest!.ExpectedRevision);
            Assert.Equal("Later live edit", haven.Name); Assert.True(haven.HasDraft);
            Assert.Equal(returned.Id, HavenCurrentValues(haven, haven.HavenRecovery!).EditingId);
            Assert.Equal(returned.Revision, HavenCurrentValues(haven, haven.HavenRecovery!).Revision);
            await haven.SaveDraftCommand.ExecuteAsync(null); var second = haven.HavenSubmissions[1];
            Assert.Equal(returned.Id, second.Values.EditingId); Assert.Equal(returned.Revision, second.ParsedRequest!.ExpectedRevision);
            Assert.Equal("Later live edit", second.ParsedRequest.Name); Assert.Equal(2, calls); Assert.False(haven.HasDraft);
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaTheory]
    [InlineData("profile")] [InlineData("same-account")] [InlineData("account")]
    public async Task HavenBusyActorPublicationRefusesFrozenOldServiceEntry(string change)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); FillHaven(haven); var account = session.Account; var calls = 0;
        http.Route = (request, _) => { if (HavenSaveRequest(request)) calls++; return null; };
        PropertyChangedEventHandler observer = (_, args) =>
        {
            if (args.PropertyName != nameof(haven.IsBusy) || !haven.IsBusy) return;
            if (change == "profile") session.CurrentProfile = session.Profiles[1];
            else session.Account = account! with { AccountId = change == "account" ? Guid.NewGuid() : account!.AccountId, DisplayName = "New publication" };
        };
        haven.PropertyChanged += observer;
        try { await haven.SaveDraftCommand.ExecuteAsync(null); }
        finally { haven.PropertyChanged -= observer; }
        var work = Assert.Single(haven.HavenSubmissions); Assert.Same(account, work.OriginalAccount);
        Assert.Null(work.SendTask); Assert.NotNull(work.FirstFailure); Assert.Equal(0, calls); Assert.True(haven.HasDraft);
    }

    [AvaloniaTheory]
    [InlineData(false, false)] [InlineData(true, false)] [InlineData(false, true)] [InlineData(true, true)]
    public async Task HavenActorA_B_ARefusesOldEntryAndLateCurrentPublication(bool profile, bool afterSend)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); FillHaven(haven);
        var response = HavenResponse(); var started = PresentationSignal(); var calls = 0; var account = session.Account; var originalProfile = session.CurrentProfile;
        void Switch() { if (profile) { session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = originalProfile; }
            else { session.Account = account! with { DisplayName = "Intermediate same-account publication" }; session.Account = account; } }
        http.Route = (request, _) => { if (!HavenSaveRequest(request)) return null; calls++; started.TrySetResult(); return response.Task; };
        PropertyChangedEventHandler observer = (_, args) => { if (!afterSend && args.PropertyName == nameof(haven.IsBusy) && haven.IsBusy) Switch(); };
        haven.PropertyChanged += observer; var actual = haven.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            if (afterSend) { await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); Switch();
                response.TrySetResult(PresentationJson(HavenReturned(session), PlatformJsonContext.Default.PlaceDto)); }
            await actual; var work = Assert.Single(haven.HavenSubmissions);
            Assert.Same(account, session.Account); Assert.Same(originalProfile, session.CurrentProfile);
            Assert.True(HavenCurrentValues(haven, haven.HavenRecovery!).Context.ActorPublicationRevision > work.Values.Context.ActorPublicationRevision);
            Assert.Null(haven.Place); Assert.Null(HavenCurrentValues(haven, haven.HavenRecovery!).EditingId);
            Assert.Equal(afterSend ? 1 : 0, calls); Assert.Equal(afterSend, work.ReturnObserved); Assert.True(haven.HasDraft);
        }
        finally { haven.PropertyChanged -= observer; response.TrySetCanceled(); await actual; }
    }

    [AvaloniaFact] public async Task HavenResetThenNewEditorKeepsLateReturnOnlyInOriginalWorkHistory()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); FillHaven(haven); var response = HavenResponse(); var started = PresentationSignal();
        http.Route = (request, _) => { if (!HavenSaveRequest(request)) return null; started.TrySetResult(); return response.Task; };
        var actual = haven.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(haven.HavenSubmissions); var original = work.Recovery;
            haven.ClearPrivateContext(); haven.NewDraft(); haven.Name = "A new editor"; var current = haven.HavenRecovery;
            Assert.False(original.TryGetOwnedInputStamp(out var gone)); Assert.Null(gone); Assert.Throws<InvalidOperationException>(() => original.Current);
            AssertHavenCapturedValues(haven, work); Assert.Equal(1, haven.HavenRetentionScope.ChargedCustodyFrames);
            response.TrySetResult(PresentationJson(HavenReturned(session), PlatformJsonContext.Default.PlaceDto)); await actual;
            Assert.NotSame(original, current); Assert.True(work.ReturnObserved); Assert.Equal("A new editor", haven.Name); Assert.Null(haven.Place);
            Assert.Null(HavenCurrentValues(haven, current!).EditingId); Assert.True(haven.HasDraft);
            Assert.Throws<InvalidOperationException>(() => original.AcceptOwnedInput(HavenRawCopy(work.Values)));
            Assert.False(original.TryGetOwnedInputStamp(out _)); Assert.Null(work.BookkeepingFailure); Assert.Null(haven.HavenClosedSnapshotFailure);
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task HavenRestoredEditorReceiverOrIdCannotReceiveAnEarlierPendingReturn(bool sameId)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); var selected = HavenReturned(session) with { Latitude = 10, Longitude = 20 };
        haven.Place = selected; haven.EditSelectedCommand.Execute(null); haven.Name = "Pending original save";
        var response = HavenResponse(); var started = PresentationSignal();
        http.Route = (request, _) => { if (!HavenSaveRequest(request)) return null; started.TrySetResult(); return response.Task; };
        var actual = haven.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(haven.HavenSubmissions); var replacement = haven.CaptureDraft();
            replacement["Name"] = "Restored input"; if (!sameId) replacement["editorId"] = Guid.NewGuid().ToString();
            haven.RestoreDraft(replacement); var expectedId = replacement["editorId"]!.GetValue<string>();
            response.TrySetResult(PresentationJson(selected with { Revision = 2 }, PlatformJsonContext.Default.PlaceDto)); await actual;
            Assert.True(work.ReturnObserved); Assert.Equal("Restored input", haven.Name); Assert.True(haven.HasDraft);
            Assert.Equal(expectedId, haven.CaptureDraft()["editorId"]!.GetValue<string>());
            Assert.Equal("1", haven.CaptureDraft()["revision"]!.GetValue<string>()); Assert.Same(selected, haven.Place);
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task HavenSameOwnerNewDraftRestoreKeepsNullIdentityDespiteEarlierObservedSave(bool returningRaw)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); FillHavenForSave(haven); haven.EvidenceDescription = "Unsubmitted evidence detail";
        var response = HavenResponse(); var started = PresentationSignal(); var oldReturn = HavenReturned(session); var nextReturn = HavenReturned(session);
        var requests = new List<(HttpMethod Method, string Path)>();
        http.Route = (request, _) =>
        {
            if (!HavenSaveRequest(request)) return null;
            requests.Add((request.Method, request.RequestUri!.AbsolutePath)); started.TrySetResult();
            return requests.Count == 1 ? response.Task : R1130HavenSavedResponseAsync(request, session.CurrentProfile!.Id, createdId: nextReturn.Id);
        };
        var actual = haven.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(haven.HavenSubmissions);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.SendTask is not null, actual);
            var originalRecovery = work.Recovery;
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
            Assert.Null(work.Values.EditingId); Assert.Null(work.Values.Revision); Assert.Null(work.OriginalEditingPlace);
            Assert.Null(work.ParsedRequest!.ExpectedRevision); Assert.NotNull(work.SendTask); Assert.False(work.SendTask.IsCompleted);
            var replacement = haven.CaptureDraft();
            Assert.Null(replacement["editorId"]); Assert.Null(replacement["revision"]); Assert.Null(replacement["snapshot"]);
            // Restoring even the original A tuple after a temporary B edit creates a different editor lifetime.
            haven.Name = "Temporary B input";
            if (!returningRaw) { replacement["Name"] = "Restored new place"; replacement["Description"] = "Restored description"; }
            haven.RestoreDraft(replacement);
            var restoredDraft = haven.CaptureDraft().ToJsonString(); var restoredRecovery = haven.HavenRecovery!;
            var restoredCurrent = HavenStamp(restoredRecovery); var restoredRaw = HavenCurrentValues(haven, restoredRecovery);
            Assert.NotSame(originalRecovery, restoredRecovery); Assert.Null(restoredRaw.EditingId); Assert.Null(restoredRaw.Revision);
            Assert.Equal(replacement["Name"]!.GetValue<string>(), restoredRaw.Name);
            Assert.Equal("Unsubmitted evidence detail", restoredRaw.EvidenceDescription);
            Assert.Throws<InvalidOperationException>(() => originalRecovery.AcceptOwnedInput(HavenRawCopy(work.Values)));
            Assert.Equal(replacement.ToJsonString(), restoredDraft);
            response.TrySetResult(PresentationJson(HavenReply(work, oldReturn.Id), PlatformJsonContext.Default.PlaceDto)); await actual;
            Assert.Same(await work.SendTask, work.ReturnedValue); Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue);
            Assert.True(work.ReturnObserved); Assert.Equal(oldReturn.Id, work.ReturnedValue!.Id); Assert.Null(work.FirstFailure);
            Assert.Equal(restoredDraft, haven.CaptureDraft().ToJsonString()); Assert.Null(haven.Place); Assert.True(haven.HasDraft);
            AssertHavenValues(restoredRaw, HavenCurrentValues(haven, restoredRecovery));
            Assert.Equal(restoredCurrent.InputVersion, HavenStamp(restoredRecovery).InputVersion);
            Assert.Equal(restoredCurrent.SubmissionVersion, HavenStamp(restoredRecovery).SubmissionVersion);
            Assert.Single(requests); Assert.Single(haven.HavenSubmissions);
            await haven.SaveDraftCommand.ExecuteAsync(null); var next = haven.HavenSubmissions[1];
            Assert.Same(restoredRecovery, next.Recovery); Assert.Null(next.Values.EditingId); Assert.Null(next.ParsedRequest!.ExpectedRevision);
            Assert.Equal(restoredRaw.Name, next.ParsedRequest.Name); Assert.Equal(nextReturn.Id, next.ReturnedValue!.Id);
            Assert.Equal(nextReturn.Id, HavenCurrentValues(haven, haven.HavenRecovery!).EditingId);
            Assert.Same(next.ReturnedValue, haven.Place); Assert.Equal(2, requests.Count);
            Assert.All(requests, request => { Assert.Equal(HttpMethod.Post, request.Method); Assert.Equal("/api/v1/app-services/places", request.Path); });
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task HavenSameOwnerNewDraftRestoreRetainsOriginalSendFirstWithoutReplayingOrAdoptingAnId(bool returningRaw)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); FillHavenForSave(haven);
        var response = HavenResponse(); var started = PresentationSignal(); var first = new HttpRequestException("Original pending Haven Send");
        var nextReturn = HavenReturned(session); var calls = 0;
        http.Route = (request, _) =>
        {
            if (!HavenSaveRequest(request)) return null;
            calls++; started.TrySetResult();
            return calls == 1 ? response.Task : R1130HavenSavedResponseAsync(request, session.CurrentProfile!.Id, createdId: nextReturn.Id);
        };
        var actual = haven.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(haven.HavenSubmissions);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.SendTask is not null, actual);
            var oldRecovery = work.Recovery;
            var send = work.SendTask!; Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
            var replacement = haven.CaptureDraft(); haven.Name = "Temporary B input";
            if (!returningRaw) replacement["Name"] = "Restored failed-save input";
            haven.RestoreDraft(replacement); var restoredRecovery = haven.HavenRecovery!;
            var restoredCurrent = HavenStamp(restoredRecovery); var restoredRaw = HavenCurrentValues(haven, restoredRecovery);
            var restoredDraft = haven.CaptureDraft().ToJsonString(); Assert.Equal(replacement.ToJsonString(), restoredDraft);
            Assert.NotSame(oldRecovery, restoredRecovery); Assert.Throws<InvalidOperationException>(() => oldRecovery.AcceptOwnedInput(HavenRawCopy(work.Values)));
            response.TrySetException(first); await actual;
            Assert.Same(first, await Assert.ThrowsAsync<HttpRequestException>(() => send));
            Assert.Same(first, work.FirstFailure); Assert.Same(work.OriginalClient, work.FirstFailureReceiver);
            Assert.Contains(work.Action.Failures, row => ReferenceEquals(row.Error, first) && ReferenceEquals(row.OriginalReceiver, work.OriginalClient));
            Assert.False(work.ReturnObserved); Assert.Null(work.ReturnedValue); Assert.Null(haven.Place);
            Assert.Equal(restoredDraft, haven.CaptureDraft().ToJsonString()); Assert.True(haven.HasDraft);
            AssertHavenValues(restoredRaw, HavenCurrentValues(haven, restoredRecovery));
            Assert.Equal(restoredCurrent.InputVersion, HavenStamp(restoredRecovery).InputVersion);
            Assert.Equal(restoredCurrent.SubmissionVersion, HavenStamp(restoredRecovery).SubmissionVersion);
            Assert.Equal(1, calls); Assert.Single(haven.HavenSubmissions);
            await haven.SaveDraftCommand.ExecuteAsync(null); var next = haven.HavenSubmissions[1];
            Assert.Null(next.Values.EditingId); Assert.Null(next.ParsedRequest!.ExpectedRevision);
            Assert.Equal(restoredRaw.Name, next.ParsedRequest.Name); Assert.Equal(nextReturn.Id, next.ReturnedValue!.Id); Assert.Equal(2, calls);
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task HavenOpeningObserverFirstRetainsFaultedFullTaskAndPermitsALaterExplicitSave(bool changing)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); FillHavenForSave(haven); var first = new InvalidOperationException("Original busy observer"); var calls = 0;
        http.Route = (request, _) => { if (!HavenSaveRequest(request)) return null; calls++; return R1130HavenSavedResponseAsync(request, session.CurrentProfile!.Id); };
        PropertyChangedEventHandler changed = (_, args) => { if (args.PropertyName == nameof(haven.IsBusy) && haven.IsBusy) throw first; };
        PropertyChangingEventHandler before = (_, args) => { if (args.PropertyName == nameof(haven.IsBusy) && !haven.IsBusy) throw first; };
        if (changing) haven.PropertyChanging += before; else haven.PropertyChanged += changed;
        Task? actual = null;
        try { Assert.Same(first, await Assert.ThrowsAsync<InvalidOperationException>(() => actual = haven.SaveDraftCommand.ExecuteAsync(null))); }
        finally { haven.PropertyChanging -= before; haven.PropertyChanged -= changed; }
        var work = Assert.Single(haven.HavenSubmissions); Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
        Assert.Same(first, work.FirstFailure); Assert.Same(haven, work.FirstFailureReceiver); Assert.False(haven.IsBusy); Assert.Equal(0, calls);
        await haven.SaveDraftCommand.ExecuteAsync(null); Assert.Equal(1, calls); Assert.Equal(2, haven.HavenSubmissions.Count);
    }

    [AvaloniaFact] public async Task HavenOpeningAndBusyResetFailuresRetainFirstThenOrderedCleanup()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); FillHaven(haven);
        var first = new InvalidOperationException("Opening"); var cleanup = new ArgumentException("Reset"); var calls = 0;
        http.Route = (request, _) => { if (HavenSaveRequest(request)) calls++; return null; };
        PropertyChangedEventHandler observer = (_, args) => { if (args.PropertyName == nameof(haven.IsBusy)) throw haven.IsBusy ? first : cleanup; };
        haven.PropertyChanged += observer;
        try { var aggregate = await Assert.ThrowsAsync<AggregateException>(() => haven.SaveDraftCommand.ExecuteAsync(null));
            Assert.Same(first, aggregate.InnerExceptions[0]); Assert.Same(cleanup, aggregate.InnerExceptions[1]); }
        finally { haven.PropertyChanged -= observer; }
        var work = Assert.Single(haven.HavenSubmissions); Assert.Same(first, work.FirstFailure); Assert.False(haven.IsBusy); Assert.Equal(0, calls);
        Assert.Contains(work.Action.Failures, row => ReferenceEquals(row.Error, cleanup)); Assert.True(work.ProducerTask!.IsFaulted);
    }

    [AvaloniaTheory]
    [InlineData("generic")] [InlineData("argument")] [InlineData("cancel")]
    public async Task HavenKnownSaveReturnRetainsTruthfulStatusDespiteBorrowedPublicationFailure(string kind)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); FillHavenForSave(haven); var returned = HavenReturned(session);
        Exception first = kind == "argument" ? new ArgumentException("Publication") : kind == "cancel" ? new OperationCanceledException("Publication") : new InvalidOperationException("Publication");
        http.Route = (request, _) => HavenSaveRequest(request) ? R1130HavenSavedResponseAsync(request, session.CurrentProfile!.Id, createdId: returned.Id) : null;
        PropertyChangingEventHandler observer = (_, args) => { if (args.PropertyName == nameof(haven.Place)) throw first; };
        haven.PropertyChanging += observer;
        try { await haven.SaveDraftCommand.ExecuteAsync(null); }
        finally { haven.PropertyChanging -= observer; }
        var work = Assert.Single(haven.HavenSubmissions); Assert.True(work.ReturnObserved); Assert.Same(first, work.FirstFailure);
        Assert.Equal(returned.Id, HavenCurrentValues(haven, haven.HavenRecovery!).EditingId);
        Assert.Equal(AppText.Get("ui.draft.saved.to.the.server.publication.and.curation.are.separate") + " " + AppText.Get("ui.save.or.discard.the.current.draft.first"), haven.Status);
        Assert.Null(haven.Place); Assert.False(haven.IsBusy);
    }

    [AvaloniaFact] public async Task HavenSendFirstSurvivesSecondaryStatusObserverFailure()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); FillHaven(haven); var first = new HttpRequestException("Original Send"); var secondary = new InvalidOperationException("Status observer");
        http.Route = (request, _) => HavenSaveRequest(request) ? Task.FromException<HttpResponseMessage>(first) : null;
        PropertyChangedEventHandler observer = (_, args) => { if (args.PropertyName == nameof(haven.Status)) throw secondary; };
        haven.PropertyChanged += observer;
        try { Assert.Same(secondary, await Assert.ThrowsAsync<InvalidOperationException>(() => haven.SaveDraftCommand.ExecuteAsync(null))); }
        finally { haven.PropertyChanged -= observer; }
        var work = Assert.Single(haven.HavenSubmissions); Assert.Same(first, work.FirstFailure); Assert.Same(work.OriginalClient, work.FirstFailureReceiver);
        Assert.Contains(work.Action.Failures, row => ReferenceEquals(row.Error, secondary)); Assert.NotNull(work.SendTask); Assert.False(work.ReturnObserved);
    }

    [AvaloniaFact] public async Task HavenExactReturnAndFullProducerRemainDirectDespiteCommonBookkeepingConflict()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); FillHavenForSave(haven); var returned = HavenReturned(session);
        http.Route = (request, _) => { if (!HavenSaveRequest(request)) return null;
            var work = Assert.Single(haven.HavenSubmissions); work.Recovery.ObserveActionReturn(work.Action, returned with { Id = Guid.NewGuid() });
            return R1130HavenSavedResponseAsync(request, session.CurrentProfile!.Id, createdId: returned.Id); };
        var actual = haven.SaveDraftCommand.ExecuteAsync(null); await actual; var original = Assert.Single(haven.HavenSubmissions);
        Assert.Same(actual, original.ProducerTask); Assert.Same(actual, original.Action.ActualFullTask);
        Assert.Equal(returned.Id, original.ReturnedValue!.Id); Assert.True(original.ReturnObserved); Assert.NotNull(original.BookkeepingFailure);
        Assert.True(haven.HasDraft); await haven.SaveDraftCommand.ExecuteAsync(null); Assert.Single(haven.HavenSubmissions); Assert.NotNull(haven.HavenCaptureFailure);
    }

    [AvaloniaFact] public async Task HavenHeldBookkeepingCannotSubstituteTheSendChildForItsOriginalFullProducer()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); FillHavenForSave(haven); var response = HavenResponse(); var started = PresentationSignal();
        http.Route = (request, _) => { if (!HavenSaveRequest(request)) return null; started.TrySetResult(); return response.Task; };
        var actual = haven.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(haven.HavenSubmissions);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.SendTask is not null, actual);
            Assert.NotSame(actual, work.SendTask);
            // Deliberately conflicting bookkeeping uses an actually entered child, never a fictitious producer.
            var failure = Assert.Throws<Innvt.Framework.Core.Recovery.FormRecoverySession<HavenPlaceRawForm>.ReservationFailureException>(() => work.Recovery.RetainActionTask(work.Action, work.SendTask!));
            Assert.IsType<InvalidOperationException>(failure.InnerException);
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask); Assert.False(actual.IsCompleted);
            response.TrySetResult(PresentationJson(HavenReply(work), PlatformJsonContext.Default.PlaceDto)); await actual;
            Assert.True(work.ReturnObserved); Assert.Same(await work.SendTask!, work.ReturnedValue);
            Assert.Same(actual, work.ProducerTask); Assert.NotNull(work.BookkeepingFailure); Assert.True(haven.HasDraft);
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaFact] public async Task HavenClosedMemoryKeepsEnteredWorkButCannotSubmitNewPostSealInput()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); FillHaven(haven); var response = HavenResponse(); var started = PresentationSignal(); var calls = 0;
        http.Route = (request, _) => { if (!HavenSaveRequest(request)) return null; calls++; started.TrySetResult(); return response.Task; };
        var actual = haven.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); var work = Assert.Single(haven.HavenSubmissions);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null, actual);
            haven.CloseHavenMemoryInput(); Assert.True(work.Recovery.TryGetOwnedInputStamp(out _)); Assert.Null(haven.HavenClosedSnapshotFailure);
            haven.Name = "Post-seal live input"; await haven.SaveDraftCommand.ExecuteAsync(null);
            Assert.Equal(1, calls); Assert.False(actual.IsCompleted); Assert.Same(actual, work.ProducerTask);
            response.TrySetResult(PresentationJson(HavenReturned(session), PlatformJsonContext.Default.PlaceDto)); await actual;
            Assert.True(work.ReturnObserved); Assert.Equal("Post-seal live input", haven.Name); Assert.Null(haven.Place); Assert.Single(haven.HavenSubmissions);
            Assert.Throws<InvalidOperationException>(() => work.Recovery.AcceptOwnedInput(HavenRawCopy(work.Values))); Assert.False(work.Recovery.HasCurrentCheckpoint);
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaFact] public async Task HavenOriginalWorkspaceSealClosesOnlyItsMemoryInputAndJoinsEnteredSave()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var main = await DepartureMainAsync(session, new DeparturePreferences());
        var haven = main.Workspace!.Haven; FillHaven(haven); var original = haven.HavenRecovery; var response = HavenResponse(); var started = PresentationSignal();
        http.Route = (request, _) => { if (!HavenSaveRequest(request)) return null; started.TrySetResult(); return response.Task; };
        var actual = haven.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); var work = Assert.Single(haven.HavenSubmissions);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null, actual);
            main.Workspace.SealInteractiveAdmission(); Assert.Same(original, work.Recovery); Assert.Same(actual, work.ProducerTask); Assert.False(actual.IsCompleted);
            Assert.Throws<InvalidOperationException>(() => original!.AcceptOwnedInput(HavenRawCopy(work.Values)));
            response.TrySetResult(PresentationJson(HavenReturned(session), PlatformJsonContext.Default.PlaceDto)); await actual;
            Assert.True(work.ReturnObserved); Assert.Null(haven.Place); Assert.False(original!.HasCurrentCheckpoint);
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [AvaloniaFact] public async Task HavenPendingEvidenceAndJsonDraftShapeRemainSeparateFromMemoryWork()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var haven = HavenEditor(session, review); FillHaven(haven); haven.EvidenceUrl = "unfinished URL"; haven.EvidenceLicense = "pending license";
        var evidence = HavenEvidence(); haven.DraftEvidence.Add(evidence); var json = haven.CaptureDraft();
        Assert.Equal(1, json["version"]!.GetValue<int>()); Assert.Equal("unfinished URL", json["EvidenceUrl"]!.GetValue<string>());
        Assert.False(json.ContainsKey("formRecovery")); Assert.False(json.ContainsKey("producerTask"));
        haven.ClearPrivateContext(); haven.RestoreDraft(json);
        Assert.Equal(" Original nature place ", haven.Name); Assert.Equal("unfinished URL", haven.EvidenceUrl); Assert.Equal(evidence, Assert.Single(haven.DraftEvidence));
        http.Route = (request, _) => HavenSaveRequest(request) ? Task.FromResult(PresentationJson(HavenReturned(session), PlatformJsonContext.Default.PlaceDto)) : null;
        await haven.SaveDraftCommand.ExecuteAsync(null); var work = Assert.Single(haven.HavenSubmissions);
        Assert.Equal("unfinished URL", work.Values.EvidenceUrl); Assert.Equal(evidence, Assert.Single(work.ParsedRequest!.Evidence));
        Assert.True(work.ResponseRejected); Assert.Null(work.SavedBaselineAcknowledgement); Assert.False(work.Action.IsExplicitlyRetired);
        Assert.True(haven.HasDraft); Assert.Equal("unfinished URL", haven.EvidenceUrl); Assert.Null(haven.MarketRecovery); Assert.Empty(haven.MarketSubmissions);
    }

    private static void EvidenceInput(DiscoveryViewModel editor, string suffix)
    {
        editor.EvidenceCriterion = "criterion " + suffix; editor.EvidenceDescription = "description " + suffix;
        editor.EvidenceUrl = "https://example.test/evidence?source=" + suffix; editor.EvidenceLicense = "license " + suffix;
    }
    private static void AssertEvidenceRaw(DiscoveryViewModel editor)
    {
        var raw = HavenCurrentValues(editor, editor.HavenRecovery!);
        Assert.Equal(editor.EvidenceCriterion, raw.EvidenceCriterion); Assert.Equal(editor.EvidenceDescription, raw.EvidenceDescription);
        Assert.Equal(editor.EvidenceUrl, raw.EvidenceUrl); Assert.Equal(editor.EvidenceLicense, raw.EvidenceLicense);
        Assert.Equal(editor.DraftEvidence.Count, raw.Evidence.Count);
        for (var i = 0; i < raw.Evidence.Count; i++) Assert.Equal(editor.DraftEvidence[i].Id, raw.Evidence[i]!.Id);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task EvidenceAddPreservesOriginalNonEditingBusyAdmissionRowFactsAndClearOrder(bool market)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        Assert.False(editor.IsEditing); editor.IsBusy = true; EvidenceInput(editor, "original");
        var rows = editor.DraftEvidence; var changes = new List<string>();
        PropertyChangedEventHandler changed = (_, args) => { if (args.PropertyName is nameof(editor.EvidenceLicense) or nameof(editor.EvidenceUrl) or nameof(editor.EvidenceDescription) or nameof(editor.EvidenceCriterion)) changes.Add(args.PropertyName); };
        editor.PropertyChanged += changed; var before = DateTimeOffset.UtcNow;
        try { editor.AddEvidenceCommand.Execute(null); }
        finally { editor.PropertyChanged -= changed; }
        var after = DateTimeOffset.UtcNow; var row = Assert.Single(rows);
        Assert.Same(rows, editor.DraftEvidence); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal("criterion original", row.Criterion);
        Assert.Equal("description original", row.Description); Assert.Equal("https://example.test/evidence?source=original", row.SourceUrl); Assert.Equal("license original", row.License);
        Assert.InRange(row.ObservedAtUtc, before, after); Assert.Equal(TimeSpan.Zero, row.ObservedAtUtc.Offset); Assert.Null(row.ExpiresAtUtc);
        Assert.Equal(new[] { nameof(editor.EvidenceLicense), nameof(editor.EvidenceUrl), nameof(editor.EvidenceDescription), nameof(editor.EvidenceCriterion) }, changes);
        Assert.Equal("", editor.EvidenceCriterion); Assert.Equal("", editor.EvidenceDescription); Assert.Equal("", editor.EvidenceUrl); Assert.Equal("", editor.EvidenceLicense);
        if (!market) AssertEvidenceRaw(editor);
        Assert.True(editor.IsBusy); Assert.False(review.IsOpen); Assert.Equal(1, gateway.AccountRequests);
    }

    [AvaloniaTheory] [InlineData("invalid")] [InlineData("http")] [InlineData("disposed")]
    public async Task EvidenceAddInvalidSourceOrDisposedEditorKeepsPendingDetails(string refusal)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = HavenEditor(session, review);
        EvidenceInput(editor, "pending");
        if (refusal == "invalid") editor.EvidenceUrl = "unfinished source";
        if (refusal == "http") editor.EvidenceUrl = "http://example.test/evidence";
        var url = editor.EvidenceUrl; if (refusal == "disposed") editor.Dispose();
        editor.AddEvidenceCommand.Execute(null);
        Assert.Empty(editor.DraftEvidence); Assert.Equal("criterion pending", editor.EvidenceCriterion); Assert.Equal("description pending", editor.EvidenceDescription);
        Assert.Equal(url, editor.EvidenceUrl); Assert.Equal("license pending", editor.EvidenceLicense); Assert.Empty(editor.HavenSubmissions); Assert.Equal(1, gateway.AccountRequests);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ActualEvidenceButtonAndTextBoxPreserveCollectionCallbackNewInputAndAba(bool aba)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = HavenEditor(session, review); FillHaven(editor); EvidenceInput(editor, "original");
        var (view, window, originalOwner) = OwnedDiscoveryFixture(editor);
        TextBox? description = null; var fired = false;
        NotifyCollectionChangedEventHandler added = (_, args) =>
        {
            if (fired || args.Action != NotifyCollectionChangedAction.Add) return; fired = true;
            description!.Text = "Later bound evidence description";
            Assert.Equal(description.Text, editor.EvidenceDescription);
            if (aba) { description.Text = "description original"; Assert.Equal(description.Text, editor.EvidenceDescription); }
        };
        Exception? first = null;
        try
        {
            /* The same-editor owned fixture has already shown its real shell. */ Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            description = view.GetVisualDescendants().OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "Evidence description");
            Assert.Equal("description original", description.Text);
            var rows = view.GetVisualDescendants().OfType<ItemsControl>().Single(control => ReferenceEquals(control.ItemsSource, editor.DraftEvidence));
            var button = view.FindControl<Button>("AddEvidenceAction")!;
            Assert.IsType<Innvt.Framework.Avalonia.Presentation.PresentationCommandSlot>(button.Command);
            Assert.True(button.IsEffectivelyEnabled); editor.DraftEvidence.CollectionChanged += added;
            new ButtonAutomationPeer(button).Invoke(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.True(fired); var row = Assert.Single(editor.DraftEvidence); Assert.Same(editor.DraftEvidence, rows.ItemsSource);
            Assert.Equal("description original", row.Description); Assert.Equal(aba ? "description original" : "Later bound evidence description", editor.EvidenceDescription);
            Assert.Equal(editor.EvidenceDescription, description.Text); Assert.Equal("criterion original", editor.EvidenceCriterion);
            Assert.Equal("https://example.test/evidence?source=original", editor.EvidenceUrl); Assert.Equal("license original", editor.EvidenceLicense);
            AssertEvidenceRaw(editor); Assert.Empty(editor.HavenSubmissions); Assert.False(review.IsOpen); Assert.Equal(1, gateway.AccountRequests);
        }
        catch (Exception error) { first = error; }
        finally
        {
            editor.DraftEvidence.CollectionChanged -= added;
            var cleanup = first is null ? new PresentationCleanup() : new PresentationCleanup(first); cleanup.Attempt(window.Close); cleanup.Attempt(originalOwner.Dispose); cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task EvidenceConsumptionChangingCannotOverwriteNewInputOrReturnToOriginalAba(bool finalCriterionAba)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = HavenEditor(session, review); EvidenceInput(editor, "original"); var fired = false;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || args.PropertyName != (finalCriterionAba ? nameof(editor.EvidenceCriterion) : nameof(editor.EvidenceLicense))) return; fired = true;
            if (finalCriterionAba) { editor.EvidenceCriterion = "Temporary criterion"; editor.EvidenceCriterion = "criterion original"; }
            else editor.EvidenceLicense = "Later licence";
        };
        editor.PropertyChanging += changing;
        try { editor.AddEvidenceCommand.Execute(null); }
        finally { editor.PropertyChanging -= changing; }
        Assert.True(fired); Assert.Single(editor.DraftEvidence); Assert.Equal("criterion original", editor.EvidenceCriterion);
        Assert.Equal(finalCriterionAba ? "" : "description original", editor.EvidenceDescription);
        Assert.Equal(finalCriterionAba ? "" : "https://example.test/evidence?source=original", editor.EvidenceUrl);
        Assert.Equal(finalCriterionAba ? "" : "Later licence", editor.EvidenceLicense); AssertEvidenceRaw(editor);
    }

    [AvaloniaTheory] [InlineData("actor-aba")] [InlineData("editor")] [InlineData("stop")]
    public async Task EvidenceConsumptionCannotClearAcrossActualActorEditorOrStopRetirement(string retirement)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = HavenEditor(session, review); EvidenceInput(editor, "original");
        var originalProfile = session.CurrentProfile; var fired = false;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(editor.EvidenceLicense)) return; fired = true;
            if (retirement == "actor-aba") { session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = originalProfile; }
            else if (retirement == "editor") editor.ClearPrivateContext();
            else editor.Dispose();
            if (retirement != "stop") EvidenceInput(editor, "later");
        };
        editor.PropertyChanging += changing;
        try { editor.AddEvidenceCommand.Execute(null); }
        finally { editor.PropertyChanging -= changing; }
        Assert.True(fired); Assert.Equal(retirement == "editor" ? 0 : 1, editor.DraftEvidence.Count);
        Assert.Equal(retirement == "stop" ? "criterion original" : "criterion later", editor.EvidenceCriterion);
        Assert.Equal(retirement == "stop" ? "description original" : "description later", editor.EvidenceDescription);
        Assert.Equal(retirement == "stop" ? "https://example.test/evidence?source=original" : "https://example.test/evidence?source=later", editor.EvidenceUrl);
        Assert.Equal(retirement == "stop" ? "license original" : "license later", editor.EvidenceLicense);
        if (retirement != "stop") AssertEvidenceRaw(editor);
        Assert.Empty(editor.HavenSubmissions); Assert.Equal(1, gateway.AccountRequests);
    }

    [AvaloniaTheory] [InlineData("collection")] [InlineData("changing")] [InlineData("changed")]
    public async Task EvidenceObserverFailureRetainsRawFirstActualPrefixAndPermitsOnlyExplicitLaterAdd(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = HavenEditor(session, review); EvidenceInput(editor, "original");
        var first = new IOException("Original evidence observer");
        NotifyCollectionChangedEventHandler added = (_, _) => { if (boundary == "collection") throw first; };
        PropertyChangingEventHandler changing = (_, args) => { if (boundary == "changing" && args.PropertyName == nameof(editor.EvidenceLicense)) throw first; };
        PropertyChangedEventHandler changed = (_, args) => { if (boundary == "changed" && args.PropertyName == nameof(editor.EvidenceLicense)) throw first; };
        editor.DraftEvidence.CollectionChanged += added; editor.PropertyChanging += changing; editor.PropertyChanged += changed;
        try { Assert.Same(first, Assert.Throws<IOException>(() => editor.AddEvidenceCommand.Execute(null))); }
        finally { editor.DraftEvidence.CollectionChanged -= added; editor.PropertyChanging -= changing; editor.PropertyChanged -= changed; }
        var original = Assert.Single(editor.DraftEvidence); Assert.Equal("license original", original.License);
        Assert.Equal(boundary == "changed" ? "" : "license original", editor.EvidenceLicense);
        Assert.Equal("criterion original", editor.EvidenceCriterion); Assert.Equal("description original", editor.EvidenceDescription);
        Assert.Equal("https://example.test/evidence?source=original", editor.EvidenceUrl); AssertEvidenceRaw(editor);
        editor.AddEvidenceCommand.Execute(null); Assert.Equal(2, editor.DraftEvidence.Count); Assert.Same(original, editor.DraftEvidence[0]);
        Assert.Equal("", editor.EvidenceUrl); AssertEvidenceRaw(editor); Assert.Empty(editor.HavenSubmissions); Assert.Equal(1, gateway.AccountRequests);
    }

    [AvaloniaFact] public async Task EvidenceAddDoesNotReplayLastAcceptedRecoveryInputWhenRawCaptureIsHeld()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = HavenEditor(session, review, 1);
        var accepted = HavenStamp(editor.HavenRecovery!); EvidenceInput(editor, "live"); var first = editor.FirstHavenCaptureFailure;
        Assert.NotNull(first); editor.AddEvidenceCommand.Execute(null);
        var row = Assert.Single(editor.DraftEvidence); Assert.Equal("description live", row.Description); Assert.Equal("license live", row.License);
        Assert.Same(first, editor.FirstHavenCaptureFailure); Assert.NotNull(editor.HavenCaptureFailure); Assert.Same(accepted, HavenStamp(editor.HavenRecovery!));
        Assert.Empty(HavenCurrentValues(editor, editor.HavenRecovery!).Evidence); Assert.Equal("", editor.EvidenceUrl);
        await editor.SaveDraftCommand.ExecuteAsync(null); Assert.Empty(editor.HavenSubmissions); Assert.Equal(1, gateway.AccountRequests);
    }

    private DiscoveryViewModel HavenEditor(CloudSessionViewModel session, ActionReviewViewModel review, long maximumVersion = long.MaxValue) =>
        new(session, review, new AppLocaleService(Path.Combine(_directory, "haven-place-memory-language.json")), false, null, maximumVersion);
    // Use only for intended successful saves; raw unknown catalogue/evidence helpers stay unchanged.
    private static void FillHavenForSave(DiscoveryViewModel haven, bool evidence = true)
    {
        FillHaven(haven); haven.ExperienceType = "nature-place";
        if (evidence) haven.DraftEvidence.Add(HavenEvidenceForSave());
    }
    private static PlaceEvidenceDto HavenEvidenceForSave() => new(Guid.NewGuid(), "animal-welfare", "Original evidence",
        "https://example.test/evidence", "CC-BY-4.0", DateTimeOffset.UtcNow, null);
    private static PlaceDto HavenReturnedForSave(CloudSessionViewModel session) => R1130HavenSavedDto(
        new PlaceInput("Original nature place", "Original place description", "IN", "Original region", null, null, true,
            "nature-place", "Original wildlife policy", "Original access", "Original guidance", "en", [HavenEvidenceForSave()])
            { NoZooOrCaptiveEntertainment = true }, session.CurrentProfile!.Id, Guid.NewGuid(), 1);
    private static PlaceDto HavenReply(DiscoveryViewModel.HavenPlaceSubmission work, Guid? createdId = null) =>
        R1130HavenSavedDto(work.ParsedRequest!, work.OriginalProfile!.Id, work.Values.EditingId ?? createdId ?? Guid.NewGuid(),
            work.Values.EditingId is null ? 1 : checked(work.ParsedRequest!.ExpectedRevision!.Value + 1));
    private static void FillHaven(DiscoveryViewModel haven)
    {
        haven.NewDraft(); haven.Name = " Original nature place "; haven.Description = "Original place description";
        haven.CountryCode = "in"; haven.Region = "Original region"; haven.ExperienceType = "unknown experience";
        haven.WildlifePolicy = "Original wildlife policy"; haven.NoZooOrCaptiveEntertainment = true;
        haven.Accessibility = "Original access"; haven.VisitorGuidance = "Original guidance";
    }
    private static bool HavenSaveRequest(HttpRequestMessage request) => request.Method != HttpMethod.Get
        && request.RequestUri!.AbsolutePath.StartsWith("/api/v1/app-services/places", StringComparison.Ordinal);
    private static PlaceDto HavenReturned(CloudSessionViewModel session) => new()
    { Id = Guid.NewGuid(), HostProfileId = session.CurrentProfile!.Id, Name = "Original nature place", Revision = 1, Status = "draft" };
    private static PlaceEvidenceDto HavenEvidence() => new(Guid.NewGuid(), "unknown criterion", "Original evidence", "https://example.test/evidence", "unknown license", DateTimeOffset.UtcNow, null);
    private static TaskCompletionSource<HttpResponseMessage> HavenResponse() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static HavenPlaceRawForm HavenRaw(string? text, IEnumerable<PlaceEvidenceDto>? evidence = null) =>
        new(text, text, text, text, "unknown experience", text, true, text, text, text, text, text, text,
            text, text, text, text, text, true, Guid.Empty, -2, new(double.NaN, double.PositiveInfinity, false),
            new(Guid.Empty, Guid.Empty, "gateway", -3, -4, -5, "unknown language"), evidence ?? []);

    // R1158: actual replacement; escaped aliases/original work remain. All rows UNRUN.
    [AvaloniaTheory]
    [InlineData(true, false)] [InlineData(true, true)] [InlineData(false, false)] [InlineData(false, true)]
    public async Task R1158DiscoveryUnsubmittedClearOrRestoreDropsOnlyTheOldClosedEditableRoot(bool market, bool restore)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var editor = market ? MarketEditor(session, review) : HavenEditor(session, review);
        if (market) FillMarket(editor); else FillHaven(editor);
        var draft = editor.CaptureDraft(); var name = editor.Name; var calls = 0;
        http.Route = (_, _) => { calls++; throw new InvalidOperationException("An editor replacement must not send"); };
        if (market)
        {
            var old = editor.MarketRecovery!; var snapshot = MarketStamp(old); var raw = MarketCurrentValues(editor, old);
            if (restore) editor.RestoreDraft(draft); else editor.ClearPrivateContext();
            Assert.NotSame(old, editor.MarketRecovery); Assert.False(old.TryGetOwnedInputStamp(out var gone)); Assert.Null(gone);
            Assert.Throws<InvalidOperationException>(() => old.Current); Assert.Throws<InvalidOperationException>(() => old.AcceptOwnedInput(MarketRawCopy(raw)));
            Assert.NotNull(snapshot); Assert.Equal(name, raw.Name); Assert.Equal(0, editor.MarketRetentionScope.ChargedCustodyFrames);
            Assert.Empty(editor.MarketSubmissions); Assert.Empty(editor.MarketEligibilityReads); Assert.Null(editor.MarketClosedSnapshotFailure);
            Assert.True(editor.MarketRecovery!.TryGetOwnedInputStamp(out _));
        }
        else
        {
            var old = editor.HavenRecovery!; var snapshot = HavenStamp(old); var raw = HavenCurrentValues(editor, old);
            if (restore) editor.RestoreDraft(draft); else editor.ClearPrivateContext();
            Assert.NotSame(old, editor.HavenRecovery); Assert.False(old.TryGetOwnedInputStamp(out var gone)); Assert.Null(gone);
            Assert.Throws<InvalidOperationException>(() => old.Current); Assert.Throws<InvalidOperationException>(() => old.AcceptOwnedInput(HavenRawCopy(raw)));
            Assert.NotNull(snapshot); Assert.Equal(name, raw.Name); Assert.Equal(0, editor.HavenRetentionScope.ChargedCustodyFrames);
            Assert.Empty(editor.HavenSubmissions); Assert.Null(editor.HavenClosedSnapshotFailure); Assert.True(editor.HavenRecovery!.TryGetOwnedInputStamp(out _));
        }
        Assert.Equal(restore ? name : "", editor.Name); Assert.Equal(0, calls); Assert.False(review.IsOpen);
    }
    [AvaloniaFact]
    public async Task R1158HavenOriginalLateMutationFailureStillBelongsToItsCapturedWorkAfterEditorReplacement()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review); FillHavenForSave(haven);
        var scope = haven.HavenRetentionScope; var response = HavenResponse(); var started = PresentationSignal(); var calls = 0;
        var original = new HttpRequestException("Original late Haven mutation failure");
        http.Route = (request, _) => { if (!HavenSaveRequest(request)) return null; calls++; started.TrySetResult(); return response.Task; };
        var command = haven.SaveDraftCommand.ExecuteAsync(null); var failures = new PresentationCleanup();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); var work = Assert.Single(haven.HavenSubmissions);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.SendTask is not null, command);
            var old = work.Recovery; var send = work.SendTask!;
            haven.ClearPrivateContext(); haven.NewDraft(); haven.Name = "Only the replacement editor";
            Assert.False(old.TryGetOwnedInputStamp(out var gone)); Assert.Null(gone); Assert.False(command.IsCompleted); Assert.False(send.IsCompleted);
            Assert.Same(command, work.ProducerTask); Assert.Same(command, work.Action.ActualFullTask); Assert.Equal(1, scope.ChargedCustodyFrames);
            response.TrySetException(original); await command;
            Assert.Same(original, await Assert.ThrowsAsync<HttpRequestException>(() => send)); Assert.Same(original, work.FirstFailure); Assert.Same(original, work.Action.FirstFailure);
            Assert.Same(send, work.SendTask); AssertHavenCapturedValues(haven, work); Assert.False(work.ReturnObserved);
            Assert.False(old.TryGetOwnedInputStamp(out _)); Assert.Null(work.BookkeepingFailure); Assert.Null(haven.HavenClosedSnapshotFailure);
            Assert.Null(work.SavedBaselineAcknowledgement); Assert.False(work.Action.IsExplicitlyRetired); Assert.Null(haven.Place);
            Assert.Equal("Only the replacement editor", haven.Name); Assert.Same(scope, haven.HavenRetentionScope); Assert.Equal(1, scope.ChargedCustodyFrames); Assert.Equal(1, calls);
        }
        catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        finally
        {
            response.TrySetException(original);
            try { await response.Task; }
            catch (Exception error) when (ReferenceEquals(error, original)) { }
            catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            try { await FinishHavenCapacityAsync(haven, [original], null); }
            catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        failures.ThrowIfFailed();
    }
    private static Innvt.Framework.Core.Recovery.FormRecoverySession<HavenPlaceRawForm>.OwnedInputStamp HavenStamp(
        Innvt.Framework.Core.Recovery.FormRecoverySession<HavenPlaceRawForm> recovery)
    { Assert.True(recovery.TryGetOwnedInputStamp(out var stamp)); return stamp!; }
    private static DiscoveryViewModel.HavenDraftValues HavenValueCopy(HavenPlaceRawForm r) => new(r.Name, r.Description,
        r.CountryCode, r.Region, r.ExperienceType, r.WildlifePolicy, r.NoZooOrCaptiveEntertainment, r.Accessibility,
        r.VisitorGuidance, r.EvidenceCriterion, r.EvidenceDescription, r.EvidenceUrl, r.EvidenceLicense,
        r.PriceText, r.Currency, r.Tags, r.Availability, r.Category, r.IsEditing, r.EditingId, r.Revision,
        new(r.Coordinates.Latitude, r.Coordinates.Longitude, r.Coordinates.SensitiveCoordinates),
        new(r.Context.AccountId, r.Context.ProfileId, r.Context.Gateway, r.Context.ContextVersion, r.Context.EditorGeneration,
            r.Context.ActorPublicationRevision, r.Context.ContentLanguage),
        Array.AsReadOnly(r.Evidence.Select(p => p is null ? null : new HavenPlaceEvidenceFacts(p.Id, p.Criterion, p.Description,
            p.SourceUrl, p.License, p.ObservedAtUtc, p.ExpiresAtUtc)).ToArray()));
    private static HavenPlaceRawForm HavenRawCopy(DiscoveryViewModel.HavenDraftValues r) => new(r.Name, r.Description,
        r.CountryCode, r.Region, r.ExperienceType, r.WildlifePolicy, r.NoZooOrCaptiveEntertainment, r.Accessibility,
        r.VisitorGuidance, r.EvidenceCriterion, r.EvidenceDescription, r.EvidenceUrl, r.EvidenceLicense,
        r.PriceText, r.Currency, r.Tags, r.Availability, r.Category, r.IsEditing, r.EditingId, r.Revision,
        new(r.Coordinates.Latitude, r.Coordinates.Longitude, r.Coordinates.SensitiveCoordinates),
        new(r.Context.AccountId, r.Context.ProfileId, r.Context.Gateway, r.Context.ContextVersion, r.Context.EditorGeneration,
            r.Context.ActorPublicationRevision, r.Context.ContentLanguage),
        r.Evidence.Select(p => p is null ? null! : new PlaceEvidenceDto(p.Id, p.Criterion!, p.Description!, p.SourceUrl!, p.License!, p.ObservedAtUtc, p.ExpiresAtUtc)));
    private static void ReadHavenCurrent(DiscoveryViewModel editor,
        Innvt.Framework.Core.Recovery.FormRecoverySession<HavenPlaceRawForm> recovery,
        Action<Innvt.Framework.Abstractions.Recovery.FormRecoverySnapshot<HavenPlaceRawForm>> assertion)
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
    private static DiscoveryViewModel.HavenDraftValues HavenCurrentValues(DiscoveryViewModel editor,
        Innvt.Framework.Core.Recovery.FormRecoverySession<HavenPlaceRawForm> recovery)
    {
        DiscoveryViewModel.HavenDraftValues? values = null;
        ReadHavenCurrent(editor, recovery, snapshot => values = HavenValueCopy(snapshot.ImmutablePayload.ImmutableRawInput));
        return values!;
    }
    private static void AssertHavenValues(DiscoveryViewModel.HavenDraftValues expected, DiscoveryViewModel.HavenDraftValues actual)
    {
        Assert.Equal(expected with { Coordinates = actual.Coordinates, Evidence = actual.Evidence }, actual);
        Assert.Equal(expected.Coordinates.SensitiveCoordinates, actual.Coordinates.SensitiveCoordinates);
        Assert.Equal(expected.Coordinates.Latitude.HasValue, actual.Coordinates.Latitude.HasValue);
        if (expected.Coordinates.Latitude is { } latitude) Assert.Equal(BitConverter.DoubleToInt64Bits(latitude), BitConverter.DoubleToInt64Bits(actual.Coordinates.Latitude!.Value));
        Assert.Equal(expected.Coordinates.Longitude.HasValue, actual.Coordinates.Longitude.HasValue);
        if (expected.Coordinates.Longitude is { } longitude) Assert.Equal(BitConverter.DoubleToInt64Bits(longitude), BitConverter.DoubleToInt64Bits(actual.Coordinates.Longitude!.Value));
        Assert.Equal(expected.Evidence.Count, actual.Evidence.Count);
        for (var i = 0; i < expected.Evidence.Count; i++)
        {
            var a = expected.Evidence[i]; var b = actual.Evidence[i];
            if (a is null) { Assert.Null(b); continue; }
            Assert.NotNull(b); Assert.Equal(a, b);
            Assert.Equal(a.ObservedAtUtc.Ticks, b.ObservedAtUtc.Ticks); Assert.Equal(a.ObservedAtUtc.Offset, b.ObservedAtUtc.Offset);
            Assert.Equal(a.ExpiresAtUtc?.Ticks, b.ExpiresAtUtc?.Ticks); Assert.Equal(a.ExpiresAtUtc?.Offset, b.ExpiresAtUtc?.Offset);
        }
    }
    private static void AssertHavenCapturedValues(DiscoveryViewModel editor, DiscoveryViewModel.HavenPlaceSubmission work)
    {
        var prefix = work.CapturePrefix; Assert.True(prefix.InputReadReturned); Assert.Null(prefix.InputReadBorrow); Assert.Null(prefix.InputReadFailure);
        var receiver = new object(); var recovery = work.Recovery;
        Assert.True(recovery.TryBorrowCapturedSnapshot(work.Action, editor, receiver, out var borrow));
        try
        {
            Assert.Equal(work.InputStamp.InputVersion, borrow!.Snapshot.InputVersion);
            var raw = borrow.Snapshot.ImmutablePayload.ImmutableRawInput;
            AssertHavenValues(work.Values, HavenValueCopy(raw));
            Assert.NotSame(raw.Context, work.Values.Context); Assert.NotSame(raw.Coordinates, work.Values.Coordinates);
            Assert.NotSame(raw.Evidence, work.Values.Evidence);
            for (var i = 0; i < raw.Evidence.Count; i++) if (raw.Evidence[i] is not null) Assert.NotSame(raw.Evidence[i], work.Values.Evidence[i]);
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

// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.ComponentModel;
using System.Net.Http.Json;
using System.Text;
using System.Runtime.ExceptionServices;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Maintained UNRUN definitions using the existing Haven/Gateway/generated-command fixture.
// No synthetic admission failure, allocation hook, runner or duplicate capacity model.
public sealed partial class CloudSessionTests
{
    [AvaloniaTheory]
    [InlineData("clear")] [InlineData("discard")] [InlineData("restore")]
    public async Task HavenSixteenOriginalSavesShareScopeAcrossFreshEditorsAndRefuseSeventeenth(string reset)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review);
        var original = new HttpRequestException("Original Haven save response remains unknown"); var calls = 0; Exception? first = null;
        http.Route = (request, _) => { if (!HavenSaveRequest(request)) return null; calls++; return Task.FromException<HttpResponseMessage>(original); };
        var scope = haven.HavenRetentionScope;
        try
        {
            for (var index = 0; index < 16; index++)
            {
                haven.DiscardDraftCommand.Execute(null); FillHaven(haven); haven.Name = "Original held place " + index;
                var evidence = HavenEvidence(); haven.DraftEvidence.Add(evidence); haven.EvidenceDescription = "Unfinished evidence " + index;
                var recovery = haven.HavenRecovery!; var command = haven.SaveDraftCommand.ExecuteAsync(null); await command;
                var work = haven.HavenSubmissions[index]; Assert.Same(recovery, work.Recovery); Assert.NotNull(work.CaptureAdmission);
                Assert.Same(command, work.CommandTask); Assert.Same(command, work.ProducerTask); Assert.Same(command, work.Action.ActualFullTask);
                AssertHavenCapturedValues(haven, work); Assert.Same(original, work.FirstFailure);
                Assert.Same(original, work.Action.FirstFailure); Assert.Same(original, await Assert.ThrowsAsync<HttpRequestException>(() => work.SendTask!));
                Assert.Equal(evidence.Id, Assert.Single(work.Values.Evidence)!.Id); Assert.True(work.Values.NoZooOrCaptiveEntertainment);
                Assert.True(work.Values.Coordinates.SensitiveCoordinates); Assert.Null(work.Values.Coordinates.Latitude); Assert.Null(work.Values.Coordinates.Longitude);
                Assert.Equal("Unfinished evidence " + index, work.Values.EvidenceDescription); Assert.False(work.ReturnObserved);
                Assert.Same(scope, haven.HavenRetentionScope); Assert.Equal(index + 1, scope.ChargedCustodyFrames);
                if (reset == "clear") haven.ClearPrivateContext();
                else if (reset == "discard") haven.DiscardDraftCommand.Execute(null);
                else haven.RestoreDraft(haven.CaptureDraft());
                Assert.NotSame(recovery, haven.HavenRecovery); Assert.Throws<InvalidOperationException>(() => recovery.AcceptOwnedInput(HavenRawCopy(work.Values)));
                Assert.Equal(index + 1, scope.ChargedCustodyFrames); Assert.False(work.Action.IsExplicitlyRetired);
            }
            haven.DiscardDraftCommand.Execute(null); FillHaven(haven); haven.Name = "Live seventeenth place";
            var live = haven.CaptureDraft().ToJsonString(); var current = haven.HavenRecovery; var busy = 0;
            PropertyChangedEventHandler changed = (_, args) => { if (args.PropertyName == nameof(haven.IsBusy)) busy++; };
            haven.PropertyChanged += changed;
            try { await haven.SaveDraftCommand.ExecuteAsync(null); }
            finally { haven.PropertyChanged -= changed; }
            Assert.Equal(16, calls); Assert.Equal(16, haven.HavenSubmissions.Count); Assert.Equal(0, busy);
            Assert.Same(current, haven.HavenRecovery); Assert.Equal(live, haven.CaptureDraft().ToJsonString());
            Assert.Equal(16, scope.ChargedCustodyFrames); Assert.Null(haven.HavenCaptureFailure); Assert.True(haven.HasDraft);
            Assert.Equal(AppText.Get("ui.form.custody.full"), haven.Status); Assert.False(review.IsOpen);
            Assert.Null(haven.MarketRecovery); Assert.Empty(haven.MarketSubmissions);
        }
        catch (Exception error) { first = error; }
        finally { await FinishHavenCapacityAsync(haven, [original], first); }
    }

    [AvaloniaFact]
    public async Task HavenSuccessiveCleanEditsUseInstalledCoordinateBaselineAndRetireOnlyOlderUnborrowedReturns()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review);
        var place = ResourcePlace(session.CurrentProfile!.Id); var calls = 0; Exception? first = null;
        haven.Place = place; haven.EditSelectedCommand.Execute(null); var evidence = Assert.Single(place.Evidence);
        http.Route = (request, _) => { if (!HavenSaveRequest(request)) return null; calls++;
            return R1130HavenSavedResponseAsync(request, session.CurrentProfile!.Id, value => value with { CurationReason = place.CurationReason, PublishedAtUtc = place.PublishedAtUtc }); };
        try
        {
            for (var index = 0; index < 32; index++)
            {
                haven.Name = "Saved edit " + index; var command = haven.SaveDraftCommand.ExecuteAsync(null); await command;
                var work = haven.HavenSubmissions.Last(); var returned = await work.SendTask!;
                Assert.Same(command, work.CommandTask); Assert.Same(command, work.ProducerTask); Assert.Same(command, work.Action.ActualFullTask);
                Assert.Same(returned, work.ReturnedValue); Assert.Same(returned, work.Action.ActualReturnedValue); Assert.Same(returned, haven.Place);
                Assert.Equal(place.Id, work.Values.EditingId); Assert.NotNull(work.ParsedRequest);
                Assert.Equal(place.Revision + index, work.ParsedRequest.ExpectedRevision);
                Assert.Equal(place.Latitude, work.ParsedRequest.Latitude); Assert.Equal(place.Longitude, work.ParsedRequest.Longitude);
                Assert.Equal(place.SensitiveCoordinates, work.ParsedRequest.SensitiveCoordinates); Assert.Equal(evidence, Assert.Single(work.ParsedRequest.Evidence));
                Assert.True(work.ParsedRequest.NoZooOrCaptiveEntertainment); Assert.Equal(place.WildlifePolicy, work.ParsedRequest.WildlifePolicy);
                Assert.True(work.ReturnObserved); Assert.Null(work.FirstFailure); Assert.False(haven.HasDraft);
                Assert.False(work.Action.IsExplicitlyRetired); Assert.Equal(Math.Min(index + 1, 2), haven.HavenRetentionScope.ChargedCustodyFrames);
            }
            var originalPlace = haven.Place; var originalRevision = haven.CaptureDraft()["revision"]!.GetValue<string>();
            haven.Name = "Only unsubmitted later text";
            Assert.Same(originalPlace, haven.Place); Assert.Equal(originalRevision, haven.CaptureDraft()["revision"]!.GetValue<string>());
            Assert.Equal("Only unsubmitted later text", haven.Name); Assert.True(haven.HasDraft); Assert.Equal(32, calls);
            Assert.Equal(2, haven.HavenRetentionScope.ChargedCustodyFrames); Assert.False(review.IsOpen);
            Assert.Equal("pending-review", haven.Place!.CurationStatus); Assert.Equal(place.CurationReason, haven.Place.CurationReason);
            Assert.All(haven.HavenSubmissions, work => Assert.False(work.Action.IsExplicitlyRetired));
        }
        catch (Exception error) { first = error; }
        finally { await FinishHavenCapacityAsync(haven, [], first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task HavenActualBusyObserverFailureKeepsItsFirstFullTaskAndChargeThroughClear(bool changed)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review); FillHaven(haven);
        var original = new InvalidOperationException("Original Haven Busy publication failure"); var calls = 0; Exception? first = null;
        PropertyChangingEventHandler changing = (_, args) => { if (!changed && args.PropertyName == nameof(haven.IsBusy) && !haven.IsBusy) throw original; };
        PropertyChangedEventHandler didChange = (_, args) => { if (changed && args.PropertyName == nameof(haven.IsBusy) && haven.IsBusy) throw original; };
        http.Route = (request, _) => { if (HavenSaveRequest(request)) calls++; return null; };
        try
        {
            haven.PropertyChanging += changing; haven.PropertyChanged += didChange;
            var command = haven.SaveDraftCommand.ExecuteAsync(null); Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() => command));
            haven.PropertyChanging -= changing; haven.PropertyChanged -= didChange;
            var work = Assert.Single(haven.HavenSubmissions); Assert.Same(command, work.CommandTask); Assert.Same(command, work.ProducerTask);
            Assert.Same(command, work.Action.ActualFullTask); Assert.Same(original, work.FirstFailure); Assert.Same(original, work.Action.FirstFailure);
            Assert.Null(work.SendTask); Assert.False(haven.IsBusy); Assert.Equal(0, calls); var old = work.Recovery;
            haven.ClearPrivateContext(); haven.NewDraft(); haven.Name = "A newer editable draft";
            Assert.NotSame(old, haven.HavenRecovery); Assert.Equal(" Original nature place ", work.Values.Name);
            Assert.Equal(1, haven.HavenRetentionScope.ChargedCustodyFrames); Assert.False(work.Action.IsExplicitlyRetired);
            Assert.Equal("A newer editable draft", haven.Name); Assert.True(haven.HasDraft);
        }
        catch (Exception error) { first = error; }
        finally
        {
            haven.PropertyChanging -= changing; haven.PropertyChanged -= didChange;
            await FinishHavenCapacityAsync(haven, [original], first);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task HavenIgnoringOriginalSendRemainsHeldAcrossClearActorAbaOrActualStop(bool stop)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review);
        var original = new HttpRequestException("Original ignoring Haven request"); Exception? first = null;
        await FillHavenCapacityPrefixAsync(haven, http, original, 15);
        haven.DiscardDraftCommand.Execute(null); FillHaven(haven); var response = HavenResponse(); var entered = PresentationSignal(); var calls = 0;
        http.Route = (request, _) => { if (!HavenSaveRequest(request)) return null; calls++; entered.TrySetResult(); return response.Task; };
        var command = haven.SaveDraftCommand.ExecuteAsync(null); Task? stopped = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = haven.HavenSubmissions[15];
            await WaitUntilAssignedAsync(() => work.SendTask is not null && work.ProducerTask is not null, command);
            Assert.False(command.IsCompleted); Assert.False(work.SendTask!.IsCompleted);
            if (stop) { stopped = haven.BeginStop(new PresentationCleanup()); Assert.False(stopped.IsCompleted); Assert.True(work.OriginalToken.IsCancellationRequested); }
            else
            {
                var account = session.Account; haven.ClearPrivateContext(); haven.NewDraft(); haven.Name = "New editor while original request waits";
                session.Account = account! with { DisplayName = "Intermediate account publication" }; session.Account = account;
            }
            await haven.SaveDraftCommand.ExecuteAsync(null); Assert.Equal(1, calls); Assert.Equal(16, haven.HavenSubmissions.Count);
            Assert.Equal(16, haven.HavenRetentionScope.ChargedCustodyFrames); Assert.Same(command, work.CommandTask);
            Assert.Same(command, work.ProducerTask); Assert.Same(command, work.Action.ActualFullTask); Assert.False(command.IsCompleted);
            response.TrySetException(original); await command; if (stopped is not null) await stopped;
            Assert.Same(original, work.FirstFailure); Assert.False(work.ReturnObserved); Assert.Null(haven.Place);
            Assert.False(work.Action.IsExplicitlyRetired); Assert.Equal(16, haven.HavenRetentionScope.ChargedCustodyFrames);
            if (!stop) Assert.Equal("New editor while original request waits", haven.Name);
        }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetException(original);
            await FinishHavenCapacityAsync(haven, [original], first);
        }
    }

    [AvaloniaTheory]
    [InlineData("none")] [InlineData("raw")] [InlineData("raw-aba")] [InlineData("status")] [InlineData("status-aba")]
    [InlineData("actor-aba")] [InlineData("clear")] [InlineData("restore")] [InlineData("evidence-aba")] [InlineData("selection-aba")]
    [InlineData("copy-refusal")]
    public async Task HavenFullCapacityNoticeCannotOverwriteNewerRawEvidenceActorOrStatus(string callback)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review);
        var original = new HttpRequestException("Original held Haven effect"); Exception? first = null;
        await FillHavenCapacityPrefixAsync(haven, http, original, 16); haven.DiscardDraftCommand.Execute(null); FillHaven(haven);
        haven.Name = "Original refusal input"; haven.Status = "Earlier visible status"; var fired = false; var retainedStatus = haven.Status;
        PlaceEvidenceDto? failedEvidence = null; object? failedCopySnapshot = null;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(haven.Status)) return; fired = true;
            if (callback == "raw" || callback == "raw-aba") { haven.Name = "Later raw input"; if (callback == "raw-aba") haven.Name = "Original refusal input"; }
            else if (callback == "status" || callback == "status-aba") { haven.Status = "Later owned status"; if (callback == "status-aba") haven.Status = "Earlier visible status"; }
            else if (callback == "actor-aba") { var profile = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = profile; }
            else if (callback == "clear") { haven.ClearPrivateContext(); haven.NewDraft(); haven.Name = "New private editor"; }
            else if (callback == "restore") { var draft = haven.CaptureDraft(); draft["Name"] = "Restored private editor"; haven.RestoreDraft(draft); }
            else if (callback == "evidence-aba") { var row = HavenEvidence(); haven.DraftEvidence.Add(row); haven.DraftEvidence.Remove(row); }
            else if (callback == "selection-aba") { var selected = haven.Place; haven.Place = HavenReturned(session); haven.Place = selected; }
            else if (callback == "copy-refusal")
            {
                Assert.Empty(haven.DraftEvidence); failedCopySnapshot = HavenStamp(haven.HavenRecovery!);
                failedEvidence = HavenEvidence() with { Description = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1) };
                haven.DraftEvidence.Add(failedEvidence); // Actual evidence copy fails; the previous immutable snapshot remains current.
            }
            retainedStatus = haven.Status;
        };
        try
        {
            haven.PropertyChanging += changing; await haven.SaveDraftCommand.ExecuteAsync(null); haven.PropertyChanging -= changing;
            Assert.True(fired); Assert.Equal(callback == "none" ? AppText.Get("ui.form.custody.full") : retainedStatus, haven.Status);
            Assert.Equal(16, haven.HavenSubmissions.Count); Assert.Equal(16, haven.HavenRetentionScope.ChargedCustodyFrames);
            Assert.False(haven.IsBusy); Assert.False(review.IsOpen);
            if (callback == "copy-refusal")
            {
                Assert.IsType<ArgumentException>(haven.HavenCaptureFailure); Assert.True(haven.HasDraft);
                Assert.Same(failedEvidence, Assert.Single(haven.DraftEvidence)); Assert.Same(failedCopySnapshot, HavenStamp(haven.HavenRecovery!));
                Assert.NotNull(failedCopySnapshot); // Exact stamp unchanged at C16; no unfunded current-reader assertion.
            }
            else Assert.Null(haven.HavenCaptureFailure);
            if (callback == "raw") Assert.Equal("Later raw input", haven.Name);
            if (callback == "raw-aba") Assert.Equal("Original refusal input", haven.Name);
            if (callback == "clear") Assert.Equal("New private editor", haven.Name);
            if (callback == "restore") Assert.Equal("Restored private editor", haven.Name);
        }
        catch (Exception error) { first = error; }
        finally { haven.PropertyChanging -= changing; await FinishHavenCapacityAsync(haven, [original], first); }
    }

    [AvaloniaFact]
    public async Task HavenRealCurrentCopyErrorStaysDirtyAndClearReopensEditingWithoutRefund()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review);
        var original = new HttpRequestException("Original held Haven effect"); Exception? first = null;
        await FillHavenCapacityPrefixAsync(haven, http, original, 16); haven.ClearPrivateContext(); Assert.False(haven.IsEditing);
        var text = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1); haven.Name = text; var accepted = HavenStamp(haven.HavenRecovery!);
        try
        {
            await haven.SaveDraftCommand.ExecuteAsync(null); var copyError = haven.HavenCaptureFailure;
            Assert.IsType<ArgumentException>(copyError); Assert.True(haven.HasDraft); Assert.Same(text, haven.Name);
            Assert.Same(accepted, HavenStamp(haven.HavenRecovery!)); haven.NewDraft(); Assert.False(haven.IsEditing); Assert.Same(copyError, haven.HavenCaptureFailure);
            haven.Place = ResourcePlace(session.CurrentProfile!.Id); haven.EditSelectedCommand.Execute(null); Assert.False(haven.IsEditing);
            haven.ClearPrivateContext(); Assert.False(haven.HasDraft); Assert.Null(haven.HavenCaptureFailure); Assert.NotNull(haven.FirstHavenCaptureFailure);
            haven.NewDraft(); Assert.True(haven.IsEditing); haven.Name = "Only current editable text"; await haven.SaveDraftCommand.ExecuteAsync(null);
            Assert.Equal("Only current editable text", haven.Name); Assert.Null(haven.HavenCaptureFailure); Assert.True(haven.HasDraft);
            Assert.Equal(AppText.Get("ui.form.custody.full"), haven.Status); Assert.Equal(16, haven.HavenSubmissions.Count);
            Assert.Equal(16, haven.HavenRetentionScope.ChargedCustodyFrames); Assert.False(review.IsOpen);
        }
        catch (Exception error) { first = error; }
        finally { await FinishHavenCapacityAsync(haven, [original], first); }
    }

    [AvaloniaFact]
    public async Task HavenClearThenFullRefusalOutsideEditingStillAllowsActualNewAndEditCommands()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review);
        var original = new HttpRequestException("Original held Haven effect"); Exception? first = null;
        await FillHavenCapacityPrefixAsync(haven, http, original, 16); haven.ClearPrivateContext();
        try
        {
            Assert.False(haven.IsEditing); Assert.False(haven.HasDraft); await haven.SaveDraftCommand.ExecuteAsync(null);
            Assert.Equal(AppText.Get("ui.form.custody.full"), haven.Status); Assert.False(haven.HasDraft); Assert.Null(haven.HavenCaptureFailure);
            haven.NewDraft(); Assert.True(haven.IsEditing); haven.DiscardDraftCommand.Execute(null);
            var place = ResourcePlace(session.CurrentProfile!.Id); haven.Place = place; await haven.SaveDraftCommand.ExecuteAsync(null);
            Assert.False(haven.HasDraft); haven.EditSelectedCommand.Execute(null); Assert.True(haven.IsEditing); Assert.False(haven.HasDraft);
            Assert.Equal(place.Name, haven.Name); Assert.Equal(place.Evidence, haven.DraftEvidence.ToArray());
            var stamp = HavenStamp(haven.HavenRecovery!); var draft = haven.CaptureDraft();
            Assert.Equal(place.Id.ToString(), draft["editorId"]!.GetValue<string>()); Assert.NotNull(stamp);
            Assert.Equal(place.Latitude, haven.Place!.Latitude); Assert.Equal(place.Longitude, haven.Place.Longitude);
            Assert.Equal(place.SensitiveCoordinates, haven.Place.SensitiveCoordinates); // No unfunded C17 snapshot read at full custody.
            Assert.Equal(16, haven.HavenSubmissions.Count); Assert.Equal(16, haven.HavenRetentionScope.ChargedCustodyFrames);
            Assert.False(review.IsOpen); Assert.Null(haven.MarketRecovery);
        }
        catch (Exception error) { first = error; }
        finally { await FinishHavenCapacityAsync(haven, [original], first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task HavenActualNullEvidenceFingerprintPrefixStaysChargedWithoutReturnedWorkOrSend(bool restore)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review); FillHaven(haven);
        haven.Name = "Original constructor-prefix input"; haven.EvidenceDescription = "Unfinished original evidence";
        haven.DraftEvidence.Add(null!); // Existing raw copying permits null facts; original Fingerprint dereferences this row.
        if (restore) { var draft = haven.CaptureDraft(); haven.ClearPrivateContext(); haven.RestoreDraft(draft); }
        var recovery = haven.HavenRecovery!; var original = new HttpRequestException("Later real original Send"); var calls = 0; Exception? first = null;
        http.Route = (request, _) => { if (!HavenSaveRequest(request)) return null; calls++; return Task.FromException<HttpResponseMessage>(original); };
        try
        {
            await haven.SaveDraftCommand.ExecuteAsync(null);
            var failure = Assert.IsType<NullReferenceException>(haven.HavenCaptureFailure);
            Assert.Same(failure, haven.FirstHavenCaptureFailure); Assert.Empty(haven.HavenSubmissions); Assert.Equal(0, calls);
            Assert.False(haven.IsBusy); Assert.False(review.IsOpen); Assert.Equal(1, haven.HavenRetentionScope.ChargedCustodyFrames);
            var originalSnapshot = HavenStamp(recovery); var raw = HavenCurrentValues(haven, recovery);
            Assert.Equal("Original constructor-prefix input", raw.Name); Assert.Equal("Unfinished original evidence", raw.EvidenceDescription);
            Assert.Null(Assert.Single(raw.Evidence)); haven.ClearPrivateContext();
            Assert.Same(failure, haven.FirstHavenCaptureFailure); Assert.Null(haven.HavenCaptureFailure); Assert.False(haven.HasDraft);
            Assert.NotSame(recovery, haven.HavenRecovery); Assert.Throws<InvalidOperationException>(() => recovery.AcceptOwnedInput(HavenRawCopy(raw)));
            Assert.NotNull(originalSnapshot); Assert.Equal("Original constructor-prefix input", raw.Name); Assert.Equal(1, haven.HavenRetentionScope.ChargedCustodyFrames);
            for (var index = 0; index < 15; index++)
            { haven.DiscardDraftCommand.Execute(null); FillHaven(haven); await haven.SaveDraftCommand.ExecuteAsync(null); }
            haven.DiscardDraftCommand.Execute(null); FillHaven(haven); haven.Name = "Only later editable text";
            await haven.SaveDraftCommand.ExecuteAsync(null);
            Assert.Equal(15, calls); Assert.Equal(15, haven.HavenSubmissions.Count); Assert.Equal(16, haven.HavenRetentionScope.ChargedCustodyFrames);
            Assert.Equal("Only later editable text", haven.Name); Assert.Same(failure, haven.FirstHavenCaptureFailure);
            Assert.Null(haven.HavenCaptureFailure); Assert.Equal(AppText.Get("ui.form.custody.full"), haven.Status);
        }
        catch (Exception error) { first = error; }
        finally { await FinishHavenCapacityAsync(haven, [original], first); }
    }

    private static async Task FillHavenCapacityPrefixAsync(DiscoveryViewModel haven, Gateway http, Exception original, int count)
    {
        http.Route = (request, _) => HavenSaveRequest(request) ? Task.FromException<HttpResponseMessage>(original) : null;
        for (var index = 0; index < count; index++)
        { haven.DiscardDraftCommand.Execute(null); FillHaven(haven); haven.Name = "Held original " + index; await haven.SaveDraftCommand.ExecuteAsync(null); }
        Assert.Equal(count, haven.HavenSubmissions.Count); Assert.Equal(count, haven.HavenRetentionScope.ChargedCustodyFrames);
    }

    private static async Task FinishHavenCapacityAsync(DiscoveryViewModel haven, IReadOnlyCollection<Exception> expected, Exception? first)
    {
        var failures = new PresentationCleanup(first); var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        bool Expected(Exception error) => ReferenceEquals(error, first) || expected.Any(known => ReferenceEquals(known, error))
            || error is AggregateException aggregate && aggregate.InnerExceptions.All(Expected);
        async Task Join(Task? original)
        {
            if (original is null || !joined.Add(original)) return;
            try { await original; }
            catch (Exception error) { if (!Expected(error)) failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        foreach (var work in haven.HavenSubmissions)
        { await Join(work.CommandTask); await Join(work.ProducerTask); await Join(work.SendTask); }
        await Join(haven.BeginStop(failures)); failures.ThrowIfFailed();
    }


    // R1130: actual clean baseline adoption and original-DTO borrows. All rows UNRUN.
    [AvaloniaTheory]
    [InlineData("id")] [InlineData("owner")] [InlineData("revision")] [InlineData("name")]
    [InlineData("coordinates")] [InlineData("privacy")] [InlineData("evidence")] [InlineData("evidence-id")]
    public async Task HavenRejectedDtoNeverMutatesSavedBaselineOrAcknowledgesUnknownCustody(string field)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review); R1130FillHaven(haven);
        var actor = session.CurrentProfile!.Id; http.Route = (request, _) => HavenSaveRequest(request) ? R1130HavenSavedResponseAsync(request, actor) : null;
        await haven.SaveDraftCommand.ExecuteAsync(null); var original = haven.Place; var before = haven.CaptureDraft(); haven.Name = " New unsubmitted place ";
        http.Route = (request, _) => HavenSaveRequest(request) ? R1130HavenSavedResponseAsync(request, actor, value => field switch
        {
            "id" => value with { Id = Guid.NewGuid() }, "owner" => value with { HostProfileId = Guid.NewGuid() },
            "revision" => value with { Revision = value.Revision + 1 }, "name" => value with { Name = "Wrong normalized place" },
            "coordinates" => value with { Latitude = 12.75 }, "privacy" => value with { SensitiveCoordinates = !value.SensitiveCoordinates },
            "evidence" => value with { Evidence = [value.Evidence[0] with { Description = "Wrong evidence" }] },
            _ => value with { Evidence = [value.Evidence[0] with { Id = Guid.Empty }] }
        }) : null;
        await haven.SaveDraftCommand.ExecuteAsync(null); var rejected = haven.HavenSubmissions.Last(); var after = haven.CaptureDraft();
        Assert.True(rejected.ReturnObserved); Assert.True(rejected.ResponseRejected); Assert.Null(rejected.SavedBaselineAcknowledgement);
        Assert.IsType<InvalidDataException>(rejected.FirstFailure); Assert.Same(original, haven.Place); Assert.Equal(" New unsubmitted place ", haven.Name);
        foreach (var key in new[] { "editorId", "revision", "saved", "snapshot" }) Assert.Equal(before[key]?.ToJsonString(), after[key]?.ToJsonString());
        Assert.DoesNotContain(AppText.Get("ui.draft.saved.to.the.server.publication.and.curation.are.separate"), haven.Status);
        http.Route = (request, _) => HavenSaveRequest(request) ? R1130HavenSavedResponseAsync(request, actor) : null;
        await haven.SaveDraftCommand.ExecuteAsync(null); await haven.SaveDraftCommand.ExecuteAsync(null);
        Assert.False(rejected.Action.IsExplicitlyRetired); Assert.NotNull(rejected.OriginalEditingPlace);
    }

    [AvaloniaTheory]
    [InlineData("dto")] [InlineData("array")] [InlineData("row")] [InlineData("draft-row")]
    public async Task HavenExactSelectedArrayEvidenceRowAndDraftAliasesKeepTheirOriginalReturnHeld(string alias)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review); R1130FillHaven(haven);
        var actor = session.CurrentProfile!.Id; http.Route = (request, _) => HavenSaveRequest(request) ? R1130HavenSavedResponseAsync(request, actor) : null;
        await haven.SaveDraftCommand.ExecuteAsync(null); var first = haven.HavenSubmissions.Last(); var returned = first.ReturnedValue!;
        PlaceDto? borrowed = alias switch { "dto" => returned, "array" => returned with { Id = Guid.NewGuid() },
            "row" => returned with { Id = Guid.NewGuid(), Evidence = [returned.Evidence[0]] }, _ => null };
        if (borrowed is not null) haven.Places.Add(borrowed); else haven.DraftEvidence.Add(returned.Evidence[0]);
        for (var index = 0; index < 4; index++) { haven.Name = "Later clean place " + index; await haven.SaveDraftCommand.ExecuteAsync(null); }
        Assert.False(first.Action.IsExplicitlyRetired);
        if (borrowed is not null) haven.Places.Remove(borrowed); else haven.DraftEvidence.Remove(returned.Evidence[0]);
        await haven.SaveDraftCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaFact]
    public async Task HavenCleanSuccessorReleasesOnlyEndedOriginalPlaceBorrowWhileFailedSiblingKeepsIt()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review); R1130FillHaven(haven);
        var actor = session.CurrentProfile!.Id; http.Route = (request, _) => HavenSaveRequest(request) ? R1130HavenSavedResponseAsync(request, actor) : null;
        await haven.SaveDraftCommand.ExecuteAsync(null); var first = haven.HavenSubmissions.Last(); await haven.SaveDraftCommand.ExecuteAsync(null); var clean = haven.HavenSubmissions.Last();
        Assert.Same(first.ReturnedValue, clean.OriginalEditingPlace); var coordinates = clean.Values.Coordinates;
        await haven.SaveDraftCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired); Assert.Null(clean.OriginalEditingPlace);
        Assert.Same(coordinates, clean.Values.Coordinates); Assert.Same(clean.ReturnedValue, clean.ExpectedEditingPlace);
        var installed = haven.HavenSubmissions.Last();
        http.Route = (request, _) => HavenSaveRequest(request) ? R1130HavenSavedResponseAsync(request, actor, value => value with { Name = "Rejected response" }) : null;
        await haven.SaveDraftCommand.ExecuteAsync(null); var failed = haven.HavenSubmissions.Last(); Assert.Same(installed.ReturnedValue, failed.OriginalEditingPlace);
        http.Route = (request, _) => HavenSaveRequest(request) ? R1130HavenSavedResponseAsync(request, actor) : null;
        await haven.SaveDraftCommand.ExecuteAsync(null); await haven.SaveDraftCommand.ExecuteAsync(null);
        Assert.False(installed.Action.IsExplicitlyRetired); Assert.False(failed.Action.IsExplicitlyRetired);
        Assert.Same(installed.ReturnedValue, failed.OriginalEditingPlace); Assert.Same(installed.ReturnedValue, failed.ExpectedEditingPlace);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task HavenWholeIncomingPlaceSetterKeepsBothOriginalCallbackValuesBorrowed(bool changed)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review); R1130FillHaven(haven);
        var actor = session.CurrentProfile!.Id; http.Route = (request, _) => HavenSaveRequest(request) ? R1130HavenSavedResponseAsync(request, actor) : null;
        await haven.SaveDraftCommand.ExecuteAsync(null); var first = haven.HavenSubmissions.Last(); await haven.SaveDraftCommand.ExecuteAsync(null); var second = haven.Place;
        var fired = false; Task? nested = null;
        void Borrowed()
        {
            if (fired) return; fired = true; if (changed) haven.Place = second;
            nested = haven.SaveDraftCommand.ExecuteAsync(null); Assert.False(first.Action.IsExplicitlyRetired);
            if (changed) haven.Place = first.ReturnedValue;
        }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed && e.PropertyName == nameof(haven.Place)) Borrowed(); };
        PropertyChangedEventHandler didChange = (_, e) => { if (changed && e.PropertyName == nameof(haven.Place)) Borrowed(); };
        haven.PropertyChanging += changing; haven.PropertyChanged += didChange;
        try { haven.Place = first.ReturnedValue; Assert.True(fired); }
        finally { haven.PropertyChanging -= changing; haven.PropertyChanged -= didChange; if (nested is not null) await nested; }
        Assert.False(first.Action.IsExplicitlyRetired); await haven.SaveDraftCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaTheory]
    [InlineData("pre-2000")] [InlineData("submicro")] [InlineData("expiry-max")] [InlineData("duplicate-semantic")]
    public async Task HavenHonestEvidenceNormalizationUsesSemanticMultiplicityAndPersistedUtcPrecision(string variant)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review); R1130FillHaven(haven);
        const long epoch = 630822816000000000L; var observed = variant == "pre-2000" ? new DateTimeOffset(epoch - 1, TimeSpan.Zero)
            : new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero).AddTicks(7);
        var row = new PlaceEvidenceDto(Guid.NewGuid(), "animal-welfare", " Cafe\u0301 evidence ", "https://EXAMPLE.test/evidence", " CC0-1.0 ", observed,
            variant == "expiry-max" ? DateTimeOffset.MaxValue : null);
        haven.DraftEvidence.Clear(); haven.DraftEvidence.Add(row);
        haven.DraftEvidence.Add(row with { Id = Guid.NewGuid(), Description = variant == "duplicate-semantic" ? row.Description : " Second evidence ",
            ObservedAtUtc = variant == "pre-2000" ? new DateTimeOffset(epoch - 11, TimeSpan.Zero) : row.ObservedAtUtc });
        var actor = session.CurrentProfile!.Id; http.Route = (request, _) => HavenSaveRequest(request) ? R1130HavenSavedResponseAsync(request, actor) : null;
        await haven.SaveDraftCommand.ExecuteAsync(null); var work = haven.HavenSubmissions.Last(); var returned = work.ReturnedValue!;
        Assert.Same(returned, work.SavedBaselineAcknowledgement); Assert.False(work.ResponseRejected); Assert.Null(work.FirstFailure);
        Assert.Equal(2, returned.Evidence.Length); Assert.Equal(2, returned.Evidence.Select(value => value.Id).Distinct().Count());
        Assert.DoesNotContain(returned.Evidence[0].Id, work.ParsedRequest!.Evidence.Select(value => value.Id));
        Assert.All(work.ParsedRequest.Evidence, value => Assert.Equal(TimeSpan.Zero, value.ObservedAtUtc.Offset));
        if (variant == "pre-2000") Assert.Equal(new[] { epoch - 10, epoch }, returned.Evidence.Select(value => value.ObservedAtUtc.UtcTicks).OrderBy(value => value));
        else Assert.All(returned.Evidence, value => Assert.Equal(0, value.ObservedAtUtc.UtcTicks % 10));
        if (variant == "expiry-max") Assert.All(returned.Evidence, value => Assert.Equal(DateTimeOffset.MaxValue, value.ExpiresAtUtc));
        Assert.Equal(row.Description, haven.DraftEvidence[0].Description); Assert.Equal(row.ObservedAtUtc, haven.DraftEvidence[0].ObservedAtUtc);
    }

    // Npgsql-shaped UTC fixture instants, not a claim that nonzero-offset writes are supported.
    private static DateTimeOffset R1130SavedEvidenceInstant(DateTimeOffset value)
    {
        var ticks = value.UtcTicks;
        if (ticks != DateTimeOffset.MinValue.UtcTicks && ticks != DateTimeOffset.MaxValue.UtcTicks)
        { const long epoch = 630822816000000000L; ticks = (ticks - epoch) / 10 * 10 + epoch; }
        return new(ticks, TimeSpan.Zero);
    }
    private static PlaceDto R1130HavenSavedDto(PlaceInput input, Guid owner, Guid id, long revision) => new()
        {
            Id = id,
            HostProfileId = owner, Revision = revision,
            Name = input.Name.Trim().Normalize(NormalizationForm.FormC), Description = input.Description.Trim().Normalize(NormalizationForm.FormC),
            CountryCode = input.CountryCode.ToUpperInvariant(), Region = input.Region.Trim().Normalize(NormalizationForm.FormC),
            Latitude = input.Latitude, Longitude = input.Longitude, SensitiveCoordinates = input.SensitiveCoordinates,
            ExperienceType = input.ExperienceType, WildlifePolicy = input.WildlifePolicy.Trim().Normalize(NormalizationForm.FormC),
            NoZooOrCaptiveEntertainment = input.NoZooOrCaptiveEntertainment,
            Accessibility = input.Accessibility.Trim().Normalize(NormalizationForm.FormC), VisitorGuidance = input.VisitorGuidance.Trim().Normalize(NormalizationForm.FormC),
            Language = LocaleRules.NormalizeLanguageTag(input.Language.Trim().Normalize(NormalizationForm.FormC)),
            Status = "draft", CurationStatus = "pending-review", CurationReason = "",
            Evidence = input.Evidence.Select(row => new PlaceEvidenceDto(Guid.NewGuid(), row.Criterion,
                row.Description.Trim().Normalize(NormalizationForm.FormC), new Uri(row.SourceUrl, UriKind.Absolute).AbsoluteUri,
                row.License.Trim().Normalize(NormalizationForm.FormC), R1130SavedEvidenceInstant(row.ObservedAtUtc),
                row.ExpiresAtUtc is { } expiry ? R1130SavedEvidenceInstant(expiry) : null)).OrderBy(row => row.Id).ToArray()
        };

    private static async Task<HttpResponseMessage> R1130HavenSavedResponseAsync(HttpRequestMessage request, Guid owner,
        Func<PlaceDto, PlaceDto>? change = null, Guid? createdId = null)
    {
        var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.PlaceInput,
            TestContext.Current.CancellationToken))!;
        var update = request.Method == HttpMethod.Put;
        var reply = R1130HavenSavedDto(input, owner,
            update ? Guid.Parse(request.RequestUri!.Segments.Last()) : createdId ?? Guid.NewGuid(),
            update ? checked(input.ExpectedRevision!.Value + 1) : 1);
        if (change is not null) reply = change(reply); // No repair/fallback for intentionally malformed wire data.
        return PresentationJson(reply, PlatformJsonContext.Default.PlaceDto);
    }

    private static void R1130FillHaven(DiscoveryViewModel haven)
    {
        haven.NewDraft(); haven.Name = " Clean place "; haven.Description = " Complete description ";
        haven.CountryCode = "in"; haven.Region = " Region "; haven.ExperienceType = "nature-experience";
        haven.WildlifePolicy = " Wildlife policy "; haven.NoZooOrCaptiveEntertainment = true;
        haven.Accessibility = " Access "; haven.VisitorGuidance = " Guidance ";
        haven.DraftEvidence.Add(new(Guid.NewGuid(), "animal-welfare", " Evidence ", "https://example.test/evidence", " CC0-1.0 ",
            new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero), null));
    }

}

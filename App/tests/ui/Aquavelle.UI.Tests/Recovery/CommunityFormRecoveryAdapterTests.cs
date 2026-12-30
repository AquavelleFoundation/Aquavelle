// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Tests.Features.Connected;

// Actual original Grove commands and session/HTTP harness. All cases UNRUN.
// Memory submissions/preparations are not consent, approval, persistence or native retirement.
public sealed partial class CloudSessionTests
{
    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("  ")] [InlineData("\ud800")]
    public void GroveRawPreservesUnfinishedNullableStringsAndPlainDestinationFacts(string? value)
    {
        var raw = GroveRaw(value);
        Assert.Equal(value, raw.GroupName); Assert.Equal(value, raw.ChannelDescription); Assert.Equal(value, raw.PostBody);
        Assert.Equal(value, raw.MessageBody); Assert.Equal("unknown", raw.Visibility); Assert.Equal(-2, raw.DraftRevision);
        Assert.Equal(Guid.Empty, raw.ReplyToId); Assert.Equal(-3, raw.Context.ContextVersion);
        Assert.Equal(-4, raw.Context.EditorGeneration); Assert.Equal("unparsed language", raw.Context.ContentLanguage);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void GroveRawBoundsRefuseRatherThanTruncateOriginalScalarOrAggregateInput(bool aggregate)
    {
        var text = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + (aggregate ? 0 : 1));
        Assert.Throws<ArgumentException>(() => GroveRaw(text));
        Assert.Equal(RawFormSnapshotLimits.MaximumFieldCodeUnits + (aggregate ? 0 : 1), text.Length);
    }
    [Fact]
    public void GroveMemoryBoundAcceptsExactAggregateWithoutParsingOrSharingContext()
    {
        var field = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits);
        var context = new CommunityRawContext(Guid.Empty, null, null, -3, -4, -5, null);
        var raw = new CommunityRawForm(null, null, null, null, null, field, field, null,
            false, null, null, null, null, null, null, null, null, context);
        Assert.Same(field, raw.PostBody); Assert.Same(field, raw.MessageBody);
        Assert.Equal(2 * RawFormSnapshotLimits.MaximumFieldCodeUnits, raw.PostBody!.Length + raw.MessageBody!.Length);
        Assert.NotSame(context, raw.Context); Assert.Equal(context, raw.Context); Assert.Null(raw.Visibility);
        Assert.Throws<ArgumentException>(() => new CommunityRawForm("x", null, null, null, null, field, field, null,
            false, null, null, null, null, null, null, null, null, context));
    }
    [AvaloniaFact]
    public async Task GroveRawRefusalRetainsLiveTextWithoutBusyServiceOrLastGoodSubmissionReplay()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        var original = CommunityInputStamp(grove.CommunityRecovery!); var text = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1);
        grove.GroupName = text; var sends = 0; var busy = 0;
        http.Route = (_, _) => { sends++; throw new InvalidOperationException("must not send"); };
        grove.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(grove.IsBusy)) busy++; };
        await grove.CreateGroupCommand.ExecuteAsync(null);
        Assert.Same(text, grove.GroupName); Assert.Same(original, CommunityInputStamp(grove.CommunityRecovery!));
        Assert.IsType<ArgumentException>(grove.CommunityCaptureFailure); Assert.True(grove.HasDraft);
        Assert.Empty(grove.CommunitySubmissions); Assert.Equal(0, busy); Assert.Equal(0, sends);
        grove.ClearPrivateContext(); Assert.Equal("", grove.GroupName); Assert.False(grove.HasDraft);
        Assert.NotNull(grove.FirstCommunityCaptureFailure);
    }
    [AvaloniaFact]
    public async Task GroveGroupFreezesRawAndParsedInputBeforeBusyAndKeepsNewerNames()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        grove.GroupName = " original group "; grove.GroupDescription = "original description"; grove.Visibility = "private";
        grove.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(grove.IsBusy) && grove.IsBusy)
            { grove.GroupName = "newer group"; grove.GroupDescription = "newer description"; grove.Visibility = "public"; }
        };
        GroupInput? input = null;
        http.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.GroupInput)!;
            return PresentationJson(GroveGroup(session, input.Name, input.Description), PlatformJsonContext.Default.GroupDto);
        }
        var full = grove.CreateGroupCommand.ExecuteAsync(null); await full;
        var work = Assert.Single(grove.CommunitySubmissions);
        Assert.Equal(" original group ", input!.Name); Assert.Equal("private", input.Visibility);
        Assert.Equal("original description", input.Description); Assert.Equal(" original group ", work.Values.GroupName);
        Assert.Equal(input, Assert.IsType<GroupInput>(work.ParsedRequest)); Assert.Same(full, work.ProducerTask); Assert.Same(full, work.Action.ActualFullTask);
        Assert.NotNull(work.OriginalRequestTask); Assert.True(work.OriginalRequestTask.IsCompletedSuccessfully);
        Assert.NotSame(full, work.OriginalRequestTask); Assert.NotSame(work.SendTask, work.OriginalRequestTask);
        Assert.Same(await (Task<GroupDto>)work.SendTask!, work.ReturnedValue);
        Assert.True(work.ReturnObserved); Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue);
        Assert.Equal("newer group", grove.GroupName); Assert.Equal("newer description", grove.GroupDescription); Assert.True(grove.HasDraft);
        Assert.False(grove.CommunityRecovery!.HasCurrentCheckpoint);
    }
    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task GroveGroupReturnClearsOnlyUnchangedInputAndNeverReturningEdits(int edit)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        grove.GroupName = "original"; grove.GroupDescription = "description";
        var entered = PresentationSignal(); var response = GroveResponse();
        http.Route = (_, _) => { entered.TrySetResult(); return response.Task; };
        var full = grove.CreateGroupCommand.ExecuteAsync(null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        if (edit != 0) { grove.GroupName = "later"; if (edit == 2) grove.GroupName = "original"; }
        response.TrySetResult(PresentationJson(GroveGroup(session), PlatformJsonContext.Default.GroupDto)); await full;
        Assert.True(Assert.Single(grove.CommunitySubmissions).ReturnObserved);
        Assert.Equal(edit == 0 ? "" : edit == 1 ? "later" : "original", grove.GroupName);
        Assert.Equal(edit == 0 ? "" : "description", grove.GroupDescription);
    }
    [AvaloniaFact]
    public async Task GroveOriginalClearObserverCannotOverwriteReentrantNewGroupFields()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        grove.GroupName = "original"; grove.GroupDescription = "description"; var changed = false;
        grove.PropertyChanging += (_, args) =>
        {
            if (changed || args.PropertyName != nameof(grove.GroupName) || grove.CommunitySubmissions.LastOrDefault()?.ReturnObserved != true) return;
            changed = true; grove.GroupName = "later"; grove.GroupDescription = "later description";
        };
        http.Route = (_, _) => Task.FromResult(PresentationJson(GroveGroup(session), PlatformJsonContext.Default.GroupDto));
        await grove.CreateGroupCommand.ExecuteAsync(null);
        Assert.True(changed); Assert.Equal("later", grove.GroupName); Assert.Equal("later description", grove.GroupDescription);
        Assert.True(Assert.Single(grove.CommunitySubmissions).ReturnObserved);
    }
    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task GroveChannelPreservesLaterOrReturningTextAndKeepsOriginalFreshRevisionPolicy(int edit)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        var group = GroveGroup(session); grove.Group = group; grove.ChannelName = "original channel"; grove.ChannelDescription = "description";
        var channel = new ChannelDto(Guid.NewGuid(), group.Id, "original channel", "description", 1);
        var entered = PresentationSignal(); var response = GroveResponse(); var gets = 0; ChannelInput? input = null;
        http.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get)
            { gets++; return PresentationJson(group with { Revision = group.Revision + 1, Channels = [channel] }, PlatformJsonContext.Default.GroupDto); }
            input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.ChannelInput)!;
            entered.TrySetResult(); return await response.Task;
        }
        var full = grove.CreateChannelCommand.ExecuteAsync(null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        if (edit != 0) { grove.ChannelName = "later"; if (edit == 2) grove.ChannelName = "original channel"; }
        response.TrySetResult(PresentationJson(channel, PlatformJsonContext.Default.ChannelDto)); await full;
        var work = Assert.Single(grove.CommunitySubmissions); Assert.Equal("original channel", input!.Name);
        Assert.True(work.ReturnObserved); Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue);
        Assert.Equal(edit == 0 ? "" : edit == 1 ? "later" : "original channel", grove.ChannelName);
        Assert.Equal(edit == 0 ? "" : "description", grove.ChannelDescription);
        Assert.Equal(1, gets); Assert.True(work.FollowupTask!.IsCompleted); Assert.Same(work.FollowupReturn, grove.Group);
        Assert.Equal(group.Revision + 1, grove.Group!.Revision); Assert.Equal(channel.Id, grove.Channel!.Id);
    }
    [AvaloniaFact]
    public async Task GroveChannelCommittedReturnRetainsFirstIfRequiredFreshGroupReadFails()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        var group = GroveGroup(session); grove.Group = group; grove.ChannelName = "channel";
        var channel = new ChannelDto(Guid.NewGuid(), group.Id, "channel", "", 1); var original = new HttpRequestException("fresh group failed");
        http.Route = (request, _) => request.Method == HttpMethod.Get ? throw original : Task.FromResult(PresentationJson(channel, PlatformJsonContext.Default.ChannelDto));
        await grove.CreateChannelCommand.ExecuteAsync(null); var work = Assert.Single(grove.CommunitySubmissions);
        Assert.True(work.ReturnObserved); Assert.Same(original, work.FirstFailure); Assert.Same(original, work.Action.FirstFailure);
        Assert.True(work.FollowupTask!.IsFaulted); Assert.Same(work.FollowupTask, work.FirstFailureReceiver);
        Assert.Same(work.FollowupTask, work.Action.FirstFailureReceiver); Assert.Null(grove.Channel); Assert.Empty(grove.Channels);
        Assert.Equal(AppText.Get("ui.channel.created") + " " + AppText.Get("ui.save.or.discard.the.current.connected.draft.first"), grove.Status);
    }
    [AvaloniaFact]
    public async Task GrovePostCommittedIdAndBaselineStayWithOriginalDestinationWhileLaterBodyRemainsLive()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session);
        grove.PostBody = "submitted"; var entered = PresentationSignal(); var response = GroveResponse(); var calls = 0; PostInput? first = null; PostRevisionInput? second = null;
        var returned = GrovePost(grove, session, "submitted");
        http.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            calls++;
            if (calls == 1)
            { first = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.PostInput); entered.TrySetResult(); return await response.Task; }
            Assert.Equal(HttpMethod.Put, request.Method); Assert.EndsWith(returned.Id.ToString("D"), request.RequestUri!.AbsolutePath);
            second = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.PostRevisionInput);
            return PresentationJson(returned with { Body = second!.Body, Revision = returned.Revision + 1 }, PlatformJsonContext.Default.PostDto);
        }
        var full = grove.SavePostDraftCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        grove.PostBody = "later body"; response.TrySetResult(PresentationJson(returned, PlatformJsonContext.Default.PostDto)); await full;
        var work = Assert.Single(grove.CommunitySubmissions); Assert.True(work.BaselineAdopted); Assert.Equal("submitted", first!.Body);
        Assert.Equal("later body", grove.PostBody); Assert.Equal(returned.Id.ToString(), grove.CaptureDraft()["draft"]!["id"]!.GetValue<string>());
        Assert.Same(full, work.ProducerTask); Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue);
        await grove.SavePostDraftCommand.ExecuteAsync(null);
        Assert.Equal(2, calls); Assert.Equal("later body", second!.Body); Assert.Equal(returned.Revision, second.ExpectedRevision);
        var next = grove.CommunitySubmissions[1]; Assert.NotSame(work, next); Assert.NotSame(work.Action, next.Action);
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task GrovePendingPostRestoreFencesSameAndNewIdEditorsWithoutLosingOriginalReturn(bool sameId)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session);
        var original = GrovePost(grove, session, "previous"); var initial = grove.CaptureDraft();
        initial["draft"] = JsonSerializer.SerializeToNode(original, PlatformJsonContext.Default.PostDto); grove.RestoreDraft(initial);
        grove.PostBody = "submitted"; var json = grove.CaptureDraft(); var group = grove.Group!; var channel = grove.Channel!;
        var replacement = original with { Id = sameId ? original.Id : Guid.NewGuid(), Body = "restored", Revision = 8 };
        json["PostBody"] = "restored"; json["draft"] = JsonSerializer.SerializeToNode(replacement, PlatformJsonContext.Default.PostDto);
        var entered = PresentationSignal(); var response = GroveResponse(); var returned = original with { Body = "submitted", Revision = original.Revision + 1 };
        http.Route = (_, _) => { entered.TrySetResult(); return response.Task; };
        using var originalReply = PresentationJson(returned, PlatformJsonContext.Default.PostDto); Exception? first = null;
        var full = grove.SavePostDraftCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(grove.CommunitySubmissions); var originalSnapshot = CommunityInputStamp(work.Recovery);
            var originalValues = CommunityCapturedValues(work);
            Assert.Equal(work.InputStamp.InputVersion, originalSnapshot.InputVersion);
            grove.RestoreDraft(json);
            Assert.False(work.Recovery.TryGetOwnedInputStamp(out _)); Assert.False(work.Recovery.HasCurrentCheckpoint);
            AssertCommunityValues(work.Values, originalValues);
            response.TrySetResult(originalReply); await full;
            Assert.True(work.ReturnObserved); Assert.False(work.BaselineAdopted);
            Assert.Equal("restored", grove.PostBody); Assert.Equal(replacement.Id.ToString(), grove.CaptureDraft()["draft"]!["id"]!.GetValue<string>());
            Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue); Assert.NotSame(work.Recovery, grove.CommunityRecovery);
            Assert.Same(full, work.ProducerTask); Assert.Same(full, work.Action.ActualFullTask);
            AssertCommunityCapturedValues(work); Assert.Equal("submitted", work.Values.PostBody);
            Assert.False(work.Recovery.TryGetOwnedInputStamp(out _)); Assert.Null(grove.CommunityClosedSnapshotFailure);
        }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetResult(originalReply);
            await FinishCommunityCapacityAsync(grove, [], first);
        }
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task GroveDestinationReturningToOriginalReferenceCannotEnterOrPublishOriginalPost(bool afterSend)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session);
        var group = grove.Group!; var channel = grove.Channel!; grove.PostBody = "original"; var sends = 0;
        void ReplaceDestination() { grove.Group = group with { Id = Guid.NewGuid(), Channels = [] }; grove.Group = group; grove.Channel = channel; }
        grove.PropertyChanged += (_, args) => { if (!afterSend && args.PropertyName == nameof(grove.IsBusy) && grove.IsBusy) ReplaceDestination(); };
        http.Route = (_, _) => { sends++; if (afterSend) ReplaceDestination(); return Task.FromResult(PresentationJson(GrovePost(grove, session, "original"), PlatformJsonContext.Default.PostDto)); };
        await grove.SavePostDraftCommand.ExecuteAsync(null); var work = Assert.Single(grove.CommunitySubmissions);
        Assert.Equal(afterSend ? 1 : 0, sends); Assert.Equal(afterSend, work.ReturnObserved); Assert.False(work.BaselineAdopted);
        Assert.Equal("original", grove.PostBody); Assert.Null(grove.CaptureDraft()["draft"]);
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task GroveBusyActorAbaRefusesOriginalSendAndLateActorAbaRetainsOnlyHistory(bool afterSend)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        var profile = session.CurrentProfile!; grove.GroupName = "original"; var returned = GroveGroup(session); var sends = 0;
        void ReplaceActor() { session.CurrentProfile = profile with { Revision = profile.Revision + 1 }; session.CurrentProfile = profile; }
        grove.PropertyChanged += (_, args) => { if (!afterSend && args.PropertyName == nameof(grove.IsBusy) && grove.IsBusy) ReplaceActor(); };
        http.Route = (_, _) => { sends++; if (afterSend) ReplaceActor(); return Task.FromResult(PresentationJson(returned, PlatformJsonContext.Default.GroupDto)); };
        await grove.CreateGroupCommand.ExecuteAsync(null); var work = Assert.Single(grove.CommunitySubmissions);
        Assert.Equal(afterSend ? 1 : 0, sends); Assert.Equal(afterSend, work.ReturnObserved);
        Assert.Equal("original", grove.GroupName); Assert.Null(grove.Group); Assert.Same(profile, session.CurrentProfile);
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task GroveOpeningChangingOrChangedFailureKeepsOriginalFullTaskAndAllowsExplicitLaterSave(bool changed)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); grove.GroupName = "keep";
        var original = new InvalidOperationException("busy publication"); var sends = 0;
        PropertyChangingEventHandler changing = (_, args) => { if (!changed && args.PropertyName == nameof(grove.IsBusy) && !grove.IsBusy) throw original; };
        PropertyChangedEventHandler didChange = (_, args) => { if (changed && args.PropertyName == nameof(grove.IsBusy) && grove.IsBusy) throw original; };
        grove.PropertyChanging += changing; grove.PropertyChanged += didChange;
        http.Route = (_, _) => { sends++; return Task.FromResult(PresentationJson(GroveGroup(session), PlatformJsonContext.Default.GroupDto)); };
        var full = grove.CreateGroupCommand.ExecuteAsync(null); Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() => full));
        grove.PropertyChanging -= changing; grove.PropertyChanged -= didChange;
        var work = Assert.Single(grove.CommunitySubmissions); Assert.Same(full, work.ProducerTask); Assert.Same(full, work.Action.ActualFullTask);
        Assert.Same(original, work.FirstFailure); Assert.Same(grove, work.FirstFailureReceiver); Assert.Same(original, work.Action.FirstFailure);
        Assert.True(full.IsFaulted); Assert.Null(work.SendTask); Assert.Equal(0, sends); Assert.False(grove.IsBusy);
        await grove.CreateGroupCommand.ExecuteAsync(null); Assert.Equal(1, sends); Assert.Equal(2, grove.CommunitySubmissions.Count);
    }
    [AvaloniaFact]
    public async Task GroveOpeningAndResetPublicationFailuresStayOrderedWithoutServiceEntryOrReplay()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); grove.GroupName = "keep";
        var first = new InvalidOperationException("opening"); var reset = new InvalidOperationException("reset"); var sends = 0;
        PropertyChangedEventHandler listener = (_, args) => { if (args.PropertyName == nameof(grove.IsBusy)) throw grove.IsBusy ? first : reset; };
        grove.PropertyChanged += listener;
        http.Route = (_, _) => { sends++; return Task.FromResult(PresentationJson(GroveGroup(session), PlatformJsonContext.Default.GroupDto)); };
        var full = grove.CreateGroupCommand.ExecuteAsync(null);
        var aggregate = await Assert.ThrowsAsync<AggregateException>(() => full);
        grove.PropertyChanged -= listener;
        var work = Assert.Single(grove.CommunitySubmissions); Assert.Same(first, aggregate.InnerExceptions[0]); Assert.Same(reset, aggregate.InnerExceptions[1]);
        Assert.Same(first, work.FirstFailure); Assert.Same(grove, work.FirstFailureReceiver); Assert.Same(first, work.Action.FirstFailure);
        Assert.Equal(2, work.Action.Failures.Count); Assert.Same(first, work.Action.Failures[0].Error); Assert.Same(reset, work.Action.Failures[1].Error);
        Assert.Same(full, work.ProducerTask); Assert.True(full.IsFaulted); Assert.Null(work.SendTask); Assert.Equal(0, sends);
        Assert.False(grove.IsBusy); Assert.Equal("keep", grove.GroupName);
        await grove.CreateGroupCommand.ExecuteAsync(null); Assert.Equal(1, sends); Assert.Equal(2, grove.CommunitySubmissions.Count);
    }
    [AvaloniaFact]
    public async Task GroveSendFirstAndKnownReturnRemainDirectDespiteCommonBookkeepingOrDiagnosticFailure()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); grove.GroupName = "keep";
        var original = new HttpRequestException("original send"); var diagnostic = new InvalidOperationException("diagnostic");
        grove.OperationDiagnostic = _ => throw diagnostic; http.Route = (_, _) => throw original;
        await grove.CreateGroupCommand.ExecuteAsync(null); var first = Assert.Single(grove.CommunitySubmissions);
        Assert.Same(original, first.FirstFailure); Assert.Same(original, first.Action.FirstFailure); Assert.Same(first.SendTask, first.FirstFailureReceiver);
        Assert.Same(diagnostic, first.DiagnosticFailure); Assert.True(first.SendTask!.IsFaulted); Assert.False(first.ReturnObserved);
        http.Route = (_, _) =>
        {
            var work = grove.CommunitySubmissions.Last(); work.Recovery.ObserveActionReturn(work.Action, new object());
            return Task.FromResult(PresentationJson(GroveGroup(session), PlatformJsonContext.Default.GroupDto));
        };
        await grove.CreateGroupCommand.ExecuteAsync(null); var second = grove.CommunitySubmissions[1];
        Assert.True(second.ReturnObserved); Assert.NotNull(second.BookkeepingFailure); Assert.Same(second.ReturnedValue, second.Action.FirstConflictingReturnedValue);
        var sends = grove.CommunitySubmissions.Count; await grove.CreateGroupCommand.ExecuteAsync(null); Assert.Equal(sends, grove.CommunitySubmissions.Count);
        grove.ClearPrivateContext(); Assert.False(grove.HasDraft); grove.GroupName = "new context";
        http.Route = (_, _) => Task.FromResult(PresentationJson(GroveGroup(session), PlatformJsonContext.Default.GroupDto));
        await grove.CreateGroupCommand.ExecuteAsync(null); Assert.Equal(sends + 1, grove.CommunitySubmissions.Count);
        Assert.NotSame(second.Recovery, grove.CommunityRecovery); Assert.True(grove.CommunitySubmissions.Last().ReturnObserved);
    }
    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task GrovePostReturnedSaveCannotBecomeUnsuccessfulDueToLaterStatusFailure(int kind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session); grove.PostBody = "original";
        Exception original = kind == 0 ? new InvalidOperationException("presentation") : kind == 1 ? new ArgumentException("presentation") : new OperationCanceledException("presentation");
        var thrown = false; grove.PropertyChanging += (_, args) =>
        { if (args.PropertyName == nameof(grove.Status) && !thrown && grove.CommunitySubmissions.LastOrDefault()?.ReturnObserved == true) { thrown = true; throw original; } };
        http.Route = (_, _) => Task.FromResult(PresentationJson(GrovePost(grove, session, "original"), PlatformJsonContext.Default.PostDto));
        await grove.SavePostDraftCommand.ExecuteAsync(null); var work = Assert.Single(grove.CommunitySubmissions);
        Assert.True(work.ReturnObserved); Assert.True(work.BaselineAdopted); Assert.Same(original, work.FirstFailure); Assert.Same(original, work.Action.FirstFailure);
        Assert.Equal(AppText.Get("ui.post.saved.as.a.private.draft.review.before.publication") + " " + AppText.Get("ui.save.or.discard.the.current.connected.draft.first"), grove.Status);
        Assert.Equal("original", grove.PostBody); Assert.NotNull(grove.CaptureDraft()["draft"]);
    }
    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task GroveMessagePreparationRetainsExactOriginalInputAndRefusesNewOrReturningText(int edit)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        var recipient = Guid.NewGuid(); grove.Conversation = new(recipient, "Recipient", "not-granted", null); grove.MessageBody = "original";
        var entered = PresentationSignal(); var response = GroveResponse(); var effects = 0; MessageInput? input = null;
        http.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        { effects++; Assert.EndsWith("/messages/prepare", request.RequestUri!.AbsolutePath); input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.MessageInput); entered.TrySetResult(); return await response.Task; }
        var full = grove.PrepareMessageCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        if (edit != 0) { grove.MessageBody = "later"; if (edit == 2) grove.MessageBody = "original"; }
        response.TrySetResult(PresentationJson(GroveMessageAction(session, recipient), PlatformJsonContext.Default.PreparedActionDto)); await full;
        var work = Assert.Single(grove.CommunitySubmissions); Assert.Equal("original", input!.Body); Assert.Equal(recipient, input.RecipientProfileId);
        Assert.True(work.ReturnObserved); Assert.Same(full, work.ProducerTask); Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue);
        Assert.Equal(1, effects); Assert.Equal(edit == 0, review.IsOpen); Assert.Equal(edit == 0, review.CurrentMessageReview is not null);
        Assert.Equal(edit == 1 ? "later" : "original", grove.MessageBody); Assert.False(grove.CanApproveMessage);
        Assert.False(grove.CommunityRecovery!.HasCurrentCheckpoint); // No automatic consent/approval/message transport.
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task GroveMessageFreezesInputBeforeBusyAndRefusesReturningRecipient(bool changeRecipient)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        var recipient = Guid.NewGuid(); var conversation = new ConversationDto(recipient, "Original", "not-granted", null);
        grove.Conversation = conversation; grove.MessageBody = "original"; MessageInput? input = null; var sends = 0;
        grove.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(grove.IsBusy) || !grove.IsBusy) return;
            if (changeRecipient) { grove.Conversation = new(Guid.NewGuid(), "Later", "not-granted", null); grove.Conversation = conversation; }
            else grove.MessageBody = "later";
        };
        http.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            sends++; Assert.EndsWith("/messages/prepare", request.RequestUri!.AbsolutePath);
            input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.MessageInput);
            return PresentationJson(GroveMessageAction(session, recipient), PlatformJsonContext.Default.PreparedActionDto);
        }
        var full = grove.PrepareMessageCommand.ExecuteAsync(null); await full; var work = Assert.Single(grove.CommunitySubmissions);
        Assert.Same(full, work.ProducerTask); Assert.Same(full, work.Action.ActualFullTask);
        Assert.Equal("original", work.Values.MessageBody); Assert.Equal(recipient, work.Values.RecipientId);
        Assert.Equal(changeRecipient ? 0 : 1, sends); Assert.Equal(!changeRecipient, work.ReturnObserved); Assert.False(review.IsOpen);
        Assert.Equal(changeRecipient ? "original" : "later", grove.MessageBody); Assert.Same(conversation, grove.Conversation);
        if (!changeRecipient) { Assert.Equal("original", input!.Body); Assert.Equal(recipient, input.RecipientProfileId); }
        else { Assert.Null(work.SendTask); Assert.IsType<OperationCanceledException>(work.FirstFailure); }
        Assert.False(grove.CanApproveMessage); Assert.False(work.Recovery.HasCurrentCheckpoint);
    }
    [AvaloniaFact]
    public async Task GroveClosedIntakeJoinsOriginalProducerAndRefusesNewWorkWithoutNativeRetirementClaim()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); grove.GroupName = "original";
        var entered = PresentationSignal(); var response = GroveResponse(); var calls = 0;
        http.Route = (_, _) => { calls++; entered.TrySetResult(); return response.Task; };
        var full = grove.CreateGroupCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var work = Assert.Single(grove.CommunitySubmissions); var cleanup = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup();
        var settled = grove.BeginStop(cleanup); cleanup.ThrowIfFailed(); Assert.False(full.IsCompleted); Assert.False(settled.IsCompleted);
        var raw = CommunityInputStamp(work.Recovery); grove.GroupName = "after seal"; Assert.Same(raw, CommunityInputStamp(work.Recovery));
        await grove.CreateGroupCommand.ExecuteAsync(null); Assert.Single(grove.CommunitySubmissions); Assert.Equal(1, calls);
        response.TrySetResult(PresentationJson(GroveGroup(session), PlatformJsonContext.Default.GroupDto)); await full; await settled;
        Assert.Same(full, work.ProducerTask); Assert.True(work.SendTask!.IsCompleted); Assert.Null(grove.Group);
        Assert.False(work.Recovery.HasCurrentCheckpoint);
    }
    [AvaloniaFact]
    public async Task GrovePrivateV1DraftShapeAndUnfinishedInputsStaySeparateFromMemoryActions()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        grove.GroupName = "unfinished group"; grove.ChannelDescription = "unfinished channel"; grove.PostBody = " unfinished post "; grove.MessageBody = " unsent message ";
        var json = grove.CaptureDraft(); var before = json.ToJsonString(); Assert.Equal(1, json["version"]!.GetValue<int>());
        Assert.False(json.ContainsKey("formRecovery")); Assert.False(json.ContainsKey("producerTask"));
        var original = grove.CommunityRecovery!; var raw = CommunityCurrentValues(grove);
        grove.ClearPrivateContext(); var cleared = grove.CommunityRecovery!;
        Assert.NotSame(original, cleared); Assert.False(original.TryGetOwnedInputStamp(out _)); Assert.False(original.HasCurrentCheckpoint);
        grove.RestoreDraft(json); Assert.Equal(before, grove.CaptureDraft().ToJsonString());
        Assert.NotSame(cleared, grove.CommunityRecovery); Assert.False(cleared.TryGetOwnedInputStamp(out _));
        Assert.Equal("unfinished group", raw.GroupName); Assert.Equal("unfinished channel", raw.ChannelDescription);
        Assert.Equal(" unfinished post ", raw.PostBody); Assert.Equal(" unsent message ", raw.MessageBody);
        Assert.Empty(grove.CommunitySubmissions); Assert.Equal("unfinished group", CommunityCurrentValues(grove).GroupName);
        Assert.Equal(" unsent message ", grove.MessageBody); Assert.Equal(1, http.AccountRequests); Assert.False(review.IsOpen);
        Assert.Equal(0, grove.CommunityRetentionScope.ChargedCustodyFrames); Assert.Null(grove.CommunityClosedSnapshotFailure);
    }
    private static FormRecoverySession<CommunityRawForm>.OwnedInputStamp CommunityInputStamp(FormRecoverySession<CommunityRawForm> recovery)
    {
        Assert.True(recovery.TryGetOwnedInputStamp(out var stamp)); return stamp!;
    }
    private static CommunityViewModel.CommunityDraftValues CopyCommunityTestValues(FormRecoverySnapshot<CommunityRawForm> snapshot)
    {
        var raw = snapshot.ImmutablePayload.ImmutableRawInput;
        return new(raw.GroupName, raw.GroupDescription, raw.Visibility, raw.ChannelName, raw.ChannelDescription,
            raw.PostBody, raw.MessageBody, raw.InvitationRole, raw.IsReply, raw.GroupId, raw.GroupRevision,
            raw.ChannelId, raw.ChannelRevision, raw.DraftId, raw.DraftRevision, raw.ReplyToId, raw.RecipientId,
            new(raw.Context.AccountId, raw.Context.ProfileId, raw.Context.Gateway, raw.Context.ContextVersion,
                raw.Context.EditorGeneration, raw.Context.ActorRevision, raw.Context.ContentLanguage),
            raw.DiscussionContext is { } discussion ? discussion with { Reference = discussion.Reference with { } } : null,
            raw.ProjectDiscussion is { } project ? new CommunityViewModel.CommunityProjectValues(project) : null);
    }
    private static int CommunityVisibleHistory(CommunityViewModel owner)
    {
        var recovery = owner.CommunityRecovery!; var reader = new object();
        Assert.True(recovery.TryBorrowCurrentSnapshot(owner, reader, out var borrow));
        try
        {
            var count = borrow!.Snapshot.ImmutablePayload.Submissions.Count;
            Assert.True(recovery.TryReturnSnapshotBorrow(borrow, owner, reader)); return count;
        }
        catch (Exception error)
        {
            var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(error);
            failures.Attempt(() => recovery.RecordSnapshotBorrowFailure(borrow!, reader, error)); failures.ThrowIfFailed(); throw;
        }
    }
    private static CommunityViewModel.CommunityDraftValues CommunityCurrentValues(CommunityViewModel owner)
    {
        var recovery = owner.CommunityRecovery!; var reader = new object();
        Assert.True(recovery.TryBorrowCurrentSnapshot(owner, reader, out var borrow));
        return ReturnCommunityTestValues(recovery, owner, reader, borrow!);
    }
    private static CommunityViewModel.CommunityDraftValues CommunityCapturedValues(CommunityViewModel.CommunitySubmission work)
    {
        var reader = new object();
        Assert.True(work.Recovery.TryBorrowCapturedSnapshot(work.Action, work.OriginalOwner, reader, out var borrow));
        return ReturnCommunityTestValues(work.Recovery, work.OriginalOwner, reader, borrow!);
    }
    private static CommunityViewModel.CommunityDraftValues ReturnCommunityTestValues(FormRecoverySession<CommunityRawForm> recovery,
        CommunityViewModel owner, object reader, FormRecoverySession<CommunityRawForm>.SnapshotBorrow borrow)
    {
        try
        {
            var values = CopyCommunityTestValues(borrow.Snapshot);
            Assert.True(recovery.TryReturnSnapshotBorrow(borrow, owner, reader)); return values;
        }
        catch (Exception error)
        {
            var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(error);
            failures.Attempt(() => recovery.RecordSnapshotBorrowFailure(borrow, reader, error)); failures.ThrowIfFailed(); throw;
        }
    }
    private static void AssertCommunityValues(CommunityViewModel.CommunityDraftValues expected, CommunityViewModel.CommunityDraftValues actual)
    {
        Assert.Equal(expected with { ProjectDiscussion = null }, actual with { ProjectDiscussion = null });
        if (expected.ProjectDiscussion is null) { Assert.Null(actual.ProjectDiscussion); return; }
        Assert.NotNull(actual.ProjectDiscussion);
        Assert.Equal(expected.ProjectDiscussion.ExpiresAtUtc, actual.ProjectDiscussion!.ExpiresAtUtc);
        Assert.Equal(expected.ProjectDiscussion.MediaIds, actual.ProjectDiscussion.MediaIds);
        var a = expected.ProjectDiscussion.Source; var b = actual.ProjectDiscussion.Source;
        Assert.Equal(a.ProjectId, b.ProjectId); Assert.Equal(a.OwnerProfileId, b.OwnerProfileId); Assert.Equal(a.Revision, b.Revision);
        Assert.Equal(a.Name, b.Name); Assert.Equal(a.Description, b.Description); Assert.Equal(a.Language, b.Language);
        Assert.Equal(a.Media.Length, b.Media.Length);
        for (var index = 0; index < a.Media.Length; index++)
        {
            var x = a.Media[index]; var y = b.Media[index];
            Assert.Equal(x.Id, y.Id); Assert.Equal(x.Revision, y.Revision); Assert.Equal(x.ContentRevision, y.ContentRevision);
            Assert.Equal(x.FileName, y.FileName); Assert.Equal(x.ContentType, y.ContentType); Assert.Equal(x.SizeBytes, y.SizeBytes);
            Assert.Equal(x.MetadataSha256, y.MetadataSha256);
            Assert.True(x.Captions.SequenceEqual(y.Captions)); Assert.True(x.Renditions.SequenceEqual(y.Renditions));
        }
    }
    private static void AssertCommunityCapturedValues(CommunityViewModel.CommunitySubmission work)
    {
        Assert.True(work.InputReadReturned); Assert.Null(work.InputReadBorrow);
        Assert.Null(work.InputReadFailure); Assert.Null(work.InputReadBorrowFailure);
        AssertCommunityValues(work.Values, CommunityCapturedValues(work));
    }
    private static CommunityRawForm CommunityRawFromValues(CommunityViewModel.CommunityDraftValues values) => new(values.GroupName,
        values.GroupDescription, values.Visibility, values.ChannelName, values.ChannelDescription, values.PostBody,
        values.MessageBody, values.InvitationRole, values.IsReply, values.GroupId, values.GroupRevision,
        values.ChannelId, values.ChannelRevision, values.DraftId, values.DraftRevision, values.ReplyToId, values.RecipientId,
        new(values.Context.AccountId, values.Context.ProfileId, values.Context.Gateway, values.Context.ContextVersion,
            values.Context.EditorGeneration, values.Context.ActorRevision, values.Context.ContentLanguage), values.DiscussionContext,
        values.ProjectDiscussion is { } project ? new ProjectDiscussionRawForm(project.Source, project.MediaIds, project.ExpiresAtUtc) : null);

    private CommunityViewModel GroveEditor(CloudSessionViewModel session, ActionReviewViewModel review) =>
        new(session, review, new AppLocaleService(Path.Combine(_directory, "grove-memory-language.json")));
    private static CommunityRawForm GroveRaw(string? value) => new(value, value, "unknown", value, value, value, value, value,
        true, Guid.Empty, -1, Guid.Empty, -1, Guid.Empty, -2, Guid.Empty, Guid.Empty,
        new(Guid.Empty, Guid.Empty, "gateway", -3, -4, -5, "unparsed language"));
    private static GroupDto GroveGroup(CloudSessionViewModel session, string name = "group", string description = "description") =>
        new(Guid.NewGuid(), session.CurrentProfile!.Id, name, description, "en", "public", 10, "owner", []);
    private static void GroveDestination(CommunityViewModel grove, CloudSessionViewModel session)
    {
        var group = GroveGroup(session); var channel = new ChannelDto(Guid.NewGuid(), group.Id, "channel", "", 1);
        grove.Group = group with { Channels = [channel] }; grove.Channel = channel;
    }
    private static PostDto GrovePost(CommunityViewModel grove, CloudSessionViewModel session, string body) =>
        new(Guid.NewGuid(), grove.Group!.Id, grove.Channel!.Id, session.CurrentProfile!.Id, body, "en", null, 1, new(DateTimeOffset.UtcNow.UtcTicks / 10 * 10, TimeSpan.Zero), "draft");
    private static TaskCompletionSource<HttpResponseMessage> GroveResponse() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static PreparedActionDto GroveMessageAction(CloudSessionViewModel session, Guid recipient)
    {
        using var json = JsonDocument.Parse("{\"recipientProfileId\":\"" + recipient.ToString("D") + "\",\"body\":\"original\",\"language\":\"en\"}");
        return new() { Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id, CapabilityId = "community.message.send",
            ResourceId = recipient, PayloadSha256 = new string('a', 64), Arguments = json.RootElement.Clone(),
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(10), Summary = "Prepare only", ApprovalToken = "synthetic" };
    }
}

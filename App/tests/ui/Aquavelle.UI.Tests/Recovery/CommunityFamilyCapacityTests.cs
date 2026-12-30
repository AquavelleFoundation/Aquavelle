// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Maintained source definitions, UNRUN. Existing Session/Grove/Gateway fixtures and
// original generated commands only; no new runner, quota model or allocation hook.
public sealed partial class CloudSessionTests
{
    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task OwnedCommunityFourKindsReturnTheirActualCapturedReaderBeforeOriginalBusy(int kindValue)
    {
        var kind = (CommunityViewModel.CommunityAction)kindValue;
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        FillCommunityCapacity(grove, session, kind, 1);
        if (kind == CommunityViewModel.CommunityAction.Message) grove.MessageBody = "original";
        var expected = CommunityCurrentValues(grove);
        var group = grove.Group; var channel = group is null ? null : new ChannelDto(Guid.NewGuid(), group.Id, "Original channel", "", 1);
        var entered = false; var sends = 0;
        PropertyChangingEventHandler busy = (_, args) =>
        {
            if (args.PropertyName != nameof(grove.IsBusy) || grove.IsBusy) return;
            entered = true; var work = grove.CommunitySubmissions.Last();
            Assert.True(work.InputReadReturned); Assert.Null(work.InputReadBorrow);
            AssertCommunityCapturedValues(work); AssertCommunityValues(expected, work.Values);
        };
        http.Route = (request, _) =>
        {
            sends++;
            if (kind == CommunityViewModel.CommunityAction.Post) return R1132PostReply(grove, session, request);
            if (kind == CommunityViewModel.CommunityAction.Message)
                return Task.FromResult(PresentationJson(GroveMessageAction(session, grove.Conversation!.ProfileId), PlatformJsonContext.Default.PreparedActionDto));
            if (kind == CommunityViewModel.CommunityAction.Channel)
                return Task.FromResult(request.Method == HttpMethod.Get
                    ? PresentationJson(group! with { Revision = group!.Revision + 1, Channels = [channel!] }, PlatformJsonContext.Default.GroupDto)
                    : PresentationJson(channel!, PlatformJsonContext.Default.ChannelDto));
            return Task.FromResult(PresentationJson(GroveGroup(session), PlatformJsonContext.Default.GroupDto));
        };
        grove.PropertyChanging += busy;
        try
        {
            var actual = CommunityCapacityCommand(grove, kind).ExecuteAsync(null); await actual;
            var work = Assert.Single(grove.CommunitySubmissions); Assert.True(entered); Assert.True(sends > 0);
            Assert.Same(actual, work.CommandTask); Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
            AssertCommunityCapturedValues(work); AssertCommunityValues(expected, work.Values); Assert.True(work.ReturnObserved); Assert.Null(work.FirstFailure);
        }
        finally { grove.PropertyChanging -= busy; }
    }

    [AvaloniaTheory]
    [InlineData("account")] [InlineData("profile")]
    public async Task OwnedCommunityActorOnlyAbaFiltersOldAcknowledgedHistoryWithoutClearingLiveEditor(string actor)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session);
        http.Route = (request, _) => R1132PostReply(grove, session, request);
        for (var index = 0; index < 3; index++) { grove.PostBody = "Original private post " + index; await grove.SavePostDraftCommand.ExecuteAsync(null); }
        var old = grove.CommunityRecovery!; var scope = grove.CommunityRetentionScope;
        Assert.Equal(1, scope.AcknowledgedHistoryCount); Assert.Equal(1, CommunityVisibleHistory(grove));
        var text = grove.PostBody; var group = grove.Group; var channel = grove.Channel;
        var token = grove.CommunitySubmissions.Last().OriginalToken; var context = session.ContextVersion;
        if (actor == "account")
        {
            var original = session.Account!; session.Account = original with { DisplayName = original.DisplayName + " other actor" }; session.Account = original;
        }
        else
        {
            var original = session.CurrentProfile!; session.CurrentProfile = original with { DisplayName = original.DisplayName + " other actor" }; session.CurrentProfile = original;
        }
        Assert.NotSame(old, grove.CommunityRecovery); Assert.Same(scope, grove.CommunityRetentionScope);
        Assert.Equal(context, session.ContextVersion); Assert.False(token.IsCancellationRequested);
        Assert.Equal(text, grove.PostBody); Assert.Same(group, grove.Group); Assert.Same(channel, grove.Channel);
        Assert.Equal(1, scope.AcknowledgedHistoryCount); Assert.Equal(0, CommunityVisibleHistory(grove));
        Assert.Equal(text, CommunityCurrentValues(grove).PostBody);
        Assert.False(old.TryGetOwnedInputStamp(out _));
    }

    [AvaloniaFact]
    public async Task OwnedCommunityProjectCopiesEveryOrderedResourceLeafButKeepsLiveSourceApprovalPolicy()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        GrantConnectedReadPolicies(session); using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        var source = ProjectDiscussionSource(session);
        source = source with { Media = [source.Media[0], source.Media[0] with { Id = Guid.NewGuid(), FileName = "Second.png" }] };
        Assert.True(grove.TryPublishProjectDiscussion(source, true));
        grove.ProjectAttachmentChoices[1].IsSelected = true; grove.ProjectAttachmentChoices[0].IsSelected = true;
        var expiry = ProjectDiscussionExpiry(); grove.ProjectShareExpiry = ProjectExpiryText(expiry);
        var person = new ProfileDto { Id = Guid.NewGuid(), DisplayName = "Original recipient" }; grove.People.Selected = person;
        grove.MessageBody = "Exact independent body";
        var scope = new ProjectDiscussionScopeDto(source with { Media = [source.Media[1], source.Media[0]] }, expiry);
        var preparation = ProjectDiscussionPreparation(session, scope, person.Id, grove.MessageBody);
        var entered = PresentationSignal(); var response = GroveResponse(); ProjectMessageInput? sent = null;
        http.Route = async (request, ct) =>
        {
            Assert.EndsWith("/messages/project-summary/prepare", request.RequestUri!.AbsolutePath);
            sent = System.Text.Json.JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.ProjectMessageInput);
            entered.TrySetResult(); return await response.Task;
        };
        using var reply = PresentationJson(preparation, PlatformJsonContext.Default.PreparedActionDto);
        var actual = grove.PrepareMessageCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(grove.CommunitySubmissions); AssertCommunityCapturedValues(work);
            var first = work.Values.ProjectDiscussion!.Source; var second = work.Values.ProjectDiscussion.Source;
            Assert.NotSame(first.Media, second.Media); Assert.NotSame(first.Media[0].Captions, second.Media[0].Captions);
            Assert.NotSame(first.Media[0].Renditions, second.Media[0].Renditions);
            first.Media[0].Captions[0] = first.Media[0].Captions[0] with { Language = "fr" };
            first.Media[0].Renditions[0] = first.Media[0].Renditions[0] with { Width = 999 };
            Assert.Equal("en", work.Values.ProjectDiscussion.Source.Media[0].Captions[0].Language);
            Assert.Null(work.Values.ProjectDiscussion.Source.Media[0].Renditions[0].Width);
            // This actual public source-array edit has no new DiscussionInput token. The live ProjectScope approval check must still refuse it.
            grove.ProjectDiscussion!.Media[0].Captions[0] = grove.ProjectDiscussion.Media[0].Captions[0] with { Language = "ta" };
            response.TrySetResult(reply); await actual;
            Assert.Same(actual, work.CommandTask); Assert.Same(actual, work.ProducerTask); Assert.True(work.ReturnObserved);
            Assert.Equal(new[] { source.Media[1].Id, source.Media[0].Id }, sent!.MediaIds);
            Assert.Equal("Exact independent body", sent.Body); Assert.Equal(person.Id, sent.RecipientProfileId);
            Assert.Equal(expiry.Ticks, sent.ExpiresAtUtc.Ticks); Assert.Equal(expiry.Offset, sent.ExpiresAtUtc.Offset);
            Assert.Equal("en", work.Values.ProjectDiscussion.Source.Media[0].Captions[0].Language);
            Assert.False(grove.CanApproveMessage); Assert.Equal("Exact independent body", grove.MessageBody);
            Assert.Null(work.InputReadBorrow); Assert.True(work.InputReadReturned);
        }
        finally { response.TrySetResult(reply); await actual; }
    }

    [AvaloniaTheory]
    [InlineData("account")] [InlineData("profile")]
    public async Task OwnedCommunityFailedActorCopyNeverReplaysPreviousDomainValuesOrReleasesUnknownWork(string actor)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        var unknown = new HttpRequestException("Original Community outcome is unknown"); var sends = 0; Exception? first = null;
        http.Route = (_, _) => { sends++; return Task.FromException<HttpResponseMessage>(unknown); };
        try
        {
            grove.GroupName = "Original unknown values"; await grove.CreateGroupCommand.ExecuteAsync(null);
            var work = Assert.Single(grove.CommunitySubmissions); var old = work.Recovery;
            grove.GroupName = new string('x', Aquavelle.UI.Recovery.RawFormSnapshotLimits.MaximumFieldCodeUnits + 1);
            if (actor == "account") { var value = session.Account!; session.Account = value with { DisplayName = value.DisplayName + " other actor" }; session.Account = value; }
            else { var value = session.CurrentProfile!; session.CurrentProfile = value with { DisplayName = value.DisplayName + " other actor" }; session.CurrentProfile = value; }
            await grove.CreateGroupCommand.ExecuteAsync(null);
            Assert.Single(grove.CommunitySubmissions); Assert.Equal(1, sends); Assert.IsType<ArgumentException>(grove.CommunityCaptureFailure);
            Assert.Equal("Original unknown values", work.Values.GroupName); Assert.Same(unknown, work.FirstFailure);
            Assert.False(work.Action.IsExplicitlyRetired); Assert.Equal(1, grove.CommunityRetentionScope.ChargedCustodyFrames);
            grove.GroupName = "Current corrected values";
            http.Route = (_, _) => { sends++; return Task.FromResult(PresentationJson(GroveGroup(session), PlatformJsonContext.Default.GroupDto)); };
            await grove.CreateGroupCommand.ExecuteAsync(null);
            var next = grove.CommunitySubmissions.Last(); Assert.NotSame(old, next.Recovery); Assert.Equal(2, sends);
            Assert.Equal("Current corrected values", next.Values.GroupName); AssertCommunityCapturedValues(next);
            Assert.Equal("Original unknown values", CommunityCapturedValues(work).GroupName); Assert.Same(unknown, work.FirstFailure);
            Assert.False(work.Action.IsExplicitlyRetired); Assert.Same(work.SendTask, work.FirstFailureReceiver);
        }
        catch (Exception error) { first = error; }
        finally { await FinishCommunityCapacityAsync(grove, [unknown], first); }
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task GroveFourOriginalKindsShareSixteenAcrossFreshPrivateEditorsAndRefuseSeventeenth(int refused)
    {
        var refusedKind = (CommunityViewModel.CommunityAction)refused;
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        var original = new HttpRequestException("Original Community effect outcome is unknown"); var sends = 0; Exception? first = null;
        var scope = grove.CommunityRetentionScope;
        http.Route = (_, _) => { sends++; return Task.FromException<HttpResponseMessage>(original); };
        try
        {
            for (var index = 0; index < 16; index++)
            {
                var kind = (CommunityViewModel.CommunityAction)(index % 4); FillCommunityCapacity(grove, session, kind, index);
                var recovery = grove.CommunityRecovery!; var command = CommunityCapacityCommand(grove, kind).ExecuteAsync(null); await command;
                var work = grove.CommunitySubmissions[index]; Assert.Equal(kind, work.Kind); Assert.Same(recovery, work.Recovery);
                Assert.Same(command, work.CommandTask); Assert.Same(command, work.ProducerTask); Assert.Same(command, work.Action.ActualFullTask);
                AssertCommunityCapturedValues(work); Assert.NotNull(work.CaptureAdmission);
                Assert.Same(original, work.FirstFailure); Assert.Same(original, work.Action.FirstFailure);
                Assert.Same(original, await Assert.ThrowsAsync<HttpRequestException>(() => work.SendTask!));
                Assert.Same(original, await Assert.ThrowsAsync<HttpRequestException>(() => work.OriginalRequestTask!));
                Assert.False(work.ReturnObserved); Assert.False(work.BaselineAdopted); Assert.False(work.Action.IsExplicitlyRetired);
                Assert.Same(scope, grove.CommunityRetentionScope); Assert.Equal(index + 1, scope.ChargedCustodyFrames);
                grove.ClearPrivateContext(); Assert.False(grove.HasDraft); Assert.NotSame(recovery, grove.CommunityRecovery);
                Assert.Throws<InvalidOperationException>(() => recovery.AcceptOwnedInput(CommunityRawFromValues(work.Values))); Assert.Equal(index + 1, scope.ChargedCustodyFrames);
                Assert.False(recovery.TryGetOwnedInputStamp(out _)); Assert.False(recovery.HasCurrentCheckpoint);
                AssertCommunityCapturedValues(work);
                Assert.Null(grove.CommunityClosedSnapshotFailure);
            }
            FillCommunityCapacity(grove, session, refusedKind, 17); var draft = grove.CaptureDraft().ToJsonString();
            var current = grove.CommunityRecovery; var held = grove.CommunitySubmissions.ToArray(); var busy = 0;
            PropertyChangedEventHandler observer = (_, args) => { if (args.PropertyName == nameof(grove.IsBusy)) busy++; };
            grove.PropertyChanged += observer;
            try { await CommunityCapacityCommand(grove, refusedKind).ExecuteAsync(null); }
            finally { grove.PropertyChanged -= observer; }
            Assert.Equal(16, sends); Assert.Equal(16, grove.CommunitySubmissions.Count); Assert.Equal(0, busy);
            Assert.Equal(16, scope.ChargedCustodyFrames); Assert.Same(current, grove.CommunityRecovery);
            Assert.Equal(draft, grove.CaptureDraft().ToJsonString()); Assert.True(grove.HasDraft); Assert.Null(grove.CommunityCaptureFailure);
            Assert.Equal(AppText.Get("ui.form.custody.full"), grove.Status); Assert.False(review.IsOpen); Assert.False(grove.CanApproveMessage);
            Assert.All(held, work => { Assert.Contains(grove.CommunitySubmissions, row => ReferenceEquals(row, work)); Assert.False(work.Action.IsExplicitlyRetired); });
        }
        catch (Exception error) { first = error; }
        finally { await FinishCommunityCapacityAsync(grove, [original], first); }
    }

    [AvaloniaFact]
    public async Task GroveSuccessfulReturnedGroupsAndActualClearsKeepTheirOriginalFullTasksWithoutRefund()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        var sends = 0; Exception? first = null;
        http.Route = (_, _) => { sends++; return Task.FromResult(PresentationJson(GroveGroup(session), PlatformJsonContext.Default.GroupDto)); };
        try
        {
            for (var index = 0; index < 16; index++)
            {
                grove.GroupName = "Original successful group " + index; var old = grove.CommunityRecovery!;
                var command = grove.CreateGroupCommand.ExecuteAsync(null); await command; var work = grove.CommunitySubmissions[index];
                var returned = await (Task<GroupDto>)work.SendTask!;
                Assert.Same(command, work.CommandTask); Assert.Same(command, work.ProducerTask); Assert.Same(command, work.Action.ActualFullTask);
                Assert.Same(returned, work.ReturnedValue); Assert.Same(returned, work.Action.ActualReturnedValue); Assert.Same(returned, grove.Group);
                Assert.True(work.ReturnObserved); Assert.True(work.OriginalRequestTask!.IsCompletedSuccessfully); Assert.Null(work.FirstFailure);
                Assert.Equal("", grove.GroupName); Assert.False(grove.HasDraft); Assert.Equal(index + 1, grove.CommunityRetentionScope.ChargedCustodyFrames);
                grove.ClearPrivateContext(); Assert.NotSame(old, grove.CommunityRecovery); Assert.False(work.Action.IsExplicitlyRetired);
                Assert.Equal("Original successful group " + index, work.Values.GroupName);
            }
            grove.GroupName = "Later deliberate group draft"; await grove.CreateGroupCommand.ExecuteAsync(null);
            Assert.Equal(16, sends); Assert.Equal(16, grove.CommunityRetentionScope.ChargedCustodyFrames);
            Assert.Equal("Later deliberate group draft", grove.GroupName); Assert.True(grove.HasDraft);
        }
        catch (Exception error) { first = error; }
        finally { await FinishCommunityCapacityAsync(grove, [], first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task GroveActualPreRequestBusyFailureRetainsItsFirstErrorAndFullTaskAcrossClear(bool changed)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); grove.GroupName = "Original before Busy";
        var original = new InvalidOperationException("Original Busy publication failed before service entry"); var sends = 0; Exception? first = null;
        PropertyChangingEventHandler changing = (_, args) => { if (!changed && args.PropertyName == nameof(grove.IsBusy) && !grove.IsBusy) throw original; };
        PropertyChangedEventHandler didChange = (_, args) => { if (changed && args.PropertyName == nameof(grove.IsBusy) && grove.IsBusy) throw original; };
        http.Route = (_, _) => { sends++; return Task.FromResult(PresentationJson(GroveGroup(session), PlatformJsonContext.Default.GroupDto)); };
        try
        {
            grove.PropertyChanging += changing; grove.PropertyChanged += didChange;
            var command = grove.CreateGroupCommand.ExecuteAsync(null);
            var received = await Assert.ThrowsAsync<InvalidOperationException>(() => command);
            grove.PropertyChanging -= changing; grove.PropertyChanged -= didChange;
            var work = Assert.Single(grove.CommunitySubmissions);
            Assert.Same(original, received);
            Assert.Same(original, work.FirstFailure); Assert.Same(original, work.Action.FirstFailure);
            Assert.Same(command, work.CommandTask); Assert.Same(command, work.ProducerTask); Assert.Same(command, work.Action.ActualFullTask);
            Assert.Null(work.OriginalRequestTask); Assert.Null(work.SendTask); Assert.False(work.ReturnObserved); Assert.Equal(0, sends);
            var old = work.Recovery; grove.ClearPrivateContext(); grove.GroupName = "Only a newer editor draft";
            Assert.NotSame(old, grove.CommunityRecovery); Assert.Equal("Original before Busy", work.Values.GroupName);
            Assert.Equal(1, grove.CommunityRetentionScope.ChargedCustodyFrames); Assert.False(work.Action.IsExplicitlyRetired);
            Assert.Equal("Only a newer editor draft", grove.GroupName); Assert.True(grove.HasDraft);
        }
        catch (Exception error) { first = error; }
        finally
        {
            grove.PropertyChanging -= changing; grove.PropertyChanged -= didChange;
            await FinishCommunityCapacityAsync(grove, [original], first);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task GroveIgnoringOriginalRequestAndFullProducerSurvivePrivateClearOrActualStopWithoutRefund(bool stop)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); grove.GroupName = "Original pending group";
        var response = GroveResponse(); var started = PresentationSignal(); var sends = 0; Task? settled = null; Exception? first = null;
        http.Route = (_, _) => { sends++; started.TrySetResult(); return response.Task; };
        var command = grove.CreateGroupCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(grove.CommunitySubmissions);
            await WaitUntilAssignedAsync(() => work.SendTask is not null && work.OriginalRequestTask is not null && work.ProducerTask is not null, command);
            var send = work.SendTask!;
            Assert.Same(command, work.CommandTask); Assert.Same(command, work.ProducerTask); Assert.Same(command, work.Action.ActualFullTask);
            Assert.False(command.IsCompleted); Assert.False(work.OriginalRequestTask!.IsCompleted); Assert.False(send.IsCompleted);
            var originalSnapshot = CommunityInputStamp(work.Recovery);
            var originalValues = CommunityCapturedValues(work);
            if (stop)
            {
                var cleanup = new PresentationCleanup(); settled = grove.BeginStop(cleanup); cleanup.ThrowIfFailed(); Assert.False(settled.IsCompleted);
                Assert.True(work.Recovery.TryGetOwnedInputStamp(out var sealedSnapshot)); Assert.Same(originalSnapshot, sealedSnapshot);
            }
            else
            {
                grove.ClearPrivateContext(); grove.GroupName = "Later privacy editor";
                var profile = session.CurrentProfile!; session.CurrentProfile = profile with { Revision = profile.Revision + 1 }; session.CurrentProfile = profile;
                Assert.False(work.Recovery.TryGetOwnedInputStamp(out _)); Assert.False(work.Recovery.HasCurrentCheckpoint);
            }
            AssertCommunityValues(work.Values, originalValues);
            AssertCommunityCapturedValues(work);
            Assert.Null(grove.CommunityClosedSnapshotFailure);
            await grove.CreateGroupCommand.ExecuteAsync(null); Assert.Single(grove.CommunitySubmissions); Assert.Equal(1, sends);
            Assert.False(command.IsCompleted); Assert.Equal(1, grove.CommunityRetentionScope.ChargedCustodyFrames);
            response.TrySetResult(PresentationJson(GroveGroup(session), PlatformJsonContext.Default.GroupDto)); await command;
            if (settled is not null) await settled;
            if (stop)
            {
                var original = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
                Assert.Same(original, work.FirstFailure); Assert.Same(original, work.Action.FirstFailure);
                Assert.Same(original, await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work.OriginalRequestTask!));
                Assert.False(work.ReturnObserved);
            }
            else
            {
                var returned = await (Task<GroupDto>)send; Assert.Same(returned, work.ReturnedValue); Assert.Same(returned, work.Action.ActualReturnedValue);
                Assert.Null(grove.Group); Assert.Equal("Later privacy editor", grove.GroupName); Assert.NotSame(work.Recovery, grove.CommunityRecovery);
            }
            Assert.Equal("Original pending group", work.Values.GroupName); Assert.False(work.Action.IsExplicitlyRetired);
            Assert.Equal(stop, work.Recovery.TryGetOwnedInputStamp(out _)); AssertCommunityCapturedValues(work);
            Assert.Null(grove.CommunityClosedSnapshotFailure);
            Assert.Equal(1, grove.CommunityRetentionScope.ChargedCustodyFrames); Assert.Equal(1, sends);
        }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetResult(PresentationJson(GroveGroup(session), PlatformJsonContext.Default.GroupDto));
            try { await command; } catch (Exception error) { first ??= error; }
            var expected = grove.CommunitySubmissions.Select(work => work.FirstFailure).OfType<OperationCanceledException>().Cast<Exception>().ToArray();
            await FinishCommunityCapacityAsync(grove, expected, first);
        }
    }

    [AvaloniaTheory]
    [InlineData("none")] [InlineData("raw")] [InlineData("raw-aba")]
    [InlineData("status")] [InlineData("status-aba")] [InlineData("actor-aba")]
    [InlineData("restore")] [InlineData("clear")] [InlineData("recipient-aba")] [InlineData("selection-aba")]
    public async Task GroveFullCapacityNoticeCannotOverwriteNewerRawStatusActorOrPrivacyInput(string change)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        var original = new HttpRequestException("Earlier unknown Community response"); var sends = 0; Exception? first = null;
        http.Route = (_, _) => { sends++; return Task.FromException<HttpResponseMessage>(original); };
        PropertyChangingEventHandler? observer = null;
        try
        {
            for (var index = 0; index < 16; index++)
            { grove.GroupName = "Captured group " + index; await grove.CreateGroupCommand.ExecuteAsync(null); grove.ClearPrivateContext(); }
            grove.GroupName = "Current draft"; var peer = new ConversationDto(Guid.NewGuid(), "Current recipient", "not-granted", null); grove.Conversation = peer;
            var draft = grove.CaptureDraft(); var profile = session.CurrentProfile!; var status = "Prior current feedback"; grove.Status = status; var fired = false;
            observer = (_, args) =>
            {
                if (args.PropertyName != nameof(grove.Status) || fired) return; fired = true;
                switch (change)
                {
                    case "raw": grove.GroupName = "New callback draft"; break;
                    case "raw-aba": grove.GroupName = "New callback draft"; grove.GroupName = "Current draft"; break;
                    case "status": grove.Status = "Newer callback feedback"; break;
                    case "status-aba": grove.Status = "Newer callback feedback"; grove.Status = status; break;
                    case "actor-aba": session.CurrentProfile = profile with { Revision = profile.Revision + 1 }; session.CurrentProfile = profile; break;
                    case "restore": grove.RestoreDraft(draft); break;
                    case "clear": grove.ClearPrivateContext(); break;
                    case "recipient-aba": grove.Conversation = peer with { ProfileId = Guid.NewGuid() }; grove.Conversation = peer; break;
                    case "selection-aba": grove.Group = GroveGroup(session); grove.Group = null; break;
                }
            };
            grove.PropertyChanging += observer; await grove.CreateGroupCommand.ExecuteAsync(null);
            grove.PropertyChanging -= observer; observer = null;
            Assert.True(fired); Assert.Equal(16, sends); Assert.Equal(16, grove.CommunitySubmissions.Count);
            Assert.Equal(16, grove.CommunityRetentionScope.ChargedCustodyFrames);
            Assert.Equal(change == "clear" ? "" : change == "raw" ? "New callback draft" : "Current draft", grove.GroupName);
            Assert.Equal(change == "none" ? AppText.Get("ui.form.custody.full") : change == "status" ? "Newer callback feedback" : status, grove.Status);
            Assert.Equal(change != "clear", grove.HasDraft); Assert.False(review.IsOpen); Assert.False(grove.CanApproveMessage);
            Assert.All(grove.CommunitySubmissions, work => { Assert.Same(original, work.FirstFailure); Assert.False(work.Action.IsExplicitlyRetired); });
        }
        catch (Exception error) { first = error; }
        finally { if (observer is not null) grove.PropertyChanging -= observer; await FinishCommunityCapacityAsync(grove, [original], first); }
    }

    [AvaloniaFact]
    public async Task GroveFullCapacityKeepsItsAlreadyPreparedReviewAndDoesNotGrantMessagingConsent()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        var original = new HttpRequestException("Earlier unknown group response"); var sends = 0; Exception? first = null;
        http.Route = (_, _) => { sends++; return Task.FromException<HttpResponseMessage>(original); };
        try
        {
            for (var index = 0; index < 15; index++)
            { grove.GroupName = "Earlier group " + index; await grove.CreateGroupCommand.ExecuteAsync(null); grove.ClearPrivateContext(); }
            var recipient = Guid.NewGuid(); var peer = new ConversationDto(recipient, "Original recipient", "not-granted", null);
            grove.Conversation = peer; grove.MessageBody = "original";
            http.Route = (request, _) =>
            {
                sends++; Assert.EndsWith("/messages/prepare", request.RequestUri!.AbsolutePath);
                return Task.FromResult(PresentationJson(GroveMessageAction(session, recipient), PlatformJsonContext.Default.PreparedActionDto));
            };
            var command = grove.PrepareMessageCommand.ExecuteAsync(null); await command;
            var work = grove.CommunitySubmissions[15]; var prepared = review.CurrentMessageReview;
            Assert.NotNull(prepared); Assert.True(review.IsOpen); Assert.False(prepared.HasBeenAttempted); Assert.False(grove.CanApproveMessage);
            Assert.Same(command, work.CommandTask); Assert.Same(command, work.ProducerTask); Assert.Same(command, work.Action.ActualFullTask);
            Assert.Same(await (Task<PreparedActionDto>)work.SendTask!, work.ReturnedValue); Assert.True(work.ReturnObserved);
            await grove.PrepareMessageCommand.ExecuteAsync(null);
            Assert.Equal(16, sends); Assert.Equal(16, grove.CommunitySubmissions.Count); Assert.Equal(16, grove.CommunityRetentionScope.ChargedCustodyFrames);
            Assert.Same(prepared, review.CurrentMessageReview); Assert.True(review.IsOpen); Assert.False(prepared.HasBeenAttempted);
            Assert.False(grove.CanApproveMessage); Assert.Same(peer, grove.Conversation); Assert.Equal("not-granted", grove.Conversation.ConsentStatus);
            Assert.Equal("original", grove.MessageBody); Assert.Equal(AppText.Get("ui.form.custody.full"), grove.Status);
        }
        catch (Exception error) { first = error; }
        finally { await FinishCommunityCapacityAsync(grove, [original], first); }
    }

    [AvaloniaFact]
    public async Task GroveRealCurrentCopyErrorStaysDirtyAtCapacityAndClearFreesEditingWithoutRefundOrPost()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review);
        var original = new HttpRequestException("Earlier actual unknown effect"); var sends = 0; Exception? first = null;
        http.Route = (_, _) => { sends++; return Task.FromException<HttpResponseMessage>(original); };
        try
        {
            for (var index = 0; index < 16; index++)
            { grove.GroupName = "Attempt " + index; await grove.CreateGroupCommand.ExecuteAsync(null); grove.ClearPrivateContext(); }
            var lastGood = CommunityInputStamp(grove.CommunityRecovery!); var text = new string('x', Aquavelle.UI.Recovery.RawFormSnapshotLimits.MaximumFieldCodeUnits + 1);
            grove.GroupName = text; Assert.IsType<ArgumentException>(grove.CommunityCaptureFailure); Assert.True(grove.HasDraft);
            await grove.CreateGroupCommand.ExecuteAsync(null); Assert.IsType<ArgumentException>(grove.CommunityCaptureFailure);
            Assert.Same(text, grove.GroupName); Assert.Same(lastGood, CommunityInputStamp(grove.CommunityRecovery!)); Assert.Equal(16, sends);
            grove.ClearPrivateContext(); Assert.False(grove.HasDraft); Assert.Null(grove.CommunityCaptureFailure); Assert.NotNull(grove.FirstCommunityCaptureFailure);
            grove.GroupName = "Only new editable text"; await grove.CreateGroupCommand.ExecuteAsync(null);
            Assert.True(grove.HasDraft); Assert.Equal("Only new editable text", grove.GroupName); Assert.Null(grove.CommunityCaptureFailure);
            Assert.Equal(AppText.Get("ui.form.custody.full"), grove.Status); Assert.Equal(16, sends); Assert.Equal(16, grove.CommunityRetentionScope.ChargedCustodyFrames);
        }
        catch (Exception error) { first = error; }
        finally { await FinishCommunityCapacityAsync(grove, [original], first); }
    }

    private static void FillCommunityCapacity(CommunityViewModel grove, CloudSessionViewModel session,
        CommunityViewModel.CommunityAction kind, int index)
    {
        switch (kind)
        {
            case CommunityViewModel.CommunityAction.Group: grove.GroupName = "Group " + index; grove.GroupDescription = "Original group description"; break;
            case CommunityViewModel.CommunityAction.Channel: grove.Group = GroveGroup(session); grove.ChannelName = "Channel " + index; grove.ChannelDescription = "Original channel description"; break;
            case CommunityViewModel.CommunityAction.Post: GroveDestination(grove, session); grove.PostBody = "Original private post " + index; break;
            case CommunityViewModel.CommunityAction.Message: grove.Conversation = new(Guid.NewGuid(), "Original recipient", "not-granted", null); grove.MessageBody = "Original unsent message " + index; break;
        }
    }
    // Return the actual cached generated command; no substitute producer or command envelope.
    private static IAsyncRelayCommand CommunityCapacityCommand(CommunityViewModel grove, CommunityViewModel.CommunityAction kind) => kind switch
    {
        CommunityViewModel.CommunityAction.Group => grove.CreateGroupCommand,
        CommunityViewModel.CommunityAction.Channel => grove.CreateChannelCommand,
        CommunityViewModel.CommunityAction.Post => grove.SavePostDraftCommand,
        _ => grove.PrepareMessageCommand
    };
    private static async Task FinishCommunityCapacityAsync(CommunityViewModel grove, IReadOnlyCollection<Exception> expected, Exception? first)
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
        foreach (var work in grove.CommunitySubmissions)
        { await Join(work.CommandTask); await Join(work.ProducerTask); await Join(work.OriginalRequestTask); await Join(work.SendTask); await Join(work.FollowupTask); }
        await Join(grove.BeginStop(failures)); failures.ThrowIfFailed();
    }
}

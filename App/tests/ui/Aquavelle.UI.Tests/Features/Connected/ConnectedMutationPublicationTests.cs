// SPDX-License-Identifier: MPL-2.0
using System.Collections.Specialized;
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Localization;
using Innvt.Framework.Avalonia.Presentation;
using Avalonia.Headless.XUnit;

namespace Aquavelle.UI.Tests.Features.Connected;

// SOURCE ONLY: UNRUN_NOT_PARSED_NOT_COMPILED. Actual public commands with the existing
// synthetic Gateway. No server permission, effect execution, native or UI pass is claimed.
public sealed partial class CloudSessionTests
{
    private static readonly string[] MutationNames =
    [
        "follow", "unfollow", "add-member", "remove-member", "create-child", "consent", "verification", "reset-password",
        "team-accept", "team-decline", "prepare-group", "join", "leave", "prepare-post", "invite",
        "group-accept", "group-decline", "message-consent", "block", "report", "mark-read"
    ];
    public static IEnumerable<object[]> MutationCases() => MutationNames.Select(x => new object[] { x });
    public static IEnumerable<object[]> MutationBusyCases() => MutationNames.SelectMany(x =>
        new[] { new object[] { x, false }, new object[] { x, true } });
    public static IEnumerable<object[]> MutationStatusCases() => MutationNames
        .Except(["prepare-group", "prepare-post", "mark-read"]).SelectMany(x =>
            new[] { new object[] { x, false }, new object[] { x, true } });
    private sealed class MutationCase(ConnectedFeatureViewModel feature) : IDisposable
    {
        internal ConnectedFeatureViewModel Feature { get; } = feature;
        internal required Func<Task> Submit { get; init; }
        internal required string Path { get; init; }
        internal HttpMethod Method { get; init; } = HttpMethod.Post;
        internal Func<HttpResponseMessage> Reply { get; init; } = () => new(HttpStatusCode.NoContent);
        internal required Action InputAba { get; init; }
        internal required Action AssertCurrent { get; init; }
        internal Action AssertRetired { get; init; } = () => { };
        internal Action<JsonElement>? AssertBody { get; init; }
        public void Dispose() => Feature.Dispose();
    }
    private static void MutationAba<T>(T value, T other, Action<T> set) { set(other); set(value); }
    private async Task<MutationCase> MutationCaseAsync(string name, CloudSessionViewModel session,
        ActionReviewViewModel review, Gateway gateway)
    {
        var target = Guid.NewGuid(); var second = Guid.NewGuid(); var actor = session.CurrentProfile!.Id;
        var recipient = new ProfileDto { Id = target, DisplayName = "Synthetic target", IsPublic = true };
        if (name is "follow" or "unfollow" or "add-member" or "remove-member" or "create-child" or "consent"
            or "verification" or "reset-password" or "team-accept" or "team-decline")
        {
            var vm = new PeopleViewModel(session, new NoFiles());
            var child = new FamilyChildDto(target, "Synthetic child", "child", [new("education", false, 8, ConnectedReadTime)]);
            vm.PublicProfile = recipient; vm.Picker.Selected = recipient;
            vm.Member = new(target, "Synthetic member", "viewer"); vm.MemberRole = "editor";
            vm.Child = child; vm.ChildBirthDate = "2015-04-30"; vm.ChildLogin = "original-child";
            vm.ChildPassword = "Synthetic child secret"; vm.ChildName = "Original child";
            vm.ChildRecoveryPassword = "Synthetic reset secret"; vm.ConsentPurpose = "education"; vm.ConsentGranted = true;
            vm.EvidenceMedia = new() { Id = target, FileName = "evidence.png", Status = "ready" }; vm.VerificationMethod = "original method";
            var invitation = new ProfileInvitationDto(target, actor, second, "viewer", "pending", ConnectedReadTime.AddYears(1));
            vm.TeamInvitations.Add(invitation); vm.TeamInvitation = invitation;
            switch (name)
            {
                case "follow": case "unfollow":
                    return new(vm)
                    {
                        Submit = () => name == "follow" ? vm.FollowCommand.ExecuteAsync(null) : vm.UnfollowCommand.ExecuteAsync(null),
                        Path = $"/api/v1/identity/profiles/{target:D}/follow", Method = name == "follow" ? HttpMethod.Post : HttpMethod.Delete,
                        InputAba = () => MutationAba(vm.PublicProfile, recipient with { Id = second }, x => vm.PublicProfile = x),
                        AssertCurrent = () => Assert.Equal(AppText.Get(name == "follow" ? "ui.following.profile" : "ui.profile.unfollowed"), vm.Status)
                    };
                case "add-member":
                    var added = invitation with { RecipientProfileId = target, Role = "editor" };
                    return new(vm)
                    {
                        Submit = () => vm.AddMemberCommand.ExecuteAsync(null), Path = $"/api/v1/identity/profiles/{actor:D}/invitations",
                        Reply = () => PresentationJson(added, PlatformJsonContext.Default.ProfileInvitationDto),
                        InputAba = () => MutationAba(vm.MemberRole, "manager", x => vm.MemberRole = x),
                        AssertBody = x => { Assert.Equal(target, x.GetProperty("recipientProfileId").GetGuid()); Assert.Equal("editor", x.GetProperty("role").GetString()); },
                        AssertCurrent = () => Assert.Equal(AppText.Get("ui.team.invitation.sent.membership.begins.only.after.the.recipient.accepts"), vm.Status)
                    };
                case "remove-member":
                    return new(vm)
                    {
                        Submit = () => vm.RemoveMemberCommand.ExecuteAsync(null), Path = $"/api/v1/identity/profiles/{actor:D}/members/{target:D}", Method = HttpMethod.Delete,
                        InputAba = () => MutationAba(vm.Member, new(second, "Later", "viewer"), x => vm.Member = x),
                        AssertCurrent = () => Assert.Equal(AppText.Get("ui.membership.removed"), vm.Status)
                    };
                case "create-child":
                    return new(vm)
                    {
                        Submit = () => vm.CreateChildCommand.ExecuteAsync(null), Path = "/api/v1/identity/family/children",
                        InputAba = () => MutationAba(vm.ChildLogin, "later-child", x => vm.ChildLogin = x),
                        AssertBody = x => { Assert.Equal("original-child", x.GetProperty("loginName").GetString()); Assert.Equal("2015-04-30", x.GetProperty("birthDate").GetString()); Assert.Equal("Synthetic child secret", x.GetProperty("password").GetString()); },
                        AssertCurrent = () => { Assert.Equal("", vm.ChildPassword); Assert.Equal(AppText.Get("ui.child.enrolment.submitted.approved.guardian.verification.is.required.refresh.family"), vm.Status); },
                        AssertRetired = () => Assert.Equal("Synthetic child secret", vm.ChildPassword)
                    };
                case "consent":
                    var consent = new ConsentDto("education", true, 9, ConnectedReadTime);
                    return new(vm)
                    {
                        Submit = () => vm.SaveConsentCommand.ExecuteAsync(null), Path = $"/api/v1/identity/family/children/{target:D}/consents", Method = HttpMethod.Put,
                        Reply = () => PresentationJson(consent, PlatformJsonContext.Default.ConsentDto),
                        InputAba = () => MutationAba(vm.ConsentPurpose, "community", x => vm.ConsentPurpose = x),
                        AssertBody = x => { Assert.Equal("education", x.GetProperty("purpose").GetString()); Assert.True(x.GetProperty("granted").GetBoolean()); Assert.Equal(8, x.GetProperty("expectedRevision").GetInt64()); },
                        AssertCurrent = () => Assert.Equal(AppText.Get("ui.consent.saved.refresh.family.before.making.another.consent.change"), vm.Status)
                    };
                case "verification":
                    var result = new GuardianVerificationDto(second, "pending", "original method", ConnectedReadTime, null, null);
                    return new(vm)
                    {
                        Submit = () => vm.SubmitVerificationCommand.ExecuteAsync(null), Path = "/api/v1/identity/family/verification",
                        Reply = () => PresentationJson(result, PlatformJsonContext.Default.GuardianVerificationDto),
                        InputAba = () => MutationAba(vm.VerificationMethod, "later method", x => vm.VerificationMethod = x),
                        AssertBody = x => { Assert.Equal(target, x.GetProperty("evidenceMediaId").GetGuid()); Assert.Equal("original method", x.GetProperty("method").GetString()); },
                        AssertCurrent = () => { Assert.Equal(result, vm.Verification); Assert.Equal(AppText.Get("ui.guardian.verification.submitted.for.operator.review.submission.is.not.approval"), vm.Status); },
                        AssertRetired = () => Assert.Null(vm.Verification)
                    };
                case "reset-password":
                    return new(vm)
                    {
                        Submit = () => vm.ResetChildPasswordCommand.ExecuteAsync(null), Path = $"/api/v1/identity/family/children/{target:D}/password",
                        InputAba = () => MutationAba(vm.Child, child with { AccountId = second }, x => vm.Child = x),
                        AssertBody = x => Assert.Equal("Synthetic reset secret", x.GetProperty("password").GetString()),
                        AssertCurrent = () => { Assert.Equal("", vm.ChildRecoveryPassword); Assert.Equal(AppText.Get("ui.child.password.replaced.sessions.revoked"), vm.Status); },
                        AssertRetired = () => Assert.Equal("", vm.ChildRecoveryPassword)
                    };
                default:
                    return new(vm)
                    {
                        Submit = () => name == "team-accept" ? vm.AcceptTeamInvitationCommand.ExecuteAsync(null) : vm.DeclineTeamInvitationCommand.ExecuteAsync(null),
                        Path = $"/api/v1/identity/invitations/{target:D}/{(name == "team-accept" ? "accept" : "decline")}",
                        Reply = () => PresentationJson(invitation with { Status = name == "team-accept" ? "accepted" : "declined" }, PlatformJsonContext.Default.ProfileInvitationDto),
                        InputAba = () => MutationAba(vm.TeamInvitation, invitation with { Id = second }, x => vm.TeamInvitation = x),
                        AssertCurrent = () => { Assert.Empty(vm.TeamInvitations); Assert.Equal(AppText.Get("ui.invitation.response.saved.refresh.account.to.load.new.profile.access"), vm.Status); },
                        AssertRetired = () => Assert.Empty(vm.TeamInvitations)
                    };
            }
        }
        var grove = GroveEditor(session, review); GroveDestination(grove, session);
        grove.People.Selected = recipient; grove.InvitationRole = "viewer"; grove.ReportReason = "safety"; grove.ReportDetails = "Original post report details";
        var group = grove.Group!; var channel = grove.Channel!;
        var post = GrovePost(grove, session, "original"); grove.SelectedPost = post;
        var incoming = new InvitationDto(target, group.Id, actor, "viewer", "pending", ConnectedReadTime.AddYears(1));
        grove.Invitations.Add(incoming); grove.Invitation = incoming;
        var notification = new NotificationDto(target, "fixture", "Original", "community", null, ConnectedReadTime, false);
        grove.Notifications.Add(notification); grove.Notification = notification;
        grove.Conversation = new(target, "Original", "granted", ConnectedReadTime);
        var message = new MessageDto(Guid.NewGuid(), target, actor, "Original private message", "en", "available", ConnectedReadTime);
        grove.Messages.Add(message);
        var preparation = new PreparedActionDto
        {
            Id = second, OwnerProfileId = actor, PayloadSha256 = new('a', 64), Summary = "Original exact preparation",
            CapabilityId = "community.fixture.publish", ResourceId = group.Id, ResourceRevision = group.Revision,
            Arguments = JsonSerializer.SerializeToElement(new { text = "original synthetic content" }), ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(10), ApprovalToken = "synthetic"
        };
        switch (name)
        {
            case "prepare-group":
                return new(grove)
                {
                    Submit = () => grove.PrepareGroupCommand.ExecuteAsync(null), Path = $"/api/v1/community/groups/{group.Id:D}/prepare-publication",
                    Reply = () => PresentationJson(preparation, PlatformJsonContext.Default.PreparedActionDto),
                    InputAba = () => MutationAba(grove.Group, group with { Id = second }, x => grove.Group = x),
                    AssertCurrent = () => { Assert.True(review.IsOpen); Assert.Equal(preparation.PayloadSha256, review.PayloadIdentity); },
                    AssertRetired = () => Assert.False(review.IsOpen)
                };
            case "join": case "leave":
                return new(grove)
                {
                    Submit = () => name == "join" ? grove.JoinCommand.ExecuteAsync(null) : grove.LeaveCommand.ExecuteAsync(null),
                    Path = name == "join" ? $"/api/v1/community/groups/{group.Id:D}/join" : $"/api/v1/community/groups/{group.Id:D}/membership",
                    Method = name == "join" ? HttpMethod.Post : HttpMethod.Delete,
                    InputAba = () => MutationAba(grove.Group, group with { Id = second, Channels = [] }, x => grove.Group = x),
                    AssertCurrent = () => { Assert.Equal(AppText.Get(name == "join" ? "ui.membership.requested.refresh.to.see.the.server.granted.role" : "ui.group.membership.left"), grove.Status); if (name == "leave") { Assert.Null(grove.Group); Assert.Empty(grove.Channels); Assert.Empty(grove.Posts); } },
                    AssertRetired = () => Assert.Same(group, grove.Group)
                };
            case "prepare-post":
                grove.PostBody = "original";
                gateway.Route = (_, _) => Task.FromResult(PresentationJson(post, PlatformJsonContext.Default.PostDto));
                await grove.SavePostDraftCommand.ExecuteAsync(null);
                return new(grove)
                {
                    Submit = () => grove.PreparePostCommand.ExecuteAsync(null), Path = $"/api/v1/community/posts/{post.Id:D}/prepare-publication",
                    Reply = () => PresentationJson(preparation with { ResourceId = post.Id, ResourceRevision = post.Revision }, PlatformJsonContext.Default.PreparedActionDto),
                    InputAba = () => MutationAba(grove.PostBody, "later body", x => grove.PostBody = x),
                    AssertCurrent = () => { Assert.True(review.IsOpen); Assert.Equal(preparation.PayloadSha256, review.PayloadIdentity); },
                    AssertRetired = () => Assert.False(review.IsOpen)
                };
            case "invite":
                return new(grove)
                {
                    Submit = () => grove.InviteCommand.ExecuteAsync(null), Path = $"/api/v1/community/groups/{group.Id:D}/invitations",
                    Reply = () => PresentationJson(incoming, PlatformJsonContext.Default.InvitationDto),
                    InputAba = () => MutationAba(grove.InvitationRole, "manager", x => grove.InvitationRole = x),
                    AssertBody = x => { Assert.Equal(target, x.GetProperty("recipientProfileId").GetGuid()); Assert.Equal("viewer", x.GetProperty("role").GetString()); },
                    AssertCurrent = () => Assert.Equal(AppText.Get("ui.invitation.sent"), grove.Status)
                };
            case "group-accept": case "group-decline":
                return new(grove)
                {
                    Submit = () => name == "group-accept" ? grove.AcceptInvitationCommand.ExecuteAsync(null) : grove.DeclineInvitationCommand.ExecuteAsync(null),
                    Path = $"/api/v1/community/invitations/{target:D}/{(name == "group-accept" ? "accept" : "decline")}",
                    InputAba = () => MutationAba(grove.Invitation, incoming with { Id = second }, x => grove.Invitation = x),
                    AssertCurrent = () => { Assert.Empty(grove.Invitations); Assert.Equal(AppText.Get("ui.invitation.response.saved"), grove.Status); },
                    AssertRetired = () => Assert.Empty(grove.Invitations)
                };
            case "message-consent":
                return new(grove)
                {
                    Submit = () => grove.GrantMessagingConsentCommand.ExecuteAsync(null), Path = "/api/v1/community/message-consents", Method = HttpMethod.Put,
                    InputAba = () => MutationAba(grove.Conversation, grove.Conversation! with { ProfileId = second }, x => grove.Conversation = x),
                    AssertBody = x => { Assert.Equal(target, x.GetProperty("senderProfileId").GetGuid()); Assert.True(x.GetProperty("granted").GetBoolean()); },
                    AssertCurrent = () => Assert.Equal(AppText.Get("ui.messaging.consent.granted.for.this.sender.server.age.and.family"), grove.Status)
                };
            case "block":
                gateway.Route = (_, _) => Task.FromResult(PresentationJson(new Page<MessageDto>([message], null, null), PlatformJsonContext.Default.MessagePage));
                await grove.LoadMessagesCommand.ExecuteAsync(null); Assert.Equal(target, grove.LoadedMessagePeer);
                return new(grove)
                {
                    Submit = () => grove.BlockCommand.ExecuteAsync(null), Path = $"/api/v1/community/blocks/{target:D}",
                    InputAba = () => MutationAba(grove.Conversation, grove.Conversation! with { ProfileId = second }, x => grove.Conversation = x),
                    AssertCurrent = () => { Assert.Empty(grove.Messages); Assert.Null(grove.LoadedMessagePeer); Assert.False(grove.HasCurrentMessageWindow); Assert.Equal(AppText.Get("ui.profile.blocked"), grove.Status); },
                    AssertRetired = () => { Assert.Single(grove.Messages); Assert.Equal(target, grove.LoadedMessagePeer); }
                };
            case "report":
                return new(grove)
                {
                    Submit = () => grove.ReportPostCommand.ExecuteAsync(null), Path = $"/api/v1/community/posts/{post.Id:D}/report",
                    InputAba = () => MutationAba(grove.ReportReason, "spam", x => grove.ReportReason = x),
                    AssertBody = x => { Assert.Equal("safety", x.GetProperty("reason").GetString()); Assert.Equal("Original post report details", x.GetProperty("details").GetString()); },
                    AssertCurrent = () => Assert.Equal(AppText.Get("ui.post.reported.for.moderation"), grove.Status)
                };
            case "mark-read":
                return new(grove)
                {
                    Submit = () => grove.MarkReadCommand.ExecuteAsync(null), Path = $"/api/v1/community/notifications/{target:D}/read",
                    InputAba = () => MutationAba(grove.Notification, notification with { Id = second }, x => grove.Notification = x),
                    AssertCurrent = () => Assert.Empty(grove.Notifications), AssertRetired = () => Assert.Empty(grove.Notifications)
                };
            default: grove.Dispose(); throw new ArgumentException(name);
        }
    }
    private static async Task SettleMutation(Exception? first, Task? original, Action detach, Exception? observed = null)
    {
        var failures = new PresentationCleanup(first);
        if (original is not null)
            try { await original; }
            catch (Exception error) when (ReferenceEquals(error, observed)) { }
            catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        failures.Attempt(detach); failures.ThrowIfFailed();
    }

    [AvaloniaTheory] [MemberData(nameof(MutationCases))]
    public async Task DirectMutationCurrentPublicCommandKeepsTheExactTargetPayloadAndNormalPresentation(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = await MutationCaseAsync(name, session, review, gateway);
        var calls = 0; string? body = null;
        gateway.Route = async (request, ct) => { calls++; Assert.Equal(f.Method, request.Method); Assert.Equal(f.Path, request.RequestUri!.AbsolutePath); body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct); return f.Reply(); };
        var original = f.Submit(); await original;
        Assert.Equal(1, calls); Assert.True(original.IsCompletedSuccessfully); Assert.False(f.Feature.IsBusy); f.AssertCurrent();
        if (f.AssertBody is { } assertBody) { using var json = JsonDocument.Parse(body!); assertBody(json.RootElement); }
    }
    [AvaloniaTheory] [MemberData(nameof(MutationBusyCases))]
    public async Task DirectMutationCapturesInputBeforeBusyAndRejectsBusyCallbackAba(string name, bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = await MutationCaseAsync(name, session, review, gateway);
        var fired = false; var calls = 0;
        void Edit() { if (fired) return; fired = true; f.InputAba(); f.Feature.Status = "later input warning"; }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed && e.PropertyName == nameof(f.Feature.IsBusy)) Edit(); };
        PropertyChangedEventHandler onChanged = (_, e) => { if (changed && e.PropertyName == nameof(f.Feature.IsBusy)) Edit(); };
        f.Feature.PropertyChanging += changing; f.Feature.PropertyChanged += onChanged;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); }; Task? original = null; Exception? first = null;
        try { original = f.Submit(); await original; Assert.True(fired); Assert.Equal(0, calls); Assert.False(f.Feature.IsBusy); Assert.Equal("later input warning", f.Feature.Status); }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { f.Feature.PropertyChanging -= changing; f.Feature.PropertyChanged -= onChanged; }); }
    }
    [AvaloniaTheory] [MemberData(nameof(MutationCases))]
    public async Task DirectMutationPendingInputAbaCannotPublishOldStatusOrRetargetTheOriginalSend(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = await MutationCaseAsync(name, session, review, gateway);
        using var reply = f.Reply(); var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0;
        gateway.Route = (request, _) => { calls++; Assert.Equal(f.Path, request.RequestUri!.AbsolutePath); entered.TrySetResult(); return response.Task; };
        Task? original = null; Exception? first = null;
        try
        {
            original = f.Submit(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(original.IsCompleted); f.InputAba(); f.Feature.Status = "newer mutation view";
            response.TrySetResult(reply); await original; Assert.Equal(1, calls); Assert.Equal("newer mutation view", f.Feature.Status); f.AssertRetired(); Assert.False(f.Feature.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleMutation(first, original, () => { }); }
    }
    [AvaloniaTheory] [MemberData(nameof(MutationCases))]
    public async Task DirectMutationPendingActorAbaRetiresAllPrivatePublication(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = await MutationCaseAsync(name, session, review, gateway);
        using var reply = f.Reply(); var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (_, _) => { entered.TrySetResult(); return response.Task; }; Task? original = null; Exception? first = null;
        try
        {
            original = f.Submit(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor;
            f.Feature.Status = "newer actor warning"; response.TrySetResult(reply); await original;
            Assert.Equal("newer actor warning", f.Feature.Status); Assert.False(review.IsOpen); Assert.False(f.Feature.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleMutation(first, original, () => { }); }
    }
    [AvaloniaTheory] [MemberData(nameof(MutationStatusCases))]
    public async Task DirectMutationStatusChangingOrChangedCannotOverwriteANewerActorWarning(string name, bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = await MutationCaseAsync(name, session, review, gateway); var fired = false;
        void Switch() { if (fired) return; fired = true; var old = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = old; f.Feature.Status = "new actor warning"; }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed && e.PropertyName == nameof(f.Feature.Status)) Switch(); };
        PropertyChangedEventHandler onChanged = (_, e) => { if (changed && e.PropertyName == nameof(f.Feature.Status)) Switch(); };
        f.Feature.PropertyChanging += changing; f.Feature.PropertyChanged += onChanged;
        gateway.Route = (_, _) => Task.FromResult(f.Reply()); Task? original = null; Exception? first = null;
        try { original = f.Submit(); await original; Assert.True(fired); Assert.Equal("new actor warning", f.Feature.Status); Assert.False(f.Feature.IsBusy); }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { f.Feature.PropertyChanging -= changing; f.Feature.PropertyChanged -= onChanged; }); }
    }
    [AvaloniaTheory] [MemberData(nameof(MutationStatusCases))]
    public async Task DirectMutationReturnedEffectKeepsRawStatusObserverFailureAndTruthfulKnownResultWording(string name, bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = await MutationCaseAsync(name, session, review, gateway);
        var failure = new IOException("Original synthetic status observer"); var fired = false;
        void Throw() { if (fired) return; fired = true; throw failure; }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed && e.PropertyName == nameof(f.Feature.Status)) Throw(); };
        PropertyChangedEventHandler onChanged = (_, e) => { if (changed && e.PropertyName == nameof(f.Feature.Status)) Throw(); };
        f.Feature.PropertyChanging += changing; f.Feature.PropertyChanged += onChanged;
        gateway.Route = (_, _) => Task.FromResult(f.Reply()); Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = f.Submit(); observed = await Assert.ThrowsAsync<IOException>(() => original); Assert.Same(failure, observed);
            Assert.Equal(AppText.Get("ui.operation.response.received.presentation.failed"), f.Feature.Status); Assert.False(f.Feature.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { f.Feature.PropertyChanging -= changing; f.Feature.PropertyChanged -= onChanged; }, observed); }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task VerificationBackingCommitRefusesAClearInsideItsChangingOrChangedCallback(bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = await MutationCaseAsync("verification", session, review, gateway); var vm = (PeopleViewModel)f.Feature;
        var fired = false;
        void Clear() { if (fired) return; fired = true; vm.ClearPrivateContext(); vm.Status = "cleared private view"; }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed && e.PropertyName == nameof(vm.Verification)) Clear(); };
        PropertyChangedEventHandler onChanged = (_, e) => { if (changed && e.PropertyName == nameof(vm.Verification)) Clear(); };
        vm.PropertyChanging += changing; vm.PropertyChanged += onChanged; gateway.Route = (_, _) => Task.FromResult(f.Reply());
        Task? original = null; Exception? first = null;
        try { original = f.Submit(); await original; Assert.True(fired); Assert.Null(vm.Verification); Assert.Equal("cleared private view", vm.Status); }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { vm.PropertyChanging -= changing; vm.PropertyChanged -= onChanged; }); }
    }
    [AvaloniaTheory] [InlineData("team-accept")] [InlineData("team-decline")] [InlineData("group-accept")] [InlineData("group-decline")] [InlineData("mark-read")]
    public async Task AcknowledgedOriginalRowCanBeRemovedAfterAnotherSelectionWithoutOverwritingItsWarning(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = await MutationCaseAsync(name, session, review, gateway);
        using var reply = f.Reply(); var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (_, _) => { entered.TrySetResult(); return response.Task; }; Task? original = null; Exception? first = null;
        try
        {
            original = f.Submit(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (f.Feature is PeopleViewModel people) people.TeamInvitation = people.TeamInvitation! with { Id = Guid.NewGuid() };
            else if (f.Feature is CommunityViewModel grove && name == "mark-read") grove.Notification = grove.Notification! with { Id = Guid.NewGuid() };
            else if (f.Feature is CommunityViewModel community) community.Invitation = community.Invitation! with { Id = Guid.NewGuid() };
            f.Feature.Status = "new selected row warning"; response.TrySetResult(reply); await original;
            f.AssertRetired(); Assert.Equal("new selected row warning", f.Feature.Status);
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleMutation(first, original, () => { }); }
    }
    [AvaloniaTheory] [InlineData("leave")] [InlineData("block")]
    public async Task MutationCollectionResetCannotClearANewerPrivateViewOrContinueStatus(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = await MutationCaseAsync(name, session, review, gateway); var vm = (CommunityViewModel)f.Feature;
        INotifyCollectionChanged rows = name == "leave" ? vm.Channels : vm.Messages; var fired = false;
        NotifyCollectionChangedEventHandler handler = (_, e) =>
        {
            if (fired || e.Action != NotifyCollectionChangedAction.Reset) return; fired = true;
            vm.ClearPrivateContext(); vm.Messages.Add(new(Guid.NewGuid(), session.CurrentProfile!.Id, Guid.NewGuid(), "Later private message", "en", "available", ConnectedReadTime));
            vm.Status = "new private collection";
        };
        rows.CollectionChanged += handler; gateway.Route = (_, _) => Task.FromResult(f.Reply()); Task? original = null; Exception? first = null;
        try { original = f.Submit(); await original; Assert.True(fired); Assert.Single(vm.Messages); Assert.Equal("Later private message", vm.Messages[0].Body); Assert.Equal("new private collection", vm.Status); }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => rows.CollectionChanged -= handler); }
    }
    [AvaloniaFact]
    public async Task EqualEmptyPostDiscardRetiresTheActualSavedEditorBeforePrepareReply()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var grove = GroveEditor(session, review); GroveDestination(grove, session);
        var saved = GrovePost(grove, session, "Saved post body"); grove.PostBody = saved.Body;
        gateway.Route = (_, _) => Task.FromResult(PresentationJson(saved, PlatformJsonContext.Default.PostDto));
        await grove.SavePostDraftCommand.ExecuteAsync(null); Assert.Equal(saved.Body, grove.PostBody);
        var action = GroveMessageAction(session, Guid.NewGuid()) with { CapabilityId = "community.fixture.publish", ResourceId = saved.Id };
        using var reply = PresentationJson(action, PlatformJsonContext.Default.PreparedActionDto);
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (_, _) => { entered.TrySetResult(); return response.Task; }; Task? original = null; Exception? first = null;
        try
        {
            original = grove.PreparePostCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            grove.DiscardPostCommand.Execute(null); Assert.Equal("", grove.PostBody); grove.Status = "new empty editor";
            response.TrySetResult(reply); await original; Assert.False(review.IsOpen); Assert.Equal("new empty editor", grove.Status);
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleMutation(first, original, () => { }); }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ResetPasswordMandatoryCleanupClearsBackingSecretAndPreservesBusyFailureBeforeCleanupObserver(bool rejected)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var people = new PeopleViewModel(session, new NoFiles()) { Child = new(Guid.NewGuid(), "Child", "child", []), ChildRecoveryPassword = "Never retain this synthetic reset secret" };
        var first = new IOException("Original Busy retirement observer"); var later = new IOException("Later secret cleanup observer");
        PropertyChangingEventHandler handler = (_, e) =>
        {
            if (e.PropertyName == nameof(people.IsBusy) && people.IsBusy) throw first;
            if (e.PropertyName == nameof(people.ChildRecoveryPassword)) throw later;
        };
        people.PropertyChanging += handler; gateway.Route = (_, _) => Task.FromResult(new HttpResponseMessage(rejected ? HttpStatusCode.Forbidden : HttpStatusCode.NoContent));
        Task? original = null; Exception? assertion = null; Exception? observed = null;
        try
        {
            original = people.ResetChildPasswordCommand.ExecuteAsync(null); var error = await Assert.ThrowsAsync<AggregateException>(() => original); observed = error;
            Assert.Equal(2, error.InnerExceptions.Count); Assert.Same(first, error.InnerExceptions[0]); Assert.Same(later, error.InnerExceptions[1]); Assert.Equal("", people.ChildRecoveryPassword); Assert.False(people.IsBusy);
            Assert.DoesNotContain("Never retain", people.CaptureDraft().ToJsonString());
        }
        catch (Exception error) { assertion = error; }
        finally { await SettleMutation(assertion, original, () => people.PropertyChanging -= handler, observed); }
    }
    [AvaloniaFact]
    public async Task ResetPasswordDisposedRefusalStillClearsSecretAfterChangingThrows()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var people = new PeopleViewModel(session, new NoFiles()) { ChildRecoveryPassword = "Synthetic stopped secret" };
        people.Dispose(); var failure = new IOException("Stopped cleanup observer");
        PropertyChangingEventHandler handler = (_, e) => { if (e.PropertyName == nameof(people.ChildRecoveryPassword)) throw failure; };
        people.PropertyChanging += handler;
        try { Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => people.ResetChildPasswordCommand.ExecuteAsync(null))); Assert.Equal("", people.ChildRecoveryPassword); }
        finally { people.PropertyChanging -= handler; }
    }
    [AvaloniaTheory]
    [InlineData("follow-picker", false)] [InlineData("follow-picker", true)]
    [InlineData("member-picker", false)] [InlineData("member-picker", true)]
    [InlineData("invite-picker", false)] [InlineData("invite-picker", true)]
    [InlineData("consent-picker", false)] [InlineData("consent-picker", true)]
    [InlineData("block-picker", false)] [InlineData("block-picker", true)]
    [InlineData("verification-evidence", false)] [InlineData("verification-evidence", true)]
    [InlineData("child-password", false)] [InlineData("child-password", true)]
    [InlineData("consent-child", false)] [InlineData("consent-child", true)]
    public async Task DirectMutationAdditionalWireOperandsAreCapturedBeforeBusy(string operand, bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session);
        var name = operand switch { "follow-picker" => "follow", "member-picker" => "add-member", "invite-picker" => "invite", "consent-picker" => "message-consent", "block-picker" => "block", "verification-evidence" => "verification", "child-password" => "create-child", _ => "consent" };
        using var f = await MutationCaseAsync(name, session, review, gateway);
        if (operand == "follow-picker") ((PeopleViewModel)f.Feature).PublicProfile = null;
        if (operand is "consent-picker" or "block-picker") ((CommunityViewModel)f.Feature).Conversation = null;
        var fired = false; var calls = 0;
        void Edit()
        {
            if (fired) return; fired = true;
            if (f.Feature is PeopleViewModel people)
            {
                if (operand is "follow-picker" or "member-picker") MutationAba(people.Picker.Selected, people.Picker.Selected! with { Id = Guid.NewGuid() }, x => people.Picker.Selected = x);
                else if (operand == "verification-evidence") MutationAba(people.EvidenceMedia, people.EvidenceMedia! with { Id = Guid.NewGuid() }, x => people.EvidenceMedia = x);
                else if (operand == "child-password") MutationAba(people.ChildPassword, "Later synthetic secret", x => people.ChildPassword = x);
                else MutationAba(people.Child, people.Child! with { AccountId = Guid.NewGuid() }, x => people.Child = x);
            }
            else
            {
                var grove = (CommunityViewModel)f.Feature;
                MutationAba(grove.People.Selected, grove.People.Selected! with { Id = Guid.NewGuid() }, x => grove.People.Selected = x);
            }
            f.Feature.Status = "new wire input warning";
        }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed && e.PropertyName == nameof(f.Feature.IsBusy)) Edit(); };
        PropertyChangedEventHandler onChanged = (_, e) => { if (changed && e.PropertyName == nameof(f.Feature.IsBusy)) Edit(); };
        f.Feature.PropertyChanging += changing; f.Feature.PropertyChanged += onChanged;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); }; Task? original = null; Exception? first = null;
        try { original = f.Submit(); await original; Assert.True(fired); Assert.Equal(0, calls); Assert.Equal("new wire input warning", f.Feature.Status); Assert.False(f.Feature.IsBusy); }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { f.Feature.PropertyChanging -= changing; f.Feature.PropertyChanged -= onChanged; }); }
    }
    [AvaloniaTheory] [MemberData(nameof(MutationCases))]
    public async Task DirectMutationEntryFailureRemainsFirstBeforeBusyCleanupFailure(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = await MutationCaseAsync(name, session, review, gateway);
        var firstFailure = new IOException("Original Busy entry observer"); var cleanupFailure = new IOException("Later Busy retirement observer"); var calls = 0;
        PropertyChangedEventHandler changed = (_, e) => { if (e.PropertyName == nameof(f.Feature.IsBusy) && f.Feature.IsBusy) throw firstFailure; };
        PropertyChangingEventHandler changing = (_, e) => { if (e.PropertyName == nameof(f.Feature.IsBusy) && f.Feature.IsBusy) throw cleanupFailure; };
        f.Feature.PropertyChanged += changed; f.Feature.PropertyChanging += changing;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); }; Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = f.Submit(); var error = await Assert.ThrowsAsync<AggregateException>(() => original); observed = error;
            Assert.Equal(2, error.InnerExceptions.Count); Assert.Same(firstFailure, error.InnerExceptions[0]); Assert.Same(cleanupFailure, error.InnerExceptions[1]); Assert.Equal(0, calls); Assert.False(f.Feature.IsBusy);
            if (name == "reset-password") Assert.Equal("", ((PeopleViewModel)f.Feature).ChildRecoveryPassword);
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { f.Feature.PropertyChanged -= changed; f.Feature.PropertyChanging -= changing; }, observed); }
    }
    [AvaloniaFact]
    public async Task ResetPasswordKeepsOriginalNestedAggregateObjectBeforeItsLaterSecretCleanupFailure()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var people = new PeopleViewModel(session, new NoFiles()) { Child = new(Guid.NewGuid(), "Child", "child", []), ChildRecoveryPassword = "Synthetic nested cleanup secret" };
        var leafOne = new IOException("Original nested leaf one"); var leafTwo = new InvalidOperationException("Original nested leaf two");
        var originalNested = new AggregateException("Original returned Busy retirement aggregate", leafOne, leafTwo);
        var later = new IOException("Later mandatory secret cleanup observer");
        PropertyChangingEventHandler handler = (_, e) =>
        {
            if (e.PropertyName == nameof(people.IsBusy) && people.IsBusy) throw originalNested;
            if (e.PropertyName == nameof(people.ChildRecoveryPassword)) throw later;
        };
        people.PropertyChanging += handler; gateway.Route = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = people.ResetChildPasswordCommand.ExecuteAsync(null); var error = await Assert.ThrowsAsync<AggregateException>(() => original); observed = error;
            Assert.NotSame(originalNested, error); Assert.Equal(2, error.InnerExceptions.Count);
            Assert.Same(originalNested, error.InnerExceptions[0]); Assert.Same(later, error.InnerExceptions[1]);
            Assert.Same(leafOne, originalNested.InnerExceptions[0]); Assert.Same(leafTwo, originalNested.InnerExceptions[1]);
            Assert.Equal("", people.ChildRecoveryPassword); Assert.False(people.IsBusy); Assert.DoesNotContain("Synthetic nested cleanup secret", people.CaptureDraft().ToJsonString());
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => people.PropertyChanging -= handler, observed); }
    }
    [AvaloniaTheory] [MemberData(nameof(MutationCases))]
    public async Task DirectMutationStoppedOwnerDoesNotDispatchOrCaptureADisposedToken(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var f = await MutationCaseAsync(name, session, review, gateway); var calls = 0;
        f.Feature.Dispose(); gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); };
        await f.Submit(); Assert.Equal(0, calls);
        if (f.Feature is PeopleViewModel people && name == "reset-password") Assert.Equal("", people.ChildRecoveryPassword);
    }
}

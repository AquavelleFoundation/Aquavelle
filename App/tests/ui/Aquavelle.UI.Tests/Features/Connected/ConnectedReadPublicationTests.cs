// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Localization;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Modules.Chat;

namespace Aquavelle.UI.Tests.Features.Connected;

// SOURCE ONLY: UNRUN_NOT_PARSED_NOT_COMPILED. These public commands use the existing
// synthetic HTTP handler. No real server, native resource, UI run or capture is proved.
public sealed partial class CloudSessionTests
{
    private static readonly DateTimeOffset ConnectedReadTime = new(2026, 10, 17, 8, 0, 0, TimeSpan.Zero);
    private static readonly string[] ConnectedReadNames =
    [
        "projects", "people-find", "people-open", "members", "family", "guardian-actions", "verifications", "team-invitations",
        "channels", "groups", "post-drafts", "edit-post", "posts", "group-invitations", "conversations", "messages", "notifications",
        "market", "haven", "market-drafts", "haven-drafts", "market-enquiries", "haven-enquiries",
        "documents", "document-drafts", "corrections", "revisions", "document-contributions", "translation-metadata", "translations",
        "picker", "ingestion-sources", "ingestion-proposals", "ingestion-inspect",
        "queue-documents", "queue-discovery", "queue-correction-proposals", "queue-translations", "queue-captions", "queue-reports",
        "queue-listings", "queue-places", "queue-guardian-verifications", "moderation-contributions", "discovery-contributions",
        "guardian-detail", "original-source", "weather", "action-history", "history-receipt", "action-receipt", "listing-review", "proof-status"
    ];
    public static IEnumerable<object[]> ConnectedReadCases() => ConnectedReadNames.Select(name => new object[] { name });
    public static IEnumerable<object[]> ConnectedReadBusyCases() => ConnectedReadNames.SelectMany(name =>
        new[] { new object[] { name, false }, new object[] { name, true } });
    public static IEnumerable<object[]> ConnectedReadActorCases() => ConnectedReadBusyCases();
    public static IEnumerable<object[]> ConnectedReadCollectionCases() => ConnectedReadNames
        .Except(["guardian-detail", "original-source", "weather", "action-receipt", "proof-status"])
        .SelectMany(name => name is "ingestion-inspect" or "history-receipt" or "document-contributions" or "translation-metadata" or "moderation-contributions" or "discovery-contributions"
            ? new[] { new object[] { name, true } } : new[] { new object[] { name, false }, new object[] { name, true } });

    // Case data binds real commands and actual typed DTOs; it implements no publication/currentness policy.
    private sealed class ConnectedReadCase(ConnectedFeatureViewModel feature) : IDisposable
    {
        public ConnectedFeatureViewModel Feature { get; } = feature;
        public required Func<Task> Read { get; init; }
        public required Func<HttpRequestMessage, bool> Matches { get; init; }
        public required Func<int, string?, HttpResponseMessage> Reply { get; init; }
        public Func<HttpRequestMessage, HttpResponseMessage?> Auxiliary { get; init; } = _ => null;
        public required Func<string[]> Values { get; init; }
        public required Func<int, string[]> Expected { get; init; }
        public Func<INotifyCollectionChanged>? Collection { get; init; }
        public Func<object>? ImmutableRows { get; init; } // Actual readonly returned roster, not an event-proxy collection.
        public string ImmutableProperty { get; init; } = nameof(ActionReviewViewModel.HistoryPresentation);
        public Func<Task>? More { get; init; }
        public Func<bool>? HasMore { get; init; }
        public Action? InputAba { get; init; }
        public Action? AssertCurrent { get; init; }
        public void Dispose() => Feature.Dispose();
    }
    private async Task<ConnectedReadCase> ConnectedReadCaseAsync(string name, CloudSessionViewModel session,
        ActionReviewViewModel review, Gateway http)
    {
        var ids = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();
        Guid Id(int round, int index) => ids[round * 2 + index];
        string[] Expected(int round) => [Id(round, 0).ToString(), Id(round, 1).ToString()];
        var actor = session.CurrentProfile?.Id ?? Guid.NewGuid(); var target = Guid.NewGuid(); var other = Guid.NewGuid();
        bool At(HttpRequestMessage request, string path) => request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == path;
        ProfileDto Profile(Guid id) => new() { Id = id, DisplayName = "Synthetic public profile", Revision = 2, IsPublic = true };
        ContentDocumentDto Document(Guid id) => ContentMemoryKnowledgeBasis() with { Id = id, OwnerProfileId = actor };
        PublicationContributionDto Credit(int round, int index) => new(new("Safe contributor", true, null), "Withheld text", 1,
            2 + round * 2 + index, false);
        KnowledgeCorrectionProposalDto Correction(Guid id) => ContentMemoryProposal(Document(target),
            new(7, "Correction", "Summary", "Body", "en", [], [], ContentMemoryKnowledgeBasis().Knowledge!)) with { Id = id };
        IngestionProposalDto Proposal(Guid id) => new(id, "fixture", "reference", "1", new('a', 64), "pending", 1,
            ConnectedReadTime, new() { Kind = "knowledge", Title = "Candidate", Language = "en" }, null, []);
        GuardianVerificationDto Verification(Guid id) => new(id, "pending", "evidence", ConnectedReadTime, null, null);
        GroupDto Group(ChannelDto[] channels) => new(target, actor, "Synthetic group", "Group", "en", "public", 4, "owner", channels)
            { Status = "published" };
        ChannelDto[] Channels(int round) => [new(Id(round, 0), target, "First", "", 4), new(Id(round, 1), target, "Second", "", 4)];
        ActionReceiptDto Receipt(Guid id, Guid action) => new() { Id = id, ActionId = action, Status = "pending", Message = "Synthetic receipt" };
        ConnectedReadCase Rows<T>(ConnectedFeatureViewModel feature, Func<Task> read, string path,
            Func<ObservableCollection<T>> rows, Func<T, string> key, Func<int, string?, HttpResponseMessage> reply,
            Func<Task>? more = null, Func<bool>? hasMore = null, Action? aba = null) => new(feature)
            { Read = read, Matches = r => At(r, path), Reply = reply, Collection = () => rows(),
                Values = () => rows().Select(key).ToArray(), Expected = Expected, More = more, HasMore = hasMore, InputAba = aba };

        if (name == "projects")
        {
            var vm = ProjectEditor(session);
            return Rows(vm, vm.RefreshAsync, "/api/v1/app-services/projects", () => vm.Projects, x => x.Id.ToString(),
                (n, cursor) => PresentationJson(new Page<ProjectDto>([ProjectResult(session) with { Id = Id(n, 0) },
                    ProjectResult(session) with { Id = Id(n, 1) }], cursor, null), PlatformJsonContext.Default.ProjectPage),
                () => vm.MoreCommand.ExecuteAsync(null), () => vm.HasMore);
        }
        if (name.StartsWith("people-", StringComparison.Ordinal) || name is "members" or "family" or "guardian-actions" or "verifications" or "team-invitations")
        {
            var vm = new PeopleViewModel(session, new NoFiles()); vm.Picker.Selected = Profile(target);
            vm.Child = new(target, "Synthetic child", "child", []);
            switch (name)
            {
                case "people-find": case "people-open":
                    return new(vm)
                    {
                        Read = name == "people-find" ? () => vm.FindProfileCommand.ExecuteAsync(null) : () => vm.OpenProfileAsync(target),
                        Matches = r => At(r, $"/api/v1/content/profiles/{target:D}/portfolio"),
                        Auxiliary = r => At(r, $"/api/v1/identity/profiles/{target:D}/public") ? PresentationJson(Profile(target), PlatformJsonContext.Default.ProfileDto) : null,
                        Reply = (n, c) => PresentationJson(new Page<ContentDocumentDto>([Document(Id(n, 0)) with { OwnerProfileId = target }, Document(Id(n, 1)) with { OwnerProfileId = target }], c, null), PlatformJsonContext.Default.DocumentPage),
                        Collection = () => vm.Portfolio, Values = () => vm.Portfolio.Select(x => x.Id.ToString()).ToArray(), Expected = Expected,
                        InputAba = name == "people-find" ? () => { var old = vm.Picker.Selected; vm.Picker.Selected = Profile(other); vm.Picker.Selected = old; } : null,
                        AssertCurrent = () => Assert.Equal(target, vm.PublicProfile!.Id)
                    };
                case "members": return Rows(vm, () => vm.LoadMembersCommand.ExecuteAsync(null), $"/api/v1/identity/profiles/{actor:D}/members", () => vm.Members, x => x.AccountId.ToString(),
                    (n, _) => PresentationJson(new[] { new MemberDto(Id(n, 0), "First", "viewer"), new MemberDto(Id(n, 1), "Second", "viewer") }, PlatformJsonContext.Default.MemberDtoArray));
                case "family": return Rows(vm, () => vm.LoadFamilyCommand.ExecuteAsync(null), "/api/v1/identity/family", () => vm.Children, x => x.AccountId.ToString(),
                    (n, _) => PresentationJson(new FamilyDto([new(Id(n, 0), "First", "child", []), new(Id(n, 1), "Second", "child", [])]), PlatformJsonContext.Default.FamilyDto));
                case "guardian-actions": return Rows(vm, () => vm.LoadGuardianActionsCommand.ExecuteAsync(null), $"/api/v1/identity/family/children/{target:D}/actions", () => vm.GuardianActions, x => x.Id.ToString(),
                    (n, c) => PresentationJson(new Page<PreparedActionDto>([new() { Id = Id(n, 0), OwnerProfileId = target, Arguments = global::System.Text.Json.JsonSerializer.SerializeToElement(new global::System.Collections.Generic.Dictionary<string, string>()) }, new() { Id = Id(n, 1), OwnerProfileId = target, Arguments = global::System.Text.Json.JsonSerializer.SerializeToElement(new global::System.Collections.Generic.Dictionary<string, string>()) }], c, null), PlatformJsonContext.Default.PreparedActionPage),
                    aba: () => { var old = vm.Child; vm.Child = new(other, "Other child", "child", []); vm.Child = old; });
                case "verifications": return Rows(vm, () => vm.LoadVerificationsCommand.ExecuteAsync(null), "/api/v1/identity/family/verification", () => vm.Verifications, x => x.Id.ToString(),
                    (n, _) => PresentationJson(new[] { Verification(Id(n, 0)), Verification(Id(n, 1)) }, PlatformJsonContext.Default.GuardianVerificationDtoArray));
                default: return Rows(vm, () => vm.LoadTeamInvitationsCommand.ExecuteAsync(null), "/api/v1/identity/invitations", () => vm.TeamInvitations, x => x.Id.ToString(),
                    (n, c) => PresentationJson(new Page<ProfileInvitationDto>([new(Id(n, 0), target, actor, "viewer", "pending", ConnectedReadTime.AddDays(1)), new(Id(n, 1), target, actor, "viewer", "pending", ConnectedReadTime.AddDays(1))], c, null), PlatformJsonContext.Default.ProfileInvitationPage));
            }
        }
        if (name is "channels" or "groups" or "post-drafts" or "edit-post" or "posts" or "group-invitations" or "conversations" or "messages" or "notifications")
        {
            var vm = GroveEditor(session, review); vm.Group = Group([new(other, target, "Selected channel", "", 4)]); vm.Channel = vm.Group.Channels[0];
            vm.Conversation = new(other, "Synthetic adult", "granted", null);
            Action GroupAba = () => { var old = vm.Group; vm.Group = Group([]) with { Id = Guid.NewGuid() }; vm.Group = old; };
            switch (name)
            {
                case "channels": return Rows(vm, () => vm.ReloadChannelsCommand.ExecuteAsync(null), $"/api/v1/community/groups/{target:D}", () => vm.Channels, x => x.Id.ToString(),
                    (n, _) => PresentationJson(Group(Channels(n)), PlatformJsonContext.Default.GroupDto), aba: GroupAba);
                case "groups": return Rows(vm, vm.RefreshAsync, "/api/v1/community/groups", () => vm.Groups, x => x.Id.ToString(),
                    (n, c) => PresentationJson(new Page<GroupDto>([Group([]) with { Id = Id(n, 0) }, Group([]) with { Id = Id(n, 1) }], c, null), PlatformJsonContext.Default.GroupPage),
                    () => vm.MoreGroupsCommand.ExecuteAsync(null), () => vm.HasMoreGroups, () => { var old = vm.Query; vm.Query = "later"; vm.Query = old; });
                case "post-drafts": return Rows(vm, () => vm.LoadDraftsCommand.ExecuteAsync(null), "/api/v1/community/posts/drafts", () => vm.Drafts, x => x.Id.ToString(),
                    (n, c) => PresentationJson(new Page<PostDto>([new(Id(n, 0), target, other, actor, "First", "en", null, 4, ConnectedReadTime, "draft"), new(Id(n, 1), target, other, actor, "Second", "en", null, 4, ConnectedReadTime, "draft")], c, null), PlatformJsonContext.Default.PostPage),
                    () => vm.MoreDraftsCommand.ExecuteAsync(null), () => vm.HasMoreDrafts);
                case "edit-post":
                    vm.SelectedDraft = new(Guid.NewGuid(), target, Id(0, 0), actor, "Selected original draft body", "en", null, 4, ConnectedReadTime, "draft");
                    return new(vm) { Read = () => vm.EditDraftCommand.ExecuteAsync(null), Matches = r => At(r, $"/api/v1/community/groups/{target:D}"),
                        Reply = (n, _) => PresentationJson(Group(Channels(n)), PlatformJsonContext.Default.GroupDto), Collection = () => vm.Channels,
                        Values = () => vm.Channels.Select(x => x.Id.ToString()).ToArray(), Expected = Expected,
                        InputAba = () => { var old = vm.SelectedDraft; vm.SelectedDraft = old! with { Id = other }; vm.SelectedDraft = old; },
                        AssertCurrent = () => Assert.Equal("Selected original draft body", vm.PostBody) };
                case "posts": return Rows(vm, () => vm.LoadPostsCommand.ExecuteAsync(null), $"/api/v1/community/groups/{target:D}/posts", () => vm.Posts, x => x.Id.ToString(),
                    (n, c) => PresentationJson(new Page<PostDto>([new(Id(n, 0), target, other, actor, "First", "en", null, 4, ConnectedReadTime, "published"), new(Id(n, 1), target, other, actor, "Second", "en", null, 4, ConnectedReadTime, "published")], c, null), PlatformJsonContext.Default.PostPage),
                    () => vm.MorePostsCommand.ExecuteAsync(null), () => vm.HasMore, GroupAba);
                case "group-invitations": return Rows(vm, () => vm.LoadInvitationsCommand.ExecuteAsync(null), "/api/v1/community/invitations", () => vm.Invitations, x => x.Id.ToString(),
                    (n, c) => PresentationJson(new Page<InvitationDto>([new(Id(n, 0), target, actor, "member", "pending", ConnectedReadTime.AddDays(1)), new(Id(n, 1), target, actor, "member", "pending", ConnectedReadTime.AddDays(1))], c, null), PlatformJsonContext.Default.InvitationPage));
                case "conversations": return Rows(vm, () => vm.LoadConversationsCommand.ExecuteAsync(null), "/api/v1/community/conversations", () => vm.Conversations, x => x.ProfileId.ToString(),
                    (n, c) => PresentationJson(new Page<ConversationDto>([new(Id(n, 0), "First", "granted", ConnectedReadTime), new(Id(n, 1), "Second", "granted", ConnectedReadTime)], c, null), PlatformJsonContext.Default.ConversationPage),
                    () => vm.MoreConversationsCommand.ExecuteAsync(null), () => vm.HasMoreConversations);
                case "messages": return Rows(vm, () => vm.LoadMessagesCommand.ExecuteAsync(null), $"/api/v1/community/conversations/{other:D}/messages", () => vm.Messages, x => x.Id.ToString(),
                    (n, c) => PresentationJson(new Page<MessageDto>([new(Id(n, 0), other, actor, "First", "en", "available", ConnectedReadTime), new(Id(n, 1), actor, other, "Second", "en", "available", ConnectedReadTime.AddSeconds(1))], c, null), PlatformJsonContext.Default.MessagePage),
                    () => vm.OlderMessagesCommand.ExecuteAsync(null), () => vm.HasMoreMessages,
                    () => { var old = vm.Conversation; vm.Conversation = new(target, "Other", "granted", null); vm.Conversation = old; });
                default: return Rows(vm, () => vm.LoadNotificationsCommand.ExecuteAsync(null), "/api/v1/community/notifications", () => vm.Notifications, x => x.Id.ToString(),
                    (n, c) => PresentationJson(new Page<NotificationDto>([new(Id(n, 0), "fixture", "First", "inbox", null, ConnectedReadTime, false), new(Id(n, 1), "fixture", "Second", "inbox", null, ConnectedReadTime, false)], c, null), PlatformJsonContext.Default.NotificationPage));
            }
        }
        if (name is "market" or "haven" or "market-drafts" or "haven-drafts" or "market-enquiries" or "haven-enquiries" or "proof-status")
        {
            var market = name.StartsWith("market", StringComparison.Ordinal) || name == "proof-status";
            var vm = market ? MarketEditor(session, review) : HavenEditor(session, review);
            if (name == "proof-status")
            {
                vm.UploadedProof = new() { Id = target, FileName = "Original evidence", Status = "pending" };
                return new(vm) { Read = () => vm.RefreshProofCommand.ExecuteAsync(null), Matches = r => At(r, $"/api/v1/content/media/{target:D}/status"),
                    Reply = (n, _) => PresentationJson(new MediaDto { Id = target, FileName = Id(n, 0).ToString(), Status = "ready" }, PlatformJsonContext.Default.MediaDto),
                    Values = () => vm.UploadedProof is { Status: "ready" } proof ? [proof.FileName] : [], Expected = n => [Id(n, 0).ToString()],
                    InputAba = () => { var old = vm.UploadedProof; vm.UploadedProof = new() { Id = other }; vm.UploadedProof = old; } };
            }
            if (name.EndsWith("enquiries", StringComparison.Ordinal))
                return market ? Rows(vm, () => vm.LoadEnquiriesCommand.ExecuteAsync(null), "/api/v1/app-services/enquiries", () => vm.Enquiries, x => x.Id.ToString(),
                    (n, c) => PresentationJson(new Page<EnquiryDto>([new(Id(n, 0), target, actor, other, "First", "sent", ConnectedReadTime) { MessageSha256 = new('a', 64) }, new(Id(n, 1), target, actor, other, "Second", "sent", ConnectedReadTime) { MessageSha256 = new('b', 64) }], c, null), PlatformJsonContext.Default.EnquiryPage), () => vm.MoreEnquiriesCommand.ExecuteAsync(null), () => vm.HasMoreEnquiries)
                    : Rows(vm, () => vm.LoadEnquiriesCommand.ExecuteAsync(null), "/api/v1/app-services/place-enquiries", () => vm.PlaceEnquiries, x => x.Id.ToString(),
                        (n, c) => PresentationJson(new Page<PlaceEnquiryDto>([new(Id(n, 0), target, actor, other, "First", "sent", ConnectedReadTime), new(Id(n, 1), target, actor, other, "Second", "sent", ConnectedReadTime)], c, null), PlatformJsonContext.Default.PlaceEnquiryPage), () => vm.MoreEnquiriesCommand.ExecuteAsync(null), () => vm.HasMoreEnquiries);
            Func<Task> read = name.EndsWith("drafts", StringComparison.Ordinal) ? () => vm.LoadDraftsCommand.ExecuteAsync(null) : vm.RefreshAsync;
            Action aba = () => { var old = vm.Query; vm.Query = "later"; vm.Query = old; };
            return market ? Rows(vm, read, "/api/v1/app-services/listings", () => vm.Listings, x => x.Id.ToString(),
                (n, c) => PresentationJson(new Page<ListingDto>([new() { Id = Id(n, 0), OwnerProfileId = actor, Title = "First", Revision = 4 }, new() { Id = Id(n, 1), OwnerProfileId = actor, Title = "Second", Revision = 4 }], c, null), PlatformJsonContext.Default.ListingPage), () => vm.MoreCommand.ExecuteAsync(null), () => vm.HasMore, aba)
                : Rows(vm, read, "/api/v1/app-services/places", () => vm.Places, x => x.Id.ToString(),
                    (n, c) => PresentationJson(new Page<PlaceDto>([new() { Id = Id(n, 0), HostProfileId = actor, Name = "First", Revision = 4 }, new() { Id = Id(n, 1), HostProfileId = actor, Name = "Second", Revision = 4 }], c, null), PlatformJsonContext.Default.PlacePage), () => vm.MoreCommand.ExecuteAsync(null), () => vm.HasMore, aba);
        }
        if (name is "documents" or "document-drafts" or "corrections" or "revisions" or "document-contributions" or "translation-metadata" or "translations")
        {
            var vm = ContentMemoryEditor(session, review, "knowledge"); var basis = Document(target) with { ContributionsNextCursor = "credits-next", TranslationsNextCursor = "metadata-next" };
            // Reach AcceptFresh through the real list command before selecting a contributions source.
            http.Route = (request, _) => Task.FromResult(PresentationJson(new Page<ContentDocumentDto>([basis], null, null), PlatformJsonContext.Default.DocumentPage));
            try { await vm.RefreshAsync(); vm.Selected = vm.Documents.Single(); }
            catch (Exception error) { var cleanup = new PresentationCleanup(error); cleanup.Attempt(vm.Dispose); cleanup.ThrowIfFailed(); throw; }
            finally { http.Route = null; }
            Action aba = () => { var old = vm.Selected; vm.Selected = basis with { Id = other }; vm.Selected = old; };
            switch (name)
            {
                case "documents": case "document-drafts": return Rows(vm, name == "documents" ? vm.RefreshAsync : () => vm.MyDraftsCommand.ExecuteAsync(null),
                    name == "documents" ? "/api/v1/content/documents" : "/api/v1/content/drafts", () => vm.Documents, x => x.Id.ToString(),
                    (n, c) => PresentationJson(new Page<ContentDocumentDto>([Document(Id(n, 0)), Document(Id(n, 1))], c, null), PlatformJsonContext.Default.DocumentPage), () => vm.MoreCommand.ExecuteAsync(null), () => vm.HasMore,
                    () => { var old = vm.Query; vm.Query = "later"; vm.Query = old; });
                case "corrections": return Rows(vm, () => vm.MyCorrectionsCommand.ExecuteAsync(null), "/api/v1/content/correction-proposals/mine", () => vm.Corrections, x => x.Id.ToString(),
                    (n, c) => PresentationJson(new Page<KnowledgeCorrectionProposalDto>([Correction(Id(n, 0)), Correction(Id(n, 1))], c, null), PlatformJsonContext.Default.KnowledgeCorrectionPage), () => vm.MoreCorrectionsCommand.ExecuteAsync(null), () => vm.HasMoreCorrections);
                case "revisions": return Rows(vm, () => vm.LoadRevisionsCommand.ExecuteAsync(null), $"/api/v1/content/documents/{target:D}/revisions", () => vm.Revisions, x => x.Id.ToString(),
                    (n, c) => PresentationJson(new Page<ContentDocumentDto>([Document(Id(n, 0)), Document(Id(n, 1))], c, null), PlatformJsonContext.Default.DocumentPage), aba: aba);
                case "document-contributions": return new(vm) { Read = () => vm.MoreContributionsCommand.ExecuteAsync(null), Matches = r => At(r, $"/api/v1/content/documents/{target:D}/contributions"),
                    Reply = (n, c) => PresentationJson(new Page<PublicationContributionDto>([Credit(n, 0), Credit(n, 1)], c, null), PlatformJsonContext.Default.PublicationContributionPage), Collection = () => vm.SelectedContributions,
                    Values = () => vm.SelectedContributions.Select(x => x.AppliedRevision.ToString()).ToArray(), Expected = n => [(2 + n * 2).ToString(), (3 + n * 2).ToString()], InputAba = aba,
                    AssertCurrent = () => Assert.All(vm.SelectedContributions, x => { Assert.False(x.NoteAvailable); Assert.Equal("", x.ChangeNote); }) };
                case "translation-metadata": return new(vm) { Read = () => vm.MoreTranslationMetadataCommand.ExecuteAsync(null), Matches = r => At(r, $"/api/v1/content/documents/{target:D}/translation-metadata"),
                    Reply = (n, c) => PresentationJson(new Page<TranslationDto>([new("en", "fr", 7, 10 + n * 2, "human", false), new("en", "de", 7, 11 + n * 2, "human", false)], c, null), PlatformJsonContext.Default.TranslationMetadataPage),
                    Collection = () => vm.TranslationMetadata, Values = () => vm.TranslationMetadata.Select(x => x.TranslationRevision.ToString()).ToArray(), Expected = n => [(10 + n * 2).ToString(), (11 + n * 2).ToString()], InputAba = aba };
                default: return Rows(vm, () => vm.LoadTranslationsCommand.ExecuteAsync(null), $"/api/v1/content/documents/{target:D}/translations", () => vm.TranslationResults, x => x.Id.ToString(),
                    (n, c) => PresentationJson(new Page<TranslationReviewDto>([new(Id(n, 0), target, actor, 7, "fr", "First", "", "Body", "human", "approved", 1), new(Id(n, 1), target, actor, 7, "de", "Second", "", "Body", "human", "approved", 1)], c, null), PlatformJsonContext.Default.TranslationReviewPage), aba: aba);
            }
        }
        if (name == "picker")
        {
            var vm = new PeoplePickerViewModel(session) { Query = "original" };
            return Rows(vm, () => vm.SearchCommand.ExecuteAsync(null), "/api/v1/identity/people", () => vm.People, x => x.Id.ToString(),
                (n, c) => PresentationJson(new Page<ProfileDto>([Profile(Id(n, 0)), Profile(Id(n, 1))], c, null), PlatformJsonContext.Default.ProfilePage),
                aba: () => { var old = vm.Query; vm.Query = "later"; vm.Query = old; });
        }
        if (name.StartsWith("ingestion-", StringComparison.Ordinal))
        {
            var vm = new IngestionReviewViewModel(session); vm.Selected = Proposal(target);
            return name switch
            {
                "ingestion-sources" => new(vm)
                {
                    Read = () => vm.LoadSourcesCommand.ExecuteAsync(null),
                    Matches = r => At(r, "/api/v1/content/ingestion/sources"),
                    Reply = (n, _) => PresentationJson(new[] { new KnowledgeSourceDto(Id(n, 0).ToString(), "First", "unavailable", "metadata", "reference", null), new KnowledgeSourceDto(Id(n, 1).ToString(), "Second", "unavailable", "metadata", "reference", null) }, PlatformJsonContext.Default.KnowledgeSourceDtoArray),
                    ImmutableRows = () => vm.Sources,
                    ImmutableProperty = nameof(IngestionReviewViewModel.Sources),
                    Values = () => vm.Sources.Select(x => x.Id).ToArray(),
                    Expected = Expected
                },
                "ingestion-proposals" => Rows(vm, () => vm.RefreshCommand.ExecuteAsync(null), "/api/v1/content/ingestion/proposals", () => vm.Proposals, x => x.Id.ToString(),
                    (n, c) => PresentationJson(new Page<IngestionProposalDto>([Proposal(Id(n, 0)), Proposal(Id(n, 1))], c, null), PlatformJsonContext.Default.IngestionProposalPage), () => vm.MoreCommand.ExecuteAsync(null), () => vm.HasMore),
                _ => new(vm) { Read = () => vm.InspectCommand.ExecuteAsync(null), Matches = r => At(r, $"/api/v1/content/ingestion/proposals/{target:D}"),
                    Reply = (n, _) => PresentationJson(Proposal(target) with { Identifier = Id(n, 0).ToString() }, PlatformJsonContext.Default.IngestionProposalDto), Collection = () => vm.Proposals,
                    Values = () => vm.Proposals.Select(x => x.Identifier).ToArray(), Expected = n => [Id(n, 0).ToString()],
                    InputAba = () => { var old = vm.Selected; vm.Selected = Proposal(other); vm.Selected = old; } }
            };
        }
        if (name.StartsWith("queue-", StringComparison.Ordinal) || name is "moderation-contributions" or "discovery-contributions" or "guardian-detail" or "original-source" or "listing-review")
        {
            var vm = new ModerationViewModel(session, new NoPlayback());
            if (name.StartsWith("queue-", StringComparison.Ordinal))
            {
                var queue = name[6..]; vm.Queue = vm.Queues.Single(x => x.Id == queue);
                var area = queue == "guardian-verifications" ? "identity" : queue is "listings" or "places" ? "app-services" : "content";
                HttpResponseMessage Page(int n, string? cursor) => queue switch
                {
                    "documents" or "discovery" => PresentationJson(new Page<ContentDocumentDto>([Document(Id(n, 0)), Document(Id(n, 1))], cursor, null), PlatformJsonContext.Default.DocumentPage),
                    "correction-proposals" => PresentationJson(new Page<KnowledgeCorrectionProposalDto>([Correction(Id(n, 0)), Correction(Id(n, 1))], cursor, null), PlatformJsonContext.Default.KnowledgeCorrectionPage),
                    "translations" => PresentationJson(new Page<TranslationReviewDto>([new(Id(n, 0), target, actor, 7, "fr", "First", "", "", "human", "pending", 1), new(Id(n, 1), target, actor, 7, "de", "Second", "", "", "human", "pending", 1)], cursor, null), PlatformJsonContext.Default.TranslationReviewPage),
                    "captions" => PresentationJson(new Page<CaptionReviewDto>([new(Id(n, 0), target, actor, "en", "First", "human", "pending", 7, 1), new(Id(n, 1), target, actor, "fr", "Second", "human", "pending", 7, 1)], cursor, null), PlatformJsonContext.Default.CaptionReviewPage),
                    "reports" => PresentationJson(new Page<ReportDto>([new(Id(n, 0), actor, "document", target, "First", "", "pending", ConnectedReadTime, 1), new(Id(n, 1), actor, "document", target, "Second", "", "pending", ConnectedReadTime, 1)], cursor, null), PlatformJsonContext.Default.ReportPage),
                    "listings" => PresentationJson(new Page<ListingDto>([new() { Id = Id(n, 0), Title = "First", Revision = 1 }, new() { Id = Id(n, 1), Title = "Second", Revision = 1 }], cursor, null), PlatformJsonContext.Default.ListingPage),
                    "places" => PresentationJson(new Page<PlaceDto>([new() { Id = Id(n, 0), Name = "First", Revision = 1 }, new() { Id = Id(n, 1), Name = "Second", Revision = 1 }], cursor, null), PlatformJsonContext.Default.PlacePage),
                    _ => PresentationJson(new Page<GuardianVerificationDto>([Verification(Id(n, 0)), Verification(Id(n, 1))], cursor, null), PlatformJsonContext.Default.GuardianVerificationPage)
                };
                return Rows(vm, () => vm.RefreshCommand.ExecuteAsync(null), $"/api/v1/{area}/moderation/{queue}", () => vm.Rows, x => x.Id.ToString(), Page,
                    () => vm.MoreCommand.ExecuteAsync(null), () => vm.HasMore, () => { var old = vm.Queue; vm.Queue = vm.Queues.First(x => x.Id != queue); vm.Queue = old; });
            }
            if (name is "moderation-contributions" or "discovery-contributions")
            {
                var queue = name == "moderation-contributions" ? "documents" : "discovery"; vm.Queue = vm.Queues.Single(x => x.Id == queue);
                var basis = Document(target) with { ContributionsNextCursor = "credits-next" };
                http.Route = (_, _) => Task.FromResult(PresentationJson(new Page<ContentDocumentDto>([basis], null, null), PlatformJsonContext.Default.DocumentPage));
                try { await vm.RefreshCommand.ExecuteAsync(null); vm.Selected = vm.Rows.Single(); }
                catch (Exception error) { var cleanup = new PresentationCleanup(error); cleanup.Attempt(vm.Dispose); cleanup.ThrowIfFailed(); throw; }
                finally { http.Route = null; }
                return new(vm) { Read = () => vm.MoreContributionsCommand.ExecuteAsync(null), Matches = r => At(r, queue == "documents" ? $"/api/v1/content/moderation/documents/{target:D}/contributions" : $"/api/v1/content/documents/{target:D}/contributions"),
                    Reply = (n, c) => PresentationJson(new Page<PublicationContributionDto>([Credit(n, 0), Credit(n, 1)], c, null), PlatformJsonContext.Default.PublicationContributionPage), Collection = () => vm.SelectedContributions,
                    Values = () => vm.SelectedContributions.Select(x => x.AppliedRevision.ToString()).ToArray(), Expected = n => [(2 + n * 2).ToString(), (3 + n * 2).ToString()],
                    InputAba = () => { var old = vm.Selected; vm.Selected = old! with { Id = other }; vm.Selected = old; },
                    AssertCurrent = () => Assert.All(vm.SelectedContributions, x => Assert.Equal("", x.ChangeNote)) };
            }
            var selectedKind = name == "guardian-detail" ? "guardian-verifications" : name == "listing-review" ? "listings" : "translations";
            vm.Selected = new(target, selectedKind, 7, "Selected", "Body", "pending", []) { DocumentId = other, SourceRevision = 7 };
            Action selectedAba = () => { var old = vm.Selected; vm.Selected = old! with { Id = Guid.NewGuid() }; vm.Selected = old; };
            if (name == "guardian-detail") return new(vm) { Read = () => vm.LoadGuardianDetailCommand.ExecuteAsync(null), Matches = r => At(r, $"/api/v1/identity/moderation/guardian-verifications/{target:D}"),
                Reply = (n, _) => PresentationJson(new GuardianVerificationDetailDto(Verification(target), actor, Id(n, 0).ToString(), null, "IN", other), PlatformJsonContext.Default.GuardianVerificationDetailDto),
                Values = () => vm.GuardianDetail is { } detail ? [detail.DisplayName] : [], Expected = n => [Id(n, 0).ToString()], InputAba = selectedAba };
            if (name == "original-source") return new(vm) { Read = () => vm.LoadOriginalSourceCommand.ExecuteAsync(null), Matches = r => At(r, $"/api/v1/content/documents/{other:D}"),
                Reply = (n, _) => PresentationJson(Document(other) with { Title = Id(n, 0).ToString() }, PlatformJsonContext.Default.ContentDocumentDto),
                Values = () => ids.Where(id => vm.OriginalSource.Contains(id.ToString(), StringComparison.Ordinal)).Select(id => id.ToString()).ToArray(), Expected = n => [Id(n, 0).ToString()], InputAba = selectedAba };
            return Rows(vm, () => vm.LoadListingEligibilityCommand.ExecuteAsync(null), $"/api/v1/app-services/listings/{target:D}/eligibility", () => vm.ListingProof, x => x.Evidence.Id.ToString(),
                (n, _) => PresentationJson(new ListingEligibilityDto(target, 7, "review", "Reason", null, null, [], [new(Id(n, 0), "origin", other, "First", ConnectedReadTime, null), new(Id(n, 1), "origin", other, "Second", ConnectedReadTime, null)], []), PlatformJsonContext.Default.ListingEligibilityDto), aba: selectedAba);
        }
        if (name == "weather")
        {
            var vm = new WeatherViewModel(session);
            return new(vm) { Read = () => vm.CheckAvailabilityCommand.ExecuteAsync(null), Matches = r => At(r, "/api/v1/app-services/weather/availability"),
                Reply = (n, _) => PresentationJson(new WeatherAvailabilityDto(false, "unavailable", Id(n, 0).ToString()), PlatformJsonContext.Default.WeatherAvailabilityDto),
                Values = () => vm.Availability is { } value ? [value.Message] : [], Expected = n => [Id(n, 0).ToString()],
                AssertCurrent = () => { Assert.False(vm.Availability!.Available); Assert.Null(vm.Forecast); } };
        }
        if (name is "action-history" or "history-receipt" or "action-receipt")
        {
            var vm = new ActionReviewViewModel(session);
            if (name == "action-history") return new(vm)
            {
                Read = () => vm.LoadHistoryCommand.ExecuteAsync(null), Matches = r => At(r, "/api/v1/app-services/actions"),
                Reply = (n, c) => PresentationJson(new Page<ActionReceiptDto>([Receipt(Id(n, 0), Id(n, 0)), Receipt(Id(n, 1), Id(n, 1))], c, null), PlatformJsonContext.Default.ActionReceiptPage),
                ImmutableRows = () => vm.History, Values = () => vm.History.Select(x => x.Receipt.ActionId.ToString()).ToArray(), Expected = Expected,
                More = () => vm.MoreHistoryCommand.ExecuteAsync(null), HasMore = () => vm.HasMoreHistory
            };
            if (name == "history-receipt")
            {
                var previousRoute = http.Route;
                try
                {
                    http.Route = (request, _) => At(request, "/api/v1/app-services/actions")
                        ? Task.FromResult(PresentationJson(new Page<ActionReceiptDto>([Receipt(other, target)], null, null), PlatformJsonContext.Default.ActionReceiptPage)) : null;
                    await vm.LoadHistoryCommand.ExecuteAsync(null);
                }
                finally { http.Route = previousRoute; }
                var row = Assert.Single(vm.History); vm.SelectedHistory = row;
                return new(vm) { Read = () => vm.CheckHistoryReceiptCommand.ExecuteAsync(null), Matches = r => At(r, $"/api/v1/app-services/actions/{target:D}/receipt"),
                    Reply = (n, _) => PresentationJson(Receipt(Id(n, 0), target), PlatformJsonContext.Default.ActionReceiptDto), ImmutableRows = () => vm.History,
                    Values = () => vm.History.Select(x => x.Receipt.Id.ToString()).ToArray(), Expected = n => [Id(n, 0).ToString()],
                    InputAba = () => { var old = vm.SelectedHistory; vm.SelectedHistory = null; vm.SelectedHistory = old; } };
            }
            var preparation = new PreparedActionDto { Id = target, OwnerProfileId = actor, CapabilityId = "fixture.read-only", Summary = "Synthetic retained review", PayloadSha256 = new('a', 64), Arguments = JsonSerializer.SerializeToElement(new Dictionary<string, string>()), ApprovalToken = "synthetic-never-executed", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) };
            vm.Present("app-services", preparation); var draft = vm.CaptureDraft(); draft["attempted"] = true; vm.RestoreDraft(draft);
            return new(vm) { Read = () => vm.CheckReceiptCommand.ExecuteAsync(null), Matches = r => At(r, $"/api/v1/app-services/actions/{target:D}/receipt"),
                Reply = (n, _) => PresentationJson(Receipt(Id(n, 0), target), PlatformJsonContext.Default.ActionReceiptDto), Values = () => vm.Receipt is { Id: var id } && id != Guid.Empty ? [id.ToString()] : [], Expected = n => [Id(n, 0).ToString()],
                AssertCurrent = () => { Assert.False(vm.CanApprove); Assert.Equal("pending", vm.Receipt!.Status); } };
        }
        throw new ArgumentException(name);
    }

    private static void GrantConnectedReadPolicies(CloudSessionViewModel session)
    {
        session.Account = session.Account! with { Permissions = ["platform.moderate", "family.verify"],
            FamilyPolicy = session.Account!.FamilyPolicy with { CanMessage = true } };
    }
    private static void RouteConnectedRead(Gateway http, ConnectedReadCase probe, Func<Task<HttpResponseMessage>> response, Action sent)
    {
        http.Route = (request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            if (probe.Matches(request)) { sent(); return response(); }
            var auxiliary = probe.Auxiliary(request); Assert.NotNull(auxiliary); return Task.FromResult(auxiliary!);
        };
    }

    [AvaloniaTheory, MemberData(nameof(ConnectedReadCases))]
    public async Task ConnectedReadCurrentTypedResponsePublishesOnlyThroughItsRealPublicCommand(string name)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync(name, session, review, http);
        var calls = 0; RouteConnectedRead(http, probe, () => Task.FromResult(probe.Reply(0, null)), () => calls++);
        var original = probe.Read(); await original;
        Assert.True(original.IsCompletedSuccessfully); Assert.Equal(1, calls); Assert.Equal(probe.Expected(0), probe.Values());
        Assert.False(probe.Feature.IsBusy); probe.AssertCurrent?.Invoke(); Assert.Equal(0, http.RunRequests); Assert.False(review.IsOpen);
    }

    [AvaloniaTheory, MemberData(nameof(ConnectedReadActorCases))]
    public async Task ConnectedReadDirectActorAbaDoesNotPublishEvenWhenTheContextTokenNeverChanged(string name, bool accountAba)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync(name, session, review, http);
        var before = probe.Values(); var moreBefore = probe.HasMore?.Invoke(); var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        RouteConnectedRead(http, probe, () => response.Task, () => entered.TrySetResult()); var original = probe.Read(); Exception? first = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var actor = session.CurrentProfile; var version = session.ContextVersion;
            if (accountAba) { var account = session.Account!; session.Account = account with { DisplayName = "Another actual account receiver" }; session.Account = account; }
            else { session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor; }
            Assert.Equal(version, session.ContextVersion); probe.Feature.Status = "later actor warning";
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(probe.Reply(0, "latecursor")); await SettleReadTasks(first, () => { }, original); }
        Assert.Equal(before, probe.Values()); Assert.Equal("later actor warning", probe.Feature.Status); Assert.False(probe.Feature.IsBusy);
        Assert.Equal(moreBefore, probe.HasMore?.Invoke());
    }

    [AvaloniaTheory, MemberData(nameof(ConnectedReadBusyCases))]
    public async Task ConnectedReadBusyChangingOrChangedCannotRetargetTheOriginalRequest(string name, bool changed)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync(name, session, review, http);
        var calls = 0; var switched = false; RouteConnectedRead(http, probe, () => Task.FromResult(probe.Reply(0, null)), () => calls++);
        void Switch(string? property)
        {
            if (switched || property != nameof(probe.Feature.IsBusy) || changed && !probe.Feature.IsBusy) return;
            switched = true; session.ProfileChoice = session.Profiles[1]; probe.Feature.Status = "new context";
        }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed) Switch(e.PropertyName); };
        PropertyChangedEventHandler changedHandler = (_, e) => { if (changed) Switch(e.PropertyName); };
        probe.Feature.PropertyChanging += changing; probe.Feature.PropertyChanged += changedHandler;
        try { await probe.Read(); }
        finally { probe.Feature.PropertyChanging -= changing; probe.Feature.PropertyChanged -= changedHandler; }
        Assert.True(switched); Assert.Equal(0, calls); Assert.False(probe.Feature.IsBusy); Assert.Equal("new context", probe.Feature.Status);
    }

    [AvaloniaTheory, MemberData(nameof(ConnectedReadCollectionCases))]
    public async Task ConnectedReadTwoListenersCannotRepopulateTheNewPrivateViewAfterResetAddOrReplace(string name, bool onItem)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync(name, session, review, http);
        if (probe.ImmutableRows is { } immutableRows)
        {
            // Preserve these existing case IDs as real before/after immutable-root handovers.
            // No collection event is synthesized for a readonly result.
            var oldRows = immutableRows(); var switchedHistory = false; var borrowedHistory = 0;
            void SwitchHistory(string? property)
            {
                if (switchedHistory || property != probe.ImmutableProperty) return;
                switchedHistory = true; session.ProfileChoice = session.Profiles[1]; probe.Feature.Status = "new private view";
            }
            PropertyChangingEventHandler firstChanging = (_, e) => { if (!onItem) SwitchHistory(e.PropertyName); };
            PropertyChangingEventHandler secondChanging = (_, e) => { if (!onItem && e.PropertyName == probe.ImmutableProperty) borrowedHistory++; };
            PropertyChangedEventHandler firstChanged = (_, e) => { if (onItem) SwitchHistory(e.PropertyName); };
            PropertyChangedEventHandler secondChanged = (_, e) => { if (onItem && e.PropertyName == probe.ImmutableProperty) borrowedHistory++; };
            probe.Feature.PropertyChanging += firstChanging; probe.Feature.PropertyChanging += secondChanging;
            probe.Feature.PropertyChanged += firstChanged; probe.Feature.PropertyChanged += secondChanged;
            RouteConnectedRead(http, probe, () => Task.FromResult(probe.Reply(0, null)), () => { });
            try { await probe.Read(); }
            finally
            {
                probe.Feature.PropertyChanging -= firstChanging; probe.Feature.PropertyChanging -= secondChanging;
                probe.Feature.PropertyChanged -= firstChanged; probe.Feature.PropertyChanged -= secondChanged;
            }
            Assert.True(switchedHistory); Assert.True(borrowedHistory > 0); Assert.NotSame(oldRows, immutableRows());
            Assert.Empty(probe.Values()); Assert.Equal("new private view", probe.Feature.Status); Assert.False(probe.Feature.IsBusy);
            return;
        }
        var old = probe.Collection!(); var switched = false; var secondCallbacks = 0;
        RouteConnectedRead(http, probe, () => Task.FromResult(probe.Reply(0, null)), () => { });
        // Inspect/receipt replace-only and append-only reads have no Reset; their first item event is the destructive boundary.
        var resetExists = name is not ("ingestion-inspect" or "history-receipt" or "document-contributions" or "translation-metadata" or "moderation-contributions" or "discovery-contributions");
        NotifyCollectionChangedEventHandler switchActor = (_, e) =>
        {
            if (switched || (onItem || !resetExists ? e.Action is not (NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Replace) : e.Action != NotifyCollectionChangedAction.Reset)) return;
            switched = true; session.ProfileChoice = session.Profiles[1]; probe.Feature.Status = "new private view";
        };
        NotifyCollectionChangedEventHandler borrowed = (_, _) => secondCallbacks++;
        old.CollectionChanged += switchActor; old.CollectionChanged += borrowed;
        try { await probe.Read(); }
        finally { old.CollectionChanged -= switchActor; old.CollectionChanged -= borrowed; }
        Assert.True(switched); Assert.True(secondCallbacks > 0); Assert.NotSame(old, probe.Collection!());
        Assert.Empty(probe.Values()); Assert.Equal("new private view", probe.Feature.Status); Assert.False(probe.Feature.IsBusy);
    }

    [AvaloniaTheory, MemberData(nameof(ConnectedReadCases))]
    public async Task ConnectedReadExplicitPrivateClearWhilePendingRetiresItsActualTargets(string name)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync(name, session, review, http);
        var old = probe.ImmutableRows?.Invoke() ?? probe.Collection?.Invoke(); var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        RouteConnectedRead(http, probe, () => response.Task, () => entered.TrySetResult()); var original = probe.Read(); Exception? first = null;
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); probe.Feature.ClearPrivateContext(); probe.Feature.Status = "cleared by owner"; }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(probe.Reply(0, null)); await SettleReadTasks(first, () => { }, original); }
        if (old is not null) Assert.NotSame(old, probe.ImmutableRows?.Invoke() ?? probe.Collection!());
        Assert.Empty(probe.Values()); Assert.Equal("cleared by owner", probe.Feature.Status); Assert.False(probe.Feature.IsBusy);
    }

    public static IEnumerable<object[]> ConnectedReadInputCases() => new[]
    {
        "people-find", "guardian-actions", "channels", "groups", "edit-post", "posts", "messages", "market", "haven", "market-drafts", "haven-drafts",
        "documents", "document-drafts", "revisions", "document-contributions", "translation-metadata", "translations", "picker", "ingestion-inspect",
        "queue-documents", "queue-discovery", "queue-correction-proposals", "queue-translations", "queue-captions", "queue-reports", "queue-listings", "queue-places", "queue-guardian-verifications",
        "moderation-contributions", "discovery-contributions", "guardian-detail", "original-source", "listing-review", "proof-status", "history-receipt"
    }.Select(name => new object[] { name });

    [AvaloniaTheory, MemberData(nameof(ConnectedReadInputCases))]
    public async Task ConnectedReadOriginalQueryOrTargetAbaCannotPublishAPendingResponse(string name)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync(name, session, review, http);
        Assert.NotNull(probe.InputAba); var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        RouteConnectedRead(http, probe, () => response.Task, () => entered.TrySetResult()); var original = probe.Read(); Exception? first = null; string[]? afterInput = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            probe.InputAba!(); afterInput = probe.Values(); probe.Feature.Status = "later input warning";
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(probe.Reply(0, null)); await SettleReadTasks(first, () => { }, original); }
        Assert.Equal(afterInput, probe.Values()); Assert.Equal("later input warning", probe.Feature.Status); Assert.False(probe.Feature.IsBusy);
    }

    public static IEnumerable<object[]> ConnectedReadScalarCases() => new (string Name, string Property)[]
    {
        ("people-find", "PublicProfile"), ("people-open", "PublicProfile"), ("channels", "Group"), ("edit-post", "PostBody"),
        ("ingestion-inspect", "Selected"), ("guardian-detail", "GuardianDetail"), ("original-source", "OriginalSource"),
        ("weather", "Availability"), ("history-receipt", "SelectedHistory"), ("action-receipt", "Receipt"),
        ("listing-review", "ListingEligibility"), ("proof-status", "UploadedProof"), ("translations", "SelectedTranslation")
    }.SelectMany(row => new[] { new object[] { row.Name, row.Property, false }, new object[] { row.Name, row.Property, true } });

    [AvaloniaTheory, MemberData(nameof(ConnectedReadScalarCases))]
    public async Task ConnectedReadScalarChangingAndChangedRespectTheActualNewPrivateOwner(string name, string property, bool after)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync(name, session, review, http);
        var switched = false; RouteConnectedRead(http, probe, () => Task.FromResult(probe.Reply(0, null)), () => { });
        void Switch(string? actual)
        { if (switched || actual != property) return; switched = true; session.ProfileChoice = session.Profiles[1]; probe.Feature.Status = "new scalar owner"; }
        PropertyChangingEventHandler changing = (_, e) => { if (!after) Switch(e.PropertyName); };
        PropertyChangedEventHandler changed = (_, e) => { if (after) Switch(e.PropertyName); };
        probe.Feature.PropertyChanging += changing; probe.Feature.PropertyChanged += changed;
        try { await probe.Read(); }
        finally { probe.Feature.PropertyChanging -= changing; probe.Feature.PropertyChanged -= changed; }
        Assert.True(switched); Assert.Empty(probe.Values()); Assert.Equal("new scalar owner", probe.Feature.Status); Assert.False(probe.Feature.IsBusy);
    }

    public static IEnumerable<object[]> ConnectedReadPagingCases() => new[]
    {
        "projects", "groups", "post-drafts", "posts", "conversations", "messages", "market", "haven", "market-drafts", "haven-drafts",
        "market-enquiries", "haven-enquiries", "documents", "document-drafts", "corrections", "ingestion-proposals", "action-history",
        "queue-documents", "queue-discovery", "queue-correction-proposals", "queue-translations", "queue-captions", "queue-reports", "queue-listings", "queue-places", "queue-guardian-verifications"
    }.Select(name => new object[] { name });

    [AvaloniaTheory, MemberData(nameof(ConnectedReadPagingCases))]
    public async Task ConnectedReadCurrentPaginationKeepsBothActualPagesAndOriginalCursor(string name)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync(name, session, review, http);
        Assert.NotNull(probe.More); Assert.NotNull(probe.HasMore); var calls = 0;
        http.Route = (request, _) =>
        {
            Assert.True(probe.Matches(request)); Assert.Equal(HttpMethod.Get, request.Method);
            if (calls == 1) Assert.Contains("cursor=next", request.RequestUri!.Query);
            if (name is "market-drafts" or "haven-drafts") Assert.Contains("drafts=true", request.RequestUri!.Query);
            return Task.FromResult(probe.Reply(calls++, calls == 1 ? "next" : null));
        };
        await probe.Read(); Assert.True(probe.HasMore!()); Assert.Equal(probe.Expected(0), probe.Values());
        await probe.More!(); Assert.False(probe.HasMore!()); Assert.Equal(2, calls);
        Assert.Equal(probe.Expected(0).Concat(probe.Expected(1)).Order(StringComparer.Ordinal), probe.Values().Order(StringComparer.Ordinal));
        Assert.False(probe.Feature.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData("projects")] [InlineData("picker")] [InlineData("weather")] [InlineData("documents")]
    public async Task ConnectedReadOlderBusyRetirementCannotReleaseTheNewerOriginalRequest(string name)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync(name, session, review, http);
        var firstEntered = PresentationSignal(); var nextEntered = PresentationSignal(); var firstResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var nextResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0; Task? newer = null; var started = false;
        RouteConnectedRead(http, probe, () => calls == 1 ? firstResponse.Task : nextResponse.Task,
            () => { if (++calls == 1) firstEntered.TrySetResult(); else nextEntered.TrySetResult(); });
        PropertyChangedEventHandler retire = (_, e) =>
        { if (!started && e.PropertyName == nameof(probe.Feature.IsBusy) && !probe.Feature.IsBusy) { started = true; newer = probe.Read(); } };
        probe.Feature.PropertyChanged += retire; var original = probe.Read(); Exception? first = null;
        try
        {
            await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            firstResponse.TrySetResult(probe.Reply(0, null));
            await nextEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await original.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.NotNull(newer); Assert.False(newer.IsCompleted); Assert.True(probe.Feature.IsBusy); Assert.Equal(probe.Expected(0), probe.Values());
        }
        catch (Exception error) { first = error; }
        finally
        {
            if (!firstResponse.Task.IsCompleted) firstResponse.TrySetResult(probe.Reply(0, null));
            nextResponse.TrySetResult(probe.Reply(1, null));
            await SettleReadTasks(first, () => probe.Feature.PropertyChanged -= retire, original, newer);
        }
        Assert.Equal(probe.Expected(1), probe.Values()); Assert.False(probe.Feature.IsBusy); Assert.Equal(2, calls);
    }

    [AvaloniaTheory]
    [InlineData("projects")] [InlineData("picker")] [InlineData("weather")] [InlineData("documents")]
    public async Task ConnectedReadBusyEntryAndRetirementKeepTheOriginalOrderedFailures(string name)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync(name, session, review, http);
        var opening = new IOException("Original opening observer"); var retiring = new IOException("Original retirement observer"); var entered = false; var calls = 0;
        RouteConnectedRead(http, probe, () => Task.FromResult(probe.Reply(0, null)), () => calls++);
        PropertyChangedEventHandler changed = (_, e) => { if (e.PropertyName == nameof(probe.Feature.IsBusy) && probe.Feature.IsBusy) { entered = true; throw opening; } };
        PropertyChangingEventHandler changing = (_, e) => { if (entered && e.PropertyName == nameof(probe.Feature.IsBusy) && probe.Feature.IsBusy) throw retiring; };
        probe.Feature.PropertyChanged += changed; probe.Feature.PropertyChanging += changing;
        try
        {
            var original = probe.Read(); var failure = await Assert.ThrowsAsync<AggregateException>(() => original);
            Assert.Same(opening, failure.InnerExceptions[0]); Assert.Same(retiring, failure.InnerExceptions[1]); Assert.Equal(2, failure.InnerExceptions.Count);
        }
        finally { probe.Feature.PropertyChanged -= changed; probe.Feature.PropertyChanging -= changing; }
        Assert.Equal(0, calls); Assert.False(probe.Feature.IsBusy);
    }

    [AvaloniaTheory, MemberData(nameof(ConnectedReadCases))]
    public async Task ConnectedReadDisposedOriginalCannotPublishTheReturnedResponse(string name)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync(name, session, review, http);
        var before = probe.Values(); var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        RouteConnectedRead(http, probe, () => response.Task, () => entered.TrySetResult()); var original = probe.Read(); Exception? first = null;
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); probe.Feature.Dispose(); }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(probe.Reply(0, null)); await SettleReadTasks(first, () => { }, original); }
        Assert.Equal(before, probe.Values()); Assert.True(original.IsCompleted);
    }

    [AvaloniaTheory]
    [InlineData("people-find")] [InlineData("people-open")] [InlineData("channels")]
    [InlineData("groups")] [InlineData("posts")] [InlineData("market")] [InlineData("haven")] [InlineData("documents")] [InlineData("picker")]
    public async Task ConnectedReadPublicDiscoveryStillWorksWithoutAPrivateAccountOrReadyPrivateContext(string name)
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = new CloudSessionViewModel(new Authorization(clock), Path.Combine(_directory, "anonymous-read-" + Guid.NewGuid().ToString("N") + ".json"),
            uri => new HttpClient(http) { BaseAddress = uri }, clock)
        { Gateway = "https://gateway.example/", Issuer = "https://gateway.example", ClientId = "native", RedirectUri = "http://127.0.0.1:54123/oauth/callback" };
        await session.ConfigureCommand.ExecuteAsync(null);
        EventHandler failReadiness = (_, _) => throw new IOException("Synthetic private readiness observer"); session.ContextChanged += failReadiness;
        try { await session.SignOutCommand.ExecuteAsync(null); } catch (IOException) { } finally { session.ContextChanged -= failReadiness; }
        Assert.Null(session.Account); Assert.Null(session.CurrentProfile); Assert.False(session.IsContextReady); Assert.False(session.IsChangingContext);
        // The scenario's DTO actor is synthetic transport data; no session account/profile is installed.
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync(name, session, review, http);
        var calls = 0; RouteConnectedRead(http, probe, () => Task.FromResult(probe.Reply(0, null)), () => calls++);
        await probe.Read(); Assert.Equal(1, calls); Assert.Equal(probe.Expected(0), probe.Values()); Assert.False(probe.Feature.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData("document-contributions", HttpStatusCode.Conflict)] [InlineData("document-contributions", HttpStatusCode.Forbidden)]
    [InlineData("moderation-contributions", HttpStatusCode.NotFound)] [InlineData("discovery-contributions", HttpStatusCode.Unauthorized)]
    public async Task ConnectedReadDeniedCreditPageCannotClearANewerActualProfile(string name, HttpStatusCode denial)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync(name, session, review, http);
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        RouteConnectedRead(http, probe, () => response.Task, () => entered.TrySetResult()); var original = probe.Read(); Exception? first = null;
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); session.ProfileChoice = session.Profiles[1]; probe.Feature.Status = "current denial warning"; }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(new HttpResponseMessage(denial)); await SettleReadTasks(first, () => { }, original); }
        Assert.Empty(probe.Values()); Assert.Equal("current denial warning", probe.Feature.Status); Assert.False(probe.Feature.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData("projects")] [InlineData("people-find")] [InlineData("family")] [InlineData("groups")] [InlineData("posts")]
    [InlineData("market")] [InlineData("haven")] [InlineData("documents")] [InlineData("picker")]
    [InlineData("ingestion-proposals")] [InlineData("queue-documents")] [InlineData("weather")] [InlineData("action-history")]
    public async Task ConnectedReadStatusChangingCannotOverwriteAReentrantCurrentWarning(string name)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync(name, session, review, http);
        var changed = false; RouteConnectedRead(http, probe, () => Task.FromResult(probe.Reply(0, null)), () => { });
        PropertyChangingEventHandler observer = (_, e) =>
        {
            if (changed || e.PropertyName != nameof(probe.Feature.Status)) return;
            changed = true; session.ProfileChoice = session.Profiles[1]; probe.Feature.Status = "current status owner";
        };
        probe.Feature.PropertyChanging += observer;
        try { await probe.Read(); } finally { probe.Feature.PropertyChanging -= observer; }
        Assert.True(changed); Assert.Equal("current status owner", probe.Feature.Status); Assert.Empty(probe.Values()); Assert.False(probe.Feature.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedReadPrivateRetirementCommitsFreshCollectionDespiteItsBorrowedNotificationFailure(bool changedEvent)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync("members", session, review, http);
        RouteConnectedRead(http, probe, () => Task.FromResult(probe.Reply(0, null)), () => { }); await probe.Read();
        var old = probe.Collection!(); var failure = new IOException("Original Members property observer");
        PropertyChangingEventHandler changing = (_, e) => { if (!changedEvent && e.PropertyName == "Members") throw failure; };
        PropertyChangedEventHandler changed = (_, e) => { if (changedEvent && e.PropertyName == "Members") throw failure; };
        probe.Feature.PropertyChanging += changing; probe.Feature.PropertyChanged += changed;
        try { Assert.Same(failure, Assert.Throws<IOException>(probe.Feature.ClearPrivateContext)); }
        finally { probe.Feature.PropertyChanging -= changing; probe.Feature.PropertyChanged -= changed; }
        Assert.NotSame(old, probe.Collection!()); Assert.Empty(probe.Values());
    }

    [AvaloniaTheory]
    [InlineData("pending", false)] [InlineData("pending", true)] [InlineData("reset", false)] [InlineData("reset", true)] [InlineData("add", false)] [InlineData("add", true)]
    public async Task ConnectedGroupDestructiveRefreshNeverSamplesALaterSelectionOrItsAba(string phase, bool aba)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var vm = GroveEditor(session, review);
        var originalGroup = GroveGroup(session, "Original"); var later = GroveGroup(session, "Later");
        vm.Group = originalGroup; var received = new[] { originalGroup with { Revision = originalGroup.Revision + 1 }, GroveGroup(session, "Received second") };
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var selected = false;
        http.Route = (_, _) => { entered.TrySetResult(); return response.Task; };
        void Select()
        { if (selected) return; selected = true; vm.Group = later; if (aba) vm.Group = originalGroup; vm.Status = "later group choice"; }
        NotifyCollectionChangedEventHandler select = (_, e) =>
        { if (phase == "reset" && e.Action == NotifyCollectionChangedAction.Reset || phase == "add" && e.Action == NotifyCollectionChangedAction.Add) Select(); };
        var old = vm.Groups; old.CollectionChanged += select; var original = vm.RefreshAsync(); Exception? first = null;
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); if (phase == "pending") Select(); }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetResult(PresentationJson(new Page<GroupDto>(received, "must-not-publish", null), PlatformJsonContext.Default.GroupPage));
            await SettleReadTasks(first, () => old.CollectionChanged -= select, original);
        }
        Assert.True(selected); Assert.Same(aba ? originalGroup : later, vm.Group); Assert.Equal("later group choice", vm.Status);
        Assert.False(vm.HasMoreGroups); Assert.DoesNotContain(received[1], vm.Groups); Assert.False(vm.IsBusy);
    }

    [AvaloniaFact]
    public async Task ConnectedGroupRefreshOwnedNullAndOrdinaryBindingNullStillRestoreTheActualReceivedGroup()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var vm = GroveEditor(session, review);
        var old = GroveGroup(session, "Original"); vm.Group = old; var fresh = old with { Revision = old.Revision + 1, Name = "Fresh original" }; var resets = 0;
        http.Route = (_, _) => Task.FromResult(PresentationJson(new Page<GroupDto>([fresh], null, null), PlatformJsonContext.Default.GroupPage));
        NotifyCollectionChangedEventHandler binding = (_, e) =>
        { if (e.Action == NotifyCollectionChangedAction.Reset) { resets++; Assert.Null(vm.Group); vm.Group = null; } };
        vm.Groups.CollectionChanged += binding;
        try { await vm.RefreshAsync(); } finally { vm.Groups.CollectionChanged -= binding; }
        Assert.Equal(1, resets); var received = Assert.Single(vm.Groups); Assert.Equal(fresh.Id, received.Id); Assert.Equal(fresh.Name, received.Name);
        Assert.Same(received, vm.Group); Assert.Equal(fresh.Revision, vm.Group!.Revision); Assert.False(vm.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedChannelsCurrentAppendAndDraftFollowupReachTheOriginalTypedChannelPage(bool editDraft)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var vm = GroveEditor(session, review);
        var group = GroveGroup(session, "Paged group"); var preview = new ChannelDto(Guid.NewGuid(), group.Id, "Preview", "", 7);
        var target = new ChannelDto(Guid.NewGuid(), group.Id, "Followup", "", 7); group = group with { Revision = 7, Channels = [preview], ChannelsNextCursor = "channel-next" };
        vm.Group = group;
        if (editDraft) vm.SelectedDraft = new(Guid.NewGuid(), group.Id, target.Id, session.CurrentProfile!.Id, "Exact saved draft", "en", null, 7, ConnectedReadTime, "draft");
        var calls = 0;
        http.Route = (request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method); calls++;
            if (request.RequestUri!.AbsolutePath == $"/api/v1/community/groups/{group.Id:D}")
            { Assert.True(editDraft); return Task.FromResult(PresentationJson(group, PlatformJsonContext.Default.GroupDto)); }
            Assert.Equal($"/api/v1/community/groups/{group.Id:D}/channels", request.RequestUri.AbsolutePath); Assert.Contains("cursor=channel-next", request.RequestUri.Query); Assert.Contains("expectedRevision=7", request.RequestUri.Query);
            return Task.FromResult(PresentationJson(new Page<ChannelDto>([target], null, null), PlatformJsonContext.Default.ChannelPage));
        };
        if (editDraft) await vm.EditDraftCommand.ExecuteAsync(null); else await vm.MoreChannelsCommand.ExecuteAsync(null);
        Assert.Equal(editDraft ? 2 : 1, calls); Assert.Equal(new[] { preview.Id, target.Id }, vm.Channels.Select(x => x.Id)); Assert.False(vm.HasMoreChannels);
        Assert.Equal(editDraft ? target.Id : preview.Id, vm.Channel!.Id); if (editDraft) Assert.Equal("Exact saved draft", vm.PostBody); Assert.False(vm.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedListingEvidenceReadOwnsNullResetAndRetiresOldRowsAfterALaterChoice(bool useSelectionReset)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync("listing-review", session, review, http);
        var vm = Assert.IsType<ModerationViewModel>(probe.Feature); ListingProofReviewChoice? later = null; var selected = false;
        NotifyCollectionChangedEventHandler binding = (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset) vm.SelectedListingProof = null;
            if (useSelectionReset || selected || e.Action != NotifyCollectionChangedAction.Add) return;
            selected = true; later = vm.ListingProof[0]; vm.SelectedListingProof = later;
        };
        vm.ListingProof.CollectionChanged += binding; RouteConnectedRead(http, probe, () => Task.FromResult(probe.Reply(0, null)), () => { });
        try { await probe.Read(); } finally { vm.ListingProof.CollectionChanged -= binding; }
        if (useSelectionReset) { Assert.Equal(probe.Expected(0), probe.Values()); Assert.Null(vm.SelectedListingProof); }
        else { Assert.Equal(probe.Expected(0).Take(1), probe.Values()); Assert.Same(later, vm.SelectedListingProof); }
        Assert.False(vm.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedEnquiryReadKeepsExactDeliveryReceiptAndStopsAfterOriginalActorRetires(bool retireDuringAcknowledgement)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        session.Account = session.Account! with { FamilyPolicy = session.Account!.FamilyPolicy with { CanTrade = true } };
        session.CurrentProfile = session.CurrentProfile! with { CountryCode = "IN" };
        using var review = new ActionReviewViewModel(session); using var vm = MarketEditor(session, review);
        var received = new[]
        {
            new EnquiryDto(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), session.CurrentProfile!.Id, "First immutable enquiry", "sent", ConnectedReadTime) { MessageSha256 = new('a', 64) },
            new EnquiryDto(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), session.CurrentProfile!.Id, "Second immutable enquiry", "sent", ConnectedReadTime) { MessageSha256 = new('b', 64) }
        };
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var posts = new List<Guid>();
        http.Route = (request, _) =>
        {
            if (request.Method == HttpMethod.Get)
            { Assert.Equal("/api/v1/app-services/enquiries", request.RequestUri!.AbsolutePath); return Task.FromResult(PresentationJson(new Page<EnquiryDto>(received, null, null), PlatformJsonContext.Default.EnquiryPage)); }
            Assert.Equal(HttpMethod.Post, request.Method);
            var row = received.Single(item => request.RequestUri!.AbsolutePath == $"/api/v1/app-services/enquiries/{item.Id:D}/delivery");
            posts.Add(row.Id);
            if (retireDuringAcknowledgement) { entered.TrySetResult(); return response.Task; }
            return Task.FromResult(PresentationJson(row with { Status = "delivered", DeliveredAtUtc = ConnectedReadTime.AddMinutes(1) }, PlatformJsonContext.Default.EnquiryDto));
        };
        var original = vm.LoadEnquiriesCommand.ExecuteAsync(null); Exception? first = null;
        try
        {
            if (retireDuringAcknowledgement)
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                session.ProfileChoice = session.Profiles[1]; vm.Status = "new enquiry owner";
            }
        }
        catch (Exception error) { first = error; }
        finally
        {
            if (retireDuringAcknowledgement) response.TrySetResult(PresentationJson(received[0] with { Status = "delivered", DeliveredAtUtc = ConnectedReadTime.AddMinutes(1) }, PlatformJsonContext.Default.EnquiryDto));
            await SettleReadTasks(first, () => { }, original);
        }
        if (retireDuringAcknowledgement) { Assert.Single(posts); Assert.Empty(vm.Enquiries); Assert.Equal("new enquiry owner", vm.Status); }
        else { Assert.Equal(received.Select(x => x.Id), posts); Assert.All(vm.Enquiries, x => { Assert.Equal("delivered", x.Status); Assert.NotNull(x.DeliveredAtUtc); }); }
        Assert.False(vm.IsBusy); Assert.False(review.IsOpen);
    }

    [AvaloniaFact]
    public async Task ConnectedPublicReadPreservesRawDraftCollectionsAndIncompleteEditorInput()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync("market", session, review, http);
        var vm = Assert.IsType<DiscoveryViewModel>(probe.Feature); vm.NewDraft(); vm.Name = "Unsubmitted draft"; vm.PriceText = "1."; vm.ProofDescription = "Incomplete private evidence";
        var draftCollections = vm.DraftCollections.ToArray(); var raw = vm.CaptureDraft().ToJsonString();
        RouteConnectedRead(http, probe, () => Task.FromResult(probe.Reply(0, null)), () => { }); await probe.Read();
        Assert.Equal(probe.Expected(0), probe.Values()); Assert.Equal(raw, vm.CaptureDraft().ToJsonString());
        var after = vm.DraftCollections.ToArray(); Assert.Equal(draftCollections.Length, after.Length);
        for (var index = 0; index < after.Length; index++) Assert.Same(draftCollections[index], after[index]);
        Assert.Equal("1.", vm.PriceText); Assert.Equal("Incomplete private evidence", vm.ProofDescription);
    }

    [AvaloniaFact]
    public async Task ConnectedContributionReadUsesTheActualSelectedPrivateDraftScopeAndPreservesWithheldNotes()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var vm = ContentMemoryEditor(session, review, "knowledge");
        var source = ContentMemoryKnowledgeBasis() with { OwnerProfileId = session.CurrentProfile!.Id, Status = "draft", PublishedAtUtc = null, ContributionsNextCursor = "private-next" };
        http.Route = (request, _) =>
        {
            Assert.Equal("/api/v1/content/drafts", request.RequestUri!.AbsolutePath);
            return Task.FromResult(PresentationJson(new Page<ContentDocumentDto>([source], null, null), PlatformJsonContext.Default.DocumentPage));
        };
        await vm.MyDraftsCommand.ExecuteAsync(null); vm.Selected = vm.Documents.Single(); var calls = 0;
        http.Route = (request, _) =>
        {
            calls++; Assert.Equal($"/api/v1/content/documents/{source.Id:D}/contributions", request.RequestUri!.AbsolutePath);
            Assert.Contains("draft=true", request.RequestUri.Query); Assert.Contains("cursor=private-next", request.RequestUri.Query); Assert.Contains("expectedRevision=7", request.RequestUri.Query);
            return Task.FromResult(PresentationJson(new Page<PublicationContributionDto>([new(new("Safe pseudonym", true, null), "Must remain withheld", 1, 2, false)], null, null), PlatformJsonContext.Default.PublicationContributionPage));
        };
        await vm.MoreContributionsCommand.ExecuteAsync(null); Assert.Equal(1, calls); var credit = Assert.Single(vm.SelectedContributions);
        Assert.Equal("Safe pseudonym", credit.Contributor.DisplayName); Assert.Equal("", credit.ChangeNote); Assert.False(credit.NoteAvailable); Assert.False(vm.HasMoreContributions); Assert.False(vm.IsBusy);
    }

    [AvaloniaFact]
    public async Task ConnectedWithheldCorrectionQueueDoesNotInventSourceContentOrIssueAnOriginalSourceRead()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var vm = new ModerationViewModel(session, new NoPlayback()); vm.Queue = vm.Queues.Single(x => x.Id == "correction-proposals");
        var basis = ContentMemoryKnowledgeBasis(); var withheld = ContentMemoryProposal(basis, new(7, "Private", "Private", "Private", "en", [], [], basis.Knowledge!))
            with { Content = null, ContentAvailable = false };
        var calls = 0;
        http.Route = (request, _) =>
        {
            calls++; Assert.Equal("/api/v1/content/moderation/correction-proposals", request.RequestUri!.AbsolutePath);
            return Task.FromResult(PresentationJson(new Page<KnowledgeCorrectionProposalDto>([withheld], null, null), PlatformJsonContext.Default.KnowledgeCorrectionPage));
        };
        await vm.RefreshCommand.ExecuteAsync(null); vm.Selected = vm.Rows.Single();
        Assert.True(vm.HasUnavailableCorrection); Assert.Null(vm.SelectedCorrectionContent); Assert.Equal("", vm.Selected.Body);
        Assert.Equal(new[] { "rejected" }, vm.Selected.Decisions); await vm.LoadOriginalSourceCommand.ExecuteAsync(null);
        Assert.Equal(1, calls); Assert.Equal("", vm.OriginalSource); Assert.False(vm.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData("binding-null")] [InlineData("pending")] [InlineData("reset")] [InlineData("add")] [InlineData("changing")]
    public async Task ConnectedTranslationDefaultSelectionOwnsItsNullButNeverOverwritesALaterActualChoice(string phase)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var vm = ContentMemoryEditor(session, review, "knowledge"); vm.Selected = ContentMemoryKnowledgeBasis();
        TranslationReviewDto Row(string title) => new(Guid.NewGuid(), vm.Selected!.Id, session.CurrentProfile!.Id, 7, "fr", title, "", "Body", "human", "approved", 1);
        var old = Row("Original first"); var later = Row("Original later choice"); vm.TranslationResults.Add(old); vm.TranslationResults.Add(later); vm.SelectedTranslation = old;
        var received = new[] { Row("Received first"), Row("Received second") }; var selected = false;
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route = (request, _) => { Assert.EndsWith("/translations", request.RequestUri!.AbsolutePath); entered.TrySetResult(); return response.Task; };
        void Select(TranslationReviewDto row) { if (selected) return; selected = true; later = row; vm.SelectedTranslation = row; vm.Status = "later translation choice"; }
        NotifyCollectionChangedEventHandler binding = (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset) { vm.SelectedTranslation = null; if (phase == "reset") Select(later); }
            if (phase == "add" && e.Action == NotifyCollectionChangedAction.Add) Select(vm.TranslationResults[0]);
        };
        PropertyChangingEventHandler changing = (_, e) => { if (phase == "changing" && e.PropertyName == nameof(vm.SelectedTranslation)) Select(later); };
        vm.TranslationResults.CollectionChanged += binding; vm.PropertyChanging += changing;
        var original = vm.LoadTranslationsCommand.ExecuteAsync(null); Exception? first = null;
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); if (phase == "pending") Select(later); }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetResult(PresentationJson(new Page<TranslationReviewDto>(received, null, null), PlatformJsonContext.Default.TranslationReviewPage));
            await SettleReadTasks(first, () => { vm.TranslationResults.CollectionChanged -= binding; vm.PropertyChanging -= changing; }, original);
        }
        if (phase == "binding-null")
        { Assert.False(selected); Assert.Equal(received.Select(x => x.Id), vm.TranslationResults.Select(x => x.Id)); Assert.Same(vm.TranslationResults[0], vm.SelectedTranslation); }
        else { Assert.True(selected); Assert.Same(later, vm.SelectedTranslation); Assert.Equal("later translation choice", vm.Status); }
        Assert.False(vm.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData("groups")] [InlineData("documents")] [InlineData("document-drafts")] [InlineData("corrections")] [InlineData("queue-documents")]
    public async Task ConnectedReadAppendKeepsTheRosterButDoesNotReplaceALaterSelectedRow(string name)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var probe = await ConnectedReadCaseAsync(name, session, review, http);
        RouteConnectedRead(http, probe, () => Task.FromResult(probe.Reply(0, "next")), () => { }); await probe.Read();
        var added = Guid.NewGuid(); object later; Action selectLater; Action assertLater; Func<HttpResponseMessage> response;
        if (probe.Feature is CommunityViewModel grove)
        {
            var firstRow = grove.Groups[0]; later = grove.Groups[1]; grove.Group = firstRow;
            selectLater = () => grove.Group = (GroupDto)later; assertLater = () => Assert.Same(later, grove.Group);
            response = () => PresentationJson(new Page<GroupDto>([firstRow with { Revision = firstRow.Revision + 1 }, firstRow with { Id = added, Name = "New third" }], null, null), PlatformJsonContext.Default.GroupPage);
        }
        else if (probe.Feature is DocumentsViewModel documents && name == "corrections")
        {
            var firstRow = documents.Corrections[0]; later = documents.Corrections[1]; documents.SelectedCorrection = firstRow;
            selectLater = () => documents.SelectedCorrection = (KnowledgeCorrectionProposalDto)later; assertLater = () => Assert.Same(later, documents.SelectedCorrection);
            response = () => PresentationJson(new Page<KnowledgeCorrectionProposalDto>([firstRow with { Revision = firstRow.Revision + 1 }, firstRow with { Id = added }], null, null), PlatformJsonContext.Default.KnowledgeCorrectionPage);
        }
        else if (probe.Feature is DocumentsViewModel content)
        {
            var firstRow = content.Documents[0]; later = content.Documents[1]; content.Selected = firstRow;
            selectLater = () => content.Selected = (ContentDocumentDto)later; assertLater = () => Assert.Same(later, content.Selected);
            response = () => PresentationJson(new Page<ContentDocumentDto>([firstRow with { Revision = firstRow.Revision + 1 }, firstRow with { Id = added, Title = "New third" }], null, null), PlatformJsonContext.Default.DocumentPage);
        }
        else
        {
            var moderation = Assert.IsType<ModerationViewModel>(probe.Feature); var firstRow = moderation.Rows[0]; later = moderation.Rows[1]; moderation.Selected = firstRow;
            selectLater = () => moderation.Selected = (ModerationRow)later; assertLater = () => Assert.Same(later, moderation.Selected);
            var doc = ContentMemoryKnowledgeBasis() with { Id = firstRow.Id, Revision = firstRow.Revision + 1 };
            response = () => PresentationJson(new Page<ContentDocumentDto>([doc, doc with { Id = added }], null, null), PlatformJsonContext.Default.DocumentPage);
        }
        var selected = false; var target = probe.Collection!();
        NotifyCollectionChangedEventHandler observer = (_, e) =>
        { if (!selected && e.Action == NotifyCollectionChangedAction.Replace) { selected = true; selectLater(); } };
        target.CollectionChanged += observer; var calls = 0; RouteConnectedRead(http, probe, () => Task.FromResult(response()), () => calls++);
        try { await probe.More!(); } finally { target.CollectionChanged -= observer; }
        Assert.True(selected); assertLater(); Assert.Equal(1, calls); Assert.Equal(3, probe.Values().Length); Assert.Contains(added.ToString(), probe.Values());
        Assert.False(probe.HasMore!()); Assert.False(probe.Feature.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData("current")] [InlineData("changing")] [InlineData("changed")]
    public async Task ConnectedSuccessfulReceiptReadNotifiesOnlyTheStillCurrentReview(string phase)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session);
        var preparation = new PreparedActionDto { Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id, CapabilityId = "fixture.read-only",
            Summary = "Synthetic previously attempted review", PayloadSha256 = new('a', 64), Arguments = JsonSerializer.SerializeToElement(new Dictionary<string, string>()),
            ApprovalToken = "synthetic-never-executed", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) };
        review.Present("app-services", preparation); var draft = review.CaptureDraft(); draft["attempted"] = true; review.RestoreDraft(draft);
        var receipt = new ActionReceiptDto { Id = Guid.NewGuid(), ActionId = preparation.Id, Status = "succeeded", Message = "Synthetic known receipt" };
        var calls = 0; var completed = 0; var retired = false;
        http.Route = (request, _) => { calls++; Assert.Equal(HttpMethod.Get, request.Method); Assert.Equal($"/api/v1/app-services/actions/{preparation.Id:D}/receipt", request.RequestUri!.AbsolutePath); return Task.FromResult(PresentationJson(receipt, PlatformJsonContext.Default.ActionReceiptDto)); };
        void Retire(string? property)
        { if (retired || property != nameof(review.Receipt)) return; retired = true; session.ProfileChoice = session.Profiles[1]; review.Status = "new review owner"; }
        PropertyChangingEventHandler changing = (_, e) => { if (phase == "changing") Retire(e.PropertyName); };
        PropertyChangedEventHandler changed = (_, e) => { if (phase == "changed") Retire(e.PropertyName); };
        EventHandler finished = (_, _) => completed++; review.PropertyChanging += changing; review.PropertyChanged += changed; review.Completed += finished;
        try { await review.CheckReceiptCommand.ExecuteAsync(null); }
        finally { review.PropertyChanging -= changing; review.PropertyChanged -= changed; review.Completed -= finished; }
        Assert.Equal(1, calls); Assert.False(review.IsBusy);
        if (phase == "current") { Assert.Equal(1, completed); Assert.Equal(receipt.Id, review.Receipt!.Id); Assert.Equal(receipt.Message, review.Status); }
        else { Assert.True(retired); Assert.Equal(0, completed); Assert.Null(review.Receipt); Assert.Equal("new review owner", review.Status); }
    }

    [AvaloniaFact]
    public async Task ConnectedGroveAttachedAdapterRebindsAllThreeActualOwnerCollectionsAndIgnoresRetiredSenders()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); var locale = new AppLocaleService(Path.Combine(_directory, "read-grove-presentation.json"));
        using var owner = new CommunityViewModel(session, review, locale); var view = new CommunityView();
        IDataTemplate Template(string key) => Assert.IsAssignableFrom<IDataTemplate>(view.Resources[key]);
        using var adapter = new GroveChatPresentation(owner, locale, new ChatPresentationTemplates(Message: Template("GroveMessageTemplate"),
            Status: Template("GroveStatusTemplate"), Conversation: Template("GroveConversationTemplate"), Composer: Template("GroveFullComposerTemplate")));
        adapter.Attach(); Assert.False(adapter.IsAdmitted); adapter.UpdateLayout(844, 1, null); Assert.True(adapter.IsAdmitted);
        var conversationProjection = adapter.Conversations; var messageProjection = adapter.Messages;
        var retiredConversations = owner.Conversations; var retiredMessages = owner.Messages; var retiredPeople = owner.People.People;
        owner.ClearPrivateContext();
        Assert.NotSame(retiredConversations, owner.Conversations); Assert.NotSame(retiredMessages, owner.Messages); Assert.NotSame(retiredPeople, owner.People.People);
        var peer = new ConversationDto(Guid.NewGuid(), "Current consenting adult", "granted", ConnectedReadTime); var person = new ProfileDto { Id = peer.ProfileId, DisplayName = "Current picker" };
        http.Route = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/v1/community/conversations") return Task.FromResult(PresentationJson(new Page<ConversationDto>([peer], null, null), PlatformJsonContext.Default.ConversationPage));
            if (path == "/api/v1/identity/people") return Task.FromResult(PresentationJson(new Page<ProfileDto>([person], null, null), PlatformJsonContext.Default.ProfilePage));
            Assert.Equal($"/api/v1/community/conversations/{peer.ProfileId:D}/messages", path);
            return Task.FromResult(PresentationJson(new Page<MessageDto>([new(Guid.NewGuid(), peer.ProfileId, session.CurrentProfile!.Id, "Current message", "en", "available", ConnectedReadTime)], null, null), PlatformJsonContext.Default.MessagePage));
        };
        await owner.LoadConversationsCommand.ExecuteAsync(null); owner.Conversation = owner.Conversations.Single();
        await owner.LoadMessagesCommand.ExecuteAsync(null); await owner.People.SearchCommand.ExecuteAsync(null);
        Assert.Same(conversationProjection, adapter.Conversations); Assert.Same(messageProjection, adapter.Messages);
        Assert.Equal(peer.ProfileId.ToString("D"), Assert.Single(adapter.Conversations).Id); Assert.Equal("Current message", Assert.Single(adapter.Messages).Text);
        Assert.Equal("Current picker", Assert.Single(adapter.Composer!.People).DisplayName);
        var currentScope = adapter.PresentationScope; var notifications = 0; PropertyChangedEventHandler observed = (_, _) => notifications++; adapter.PropertyChanged += observed;
        try
        {
            retiredConversations.Add(new(Guid.NewGuid(), "Retired private peer", "granted", null));
            retiredMessages.Add(new(Guid.NewGuid(), Guid.NewGuid(), session.CurrentProfile!.Id, "Retired private body", "en", "available", ConnectedReadTime));
            retiredPeople.Add(new() { Id = Guid.NewGuid(), DisplayName = "Retired picker" });
            Assert.Equal(0, notifications); Assert.Same(currentScope, adapter.PresentationScope);
            Assert.Equal("Current message", Assert.Single(adapter.Messages).Text); Assert.Equal("Current picker", Assert.Single(adapter.Composer!.People).DisplayName);
            adapter.UpdateLayout(0, 1, null); Assert.False(adapter.IsAdmitted); Assert.Empty(adapter.Conversations); Assert.Empty(adapter.Messages);
            adapter.UpdateLayout(844, 1, null); Assert.True(adapter.IsAdmitted); Assert.Single(adapter.Conversations); Assert.Single(adapter.Messages);
            adapter.Dispose(); Assert.False(adapter.IsAdmitted); Assert.True(adapter.CanReleaseClosed); notifications = 0;
            owner.Conversations.Add(new(Guid.NewGuid(), "After detach", "granted", null)); owner.People.People.Add(new() { Id = Guid.NewGuid(), DisplayName = "After detach" });
            Assert.Equal(0, notifications); Assert.Empty(adapter.Conversations); Assert.Empty(adapter.Messages); Assert.Null(adapter.Composer);
        }
        finally { adapter.PropertyChanged -= observed; }
    }

    [AvaloniaTheory]
    [InlineData("reply", "pending")] [InlineData("reply", "pending-aba")]
    [InlineData("reply", "reset")] [InlineData("reply", "changing")]
    [InlineData("post", "pending")] [InlineData("post", "pending-aba")]
    [InlineData("post", "reset")] [InlineData("post", "changing")]
    public async Task ConnectedEditDraftPreservesLaterReplyAndPostChoicesAcrossDeferredAndBorrowedCallbacks(string input, string phase)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var vm = GroveEditor(session, review);
        var group = GroveGroup(session, "Original saved destination");
        var channel = new ChannelDto(Guid.NewGuid(), group.Id, "Original channel", "", 7); group = group with { Channels = [channel] };
        vm.Group = group; vm.Channel = channel;
        var draft = new PostDto(Guid.NewGuid(), group.Id, channel.Id, session.CurrentProfile!.Id, "Saved body must not replace later input", "en", null, 7, ConnectedReadTime, "draft");
        var originalPost = draft with { Id = Guid.NewGuid(), Body = "Original reply choice", Status = "published" };
        var laterPost = originalPost with { Id = Guid.NewGuid(), Body = "Later reply choice" };
        vm.Posts.Add(originalPost); vm.SelectedPost = originalPost; vm.SelectedDraft = draft;
        var received = group with { Revision = group.Revision + 1 }; var chosen = false; var expectedReply = false; PostDto? expectedPost = null; var calls = 0;
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route = (request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method); Assert.Equal($"/api/v1/community/groups/{group.Id:D}", request.RequestUri!.AbsolutePath);
            calls++; entered.TrySetResult(); return response.Task;
        };
        void Choose()
        {
            if (chosen) return; chosen = true;
            if (input == "reply") { var old = vm.IsReply; vm.IsReply = !old; if (phase == "pending-aba") vm.IsReply = old; }
            else { var old = vm.SelectedPost; vm.SelectedPost = laterPost; if (phase == "pending-aba") vm.SelectedPost = old; }
            expectedReply = vm.IsReply; expectedPost = vm.SelectedPost; vm.Status = "later exact reply input";
        }
        NotifyCollectionChangedEventHandler reset = (_, e) => { if (phase == "reset" && e.Action == NotifyCollectionChangedAction.Reset) Choose(); };
        PropertyChangingEventHandler changing = (_, e) => { if (phase == "changing" && e.PropertyName == nameof(vm.PostBody)) Choose(); };
        var posts = vm.Posts; posts.CollectionChanged += reset; vm.PropertyChanging += changing;
        Task? original = null; Exception? first = null;
        try
        {
            original = vm.EditDraftCommand.ExecuteAsync(null);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (phase is "pending" or "pending-aba") Choose();
        }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetResult(PresentationJson(received, PlatformJsonContext.Default.GroupDto));
            await SettleReadTasks(first, () => { posts.CollectionChanged -= reset; vm.PropertyChanging -= changing; }, original);
        }
        Assert.True(chosen); Assert.Equal(1, calls); Assert.Equal(expectedReply, vm.IsReply); Assert.Same(expectedPost, vm.SelectedPost);
        Assert.Equal("", vm.PostBody); Assert.Equal("later exact reply input", vm.Status); Assert.False(vm.IsBusy);
    }

    [AvaloniaFact]
    public async Task ConnectedEditDraftOwnsItsSelectedPostNullBeforeTheOrdinaryPostsResetBinding()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var vm = GroveEditor(session, review);
        var group = GroveGroup(session, "Saved reply destination");
        var channel = new ChannelDto(Guid.NewGuid(), group.Id, "Saved channel", "", 7); group = group with { Channels = [channel] };
        vm.Group = group; vm.Channel = channel;
        var draft = new PostDto(Guid.NewGuid(), group.Id, channel.Id, session.CurrentProfile!.Id, "Exact saved reply body", "en", Guid.NewGuid(), 7, ConnectedReadTime, "draft");
        var originalPost = draft with { Id = Guid.NewGuid(), Body = "Earlier displayed post", ReplyToId = null, Status = "published" };
        vm.Posts.Add(originalPost); vm.SelectedPost = originalPost; vm.SelectedDraft = draft; Assert.False(vm.IsReply);
        var received = group with { Revision = group.Revision + 1 }; var resets = 0; var calls = 0;
        http.Route = (request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method); Assert.Equal($"/api/v1/community/groups/{group.Id:D}", request.RequestUri!.AbsolutePath); calls++;
            return Task.FromResult(PresentationJson(received, PlatformJsonContext.Default.GroupDto));
        };
        NotifyCollectionChangedEventHandler binding = (_, e) =>
        { if (e.Action == NotifyCollectionChangedAction.Reset) { resets++; Assert.Null(vm.SelectedPost); vm.SelectedPost = null; } };
        var posts = vm.Posts; posts.CollectionChanged += binding; Task? original = null; Exception? first = null;
        try { original = vm.EditDraftCommand.ExecuteAsync(null); await original; }
        catch (Exception error) { first = error; }
        finally { await SettleReadTasks(first, () => posts.CollectionChanged -= binding, original); }
        Assert.Equal(1, calls); Assert.Equal(1, resets); Assert.Empty(vm.Posts); Assert.Null(vm.SelectedPost); Assert.True(vm.IsReply);
        Assert.Equal(draft.Body, vm.PostBody); Assert.Equal(group.Id, vm.Group!.Id); Assert.Equal(received.Revision, vm.Group.Revision); Assert.Equal(channel.Id, vm.Channel!.Id);
        Assert.Equal(AppText.Get("ui.this.saved.draft.keeps.its.original.reply.destination.discard.this.editor.before.choosing"), vm.Status); Assert.False(vm.IsBusy);
    }

    [AvaloniaFact]
    public async Task ConnectedEditDraftCannotRepopulateAnExplicitlyDiscardedAlreadyEmptyEditor()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http); GrantConnectedReadPolicies(session);
        using var review = new ActionReviewViewModel(session); using var vm = GroveEditor(session, review);
        var group = GroveGroup(session, "Original empty editor destination");
        var channel = new ChannelDto(Guid.NewGuid(), group.Id, "Original channel", "", 7); group = group with { Channels = [channel] };
        vm.Group = group; vm.Channel = channel;
        var draft = new PostDto(Guid.NewGuid(), group.Id, channel.Id, session.CurrentProfile!.Id, "Discarded pending saved body", "en", Guid.NewGuid(), 7, ConnectedReadTime, "draft");
        vm.SelectedDraft = draft; Assert.Equal("", vm.PostBody); Assert.False(vm.IsReply); Assert.Null(vm.SelectedPost);
        var received = group with { Revision = group.Revision + 1 }; var calls = 0; var unchangedFields = 0;
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route = (request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method); Assert.Equal($"/api/v1/community/groups/{group.Id:D}", request.RequestUri!.AbsolutePath);
            calls++; entered.TrySetResult(); return response.Task;
        };
        PropertyChangingEventHandler field = (_, e) => { if (e.PropertyName is nameof(vm.PostBody) or nameof(vm.IsReply) or nameof(vm.SelectedPost)) unchangedFields++; };
        Task? original = null; Exception? first = null;
        try
        {
            original = vm.EditDraftCommand.ExecuteAsync(null);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            vm.PropertyChanging += field;
            try { vm.DiscardPostCommand.Execute(null); } finally { vm.PropertyChanging -= field; }
            Assert.Equal(0, unchangedFields); vm.Status = "explicit empty editor discard";
        }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetResult(PresentationJson(received, PlatformJsonContext.Default.GroupDto));
            await SettleReadTasks(first, () => vm.PropertyChanging -= field, original);
        }
        Assert.Equal(1, calls); Assert.Equal("", vm.PostBody); Assert.False(vm.IsReply); Assert.Null(vm.SelectedPost);
        Assert.Same(group, vm.Group); Assert.Same(channel, vm.Channel); Assert.Equal("explicit empty editor discard", vm.Status); Assert.False(vm.IsBusy);
    }

}

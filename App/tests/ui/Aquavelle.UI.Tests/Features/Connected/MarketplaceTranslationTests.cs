// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Projects;
using Aquavelle.UI.Localization;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    [AvaloniaFact]
    public async Task OpeningAnotherLinkedProjectResetsTheCleanPriorTaskEditorAndCreatesANewTaskIdentity()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway);
        using var projects = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "project-switch-language.json")), new NoFiles());
        var oldTask = new ProjectTaskDto(Guid.NewGuid(), "Saved task in A", true);
        var first = new ProjectDto(Guid.NewGuid(), session.CurrentProfile!.Id, "A", "", "", "", "en", 1, DateTimeOffset.UtcNow, [oldTask], [], []);
        var second = first with { Id = Guid.NewGuid(), Name = "B", Tasks = [] };
        ProjectTaskDto? submitted = null;
        gateway.Route = (request, ct) => request.Method == HttpMethod.Get
            ? Task.FromResult(Response(request.RequestUri!.AbsolutePath.EndsWith(first.Id.ToString("D"), StringComparison.Ordinal) ? first : second, PlatformJsonContext.Default.ProjectDto))
            : SaveNewTaskAsync(request, ct);
        async Task<HttpResponseMessage> SaveNewTaskAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal($"/api/v1/app-services/projects/{second.Id:D}/tasks", request.RequestUri!.AbsolutePath);
            submitted = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.ProjectTaskDto);
            return Response(second, PlatformJsonContext.Default.ProjectDto);
        }
        await projects.OpenProjectAsync(first.Id); projects.SelectedTask = oldTask; projects.EditTaskCommand.Execute(null);
        Assert.False(projects.HasDraft); Assert.Equal(oldTask.Title, projects.TaskTitle);
        await projects.OpenProjectAsync(second.Id);
        Assert.Null(projects.SelectedTask); Assert.Equal("", projects.TaskTitle); Assert.False(projects.TaskCompleted); Assert.False(projects.HasDraft);
        projects.TaskTitle = "New task in B"; await projects.SaveTaskCommand.ExecuteAsync(null);
        Assert.NotNull(submitted); Assert.Equal(Guid.Empty, submitted!.Id); Assert.Equal("New task in B", submitted.Title);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KnowledgeCorrectionUsesTheSelectedProfileCapabilityAndNeverAnOwnerPut(bool eligible)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        session.CurrentProfile = session.CurrentProfile! with { CanProposeKnowledgeCorrection = eligible };
        using var document = new DocumentsViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "correction-language.json")), new NoFiles(), new NoPlayback(), ["knowledge"]);
        var citation = new SourceDto { Title = "Original evidence", Url = "https://example.org/original", License = "CC BY 4.0", Author = "Original author", Identifier = "evidence-1", Version = "1", SourceLanguage = "en" };
        var basis = new ContentDocumentDto { Id = Guid.NewGuid(), OwnerProfileId = Guid.NewGuid(), Kind = "knowledge", Status = "published", Visibility = "public", PublishedAtUtc = DateTimeOffset.UtcNow, Revision = 7,
            Title = "Mint", Summary = "Original summary", Body = "Original article", Language = "en", Sources = [citation],
            Knowledge = new("species", "Mentha aquatica", ["water mint"], "India", "monsoon", "freshwater", "small", "wild", "", []) };
        KnowledgeCorrectionInput? submitted = null; var requests = 0;
        gateway.Route = (request, ct) => SubmitAsync(request, ct);
        async Task<HttpResponseMessage> SubmitAsync(HttpRequestMessage request, CancellationToken ct)
        {
            requests++; Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal($"/api/v1/content/documents/{basis.Id:D}/correction-proposals", request.RequestUri!.AbsolutePath);
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.False(payload.RootElement.TryGetProperty("ownerProfileId", out _)); Assert.False(payload.RootElement.TryGetProperty("visibility", out _)); Assert.False(payload.RootElement.TryGetProperty("mediaIds", out _));
            submitted = JsonSerializer.Deserialize(payload.RootElement, PlatformJsonContext.Default.KnowledgeCorrectionInput)!;
            var response = new KnowledgeCorrectionProposalDto(Guid.NewGuid(), basis.Id, basis.Revision, submitted, true,
                new("Community contributor", true, null), "proposed", 1, new('a', 64), DateTimeOffset.UtcNow, null, "", null);
            return Response(response, PlatformJsonContext.Default.KnowledgeCorrectionProposalDto);
        }
        document.Selected = basis; document.EditSelectedCommand.Execute(null); Assert.False(document.IsEditing);
        Assert.Equal(eligible, document.CanStartCorrection); document.ProposeCorrectionCommand.Execute(null);
        if (!eligible)
        { Assert.False(document.IsCorrection); await document.SubmitCorrectionCommand.ExecuteAsync(null); Assert.Equal(0, requests); return; }
        Assert.True(document.IsCorrection); document.Body = "Corrected article"; document.ChangeNote = "A reviewed habitat correction";
        document.SourceUrl = "https://example.org/additional"; document.SourceTitle = "Additional evidence"; document.SourceLicense = "CC0";
        await document.SaveDraftCommand.ExecuteAsync(null); await document.PreparePublicationCommand.ExecuteAsync(null); Assert.Equal(0, requests);
        var draft = document.CaptureDraft();
        using var recovered = new DocumentsViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "recovered-correction-language.json")), new NoFiles(), new NoPlayback(), ["knowledge"]);
        recovered.RestoreDraft(draft); Assert.True(recovered.IsCorrection); Assert.True(recovered.HasDraft); Assert.Equal("Corrected article", recovered.Body);
        await recovered.SubmitCorrectionCommand.ExecuteAsync(null);
        Assert.Equal(1, requests); Assert.NotNull(submitted); Assert.Equal(basis.Revision, submitted!.BaseRevision);
        Assert.Contains(citation, submitted.Sources); Assert.Equal(2, submitted.Sources.Length); Assert.Equal("Corrected article", submitted.Body);
        Assert.Same(basis, document.Selected); Assert.Equal("Original article", basis.Body); Assert.False(review.IsOpen);
        Assert.False(recovered.IsEditing); Assert.Equal("proposed", Assert.Single(recovered.Corrections).Status);
    }

    [AvaloniaFact]
    public async Task FailedCorrectionSubmissionPreservesTheWholePrivateDraftAndOriginalReferences()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        session.CurrentProfile = session.CurrentProfile! with { CanProposeKnowledgeCorrection = true };
        using var document = new DocumentsViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "conflicting-correction-language.json")), new NoFiles(), new NoPlayback(), ["knowledge"]);
        var basis = new ContentDocumentDto { Id = Guid.NewGuid(), OwnerProfileId = Guid.NewGuid(), Kind = "knowledge", Status = "published", Visibility = "public", PublishedAtUtc = DateTimeOffset.UtcNow, Revision = 8,
            Title = "Mint", Summary = "Habitat", Body = "Original", Language = "en", Knowledge = new("species", "Mentha", [], "India", "", "", "", "", "", []) };
        document.Selected = basis; document.ProposeCorrectionCommand.Execute(null); document.Body = "Retain my proposed correction";
        gateway.Route = (request, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict));
        await document.SubmitCorrectionCommand.ExecuteAsync(null);
        Assert.True(document.IsCorrection); Assert.True(document.HasDraft); Assert.Equal("Retain my proposed correction", document.Body);
        Assert.Same(basis, document.Selected); Assert.Empty(document.Corrections); Assert.False(review.IsOpen);
    }

    [AvaloniaTheory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task ModeratorCorrectionDecisionPreparesTheExactRevisionAndHashWithoutApplyingOrPublishing(bool contentAvailable, bool hasContent)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var moderation = new ModerationViewModel(session, new NoPlayback()) { Review = review };
        var input = new KnowledgeCorrectionInput(7, "Withheld title", "Withheld summary", "Withheld body", "en", [], [], new("species", "Mentha", [], "India", "", "", "", "", "Evidence", []));
        var proposal = new KnowledgeCorrectionProposalDto(Guid.NewGuid(), Guid.NewGuid(), 7, hasContent ? input : null, contentAvailable,
            new("Contributor", true, null), "proposed", 2, new('b', 64), DateTimeOffset.UtcNow, null, "", null);
        KnowledgeCorrectionReviewInput? preparedInput = null; var preparations = 0;
        gateway.Route = (request, ct) => request.Method == HttpMethod.Get
            ? Task.FromResult(Response(new Page<KnowledgeCorrectionProposalDto>([proposal], null, null), PlatformJsonContext.Default.KnowledgeCorrectionPage))
            : PrepareAsync(request, ct);
        async Task<HttpResponseMessage> PrepareAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal($"/api/v1/content/correction-proposals/{proposal.Id:D}/prepare-review", request.RequestUri!.AbsolutePath);
            preparations++; preparedInput = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.KnowledgeCorrectionReviewInput);
            using var arguments = JsonDocument.Parse("{\"proposalId\":\"" + proposal.Id.ToString("D") + "\",\"payloadSha256\":\"" + proposal.PayloadSha256 + "\",\"decision\":\"" + preparedInput!.Decision + "\"}");
            var action = new PreparedActionDto { Id = Guid.NewGuid(), CapabilityId = "content.knowledge.correction.review", OwnerProfileId = session.CurrentProfile!.Id,
                ResourceId = proposal.Id, ResourceRevision = proposal.Revision, PayloadSha256 = new('c', 64), Summary = "Exact correction decision",
                Arguments = arguments.RootElement.Clone(), ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(5) };
            return Response(action, PlatformJsonContext.Default.PreparedActionDto);
        }
        moderation.Queue = moderation.Queues.Single(queue => queue.Id == "correction-proposals"); await moderation.RefreshCommand.ExecuteAsync(null);
        moderation.Selected = Assert.Single(moderation.Rows); moderation.Decision = "accepted"; moderation.Reason = "Evidence checked";
        var available = contentAvailable && hasContent;
        if (!available)
        {
            Assert.Null(moderation.SelectedCorrectionContent); Assert.True(moderation.HasUnavailableCorrection);
            Assert.DoesNotContain("Withheld", moderation.Selected.Title); Assert.Empty(moderation.Selected.Body);
            Assert.Equal(new[] { "rejected" }, moderation.Decisions); Assert.False(moderation.CanLoadOriginalSource);
            await moderation.PrepareCorrectionReviewCommand.ExecuteAsync(null); Assert.Equal(0, preparations); Assert.False(review.IsOpen);
            moderation.Decision = "rejected";
        }
        else { Assert.Same(moderation.Selected.Correction!.Content, moderation.SelectedCorrectionContent); Assert.True(moderation.CanLoadOriginalSource); }
        await moderation.SubmitReviewCommand.ExecuteAsync(null); Assert.Null(preparedInput);
        await moderation.PrepareCorrectionReviewCommand.ExecuteAsync(null);
        Assert.NotNull(preparedInput); Assert.Equal(proposal.Revision, preparedInput!.ExpectedRevision); Assert.Equal(proposal.PayloadSha256, preparedInput.PayloadSha256);
        Assert.Equal(available ? "accepted" : "rejected", preparedInput.Decision); Assert.True(review.IsOpen); Assert.Null(review.Receipt); Assert.Equal(1, preparations);
        Assert.Equal("proposed", proposal.Status); Assert.Contains(proposal.PayloadSha256, review.Arguments);
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task WithheldProposalRefreshClearsSelectedPayloadButRetainsExactCancellation(bool contentAvailable, bool hasContent)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var documents = new DocumentsViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "withheld-correction-language.json")), new NoFiles(), new NoPlayback(), ["knowledge"]);
        var input = new KnowledgeCorrectionInput(7, "Withheld title", "Withheld summary", "Withheld body", "en", [], [], new("species", "Mentha", [], "India", "", "", "", "", "Evidence", []));
        var original = new KnowledgeCorrectionProposalDto(Guid.NewGuid(), Guid.NewGuid(), 7, input, true,
            new("Contributor", true, null), "proposed", 2, new('b', 64), DateTimeOffset.UtcNow, null, "Withheld review quote", null);
        var redacted = original with { Content = hasContent ? input : null, ContentAvailable = contentAvailable };
        var reads = 0; var cancellations = 0;
        gateway.Route = HandleAsync;
        async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("/api/v1/content/correction-proposals/mine", request.RequestUri!.AbsolutePath);
                reads++; return Response(new Page<KnowledgeCorrectionProposalDto>([reads == 1 ? original : redacted], reads == 1 ? "next" : null, null), PlatformJsonContext.Default.KnowledgeCorrectionPage);
            }
            Assert.Equal(HttpMethod.Post, request.Method); Assert.Equal($"/api/v1/content/correction-proposals/{original.Id:D}/cancel", request.RequestUri!.AbsolutePath);
            var revision = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.RevisionRequest)!;
            Assert.Equal(original.Revision, revision.ExpectedRevision); cancellations++;
            return Response(redacted with { Status = "cancelled", Revision = 3 }, PlatformJsonContext.Default.KnowledgeCorrectionProposalDto);
        }
        await documents.MyCorrectionsCommand.ExecuteAsync(null); documents.SelectedCorrection = Assert.Single(documents.Corrections);
        Assert.NotNull(documents.SelectedCorrectionContent); Assert.Equal("Withheld review quote", documents.SelectedCorrectionReviewReason);
        await documents.MoreCorrectionsCommand.ExecuteAsync(null);
        Assert.Equal(2, reads); Assert.Null(documents.SelectedCorrectionContent); Assert.True(documents.HasUnavailableCorrection);
        Assert.Equal("", documents.SelectedCorrectionReviewReason);
        Assert.True(documents.CanCancelCorrection); Assert.Equal(original.PayloadSha256, documents.SelectedCorrection!.PayloadSha256);
        await documents.CancelCorrectionCommand.ExecuteAsync(null);
        Assert.Equal(1, cancellations); Assert.Equal("cancelled", documents.SelectedCorrection!.Status); Assert.False(documents.CanCancelCorrection);
        Assert.False(review.IsOpen); Assert.False(documents.IsEditing);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SellerAndHostProfileRequestsUseTheExistingPublicResolverWithoutInventingADeniedIdentity(bool market)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateMarketSessionAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var people = new PeopleViewModel(session, new NoFiles());
        using var discovery = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "owner-language.json")), market);
        var owner = Guid.NewGuid(); var requests = new List<string>();
        gateway.Route = (request, _) => { requests.Add(request.RequestUri!.AbsolutePath); return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)); };
        discovery.OpenPublicProfile = people.OpenProfileAsync;
        discovery.NewDraft(); discovery.Name = "Retain this unfinished draft"; discovery.EnquiryBody = "Retain this enquiry";
        if (market) { discovery.Listing = new() { Id = Guid.NewGuid(), OwnerProfileId = owner }; await discovery.OpenSellerCommand.ExecuteAsync(null); }
        else { discovery.Place = new() { Id = Guid.NewGuid(), HostProfileId = owner }; await discovery.OpenHostCommand.ExecuteAsync(null); }
        Assert.Equal($"/api/v1/identity/profiles/{owner:D}/public", Assert.Single(requests));
        Assert.Null(people.PublicProfile); Assert.Empty(people.Portfolio);
        Assert.Equal("Retain this unfinished draft", discovery.Name); Assert.Equal("Retain this enquiry", discovery.EnquiryBody);
        Assert.True(discovery.HasDraft); Assert.NotEmpty(people.Status);
    }

    [AvaloniaFact]
    public async Task TutorialMediaUsesPlaybackAuthorizationAndRejectsAStaleStepOrLateDocumentResponse()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var document = new DocumentsViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "tutorial-language.json")), new NoFiles(), new NoPlayback(), ["showcase"]);
        var media = new MediaDto { Id = Guid.NewGuid(), ContentType = "video/mp4", Url = "https://example.org/video.mp4" };
        var step = new TutorialStepDto(1, "Observe", "Observe the roots.", media.Id);
        var source = new ContentDocumentDto { Id = Guid.NewGuid(), Kind = "showcase", Media = [media], Showcase = new("video", "tested", null, null, [step]) };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var requests = 0;
        gateway.Route = (request, _) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method); Assert.Equal($"/api/v1/content/media/{media.Id:D}/playback", request.RequestUri!.AbsolutePath);
            requests++; started.TrySetResult(); return response.Task;
        };
        document.Selected = source; document.SelectedTutorialStep = step;
        var pending = document.PlayStepMediaCommand.ExecuteAsync(null); await started.Task;
        var replacement = new ContentDocumentDto { Id = Guid.NewGuid(), Kind = "showcase", Media = [media] };
        document.Selected = replacement; var status = document.Status;
        response.SetResult(Response(media, PlatformJsonContext.Default.MediaDto)); await pending;
        Assert.Same(replacement, document.Selected); Assert.Equal(status, document.Status); Assert.Null(document.Preview.Image);
        document.SelectedTutorialStep = step; Assert.False(document.HasSelectedTutorialMedia);
        await document.PlayStepMediaCommand.ExecuteAsync(null); Assert.Equal(1, requests);
        Assert.False(document.IsEditing);
    }

    [AvaloniaFact]
    public async Task LinkedProjectOpenPreservesAnExistingDraftAndLetsTheServerDecidePrivateAccess()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway);
        using var projects = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "linked-project-language.json")), new NoFiles());
        var id = Guid.NewGuid(); var requests = 0; var allow = false;
        var saved = new ProjectDto(id, session.CurrentProfile!.Id, "Accessible project", "A retained plan", "Notes", "Plan", "en", 1, DateTimeOffset.UtcNow, [], [], []);
        gateway.Route = (request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method); Assert.Equal($"/api/v1/app-services/projects/{id:D}", request.RequestUri!.AbsolutePath);
            Assert.Equal(session.CurrentProfile!.Id.ToString("D"), Assert.Single(request.Headers.GetValues("X-Aquavelle-Profile"))); requests++;
            return Task.FromResult(allow ? Response(saved, PlatformJsonContext.Default.ProjectDto) : new HttpResponseMessage(HttpStatusCode.Forbidden));
        };
        projects.NewProject(); projects.Name = "Private unsaved project";
        await projects.OpenProjectAsync(id); Assert.Equal(0, requests); Assert.Equal("Private unsaved project", projects.Name);
        projects.DiscardDraftCommand.Execute(null); await projects.OpenProjectAsync(id);
        Assert.Equal(1, requests); Assert.Null(projects.Selected); Assert.Equal("", projects.Name);
        allow = true; await projects.OpenProjectAsync(id); Assert.Equal(2, requests); Assert.Equal(saved, projects.Selected); Assert.Equal(saved.Notes, projects.Notes);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarketAcknowledgesOnlyActualRecipientMessagesAndUsesTheExactServerReceipt(bool uppercaseDigest)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateMarketSessionAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var market = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "receipt-language.json")), true);
        var incoming = IncomingEnquiry(session);
        if (uppercaseDigest) incoming = incoming with { MessageSha256 = incoming.MessageSha256.ToUpperInvariant() };
        var outgoing = incoming with { Id = Guid.NewGuid(), SenderProfileId = incoming.RecipientProfileId, RecipientProfileId = incoming.SenderProfileId, MessageSha256 = new('b', 64) };
        var self = incoming with { Id = Guid.NewGuid(), SenderProfileId = incoming.RecipientProfileId, MessageSha256 = new('c', 64) };
        var legacy = incoming with { Id = Guid.NewGuid(), MessageSha256 = "" };
        var delivered = incoming with { Status = "delivered", DeliveredAtUtc = incoming.CreatedAtUtc.AddSeconds(1), MessageSha256 = incoming.MessageSha256.ToUpperInvariant() };
        var acknowledgements = 0; string? actor = null; EnquiryDeliveryInput? sent = null;
        gateway.Route = (request, ct) => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/app-services/enquiries" => Task.FromResult(Response(new Page<EnquiryDto>([incoming, outgoing, self, legacy], null, null), PlatformJsonContext.Default.EnquiryPage)),
            var path when path.EndsWith("/delivery", StringComparison.Ordinal) => AcknowledgeAsync(request, ct),
            _ => null
        };
        async Task<HttpResponseMessage> AcknowledgeAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, request.Method); acknowledgements++;
            Assert.Equal($"/api/v1/app-services/enquiries/{incoming.Id:D}/delivery", request.RequestUri!.AbsolutePath);
            actor = Assert.Single(request.Headers.GetValues("X-Aquavelle-Profile"));
            sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.EnquiryDeliveryInput);
            return Response(delivered, PlatformJsonContext.Default.EnquiryDto);
        }
        market.EnquiryBody = "Retained enquiry draft"; market.ReplyBody = "Retained reply draft";
        await market.LoadEnquiriesCommand.ExecuteAsync(null);
        Assert.Equal(1, acknowledgements); Assert.Equal(session.CurrentProfile!.Id.ToString("D"), actor);
        Assert.Equal(incoming.MessageSha256, sent!.MessageSha256);
        Assert.Equal(delivered, market.Enquiries.Single(item => item.Id == incoming.Id));
        Assert.All(market.Enquiries.Where(item => item.Id != incoming.Id), item => { Assert.Equal("sent", item.Status); Assert.Null(item.DeliveredAtUtc); });
        Assert.Equal("Retained enquiry draft", market.EnquiryBody); Assert.Equal("Retained reply draft", market.ReplyBody);
        Assert.Equal(AppText.Get("ui.enquiry.delivery.loaded"), market.Status);
    }

    [AvaloniaTheory]
    [InlineData("lost")]
    [InlineData("forbidden")]
    [InlineData("changed-body")]
    [InlineData("missing-timestamp")]
    public async Task MarketNeverInfersDeliveryFromReceiptFailureOrAnUnboundResponse(string outcome)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateMarketSessionAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var market = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "receipt-language.json")), true);
        var incoming = IncomingEnquiry(session); var attempts = 0;
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/app-services/enquiries")
                return Task.FromResult(Response(new Page<EnquiryDto>([incoming], null, null), PlatformJsonContext.Default.EnquiryPage));
            if (!request.RequestUri.AbsolutePath.EndsWith("/delivery", StringComparison.Ordinal)) return null;
            attempts++;
            if (outcome == "lost") throw new HttpRequestException("Receipt may have been recorded; response was lost.");
            if (outcome == "forbidden") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            var receipt = incoming with { Status = "delivered", DeliveredAtUtc = incoming.CreatedAtUtc.AddSeconds(1) };
            receipt = outcome == "changed-body" ? receipt with { Body = "Different message" } : receipt with { DeliveredAtUtc = null };
            return Task.FromResult(Response(receipt, PlatformJsonContext.Default.EnquiryDto));
        };
        market.ReplyBody = "Do not replace this reply"; await market.LoadEnquiriesCommand.ExecuteAsync(null);
        Assert.Equal(1, attempts); Assert.Equal(incoming, Assert.Single(market.Enquiries));
        Assert.Null(Assert.Single(market.Enquiries).DeliveredAtUtc); Assert.Equal("Do not replace this reply", market.ReplyBody);
        Assert.Equal(AppText.Get("ui.enquiry.delivery.unconfirmed"), market.Status);
    }

    [AvaloniaTheory]
    [InlineData("profile")]
    [InlineData("account")]
    [InlineData("authority")]
    [InlineData("dispose")]
    public async Task LateEnquiryPageCannotAcknowledgeOrPopulateAChangedActor(string transition)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateMarketSessionAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var market = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "receipt-language.json")), true);
        var incoming = IncomingEnquiry(session); var acknowledgements = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/app-services/enquiries") { started.TrySetResult(); return response.Task; }
            if (request.RequestUri.AbsolutePath.EndsWith("/delivery", StringComparison.Ordinal)) acknowledgements++;
            return null;
        };
        var pending = market.LoadEnquiriesCommand.ExecuteAsync(null); await started.Task;
        if (transition == "profile") session.ProfileChoice = session.Profiles[1];
        else if (transition == "account") session.Account = session.Account! with { AccountId = Guid.NewGuid() }; // Deliberately omit context notification to exercise the captured actor check.
        else if (transition == "authority") { gateway.RestrictAuthority(); await session.RefreshAccountCommand.ExecuteAsync(null); }
        else market.Dispose();
        response.SetResult(Response(new Page<EnquiryDto>([incoming], null, null), PlatformJsonContext.Default.EnquiryPage)); await pending;
        Assert.Equal(0, acknowledgements); Assert.Empty(market.Enquiries);
    }

    [AvaloniaTheory]
    [InlineData("profile")]
    [InlineData("authority")]
    [InlineData("dispose")]
    public async Task LateDeliveryReceiptCannotMarkMessagesDeliveredInANewOrCancelledContext(string transition)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateMarketSessionAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var market = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "receipt-language.json")), true);
        var incoming = IncomingEnquiry(session); var attempts = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/app-services/enquiries")
                return Task.FromResult(Response(new Page<EnquiryDto>([incoming], null, null), PlatformJsonContext.Default.EnquiryPage));
            if (!request.RequestUri.AbsolutePath.EndsWith("/delivery", StringComparison.Ordinal)) return null;
            attempts++; started.TrySetResult(); return response.Task;
        };
        var pending = market.LoadEnquiriesCommand.ExecuteAsync(null); await started.Task;
        if (transition == "profile") session.ProfileChoice = session.Profiles[1];
        else if (transition == "authority") { gateway.RestrictAuthority(); await session.RefreshAccountCommand.ExecuteAsync(null); }
        else market.Dispose();
        response.SetResult(Response(incoming with { Status = "delivered", DeliveredAtUtc = incoming.CreatedAtUtc.AddSeconds(1) }, PlatformJsonContext.Default.EnquiryDto)); await pending;
        Assert.Equal(1, attempts); Assert.All(market.Enquiries, item => { Assert.Equal("sent", item.Status); Assert.Null(item.DeliveredAtUtc); });
    }

    [AvaloniaFact] public async Task InconsistentDeliveredPageCannotDisplayAnInferredReceiptOrSendAcknowledgement()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateMarketSessionAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var market = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "receipt-language.json")), true);
        var incoming = IncomingEnquiry(session) with { Status = "delivered" }; var attempts = 0;
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/app-services/enquiries")
                return Task.FromResult(Response(new Page<EnquiryDto>([incoming], null, null), PlatformJsonContext.Default.EnquiryPage));
            if (request.RequestUri.AbsolutePath.EndsWith("/delivery", StringComparison.Ordinal)) attempts++;
            return null;
        };
        await market.LoadEnquiriesCommand.ExecuteAsync(null);
        Assert.Empty(market.Enquiries); Assert.Equal(0, attempts); Assert.Equal(AppText.Get("ui.enquiry.delivery.invalid"), market.Status);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeliveredMessageWithEmptyOrMissingImmutableDigestCannotDisplayAReceipt(bool missingDigest)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateMarketSessionAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var market = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "receipt-language.json")), true);
        var incoming = IncomingEnquiry(session);
        var invalid = incoming with { Status = "delivered", DeliveredAtUtc = incoming.CreatedAtUtc.AddSeconds(1), MessageSha256 = missingDigest ? null! : "" };
        var attempts = 0;
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/app-services/enquiries")
                return Task.FromResult(EnquiryPageResponse(false, [invalid], null));
            if (request.RequestUri.AbsolutePath.EndsWith("/delivery", StringComparison.Ordinal)) attempts++;
            return null;
        };
        await market.LoadEnquiriesCommand.ExecuteAsync(null);
        Assert.Empty(market.Enquiries); Assert.Equal(0, attempts); Assert.Equal(AppText.Get("ui.enquiry.delivery.invalid"), market.Status);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnquiryPagingLoadsOnlyOneRequestedPageAndDeduplicatesImmutableMessages(bool haven)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateMarketSessionAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var discovery = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "paging-language.json")), !haven);
        var first = IncomingEnquiry(session) with { SenderProfileId = session.CurrentProfile!.Id, RecipientProfileId = Guid.NewGuid() };
        var second = first with { Id = Guid.NewGuid(), Body = "Older actual message", MessageSha256 = new('b', 64) };
        const string cursor = "opaque cursor+/="; var queries = new List<string>();
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath != "/api/v1/app-services/" + (haven ? "place-enquiries" : "enquiries")) return null;
            queries.Add(request.RequestUri.Query);
            return Task.FromResult(EnquiryPageResponse(haven, queries.Count == 1 ? [first] : [first, second], queries.Count == 1 ? cursor : null));
        };
        discovery.ReplyBody = "Retained paging draft";
        await discovery.LoadEnquiriesCommand.ExecuteAsync(null);
        Assert.Single(queries); Assert.Contains("limit=20", queries[0]); Assert.DoesNotContain("cursor=", queries[0]); Assert.True(discovery.HasMoreEnquiries);
        await discovery.MoreEnquiriesCommand.ExecuteAsync(null);
        Assert.Equal(2, queries.Count); Assert.Contains("cursor=" + Uri.EscapeDataString(cursor), queries[1]);
        Assert.Equal(new[] { first.Id, second.Id }, haven ? discovery.PlaceEnquiries.Select(item => item.Id) : discovery.Enquiries.Select(item => item.Id));
        Assert.False(discovery.HasMoreEnquiries); Assert.False(discovery.HasNoEnquiries); Assert.Equal("Retained paging draft", discovery.ReplyBody);
        await discovery.MoreEnquiriesCommand.ExecuteAsync(null); Assert.Equal(2, queries.Count);
        if (haven) Assert.All(discovery.PlaceEnquiries, item => Assert.Equal("available", item.Status));
    }

    [AvaloniaFact] public async Task DuplicateMarketMessageCanGainADurableReceiptAndCannotLoseItOnALaterPage()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateMarketSessionAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var market = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "paging-language.json")), true);
        var sent = IncomingEnquiry(session) with { SenderProfileId = session.CurrentProfile!.Id, RecipientProfileId = Guid.NewGuid() };
        var delivered = sent with { Status = "delivered", DeliveredAtUtc = sent.CreatedAtUtc.AddSeconds(1) };
        var requests = 0; var acknowledgements = 0;
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/delivery", StringComparison.Ordinal)) { acknowledgements++; return null; }
            if (request.RequestUri.AbsolutePath != "/api/v1/app-services/enquiries") return null;
            requests++;
            return Task.FromResult(EnquiryPageResponse(false, [requests == 2 ? delivered : sent], requests < 3 ? $"page-{requests + 1}" : null));
        };
        await market.LoadEnquiriesCommand.ExecuteAsync(null); Assert.Equal(sent, Assert.Single(market.Enquiries));
        await market.MoreEnquiriesCommand.ExecuteAsync(null); Assert.Equal(delivered, Assert.Single(market.Enquiries));
        await market.MoreEnquiriesCommand.ExecuteAsync(null); Assert.Equal(delivered, Assert.Single(market.Enquiries));
        Assert.Equal(3, requests); Assert.Equal(0, acknowledgements); Assert.False(market.HasMoreEnquiries);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DuplicateMarketMessageWithChangedOrMissingDigestCannotReplaceAcceptedHistory(bool missingDigest)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateMarketSessionAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var market = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "paging-language.json")), true);
        var first = IncomingEnquiry(session) with { SenderProfileId = session.CurrentProfile!.Id, RecipientProfileId = Guid.NewGuid() };
        var conflicting = first with { MessageSha256 = missingDigest ? "" : new('b', 64) }; var requests = 0; var acknowledgements = 0;
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/delivery", StringComparison.Ordinal)) { acknowledgements++; return null; }
            if (request.RequestUri.AbsolutePath != "/api/v1/app-services/enquiries") return null;
            requests++;
            return Task.FromResult(EnquiryPageResponse(false, [requests == 1 ? first : conflicting], requests == 1 ? "page-two" : null));
        };
        await market.LoadEnquiriesCommand.ExecuteAsync(null); await market.MoreEnquiriesCommand.ExecuteAsync(null);
        Assert.Equal(first, Assert.Single(market.Enquiries)); Assert.True(market.HasMoreEnquiries);
        Assert.Equal(2, requests); Assert.Equal(0, acknowledgements); Assert.Equal(AppText.Get("ui.enquiry.delivery.invalid"), market.Status);
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task LaterEnquiryPageFailurePreservesMessagesAndTheCursorForExplicitRetry(bool haven, bool changedMessage)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateMarketSessionAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var discovery = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "paging-language.json")), !haven);
        var first = IncomingEnquiry(session) with { SenderProfileId = session.CurrentProfile!.Id, RecipientProfileId = Guid.NewGuid() };
        var second = first with { Id = Guid.NewGuid(), Body = "Older message", MessageSha256 = new('b', 64) };
        var queries = new List<string>();
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath != "/api/v1/app-services/" + (haven ? "place-enquiries" : "enquiries")) return null;
            queries.Add(request.RequestUri.Query);
            if (queries.Count == 1) return Task.FromResult(EnquiryPageResponse(haven, [first], "page-two"));
            if (queries.Count == 2)
            {
                if (!changedMessage) throw new HttpRequestException("Later page unavailable.");
                return Task.FromResult(EnquiryPageResponse(haven, [first with { Body = "Different content under the same message id" }], null));
            }
            return Task.FromResult(EnquiryPageResponse(haven, [second], null));
        };
        await discovery.LoadEnquiriesCommand.ExecuteAsync(null); discovery.ReplyBody = "Do not replace this draft";
        await discovery.MoreEnquiriesCommand.ExecuteAsync(null);
        Assert.Equal(first.Id, haven ? Assert.Single(discovery.PlaceEnquiries).Id : Assert.Single(discovery.Enquiries).Id);
        Assert.True(discovery.HasMoreEnquiries); Assert.Equal("Do not replace this draft", discovery.ReplyBody);
        await discovery.MoreEnquiriesCommand.ExecuteAsync(null);
        Assert.Equal(queries[1], queries[2]); Assert.Equal(2, haven ? discovery.PlaceEnquiries.Count : discovery.Enquiries.Count); Assert.False(discovery.HasMoreEnquiries);
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task LateEnquiryPageCannotMergeAfterProfileChangeOrCancellation(bool haven, bool dispose)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateMarketSessionAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var discovery = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "paging-language.json")), !haven);
        var first = IncomingEnquiry(session) with { SenderProfileId = session.CurrentProfile!.Id, RecipientProfileId = Guid.NewGuid() };
        var second = first with { Id = Guid.NewGuid(), Body = "Late page", MessageSha256 = new('b', 64) };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var requests = 0;
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath != "/api/v1/app-services/" + (haven ? "place-enquiries" : "enquiries")) return null;
            requests++; if (requests == 1) return Task.FromResult(EnquiryPageResponse(haven, [first], "page-two"));
            started.TrySetResult(); return response.Task;
        };
        await discovery.LoadEnquiriesCommand.ExecuteAsync(null); var pending = discovery.MoreEnquiriesCommand.ExecuteAsync(null); await started.Task;
        if (dispose) discovery.Dispose(); else session.ProfileChoice = session.Profiles[1];
        response.SetResult(EnquiryPageResponse(haven, [second], "page-three")); await pending;
        Assert.DoesNotContain(haven ? discovery.PlaceEnquiries.Select(item => item.Id) : discovery.Enquiries.Select(item => item.Id), id => id == second.Id);
        if (!dispose) { Assert.False(discovery.HasMoreEnquiries); Assert.Empty(discovery.Enquiries); Assert.Empty(discovery.PlaceEnquiries); }
        await discovery.MoreEnquiriesCommand.ExecuteAsync(null); Assert.Equal(2, requests);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyEnquiryStateRequiresACompletedPageAndDoesNotAutomaticallyFetch(bool haven)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateMarketSessionAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var discovery = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "paging-language.json")), !haven);
        var requests = 0;
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath != "/api/v1/app-services/" + (haven ? "place-enquiries" : "enquiries")) return null;
            requests++; return Task.FromResult(EnquiryPageResponse(haven, [], null));
        };
        Assert.False(discovery.HasNoEnquiries); await discovery.LoadEnquiriesCommand.ExecuteAsync(null);
        Assert.True(discovery.HasNoEnquiries); Assert.False(discovery.HasMoreEnquiries); Assert.Equal(1, requests);
        await discovery.MoreEnquiriesCommand.ExecuteAsync(null); Assert.Equal(1, requests);
    }

    private static HttpResponseMessage EnquiryPageResponse(bool haven, EnquiryDto[] messages, string? next) => haven
        ? Response(new Page<PlaceEnquiryDto>(messages.Select(item => new PlaceEnquiryDto(item.Id, item.ListingId, item.SenderProfileId,
            item.RecipientProfileId, item.Body, "available", item.CreatedAtUtc)).ToArray(), next, null), PlatformJsonContext.Default.PlaceEnquiryPage)
        : Response(new Page<EnquiryDto>(messages, next, null), PlatformJsonContext.Default.EnquiryPage);

    private async Task<CloudSessionViewModel> CreateMarketSessionAsync(Authorization auth, Clock clock, Gateway gateway)
    {
        var session = await CreateAsync(auth, clock, gateway);
        var account = session.Account! with { AgeBand = "adult", FamilyPolicy = session.Policy with { IsMinor = false, CanTrade = true },
            Profiles = session.Profiles.Select(profile => profile with { CountryCode = "IN" }).ToArray() };
        gateway.Route = (request, _) => request.RequestUri!.AbsolutePath == "/api/v1/identity/me"
            ? Task.FromResult(Response(account, PlatformJsonContext.Default.AccountDto)) : null;
        await session.RefreshAccountCommand.ExecuteAsync(null); gateway.Route = null;
        return session;
    }
    private static EnquiryDto IncomingEnquiry(CloudSessionViewModel session) => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        session.CurrentProfile!.Id, "Actual immutable enquiry", "sent", DateTimeOffset.Parse("2026-10-05T00:00:00Z")) { MessageSha256 = new('a', 64) };

    [AvaloniaFact] public async Task ListingRevisionCannotSilentlyReplacePrivateProofAndRestoredDraftKeepsActualInputs()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        var listing = new ListingDto { Id = Guid.NewGuid(), Revision = 7, Title = "Seeds", Product = new("Actual seeds", null, "Lot 42") };
        var proof = new ListingEvidenceDto(Guid.NewGuid(), "operator-required-kind", Guid.NewGuid(), "Actual private proof", DateTimeOffset.Parse("2026-01-01T00:00:00Z"), null);
        var eligibility = new ListingEligibilityDto(listing.Id, listing.Revision, "evidence-required", "Current policy", "actual-policy", "v3", [proof.Kind], [proof], []);
        ListingInput? sent = null;
        gateway.Route = (request, ct) => request.RequestUri!.AbsolutePath switch
        {
            var path when path.EndsWith("/eligibility", StringComparison.Ordinal) => Task.FromResult(Response(eligibility, PlatformJsonContext.Default.ListingEligibilityDto)),
            var path when path == $"/api/v1/app-services/listings/{listing.Id:D}" && request.Method == HttpMethod.Put => SaveAsync(request, ct),
            _ => null
        };
        async Task<HttpResponseMessage> SaveAsync(HttpRequestMessage request, CancellationToken ct)
        {
            sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.ListingInput);
            return Response(listing with
            {
                OwnerProfileId = session.CurrentProfile!.Id,
                Revision = 8,
                Title = sent!.Title,
                Description = sent.Description,
                Category = sent.Category,
                CountryCode = sent.CountryCode.ToUpperInvariant(),
                Region = sent.Region,
                Price = sent.Price,
                Currency = sent.Currency,
                Language = sent.Language,
                Availability = sent.Availability,
                Status = "draft",
                Eligibility = "pending-review",
                Tags = sent.Tags,
                Product = sent.Product is null ? null : new(sent.Product.Name.Trim(),
                    string.IsNullOrWhiteSpace(sent.Product.ScientificName) ? null : sent.Product.ScientificName.Trim(),
                    string.IsNullOrWhiteSpace(sent.Product.RegulatoryIdentifier) ? null : sent.Product.RegulatoryIdentifier.Trim())
            }, PlatformJsonContext.Default.ListingDto);
        }
        using var market = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "market-language.json")), true);
        market.Listing = listing; market.EditSelectedCommand.Execute(null); market.ProductName = "Edited seeds";
        await market.SaveDraftCommand.ExecuteAsync(null); Assert.Null(sent); Assert.True(market.HasDraft);
        await market.LoadEligibilityCommand.ExecuteAsync(null); Assert.True(market.HasDraft); Assert.Equal(proof.Kind, Assert.Single(market.ProofKinds));
        var snapshot = market.CaptureDraft(); market.ClearPrivateContext(); Assert.Empty(market.ListingProof); Assert.Null(market.Eligibility); Assert.Equal("", market.ProductName);
        market.RestoreDraft(snapshot); Assert.True(market.HasDraft); Assert.Equal(proof.MediaId, Assert.Single(market.ListingProof).MediaId);
        await market.SaveDraftCommand.ExecuteAsync(null); Assert.NotNull(sent); Assert.Equal(7, sent.ExpectedRevision); Assert.Equal("Edited seeds", sent.Product!.Name);
        Assert.Equal(new ListingEvidenceInput(proof.Kind, proof.MediaId, proof.Description, proof.ObservedAtUtc, proof.ExpiresAtUtc), Assert.Single(sent.EligibilityEvidence));
        Assert.False(market.HasDraft); market.ClearPrivateContext(); Assert.Empty(market.ListingProof); Assert.Null(market.UploadedProof);
    }

    [AvaloniaFact] public async Task ListingReviewSendsActualPolicyVersionRevisionAndSelectedEvidenceIds()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway(); var id = Guid.NewGuid();
        var evidence = new ListingEvidenceDto(Guid.NewGuid(), "configured-kind", Guid.NewGuid(), "Evidence", DateTimeOffset.Parse("2026-01-01T00:00:00Z"), null);
        var eligibility = new ListingEligibilityDto(id, 4, "review-required", "Assess actual policy", "policy-7", "2026-03", [evidence.Kind], [evidence], []);
        ListingEligibilityReviewInput? sent = null;
        gateway.Route = (request, ct) => request.RequestUri!.AbsolutePath switch
        {
            var path when path.EndsWith("/eligibility", StringComparison.Ordinal) => Task.FromResult(Response(eligibility, PlatformJsonContext.Default.ListingEligibilityDto)),
            var path when path == $"/api/v1/app-services/moderation/listings/{id:D}/review" => ReviewAsync(request, ct),
            _ => null
        };
        async Task<HttpResponseMessage> ReviewAsync(HttpRequestMessage request, CancellationToken ct)
        {
            sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.ListingEligibilityReviewInput);
            return new(HttpStatusCode.NoContent);
        }
        using var session = await CreateAsync(auth, clock, gateway); using var moderation = new ModerationViewModel(session, new NoPlayback());
        moderation.Selected = new(id, "listings", 4, "Listing", "Description", "draft", ["approved", "rejected"]);
        moderation.Decision = "approved"; moderation.Reason = "Reviewed actual proof";
        await moderation.SubmitReviewCommand.ExecuteAsync(null); Assert.Null(sent);
        await moderation.LoadListingEligibilityCommand.ExecuteAsync(null); Assert.Single(moderation.ListingProof).Accepted = true;
        await moderation.SubmitReviewCommand.ExecuteAsync(null);
        Assert.NotNull(sent); Assert.Equal(4, sent.ExpectedRevision); Assert.Equal("policy-7", sent.PolicyId); Assert.Equal("2026-03", sent.PolicyVersion);
        Assert.Equal(new[] { evidence.Id }, sent.AcceptedEvidenceIds); Assert.Null(moderation.Selected); Assert.Empty(moderation.ListingProof);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CorrectionCreditPagingKeepsTheSelectedPublicOrOwnedDraftRevisionAndPrivateEditor(bool draft)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var documents = new DocumentsViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "contribution-language.json")), new NoFiles(), new NoPlayback(), ["knowledge"]);
        var first = new PublicationContributionDto(new("Contributor", true, null), "Previously readable note", 2, 3, true);
        var withheld = first with { ChangeNote = "Restricted quotation must not bind", NoteAvailable = false };
        var next = first with { ChangeNote = "A later safe correction", BaseRevision = 5, AppliedRevision = 6 };
        var source = new ContentDocumentDto { Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id, Revision = 9,
            Kind = "knowledge", Status = "published", Contributions = [first], ContributionsNextCursor = "offset-10" };
        var requests = 0;
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/drafts", StringComparison.Ordinal))
                return Task.FromResult(Response(new Page<ContentDocumentDto>([source], null, null), PlatformJsonContext.Default.DocumentPage));
            Assert.Equal($"/api/v1/content/documents/{source.Id:D}/contributions", request.RequestUri.AbsolutePath);
            Assert.Equal(HttpMethod.Get, request.Method); requests++;
            Assert.Contains("expectedRevision=9", request.RequestUri.Query); Assert.Contains("limit=10", request.RequestUri.Query);
            Assert.Contains("cursor=offset-10", request.RequestUri.Query);
            if (draft) Assert.Contains("draft=true", request.RequestUri.Query); else Assert.DoesNotContain("draft=true", request.RequestUri.Query);
            return Task.FromResult(Response(new Page<PublicationContributionDto>([withheld, next], null, null), PlatformJsonContext.Default.PublicationContributionPage));
        };
        if (draft) await documents.MyDraftsCommand.ExecuteAsync(null);
        documents.Selected = source; documents.NewDocumentCommand.Execute(null); documents.Body = "Retain my private editor";
        await documents.MoreContributionsCommand.ExecuteAsync(null);
        Assert.Equal(1, requests); Assert.Equal(2, documents.SelectedContributions.Count);
        Assert.False(documents.SelectedContributions[0].NoteAvailable); Assert.Equal("", documents.SelectedContributions[0].ChangeNote);
        Assert.Equal(next, documents.SelectedContributions[1]); Assert.False(documents.HasMoreContributions);
        Assert.Same(source, documents.Selected); Assert.True(documents.HasDraft); Assert.Equal("Retain my private editor", documents.Body);
        documents.Selected = null; documents.Selected = source;
        Assert.Empty(documents.SelectedContributions); Assert.False(documents.HasMoreContributions);
        Assert.True(documents.HasDraft); Assert.Equal("Retain my private editor", documents.Body);
    }

    [AvaloniaFact]
    public async Task FailedDraftPageDoesNotChangeTheRetainedPublicCreditSnapshotMode()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var documents = new DocumentsViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "failed-draft-contribution-language.json")), new NoFiles(), new NoPlayback(), ["knowledge"]);
        var credit = new PublicationContributionDto(new("Contributor", true, null), "Public note", 2, 3, true);
        var source = new ContentDocumentDto { Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id, Revision = 9,
            Status = "published", Contributions = [credit], ContributionsNextCursor = "next" };
        var requests = 0;
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/drafts", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            requests++; Assert.DoesNotContain("draft=true", request.RequestUri.Query);
            return Task.FromResult(Response(new Page<PublicationContributionDto>([], null, null), PlatformJsonContext.Default.PublicationContributionPage));
        };
        documents.Selected = source; await documents.MyDraftsCommand.ExecuteAsync(null);
        Assert.Same(source, documents.Selected); Assert.Equal(credit, Assert.Single(documents.SelectedContributions));
        await documents.MoreContributionsCommand.ExecuteAsync(null); Assert.Equal(1, requests); Assert.False(documents.HasMoreContributions);
    }

    [AvaloniaTheory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task ChangedOrDeniedCorrectionCreditRevisionClearsTheVisibleProjectionWithoutDiscardingTheEditor(HttpStatusCode status)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var documents = new DocumentsViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "denied-credit-language.json")), new NoFiles(), new NoPlayback(), ["knowledge"]);
        var credit = new PublicationContributionDto(new("Contributor", true, null), "Expired readable note", 2, 3, true);
        var source = new ContentDocumentDto { Id = Guid.NewGuid(), Revision = 9, Status = "published", Contributions = [credit], ContributionsNextCursor = "next" };
        gateway.Route = (_, _) => Task.FromResult(new HttpResponseMessage(status));
        documents.Selected = source; documents.NewDocumentCommand.Execute(null); documents.Body = "Preserve my draft";
        await documents.MoreContributionsCommand.ExecuteAsync(null);
        Assert.Empty(documents.SelectedContributions); Assert.False(documents.HasMoreContributions); Assert.Same(source, documents.Selected);
        Assert.True(documents.HasDraft); Assert.Equal("Preserve my draft", documents.Body);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateCorrectionCreditResultOrDenialCannotOverwriteANewProfileSelection(bool denial)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var documents = new DocumentsViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "late-credit-language.json")), new NoFiles(), new NoPlayback(), ["knowledge"]);
        var credit = new PublicationContributionDto(new("Old contributor", true, null), "Old note", 2, 3, true);
        var old = new ContentDocumentDto { Id = Guid.NewGuid(), Revision = 9, Status = "published", Contributions = [credit], ContributionsNextCursor = "next" };
        var replacement = old with { Id = Guid.NewGuid(), Revision = 1, Contributions = [credit with { ChangeNote = "New profile credit", AppliedRevision = 1 }], ContributionsNextCursor = null };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (_, _) => { started.TrySetResult(); return response.Task; };
        documents.Selected = old; var pending = documents.MoreContributionsCommand.ExecuteAsync(null); await started.Task;
        session.ProfileChoice = session.Profiles[1]; documents.Selected = replacement; var newStatus = documents.Status;
        response.SetResult(denial ? new HttpResponseMessage(HttpStatusCode.Forbidden)
            : Response(new Page<PublicationContributionDto>([credit], null, null), PlatformJsonContext.Default.PublicationContributionPage));
        await pending;
        Assert.Same(replacement, documents.Selected); Assert.Equal("New profile credit", Assert.Single(documents.SelectedContributions).ChangeNote);
        Assert.False(documents.HasMoreContributions); Assert.Equal(newStatus, documents.Status);
    }

    [AvaloniaTheory]
    [InlineData("documents")]
    [InlineData("discovery")]
    public async Task EditorialCreditPagingUsesItsOwnAuthorizedRevisionRouteAndWithholdsRestrictedNotes(string kind)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway);
        using var moderation = new ModerationViewModel(session, new NoPlayback());
        var credit = new PublicationContributionDto(new("Contributor", true, null), "Previously readable", 2, 3, true);
        var row = new ModerationRow(Guid.NewGuid(), kind, 9, "Atlas draft", "Text", "draft", ["approved", "rejected"])
        { Contributions = [credit], ContributionsNextCursor = "next" };
        var requests = 0;
        gateway.Route = (request, _) =>
        {
            requests++; Assert.Equal(kind == "documents" ? $"/api/v1/content/moderation/documents/{row.Id:D}/contributions" : $"/api/v1/content/documents/{row.Id:D}/contributions", request.RequestUri!.AbsolutePath);
            Assert.Contains("expectedRevision=9", request.RequestUri.Query); Assert.Contains("limit=10", request.RequestUri.Query);
            Assert.DoesNotContain("draft=true", request.RequestUri.Query);
            return Task.FromResult(Response(new Page<PublicationContributionDto>([credit with { ChangeNote = "Restricted text", NoteAvailable = false }], null, null), PlatformJsonContext.Default.PublicationContributionPage));
        };
        moderation.Selected = row; moderation.Reason = "Preserve reviewer reason";
        await moderation.MoreContributionsCommand.ExecuteAsync(null);
        Assert.Equal(1, requests); Assert.Equal("", Assert.Single(moderation.SelectedContributions).ChangeNote);
        Assert.False(moderation.SelectedContributions[0].NoteAvailable); Assert.False(moderation.HasMoreContributions);
        Assert.Same(row, moderation.Selected); Assert.Equal("Preserve reviewer reason", moderation.Reason);
        moderation.Selected = null; moderation.Selected = row;
        Assert.Empty(moderation.SelectedContributions); Assert.False(moderation.HasMoreContributions);
        moderation.ClearPrivateContext(); Assert.Empty(moderation.SelectedContributions);
    }

    [AvaloniaFact]
    public async Task DeniedCachedCreditsRequireTheActualFreshSameRevisionDocumentAndPreservePrivateDrafts()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var documents = new DocumentsViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "cached-credit-language.json")), new NoFiles(), new NoPlayback(), ["knowledge"]);
        var credit = new PublicationContributionDto(new("Contributor", true, null), "Old readable quotation", 2, 3, true);
        var source = new ContentDocumentDto { Id = Guid.NewGuid(), Kind = "knowledge", Revision = 9, Status = "published", Contributions = [credit], ContributionsNextCursor = "next" };
        gateway.Route = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/contributions", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.Forbidden)
            : Response(new Page<ContentDocumentDto>([source], "page-two", null), PlatformJsonContext.Default.DocumentPage));
        await documents.RefreshAsync(); var cachedSource = Assert.Single(documents.Documents);
        documents.Selected = cachedSource; documents.NewDocumentCommand.Execute(null); documents.Body = "Retain editor across credit reload";
        await documents.MoreContributionsCommand.ExecuteAsync(null);
        documents.Selected = null; documents.Selected = cachedSource; Assert.Empty(documents.SelectedContributions);
        var fresh = source with { Contributions = [credit with { NoteAvailable = false, ChangeNote = "Held quote must not bind" }], ContributionsNextCursor = null };
        gateway.Route = (request, _) =>
        {
            Assert.Equal("/api/v1/content/documents", request.RequestUri!.AbsolutePath);
            Assert.Contains("cursor=page-two", request.RequestUri.Query);
            return Task.FromResult(Response(new Page<ContentDocumentDto>([fresh], null, null), PlatformJsonContext.Default.DocumentPage));
        };
        await documents.MoreCommand.ExecuteAsync(null); Assert.NotSame(cachedSource, Assert.Single(documents.Documents));
        Assert.Same(documents.Documents[0], documents.Selected);
        Assert.False(Assert.Single(documents.SelectedContributions).NoteAvailable); Assert.Equal("", documents.SelectedContributions[0].ChangeNote);
        Assert.True(documents.HasDraft); Assert.Equal("Retain editor across credit reload", documents.Body);
        documents.Selected = cachedSource; Assert.Empty(documents.SelectedContributions); Assert.False(documents.HasMoreContributions);
    }

    [AvaloniaFact]
    public async Task APreviouslyHeldAdoptedDraftCanOpenItsEditorWithoutReauthorizingDeniedCreditText()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var documents = new DocumentsViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "held-adopted-credit-language.json")), new NoFiles(), new NoPlayback(), ["knowledge"]);
        var credit = new PublicationContributionDto(new("Contributor", true, null), "Held adopted draft quote", 2, 3, true);
        var held = new ContentDocumentDto { Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id, Kind = "knowledge", Revision = 9, Status = "draft",
            Title = "Adopted draft", Body = "Preserved local editor content", Contributions = [credit], ContributionsNextCursor = "next" };
        gateway.Route = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        documents.Selected = held; await documents.MoreContributionsCommand.ExecuteAsync(null); documents.Selected = null;
        Assert.True(documents.TryEditDraft(held)); Assert.True(documents.IsEditing); Assert.Equal(held.Body, documents.Body);
        Assert.Empty(documents.SelectedContributions); Assert.False(documents.HasMoreContributions);
    }

    [AvaloniaFact]
    public async Task DeniedEditorialRowsAcceptOnlyTheNewlyAuthorizedSameRevisionQueueProjection()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway);
        using var moderation = new ModerationViewModel(session, new NoPlayback());
        var credit = new PublicationContributionDto(new("Contributor", true, null), "Old editorial quotation", 2, 3, true);
        var row = new ModerationRow(Guid.NewGuid(), "documents", 9, "Draft", "Body", "draft", ["approved", "rejected"])
        { Contributions = [credit], ContributionsNextCursor = "next" };
        gateway.Route = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        moderation.Rows.Add(row); moderation.Selected = row; moderation.Reason = "Preserve decision while reading credits";
        await moderation.MoreContributionsCommand.ExecuteAsync(null); Assert.Equal("Preserve decision while reading credits", moderation.Reason);
        moderation.Selected = null; moderation.Selected = row; Assert.Empty(moderation.SelectedContributions);
        var document = new ContentDocumentDto { Id = row.Id, Revision = row.Revision, Kind = "knowledge", Status = "draft", Title = "Draft", Body = "Body",
            Contributions = [credit with { NoteAvailable = false, ChangeNote = "Held editorial quote" }], ContributionsNextCursor = null };
        gateway.Route = (request, _) =>
        {
            Assert.Equal("/api/v1/content/moderation/documents", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Response(new Page<ContentDocumentDto>([document], null, null), PlatformJsonContext.Default.DocumentPage));
        };
        moderation.Queue = moderation.Queues.Single(queue => queue.Id == "documents"); await moderation.RefreshCommand.ExecuteAsync(null);
        moderation.Selected = Assert.Single(moderation.Rows);
        Assert.False(Assert.Single(moderation.SelectedContributions).NoteAvailable); Assert.Equal("", moderation.SelectedContributions[0].ChangeNote);
        moderation.Selected = row; Assert.Empty(moderation.SelectedContributions); Assert.False(moderation.HasMoreContributions);
    }

    [AvaloniaFact]
    public async Task FullCreditDenialBoundHidesOlderCachedScopesUntilTheirOwnFreshProjectionArrives()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var documents = new DocumentsViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "bounded-credit-language.json")), new NoFiles(), new NoPlayback(), ["knowledge"]);
        var credit = new PublicationContributionDto(new("Contributor", true, null), "Old bounded credit", 2, 3, true);
        var cached = Enumerable.Range(0, 65).Select(_ => new ContentDocumentDto { Id = Guid.NewGuid(), Revision = 3, Status = "published", Contributions = [credit], ContributionsNextCursor = "next" }).ToArray();
        gateway.Route = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        foreach (var document in cached) { documents.Selected = document; await documents.MoreContributionsCommand.ExecuteAsync(null); }
        documents.Selected = cached[0]; Assert.Empty(documents.SelectedContributions); Assert.False(documents.HasMoreContributions);
        var fresh = cached[0] with { Contributions = [credit with { ChangeNote = "Fresh authorized bounded credit" }], ContributionsNextCursor = null };
        gateway.Route = (_, _) => Task.FromResult(Response(new Page<ContentDocumentDto>([fresh], null, null), PlatformJsonContext.Default.DocumentPage));
        await documents.RefreshAsync(); documents.Selected = Assert.Single(documents.Documents);
        Assert.Equal("Fresh authorized bounded credit", Assert.Single(documents.SelectedContributions).ChangeNote);
        documents.Selected = cached[0]; Assert.Empty(documents.SelectedContributions);
        documents.Selected = cached[1]; Assert.Empty(documents.SelectedContributions);
        documents.ClearPrivateContext(); Assert.Empty(documents.Documents); Assert.Null(documents.Selected); Assert.False(documents.HasMoreContributions);
    }

    [AvaloniaFact] public async Task TranslationMetadataPagingUsesExactRevisionAndDiscardsLateResultsAfterSelectionChange()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        var first = new TranslationDto("en", "ta", 9, 1, "community-reviewed", false);
        var next = new TranslationDto("en", "hi", 9, 2, "community-reviewed", false);
        var source = new ContentDocumentDto { Id = Guid.NewGuid(), Revision = 9, Translations = [first], TranslationsNextCursor = "cursor-one" };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0; string? query = null;
        gateway.Route = (request, _) =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/translation-metadata", StringComparison.Ordinal)) return null;
            requests++; query = request.RequestUri.Query;
            if (requests == 1) return Task.FromResult(Response(new Page<TranslationDto>([next], "cursor-two", null), PlatformJsonContext.Default.TranslationMetadataPage));
            started.TrySetResult(); return response.Task;
        };
        using var session = await CreateAsync(auth, clock, gateway); using var review = new ActionReviewViewModel(session);
        using var document = new DocumentsViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "document-language.json")), new NoFiles(), new NoPlayback(), ["news"]);
        document.Selected = source; await document.MoreTranslationMetadataCommand.ExecuteAsync(null);
        Assert.Contains("expectedRevision=9", query); Assert.Contains("draft=false", query); Assert.Contains("cursor=cursor-one", query);
        Assert.Equal(new[] { first, next }, document.TranslationMetadata); Assert.True(document.HasMoreTranslationMetadata);
        var pending = document.MoreTranslationMetadataCommand.ExecuteAsync(null); await started.Task;
        document.Selected = source with { Id = Guid.NewGuid(), Revision = 1, Translations = [], TranslationsNextCursor = null };
        response.SetResult(Response(new Page<TranslationDto>([next], null, null), PlatformJsonContext.Default.TranslationMetadataPage)); await pending;
        Assert.Empty(document.TranslationMetadata); Assert.False(document.HasMoreTranslationMetadata);
        document.Selected = source; document.ClearPrivateContext(); Assert.Empty(document.TranslationMetadata); Assert.False(document.HasMoreTranslationMetadata);
    }

    private static HttpResponseMessage Response<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> metadata) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value, metadata), System.Text.Encoding.UTF8, "application/json") };
    // R1207 maintained source cases; all UNCOMPILED_UNRUN until the coding gate.
    [AvaloniaFact]
    public async Task R1207BrowseGetAndDraftSaveUseTheirOwnExactRegionAndCategory()
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        FillMarketForSave(market); market.Query = "Browse only"; market.BrowseRegion = "Pune / North"; market.BrowseCategory = "fish";
        var gets = 0; var saves = 0;
        http.Route = (request, _) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                gets++; Assert.Contains("q=" + Uri.EscapeDataString("Browse only"), request.RequestUri!.Query);
                Assert.Contains("region=" + Uri.EscapeDataString("Pune / North"), request.RequestUri.Query);
                Assert.Contains("category=fish", request.RequestUri.Query);
                return Task.FromResult(Response(new Page<ListingDto>([], null, 0), PlatformJsonContext.Default.ListingPage));
            }
            if (!MarketListingRequest(request)) return null;
            saves++; var work = market.MarketSubmissions.Last();
            Assert.Equal("Original region", work.ParsedRequest!.Region); Assert.Equal("supplies", work.ParsedRequest.Category);
            return Task.FromResult(Response(MarketReply(work), PlatformJsonContext.Default.ListingDto));
        };
        await market.RefreshCommand.ExecuteAsync(null); Assert.Equal(1, gets); Assert.False(market.MarketBrowseNeedsRefresh);
        await market.SaveDraftCommand.ExecuteAsync(null); var saved = Assert.Single(market.MarketSubmissions);
        Assert.Same(await saved.SendTask!, saved.ReturnedValue); Assert.Same(saved.ReturnedValue, saved.SavedBaselineAcknowledgement);
        Assert.Equal(1, saves); Assert.Equal("Pune / North", market.BrowseRegion); Assert.Equal("fish", market.BrowseCategory);
        Assert.Equal("Original region", market.Region); Assert.Equal("supplies", market.Category);
    }

    [AvaloniaFact]
    public async Task R1207BrowseChangesKeepCleanDraftRawRecoveryAndExactV1Keys()
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        PrepareMarketEligibilityEditor(market, session); var recovery = market.MarketRecovery!;
        Assert.True(recovery.TryGetOwnedInputStamp(out var original)); var draft = market.CaptureDraft().ToJsonString(); Assert.False(market.HasDraft);
        market.Query = "Search"; market.BrowseRegion = "Other region"; market.BrowseCategory = "unknown-filter";
        Assert.Contains("unknown-filter", market.BrowseCategoryChoices); market.ClearMarketBrowseCategoryCommand.Execute(null);
        Assert.Equal("", market.BrowseCategory); Assert.True(market.MarketBrowseNeedsRefresh);
        Assert.Same(recovery, market.MarketRecovery); Assert.True(recovery.TryGetOwnedInputStamp(out var current)); Assert.Same(original, current);
        Assert.Equal(draft, market.CaptureDraft().ToJsonString()); Assert.False(market.HasDraft);
        Assert.Equal(1, market.CaptureDraft()["version"]!.GetValue<int>());
        Assert.Null(market.CaptureDraft()["BrowseRegion"]); Assert.Null(market.CaptureDraft()["BrowseCategory"]); Assert.Null(market.CaptureDraft()["Query"]);
    }

    [AvaloniaTheory]
    [InlineData("new")] [InlineData("discard")] [InlineData("edit")] [InlineData("restore")]
    public async Task R1207EditorReplacementKeepsIndependentBrowseFiltersAndQuery(string action)
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        PrepareMarketEligibilityEditor(market, session); var draft = market.CaptureDraft();
        market.Query = "Browse search"; market.BrowseRegion = "Browse region"; market.BrowseCategory = "fish";
        if (action == "new") market.NewDraft();
        else if (action == "discard") market.DiscardDraftCommand.Execute(null);
        else if (action == "restore") market.RestoreDraft(draft);
        else
        {
            market.Listing = market.Listing! with { Region = "Selected listing region", Category = "equipment" };
            market.EditSelectedCommand.Execute(null);
            Assert.Equal("Selected listing region", market.Region); Assert.Equal("equipment", market.Category);
        }
        Assert.Equal("Browse search", market.Query); Assert.Equal("Browse region", market.BrowseRegion); Assert.Equal("fish", market.BrowseCategory);
        if (action is "new" or "discard") { Assert.Equal("", market.Region); Assert.Equal("", market.Category); }
        if (action == "restore") Assert.Equal(draft.ToJsonString(), market.CaptureDraft().ToJsonString());
    }

    [AvaloniaTheory]
    [InlineData("query")] [InlineData("region")] [InlineData("category")]
    public async Task R1207PendingBrowseAbaCannotPublishItsOldRowsCursorOrStatus(string field)
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        market.Query = "A"; market.BrowseRegion = "A"; market.BrowseCategory = "fish";
        var old = MarketReturnedForSave(session); market.Listings.Add(old); var calls = 0;
        var entered = ProfileSignal(); var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route = (request, _) => { calls++; entered.TrySetResult(); return reply.Task; };
        using var result = Response(new Page<ListingDto>([old with { Id = Guid.NewGuid() }], "old cursor", 2), PlatformJsonContext.Default.ListingPage);
        var actual = market.RefreshCommand.ExecuteAsync(null);
        try
        {
            await ProfileWait(entered.Task);
            if (field == "query") { market.Query = "B"; market.Query = "A"; }
            else if (field == "region") { market.BrowseRegion = "B"; market.BrowseRegion = "A"; }
            else { market.BrowseCategory = "plants"; market.BrowseCategory = "fish"; }
            market.Status = "Newer browse notice"; reply.TrySetResult(result); await actual;
            Assert.Same(old, Assert.Single(market.Listings)); Assert.False(market.HasMore); Assert.True(market.MarketBrowseNeedsRefresh);
            Assert.Equal("Newer browse notice", market.Status); Assert.False(market.IsBusy); Assert.Equal(1, calls);
        }
        finally { reply.TrySetResult(result); await actual; }
    }

    [AvaloniaTheory]
    [InlineData("region")] [InlineData("category")]
    public async Task R1207DraftContextEditDoesNotRetireAnOtherwiseCurrentBrowseRead(string field)
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        var entered = ProfileSignal(); var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var row = MarketReturnedForSave(session); http.Route = (_, _) => { entered.TrySetResult(); return reply.Task; };
        using var result = Response(new Page<ListingDto>([row], "current cursor", 2), PlatformJsonContext.Default.ListingPage);
        var actual = market.RefreshCommand.ExecuteAsync(null);
        try
        {
            await ProfileWait(entered.Task); if (field == "region") market.Region = "Draft only"; else market.Category = "equipment";
            reply.TrySetResult(result); await actual;
            Assert.Equal(row.Id, Assert.Single(market.Listings).Id); Assert.True(market.HasMore); Assert.False(market.MarketBrowseNeedsRefresh);
        }
        finally { reply.TrySetResult(result); await actual; }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task R1207FilterNotificationCannotOverwriteAReentrantNewerFilter(bool changed)
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        http.Route = (_, _) => Task.FromResult(Response(new Page<ListingDto>([], "old cursor", 1), PlatformJsonContext.Default.ListingPage));
        await market.RefreshCommand.ExecuteAsync(null); Assert.True(market.HasMore); var nested = false;
        System.ComponentModel.PropertyChangingEventHandler before = (_, args) =>
        { if (!changed && !nested && args.PropertyName == nameof(market.BrowseRegion)) { nested = true; market.BrowseRegion = "Newer"; } };
        System.ComponentModel.PropertyChangedEventHandler after = (_, args) =>
        { if (changed && !nested && args.PropertyName == nameof(market.BrowseRegion)) { nested = true; market.BrowseRegion = "Newer"; } };
        market.PropertyChanging += before; market.PropertyChanged += after;
        try { market.BrowseRegion = "Older attempted"; }
        finally { market.PropertyChanging -= before; market.PropertyChanged -= after; }
        Assert.True(nested); Assert.Equal("Newer", market.BrowseRegion); Assert.False(market.HasMore); Assert.True(market.MarketBrowseNeedsRefresh);
    }

    [AvaloniaFact]
    public async Task R1207ThrownFilterObserverKeepsFirstAndInvalidatesCursorBeforeItsCallback()
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); var calls = 0;
        http.Route = (_, _) => { calls++; return Task.FromResult(Response(new Page<ListingDto>([], "cursor", 1), PlatformJsonContext.Default.ListingPage)); };
        await market.RefreshCommand.ExecuteAsync(null); var first = new IOException("Original filter observer");
        System.ComponentModel.PropertyChangingEventHandler observer = (_, args) =>
        {
            if (args.PropertyName != nameof(market.BrowseRegion)) return;
            Assert.False(market.HasMore); Assert.True(market.MarketBrowseNeedsRefresh); throw first;
        };
        market.PropertyChanging += observer;
        try { Assert.Same(first, Assert.Throws<IOException>(() => market.BrowseRegion = "Uncommitted filter")); }
        finally { market.PropertyChanging -= observer; }
        Assert.Equal("", market.BrowseRegion); await market.MoreCommand.ExecuteAsync(null); Assert.Equal(1, calls);
    }

    [AvaloniaFact]
    public async Task R1207FilterAbaMakesOldMoreIneligibleUntilAnExplicitCurrentRefresh()
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        market.BrowseCategory = "fish"; var queries = new List<string>(); var row = MarketReturnedForSave(session);
        http.Route = (request, _) =>
        {
            queries.Add(request.RequestUri!.Query);
            return Task.FromResult(Response(new Page<ListingDto>([row], queries.Count < 3 ? "opaque +/=" : null, 3), PlatformJsonContext.Default.ListingPage));
        };
        await market.RefreshCommand.ExecuteAsync(null); Assert.True(market.HasMore);
        market.BrowseCategory = "plants"; market.BrowseCategory = "fish";
        await market.MoreCommand.ExecuteAsync(null); Assert.Single(queries); Assert.True(market.MarketBrowseNeedsRefresh);
        await market.RefreshCommand.ExecuteAsync(null); Assert.Equal(2, queries.Count); Assert.DoesNotContain("cursor=", queries[1]);
        Assert.False(market.MarketBrowseNeedsRefresh); await market.MoreCommand.ExecuteAsync(null);
        Assert.Equal(3, queries.Count); Assert.Contains("cursor=" + Uri.EscapeDataString("opaque +/="), queries[2]);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task R1207HttpFailureBeforePageKeepsTheExactAcceptedCursorForExplicitRetry(bool replacement)
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        var row = MarketReturnedForSave(session); var queries = new List<string>();
        http.Route = (request, _) =>
        {
            queries.Add(request.RequestUri!.Query);
            if (queries.Count == 2) return Task.FromException<HttpResponseMessage>(new IOException("Actual read failure"));
            return Task.FromResult(Response(new Page<ListingDto>(queries.Count == 1 ? [row] : [], "original cursor", 2), PlatformJsonContext.Default.ListingPage));
        };
        await market.RefreshCommand.ExecuteAsync(null);
        if (replacement) await market.RefreshCommand.ExecuteAsync(null); else await market.MoreCommand.ExecuteAsync(null);
        Assert.Equal(row.Id, Assert.Single(market.Listings).Id);
        Assert.False(market.MarketBrowseNeedsRefresh); Assert.True(market.HasMore);
        await market.MoreCommand.ExecuteAsync(null); Assert.Equal(3, queries.Count);
        Assert.Contains("cursor=" + Uri.EscapeDataString("original cursor"), queries[2]);
    }

    [AvaloniaFact]
    public async Task R1207FilterEditsKeepTheOriginalUnknownSaveTaskRawAndCharge()
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); FillMarketForSave(market);
        var entered = ProfileSignal(); var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route = (request, _) => { if (!MarketListingRequest(request)) return null; entered.TrySetResult(); return reply.Task; };
        var original = new HttpRequestException("Original uncertain listing save"); var actual = market.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await ProfileWait(entered.Task); var work = Assert.Single(market.MarketSubmissions);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.SendTask is not null, actual);
            var raw = market.CaptureDraft().ToJsonString();
            market.Query = "Later search"; market.BrowseRegion = "Later filter"; market.BrowseCategory = "fish";
            Assert.Equal(raw, market.CaptureDraft().ToJsonString()); Assert.Same(actual, work.ProducerTask); Assert.False(work.SendTask!.IsCompleted);
            reply.TrySetException(original); await actual;
            Assert.Same(original, work.RequiredSendFailure); Assert.Same(work.OriginalClient, work.FirstFailureReceiver);
            Assert.Same(actual, work.ProducerTask); Assert.False(work.Action.IsExplicitlyRetired); Assert.Null(work.SavedBaselineAcknowledgement);
            Assert.Equal("Original region", work.Values.Region); Assert.Equal("supplies", work.Values.Category); Assert.Equal(1, market.MarketRetentionScope.ChargedCustodyFrames);
        }
        finally { reply.TrySetException(original); await actual; }
    }

    [AvaloniaTheory]
    [InlineData("clear")] [InlineData("account-aba")] [InlineData("profile-aba")]
    public async Task R1207ContextRetirementDeniesOldBrowseWhileKeepingItsActualReadTask(string transition)
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        market.Query = "Old"; market.BrowseRegion = "Old"; market.BrowseCategory = "fish";
        var entered = ProfileSignal(); var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route = (_, _) => { entered.TrySetResult(); return reply.Task; };
        using var result = Response(new Page<ListingDto>([MarketReturnedForSave(session)], "old", 1), PlatformJsonContext.Default.ListingPage);
        var actual = market.RefreshCommand.ExecuteAsync(null);
        try
        {
            await ProfileWait(entered.Task);
            if (transition == "clear")
            {
                market.ClearPrivateContext(); Assert.Equal("", market.Query); Assert.Equal("", market.BrowseRegion); Assert.Equal("", market.BrowseCategory);
                Assert.False(market.MarketBrowseNeedsRefresh);
            }
            else if (transition == "account-aba") { var account = session.Account!; session.Account = account with { AccountId = Guid.NewGuid() }; session.Account = account; }
            else { var profile = session.CurrentProfile!; session.CurrentProfile = profile with { Id = Guid.NewGuid() }; session.CurrentProfile = profile; }
            market.Status = "New actor view"; reply.TrySetResult(result); await actual;
            Assert.Empty(market.Listings); Assert.False(market.HasMore); Assert.Equal("New actor view", market.Status);
        }
        finally { reply.TrySetResult(result); await actual; }
    }

    [AvaloniaFact]
    public async Task R1207HavenRetainsItsOriginalRegionQueryAndV1DraftOwnership()
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session);
        using var haven = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "r1207-haven.json")), false);
        haven.Region = "Original Haven filter"; haven.Query = "Original search"; var draft = haven.CaptureDraft().ToJsonString();
        haven.BrowseRegion = "Ignored Market filter"; haven.BrowseCategory = "fish";
        Assert.Equal("", haven.BrowseRegion); Assert.Equal("", haven.BrowseCategory); Assert.False(haven.MarketBrowseNeedsRefresh);
        Assert.Equal(draft, haven.CaptureDraft().ToJsonString());
        http.Route = (request, _) =>
        {
            Assert.Equal("/api/v1/app-services/places", request.RequestUri!.AbsolutePath);
            Assert.Contains("region=" + Uri.EscapeDataString(haven.Region), request.RequestUri.Query);
            Assert.Contains("q=" + Uri.EscapeDataString(haven.Query), request.RequestUri.Query);
            return Task.FromResult(Response(new Page<PlaceDto>([], null, 0), PlatformJsonContext.Default.PlacePage));
        };
        await haven.RefreshCommand.ExecuteAsync(null); Assert.Equal("Original Haven filter", haven.Region);
    }

    [AvaloniaFact]
    public async Task R1207RowsCallbackCannotAcknowledgeOldFilterOrInstallItsCursor()
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        var row = MarketReturnedForSave(session); var changed = false;
        http.Route = (_, _) => Task.FromResult(Response(new Page<ListingDto>([row], "rejected cursor", 2), PlatformJsonContext.Default.ListingPage));
        System.Collections.Specialized.NotifyCollectionChangedEventHandler observer = (_, args) =>
        {
            if (changed || args.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Add) return;
            changed = true; market.BrowseRegion = "Newer filter";
        };
        market.Listings.CollectionChanged += observer;
        try { await market.RefreshCommand.ExecuteAsync(null); }
        finally { market.Listings.CollectionChanged -= observer; }
        // The first actual Add already happened; no rollback or atomic-row-set claim.
        Assert.True(changed); Assert.Equal(row.Id, Assert.Single(market.Listings).Id);
        Assert.Equal("Newer filter", market.BrowseRegion); Assert.True(market.MarketBrowseNeedsRefresh); Assert.False(market.HasMore);
    }

    [AvaloniaFact]
    public async Task R1207ClearRetainsReentrantNewBrowseInputsWithoutKeepingOldPrivateRaw()
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); FillMarketForSave(market);
        market.Query = "Old search"; market.BrowseRegion = "Old filter"; market.BrowseCategory = "fish"; var reentered = false;
        System.ComponentModel.PropertyChangedEventHandler observer = (_, args) =>
        {
            if (reentered || args.PropertyName != nameof(market.Name)) return;
            reentered = true; market.Query = "New search"; market.BrowseRegion = "New filter"; market.BrowseCategory = "equipment";
        };
        market.PropertyChanged += observer;
        try { market.ClearPrivateContext(); }
        finally { market.PropertyChanged -= observer; }
        Assert.True(reentered); Assert.Equal("", market.Name); Assert.Equal("", market.Region); Assert.Equal("", market.Category);
        Assert.Equal("New search", market.Query); Assert.Equal("New filter", market.BrowseRegion); Assert.Equal("equipment", market.BrowseCategory);
        Assert.True(market.MarketBrowseNeedsRefresh); Assert.False(market.HasMore);
    }

    [AvaloniaFact]
    public async Task R1207RefreshFromFilterChangingCannotPublishItsOldScalarAfterTheCommit()
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        market.BrowseRegion = "Old region"; var row = MarketReturnedForSave(session); var entered = ProfileSignal();
        var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? originalRefresh = null;
        http.Route = (request, _) =>
        {
            Assert.Contains("region=" + Uri.EscapeDataString("Old region"), request.RequestUri!.Query);
            entered.TrySetResult(); return reply.Task;
        };
        using var result = Response(new Page<ListingDto>([row], "old scalar cursor", 1), PlatformJsonContext.Default.ListingPage);
        System.ComponentModel.PropertyChangingEventHandler observer = (_, args) =>
        {
            if (args.PropertyName != nameof(market.BrowseRegion) || originalRefresh is not null) return;
            originalRefresh = market.RefreshCommand.ExecuteAsync(null);
            // Source-case scheduling only: the worker has no UI synchronization context.
            // Wait for the actual HTTP entry so the setter commits while its real response is held.
            ProfileWait(entered.Task).GetAwaiter().GetResult();
        };
        market.PropertyChanging += observer;
        var setter = Task.Run(() => market.BrowseRegion = "Committed new region");
        try
        {
            await ProfileWait(entered.Task); await setter; Assert.NotNull(originalRefresh); Assert.False(originalRefresh!.IsCompleted);
            Assert.Equal("Committed new region", market.BrowseRegion); market.Status = "Current filter notice";
            reply.TrySetResult(result); await originalRefresh;
            Assert.Empty(market.Listings); Assert.False(market.HasMore); Assert.True(market.MarketBrowseNeedsRefresh);
            Assert.Equal("Current filter notice", market.Status); Assert.False(market.IsBusy);
        }
        finally
        {
            market.PropertyChanging -= observer; reply.TrySetResult(result); await setter;
            if (originalRefresh is not null) await originalRefresh;
        }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task R1207CompletedFilterCallbackRefreshIsInvalidatedOnlyBeforeTheActualCommit(bool changed)
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        market.BrowseRegion = "Old region"; Task? originalRefresh = null; var queries = new List<string>();
        http.Route = (request, _) =>
        {
            queries.Add(request.RequestUri!.Query);
            return Task.FromResult(Response(new Page<ListingDto>([], "accepted cursor", 2), PlatformJsonContext.Default.ListingPage));
        };
        void CompleteActualRefresh()
        {
            if (originalRefresh is not null) return;
            originalRefresh = market.RefreshCommand.ExecuteAsync(null);
            ProfileWait(originalRefresh).GetAwaiter().GetResult();
            Assert.True(market.HasMore); Assert.False(market.MarketBrowseNeedsRefresh);
        }
        System.ComponentModel.PropertyChangingEventHandler before = (_, args) =>
        { if (!changed && args.PropertyName == nameof(market.BrowseRegion)) CompleteActualRefresh(); };
        System.ComponentModel.PropertyChangedEventHandler after = (_, args) =>
        { if (changed && args.PropertyName == nameof(market.BrowseRegion)) CompleteActualRefresh(); };
        market.PropertyChanging += before; market.PropertyChanged += after;
        // Test scheduling only; originalRefresh is the actual generated command Task, not this envelope.
        var setter = Task.Run(() => market.BrowseRegion = "Committed region");
        try
        {
            await setter; Assert.NotNull(originalRefresh); await originalRefresh!; Assert.Single(queries);
            Assert.Contains("region=" + Uri.EscapeDataString(changed ? "Committed region" : "Old region"), queries[0]);
            Assert.Equal("Committed region", market.BrowseRegion);
            Assert.Equal(changed, market.HasMore); Assert.Equal(!changed, market.MarketBrowseNeedsRefresh);
            await market.MoreCommand.ExecuteAsync(null); Assert.Equal(changed ? 2 : 1, queries.Count);
            if (changed) Assert.Contains("cursor=" + Uri.EscapeDataString("accepted cursor"), queries[1]);
            else
            {
                await market.RefreshCommand.ExecuteAsync(null); Assert.Equal(2, queries.Count);
                Assert.Contains("region=" + Uri.EscapeDataString("Committed region"), queries[1]); Assert.DoesNotContain("cursor=", queries[1]);
                Assert.True(market.HasMore); Assert.False(market.MarketBrowseNeedsRefresh);
            }
        }
        finally
        {
            market.PropertyChanging -= before; market.PropertyChanged -= after; await setter;
            if (originalRefresh is not null) await originalRefresh;
        }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task R1207CompletedRefreshInsideClearKeepsOnlyAnExactlyCurrentAcceptedCursor(bool alreadyEmpty)
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); FillMarketForSave(market);
        if (!alreadyEmpty) { market.Query = "Old search"; market.BrowseRegion = "Old filter"; market.BrowseCategory = "fish"; }
        Task? originalRefresh = null; var queries = new List<string>(); var row = MarketReturnedForSave(session);
        http.Route = (request, _) =>
        {
            queries.Add(request.RequestUri!.Query);
            return Task.FromResult(Response(new Page<ListingDto>([row], "inside clear cursor", 2), PlatformJsonContext.Default.ListingPage));
        };
        System.ComponentModel.PropertyChangedEventHandler observer = (_, args) =>
        {
            if (args.PropertyName != nameof(market.Listings) || originalRefresh is not null) return;
            originalRefresh = market.RefreshCommand.ExecuteAsync(null);
            ProfileWait(originalRefresh).GetAwaiter().GetResult();
            Assert.True(market.HasMore); Assert.False(market.MarketBrowseNeedsRefresh);
        };
        market.PropertyChanged += observer;
        var clear = Task.Run(market.ClearPrivateContext); // Scheduling envelope only, distinct from the actual Refresh Task.
        try
        {
            await clear; Assert.NotNull(originalRefresh); await originalRefresh!;
            Assert.Equal("", market.Query); Assert.Equal("", market.BrowseRegion); Assert.Equal("", market.BrowseCategory);
            Assert.Equal("", market.Name); Assert.Equal("", market.Region); Assert.Equal("", market.Category);
            Assert.Equal(row.Id, Assert.Single(market.Listings).Id); // A genuine reentrant page was received; no rollback claim.
            Assert.Equal(alreadyEmpty, market.HasMore); Assert.Equal(!alreadyEmpty, market.MarketBrowseNeedsRefresh);
            await market.MoreCommand.ExecuteAsync(null); Assert.Equal(alreadyEmpty ? 2 : 1, queries.Count);
            if (alreadyEmpty) Assert.Contains("cursor=" + Uri.EscapeDataString("inside clear cursor"), queries[1]);
            else
            {
                await market.RefreshCommand.ExecuteAsync(null); Assert.Equal(2, queries.Count); Assert.DoesNotContain("cursor=", queries[1]);
                Assert.DoesNotContain(Uri.EscapeDataString("Old filter"), queries[1]); Assert.False(market.MarketBrowseNeedsRefresh);
            }
        }
        finally
        {
            market.PropertyChanged -= observer; await clear;
            if (originalRefresh is not null) await originalRefresh;
        }
    }

    [AvaloniaTheory]
    [InlineData("rows")] [InlineData("status")] [InlineData("has-more")] [InlineData("refresh-notice")]
    public async Task R1207ReceivedPageWithFailedPublicationCannotReuseThePriorCursor(string point)
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review);
        var row = MarketReturnedForSave(session); var later = row with { Id = Guid.NewGuid() }; var calls = 0;
        http.Route = (_, _) =>
        {
            calls++;
            return Task.FromResult(Response(new Page<ListingDto>(calls == 1 ? [row] : [later], "received cursor", 3), PlatformJsonContext.Default.ListingPage));
        };
        await market.RefreshCommand.ExecuteAsync(null); Assert.True(market.HasMore); Assert.False(market.MarketBrowseNeedsRefresh);
        if (point == "status") market.Status = "Before received-page publication";
        var first = new IOException("Original received-page publication callback"); var thrown = false;
        System.Collections.Specialized.NotifyCollectionChangedEventHandler rows = (_, args) =>
        {
            if (!thrown && point == "rows" && args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add)
            { thrown = true; throw first; }
        };
        System.ComponentModel.PropertyChangedEventHandler notice = (_, args) =>
        {
            if (thrown) return;
            if (point == "status" && args.PropertyName == nameof(market.Status)
                || point == "has-more" && args.PropertyName == nameof(market.HasMore) && market.HasMore
                || point == "refresh-notice" && args.PropertyName == nameof(market.MarketBrowseNeedsRefresh) && !market.MarketBrowseNeedsRefresh)
            { thrown = true; throw first; }
        };
        market.Listings.CollectionChanged += rows; market.PropertyChanged += notice;
        var actual = market.MoreCommand.ExecuteAsync(null);
        try { Assert.Same(first, await Record.ExceptionAsync(() => actual)); }
        finally { market.Listings.CollectionChanged -= rows; market.PropertyChanged -= notice; }
        Assert.True(thrown); Assert.True(actual.IsFaulted); Assert.Equal(2, calls);
        Assert.Equal(new[] { row.Id, later.Id }, market.Listings.Select(item => item.Id)); // Actual mutation precedes callback failure.
        Assert.False(market.HasMore); Assert.True(market.MarketBrowseNeedsRefresh);
        await market.MoreCommand.ExecuteAsync(null); Assert.Equal(2, calls);
        await market.RefreshCommand.ExecuteAsync(null); Assert.Equal(3, calls); Assert.Single(market.Listings); Assert.False(market.MarketBrowseNeedsRefresh);
    }

    // R1208 actor-counter-specific baseline fence. These source definitions are UNCOMPILED_UNRUN.
    [AvaloniaTheory]
    [InlineData("account")] [InlineData("profile")]
    public async Task R1208MarketExhaustedActorRevisionKeepsActualReturnedSaveButCannotInstallItsBaseline(string actor)
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); FillMarketForSave(market);
        var account = session.Account!; var profile = session.CurrentProfile!; var context = session.ContextVersion; var changes = 0;
        EventHandler changed = (_, _) => changes++; session.ContextChanged += changed;
        // Test-only original counter seed BEFORE Save; no production reset or callback seam.
        typeof(DiscoveryViewModel).GetField("_marketActorRevision", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(market, long.MaxValue);
        market.Description = "Submitted at actor maximum"; var baseline = market.CaptureDraft(); var recovery = market.MarketRecovery;
        var entered = ProfileSignal(); var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var sends = 0;
        http.Route = (request, _) => { if (!MarketListingRequest(request)) return null; sends++; entered.TrySetResult(); return reply.Task; };
        var actual = market.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await ProfileWait(entered.Task); var work = Assert.Single(market.MarketSubmissions);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.SendTask is not null, actual);
            Assert.Equal(long.MaxValue, work.Values.Context.ActorPublicationRevision); Assert.Same(actual, work.ProducerTask); Assert.False(work.SendTask!.IsCompleted);
            if (actor == "account") { session.Account = account with { AccountId = Guid.NewGuid() }; session.Account = account; }
            else { session.CurrentProfile = profile with { Id = Guid.NewGuid() }; session.CurrentProfile = profile; }
            var first = Assert.IsType<OverflowException>(market.FirstMarketCaptureFailure);
            Assert.Same(account, session.Account); Assert.Same(profile, session.CurrentProfile); Assert.Equal(context, session.ContextVersion); Assert.Equal(0, changes);
            Assert.Same(recovery, market.MarketRecovery); Assert.False(work.OriginalToken.IsCancellationRequested);
            market.Name = "Later raw survives actor failure"; market.Status = "New actor notice";
            reply.TrySetResult(Response(MarketReply(work), PlatformJsonContext.Default.ListingDto)); await actual;
            var received = await work.SendTask;
            Assert.Same(received, work.ReturnedValue); Assert.Same(received, work.Action.ActualReturnedValue); Assert.True(work.ReturnObserved);
            Assert.True(work.SendTask.IsCompletedSuccessfully); Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.CommandTask);
            Assert.Null(work.RequiredSendFailure); Assert.Null(work.SavedBaselineAcknowledgement); Assert.False(work.ResponseRejected);
            Assert.Null(work.FirstFailure); Assert.Null(work.BookkeepingFailure); Assert.Same(first, market.FirstMarketCaptureFailure);
            var current = market.CaptureDraft(); Assert.Equal(baseline["editorId"]?.ToJsonString(), current["editorId"]?.ToJsonString());
            Assert.Equal(baseline["revision"]?.ToJsonString(), current["revision"]?.ToJsonString()); Assert.Equal(baseline["saved"]!.GetValue<string>(), current["saved"]!.GetValue<string>());
            Assert.Equal("Later raw survives actor failure", market.Name); Assert.Equal("New actor notice", market.Status); Assert.False(market.IsBusy);
            Assert.Equal(1, sends); Assert.Equal(1, market.MarketRetentionScope.ChargedCustodyFrames); Assert.False(work.Action.IsExplicitlyRetired);
        }
        finally { session.ContextChanged -= changed; reply.TrySetException(new IOException("Release original test response")); await actual; }
    }

    [AvaloniaTheory]
    [InlineData("account")] [InlineData("profile")]
    public async Task R1208HavenExhaustedActorRevisionKeepsActualReturnedSaveButCannotInstallItsBaseline(string actor)
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var haven = HavenEditor(session, review); FillHavenForSave(haven);
        var account = session.Account!; var profile = session.CurrentProfile!; var context = session.ContextVersion; var changes = 0;
        EventHandler changed = (_, _) => changes++; session.ContextChanged += changed;
        typeof(DiscoveryViewModel).GetField("_havenActorRevision", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(haven, long.MaxValue);
        haven.Description = "Submitted at actor maximum"; var baseline = haven.CaptureDraft(); var recovery = haven.HavenRecovery;
        var entered = ProfileSignal(); var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var sends = 0;
        http.Route = (request, _) => { if (!HavenSaveRequest(request)) return null; sends++; entered.TrySetResult(); return reply.Task; };
        var actual = haven.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await ProfileWait(entered.Task); var work = Assert.Single(haven.HavenSubmissions);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.SendTask is not null, actual);
            Assert.Equal(long.MaxValue, work.Values.Context.ActorPublicationRevision); Assert.Same(actual, work.ProducerTask); Assert.False(work.SendTask!.IsCompleted);
            if (actor == "account") { session.Account = account with { AccountId = Guid.NewGuid() }; session.Account = account; }
            else { session.CurrentProfile = profile with { Id = Guid.NewGuid() }; session.CurrentProfile = profile; }
            var first = Assert.IsType<OverflowException>(haven.FirstHavenCaptureFailure);
            Assert.Same(account, session.Account); Assert.Same(profile, session.CurrentProfile); Assert.Equal(context, session.ContextVersion); Assert.Equal(0, changes);
            Assert.Same(recovery, haven.HavenRecovery); Assert.False(work.OriginalToken.IsCancellationRequested);
            haven.Name = "Later Haven raw survives"; haven.Status = "New Haven actor notice";
            reply.TrySetResult(Response(HavenReply(work), PlatformJsonContext.Default.PlaceDto)); await actual;
            var received = await work.SendTask;
            Assert.Same(received, work.ReturnedValue); Assert.Same(received, work.Action.ActualReturnedValue); Assert.True(work.ReturnObserved);
            Assert.True(work.SendTask.IsCompletedSuccessfully); Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.CommandTask);
            Assert.Null(work.RequiredSendFailure); Assert.Null(work.SavedBaselineAcknowledgement); Assert.False(work.ResponseRejected);
            Assert.Null(work.FirstFailure); Assert.Null(work.BookkeepingFailure); Assert.Same(first, haven.FirstHavenCaptureFailure);
            var current = haven.CaptureDraft(); Assert.Equal(baseline["editorId"]?.ToJsonString(), current["editorId"]?.ToJsonString());
            Assert.Equal(baseline["revision"]?.ToJsonString(), current["revision"]?.ToJsonString()); Assert.Equal(baseline["saved"]!.GetValue<string>(), current["saved"]!.GetValue<string>());
            Assert.Equal(baseline["snapshot"]?.ToJsonString(), current["snapshot"]?.ToJsonString()); Assert.Equal("Later Haven raw survives", haven.Name);
            Assert.Equal("New Haven actor notice", haven.Status); Assert.False(haven.IsBusy); Assert.Equal(1, sends);
            Assert.Equal(1, haven.HavenRetentionScope.ChargedCustodyFrames); Assert.False(work.Action.IsExplicitlyRetired);
        }
        finally { session.ContextChanged -= changed; reply.TrySetException(new IOException("Release original test response")); await actual; }
    }

    [AvaloniaFact]
    public async Task R1208UnrelatedMarketInputRevisionFailureKeepsTheOriginalKnownBaselinePolicy()
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateMarketSessionAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); FillMarketForSave(market);
        var entered = ProfileSignal(); var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route = (request, _) => { if (!MarketListingRequest(request)) return null; entered.TrySetResult(); return reply.Task; };
        var actual = market.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await ProfileWait(entered.Task); var work = Assert.Single(market.MarketSubmissions);
            // A DIFFERENT existing failure path: no actor setter/counter failure occurs.
            typeof(DiscoveryViewModel).GetField("_marketInputRevision", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(market, long.MaxValue);
            market.Name = "Later raw after input revision exhaustion";
            var first = Assert.IsType<OverflowException>(market.FirstMarketCaptureFailure);
            reply.TrySetResult(Response(MarketReply(work), PlatformJsonContext.Default.ListingDto)); await actual;
            Assert.Same(await work.SendTask!, work.ReturnedValue); Assert.Same(work.ReturnedValue, work.SavedBaselineAcknowledgement);
            Assert.Equal(work.ReturnedValue!.Id.ToString(), market.CaptureDraft()["editorId"]!.GetValue<string>());
            Assert.Equal("Later raw after input revision exhaustion", market.Name); Assert.Same(first, market.FirstMarketCaptureFailure);
            Assert.Null(work.FirstFailure); Assert.False(work.Action.IsExplicitlyRetired); Assert.True(market.HasDraft); Assert.False(market.IsBusy);
        }
        finally { reply.TrySetException(new IOException("Release original test response")); await actual; }
    }

}

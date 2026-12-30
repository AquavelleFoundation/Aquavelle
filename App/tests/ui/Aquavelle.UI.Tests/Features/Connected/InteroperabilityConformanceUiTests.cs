// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Client;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Features.Projects;
using Aquavelle.UI.Localization;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed class InteroperabilityConformanceUiTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-ui-conformance-" + Guid.NewGuid().ToString("N"));

    [AvaloniaFact]
    public async Task Case01_StaleRevisionConflictOnProjectSave_PreservesUnsavedDraftWithoutRetry()
    {
        var handler = new StubGatewayHandler();
        using var session = await CreateSignedInSessionAsync(handler);
        var locale = new AppLocaleService(Path.Combine(_directory, "locale-case01.json"));
        using var editor = new CloudProjectsViewModel(session, locale, new NoAttachments());

        var projectId = Guid.NewGuid();
        var originalTask = new ProjectTaskDto(Guid.NewGuid(), "Check skimmer", false);
        var serverRev1 = new ProjectDto(
            projectId,
            session.CurrentProfile!.Id,
            "Reef Tank",
            "Original description",
            "Original notes",
            "Original plan",
            "en",
            Revision: 1,
            UpdatedAtUtc: new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero),
            Tasks: [originalTask],
            Observations: [],
            Media: []);

        var putCount = 0;
        handler.Route = (request, _) =>
        {
            if (request.Method == HttpMethod.Get &&
                request.RequestUri!.AbsolutePath.Equals($"/api/v1/app-services/projects/{projectId:D}", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonOk(serverRev1, PlatformJsonContext.Default.ProjectDto));
            }
            if (request.Method == HttpMethod.Put &&
                request.RequestUri!.AbsolutePath.Equals($"/api/v1/app-services/projects/{projectId:D}", StringComparison.Ordinal))
            {
                putCount++;
                return Task.FromResult(ProblemResponse(HttpStatusCode.Conflict, "revision_conflict", "Project revision 1 is stale; current revision is 2."));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        };

        await editor.OpenProjectAsync(projectId);
        Assert.Equal("Reef Tank", editor.Name);

        editor.Name = "User Unsaved Conflict Name";
        editor.Description = "User Unsaved Conflict Description";
        Assert.True(editor.HasDraft);

        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(1, putCount);
        Assert.Equal("User Unsaved Conflict Name", editor.Name);
        Assert.Equal("User Unsaved Conflict Description", editor.Description);
        Assert.True(editor.HasDraft);
        Assert.NotNull(editor.Selected);
        Assert.Equal(1L, editor.Selected!.Revision);
        Assert.Contains("revision 1 is stale", editor.Status, StringComparison.OrdinalIgnoreCase);

        // Refreshing project list does not silently overwrite the active unsaved draft.
        var serverRev2 = serverRev1 with { Name = "Server Newer Name", Revision = 2 };
        handler.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.Equals("/api/v1/app-services/projects", StringComparison.Ordinal))
                return Task.FromResult(JsonOk(new Page<ProjectDto>([serverRev2], null, 1), PlatformJsonContext.Default.ProjectPage));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        };
        await editor.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("User Unsaved Conflict Name", editor.Name);
        Assert.True(editor.HasDraft);
    }

    [AvaloniaFact]
    public async Task Case02_LostManualObservationCreateAndStaleTaskRevision_PreserveDraftsWithoutDedupOrRetry()
    {
        var handler = new StubGatewayHandler();
        using var session = await CreateSignedInSessionAsync(handler);
        var locale = new AppLocaleService(Path.Combine(_directory, "locale-case02.json"));
        using var editor = new CloudProjectsViewModel(session, locale, new NoAttachments());

        var projectId = Guid.NewGuid();
        var taskId = Guid.NewGuid();
        var serverProject = new ProjectDto(
            projectId,
            session.CurrentProfile!.Id,
            "Planted Bowl",
            "Desc",
            "Notes",
            "Plan",
            "en",
            Revision: 5,
            UpdatedAtUtc: new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero),
            Tasks: [new ProjectTaskDto(taskId, "Trim moss", false)],
            Observations: [],
            Media: []);

        var observationCalls = 0;
        var taskCalls = 0;
        ManualObservationDto? capturedObservation = null;
        ProjectTaskDto? capturedTask = null;
        bool hasIdempotencyHeader = false;

        handler.Route = async (request, ct) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path.Equals($"/api/v1/app-services/projects/{projectId:D}", StringComparison.Ordinal))
                return JsonOk(serverProject, PlatformJsonContext.Default.ProjectDto);

            if (request.Method == HttpMethod.Post && path.EndsWith("/observations", StringComparison.Ordinal))
            {
                observationCalls++;
                hasIdempotencyHeader |= request.Headers.Contains("Idempotency-Key");
                var body = await request.Content!.ReadAsStringAsync(ct);
                capturedObservation = JsonSerializer.Deserialize(body, PlatformJsonContext.Default.ManualObservationDto);
                throw new HttpRequestException("Connection lost after server accepted observation.");
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/tasks", StringComparison.Ordinal))
            {
                taskCalls++;
                var body = await request.Content!.ReadAsStringAsync(ct);
                capturedTask = JsonSerializer.Deserialize(body, PlatformJsonContext.Default.ProjectTaskDto);
                return ProblemResponse(HttpStatusCode.Conflict, "revision_conflict", "Task revision 5 is stale.");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };

        await editor.OpenProjectAsync(projectId);

        // 1) Manual observation create sends Guid.Empty, zero Idempotency-Key, does not retry on lost response, and preserves draft.
        editor.ObservationSubject = "pH test";
        editor.ObservationValue = "6.8";
        editor.ObservationUnit = "pH";
        editor.ObservationNotes = "Before CO2";
        await editor.AddObservationCommand.ExecuteAsync(null);

        Assert.Equal(1, observationCalls);
        Assert.False(hasIdempotencyHeader);
        Assert.NotNull(capturedObservation);
        Assert.Equal(Guid.Empty, capturedObservation!.Id);
        Assert.Equal("pH test", editor.ObservationSubject);
        Assert.Equal("6.8", editor.ObservationValue);
        Assert.Equal("Before CO2", editor.ObservationNotes);
        Assert.Empty(editor.Observations);

        // 2) Contrast existing task edit: carries ExpectedRevision = 5, 409 preserves task draft without auto-retry.
        editor.SelectedTask = serverProject.Tasks[0];
        editor.EditTaskCommand.Execute(null);
        editor.TaskTitle = "Trim moss and fern";
        editor.TaskCompleted = true;
        await editor.SaveTaskCommand.ExecuteAsync(null);

        Assert.Equal(1, taskCalls);
        Assert.NotNull(capturedTask);
        Assert.Equal(taskId, capturedTask!.Id);
        Assert.Equal(5L, capturedTask.ExpectedRevision);
        Assert.Equal("Trim moss and fern", editor.TaskTitle);
        Assert.True(editor.TaskCompleted);
    }

    [AvaloniaTheory]
    [InlineData(HttpStatusCode.Conflict, "idempotency_key_mismatch", "Idempotency key does not match prior execution.")]
    [InlineData(HttpStatusCode.Gone, "approval_expired", "Approval token has expired.")]
    [InlineData(HttpStatusCode.Conflict, "capability_version_mismatch", "Capability schema version changed.")]
    public async Task Case05_ActionReview_409And410FailuresAndLostResponse_PreserveAttemptedAndRecoverReceipt(
        HttpStatusCode statusCode,
        string code,
        string detail)
    {
        var handler = new StubGatewayHandler();
        using var session = await CreateSignedInSessionAsync(handler);
        using var review = new ActionReviewViewModel(session);

        var prepared = CreatePreparedAction(session, DateTimeOffset.UtcNow.AddMinutes(10));
        var execCount = 0;
        var receiptCount = 0;
        JsonObject? persistedDraft = null;
        review.PersistBeforeEffectAsync = _ =>
        {
            persistedDraft = review.CaptureDraft();
            return Task.CompletedTask;
        };

        handler.Route = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/execute", StringComparison.Ordinal))
            {
                execCount++;
                return Task.FromResult(ProblemResponse(statusCode, code, detail));
            }
            if (path.EndsWith("/receipt", StringComparison.Ordinal))
            {
                receiptCount++;
                return Task.FromResult(JsonOk(
                    new ActionReceiptDto { ActionId = prepared.Id, Status = "failed", Message = detail },
                    PlatformJsonContext.Default.ActionReceiptDto));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        };

        review.Present("app-services", prepared);
        Assert.True(review.CanApproveCurrentAction);

        await review.ApproveCommand.ExecuteAsync(null);

        Assert.Equal(1, execCount);
        Assert.False(review.CanApprove);
        Assert.False(review.CanApproveCurrentAction);
        Assert.True(persistedDraft!["attempted"]!.GetValue<bool>());
        Assert.Equal("unknown", review.Receipt!.Status);
        Assert.Equal(AppText.Get("ui.the.outcome.is.unknown.approval.will.not.be.resent.automatically"), review.Status);
        var apiError = Assert.IsType<PlatformApiException>(review.LastApprovalOperation?.FirstFailure);
        Assert.Equal(statusCode, apiError.StatusCode);
        Assert.Equal(code, apiError.Problem.Code);
        Assert.Equal(detail, apiError.Problem.Detail);

        // Cannot re-execute once attempted; receipt check recovers current server receipt without re-posting execute.
        await review.ApproveCommand.ExecuteAsync(null);
        Assert.Equal(1, execCount);

        await review.CheckReceiptCommand.ExecuteAsync(null);
        Assert.Equal(1, receiptCount);
        Assert.Equal(1, execCount);
        Assert.Equal("failed", review.Receipt!.Status);
        Assert.Equal(detail, review.Status);

        // Also verify expired prepared action disables approval locally BEFORE execute.
        using var expiredReview = new ActionReviewViewModel(session);
        var expiredAction = CreatePreparedAction(session, DateTimeOffset.UtcNow.AddMinutes(-5));
        expiredReview.Present("app-services", expiredAction);
        Assert.False(expiredReview.CanApproveCurrentAction);
        await expiredReview.ApproveCommand.ExecuteAsync(null);
        Assert.Equal(1, execCount);
    }

    [AvaloniaFact]
    public async Task Case07_LostResponseAfterDeliveryAckAndNotificationMarkRead_DoNotFabricateDeliveredOrReadState()
    {
        var handler = new StubGatewayHandler();
        using var session = await CreateSignedInSessionAsync(handler, countryCode: "IN");
        using var review = new ActionReviewViewModel(session);
        var locale = new AppLocaleService(Path.Combine(_directory, "locale-case07.json"));

        // 1) Discovery enquiry delivery acknowledgement: lost POST /delivery throws cleanly, keeps Sent state & null DeliveredAtUtc.
        using var discovery = new DiscoveryViewModel(session, review, locale, market: true);
        var enquiryId = Guid.NewGuid();
        var digest = new string('b', 64);
        var created = new DateTimeOffset(2026, 12, 14, 11, 0, 0, TimeSpan.Zero);
        var sentEnquiry = new EnquiryDto(
            enquiryId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            session.CurrentProfile!.Id,
            "Is the pump still available?",
            "sent",
            created)
        {
            MessageSha256 = digest,
            DeliveredAtUtc = null
        };

        var deliveryPosts = 0;
        handler.Route = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path.Equals("/api/v1/app-services/enquiries", StringComparison.Ordinal))
                return Task.FromResult(JsonOk(new Page<EnquiryDto>([sentEnquiry], null, 1), PlatformJsonContext.Default.EnquiryPage));
            if (request.Method == HttpMethod.Post && path.Equals($"/api/v1/app-services/enquiries/{enquiryId:D}/delivery", StringComparison.Ordinal))
            {
                deliveryPosts++;
                throw new HttpRequestException("Simulated lost delivery ack response.");
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        };

        await discovery.LoadEnquiriesCommand.ExecuteAsync(null);
        Assert.Equal(1, deliveryPosts);
        var row = Assert.Single(discovery.Enquiries);
        Assert.Equal("sent", row.Status);
        Assert.Null(row.DeliveredAtUtc);
        Assert.Equal(AppText.Get("ui.enquiry.delivery.unconfirmed"), discovery.Status);

        // 2) Community notifications: lost POST /read leaves Notification.IsRead = false without fabricating read state.
        using var community = new CommunityViewModel(session, review, locale);
        var notifId = Guid.NewGuid();
        var unreadNotification = new NotificationDto(notifId, "message", "New reply", "community", Guid.NewGuid(), created, IsRead: false);
        var markReadCalls = 0;

        handler.Route = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path.Equals("/api/v1/community/notifications", StringComparison.Ordinal))
                return Task.FromResult(JsonOk(new Page<NotificationDto>([unreadNotification], null, 1), PlatformJsonContext.Default.NotificationPage));
            if (request.Method == HttpMethod.Post && path.Equals($"/api/v1/community/notifications/{notifId:D}/read", StringComparison.Ordinal))
            {
                markReadCalls++;
                throw new HttpRequestException("Lost mark-read HTTP response.");
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        };

        await community.LoadNotificationsCommand.ExecuteAsync(null);
        community.Notification = Assert.Single(community.Notifications);
        await community.MarkReadCommand.ExecuteAsync(null);

        Assert.Equal(1, markReadCalls);
        Assert.False(Assert.Single(community.Notifications).IsRead);
    }

    private async Task<CloudSessionViewModel> CreateSignedInSessionAsync(StubGatewayHandler handler, string countryCode = "US")
    {
        Directory.CreateDirectory(_directory);
        handler.CountryCode = countryCode;
        var session = new CloudSessionViewModel(
            new FakeAuthService(),
            Path.Combine(_directory, "gateway.json"),
            uri => new HttpClient(handler) { BaseAddress = uri })
        {
            Gateway = "https://gateway.example/",
            Issuer = "https://gateway.example",
            ClientId = "native",
            RedirectUri = "http://127.0.0.1:54123/oauth/callback"
        };
        await session.ConfigureCommand.ExecuteAsync(null);
        await session.SignInCommand.ExecuteAsync(null);
        Assert.True(session.IsSignedIn);
        return session;
    }

    private static PreparedActionDto CreatePreparedAction(CloudSessionViewModel session, DateTimeOffset expiresAtUtc) => new()
    {
        Id = Guid.NewGuid(),
        OwnerProfileId = session.CurrentProfile!.Id,
        CapabilityId = "content.document.publish",
        Summary = "Publish draft",
        PayloadSha256 = new string('a', 64),
        ApprovalToken = "test-token",
        Arguments = JsonSerializer.SerializeToElement(new JsonObject { ["audience"] = "public" }),
        ExpiresAtUtc = expiresAtUtc
    };

    private static HttpResponseMessage JsonOk<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> jsonType) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value, jsonType), Encoding.UTF8, "application/json")
        };

    private static HttpResponseMessage ProblemResponse(HttpStatusCode status, string code, string detail) =>
        new(status)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new PlatformProblem
                {
                    Type = "about:blank",
                    Title = status.ToString(),
                    Status = (int)status,
                    Code = code,
                    Detail = detail
                }, PlatformJsonContext.Default.PlatformProblem),
                Encoding.UTF8,
                "application/problem+json")
        };

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            try { Directory.Delete(_directory, recursive: true); }
            catch { }
        }
    }

    [AvaloniaFact]
    public async Task R1026_ServerCapabilitiesFederationPolicyAndDomainConflictMatrixMatchSharedPolicy()
    {
        var handler = new StubGatewayHandler();
        using var session = await CreateSignedInSessionAsync(handler);
        var capabilities = new ServerCapabilitiesDto
        {
            SchemaVersion = 1,
            ApiVersion = "v1",
            FederationSupported = false,
            Areas = ServerCapabilitiesDto.AreaIds.Select(id => new ServerAreaDeclarationDto { AreaId = id, Declaration = "configured" }).ToArray(),
        };
        session.ReadServerDeclarations = (_, _) => Task.FromResult(capabilities);
        await session.CheckServerDeclarationsCommand.ExecuteAsync(null);

        Assert.Equal("received", session.ServerDeclarationState);
        Assert.Equal(8, session.ServerDeclarations.Count);
        Assert.False(InteroperabilitySyncPolicy.IsFederationAllowed(capabilities));
        Assert.Equal(
            SyncConflictResolution.PreserveDraftAndRequireExplicitRefresh,
            InteroperabilitySyncPolicy.EvaluateConflict(DomainSyncClass.CollaborativeEdits, 409, false, false));
        Assert.Equal(
            SyncConflictResolution.ExplicitSkipDuplicateProvenance,
            InteroperabilitySyncPolicy.EvaluateConflict(DomainSyncClass.LocalDrafts, null, false, false, skipDuplicateImport: true));
    }

    private sealed class NoAttachments : ILocalAttachmentFiles
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => Task.FromResult<ChosenAttachment?>(null);
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default) =>
            Task.FromResult(new LocalAttachmentExportResult(false));
    }

    private sealed class FakeAuthService : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) =>
            Task.FromResult(new CloudSessionTokens("test-token", null, DateTimeOffset.UtcNow.AddHours(1)));
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) =>
            Task.FromResult(tokens);
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubGatewayHandler : HttpMessageHandler
    {
        public string CountryCode { get; set; } = "US";
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? Route { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/me", StringComparison.Ordinal))
            {
                var account = new AccountDto
                {
                    AccountId = Guid.NewGuid(),
                    FamilyPolicy = new FamilyPolicyDto
                    {
                        IsMinor = false,
                        CanPublish = true,
                        CanProposeKnowledgeCorrection = true,
                        CanMessage = true,
                        CanTrade = true,
                        CanControlEquipment = true,
                        HostedAiEligible = true
                    },
                    Profiles =
                    [
                        new ProfileDto
                        {
                            Id = Guid.NewGuid(),
                            DisplayName = "Personal",
                            CountryCode = CountryCode,
                            Locale = "en",
                            Revision = 1
                        }
                    ]
                };
                return Task.FromResult(JsonOk(account, PlatformJsonContext.Default.AccountDto));
            }
            return Route is not null
                ? Route(request, cancellationToken)
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}

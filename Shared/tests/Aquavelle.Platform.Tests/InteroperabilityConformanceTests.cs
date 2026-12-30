using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.Platform.Client;
using Aquavelle.Platform.Contracts;
using Xunit;

namespace Aquavelle.Platform.Tests;

public sealed class InteroperabilityConformanceTests
{
    private static readonly Uri LoopbackGateway = new("http://127.0.0.1:45123/");
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Case02_ManualObservationDto_AndCompareAndSwapProjectContracts_DoNotFabricateIdempotencyOrRetry()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict)
        {
            Content = new StringContent(
                """{"type":"about:blank","title":"Revision conflict","status":409,"detail":"Project revision changed on server.","code":"revision_conflict"}""",
                Encoding.UTF8,
                "application/problem+json")
        });
        using var http = new HttpClient(handler) { BaseAddress = LoopbackGateway };
        var profileId = Guid.NewGuid();
        var client = new PlatformClient(http, _ => Task.FromResult<string?>("tok-case02"), () => profileId);

        var observation = new ManualObservationDto(
            Guid.NewGuid(),
            "Dissolved oxygen",
            7.4,
            "mg/L",
            "Morning sample",
            BaseUtc);
        var obsJson = JsonSerializer.SerializeToNode(observation, PlatformJsonContext.Default.ManualObservationDto)!.AsObject();
        Assert.True(obsJson.ContainsKey("id"));
        Assert.False(obsJson.ContainsKey("idempotencyKey"));
        Assert.False(obsJson.ContainsKey("expectedRevision"));

        var task = new ProjectTaskDto(Guid.NewGuid(), "Check filter", false, ExpectedRevision: 4);
        var taskJson = JsonSerializer.SerializeToNode(task, PlatformJsonContext.Default.ProjectTaskDto)!.AsObject();
        Assert.Equal(4L, taskJson["expectedRevision"]!.GetValue<long>());

        var projectId = Guid.NewGuid();
        var conflict = await Assert.ThrowsAsync<PlatformApiException>(() =>
            client.SendAsync<ProjectDto>(
                HttpMethod.Put,
                $"api/v1/app-services/projects/{projectId:D}",
                new ProjectInput("Reef Tank", "Coral", "", "", "en", ExpectedRevision: 4)));

        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("revision_conflict", conflict.Problem.Code);
        Assert.Single(handler.Requests);
        Assert.DoesNotContain(handler.Requests[0].Headers, h => h.Key.Equals("Idempotency-Key", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(profileId.ToString("D"), handler.Requests[0].ProfileHeader);
        Assert.Contains("\"expectedRevision\":4", handler.Requests[0].BodyText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Case07_AcknowledgeEnquiryDelivery_EnforcesExactSha256ContractAndDoesNotRetryOrClaimHumanRead()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        });
        using var http = new HttpClient(handler) { BaseAddress = LoopbackGateway };
        var profileId = Guid.NewGuid();
        var tokenCalls = 0;
        var client = new PlatformClient(
            http,
            _ =>
            {
                tokenCalls++;
                return Task.FromResult<string?>("tok-case07");
            },
            () => profileId);

        var enquiryId = Guid.NewGuid();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.AcknowledgeEnquiryDeliveryAsync(Guid.Empty, new EnquiryDeliveryInput(new string('a', 64))));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.AcknowledgeEnquiryDeliveryAsync(enquiryId, new EnquiryDeliveryInput("")));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.AcknowledgeEnquiryDeliveryAsync(enquiryId, new EnquiryDeliveryInput(new string('a', 63))));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.AcknowledgeEnquiryDeliveryAsync(enquiryId, new EnquiryDeliveryInput(new string('g', 64))));
        Assert.Equal(0, tokenCalls);
        Assert.Empty(handler.Requests);

        var digest = new string('a', 64);
        var serverDelivered = BaseUtc.AddSeconds(12);
        var receiptDto = new EnquiryDto(
            enquiryId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            profileId,
            "Still available?",
            "delivered",
            BaseUtc)
        {
            MessageSha256 = digest,
            DeliveredAtUtc = serverDelivered
        };

        var ackHandler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(receiptDto, PlatformJsonContext.Default.EnquiryDto),
                Encoding.UTF8,
                "application/json")
        });
        using var ackHttp = new HttpClient(ackHandler) { BaseAddress = LoopbackGateway };
        var ackClient = new PlatformClient(ackHttp, _ => Task.FromResult<string?>("tok-case07"), () => profileId);

        var receipt = await ackClient.AcknowledgeEnquiryDeliveryAsync(enquiryId, new EnquiryDeliveryInput(digest));
        Assert.Equal("delivered", receipt.Status);
        Assert.Equal(BaseUtc, receipt.CreatedAtUtc);
        Assert.Equal(serverDelivered, receipt.DeliveredAtUtc);
        Assert.Equal(digest, receipt.MessageSha256);

        var wireJson = JsonSerializer.SerializeToNode(receipt, PlatformJsonContext.Default.EnquiryDto)!.AsObject();
        Assert.False(wireJson.ContainsKey("isRead"));
        Assert.False(wireJson.ContainsKey("readAtUtc"));
        Assert.Single(ackHandler.Requests);
        Assert.Equal($"/api/v1/app-services/enquiries/{enquiryId:D}/delivery", ackHandler.Requests[0].Uri.AbsolutePath);
        Assert.Equal(profileId.ToString("D"), ackHandler.Requests[0].ProfileHeader);

        // Lost response after server acknowledgement throws without retry or fabricated delivery timestamp.
        var lostHandler = new RecordingHandler(_ => throw new HttpRequestException("Connection reset after post."));
        using var lostHttp = new HttpClient(lostHandler) { BaseAddress = LoopbackGateway };
        var lostClient = new PlatformClient(lostHttp, _ => Task.FromResult<string?>("tok-case07"), () => profileId);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            lostClient.AcknowledgeEnquiryDeliveryAsync(enquiryId, new EnquiryDeliveryInput(digest)));
        Assert.Single(lostHandler.Requests);
    }

    [Fact]
    public async Task Case11_ManualObservationVsEdgeObservationAndEquipmentCommand_PreservesDistinctVersioningContracts()
    {
        var connectorObs = new ObservationDto(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "pump-1",
            "flow_lpm",
            18.5,
            "L/min",
            BaseUtc,
            BaseUtc.AddSeconds(2),
            "good",
            "factory",
            Version: 7);
        var obsNode = JsonSerializer.SerializeToNode(connectorObs, PlatformJsonContext.Default.ObservationDto)!.AsObject();
        Assert.Equal(7L, obsNode["version"]!.GetValue<long>());
        Assert.Equal("good", obsNode["quality"]!.GetValue<string>());
        Assert.Equal("factory", obsNode["calibration"]!.GetValue<string>());

        using var argsDoc = JsonDocument.Parse("""{"targetLpm":15}""");
        var command = new EquipmentCommandInput("pump.set-flow", argsDoc.RootElement.Clone(), ExpectedObservationVersion: 7);
        var cmdNode = JsonSerializer.SerializeToNode(command, PlatformJsonContext.Default.EquipmentCommandInput)!.AsObject();
        Assert.Equal(7L, cmdNode["expectedObservationVersion"]!.GetValue<long>());

        var manualObs = new ManualObservationDto(Guid.NewGuid(), "Manual pH", 7.1, "pH", "Test strip", BaseUtc);
        var manualNode = JsonSerializer.SerializeToNode(manualObs, PlatformJsonContext.Default.ManualObservationDto)!.AsObject();
        Assert.False(manualNode.ContainsKey("version"));
        Assert.False(manualNode.ContainsKey("expectedObservationVersion"));

        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict)
        {
            Content = new StringContent(
                """{"type":"about:blank","title":"Stale state","status":409,"detail":"Observation version advanced.","code":"observation_version_mismatch"}""",
                Encoding.UTF8,
                "application/problem+json")
        });
        using var http = new HttpClient(handler) { BaseAddress = LoopbackGateway };
        var profileId = Guid.NewGuid();
        var client = new PlatformClient(http, _ => Task.FromResult<string?>("tok-case11"), () => profileId);

        var conflict = await Assert.ThrowsAsync<PlatformApiException>(() =>
            client.SendAsync<ActionReceiptDto>(HttpMethod.Post, "api/v1/ask/commands", command));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("http://other.invalid/api/v1/workspace")]
    [InlineData("https://other.invalid/api/v1/workspace")]
    [InlineData("//other.invalid/api/v1/workspace")]
    [InlineData("api/v1/../admin")]
    [InlineData("api/v2/workspace")]
    [InlineData("api/v1/workspace\\escape")]
    [InlineData("api/v1/workspace#fragment")]
    public async Task Case14_PlatformClient_RejectsCrossOriginAndNonVersionedRoutesBeforeSending(string relativePath)
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://gateway.aquavelle.example/") };
        var profileId = Guid.NewGuid();
        var tokenCalled = false;
        var client = new PlatformClient(
            http,
            _ =>
            {
                tokenCalled = true;
                return Task.FromResult<string?>("tok-case14");
            },
            () => profileId);

        await Assert.ThrowsAsync<ArgumentException>(() => client.GetAsync<ProjectDto>(relativePath));
        Assert.False(tokenCalled);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Case14_ReadServerCapabilities_RejectsUnsupportedContractsRedirectsAndOversizedBodies()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            PlatformClient.ReadServerCapabilitiesAsync(new Uri("http://gateway.aquavelle.example/")));

        // 1) Redirect response must be rejected (no auto-redirect adoption).
        await WithSingleLoopbackResponseAsync(
            "HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:9999/api/v1/capabilities\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
            async uri =>
            {
                await Assert.ThrowsAnyAsync<Exception>(() => PlatformClient.ReadServerCapabilitiesAsync(uri));
            });

        // 2) Unsupported schema / federation / area count must fail ServerCapabilitiesDto.IsSupported.
        var unsupportedCaps = new ServerCapabilitiesDto
        {
            SchemaVersion = 2,
            ApiVersion = "v1",
            FederationSupported = false,
            Areas = ServerCapabilitiesDto.AreaIds
                .Select(id => new ServerAreaDeclarationDto { AreaId = id, Declaration = "configured" })
                .ToArray()
        };
        Assert.False(ServerCapabilitiesDto.IsSupported(unsupportedCaps));
        Assert.Throws<NotSupportedException>(() => ServerCapabilitiesDto.CopySupported(unsupportedCaps));

        var federatedCaps = unsupportedCaps with { SchemaVersion = 1, FederationSupported = true };
        Assert.False(ServerCapabilitiesDto.IsSupported(federatedCaps));

        var duplicateAreaCaps = unsupportedCaps with
        {
            SchemaVersion = 1,
            Areas = Enumerable.Repeat(new ServerAreaDeclarationDto { AreaId = "stream", Declaration = "configured" }, 8).ToArray()
        };
        Assert.False(ServerCapabilitiesDto.IsSupported(duplicateAreaCaps));

        await WithSingleLoopbackResponseAsync(
            BuildJsonHttpResponse(JsonSerializer.Serialize(federatedCaps, PlatformJsonContext.Default.ServerCapabilitiesDto)),
            async uri =>
            {
                await Assert.ThrowsAsync<NotSupportedException>(() => PlatformClient.ReadServerCapabilitiesAsync(uri));
            });

        // 3) Oversized capabilities response (> 16 KiB) must be rejected cleanly.
        var hugeBody = "{\"schemaVersion\":1,\"apiVersion\":\"v1\",\"federationSupported\":false,\"areas\":[],\"pad\":\""
            + new string('x', ServerCapabilitiesDto.MaximumResponseBytes + 512) + "\"}";
        await WithSingleLoopbackResponseAsync(
            BuildJsonHttpResponse(hugeBody),
            async uri =>
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => PlatformClient.ReadServerCapabilitiesAsync(uri));
            });
    }

    [Fact]
    public void ProjectSnapshotInspector_RejectsSchemaMismatchOversizeNonFormCInvalidUtf8AndOverLimitCollections()
    {
        var accountId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var snapshot = new ProjectExportSnapshotDto(
            ProjectSnapshotInspector.Format,
            SchemaVersion: 1,
            accountId,
            ownerId,
            projectId,
            Revision: 9,
            BaseUtc,
            BaseUtc.AddMinutes(5),
            new ProjectExportDataDto(
                "Coral Study",
                "Description",
                "Notes",
                "Plan",
                "en",
                [new ProjectTaskDto(Guid.NewGuid(), "Task 1", false, null)],
                [new ManualObservationDto(Guid.NewGuid(), "Salinity", 35.0, "ppt", "Refractometer", BaseUtc)],
                [new ProjectExportMediaDto(Guid.NewGuid(), 1, 1, "photo.png", "image/png", 1024, "ready")]),
            new ProjectExportCoverageDto(true, true, true, true, false, false, false, false));

        var validUtf8 = JsonSerializer.SerializeToUtf8Bytes(snapshot, PlatformJsonContext.Default.ProjectExportSnapshotDto);
        var inspected = ProjectSnapshotInspector.Inspect(validUtf8);
        Assert.Equal(accountId, inspected.ClaimedAccountId);
        Assert.Equal(ownerId, inspected.ClaimedOwnerProfileId);
        Assert.Equal(projectId, inspected.ClaimedProjectId);
        Assert.Equal(9L, inspected.ClaimedRevision);
        Assert.False(inspected.Coverage.AttachmentBytesIncluded);
        Assert.False(inspected.Coverage.UnsavedDraftsIncluded);
        Assert.False(inspected.Coverage.PublicationsIncluded);
        Assert.False(inspected.Coverage.ConversationAndAccountHistoryIncluded);

        // Schema mismatch
        var wrongSchema = snapshot with { SchemaVersion = 2 };
        Assert.Throws<InvalidDataException>(() =>
            ProjectSnapshotInspector.Inspect(JsonSerializer.SerializeToUtf8Bytes(wrongSchema, PlatformJsonContext.Default.ProjectExportSnapshotDto)));

        // Wrong format string
        var wrongFormat = snapshot with { Format = "org.other/snapshot" };
        Assert.Throws<InvalidDataException>(() =>
            ProjectSnapshotInspector.Inspect(JsonSerializer.SerializeToUtf8Bytes(wrongFormat, PlatformJsonContext.Default.ProjectExportSnapshotDto)));

        // Non-FormC name
        var nonFormC = snapshot with { Project = snapshot.Project with { Name = "Cafe\u0301" } };
        Assert.Throws<InvalidDataException>(() =>
            ProjectSnapshotInspector.Inspect(JsonSerializer.SerializeToUtf8Bytes(nonFormC, PlatformJsonContext.Default.ProjectExportSnapshotDto)));

        // Task limit > 100
        var overTasks = Enumerable.Range(0, ProjectSnapshotInspector.MaximumTasks + 1)
            .Select(i => new ProjectTaskDto(Guid.NewGuid(), $"T{i}", false, null))
            .ToArray();
        Assert.Throws<InvalidDataException>(() =>
            ProjectSnapshotInspector.Inspect(JsonSerializer.SerializeToUtf8Bytes(
                snapshot with { Project = snapshot.Project with { Tasks = overTasks } },
                PlatformJsonContext.Default.ProjectExportSnapshotDto)));

        // Observation limit > 100
        var overObs = Enumerable.Range(0, ProjectSnapshotInspector.MaximumObservations + 1)
            .Select(i => new ManualObservationDto(Guid.NewGuid(), $"S{i}", i, "unit", "", BaseUtc))
            .ToArray();
        Assert.Throws<InvalidDataException>(() =>
            ProjectSnapshotInspector.Inspect(JsonSerializer.SerializeToUtf8Bytes(
                snapshot with { Project = snapshot.Project with { Observations = overObs } },
                PlatformJsonContext.Default.ProjectExportSnapshotDto)));

        // Media limit > 20
        var overMedia = Enumerable.Range(0, ProjectSnapshotInspector.MaximumMedia + 1)
            .Select(i => new ProjectExportMediaDto(Guid.NewGuid(), 1, 1, $"f{i}.png", "image/png", 64, "ready"))
            .ToArray();
        Assert.Throws<InvalidDataException>(() =>
            ProjectSnapshotInspector.Inspect(JsonSerializer.SerializeToUtf8Bytes(
                snapshot with { Project = snapshot.Project with { Media = overMedia } },
                PlatformJsonContext.Default.ProjectExportSnapshotDto)));

        // Coverage claim claiming unsupported included bytes
        var unsafeCoverage = snapshot with
        {
            Coverage = snapshot.Coverage with { AttachmentBytesIncluded = true }
        };
        Assert.Throws<InvalidDataException>(() =>
            ProjectSnapshotInspector.Inspect(JsonSerializer.SerializeToUtf8Bytes(unsafeCoverage, PlatformJsonContext.Default.ProjectExportSnapshotDto)));

        // Strict invalid UTF-8 and > 2 MiB limits
        Assert.Throws<InvalidDataException>(() => ProjectSnapshotInspector.Inspect(new byte[] { 0xFF, 0xFE, 0xFD }));
        var oversized = new byte[ProjectSnapshotInspector.MaximumUtf8Bytes + 1];
        Array.Fill(oversized, (byte)' ');
        Assert.Throws<InvalidDataException>(() => ProjectSnapshotInspector.Inspect(oversized));
    }

    [Fact]
    public void R1026_InteroperabilitySyncPolicy_EnforcesSixDomainClassesFailClosedConflictsAndNoFederation()
    {
        Assert.Equal("aquavelle.interop.v1", InteroperabilitySyncPolicy.ContractVersion);
        Assert.Equal(6, InteroperabilitySyncPolicy.Rules.Count);
        Assert.False(InteroperabilitySyncPolicy.FederationPolicy.FederationSupported);
        Assert.False(InteroperabilitySyncPolicy.FederationPolicy.ImplicitCrossAuthoritySyncAllowed);

        var knownCapabilities = new ServerCapabilitiesDto
        {
            SchemaVersion = 1,
            ApiVersion = "v1",
            FederationSupported = false,
            Areas = [],
        };
        Assert.False(InteroperabilitySyncPolicy.IsFederationAllowed(knownCapabilities));
        Assert.False(InteroperabilitySyncPolicy.IsFederationAllowed(null));

        Assert.All(InteroperabilitySyncPolicy.Rules, rule =>
        {
            Assert.False(rule.AutoUploadPermitted);
            Assert.False(rule.AutoRetryNonIdempotentPermitted);
            Assert.False(string.IsNullOrWhiteSpace(rule.Id));
            Assert.False(string.IsNullOrWhiteSpace(rule.AuthorityModel));
            Assert.False(string.IsNullOrWhiteSpace(rule.VersioningRule));
            Assert.False(string.IsNullOrWhiteSpace(rule.ConflictRule));
        });

        Assert.Equal(
            SyncConflictResolution.ExplicitImportAsNewCopy,
            InteroperabilitySyncPolicy.EvaluateConflict(DomainSyncClass.LocalDrafts, null, false, false, skipDuplicateImport: false));
        Assert.Equal(
            SyncConflictResolution.ExplicitSkipDuplicateProvenance,
            InteroperabilitySyncPolicy.EvaluateConflict(DomainSyncClass.LocalDrafts, null, false, false, skipDuplicateImport: true));
        Assert.Equal(
            SyncConflictResolution.PreserveDraftAndRequireExplicitRefresh,
            InteroperabilitySyncPolicy.EvaluateConflict(DomainSyncClass.CollaborativeEdits, 409, false, false));
        Assert.Equal(
            SyncConflictResolution.PreserveDraftAndRequireExplicitRefresh,
            InteroperabilitySyncPolicy.EvaluateConflict(DomainSyncClass.CollaborativeEdits, 410, false, false));
        Assert.Equal(
            SyncConflictResolution.RefuseAutomaticRetryAndKeepUnconfirmed,
            InteroperabilitySyncPolicy.EvaluateConflict(DomainSyncClass.ChatEvents, null, lostAcknowledgement: true, staleActorContext: false));
        Assert.Equal(
            SyncConflictResolution.ConfirmPhysicalStateBeforeReissue,
            InteroperabilitySyncPolicy.EvaluateConflict(DomainSyncClass.EquipmentObservationsAndCommands, null, lostAcknowledgement: true, staleActorContext: false));
        Assert.Equal(
            SyncConflictResolution.RejectStaleActorContext,
            InteroperabilitySyncPolicy.EvaluateConflict(DomainSyncClass.MarketplaceAvailability, 409, false, staleActorContext: true));
    }

    private static string BuildJsonHttpResponse(string json)
    {
        var byteCount = Encoding.UTF8.GetByteCount(json);
        return $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {byteCount}\r\nConnection: close\r\n\r\n{json}";
    }

    private static async Task WithSingleLoopbackResponseAsync(string rawResponse, Func<Uri, Task> action)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(cts.Token);
            using var stream = client.GetStream();
            var buffer = new byte[4096];
            while (await stream.ReadAsync(buffer, cts.Token) > 0)
            {
                if (Encoding.ASCII.GetString(buffer).Contains("\r\n\r\n", StringComparison.Ordinal))
                    break;
            }
            var responseBytes = Encoding.UTF8.GetBytes(rawResponse);
            await stream.WriteAsync(responseBytes, cts.Token);
            await stream.FlushAsync(cts.Token);
        }, cts.Token);

        await action(new Uri($"http://127.0.0.1:{endpoint.Port}/"));
        await serverTask;
    }

    private sealed record CapturedRequest(Uri Uri, string? ProfileHeader, string BodyText, KeyValuePair<string, IEnumerable<string>>[] Headers);

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken);
            string? profileHeader = request.Headers.TryGetValues("X-Aquavelle-Profile", out var values)
                ? values.FirstOrDefault()
                : null;
            Requests.Add(new CapturedRequest(request.RequestUri!, profileHeader, body, request.Headers.ToArray()));
            return respond(request);
        }
    }
}

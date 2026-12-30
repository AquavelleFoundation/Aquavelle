// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text;
using System.Text.Json;
using Aquavelle.Platform.Client;
using Aquavelle.Platform.Contracts;
using Xunit;

namespace Aquavelle.Platform.Tests;

public sealed class GatewayBoundaryTests
{
    [Fact]
    public async Task Enquiry_delivery_posts_the_exact_server_digest_with_current_profile_and_returns_only_the_server_receipt()
    {
        var id=Guid.NewGuid();var profile=Guid.NewGuid();var sender=Guid.NewGuid();var listing=Guid.NewGuid();var digest=new string('A',64);
        var created=new DateTimeOffset(2026,10,5,0,0,0,TimeSpan.Zero);var delivered=created.AddMinutes(1);
        var receipt=new EnquiryDto(id,listing,sender,profile,"Fixture message","delivered",created){MessageSha256=digest,DeliveredAtUtc=delivered};
        using var handler=new AsyncRecordingHandler(async(request,ct)=>
        {
            Assert.Equal(HttpMethod.Post,request.Method);Assert.Equal($"/api/v1/app-services/enquiries/{id:D}/delivery",request.RequestUri!.AbsolutePath);
            Assert.Equal("gateway.invalid",request.RequestUri.Host);Assert.Equal("Bearer",request.Headers.Authorization!.Scheme);Assert.Equal("fixture-access",request.Headers.Authorization.Parameter);
            Assert.Equal(profile.ToString("D"),Assert.Single(request.Headers.GetValues("X-Aquavelle-Profile")));
            var body=JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct),PlatformJsonContext.Default.EnquiryDeliveryInput);
            Assert.Equal(digest,body!.MessageSha256);
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(receipt,PlatformJsonContext.Default.EnquiryDto),Encoding.UTF8,"application/json")};
        });
        using var http=new HttpClient(handler){BaseAddress=new Uri("https://gateway.invalid/")};
        var client=new PlatformClient(http,_=>Task.FromResult<string?>("fixture-access"),()=>profile);
        Assert.Equal(receipt,await client.AcknowledgeEnquiryDeliveryAsync(id,new(digest)));
        Assert.Equal(1,handler.RequestCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Enquiry_delivery_never_sends_after_profile_switch_or_cancellation_while_resolving_credentials(bool changeProfile)
    {
        using var handler=new RecordingHandler(_=>new(HttpStatusCode.OK));using var http=new HttpClient(handler){BaseAddress=new Uri("https://gateway.invalid/")};
        using var cancellation=new CancellationTokenSource();Guid? profile=Guid.NewGuid();var tokenReads=0;
        var client=new PlatformClient(http,async _=>
        {
            tokenReads++;await Task.Yield();if(changeProfile)profile=Guid.NewGuid();else cancellation.Cancel();return "fixture-access";
        },()=>profile);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>client.AcknowledgeEnquiryDeliveryAsync(Guid.NewGuid(),new(new string('A',64)),cancellation.Token));
        Assert.Equal(1,tokenReads);Assert.Equal(0,handler.RequestCount);
    }

    [Fact]
    public void Invalid_enquiry_delivery_identity_never_reads_credentials_or_sends_a_request()
    {
        using var handler=new RecordingHandler(_=>new(HttpStatusCode.OK));using var http=new HttpClient(handler){BaseAddress=new Uri("https://gateway.invalid/")};var tokenReads=0;
        var client=new PlatformClient(http,_=>{tokenReads++;return Task.FromResult<string?>("fixture-access");},()=>Guid.NewGuid());
        Assert.Throws<ArgumentException>(()=>{_=client.AcknowledgeEnquiryDeliveryAsync(Guid.Empty,new(new string('A',64)));});
        Assert.Throws<ArgumentException>(()=>{_=client.AcknowledgeEnquiryDeliveryAsync(Guid.NewGuid(),new("not-a-message-digest"));});
        Assert.Equal(0,tokenReads);Assert.Equal(0,handler.RequestCount);
    }

    [Theory]
    [InlineData("https://other.invalid/api/v1/identity/me")]
    [InlineData("//other.invalid/api/v1/identity/me")]
    [InlineData("api/v1/../../outside")]
    [InlineData("api/v1/identity/me#fragment")]
    [InlineData("api/v1\\identity/me")]
    public async Task Invalid_routes_never_send_credentials(string path)
    {
        using var handler = new RecordingHandler(_ => new(HttpStatusCode.OK));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://gateway.invalid/") };
        var tokenReads = 0;
        var client = new PlatformClient(http, _ => { tokenReads++; return Task.FromResult<string?>("secret"); }, () => null);
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetAsync<AccountDto>(path));
        Assert.Equal(0, tokenReads);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task Structured_error_does_not_echo_an_arbitrary_upstream_body()
    {
        using var handler = new RecordingHandler(_ => new(HttpStatusCode.BadGateway)
        { Content = new StringContent("<html>private upstream detail</html>") });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://gateway.invalid/") };
        var client = new PlatformClient(http, _ => Task.FromResult<string?>(null), () => null);
        var error = await Assert.ThrowsAsync<PlatformApiException>(() => client.GetAsync<AccountDto>("api/v1/identity/me"));
        Assert.Equal("gateway_error", error.Problem.Code);
        Assert.DoesNotContain("private upstream detail", error.Message);
    }

    [Fact]
    public async Task Cancellation_during_token_resolution_never_sends_a_request()
    {
        using var handler = new RecordingHandler(_ => new(HttpStatusCode.OK));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://gateway.invalid/") };
        using var cancellation = new CancellationTokenSource();
        var client = new PlatformClient(http, async ct =>
        {
            cancellation.Cancel();
            await Task.Delay(Timeout.Infinite, ct);
            return "unused";
        }, () => null);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync<AccountDto>("api/v1/identity/me", cancellation.Token));
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task A_profile_switch_during_credential_resolution_never_sends_a_mixed_request()
    {
        using var handler = new RecordingHandler(_ => new(HttpStatusCode.OK));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://gateway.invalid/") };
        Guid? selected = Guid.NewGuid();
        var client = new PlatformClient(http, _ => { selected = Guid.NewGuid(); return Task.FromResult<string?>("secret"); }, () => selected);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync<AccountDto>("api/v1/identity/me"));
        Assert.Equal(0, handler.RequestCount);
    }

    private static MediaUploadRecipientDto UploadRecipientFixture()=>new(1,"service-filesystem",null,null,"local-filesystem","tcp://scanner.fixture.invalid:3310","tcp-plaintext","service-local-ffmpeg-ffprobe",new('a',64));
    [Fact]
    public void Missing_or_incomplete_upload_review_refuses_before_credentials_or_http_and_keeps_original_stream()
    {
        using var handler=new RecordingHandler(_=>new(HttpStatusCode.OK));using var http=new HttpClient(handler){BaseAddress=new Uri("https://gateway.invalid/")};var reads=0;
        var client=new PlatformClient(http,_=>{reads++;return Task.FromResult<string?>("secret");},()=>null);using var stream=new MemoryStream([1,2,3]);
        Assert.Throws<ArgumentException>(()=>{_=client.UploadMediaAsync(stream,"file.png","image/png");});
        Assert.Throws<ArgumentException>(()=>{_=client.UploadMediaAsync(stream,"file.png","image/png",reviewedRecipients:UploadRecipientFixture() with{ScannerTransport="https"});});
        Assert.Equal(0,reads);Assert.Equal(0,handler.RequestCount);Assert.True(stream.CanRead);Assert.Equal(0,stream.Position);
    }

    [Fact]
    public async Task Upload_purpose_is_explicit_and_the_caller_keeps_stream_ownership()
    {
        Uri? destination = null;
        using var handler = new RecordingHandler(request =>
        {
            destination = request.RequestUri;
            return new(HttpStatusCode.Created) { Content = new StringContent("{\"id\":\"00000000-0000-0000-0000-000000000001\",\"revision\":1,\"status\":\"pending\"}") };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://gateway.invalid/") };
        var client = new PlatformClient(http, _ => Task.FromResult<string?>(null), () => null);
        using var stream = new MemoryStream([1,2,3]);
        await client.UploadMediaAsync(stream, "evidence.png", "image/png", purpose: "guardian-verification", reviewedRecipients: UploadRecipientFixture());
        Assert.Equal("?purpose=guardian-verification", destination!.Query);
        Assert.True(stream.CanRead);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public void Unsupported_upload_purpose_or_caption_revision_never_reads_credentials()
    {
        using var handler = new RecordingHandler(_ => new(HttpStatusCode.OK));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://gateway.invalid/") };
        var tokenReads = 0;
        var client = new PlatformClient(http, _ => { tokenReads++; return Task.FromResult<string?>("secret"); }, () => null);
        using var stream = new MemoryStream([1]);
        Assert.Throws<ArgumentException>(() => { _ = client.UploadMediaAsync(stream, "item.png", "image/png", purpose: "public-review-proof"); });
        Assert.Throws<ArgumentException>(() => { _ = client.UploadCaptionAsync(Guid.NewGuid(), 0, "en", stream, "captions.vtt"); });
        Assert.Equal(0, tokenReads);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task An_endless_sse_line_is_rejected_without_waiting_for_a_delimiter()
    {
        using var handler = new RecordingHandler(_ =>
        {
            var content = new StreamContent(new EndlessLineStream());
            content.Headers.ContentType = new("text/event-stream");
            return new(HttpStatusCode.OK) { Content = content };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://gateway.invalid/") };
        var client = new PlatformClient(http, _ => Task.FromResult<string?>(null), () => null);
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in client.ReadAssistantEventsAsync(Guid.NewGuid())) { }
        });
    }

    [Fact]
    public async Task Response_headers_do_not_release_the_json_body_deadline()
    {
        using var handler = new RecordingHandler(_ => new(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://gateway.invalid/"), Timeout = Timeout.InfiniteTimeSpan };
        var client = new PlatformClient(http, _ => Task.FromResult<string?>(null), () => null, TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync<AccountDto>("api/v1/identity/me").WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Error_bodies_and_upload_responses_keep_the_same_deadline()
    {
        using var handler = new RecordingHandler(_ => new(HttpStatusCode.BadGateway) { Content = new StreamContent(new StalledStream()) });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://gateway.invalid/") };
        var client = new PlatformClient(http, _ => Task.FromResult<string?>(null), () => null, TimeSpan.FromMilliseconds(50));
        using var stream = new MemoryStream([1, 2]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.UploadMediaAsync(stream, "fixture.png", "image/png", reviewedRecipients: UploadRecipientFixture()).WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(stream.CanRead);
    }

    [Fact]
    public async Task An_established_live_stream_outlives_the_header_deadline()
    {
        var payload = Encoding.UTF8.GetBytes("data: {\"type\":\"completion\",\"status\":\"completed\"}\n\n");
        using var handler = new RecordingHandler(_ =>
        {
            var content = new StreamContent(new DelayedStream(payload));
            content.Headers.ContentType = new("text/event-stream");
            return new(HttpStatusCode.OK) { Content = content };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://gateway.invalid/") };
        var client = new PlatformClient(http, _ => Task.FromResult<string?>(null), () => null, TimeSpan.FromMilliseconds(30));
        using var stopping = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var events = new List<AssistantEventDto>();
        await foreach (var item in client.ReadAssistantEventsAsync(Guid.NewGuid(), stopping.Token)) events.Add(item);
        Assert.Equal("completed", Assert.Single(events).Status);
    }

    [Fact]
    public async Task Notification_stream_uses_the_same_bounded_reader_and_typed_gateway_route()
    {
        Uri? destination = null;
        var payload = "data: {\"sequence\":7,\"type\":\"status\",\"notification\":null,\"status\":\"connected\"}\r\n\r\n";
        using var handler = new RecordingHandler(request =>
        {
            destination = request.RequestUri;
            var content = new StringContent(payload, Encoding.UTF8, "text/event-stream");
            return new(HttpStatusCode.OK) { Content = content };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://gateway.invalid/") };
        var client = new PlatformClient(http, _ => Task.FromResult<string?>(null), () => null);
        var events = new List<PlatformUpdateDto>();
        await foreach (var update in client.ReadPlatformUpdatesAsync()) events.Add(update);
        var result = Assert.Single(events);
        Assert.Equal(7, result.Sequence);
        Assert.Equal("connected", result.Status);
        Assert.Equal("/api/v1/community/notifications/events", destination!.AbsolutePath);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("\r\n")]
    public async Task Sse_events_accept_standard_line_endings(string newline)
    {
        var payload = "data: {\"type\":\"status\",\"status\":\"completed\"}" + newline + newline;
        using var handler = new RecordingHandler(_ =>
        {
            var content = new StringContent(payload, Encoding.UTF8, "text/event-stream");
            return new(HttpStatusCode.OK) { Content = content };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://gateway.invalid/") };
        var client = new PlatformClient(http, _ => Task.FromResult<string?>(null), () => null);
        var events = new List<AssistantEventDto>();
        await foreach (var item in client.ReadAssistantEventsAsync(Guid.NewGuid())) events.Add(item);
        Assert.Single(events);
        Assert.Equal("completed", events[0].Status);
    }

    [Fact]
    public async Task Saved_snapshot_uses_exact_revision_route_original_profile_and_no_request_body()
    {
        var id=Guid.NewGuid();var account=Guid.NewGuid();var profile=Guid.NewGuid();
        var body=new ProjectExportSnapshotDto("org.innvt.aquavelle/connected-project-snapshot",1,account,profile,id,17,
            DateTimeOffset.UnixEpoch,DateTimeOffset.UnixEpoch,new("Saved","","Raw saved notes","Plan","en",[],[],[]),
            new(true,true,true,true,false,false,false,false));
        using var handler=new RecordingHandler(request=>
        {
            Assert.Equal(HttpMethod.Get,request.Method);Assert.Equal($"/api/v1/app-services/projects/{id:D}/export-snapshot",request.RequestUri!.AbsolutePath);
            Assert.Equal("?expectedRevision=17",request.RequestUri.Query);Assert.Equal("gateway.invalid",request.RequestUri.Host);
            Assert.Equal(profile.ToString("D"),Assert.Single(request.Headers.GetValues("X-Aquavelle-Profile")));
            Assert.Equal("fixture-access",request.Headers.Authorization!.Parameter);Assert.Null(request.Content);
            return new(HttpStatusCode.OK){Content=new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body,PlatformJsonContext.Default.ProjectExportSnapshotDto))};
        });
        using var http=new HttpClient(handler){BaseAddress=new Uri("https://gateway.invalid/")};
        var client=new PlatformClient(http,_=>Task.FromResult<string?>("fixture-access"),()=>profile);
        var result=await client.ReadProjectExportSnapshotAsync(id,17);
        Assert.Equal(id,result.ProjectId);Assert.Equal(profile,result.OwnerProfileId);Assert.Equal(account,result.AccountId);Assert.Equal(17,result.Revision);
        Assert.Equal(body.Project.Notes,result.Project.Notes);Assert.Equal(body.Coverage,result.Coverage);Assert.Equal(1,handler.RequestCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Saved_snapshot_does_not_send_after_profile_switch_or_cancel_during_credentials(bool changeProfile)
    {
        using var handler=new RecordingHandler(_=>new(HttpStatusCode.OK));using var http=new HttpClient(handler){BaseAddress=new Uri("https://gateway.invalid/")};
        using var cancellation=new CancellationTokenSource();Guid? profile=Guid.NewGuid();var tokenReads=0;
        var client=new PlatformClient(http,async _=>{tokenReads++;await Task.Yield();if(changeProfile)profile=Guid.NewGuid();else cancellation.Cancel();return "fixture-access";},()=>profile);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>client.ReadProjectExportSnapshotAsync(Guid.NewGuid(),1,cancellation.Token));
        Assert.Equal(1,tokenReads);Assert.Equal(0,handler.RequestCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Saved_snapshot_rejects_over_2MiB_header_or_stream_before_json_materialization(bool declared)
    {
        using var handler=new RecordingHandler(_=>
        {
            HttpContent content=declared?new ByteArrayContent(new byte[ProjectExportSnapshotDto.MaximumPlaintextUtf8Bytes+1]):new StreamContent(new EndlessLineStream());
            return new(HttpStatusCode.OK){Content=content};
        });
        using var http=new HttpClient(handler){BaseAddress=new Uri("https://gateway.invalid/")};
        var profile=Guid.NewGuid();var client=new PlatformClient(http,_=>Task.FromResult<string?>("fixture-access"),()=>profile);
        await Assert.ThrowsAsync<InvalidDataException>(()=>client.ReadProjectExportSnapshotAsync(Guid.NewGuid(),1));
        Assert.Equal(1,handler.RequestCount);
    }

    [Fact]
    public void Saved_snapshot_invalid_identity_never_enters_credential_resolution()
    {
        using var handler=new RecordingHandler(_=>new(HttpStatusCode.OK));using var http=new HttpClient(handler){BaseAddress=new Uri("https://gateway.invalid/")};var tokenReads=0;
        var client=new PlatformClient(http,_=>{tokenReads++;return Task.FromResult<string?>("fixture-access");},()=>Guid.Empty);
        Assert.Throws<ArgumentException>(()=>{_=client.ReadProjectExportSnapshotAsync(Guid.Empty,1);});
        Assert.Throws<ArgumentOutOfRangeException>(()=>{_=client.ReadProjectExportSnapshotAsync(Guid.NewGuid(),0);});
        Assert.Equal(0,tokenReads);Assert.Equal(0,handler.RequestCount);
    }

    [Fact]
    public async Task GroupPostReviewEndpointsUseExactRoutesAndValidateBeforeCredentials()
    {
        var groupId = Guid.NewGuid();
        var postId = Guid.NewGuid();
        var channelId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var tokenReads = 0;
        var requests = new List<(HttpMethod Method, Uri Uri, string? Body)>();
        var handler = new AsyncRecordingHandler(async (request, ct) =>
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            requests.Add((request.Method, request.RequestUri!, body));
            if (request.Method == HttpMethod.Get)
            {
                var page = new Page<PostDto>(
                    [new PostDto(postId, groupId, channelId, ownerId, "Educational observation draft", "en", null, 4, DateTimeOffset.UtcNow, "draft")
                        { Author = new PublicationAuthorDto("Botanist", true, null) }],
                    "cursor-next",
                    null);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(page, PlatformJsonContext.Default.PostPage), Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://gateway.example/") };
        var client = new PlatformClient(http, _ => { tokenReads++; return Task.FromResult<string?>("fixture-access"); }, () => profileId);

        await Assert.ThrowsAsync<ArgumentException>(() => client.GetGroupReviewPostsAsync(Guid.Empty));
        await Assert.ThrowsAsync<ArgumentException>(() => client.ReviewGroupPostAsync(Guid.Empty, postId, new ModerationInput("approved", "Reason", 4)));
        await Assert.ThrowsAsync<ArgumentException>(() => client.ReviewGroupPostAsync(groupId, Guid.Empty, new ModerationInput("approved", "Reason", 4)));
        await Assert.ThrowsAsync<ArgumentNullException>(() => client.ReviewGroupPostAsync(groupId, postId, null!));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.ReviewGroupPostAsync(groupId, postId, new ModerationInput("approved", "Reason", 0)));
        await Assert.ThrowsAsync<ArgumentException>(() => client.ReviewGroupPostAsync(groupId, postId, new ModerationInput("dismissed", "Reason", 4)));
        await Assert.ThrowsAsync<ArgumentException>(() => client.ReviewGroupPostAsync(groupId, postId, new ModerationInput("approved", "   ", 4)));
        Assert.Equal(0, tokenReads);
        Assert.Empty(requests);

        var loaded = await client.GetGroupReviewPostsAsync(groupId, "cursor-0", 15);
        Assert.Single(loaded.Items);
        Assert.Equal(postId, loaded.Items[0].Id);
        Assert.Equal("Botanist", loaded.Items[0].Author.DisplayName);
        Assert.Equal("cursor-next", loaded.NextCursor);
        Assert.Equal($"/api/v1/community/groups/{groupId:D}/review-posts?limit=15&cursor=cursor-0", requests[0].Uri.PathAndQuery);

        await client.ReviewGroupPostAsync(groupId, postId, new ModerationInput("approved", "Exact educational verification.", 4));
        Assert.Equal(HttpMethod.Post, requests[1].Method);
        Assert.Equal($"/api/v1/community/groups/{groupId:D}/posts/{postId:D}/review", requests[1].Uri.AbsolutePath);
        Assert.NotNull(requests[1].Body);
        using var parsed = JsonDocument.Parse(requests[1].Body!);
        Assert.Equal("approved", parsed.RootElement.GetProperty("decision").GetString());
        Assert.Equal("Exact educational verification.", parsed.RootElement.GetProperty("reason").GetString());
        Assert.Equal(4, parsed.RootElement.GetProperty("expectedRevision").GetInt64());
        Assert.Equal(2, tokenReads);
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestCount++;
            return Task.FromResult(respond(request));
        }
    }

    private sealed class AsyncRecordingHandler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> respond):HttpMessageHandler
    {
        public int RequestCount{get;private set;}
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {cancellationToken.ThrowIfCancellationRequested();RequestCount++;return respond(request,cancellationToken);}
    }

    private sealed class EndlessLineStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        { Array.Fill(buffer, (byte)'a', offset, count); return count; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        { cancellationToken.ThrowIfCancellationRequested(); buffer.Span.Fill((byte)'a'); return ValueTask.FromResult(buffer.Length); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); return 0; }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException(); public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class DelayedStream(byte[] bytes) : MemoryStream(bytes)
    {
        private bool _delayed;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_delayed) { _delayed = true; await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken); }
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }
}

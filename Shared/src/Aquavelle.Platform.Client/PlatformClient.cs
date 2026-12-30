// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Globalization;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Aquavelle.Platform.Contracts;

namespace Aquavelle.Platform.Client;

/// <summary>
/// Configured gateway transport. It neither owns credentials nor grants authority.
/// Supply a client with automatic redirects and cookies disabled, as created by PlatformTransport.
/// </summary>
public sealed class PlatformClient
{
    private const int MaximumResponseBytes = 8 * 1024 * 1024;
    private const int MaximumErrorBytes = 64 * 1024;
    private const int MaximumEventCharacters = 64 * 1024;
    private readonly HttpClient _http;
    private readonly Uri _baseUri;
    private readonly Func<CancellationToken, Task<string?>> _accessToken;
    private readonly Func<Guid?> _profileId;
    private readonly TimeSpan _requestTimeout;

    public PlatformClient(HttpClient http, Func<CancellationToken, Task<string?>> accessToken,
        Func<Guid?> profileId, TimeSpan? requestTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(accessToken);
        ArgumentNullException.ThrowIfNull(profileId);
        _baseUri = http.BaseAddress ?? throw new ArgumentException("A configured gateway base URI is required.", nameof(http));
        if (!_baseUri.IsAbsoluteUri || _baseUri.Scheme is not ("https" or "http") ||
            !string.IsNullOrEmpty(_baseUri.UserInfo) || !string.IsNullOrEmpty(_baseUri.Query) ||
            !string.IsNullOrEmpty(_baseUri.Fragment) || !_baseUri.AbsolutePath.EndsWith('/'))
            throw new ArgumentException("Use an absolute HTTP(S) gateway URI ending in / without credentials, query or fragment.", nameof(http));
        _http = http;
        _accessToken = accessToken;
        _profileId = profileId;
        _requestTimeout = requestTimeout ?? (http.Timeout == Timeout.InfiniteTimeSpan ? TimeSpan.FromMinutes(5) : http.Timeout);
        if (_requestTimeout <= TimeSpan.Zero || _requestTimeout.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(requestTimeout), "Use a finite positive request deadline.");
    }

    /// <summary>Deliberate public declarations from one selected gateway. No signed client, cookie jar or credential callbacks are reused.</summary>
    public static async Task<ServerCapabilitiesDto> ReadServerCapabilitiesAsync(Uri gateway, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        if (!gateway.IsAbsoluteUri || gateway.Scheme != "https" && !(gateway.Scheme == "http" && gateway.IsLoopback))
            throw new ArgumentException("Choose a trusted HTTPS gateway; HTTP is limited to loopback.", nameof(gateway));
        ct.ThrowIfCancellationRequested();
        // A fresh actual handler has redirects and cookies disabled and empty default headers.
        // An existing signed HttpClient could merge its defaults even with a tokenless request.
        using var http = PlatformTransport.Create(gateway, TimeSpan.FromSeconds(10));
        var anonymous = new PlatformClient(http, static _ => Task.FromResult<string?>(null), static () => null);
        var value = await anonymous.SendBoundedAsync<ServerCapabilitiesDto>(HttpMethod.Get,
            "api/v1/capabilities", null, ServerCapabilitiesDto.MaximumResponseBytes, ct, requireJsonResponse: true).ConfigureAwait(false);
        return ServerCapabilitiesDto.CopySupported(value);
    }

    public Task<T> GetAsync<T>(string relativePath, CancellationToken cancellationToken = default) =>
        SendAsync<T>(HttpMethod.Get, relativePath, null, cancellationToken);

    /// <summary>Reviews one exact saved project revision. No file, grant or export action is created.</summary>
    public Task<ProjectExportPreviewDto> PreviewProjectExportAsync(Guid projectId, long expectedRevision,
        CancellationToken ct = default)
    {
        if (projectId == Guid.Empty) throw new ArgumentException("Choose a saved project.", nameof(projectId));
        if (expectedRevision <= 0) throw new ArgumentOutOfRangeException(nameof(expectedRevision));
        return GetAsync<ProjectExportPreviewDto>($"api/v1/app-services/projects/{projectId:D}/export-scope?expectedRevision="
            + expectedRevision.ToString(CultureInfo.InvariantCulture), ct);
    }

    /// <summary>Reads bounded plaintext saved values only. No protection, archive or destination is created.</summary>
    public Task<ProjectExportSnapshotDto> ReadProjectExportSnapshotAsync(Guid projectId, long expectedRevision,
        CancellationToken ct = default)
    {
        if (projectId == Guid.Empty) throw new ArgumentException("Choose a saved project.", nameof(projectId));
        if (expectedRevision <= 0) throw new ArgumentOutOfRangeException(nameof(expectedRevision));
        return SendBoundedAsync<ProjectExportSnapshotDto>(HttpMethod.Get,
            $"api/v1/app-services/projects/{projectId:D}/export-snapshot?expectedRevision="
                + expectedRevision.ToString(CultureInfo.InvariantCulture), null,
            ProjectExportSnapshotDto.MaximumPlaintextUtf8Bytes, ct);
    }

    public Task<Page<ChannelDto>> GroupChannelsAsync(Guid groupId, long expectedRevision,
        string? cursor = null, int limit = 20, CancellationToken ct = default)
    {
        if (groupId == Guid.Empty) throw new ArgumentException("Choose a group.", nameof(groupId));
        if (expectedRevision <= 0) throw new ArgumentOutOfRangeException(nameof(expectedRevision));
        return GetAsync<Page<ChannelDto>>($"api/v1/community/groups/{groupId:D}/channels?expectedRevision="
            + expectedRevision.ToString(CultureInfo.InvariantCulture) + "&limit=" + Math.Clamp(limit, 1, 100).ToString(CultureInfo.InvariantCulture)
            + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)), ct);
    }

    public Task<Page<PostDto>> GetGroupReviewPostsAsync(Guid groupId, string? cursor = null, int limit = 20,
        CancellationToken ct = default)
    {
        if (groupId == Guid.Empty) throw new ArgumentException("Choose a group.", nameof(groupId));
        return GetAsync<Page<PostDto>>($"api/v1/community/groups/{groupId:D}/review-posts?limit="
            + Math.Clamp(limit, 1, 50).ToString(CultureInfo.InvariantCulture)
            + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)), ct);
    }

    public Task ReviewGroupPostAsync(Guid groupId, Guid postId, ModerationInput input,
        CancellationToken ct = default)
    {
        if (groupId == Guid.Empty) throw new ArgumentException("Choose a group.", nameof(groupId));
        if (postId == Guid.Empty) throw new ArgumentException("Choose a post.", nameof(postId));
        ArgumentNullException.ThrowIfNull(input);
        if (input.ExpectedRevision <= 0) throw new ArgumentOutOfRangeException(nameof(input));
        if (input.Decision is not ("approved" or "rejected"))
            throw new ArgumentException("Choose approve or reject.", nameof(input));
        if (string.IsNullOrWhiteSpace(input.Reason) || !UnicodeLimits.Fits(input.Reason.Trim(), 2000, 8000))
            throw new ArgumentException("Enter a review reason within 2,000 characters and 8,000 UTF-8 bytes.", nameof(input));
        return SendAsync(HttpMethod.Post, $"api/v1/community/groups/{groupId:D}/posts/{postId:D}/review", input, ct);
    }

    public Task<PublishedDiscussionContextDto> PreviewDiscussionContextAsync(DiscussionContextReference reference, CancellationToken ct = default)
    {
        if (!DiscussionContextKinds.IsSupported(reference)) throw new ArgumentException("Choose an exact published tutorial or Atlas entry.", nameof(reference));
        return GetAsync<PublishedDiscussionContextDto>($"api/v1/community/discussion-contexts/{reference.ResourceId:D}?kind="
            + Uri.EscapeDataString(reference.Kind) + "&expectedRevision=" + reference.SourceRevision.ToString(CultureInfo.InvariantCulture), ct);
    }
    public Task<PreparedActionDto> PrepareContextMessageAsync(ContextMessageInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!DiscussionContextKinds.IsSupported(input.Context)) throw new ArgumentException("Choose an exact published context.", nameof(input));
        return SendAsync<PreparedActionDto>(HttpMethod.Post, "api/v1/community/messages/context/prepare", input, ct);
    }
    public Task<ContentDocumentDto> OpenMessageContextAsync(Guid messageId, CancellationToken ct = default)
    {
        if (messageId == Guid.Empty) throw new ArgumentException("Choose the original received message.", nameof(messageId));
        return GetAsync<ContentDocumentDto>($"api/v1/community/messages/{messageId:D}/context", ct);
    }

    public Task<ProjectDiscussionSourceDto> PreviewProjectDiscussionAsync(Guid id,long revision,CancellationToken ct=default)
    {
        if(id==Guid.Empty||revision<=0)throw new ArgumentException("Choose an exact saved project revision.");
        return SendBoundedAsync<ProjectDiscussionSourceDto>(HttpMethod.Get,$"api/v1/app-services/projects/{id:D}/discussion-summary?expectedRevision="
            +revision.ToString(CultureInfo.InvariantCulture),null,1024*1024,ct);
    }
    public Task<PreparedActionDto> PrepareProjectMessageAsync(ProjectMessageInput input,CancellationToken ct=default)=>
        SendAsync<PreparedActionDto>(HttpMethod.Post,"api/v1/community/messages/project-summary/prepare",input,ct);
    public Task<SharedProjectSummaryDto> OpenProjectMessageAsync(Guid messageId,CancellationToken ct=default)=>
        SendBoundedAsync<SharedProjectSummaryDto>(HttpMethod.Get,$"api/v1/community/messages/{messageId:D}/project-summary",null,1024*1024,ct);
    public Task RevokeProjectMessageAsync(Guid messageId,CancellationToken ct=default)=>
        SendAsync(HttpMethod.Delete,$"api/v1/community/messages/{messageId:D}/project-summary",null,ct);
    public Task<MediaDto> OpenProjectMessageMediaAsync(Guid messageId,Guid mediaId,CancellationToken ct=default)=>
        SendAsync<MediaDto>(HttpMethod.Post,$"api/v1/content/media/{mediaId:D}/project-shares/{messageId:D}/playback",null,ct);

    public Task<KnowledgeCorrectionProposalDto> ProposeKnowledgeCorrectionAsync(Guid documentId,
        KnowledgeCorrectionInput input, CancellationToken ct = default) =>
        SendAsync<KnowledgeCorrectionProposalDto>(HttpMethod.Post,
            $"api/v1/content/documents/{documentId:D}/correction-proposals", input, ct);

    public Task<PreparedActionDto> PrepareKnowledgeCorrectionReviewAsync(Guid proposalId,
        KnowledgeCorrectionReviewInput input, CancellationToken ct = default) =>
        SendAsync<PreparedActionDto>(HttpMethod.Post,
            $"api/v1/content/correction-proposals/{proposalId:D}/prepare-review", input, ct);

    public Task<KnowledgeCorrectionProposalDto> CancelKnowledgeCorrectionAsync(Guid proposalId,
        long expectedRevision, CancellationToken ct = default) =>
        SendAsync<KnowledgeCorrectionProposalDto>(HttpMethod.Post,
            $"api/v1/content/correction-proposals/{proposalId:D}/cancel", new RevisionRequest(expectedRevision), ct);

    public Task<Page<PublicationContributionDto>> GetPublicationContributionsAsync(Guid documentId,
        long expectedRevision, string? cursor = null, int limit = 10, bool draft = false, CancellationToken ct = default) =>
        GetAsync<Page<PublicationContributionDto>>(ContributionPath($"documents/{documentId:D}", expectedRevision, cursor, limit)
            + (draft ? "&draft=true" : ""), ct);

    public Task<Page<PublicationContributionDto>> GetModerationPublicationContributionsAsync(Guid documentId,
        long expectedRevision, string? cursor = null, int limit = 10, CancellationToken ct = default) =>
        GetAsync<Page<PublicationContributionDto>>(ContributionPath($"moderation/documents/{documentId:D}", expectedRevision, cursor, limit), ct);

    private static string ContributionPath(string resource, long expectedRevision, string? cursor, int limit)
    {
        if (expectedRevision <= 0) throw new ArgumentOutOfRangeException(nameof(expectedRevision));
        return $"api/v1/content/{resource}/contributions?expectedRevision=" + expectedRevision.ToString(CultureInfo.InvariantCulture)
            + "&limit=" + Math.Clamp(limit, 1, 10).ToString(CultureInfo.InvariantCulture)
            + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
    }

    /// <summary>Call only after this recipient app accepted the message in its current profile context.</summary>
    public Task<EnquiryDto> AcknowledgeEnquiryDeliveryAsync(Guid id, EnquiryDeliveryInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (id == Guid.Empty || input.MessageSha256 is not { Length: 64 } digest || digest.Any(c => !char.IsAsciiHexDigit(c)))
            throw new ArgumentException("Choose the exact message and its Server-supplied digest.", nameof(input));
        return SendAsync<EnquiryDto>(HttpMethod.Post, $"api/v1/app-services/enquiries/{id:D}/delivery", input, cancellationToken);
    }

    public Task<T> SendAsync<T>(HttpMethod method, string relativePath, object? request,
        CancellationToken cancellationToken = default) =>
        SendBoundedAsync<T>(method, relativePath, request, MaximumResponseBytes, cancellationToken);

    private async Task<T> SendBoundedAsync<T>(HttpMethod method, string relativePath, object? request,
        int maximumResponseBytes, CancellationToken cancellationToken, bool requireJsonResponse = false)
    {
        using var deadline = OperationDeadline(cancellationToken);
        using var message = await CreateRequestAsync(method, relativePath, request, deadline.Token).ConfigureAwait(false);
        if (requireJsonResponse) message.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        using var response = await SendRequestAsync(message, deadline.Token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, deadline.Token).ConfigureAwait(false);
        if (requireJsonResponse && (response.StatusCode != HttpStatusCode.OK
            || !string.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("The server declarations did not use their supported JSON response format.");
        if (response.StatusCode == HttpStatusCode.NoContent)
            throw new InvalidDataException("This endpoint returned no DTO; use the no-result overload.");
        var bytes = await ReadBoundedAsync(response.Content, maximumResponseBytes, deadline.Token).ConfigureAwait(false);
        var metadata = PlatformJsonContext.Default.GetTypeInfo(typeof(T)) as JsonTypeInfo<T>
            ?? throw new NotSupportedException($"Public wire metadata is missing for {typeof(T).Name}.");
        return JsonSerializer.Deserialize(bytes, metadata)
            ?? throw new InvalidDataException("The gateway returned an empty DTO.");
    }

    public async Task SendAsync(HttpMethod method, string relativePath, object? request = null,
        CancellationToken cancellationToken = default)
    {
        using var deadline = OperationDeadline(cancellationToken);
        using var message = await CreateRequestAsync(method, relativePath, request, deadline.Token).ConfigureAwait(false);
        using var response = await SendRequestAsync(message, deadline.Token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, deadline.Token).ConfigureAwait(false);
    }

    public Task<MediaDto> UploadMediaAsync(Stream stream, string fileName, string contentType,
        CancellationToken cancellationToken = default, string purpose = "attachment", MediaUploadRecipientDto? reviewedRecipients = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (purpose is not ("attachment" or "guardian-verification" or "listing-eligibility"))
            throw new ArgumentException("Choose an explicitly supported upload purpose.", nameof(purpose));
        if (!MediaUploadRecipientDto.IsComplete(reviewedRecipients))
            throw new ArgumentException("Review complete current upload recipients before choosing a file.", nameof(reviewedRecipients));
        return UploadFileAsync("api/v1/content/media?purpose=" + purpose, stream, fileName, contentType,
            PlatformJsonContext.Default.MediaDto, cancellationToken,
            JsonSerializer.Serialize(reviewedRecipients, PlatformJsonContext.Default.MediaUploadRecipientDto));
    }

    public Task<CaptionDto> UploadCaptionAsync(Guid mediaId, long sourceRevision, string language,
        Stream stream, string fileName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (mediaId == Guid.Empty || sourceRevision <= 0) throw new ArgumentException("Choose the current media revision before contributing a caption.");
        var tag = LocaleRules.NormalizeLanguageTag(language);
        return UploadFileAsync($"api/v1/content/media/{mediaId:D}/captions?language=" + Uri.EscapeDataString(tag) +
            "&sourceRevision=" + sourceRevision.ToString(CultureInfo.InvariantCulture), stream, fileName, "text/vtt",
            PlatformJsonContext.Default.CaptionDto, cancellationToken);
    }

    private async Task<T> UploadFileAsync<T>(string path, Stream stream, string fileName, string contentType,
        JsonTypeInfo<T> metadata, CancellationToken cancellationToken, string? reviewedRecipients = null)
    {
        using var deadline = OperationDeadline(cancellationToken);
        using var message = await CreateRequestAsync(HttpMethod.Post, path, null, deadline.Token).ConfigureAwait(false);
        using var multipart = new MultipartFormDataContent();
        // The caller retains stream ownership. Server validation remains authoritative.
        using var file = new StreamContent(new NonOwningStream(stream));
        file.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        multipart.Add(file, "file", Path.GetFileName(fileName));
        if (reviewedRecipients is not null) multipart.Add(new StringContent(reviewedRecipients, Encoding.UTF8), "reviewedRecipients");
        message.Content = multipart;
        using var response = await SendRequestAsync(message, deadline.Token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, deadline.Token).ConfigureAwait(false);
        var bytes = await ReadBoundedAsync(response.Content, MaximumResponseBytes, deadline.Token).ConfigureAwait(false);
        return JsonSerializer.Deserialize(bytes, metadata)
            ?? throw new InvalidDataException("The gateway returned no upload result.");
    }

    public IAsyncEnumerable<AssistantEventDto> ReadAssistantEventsAsync(Guid runId,
        CancellationToken cancellationToken = default) => ReadEventsAsync(
            $"api/v1/app-services/assistant/runs/{runId:D}/events", PlatformJsonContext.Default.AssistantEventDto, cancellationToken);

    public IAsyncEnumerable<PlatformUpdateDto> ReadPlatformUpdatesAsync(CancellationToken cancellationToken = default) =>
        ReadEventsAsync("api/v1/community/notifications/events", PlatformJsonContext.Default.PlatformUpdateDto, cancellationToken);

    private async IAsyncEnumerable<T> ReadEventsAsync<T>(string path, JsonTypeInfo<T> metadata,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        using (var deadline = OperationDeadline(cancellationToken))
        {
            using var request = await CreateRequestAsync(HttpMethod.Get, path, null, deadline.Token).ConfigureAwait(false);
            request.Headers.Accept.Clear();
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            try
            {
                await EnsureSuccessAsync(response, deadline.Token).ConfigureAwait(false);
                if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
                    throw new InvalidDataException("The gateway did not return an event stream.");
                deadline.Token.ThrowIfCancellationRequested();
            }
            catch
            {
                response.Dispose();
                throw;
            }
            // Only stream establishment has a request deadline. The caller owns an established live stream's lifetime.
            deadline.CancelAfter(Timeout.InfiniteTimeSpan);
        }
        using var ownedResponse = response;
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, 4096, leaveOpen: true);
        var lines = new BoundedLineReader(reader, MaximumEventCharacters);
        var data = new StringBuilder();
        while (await lines.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (data.Length + line.Length + 1 > MaximumEventCharacters)
                throw new InvalidDataException("The gateway event exceeds the bounded event size.");
            if (line.Length == 0)
            {
                if (data.Length > 0)
                {
                    var payload = data.ToString().TrimEnd('\n');
                    data.Clear();
                    if (payload == "[DONE]") yield break;
                    var result = JsonSerializer.Deserialize(payload, metadata)
                        ?? throw new InvalidDataException("The gateway returned an empty event.");
                    yield return result;
                }
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
                data.Append(line.AsSpan(5).TrimStart()).Append('\n');
        }
        // A disconnected partial event is never treated as a completed run.
    }

    private async Task<HttpResponseMessage> SendRequestAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        try
        {
            return await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (TaskCanceledException error) when (error.InnerException is HttpRequestException original)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(original).Throw();
            throw;
        }
    }

    private readonly struct RequestDeadline : IDisposable
    {
        private readonly CancellationTokenSource _cts;
        private readonly CancellationTokenRegistration _link;

        public RequestDeadline(TimeSpan timeout, CancellationToken cancellationToken)
        {
            _cts = new CancellationTokenSource(timeout);
            _link = cancellationToken.CanBeCanceled
                ? cancellationToken.UnsafeRegister(static state =>
                {
                    try { ((CancellationTokenSource)state!).Cancel(); }
                    catch (ObjectDisposedException) { }
                }, _cts)
                : default;
        }

        public CancellationToken Token => _cts.Token;
        public void CancelAfter(TimeSpan delay) => _cts.CancelAfter(delay);

        public void Dispose()
        {
            _link.Unregister();
            _cts.Dispose();
        }
    }

    private RequestDeadline OperationDeadline(CancellationToken cancellationToken) =>
        new(_requestTimeout, cancellationToken);

    private async Task<HttpRequestMessage> CreateRequestAsync(HttpMethod method, string relativePath,
        object? body, CancellationToken cancellationToken)
    {
        var path = relativePath.TrimStart('/');
        if (!path.StartsWith("api/v1/", StringComparison.Ordinal) || relativePath.StartsWith("//", StringComparison.Ordinal) ||
            path.Contains('\\') || path.Contains('#'))
            throw new ArgumentException("Only versioned relative gateway routes are accepted.", nameof(relativePath));
        var uri = new Uri(_baseUri, path);
        if (uri.Scheme != _baseUri.Scheme || uri.Authority != _baseUri.Authority ||
            !uri.AbsolutePath.StartsWith(_baseUri.AbsolutePath + "api/v1/", StringComparison.Ordinal))
            throw new ArgumentException("A gateway request cannot escape its configured origin or API prefix.", nameof(relativePath));
        var request = new HttpRequestMessage(method, uri);
        var selectedProfile = _profileId();
        try
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            var token = await _accessToken(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (_profileId() != selectedProfile)
                throw new OperationCanceledException("The acting profile changed while resolving this request's credentials.", cancellationToken);
            if (!string.IsNullOrEmpty(token)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (selectedProfile is { } profileId) request.Headers.Add("X-Aquavelle-Profile", profileId.ToString("D"));
            if (body is not null)
            {
                var metadata = PlatformJsonContext.Default.GetTypeInfo(body.GetType())
                    ?? throw new NotSupportedException($"Use a public wire DTO or JsonObject; no metadata for {body.GetType().Name}.");
                var json = JsonSerializer.Serialize(body, metadata);
                if (Encoding.UTF8.GetByteCount(json) > 1024 * 1024) throw new InvalidDataException("The request exceeds the JSON request limit.");
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }
            return request;
        }
        catch { request.Dispose(); throw; }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        PlatformProblem? problem = null;
        try
        {
            var bytes = await ReadBoundedAsync(response.Content, MaximumErrorBytes, cancellationToken).ConfigureAwait(false);
            problem = JsonSerializer.Deserialize(bytes, PlatformJsonContext.Default.PlatformProblem);
        }
        catch (JsonException) { }
        catch (InvalidDataException) { }
        throw new PlatformApiException(response.StatusCode, problem ?? new PlatformProblem
        {
            Status = (int)response.StatusCode, Code = "gateway_error",
            Title = "The connected service could not complete this request."
        });
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, int limit, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > limit) throw new InvalidDataException("Gateway response exceeds the response limit.");
        await using var input = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (output.Length + read > limit) throw new InvalidDataException("Gateway response exceeds the response limit.");
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
        return output.ToArray();
    }

    private sealed class NonOwningStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { }
    }

    // Bound allocation while reading, including a peer that never sends a newline.
    // SSE permits CR, LF and CRLF separators; StreamReader.ReadLineAsync is unbounded.
    private sealed class BoundedLineReader(TextReader reader, int maximumCharacters)
    {
        private readonly char[] _buffer = new char[2048];
        private int _offset;
        private int _count;
        private bool _skipLineFeed;

        public async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            var line = new StringBuilder();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_offset == _count)
                {
                    _count = await reader.ReadAsync(_buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                    _offset = 0;
                    if (_count == 0) return line.Length == 0 ? null : line.ToString();
                }
                var character = _buffer[_offset++];
                if (_skipLineFeed)
                {
                    _skipLineFeed = false;
                    if (character == '\n') continue;
                }
                if (character is '\r' or '\n')
                {
                    _skipLineFeed = character == '\r';
                    return line.ToString();
                }
                if (line.Length == maximumCharacters)
                    throw new InvalidDataException("The gateway event line exceeds the bounded event size.");
                line.Append(character);
            }
        }
    }
}

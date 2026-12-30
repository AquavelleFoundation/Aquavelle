// SPDX-License-Identifier: MPL-2.0
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Infrastructure.Identity;
using Microsoft.IdentityModel.Tokens;

namespace Aquavelle.Infrastructure.Tests.Services;

public sealed class CloudAuthorizationServiceTests
{
    private const string DatabaseKey = "aquavelle.db.key";

    [Fact]
    public async Task SignInAsync_PkceS256NonceJwtValidation_PersistsTokensUnderDeterministicSha256Key()
    {
        using var server = new LoopbackOidcServer();
        var options = server.CreateOptions("aquavelle-desktop-test");
        var storage = new RecordingSecureStorage();
        storage.Seed(DatabaseKey, "never-touch-db-key");
        var browser = new FakeAuthorizationBrowser(authorizeUri =>
        {
            var q = ParseQuery(authorizeUri.Query);
            Assert.Equal("S256", q["code_challenge_method"]);
            Assert.Equal("login", q["prompt"]);
            Assert.Contains("aquavelle-api", q["scope"], StringComparison.Ordinal);
            server.ExpectedChallenge = q["code_challenge"];
            server.ExpectedNonce = q["nonce"];
            var cb = new UriBuilder(options.RedirectUri)
            {
                Query = $"code=auth-code-123&state={Uri.EscapeDataString(q["state"])}"
            };
            return cb.Uri;
        });

        var service = new CloudAuthorizationService(storage, browser);
        var tokens = await service.SignInAsync(options);

        Assert.Equal("access-signin-1", tokens.AccessToken);
        Assert.Equal("refresh-signin-1", tokens.RefreshToken);
        Assert.True(tokens.ExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(50));

        var expectedKey = ExpectedStorageKey(options);
        Assert.StartsWith("cloud-session.v1.", expectedKey, StringComparison.Ordinal);
        Assert.Equal(expectedKey, storage.LastWrittenKey);
        var restored = await service.RestoreAsync(options);
        Assert.Equal(tokens, restored);
        Assert.Equal("never-touch-db-key", await storage.GetAsync(DatabaseKey));
    }

    [Theory]
    [InlineData("state-mismatch")]
    [InlineData("access-denied")]
    [InlineData("nonce-mismatch")]
    [InlineData("token-rejected")]
    [InlineData("issuer-mismatch")]
    public async Task SignInAsync_InvalidCallbackOrRejectedProvider_PreservesExistingStoredSession(string fault)
    {
        using var server = new LoopbackOidcServer();
        var options = server.CreateOptions("aquavelle-desktop-test");
        var expectedKey = ExpectedStorageKey(options);
        var initialSession = JsonSerializer.Serialize(
            new CloudSessionTokens("existing-access", "existing-refresh", DateTimeOffset.UtcNow.AddHours(1)),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        var storage = new RecordingSecureStorage();
        storage.Seed(expectedKey, initialSession);
        storage.Seed(DatabaseKey, "never-touch-db-key");

        server.TokenStatusCode = fault == "token-rejected" ? 400 : 200;
        if (fault == "issuer-mismatch")
            server.IdTokenIssuerOverride = "https://other.invalid/";
        if (fault == "nonce-mismatch")
            server.IdTokenNonceOverride = "wrong-nonce";

        var browser = new FakeAuthorizationBrowser(authorizeUri =>
        {
            var q = ParseQuery(authorizeUri.Query);
            server.ExpectedChallenge = q["code_challenge"];
            server.ExpectedNonce = q["nonce"];
            var cbQuery = fault switch
            {
                "state-mismatch" => "code=auth-code-123&state=wrong-state",
                "access-denied" => $"error=access_denied&state={Uri.EscapeDataString(q["state"])}",
                _ => $"code=auth-code-123&state={Uri.EscapeDataString(q["state"])}"
            };
            return new UriBuilder(options.RedirectUri) { Query = cbQuery }.Uri;
        });

        var service = new CloudAuthorizationService(storage, browser);
        await Assert.ThrowsAnyAsync<Exception>(() => service.SignInAsync(options));

        Assert.Equal(0, storage.WriteCount);
        Assert.Equal(0, storage.RemoveCount);
        Assert.Equal(initialSession, await storage.GetAsync(expectedKey));
        Assert.Equal("never-touch-db-key", await storage.GetAsync(DatabaseKey));
    }

    [Fact]
    public async Task RefreshAsync_RotatesRefreshToken_PreservesFallbackWhenOmitted_AndDoesNotMutateOnFailure()
    {
        using var server = new LoopbackOidcServer();
        var options = server.CreateOptions("aquavelle-desktop-test");
        var storage = new RecordingSecureStorage();
        var service = new CloudAuthorizationService(storage, new FakeAuthorizationBrowser(_ => throw new NotSupportedException()));
        var key = ExpectedStorageKey(options);

        // 1) Rotates refresh token cleanly.
        var initial = new CloudSessionTokens("old-access", "refresh-1", DateTimeOffset.UtcNow.AddMinutes(5));
        server.NextAccessToken = "rotated-access-2";
        server.NextRefreshToken = "rotated-refresh-2";
        var rotated = await service.RefreshAsync(options, initial);

        Assert.Equal("rotated-access-2", rotated.AccessToken);
        Assert.Equal("rotated-refresh-2", rotated.RefreshToken);
        Assert.Equal(rotated, await service.RestoreAsync(options));
        Assert.Equal("refresh_token", server.LastTokenRequest["grant_type"]);
        Assert.Equal("refresh-1", server.LastTokenRequest["refresh_token"]);

        // 2) Preserves previous refresh token when provider omits refresh_token in response.
        server.NextAccessToken = "access-3";
        server.NextRefreshToken = null;
        var preserved = await service.RefreshAsync(options, rotated);
        Assert.Equal("access-3", preserved.AccessToken);
        Assert.Equal("rotated-refresh-2", preserved.RefreshToken);
        Assert.Equal(preserved, await service.RestoreAsync(options));

        // 3) Provider failure does not overwrite or remove stored session.
        var writesBeforeFailure = storage.WriteCount;
        var snapshot = await storage.GetAsync(key);
        server.TokenStatusCode = 400;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RefreshAsync(options, preserved));
        Assert.Equal(writesBeforeFailure, storage.WriteCount);
        Assert.Equal(0, storage.RemoveCount);
        Assert.Equal(snapshot, await storage.GetAsync(key));

        // 4) Empty refresh token refuses immediately without HTTP call.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RefreshAsync(options, new CloudSessionTokens("a", null, DateTimeOffset.UtcNow.AddHours(1))));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SignOutAsync_RemovesSessionStorageKeyUnconditionallyAndNeverTouchesDatabaseOrDraftKeys(bool discoveryOffline, bool withRefreshToken)
    {
        using var server = new LoopbackOidcServer();
        var options = server.CreateOptions("aquavelle-desktop-test");
        if (discoveryOffline)
            server.Dispose();

        var (storage, sessionKey, draftKey) = CreateSeededSignOutStorage(options);
        var service = new CloudAuthorizationService(storage, new FakeAuthorizationBrowser(_ => throw new NotSupportedException()));
        var tokens = new CloudSessionTokens("tok", withRefreshToken ? "rev-tok" : null, DateTimeOffset.UtcNow.AddHours(1));

        await service.SignOutAsync(options, tokens);

        if (!discoveryOffline && withRefreshToken)
        {
            Assert.Equal(1, server.RevocationRequestCount);
            Assert.Equal("rev-tok", server.LastRevocationRequest["token"]);
            Assert.Equal("refresh_token", server.LastRevocationRequest["token_type_hint"]);
            Assert.Equal("aquavelle-desktop-test", server.LastRevocationRequest["client_id"]);
        }
        else
        {
            Assert.Equal(0, server.RevocationRequestCount);
        }

        await AssertOnlySessionKeyRemovedAsync(storage, sessionKey, draftKey);
    }

    [Fact]
    public async Task SignOutAsync_WhenRevocationReturnsServiceUnavailable_CompletesCleanlyAndPreservesDatabaseAndDraftKeys()
    {
        using var server = new LoopbackOidcServer { RevocationStatusCode = 503 };
        var options = server.CreateOptions("aquavelle-desktop-test");
        var (storage, sessionKey, draftKey) = CreateSeededSignOutStorage(options);
        var service = new CloudAuthorizationService(storage, new FakeAuthorizationBrowser(_ => throw new NotSupportedException()));
        var tokens = new CloudSessionTokens("tok", "rev-tok", DateTimeOffset.UtcNow.AddHours(1));

        await service.SignOutAsync(options, tokens);

        Assert.Equal(1, server.RevocationRequestCount);
        await AssertOnlySessionKeyRemovedAsync(storage, sessionKey, draftKey);
    }

    [Fact]
    public async Task SignOutAsync_WhenRevocationEndpointIsCrossOrigin_ThrowsInvalidDataExceptionWithoutSendingRevokeAndRemovesSessionKey()
    {
        using var server = new LoopbackOidcServer { RevocationEndpointOverride = "https://other.invalid/revoke" };
        var options = server.CreateOptions("aquavelle-desktop-test");
        var (storage, sessionKey, draftKey) = CreateSeededSignOutStorage(options);
        var service = new CloudAuthorizationService(storage, new FakeAuthorizationBrowser(_ => throw new NotSupportedException()));
        var tokens = new CloudSessionTokens("tok", "rev-tok", DateTimeOffset.UtcNow.AddHours(1));

        await Assert.ThrowsAsync<InvalidDataException>(() => service.SignOutAsync(options, tokens));

        Assert.Equal(0, server.RevocationRequestCount);
        await AssertOnlySessionKeyRemovedAsync(storage, sessionKey, draftKey);
    }

    private static (RecordingSecureStorage Storage, string SessionKey, string DraftKey) CreateSeededSignOutStorage(CloudConnectionOptions options)
    {
        var sessionKey = ExpectedStorageKey(options);
        var draftKey = "cloud-drafts.v1." + new string('b', 64);

        var storage = new RecordingSecureStorage();
        storage.Seed(sessionKey, """{"accessToken":"tok","refreshToken":"rev-tok","expiresAtUtc":"2030-01-01T00:00:00Z"}""");
        storage.Seed(draftKey, "draft-secret-material");
        storage.Seed(DatabaseKey, "db-key-must-stay");
        return (storage, sessionKey, draftKey);
    }

    private static async Task AssertOnlySessionKeyRemovedAsync(RecordingSecureStorage storage, string sessionKey, string draftKey)
    {
        Assert.Null(await storage.GetAsync(sessionKey));
        Assert.Equal(new[] { sessionKey }, storage.RemovedKeys);
        Assert.Equal("draft-secret-material", await storage.GetAsync(draftKey));
        Assert.Equal("db-key-must-stay", await storage.GetAsync(DatabaseKey));
    }

    private static string ExpectedStorageKey(CloudConnectionOptions options) =>
        "cloud-session.v1." + Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(options.Issuer + "\n" + options.ClientId + "\n" + options.RedirectUri)));

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = pair.Split('=', 2);
            result[Uri.UnescapeDataString(split[0])] = Uri.UnescapeDataString(split[1]);
        }
        return result;
    }

    private sealed class FakeAuthorizationBrowser(Func<Uri, Uri> handle) : IAuthorizationBrowser
    {
        public Task<Uri> AuthorizeAsync(Uri authorizationUri, Uri redirectUri, CancellationToken cancellationToken = default) =>
            Task.FromResult(handle(authorizationUri));
    }

    private sealed class RecordingSecureStorage : ISecureStorageService
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        public int WriteCount { get; private set; }
        public int RemoveCount { get; private set; }
        public string? LastWrittenKey { get; private set; }
        public List<string> RemovedKeys { get; } = [];

        public void Seed(string key, string value) => _values[key] = value;

        public Task<string?> GetAsync(string key) =>
            Task.FromResult(_values.TryGetValue(key, out var val) ? val : null);

        public Task SetAsync(string key, string value)
        {
            WriteCount++;
            LastWrittenKey = key;
            _values[key] = value;
            return Task.CompletedTask;
        }

        public Task<bool> RemoveAsync(string key)
        {
            RemoveCount++;
            RemovedKeys.Add(key);
            return Task.FromResult(_values.Remove(key));
        }
    }

    private sealed class LoopbackOidcServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly int _port;
        private readonly RSA _rsa = RSA.Create(2048);
        private readonly string _kid = Guid.NewGuid().ToString("N");
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;

        public string? ExpectedChallenge { get; set; }
        public string? ExpectedNonce { get; set; }
        public string? IdTokenIssuerOverride { get; set; }
        public string? IdTokenNonceOverride { get; set; }
        public string? RevocationEndpointOverride { get; set; }
        public int TokenStatusCode { get; set; } = 200;
        public int RevocationStatusCode { get; set; } = 200;
        public int RevocationRequestCount { get; private set; }
        public string NextAccessToken { get; set; } = "access-signin-1";
        public string? NextRefreshToken { get; set; } = "refresh-signin-1";
        public Dictionary<string, string> LastTokenRequest { get; private set; } = [];
        public Dictionary<string, string> LastRevocationRequest { get; private set; } = [];

        public LoopbackOidcServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(ServeAsync);
        }

        public CloudConnectionOptions CreateOptions(string clientId) =>
            new(1, Origin, Origin, clientId, $"http://127.0.0.1:{_port}/oauth/callback");

        private string Origin => $"http://127.0.0.1:{_port}/";

        private async Task ServeAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }

                _ = Task.Run(() => HandleClientAsync(client), CancellationToken.None);
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using var _ = client;
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);

            var requestLine = await reader.ReadLineAsync();
            if (string.IsNullOrEmpty(requestLine)) return;
            var parts = requestLine.Split(' ');
            if (parts.Length < 2) return;
            var method = parts[0];
            var path = parts[1].Split('?', 2)[0];

            var contentLength = 0;
            while (true)
            {
                var header = await reader.ReadLineAsync();
                if (string.IsNullOrEmpty(header)) break;
                if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(header.Split(':', 2)[1].Trim(), out var len))
                    contentLength = len;
            }

            var body = "";
            if (contentLength > 0)
            {
                var buf = new char[contentLength];
                var read = 0;
                while (read < contentLength)
                {
                    var n = await reader.ReadAsync(buf, read, contentLength - read);
                    if (n == 0) break;
                    read += n;
                }
                body = new string(buf, 0, read);
            }

            (int Status, string Body) response = (method, path) switch
            {
                ("GET", "/.well-known/openid-configuration") => (200, new JsonObject
                {
                    ["issuer"] = Origin,
                    ["authorization_endpoint"] = Origin + "authorize",
                    ["token_endpoint"] = Origin + "token",
                    ["jwks_uri"] = Origin + "jwks",
                    ["revocation_endpoint"] = RevocationEndpointOverride ?? (Origin + "revoke")
                }.ToJsonString()),
                ("GET", "/jwks") => (200, BuildJwksJson()),
                ("POST", "/token") => HandleToken(body),
                ("POST", "/revoke") => HandleRevoke(body),
                _ => (404, """{"error":"not_found"}""")
            };

            var bytes = Encoding.UTF8.GetBytes(
                $"HTTP/1.1 {response.Status} {(response.Status == 200 ? "OK" : "Error")}\r\n" +
                $"Content-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(response.Body)}\r\nConnection: close\r\n\r\n{response.Body}");
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
        }

        private (int, string) HandleToken(string body)
        {
            var form = ParseForm(body);
            LastTokenRequest = form;
            if (TokenStatusCode != 200)
                return (TokenStatusCode, """{"error":"invalid_grant"}""");

            if (form.TryGetValue("grant_type", out var grant) && grant == "authorization_code")
            {
                if (!form.TryGetValue("code_verifier", out var verifier))
                    return (400, """{"error":"invalid_request"}""");
                var computed = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
                if (computed != ExpectedChallenge)
                    return (400, """{"error":"invalid_grant"}""");
            }

            var payload = new JsonObject
            {
                ["access_token"] = NextAccessToken,
                ["token_type"] = "Bearer",
                ["expires_in"] = 3600,
                ["id_token"] = BuildIdToken(form["client_id"])
            };
            if (NextRefreshToken is not null)
                payload["refresh_token"] = NextRefreshToken;
            return (200, payload.ToJsonString());
        }

        private (int, string) HandleRevoke(string body)
        {
            RevocationRequestCount++;
            LastRevocationRequest = ParseForm(body);
            return (RevocationStatusCode, RevocationStatusCode == 200 ? "{}" : """{"error":"temporarily_unavailable"}""");
        }

        private string BuildJwksJson()
        {
            var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(_rsa) { KeyId = _kid });
            var keyObj = new JsonObject
            {
                ["kty"] = jwk.Kty,
                ["kid"] = _kid,
                ["use"] = "sig",
                ["alg"] = SecurityAlgorithms.RsaSha256,
                ["n"] = jwk.N,
                ["e"] = jwk.E
            };
            return new JsonObject { ["keys"] = new JsonArray(keyObj) }.ToJsonString();
        }

        private string BuildIdToken(string clientId)
        {
            var credentials = new SigningCredentials(
                new RsaSecurityKey(_rsa) { KeyId = _kid },
                SecurityAlgorithms.RsaSha256);
            var claims = new List<Claim>
            {
                new("sub", "account-test-1"),
                new("nonce", IdTokenNonceOverride ?? ExpectedNonce ?? "")
            };
            var now = DateTime.UtcNow;
            var token = new JwtSecurityToken(
                issuer: IdTokenIssuerOverride ?? Origin,
                audience: clientId,
                claims: claims,
                notBefore: now.AddMinutes(-1),
                expires: now.AddMinutes(10),
                signingCredentials: credentials);
            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        private static Dictionary<string, string> ParseForm(string body)
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var part in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=', 2);
                if (kv.Length == 2)
                    dict[WebUtility.UrlDecode(kv[0])] = WebUtility.UrlDecode(kv[1]);
            }
            return dict;
        }

        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            try { _acceptLoop.Wait(TimeSpan.FromSeconds(2)); } catch { }
            _rsa.Dispose();
            _cts.Dispose();
        }
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Aquavelle.Infrastructure.Identity;

/// <summary>Public native client: external browser, code + S256 PKCE, validated issuer/JWKS/nonce and OS token store.</summary>
public sealed class CloudAuthorizationService(ISecureStorageService secureStorage, IAuthorizationBrowser browser) : ICloudAuthorizationService
{
    private static HttpClient CreateHttp() => new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30) };
    public async Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default)
    {
        ValidateOptions(options); ct.ThrowIfCancellationRequested();
        var raw = await secureStorage.GetAsync(StorageKey(options)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (raw is null) return null;
        if (raw.Length > 65536) throw new InvalidDataException("The saved cloud session is invalid. Sign out and sign in again.");
        return DecodeStoredSession(raw);
    }
    // Only the local three-field format is supported here. Refuse newer or ambiguous
    // metadata without rewriting it; OAuth response extensions remain independent.
    private static CloudSessionTokens DecodeStoredSession(string raw)
    {
        try
        {
            using var document = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 2 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw InvalidStoredSession();
            var fields = new HashSet<string>(StringComparer.Ordinal);
            string? accessToken = null, refreshToken = null;
            DateTimeOffset expiresAtUtc = default;
            foreach (var field in document.RootElement.EnumerateObject())
            {
                if (!fields.Add(field.Name)) throw InvalidStoredSession();
                switch (field.Name)
                {
                    case "accessToken":
                        if (field.Value.ValueKind != JsonValueKind.String
                            || string.IsNullOrWhiteSpace(accessToken = field.Value.GetString())) throw InvalidStoredSession();
                        break;
                    case "refreshToken":
                        if (field.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) throw InvalidStoredSession();
                        refreshToken = field.Value.ValueKind == JsonValueKind.Null ? null : field.Value.GetString();
                        break;
                    case "expiresAtUtc":
                        if (field.Value.ValueKind != JsonValueKind.String
                            || !field.Value.TryGetDateTimeOffset(out expiresAtUtc)) throw InvalidStoredSession();
                        break;
                    default:
                        throw InvalidStoredSession();
                }
            }
            if (fields.Count != 3) throw InvalidStoredSession();
            return new CloudSessionTokens(accessToken!, refreshToken, expiresAtUtc);
        }
        catch (JsonException)
        {
            // Parser details can contain credential content. Keep refusal diagnostics generic.
            throw InvalidStoredSession();
        }
    }
    private static InvalidDataException InvalidStoredSession() => new("The saved cloud session is invalid.");
    public async Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default)
    {
        ValidateOptions(options);
        using var http = CreateHttp();
        var configuration = await DiscoverAsync(options, http, ct).ConfigureAwait(false);
        var verifier = RandomToken(); var state = RandomToken(); var nonce = RandomToken();
        var challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var query = new Dictionary<string, string> { ["client_id"] = options.ClientId, ["response_type"] = "code",
            ["redirect_uri"] = options.RedirectUri, ["scope"] = "openid profile offline_access aquavelle-api",
            ["prompt"] = "login", ["code_challenge"] = challenge, ["code_challenge_method"] = "S256", ["state"] = state, ["nonce"] = nonce };
        var authorization = new Uri(configuration.AuthorizationEndpoint + "?" + Encode(query));
        var callback = await browser.AuthorizeAsync(authorization, new Uri(options.RedirectUri), ct).ConfigureAwait(false);
        ValidateCallback(callback, new Uri(options.RedirectUri));
        var returned = ParseQuery(callback.Query);
        if (!returned.TryGetValue("state", out var actualState) || !FixedEquals(actualState, state))
            throw new InvalidDataException("The sign-in callback did not match this request.");
        if (returned.ContainsKey("error")) throw new InvalidOperationException("Sign-in was declined or could not finish.");
        if (!returned.TryGetValue("code", out var code) || string.IsNullOrWhiteSpace(code))
            throw new InvalidDataException("Sign-in returned no authorization code.");
        var response = await ExchangeAsync(http, configuration.TokenEndpoint, new()
        {
            ["grant_type"] = "authorization_code", ["client_id"] = options.ClientId, ["redirect_uri"] = options.RedirectUri,
            ["code"] = code, ["code_verifier"] = verifier
        }, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(response.IdToken)) throw new InvalidDataException("The identity provider returned no identity token.");
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        var principal = handler.ValidateToken(response.IdToken, new TokenValidationParameters
        {
            ValidIssuer = configuration.Issuer, ValidAudience = options.ClientId,
            IssuerSigningKeys = configuration.SigningKeys, ValidateIssuerSigningKey = true,
            RequireSignedTokens = true, ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256], ClockSkew = TimeSpan.FromSeconds(30)
        }, out _);
        var returnedNonce = principal.FindFirst("nonce")?.Value;
        if (returnedNonce is null || !FixedEquals(returnedNonce, nonce)) throw new InvalidDataException("The identity token did not match this sign-in request.");
        return await SaveAsync(options, response, null, ct).ConfigureAwait(false);
    }
    public async Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default)
    {
        ValidateOptions(options);
        if (string.IsNullOrEmpty(tokens.RefreshToken)) throw new InvalidOperationException("Sign in again to renew this session.");
        using var http = CreateHttp();
        var configuration = await DiscoverAsync(options, http, ct).ConfigureAwait(false);
        var response = await ExchangeAsync(http, configuration.TokenEndpoint,
            new() { ["grant_type"] = "refresh_token", ["client_id"] = options.ClientId, ["refresh_token"] = tokens.RefreshToken }, ct).ConfigureAwait(false);
        return await SaveAsync(options, response, tokens.RefreshToken, ct).ConfigureAwait(false);
    }
    public async Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default)
    {
        // Local removal is unconditional even if revocation is offline. Never touch the database key.
        await secureStorage.RemoveAsync(StorageKey(options)).ConfigureAwait(false);
        if (tokens?.RefreshToken is null) return;
        using var http = CreateHttp();
        try
        {
            var configuration = await DiscoverAsync(options, http, ct).ConfigureAwait(false);
            string url;
            if (!string.IsNullOrWhiteSpace(configuration.RevocationEndpoint))
                url = configuration.RevocationEndpoint;
            else if (!TryGetAdditionalEndpoint(configuration, "revocation_endpoint", out url))
                return;
            ValidateEndpoint(url, options.Issuer);
            using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["client_id"] = options.ClientId,
                ["token"] = tokens.RefreshToken, ["token_type_hint"] = "refresh_token" });
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
            using var deadline = NetworkDeadline(ct);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            _ = await ReadBoundedTextAsync(response.Content, deadline.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException ex) when (IsOfflineDiscoveryFailure(ex)) { }
    }
    private static bool TryGetAdditionalEndpoint(OpenIdConnectConfiguration configuration, string key, out string url)
    {
        if (configuration.AdditionalData.TryGetValue(key, out var endpoint))
        {
            if (endpoint is string raw && !string.IsNullOrWhiteSpace(raw))
            {
                url = raw;
                return true;
            }
            if (endpoint is JsonElement { ValueKind: JsonValueKind.String } element
                && element.GetString() is { } text && !string.IsNullOrWhiteSpace(text))
            {
                url = text;
                return true;
            }
        }
        url = string.Empty;
        return false;
    }
    private static bool IsOfflineDiscoveryFailure(Exception ex)
    {
        var current = ex.InnerException;
        for (var depth = 0; current is not null && depth < 5; depth++)
        {
            if (current is HttpRequestException or OperationCanceledException or IOException or SocketException)
                return true;
            current = current.InnerException;
        }
        return false;
    }
    private async Task<CloudSessionTokens> SaveAsync(CloudConnectionOptions options, OAuthTokenResponse response, string? oldRefresh, CancellationToken ct)
    {
        if (!response.TokenType.Equals("Bearer", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(response.AccessToken)
            || response.ExpiresIn is <= 0 or > 86400) throw new InvalidDataException("The provider returned an unsupported token response.");
        var tokens = new CloudSessionTokens(response.AccessToken, response.RefreshToken ?? oldRefresh, DateTimeOffset.UtcNow.AddSeconds(response.ExpiresIn));
        ct.ThrowIfCancellationRequested();
        await secureStorage.SetAsync(StorageKey(options), JsonSerializer.Serialize(tokens, CloudJsonContext.Default.CloudSessionTokens)).ConfigureAwait(false);
        return tokens;
    }
    private static async Task<OpenIdConnectConfiguration> DiscoverAsync(CloudConnectionOptions options, HttpClient http, CancellationToken ct)
    {
        var retriever = new OriginDocumentRetriever(http, options.Issuer);
        var discovery = options.Issuer.TrimEnd('/') + "/.well-known/openid-configuration";
        var manager = new ConfigurationManager<OpenIdConnectConfiguration>(discovery, new OpenIdConnectConfigurationRetriever(), retriever);
        var configuration = await manager.GetConfigurationAsync(ct).ConfigureAwait(false);
        if (!string.Equals(configuration.Issuer, new Uri(options.Issuer, UriKind.Absolute).AbsoluteUri, StringComparison.Ordinal))
            throw new InvalidDataException("The identity issuer does not match configuration.");
        ValidateEndpoint(configuration.AuthorizationEndpoint, options.Issuer); ValidateEndpoint(configuration.TokenEndpoint, options.Issuer);
        ValidateEndpoint(configuration.JwksUri, options.Issuer);
        return configuration;
    }
    private static async Task<OAuthTokenResponse> ExchangeAsync(HttpClient http, string endpoint,
        Dictionary<string, string> values, CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(values);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = content };
        using var deadline = NetworkDeadline(ct);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Sign-in or session renewal was rejected. Sign in again.");
        var json = await ReadBoundedTextAsync(response.Content, deadline.Token).ConfigureAwait(false);
        return JsonSerializer.Deserialize(json, CloudJsonContext.Default.OAuthTokenResponse)
            ?? throw new InvalidDataException("The identity provider returned no token response.");
    }
    private sealed class OriginDocumentRetriever(HttpClient http, string issuer) : IDocumentRetriever
    {
        public async Task<string> GetDocumentAsync(string address, CancellationToken cancel)
        {
            ValidateEndpoint(address, issuer);
            using var deadline = NetworkDeadline(cancel);
            using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await ReadBoundedTextAsync(response.Content, deadline.Token).ConfigureAwait(false);
        }
    }
    private static CancellationTokenSource NetworkDeadline(CancellationToken ct)
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        return deadline;
    }
    private static async Task<string> ReadBoundedTextAsync(HttpContent content, CancellationToken ct)
    {
        const int limit = 256 * 1024;
        if (content.Headers.ContentLength > limit) throw new InvalidDataException("The identity response is too large.");
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream(); var chunk = new byte[4096]; int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > limit) throw new InvalidDataException("The identity response is too large.");
            buffer.Write(chunk, 0, read);
        }
        return new UTF8Encoding(false, true).GetString(buffer.ToArray());
    }
    public static void ValidateOptions(CloudConnectionOptions options)
    {
        if (options.Version != 1 || string.IsNullOrWhiteSpace(options.ClientId) || options.ClientId.Length > 200)
            throw new ArgumentException("Configure the gateway and a registered public native client.");
        foreach (var text in new[] { options.Gateway, options.Issuer })
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || uri.Query.Length > 0
                || uri.Fragment.Length > 0 || (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)))
                throw new ArgumentException("Use an HTTPS gateway and issuer, or an explicit loopback development gateway.");
        }
        var gateway = new Uri(options.Gateway); ValidateEndpoint(options.Issuer, gateway.GetLeftPart(UriPartial.Authority));
        if (!string.Equals(new Uri(options.Issuer).AbsoluteUri, new Uri(gateway.GetLeftPart(UriPartial.Authority)).AbsoluteUri, StringComparison.Ordinal))
            throw new ArgumentException("The identity issuer must be this gateway's exact public origin.");
        if (!Uri.TryCreate(options.RedirectUri, UriKind.Absolute, out var redirect) || redirect.Query.Length > 0 || redirect.Fragment.Length > 0
            || !((redirect.Scheme == "com.innvt.aquavelle" && redirect.Authority.Length == 0 && redirect.AbsolutePath == "/oauth/callback")
                || (redirect.Scheme == "http" && redirect.Host == "127.0.0.1" && redirect.AbsolutePath == "/oauth/callback" && redirect.Port > 1024)))
            throw new ArgumentException("Use the exact registered Aquavelle mobile callback or a fixed loopback callback.");
    }
    private static void ValidateCallback(Uri callback, Uri expected)
    {
        if (!callback.IsAbsoluteUri || callback.Scheme != expected.Scheme || callback.Host != expected.Host
            || callback.Port != expected.Port || callback.AbsolutePath != expected.AbsolutePath
            || callback.UserInfo.Length != 0 || callback.Fragment.Length != 0)
            throw new InvalidDataException("The sign-in callback did not use the configured exact callback address.");
    }
    private static void ValidateEndpoint(string value, string issuer)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.GetLeftPart(UriPartial.Authority) != new Uri(issuer).GetLeftPart(UriPartial.Authority)
            || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0) throw new InvalidDataException("Identity endpoints must stay on the configured gateway origin.");
    }
    private static string StorageKey(CloudConnectionOptions options) => "cloud-session.v1." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(options.Issuer + "\n" + options.ClientId + "\n" + options.RedirectUri)));
    private static string RandomToken() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
    private static bool FixedEquals(string left, string right) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right));
    private static string Encode(Dictionary<string, string> values) => string.Join('&', values.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (query.Length > 16384) throw new InvalidDataException("The sign-in callback is too large.");
        foreach (var field in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = field.Split('=', 2);
            if (pair.Length != 2 || !result.TryAdd(WebUtility.UrlDecode(pair[0]), WebUtility.UrlDecode(pair[1])))
                throw new InvalidDataException("The sign-in callback contains invalid or duplicate fields.");
        }
        return result;
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Text.Json.Serialization;
using Aquavelle.Application.DTOs;

namespace Aquavelle.Infrastructure.Identity;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CloudSessionTokens))]
[JsonSerializable(typeof(OAuthTokenResponse))]
internal partial class CloudJsonContext : JsonSerializerContext;
internal sealed record OAuthTokenResponse
{
    [JsonPropertyName("access_token")] public string AccessToken { get; init; } = "";
    [JsonPropertyName("refresh_token")] public string? RefreshToken { get; init; }
    [JsonPropertyName("id_token")] public string? IdToken { get; init; }
    [JsonPropertyName("token_type")] public string TokenType { get; init; } = "";
    [JsonPropertyName("expires_in")] public int ExpiresIn { get; init; }
}

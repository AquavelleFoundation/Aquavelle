// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Application.DTOs;

public sealed record CloudConnectionOptions(int Version, string Gateway, string Issuer, string ClientId, string RedirectUri)
{
    // Absent in existing Version1 files: retain their established connection behavior.
    // This App preference changes no issuer, callback, credential key or server authority.
    public bool LocalOnly { get; init; }
}
public sealed record CloudSessionTokens(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAtUtc);

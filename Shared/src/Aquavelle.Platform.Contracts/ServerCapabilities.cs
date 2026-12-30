// SPDX-License-Identifier: MPL-2.0
using System.Text.Json.Serialization;
namespace Aquavelle.Platform.Contracts;

/// <summary>Public routing declarations only; never service health, permissions or federation.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ServerAreaDeclarationDto
{
    public required string AreaId { get; init; }
    public required string Declaration { get; init; }
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ServerCapabilitiesDto
{
    public const int MaximumResponseBytes = 16 * 1024;
    public static IReadOnlyList<string> AreaIds { get; } = Array.AsReadOnly(new[]
        { "stream", "grove", "bloom", "profile", "market", "haven", "ask", "atlas" });
    public required int SchemaVersion { get; init; }
    public required string ApiVersion { get; init; }
    public required bool FederationSupported { get; init; }
    public required ServerAreaDeclarationDto[] Areas { get; init; }
    public static bool IsSupported(ServerCapabilitiesDto? value) => value is not null
        && value.SchemaVersion == 1 && value.ApiVersion == "v1" && !value.FederationSupported
        && value.Areas is { Length: 8 } && value.Areas.All(row => row is not null
            && AreaIds.Contains(row.AreaId, StringComparer.Ordinal)
            && row.Declaration is "configured" or "disabled" or "unknown")
        && value.Areas.Select(row => row.AreaId).Distinct(StringComparer.Ordinal).Count() == 8;
    public static ServerCapabilitiesDto CopySupported(ServerCapabilitiesDto value)
    {
        if (!IsSupported(value)) throw new NotSupportedException("This server declaration contract is unsupported. Feature support remains unknown.");
        return value with { Areas = AreaIds.Select(id => value.Areas.Single(row => row.AreaId == id) with { }).ToArray() };
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Text.Json.Serialization;

namespace Aquavelle.Platform.Contracts;

/// <summary>Configured recipients, not an ownership, retention, encryption-at-rest or credential attestation.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MediaUploadRecipientDto(
    [property: JsonRequired] int Version,
    [property: JsonRequired] string StorageRouting,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? StorageOrigin,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? StorageRegion,
    [property: JsonRequired] string StorageTransport,
    [property: JsonRequired] string ScannerEndpoint,
    [property: JsonRequired] string ScannerTransport,
    [property: JsonRequired] string ProcessingLocation,
    [property: JsonRequired] string ConfigurationSha256)
{
    public static bool IsComplete(MediaUploadRecipientDto? value)
    {
        if (value is null || value.Version != 1 || value.ScannerTransport != "tcp-plaintext"
            || value.ProcessingLocation != "service-local-ffmpeg-ffprobe"
            || value.ConfigurationSha256 is not { Length: 64 }
            || !value.ConfigurationSha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')
            || !Uri.TryCreate(value.ScannerEndpoint, UriKind.Absolute, out var scanner)
            || scanner.Scheme != "tcp" || scanner.Host.Length is < 1 or > 253 || scanner.Port is < 1 or > 65535
            || scanner.UserInfo.Length != 0 || scanner.Query.Length != 0 || scanner.Fragment.Length != 0
            || value.ScannerEndpoint != scanner.GetLeftPart(UriPartial.Authority)) return false;
        if (value.StorageRouting == "service-filesystem")
            return value.StorageOrigin is null && value.StorageRegion is null && value.StorageTransport == "local-filesystem";
        if (value.StorageRegion is not { Length: > 0 and <= 100 } region
            || region.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')) return false;
        if (value.StorageRouting == "aws-sdk-region")
            return value.StorageOrigin is null && value.StorageTransport == "sdk-https";
        return value.StorageRouting == "configured-origin"
            && Uri.TryCreate(value.StorageOrigin, UriKind.Absolute, out var origin)
            && (origin.Scheme == "https" && value.StorageTransport == "https"
                || origin.Scheme == "http" && origin.IsLoopback && value.StorageTransport == "development-loopback-http")
            && origin.UserInfo.Length == 0 && origin.Query.Length == 0 && origin.Fragment.Length == 0
            && value.StorageOrigin == origin.GetLeftPart(UriPartial.Authority);
    }
}

public sealed record MediaUploadAvailabilityDto(bool Available, string Status, MediaUploadRecipientDto? Recipient);

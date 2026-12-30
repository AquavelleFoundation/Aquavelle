// SPDX-License-Identifier: MPL-2.0
using System.Text.Json.Serialization;

namespace Aquavelle.Platform.Contracts;

public sealed record WeatherQueryInput(double Latitude, double Longitude, int Days,
    bool LocationDisclosureAccepted, WeatherRecipientDto? ReviewedRecipient = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WeatherRecipientDto(
    [property: JsonRequired] string Origin,
    [property: JsonRequired] string ServiceArrangement,
    [property: JsonRequired] string ConfigurationSha256)
{
    // This checks received metadata, not endpoint ownership, retention or entitlement.
    public static bool IsComplete(WeatherRecipientDto? value) => value is not null
        && Uri.TryCreate(value.Origin, UriKind.Absolute, out var origin)
        && (origin.Scheme == "https" || origin.Scheme == "http" && origin.IsLoopback)
        && origin.UserInfo.Length == 0 && origin.Query.Length == 0 && origin.Fragment.Length == 0
        && value.Origin == origin.GetLeftPart(UriPartial.Authority)
        && value.ServiceArrangement is "commercial-subscription" or "self-hosted" or "noncommercial-development"
        && value.ConfigurationSha256 is { Length: 64 }
        && value.ConfigurationSha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
public sealed record ForecastDayDto(string Date, double? MinimumTemperatureCelsius,
    double? MaximumTemperatureCelsius, double? PrecipitationMillimetres, int? WeatherCode);
public sealed record WeatherForecastDto(double RequestedLatitude, double RequestedLongitude,
    double GridLatitude, double GridLongitude, DateTimeOffset RetrievedAtUtc,
    string Timezone, string Quality, string Attribution, string License, string SourceUrl,
    ForecastDayDto[] Days);
public sealed record WeatherAvailabilityDto(bool Available, string Status, string Message,
    WeatherRecipientDto? Recipient = null);

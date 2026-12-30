// SPDX-License-Identifier: MPL-2.0
using System.Text.Json.Serialization;

namespace Aquavelle.UI.Localization;

public sealed record LocalePreferences(int Version = 1, string UiLanguage = "en", string ContentLanguage = "en",
    string FormattingCulture = "en-IN", string CountryCode = "IN", string Currency = "INR", string TimeZone = "UTC", string UnitSystem = "metric");

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LocalePreferences))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal partial class LocaleJsonContext : JsonSerializerContext;

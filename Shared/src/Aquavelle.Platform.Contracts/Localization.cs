// SPDX-License-Identifier: MPL-2.0
using Innvt.Framework.Core.Localization;

namespace Aquavelle.Platform.Contracts;

public sealed record LocalePreferences
{
    public string UiLanguage { get; init; } = "en";
    public string[] ContentLanguages { get; init; } = [];
    public string CountryCode { get; init; } = "";
    public string CurrencyCode { get; init; } = "";
    public string UnitSystem { get; init; } = "metric";
    public string TimeZoneId { get; init; } = "UTC";
}

/// <summary>Coverage is reported per feature; selecting a language does not imply reviewed support.</summary>
public sealed record LanguageCapabilityDto(string Feature, string Language, string Quality,
    string? Reason = null);

public static class TranslationQuality
{
    public const string Reviewed = "reviewed";
    public const string CommunityReviewed = "community-reviewed";
    public const string MachinePreview = "machine-preview";
    public const string OriginalFallback = "original-fallback";
    public const string Unavailable = "unavailable";
}

/// <summary>BCP 47 syntax support independent of the operating system's installed culture catalogue.</summary>
public static class LocaleRules
{
    public static bool IsWellFormedLanguageTag(string? value) => LanguageTags.IsWellFormed(value);

    /// <summary>Checks syntax only; registration, rendering and translation coverage are separate.</summary>
    public static string NormalizeLanguageTag(string value) => LanguageTags.Normalize(value);

    public static string IsolateDisplaySegment(string value) => LanguageTags.IsolateDisplaySegment(value);
}

public static class UnicodeLimits
{
    /// <summary>Call after IME composition commits, without splitting a user's text element.</summary>
    public static bool Fits(string? text, int maximumGraphemes, int maximumUtf8Bytes) =>
        UnicodeTextLimits.Fits(text, maximumGraphemes, maximumUtf8Bytes);
}

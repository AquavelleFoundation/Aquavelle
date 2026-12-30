// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
namespace Aquavelle.UI.Localization;

/// <summary>Resource-backed operation messages share the same explicitly labelled English fallback.</summary>
public static class AppText
{
    private static readonly Lazy<Dictionary<string, string>> Original = new(() =>
    {
        using var stream = typeof(AppText).Assembly.GetManifestResourceStream("Aquavelle.UI.Localization.en.json")
            ?? throw new InvalidOperationException("The original-language resources are unavailable.");
        return JsonSerializer.Deserialize(stream, LocaleJsonContext.Default.DictionaryStringString)
            ?? throw new InvalidDataException("The original-language resources are invalid.");
    });
    public static string Count(string key, int count)
    {
        if (Avalonia.Application.Current?.Resources.TryGetValue("AquavelleLocale", out var locale) == true && locale is AppLocaleService service)
            return service.Count(key, count);
        if (count < 0 || !Original.Value.TryGetValue(key + ".one", out var one) || !Original.Value.TryGetValue(key + ".other", out var other))
            throw new ArgumentException("Unknown plural message or invalid count.");
        return Aquavelle.Platform.Contracts.LocalePackRules.Format(new() { Forms = new() { ["one"] = one, ["other"] = other } }, count,
            Aquavelle.Platform.Contracts.LocalePackRules.EnglishIntegerRules, System.Globalization.CultureInfo.InvariantCulture);
    }
    public static string Get(string key)
    {
        if (Avalonia.Application.Current?.Resources.TryGetValue("Text." + key, out var translated) == true && translated is string text) return text;
        return Original.Value.TryGetValue(key, out var original) ? original : key;
    }
    public static System.Globalization.CultureInfo FormattingCulture =>
        Avalonia.Application.Current?.Resources.TryGetValue("AquavelleLocale", out var value) == true && value is AppLocaleService locale
            ? locale.FormattingCulture : System.Globalization.CultureInfo.InvariantCulture;
    public static string Value(object? value, string? format = null) =>
        value is bool boolean ? Get("shared.boolean." + boolean)
            : Aquavelle.Presentation.Localization.SafeTextFormatter.Value(value, FormattingCulture, format);
    public static string Format(string key, params object?[] arguments) =>
        Aquavelle.Presentation.Localization.SafeTextFormatter.Format(Get(key), Original.Value.GetValueOrDefault(key, key),
            arguments.Select(argument => Value(argument)).ToArray());
}

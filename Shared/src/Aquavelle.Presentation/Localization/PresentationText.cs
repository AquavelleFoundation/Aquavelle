// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Controls;

namespace Aquavelle.Presentation.Localization;

/// <summary>Shared English defaults, overridden by a consuming host's resource catalogue.</summary>
public static class PresentationText
{
    private static readonly Lazy<Dictionary<string, string>> English = new(() =>
    {
        using var source = typeof(PresentationText).Assembly.GetManifestResourceStream("Aquavelle.Presentation.Localization.en.json")
            ?? throw new InvalidOperationException("original_resources_missing");
        return JsonSerializer.Deserialize(source, PresentationLocaleJsonContext.Default.DictionaryStringString)
            ?? throw new InvalidDataException("original_resources_invalid");
    });
    public static IReadOnlyDictionary<string, string> OriginalMessages => English.Value;
    public static string Get(string key) => Application.Current?.TryFindResource("Text." + key, out var translated) == true
        && translated is string text ? text : English.Value.GetValueOrDefault(key, key);
    public static string Format(string key, params object?[] arguments)
    {
        var culture = Application.Current?.TryFindResource("AquavelleFormattingCulture", out var value) == true
            && value is CultureInfo selected ? selected : CultureInfo.InvariantCulture;
        return SafeTextFormatter.Format(Get(key), English.Value.GetValueOrDefault(key, key),
            arguments.Select(argument => SafeTextFormatter.Value(argument, culture)).ToArray());
    }
}

public sealed class OriginalTextResources : ResourceDictionary
{
    public OriginalTextResources()
    {
        foreach (var item in PresentationText.OriginalMessages)
        { this["Text." + item.Key] = item.Value; this["OriginalText." + item.Key] = item.Value; }
        this["AquavelleFormattingCulture"] = CultureInfo.InvariantCulture;
    }
}

[JsonSerializable(typeof(Dictionary<string, string>))]
internal partial class PresentationLocaleJsonContext : JsonSerializerContext { }

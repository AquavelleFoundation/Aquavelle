// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Security.Cryptography;
using Innvt.Framework.Core.Localization;

namespace Aquavelle.Platform.Contracts;

/// <summary>A user-selected local JSON pack. Importing it never establishes reviewed coverage.</summary>
public sealed record LocalePack
{
    public LocalePackManifest Manifest { get; init; } = new();
    public Dictionary<string, string> Messages { get; init; } = [];
    public Dictionary<string, LocalePluralMessage> Plurals { get; init; } = [];
    public LocaleFontAsset[] Fonts { get; init; } = [];
}

public sealed record LocalePackManifest
{
    public int SchemaVersion { get; init; } = 1;
    public string PackId { get; init; } = "";
    public string Target { get; init; } = "";
    public string LanguageTag { get; init; } = "";
    public string ReferenceCatalogSha256 { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string Quality { get; init; } = "machine-preview";
    public string LicenseSpdx { get; init; } = "";
    public string LicenseText { get; init; } = "";
    public LocalePluralRule[] PluralRules { get; init; } = [];
}

public sealed record LocaleFontAsset
{
    public string FamilyName { get; init; } = "";
    public string[] Scripts { get; init; } = [];
    public string Sha256 { get; init; } = "";
    public string LicenseSpdx { get; init; } = "";
    public string LicenseText { get; init; } = "";
    /// <summary>JSON encodes these bytes as base64. Font parsing belongs to the platform adapter.</summary>
    public byte[] Data { get; init; } = [];
}

public sealed record LocalePluralMessage
{
    public Dictionary<string, string> Forms { get; init; } = [];
}

/// <summary>Integer-count grammar: first matching rule wins, otherwise "other". No executable expressions.</summary>
public sealed record LocalePluralRule
{
    public string Category { get; init; } = "";
    /// <summary>OR of AND clauses; a clause compares count (or count modulo a positive integer) to an inclusive range.</summary>
    public LocalePluralCondition[][] AnyOf { get; init; } = [];
}

public sealed record LocalePluralCondition(int Modulo, long Minimum, long Maximum, bool Negate = false);

public static class LocalePackRules
{
    public const int MaximumJsonBytes = 48 * 1024 * 1024;
    public const int MaximumFontBytes = 24 * 1024 * 1024;
    public const int MaximumTotalFontBytes = 32 * 1024 * 1024;
    public const int MaximumCount = int.MaxValue;
    private static readonly HashSet<string> Categories = ["zero", "one", "two", "few", "many", "other"];
    private static readonly HashSet<string> FontLicences = ["OFL-1.1", "Apache-2.0", "MIT", "BSD-2-Clause", "BSD-3-Clause", "CC0-1.0"];
    private static readonly HashSet<string> MessageLicences = ["MPL-2.0", "CC-BY-4.0", "CC-BY-SA-4.0", "CC0-1.0", "Apache-2.0", "MIT"];
    public static IReadOnlyList<LocalePluralRule> EnglishIntegerRules { get; } =
        Array.AsReadOnly(new[] { new LocalePluralRule { Category = "one", AnyOf = [[new(0, 1, 1)]] } });

    /// <summary>Call only after a bounded UTF-8 read. Validate before persistence, font parsing or resource activation.</summary>
    public static void Validate(LocalePack pack, string target, string referenceCatalogSha256,
        IReadOnlySet<string>? knownMessageKeys = null)
    {
        ArgumentNullException.ThrowIfNull(pack);
        var manifest = pack.Manifest ?? throw Invalid("A pack manifest is required.");
        if (manifest.SchemaVersion != 1 || target is not ("app" or "website") || manifest.Target != target)
            throw Invalid("This pack targets another application or schema version.");
        if (!SafeId(manifest.PackId) || !LocaleRules.IsWellFormedLanguageTag(manifest.LanguageTag))
            throw Invalid("A pack needs a stable identifier and well-formed language tag.");
        if (!HashSyntax(referenceCatalogSha256) || !HashSyntax(manifest.ReferenceCatalogSha256)
            || !manifest.ReferenceCatalogSha256.Equals(referenceCatalogSha256, StringComparison.OrdinalIgnoreCase))
            throw Invalid("The pack was prepared for a different original-language catalogue revision.");
        if (manifest.Quality is not ("machine-preview" or "community-review-pending"))
            throw Invalid("Local imports cannot establish reviewed translation quality.");
        if (string.IsNullOrWhiteSpace(manifest.Publisher) || !UnicodeLimits.Fits(manifest.Publisher, 200, 800)
            || !MessageLicences.Contains(manifest.LicenseSpdx) || !LicenceText(manifest.LicenseText))
            throw Invalid("The translation publisher and supported licence text are required.");
        ValidateRules(manifest.PluralRules);
        if (pack.Messages is null || pack.Plurals is null || pack.Fonts is null
            || pack.Messages.Count > 2000 || pack.Plurals.Count > 200 || pack.Fonts.Length > 3
            || pack.Messages.Count + pack.Plurals.Count + pack.Fonts.Length == 0)
            throw Invalid("The pack is empty or exceeds supported item limits.");
        foreach (var pair in pack.Messages)
            if (!MessageKey(pair.Key, knownMessageKeys) || string.IsNullOrWhiteSpace(pair.Value) || !UnicodeLimits.Fits(pair.Value, 4096, 16384))
                throw Invalid("A message key or resource value is invalid.");
        foreach (var pair in pack.Plurals)
        {
            if (!MessageKey(pair.Key, knownMessageKeys) || pair.Value?.Forms is not { } forms
                || forms.Count is < 1 or > 6 || !forms.ContainsKey("other"))
                throw Invalid("A plural message requires an original key and an 'other' form.");
            foreach (var form in forms)
                if (!Categories.Contains(form.Key) || string.IsNullOrWhiteSpace(form.Value) || !UnicodeLimits.Fits(form.Value, 1024, 8192))
                    throw Invalid("A plural form is invalid or too large.");
        }
        var families = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long fontBytes = 0;
        foreach (var font in pack.Fonts)
        {
            if (font is null || string.IsNullOrWhiteSpace(font.FamilyName) || font.FamilyName.Length > 128
                || font.FamilyName.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_'))
                || !families.Add(font.FamilyName) || font.Scripts is null || font.Scripts.Length > 32
                || font.Scripts.Any(s => s is null || s.Length != 4 || !s.All(char.IsAsciiLetter))
                || !FontLicences.Contains(font.LicenseSpdx) || !LicenceText(font.LicenseText))
                throw Invalid("A font requires an unambiguous family, script tags and supported licence.");
            if (font.Data is not { Length: >= 4 } data || data.Length > MaximumFontBytes
                || (fontBytes += data.Length) > MaximumTotalFontBytes || !HashSyntax(font.Sha256)
                || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(data), Convert.FromHexString(font.Sha256)))
                throw Invalid("A font has invalid bytes, size or content hash.");
            // Accept only individual OpenType/TrueType faces. Collections and web fonts need distinct adapters.
            if (!(data[0] == 0 && data[1] == 1 && data[2] == 0 && data[3] == 0)
                && !(data[0] == 'O' && data[1] == 'T' && data[2] == 'T' && data[3] == 'O'))
                throw Invalid("Only individual OpenType or TrueType font faces are supported.");
        }
    }

    /// <summary>Copies admitted wire rules into the shared immutable integer grammar; no DTO is modified.</summary>
    public static IntegerPluralRules ToIntegerRules(IReadOnlyList<LocalePluralRule> rules)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(rules);
            return new(rules.Select(rule => rule is null ? throw new ArgumentException("A plural rule is required.")
                : new IntegerPluralRule(rule.Category, (rule.AnyOf ?? throw new ArgumentException("Plural clauses are required."))
                    .Select(clause => (clause ?? throw new ArgumentException("A plural clause is required."))
                        .Select(condition => condition is null ? throw new ArgumentException("A plural condition is required.")
                            : new IntegerPluralCondition(condition.Modulo, condition.Minimum, condition.Maximum, condition.Negate))))));
        }
        catch (ArgumentException error) { throw new InvalidDataException("A plural rule or its clauses are invalid.", error); }
    }

    /// <summary>Admits a pack against the actual separate original namespaces, before persistence or font parsing.</summary>
    public static LocalizationCatalog ValidateForCatalogue(LocalePack pack, string target, LocalizationCatalog original)
    {
        ArgumentNullException.ThrowIfNull(original);
        Validate(pack, target, original.Metadata.ReferenceRevision);
        try
        {
            var rules = ToIntegerRules(pack.Manifest.PluralRules);
            var metadata = new LocaleResourceMetadata(pack.Manifest.LanguageTag, original.Metadata.ReferenceRevision,
                pack.Manifest.PackId, LocalizationOrigin.LocalImport,
                pack.Manifest.Quality == "machine-preview" ? LocalizationQuality.MachinePreview : LocalizationQuality.CommunityReviewPending,
                LocaleTextDirection.Unspecified, fonts: pack.Fonts.Select((font, index) => new LocaleFontResource("font-" + index,
                    font.FamilyName, font.Scripts.Distinct(StringComparer.OrdinalIgnoreCase), FontResourceAvailability.DeclaredNotLoaded)));
            var catalogue = new LocalizationCatalog(metadata, pack.Messages,
                pack.Plurals.Select(pair => KeyValuePair.Create(pair.Key, new LocalizedPlural(pair.Value.Forms, rules))));
            catalogue.ValidateTranslationKeys(original);
            return catalogue;
        }
        catch (ArgumentException error) { throw new InvalidDataException("A pack resource has no matching original namespace or metadata.", error); }
    }

    public static string SelectCategory(long count, IReadOnlyList<LocalePluralRule> rules)
    {
        if (count is < 0 or > MaximumCount) throw new ArgumentOutOfRangeException(nameof(count));
        return ToIntegerRules(rules).SelectCategory(count);
    }

    public static string Format(LocalePluralMessage message, long count, IReadOnlyList<LocalePluralRule> rules,
        CultureInfo formattingCulture)
    {
        var category = SelectCategory(count, rules);
        if (!message.Forms.TryGetValue(category, out var template) && !message.Forms.TryGetValue("other", out template))
            throw Invalid("A plural message needs an 'other' fallback.");
        return template.Replace("{count}", count.ToString("N0", formattingCulture), StringComparison.Ordinal);
    }

    private static void ValidateRules(IReadOnlyList<LocalePluralRule>? rules) => _ = ToIntegerRules(rules!);
    private static bool SafeId(string? value) => value is { Length: >= 3 and <= 64 }
        && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');
    private static bool HashSyntax(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
    private static bool LicenceText(string? value) => !string.IsNullOrWhiteSpace(value) && UnicodeLimits.Fits(value, 32768, 131072);
    private static bool MessageKey(string? value, IReadOnlySet<string>? known) => value is { Length: >= 1 and <= 160 }
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') && (known is null || known.Contains(value));
    private static InvalidDataException Invalid(string message) => new(message);
}

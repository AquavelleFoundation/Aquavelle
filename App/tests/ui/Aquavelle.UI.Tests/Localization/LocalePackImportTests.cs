// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;
using LocalePreferences = Aquavelle.UI.Localization.LocalePreferences;
using Aquavelle.Application.Interfaces.Platform;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Platform;

namespace Aquavelle.UI.Tests.Localization;

public sealed class LocalePackImportTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-locale-tests-" + Guid.NewGuid().ToString("N"));
    private AppLocaleService Service() => new(Path.Combine(_directory, "language.json"));
    [Theory]
    [InlineData(0, "0 local projects.")]
    [InlineData(1, "1 local project.")]
    [InlineData(2, "2 local projects.")]
    public void OriginalGrammarUsesIntegerCountsAndRegionalFormatting(int count, string expected)
    {
        var locale = Service(); Assert.Equal(expected, locale.Count("count.localProjects", count));
        Assert.Throws<ArgumentOutOfRangeException>(() => locale.Count("count.localProjects", -1));
    }
    [Fact] public async Task ImportedPartialCataloguePersistsButMissingPluralKeepsOriginalGrammar()
    {
        var locale = Service(); var pack = Pack(locale) with
        {
            Plurals = new() { ["count.localeMessages"] = new() { Forms = new() { ["one"] = "One: {count}", ["other"] = "Many: {count}" } } }
        };
        using var input = Input(pack); await locale.ImportPackAsync(input, TestContext.Current.CancellationToken);
        Assert.True(input.CanRead); Assert.Equal("Home", locale["home"]); // Import does not change language preference.
        await locale.SaveAsync(new LocalePreferences(UiLanguage: "fr", FormattingCulture: "en-IN"), TestContext.Current.CancellationToken);
        Assert.Equal("Accueil", locale["home"]); Assert.Equal("1 local project.", locale.Count("count.localProjects", 1));
        Assert.Equal("Many: 2", locale.Count("count.localeMessages", 2)); Assert.Contains("machine-preview", locale.Quality);
        var restarted = Service(); await restarted.InitializeAsync(TestContext.Current.CancellationToken); Assert.Equal("Accueil", restarted["home"]);
        restarted.RemovePack(); Assert.Equal("Home", restarted["home"]); Assert.Contains("fallback", restarted.Quality);
    }
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PublicPackRemovalAndAlreadyMissingLeafKeepNormalFallbackAndSavedPreferences(bool alreadyMissing, bool throughCommand)
    {
        var resources = Avalonia.Application.Current!.Resources; var previousResources = resources.ToArray();
        var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup();
        try
        {
            var ct = TestContext.Current.CancellationToken; var locale = Service();
            using (var input = Input(Pack(locale))) await locale.ImportPackAsync(input, ct);
            await locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), ct);
            Assert.Equal("Accueil", locale["home"]);
            var path = Path.Combine(_directory, "language.json.aqpack.json"); var held = path + ".held";
            var acceptedBytes = await File.ReadAllBytesAsync(path, ct);
            var preferencePath = Path.Combine(_directory, "language.json");
            var savedPreferences = await File.ReadAllBytesAsync(preferencePath, ct); var preferences = locale.Preferences;
            var originalImport = locale.LastPackImport; var originalSave = locale.LastSave;
            if (alreadyMissing) File.Move(path, held);
            var changes = 0; locale.Changed += (_, _) => changes++;
            if (throughCommand)
            {
                var picker = new MemoryAttachmentFiles(null); var editor = new LanguageViewModel(locale, picker) { Currency = "EUR" };
                editor.RemovePackCommand.Execute(null);
                Assert.Equal(AppText.Get("ui.locale.pack.removed"), editor.Message);
                Assert.Equal("EUR", editor.Currency); Assert.True(editor.IsDirty); Assert.False(editor.IsSaving);
                Assert.Equal(0, picker.Calls);
            }
            else locale.RemovePack();
            Assert.False(File.Exists(path)); Assert.False(Directory.Exists(path));
            Assert.Equal("Home", locale["home"]); Assert.Contains("fallback", locale.Quality); Assert.Equal(1, changes);
            Assert.Equal(preferences, locale.Preferences); Assert.Equal(savedPreferences, await File.ReadAllBytesAsync(preferencePath, ct));
            Assert.Same(originalImport, locale.LastPackImport); Assert.Same(originalSave, locale.LastSave);
            if (alreadyMissing) Assert.Equal(acceptedBytes, await File.ReadAllBytesAsync(held, ct));
        }
        catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        finally
        {
            failures.Attempt(() => { resources.Clear(); foreach (var pair in previousResources) resources[pair.Key] = pair.Value; });
        }
        failures.ThrowIfFailed();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicPackRemovalRefusesDirectoryConflictBeforeClearingTheAcceptedCatalogue(bool throughCommand)
    {
        var resources = Avalonia.Application.Current!.Resources; var previousResources = resources.ToArray();
        var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup();
        try
        {
            var ct = TestContext.Current.CancellationToken; var locale = Service();
            using (var input = Input(Pack(locale))) await locale.ImportPackAsync(input, ct);
            await locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), ct);
            Assert.Equal("Accueil", locale["home"]);
            var path = Path.Combine(_directory, "language.json.aqpack.json"); var held = path + ".held";
            var acceptedBytes = await File.ReadAllBytesAsync(path, ct); File.Move(path, held);
            Directory.CreateDirectory(path); var retainedPath = Path.Combine(path, "keep.bin"); byte[] retained = [2, 5, 8];
            await File.WriteAllBytesAsync(retainedPath, retained, ct);
            var preferencePath = Path.Combine(_directory, "language.json");
            var savedPreferences = await File.ReadAllBytesAsync(preferencePath, ct); var preferences = locale.Preferences;
            var disclosure = locale.PackDisclosure; var licences = locale.PackLicences; var quality = locale.Quality; var font = locale.CurrentFontFamily;
            var originalImport = locale.LastPackImport; var originalSave = locale.LastSave;
            var changes = 0; locale.Changed += (_, _) => changes++;
            if (throughCommand)
            {
                var picker = new MemoryAttachmentFiles(null); var editor = new LanguageViewModel(locale, picker) { Currency = "EUR" };
                editor.RemovePackCommand.Execute(null);
                Assert.Equal(AppText.Get("ui.locale.pack.unavailable"), editor.Message);
                Assert.NotEqual(AppText.Get("ui.locale.pack.removed"), editor.Message);
                Assert.Equal("EUR", editor.Currency); Assert.True(editor.IsDirty); Assert.False(editor.IsSaving);
                Assert.Equal(0, picker.Calls);
            }
            else
            {
                var error = Record.Exception(locale.RemovePack);
                Assert.True(error is IOException or UnauthorizedAccessException);
            }
            Assert.True(Directory.Exists(path)); Assert.Equal(retained, await File.ReadAllBytesAsync(retainedPath, ct));
            Assert.Equal(acceptedBytes, await File.ReadAllBytesAsync(held, ct));
            Assert.Equal("Accueil", locale["home"]); Assert.Equal(disclosure, locale.PackDisclosure);
            Assert.Equal(licences, locale.PackLicences); Assert.Equal(quality, locale.Quality); Assert.Equal(font, locale.CurrentFontFamily);
            Assert.Equal(0, changes); Assert.Equal(preferences, locale.Preferences);
            Assert.Equal(savedPreferences, await File.ReadAllBytesAsync(preferencePath, ct));
            Assert.Same(originalImport, locale.LastPackImport); Assert.Same(originalSave, locale.LastSave);
        }
        catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        finally
        {
            failures.Attempt(() => { resources.Clear(); foreach (var pair in previousResources) resources[pair.Key] = pair.Value; });
        }
        failures.ThrowIfFailed();
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("stale")]
    [InlineData("unknown-key")]
    [InlineData("reviewed-claim")]
    public async Task InvalidPackKeepsPreviouslyAcceptedLocalBytesAndMessages(string fault)
    {
        var locale = Service(); var valid = Pack(locale); using (var original = Input(valid)) await locale.ImportPackAsync(original, TestContext.Current.CancellationToken);
        var path = Path.Combine(_directory, "language.json.aqpack.json"); var before = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        var invalid = fault switch
        {
            "stale" => valid with { Manifest = valid.Manifest with { ReferenceCatalogSha256 = new string('0', 64) } },
            "unknown-key" => valid with { Messages = new() { ["not.a.catalogue.key"] = "Invalid" } },
            "reviewed-claim" => valid with { Manifest = valid.Manifest with { Quality = "reviewed" } },
            _ => valid
        };
        var json = JsonSerializer.Serialize(invalid, PlatformJsonContext.Default.LocalePack);
        if (fault == "duplicate") json = json.Replace("\"packId\":\"fixture-fr\"", "\"packId\":\"fixture-fr\",\"packId\":\"duplicate\"", StringComparison.Ordinal);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(json));
        await Assert.ThrowsAsync<InvalidDataException>(() => locale.ImportPackAsync(input, TestContext.Current.CancellationToken));
        Assert.Equal(before, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken)); await locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken); Assert.Equal("Accueil", locale["home"]);
    }
    [AvaloniaFact] public async Task RegisteredLicensedFaceKeepsCachedGlyphsAliveAfterPackRemoval()
    {
        var locale = Service(); Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface("fonts:Inter#Inter"), out var face));
        byte[] bytes; using (var fontStream = AssetLoader.Open(new Uri("avares://Avalonia.Fonts.Inter/Assets/Inter-Regular.ttf"), null))
        { using var buffer = new MemoryStream(); await fontStream.CopyToAsync(buffer); bytes = buffer.ToArray(); }
        var pack = Pack(locale) with { Fonts = [new() { FamilyName = face!.FamilyName, Scripts = ["Latn"], Data = bytes,
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), LicenseSpdx = "OFL-1.1", LicenseText = "Fixture retains the supplied Inter OFL licence; see packaged notices." }] };
        using var input = Input(pack); await locale.ImportPackAsync(input); await locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"));
        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(locale.CurrentFontFamily), out var imported));
        Assert.Equal(face!.FamilyName, imported!.FamilyName);
        Assert.True(imported.CharacterToGlyphMap.TryGetGlyph('A', out _)); locale.RemovePack();
        Assert.Equal(FontFamily.Default, locale.CurrentFontFamily); Assert.True(imported.CharacterToGlyphMap.TryGetGlyph('A', out _));
        Assert.Contains("unverified", locale.PackDisclosure);
    }
    [AvaloniaTheory]
    [InlineData("malformed")]
    [InlineData("family-mismatch")]
    public async Task FailedFontParsingKeepsPreviousPackAndUsableGlyphs(string fault)
    {
        var locale = Service(); using (var valid = Input(Pack(locale))) await locale.ImportPackAsync(valid);
        await locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"));
        var path = Path.Combine(_directory, "language.json.aqpack.json");
        var previous = await File.ReadAllBytesAsync(path);
        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface("fonts:Inter#Inter"), out var original));
        byte[] bytes;
        using (var stream = AssetLoader.Open(new Uri("avares://Avalonia.Fonts.Inter/Assets/Inter-Regular.ttf"), null))
        { using var buffer = new MemoryStream(); await stream.CopyToAsync(buffer); bytes = buffer.ToArray(); }
        if (fault == "malformed") Array.Clear(bytes, 4, bytes.Length - 4); // Valid font signature, invalid table data.
        var invalid = Pack(locale) with { Fonts = [new() {
            FamilyName = fault == "family-mismatch" ? original!.FamilyName + " mismatch" : original!.FamilyName,
            Scripts = ["Latn"], Data = bytes, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
            LicenseSpdx = "OFL-1.1", LicenseText = "Fixture retains the supplied Inter OFL licence; see packaged notices."
        }] };
        using var input = Input(invalid);
        await Assert.ThrowsAsync<InvalidDataException>(() => locale.ImportPackAsync(input));
        Assert.Equal(previous, await File.ReadAllBytesAsync(path));
        Assert.Equal("Accueil", locale["home"]);
        Assert.Equal(FontFamily.Default, locale.CurrentFontFamily);
        Assert.True(original!.CharacterToGlyphMap.TryGetGlyph('A', out _));
    }
    [Fact] public async Task Every_genuine_original_pair_accepts_a_bare_plural_base_and_keeps_original_fallback_grammar()
    {
        string[] keys = ["count.collisions", "count.contentItems", "count.entries", "count.localProjects", "count.localeMessages", "count.projects"];
        var locale = Service();
        var originals = keys.ToDictionary(key => key, key => (One: locale.Count(key, 1), Two: locale.Count(key, 2)));
        var complete = Pack(locale) with { Plurals = keys.ToDictionary(key => key,
            key => new LocalePluralMessage { Forms = new() { ["other"] = key + ": {count}" } }) };
        using (var input = Input(complete)) await locale.ImportPackAsync(input, TestContext.Current.CancellationToken);
        await locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken);
        foreach (var key in keys) Assert.Equal(key + ": 1", locale.Count(key, 1));
        var partial = Pack(locale) with { Plurals = new() { [keys[0]] = complete.Plurals[keys[0]] } };
        using (var input = Input(partial)) await locale.ImportPackAsync(input, TestContext.Current.CancellationToken);
        var restarted = Service(); await restarted.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(keys[0] + ": 2", restarted.Count(keys[0], 2));
        foreach (var key in keys.Skip(1))
        {
            Assert.Equal(originals[key].One, restarted.Count(key, 1));
            Assert.Equal(originals[key].Two, restarted.Count(key, 2));
        }
    }

    [Theory]
    [InlineData("simple-as-plural")]
    [InlineData("plural-as-simple")]
    public async Task Namespace_mismatch_preserves_accepted_pack_bytes_and_active_messages(string fault)
    {
        var locale = Service(); var pack = Pack(locale);
        using (var input = Input(pack)) await locale.ImportPackAsync(input, TestContext.Current.CancellationToken);
        await locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken);
        var path = Path.Combine(_directory, "language.json.aqpack.json"); var previous = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        var invalid = fault == "simple-as-plural"
            ? pack with { Plurals = new() { ["home"] = new() { Forms = new() { ["other"] = "Wrong namespace" } } } }
            : pack with { Messages = new() { ["count.projects"] = "Wrong namespace" } };
        using var rejected = Input(invalid);
        await Assert.ThrowsAsync<InvalidDataException>(() => locale.ImportPackAsync(rejected, TestContext.Current.CancellationToken));
        Assert.Equal(previous, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken)); Assert.Equal("Accueil", locale["home"]);
        Assert.Equal("1 local project.", locale.Count("count.localProjects", 1));
    }

    [AvaloniaFact] public async Task Formatting_bindings_follow_saved_preferences_and_explicit_unknown_format_fallback()
    {
        var resources = Avalonia.Application.Current!.Resources; var previousResources = resources.ToArray();
        Window? window = null;
        try
        {
            var locale = Service();
            var pack = Pack(locale) with { Messages = new()
                { ["home"] = "Accueil", ["ui.invariant.number.formatting.fallback.this.regional.format.is.unavailable.on.the.device"] = "Fixture regional fallback" } };
            using (var input = Input(pack)) await locale.ImportPackAsync(input);
            var quality = new TextBlock { DataContext = locale };
            quality.Bind(TextBlock.TextProperty, new Binding(nameof(AppLocaleService.FormattingQuality)));
            var culture = new ContentControl { DataContext = locale };
            culture.Bind(ContentControl.ContentProperty, new Binding(nameof(AppLocaleService.FormattingCulture)));
            window = new Window { Content = new StackPanel { Children = { quality, culture } } }; window.Show();
            var originalCulture = locale.FormattingCulture;
            Assert.Same(originalCulture, culture.Content); Assert.NotEqual("Fixture regional fallback", quality.Text);
            var preferences = new Aquavelle.UI.Localization.LocalePreferences(UiLanguage: "fr", ContentLanguage: "ta-IN",
                FormattingCulture: "x-format-unknown", CountryCode: "CA", Currency: "CAD", TimeZone: "UTC", UnitSystem: "imperial");
            await locale.SaveAsync(preferences);
            Assert.Equal("Fixture regional fallback", quality.Text);
            Assert.NotSame(originalCulture, locale.FormattingCulture); Assert.Same(locale.FormattingCulture, culture.Content);
            Assert.Equal(System.Globalization.CultureInfo.InvariantCulture, locale.FormattingCulture);
            Assert.Equal(preferences, locale.Preferences);
            var saved = await File.ReadAllBytesAsync(Path.Combine(_directory, "language.json"));
            using (var json = JsonDocument.Parse(saved))
            {
                Assert.Equal(1, json.RootElement.GetProperty("version").GetInt32());
                Assert.Equal("x-format-unknown", json.RootElement.GetProperty("formattingCulture").GetString());
                Assert.Equal("ta-IN", json.RootElement.GetProperty("contentLanguage").GetString());
                Assert.Equal("CA", json.RootElement.GetProperty("countryCode").GetString());
                Assert.Equal("CAD", json.RootElement.GetProperty("currency").GetString());
                Assert.Equal("imperial", json.RootElement.GetProperty("unitSystem").GetString());
            }
            var restarted = Service(); await restarted.InitializeAsync(); Assert.Equal(preferences, restarted.Preferences);
        }
        finally
        {
            window?.Close(); resources.Clear();
            foreach (var pair in previousResources) resources[pair.Key] = pair.Value;
        }
    }
    [AvaloniaTheory]
    [InlineData("ar")]
    [InlineData("wo-Gara")]
    public async Task KnownOriginalDirectionSurvivesMissingMismatchedAndFontOnlyResourcesAndRealRemoval(string language)
    {
        var resources = Avalonia.Application.Current!.Resources; var previous = resources.ToArray();
        var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup();
        Exception? observed = null; Task? save = null, mismatchImport = null, fontImport = null;
        LocalePackFontRegistration? registration = null;
        try
        {
            var ct = TestContext.Current.CancellationToken; var locale = Service();
            var request = new LocalePreferences(UiLanguage: language, ContentLanguage: "ta-IN", FormattingCulture: "de-DE");
            var notices = 0;
            locale.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is not (nameof(AppLocaleService.Preferences) or nameof(AppLocaleService.FlowDirection))) return;
                Assert.Equal(request, locale.Preferences); Assert.Equal("Home", locale["home"]);
                Assert.Equal(FlowDirection.LeftToRight, locale.FlowDirection); notices++;
            };
            save = locale.SaveAsync(request, ct); await save;
            var saved = locale.LastSave!; Assert.Same(save, saved.ServiceTask); Assert.True(saved.FileCommitted);
            Assert.True(saved.WriteTask!.IsCompletedSuccessfully); Assert.True(saved.ApplicationCompleted);
            Assert.Equal("de-DE", locale.FormattingCulture.Name); Assert.Equal("ta-IN", locale.Preferences.ContentLanguage);
            using (var input = Input(Pack(locale)))
            {
                mismatchImport = locale.ImportPackAsync(input, ct); await mismatchImport;
                Assert.Same(mismatchImport, locale.LastPackImport!.ServiceTask); Assert.True(input.CanRead);
            }
            Assert.Equal("Home", locale["home"]); Assert.Equal(FlowDirection.LeftToRight, locale.FlowDirection);
            var adds = 0; var removes = 0; var marks = 0;
            // This existing product test port receives managed fixture objects only; no font parser/native manager.
            var collection = new SyntheticFontCollection(() => { });
            locale.PackFontRegistration = (_, _) => registration = new(new object(), collection, "fonts:DirectionFixture", false,
                () => adds++, () => removes++, () => marks++);
            var fontOnly = WithSyntheticFont(Pack(locale)) with
            {
                Manifest = Pack(locale).Manifest with { LanguageTag = language }, Messages = new(), Plurals = new()
            };
            using (var input = Input(fontOnly))
            {
                fontImport = locale.ImportPackAsync(input, ct); await fontImport;
                Assert.Same(fontImport, locale.LastPackImport!.ServiceTask); Assert.Same(registration, locale.LastPackImport.FontRegistration);
                Assert.True(input.CanRead); Assert.True(locale.LastPackImport.FileCommitted); Assert.True(locale.LastPackImport.ApplicationCompleted);
            }
            Assert.Equal(1, adds); Assert.Equal(1, marks); Assert.Equal(0, removes); Assert.False(registration!.DisposeEntered);
            Assert.Equal("Home", locale["home"]); Assert.Equal(FlowDirection.LeftToRight, locale.FlowDirection);
            var preferencePath = Path.Combine(_directory, "language.json"); var acceptedPreferences = await File.ReadAllBytesAsync(preferencePath, ct);
            var packPath = preferencePath + ".aqpack.json"; Assert.True(File.Exists(packPath));
            locale.RemovePack(); // Real public filesystem/body path, after the exact original import Task settled.
            Assert.False(File.Exists(packPath)); Assert.Equal("Home", locale["home"]);
            Assert.Equal(FlowDirection.LeftToRight, locale.FlowDirection); Assert.Equal(request, locale.Preferences);
            Assert.Same(saved, locale.LastSave); Assert.Same(save, saved.ServiceTask);
            Assert.Equal(acceptedPreferences, await File.ReadAllBytesAsync(preferencePath, ct));
            Assert.Equal(0, removes); Assert.False(registration.DisposeEntered); Assert.True(notices >= 8);
        }
        catch (Exception error) { observed = error; failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        finally
        {
            await JoinCachedTask(save, failures, observed); await JoinCachedTask(mismatchImport, failures, observed);
            await JoinCachedTask(fontImport, failures, observed);
            // Retire only this fixture's managed font-cache owner after all actual operations; not a borrowed FontManager.
            if (registration is { AddReturned: true, DisposeEntered: false }) failures.Attempt(registration.DisposeCollection);
            failures.Attempt(() => { resources.Clear(); foreach (var pair in previous) resources[pair.Key] = pair.Value; });
        }
        failures.ThrowIfFailed();
    }

    [Theory]
    [InlineData("wo-Gara", Innvt.Framework.Core.Localization.LocaleTextDirection.RightToLeft)]
    [InlineData("ar-abc-Gara", Innvt.Framework.Core.Localization.LocaleTextDirection.RightToLeft)]
    [InlineData("ar-Latn", Innvt.Framework.Core.Localization.LocaleTextDirection.LeftToRight)]
    [InlineData("ar-Zzzz", Innvt.Framework.Core.Localization.LocaleTextDirection.Unspecified)]
    public async Task NonemptyActualResourceUsesExplicitScriptBeforeProviderAndPublishesOneDirectionSnapshot(
        string language, Innvt.Framework.Core.Localization.LocaleTextDirection expected)
    {
        var locale = Service(); var ct = TestContext.Current.CancellationToken;
        var pack = Pack(locale) with { Manifest = Pack(locale).Manifest with { LanguageTag = language } };
        using var source = Input(pack); await locale.ImportPackAsync(source, ct);
        Assert.Equal(FlowDirection.LeftToRight, locale.FlowDirection); // Still the actual original before language activation.
        var request = new LocalePreferences(UiLanguage: language, ContentLanguage: "ta-IN", FormattingCulture: "de-DE");
        var notices = 0;
        System.ComponentModel.PropertyChangedEventHandler listener = (_, args) =>
        {
            if (args.PropertyName is not (nameof(AppLocaleService.Preferences) or nameof(AppLocaleService.ResourceDirection) or nameof(AppLocaleService.FlowDirection))) return;
            Assert.Equal(request, locale.Preferences); Assert.Equal("Accueil", locale["home"]);
            Assert.Equal(expected, locale.ResourceDirection);
            Assert.Equal(expected != Innvt.Framework.Core.Localization.LocaleTextDirection.Unspecified, locale.IsResourceDirectionKnown); notices++;
        };
        locale.PropertyChanged += listener;
        await locale.SaveAsync(request, ct);
        Assert.True(notices >= 3); Assert.Equal("ta-IN", locale.Preferences.ContentLanguage); Assert.Equal("de-DE", locale.FormattingCulture.Name);
        Assert.Equal(expected, locale.LastPackImport!.Catalogue!.Metadata.Direction);
        Assert.Equal(Innvt.Framework.Core.Localization.LocaleTextDirection.LeftToRight, locale.ResolveCommon("back").Value.Direction);
        Assert.Equal(expected == Innvt.Framework.Core.Localization.LocaleTextDirection.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, locale.FlowDirection);
        var restarted = Service(); await restarted.InitializeAsync(ct); Assert.Equal(expected, restarted.ResourceDirection);
        locale.PropertyChanged -= listener;
        locale.RemovePack(); Assert.Equal("Home", locale["home"]);
        Assert.Equal(Innvt.Framework.Core.Localization.LocaleTextDirection.LeftToRight, locale.ResourceDirection);
        Assert.True(locale.IsResourceDirectionKnown); Assert.Equal(request, locale.Preferences);
    }

    [Theory]
    [InlineData("en-u-nu-arab")]
    [InlineData("en-x-arab")]
    public async Task ExtensionAndPrivateUseWordsDoNotBecomeAnExplicitScriptPolicy(string language)
    {
        var locale = Service(); var pack = Pack(locale) with { Manifest = Pack(locale).Manifest with { LanguageTag = language } };
        using var source = Input(pack); await locale.ImportPackAsync(source, TestContext.Current.CancellationToken);
        await locale.SaveAsync(new LocalePreferences(UiLanguage: language), TestContext.Current.CancellationToken);
        Assert.Equal("Accueil", locale["home"]); Assert.NotEqual(Innvt.Framework.Core.Localization.LocaleTextDirection.RightToLeft, locale.ResourceDirection);
    }

    [Fact]
    public async Task CachedPreviousReferencePackBytesRemainOnDiskAfterNewOriginalRevisionRefusesThem()
    {
        var locale = Service(); var pack = Pack(locale) with { Manifest = Pack(locale).Manifest with { ReferenceCatalogSha256 = "785fdf06c82d3e27bb5a1fa4541ba61b53a8b8fec31a98098b1b04067f42205d" } };
        Directory.CreateDirectory(_directory); var path = Path.Combine(_directory, "language.json.aqpack.json");
        var previousBytes = JsonSerializer.SerializeToUtf8Bytes(pack, PlatformJsonContext.Default.LocalePack);
        await File.WriteAllBytesAsync(path, previousBytes, TestContext.Current.CancellationToken);
        await locale.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(previousBytes, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal("Home", locale["home"]); Assert.Equal(FlowDirection.LeftToRight, locale.FlowDirection); Assert.Null(locale.LastPackImport);
        Assert.NotNull(locale.LastInitialization!.PackFailure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PortableWriteOrCancellationFirstPrecedesOneFailedTemporaryDelete(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        var first = cancel ? (Exception)new OperationCanceledException(cancellation.Token) : new IOException("original write");
        var cleanup = new IOException("original temporary delete");
        var files = new MemoryPackFiles { WriteFailure = first, DeleteFailure = cleanup };
        var locale = PortableService(files); var previous = new byte[] { 3, 1, 4 }; files.Saved = previous;
        if (cancel) files.OnWrite = cancellation.Cancel;
        using var source = Input(Pack(locale));
        var actual = locale.ImportPackAsync(source, cancellation.Token);
        var failure = await Assert.ThrowsAsync<LocalePackImportCleanupFailure>(() => actual);
        var receipt = Assert.IsType<LocalePackImportReceipt>(locale.LastPackImport);
        Assert.Same(actual, receipt.ServiceTask); Assert.Same(files.LastWriteTask, receipt.WriteTask);
        Assert.Same(first, receipt.FirstFailure); Assert.Same(first, receipt.BodyFailure);
        Assert.Collection(failure.InnerExceptions, error => Assert.Same(first, error), error => Assert.Same(cleanup, error));
        Assert.Same(receipt, failure.Receipt); Assert.Same(files, receipt.Files);
        Assert.Equal(1, files.DeleteCalls); Assert.True(receipt.DeleteAttempted); Assert.Equal(0, files.MoveCalls);
        Assert.Same(previous, files.Saved); Assert.False(receipt.FileCommitted); Assert.True(source.CanRead);
        using var retry = Input(Pack(locale));
        Assert.Same(failure, await Assert.ThrowsAsync<LocalePackImportCleanupFailure>(() => locale.ImportPackAsync(retry, TestContext.Current.CancellationToken)));
        Assert.Equal(1, files.WriteCalls); Assert.Equal(1, files.DeleteCalls);
    }

    [Fact]
    public async Task PortableSuccessfulCleanupRethrowsExactWriteErrorWithoutReplacingItsStack()
    {
        var first = new IOException("original write"); var files = new MemoryPackFiles { WriteFailure = first };
        var locale = PortableService(files); using var source = Input(Pack(locale));
        Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => locale.ImportPackAsync(source, TestContext.Current.CancellationToken)));
        Assert.Same(first, locale.LastPackImport!.FirstFailure); Assert.Null(locale.PackCleanupFailure);
        Assert.Contains("ImportPackCoreAsync", first.StackTrace); Assert.Equal(1, files.DeleteCalls); Assert.Empty(files.Temporary);
    }

    [Fact]
    public async Task PortableCleanupOnlyFailureKeepsKnownMoveAndHoldsImportRemovalAndDiscard()
    {
        var cleanup = new IOException("delete after returned Move"); var files = new MemoryPackFiles { DeleteFailure = cleanup };
        var locale = PortableService(files); using var source = Input(Pack(locale));
        var failure = await Assert.ThrowsAsync<LocalePackImportCleanupFailure>(() => locale.ImportPackAsync(source, TestContext.Current.CancellationToken));
        var receipt = locale.LastPackImport!; Assert.Same(cleanup, Assert.Single(failure.InnerExceptions));
        Assert.True(receipt.FileCommitted); Assert.False(receipt.ApplicationCompleted); Assert.Same(receipt, locale.PendingPackApplication);
        Assert.Same(cleanup, receipt.FirstFailure); Assert.Equal(1, files.MoveCalls); Assert.Equal(1, files.DeleteCalls);
        Assert.Equal(receipt.RawBytes, files.Saved); Assert.Same(failure, Assert.Throws<LocalePackImportCleanupFailure>(locale.RemovePack));
        var editor = new LanguageViewModel(locale, new MemoryAttachmentFiles(null)); editor.Currency = "EUR";
        editor.DiscardCommand.Execute(null); Assert.Equal("EUR", editor.Currency); Assert.True(editor.IsDirty);
        Assert.Contains("file was saved", editor.Message); Assert.Equal(1, files.WriteCalls); Assert.Equal(1, files.MoveCalls);
    }

    [Fact]
    public async Task PortableThrowingMoveRemainsUnknownEvenIfTheSyntheticDestinationChanged()
    {
        var first = new IOException("Move did not return"); var files = new MemoryPackFiles { MoveFailure = first };
        var locale = PortableService(files); using var source = Input(Pack(locale));
        Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => locale.ImportPackAsync(source, TestContext.Current.CancellationToken)));
        var receipt = locale.LastPackImport!; Assert.True(receipt.MoveAttempted); Assert.False(receipt.FileCommitted);
        Assert.NotNull(files.Saved); Assert.Same(receipt, locale.UnknownPackCommit); Assert.Same(first, receipt.FirstFailure);
        Assert.Contains("unknown", locale.PackImportFailureMessage(receipt)); Assert.Equal(1, files.DeleteCalls);
        using var retry = Input(Pack(locale));
        Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => locale.ImportPackAsync(retry, TestContext.Current.CancellationToken)));
        Assert.Equal(1, files.WriteCalls); Assert.Equal(1, files.MoveCalls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task PortableFailedFontAddAlwaysAttemptsRemoveThenDisposeAndRetainsExactErrors(bool removeFails, bool disposeFails)
    {
        var first = new InvalidDataException("original Add"); var remove = new IOException("original Remove"); var dispose = new IOException("original Dispose");
        var order = new List<string>(); var collection = new SyntheticFontCollection(() =>
            { order.Add("dispose"); if (disposeFails) throw dispose; });
        var manager = new object(); var files = new MemoryPackFiles(); var locale = PortableService(files);
        LocalePackFontRegistration? registration = null;
        locale.PackFontRegistration = (_, _) => registration = new(manager, collection, "fonts:PortablePack", false,
            () => { order.Add("add"); throw first; }, () => { order.Add("remove"); if (removeFails) throw remove; },
            () => throw new InvalidOperationException("Failed Add cannot be recorded as registered."));
        using var source = Input(WithSyntheticFont(Pack(locale)));
        var actual = locale.ImportPackAsync(source, TestContext.Current.CancellationToken);
        if (removeFails || disposeFails)
        {
            var failure = await Assert.ThrowsAsync<LocalePackFontCleanupFailure>(() => actual);
            Assert.Same(registration, failure.Registration); Assert.Same(manager, failure.Registration.OriginalManager);
            Assert.Same(collection, failure.Registration.Collection); Assert.Same(first, failure.OriginalFailure);
            List<Exception> expected = [first]; if (removeFails) expected.Add(remove); if (disposeFails) expected.Add(dispose);
            Assert.Equal(expected, failure.InnerExceptions);
            Assert.Same(failure, locale.PackCleanupFailure); Assert.True(locale.HasUnresolvedPackImport);
            Assert.Same(failure, Assert.Throws<LocalePackFontCleanupFailure>(locale.RemovePack));
        }
        else
        {
            Assert.Same(first, await Assert.ThrowsAsync<InvalidDataException>(() => actual));
            Assert.Null(locale.PackCleanupFailure);
        }
        Assert.Equal(new[] { "add", "remove", "dispose" }, order); Assert.Equal(1, collection.DisposeCalls);
        Assert.True(registration!.AddEntered); Assert.False(registration.AddReturned);
        Assert.True(registration.RemoveEntered); Assert.Equal(!removeFails, registration.RemoveReturned);
        Assert.True(registration.DisposeEntered); Assert.Equal(!disposeFails, registration.DisposeReturned);
        Assert.Same(registration, locale.LastPackImport!.FontRegistration); Assert.False(locale.LastPackImport.FontAddReturned);
        Assert.Same(first, locale.LastPackImport.FirstFailure); Assert.Equal(0, files.WriteCalls); Assert.False(locale.LastPackImport.FileCommitted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PortableFailedFontConstructorKeepsNoReturnedCollectionAndOnceDisposeCustody(bool disposeFails)
    {
        var first = new InvalidDataException("original construction"); var cleanup = new IOException("construction Dispose");
        var collection = new SyntheticFontCollection(() => { if (disposeFails) throw cleanup; });
        var files = new MemoryPackFiles(); var locale = PortableService(files);
        locale.PackFontRegistration = (_, _) =>
        {
            // Exercise the exact production constructor-catch policy with an already-failed synthetic owner.
            // No FontManager, font parsing, collection return or Task is manufactured here.
            try { throw first; }
            catch (Exception error) { LocalFontCollection.DisposeFailedConstruction(collection, error); throw; }
        };
        using var source = Input(WithSyntheticFont(Pack(locale))); var actual = locale.ImportPackAsync(source, TestContext.Current.CancellationToken);
        if (disposeFails)
        {
            var failure = await Assert.ThrowsAsync<LocalePackFontConstructionFailure>(() => actual);
            Assert.Same(collection, failure.FailedOriginalCollection); Assert.Same(first, failure.OriginalFailure);
            Assert.Collection(failure.InnerExceptions, error => Assert.Same(first, error), error => Assert.Same(cleanup, error));
            Assert.Same(failure, locale.PackCleanupFailure); Assert.Contains("Font preparation", locale.PackImportFailureMessage());
        }
        else { Assert.Same(first, await Assert.ThrowsAsync<InvalidDataException>(() => actual)); Assert.Null(locale.PackCleanupFailure); }
        Assert.Equal(1, collection.DisposeCalls); Assert.Null(locale.LastPackImport!.FontRegistration); Assert.Null(locale.LastPackImport.WriteTask);
        Assert.Same(actual, locale.LastPackImport.ServiceTask); Assert.Same(first, locale.LastPackImport.FirstFailure); Assert.Equal(0, files.WriteCalls);
    }

    [Theory]
    [InlineData("generic")]
    [InlineData("argument")]
    [InlineData("cancel")]
    public async Task PortableKnownPackCommitKeepsApplyFirstAndExplicitlyReconcilesWithoutImportReplay(string kind)
    {
        using var cancellation = new CancellationTokenSource();
        Exception first = kind switch { "argument" => new ArgumentException("Apply observer"),
            "cancel" => new OperationCanceledException(cancellation.Token), _ => new IOException("Apply observer") };
        var files = new MemoryPackFiles(); var locale = PortableService(files);
        var preferenceTask = locale.SaveAsync(new LocalePreferences(UiLanguage: "ar"), cancellation.Token); await preferenceTask;
        var savedPreferences = locale.LastSave; var fail = true;
        locale.Changed += (_, _) =>
        {
            Assert.Equal("Home", locale["home"]); Assert.Equal(FlowDirection.LeftToRight, locale.FlowDirection);
            if (fail) { if (kind == "cancel") cancellation.Cancel(); throw first; }
        };
        using var source = Input(Pack(locale)); var actual = locale.ImportPackAsync(source, cancellation.Token);
        var caught = await Assert.ThrowsAnyAsync<Exception>(() => actual); Assert.Same(first, caught);
        var receipt = locale.LastPackImport!; Assert.Same(actual, receipt.ServiceTask); Assert.Same(files.LastWriteTask, receipt.WriteTask);
        Assert.True(receipt.FileCommitted); Assert.False(receipt.ApplicationCompleted); Assert.Same(first, receipt.ApplyFailure);
        Assert.Same(first, receipt.FirstFailure); Assert.Same(receipt, locale.PendingPackApplication); Assert.Null(receipt.BodyFailure);
        Assert.Equal(receipt.RawBytes, files.Saved); Assert.Equal(1, files.DeleteCalls); Assert.True(source.CanRead);
        fail = false; locale.ReconcileSavedPack();
        Assert.Null(locale.PendingPackApplication); Assert.False(receipt.ApplicationCompleted); Assert.True(receipt.ApplicationReconciled);
        Assert.Same(first, receipt.FirstFailure); Assert.Equal(1, files.WriteCalls); Assert.Equal(1, files.MoveCalls); Assert.Equal(1, files.DeleteCalls);
        Assert.Equal("ar", locale.Preferences.UiLanguage); Assert.Equal(FlowDirection.LeftToRight, locale.FlowDirection);
        Assert.Same(savedPreferences, locale.LastSave); Assert.Same(preferenceTask, savedPreferences!.ServiceTask);
    }

    [Theory]
    [InlineData("argument")]
    [InlineData("cancel")]
    public async Task PortableActualImportCommandReportsKnownCommitKeepsLaterRawAndOwnOriginalTasks(string kind)
    {
        using var cancellation = new CancellationTokenSource();
        Exception first = kind == "argument" ? new ArgumentException("Apply after known commit") : new OperationCanceledException(cancellation.Token);
        var files = new MemoryPackFiles(); var locale = PortableService(files); var source = Input(Pack(locale));
        var selected = new ChosenAttachment("selected.aqpack.json", "application/json", source);
        var picker = new MemoryAttachmentFiles(selected); var editor = new LanguageViewModel(locale, picker);
        var fail = true;
        locale.Changed += (_, _) => { editor.Currency = "EUR"; if (fail) { if (kind == "cancel") editor.ImportPackCommand.Cancel(); throw first; } };
        var actual = editor.ImportPackCommand.ExecuteAsync(null); await actual;
        var operation = Assert.IsType<LanguageViewModel.LocalePackImportOperation>(editor.LastPackImportOperation);
        var receipt = Assert.IsType<LocalePackImportReceipt>(operation.Receipt);
        Assert.Same(actual, operation.CommandTask); Assert.Same(actual, receipt.CommandTask); Assert.Same(picker.LastTask, operation.PickerTask);
        Assert.Same(selected, operation.SelectedFile); Assert.Same(locale, operation.OriginalService);
        Assert.NotNull(receipt.ServiceTask); Assert.True(receipt.ServiceTask!.IsFaulted || receipt.ServiceTask.IsCanceled);
        Assert.Same(files.LastWriteTask, receipt.WriteTask);
        Assert.Same(first, operation.FirstFailure); Assert.Same(first, editor.OperationFailure); Assert.Same(first, receipt.FirstFailure);
        Assert.Equal("EUR", editor.Currency); Assert.True(editor.IsDirty); Assert.False(editor.IsSaving);
        Assert.Contains("file was saved", editor.Message); Assert.DoesNotContain("cancelled", editor.Message);
        Assert.True(operation.SelectedCloseAttempted); Assert.Null(operation.SelectedCleanupFailure);
        Assert.False(source.CanRead); Assert.Equal(1, files.MoveCalls);
        fail = false;
        locale.Changed += (_, _) => editor.Currency = "USD"; // Explicit reconciliation preserves a borrowed newer edit.
        editor.DiscardCommand.Execute(null);
        Assert.Equal("USD", editor.Currency); Assert.True(editor.IsDirty); Assert.Null(locale.PendingPackApplication);
        Assert.Equal(1, picker.Calls); Assert.Equal(1, files.WriteCalls); Assert.Equal(1, files.MoveCalls);
    }

    [Fact]
    public async Task PortableActualImportOpeningPublicationFaultKeepsTaskFirstAndDoesNotChooseAFile()
    {
        var files = new MemoryPackFiles(); var locale = PortableService(files); var picker = new MemoryAttachmentFiles(null);
        var editor = new LanguageViewModel(locale, picker); var first = new IOException("opening publication");
        editor.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(LanguageViewModel.IsSaving) && editor.IsSaving) throw first; };
        var actual = editor.ImportPackCommand.ExecuteAsync(null);
        Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => actual));
        Assert.Same(actual, editor.LastPackImportOperation!.CommandTask); Assert.Same(first, editor.LastPackImportOperation.FirstFailure);
        Assert.Same(first, editor.OperationFailure); Assert.Null(editor.LastPackImportOperation.PickerTask);
        Assert.Equal(0, picker.Calls); Assert.Equal(0, files.WriteCalls); Assert.False(editor.IsSaving);
    }

    [Fact]
    public async Task PortableActualCommandKeepsServiceFirstBeforeSelectedCloseAndDiagnosticErrors()
    {
        var first = new IOException("original write"); var selectedClose = new IOException("selected close"); var diagnostic = new IOException("diagnostic callback");
        var files = new MemoryPackFiles { WriteFailure = first }; var locale = PortableService(files);
        var stream = new FailedCloseStream(Input(Pack(locale)).ToArray(), selectedClose);
        var selected = new ChosenAttachment("selected.aqpack.json", "application/json", stream);
        var editor = new LanguageViewModel(locale, new MemoryAttachmentFiles(selected)) { OperationDiagnostic = _ => throw diagnostic };
        var actual = editor.ImportPackCommand.ExecuteAsync(null);
        var failure = await Assert.ThrowsAsync<AggregateException>(() => actual);
        Assert.Collection(failure.InnerExceptions, error => Assert.Same(first, error), error => Assert.Same(selectedClose, error), error => Assert.Same(diagnostic, error));
        var operation = editor.LastPackImportOperation!; Assert.Same(actual, operation.CommandTask); Assert.Same(first, operation.FirstFailure);
        Assert.Same(first, operation.Receipt!.FirstFailure); Assert.Same(selectedClose, operation.SelectedCleanupFailure);
        Assert.Equal(1, stream.CloseCalls); Assert.Equal(1, files.DeleteCalls); Assert.True(editor.IsDirty); Assert.False(editor.IsSaving);
        editor.DiscardCommand.Execute(null); Assert.Equal(1, stream.CloseCalls); Assert.Equal(1, files.WriteCalls);
    }

    [Fact]
    public async Task PortableCancellationBeforeMoveDeletesOnceAndKeepsPreviousPack()
    {
        using var cancellation = new CancellationTokenSource(); var previous = new byte[] { 2, 7, 1 };
        var files = new MemoryPackFiles { Saved = previous, OnWrite = cancellation.Cancel }; var locale = PortableService(files);
        using var source = Input(Pack(locale));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => locale.ImportPackAsync(source, cancellation.Token));
        Assert.Same(previous, files.Saved); Assert.Equal(1, files.DeleteCalls); Assert.Equal(0, files.MoveCalls);
        Assert.False(locale.LastPackImport!.FileCommitted); Assert.Null(locale.PackCleanupFailure); Assert.Null(locale.PendingPackApplication);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PortableSynchronousWriteFailureRecordsNoReturnedTaskAndOrdersCleanup(bool cleanupFails)
    {
        var first = new IOException("synchronous original Write"); var cleanup = new IOException("temporary Delete");
        var files = new MemoryPackFiles { SynchronousWriteFailure = first, DeleteFailure = cleanupFails ? cleanup : null };
        var locale = PortableService(files); using var source = Input(Pack(locale)); var actual = locale.ImportPackAsync(source, TestContext.Current.CancellationToken);
        if (cleanupFails)
        {
            var failure = await Assert.ThrowsAsync<LocalePackImportCleanupFailure>(() => actual);
            Assert.Collection(failure.InnerExceptions, error => Assert.Same(first, error), error => Assert.Same(cleanup, error));
        }
        else Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => actual));
        var receipt = locale.LastPackImport!; Assert.Same(actual, receipt.ServiceTask); Assert.True(receipt.WriteEntered);
        Assert.False(receipt.WriteTaskReturned); Assert.Null(receipt.WriteTask); Assert.Null(files.LastWriteTask);
        Assert.Same(first, receipt.FirstFailure); Assert.Equal(1, files.DeleteCalls); Assert.Equal(!cleanupFails, receipt.DeleteReturned);
        Assert.Equal(0, files.MoveCalls); Assert.False(receipt.FileCommitted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PortablePendingOriginalWriteKeepsLaterRawAndActualCommandStopJoin(bool stop)
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previous = new byte[] { 1, 8, 2 }; var files = new MemoryPackFiles { PendingWrite = pending, Saved = previous };
        var locale = PortableService(files); var selected = new ChosenAttachment("selected.aqpack.json", "application/json", Input(Pack(locale)));
        var editor = new LanguageViewModel(locale, new MemoryAttachmentFiles(selected));
        var actual = editor.ImportPackCommand.ExecuteAsync(null);
        // Await an actual retained original pending Task, with a finite fixture timeout rather than scheduling assumptions.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (editor.LastPackImportOperation?.Receipt?.WriteTask is null)
        { timeout.Token.ThrowIfCancellationRequested(); await Task.Delay(1, timeout.Token); }
        var operation = editor.LastPackImportOperation!; var receipt = operation.Receipt!;
        Assert.Same(actual, operation.CommandTask); Assert.Same(actual, receipt.CommandTask); Assert.Same(pending.Task, receipt.WriteTask);
        Assert.False(actual.IsCompleted); Assert.Equal(0, files.MoveCalls); Assert.Equal(0, files.DeleteCalls);
        editor.Currency = "EUR"; Task? settled = null;
        if (stop) { settled = editor.BeginStop(new Innvt.Framework.Avalonia.Presentation.PresentationCleanup()); Assert.False(settled.IsCompleted); }
        pending.SetResult(); await actual; if (settled is not null) await settled;
        Assert.Equal("EUR", editor.Currency); Assert.True(editor.IsDirty); Assert.Equal(1, files.DeleteCalls);
        Assert.True(operation.SelectedCloseAttempted); Assert.Same(pending.Task, receipt.WriteTask);
        if (stop)
        {
            Assert.Same(previous, files.Saved); Assert.Equal(0, files.MoveCalls); Assert.False(receipt.FileCommitted);
            Assert.IsAssignableFrom<OperationCanceledException>(receipt.FirstFailure);
            await editor.ImportPackCommand.ExecuteAsync(null); Assert.Equal(1, files.WriteCalls);
        }
        else { Assert.True(receipt.FileCommitted); Assert.True(receipt.ApplicationCompleted); Assert.Equal(1, files.MoveCalls); Assert.False(editor.IsSaving); }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CachedPackReadCannotRepublishOrClearAfterKnownImportOrRemoval(bool remove, bool readFails)
    {
        var ct = TestContext.Current.CancellationToken; var path = Path.Combine(_directory, "language.json");
        var seed = Service(); var a = Pack(seed); Directory.CreateDirectory(_directory);
        await File.WriteAllBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(new LocalePreferences(UiLanguage: "fr"), LocaleJsonContext.Default.LocalePreferences), ct);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(a, PlatformJsonContext.Default.LocalePack);
        await File.WriteAllBytesAsync(path + ".aqpack.json", bytes, ct);
        var original = readFails ? new IOException("old cached-pack read") : null;
        var stream = new CachedInitialRead(bytes, original); var locale = new AppLocaleService(path,
            requested => requested == path + ".aqpack.json" ? stream : File.OpenRead(requested));
        var actual = locale.InitializeAsync(ct); var operation = locale.LastInitialization!;
        Task? import = null; Exception? first = null;
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            if (remove) locale.RemovePack();
            else { using var input = Input(a with { Messages = new() { ["home"] = "Bonjour B" } }); import = locale.ImportPackAsync(input, ct); await import; }
            var acceptedImport = locale.LastPackImport; var disclosure = locale.PackDisclosure;
            stream.Release(); await actual;
            Assert.Same(actual, operation.ServiceTask); Assert.NotNull(operation.PackReadTask);
            Assert.Same(original, operation.PackFailure); Assert.Null(operation.FirstFailure);
            Assert.True(operation.ApplicationCompleted); Assert.Equal(remove ? "Home" : "Bonjour B", locale["home"]);
            Assert.Equal(disclosure, locale.PackDisclosure); Assert.Null(operation.FontRegistration);
            Assert.Same(acceptedImport, locale.LastPackImport); Assert.Null(locale.LastSave);
            if (!remove) { Assert.True(acceptedImport!.FileCommitted); Assert.True(acceptedImport.ApplicationCompleted); Assert.Same(import, acceptedImport.ServiceTask); }
        }
        catch (Exception error) { first = error; }
        finally
        {
            stream.Release(); var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(first);
            await JoinCachedTask(actual, failures, first: first); await JoinCachedTask(import, failures, first: first); failures.ThrowIfFailed();
        }
        Assert.Equal(1, stream.CloseCalls);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KnownPreferenceCommitDuringPackAwaitNeverBecomesNewInitializationAuthority(bool applyFails)
    {
        var ct = TestContext.Current.CancellationToken; var path = Path.Combine(_directory, "language.json");
        Directory.CreateDirectory(_directory); var seed = Service(); var pack = Pack(seed);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(pack, PlatformJsonContext.Default.LocalePack);
        await File.WriteAllBytesAsync(path + ".aqpack.json", bytes, ct);
        await File.WriteAllBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(new LocalePreferences(UiLanguage: "fr"), LocaleJsonContext.Default.LocalePreferences), ct);
        var stream = new CachedInitialRead(bytes); var locale = new AppLocaleService(path,
            requested => requested == path + ".aqpack.json" ? stream : File.OpenRead(requested));
        var initial = locale.InitializeAsync(ct); var operation = locale.LastInitialization!;
        var original = new IOException("known B Apply"); var changes = 0;
        locale.Changed += (_, _) => { changes++; if (applyFails) throw original; };
        Task? save = null; Exception? observed = null; Exception? first = null;
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            save = locale.SaveAsync(new LocalePreferences(UiLanguage: "de"), ct);
            if (applyFails) observed = await Assert.ThrowsAsync<IOException>(() => save); else await save;
            var receipt = locale.LastSave!; Assert.True(receipt.FileCommitted); Assert.Same(save, receipt.ServiceTask);
            stream.Release(); await initial;
            Assert.Null(operation.PreferenceReadTask); Assert.False(operation.PreferenceBackingCommitted); Assert.False(operation.ApplicationCompleted);
            Assert.Equal("de", locale.Preferences.UiLanguage); Assert.Equal(1, changes);
            Assert.Equal(applyFails, locale.HasUnresolvedSave); Assert.Equal(!applyFails, receipt.ApplicationCompleted);
            Assert.Same(applyFails ? receipt : null, locale.PendingApplication);
            Assert.Same(applyFails ? original : null, receipt.FirstFailure); Assert.Same(receipt, locale.LastSave);
        }
        catch (Exception error) { first = error; }
        finally
        {
            stream.Release(); var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(first);
            await JoinCachedTask(initial, failures, first: first); await JoinCachedTask(save, failures, observed, first); failures.ThrowIfFailed();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedPackMutationDoesNotRetireTheOriginalValidCachedRead(bool import)
    {
        var ct = TestContext.Current.CancellationToken; var path = Path.Combine(_directory, "language.json");
        Directory.CreateDirectory(_directory); var bytes = JsonSerializer.SerializeToUtf8Bytes(Pack(Service()), PlatformJsonContext.Default.LocalePack);
        await File.WriteAllBytesAsync(path + ".aqpack.json", bytes, ct);
        await File.WriteAllBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(new LocalePreferences(UiLanguage: "fr"), LocaleJsonContext.Default.LocalePreferences), ct);
        var stream = new CachedInitialRead(bytes); var locale = new AppLocaleService(path,
            requested => requested == path + ".aqpack.json" ? stream : File.OpenRead(requested));
        var actual = locale.InitializeAsync(ct); Task? failedImport = null; Exception? observed = null; Exception? first = null;
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            if (import)
            {
                var original = new IOException("pre-Move pack write"); locale.PackImportFiles = new MemoryPackFiles { WriteFailure = original };
                using var input = Input(Pack(locale)); failedImport = locale.ImportPackAsync(input, ct);
                observed = await Assert.ThrowsAsync<IOException>(() => failedImport); Assert.Same(original, observed);
                Assert.False(locale.LastPackImport!.FileCommitted); Assert.Same(failedImport, locale.LastPackImport.ServiceTask);
            }
            else
            {
                File.Move(path + ".aqpack.json", path + ".held"); Directory.CreateDirectory(path + ".aqpack.json");
                var failure = Assert.ThrowsAny<Exception>(() => locale.RemovePack());
                Assert.True(failure is IOException or UnauthorizedAccessException);
            }
            stream.Release(); await actual;
            Assert.Equal("Accueil", locale["home"]); Assert.True(locale.LastInitialization!.ApplicationCompleted);
            Assert.Null(locale.PackCleanupFailure); Assert.Null(locale.PendingPackApplication); Assert.Null(locale.UnknownPackCommit);
        }
        catch (Exception error) { first = error; }
        finally
        {
            stream.Release(); var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(first);
            await JoinCachedTask(actual, failures, first: first); await JoinCachedTask(failedImport, failures, observed, first); failures.ThrowIfFailed();
        }
    }

    [AvaloniaTheory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public async Task RetiredCachedFontRegistrationRetainsItsActualReceiverAndCleanup(bool insideAdd, bool cleanupFails, bool addFails)
    {
        var ct = TestContext.Current.CancellationToken; var path = Path.Combine(_directory, "language.json");
        Directory.CreateDirectory(_directory); var bytes = JsonSerializer.SerializeToUtf8Bytes(WithSyntheticFont(Pack(Service())), PlatformJsonContext.Default.LocalePack);
        await File.WriteAllBytesAsync(path + ".aqpack.json", bytes, ct);
        var locale = new AppLocaleService(path); var addError = new IOException("original Add");
        var removeError = new IOException("original Remove"); var disposeError = new IOException("original Dispose");
        var order = new List<string>(); var collection = new SyntheticFontCollection(() => { order.Add("dispose"); if (cleanupFails) throw disposeError; });
        LocalePackFontRegistration? registration = null;
        locale.PackFontRegistration = (_, _) =>
        {
            if (!insideAdd) locale.RemovePack();
            return registration = new(new object(), collection, "fonts:StartupSynthetic", false,
                () => { order.Add("add"); locale.RemovePack(); if (addFails) throw addError; },
                () => { order.Add("remove"); throw removeError; }, () => order.Add("registered"));
        };
        var actual = locale.InitializeAsync(ct); await actual; var operation = locale.LastInitialization!;
        Assert.Same(actual, operation.ServiceTask); Assert.Same(registration, operation.FontRegistration);
        Assert.Equal(insideAdd && !addFails ? 0 : 1, collection.DisposeCalls); Assert.Equal(insideAdd, registration!.AddEntered);
        Assert.Equal(insideAdd && !addFails, registration.AddReturned); Assert.Equal(insideAdd && addFails, registration.RemoveEntered);
        Assert.Equal(insideAdd ? addFails ? new[] { "add", "remove", "dispose" } : new[] { "add", "registered" } : new[] { "dispose" }, order);
        Assert.Equal(cleanupFails, locale.HasUnresolvedPackImport); Assert.Equal(!cleanupFails, operation.ApplicationCompleted);
        if (insideAdd && addFails)
        {
            var held = Assert.IsType<LocalePackFontCleanupFailure>(locale.PackCleanupFailure);
            Assert.Same(held, operation.PackFailure); Assert.Same(registration, held.Registration);
            Assert.Collection(held.InnerExceptions, error => Assert.Same(addError, error), error => Assert.Same(removeError, error), error => Assert.Same(disposeError, error));
        }
        else if (cleanupFails) { Assert.Same(disposeError, operation.PackFailure); Assert.Same(disposeError, locale.PackCleanupFailure); }
        else Assert.Null(operation.PackFailure);
        Assert.Equal("Home", locale["home"]); Assert.Null(locale.LastPackImport);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitialLoadDoesNotReconcileAnAlreadyHeldPackOutcome(bool unknownMove)
    {
        var first = new IOException(unknownMove ? "unknown Move" : "known Move cleanup");
        var files = new MemoryPackFiles { MoveFailure = unknownMove ? first : null, DeleteFailure = unknownMove ? null : first };
        var locale = PortableService(files); using var input = Input(Pack(locale));
        var import = locale.ImportPackAsync(input, TestContext.Current.CancellationToken);
        Exception held = unknownMove ? await Assert.ThrowsAsync<IOException>(() => import)
            : await Assert.ThrowsAsync<LocalePackImportCleanupFailure>(() => import);
        var receipt = locale.LastPackImport!; var initial = locale.InitializeAsync(TestContext.Current.CancellationToken); await initial;
        var operation = locale.LastInitialization!;
        Assert.Same(import, receipt.ServiceTask); Assert.Same(first, receipt.FirstFailure);
        Assert.Same(unknownMove ? receipt : null, locale.UnknownPackCommit);
        Assert.Same(unknownMove ? null : receipt, locale.PendingPackApplication);
        Assert.Null(operation.PackReadTask); Assert.Null(operation.PreferenceReadTask); Assert.False(operation.ApplicationCompleted);
        Assert.True(locale.HasUnresolvedPackImport); Assert.Equal(1, files.WriteCalls); Assert.Equal(1, files.MoveCalls); Assert.Equal(1, files.DeleteCalls);
        Assert.Same(held, Assert.ThrowsAny<Exception>(locale.RemovePack));
    }

    [AvaloniaFact]
    public async Task CurrentCachedFontCleanupFailureNotifiesTheBoundProblemWithoutApplyingPreferences()
    {
        var ct = TestContext.Current.CancellationToken; var path = Path.Combine(_directory, "language.json");
        Directory.CreateDirectory(_directory); var locale = new AppLocaleService(path);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(WithSyntheticFont(Pack(locale)), PlatformJsonContext.Default.LocalePack);
        await File.WriteAllBytesAsync(path + ".aqpack.json", bytes, ct);
        var add = new IOException("current cached Add"); var remove = new IOException("current cached Remove");
        var collection = new SyntheticFontCollection(() => { }); LocalePackFontRegistration? registration = null;
        locale.PackFontRegistration = (_, _) => registration = new(new object(), collection, "fonts:StartupHeld", false,
            () => throw add, () => throw remove, () => throw new InvalidOperationException("Add did not return."));
        var label = new TextBlock(); using var binding = label.Bind(TextBlock.TextProperty,
            new Binding(nameof(AppLocaleService.PackDisclosure)) { Source = locale });
        var notifications = 0; locale.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(AppLocaleService.PackDisclosure)) notifications++; };
        var actual = locale.InitializeAsync(ct); await actual; var operation = locale.LastInitialization!;
        var held = Assert.IsType<LocalePackFontCleanupFailure>(locale.PackCleanupFailure);
        Assert.Same(actual, operation.ServiceTask); Assert.Same(held, operation.PackFailure);
        Assert.Same(registration, held.Registration); Assert.Same(registration, operation.FontRegistration);
        Assert.Collection(held.InnerExceptions, error => Assert.Same(add, error), error => Assert.Same(remove, error));
        Assert.Equal(1, collection.DisposeCalls); Assert.Equal(1, notifications);
        Assert.Equal(locale.PackDisclosure, label.Text); Assert.Equal(locale.PackImportFailureMessage(), label.Text);
        Assert.True(locale.HasUnresolvedPackImport); Assert.False(operation.ApplicationCompleted);
        Assert.False(operation.PreferenceBackingCommitted); Assert.Null(operation.PreferenceReadTask); Assert.Null(locale.LastSave);
    }

    private sealed class CachedInitialRead(byte[] bytes, Exception? failure = null) : MemoryStream(bytes)
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int CloseCalls { get; private set; }
        internal void Release() => _release.TrySetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            Entered.TrySetResult(); await _release.Task.WaitAsync(ct);
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            return await base.ReadAsync(buffer, ct);
        }
        public override ValueTask DisposeAsync() { CloseCalls++; return base.DisposeAsync(); }
    }
    private static async Task JoinCachedTask(Task? task, Innvt.Framework.Avalonia.Presentation.PresentationCleanup failures, Exception? observed = null, Exception? first = null)
    {
        if (task is null) return;
        try { await task; }
        catch (Exception error) { if (!ReferenceEquals(error, observed) && !ReferenceEquals(error, first)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
    }

    private AppLocaleService PortableService(MemoryPackFiles files) => new(Path.Combine(_directory, "portable-only-language.json")) { PackImportFiles = files };
    private static LocalePack WithSyntheticFont(LocalePack pack)
    {
        byte[] bytes = [0, 1, 0, 0]; // Only wire validation runs. These bytes never reach a platform font parser.
        return pack with { Fonts = [new() { FamilyName = "Portable", Scripts = ["Latn"], Data = bytes,
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), LicenseSpdx = "MIT", LicenseText = "Synthetic fixture licence" }] };
    }
    private sealed class MemoryPackFiles : LocalePackImportFiles
    {
        internal Dictionary<string, byte[]> Temporary { get; } = [];
        internal byte[]? Saved { get; set; }
        internal Exception? WriteFailure { get; init; }
        internal Exception? SynchronousWriteFailure { get; init; }
        internal TaskCompletionSource? PendingWrite { get; init; }
        internal Exception? MoveFailure { get; init; }
        internal Exception? DeleteFailure { get; init; }
        internal Action? OnWrite { get; set; }
        internal int WriteCalls { get; private set; }
        internal int MoveCalls { get; private set; }
        internal int DeleteCalls { get; private set; }
        internal Task? LastWriteTask { get; private set; }
        internal override void CreateDirectory(string path) { }
        internal override Task WriteAsync(string path, byte[] bytes, CancellationToken ct)
        {
            WriteCalls++; Temporary[path] = bytes.ToArray(); OnWrite?.Invoke();
            if (SynchronousWriteFailure is not null) throw SynchronousWriteFailure;
            return LastWriteTask = PendingWrite?.Task ?? (WriteFailure is null ? Task.CompletedTask : Task.FromException(WriteFailure));
        }
        internal override void Move(string source, string destination)
        {
            MoveCalls++; Saved = Temporary[source]; Temporary.Remove(source);
            if (MoveFailure is not null) throw MoveFailure; // Deliberately unknown return, never a commit assertion.
        }
        internal override void Delete(string path)
        { DeleteCalls++; if (DeleteFailure is not null) throw DeleteFailure; Temporary.Remove(path); }
    }
    private sealed class SyntheticFontCollection(Action dispose) : IDisposable
    {
        internal int DisposeCalls { get; private set; }
        public void Dispose() { DisposeCalls++; dispose(); }
    }
    private sealed class MemoryAttachmentFiles(ChosenAttachment? selected) : ILocalAttachmentFiles
    {
        internal int Calls { get; private set; }
        internal Task<ChosenAttachment?>? LastTask { get; private set; }
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default)
        { Calls++; return LastTask = Task.FromResult(selected); }
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default) =>
            throw new NotSupportedException("Pack importing has no attachment export effect.");
    }
    private sealed class FailedCloseStream(byte[] bytes, Exception failure) : MemoryStream(bytes)
    {
        internal int CloseCalls { get; private set; }
        public override ValueTask DisposeAsync() { CloseCalls++; return ValueTask.FromException(failure); }
    }

    private static LocalePack Pack(AppLocaleService locale) => new()
    {
        Manifest = new() { PackId = "fixture-fr", Target = "app", LanguageTag = "fr", ReferenceCatalogSha256 = locale.OriginalCatalogSha256,
            Publisher = "Test fixture", Quality = "machine-preview", LicenseSpdx = "MPL-2.0", LicenseText = "Test fixture licence", PluralRules = [] },
        Messages = new() { ["home"] = "Accueil" }
    };
    private static MemoryStream Input(LocalePack pack) => new(JsonSerializer.SerializeToUtf8Bytes(pack, PlatformJsonContext.Default.LocalePack));
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
}

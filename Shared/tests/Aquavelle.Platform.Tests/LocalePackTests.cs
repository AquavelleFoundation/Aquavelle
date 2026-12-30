// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Security.Cryptography;
using Aquavelle.Platform.Contracts;
using Innvt.Framework.Core.Localization;
using Xunit;

namespace Aquavelle.Platform.Tests;

public sealed class LocalePackTests
{
    private static readonly string ReferenceHash = new('a', 64);
    private static readonly HashSet<string> Keys = ["Project.Count", "Home.Title"];
    private static LocalePack Pack() => new()
    {
        Manifest = new() { PackId = "local-example", Target = "app", LanguageTag = "x-example",
            ReferenceCatalogSha256 = ReferenceHash, Publisher = "Local contributor", LicenseSpdx = "CC0-1.0",
            LicenseText = "Fixture licence text", PluralRules = LocalePackRules.EnglishIntegerRules.ToArray() },
        Plurals = new() { ["Project.Count"] = new() { Forms = new() { ["one"] = "{count} project", ["other"] = "{count} projects" } } }
    };

    [Fact]
    public void Catalogue_changes_and_claimed_review_cannot_activate_a_local_pack()
    {
        var pack = Pack(); LocalePackRules.Validate(pack, "app", ReferenceHash, Keys);
        Assert.Throws<InvalidDataException>(() => LocalePackRules.Validate(pack, "app", new('b', 64), Keys));
        Assert.Throws<InvalidDataException>(() => LocalePackRules.Validate(pack, "website", ReferenceHash, Keys));
        Assert.Throws<InvalidDataException>(() => LocalePackRules.Validate(pack with { Manifest = pack.Manifest with { Quality = "reviewed" } }, "app", ReferenceHash, Keys));
        Assert.Throws<InvalidDataException>(() => LocalePackRules.Validate(pack with { Messages = new() { ["Unknown.Key"] = "Unmatched original" } }, "app", ReferenceHash, Keys));
        Assert.Throws<InvalidDataException>(() => LocalePackRules.Validate(pack with { Messages = new() { ["Home.Title"] = "   " } }, "app", ReferenceHash, Keys));
        Assert.Throws<InvalidDataException>(() => LocalePackRules.Validate(pack with { Plurals = new() { ["Project.Count"] = new() { Forms = new() { ["other"] = "" } } } }, "app", ReferenceHash, Keys));
    }

    [Theory]
    [InlineData(0, "0 projects")]
    [InlineData(1, "1 project")]
    [InlineData(2, "2 projects")]
    public void Original_English_count_grammar_is_used_for_original_English_forms(int count, string expected) =>
        Assert.Equal(expected, LocalePackRules.Format(Pack().Plurals["Project.Count"], count,
            LocalePackRules.EnglishIntegerRules, CultureInfo.InvariantCulture));

    [Fact]
    public void Supplied_integer_grammar_handles_modulo_ranges_and_exception_clauses_without_executable_code()
    {
        LocalePluralRule[] rules = [
            new() { Category = "one", AnyOf = [[new(10, 1, 1), new(100, 11, 11, true)]] },
            new() { Category = "few", AnyOf = [[new(10, 2, 4), new(100, 12, 14, true)]] }];
        Assert.Equal("one", LocalePackRules.SelectCategory(21, rules));
        Assert.Equal("few", LocalePackRules.SelectCategory(23, rules));
        Assert.Equal("other", LocalePackRules.SelectCategory(11, rules));
        Assert.Equal("other", LocalePackRules.SelectCategory(14, rules));
        Assert.Throws<ArgumentOutOfRangeException>(() => LocalePackRules.SelectCategory(-1, rules));
        Assert.Throws<InvalidDataException>(() => LocalePackRules.SelectCategory(1,
            [new() { Category = "one", AnyOf = [[new(-1, 0, 1)]] }]));
    }

    [Fact]
    public void Font_integrity_and_licence_are_required_before_platform_font_parsing()
    {
        // This is deliberately just a signature, not a usable face; platform parsing still must reject it.
        byte[] bytes = [0, 1, 0, 0];
        var font = new LocaleFontAsset { FamilyName = "Fixture Face", Scripts = ["Latn"], Data = bytes,
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), LicenseSpdx = "OFL-1.1", LicenseText = "Fixture licence text" };
        var pack = Pack() with { Fonts = [font] }; LocalePackRules.Validate(pack, "app", ReferenceHash, Keys);
        Assert.Throws<InvalidDataException>(() => LocalePackRules.Validate(pack with { Fonts = [font with { Data = [0, 1, 0, 1] }] }, "app", ReferenceHash, Keys));
        Assert.Throws<InvalidDataException>(() => LocalePackRules.Validate(pack with { Fonts = [font with { LicenseText = "" }] }, "app", ReferenceHash, Keys));
        Assert.Throws<InvalidDataException>(() => LocalePackRules.Validate(pack with { Fonts = [font with { Scripts = ["not-a-script"] }] }, "app", ReferenceHash, Keys));
    }

    [Fact]
    public void Actual_original_namespaces_admit_plural_bases_and_reject_misplaced_keys()
    {
        var original = OriginalCatalogue();
        var pack = Pack();
        var catalogue = LocalePackRules.ValidateForCatalogue(pack, "app", original);
        Assert.Equal(LocalizationOrigin.LocalImport, catalogue.Metadata.Origin);
        Assert.Equal(LocalizationQuality.MachinePreview, catalogue.Metadata.Quality);
        Assert.Equal("Project.Count", Assert.Single(catalogue.Plurals).Key);
        Assert.Throws<InvalidDataException>(() => LocalePackRules.ValidateForCatalogue(
            pack with { Messages = new() { ["Project.Count"] = "A plural in the simple namespace" } }, "app", original));
        Assert.Throws<InvalidDataException>(() => LocalePackRules.ValidateForCatalogue(
            pack with { Plurals = new() { ["Home.Title"] = pack.Plurals["Project.Count"] } }, "app", original));
        // The legacy optional combined-key argument remains callable with a null literal.
        LocalePackRules.Validate(pack, "app", ReferenceHash, null);
    }

    [Fact]
    public void Admitted_catalogues_copy_wire_rules_forms_and_case_insensitive_reference_identity()
    {
        var pack = Pack() with { Manifest = Pack().Manifest with { ReferenceCatalogSha256 = ReferenceHash.ToUpperInvariant(),
            PluralRules = [new() { Category = "one", AnyOf = [[new(0, 1, 1)]] }] } };
        var catalogue = LocalePackRules.ValidateForCatalogue(pack, "app", OriginalCatalogue());
        var snapshot = new LocalizationSnapshot(OriginalCatalogue(), "x-example", LocaleFormattingContext.InvariantFallback("x-example"), [catalogue]);
        Assert.Equal("1 project", snapshot.ResolvePlural("Project.Count", 1).Text);
        Assert.Equal(ReferenceHash, catalogue.Metadata.ReferenceRevision);
        Assert.Equal(ReferenceHash.ToUpperInvariant(), pack.Manifest.ReferenceCatalogSha256);
        pack.Plurals["Project.Count"].Forms["one"] = "Changed raw draft";
        pack.Manifest.PluralRules[0].AnyOf[0][0] = new(0, 9, 9);
        Assert.Equal("1 project", snapshot.ResolvePlural("Project.Count", 1).Text);
        Assert.Equal("one", catalogue.Plurals["Project.Count"].Rules.SelectCategory(1));
    }

    [Fact]
    public void Invalid_wire_grammar_keeps_host_error_shape_and_count_argument_precedence()
    {
        Assert.Throws<InvalidDataException>(() => LocalePackRules.ToIntegerRules(null!));
        Assert.Throws<InvalidDataException>(() => LocalePackRules.ToIntegerRules([null!]));
        Assert.Throws<InvalidDataException>(() => LocalePackRules.ToIntegerRules([new() { Category = "one", AnyOf = [null!] }]));
        Assert.Throws<InvalidDataException>(() => LocalePackRules.ToIntegerRules([new() { Category = "one", AnyOf = [[null!]] }]));
        Assert.Throws<InvalidDataException>(() => LocalePackRules.SelectCategory(0, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => LocalePackRules.SelectCategory(-1, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => LocalePackRules.SelectCategory((long)int.MaxValue + 1, null!));
    }

    [Fact]
    public void Repeated_publisher_script_declarations_are_deduplicated_only_in_immutable_metadata()
    {
        byte[] bytes = [0, 1, 0, 0];
        var font = new LocaleFontAsset { FamilyName = "Fixture Face", Scripts = ["Latn", "latn"], Data = bytes,
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), LicenseSpdx = "OFL-1.1", LicenseText = "Fixture licence text" };
        var catalogue = LocalePackRules.ValidateForCatalogue(Pack() with { Fonts = [font] }, "app", OriginalCatalogue());
        Assert.Equal(new[] { "Latn", "latn" }, font.Scripts);
        var metadata = Assert.Single(catalogue.Metadata.Fonts);
        Assert.Equal("Latn", Assert.Single(metadata.Scripts));
        Assert.Equal(FontResourceAvailability.DeclaredNotLoaded, metadata.Availability);
    }

    private static LocalizationCatalog OriginalCatalogue() => new(
        new("en", ReferenceHash, "fixture.original", LocalizationOrigin.Original, LocalizationQuality.Reviewed, LocaleTextDirection.LeftToRight),
        new Dictionary<string, string> { ["Home.Title"] = "Home" },
        new Dictionary<string, LocalizedPlural> { ["Project.Count"] = new(Pack().Plurals["Project.Count"].Forms,
            LocalePackRules.ToIntegerRules(LocalePackRules.EnglishIntegerRules)) });
}

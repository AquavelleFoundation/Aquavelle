// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Xunit;

namespace Aquavelle.Platform.Tests;

public sealed class WorldwideTextTests
{
    [Theory]
    [InlineData("ta-IN")]
    [InlineData("ml")]
    [InlineData("zh-Hant-TW")]
    [InlineData("ar-u-nu-arab")]
    [InlineData("en-GB-oed")]
    [InlineData("x-local-local")]
    [InlineData("X-private")]
    [InlineData("en-X-private")]
    public void Valid_identifiers_do_not_depend_on_installed_cultures(string tag) =>
        Assert.True(LocaleRules.IsWellFormedLanguageTag(tag));

    [Theory]
    [InlineData("en-u-ca-gregory-u-nu-latn")]
    [InlineData("sl-rozaj-rozaj")]
    [InlineData("en_US")]
    [InlineData("../en")]
    public void Ambiguous_or_malformed_language_identifiers_are_rejected(string tag) =>
        Assert.False(LocaleRules.IsWellFormedLanguageTag(tag));

    [Theory]
    [InlineData("e\u0301", 3)]
    [InlineData("🇮🇳", 8)]
    [InlineData("👩‍👩‍👧‍👦", 25)]
    public void Grapheme_and_byte_limits_remain_distinct(string text, int bytes)
    {
        Assert.True(UnicodeLimits.Fits(text, 1, bytes));
        Assert.False(UnicodeLimits.Fits(text, 1, bytes - 1));
        Assert.False(UnicodeLimits.Fits(text, 0, bytes));
    }

    [Fact]
    public void Unpaired_surrogates_are_not_valid_committed_unicode() =>
        Assert.False(UnicodeLimits.Fits("\ud800", 10, 100));

    [Fact]
    public void Public_nullable_bounds_and_language_normalization_keep_their_contract()
    {
        Assert.True(UnicodeLimits.Fits(null, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => UnicodeLimits.Fits(null, -1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => UnicodeLimits.Fits("", 0, -1));
        Assert.Equal("x-private", LocaleRules.NormalizeLanguageTag("X-private"));
        Assert.Equal("en-x-private", LocaleRules.NormalizeLanguageTag("en-X-private"));
        Assert.Equal("\u2068தமிழ்\u2069", LocaleRules.IsolateDisplaySegment("தமிழ்"));
    }
}

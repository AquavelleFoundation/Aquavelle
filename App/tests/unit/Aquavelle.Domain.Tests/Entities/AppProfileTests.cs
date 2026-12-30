// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Domain.Entities;
using Aquavelle.Domain.Enums;

namespace Aquavelle.Domain.Tests.Entities;

public sealed class AppProfileTests
{
    [Fact]
    public void InvalidPreferencesDoNotPartiallyMutateProfile()
    {
        var profile = AppProfile.Create();
        profile.UpdatePreferences("JP", Currency.USD);

        Assert.Throws<ArgumentException>(() => profile.UpdatePreferences("New name", (Currency)99));
        Assert.Equal("JP", profile.DisplayName);
        Assert.Equal(Currency.USD, profile.PreferredCurrency);
        Assert.Throws<ArgumentException>(() => profile.UpdatePreferences("  ", Currency.INR));
        Assert.Throws<ArgumentException>(() => profile.UpdatePreferences(new string('x', 101), Currency.INR));
    }
    [Fact]
    public void NameLimitsCountCompleteTextElementsAndStrictUtf8WithoutPartialMutation()
    {
        var profile = AppProfile.Create();
        var combined = string.Concat(Enumerable.Repeat("e\u0301", 100));
        profile.UpdatePreferences(combined, Currency.USD);
        Assert.Equal(combined, profile.DisplayName);
        var emoji = string.Concat(Enumerable.Repeat("\U0001F331", 100));
        profile.UpdatePreferences(emoji, Currency.INR); // 100 graphemes and exactly 400 UTF-8 bytes.
        Assert.Equal(emoji, profile.DisplayName);
        Assert.Throws<ArgumentException>(() => profile.UpdatePreferences(emoji + "x", Currency.USD));
        Assert.Throws<ArgumentException>(() => profile.UpdatePreferences(string.Concat(Enumerable.Repeat("e\u0301\u0301", 100)), Currency.USD)); // 100 graphemes, 500 bytes.
        Assert.Throws<ArgumentException>(() => profile.UpdatePreferences("bad\ud800", Currency.USD));
        Assert.Equal(emoji, profile.DisplayName);
        Assert.Equal(Currency.INR, profile.PreferredCurrency);
    }
}

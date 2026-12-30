// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Domain.Enums;
using Aquavelle.Domain.ValueObjects;

namespace Aquavelle.Domain.Entities;

public sealed class AppProfile
{
    public const int MaximumDisplayNameLength = 100;

    private AppProfile() { }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public string DisplayName { get; private set; } = "Aquavelle User";
    public Currency PreferredCurrency { get; private set; } = Currency.INR;
    public DateTime CreatedAtUtc { get; private set; } = DateTime.UtcNow;

    public static AppProfile Create() => new();

    public void UpdatePreferences(string displayName, Currency preferredCurrency)
    {
        ValidatePreferences(displayName, preferredCurrency);
        DisplayName = displayName.Trim();
        PreferredCurrency = preferredCurrency;
    }

    public static void ValidatePreferences(string displayName, Currency preferredCurrency)
    {
        if (string.IsNullOrWhiteSpace(displayName) || !TextBounds.Fits(displayName.Trim(), MaximumDisplayNameLength, 400))
            throw new ArgumentException("Enter a name between 1 and 100 characters.", nameof(displayName));
        if (!Enum.IsDefined(preferredCurrency))
            throw new ArgumentException("Choose a supported currency.", nameof(preferredCurrency));
    }
}

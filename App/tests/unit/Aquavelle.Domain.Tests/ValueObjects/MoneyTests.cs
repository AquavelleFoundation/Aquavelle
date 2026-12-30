// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Domain.Enums;
using Aquavelle.Domain.ValueObjects;

namespace Aquavelle.Domain.Tests.ValueObjects;

public class MoneyTests
{
    [Fact]
    public void Zero_UsesDefaultCurrency()
    {
        Assert.Equal(0m, Money.Zero.Amount);
        Assert.Equal(Currency.INR, Money.Zero.Currency);
        Assert.True(Money.Zero.IsZero);
    }

    [Fact]
    public void PositiveAndNegativeFlags_AreDerivedFromAmount()
    {
        Assert.True(new Money(10m).IsPositive);
        Assert.True(new Money(-10m).IsNegative);
    }
}

// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Domain.Enums;

namespace Aquavelle.Domain.ValueObjects;

public readonly record struct Money(decimal Amount, Currency Currency = Currency.INR)
{
    public static readonly Money Zero = new(0m);

    public bool IsZero => Amount == 0m;
    public bool IsPositive => Amount > 0m;
    public bool IsNegative => Amount < 0m;
}

// SPDX-License-Identifier: MPL-2.0
using Innvt.Framework.Core.Localization;
namespace Aquavelle.Domain.ValueObjects;

/// <summary>Local invariants count user text elements and reject malformed or oversized UTF-8.</summary>
internal static class TextBounds
{
    public static bool Fits(string? value, int graphemes, int bytes) =>
        value is not null && graphemes >= 0 && bytes >= 0 && UnicodeTextLimits.Fits(value, graphemes, bytes);
}

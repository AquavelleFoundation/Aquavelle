// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using SharedFormatter = Innvt.Framework.Core.Localization.SafeTextFormatter;

namespace Aquavelle.Presentation.Localization;

/// <summary>Compatibility entry point for the canonical bounded resource formatter.</summary>
public static class SafeTextFormatter
{
    public static string Format(string template, string originalTemplate, IReadOnlyList<string> arguments) =>
        SharedFormatter.Format(template, originalTemplate, arguments);

    public static string Value(object? value, CultureInfo culture, string? format = null) =>
        SharedFormatter.Value(value, culture, format);
}

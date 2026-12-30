// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Aquavelle.Platform.Contracts;
using Avalonia.Data.Converters;

namespace Aquavelle.UI.Localization;

/// <summary>Isolates read-only user names/identifiers in mixed-direction chrome without changing stored or editable text.</summary>
public sealed class DisplayIsolateConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is string text && text.Length > 0
        ? LocaleRules.IsolateDisplaySegment(text) : value;
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException("Display isolation is one-way.");
}

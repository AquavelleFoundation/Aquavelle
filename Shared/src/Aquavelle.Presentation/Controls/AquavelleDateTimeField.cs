// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Windows.Input;
using Avalonia.Controls;
using Innvt.Framework.Avalonia.Controls;

namespace Aquavelle.Presentation.Controls;

public sealed record AquavelleDateTimeFieldParts(
    DateTimeField Field,
    TextBlock Header,
    CalendarDatePicker DateInput,
    TimePicker TimeInput,
    Button? ClearAction);

/// <summary>
/// Host-owned adapter wrapping Framework's <see cref="DateTimeField"/> with strict UTC ISO-8601 formatting/parsing.
/// </summary>
public static class AquavelleDateTimeField
{
    public static AquavelleDateTimeFieldParts Create(string headerText, string? clearLabel = null, ICommand? clearCommand = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headerText);

        var header = new TextBlock { Text = headerText, TextWrapping = global::Avalonia.Media.TextWrapping.Wrap };
        var dateInput = new CalendarDatePicker();
        var timeInput = new TimePicker();
        Button? clearButton = null;
        if (!string.IsNullOrWhiteSpace(clearLabel))
        {
            clearButton = new Button
            {
                Content = clearLabel,
                Command = clearCommand,
            };
        }

        var field = new DateTimeField
        {
            Header = header,
            DateInput = dateInput,
            TimeInput = timeInput,
            ClearAction = clearButton,
        };

        return new(field, header, dateInput, timeInput, clearButton);
    }

    public static string? FormatUtcIso(DateTime? selectedDate, TimeSpan? selectedTime)
    {
        if (selectedDate is not { } date)
            return null;

        var time = selectedTime ?? TimeSpan.Zero;
        var combined = new DateTime(date.Year, date.Month, date.Day, time.Hours, time.Minutes, time.Seconds, DateTimeKind.Utc);
        return combined.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    public static bool TryParseUtcIso(string? text, out DateTimeOffset utc)
    {
        utc = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var trimmed = text.Trim();
        if (!trimmed.EndsWith("Z", StringComparison.Ordinal) && !trimmed.EndsWith("+00:00", StringComparison.Ordinal))
            return false;

        if (!DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            return false;

        if (parsed.Offset != TimeSpan.Zero)
            return false;

        utc = parsed;
        return true;
    }
}

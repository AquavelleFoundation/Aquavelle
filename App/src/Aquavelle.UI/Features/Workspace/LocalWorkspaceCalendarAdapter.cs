// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Windows.Input;
using Aquavelle.Application.DTOs;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Innvt.Framework.Modules.Calendar;

namespace Aquavelle.UI.Features.Workspace;

/// <summary>
/// Deterministic host-owned adapter projecting workspace entries into Framework <see cref="CalendarPresentationSnapshot"/>.
/// Owns templates and command forwarding without adding internal persistence or reading system clocks.
/// </summary>
public static class LocalWorkspaceCalendarAdapter
{
    private static readonly string[] DefaultWeekdays = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    public static CalendarPresentationTemplates CreateDefaultTemplates()
    {
        var agendaEntry = new FuncDataTemplate<object>((payload, _) => payload is WorkspaceEntryDto entry
            ? new TextBlock { Text = entry.Title, TextWrapping = TextWrapping.Wrap }
            : null);
        var monthEntry = new FuncDataTemplate<object>((payload, _) => payload is WorkspaceEntryDto entry
            ? new TextBlock { Text = entry.Title, TextWrapping = TextWrapping.Wrap }
            : null);
        var state = new FuncDataTemplate<object>((payload, _) => payload is CalendarPresentationSnapshot snapshot
            ? new TextBlock { Text = snapshot.Heading, TextWrapping = TextWrapping.Wrap }
            : null);
        return new(agendaEntry, monthEntry, state);
    }

    public static CalendarPresentationSnapshot CreateSnapshot(
        object scope,
        Func<object, bool> isScopeCurrent,
        DateOnly monthAnchor,
        CalendarPresentationMode mode,
        IReadOnlyList<WorkspaceEntryDto> entries,
        CalendarPresentationTemplates templates,
        WorkspaceEntryDto? selectedEntry = null,
        ICommand? selectEntryCommand = null,
        ICommand? openDayCommand = null,
        ICommand? navigateCommand = null,
        string heading = "Workspace schedule",
        IReadOnlyList<string>? weekdayHeaders = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(isScopeCurrent);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(templates);
        if (mode is not (CalendarPresentationMode.Agenda or CalendarPresentationMode.Month))
            throw new ArgumentOutOfRangeException(nameof(mode), "Adapter supports Agenda and Month modes.");

        var sorted = entries
            .OrderBy(e => e.UpdatedAtUtc)
            .ThenBy(e => e.Title, StringComparer.Ordinal)
            .ThenBy(e => e.Id)
            .ToArray();

        var agendaEntries = new List<CalendarPresentationEntry>(sorted.Length);
        var byDate = new Dictionary<DateOnly, List<CalendarPresentationEntry>>();

        foreach (var entry in sorted)
        {
            var label = string.IsNullOrWhiteSpace(entry.Title) ? "Workspace entry" : entry.Title;
            var item = new CalendarPresentationEntry(entry, new CalendarEntrySelectionIntent(scope, entry), label);
            agendaEntries.Add(item);

            var utcDate = entry.UpdatedAtUtc.Kind == DateTimeKind.Utc
                ? entry.UpdatedAtUtc
                : DateTime.SpecifyKind(entry.UpdatedAtUtc, DateTimeKind.Utc);
            var day = DateOnly.FromDateTime(utcDate);
            if (!byDate.TryGetValue(day, out var bucket))
            {
                bucket = [];
                byDate[day] = bucket;
            }
            bucket.Add(item);
        }

        var firstOfMonth = new DateOnly(monthAnchor.Year, monthAnchor.Month, 1);
        var rangeLabel = firstOfMonth.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

        IReadOnlyList<CalendarMonthDay> monthDays = [];
        IReadOnlyList<string> headers = [];
        if (mode == CalendarPresentationMode.Month)
        {
            headers = weekdayHeaders ?? DefaultWeekdays;
            var mondayOffset = ((int)firstOfMonth.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
            var gridStart = firstOfMonth.AddDays(-mondayOffset);
            var slots = new CalendarMonthDay[42];
            for (var slot = 0; slot < 42; slot++)
            {
                var date = gridStart.AddDays(slot);
                byDate.TryGetValue(date, out var dayBucket);
                var count = dayBucket?.Count ?? 0;
                var previewCount = Math.Min(2, count);
                var previews = previewCount == 0
                    ? []
                    : dayBucket!.Take(previewCount).ToArray();
                var additional = Math.Max(0, count - 2);
                var overflowLabel = additional > 0 ? $"+{additional} more" : string.Empty;

                slots[slot] = new CalendarMonthDay(
                    date,
                    isBoundaryBlank: false,
                    isInDisplayedMonth: date.Year == monthAnchor.Year && date.Month == monthAnchor.Month,
                    isComplete: true,
                    caption: date.Day.ToString(CultureInfo.InvariantCulture),
                    accessibleLabel: date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    overflowLabel: overflowLabel,
                    previewEntries: previews,
                    additionalEntryCount: additional,
                    navigationIntent: new CalendarDayNavigationIntent(scope, date));
            }
            monthDays = slots;
        }

        CalendarPresentationAction? previous = null, next = null, today = null, showAgenda = null, showMonth = null;
        if (navigateCommand is not null)
        {
            previous = new CalendarPresentationAction(navigateCommand, new CalendarNavigationIntent(scope, "previous"), "Previous");
            next = new CalendarPresentationAction(navigateCommand, new CalendarNavigationIntent(scope, "next"), "Next");
            today = new CalendarPresentationAction(navigateCommand, new CalendarNavigationIntent(scope, "today"), "Today");
            showAgenda = new CalendarPresentationAction(navigateCommand, new CalendarNavigationIntent(scope, "agenda"), "Agenda");
            showMonth = new CalendarPresentationAction(navigateCommand, new CalendarNavigationIntent(scope, "month"), "Month");
        }

        return new CalendarPresentationSnapshot(
            scope: scope,
            isScopeCurrent: isScopeCurrent,
            state: CalendarPresentationState.Ready,
            mode: mode,
            heading: heading,
            rangeLabel: rangeLabel,
            weekdayHeaders: headers,
            agendaEntries: agendaEntries,
            monthDays: monthDays,
            selectedEntryPayload: selectedEntry,
            templates: templates,
            selectEntryCommand: selectEntryCommand,
            openDayCommand: openDayCommand,
            previous: previous,
            next: next,
            today: today,
            showAgenda: showAgenda,
            showMonth: showMonth);
    }
}

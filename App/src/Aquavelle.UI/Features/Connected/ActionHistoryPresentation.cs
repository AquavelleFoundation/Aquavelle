// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;

namespace Aquavelle.UI.Features.Connected;

/// <summary>One factual immutable history projection; it grants no action or actor authority.</summary>
public sealed class ActionHistoryPresentation
{
    internal static ActionHistoryPresentation Empty { get; } = new([], null, new Dictionary<string, string?>());

    internal ActionHistoryPresentation(IEnumerable<ActionHistoryItem> rows, ActionHistoryItem? selected,
        IReadOnlyDictionary<string, string?> cursors)
    {
        // Only actual source-owned prepared rows/cursors enter this constructor. Neither
        // the caller's collection nor its dictionary can mutate a published snapshot.
        Rows = new ReadOnlyCollection<ActionHistoryItem>(rows.ToArray());
        Selected = selected;
        Cursors = new ReadOnlyDictionary<string, string?>(cursors.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
        HasMore = Cursors.Values.Any(cursor => cursor is not null);
    }

    private ActionHistoryPresentation(ActionHistoryPresentation original, ActionHistoryItem? selected)
    { Rows = original.Rows; Selected = selected; Cursors = original.Cursors; HasMore = original.HasMore; }
    internal ActionHistoryPresentation WithSelection(ActionHistoryItem? selected) => new(this, selected);

    public IReadOnlyList<ActionHistoryItem> Rows { get; }
    public ActionHistoryItem? Selected { get; }
    public bool HasMore { get; }
    internal IReadOnlyDictionary<string, string?> Cursors { get; }
}

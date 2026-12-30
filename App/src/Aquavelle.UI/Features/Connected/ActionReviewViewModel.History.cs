// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Innvt.Framework.Core.Lifetime;

namespace Aquavelle.UI.Features.Connected;

public partial class ActionReviewViewModel
{
    // This cell owns factual history presentation only. The original review/actor,
    // request admission, Task and UI-affinity contracts remain separate owners.
    private readonly SourceSerializedObservablePublication<ActionHistoryPresentation> _history;
    public ActionHistoryPresentation HistoryPresentation => _history.Read().Value;
    public IReadOnlyList<ActionHistoryItem> History => _history.Read().Value.Rows;
    public ActionHistoryItem? SelectedHistory
    {
        get => _history.Read().Value.Selected;
        set
        {
            if (IsDisposed) return;
            var actor = CapturePublication(); var original = _review.Capture(this);
            if (original is null) return; // Preserve original setter cohort/managed-thread admission.
            var stamp = _history.Capture(this); if (stamp is null) return;
            _history.TryPublish(this, stamp, entry =>
            {
                // A value-equal supplied record maps to this actual returned row. An old
                // retained/orphan record cannot become the selected row of a newer roster.
                var selected = value is null ? null : entry.Rows.FirstOrDefault(row => row == value);
                if (value is not null && selected is null) return entry;
                return entry.Selected == selected ? entry : entry.WithSelection(selected);
            }, [nameof(HistoryPresentation), nameof(SelectedHistory)],
                () => IsCurrentPublication(actor) && _review.IsCurrent(this, original),
                ReferenceEquals, OnPropertyChanging, OnPropertyChanged);
        }
    }
    public bool HasMoreHistory => _history.Read().Value.HasMore;
    internal bool IsCurrentHistoryPresentation(ActionHistoryPresentation actual) =>
        ReferenceEquals(_history.Read().Value, actual);

    // One actual query retains one entry holder. Only its exact prepared result
    // may replace that holder without retiring its own read; an observer B/ABA cannot.
    private sealed class HistoryRead(ActionReviewViewModel owner, ReadPublication read, object stamp,
        SourceSerializedObservablePublication<ActionHistoryPresentation>.Snapshot entry)
    {
        internal ReadPublication Read { get; } = read;
        internal ActionHistoryPresentation Entry => entry.Value;
        private ActionHistoryPresentation? candidate;
        internal bool Current()
        {
            var actual = owner._history.Read();
            return owner._history.IsCurrent(owner, stamp)
                && (ReferenceEquals(actual, entry) || candidate is not null && ReferenceEquals(actual.Value, candidate));
        }
        internal bool Publish(Func<ActionHistoryPresentation, ActionHistoryPresentation> prepare)
        {
            Read.Check(); var result = ObservablePublicationResult.Refused;
            Read.Step(() => result = owner._history.TryPublish(owner, stamp,
                current => candidate = prepare(current),
                [nameof(HistoryPresentation), nameof(History), nameof(SelectedHistory), nameof(HasMoreHistory)],
                () => Read.Current, ReferenceEquals, Read.NotifyBackingChanging, owner.OnPropertyChanged));
            return Read.Current && result is ObservablePublicationResult.Committed or ObservablePublicationResult.Unchanged;
        }
    }
    private HistoryRead? CaptureHistoryRead(params string[] names)
    {
        _ = _review.IsOpen; // Actual original receiver/thread admission before factual Capture/TryBegin; never reopens approval.
        var stamp = _history.Capture(this);
        if (stamp is null && !_history.TryBegin(this, out stamp)) return null;
        if (stamp is null) return null; // No refused data read reopens an approval cohort.
        var entry = _history.Read();
        var read = CaptureReviewRead(names); // Retain the actual original approval-root/actor read constraints.
        var result = new HistoryRead(this, read, stamp, entry);
        var original = read.TargetCurrent;
        read.TargetCurrent = () => (original?.Invoke() ?? true) && result.Current();
        return result;
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand] private Task LoadHistoryAsync() => LoadHistoryAsync(false);
    [CommunityToolkit.Mvvm.Input.RelayCommand] private Task MoreHistoryAsync() => LoadHistoryAsync(true);
    private Task LoadHistoryAsync(bool append)
    {
        if (IsDisposed) return Task.CompletedTask;
        var history = CaptureHistoryRead(); if (history is null) return Task.CompletedTask;
        var requested = history.Entry.Cursors;
        return StartRead(history.Read, async (current, client, ct) =>
        {
            var loaded = new List<ActionHistoryItem>(); var cursors = new Dictionary<string, string?>();
            // Keep the actual original aggregate endpoint, area and cursor protocol.
            foreach (var area in new[] { "app-services" })
            {
                if (append && (!requested.TryGetValue(area, out var cursor) || cursor is null)) continue;
                var path = $"api/v1/{area}/actions?limit=20";
                if (append) path += "&cursor=" + Uri.EscapeDataString(requested[area]!);
                current.Check(); var page = await client.GetAsync<Page<ActionReceiptDto>>(path, ct); current.Check();
                loaded.AddRange(page.Items.Select(item => new ActionHistoryItem(area, item))); cursors[area] = page.NextCursor;
            }
            if (!history.Publish(entry =>
            {
                var rows = append ? entry.Rows.ToList() : new List<ActionHistoryItem>();
                foreach (var row in loaded)
                    if (!rows.Any(existing => existing.Area == row.Area && existing.Receipt.ActionId == row.Receipt.ActionId)) rows.Add(row);
                var nextCursors = append ? entry.Cursors.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
                    : new Dictionary<string, string?>(StringComparer.Ordinal);
                foreach (var pair in cursors) nextCursors[pair.Key] = pair.Value;
                var selected = entry.Selected is { } previous
                    ? rows.FirstOrDefault(row => row.Area == previous.Area && row.Receipt.ActionId == previous.Receipt.ActionId) : null;
                return new(rows, selected, nextCursors);
            })) return;
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.action.history.belongs.to.this.account.and.acting.profile.checking"));
        }, true);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand] private Task CheckHistoryReceiptAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var history = CaptureHistoryRead(nameof(SelectedHistory)); if (history is null) return Task.CompletedTask;
        var row = history.Entry.Selected;
        return StartRead(history.Read, async (current, client, ct) =>
        {
            if (row is null) return;
            var receipt = await client.GetAsync<ActionReceiptDto>($"api/v1/{row.Area}/actions/{row.Receipt.ActionId:D}/receipt", ct);
            current.Check(); ValidateReceipt(receipt, row.Receipt.ActionId);
            var index = -1;
            for (var position = 0; position < history.Entry.Rows.Count; position++)
                if (history.Entry.Rows[position] == row) { index = position; break; } // Original value IndexOf semantics.
            if (index >= 0 && !history.Publish(entry =>
            {
                var rows = entry.Rows.ToArray(); var replacement = row with { Receipt = receipt };
                rows[index] = replacement;
                return new(rows, replacement, entry.Cursors);
            })) return;
            current.Status(receipt.Message);
        }, true);
    }

    private void RetireHistoryPresentation()
    {
        // Close before safe handover; a refusal/unknown failure is never credited or retried.
        _ = _review.IsOpen; // Require the same original receiver before the separate factual retirement effect.
        if (_history is not null && !_history.TryRetire(this, out _))
            throw new InvalidOperationException("The original history publication could not be retired.");
    }
}

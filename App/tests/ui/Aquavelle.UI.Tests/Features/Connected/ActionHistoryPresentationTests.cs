// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class ActionRecoveryTests
{
    private static HttpResponseMessage HistoryPage(ActionReceiptDto[] rows, string? cursor = null) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new Page<ActionReceiptDto>(rows, cursor, null),
            PlatformJsonContext.Default.ActionReceiptPage), System.Text.Encoding.UTF8, "application/json")
    };
    private static ActionReceiptDto HistoryReceipt(Guid action, string status = "pending") => new()
    { Id = Guid.NewGuid(), ActionId = action, Status = status, Summary = "Original history action", Message = status };
    private static void SettleHistoryWindow(Window window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task NativeHistoryKeepsTheExactReturnedSelectionWhenItsReceiptReplacesTheReadonlyRoster(bool reentrantSelection)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var first = HistoryReceipt(Guid.NewGuid()); var second = HistoryReceipt(Guid.NewGuid());
        gateway.HistoryResponse = _ => Task.FromResult(HistoryPage([first, second]));
        await review.LoadHistoryCommand.ExecuteAsync(null); review.SelectedHistory = review.History[0];
        review.IsOpen = true; var view = new ActionReviewView { DataContext = review };
        var window = new Window { Content = view, Width = 1440, Height = 1000 }; Exception? failure = null; Task? load = null; Task? receipt = null;
        try
        {
            window.Show(); SettleHistoryWindow(window);
            var initialRows = view.FindControl<ActionHistoryListBox>("HistoryRows")!;
            Assert.Same(review.History, initialRows.ItemsSource); Assert.Same(review.SelectedHistory, initialRows.SelectedItem);
            new ButtonAutomationPeer(view.FindControl<Button>("LoadHistoryAction")!).Invoke();
            load = Assert.IsAssignableFrom<Task>(review.LoadHistoryCommand.ExecutionTask); await load; SettleHistoryWindow(window);
            var rows = view.FindControl<ActionHistoryListBox>("HistoryRows")!;
            Assert.Same(review.History, rows.ItemsSource); var selected = review.History[0]; rows.SelectedItem = selected; SettleHistoryWindow(window);
            Assert.Same(selected, review.SelectedHistory); var before = review.HistoryPresentation;
            var replaced = false;
            EventHandler<AvaloniaPropertyChangedEventArgs> selectLater = (_, change) =>
            {
                if (!reentrantSelection || replaced || change.Property != ItemsControl.ItemsSourceProperty) return;
                replaced = true; review.SelectedHistory = before.Rows[1]; review.Status = "newer native selection";
            };
            rows.PropertyChanged += selectLater;
            try
            {
                new ButtonAutomationPeer(view.FindControl<Button>("CheckHistoryReceiptAction")!).Invoke();
                receipt = Assert.IsAssignableFrom<Task>(review.CheckHistoryReceiptCommand.ExecutionTask); await receipt; SettleHistoryWindow(window);
            }
            finally { rows.PropertyChanged -= selectLater; }
            var after = review.HistoryPresentation;
            Assert.NotSame(before, after); Assert.NotSame(before.Rows, after.Rows); Assert.Same(selected, before.Selected);
            Assert.Same(selected, before.Rows[0]); Assert.Equal("pending", selected.Receipt.Status);
            Assert.Equal("succeeded", after.Rows[0].Receipt.Status);
            Assert.Equal(reentrantSelection, replaced); Assert.Same(reentrantSelection ? after.Rows[1] : after.Rows[0], after.Selected);
            if (reentrantSelection) Assert.Equal("newer native selection", review.Status);
            Assert.Same(after.Rows, rows.ItemsSource); Assert.Same(after.Selected, rows.SelectedItem); Assert.Same(after.Selected, review.SelectedHistory);
            review.SelectedHistory = selected; // Old receipt row is now an orphan, even though its action ID is unchanged.
            Assert.Same(after, review.HistoryPresentation); Assert.Same(after.Selected, review.SelectedHistory);
            review.SelectedHistory = after.Selected! with { };
            Assert.Same(after, review.HistoryPresentation); Assert.Same(after.Selected, review.SelectedHistory);
            // Genuine native input outside an output publication still forwards through the actual control.
            var nativeInput = ReferenceEquals(after.Selected, after.Rows[0]) ? after.Rows[1] : after.Rows[0];
            rows.SelectedItem = nativeInput; SettleHistoryWindow(window);
            Assert.Same(nativeInput, review.SelectedHistory); Assert.Same(review.SelectedHistory, rows.SelectedItem);
            rows.SelectedItem = null; SettleHistoryWindow(window);
            Assert.Null(review.SelectedHistory); Assert.Null(rows.SelectedItem);
            rows.SelectedItem = nativeInput; SettleHistoryWindow(window);
            Assert.Same(nativeInput, review.SelectedHistory); Assert.Same(nativeInput, rows.SelectedItem);
            Assert.Same(load, review.LoadHistoryCommand.ExecutionTask); Assert.Same(receipt, review.CheckHistoryReceiptCommand.ExecutionTask);
            Assert.Equal(0, gateway.Executions);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            var cleanup = new PresentationCleanup(failure);
            foreach (var actual in new[] { load, receipt, review.LoadHistoryCommand.ExecutionTask, review.CheckHistoryReceiptCommand.ExecutionTask }.OfType<Task>().Distinct<Task>(ReferenceEqualityComparer.Instance))
                try { await actual!; } catch (Exception error) { if (!ReferenceEquals(error, failure)) cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.Attempt(window.Close); cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task HistoryPagingDeduplicatesOriginalActionsAndNeverMutatesAnyReturnedSnapshot()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var first = HistoryReceipt(Guid.NewGuid()); var second = HistoryReceipt(Guid.NewGuid()); var third = HistoryReceipt(Guid.NewGuid()); var calls = 0;
        gateway.HistoryResponse = _ => Task.FromResult(++calls == 1 ? HistoryPage([first, second], "next / &")
            : HistoryPage([first with { Status = "duplicate" }, third]));
        await review.LoadHistoryCommand.ExecuteAsync(null); review.SelectedHistory = review.History[0]; var before = review.HistoryPresentation;
        await review.MoreHistoryCommand.ExecuteAsync(null); var after = review.HistoryPresentation;
        Assert.Equal(2, calls); Assert.Equal(new[] { "?limit=20", "?limit=20&cursor=" + Uri.EscapeDataString("next / &") }, gateway.HistoryQueries);
        Assert.Equal(2, before.Rows.Count); Assert.True(before.HasMore);
        Assert.Equal(3, after.Rows.Count); Assert.False(after.HasMore); Assert.Same(before.Rows[0], after.Rows[0]);
        Assert.Same(before.Selected, after.Selected); Assert.Equal("pending", after.Rows[0].Receipt.Status);
        var mutable = Assert.IsAssignableFrom<IList<ActionHistoryItem>>(after.Rows);
        Assert.True(mutable.IsReadOnly); Assert.Throws<NotSupportedException>(() => mutable.Add(after.Rows[0]));
        Assert.Equal(2, before.Rows.Count); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaFact]
    public async Task ActualHistorySelectionAbaDuringChangingCannotBeOverwrittenByThePendingResult()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var first = HistoryReceipt(Guid.NewGuid()); var second = HistoryReceipt(Guid.NewGuid()); var later = HistoryReceipt(Guid.NewGuid());
        gateway.HistoryResponse = _ => Task.FromResult(HistoryPage([first, second])); await review.LoadHistoryCommand.ExecuteAsync(null);
        var original = review.HistoryPresentation; var selected = original.Rows[0]; review.SelectedHistory = selected;
        var entered = false;
        PropertyChangingEventHandler replace = (_, args) =>
        {
            if (entered || args.PropertyName != nameof(review.HistoryPresentation)) return;
            entered = true; review.SelectedHistory = original.Rows[1]; review.SelectedHistory = selected; review.Status = "newer selection";
        };
        gateway.HistoryResponse = _ => Task.FromResult(HistoryPage([later])); review.PropertyChanging += replace;
        try { await review.LoadHistoryCommand.ExecuteAsync(null); }
        finally { review.PropertyChanging -= replace; }
        Assert.True(entered); Assert.Same(selected, review.SelectedHistory); Assert.Equal("newer selection", review.Status);
        Assert.Equal(original.Rows.Count, review.History.Count);
        for (var index = 0; index < original.Rows.Count; index++) Assert.Same(original.Rows[index], review.History[index]);
        Assert.DoesNotContain(review.History, row => row.Receipt.ActionId == later.ActionId);
        Assert.Equal(2, original.Rows.Count); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task HistoryNotifierFailurePreservesRawFirstAndOnlyAFreshExplicitQueryCanResume(bool changed)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var first = HistoryReceipt(Guid.NewGuid()); var next = HistoryReceipt(Guid.NewGuid()); var calls = 0;
        gateway.HistoryResponse = _ => Task.FromResult(HistoryPage([++calls == 1 ? first : next]));
        await review.LoadHistoryCommand.ExecuteAsync(null); var retained = review.HistoryPresentation;
        var raw = new IOException("Original history notifier"); var later = new IOException("Later original Busy cleanup"); var signaled = false;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (!changed && args.PropertyName == nameof(review.HistoryPresentation)) { signaled = true; throw raw; }
            if (signaled && args.PropertyName == nameof(review.IsBusy)) throw later;
        };
        PropertyChangedEventHandler notified = (_, args) =>
        { if (changed && args.PropertyName == nameof(review.HistoryPresentation)) { signaled = true; throw raw; } };
        review.PropertyChanging += changing; review.PropertyChanged += notified;
        Exception? returned;
        try { returned = await Record.ExceptionAsync(() => review.LoadHistoryCommand.ExecuteAsync(null)); }
        finally { review.PropertyChanging -= changing; review.PropertyChanged -= notified; }
        Assert.NotNull(returned); var errors = HistoryErrors(returned!).ToArray();
        Assert.Same(raw, errors[0]); Assert.Contains(later, errors); Assert.Equal(2, calls);
        // The captured server row remains factual, never rewritten by a failed handover.
        Assert.Equal(first.ActionId, retained.Rows[0].Receipt.ActionId); Assert.Equal("pending", retained.Rows[0].Receipt.Status);
        if (changed) Assert.Equal(next.ActionId, Assert.Single(review.History).Receipt.ActionId);
        else Assert.Same(retained, review.HistoryPresentation);
        await review.LoadHistoryCommand.ExecuteAsync(null); Assert.Equal(3, calls);
        Assert.Equal(next.ActionId, Assert.Single(review.History).Receipt.ActionId); Assert.False(review.IsBusy); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaFact]
    public async Task OriginalClosedReviewCohortRefusesHistorySelectionUntilAFreshActualRead()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var first = HistoryReceipt(Guid.NewGuid()); var second = HistoryReceipt(Guid.NewGuid());
        gateway.HistoryResponse = _ => Task.FromResult(HistoryPage([first, second]));
        await review.LoadHistoryCommand.ExecuteAsync(null); review.SelectedHistory = review.History[0]; var retained = review.HistoryPresentation;
        var raw = new IOException("Original approval-root projection failure");
        PropertyChangingEventHandler close = (_, args) => { if (args.PropertyName == nameof(review.Summary)) throw raw; };
        review.PropertyChanging += close;
        try { Assert.Same(raw, Assert.Throws<IOException>(() => review.Summary = "Rejected original projection")); }
        finally { review.PropertyChanging -= close; }
        review.SelectedHistory = retained.Rows[1];
        Assert.Same(retained, review.HistoryPresentation); Assert.Same(retained.Rows[0], review.SelectedHistory);
        await review.LoadHistoryCommand.ExecuteAsync(null);
        Assert.NotSame(retained, review.HistoryPresentation); Assert.Same(retained.Rows[0], retained.Selected);
        review.SelectedHistory = review.History[1]; Assert.Same(review.History[1], review.SelectedHistory);
        Assert.Equal(2, gateway.HistoryPaths.Count); Assert.Equal(0, gateway.Executions);
    }

    private static IEnumerable<Exception> HistoryErrors(Exception error) => error is AggregateException aggregate
        ? aggregate.InnerExceptions.SelectMany(HistoryErrors) : [error];
}

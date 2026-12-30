// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Innvt.Framework.Avalonia.Presentation;
using System.Runtime.ExceptionServices;

namespace Aquavelle.UI.Features.Connected;

/// <summary>The original native selector projects one factual root and forwards its current native input.</summary>
public sealed class ActionHistoryListBox : ListBox
{
    private Exception? _nativeFailure;
    // Exact entered output only: its programmatic selection notifications are not a new native input.
    // This frame owns no review, actor, command, asynchronous work or domain authority.
    private ActionHistoryPresentation? _outputFrame;
    private sealed class ContextOutput(ActionHistoryPresentation? previous)
    {
        internal ActionHistoryPresentation? Previous { get; } = previous;
        internal bool BeginReturned, EndEntered;
    }
    private ContextOutput? _contextOutput;
    protected override Type StyleKeyOverride => typeof(ListBox);
    public static readonly StyledProperty<ActionHistoryPresentation?> PresentationProperty =
        AvaloniaProperty.Register<ActionHistoryListBox, ActionHistoryPresentation?>(nameof(Presentation));
    public ActionHistoryPresentation? Presentation
    { get => GetValue(PresentationProperty); set => SetValue(PresentationProperty, value); }

    public ActionHistoryListBox()
    {
        _outputFrame = ActionHistoryPresentation.Empty;
        try
        {
            // Complete the real native empty-source/model construction before any profile is exposed.
            SetCurrentValue(ItemsSourceProperty, ActionHistoryPresentation.Empty.Rows);
            if (!ReferenceEquals(Selection.Source, ActionHistoryPresentation.Empty.Rows) || SelectedItem is not null)
                throw new InvalidOperationException("The original empty native history source was not received.");
        }
        finally { _outputFrame = null; }
    }

    private bool Current(ActionHistoryPresentation? expected, object? source) =>
        ReferenceEquals(source, DataContext) && ReferenceEquals(expected, Presentation)
        && (expected is null || source is ActionReviewViewModel owner && owner.IsCurrentHistoryPresentation(expected));

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        var expected = Presentation; var source = DataContext;
        base.OnPropertyChanged(change);
        if (change.Property == SelectedItemProperty)
        {
            if (_nativeFailure is null && _outputFrame is null && _contextOutput is null
                && expected is not null && source is ActionReviewViewModel owner && Current(expected, source)
                && ReferenceEquals(ItemsSource, expected.Rows) && ReferenceEquals(Selection.Source, expected.Rows))
                owner.SelectedHistory = SelectedItem as ActionHistoryItem;
            return;
        }
        if (change.Property != PresentationProperty || !Current(expected, source)) return;
        ThrowNativeFailureIfHeld();
        var previous = _outputFrame; _outputFrame = expected ?? ActionHistoryPresentation.Empty;
        try
        {
            SetCurrentValue(ItemsSourceProperty, expected?.Rows ?? ActionHistoryPresentation.Empty.Rows);
            ThrowNativeFailureIfHeld(); // A caught nested native failure is still an owned failed prefix.
            // A real outer DataContext update can still own the pending native source.
            ReconcileCurrent(requireNativeSource: _contextOutput is null);
        }
        catch (Exception error) { ExceptionDispatchInfo.Capture(ReceiveNativeFailure(error)).Throw(); throw; }
        finally { _outputFrame = previous; }
    }

    private void ReconcileCurrent(bool requireNativeSource)
    {
        var expected = Presentation; var source = DataContext;
        if (!Current(expected, source)) return;
        var rows = expected?.Rows ?? ActionHistoryPresentation.Empty.Rows;
        if (!ReferenceEquals(ItemsSource, rows) || !ReferenceEquals(Selection.Source, rows))
        {
            if (requireNativeSource)
                throw new InvalidOperationException("The actual native history source does not match its current returned roster.");
            return; // Original outer native completion has not returned; no completion credit here.
        }
        _outputFrame = expected ?? ActionHistoryPresentation.Empty;
        SelectedItem = expected?.Selected; // One original setter; no dispatcher, drain, retry or old-snapshot replay.
        ThrowNativeFailureIfHeld();
        var after = Presentation; var afterSource = DataContext;
        if (!Current(after, afterSource)) return;
        var actualRows = after?.Rows ?? ActionHistoryPresentation.Empty.Rows;
        if (!ReferenceEquals(ItemsSource, actualRows) || !ReferenceEquals(Selection.Source, actualRows)
            || !ReferenceEquals(SelectedItem, after?.Selected))
            throw new InvalidOperationException("The actual native history selection did not receive the latest returned roster and row.");
    }

    protected override void OnDataContextBeginUpdate()
    {
        ThrowNativeFailureIfHeld();
        if (_contextOutput is not null)
            RefuseContext("The original native history context update is already entered.");
        ContextOutput context;
        try { context = new ContextOutput(_outputFrame); }
        catch (Exception error) { ExceptionDispatchInfo.Capture(ReceiveNativeFailure(error)).Throw(); throw; }
        _contextOutput = context; _outputFrame = Presentation ?? ActionHistoryPresentation.Empty;
        try { base.OnDataContextBeginUpdate(); context.BeginReturned = true; }
        catch (Exception error) { ExceptionDispatchInfo.Capture(ReceiveNativeFailure(error)).Throw(); throw; }
    }

    protected override void OnDataContextEndUpdate()
    {
        var context = _contextOutput;
        if (context is null || !context.BeginReturned || context.EndEntered)
        {
            ThrowNativeFailureIfHeld();
            RefuseContext("The original native history context completion is unavailable or already attempted.");
            return;
        }
        Action originalEnd, reconcile;
        PresentationCleanup cleanup;
        Exception? historical;
        try
        {
            // Prepare the actual callback/collector before reserving its once-only effect.
            originalEnd = base.OnDataContextEndUpdate;
            reconcile = () => ReconcileCurrent(requireNativeSource: true);
            historical = _nativeFailure;
            cleanup = new PresentationCleanup(historical);
        }
        catch (Exception error) { ExceptionDispatchInfo.Capture(ReceiveNativeFailure(error)).Throw(); throw; }
        context.EndEntered = true;
        Exception? returned = null;
        try { originalEnd(); } // Required even after an earlier output failure; no entered cleanup replay.
        catch (Exception error) { returned = error; _nativeFailure ??= error; }
        var retained = _nativeFailure;
        if (retained is not null && !ReferenceEquals(retained, historical))
            cleanup.Attempt(() => ExceptionDispatchInfo.Capture(retained).Throw());
        if (returned is not null && !ReferenceEquals(returned, retained) && !ReferenceEquals(returned, historical))
            cleanup.Attempt(() => ExceptionDispatchInfo.Capture(returned).Throw());
        if (cleanup.FailureCount == 0) cleanup.Attempt(reconcile);
        try
        {
            cleanup.ThrowIfFailed();
            _contextOutput = null; _outputFrame = context.Previous;
        }
        catch (Exception error) { _nativeFailure = error; throw; }
        // On failure the actual frame remains held. StyledElement also retains its update flag;
        // any later native End callback refuses before the already entered base completion.
    }

    private void RefuseContext(string message)
    {
        try
        {
            var error = new InvalidOperationException(message);
            _nativeFailure ??= error; // Retain even if the actual nested caller catches it.
            throw error;
        }
        catch (Exception error) { _nativeFailure ??= error; throw; } // Includes refusal preparation itself.
    }

    private void ThrowNativeFailureIfHeld()
    {
        if (_nativeFailure is { } error) ExceptionDispatchInfo.Capture(error).Throw();
    }

    private Exception ReceiveNativeFailure(Exception error)
    {
        var earlier = _nativeFailure;
        _nativeFailure ??= error; // Raw received FIRST is retained before preparing any optional carrier.
        if (earlier is null || ReferenceEquals(earlier, error)) return error;
        var cleanup = new PresentationCleanup(earlier);
        cleanup.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw());
        try { cleanup.ThrowIfFailed(); }
        catch (Exception outcome) { return _nativeFailure = outcome; }
        return _nativeFailure!;
    }
}

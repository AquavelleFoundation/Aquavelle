// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Assistant.Core;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Avalonia.Presentation;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aquavelle.Presentation.Assistant;

public sealed record AssistantActionViewModel(string Label, string Description, string Availability,
    bool IsAvailable, IAsyncRelayCommand ExecuteCommand, string IconId)
{
    public bool UsesCompanionMark { get; init; }
}

public partial class AssistantPanelViewModel : ObservableObject, IDisposable
{
    private readonly AquavelleAssistant _assistant;
    private readonly Func<CapabilityDescriptor, string> _iconForAction;
    private readonly Func<CapabilityDescriptor, bool> _usesCompanionMarkForAction;
    private long _revision = -1;
    private bool _disposed;
    private bool _stopping;
    private bool _stopInitiated;
    private readonly OperationAdmission _operations = new(4);
    public Exception? OperationFailure { get; private set; }
    public Action<Exception>? OperationDiagnostic { get; set; }
    private void RecordOperationFailure(Exception error)
    { OperationFailure ??= error; OperationDiagnostic?.Invoke(error); }
    public void SealInteractiveAdmission()
    {
        var failures = new PresentationCleanup();
        SealInteractiveAdmission(failures);
        failures.ThrowIfFailed();
    }
    private void SealInteractiveAdmission(PresentationCleanup failures)
    {
        if (!_stopping)
        {
            _stopping = true;
            failures.Attempt(() => _searchPresentation.TryBegin(this, out _)); // Invalidate before borrowed cleanup/cancellation.
            if (_rowsPublisher is { } publisher) failures.Attempt(() => publisher.Retire(null, failures));
        }
        _operations.CloseAdmission();
    }
    public Task BeginStop(PresentationCleanup failures)
    {
        SealInteractiveAdmission(failures);
        if (_stopInitiated) return _operations.CloseAdmission();
        _stopInitiated = true;
        var settled = _operations.CloseAdmission();
        failures.Attempt(_assistant.Cancel);
        return settled;
    }
    private string _searchText = string.Empty;
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (EqualityComparer<string>.Default.Equals(_searchText, value)) return;
            PublishActionInput((stamp, publishRows) =>
            {
                OnPropertyChanging(nameof(SearchText));
                if (!InputCurrent(stamp)) return;
                _searchText = value; // Original raw UTF-16 input; no normalization/composition interception.
                RefreshAvailabilityCore(stamp, publishRows); // Original generated Changed hook position.
                if (InputCurrent(stamp)) OnPropertyChanged(nameof(SearchText));
            });
        }
    }

    // Only privately created arrays enter this wrapper; neither caller list nor raw array escapes.
    internal sealed class ActionRows
    {
        internal ActionRows(AssistantActionViewModel[] privateItems) => Items = Array.AsReadOnly(privateItems);
        internal static readonly ActionRows Empty = new([]);
        internal IReadOnlyList<AssistantActionViewModel> Items { get; }
    }
    private sealed record SearchPresentation(string ValidationMessage, ActionRows Rows);
    private readonly SourceSerializedObservablePublication<SearchPresentation> _searchPresentation;

    // Finite adapter for this original tuple publisher. The shared receivers own commands/children/cleanup.
    internal sealed class ActionRowsPublisher(Action<object> before, Action<object> complete,
        Action<object?, PresentationCleanup> retire, Func<bool> cleanupHeld)
    {
        internal void Before(object stamp) => before(stamp);
        internal void Complete(object stamp) => complete(stamp);
        internal void Retire(object? turn, PresentationCleanup failures) => retire(turn, failures);
        internal bool IsCleanupHeld => cleanupHeld();
    }
    private ActionRowsPublisher? _rowsPublisher;
    private object? BeginActionInput() => _searchPresentation.TryBegin(this, out var stamp) ? stamp : null;
    private bool InputCurrent(object? stamp) => _searchPresentation.IsCurrent(this, stamp);
    internal bool OwnsActionRowsPublisher(ActionRowsPublisher publisher, object stamp) =>
        !_disposed && !_stopping && ReferenceEquals(_rowsPublisher, publisher) && InputCurrent(stamp);

    internal object? SelectActionRowsPublisher(ActionRowsPublisher publisher)
    {
        if (_disposed || _stopping) return null;
        var stamp = BeginActionInput();
        if (stamp is null) return null;
        var previous = _rowsPublisher;
        var failures = new PresentationCleanup();
        if (previous is not null) failures.Attempt(() => previous.Retire(null, failures));
        var held = false;
        if (previous is not null) failures.Attempt(() => held = previous.IsCleanupHeld);
        if (failures.FailureCount != 0 || held || !InputCurrent(stamp))
        { failures.ThrowIfFailed(); return null; }
        _rowsPublisher = publisher;
        return stamp;
    }
    internal void ReleaseActionRowsPublisher(ActionRowsPublisher publisher, PresentationCleanup failures)
    {
        if (!ReferenceEquals(_rowsPublisher, publisher)) return;
        var stamp = BeginActionInput();
        var count = failures.FailureCount;
        publisher.Retire(null, failures);
        if (InputCurrent(stamp) && ReferenceEquals(_rowsPublisher, publisher)
            && !publisher.IsCleanupHeld && failures.FailureCount == count) _rowsPublisher = null;
    }
    internal ActionRows? ReadActionRows(ActionRowsPublisher publisher, object stamp) =>
        OwnsActionRowsPublisher(publisher, stamp) ? _searchPresentation.Read().Value.Rows : null;

    private void PublishActionInput(Action<object, Action> original)
    {
        var stamp = BeginActionInput();
        if (stamp is null) return;
        var publisher = _rowsPublisher;
        var failures = new PresentationCleanup();
        var projectionAttempted = false;
        void PublishCommittedRows()
        {
            if (projectionAttempted || publisher is null || !OwnsActionRowsPublisher(publisher, stamp)) return;
            projectionAttempted = true; // This exact source turn calls its retained receiver at most once.
            publisher.Complete(stamp);
        }
        try
        {
            if (!_disposed && !_stopping && publisher is not null)
                failures.Attempt(() => publisher.Before(stamp));
            // A refused UI projection cannot erase the original model input; a newer input can supersede it.
            if (InputCurrent(stamp)) failures.Attempt(() => original(stamp, PublishCommittedRows));
        }
        finally
        {
            if (failures.FailureCount == 0 && publisher is not null && OwnsActionRowsPublisher(publisher, stamp))
                failures.Attempt(PublishCommittedRows);
            else if (!_disposed && !_stopping && publisher is not null
                && ReferenceEquals(_rowsPublisher, publisher))
                failures.Attempt(() => publisher.Retire(stamp, failures));
        }
        failures.ThrowIfFailed();
    }

    public string SearchValidationMessage
    {
        get => _searchPresentation.Read().Value.ValidationMessage;
        set
        {
            if (EqualityComparer<string>.Default.Equals(SearchValidationMessage, value)) return;
            PublishActionInput((stamp, publishRows) => _searchPresentation.TryPublish(this, stamp,
                current => current with { ValidationMessage = value }, [nameof(SearchValidationMessage)],
                () => InputCurrent(stamp), (_, _) => false,
                name => OnPropertyChanging(name), SearchPresentationChanged(() => InputCurrent(stamp), publishRows)));
        }
    }
    [ObservableProperty] private string _statusMessage = Aquavelle.Presentation.Localization.PresentationText.Get("shared.choose.a.local.action.nothing.runs.until.you.choose.it");
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private AssistantState _state;
    [ObservableProperty] private string? _destination;
    public IReadOnlyList<AssistantActionViewModel> Actions
    {
        get => _searchPresentation.Read().Value.Rows.Items;
        set
        {
            if (ReferenceEquals(Actions, value)) return; // Already-owned self-assignment remains a true no-op.
            ArgumentNullException.ThrowIfNull(value);
            PublishActionInput((stamp, publishRows) => _searchPresentation.TryPublish(this, stamp, current =>
            {
                var count = value.Count; // Original input Count/index reads are borrowed, not trusted aliases.
                if (!InputCurrent(stamp)) return current;
                var privateItems = new AssistantActionViewModel[count];
                for (var index = 0; index < count; index++)
                {
                    if (!InputCurrent(stamp)) return current;
                    var item = value[index];
                    if (!InputCurrent(stamp)) return current;
                    privateItems[index] = item;
                }
                return current with { Rows = count == 0 ? ActionRows.Empty : new ActionRows(privateItems) };
            }, [nameof(Actions)], () => InputCurrent(stamp),
                (before, after) => ReferenceEquals(before.Rows, after.Rows),
                name => OnPropertyChanging(name), SearchPresentationChanged(() => InputCurrent(stamp), publishRows)));
        }
    }
    public bool HasSearchValidation => SearchValidationMessage.Length != 0;
    public bool HasNoMatches => !HasSearchValidation && Actions.Count == 0;
    public long Revision => _revision;
    public event EventHandler? StateChanged;

    public AssistantPanelViewModel(AquavelleAssistant assistant, Func<CapabilityDescriptor, string>? iconForAction = null)
        : this(assistant, iconForAction, null) { }

    public AssistantPanelViewModel(AquavelleAssistant assistant, Func<CapabilityDescriptor, string>? iconForAction,
        Func<CapabilityDescriptor, bool>? usesCompanionMarkForAction)
    {
        _searchPresentation = new(this, new SearchPresentation(string.Empty, ActionRows.Empty), maximumPropertyNames: 2);
        _assistant = assistant;
        _iconForAction = iconForAction ?? (_ => "check");
        _usesCompanionMarkForAction = usesCompanionMarkForAction ?? (_ => false);
        assistant.SnapshotChanged += OnSnapshotChanged;
        Apply(assistant.Snapshot);
    }

    public void RefreshAvailability()
    {
        if (_disposed || _stopping) return;
        PublishActionInput(RefreshAvailabilityCore);
    }

    private void RefreshAvailabilityCore(object stamp, Action publishRows)
    {
        if (_disposed || _stopping || !InputCurrent(stamp)) return;
        var query = SearchText;
        var revision = _revision;
        var running = IsRunning;
        bool Current() => !_disposed && !_stopping && _revision == revision && IsRunning == running
            && string.Equals(SearchText, query, StringComparison.Ordinal) && _searchPresentation.IsCurrent(this, stamp);

        var searchStatus = _assistant.TrySearch(query, out var matches);
        if (!Current()) return;
        var validation = searchStatus == Innvt.Framework.Core.Capabilities.CapabilitySearchStatus.Accepted
            ? string.Empty
            : Aquavelle.Presentation.Localization.PresentationText.Format("shared.search.invalid.or.over.limit.input.kept",
                Innvt.Framework.Core.Capabilities.CapabilityRegistry.MaximumSearchGraphemes,
                Innvt.Framework.Core.Capabilities.CapabilityRegistry.MaximumSearchUtf8Bytes);
        if (!Current()) return;
        var actions = new List<AssistantActionViewModel>(matches.Count);
        foreach (var descriptor in matches)
        {
            if (!Current()) return;
            var availability = _assistant.GetAvailability(descriptor.Id);
            if (!Current()) return;
            var reason = availability.Reason ?? Aquavelle.Presentation.Localization.PresentationText.Get("shared.available.on.this.device");
            if (!Current()) return;
            var icon = _iconForAction(descriptor);
            if (!Current()) return;
            var usesMark = _usesCompanionMarkForAction(descriptor);
            if (!Current()) return;
            actions.Add(new AssistantActionViewModel(descriptor.Label, descriptor.Description, reason,
                availability.IsAvailable && !running, new AsyncRelayCommand(() => ExecuteAsync(descriptor.Id)), icon)
                { UsesCompanionMark = usesMark });
        }
        var prepared = actions.Count == 0 ? ActionRows.Empty : new ActionRows(actions.ToArray());
        if (!Current()) return;
        var received = _searchPresentation.Read();
        var entry = received.Value;
        bool OriginalEntry() => Current() && _searchPresentation.IsCurrentValue(this, received);
        var sameValidation = EqualityComparer<string>.Default.Equals(entry.ValidationMessage, validation);
        if (!OriginalEntry()) return;
        var sameActions = ReferenceEquals(entry.Rows, prepared);
        if (!OriginalEntry()) return;
        var properties = new List<string>(2);
        if (!sameValidation) properties.Add(nameof(SearchValidationMessage));
        if (!sameActions) properties.Add(nameof(Actions));
        if (properties.Count != 0)
            _searchPresentation.TryPublish(this, stamp,
                current => current with
                {
                    ValidationMessage = sameValidation ? current.ValidationMessage : validation,
                    Rows = sameActions ? current.Rows : prepared
                }, properties, Current, (_, _) => false,
                name => OnPropertyChanging(name), SearchPresentationChanged(Current, publishRows));
        if (!Current()) return;
        OnPropertyChanged(nameof(HasSearchValidation));
        if (!Current()) return;
        OnPropertyChanged(nameof(HasNoMatches));
    }

    private Action<string> SearchPresentationChanged(Func<bool> current, Action publishRows)
    {
        var notifiedBindings = false;
        return name =>
        {
            if (!current()) return;
            if (!notifiedBindings)
            {
                notifiedBindings = true;
                // Build only the committed immutable tuple, before ordinary binding/observer notices.
                publishRows();
                if (!current()) return;
                OnPropertyChanged(string.Empty);
            }
            if (current()) OnPropertyChanged(name);
        };
    }

    private Task ExecuteAsync(string id)
    {
        if (_disposed || _stopping) return Task.CompletedTask;
        if (!_operations.TryReserve(out var reservation))
        {
            StatusMessage = Aquavelle.Presentation.Localization.PresentationText.Get(IsRunning
                ? "shared.working.on.your.selected.local.action" : "shared.choose.a.local.action.nothing.runs.until.you.choose.it");
            return Task.CompletedTask;
        }
        Task actual;
        try { actual = ExecuteCoreAsync(id); }
        catch { reservation.AbandonBeforeTask(); throw; }
        try { reservation.Bind(actual); }
        catch (Exception error)
        {
            var failures = new PresentationCleanup(error);
            failures.Attempt(() => RecordOperationFailure(error));
            return ObserveFailureAsync(actual, failures);
        }
        return actual;
    }
    private static async Task ObserveFailureAsync(Task actual, PresentationCleanup failures)
    {
        try { await actual; }
        catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        failures.ThrowIfFailed();
    }
    private async Task ExecuteCoreAsync(string id)
    {
        if (_disposed || _stopping) return;
        try
        {
            var result = await _assistant.ExecuteAsync(id);
            if (!_disposed && !_stopping && result.Status == AssistantResultStatus.Busy) StatusMessage = result.Message;
        }
        catch (ObjectDisposedException) when (_disposed || _stopping) { }
    }

    [RelayCommand]
    private void Cancel() { if (!_disposed && !_stopping) _assistant.Cancel(); }

    private void OnSnapshotChanged(object? sender, AssistantSnapshotChangedEventArgs args)
        => Dispatcher.UIThread.Post(() => Apply(args.Snapshot));

    private void Apply(AssistantSnapshot snapshot)
    {
        if (_disposed || _stopping || snapshot.Revision <= _revision) return;
        PublishActionInput((stamp, _) =>
        {
            if (!InputCurrent(stamp) || snapshot.Revision <= _revision) return;
            _revision = snapshot.Revision;
            // Query/output reentry does not supersede this actual accepted snapshot.
            // Only a newer snapshot or original lifetime closure owns the remaining fields.
            bool CurrentSnapshot() => !_disposed && !_stopping && _revision == snapshot.Revision;
            State = snapshot.State;
            if (!CurrentSnapshot()) return;
            Destination = snapshot.LastResult?.Destination;
            if (!CurrentSnapshot()) return;
            IsRunning = snapshot.IsRunning;
            if (!CurrentSnapshot()) return;
            StatusMessage = snapshot.IsRunning ? Aquavelle.Presentation.Localization.PresentationText.Get("shared.working.on.your.selected.local.action")
                : snapshot.LastResult?.Message ?? Aquavelle.Presentation.Localization.PresentationText.Get("shared.choose.a.local.action.nothing.runs.until.you.choose.it");
            if (!CurrentSnapshot()) return;
            // Original Apply boundary: refresh the latest raw query after all original fields.
            // This fresh source turn retires interim rows prepared against the old IsRunning value.
            RefreshAvailability();
            if (CurrentSnapshot()) StateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var failures = new PresentationCleanup();
        SealInteractiveAdmission(failures);
        failures.Attempt(() => _assistant.SnapshotChanged -= OnSnapshotChanged);
        failures.Attempt(_assistant.Dispose);
        failures.ThrowIfFailed();
    }
}

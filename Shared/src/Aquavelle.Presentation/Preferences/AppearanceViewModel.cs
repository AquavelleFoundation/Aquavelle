// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Innvt.Framework.Core.Lifetime;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Core.Presentation;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Avalonia.Controls;

namespace Aquavelle.Presentation.Preferences;

public partial class AppearanceViewModel : ObservableObject, IDisposable
{
    private readonly IPresentationPreferenceStore _store;
    private readonly IVisualEnvironment _environment;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private bool _loading = true;
    private bool _canPersist = true;
    private bool _disposed;
    private bool _stopping;
    private bool _saveDirty;
    private bool _saveRunning;
    private bool _saveRetiring;
    private PresentationPreferences? _savedPreferences;
    private long _selectionRevision;
    private long _sessionOnlyRevision = -1;
    public Exception? PersistenceFailure { get; private set; }
    public PresentationPreferenceCleanupException? CleanupFailure { get; private set; }
    private PresentationPreferences CurrentPreferences => new(Appearance, Material, ReduceMotion, ShowCompanion);
    public bool HasUnresolvedPreferences => CleanupFailure is not null || IsLoading || _saveRunning
        || (CurrentPreferences != _savedPreferences && _sessionOnlyRevision != _selectionRevision);

    public FormRecoveryBannerProjection RecoveryBannerProjection => FormRecoveryPresentationMapper.Project(
        hasSavedBaseline: _savedPreferences is not null,
        completion: CleanupFailure is not null || PersistenceFailure is not null
            ? FormRecoveryCompletion.HeldUnknown
            : HasUnresolvedPreferences
                ? FormRecoveryCompletion.CurrentObservation
                : FormRecoveryCompletion.CurrentCheckpoint,
        hasUnresolvedUnknown: CleanupFailure is not null || PersistenceFailure is not null,
        isWorking: IsLoading || _saveRunning,
        keepEditingSelected: !HasUnresolvedPreferences && _sessionOnlyRevision == _selectionRevision);
    [RelayCommand] private void AcceptSessionOnly()
    {
        if (_disposed || _stopping || IsLoading || _saveRunning || _saveRetiring || CleanupFailure is not null) return;
        // Explicit resolution for these exact values, never evidence of a successful preference write.
        _sessionOnlyRevision = _selectionRevision;
        SaveMessage = Aquavelle.Presentation.Localization.PresentationText.Get("shared.appearance.session.only.accepted");
        OnPropertyChanged(nameof(HasUnresolvedPreferences));
    }
    private Task _saveTask = Task.CompletedTask;
    private Task _saveObserver = Task.CompletedTask;
    private PresentationPreferences? _sealedPendingSavePreferences;
    private Func<CancellationToken, Task>? _sealedPendingSave;
    private bool _sealedPendingSaveRefused;
    private Func<CancellationToken, Task>? _originalCoalescerSave;
    private Func<CancellationToken, Task>? _saveTaskCapture, _saveObserverCapture, _coalescerTaskCapture;
    private AppearanceSaveSetup? _enteredSaveSetup;
    private int _enteredSaveSetups;
    // This is only the actual synchronous setup/publication borrow. Its signal is
    // never an original producer/full/required-return Task or an outcome receipt.
    private sealed class AppearanceSaveSetup(AppearanceSaveSetup? previous)
    {
        internal AppearanceSaveSetup? Previous { get; } = previous;
        internal TaskCompletionSource Returned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task? Full, AdmissionReturn, Observer;
        internal Exception? Failure;
    }
    private object _appearanceInput = new();
    private object _appearanceFeedback = new();
    public Task? OriginalCoalescedSaveTask { get; private set; }
    public event EventHandler? OriginalCoalescedSaveTaskRetained;
    public event EventHandler? InteractiveAdmissionSealed;
    private bool _inputSealNotified;
    private readonly OperationAdmission _initialization = new(2);
    private readonly OperationAdmission _saves = new(1);
    public Exception? OperationFailure { get; private set; }
    public Exception? CaptureDiagnosticFailure { get; private set; }
    public Action<Exception>? OperationDiagnostic { get; set; }
    private void RecordOperationFailure(Exception error)
    { OperationFailure ??= error; OperationDiagnostic?.Invoke(error); }
    private Task StartOwned(OperationAdmission admission, Func<Task> producer, Func<CancellationToken, Task>? firstSave = null)
    {
        if (!admission.TryReserve(out var reservation))
        {
            var warning = Aquavelle.Presentation.Localization.PresentationText.Get("shared.appearance.changed.for.this.session.we.could.not.save.it.on.this.device");
            if (ReferenceEquals(admission, _saves))
            {
                _saveRunning = false; // Retain the dirty bit; refusal cannot mean a successful save.
                RecordOperationFailure(new InvalidOperationException(warning));
            }
            if (!_stopping && !_disposed) SaveMessage = warning;
            return Task.CompletedTask;
        }
        Task actual;
        try { actual = producer(); }
        catch { reservation.AbandonBeforeTask(); throw; }
        if (ReferenceEquals(admission, _saves))
        {
            OriginalCoalescedSaveTask = actual; _coalescerTaskCapture = firstSave;
            if (_enteredSaveSetup is { } setup) setup.Full = actual;
        }
        try
        {
            // Bind this already-returned producer once even if later reporting fails.
            // Direct Product/setup retention preceded this original admission call.
            reservation.Bind(actual);
            if (firstSave is not null && _store is IAppearancePendingSaveCapture captured)
                captured.RetainOriginalCoalescedTask(firstSave, actual); // Exact received producer BEFORE any borrowed event.
            if (ReferenceEquals(admission, _saves)) OriginalCoalescedSaveTaskRetained?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception error)
        {
            var failures = new PresentationCleanup(error);
            if (firstSave is not null && _store is IAppearancePendingSaveCapture captured)
                failures.Attempt(() => captured.RetainOriginalCoalescedFailure(firstSave, error));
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
    public void SealInteractiveAdmission()
    {
        _stopping = true;
        var cleanup = new PresentationCleanup();
        if (!_inputSealNotified && (_saveRunning || _saveRetiring) && _saveDirty && _canPersist)
        {
            // The original admitted coalescer owns this queued tuple. Later generated setters
            // can still change backing fields, but those edits must never enter its drain.
            var queued = CurrentPreferences;
            _sealedPendingSavePreferences = queued;
            if (_store is IAppearancePendingSaveCapture capture)
            {
                _sealedPendingSaveRefused = true; // A failed/refused capture never falls through to a later store call.
                cleanup.Attempt(() =>
                {
                    if (capture.TryCapturePendingAppearanceSave(queued, _originalCoalescerSave, out var original))
                    { _sealedPendingSave = original; _sealedPendingSaveRefused = false; }
                });
            }
        }
        cleanup.Attempt(() => _initialization.CloseAdmission());
        cleanup.Attempt(() => _saves.CloseAdmission());
        if (!_inputSealNotified)
        {
            _inputSealNotified = true;
            cleanup.Attempt(() => InteractiveAdmissionSealed?.Invoke(this, EventArgs.Empty));
        }
        cleanup.ThrowIfFailed();
    }
    public Task BeginStop()
    {
        SealInteractiveAdmission();
        // Accepted saves keep their live token. Physical disposal cancels only after this join.
        return JoinOriginalAppearanceStopAsync(_enteredSaveSetup, _initialization.CloseAdmission(), _saves.CloseAdmission());
    }
    private async Task JoinOriginalAppearanceStopAsync(AppearanceSaveSetup? enteredSetup, Task initialization, Task saves)
    {
        // A borrowed retained-event callback can request stop before StartOwned's
        // wrapper/Shared observer have returned. Wait only for that real setup
        // stack to exit; the signal supplies no save/cleanup/outcome evidence.
        for (var setup = enteredSetup; setup is not null; setup = setup.Previous) await setup.Returned.Task;
        await Task.WhenAll(initialization, saves); // Existing admission settlement, not success.
        var actual = new List<(Task ActualTask, Exception? OriginalHandledFailure)>
        { (_saveTask, null), (_saveObserver, null), (OriginalCoalescedSaveTask ?? Task.CompletedTask, null) };
        for (var setup = enteredSetup; setup is not null; setup = setup.Previous)
        {
            if (setup.Full is { } full) actual.Add((full, null));
            if (setup.AdmissionReturn is { } admission) actual.Add((admission, null));
            if (setup.Observer is { } observer) actual.Add((observer, null));
        }
        if (_store is IAppearancePendingSaveCapture capture) actual.AddRange(capture.CaptureOriginalAppearanceStopTasks());
        // All exact Tasks settle, including raw children whose original parent
        // already handled the received failure. Roles never substitute new Tasks.
        var groups = actual.GroupBy(item => item.ActualTask).ToArray();
        var joined = Task.WhenAll(groups.Select(group => group.Key));
        try { await joined; }
        catch { _ = joined.Exception; } // Raw failures are retained/propagated by their actual roles below.
        var failures = new PresentationCleanup();
        var returnedFailures = new List<Exception>();
        foreach (var group in groups)
        {
            try { group.Key.GetAwaiter().GetResult(); } // Actual joined return, never IsCompleted-alone permission.
            catch (Exception original)
            {
                // Suppress only this exact awaited failure when EVERY occurrence
                // is a raw child handled by the original Persist catch. Full,
                // admission and Shared observer roles always propagate errors.
                if (group.All(item => ReferenceEquals(item.OriginalHandledFailure, original))) continue;
                if (group.Key.Exception is { } aggregate)
                    foreach (var error in aggregate.InnerExceptions)
                    { returnedFailures.Add(error); failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
                else
                { returnedFailures.Add(original); failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(original).Throw()); }
            }
        }
        for (var setup = enteredSetup; setup is not null; setup = setup.Previous)
            if (setup.Failure is { } error && !returnedFailures.Any(returned => ReferenceEquals(returned, error)))
                failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
        failures.ThrowIfFailed();
    }

    public AppearanceMode[] AppearanceChoices { get; } = Enum.GetValues<AppearanceMode>();
    public MaterialMode[] MaterialChoices { get; } = Enum.GetValues<MaterialMode>();
    [ObservableProperty] private AppearanceMode _appearance;
    [ObservableProperty] private MaterialMode _material = MaterialMode.Glass;
    [ObservableProperty] private bool _reduceMotion;
    [ObservableProperty] private bool _showCompanion = true;
    [ObservableProperty] private string _saveMessage = Aquavelle.Presentation.Localization.PresentationText.Get("shared.opening.appearance.preferences");
    [ObservableProperty] private bool _isLoading = true;

    private PresentationEffectState EffectiveEffects
    {
        get
        {
            var system = _environment.Snapshot;
            var observationPending = !system.IsObservationCurrent;
            return PresentationEffectPolicy.Resolve(new(IsLoading || observationPending, ReduceMotion,
                Material == MaterialMode.Solid || observationPending,
                system.ReduceMotion, system.ReduceTransparency, system.HighContrast, system.IsActive));
        }
    }
    public bool EffectiveReduceMotion => EffectiveEffects.ReduceMotion;
    public bool EffectiveSolid => EffectiveEffects.SolidSurface;
    public bool IsActive => _environment.Snapshot.IsActive;
    public bool IsHighContrast => _environment.Snapshot.HighContrast;
    public string SystemGuidance => string.IsNullOrWhiteSpace(_environment.Snapshot.Description)
        ? Aquavelle.Presentation.Localization.PresentationText.Get("shared.effects.unavailable") : _environment.Snapshot.Description;
    public event EventHandler? EffectsChanged;

    public AppearanceViewModel(IPresentationPreferenceStore store, IVisualEnvironment environment)
    {
        _store = store;
        _environment = environment;
        _environment.Changed += OnEnvironmentChanged;
    }

    [RelayCommand]
    public Task InitializeAsync() => _disposed || _stopping ? Task.CompletedTask
        : StartOwned(_initialization, InitializeCoreAsync);
    private async Task InitializeCoreAsync()
    {
        if (_disposed || _stopping) return;
        try
        {
            var value = await _store.LoadAsync(_lifetime.Token);
            if (_disposed || _stopping) return;
            _savedPreferences = value;
            if (!PublishWhileAlive(() => Appearance = value.Appearance)) return;
            if (!PublishWhileAlive(() => Material = value.Material)) return;
            if (!PublishWhileAlive(() => ReduceMotion = value.ReduceMotion)) return;
            if (!PublishWhileAlive(() => ShowCompanion = value.ShowCompanion)) return;
            PublishWhileAlive(() => SaveMessage = Aquavelle.Presentation.Localization.PresentationText.Get("shared.appearance.stays.on.this.device"));
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (PresentationPreferenceCleanupException error)
        {
            RetainCleanupFailure(error);
            throw;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            if (_disposed || _stopping) return;
            _canPersist = false;
            PersistenceFailure ??= error;
            SaveMessage = Aquavelle.Presentation.Localization.PresentationText.Get("shared.your.appearance.file.could.not.be.read.and.has.been.kept.changes.apply");
        }
        finally
        {
            if (!_disposed && !_stopping)
            {
                _loading = false;
                IsLoading = false;
                Apply();
                OnPropertyChanged(nameof(HasUnresolvedPreferences));
            }
        }
    }

    partial void OnAppearanceChanging(AppearanceMode value) => _appearanceInput = new();
    partial void OnMaterialChanging(MaterialMode value) => _appearanceInput = new();
    partial void OnReduceMotionChanging(bool value) => _appearanceInput = new();
    partial void OnShowCompanionChanging(bool value) => _appearanceInput = new();
    partial void OnSaveMessageChanging(string value) => _appearanceFeedback = new();
    partial void OnSaveMessageChanged(string value) => _appearanceFeedback = new();
    partial void OnAppearanceChanged(AppearanceMode value) => Changed();
    partial void OnMaterialChanged(MaterialMode value) => Changed();
    partial void OnReduceMotionChanged(bool value) => Changed();
    partial void OnShowCompanionChanged(bool value) => Changed();

    private void Changed()
    {
        if (_disposed || _stopping) return;
        if (!_loading) { _selectionRevision++; _sessionOnlyRevision = -1; }
        Apply();
        if (!_loading && !_stopping && !_disposed)
        {
            _saveDirty = true;
            OnPropertyChanged(nameof(HasUnresolvedPreferences));
            // No-persistence state still applies local choices, but must not create
            // another empty coalescer. Existing entered Tasks/failures stay owned;
            // this is not a no-effect/retirement acknowledgement.
            if (_disposed || _stopping || !_canPersist || _saveRunning || _saveRetiring) return;
            // Bound the actual synchronous publication stack even for a plain legacy
            // store. Native submissions additionally hold their own C16 ticket.
            if (_enteredSaveSetups == 16) { PublishAppearanceCapacity(); return; }
            var preparedValue = CurrentPreferences;
            var capture = _store as IAppearancePendingSaveCapture;
            Func<CancellationToken, Task>? firstSave = null;
            try
            {
                if (capture is not null && !capture.TryCapturePendingAppearanceSave(preparedValue, null, out firstSave))
                { PublishAppearanceCapacity(); return; }
            }
            catch (Exception error)
            {
                // No producer Task was entered. The bridge keeps its actual attempted
                // receiver/ticket/FIRST; raw editing is still available in this screen.
                PersistenceFailure ??= error; OperationFailure ??= error;
                try { RecordOperationFailure(error); }
                catch (Exception diagnostic) { CaptureDiagnosticFailure ??= diagnostic; }
                PublishAppearanceFeedback("shared.appearance.changed.for.this.session.we.could.not.save.it.on.this.device");
                return;
            }
            if (_disposed || _stopping) return; // An attempted prepared prefix stays owned; never replay it after seal.
            // Capture admission preceded this actual setup receiver construction.
            AppearanceSaveSetup setup;
            try { setup = new(_enteredSaveSetup); }
            catch (Exception error)
            {
                var failures = new PresentationCleanup(error); OperationFailure ??= error;
                if (firstSave is not null) failures.Attempt(() => capture!.RetainOriginalCoalescedFailure(firstSave, error));
                failures.ThrowIfFailed();
                throw; // Constructed submission remains caller-retained; no signal/Task was invented.
            }
            _enteredSaveSetup = setup; _enteredSaveSetups++;
            try
            {
                _originalCoalescerSave = firstSave;
                _saveRunning = true;
                if (firstSave is not null) capture!.BeginOriginalCoalescedAdmission(firstSave);
                Task actual;
                try { actual = StartOwned(_saves, () => SavePendingAsync(firstSave, preparedValue), firstSave); }
                catch { _saveRunning = false; throw; }
                setup.AdmissionReturn = actual; // Actual return BEFORE a fallible port report.
                if (firstSave is null || ReferenceEquals(_originalCoalescerSave, firstSave))
                { _saveTask = actual; _saveTaskCapture = firstSave; }
                if (firstSave is not null) capture!.RetainOriginalCoalescedAdmission(firstSave, actual);
                if (firstSave is not null) capture!.BeginOriginalCoalescedObservation(firstSave);
                var observer = ObserveSaveAsync(actual, firstSave);
                setup.Observer = observer; // Same original child, before any later bookkeeping callback.
                if (firstSave is null || ReferenceEquals(_originalCoalescerSave, firstSave))
                { _saveObserver = observer; _saveObserverCapture = firstSave; }
                if (firstSave is not null) capture!.RetainOriginalCoalescedObservation(firstSave, observer);
            }
            catch (Exception error)
            {
                var failures = new PresentationCleanup(error);
                if (firstSave is not null) failures.Attempt(() => capture!.RetainOriginalCoalescedFailure(firstSave, error));
                OperationFailure ??= error;
                try { failures.ThrowIfFailed(); }
                catch (Exception original) { setup.Failure = original; throw; }
            }
            finally
            {
                _enteredSaveSetup = setup.Previous; _enteredSaveSetups--;
                setup.Returned.TrySetResult(); // Actual setup exit only; never FormRecovery return facts.
            }
        }
    }

    private void Apply()
    {
        if (_disposed || _stopping) return;
        if (Application.Current is { } application)
            application.RequestedThemeVariant = Appearance switch
            {
                AppearanceMode.Light => ThemeVariant.Light,
                AppearanceMode.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
        if (!PublishWhileAlive(() => OnPropertyChanged(nameof(EffectiveReduceMotion)))) return;
        if (!PublishWhileAlive(() => OnPropertyChanged(nameof(EffectiveSolid)))) return;
        if (!PublishWhileAlive(() => OnPropertyChanged(nameof(IsActive)))) return;
        if (!PublishWhileAlive(() => OnPropertyChanged(nameof(IsHighContrast)))) return;
        if (!PublishWhileAlive(() => OnPropertyChanged(nameof(SystemGuidance)))) return;
        EffectsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task SavePendingAsync(Func<CancellationToken, Task>? firstSave, PresentationPreferences firstValue)
    {
        var retirementNotificationEntered = false;
        var originalFirst = firstSave;
        try
        {
            while (true)
            {
                while (_saveDirty)
                {
                    _saveDirty = false;
                    if (!await PersistAsync(firstSave, firstValue, originalFirst))
                    {
                        // A real capacity refusal is not a baseline or a reason to loop/resend.
                        // Newer callback dirty input remains; this original full Task still owns the notice tail.
                        _saveRetiring = true; _saveRunning = false; retirementNotificationEntered = true;
                        try { OnPropertyChanged(nameof(HasUnresolvedPreferences)); }
                        finally { _saveRetiring = false; }
                        return;
                    }
                    firstSave = null;
                }
                // The clean value can be observed, but this original Task still owns admission.
                // Edits made by that observer belong to this same coalescer, including a seal's queued tuple.
                _saveRetiring = true;
                _saveRunning = false;
                retirementNotificationEntered = true;
                try { OnPropertyChanged(nameof(HasUnresolvedPreferences)); }
                finally { _saveRetiring = false; }
                if (!_saveDirty) return;
                _saveRunning = true;
                retirementNotificationEntered = false;
            }
        }
        catch (Exception first)
        {
            var failures = new PresentationCleanup(first);
            _saveRunning = false;
            if (!retirementNotificationEntered)
            {
                _saveRetiring = true;
                try { failures.Attempt(() => OnPropertyChanged(nameof(HasUnresolvedPreferences))); }
                finally { _saveRetiring = false; }
            }
            // A genuine failed observer/body holds later dirty input; it never starts a replacement producer.
            failures.ThrowIfFailed();
        }
        finally { _saveRetiring = false; _saveRunning = false; }
    }
    private async Task ObserveSaveAsync(Task actual, Func<CancellationToken, Task>? firstSave)
    {
        try { await actual; }
        catch (Exception error)
        {
            // Preserve the actual returned admission/error graph BEFORE a later
            // borrowed diagnostic can fail. This observer remains a distinct child.
            if (firstSave is not null && _store is IAppearancePendingSaveCapture captured)
                captured.RetainOriginalCoalescedFailure(firstSave, error);
            RecordOperationFailure(error);
        }
    }
    private async Task<bool> PersistAsync(Func<CancellationToken, Task>? firstSave, PresentationPreferences firstValue,
        Func<CancellationToken, Task>? originalFirst)
    {
        if (!_canPersist || _lifetime.IsCancellationRequested) return true;
        Func<CancellationToken, Task>? enteredCapture = null;
        try
        {
            await _saveGate.WaitAsync(_lifetime.Token);
            try
            {
                // Capture after waiting so rapid changes cannot leave an older selection on disk.
                var value = firstSave is not null ? firstValue : _stopping && _sealedPendingSavePreferences is { } queued
                    ? queued : new PresentationPreferences(Appearance, Material, ReduceMotion, ShowCompanion);
                var captured = firstSave;
                if (captured is null && _stopping)
                {
                    if (_sealedPendingSaveRefused) return false;
                    captured = _sealedPendingSave;
                }
                if (captured is null && _store is IAppearancePendingSaveCapture capture)
                {
                    if (!capture.TryCapturePendingAppearanceSave(value, originalFirst, out captured))
                    { PublishAppearanceCapacity(); return false; }
                }
                if (captured is not null) { enteredCapture = captured; await captured(_lifetime.Token); }
                else await _store.SaveAsync(value, _lifetime.Token);
                _savedPreferences = value; // Exact original backing ACK before borrowed notices; not session-only acceptance.
                if (captured is not null && _store is IAppearancePendingSaveCapture acknowledgement)
                    acknowledgement.AcknowledgeOriginalSavedPreferences(captured, value);
                OnPropertyChanged(nameof(HasUnresolvedPreferences));
                if (!_disposed && !_stopping) SaveMessage = Aquavelle.Presentation.Localization.PresentationText.Get("shared.appearance.saved.on.this.device");
            }
            finally { _saveGate.Release(); }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (PresentationPreferenceCleanupException error)
        {
            RetainCleanupFailure(error);
            throw;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            PersistenceFailure ??= error;
            if (enteredCapture is not null && _store is IAppearancePendingSaveCapture captured)
            {
                try { captured.RetainOriginalAppearanceHandledFailure(enteredCapture, error); }
                catch (Exception later) { throw new AggregateException(error, later); }
            }
            if (!_disposed && !_stopping) SaveMessage = Aquavelle.Presentation.Localization.PresentationText.Get("shared.appearance.changed.for.this.session.we.could.not.save.it.on.this.device");
        }
        return true; // Original ordinary outcome handling continues; this Boolean is not a save ACK.
    }

    private bool PublishAppearanceCapacity() => PublishAppearanceFeedback("shared.appearance.custody.full");
    private bool PublishAppearanceFeedback(string key)
    {
        var input = _appearanceInput; var feedback = _appearanceFeedback;
        var revision = _selectionRevision; var values = CurrentPreferences; var message = SaveMessage;
        var first = _originalCoalescerSave; var stopping = _stopping; var disposed = _disposed;
        var baseline = _savedPreferences; var loading = IsLoading; var loadPhase = _loading;
        var persist = _canPersist; var running = _saveRunning; var retiring = _saveRetiring;
        bool Current() => !_stopping && !_disposed && _stopping == stopping && _disposed == disposed
            && ReferenceEquals(_appearanceInput, input) && ReferenceEquals(_appearanceFeedback, feedback)
            && _selectionRevision == revision && CurrentPreferences == values && SaveMessage == message
            && ReferenceEquals(_originalCoalescerSave, first) && ReferenceEquals(_savedPreferences, baseline)
            && IsLoading == loading && _loading == loadPhase && _canPersist == persist
            && _saveRunning == running && _saveRetiring == retiring;
        var next = Aquavelle.Presentation.Localization.PresentationText.Get(key);
        if (!Current()) return false;
        if (SaveMessage == next) return true;
        OnPropertyChanging(nameof(SaveMessage));
        if (!Current()) return false;
#pragma warning disable MVVMTK0034
        _saveMessage = next;
#pragma warning restore MVVMTK0034
        OnSaveMessageChanged(next); feedback = _appearanceFeedback; message = next;
        if (!Current()) return false;
        OnPropertyChanged(nameof(SaveMessage));
        return Current();
    }

    // These are source-correspondence reads, not storage or native permissions.
    public object OriginalAppearanceInputIdentity => _appearanceInput;
    public PresentationPreferences? OriginalSavedPreferences => _savedPreferences;
    private readonly Task _releasedAppearanceTask = Task.CompletedTask; // Inert empty slot, never an operation return fact.
    public sealed class OriginalAppearanceBorrowRelease
    {
        internal OriginalAppearanceBorrowRelease(AppearanceViewModel owner, Func<CancellationToken, Task> first,
            Task full, Task observer, Func<CancellationToken, Task>? currentFirst,
            bool current, bool saveOwned, bool observerOwned, bool coalescerOwned)
        {
            Owner = owner; First = first; Full = full; Observer = observer; ExpectedCurrent = currentFirst;
            Current = current; SaveOwned = saveOwned; ObserverOwned = observerOwned; CoalescerOwned = coalescerOwned;
        }
        internal AppearanceViewModel Owner { get; }
        internal Func<CancellationToken, Task>? First { get; private set; }
        internal Task? Full { get; private set; }
        internal Task? Observer { get; private set; }
        internal Func<CancellationToken, Task>? ExpectedCurrent { get; private set; }
        internal bool Current { get; }
        internal bool SaveOwned { get; }
        internal bool ObserverOwned { get; }
        internal bool CoalescerOwned { get; }
        internal bool Released { get; set; }
        internal bool Finalized { get; private set; }
        internal void CompleteReturnedCut()
        { First = null; Full = null; Observer = null; ExpectedCurrent = null; Finalized = true; }
    }
    public OriginalAppearanceBorrowRelease? PrepareOriginalAppearanceBorrowRelease(
        Func<CancellationToken, Task> first, Task actualFull, Task actualObserver)
    {
        if (_disposed || _stopping || !actualFull.IsCompleted || !actualObserver.IsCompleted) return null;
        var current = ReferenceEquals(_originalCoalescerSave, first);
        var saveOwned = ReferenceEquals(_saveTaskCapture, first);
        var observerOwned = ReferenceEquals(_saveObserverCapture, first);
        var coalescerOwned = ReferenceEquals(_coalescerTaskCapture, first);
        if ((current || saveOwned || observerOwned || coalescerOwned) && (_saveRunning || _saveRetiring)) return null;
        if (current && (!saveOwned || !observerOwned || !coalescerOwned)) return null;
        if (saveOwned && !ReferenceEquals(_saveTask, actualFull)
            || observerOwned && !ReferenceEquals(_saveObserver, actualObserver)
            || coalescerOwned && !ReferenceEquals(OriginalCoalescedSaveTask, actualFull)) return null;
        // A runtime may reuse a completed Task across distinct calls. Actual capture
        // associations, not equality of Task references alone, name these Product roots.
        return new(this, first, actualFull, actualObserver, _originalCoalescerSave,
            current, saveOwned, observerOwned, coalescerOwned);
    }
    public bool ReleaseOriginalAppearanceBorrow(OriginalAppearanceBorrowRelease original)
    {
        if (!ReferenceEquals(original.Owner, this) || _disposed || _stopping) return false;
        if (original.Finalized) return true; // Same actually completed source-memory cut; no producer/resource permission.
        if (original.Released) return true;
        if (!ReferenceEquals(_originalCoalescerSave, original.ExpectedCurrent)
            || (original.Current || original.SaveOwned || original.ObserverOwned || original.CoalescerOwned) && (_saveRunning || _saveRetiring)) return false;
        if (original.SaveOwned && (!ReferenceEquals(_saveTaskCapture, original.First) || !ReferenceEquals(_saveTask, original.Full))
            || original.ObserverOwned && (!ReferenceEquals(_saveObserverCapture, original.First) || !ReferenceEquals(_saveObserver, original.Observer))
            || original.CoalescerOwned && (!ReferenceEquals(_coalescerTaskCapture, original.First) || !ReferenceEquals(OriginalCoalescedSaveTask, original.Full))) return false;
        if (original.Current) _originalCoalescerSave = null;
        if (original.SaveOwned) { _saveTask = _releasedAppearanceTask; _saveTaskCapture = null; }
        if (original.ObserverOwned) { _saveObserver = _releasedAppearanceTask; _saveObserverCapture = null; }
        if (original.CoalescerOwned) { OriginalCoalescedSaveTask = null; _coalescerTaskCapture = null; }
        original.Released = true; return true;
    }
    public void RestoreUncutOriginalAppearanceBorrow(OriginalAppearanceBorrowRelease original)
    {
        if (!ReferenceEquals(original.Owner, this) || original.Finalized || !original.Released
            || !ReferenceEquals(_originalCoalescerSave, original.Current ? null : original.ExpectedCurrent)
            || original.First is not { } first || original.Full is not { } full || original.Observer is not { } observer) return;
        if (original.Current) _originalCoalescerSave = first;
        if (original.SaveOwned && _saveTaskCapture is null && ReferenceEquals(_saveTask, _releasedAppearanceTask))
        { _saveTask = full; _saveTaskCapture = first; }
        if (original.ObserverOwned && _saveObserverCapture is null && ReferenceEquals(_saveObserver, _releasedAppearanceTask))
        { _saveObserver = observer; _saveObserverCapture = first; }
        if (original.CoalescerOwned && _coalescerTaskCapture is null && OriginalCoalescedSaveTask is null)
        { OriginalCoalescedSaveTask = full; _coalescerTaskCapture = first; }
        original.Released = false;
    }
    public void CompleteOriginalAppearanceBorrowRelease(OriginalAppearanceBorrowRelease original)
    {
        if (!ReferenceEquals(original.Owner, this) || !original.Released || original.Finalized) return;
        // Actual bridge calls only AFTER a successful common cut. Pending siblings
        // already own their received Tasks; this drops the restoration snapshot.
        original.CompleteReturnedCut();
    }

    private void RetainCleanupFailure(PresentationPreferenceCleanupException error)
    {
        // A failed original close is not an ordinary read/write refusal or a session-only resolution.
        CleanupFailure ??= error; PersistenceFailure ??= error.FirstFailure; _canPersist = false;
    }

    private void OnEnvironmentChanged(object? sender, EventArgs args)
    {
        if (_disposed || _stopping) return;
        // Native pause notifications already arrive on the UI thread; cancel effects before it suspends.
        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }
    private bool PublishWhileAlive(Action publication)
    {
        if (_disposed || _stopping) return false;
        publication();
        return !_disposed && !_stopping;
    }
    public void RefreshEnvironment() { if (!_disposed && !_stopping) _environment.Refresh(); }
    public void SetActive(bool active) { if (!_disposed && !_stopping) _environment.SetActive(active); }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _stopping = true;
        var cleanup = new PresentationCleanup();
        cleanup.Attempt(SealInteractiveAdmission);
        cleanup.Attempt(() => _environment.Changed -= OnEnvironmentChanged);
        cleanup.Attempt(_lifetime.Cancel);
        cleanup.ThrowIfFailed();
        // Pending saves own their gates/tokens until they finish. No disposal race with native I/O.
    }
}

/// <summary>Captures only the existing appearance coalescer's queued save before its original seal.</summary>
/// <remarks>No save is entered here. The original producer invokes the captured operation once;
/// it grants neither later raw input nor storage/native retirement permission.</remarks>
public interface IAppearancePendingSaveCapture
{
    bool TryCapturePendingAppearanceSave(PresentationPreferences queuedPreferences,
        Func<CancellationToken, Task>? originalCoalescerSave, out Func<CancellationToken, Task>? captured);
    void RetainOriginalCoalescedTask(Func<CancellationToken, Task> firstSave, Task actual);
    void BeginOriginalCoalescedAdmission(Func<CancellationToken, Task> firstSave);
    void RetainOriginalCoalescedAdmission(Func<CancellationToken, Task> firstSave, Task actual);
    void BeginOriginalCoalescedObservation(Func<CancellationToken, Task> firstSave);
    void RetainOriginalCoalescedObservation(Func<CancellationToken, Task> firstSave, Task actual);
    void RetainOriginalCoalescedFailure(Func<CancellationToken, Task> firstSave, Exception original);
    void AcknowledgeOriginalSavedPreferences(Func<CancellationToken, Task> captured, PresentationPreferences baseline);
    void RetainOriginalAppearanceHandledFailure(Func<CancellationToken, Task> captured, Exception actualHandledFailure);
    IReadOnlyList<(Task ActualTask, Exception? OriginalHandledFailure)> CaptureOriginalAppearanceStopTasks();
}

// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Exceptions;
using Aquavelle.UI.Features.Connected;
using Innvt.Framework.Core.Lifetime;
using Aquavelle.Presentation.Design;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;
using Aquavelle.UI.Recovery;
using Aquavelle.Application.DTOs;

namespace Aquavelle.UI.Features.Profile;

public partial class LocalProfileViewModel : ObservableObject, IDisposable
{
    private readonly IDatabaseInitializationService _database;
    private readonly ILocalProfileService _profiles;
    private readonly IAccessibilityService _accessibility;
    private readonly ILogger<LocalProfileViewModel> _logger;
    private bool _disposed;
    private bool _stopping;
    private bool _stopInitiated;
    private readonly OperationAdmission _operations = new(4);
    // Original memory-only participant; it neither persists input nor admits storage/native work.
    internal FormRecoverySession<LocalProfileRawForm> FormRecovery { get; }
    private readonly FormRecoveryRetentionScope _profileRetentionScope;
    private readonly FormRecoveryRetentionScope.HistoryUseIdentity _profileHistoryUse;
    internal FormRecoveryRetentionScope ProfileRetentionScope => _profileRetentionScope;
    internal Exception? FormCaptureFailure { get; private set; }
    internal Exception? FirstFormCaptureFailure { get; private set; }
    internal Exception? FormBookkeepingFailure { get; private set; }
    internal Exception? FormBookkeepingDiagnosticFailure { get; private set; }
    internal ProfileSaveOperation? LastSaveOperation { get; private set; }
    internal sealed record LocalProfileSaveValues(string? DisplayName, Currency PreferredCurrency);
    internal sealed class ProfileSaveOperation(ILocalProfileService originalService,
        FormRecoverySession<LocalProfileRawForm> originalRecovery,
        FormRecoverySession<LocalProfileRawForm>.OwnedInputStamp expectedInput)
    {
        internal ILocalProfileService OriginalService { get; } = originalService;
        internal FormRecoverySession<LocalProfileRawForm> OriginalRecovery { get; } = originalRecovery;
        internal FormRecoverySession<LocalProfileRawForm>.OwnedInputStamp ExpectedInputStamp { get; set; } = expectedInput;
        internal LocalProfileSaveValues? SubmittedValues { get; set; }
        internal FormRecoverySession<LocalProfileRawForm>.SnapshotBorrow? InputReadBorrow { get; set; }
        internal bool InputReadReturned { get; set; }
        internal bool InputReadKnownFailedReturned { get; set; }
        internal Exception? InputReadFailure { get; set; }
        internal FormRecoverySession<LocalProfileRawForm>.OriginalAction Frame { get; set; } = null!;
        internal FormRecoverySession<LocalProfileRawForm>.CaptureAdmission? CaptureAdmission { get; set; }
        internal FormRecoverySession<LocalProfileRawForm>.ReturnFacts? RequiredReturns { get; set; }
        internal FormRecoverySession<LocalProfileRawForm>.RetirementPreparation? RetirementPreparation { get; set; }
        internal FormRecoveryRetirementReceipt? RetirementReceipt { get; set; }
        internal object? SavedBaselineAcknowledgement { get; set; }
        internal Task<AppProfileDto>? ActualServiceTask { get; set; }
        internal Task<AppProfileDto>? OriginalServiceTask { get; set; }
        internal Task? ActualFullTask { get; set; }
        internal bool ReturnObserved { get; set; }
        internal bool SavingReleased { get; set; }
        internal bool EnteredBody { get; set; }
        internal AppProfileDto? ActualReturnedValue { get; set; }
        internal object? FirstFailureReceiver { get; set; }
        internal Exception? FirstFailure { get; set; }
        internal Exception? OpeningCleanupFailure { get; set; }
        internal Exception? BookkeepingFailure { get; set; }
    }
    internal Exception? LastInitializationException { get; private set; }
    internal Exception? OperationFailure { get; private set; }
    internal Action<Exception>? OperationDiagnostic { get; set; }
    private void RecordOperationFailure(Exception error)
    { OperationFailure ??= error; OperationDiagnostic?.Invoke(error); }
    internal void SealInteractiveAdmission()
    { _stopping = true; FormRecovery.CloseInput(); _operations.CloseAdmission(); }
    internal Task BeginStop(PresentationCleanup failures)
    {
        SealInteractiveAdmission();
        if (_stopInitiated) return _operations.CloseAdmission();
        _stopInitiated = true;
        var settled = _operations.CloseAdmission();
        failures.Attempt(InitializeCommand.Cancel); failures.Attempt(SaveCommand.Cancel);
        return settled;
    }

    public string Version { get; }
    public string SavedDisplayName { get; private set; } = string.Empty;
    private Currency _savedCurrency = Currency.INR;
    private object _savedBaselineIdentity = new();
    private object? _discardIdentity;
    public bool IsDirty => DisplayName != SavedDisplayName || PreferredCurrency != _savedCurrency;
    [ObservableProperty] private string _validationTarget = string.Empty;
    public Currency[] Currencies { get; } = Enum.GetValues<Currency>();
    public double BodyFontSize => DesignMetrics.FontBody * Math.Max(0.5, _accessibility.FontScale);
    public double HeadingFontSize => DesignMetrics.FontHeading * Math.Max(0.5, _accessibility.FontScale);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    [NotifyCanExecuteChangedFor(nameof(DiscardCommand))]
    private string _displayName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    [NotifyCanExecuteChangedFor(nameof(DiscardCommand))]
    private Currency _preferredCurrency = Currency.INR;

    [ObservableProperty]
    private string _statusMessage = Aquavelle.UI.Localization.AppText.Get("ui.opening.your.local.workspace");

    [ObservableProperty]
    private string _startupRecoveryDetails = string.Empty;

    [ObservableProperty]
    private string _saveMessage = string.Empty;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(DiscardCommand))]
    private bool _isReady;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(DiscardCommand))]
    private bool _isInitializing;
    private sealed class ProfileInitializationOperation { internal bool Released { get; set; } internal bool EnteredBody { get; set; } }
    private ProfileInitializationOperation? _initializationOwner;
    // Generated equality suppression preserves the original owner for a public no-op write.
    partial void OnIsInitializingChanging(bool value) => _initializationOwner = null;
    private bool InitializationCurrent(ProfileInitializationOperation operation) =>
        ReferenceEquals(_initializationOwner, operation) && !operation.Released && !_disposed && !_stopping;
    private bool EnterInitializing(ProfileInitializationOperation operation)
    {
        if (!InitializationCurrent(operation)) return false;
        OnPropertyChanging(nameof(IsInitializing));
        if (!InitializationCurrent(operation)) return false;
#pragma warning disable MVVMTK0034
        _isInitializing = true;
#pragma warning restore MVVMTK0034
        if (!PublishWhileAlive(() => OnPropertyChanged(nameof(IsInitializing)), () => InitializationCurrent(operation))) return false;
        if (!PublishWhileAlive(SaveCommand.NotifyCanExecuteChanged, () => InitializationCurrent(operation))) return false;
        return PublishWhileAlive(DiscardCommand.NotifyCanExecuteChanged, () => InitializationCurrent(operation));
    }
    // These are only the actual initialization fields; no generated setter may commit after retirement.
    private bool PublishInitializationField(ProfileInitializationOperation operation, string property,
        bool equal, Action commit, bool dirty = false, bool availability = false)
    {
        if (!InitializationCurrent(operation)) return false;
        if (equal) return true;
        OnPropertyChanging(property);
        if (!InitializationCurrent(operation)) return false;
        if (dirty)
        {
            OnPropertyChanging(nameof(IsDirty));
            if (!InitializationCurrent(operation)) return false;
        }
        commit(); // Actual backing and its existing partial Changed hook precede Changed notices.
        if (!InitializationCurrent(operation)) return false;
        OnPropertyChanged(property);
        if (!InitializationCurrent(operation)) return false;
        if (dirty)
        {
            OnPropertyChanged(nameof(IsDirty));
            if (!InitializationCurrent(operation)) return false;
        }
        if (availability)
        {
            SaveCommand.NotifyCanExecuteChanged();
            if (!InitializationCurrent(operation)) return false;
        }
        if (dirty || availability) DiscardCommand.NotifyCanExecuteChanged();
        return InitializationCurrent(operation);
    }
    private enum InitializationFeedback { Status, RecoveryDetails, Save, Validation }
    // Only these guarded original backing writes intentionally bypass their generated setters.
#pragma warning disable MVVMTK0034
    private bool PublishInitializationReady(ProfileInitializationOperation operation, bool value) =>
        PublishInitializationField(operation, nameof(IsReady), IsReady == value, () => _isReady = value, availability: true);
    private bool PublishInitializationError(ProfileInitializationOperation operation, bool value) =>
        PublishInitializationField(operation, nameof(HasError), HasError == value, () => _hasError = value);
    private bool PublishInitializationName(ProfileInitializationOperation operation, string value) =>
        PublishInitializationField(operation, nameof(DisplayName), DisplayName == value,
            () => { _displayName = value; OnDisplayNameChanged(value); }, dirty: true);
    private bool PublishInitializationCurrency(ProfileInitializationOperation operation, Currency value) =>
        PublishInitializationField(operation, nameof(PreferredCurrency), PreferredCurrency == value,
            () => { _preferredCurrency = value; OnPreferredCurrencyChanged(value); }, dirty: true);
    private bool PublishInitializationFeedback(ProfileInitializationOperation operation, InitializationFeedback field, string value) => field switch
    {
        InitializationFeedback.Status => PublishInitializationField(operation, nameof(StatusMessage), StatusMessage == value,
            () => _statusMessage = value),
        InitializationFeedback.RecoveryDetails => PublishInitializationField(operation, nameof(StartupRecoveryDetails), StartupRecoveryDetails == value,
            () => _startupRecoveryDetails = value),
        InitializationFeedback.Save => PublishInitializationField(operation, nameof(SaveMessage), SaveMessage == value,
            () => { _saveMessage = value; OnSaveMessageChanged(value); }),
        InitializationFeedback.Validation => PublishInitializationField(operation, nameof(ValidationTarget), ValidationTarget == value,
            () => { _validationTarget = value; OnValidationTargetChanged(value); }),
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };
#pragma warning restore MVVMTK0034
    private void ReleaseInitializing(ProfileInitializationOperation operation, PresentationCleanup failures)
    {
        if (!ReferenceEquals(_initializationOwner, operation)) return;
        if (_disposed && operation.EnteredBody) { operation.Released = true; _initializationOwner = null; return; }
        if (IsInitializing && !_disposed && !_stopping)
            failures.Attempt(() => OnPropertyChanging(nameof(IsInitializing)));
        if (!ReferenceEquals(_initializationOwner, operation)) return;
        var changed = IsInitializing;
#pragma warning disable MVVMTK0034
        _isInitializing = false;
#pragma warning restore MVVMTK0034
        operation.Released = true; // Keep only a notice-tail identity; a genuine successor may enter now.
        if (changed && !_disposed && !_stopping)
        {
            failures.Attempt(() => OnPropertyChanged(nameof(IsInitializing)));
            if (ReferenceEquals(_initializationOwner, operation) && !_disposed && !_stopping)
                failures.Attempt(SaveCommand.NotifyCanExecuteChanged);
            if (ReferenceEquals(_initializationOwner, operation) && !_disposed && !_stopping)
                failures.Attempt(DiscardCommand.NotifyCanExecuteChanged);
        }
        if (ReferenceEquals(_initializationOwner, operation)) _initializationOwner = null;
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(DiscardCommand))]
    private bool _isSaving;

    public LocalProfileViewModel(IAppInfoService appInfo, IDatabaseInitializationService database,
        ILocalProfileService profiles, IAccessibilityService accessibility, ILogger<LocalProfileViewModel> logger)
    {
        Version = appInfo.GetStatus().Version;
        _database = database;
        _profiles = profiles;
        _accessibility = accessibility;
        _logger = logger;
        _profileRetentionScope = new(16, 1, this);
        _profileHistoryUse = _profileRetentionScope.CreateHistoryUseIdentity(this);
        FormRecovery = new(this, new LocalProfileRawForm(_displayName, _preferredCurrency), originalStore: null,
            maximumVersion: long.MaxValue, retentionPolicy: new FormRecoveryRetentionPolicy(16, 1),
            retentionScope: _profileRetentionScope, sameOriginalFamilyRoot: this,
            originalHistoryUseIdentity: _profileHistoryUse);
        _accessibility.FontScaleChanged += OnFontScaleChanged;
    }

    partial void OnDisplayNameChanged(string value) => CaptureRawInput();
    partial void OnPreferredCurrencyChanged(Currency value) => CaptureRawInput();
    private bool CaptureRawInput() => CaptureRawInput(DisplayName, PreferredCurrency, out _);
    private bool CaptureRawInput(string? name, Currency currency,
        out FormRecoverySession<LocalProfileRawForm>.OwnedInputStamp? accepted)
    {
        accepted = null;
        if (_disposed || _stopping) return false;
        try
        {
            accepted = FormRecovery.AcceptOwnedInput(new LocalProfileRawForm(name, currency));
            FormCaptureFailure = null;
            return true;
        }
        catch (Exception error)
        { FirstFormCaptureFailure ??= error; FormCaptureFailure = error; return false; }
    }
    // External feedback writers retire a reset too, including a value changing away and back.
    partial void OnValidationTargetChanging(string value) => _profileFeedbackInput = new();
    partial void OnValidationTargetChanged(string value) { _profileFeedbackInput = new(); _discardIdentity = null; }
    partial void OnSaveMessageChanging(string value) => _profileFeedbackInput = new();
    partial void OnSaveMessageChanged(string value) { _profileFeedbackInput = new(); _discardIdentity = null; }
    private bool SaveStillCurrent(ProfileSaveOperation operation) => !_disposed && !_stopping &&
        FormCaptureFailure is null && FormBookkeepingFailure is null &&
        ReferenceEquals(FormRecovery, operation.OriginalRecovery)
        && FormRecovery.TryGetOwnedInputStamp(out var current)
        // This get-only session is installed once; only CaptureRawInput accepts production raw.
        // Common capture/Task/history updates keep the same raw InputVersion. AcceptOwnedInput
        // advances it without wrapping, including A/B/A. No cross-session version authority exists.
        && current.InputVersion == operation.ExpectedInputStamp.InputVersion;
    private void RecordBookkeepingFailure(ProfileSaveOperation operation, Exception error)
    {
        operation.BookkeepingFailure ??= error; FormBookkeepingFailure ??= error;
        // Retain before any borrowed diagnostic callback; this reporting cannot abandon work.
        try { RecordOperationFailure(error); }
        catch (Exception diagnostic) { FormBookkeepingDiagnosticFailure ??= diagnostic; }
    }
    private void RecordSaveFailure(ProfileSaveOperation operation, object receiver, Exception error)
    {
        if (operation.FirstFailure is null)
        { operation.FirstFailureReceiver = receiver; operation.FirstFailure = error; }
        try { FormRecovery.RecordActionFailure(operation.Frame, receiver, error); }
        catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
    }
    private bool PublishSavedField(ProfileSaveOperation operation, string property, Action write) =>
        PublishProfileField(() => SaveStillCurrent(operation), property, () =>
        {
            write();
            if (!CaptureRawInput(DisplayName, PreferredCurrency, out var accepted)) return false;
            operation.ExpectedInputStamp = accepted!;
            return true;
        });
    private bool PublishProfileField(Func<bool> current, string property, Func<bool> commit)
    {
        if (!current()) return false;
        OnPropertyChanging(property);
        // A changing listener can publish a newer editor value before the backing write.
        if (!current()) return false;
        if (!commit()) return false;
        OnPropertyChanged(property);
        if (!current()) return false;
        OnPropertyChanged(nameof(IsDirty));
        if (!current()) return false;
        DiscardCommand.NotifyCanExecuteChanged();
        return current();
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private Task InitializeAsync(CancellationToken ct) => _disposed || _stopping ? Task.CompletedTask
        : ConnectedFeatureViewModel.StartOwned(_operations, () => InitializeCoreAsync(ct), RecordOperationFailure,
            () => { if (!_disposed && !_stopping) StatusMessage = Aquavelle.UI.Localization.AppText.Get("retry"); });
    private async Task InitializeCoreAsync(CancellationToken ct)
    {
        if (_disposed || _stopping || IsInitializing || _initializationOwner is { Released: false }) return;
        var operation = new ProfileInitializationOperation();
        _initializationOwner = operation; // Retain before the first readiness/opening observer.
        bool Current() => InitializationCurrent(operation);
        var failures = new PresentationCleanup();
        try
        {
            if (!PublishInitializationReady(operation, false)) return;
            if (!EnterInitializing(operation)) return;
            if (!PublishInitializationError(operation, false)) return;
            LastInitializationException = null;
            if (!PublishInitializationFeedback(operation, InitializationFeedback.RecoveryDetails, string.Empty)) return;
            if (!PublishInitializationFeedback(operation, InitializationFeedback.Status, Aquavelle.UI.Localization.AppText.Get("ui.opening.your.local.workspace"))) return;
            if (!PublishInitializationFeedback(operation, InitializationFeedback.Save, string.Empty)) return;
            if (!PublishInitializationFeedback(operation, InitializationFeedback.Validation, string.Empty)) return;
            try
            {
                operation.EnteredBody = true;
                // SQLite can perform synchronous native I/O even through async APIs.
                var profile = await Task.Run(async () =>
                {
                    await _database.InitializeAsync(ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    return await _profiles.GetAsync(ct).ConfigureAwait(false);
                }, ct);
                if (!Current() || !RememberSaved(profile.DisplayName, profile.PreferredCurrency, Current)) return;
                if (!PublishInitializationName(operation, profile.DisplayName)) return;
                if (!PublishInitializationCurrency(operation, profile.PreferredCurrency)) return;
                if (!PublishInitializationReady(operation, true)) return;
                LastInitializationException = null;
                PublishInitializationFeedback(operation, InitializationFeedback.Status, Aquavelle.UI.Localization.AppText.Get("ui.your.local.workspace.is.ready"));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                LastInitializationException = null;
                if (!PublishInitializationFeedback(operation, InitializationFeedback.Status, Aquavelle.UI.Localization.AppText.Get("ui.opening.was.cancelled.you.can.try.again"))) return;
                if (!PublishInitializationFeedback(operation, InitializationFeedback.RecoveryDetails, string.Empty)) return;
                PublishInitializationError(operation, true);
            }
            catch (Exception ex)
            {
                if (_disposed || _stopping) return;
                LastInitializationException = ex;
                _logger.LogError(ex, Aquavelle.UI.Localization.AppText.Get("ui.local.workspace.initialization.failed"));
                if (!PublishInitializationFeedback(operation, InitializationFeedback.Status, Aquavelle.UI.Localization.AppText.Get("ui.could.not.open.your.local.workspace"))) return;
                if (!PublishInitializationFeedback(operation, InitializationFeedback.RecoveryDetails, ex is LocalStorageException ? ex.Message : string.Empty)) return;
                PublishInitializationError(operation, true);
            }
        }
        catch (Exception error)
        {
            RecordOperationFailure(error);
            failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
        }
        finally
        {
            ReleaseInitializing(operation, failures);
            try { failures.ThrowIfFailed(); }
            catch (Exception error) { RecordOperationFailure(error); throw; }
        }
    }

    private ProfileSaveOperation? _savingOwner;
    // Generated equality suppression runs before this hook. Only an unequal public write retires A.
    partial void OnIsSavingChanging(bool value) { _savingOwner = null; _discardIdentity = null; }
    private bool CanSave() => !_disposed && !_stopping && IsReady && !IsInitializing && !IsSaving;

    [RelayCommand(CanExecute = nameof(CanSave), IncludeCancelCommand = true)]
    private Task SaveAsync(CancellationToken ct)
    {
        if (_disposed || _stopping) return Task.CompletedTask;
        ProfileSaveOperation? operation = null;
        return ConnectedFeatureViewModel.StartOwned(_operations, () =>
        {
            if (!CanReserveSaving()) return Task.CompletedTask;
            RetireCompletedProfileSaves();
            if (!CaptureRawInput()) { SaveMessage = Aquavelle.UI.Localization.AppText.Get("retry"); return Task.CompletedTask; }
            operation = CaptureBoundedProfileSave(out var capacityRefused);
            if (operation is null)
            {
                if (capacityRefused) PublishProfileCapacityFeedback();
                else SaveMessage = Aquavelle.UI.Localization.AppText.Get("retry");
                return Task.CompletedTask;
            }
            try { FormRecovery.BeginOriginalProducer(operation.RequiredReturns!); }
            catch (Exception error)
            { RecordSaveFailure(operation, this, error); return Task.CompletedTask; }
            // This is the actual encompassing producer, not StartOwned's refused/binding observer Task.
            var actual = SaveCoreAsync(operation, ct);
            operation.ActualFullTask = actual;
            try { FormRecovery.RetainActionTask(operation.Frame, actual); }
            catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
            // Return the same already-started producer even when recovery bookkeeping failed.
            return actual;
        }, error =>
        {
            if (operation is not null) RecordSaveFailure(operation, _operations, error);
            RecordOperationFailure(error);
        }, () => { if (!_disposed && !_stopping) SaveMessage = Aquavelle.UI.Localization.AppText.Get("retry"); });
    }
    private bool CanReserveSaving() => !_disposed && !_stopping && !IsSaving &&
        (_savingOwner is null || _savingOwner.SavingReleased);
    private bool SavingCurrent(ProfileSaveOperation operation) =>
        ReferenceEquals(_savingOwner, operation) && !_disposed && !_stopping;
    private bool PublishWhileSaving(ProfileSaveOperation operation, Action publication)
    {
        if (!SavingCurrent(operation)) return false;
        publication();
        return SavingCurrent(operation);
    }
    private bool PublishSavingFeedback(ProfileSaveOperation operation, bool validation, string value)
    {
        if (!SavingCurrent(operation)) return false;
        var current = validation ? ValidationTarget : SaveMessage;
        if (EqualityComparer<string>.Default.Equals(current, value)) return true;
        var property = validation ? nameof(ValidationTarget) : nameof(SaveMessage);
        OnPropertyChanging(property);
        if (!SavingCurrent(operation)) return false;
#pragma warning disable MVVMTK0034
        if (validation) { _validationTarget = value; OnValidationTargetChanged(value); }
        else { _saveMessage = value; OnSaveMessageChanged(value); }
#pragma warning restore MVVMTK0034
        OnPropertyChanged(property);
        return SavingCurrent(operation);
    }
    private bool EnterSaving(ProfileSaveOperation operation)
    {
        if (!CanReserveSaving()) return false;
        _savingOwner = operation; _discardIdentity = null;
        OnPropertyChanging(nameof(IsSaving));
        if (!SavingCurrent(operation)) return false;
#pragma warning disable MVVMTK0034
        _isSaving = true;
#pragma warning restore MVVMTK0034
        // Preserve the generated property's Changed, Save availability, Discard availability order.
        if (!PublishWhileSaving(operation, () => OnPropertyChanged(nameof(IsSaving)))) return false;
        if (!PublishWhileSaving(operation, SaveCommand.NotifyCanExecuteChanged)) return false;
        return PublishWhileSaving(operation, DiscardCommand.NotifyCanExecuteChanged);
    }
    private void ReleaseSaving(ProfileSaveOperation operation, PresentationCleanup failures, bool openingFailed)
    {
        if (!ReferenceEquals(_savingOwner, operation)) return;
        if (_disposed && operation.EnteredBody) { _discardIdentity = null; operation.SavingReleased = true; _savingOwner = null; return; }
        void Notify(Action notification)
        {
            try { notification(); }
            catch (Exception error)
            {
                failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
                failures.Attempt(() =>
                {
                    if (openingFailed) operation.OpeningCleanupFailure ??= error;
                    RecordSaveFailure(operation, this, error);
                });
            }
        }
        _discardIdentity = null;
        if (IsSaving && !_disposed) Notify(() => OnPropertyChanging(nameof(IsSaving)));
        if (!ReferenceEquals(_savingOwner, operation)) return;
        var changed = IsSaving;
#pragma warning disable MVVMTK0034
        _isSaving = false;
#pragma warning restore MVVMTK0034
        // B can enter from false-Changed. Retain A only as a notice-tail identity, never a quota.
        operation.SavingReleased = true;
        if (changed && !_disposed)
        {
            Notify(() => OnPropertyChanged(nameof(IsSaving)));
            if (ReferenceEquals(_savingOwner, operation) && !_disposed) Notify(SaveCommand.NotifyCanExecuteChanged);
            if (ReferenceEquals(_savingOwner, operation) && !_disposed) Notify(DiscardCommand.NotifyCanExecuteChanged);
        }
        if (ReferenceEquals(_savingOwner, operation)) _savingOwner = null;
    }

    private async Task SaveCoreAsync(ProfileSaveOperation operation, CancellationToken ct)
    {
        var failures = new PresentationCleanup(); var openingFailed = false;
        try
        {
            try
            {
                if (!EnterSaving(operation)) return;
                if (!PublishSavingFeedback(operation, validation: true, string.Empty)) return;
                if (!PublishSavingFeedback(operation, validation: false, Aquavelle.UI.Localization.AppText.Get("ui.saving.on.this.device"))) return;
            }
            catch (Exception error)
            {
                openingFailed = true;
                failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
                failures.Attempt(() => RecordSaveFailure(operation, this, error));
                return;
            }
            var values = operation.SubmittedValues
                ?? throw new InvalidOperationException("The original local profile values were not received.");
            var name = values.DisplayName;
            var currency = values.PreferredCurrency;
            try
            {
                operation.EnteredBody = true;
                FormRecovery.BeginRequiredReturn(operation.RequiredReturns!, 0);
                operation.ActualServiceTask = Task.Run(() =>
                {
                    FormRecovery.BeginRequiredReturn(operation.RequiredReturns!, 1);
                    var original = operation.OriginalService.SaveAsync(name!, currency, ct);
                    operation.OriginalServiceTask = original;
                    try { FormRecovery.RetainRequiredTask(operation.RequiredReturns!, 1, original); }
                    catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
                    return original;
                }, ct);
                try { FormRecovery.RetainRequiredTask(operation.RequiredReturns!, 0, operation.ActualServiceTask); }
                catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
                var profile = await operation.ActualServiceTask;
                operation.ActualReturnedValue = profile; operation.ReturnObserved = true;
                try { FormRecovery.ObserveActionReturn(operation.Frame, profile); }
                catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
                // The one original local profile now has this committed baseline even when
                // a newer editor revision must be left untouched. Discard must agree with disk.
                if (!RememberSaved(profile.DisplayName, profile.PreferredCurrency, save: operation)) return;
                if (!SaveStillCurrent(operation))
                {
                    PublishWhileAlive(() => SaveMessage = Aquavelle.UI.Localization.AppText.Get("ui.saved.on.this.device") + " " +
                        Aquavelle.UI.Localization.AppText.Get("ui.save.or.discard.your.current.draft.first"));
                    return;
                }
                // The admitted profile save uses PublishSavedField for the guarded backing commit and its original notifications.
    #pragma warning disable MVVMTK0034
                if (!PublishSavedField(operation, nameof(DisplayName), () => _displayName = profile.DisplayName)) return;
    #pragma warning restore MVVMTK0034
                // The admitted profile save uses PublishSavedField for the guarded backing commit and its original notifications.
    #pragma warning disable MVVMTK0034
                if (!PublishSavedField(operation, nameof(PreferredCurrency), () => _preferredCurrency = profile.PreferredCurrency)) return;
    #pragma warning restore MVVMTK0034
                PublishWhileAlive(() => SaveMessage = Aquavelle.UI.Localization.AppText.Get("ui.saved.on.this.device"));
            }
            catch (Exception error) when (operation.ReturnObserved)
            {
                // The original service already returned its committed profile. A later UI
                // publication failure cannot truthfully be described as a rejected save.
                RecordSaveFailure(operation, this, error);
                if (_disposed || _stopping) return;
                _logger.LogError(error, Aquavelle.UI.Localization.AppText.Get("ui.local.profile.save.failed"));
                PublishWhileAlive(() => SaveMessage = Aquavelle.UI.Localization.AppText.Get("ui.saved.on.this.device") + " " +
                    Aquavelle.UI.Localization.AppText.Get("ui.save.or.discard.your.current.draft.first"));
            }
            catch (OperationCanceledException error) when (ct.IsCancellationRequested)
            {
                RecordSaveFailure(operation, operation.ReturnObserved ? this : operation.OriginalServiceTask ?? operation.ActualServiceTask ?? (object)operation, error);
                PublishWhileAlive(() => SaveMessage = Aquavelle.UI.Localization.AppText.Get("ui.saving.was.cancelled.reopen.the.workspace.to.check.your.saved"));
            }
            catch (ArgumentException ex)
            {
                RecordSaveFailure(operation, operation.ReturnObserved ? this : operation.OriginalServiceTask ?? operation.ActualServiceTask ?? (object)operation, ex);
                if (!PublishWhileAlive(() => ValidationTarget = ex.ParamName ?? "preferences")) return;
                if (_disposed || _stopping) return;
                SaveMessage = ex.ParamName switch
                {
                    "displayName" => Aquavelle.UI.Localization.AppText.Get("ui.enter.a.name.between.1.and.100.characters"),
                    "preferredCurrency" => Aquavelle.UI.Localization.AppText.Get("ui.choose.a.supported.currency"),
                    _ => Aquavelle.UI.Localization.AppText.Get("ui.check.your.preferences.and.try.again")
                };
            }
            catch (Exception ex)
            {
                RecordSaveFailure(operation, operation.ReturnObserved ? this : operation.OriginalServiceTask ?? operation.ActualServiceTask ?? (object)operation, ex);
                if (_disposed || _stopping) return;
                _logger.LogError(ex, Aquavelle.UI.Localization.AppText.Get("ui.local.profile.save.failed"));
                PublishWhileAlive(() => SaveMessage = Aquavelle.UI.Localization.AppText.Get("ui.we.could.not.save.your.preferences.your.previous.preferences.are"));
            }
        }
        catch (Exception error)
        { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        finally
        {
            ReleaseSaving(operation, failures, openingFailed);
            failures.ThrowIfFailed();
        }
    }

    private bool RememberSaved(string name, Currency currency, Func<bool>? current = null, ProfileSaveOperation? save = null)
    {
        if (_disposed || _stopping || current?.Invoke() == false) return false;
        var baseline = new object();
        SavedDisplayName = name;
        _savedCurrency = currency;
        _savedBaselineIdentity = baseline; // The actual equal-value baseline commit precedes borrowed notifications.
        if (save is not null) save.SavedBaselineAcknowledgement = baseline;
        if (!PublishWhileAlive(() => OnPropertyChanged(nameof(SavedDisplayName)), current)) return false;
        if (!PublishWhileAlive(() => OnPropertyChanged(nameof(IsDirty)), current)) return false;
        return PublishWhileAlive(DiscardCommand.NotifyCanExecuteChanged, current);
    }

    private bool PublishWhileAlive(Action publication, Func<bool>? current = null)
    {
        if (_disposed || _stopping || current?.Invoke() == false) return false;
        publication();
        return !_disposed && !_stopping && current?.Invoke() != false;
    }

    private bool CanDiscard() => !_disposed && !_stopping && IsReady && !IsSaving && IsDirty;
    private ProfileDiscard? _profileDiscardBorrow; // Actual nested call scope, independent of invalidatable currentness.
    private sealed class ProfileDiscard(object identity, object savedBaseline, ProfileSaveOperation? save,
        FormRecoverySession<LocalProfileRawForm>.OwnedInputStamp form, string? name, Currency currency,
        Exception? captureFailure, Exception? bookkeepingFailure)
    {
        internal object Identity { get; } = identity;
        internal object SavedBaseline { get; } = savedBaseline;
        internal ProfileSaveOperation? Save { get; } = save;
        internal FormRecoverySession<LocalProfileRawForm>.OwnedInputStamp ExpectedForm { get; set; } = form;
        internal string? ExpectedName { get; set; } = name;
        internal Currency ExpectedCurrency { get; set; } = currency;
        internal Exception? ExpectedCaptureFailure { get; set; } = captureFailure;
        internal Exception? BookkeepingFailure { get; } = bookkeepingFailure;
    }
    private bool DiscardStillCurrent(ProfileDiscard original) => !_disposed && !_stopping && IsReady && !IsSaving
        && ReferenceEquals(_discardIdentity, original.Identity)
        && ReferenceEquals(_savedBaselineIdentity, original.SavedBaseline)
        && ReferenceEquals(LastSaveOperation, original.Save)
        && FormRecovery.TryGetOwnedInputStamp(out var current) && ReferenceEquals(current, original.ExpectedForm)
        && ReferenceEquals(FormCaptureFailure, original.ExpectedCaptureFailure)
        && ReferenceEquals(FormBookkeepingFailure, original.BookkeepingFailure)
        && DisplayName == original.ExpectedName && PreferredCurrency == original.ExpectedCurrency;
    private bool CommitDiscardField(ProfileDiscard original, string name, Currency currency, Action write)
    {
        // Prepare the exact prospective raw receipt before changing live fields. Closed/refused
        // capture therefore leaves the editor intact; there is no callback inside AcceptOwnedInput.
        if (!CaptureRawInput(name, currency, out var accepted)) return false;
        original.ExpectedForm = accepted!;
        original.ExpectedCaptureFailure = null;
        write();
        original.ExpectedName = name; original.ExpectedCurrency = currency;
        return true;
    }
    private bool PublishDiscardFeedback(ProfileDiscard original, string property, string current, string value, Action write)
    {
        if (!DiscardStillCurrent(original)) return false;
        if (current == value) return true; // Keep the generated setter's equal-value suppression.
        OnPropertyChanging(property);
        if (!DiscardStillCurrent(original)) return false;
        write();
        OnPropertyChanged(property);
        return DiscardStillCurrent(original);
    }
    [RelayCommand(CanExecute = nameof(CanDiscard))]
    private void Discard()
    {
        if (!CanDiscard() || _savingOwner is { SavingReleased: false }) return;
        var identity = new object();
        var savedName = SavedDisplayName; var savedCurrency = _savedCurrency;
        if (!FormRecovery.TryGetOwnedInputStamp(out var current)) return;
        var original = new ProfileDiscard(identity, _savedBaselineIdentity, LastSaveOperation, current,
            DisplayName, PreferredCurrency, FormCaptureFailure, FormBookkeepingFailure);
        _discardIdentity = identity;
        var priorBorrow = _profileDiscardBorrow;
        _profileDiscardBorrow = original; // Retain the actual Save borrow before the first borrowed notification.
        try
        {
            // Use the existing field notifier, but accept this reset's exact raw receipt before
            // each backing commit. Later raw edits, equal-value ABA and nested actions retire it.
            if (DisplayName != savedName && !PublishProfileField(() => DiscardStillCurrent(original), nameof(DisplayName), () =>
                CommitDiscardField(original, savedName, original.ExpectedCurrency, () =>
                {
#pragma warning disable MVVMTK0034
                    _displayName = savedName;
#pragma warning restore MVVMTK0034
                }))) return;
            if (PreferredCurrency != savedCurrency && !PublishProfileField(() => DiscardStillCurrent(original), nameof(PreferredCurrency), () =>
                CommitDiscardField(original, savedName, savedCurrency, () =>
                {
#pragma warning disable MVVMTK0034
                    _preferredCurrency = savedCurrency;
#pragma warning restore MVVMTK0034
                }))) return;
            if (!PublishDiscardFeedback(original, nameof(ValidationTarget), ValidationTarget, string.Empty, () =>
                {
#pragma warning disable MVVMTK0034
                    _validationTarget = string.Empty;
#pragma warning restore MVVMTK0034
                })) return;
            var message = Aquavelle.UI.Localization.AppText.Get("ui.your.saved.preferences.are.restored.in.the.editor");
            PublishDiscardFeedback(original, nameof(SaveMessage), SaveMessage, message, () =>
                {
#pragma warning disable MVVMTK0034
                    _saveMessage = message;
#pragma warning restore MVVMTK0034
                });
        }
        finally
        {
            if (ReferenceEquals(_discardIdentity, identity)) _discardIdentity = null;
            _profileDiscardBorrow = priorBorrow; // A nested discard releases only its own actual scope.
        }
    }

    private void OnFontScaleChanged(object? sender, EventArgs args)
    {
        if (_disposed || _stopping) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!PublishWhileAlive(() => OnPropertyChanged(nameof(BodyFontSize)))) return;
            PublishWhileAlive(() => OnPropertyChanged(nameof(HeadingFontSize)));
        });
    }

    public void Dispose()
    {
        if (_disposed) return; _disposed = true; _stopping = true; FormRecovery.CloseInput();
        _operations.CloseAdmission();
        var cleanup = new PresentationCleanup();
        cleanup.Attempt(InitializeCommand.Cancel);
        cleanup.Attempt(SaveCommand.Cancel);
        cleanup.Attempt(() => _accessibility.FontScaleChanged -= OnFontScaleChanged);
        cleanup.ThrowIfFailed();
    }
}

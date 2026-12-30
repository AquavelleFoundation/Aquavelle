// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Interfaces.Platform;
using System.Runtime.ExceptionServices;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Core.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Avalonia.Presentation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aquavelle.UI.Localization;

public partial class LanguageViewModel : ObservableObject, IDisposable
{
    private readonly ILocalAttachmentFiles files;
    private bool _disposed;
    private bool _stopping;
    private bool _stopInitiated;
    private long _inputRevision;
    private readonly OperationAdmission _operations = new(4);
    internal FormRecoverySession<LanguageRawForm> FormRecovery { get; }
    private readonly FormRecoveryRetentionScope _languageRetentionScope;
    private readonly FormRecoveryRetentionScope.HistoryUseIdentity _languageHistoryUse;
    internal FormRecoveryRetentionScope LanguageRetentionScope => _languageRetentionScope;
    internal Exception? FormCaptureFailure { get; private set; }
    internal Exception? FirstFormCaptureFailure { get; private set; }
    internal Exception? FormBookkeepingFailure { get; private set; }
    internal Exception? FormDiagnosticFailure { get; private set; }
    internal Exception? ClosedSnapshotFailure { get; private set; }
    internal LanguageSaveOperation? LastFormSave { get; private set; }
    internal LocalePackImportOperation? LastPackImportOperation { get; private set; }
    internal sealed class LocalePackImportOperation(LanguageViewModel owner)
    {
        internal LanguageViewModel OriginalOwner { get; } = owner;
        internal AppLocaleService OriginalService { get; } = owner.Locale;
        internal Task? CommandTask { get; set; }
        internal Task<ChosenAttachment?>? PickerTask { get; set; }
        internal ChosenAttachment? SelectedFile { get; set; }
        internal LocalePackImportReceipt? Receipt { get; set; }
        internal Exception? FirstFailure { get; set; }
        internal Exception? SelectedCleanupFailure { get; set; }
        internal bool SelectedCloseAttempted { get; set; }
    }
    private bool HasUnresolvedPackSelection => LastPackImportOperation?.SelectedCleanupFailure is not null;
    private string PackFailureMessage(LocalePackImportReceipt? receipt = null) => HasUnresolvedPackSelection
        ? AppText.Get(receipt?.FileCommitted == true ? "ui.locale.pack.saved.cleanup.pending" : "ui.locale.pack.cleanup.pending")
        : Locale.PackImportFailureMessage(receipt);
    // Original work remains owned here even if supplemental common bookkeeping fails.
    internal sealed record LanguageSaveValues(string? UiLanguage, string? ContentLanguage, string? FormattingCulture,
        string? CountryCode, string? Currency, string? TimeZone, string? UnitSystem);
    internal sealed class LanguageSaveOperation(LanguageViewModel owner, LanguageSaveOperation? previous)
    {
        internal LanguageViewModel OriginalOwner { get; } = owner;
        internal AppLocaleService OriginalService { get; } = owner.Locale;
        internal LanguageSaveOperation? Previous { get; set; } = previous;
        internal FormRecoverySession<LanguageRawForm>.CaptureAdmission? CaptureAdmission { get; set; }
        internal FormRecoverySession<LanguageRawForm>.ReturnFacts? RequiredReturns { get; set; }
        internal FormRecoverySession<LanguageRawForm>.RetirementPreparation? RetirementPreparation { get; set; }
        internal FormRecoveryRetirementReceipt? RetirementReceipt { get; set; }
        internal LocalePreferenceSaveReceipt? SavedPreferenceAcknowledgement { get; set; }
        internal void BeginOriginalWrite(LocalePreferenceSaveReceipt receipt) => OriginalOwner.BeginOriginalLanguageWrite(this, receipt);
        internal void RetainOriginalWrite(LocalePreferenceSaveReceipt receipt, Task actual) => OriginalOwner.RetainOriginalLanguageWrite(this, receipt, actual);
        internal FormRecoverySession<LanguageRawForm> OriginalRecovery { get; } = owner.FormRecovery;
        internal LanguageSaveValues? SubmittedValues { get; set; }
        internal FormRecoverySession<LanguageRawForm>.SnapshotBorrow? InputReadBorrow { get; set; }
        internal bool InputReadReturned { get; set; }
        internal bool InputReadKnownFailedReturned { get; set; }
        internal Exception? InputReadFailure { get; set; }
        internal FormRecoverySession<LanguageRawForm>.OriginalAction? Frame { get; set; }
        internal LocalePreferenceSaveReceipt? Receipt { get; set; }
        internal Task? ActualCommandTask { get; set; }
        internal Task? OriginalServiceTask { get; set; }
        internal bool ServiceReturnObserved { get; set; }
        internal LocalePreferenceSaveReceipt? ActualReturnedReceipt { get; set; }
        internal object? FirstFailureReceiver { get; set; }
        internal Exception? FirstFailure { get; set; }
        internal Exception? OriginalFailure { get; set; }
        internal Exception? CaptureFailure { get; set; }
        internal Exception? BookkeepingFailure { get; set; }
    }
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
        failures.Attempt(SaveCommand.Cancel); failures.Attempt(ImportPackCommand.Cancel);
        return settled;
    }
    public AppLocaleService Locale { get; }
    internal LocalePreferenceSaveReceipt? LastPreferenceSave { get; private set; }
    public LanguageViewModel(AppLocaleService locale, ILocalAttachmentFiles files)
    {
        Locale = locale; this.files = files;
        var value = locale.Preferences;
        _uiLanguage = value.UiLanguage; _contentLanguage = value.ContentLanguage;
        _formattingCulture = value.FormattingCulture; _countryCode = value.CountryCode;
        _currency = value.Currency; _timeZone = value.TimeZone; _unitSystem = value.UnitSystem;
        _languageRetentionScope = new(16, 1, this);
        _languageHistoryUse = _languageRetentionScope.CreateHistoryUseIdentity(this);
        FormRecovery = new(this, CopyRawInput(), originalStore: null, maximumVersion: long.MaxValue,
            retentionPolicy: new(16, 1), retentionScope: _languageRetentionScope,
            sameOriginalFamilyRoot: this, originalHistoryUseIdentity: _languageHistoryUse);
    }
    private LanguageRawForm CopyRawInput() => new(UiLanguage, ContentLanguage, FormattingCulture,
        CountryCode, Currency, TimeZone, UnitSystem);
    private bool CaptureRawInput()
    {
        if (_stopping) return false;
        try
        {
            FormRecovery.AcceptOwnedInput(CopyRawInput()); FormCaptureFailure = null; return true;
        }
        catch (Exception error)
        { FirstFormCaptureFailure ??= error; FormCaptureFailure = error; return false; }
    }
    private void InputChanged() { _inputRevision++; CaptureRawInput(); }
    private void RecordBookkeepingFailure(LanguageSaveOperation operation, Exception error)
    {
        operation.BookkeepingFailure ??= error; FormBookkeepingFailure ??= error;
        // Reporting is borrowed code; neither its fault nor common bookkeeping abandons the producer.
        try { RecordOperationFailure(error); }
        catch (Exception diagnostic) { FormDiagnosticFailure ??= diagnostic; }
    }
    private void RecordFormFailure(LanguageSaveOperation operation, object receiver, Exception error)
    {
        operation.OriginalFailure ??= error;
        var first = operation.Receipt?.FirstFailure ?? error;
        if (operation.FirstFailure is null)
        { operation.FirstFailureReceiver = receiver; operation.FirstFailure = first; }
        if (operation.Frame is not { } frame) return;
        try
        {
            // A cleanup envelope can report an earlier original body FIRST; later
            // presentation failures still keep their own actual object and order.
            if (frame.FirstFailure is null && !ReferenceEquals(first, error))
                FormRecovery.RecordActionFailure(frame, receiver, first);
            FormRecovery.RecordActionFailure(frame, receiver, error);
        }
        catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
    }
    public bool IsDirty => Locale.HasUnresolvedSave || Locale.HasUnresolvedPackImport || HasUnresolvedPackSelection
        || FormCaptureFailure is not null || FormBookkeepingFailure is not null
        || UiLanguage != Locale.Preferences.UiLanguage || ContentLanguage != Locale.Preferences.ContentLanguage
        || FormattingCulture != Locale.Preferences.FormattingCulture || !string.Equals(CountryCode, Locale.Preferences.CountryCode, StringComparison.OrdinalIgnoreCase)
        || !string.Equals(Currency, Locale.Preferences.Currency, StringComparison.OrdinalIgnoreCase) || TimeZone != Locale.Preferences.TimeZone
        || UnitSystem != Locale.Preferences.UnitSystem;
    [RelayCommand] private void Discard()
    {
        var previousBorrow = _languageDiscardBorrow; _languageDiscardBorrow = new object();
        try { DiscardCore(); }
        finally { _languageDiscardBorrow = previousBorrow; }
    }
    private void DiscardCore()
    {
        if (_stopping || IsSaving) return;
        if (HasUnresolvedPackSelection || Locale.HasUnresolvedPackImport && Locale.PendingPackApplication is null
            || Locale.PackCleanupFailure is not null || Locale.HeldPackCleanup is not null || Locale.UnknownPackCommit is not null)
        { Message = PackFailureMessage(LastPackImportOperation?.Receipt ?? Locale.LastPackImport); return; }
        if (Locale.CleanupFailure is not null)
        { Message = AppText.Get("ui.language.cleanup.pending"); return; }
        try
        {
            var revision = _inputRevision;
            Locale.ReconcileSavedPreferences();
            Locale.ReconcileSavedPack();
            // An Apply callback may have made a newer edit. Explicit reconciliation cannot erase it.
            var newerInput = revision != _inputRevision;
            if (!newerInput) newerInput = ResetEditorToSaved();
            Message = AppText.Get(!newerInput
                ? "ui.departure.language.discarded" : "ui.language.saved.applied.input.kept");
            OnPropertyChanged(nameof(IsDirty));
        }
        catch (Exception error)
        {
            LastPreferenceSave?.RetainPresentationFailure(error);
            var failures = new PresentationCleanup(error);
            failures.Attempt(() => RecordOperationFailure(error));
            failures.Attempt(() => Message = Locale.HasUnresolvedPackImport
                ? PackFailureMessage(LastPackImportOperation?.Receipt ?? Locale.LastPackImport)
                : Locale.PendingApplication is not null ? AppText.Get("ui.language.saved.application.pending") : error.Message);
            failures.Attempt(() => OnPropertyChanged(nameof(IsDirty)));
            failures.ThrowIfFailed();
        }
    }
    private bool ResetEditorToSaved()
    {
        var value = Locale.Preferences;
        // Explicit Discard begins the complete saved seven-field backing tuple before revision/raw capture and borrowed editor observers.
#pragma warning disable MVVMTK0034
        _uiLanguage = value.UiLanguage; _contentLanguage = value.ContentLanguage;
#pragma warning restore MVVMTK0034
        // Explicit Discard continues the same saved seven-field backing tuple before revision/raw capture and borrowed editor observers.
#pragma warning disable MVVMTK0034
        _formattingCulture = value.FormattingCulture; _countryCode = value.CountryCode;
#pragma warning restore MVVMTK0034
        // Explicit Discard completes the same saved seven-field backing tuple before revision/raw capture and borrowed editor observers.
#pragma warning disable MVVMTK0034
        _currency = value.Currency; _timeZone = value.TimeZone; _unitSystem = value.UnitSystem;
#pragma warning restore MVVMTK0034
        var revision = ++_inputRevision; // All seven saved fields precede borrowed editor observers.
        CaptureRawInput(); // One complete saved tuple precedes those observers too.
        var publications = new PresentationCleanup();
        foreach (var property in new[] { nameof(UiLanguage), nameof(ContentLanguage), nameof(FormattingCulture),
            nameof(CountryCode), nameof(Currency), nameof(TimeZone), nameof(UnitSystem) })
        {
            publications.Attempt(() => OnPropertyChanging(property));
            publications.Attempt(() => OnPropertyChanged(property));
        }
        publications.ThrowIfFailed();
        return revision != _inputRevision;
    }
    partial void OnUiLanguageChanged(string value) => InputChanged();
    partial void OnContentLanguageChanged(string value) => InputChanged();
    partial void OnFormattingCultureChanged(string value) => InputChanged();
    partial void OnCountryCodeChanged(string value) => InputChanged();
    partial void OnCurrencyChanged(string value) => InputChanged();
    partial void OnTimeZoneChanged(string value) => InputChanged();
    partial void OnUnitSystemChanged(string value) => InputChanged();
    [ObservableProperty] private string _uiLanguage;
    [ObservableProperty] private string _contentLanguage;
    [ObservableProperty] private string _formattingCulture;
    [ObservableProperty] private string _countryCode;
    [ObservableProperty] private string _currency;
    [ObservableProperty] private string _timeZone;
    public string[] UnitSystems { get; } = ["metric", "imperial"];
    [ObservableProperty] private string _unitSystem;
    [ObservableProperty] private bool _isSaving;
    [ObservableProperty] private string _message = Aquavelle.UI.Localization.AppText.Get("ui.use.language.tags.such.as.en.hi.ta.ar.or.zh.hans.unreviewed");
    [RelayCommand] private Task SaveAsync(CancellationToken ct)
    {
        if (_stopping || IsSaving) return Task.CompletedTask;
        if (Locale.HeldPreferenceReadClose is { } heldRead)
        { PublishHeldPreferenceRead(heldRead); return Task.CompletedTask; } // Actual nonentry command completion; no frame/facts.
        if (Locale.HasUnresolvedPackImport || HasUnresolvedPackSelection)
        { Message = PackFailureMessage(LastPackImportOperation?.Receipt ?? Locale.LastPackImport); return Task.CompletedTask; }
        if (Locale.HasUnresolvedSave)
        {
            Message = AppText.Get(Locale.CleanupFailure is null
                ? "ui.language.saved.application.pending" : "ui.language.cleanup.pending");
            return Task.CompletedTask;
        }
        if (FormBookkeepingFailure is not null) { Message = AppText.Get("retry"); return Task.CompletedTask; }
        RetireCompletedLanguageSaves();
        if (_stopping || IsSaving) return Task.CompletedTask;
        TaskCompletionSource? entered = null;
        var admitted = false;
        // Pure synchronous admission state, before any original borrowed notice.
#pragma warning disable MVVMTK0034
        _isSaving = true;
#pragma warning restore MVVMTK0034
        try
        {
            return ConnectedFeatureViewModel.StartOwned(_operations, () =>
            {
                var operation = CaptureBoundedLanguageSave(out var capacityRefused);
                if (operation is null)
                {
#pragma warning disable MVVMTK0034
                    _isSaving = false;
#pragma warning restore MVVMTK0034
                    if (capacityRefused) PublishLanguageNonentryNotice("ui.local.profile.save.custody.full", requiredHeld: null);
                    else if (!_stopping) Message = AppText.Get("retry");
                    return Task.CompletedTask; // Actual nonentry completion, never a full/child return fact.
                }
                admitted = true;
                LastFormSave = operation;
                // This is the existing genuine admission barrier, not a replacement full Task.
                Task actual;
                try
                {
                    entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    actual = SaveCoreAsync(operation, entered.Task, ct);
                    operation.ActualCommandTask = actual;
                }
                catch (Exception error)
                {
                    admitted = false; // No encompassing Task returned; preserve the charged receiver/error, release only UI admission.
                    RecordFormFailure(operation, this, error);
                    throw;
                }
                if (operation.Frame is { } frame)
                {
                    try { FormRecovery.RetainActionTask(frame, actual); }
                    catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
                }
                return actual;
            }, RecordOperationFailure, () => { if (!_stopping) Message = AppText.Get("retry"); });
        }
        finally
        {
#pragma warning disable MVVMTK0034
            if (!admitted) _isSaving = false;
#pragma warning restore MVVMTK0034
            entered?.TrySetResult();
        }
    }
    private async Task SaveCoreAsync(LanguageSaveOperation operation, Task entered, CancellationToken ct)
    {
        await entered;
        LocalePreferenceSaveReceipt? receipt = null;
        Exception? failure = null;
        try
        {
            if (operation.CaptureFailure is { } refused)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(refused).Throw();
            FormRecovery.BeginOriginalProducer(operation.RequiredReturns!);
            var raw = operation.SubmittedValues
                ?? throw new InvalidOperationException("The original language values were not received.");
            // Keep raw strings before the original country/currency normalization and receipt creation.
            receipt = Locale.CreateSaveReceipt(new(1, raw.UiLanguage!, raw.ContentLanguage!, raw.FormattingCulture!,
                raw.CountryCode!.ToUpperInvariant(), raw.Currency!.ToUpperInvariant(), raw.TimeZone!, raw.UnitSystem!));
            operation.Receipt = receipt; LastPreferenceSave = receipt;
            receipt.CommandTask = operation.ActualCommandTask;
            receipt.OriginalLanguageWrite = operation; // Direct typed original write-slot binding; legacy public saves omit it.
            PublishSaving(true, announce: true);
            if (!_stopping)
            {
                FormRecovery.BeginRequiredReturn(operation.RequiredReturns!, 0);
                var actual = Locale.SaveAsync(receipt, ct);
                operation.OriginalServiceTask = actual; // Original service already retains its write Task.
                try { FormRecovery.RetainRequiredTask(operation.RequiredReturns!, 0, actual); }
                catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
                await actual;
                operation.ActualReturnedReceipt = receipt; operation.ServiceReturnObserved = true;
                if (receipt.FileCommitted && receipt.ApplicationCompleted && receipt.FirstFailure is null
                    && receipt.BodyFailure is null && receipt.ApplyFailure is null && receipt.CleanupFailure is null)
                    operation.SavedPreferenceAcknowledgement = receipt; // The actual Move/Apply service return precedes UI notices.
                try { FormRecovery.ObserveActionReturn(operation.Frame!, receipt); }
                catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
            }
        }
        catch (Exception error)
        {
            receipt?.RetainFirst(error);
            RecordFormFailure(operation, operation.OriginalServiceTask ?? (object)this, error);
            failure = error;
        }

        // Retain the genuine outcome before publishing messages or releasing the editor's busy flag.
        var publications = new PresentationCleanup(failure);
        void Publish(Action action) => publications.Attempt(() =>
        {
            try { action(); }
            catch (Exception error)
            {
                receipt?.RetainPresentationFailure(error);
                RecordFormFailure(operation, this, error); OperationFailure ??= error; throw;
            }
        });
        if (failure is not null) Publish(() => RecordOperationFailure(operation.FirstFailure!));
        if (!_stopping)
        {
            Publish(() => Message = failure is null
                ? receipt!.ApplicationCompleted
                    ? AppText.Get("ui.language.and.regional.preferences.saved") + Locale.Quality
                    : AppText.Get("ui.language.save.not.started")
                : receipt is null ? AppText.Get("ui.language.save.not.started") : FailureMessage(receipt, failure, ct));
            Publish(() => PublishSaving(false));
            Publish(() => OnPropertyChanged(nameof(IsDirty)));
        }
        // Known service refusals are presented; pre-service observers and unknown cleanup remain faults.
        var presented = failure is not null && receipt is { ServiceTask: not null }
            && Locale.CleanupFailure is null && (receipt.FileCommitted
                || failure is ArgumentException or InvalidDataException or TimeZoneNotFoundException or IOException
                || failure is OperationCanceledException && ct.IsCancellationRequested);
        if (!presented || publications.FailureCount > 1) publications.ThrowIfFailed();
    }
    private object _heldReadFeedbackInput = new();
    partial void OnMessageChanging(string value) => _heldReadFeedbackInput = new();
    partial void OnMessageChanged(string value) => _heldReadFeedbackInput = new();
    private bool PublishHeldPreferenceRead(LocalePreferenceReadOperation held) =>
        PublishLanguageNonentryNotice("ui.language.preference.read.close.pending", held);
    private bool PublishLanguageNonentryNotice(string key, LocalePreferenceReadOperation? requiredHeld)
    {
        if (!FormRecovery.TryGetOwnedInputStamp(out var form)) return false;
        var revision = _inputRevision; var feedback = _heldReadFeedbackInput;
        var raw = (UiLanguage, ContentLanguage, FormattingCulture, CountryCode, Currency, TimeZone, UnitSystem);
        var expectedMessage = Message; var capture = FormCaptureFailure; var bookkeeping = FormBookkeepingFailure;
        var save = LastFormSave; var preference = LastPreferenceSave; var pack = LastPackImportOperation;
        var saved = Locale.Preferences;
        bool Current() => !_stopping && !IsSaving && ReferenceEquals(Locale.HeldPreferenceReadClose, requiredHeld)
            && FormRecovery.TryGetOwnedInputStamp(out var current) && ReferenceEquals(current, form) && _inputRevision == revision
            && ReferenceEquals(_heldReadFeedbackInput, feedback) && Message == expectedMessage
            && raw == (UiLanguage, ContentLanguage, FormattingCulture, CountryCode, Currency, TimeZone, UnitSystem)
            && ReferenceEquals(FormCaptureFailure, capture) && ReferenceEquals(FormBookkeepingFailure, bookkeeping)
            && ReferenceEquals(LastFormSave, save) && ReferenceEquals(LastPreferenceSave, preference)
            && ReferenceEquals(LastPackImportOperation, pack) && ReferenceEquals(Locale.Preferences, saved);
        var value = AppText.Get(key);
        if (!Current()) return false;
        if (Message == value) return true;
        OnPropertyChanging(nameof(Message));
        if (!Current()) return false;
#pragma warning disable MVVMTK0034
        _message = value;
#pragma warning restore MVVMTK0034
        OnMessageChanged(value); feedback = _heldReadFeedbackInput; expectedMessage = value;
        if (!Current()) return false;
        OnPropertyChanged(nameof(Message));
        return Current();
    }
    private static string FailureMessage(LocalePreferenceSaveReceipt receipt, Exception error, CancellationToken ct)
    {
        if (receipt.Service.CleanupFailure is not null) return AppText.Get("ui.language.cleanup.pending");
        if (receipt.FileCommitted) return AppText.Get("ui.language.saved.application.pending");
        if (receipt.ServiceTask is null) return AppText.Get("ui.language.save.not.started");
        if (error is OperationCanceledException && ct.IsCancellationRequested) return AppText.Get("ui.saving.was.cancelled");
        if (error is ArgumentException or InvalidDataException or TimeZoneNotFoundException) return error.Message;
        return AppText.Get("ui.language.preferences.could.not.be.saved.your.previous.choices.have");
    }
    private void PublishSaving(bool value, bool announce = false)
    {
        if (IsSaving == value && !announce) return;
        // The language owner commits the complete saved tuple or save-admission state before its original capture/task/notification boundary.
#pragma warning disable MVVMTK0034
        _isSaving = value; // Commit the owner's state before borrowed notification callbacks.
#pragma warning restore MVVMTK0034
        OnPropertyChanging(nameof(IsSaving)); OnPropertyChanged(nameof(IsSaving));
    }
    [RelayCommand] private Task ImportPackAsync(CancellationToken ct)
    {
        if (_stopping || IsSaving) return Task.CompletedTask;
        if (Locale.HasUnresolvedPackImport || HasUnresolvedPackSelection)
        { Message = PackFailureMessage(LastPackImportOperation?.Receipt ?? Locale.LastPackImport); return Task.CompletedTask; }
        if (Locale.HasUnresolvedSave)
        { Message = AppText.Get(Locale.CleanupFailure is null ? "ui.language.saved.application.pending" : "ui.language.cleanup.pending"); return Task.CompletedTask; }
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var admitted = false;
        // The language owner commits the complete saved tuple or save-admission state before its original capture/task/notification boundary.
#pragma warning disable MVVMTK0034
        _isSaving = true;
#pragma warning restore MVVMTK0034
        try
        {
            return ConnectedFeatureViewModel.StartOwned(_operations, () =>
            {
                admitted = true;
                var operation = new LocalePackImportOperation(this);
                LastPackImportOperation = operation;
                var actual = ImportPackCoreAsync(operation, entered.Task, ct);
                operation.CommandTask = actual;
                return actual;
            }, RecordOperationFailure, () => { if (!_stopping) Message = AppText.Get("retry"); });
        }
        // The language owner commits the complete saved tuple or save-admission state before its original capture/task/notification boundary.
#pragma warning disable MVVMTK0034
        finally { if (!admitted) _isSaving = false; entered.TrySetResult(); }
#pragma warning restore MVVMTK0034
    }
    private async Task ImportPackCoreAsync(LocalePackImportOperation operation, Task entered, CancellationToken ct)
    {
        await entered;
        Exception? failure = null;
        try
        {
            PublishSaving(true, announce: true);
            if (!_stopping)
            {
                ct.ThrowIfCancellationRequested();
                var picker = files.ChooseAttachmentAsync(ct); operation.PickerTask = picker;
                var selected = await picker; operation.SelectedFile = selected;
                if (selected is not null)
                {
                    if (!selected.FileName.EndsWith(".aqpack.json", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(AppText.Get("ui.locale.pack.wrong.extension"));
                    var receipt = Locale.CreatePackImportReceipt(selected.Stream); operation.Receipt = receipt;
                    receipt.CommandTask = operation.CommandTask;
                    var actual = Locale.ImportPackAsync(receipt, ct);
                    await actual;
                }
            }
        }
        catch (Exception error)
        { operation.FirstFailure ??= operation.Receipt?.FirstFailure ?? error; failure = error; }
        var outcomes = new PresentationCleanup(failure);
        if (operation.SelectedFile is { } selectedFile)
        {
            try { operation.SelectedCloseAttempted = true; await selectedFile.DisposeAsync(); }
            catch (Exception error)
            {
                operation.SelectedCleanupFailure = error; operation.FirstFailure ??= error;
                outcomes.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw());
            }
        }
        void Publish(Action action) => outcomes.Attempt(() =>
        {
            try { action(); }
            catch (Exception error) { operation.FirstFailure ??= error; OperationFailure ??= error; throw; }
        });
        if (operation.FirstFailure is { } first) Publish(() => RecordOperationFailure(first));
        if (!_stopping)
        {
            Publish(() => Message = Locale.HasUnresolvedPackImport || HasUnresolvedPackSelection
                ? PackFailureMessage(operation.Receipt)
                : operation.Receipt?.ApplicationCompleted == true ? AppText.Get("ui.locale.pack.imported")
                : failure is OperationCanceledException && ct.IsCancellationRequested ? AppText.Get("ui.saving.was.cancelled")
                : failure is ArgumentException or InvalidDataException or System.Text.Json.JsonException or NotSupportedException
                    ? failure.Message : failure is not null ? AppText.Get("ui.locale.pack.unavailable")
                    : AppText.Get("ui.locale.pack.cancelled"));
            Publish(() => PublishSaving(false));
            Publish(() => OnPropertyChanged(nameof(IsDirty)));
        }
        // Known import refusals are presented. Unknown cleanup remains held and faulted; no replay is attempted.
        if (Locale.PackCleanupFailure is not null || Locale.HeldPackCleanup is not null || Locale.UnknownPackCommit is not null || HasUnresolvedPackSelection
            || failure is not null && operation.PickerTask is null
            || outcomes.FailureCount > (failure is null ? 0 : 1)) outcomes.ThrowIfFailed();
    }
    [RelayCommand] private void RemovePack()
    {
        if (_stopping) return;
        if (!_operations.TryReserve(out var reservation)) { if (!_stopping) Message = AppText.Get("retry"); return; }
        // The synchronous producer returns its actual completed task only after file/font callbacks finish.
        Task actual;
        try { RemovePackCore(); actual = Task.CompletedTask; }
        catch { reservation.AbandonBeforeTask(); throw; }
        try { reservation.Bind(actual); }
        catch (Exception error) { RecordOperationFailure(error); throw; }
    }
    private void RemovePackCore()
    {
        if (_stopping || IsSaving) return;
        if (Locale.HasUnresolvedPackImport || HasUnresolvedPackSelection)
        { Message = PackFailureMessage(LastPackImportOperation?.Receipt ?? Locale.LastPackImport); return; }
        try { Locale.RemovePack(); Message = AppText.Get("ui.locale.pack.removed"); }
        catch (IOException) { Message = AppText.Get("ui.locale.pack.unavailable"); }
        catch (UnauthorizedAccessException) { Message = AppText.Get("ui.locale.pack.unavailable"); }
    }
    internal sealed record InitialLocaleEditor(LanguageViewModel Owner, AppLocaleService Service,
        FormRecoverySession<LanguageRawForm>.OwnedInputStamp Form,
        long InputRevision, LanguageSaveOperation? Save, LocalePreferenceSaveReceipt? PreferenceSave,
        LocalePackImportOperation? PackImport, LocaleInitializationOperation? PreviousInitialization,
        LocalePreferenceSaveReceipt? ServiceSave, LocalePackImportReceipt? ServicePack, LocalePreferences Preferences,
        bool Saving, string Message) : IDisposable
    {
        private bool _released;
        internal bool IsBorrowed => !_released;
        public void Dispose()
        {
            if (_released) return;
            _released = true;
            for (var index = 0; index < Owner._initialLanguageBorrows.Count; index++)
                if (ReferenceEquals(Owner._initialLanguageBorrows[index], this))
                { Owner._initialLanguageBorrows.RemoveAt(index); break; }
        }
    }
    internal InitialLocaleEditor CaptureInitialLocaleEditor()
    {
        if (!FormRecovery.TryGetOwnedInputStamp(out var form))
            throw new InvalidOperationException("The original language editor stamp is unavailable.");
        var original = new InitialLocaleEditor(this, Locale, form,
            _inputRevision, LastFormSave, LastPreferenceSave, LastPackImportOperation, Locale.LastInitialization,
            Locale.LastSave, Locale.LastPackImport, Locale.Preferences, IsSaving, Message);
        _initialLanguageBorrows.Add(original); // Actual caller borrow precedes exposure; Main releases in its real finally.
        return original;
    }
    private bool OwnsInitialEditor(InitialLocaleEditor original) => original.IsBorrowed && !_stopping && !IsSaving && !original.Saving
        && ReferenceEquals(original.Owner, this) && ReferenceEquals(original.Service, Locale)
        && _inputRevision == original.InputRevision && FormRecovery.TryGetOwnedInputStamp(out var current)
        && ReferenceEquals(current, original.Form)
        && ReferenceEquals(LastFormSave, original.Save) && ReferenceEquals(LastPreferenceSave, original.PreferenceSave)
        && ReferenceEquals(LastPackImportOperation, original.PackImport);
    private bool OwnsInitialCompletion(InitialLocaleEditor original, LocaleInitializationOperation? operation) =>
        OwnsInitialEditor(original) && !Locale.HasUnresolvedSave && !Locale.HasUnresolvedPackImport
        && (operation is not null ? Locale.OwnsInitialization(operation)
            : ReferenceEquals(Locale.LastInitialization, original.PreviousInitialization)
                && ReferenceEquals(Locale.LastSave, original.ServiceSave)
                && ReferenceEquals(Locale.LastPackImport, original.ServicePack)
                && ReferenceEquals(Locale.Preferences, original.Preferences));
    internal bool CanCompleteInitialLocale(InitialLocaleEditor original, LocaleInitializationOperation operation) =>
        operation.ApplicationCompleted && OwnsInitialCompletion(original, operation);
    internal bool TryReloadInitialLocale(InitialLocaleEditor original, LocaleInitializationOperation operation)
    {
        if (!CanCompleteInitialLocale(original, operation)) return false;
        // Reuse the actual seven-field owned commit; later observers cannot be followed by more setters.
        var laterInput = ResetEditorToSaved();
        return !laterInput && Locale.OwnsInitialization(operation);
    }
    internal bool TryPublishInitialLocaleWarning(InitialLocaleEditor original,
        LocaleInitializationOperation? operation, string warning)
    {
        bool Current() => OwnsInitialCompletion(original, operation) && Message == original.Message;
        if (!Current()) return false;
        if (Message == warning) return true; // Preserve the generated setter's equal-value suppression.
        _heldReadFeedbackInput = new(); // This existing manual writer also retires an older held-read notice before callbacks.
        OnPropertyChanging(nameof(Message));
        if (!Current()) return false;
#pragma warning disable MVVMTK0034
        _message = warning;
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(Message));
        return OwnsInitialCompletion(original, operation);
    }

    public void Reload()
    {
        if (_stopping) return;
        var value = Locale.Preferences;
        UiLanguage = value.UiLanguage; ContentLanguage = value.ContentLanguage; FormattingCulture = value.FormattingCulture;
        CountryCode = value.CountryCode; Currency = value.Currency; TimeZone = value.TimeZone; UnitSystem = value.UnitSystem;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopping = true;
        FormRecovery.CloseInput();
        try { TryRelinquishClosedLanguageInput(out _); }
        catch (Exception error) { ClosedSnapshotFailure ??= error; }
        _operations.CloseAdmission();
        var cleanup = new PresentationCleanup();
        cleanup.Attempt(SaveCommand.Cancel);
        cleanup.Attempt(ImportPackCommand.Cancel);
        cleanup.ThrowIfFailed();
    }
}

// SPDX-License-Identifier: MPL-2.0
using Aquavelle.UI.Platform;
using Aquavelle.Application.DTOs;
using Aquavelle.UI.Features.Connected;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Avalonia.Presentation;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.UI.Features.Onboarding;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aquavelle.UI.Features.Workspace;

public partial class WorkspaceRecoveryViewModel(IWorkspaceArchiveService archives, IWorkspaceArchiveFiles files,
    ILocalAttachmentFiles? snapshotFiles = null, IProjectSnapshotLocalImporter? snapshotImporter = null) : ObservableObject, IDisposable
{
    private readonly ILocalAttachmentFiles? _snapshotFiles = snapshotFiles;
    private readonly IProjectSnapshotLocalImporter? _snapshotImporter = snapshotImporter;
    private SelectedStorageInputUse? _selectedInput;
    internal SelectedStorageInputUse? SelectedInputWork => _selectedInput;

    private readonly CancellationTokenSource _lifetime = new();
    private WorkspaceRestorePreview? _preview;
    private bool _disposed;
    private bool _stopping;
    private bool _stopInitiated;
    private readonly OperationAdmission _operations = new(4);
    internal Exception? OperationFailure { get; private set; }
    private ReturnedRestoreCompletion? _lastReturnedRestore;
    internal WorkspaceRestoreResult? LastReturnedRestoreResult => _lastReturnedRestore?.Result;
    internal Exception? LastReturnedRestorePublicationFailure => _lastReturnedRestore?.PublicationFailure;
    private sealed class ReturnedRestoreCompletion
    {
        public WorkspaceRestoreResult? Result { get; set; }
        public PresentationCleanup Failures { get; } = new();
        public Exception? PublicationFailure { get; set; }
    }
    internal Action<Exception>? OperationDiagnostic { get; set; }
    private void RecordOperationFailure(Exception error)
    { OperationFailure ??= error; OperationDiagnostic?.Invoke(error); }
    internal void SealInteractiveAdmission()
    {
        _stopping = true;
        RetireSnapshotInspectionBacking();
        SealProtectedProjectInspectionState();
        _operations.CloseAdmission();
    }
    internal Task BeginStop(PresentationCleanup failures)
    {
        SealInteractiveAdmission();
        if (_stopInitiated) return SelectedStorageInputUse.JoinOriginalStopAsync(_operations.CloseAdmission(), failures, () => _selectedInput);
        _stopInitiated = true;
        failures.Attempt(NotifySnapshotInspectionCleared);
        failures.Attempt(() => NotifyProtectedProjectStateOnStop(failures));
        var settled = _operations.CloseAdmission();
        if (!_disposed) failures.Attempt(_lifetime.Cancel);
        return SelectedStorageInputUse.JoinOriginalStopAsync(settled, failures, () => _selectedInput);
    }
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private bool _restorePreferences;
    [ObservableProperty] private bool _isBusy;
    private sealed class RecoveryBusyOperation { }
    private RecoveryBusyOperation? _busyOwner;
    // Generated equality suppression keeps a no-op public assignment from retiring the owner.
    partial void OnIsBusyChanging(bool value) => _busyOwner = null;
    private bool BusyCurrent(RecoveryBusyOperation operation) =>
        ReferenceEquals(_busyOwner, operation) && !_disposed && !_stopping;
    private bool TryEnterBusy(RecoveryBusyOperation operation)
    {
        if (IsBusy || _busyOwner is not null || _disposed || _stopping) return false;
        _busyOwner = operation; // Reserve before any borrowed opening observer.
        OnPropertyChanging(nameof(IsBusy));
        if (!BusyCurrent(operation)) return false;
#pragma warning disable MVVMTK0034
        _isBusy = true;
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(IsBusy));
        if (!BusyCurrent(operation)) return false;
        OnPropertyChanged(nameof(CanImportSnapshotLocally));
        OnPropertyChanged(nameof(CanImportProtectedSnapshotLocally));
        return BusyCurrent(operation);
    }
    private AquavelleOnboardingCoordinator? _onboarding;
    private Action? _openBackupPreferences;

    public bool HasOnboardingBackupCoordinator => _onboarding is not null;
    public bool CanChangeBackupDestination => _onboarding is not null && _openBackupPreferences is not null;
    public string ActiveBackupSummary => _onboarding?.CurrentBackupSummary ?? "Local device only (Daily)";

    public void AttachOnboarding(AquavelleOnboardingCoordinator? onboarding, Action? openBackupPreferences = null)
    {
        if (ReferenceEquals(_onboarding, onboarding) && Equals(_openBackupPreferences, openBackupPreferences))
        {
            OnPropertyChanged(nameof(ActiveBackupSummary));
            return;
        }

        if (_onboarding is not null)
        {
            _onboarding.StateChanged -= OnOnboardingStateChanged;
        }

        _onboarding = onboarding;
        _openBackupPreferences = openBackupPreferences;

        if (_onboarding is not null)
        {
            _onboarding.StateChanged += OnOnboardingStateChanged;
        }

        OnPropertyChanged(nameof(HasOnboardingBackupCoordinator));
        OnPropertyChanged(nameof(CanChangeBackupDestination));
        OnPropertyChanged(nameof(ActiveBackupSummary));
        ExportConfiguredPqcBackupCommand.NotifyCanExecuteChanged();
        ChangeBackupDestinationCommand.NotifyCanExecuteChanged();
    }

    private void OnOnboardingStateChanged(object? sender, EventArgs e)
    {
        if (_disposed || _stopping) return;
        OnPropertyChanged(nameof(ActiveBackupSummary));
        ExportConfiguredPqcBackupCommand.NotifyCanExecuteChanged();
        ChangeBackupDestinationCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(HasOnboardingBackupCoordinator))]
    private Task ExportConfiguredPqcBackupAsync() => RunAsync(async ct =>
    {
        if (_onboarding is null) return;
        try
        {
            var result = await _onboarding.ExportPqcBackupToConfiguredDestinationAsync(ct: ct);
            if (_disposed || _stopping) return;
            Message = $"CNSA 2.0 backup sealed ({result.ProviderLabel} · {result.CadenceLabel}): {Path.GetFileName(result.BackupFilePath)}";
        }
        catch (InvalidOperationException ex)
        {
            if (!_disposed && !_stopping)
            {
                Message = ex.Message;
            }
        }
    });

    [RelayCommand(CanExecute = nameof(CanChangeBackupDestination))]
    private void ChangeBackupDestination()
    {
        if (_disposed || _stopping) return;
        _openBackupPreferences?.Invoke();
    }

    [ObservableProperty] private bool _hasPreview;
    [ObservableProperty] private string _previewDescription = string.Empty;
    [ObservableProperty] private string _message = Aquavelle.UI.Localization.AppText.Get("ui.encrypted.recovery.contains.only.local.projects.entries.and.optional.name.currency.preferences.keep");
    public event EventHandler? Restored;

    [RelayCommand] private Task ExportAsync() => RunAsync(async ct =>
    {
        // Finish encryption before choosing a destination; invalid inputs must not affect an old archive.
        await using var encrypted = new MemoryStream();
        var password = Password;
        await Task.Run(() => archives.ExportAsync(encrypted, password, ct), ct);
        ct.ThrowIfCancellationRequested();
        encrypted.Position = 0;
        var result = await files.SaveExportAsync(encrypted, ct);
        if (!result.Saved)
        { if (!_disposed && !_stopping) Message = Aquavelle.UI.Localization.AppText.Get("ui.export.cancelled"); return; }
        if (result.CleanupFailure is { } cleanupFailure)
        {
            try { RecordOperationFailure(cleanupFailure); }
            catch (Exception diagnosticFailure) { OperationFailure = new AggregateException(OperationFailure ?? cleanupFailure, diagnosticFailure); }
        }
        // SaveExportAsync owns the commit point. A later cancellation cannot turn a saved archive into a failed save.
        if (_disposed || _stopping) return;
        Password = string.Empty;
        Message = Aquavelle.UI.Localization.AppText.Get(result.CleanupFailure is null
            ? "ui.encrypted.workspace.exported.keep.the.file.and.its.password.safely"
            : "ui.archive.export.saved.cleanup.warning");
    });

    [RelayCommand] private Task PreviewAsync() => RunAsync(async ct =>
    {
        _preview = null; HasPreview = false;
        var work = SelectedStorageInputUse.Begin(ref _selectedInput);
        await work.UseRestoreAsync(files, ct, async stream =>
        {
            var password = Password;
            var request = Task.Run(() => { var actual = archives.PreviewRestoreAsync(stream, password, ct); work.UnderlyingServiceTask = actual; return actual; }, ct);
            work.RequestTask = request; _preview = await request; work.ActualReturnedValue = _preview;
            ct.ThrowIfCancellationRequested();
            Password = string.Empty;
            PreviewDescription = Aquavelle.UI.Localization.AppText.Format("ui.0.projects.and.1.entries.will.be.added.alongside.your.current.work.existing", Aquavelle.UI.Localization.AppText.Count("count.projects", _preview.ProjectCount), Aquavelle.UI.Localization.AppText.Count("count.entries", _preview.EntryCount));
            HasPreview = true; Message = Aquavelle.UI.Localization.AppText.Get("ui.review.the.archive.before.restoring");
        }, () => Message = Aquavelle.UI.Localization.AppText.Get("ui.restore.cancelled"));
    });

    [RelayCommand] private Task RestoreAsync()
    {
        // Result and presentation failures belong to this exact invocation, never to an earlier restore.
        var completion = new ReturnedRestoreCompletion();
        return RunAsync(async ct =>
        {
            if (_preview is not { } preview || !HasPreview) return;
            var preferences = RestorePreferences;
            var result = await Task.Run(() => archives.RestoreAsync(preview, preferences, ct), ct);
            completion.Result = result;
            CompleteReturnedRestore(result, completion);
        }, completion);
    }
    private void CompleteReturnedRestore(WorkspaceRestoreResult result, ReturnedRestoreCompletion completion)
    {
        // A normal service return includes commit and its awaited disposal. Later UI failure is separate.
        _lastReturnedRestore = completion;
        _preview = null;
        if (_disposed || _stopping)
        {
#pragma warning disable MVVMTK0034
            _hasPreview = false;
#pragma warning restore MVVMTK0034
            return;
        }
        var failures = completion.Failures;
        string? summary = null;
        failures.Attempt(() => summary = Aquavelle.UI.Localization.AppText.Format("ui.restored.0.projects.and.1.entries.2.colliding.ids.were.safely.remapped", Aquavelle.UI.Localization.AppText.Count("count.projects", result.ProjectCount), Aquavelle.UI.Localization.AppText.Count("count.entries", result.EntryCount), Aquavelle.UI.Localization.AppText.Count("count.collisions", result.RemappedIdentifiers)));
        var handlers = Restored?.GetInvocationList() ?? [];
        if (HasPreview)
        {
            if (!_disposed && !_stopping) failures.Attempt(() => OnPropertyChanging(nameof(HasPreview)));
#pragma warning disable MVVMTK0034
            _hasPreview = false;
#pragma warning restore MVVMTK0034
            if (!_disposed && !_stopping) failures.Attempt(() => OnPropertyChanged(nameof(HasPreview)));
        }
        if (summary is not null && !_disposed && !_stopping && Message != summary)
        {
            failures.Attempt(() => OnPropertyChanging(nameof(Message)));
            // A Changing observer can close this original lifetime; do not write a late success status.
            if (!_disposed && !_stopping)
            {
#pragma warning disable MVVMTK0034
                _message = summary;
#pragma warning restore MVVMTK0034
                if (!_disposed && !_stopping) failures.Attempt(() => OnPropertyChanged(nameof(Message)));
            }
        }
        foreach (EventHandler handler in handlers)
            if (!_disposed && !_stopping) failures.Attempt(() => handler(this, EventArgs.Empty));
    }
    private void CompleteReturnedRestoreBusy(RecoveryBusyOperation operation, PresentationCleanup failures)
    {
        if (!ReferenceEquals(_busyOwner, operation)) return;
        if (IsBusy && !_disposed && !_stopping)
            failures.Attempt(() => OnPropertyChanging(nameof(IsBusy)));
        // Even a throwing observer must release this owner, but never a callback-created successor.
        if (!ReferenceEquals(_busyOwner, operation)) return;
        var changed = IsBusy;
#pragma warning disable MVVMTK0034
        _isBusy = false; _busyOwner = null;
#pragma warning restore MVVMTK0034
        if (changed && !_disposed && !_stopping)
        {
            failures.Attempt(() => OnPropertyChanged(nameof(IsBusy)));
            failures.Attempt(() => OnPropertyChanged(nameof(CanImportSnapshotLocally)));
            failures.Attempt(() => OnPropertyChanged(nameof(CanImportProtectedSnapshotLocally)));
        }
    }
    private void RecordReturnedRestoreFailures(ReturnedRestoreCompletion completion)
    {
        try { completion.Failures.ThrowIfFailed(); }
        catch (Exception error)
        {
            // This bounded latest-outcome pair never attaches an old finally's error to a newer result.
            completion.PublicationFailure = error;
            try { RecordOperationFailure(error); }
            catch (Exception diagnosticFailure)
            {
                completion.PublicationFailure = new AggregateException(error, diagnosticFailure);
                OperationFailure = new AggregateException(OperationFailure ?? error, diagnosticFailure);
            }
        }
    }

    [RelayCommand] private void CancelRestore()
    {
        if (_disposed || _stopping) return;
        var cleanup = new PresentationCleanup();
        ClearPrivateRecoveryState(cleanup);
        if (!_disposed && !_stopping)
            cleanup.Attempt(() => Message = Aquavelle.UI.Localization.AppText.Get("ui.restore.cancelled.current.work.is.unchanged"));
        cleanup.ThrowIfFailed();
    }
    private void ClearPrivateRecoveryState(PresentationCleanup cleanup)
    {
        // Commit the actual private state together before any borrowed observer.
        // PreviewDescription and RestorePreferences retain their existing hidden/preference state.
#pragma warning disable MVVMTK0034
        var hadSnapshot = _snapshotInspection is not null;
        RetireSnapshotInspectionBacking();
        var hadProtectedSnapshot = _protectedProjectInspection is not null || _hadProtectedInspectionToNotify;
        var hadProtectedPassword = _protectedProjectPassword != string.Empty || _hadProtectedPasswordToNotify;
        RetireProtectedProjectInspectionBacking();
        var hadPreview = _hasPreview; var hadPassword = _password != string.Empty;
        _preview = null; _hasPreview = false; _password = string.Empty; _protectedProjectPassword = string.Empty;
        _hadProtectedInspectionToNotify = false; _hadProtectedPasswordToNotify = false;
#pragma warning restore MVVMTK0034
        if (hadSnapshot) cleanup.Attempt(NotifySnapshotInspectionCleared);
        if (hadProtectedSnapshot) cleanup.Attempt(() => NotifyProtectedProjectInspectionCleared(notifyPassword: false));
        if (hadPreview) cleanup.Attempt(() => OnPropertyChanged(nameof(HasPreview)));
        if (hadPassword) cleanup.Attempt(() => OnPropertyChanged(nameof(Password)));
        if (hadProtectedPassword) cleanup.Attempt(() => OnPropertyChanged(nameof(ProtectedProjectPassword)));
    }
    private Task RunAsync(Func<CancellationToken, Task> action, ReturnedRestoreCompletion? returnedRestore = null) => _disposed || _stopping
        ? Task.CompletedTask : ConnectedFeatureViewModel.StartOwned(_operations, () => RunCoreAsync(action, returnedRestore),
            RecordOperationFailure, () => { if (!_disposed && !_stopping) Message = Aquavelle.UI.Localization.AppText.Get("retry"); });
    private async Task RunCoreAsync(Func<CancellationToken, Task> action, ReturnedRestoreCompletion? returnedRestore)
    {
        var operation = new RecoveryBusyOperation();
        var failures = returnedRestore?.Failures ?? new PresentationCleanup();
        try
        {
            if (!TryEnterBusy(operation)) return;
            try { await action(_lifetime.Token); }
            catch (Exception error) when (returnedRestore?.Result is not null)
            { returnedRestore.Failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            catch (OperationCanceledException) when (_disposed || _lifetime.IsCancellationRequested) { }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException or NotSupportedException or EndOfStreamException)
            { if (!_disposed && !_stopping) Message = ex.Message.Split(" (Parameter", StringSplitOptions.None)[0]; }
            catch (Exception) { if (!_disposed && !_stopping) Message = Aquavelle.UI.Localization.AppText.Get("ui.recovery.could.not.finish.check.the.destination.file.or.refresh"); }
        }
        catch (Exception error)
        { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        finally
        {
            CompleteReturnedRestoreBusy(operation, failures);
            if (returnedRestore?.Result is not null)
            {
                // Completion and this original Busy release settle before any diagnostic callback.
                RecordReturnedRestoreFailures(returnedRestore);
            }
            else failures.ThrowIfFailed();
        }
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _stopping = true;
        if (_onboarding is not null)
        {
            _onboarding.StateChanged -= OnOnboardingStateChanged;
        }
        var cleanup = new PresentationCleanup();
        cleanup.Attempt(() => _operations.CloseAdmission());
        ClearPrivateRecoveryState(cleanup);
        // Every original mandatory cleanup is attempted once even after an observer or cancellation failure.
        cleanup.Attempt(_lifetime.Cancel);
        cleanup.Attempt(_lifetime.Dispose);
        cleanup.ThrowIfFailed();
    }
}

// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Archives;
using Innvt.Framework.Core.Lifetime;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;

namespace Aquavelle.UI.Features.Workspace;

#pragma warning disable MVVMTK0034 // Original local owner checks surround borrowed notifications.
public partial class WorkspaceRecoveryViewModel
{
    private object _snapshotInput = new();
    private ProjectSnapshotInspection? _snapshotInspection;
    private ProjectExportSnapshotDto? _inspectedSnapshotPayload;
    private string _snapshotInspectionFileName = "";
    private SnapshotInspectionOperation? _snapshotOperation;
    [ObservableProperty] private bool _skipDuplicateSnapshotImports;
    public ProjectSnapshotInspection? SnapshotInspection => _snapshotInspection;
    public bool HasSnapshotInspection => _snapshotInspection is not null;
    public string SnapshotInspectionFileName => _snapshotInspectionFileName;
    public bool CanImportSnapshotLocally => _snapshotImporter is not null && _inspectedSnapshotPayload is not null && !IsBusy;
    public bool CanImportProtectedSnapshotLocally => _snapshotImporter is not null && _protectedSnapshotPayload is not null && !IsBusy;
    public ProjectSnapshotImportResult? LastSnapshotImportResult { get; private set; }
    private sealed class SnapshotInspectionOperation(object input, ProjectSnapshotInspection? priorInspection, string priorFileDisplayName)
    {
        internal object Input { get; } = input;
        internal ProjectSnapshotInspection? PriorInspection { get; set; } = priorInspection;
        internal string PriorFileDisplayName { get; set; } = priorFileDisplayName;
        internal ProjectExportSnapshotDto? ParsedSnapshot { get; set; }
        internal string? SelectedFileDisplayName { get; set; }
        internal Task? FullTask { get; set; }
        internal Task? SelectedUseTask { get; set; }
    }
    // This local tool has no selected connected actor/destination. Selection/clear/closure own its publication.
    private bool SnapshotCurrent(SnapshotInspectionOperation operation) => !_disposed && !_stopping
        && !_lifetime.IsCancellationRequested && ReferenceEquals(_snapshotOperation, operation)
        && ReferenceEquals(_snapshotInput, operation.Input);
    private void RetireSnapshotInspectionBacking()
    {
        _snapshotInput = new(); _snapshotInspection = null; _inspectedSnapshotPayload = null; _snapshotInspectionFileName = "";
        if (!_disposed) return;
        if (_snapshotOperation is { } active)
        {
            active.PriorInspection = null; active.ParsedSnapshot = null; active.PriorFileDisplayName = ""; active.SelectedFileDisplayName = null;
            active.FullTask = null; active.SelectedUseTask = null; _snapshotOperation = null;
        }
        // Only after disposal and clean completion of non-unknown uses may the retained storage wrapper retire.
        if (_selectedInput is { HasUnknownCleanup: false } && (_selectedInput.UseTask is null || _selectedInput.UseTask.IsCompleted))
            _selectedInput = null;
    }
    private void NotifySnapshotInspectionCleared()
    {
        var failures = new PresentationCleanup();
        failures.Attempt(() => OnPropertyChanged(nameof(SnapshotInspectionFileName)));
        failures.Attempt(() => OnPropertyChanged(nameof(SnapshotInspection)));
        failures.Attempt(() => OnPropertyChanged(nameof(HasSnapshotInspection)));
        failures.Attempt(() => OnPropertyChanged(nameof(CanImportSnapshotLocally)));
        failures.ThrowIfFailed();
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)] private Task InspectProjectSnapshotAsync()
    {
        if (_disposed || _stopping || IsBusy || _snapshotOperation is not null) return Task.CompletedTask;
        // Independent Recovery admission/stop join: never connected RequestAsync/AdmitOperation or a network call.
        var original = ConnectedFeatureViewModel.StartOwned(_operations, () =>
        {
            if (_disposed || _stopping || IsBusy || _snapshotOperation is not null) return Task.CompletedTask;
            var priorInspection = _snapshotInspection;
            var priorFileName = _snapshotInspectionFileName;
            RetireSnapshotInspectionBacking();
            var operation = new SnapshotInspectionOperation(_snapshotInput, priorInspection, priorFileName); _snapshotOperation = operation;
            var actual = InspectProjectSnapshotCoreAsync(operation); operation.FullTask = actual; return actual;
        }, RecordOperationFailure, () => { if (!_disposed && !_stopping) Message = AppText.Get("retry"); });
        ObserveSnapshotFault(original);
        return original; // The command and existing roster retain the same actual operation/binding-wrapper Task.
    }
    private static void ObserveSnapshotFault(Task original)
    {
        // The mounted common slot invokes ICommand.Execute. Avoid Toolkit's async-void rethrow while
        // observing this exact Task (including a real binding-failure wrapper), without a second Task,
        // reservation, publication, diagnostic callback or cleanup action.
        if (original.IsCompleted) { _ = original.Exception; return; }
        original.ConfigureAwait(false).GetAwaiter().OnCompleted(() => { _ = original.Exception; });
    }
    private async Task InspectProjectSnapshotCoreAsync(SnapshotInspectionOperation operation)
    {
        var busy = new RecoveryBusyOperation(); var failures = new PresentationCleanup(); var enteredBusy = false;
        bool Current() => SnapshotCurrent(operation) && (!enteredBusy || BusyCurrent(busy) && _isBusy);
        try
        {
            NotifySnapshotInspectionCleared();
            if (!Current() || !TryEnterBusy(busy)) return;
            enteredBusy = true;
            if (!Current()) return;
            var originalFiles = _snapshotFiles ?? throw new NotSupportedException("No local file picker is available.");
            var selected = SelectedStorageInputUse.Begin(ref _selectedInput);
            var use = selected.UseAttachmentAsync(originalFiles, _lifetime.Token, async file =>
            {
                // Even a returned file made obsolete by a picker callback remains owned and is closed by UseAttachmentAsync.
                if (!Current()) return;
                operation.SelectedFileDisplayName = SelectedFileDisplayName(file.FileName);
                if (!Current()) return;
                var actual = ReadSnapshotInspectionAsync(file, selected, operation, _lifetime.Token);
                selected.ReadTask = actual; await actual;
            });
            operation.SelectedUseTask = use; await use;
            if (!Current()) return;
            if (selected.SelectedReceiver is null)
            { PublishSnapshotMessage(operation, AppText.Get("ui.project.snapshot.inspection.cancelled"), Current); return; }
            if (selected.ActualReturnedValue is not ProjectSnapshotInspection result) return;
            var displayName = operation.SelectedFileDisplayName ?? AppText.Get("ui.project.snapshot.inspection.name.unavailable");
            if (operation.PriorInspection is { } prior && Equals(prior, result)
                && string.Equals(operation.PriorFileDisplayName, displayName, StringComparison.Ordinal))
            {
                result = prior;
                selected.ActualReturnedValue = prior;
            }
            operation.PriorInspection = null;
            OnPropertyChanging(nameof(SnapshotInspectionFileName));
            if (!Current()) return;
            OnPropertyChanging(nameof(SnapshotInspection));
            if (!Current()) return;
            _snapshotInspection = result;
            _inspectedSnapshotPayload = operation.ParsedSnapshot;
            _snapshotInspectionFileName = displayName;
            OnPropertyChanged(nameof(SnapshotInspectionFileName));
            if (!Current()) return;
            OnPropertyChanged(nameof(SnapshotInspection));
            if (!Current()) return;
            OnPropertyChanged(nameof(HasSnapshotInspection));
            if (!Current()) return;
            OnPropertyChanged(nameof(CanImportSnapshotLocally));
            if (Current()) PublishSnapshotMessage(operation, AppText.Get("ui.project.snapshot.inspection.received"), Current);
        }
        catch (Exception error)
        {
            failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw());
            if (Current())
            {
                // A real returned inspection stays on the selected use; failure/retirement cannot promote its display.
                _snapshotInspection = null; _inspectedSnapshotPayload = null; _snapshotInspectionFileName = "";
                failures.Attempt(NotifySnapshotInspectionCleared);
                if (Current()) failures.Attempt(() => PublishSnapshotMessage(operation,
                    AppText.Get("ui.project.snapshot.inspection.failed"), Current));
            }
        }
        finally
        {
            CompleteReturnedRestoreBusy(busy, failures);
            if (ReferenceEquals(_snapshotOperation, operation)) _snapshotOperation = null;
            failures.ThrowIfFailed();
        }
    }
    private static string SelectedFileDisplayName(string? name)
    {
        // The provider basename is display context only, never a path/URI, schema hint or authority.
        if (string.IsNullOrWhiteSpace(name) || !UnicodeLimits.Fits(name, 256, 1024)
            || name.Any(character => char.IsControl(character) || character is '/' or '\\' or ':'))
            return AppText.Get("ui.project.snapshot.inspection.name.unavailable");
        return name;
    }
    private static async Task ReadSnapshotInspectionAsync(ChosenAttachment file,
        SelectedStorageInputUse selected, SnapshotInspectionOperation operation, CancellationToken ct)
    {
        // Caller-owned temporary bytes only; no path/MIME/Length/seek authority, cache, file write or upload.
        var buffer = new byte[ProjectSnapshotInspector.MaximumUtf8Bytes + 1]; var length = 0;
        try
        {
            for (;;)
            {
                ct.ThrowIfCancellationRequested();
                var read = await file.Stream.ReadAsync(buffer.AsMemory(length, Math.Min(65536, buffer.Length - length)), ct);
                if (read == 0) break;
                length += read;
                if (length > ProjectSnapshotInspector.MaximumUtf8Bytes)
                    throw new InvalidDataException("The plaintext snapshot exceeds its supported byte limit.");
            }
            // Exact-limit success requires the actual extra EOF read above.
            ct.ThrowIfCancellationRequested();
            var result = ProjectSnapshotInspector.Inspect(buffer.AsMemory(0, length), out var snapshot);
            operation.ParsedSnapshot = snapshot;
            selected.ActualReturnedValue = result; // Retain before any later callback/currentness/close failure.
        }
        finally { Array.Clear(buffer); } // This does not claim zeroization of managed parser strings or OS copies.
    }
    private void PublishSnapshotMessage(SnapshotInspectionOperation operation, string message, Func<bool> current)
    {
        if (!SnapshotCurrent(operation) || !current() || _message == message) return;
        OnPropertyChanging(nameof(Message));
        if (!SnapshotCurrent(operation) || !current()) return;
        _message = message; OnPropertyChanged(nameof(Message));
    }
    [RelayCommand] private void ClearSnapshotInspection()
    {
        if (_disposed || _stopping) return;
        RetireSnapshotInspectionBacking(); var input = _snapshotInput;
        var failures = new PresentationCleanup(); failures.Attempt(NotifySnapshotInspectionCleared);
        if (!_disposed && !_stopping && ReferenceEquals(input, _snapshotInput))
        {
            failures.Attempt(() => OnPropertyChanging(nameof(Message)));
            if (!_disposed && !_stopping && ReferenceEquals(input, _snapshotInput))
            {
                _message = AppText.Get("ui.project.snapshot.inspection.cleared");
                failures.Attempt(() => OnPropertyChanged(nameof(Message)));
            }
        }
        failures.ThrowIfFailed();
    }

    private object _protectedProjectInput = new();
    private string _protectedProjectPassword = string.Empty;
    private ProjectSnapshotInspection? _protectedProjectInspection;
    private ProjectExportSnapshotDto? _protectedSnapshotPayload;
    private string _protectedProjectInspectionFileName = "";
    private ProtectedInspectionOperation? _protectedOperation;
    private bool _hadProtectedInspectionToNotify;
    private bool _hadProtectedPasswordToNotify;

    /// <summary>Transient password for OpaqueV1 protected project inspection; never normalized, trimmed, or capped in UI.</summary>
    public string ProtectedProjectPassword
    {
        get => _protectedProjectPassword;
        set
        {
            if (_disposed || _stopping || string.Equals(_protectedProjectPassword, value, StringComparison.Ordinal)) return;
            OnPropertyChanging(nameof(ProtectedProjectPassword));
            if (_disposed || _stopping) return;
            _protectedProjectPassword = value;
            OnPropertyChanged(nameof(ProtectedProjectPassword));
        }
    }

    public ProjectSnapshotInspection? ProtectedProjectInspection => _protectedProjectInspection;
    public bool HasProtectedProjectInspection => _protectedProjectInspection is not null;
    public string ProtectedProjectInspectionFileName => _protectedProjectInspectionFileName;
    public string ProtectedProjectSelectedFileLine => _protectedProjectInspection is not null
        ? AppText.Format("ui.project.snapshot.inspection.selected.file", LocaleRules.IsolateDisplaySegment(_protectedProjectInspectionFileName))
        : "";
    public string ProtectedProjectClaimedNameLine => _protectedProjectInspection is { } item
        ? AppText.Format("ui.project.snapshot.inspection.claimed.name", LocaleRules.IsolateDisplaySegment(item.ClaimedProjectName))
        : "";
    public string ProtectedProjectClaimedIdLine => _protectedProjectInspection is { } item
        ? AppText.Format("ui.project.snapshot.inspection.claimed.id", item.ClaimedProjectId)
        : "";
    public string ProtectedProjectClaimedRevisionLine => _protectedProjectInspection is { } item
        ? AppText.Format("ui.project.snapshot.inspection.claimed.revision", item.ClaimedRevision)
        : "";
    public string ProtectedProjectTasksLine => _protectedProjectInspection is { } item
        ? AppText.Format("ui.project.snapshot.inspection.tasks", item.TaskCount)
        : "";
    public string ProtectedProjectObservationsLine => _protectedProjectInspection is { } item
        ? AppText.Format("ui.project.snapshot.inspection.observations", item.ObservationCount)
        : "";
    public string ProtectedProjectMediaLine => _protectedProjectInspection is { } item
        ? AppText.Format("ui.project.snapshot.inspection.media", item.AttachmentMetadataCount)
        : "";
    internal ProtectedInspectionOperation? LastProtectedProjectInspection { get; private set; }

    internal sealed class ProtectedInspectionOperation(object input, ProjectSnapshotInspection? priorInspection, string priorFileDisplayName)
    {
        internal object Input { get; } = input;
        internal OperationLocalExceptionKeeper Keeper { get; } = new();
        internal PasswordContainerOperation? ContainerOperation { get; set; }
        internal ProjectSnapshotInspection? PriorInspection { get; set; } = priorInspection;
        internal string PriorFileDisplayName { get; set; } = priorFileDisplayName;
        internal ProjectExportSnapshotDto? ParsedSnapshot { get; set; }
        internal string? SelectedFileDisplayName { get; set; }
        internal bool Oversized { get; set; }
        internal Task? FullTask { get; set; }
        internal Task? SelectedUseTask { get; set; }
    }

    private bool ProtectedInspectionCurrent(ProtectedInspectionOperation operation) => !_disposed && !_stopping
        && !_lifetime.IsCancellationRequested && ReferenceEquals(_protectedOperation, operation)
        && ReferenceEquals(_protectedProjectInput, operation.Input);

    private void SealProtectedProjectInspectionState()
    {
        if (_protectedProjectInspection is not null) _hadProtectedInspectionToNotify = true;
        if (_protectedProjectPassword != string.Empty) _hadProtectedPasswordToNotify = true;
        RetireProtectedProjectInspectionBacking();
        _protectedProjectPassword = string.Empty;
    }

    private void NotifyProtectedProjectStateOnStop(PresentationCleanup failures)
    {
        var notifyInspection = _hadProtectedInspectionToNotify || _protectedProjectInspection is not null;
        var notifyPassword = _hadProtectedPasswordToNotify || _protectedProjectPassword != string.Empty;
        _hadProtectedInspectionToNotify = false;
        _hadProtectedPasswordToNotify = false;
        _protectedProjectPassword = string.Empty;
        if (notifyInspection) failures.Attempt(() => NotifyProtectedProjectInspectionCleared(notifyPassword));
        else if (notifyPassword) failures.Attempt(() => OnPropertyChanged(nameof(ProtectedProjectPassword)));
    }

    private void RetireProtectedProjectInspectionBacking()
    {
        _protectedProjectInput = new();
        _protectedProjectInspection = null;
        _protectedSnapshotPayload = null;
        _protectedProjectInspectionFileName = "";
        if (!_disposed) return;
        if (_protectedOperation is { } active)
        {
            active.PriorInspection = null;
            active.ParsedSnapshot = null;
            active.PriorFileDisplayName = "";
            active.SelectedFileDisplayName = null;
            active.FullTask = null;
            active.SelectedUseTask = null;
            _protectedOperation = null;
        }
        if (_selectedInput is { HasUnknownCleanup: false } && (_selectedInput.UseTask is null || _selectedInput.UseTask.IsCompleted))
            _selectedInput = null;
    }

    private void NotifyProtectedProjectInspectionCleared(bool notifyPassword)
    {
        var failures = new PresentationCleanup();
        failures.Attempt(() => OnPropertyChanged(nameof(ProtectedProjectInspectionFileName)));
        failures.Attempt(() => OnPropertyChanged(nameof(ProtectedProjectInspection)));
        failures.Attempt(() => OnPropertyChanged(nameof(HasProtectedProjectInspection)));
        failures.Attempt(() => OnPropertyChanged(nameof(CanImportProtectedSnapshotLocally)));
        NotifyProtectedProjectDisplayLines(failures);
        if (notifyPassword) failures.Attempt(() => OnPropertyChanged(nameof(ProtectedProjectPassword)));
        failures.ThrowIfFailed();
    }

    private void NotifyProtectedProjectDisplayLines(PresentationCleanup failures)
    {
        failures.Attempt(() => OnPropertyChanged(nameof(ProtectedProjectSelectedFileLine)));
        failures.Attempt(() => OnPropertyChanged(nameof(ProtectedProjectClaimedNameLine)));
        failures.Attempt(() => OnPropertyChanged(nameof(ProtectedProjectClaimedIdLine)));
        failures.Attempt(() => OnPropertyChanged(nameof(ProtectedProjectClaimedRevisionLine)));
        failures.Attempt(() => OnPropertyChanged(nameof(ProtectedProjectTasksLine)));
        failures.Attempt(() => OnPropertyChanged(nameof(ProtectedProjectObservationsLine)));
        failures.Attempt(() => OnPropertyChanged(nameof(ProtectedProjectMediaLine)));
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)] private Task InspectProtectedProjectSnapshotAsync()
    {
        if (_disposed || _stopping || IsBusy || _snapshotOperation is not null || _protectedOperation is not null)
            return Task.CompletedTask;
        var original = ConnectedFeatureViewModel.StartOwned(_operations, () =>
        {
            if (_disposed || _stopping || IsBusy || _snapshotOperation is not null || _protectedOperation is not null)
                return Task.CompletedTask;
            var priorInspection = _protectedProjectInspection;
            var priorFileName = _protectedProjectInspectionFileName;
            var capturedPassword = _protectedProjectPassword;
            RetireProtectedProjectInspectionBacking();
            var operation = new ProtectedInspectionOperation(_protectedProjectInput, priorInspection, priorFileName);
            _protectedOperation = operation;
            LastProtectedProjectInspection = operation;
            var actual = InspectProtectedProjectSnapshotCoreAsync(operation, capturedPassword);
            operation.FullTask = actual;
            return actual;
        }, RecordOperationFailure, () => { if (!_disposed && !_stopping) Message = AppText.Get("retry"); });
        ObserveSnapshotFault(original);
        return original;
    }

    private async Task InspectProtectedProjectSnapshotCoreAsync(ProtectedInspectionOperation operation, string capturedPassword)
    {
        var busy = new RecoveryBusyOperation();
        var failures = new PresentationCleanup();
        var enteredBusy = false;
        byte[]? passwordUtf8 = null;
        bool Current() => ProtectedInspectionCurrent(operation) && (!enteredBusy || BusyCurrent(busy) && _isBusy);

        try
        {
            NotifyProtectedProjectInspectionCleared(notifyPassword: false);
            if (!Current() || !TryEnterBusy(busy)) return;
            enteredBusy = true;
            if (!Current()) return;

            if (_selectedInput is { HasUnknownCleanup: true, OutcomeFailure: { } heldFailure })
                ExceptionDispatchInfo.Capture(heldFailure).Throw();

            var originalFiles = _snapshotFiles ?? throw new NotSupportedException("No local file picker is available.");
            passwordUtf8 = PasswordContainerFormat.EncodePassword(capturedPassword);
            if (!Current()) return;

            var selected = SelectedStorageInputUse.Begin(ref _selectedInput);
            var use = selected.UseAttachmentAsync(originalFiles, _lifetime.Token, async file =>
            {
                if (!Current()) return;
                operation.SelectedFileDisplayName = SelectedFileDisplayName(file.FileName);
                if (!Current()) return;
                var actual = ReadAndInspectProtectedProjectAsync(file, selected, passwordUtf8, operation, _lifetime.Token);
                selected.ReadTask = actual;
                await actual;
            });
            operation.SelectedUseTask = use;
            await use;
            if (!Current()) return;
            if (selected.SelectedReceiver is null)
            {
                PublishProtectedMessage(operation, AppText.Get("ui.project.inspection.protected.cancelled"), Current);
                return;
            }
            if (selected.ActualReturnedValue is not ProjectSnapshotInspection result) return;
            var displayName = operation.SelectedFileDisplayName ?? AppText.Get("ui.project.snapshot.inspection.name.unavailable");
            if (operation.PriorInspection is { } prior && Equals(prior, result)
                && string.Equals(operation.PriorFileDisplayName, displayName, StringComparison.Ordinal))
            {
                result = prior;
                selected.ActualReturnedValue = prior;
            }
            operation.PriorInspection = null;

            if (_protectedProjectPassword != string.Empty)
            {
                try { OnPropertyChanging(nameof(ProtectedProjectPassword)); }
                finally { _protectedProjectPassword = string.Empty; }
                if (!Current()) return;
                OnPropertyChanged(nameof(ProtectedProjectPassword));
                if (!Current()) return;
            }

            OnPropertyChanging(nameof(ProtectedProjectInspectionFileName));
            if (!Current()) return;
            OnPropertyChanging(nameof(ProtectedProjectInspection));
            if (!Current()) return;
            _protectedProjectInspection = result;
            _protectedSnapshotPayload = operation.ParsedSnapshot;
            _protectedProjectInspectionFileName = displayName;
            OnPropertyChanged(nameof(ProtectedProjectInspectionFileName));
            if (!Current()) return;
            OnPropertyChanged(nameof(ProtectedProjectInspection));
            if (!Current()) return;
            OnPropertyChanged(nameof(HasProtectedProjectInspection));
            if (!Current()) return;
            OnPropertyChanged(nameof(CanImportProtectedSnapshotLocally));
            var lineFailures = new PresentationCleanup();
            NotifyProtectedProjectDisplayLines(lineFailures);
            lineFailures.ThrowIfFailed();
            if (Current()) PublishProtectedMessage(operation, AppText.Get("ui.project.inspection.protected.received"), Current);
        }
        catch (Exception error)
        {
            operation.Keeper.RetainFirst(error is SelectedStorageInputCleanupException cleanup && cleanup.BodyFailure is { } body ? body : error);
            failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw());
            if (Current())
            {
                _protectedProjectInspection = null;
                _protectedSnapshotPayload = null;
                _protectedProjectInspectionFileName = "";
                failures.Attempt(() => NotifyProtectedProjectInspectionCleared(notifyPassword: false));
                if (Current())
                {
                    var messageKey = error switch
                    {
                        SelectedStorageInputCleanupException => "ui.project.inspection.protected.failed",
                        ArgumentNullException => "ui.project.inspection.protected.password.required",
                        ArgumentOutOfRangeException => string.IsNullOrEmpty(capturedPassword)
                            ? "ui.project.inspection.protected.password.required"
                            : "ui.project.inspection.protected.password.too.long",
                        EncoderFallbackException => "ui.project.inspection.protected.password.invalid",
                        ArgumentException => "ui.project.inspection.protected.password.invalid",
                        FormatException => "ui.project.inspection.protected.unsupported.format",
                        CryptographicException => "ui.project.inspection.protected.authentication.failed",
                        InvalidDataException => operation.Oversized
                            ? "ui.project.inspection.protected.too.large"
                            : "ui.project.inspection.protected.invalid.payload",
                        _ => "ui.project.inspection.protected.failed"
                    };
                    failures.Attempt(() => PublishProtectedMessage(operation, AppText.Get(messageKey), Current));
                }
            }
        }
        finally
        {
            if (passwordUtf8 is not null) CryptographicOperations.ZeroMemory(passwordUtf8);
            CompleteReturnedRestoreBusy(busy, failures);
            if (ReferenceEquals(_protectedOperation, operation)) _protectedOperation = null;
            failures.ThrowIfFailed();
        }
    }

    private static async Task ReadAndInspectProtectedProjectAsync(ChosenAttachment file,
        SelectedStorageInputUse selected, byte[] passwordUtf8, ProtectedInspectionOperation operation, CancellationToken ct)
    {
        const int maxWireBytes = ProjectSnapshotInspector.MaximumUtf8Bytes + PasswordContainerFormat.OverheadBytes;
        var wireBuffer = new byte[maxWireBytes + 1];
        var wireLength = 0;
        byte[]? plaintext = null;
        try
        {
            for (;;)
            {
                ct.ThrowIfCancellationRequested();
                var read = await file.Stream.ReadAsync(
                    wireBuffer.AsMemory(wireLength, Math.Min(65536, wireBuffer.Length - wireLength)), ct);
                if (read == 0) break;
                wireLength += read;
                if (wireLength > maxWireBytes)
                {
                    operation.Oversized = true;
                    throw new InvalidDataException(AppText.Get("ui.project.inspection.protected.too.large"));
                }
            }
            ct.ThrowIfCancellationRequested();
            var container = new PasswordContainerOperation(
                PasswordContainerProfile.OpaqueV1,
                ProjectSnapshotInspector.MaximumUtf8Bytes,
                operation.Keeper);
            operation.ContainerOperation = container;
            plaintext = container.Unprotect(wireBuffer.AsSpan(0, wireLength), passwordUtf8, ct);
            ct.ThrowIfCancellationRequested();
            var result = ProjectSnapshotInspector.Inspect(plaintext, out var snapshot);
            operation.ParsedSnapshot = snapshot;
            selected.ActualReturnedValue = result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wireBuffer);
            if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private void PublishProtectedMessage(ProtectedInspectionOperation operation, string message, Func<bool> current)
    {
        if (!ProtectedInspectionCurrent(operation) || !current() || _message == message) return;
        OnPropertyChanging(nameof(Message));
        if (!ProtectedInspectionCurrent(operation) || !current()) return;
        _message = message;
        OnPropertyChanged(nameof(Message));
    }

    [RelayCommand] private void ClearProtectedProjectInspection()
    {
        if (_disposed || _stopping) return;
        var hadPassword = _protectedProjectPassword != string.Empty;
        RetireProtectedProjectInspectionBacking();
        _protectedProjectPassword = string.Empty;
        var input = _protectedProjectInput;
        var failures = new PresentationCleanup();
        failures.Attempt(() => NotifyProtectedProjectInspectionCleared(hadPassword));
        if (!_disposed && !_stopping && ReferenceEquals(input, _protectedProjectInput))
        {
            failures.Attempt(() => OnPropertyChanging(nameof(Message)));
            if (!_disposed && !_stopping && ReferenceEquals(input, _protectedProjectInput))
            {
                _message = AppText.Get("ui.project.inspection.protected.cleared");
                failures.Attempt(() => OnPropertyChanged(nameof(Message)));
            }
        }
        failures.ThrowIfFailed();
    }

    [RelayCommand] private Task ImportInspectedProjectLocallyAsync() => ImportSnapshotPayloadAsync(fromProtected: false);

    [RelayCommand] private Task ImportProtectedProjectLocallyAsync() => ImportSnapshotPayloadAsync(fromProtected: true);

    private Task ImportSnapshotPayloadAsync(bool fromProtected)
    {
        if (_disposed || _stopping) return Task.CompletedTask;
        var importer = _snapshotImporter;
        var payload = fromProtected ? _protectedSnapshotPayload : _inspectedSnapshotPayload;
        if (importer is null || payload is null)
        {
            Message = AppText.Get("ui.project.snapshot.import.unavailable");
            return Task.CompletedTask;
        }
        var policy = SkipDuplicateSnapshotImports
            ? ProjectSnapshotImportConflictPolicy.SkipIfDuplicateProvenance
            : ProjectSnapshotImportConflictPolicy.ImportAsNewCopy;
        return RunAsync(async ct =>
        {
            var request = ToImportRequest(payload);
            var result = await Task.Run(() => importer.ImportAsync(request, policy, ct), ct);
            LastSnapshotImportResult = result;
            if (_disposed || _stopping) return;
            if (result.SkippedDuplicate)
            {
                Message = AppText.Get("ui.project.snapshot.import.duplicate.skipped");
                return;
            }
            if (result.Imported)
            {
                Message = AppText.Format("ui.project.snapshot.import.success", result.TaskCount, result.ObservationCount, result.AttachmentMetadataNotedCount);
                Restored?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    private static ProjectSnapshotImportRequest ToImportRequest(ProjectExportSnapshotDto snapshot) => new(
        Format: snapshot.Format,
        SchemaVersion: snapshot.SchemaVersion,
        ProjectId: snapshot.ProjectId,
        Revision: snapshot.Revision,
        Name: snapshot.Project.Name,
        Description: snapshot.Project.Description,
        Notes: snapshot.Project.Notes,
        Plan: snapshot.Project.Plan,
        SavedProjectIncluded: snapshot.Coverage.SavedProjectIncluded,
        AttachmentBytesIncluded: snapshot.Coverage.AttachmentBytesIncluded,
        Tasks: snapshot.Project.Tasks.Select(t => new ProjectSnapshotImportTask(t.Id, t.Title, t.Completed)).ToArray(),
        Observations: snapshot.Project.Observations.Select(o => new ProjectSnapshotImportObservation(o.Id, o.Subject, o.Value, o.Unit, o.Notes, o.ObservedAtUtc)).ToArray(),
        Attachments: snapshot.Project.Media.Select(m => new ProjectSnapshotImportAttachment(m.Id, m.Revision, m.ContentRevision, m.FileName, m.ContentType, m.SizeBytes, m.Status)).ToArray());
}
#pragma warning restore MVVMTK0034

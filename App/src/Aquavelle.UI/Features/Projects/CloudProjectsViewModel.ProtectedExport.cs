// SPDX-License-Identifier: MPL-2.0
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Archives;
using Innvt.Framework.Core.Lifetime;

#pragma warning disable MVVMTK0034 // Guarded explicit backing mutations under active publication/context checks.
namespace Aquavelle.UI.Features.Projects;

public partial class CloudProjectsViewModel
{
    private string _protectedExportPassword = "";
    private bool _hadProtectedExportPasswordToNotify;
    private ProtectedProjectExportOperation? _lastProtectedExport;

    internal ProtectedProjectExportOperation? LastProtectedExport => _lastProtectedExport;
    internal Exception? ProtectedExportCleanupFailure { get; private set; }

    /// <summary>Transient user-held export password; never normalized, trimmed, capped in UI, or persisted in drafts.</summary>
    public string ProtectedExportPassword
    {
        get => _protectedExportPassword;
        set
        {
            if (IsDisposed || _formInputClosed || string.Equals(_protectedExportPassword, value, StringComparison.Ordinal)) return;
            OnPropertyChanging(nameof(ProtectedExportPassword));
            if (IsDisposed || _formInputClosed) return;
            _protectedExportPassword = value;
            OnPropertyChanged(nameof(ProtectedExportPassword));
        }
    }

    internal enum ProtectedExportOutcome { None, Saved, Cancelled, Unknown, Failed }

    internal sealed class ProtectedProjectExportOperation(OperationLocalExceptionKeeper keeper)
    {
        private readonly List<Exception> _cleanupFailures = [];
        internal OperationLocalExceptionKeeper Keeper { get; } = keeper;
        internal Exception? FirstFailure => Keeper.FirstFailure;
        internal IReadOnlyList<Exception> CleanupFailures => _cleanupFailures.AsReadOnly();
        internal Exception? DiagnosticFailure { get; set; }
        internal PasswordContainerOperation? ContainerOperation { get; set; }
        internal ProtectedExportOutcome Outcome { get; set; }
        internal void AddCleanupFailure(Exception error)
        {
            if (!_cleanupFailures.Any(existing => ReferenceEquals(existing, error)))
                _cleanupFailures.Add(error);
        }
    }

    private void SealProtectedExportPassword()
    {
        if (_protectedExportPassword != "") _hadProtectedExportPasswordToNotify = true;
        _protectedExportPassword = "";
    }

    private void ClearProtectedExportPassword(PresentationCleanup cleanup)
    {
        var hadPassword = _protectedExportPassword != "" || _hadProtectedExportPasswordToNotify;
        _hadProtectedExportPasswordToNotify = false;
        if (!hadPassword) return;
        if (_protectedExportPassword != "")
        {
            cleanup.Attempt(() => OnPropertyChanging(nameof(ProtectedExportPassword)));
            _protectedExportPassword = "";
        }
        cleanup.Attempt(() => OnPropertyChanged(nameof(ProtectedExportPassword)));
    }

    private void ClearProtectedExportPassword(ReadRetirement clear)
    {
        if (_hadProtectedExportPasswordToNotify)
        {
            _hadProtectedExportPasswordToNotify = false;
            clear.NotifyView(nameof(ProtectedExportPassword));
        }
        if (_protectedExportPassword != "")
            clear.Value(nameof(ProtectedExportPassword), _protectedExportPassword, "", () => _protectedExportPassword = "", viewOnly: true);
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)] private Task ExportProtectedProjectAsync()
    {
        if (IsDisposed || _formInputClosed || IsBusy) return Task.CompletedTask;
        var read = CaptureRead(nameof(Selected), nameof(ProtectedExportPassword));
        if (Selected is not { } selected)
        {
            read.Status(AppText.Get("ui.project.export.choose.saved"));
            return Task.CompletedTask;
        }
        var password = ProtectedExportPassword;
        var archiveFiles = _archiveFiles;
        var profileId = Session.CurrentProfile?.Id;
        var accountId = Session.Account?.AccountId;
        read.WatchRows(Projects, () => Projects);
        read.TargetCurrent = () => !IsDisposed && !_formInputClosed && ReferenceEquals(Selected, selected)
            && Projects.Any(item => ReferenceEquals(item, selected));

        ProtectedProjectExportOperation? activeOperation = null;
        var original = StartRead(read, async (current, client, ct) =>
        {
            current.Check();
            ct.ThrowIfCancellationRequested();
            if (IsDisposed || _formInputClosed) return;
            if (profileId is not { } activeProfileId || accountId is not { } activeAccountId)
                throw new InvalidOperationException(AppText.Get("ui.sign.in.and.select.a.profile.for.this.action"));

            byte[]? passwordUtf8 = null;
            byte[]? plaintext = null;
            byte[]? ciphertext = null;
            MemoryStream? archiveStream = null;
            var keeper = new OperationLocalExceptionKeeper();
            var operation = new ProtectedProjectExportOperation(keeper);
            activeOperation = operation;
            _lastProtectedExport = operation;

            Exception? bodyFailure = null;
            Exception? pendingThrow = null;
            var throwAsPresentationFailure = false;
            var cleanupFailures = new List<Exception>();

            try
            {
                // Validate/encode exact password and verify destination provider before any network or file IO.
                passwordUtf8 = EncodeProtectedExportPassword(password);
                if (archiveFiles is not { } destinationFiles)
                    throw new NotSupportedException(AppText.Get("ui.project.export.unavailable.on.device"));

                var result = await client.PreviewProjectExportAsync(selected.Id, selected.Revision, ct);
                current.Check();
                ct.ThrowIfCancellationRequested();
                if (IsDisposed || _formInputClosed) return;
                if (result.ProjectId != selected.Id || result.OwnerProfileId != activeProfileId || result.Revision != selected.Revision
                    || result.TaskCount is < 0 or > 100 || result.ObservationCount is < 0 or > 100
                    || result.Media is null || result.Media.Length > 20 || result.ProtectedDownloadAvailable)
                    throw new InvalidDataException(AppText.Get("ui.project.export.scope.incompatible"));

                var snapshot = await client.ReadProjectExportSnapshotAsync(selected.Id, selected.Revision, ct);
                current.Check();
                ct.ThrowIfCancellationRequested();
                if (IsDisposed || _formInputClosed) return;
                if (snapshot.AccountId != activeAccountId || snapshot.OwnerProfileId != activeProfileId
                    || snapshot.ProjectId != selected.Id || snapshot.Revision != selected.Revision
                    || snapshot.Format != ProjectSnapshotInspector.Format || snapshot.SchemaVersion != 1
                    || snapshot.UpdatedAtUtc.Ticks != result.UpdatedAtUtc.Ticks
                    || snapshot.UpdatedAtUtc.Offset != result.UpdatedAtUtc.Offset)
                    throw new InvalidDataException(AppText.Get("ui.project.export.snapshot.incompatible"));

                plaintext = new byte[ProjectExportSnapshotDto.MaximumPlaintextUtf8Bytes];
                int plaintextLength;
                using (var encoded = new MemoryStream(plaintext, writable: true))
                {
                    encoded.SetLength(0);
                    try { JsonSerializer.Serialize(encoded, snapshot, PlatformJsonContext.Default.ProjectExportSnapshotDto); }
                    catch (NotSupportedException error)
                    { throw new InvalidDataException(AppText.Get("ui.project.export.snapshot.bound"), error); }
                    plaintextLength = checked((int)encoded.Length);
                }

                ct.ThrowIfCancellationRequested();
                current.Check();
                if (IsDisposed || _formInputClosed) return;

                ProjectSnapshotInspection inspected;
                try { inspected = ProjectSnapshotInspector.Inspect(plaintext.AsMemory(0, plaintextLength)); }
                catch (InvalidDataException error)
                { throw new InvalidDataException(AppText.Get("ui.project.export.snapshot.validation.failed"), error); }
                if (inspected.TaskCount != result.TaskCount || inspected.ObservationCount != result.ObservationCount
                    || inspected.AttachmentMetadataCount != result.Media.Length
                    || !snapshot.Project.Media.SequenceEqual(result.Media))
                    throw new InvalidDataException(AppText.Get("ui.project.export.snapshot.coverage.changed"));

                current.Check();
                ct.ThrowIfCancellationRequested();
                if (IsDisposed || _formInputClosed) return;

                var container = new PasswordContainerOperation(
                    PasswordContainerProfile.OpaqueV1,
                    PasswordContainerFormat.DefaultMaximumPayloadBytes,
                    keeper);
                operation.ContainerOperation = container;
                ciphertext = container.Protect(plaintext.AsSpan(0, plaintextLength), passwordUtf8, ct);

                current.Check();
                ct.ThrowIfCancellationRequested();
                if (IsDisposed || _formInputClosed) return;

                archiveStream = new MemoryStream(ciphertext, writable: false);
                WorkspaceArchiveExportResult saveResult;
                try
                {
                    saveResult = await destinationFiles.SaveExportAsync(archiveStream, WorkspaceExportKind.ProtectedConnectedProject, ct);
                }
                catch (OperationCanceledException error) when (ct.IsCancellationRequested)
                {
                    keeper.RetainFirst(error);
                    operation.Outcome = ProtectedExportOutcome.Cancelled;
                    throw;
                }
                catch (OperationCanceledException error)
                {
                    keeper.RetainFirst(error);
                    operation.Outcome = ProtectedExportOutcome.Cancelled;
                    current.Status(AppText.Get("ui.project.export.protected.cancelled"));
                    return;
                }
                catch (NotSupportedException error)
                {
                    keeper.RetainFirst(error);
                    operation.Outcome = ProtectedExportOutcome.Failed;
                    throw;
                }
                catch (Exception error)
                {
                    keeper.RetainFirst(error);
                    operation.Outcome = ProtectedExportOutcome.Unknown;
                    if (error is AggregateException aggregate)
                    {
                        for (var i = 1; i < aggregate.InnerExceptions.Count; i++)
                            operation.AddCleanupFailure(aggregate.InnerExceptions[i]);
                    }
                    current.Status(AppText.Get("ui.project.export.protected.outcome.unknown"));
                    return;
                }

                if (!saveResult.Saved)
                {
                    if (saveResult.CleanupFailure is { } cleanupOnUnsaved)
                    {
                        keeper.RetainFirst(cleanupOnUnsaved);
                        operation.AddCleanupFailure(cleanupOnUnsaved);
                        operation.Outcome = ProtectedExportOutcome.Unknown;
                        TryNotifyOperationDiagnostic(cleanupOnUnsaved, operation);
                        current.Status(AppText.Get("ui.project.export.protected.outcome.unknown"));
                        return;
                    }
                    operation.Outcome = ProtectedExportOutcome.Cancelled;
                    current.Status(AppText.Get("ui.project.export.protected.cancelled"));
                    return;
                }

                operation.Outcome = ProtectedExportOutcome.Saved;
                if (saveResult.CleanupFailure is { } handleCleanupFailure)
                {
                    keeper.RetainFirst(handleCleanupFailure);
                    operation.AddCleanupFailure(handleCleanupFailure);
                    TryNotifyOperationDiagnostic(handleCleanupFailure, operation);
                }
                ClearExportPasswordAfterSave(current, password, keeper, operation);
                if (current.Current)
                {
                    current.Status(AppText.Get(saveResult.CleanupFailure is null
                        ? "ui.project.export.protected.saved"
                        : "ui.project.export.protected.saved.cleanup.warning"));
                }
            }
            catch (Exception error)
            {
                if (operation.Outcome == ProtectedExportOutcome.None)
                {
                    operation.Outcome = error is OperationCanceledException
                        ? ProtectedExportOutcome.Cancelled
                        : ProtectedExportOutcome.Failed;
                }
                throwAsPresentationFailure = ReadPublication.IsPresentationFailure(error);
                var unwrapped = ReadPublication.UnwrapPresentationFailure(error);
                keeper.RetainFirst(unwrapped);
                bodyFailure = unwrapped;
                pendingThrow = error;
            }
            finally
            {
                if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext);
                if (ciphertext is not null) CryptographicOperations.ZeroMemory(ciphertext);
                if (passwordUtf8 is not null) CryptographicOperations.ZeroMemory(passwordUtf8);
                if (archiveStream is not null)
                {
                    try { archiveStream.Dispose(); }
                    catch (Exception cleanupError)
                    {
                        keeper.RetainFirst(cleanupError);
                        operation.AddCleanupFailure(cleanupError);
                        cleanupFailures.Add(cleanupError);
                    }
                }
            }

            if (cleanupFailures.Count > 0)
            {
                var first = keeper.FirstFailure!;
                var combined = ReferenceEquals(first, cleanupFailures[0]) && cleanupFailures.Count == 1
                    ? first
                    : new AggregateException(new[] { first }.Concat(cleanupFailures.Where(e => !ReferenceEquals(e, first))));
                throw ReadPublication.MarkPresentationFailure(combined);
            }
            if (pendingThrow is not null)
            {
                if (!ReferenceEquals(keeper.FirstFailure, bodyFailure) && keeper.FirstFailure is { } earlierFirst && bodyFailure is not null)
                {
                    var combined = new AggregateException(earlierFirst, bodyFailure);
                    throw throwAsPresentationFailure ? ReadPublication.MarkPresentationFailure(combined) : combined;
                }
                ExceptionDispatchInfo.Capture(pendingThrow).Throw();
            }
        },
        authenticated: true,
        presentationFailureStatus: () => activeOperation?.Outcome switch
        {
            ProtectedExportOutcome.Saved => AppText.Get(activeOperation.CleanupFailures.Count == 0
                ? "ui.project.export.protected.saved"
                : "ui.project.export.protected.saved.cleanup.warning"),
            ProtectedExportOutcome.Cancelled => AppText.Get("ui.project.export.protected.cancelled"),
            ProtectedExportOutcome.Unknown => AppText.Get("ui.project.export.protected.outcome.unknown"),
            _ => null
        });

        if (original.IsCompleted) { _ = original.Exception; }
        else original.ConfigureAwait(false).GetAwaiter().OnCompleted(() => { _ = original.Exception; });
        return original;
    }

    private static byte[] EncodeProtectedExportPassword(string? password)
    {
        try
        {
            return PasswordContainerFormat.EncodePassword(password!);
        }
        catch (ArgumentNullException error)
        {
            throw new ArgumentException(AppText.Get("ui.project.export.password.required"), error);
        }
        catch (ArgumentOutOfRangeException error)
        {
            var message = string.IsNullOrEmpty(password)
                ? AppText.Get("ui.project.export.password.required")
                : AppText.Get("ui.project.export.password.too.long");
            throw new ArgumentException(message, error);
        }
        catch (EncoderFallbackException error)
        {
            throw new ArgumentException(AppText.Get("ui.project.export.password.invalid"), error);
        }
    }

    private void ClearExportPasswordAfterSave(ReadPublication current, string exportedPassword,
        OperationLocalExceptionKeeper keeper, ProtectedProjectExportOperation operation)
    {
        if (_protectedExportPassword == "") return;
        if (IsDisposed || _formInputClosed)
        {
            _protectedExportPassword = "";
            return;
        }
        if (!current.Current && !string.Equals(_protectedExportPassword, exportedPassword, StringComparison.Ordinal))
            return;
        var failures = new PresentationCleanup();
        if (current.Current)
        {
            try { current.Changing(nameof(ProtectedExportPassword)); }
            catch (Exception error)
            {
                var unwrapped = ReadPublication.UnwrapPresentationFailure(error);
                keeper.RetainFirst(unwrapped);
                operation.AddCleanupFailure(unwrapped);
                failures.Attempt(() => ExceptionDispatchInfo.Capture(unwrapped).Throw());
            }
            _protectedExportPassword = "";
            if (current.Current)
            {
                failures.Attempt(() => OnPropertyChanged(nameof(ProtectedExportPassword)));
            }
        }
        else
        {
            failures.Attempt(() => OnPropertyChanging(nameof(ProtectedExportPassword)));
            _protectedExportPassword = "";
            failures.Attempt(() => OnPropertyChanged(nameof(ProtectedExportPassword)));
        }
        failures.ThrowIfFailed();
    }

    private void TryNotifyOperationDiagnostic(Exception cleanupFailure, ProtectedProjectExportOperation operation)
    {
        ProtectedExportCleanupFailure ??= cleanupFailure;
        try { OperationDiagnostic?.Invoke(cleanupFailure); }
        catch (Exception diagnosticFailure)
        {
            operation.DiagnosticFailure = diagnosticFailure;
            operation.AddCleanupFailure(diagnosticFailure);
            ProtectedExportCleanupFailure = new AggregateException(cleanupFailure, diagnosticFailure);
        }
    }
}
#pragma warning restore MVVMTK0034

// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Application.Interfaces.Platform;

public enum WorkspaceExportKind { LocalBackup, ProtectedConnectedProject }

/// <summary>User-selected archives only; implementations never choose a private app-data file.</summary>
public interface IWorkspaceArchiveFiles
{
    /// <summary>
    /// Saves the completed encrypted archive without truncating an existing destination before commit.
    /// Returns Saved=false when the picker is cancelled. Unsupported providers must refuse before opening
    /// a writable destination. Cancellation is checked before commit; a completed commit is not undone.
    /// The caller retains ownership of <paramref name="encryptedArchive"/>.
    /// </summary>
    Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default);
    Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, WorkspaceExportKind kind, CancellationToken ct = default) => kind switch
    {
        WorkspaceExportKind.LocalBackup => SaveExportAsync(encryptedArchive, ct),
        WorkspaceExportKind.ProtectedConnectedProject => Task.FromException<WorkspaceArchiveExportResult>(
            new NotSupportedException("Protected connected-project export is not supported by this archive provider.")),
        _ => Task.FromException<WorkspaceArchiveExportResult>(new ArgumentOutOfRangeException(nameof(kind)))
    };
    Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default);
}

/// <summary>A completed commit stays saved even when releasing its selected provider handle fails.</summary>
public sealed record WorkspaceArchiveExportResult(bool Saved, Exception? CleanupFailure = null);

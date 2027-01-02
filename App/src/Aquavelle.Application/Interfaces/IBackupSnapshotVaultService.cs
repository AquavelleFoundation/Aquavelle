// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Application.Interfaces;

/// <summary>Result describing consistent SQLCipher snapshot artifacts produced inside migration staging.</summary>
public sealed record AquavelleBackupSnapshotExportResult(
    IReadOnlyList<string> ArtifactRelativePaths,
    long TotalBytes,
    int DatabaseSchemaVersion);

/// <summary>
/// Application contract for exporting, integrity-verifying, and restoring encrypted SQLCipher
/// workspace snapshots normalized to <c>journal_mode=DELETE</c> without stray WAL sidecars.
/// </summary>
public interface IBackupSnapshotVaultService
{
    int CurrentDatabaseSchemaVersion { get; }

    Task<string> GetOrCreateKeyFingerprintSha256Async(CancellationToken ct = default);

    Task<long> EstimateBackupSizeBytesAsync(string liveVaultDirectory, CancellationToken ct = default);

    Task<AquavelleBackupSnapshotExportResult> ExportConsistentSnapshotAsync(
        string liveVaultDirectory,
        string stagingDirectory,
        string backupId,
        CancellationToken ct = default);

    Task<bool> VerifySnapshotArtifactAsync(
        string artifactPath,
        string expectedKeyFingerprintSha256,
        CancellationToken ct = default);

    Task RestoreVerifiedSnapshotAsync(
        string sourceDirectory,
        string liveVaultDirectory,
        IReadOnlyList<string> artifactRelativePaths,
        string expectedKeyFingerprintSha256,
        CancellationToken ct = default);
}

// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Application.DTOs;

/// <summary>
/// Authenticated, NSA CNSA 2.0 post-quantum encrypted backup bundle:
/// sealed with <c>INNVTKE1</c> (<c>ML-KEM-1024 + HKDF-SHA-512 + AES-256-GCM</c>) and
/// signed (verify-before-decrypt) with FIPS 204 <c>ML-DSA-87</c> using context <c>"aquavelle-backup-v1"</c>.
/// </summary>
public sealed record PqcWorkspaceBackupBundle(
    string Schema,
    string BackupId,
    string AppId,
    DateTimeOffset CreatedAtUtc,
    string KemAlgorithm,
    string EnvelopeMagic,
    string SignatureAlgorithm,
    string SignatureContext,
    string SignerPublicKeyFingerprintSha384Hex,
    string EnvelopeSha512Hex,
    string EnvelopeBase64,
    string SignatureBase64);

/// <summary>Fail-closed preview outcome when opening a CNSA 2.0 <c>INNVTKE1</c> backup bundle.</summary>
public sealed record PqcWorkspaceBackupPreviewResult(
    bool Succeeded,
    WorkspaceRestorePreview? Preview,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static PqcWorkspaceBackupPreviewResult Success(WorkspaceRestorePreview preview) =>
        new(true, preview, null, null);

    public static PqcWorkspaceBackupPreviewResult Fail(string code, string message) =>
        new(false, null, code, message);
}

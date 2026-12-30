// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;

namespace Aquavelle.Application.Interfaces;

/// <summary>
/// CNSA 2.0 (<c>INNVTKE1</c> ML-KEM-1024 + HKDF-SHA-512 + AES-256-GCM, signed by FIPS 204 ML-DSA-87)
/// local workspace backup and fail-closed restore verification service.
/// </summary>
public interface IPqcWorkspaceArchiveService
{
    (byte[] PublicKey, byte[] PrivateKey) GenerateBackupEncryptionKeyPair();

    (byte[] PublicKey, byte[] PrivateKey) GenerateBackupSigningKeyPair();

    Task<PqcWorkspaceBackupBundle> ExportPqcBackupAsync(
        ReadOnlyMemory<byte> recipientMlKem1024PublicKey,
        ReadOnlyMemory<byte> signerMlDsa87PublicKey,
        ReadOnlyMemory<byte> signerMlDsa87PrivateKey,
        string? backupId = null,
        CancellationToken ct = default);

    Task ExportPqcBackupStreamAsync(
        Stream destination,
        ReadOnlyMemory<byte> recipientMlKem1024PublicKey,
        ReadOnlyMemory<byte> signerMlDsa87PublicKey,
        ReadOnlyMemory<byte> signerMlDsa87PrivateKey,
        string? backupId = null,
        CancellationToken ct = default);

    Task<PqcWorkspaceBackupPreviewResult> TryPreviewPqcBackupAsync(
        Stream source,
        ReadOnlyMemory<byte> recipientMlKem1024PrivateKey,
        ReadOnlyMemory<byte> expectedSignerMlDsa87PublicKey,
        CancellationToken ct = default);

    PqcWorkspaceBackupPreviewResult TryPreviewPqcBackupBundle(
        PqcWorkspaceBackupBundle bundle,
        ReadOnlySpan<byte> recipientMlKem1024PrivateKey,
        ReadOnlySpan<byte> expectedSignerMlDsa87PublicKey);
}

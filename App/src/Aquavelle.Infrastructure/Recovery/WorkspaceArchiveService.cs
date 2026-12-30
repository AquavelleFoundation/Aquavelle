// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Domain.Entities;
using Aquavelle.Infrastructure.Data;
using Aquavelle.Infrastructure.Services;
using Innvt.Framework.Contracts.Crypto;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aquavelle.Infrastructure.Recovery;

/// <summary>Portable recovery of local work. Device keys, sessions and cloud content never enter this format.</summary>
public sealed class WorkspaceArchiveService : IWorkspaceArchiveService, IPqcWorkspaceArchiveService
{
    internal const int MaximumPayloadBytes = 32 * 1024 * 1024;
    private const int DerivationIterations = 600000;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("AQVBACK1");

    private readonly LocalDatabaseFactory _factory;
    private readonly PqcWorkspaceBackupCodec _pqcCodec;

    public WorkspaceArchiveService(LocalDatabaseFactory factory) : this(factory, null) { }

    public WorkspaceArchiveService(LocalDatabaseFactory factory, IPqcCryptoProvider? pqcCrypto)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
        _pqcCodec = new PqcWorkspaceBackupCodec(pqcCrypto);
    }

    public (byte[] PublicKey, byte[] PrivateKey) GenerateBackupEncryptionKeyPair() =>
        _pqcCodec.GenerateEncryptionKeyPair();

    public (byte[] PublicKey, byte[] PrivateKey) GenerateBackupSigningKeyPair() =>
        _pqcCodec.GenerateSigningKeyPair();

    public async Task<PqcWorkspaceBackupBundle> ExportPqcBackupAsync(
        ReadOnlyMemory<byte> recipientMlKem1024PublicKey,
        ReadOnlyMemory<byte> signerMlDsa87PublicKey,
        ReadOnlyMemory<byte> signerMlDsa87PrivateKey,
        string? backupId = null,
        CancellationToken ct = default)
    {
        var archive = await CaptureWorkspaceArchiveAsync(ct).ConfigureAwait(false);
        return _pqcCodec.SealWorkspaceArchive(
            archive,
            recipientMlKem1024PublicKey.Span,
            signerMlDsa87PublicKey.Span,
            signerMlDsa87PrivateKey.Span,
            backupId);
    }

    public async Task ExportPqcBackupStreamAsync(
        Stream destination,
        ReadOnlyMemory<byte> recipientMlKem1024PublicKey,
        ReadOnlyMemory<byte> signerMlDsa87PublicKey,
        ReadOnlyMemory<byte> signerMlDsa87PrivateKey,
        string? backupId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var bundle = await ExportPqcBackupAsync(
            recipientMlKem1024PublicKey,
            signerMlDsa87PublicKey,
            signerMlDsa87PrivateKey,
            backupId,
            ct).ConfigureAwait(false);
        await JsonSerializer.SerializeAsync(
            destination,
            bundle,
            WorkspaceArchiveJsonContext.Default.PqcWorkspaceBackupBundle,
            ct).ConfigureAwait(false);
        await destination.FlushAsync(ct).ConfigureAwait(false);
    }

    public async Task<PqcWorkspaceBackupPreviewResult> TryPreviewPqcBackupAsync(
        Stream source,
        ReadOnlyMemory<byte> recipientMlKem1024PrivateKey,
        ReadOnlyMemory<byte> expectedSignerMlDsa87PublicKey,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        using var bounded = new MemoryStream();
        var chunk = new byte[16384];
        int read;
        while ((read = await source.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (bounded.Length + read > PqcWorkspaceBackupCodec.MaximumBundleBytes)
                return PqcWorkspaceBackupPreviewResult.Fail("bundle_too_large", "The CNSA 2.0 backup bundle exceeds the maximum allowed size.");
            bounded.Write(chunk, 0, read);
        }

        if (bounded.Length == 0)
            return PqcWorkspaceBackupPreviewResult.Fail("malformed_bundle", "The CNSA 2.0 backup bundle is empty.");

        try
        {
            var bundle = JsonSerializer.Deserialize(bounded.GetBuffer().AsSpan(0, (int)bounded.Length), WorkspaceArchiveJsonContext.Default.PqcWorkspaceBackupBundle);
            if (bundle is null)
                return PqcWorkspaceBackupPreviewResult.Fail("malformed_bundle", "The CNSA 2.0 backup bundle payload is empty.");

            return _pqcCodec.TryOpenWorkspaceArchive(
                bundle,
                recipientMlKem1024PrivateKey.Span,
                expectedSignerMlDsa87PublicKey.Span);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return PqcWorkspaceBackupPreviewResult.Fail("malformed_bundle", "The file is not a valid Aquavelle CNSA 2.0 backup bundle.");
        }
    }

    public PqcWorkspaceBackupPreviewResult TryPreviewPqcBackupBundle(
        PqcWorkspaceBackupBundle bundle,
        ReadOnlySpan<byte> recipientMlKem1024PrivateKey,
        ReadOnlySpan<byte> expectedSignerMlDsa87PublicKey) =>
        _pqcCodec.TryOpenWorkspaceArchive(bundle, recipientMlKem1024PrivateKey, expectedSignerMlDsa87PublicKey);

    public async Task ExportAsync(Stream destination, string password, CancellationToken ct = default)
    {
        ValidatePassword(password);
        var archive = await CaptureWorkspaceArchiveAsync(ct).ConfigureAwait(false);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(archive, WorkspaceArchiveJsonContext.Default.WorkspaceArchive);
        byte[]? key = null;
        try
        {
            if (plaintext.Length > MaximumPayloadBytes) throw new InvalidDataException("This workspace is too large for a portable archive. No local data was changed.");
            var header = new byte[40];
            Magic.CopyTo(header, 0);
            RandomNumberGenerator.Fill(header.AsSpan(8, 16));
            RandomNumberGenerator.Fill(header.AsSpan(24, 12));
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(36), plaintext.Length);
            key = DeriveKey(password, header.AsSpan(8, 16));
            var ciphertext = new byte[plaintext.Length];
            var tag = new byte[16];
            using (var cipher = new AesGcm(key, tag.Length))
                cipher.Encrypt(header.AsSpan(24, 12), plaintext, ciphertext, tag, header);
            ct.ThrowIfCancellationRequested();
            await destination.WriteAsync(header, ct).ConfigureAwait(false);
            await destination.WriteAsync(tag, ct).ConfigureAwait(false);
            await destination.WriteAsync(ciphertext, ct).ConfigureAwait(false);
            await destination.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            if (key is not null) CryptographicOperations.ZeroMemory(key);
        }
    }

    public async Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default)
    {
        ValidatePassword(password);
        var header = new byte[40];
        await source.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        if (!header.AsSpan(0, 8).SequenceEqual(Magic)) throw new InvalidDataException("Choose an Aquavelle encrypted workspace archive.");
        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(36));
        if (length <= 0 || length > MaximumPayloadBytes) throw new InvalidDataException("The archive is too large or has an unsupported format.");
        var tag = new byte[16];
        var ciphertext = new byte[length];
        await source.ReadExactlyAsync(tag, ct).ConfigureAwait(false);
        await source.ReadExactlyAsync(ciphertext, ct).ConfigureAwait(false);
        if (await source.ReadAsync(new byte[1], ct).ConfigureAwait(false) != 0)
            throw new InvalidDataException("The archive contains unexpected trailing data.");
        var plaintext = new byte[length];
        var key = DeriveKey(password, header.AsSpan(8, 16));
        try
        {
            using (var cipher = new AesGcm(key, tag.Length))
                cipher.Decrypt(header.AsSpan(24, 12), ciphertext, tag, plaintext, header);
            ct.ThrowIfCancellationRequested();
            var archive = JsonSerializer.Deserialize(plaintext, WorkspaceArchiveJsonContext.Default.WorkspaceArchive)
                ?? throw new InvalidDataException("The archive has no workspace.");
            ValidateArchive(archive);
            return new(archive, archive.Projects.Count, archive.Entries.Count);
        }
        catch (CryptographicException ex)
        {
            throw new InvalidDataException("The password is incorrect or the archive was damaged. Your current workspace has been kept.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public async Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var archive = preview.Archive;
        ValidateArchive(archive);
        await using var db = await _factory.CreateAsync(ct).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var existingProjects = (await db.LocalProjects.AsNoTracking().Select(item => item.Id).ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
        var existingEntries = (await db.WorkspaceEntries.AsNoTracking().Select(item => item.Id).ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
        var projectIds = new Dictionary<Guid, Guid>();
        var entryIds = new Dictionary<Guid, Guid>();
        var existingAttachments = (await db.LocalAttachments.AsNoTracking().Select(item => item.Id).ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
        var remapped = 0;
        foreach (var project in archive.Projects)
        {
            var id = AllocateIdentifier(project.Id, existingProjects, ref remapped);
            projectIds.Add(project.Id, id);
            db.LocalProjects.Add(LocalProject.Restore(id, project.Title, project.Description, project.CreatedAtUtc, project.UpdatedAtUtc));
        }
        foreach (var entry in archive.Entries)
        {
            var id = AllocateIdentifier(entry.Id, existingEntries, ref remapped);
            entryIds.Add(entry.Id, id);
            db.WorkspaceEntries.Add(WorkspaceEntry.Restore(id, projectIds[entry.ProjectId], entry.Kind, entry.Title,
                entry.Body, entry.IsCompleted, entry.CreatedAtUtc, entry.UpdatedAtUtc));
        }
        foreach (var attachment in archive.Attachments ?? [])
        {
            var id = AllocateIdentifier(attachment.Id, existingAttachments, ref remapped);
            db.LocalAttachments.Add(LocalAttachment.Create(entryIds[attachment.EntryId], attachment.FileName,
                attachment.ContentType, attachment.Data, id, attachment.CreatedAtUtc));
        }
        if (restorePreferences)
        {
            var current = await db.AppProfiles.OrderBy(item => item.CreatedAtUtc).ThenBy(item => item.Id).FirstAsync(ct).ConfigureAwait(false);
            current.UpdatePreferences(archive.Preferences.DisplayName, archive.Preferences.PreferredCurrency);
        }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new(archive.Projects.Count, archive.Entries.Count, remapped, restorePreferences);
    }

    private static Guid AllocateIdentifier(Guid requested, HashSet<Guid> existing, ref int remapped)
    {
        if (existing.Add(requested)) return requested;
        Guid replacement;
        do replacement = Guid.NewGuid(); while (!existing.Add(replacement));
        remapped++;
        return replacement;
    }

    private static byte[] DeriveKey(string password, ReadOnlySpan<byte> salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, DerivationIterations, HashAlgorithmName.SHA256, 32);

    private static void ValidatePassword(string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length is < 12 or > 1024)
            throw new ArgumentException("Use a recovery password of at least 12 characters and keep it somewhere safe.", nameof(password));
    }

    internal static void ValidateArchive(WorkspaceArchive archive)
    {
        if (archive is null || archive.FormatVersion != 1 || archive.Preferences is null || archive.Projects is null
            || archive.Entries is null || archive.Projects.Count > 5000 || archive.Entries.Count > 50000)
            throw new InvalidDataException("The archive has an unsupported workspace format.");
        AppProfile.ValidatePreferences(archive.Preferences.DisplayName, archive.Preferences.PreferredCurrency);
        var projects = new HashSet<Guid>();
        var entries = new HashSet<Guid>();
        foreach (var project in archive.Projects)
        {
            if (project is null || project.Id == Guid.Empty || !projects.Add(project.Id))
                throw new InvalidDataException("The archive contains an invalid or duplicate project.");
            _ = LocalProject.Restore(project.Id, project.Title, project.Description, project.CreatedAtUtc, project.UpdatedAtUtc);
        }
        foreach (var entry in archive.Entries)
        {
            if (entry is null || entry.Id == Guid.Empty || !entries.Add(entry.Id) || !projects.Contains(entry.ProjectId))
                throw new InvalidDataException("The archive contains an invalid entry or project reference.");
            _ = WorkspaceEntry.Restore(entry.Id, entry.ProjectId, entry.Kind, entry.Title, entry.Body, entry.IsCompleted,
                entry.CreatedAtUtc, entry.UpdatedAtUtc);
        }
        var attachmentIds = new HashSet<Guid>();
        long totalBytes = 0;
        if (archive.Attachments?.Count > 5000) throw new InvalidDataException("The archive contains too many attachments.");
        foreach (var attachment in archive.Attachments ?? [])
        {
            if (attachment is null || attachment.Id == Guid.Empty || !attachmentIds.Add(attachment.Id) || !entries.Contains(attachment.EntryId))
                throw new InvalidDataException("The archive contains an invalid attachment reference.");
            _ = LocalAttachment.Create(attachment.EntryId, attachment.FileName, attachment.ContentType, attachment.Data,
                attachment.Id, attachment.CreatedAtUtc);
            totalBytes += attachment.Data.Length;
            if (totalBytes > MaximumPayloadBytes) throw new InvalidDataException("The archive attachment limit was exceeded.");
        }
    }

    private async Task<WorkspaceArchive> CaptureWorkspaceArchiveAsync(CancellationToken ct)
    {
        await using var db = await _factory.OpenExistingReadOnlyAsync(ct).ConfigureAwait(false);
        WorkspaceArchive archive;
        ct.ThrowIfCancellationRequested();
        // BEGIN DEFERRED keeps this read-only export from reserving a writer lock.
        // All bounds and payload reads use one SQLite read transaction, including WAL data.
        await using (var readTransaction = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true))
        await using (var transaction = await db.Database.UseTransactionAsync(readTransaction, ct).ConfigureAwait(false))
        {
            var projectCount = await db.LocalProjects.CountAsync(ct).ConfigureAwait(false);
            var entryCount = await db.WorkspaceEntries.CountAsync(ct).ConfigureAwait(false);
            var attachmentCount = await db.LocalAttachments.CountAsync(ct).ConfigureAwait(false);
            var textCharacters = await db.LocalProjects.Select(item => (long)item.Title.Length + item.Description.Length).SumAsync(ct).ConfigureAwait(false)
                + await db.WorkspaceEntries.Select(item => (long)item.Title.Length + item.Body.Length).SumAsync(ct).ConfigureAwait(false)
                + await db.LocalAttachments.Select(item => (long)item.FileName.Length + item.ContentType.Length).SumAsync(ct).ConfigureAwait(false);
            var blobBytes = await db.LocalAttachments.Select(item => (long)item.Data.Length).SumAsync(ct).ConfigureAwait(false);
            // Bound the snapshot before materializing blobs/text. JSON can escape one Unicode scalar into two six-byte surrogate escapes.
            if (projectCount > 5000 || entryCount > 50000 || attachmentCount > 5000
                || 2000L + projectCount * 600L + entryCount * 800L + attachmentCount * 400L + textCharacters * 12 + (blobBytes + 2) / 3 * 4 > MaximumPayloadBytes)
                throw new InvalidDataException("This workspace exceeds the portable archive size budget. No local data was changed.");
            var profile = await db.AppProfiles.AsNoTracking().OrderBy(item => item.CreatedAtUtc).ThenBy(item => item.Id)
                .FirstAsync(ct).ConfigureAwait(false);
            var projects = await db.LocalProjects.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
            var entries = await db.WorkspaceEntries.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
            var attachments = await db.LocalAttachments.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
            archive = new(1, DateTime.UtcNow, new(profile.Id, profile.DisplayName, profile.PreferredCurrency, profile.CreatedAtUtc),
                projects.Select(LocalWorkspaceService.ToDto).ToArray(), entries.Select(LocalWorkspaceService.ToDto).ToArray(),
                attachments.Select(item => new ArchiveAttachmentDto(item.Id, item.EntryId, item.FileName, item.ContentType, item.Data, item.CreatedAtUtc)).ToArray());
            await readTransaction.CommitAsync(ct).ConfigureAwait(false);
        }
        ValidateArchive(archive);
        return archive;
    }
}

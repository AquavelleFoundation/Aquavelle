// SPDX-License-Identifier: MPL-2.0
using System.Data;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Domain.Entities;
using Aquavelle.Domain.Enums;
using Aquavelle.Infrastructure.Data;
using Aquavelle.Infrastructure.Recovery;
using Aquavelle.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aquavelle.Infrastructure.Tests.Services;

/// <summary>Disposable SQLite/SQLCipher fixtures; no native filesystem or whole-profile snapshot claim.</summary>
public sealed class WorkspaceArchiveReadOnlyExportTests
{
    private const string Password = "synthetic archive recovery password";
    private const string OriginalKey = "Existing ' key; with Unicode π";

    [Theory]
    [InlineData(false, "missing-directory")]
    [InlineData(true, "missing-directory")]
    [InlineData(false, "missing-database")]
    [InlineData(true, "missing-database")]
    [InlineData(false, "empty-database")]
    [InlineData(true, "empty-database")]
    public async Task ExportRefusesMissingOrEmptyStoreWithoutCreatingDirectoryDatabaseOrKey(bool encrypted, string state)
    {
        var ct = CancellationToken.None;
        using var fixture = new TemporaryStore();
        if (state != "missing-directory") Directory.CreateDirectory(fixture.DirectoryPath);
        if (state == "empty-database") await File.WriteAllBytesAsync(fixture.DatabasePath, [], ct);
        var originalFiles = Directory.Exists(fixture.DirectoryPath)
            ? Directory.GetFiles(fixture.DirectoryPath) : Array.Empty<string>();
        var secureStorage = new RecordingStorage();
        var prepareCalls = 0;
        var nativeCalls = 0;
        var factory = new LocalDatabaseFactory(fixture.DatabasePath, encrypted,
            encrypted ? new EncryptionKeyProvider(secureStorage) : null,
            prepareDirectory: _ => prepareCalls++, initializeNativeProvider: () => nativeCalls++);
        using var destination = new MemoryStream();
        destination.Write(new byte[] { 7, 8, 9 });
        var priorDestination = destination.ToArray();

        await Assert.ThrowsAsync<LocalStorageException>(() =>
            new WorkspaceArchiveService(factory).ExportAsync(destination, Password, ct));

        Assert.Equal(priorDestination, destination.ToArray());
        Assert.Equal(0, prepareCalls);
        Assert.Equal(0, nativeCalls);
        Assert.Equal(0, secureStorage.GetCalls);
        Assert.Equal(0, secureStorage.SetCalls);
        Assert.Null(secureStorage.Value);
        if (state == "missing-directory") Assert.False(Directory.Exists(fixture.DirectoryPath));
        else Assert.Equal(originalFiles, Directory.GetFiles(fixture.DirectoryPath));
        if (state == "empty-database") Assert.Empty(await File.ReadAllBytesAsync(fixture.DatabasePath, ct));
        else Assert.False(File.Exists(fixture.DatabasePath));
    }

    [Fact]
    public async Task EncryptedExportWithMissingOriginalKeyKeepsDatabaseBytesAndNeverSetsAReplacement()
    {
        var ct = CancellationToken.None;
        using var fixture = new TemporaryStore();
        var originalStorage = new RecordingStorage(OriginalKey);
        var originalFactory = fixture.Factory(true, originalStorage);
        var seeded = await SeedAsync(originalFactory, ct);
        var before = await File.ReadAllBytesAsync(fixture.DatabasePath, ct);
        var missingStorage = new RecordingStorage();
        var missingFactory = fixture.Factory(true, missingStorage);
        using var destination = new MemoryStream();

        await Assert.ThrowsAsync<LocalStorageException>(() => missingFactory.OpenExistingReadOnlyAsync(ct));
        await Assert.ThrowsAsync<LocalStorageException>(() =>
            new WorkspaceArchiveService(missingFactory).ExportAsync(destination, Password, ct));

        Assert.Empty(destination.ToArray());
        Assert.Equal(0, missingStorage.SetCalls);
        Assert.Null(missingStorage.Value);
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.DatabasePath, ct));
        await using var readable = await fixture.Factory(true, originalStorage).OpenExistingReadOnlyAsync(ct);
        Assert.Equal(seeded.Profile.Id, (await readable.AppProfiles.SingleAsync(ct)).Id);
        Assert.Equal(OriginalKey, originalStorage.Value);
        Assert.Equal(0, originalStorage.SetCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingPlainOrQuotedKeyContextIsOwnedReadOnlyAndRejectsDataAndSchemaWrites(bool encrypted)
    {
        var ct = CancellationToken.None;
        using var fixture = new TemporaryStore();
        var storage = new RecordingStorage(OriginalKey);
        var factory = fixture.Factory(encrypted, storage);
        var seeded = await SeedAsync(factory, ct);
        var before = await File.ReadAllBytesAsync(fixture.DatabasePath, ct);
        var context = await factory.OpenExistingReadOnlyAsync(ct);
        var connection = (SqliteConnection)context.Database.GetDbConnection();
        try
        {
            var options = new SqliteConnectionStringBuilder(connection.ConnectionString);
            Assert.Equal(ConnectionState.Open, connection.State);
            Assert.Equal(SqliteOpenMode.ReadOnly, options.Mode);
            Assert.False(options.Pooling);
            Assert.Empty(options.Password);
            Assert.Equal(seeded.Profile.DisplayName, (await context.AppProfiles.AsNoTracking().SingleAsync(ct)).DisplayName);
            var dataFailure = await Assert.ThrowsAsync<SqliteException>(() => context.Database.ExecuteSqlRawAsync(
                "UPDATE app_profiles SET DisplayName='must not replace original';", ct));
            Assert.Equal(8, dataFailure.SqliteErrorCode);
            var schemaFailure = await Assert.ThrowsAsync<SqliteException>(() => context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE forbidden_export_write (Id INTEGER);", ct));
            Assert.Equal(8, schemaFailure.SqliteErrorCode);
            Assert.Equal(seeded.Profile.DisplayName, (await context.AppProfiles.AsNoTracking().SingleAsync(ct)).DisplayName);
        }
        finally { await context.DisposeAsync(); }

        Assert.Equal(ConnectionState.Closed, connection.State);
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.DatabasePath, ct));
        Assert.Equal(0, storage.SetCalls);
        Assert.Equal(OriginalKey, storage.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingPlainOrQuotedKeyExportRoundTripsRecordsDatesAndAttachmentBytes(bool encrypted)
    {
        var ct = CancellationToken.None;
        using var source = new TemporaryStore();
        var storage = new RecordingStorage(OriginalKey);
        var sourceFactory = source.Factory(encrypted, storage);
        var seeded = await SeedAsync(sourceFactory, ct);
        var archives = new WorkspaceArchiveService(sourceFactory);
        using var exported = new MemoryStream();

        await archives.ExportAsync(exported, Password, ct);
        Assert.Equal("AQVBACK1", System.Text.Encoding.ASCII.GetString(exported.ToArray(), 0, 8));
        exported.Position = 0;
        var preview = await archives.PreviewRestoreAsync(exported, Password, ct);
        AssertArchiveMatches(seeded, preview.Archive);

        using var target = new TemporaryStore();
        var targetFactory = target.Factory(false, new RecordingStorage());
        await new DatabaseInitializationService(targetFactory).InitializeAsync(ct);
        var targetProfiles = new LocalProfileService(targetFactory);
        var targetIdentity = await targetProfiles.GetAsync(ct);
        var result = await new WorkspaceArchiveService(targetFactory).RestoreAsync(preview, true, ct);
        Assert.Equal(0, result.RemappedIdentifiers);
        Assert.True(result.PreferencesRestored);
        var restoredProfile = await targetProfiles.GetAsync(ct);
        Assert.Equal(targetIdentity.Id, restoredProfile.Id);
        Assert.NotEqual(seeded.Profile.Id, restoredProfile.Id);
        Assert.Equal(seeded.Profile.DisplayName, restoredProfile.DisplayName);
        Assert.Equal(seeded.Profile.PreferredCurrency, restoredProfile.PreferredCurrency);
        var workspace = new LocalWorkspaceService(targetFactory);
        Assert.Equal(seeded.Project, Assert.Single(await workspace.GetProjectsAsync(ct)));
        Assert.Equal(seeded.Entry, Assert.Single(await workspace.GetEntriesAsync(seeded.Project.Id, ct)));
        Assert.Equal(seeded.Attachment, Assert.Single(await workspace.GetAttachmentsAsync(seeded.Entry.Id, ct)));
        using var restoredBytes = new MemoryStream();
        await workspace.CopyAttachmentAsync(seeded.Attachment.Id, restoredBytes, ct);
        Assert.Equal(seeded.Blob, restoredBytes.ToArray());
        Assert.Equal(0, storage.SetCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportReadsCommittedWalGenerationWhileAnotherWriterHasUncommittedChanges(bool encrypted)
    {
        var ct = CancellationToken.None;
        using var fixture = new TemporaryStore();
        var factory = fixture.Factory(encrypted, new RecordingStorage(OriginalKey));
        var seeded = await SeedAsync(factory, ct);
        await using var writer = await factory.CreateAsync(ct);
        await EnableWalAsync(writer, ct);
        await using var transaction = await writer.Database.BeginTransactionAsync(ct);
        var changed = await writer.LocalProjects.SingleAsync(ct);
        changed.Update("Uncommitted project", "Must not enter the archive");
        var uncommitted = WorkspaceEntry.Create(changed.Id, WorkspaceEntryKind.Note, "Uncommitted entry", "Not exported");
        writer.WorkspaceEntries.Add(uncommitted);
        writer.LocalAttachments.Add(LocalAttachment.Create(uncommitted.Id, "uncommitted.bin", "application/octet-stream", [99]));
        await writer.SaveChangesAsync(ct);
        var archives = new WorkspaceArchiveService(factory);
        using var exported = new MemoryStream();

        // The writer remains entered here. BEGIN IMMEDIATE/read-write export cannot satisfy this case.
        await archives.ExportAsync(exported, Password, ct);
        exported.Position = 0;
        var preview = await archives.PreviewRestoreAsync(exported, Password, ct);
        AssertArchiveMatches(seeded, preview.Archive);
        Assert.DoesNotContain(preview.Archive.Entries, item => item.Id == uncommitted.Id);

        await transaction.RollbackAsync(ct);
        Assert.Equal(seeded.Project, Assert.Single(await new LocalWorkspaceService(factory).GetProjectsAsync(ct)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneReadTransactionKeepsItsGenerationWhenWriterCommitsBetweenTableReads(bool encrypted)
    {
        var ct = CancellationToken.None;
        using var fixture = new TemporaryStore();
        var factory = fixture.Factory(encrypted, new RecordingStorage(OriginalKey));
        var seeded = await SeedAsync(factory, ct);
        await using var writer = await factory.CreateAsync(ct);
        await EnableWalAsync(writer, ct);
        await using var reader = await factory.OpenExistingReadOnlyAsync(ct);
        await using var readTransaction = ((SqliteConnection)reader.Database.GetDbConnection()).BeginTransaction(deferred: true);
        await using var enlistment = await reader.Database.UseTransactionAsync(readTransaction, ct);
        Assert.Equal(1, await reader.LocalProjects.CountAsync(ct));

        var nextProject = LocalProject.Create("Later committed project", "New generation");
        var nextEntry = WorkspaceEntry.Create(nextProject.Id, WorkspaceEntryKind.Note, "Later note", "New generation");
        writer.LocalProjects.Add(nextProject);
        writer.WorkspaceEntries.Add(nextEntry);
        writer.LocalAttachments.Add(LocalAttachment.Create(nextEntry.Id, "later.bin", "application/octet-stream", [42]));
        await writer.SaveChangesAsync(ct);

        Assert.Equal(seeded.Entry.Id, (await reader.WorkspaceEntries.AsNoTracking().SingleAsync(ct)).Id);
        Assert.Equal(seeded.Attachment.Id, (await reader.LocalAttachments.AsNoTracking().SingleAsync(ct)).Id);
        Assert.Equal(1, await reader.LocalProjects.CountAsync(ct));
        await readTransaction.CommitAsync(ct);
        await using var fresh = await factory.OpenExistingReadOnlyAsync(ct);
        Assert.Equal(2, await fresh.LocalProjects.CountAsync(ct));
        Assert.Equal(2, await fresh.WorkspaceEntries.CountAsync(ct));
        Assert.Equal(2, await fresh.LocalAttachments.CountAsync(ct));
    }

    private static async Task<SeedData> SeedAsync(LocalDatabaseFactory factory, CancellationToken ct)
    {
        await new DatabaseInitializationService(factory).InitializeAsync(ct);
        var profile = await new LocalProfileService(factory).SaveAsync("Original synthetic owner", Currency.GBP, ct);
        var workspace = new LocalWorkspaceService(factory);
        var project = await workspace.SaveProjectAsync(null, "Committed project", "Preserved description", ct);
        var entry = await workspace.SaveEntryAsync(null, project.Id, WorkspaceEntryKind.Observation,
            "Committed observation", "Preserved measured text", false, ct);
        var bytes = new byte[] { 0, 1, 2, 128, 255 };
        using var source = new MemoryStream(bytes);
        var attachment = await workspace.AddAttachmentAsync(entry.Id, "measured.bin", "application/octet-stream", source, ct);
        return new(profile, project, entry, attachment, bytes);
    }

    private static async Task EnableWalAsync(AquavelleDbContext context, CancellationToken ct)
    {
        await context.Database.OpenConnectionAsync(ct);
        using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL;";
        Assert.Equal("wal", (string?)await command.ExecuteScalarAsync(ct));
    }

    private static void AssertArchiveMatches(SeedData seeded, WorkspaceArchive archive)
    {
        Assert.Equal(1, archive.FormatVersion);
        Assert.Equal(seeded.Profile, archive.Preferences);
        Assert.Equal(seeded.Project, Assert.Single(archive.Projects));
        Assert.Equal(seeded.Entry, Assert.Single(archive.Entries));
        var attachment = Assert.Single(archive.Attachments!);
        Assert.Equal(seeded.Attachment.Id, attachment.Id);
        Assert.Equal(seeded.Entry.Id, attachment.EntryId);
        Assert.Equal(seeded.Attachment.FileName, attachment.FileName);
        Assert.Equal(seeded.Attachment.ContentType, attachment.ContentType);
        Assert.Equal(seeded.Attachment.CreatedAtUtc, attachment.CreatedAtUtc);
        Assert.Equal(seeded.Blob, attachment.Data);
    }

    private sealed record SeedData(AppProfileDto Profile, LocalProjectDto Project, WorkspaceEntryDto Entry,
        LocalAttachmentDto Attachment, byte[] Blob);

    private sealed class RecordingStorage(string? value = null) : ISecureStorageService
    {
        public string? Value { get; private set; } = value;
        public int GetCalls { get; private set; }
        public int SetCalls { get; private set; }
        public Task<string?> GetAsync(string key) { GetCalls++; return Task.FromResult(Value); }
        public Task SetAsync(string key, string next) { SetCalls++; Value = next; return Task.CompletedTask; }
        public Task<bool> RemoveAsync(string key) { var present = Value is not null; Value = null; return Task.FromResult(present); }
    }

    private sealed class TemporaryStore : IDisposable
    {
        public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "Aquavelle-readonly-export-tests", Guid.NewGuid().ToString("N") + ";local");
        public string DatabasePath => Path.Combine(DirectoryPath, "aquavelle.db");
        public LocalDatabaseFactory Factory(bool encrypted, RecordingStorage storage) => new(DatabasePath, encrypted,
            encrypted ? new EncryptionKeyProvider(storage) : null);
        public void Dispose()
        {
            // Retire only this fixture's ordinary writable connection pool, not unrelated tests' pools.
            using var poolIdentity = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath }.ToString());
            SqliteConnection.ClearPool(poolIdentity);
            if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, recursive: true);
        }
    }
}

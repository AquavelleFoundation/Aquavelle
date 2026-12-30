// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Domain.Enums;
using Aquavelle.Infrastructure.Data;
using Aquavelle.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aquavelle.Infrastructure.Tests.Services;

/// <summary>Actual attachment-copy read path with disposable SQLite/SQLCipher stores; no native ownership claim.</summary>
public sealed class LocalAttachmentReadOnlyExportTests
{
    private const string ExistingKey = "Existing ' attachment key; π";
    private static readonly byte[] BinaryContent = [0, 1, 2, 127, 128, 254, 255];

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AttachmentCopyRefusesMissingStoreWithoutCreatingDirectoryDatabaseOrKey(bool encrypted, bool existingDirectory)
    {
        var ct = CancellationToken.None;
        using var fixture = new TemporaryStore();
        if (existingDirectory) Directory.CreateDirectory(fixture.DirectoryPath);
        var storage = new RecordingStorage(); var prepareCalls = 0; var nativeCalls = 0;
        var factory = new LocalDatabaseFactory(fixture.DatabasePath, encrypted,
            encrypted ? new EncryptionKeyProvider(storage) : null,
            prepareDirectory: _ => prepareCalls++, initializeNativeProvider: () => nativeCalls++);
        using var destination = new MemoryStream(); destination.Write(new byte[] { 7, 8, 9 });
        var originalDestination = destination.ToArray();

        await Assert.ThrowsAsync<LocalStorageException>(() =>
            new LocalWorkspaceService(factory).CopyAttachmentAsync(Guid.NewGuid(), destination, ct));

        Assert.Equal(originalDestination, destination.ToArray());
        Assert.False(File.Exists(fixture.DatabasePath));
        if (existingDirectory) Assert.Empty(Directory.GetFileSystemEntries(fixture.DirectoryPath));
        else Assert.False(Directory.Exists(fixture.DirectoryPath));
        Assert.Equal(0, prepareCalls); Assert.Equal(0, nativeCalls);
        Assert.Equal(0, storage.GetCalls); Assert.Equal(0, storage.SetCalls); Assert.Null(storage.Value);
    }

    [Fact]
    public async Task EncryptedAttachmentCopyRefusesMissingOriginalKeyWithoutChangingStoredBytesOrDestination()
    {
        var ct = CancellationToken.None;
        using var fixture = new TemporaryStore(); var originalStorage = new RecordingStorage(ExistingKey);
        var attachment = await SeedAsync(fixture.Factory(true, originalStorage), ct);
        var before = await File.ReadAllBytesAsync(fixture.DatabasePath, ct);
        var missingStorage = new RecordingStorage();
        var service = new LocalWorkspaceService(fixture.Factory(true, missingStorage));
        using var destination = new MemoryStream(); destination.Write(new byte[] { 91, 92 });
        var originalDestination = destination.ToArray();

        await Assert.ThrowsAsync<LocalStorageException>(() => service.CopyAttachmentAsync(attachment, destination, ct));

        Assert.Equal(originalDestination, destination.ToArray()); Assert.Equal(before, await File.ReadAllBytesAsync(fixture.DatabasePath, ct));
        Assert.Equal(1, missingStorage.GetCalls); Assert.Equal(0, missingStorage.SetCalls); Assert.Null(missingStorage.Value);
        await using var retained = await fixture.Factory(true, originalStorage).OpenExistingReadOnlyAsync(ct);
        Assert.Equal(BinaryContent, (await retained.LocalAttachments.AsNoTracking().SingleAsync(ct)).Data);
        Assert.Equal(ExistingKey, originalStorage.Value); Assert.Equal(0, originalStorage.SetCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActualExistingAttachmentCopiesExactBinaryBytesWithOriginalQuotedKeyAndNoPreparation(bool encrypted)
    {
        var ct = CancellationToken.None;
        using var fixture = new TemporaryStore(); var storage = new RecordingStorage(ExistingKey);
        var attachment = await SeedAsync(fixture.Factory(encrypted, storage), ct);
        var before = await File.ReadAllBytesAsync(fixture.DatabasePath, ct); var prepareCalls = 0;
        var readFactory = new LocalDatabaseFactory(fixture.DatabasePath, encrypted,
            encrypted ? new EncryptionKeyProvider(storage) : null, prepareDirectory: _ => prepareCalls++);
        using var destination = new ObservedDestination();

        await new LocalWorkspaceService(readFactory).CopyAttachmentAsync(attachment, destination, ct);

        Assert.Equal(BinaryContent, destination.ToArray()); Assert.True(destination.Flushed); Assert.True(destination.CanWrite);
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.DatabasePath, ct));
        Assert.Equal(0, prepareCalls); Assert.Equal(0, storage.SetCalls); Assert.Equal(ExistingKey, storage.Value);
        await using var retained = await fixture.Factory(encrypted, storage).OpenExistingReadOnlyAsync(ct);
        Assert.Equal(attachment, (await retained.LocalAttachments.AsNoTracking().SingleAsync(ct)).Id);
    }

    [Fact]
    public async Task DeletedAttachmentRefusesBeforeWritingTheCallerDestinationAndKeepsOtherAttachment()
    {
        var ct = CancellationToken.None;
        using var fixture = new TemporaryStore(); var factory = fixture.Factory(false, new RecordingStorage());
        var retainedId = await SeedAsync(factory, ct); var before = await File.ReadAllBytesAsync(fixture.DatabasePath, ct);
        using var destination = new ObservedDestination(); destination.Write(new byte[] { 11, 12 });
        var originalDestination = destination.ToArray();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new LocalWorkspaceService(factory).CopyAttachmentAsync(Guid.NewGuid(), destination, ct));

        Assert.Equal(originalDestination, destination.ToArray()); Assert.False(destination.Flushed);
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.DatabasePath, ct));
        await using var retained = await factory.OpenExistingReadOnlyAsync(ct);
        Assert.Equal(retainedId, (await retained.LocalAttachments.AsNoTracking().SingleAsync(ct)).Id);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10 * 1024 * 1024 + 1)]
    public async Task EmptyOrOversizedStoredBlobRefusesBeforeDestinationWriteAndRetainsValidSibling(int storedLength)
    {
        var ct = CancellationToken.None;
        using var fixture = new TemporaryStore(); var factory = fixture.Factory(false, new RecordingStorage());
        var validId = await SeedAsync(factory, ct); var invalidId = Guid.NewGuid(); Guid entryId;
        await using (var writer = await factory.CreateAsync(ct))
        {
            entryId = (await writer.LocalAttachments.AsNoTracking().SingleAsync(ct)).EntryId;
            writer.LocalAttachments.Add(Aquavelle.Domain.Entities.LocalAttachment.Create(entryId, "legacy-invalid.bin", "application/octet-stream", [7], invalidId));
            await writer.SaveChangesAsync(ct);
            // Model creation rejects these lengths. Static parameterized SQL reaches the actual
            // legacy-storage boundary without constructing a large managed payload for the copy.
            Assert.Equal(1, await writer.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE local_attachments SET Data=zeroblob({storedLength}) WHERE Id={invalidId};", ct));
        }
        var before = await File.ReadAllBytesAsync(fixture.DatabasePath, ct);
        using var destination = new ObservedDestination(); destination.Write(new byte[] { 31, 32 });
        var originalDestination = destination.ToArray(); var service = new LocalWorkspaceService(factory);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CopyAttachmentAsync(invalidId, destination, ct));

        Assert.Equal(originalDestination, destination.ToArray()); Assert.False(destination.Flushed);
        using var validDestination = new ObservedDestination();
        await service.CopyAttachmentAsync(validId, validDestination, ct);
        Assert.Equal(BinaryContent, validDestination.ToArray()); Assert.True(validDestination.Flushed);
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.DatabasePath, ct));
        await using var retained = await factory.OpenExistingReadOnlyAsync(ct);
        var invalid = await retained.LocalAttachments.AsNoTracking().Where(item => item.Id == invalidId)
            .Select(item => new { item.Id, item.EntryId, item.FileName, Length = item.Data.Length }).SingleAsync(ct);
        Assert.Equal(invalidId, invalid.Id); Assert.Equal(entryId, invalid.EntryId);
        Assert.Equal("legacy-invalid.bin", invalid.FileName); Assert.Equal(storedLength, invalid.Length);
        Assert.Equal(2, await retained.LocalAttachments.CountAsync(ct));
    }

    private static async Task<Guid> SeedAsync(LocalDatabaseFactory factory, CancellationToken ct)
    {
        await new DatabaseInitializationService(factory).InitializeAsync(ct);
        var service = new LocalWorkspaceService(factory);
        var project = await service.SaveProjectAsync(null, "Synthetic attachment owner", "Preserved local project", ct);
        var entry = await service.SaveEntryAsync(null, project.Id, WorkspaceEntryKind.Note, "Binary source", "Original local entry", false, ct);
        using var content = new MemoryStream(BinaryContent);
        return (await service.AddAttachmentAsync(entry.Id, "original.bin", "application/octet-stream", content, ct)).Id;
    }
    private sealed class RecordingStorage(string? value = null) : ISecureStorageService
    {
        public string? Value { get; private set; } = value;
        public int GetCalls { get; private set; } public int SetCalls { get; private set; }
        public Task<string?> GetAsync(string key) { GetCalls++; return Task.FromResult(Value); }
        public Task SetAsync(string key, string next) { SetCalls++; Value = next; return Task.CompletedTask; }
        public Task<bool> RemoveAsync(string key) => throw new NotSupportedException();
    }
    private sealed class ObservedDestination : MemoryStream
    {
        public bool Flushed { get; private set; }
        public override Task FlushAsync(CancellationToken cancellationToken) { cancellationToken.ThrowIfCancellationRequested(); Flushed = true; return base.FlushAsync(cancellationToken); }
    }
    private sealed class TemporaryStore : IDisposable
    {
        public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "Aquavelle-attachment-readonly-tests", Guid.NewGuid().ToString("N") + ";local");
        public string DatabasePath => Path.Combine(DirectoryPath, "aquavelle.db");
        public LocalDatabaseFactory Factory(bool encrypted, RecordingStorage storage) => new(DatabasePath, encrypted, encrypted ? new EncryptionKeyProvider(storage) : null);
        public void Dispose()
        {
            using var poolIdentity = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath }.ToString());
            SqliteConnection.ClearPool(poolIdentity);
            if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, recursive: true);
        }
    }
}

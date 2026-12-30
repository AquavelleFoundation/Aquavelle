// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Infrastructure.Data;

namespace Aquavelle.Infrastructure.Tests.Services;

// Managed actual-factory paths only. Native initialization is the existing no-op
// substitution; failures/sentinels stop before QuoteKey or any SQLite open.
public sealed class LocalDatabaseMetadataPreservationTests
{
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    [InlineData(4)] [InlineData(5)]
    public async Task UnknownOriginalMetadataFailurePrecedesEverySecureReadOrWrite(int kind)
    {
        await InOriginalDirectoryAsync(async directory =>
        {
            var ct = CancellationToken.None;
            var path = Path.Combine(directory, "aquavelle.db");
            byte[] original = [7, 4, 9, 2];
            await File.WriteAllBytesAsync(path, original, ct);
            Exception first = kind switch
            {
                0 => new UnauthorizedAccessException("Original metadata access refused"),
                1 => new IOException("Original metadata IO refused"),
                2 => new ArgumentException("Original metadata path refused"),
                3 => new OperationCanceledException("Original metadata cancelled", ct),
                // These unreturned whole-boundary failures are not the default
                // observer's caught, original first-attributes missing result.
                4 => new FileNotFoundException("Length unavailable after metadata"),
                _ => new DirectoryNotFoundException("Length ancestor changed after metadata")
            };
            var secure = new RecordingSecureStorage();
            var order = new List<string>();
            var factory = new LocalDatabaseFactory(path, true, new EncryptionKeyProvider(secure),
                observed => { Assert.Equal(directory, observed); order.Add("prepare"); },
                () => order.Add("initialize"),
                observed => { Assert.Equal(Path.GetFullPath(path), observed); order.Add("metadata"); throw first; });

            var actual = factory.CreateAsync(ct);
            var caught = await Record.ExceptionAsync(() => actual);

            Assert.Same(first, caught);
            Assert.Equal(new[] { "initialize", "prepare", "metadata" }, order);
            Assert.Equal(0, secure.Reads); Assert.Equal(0, secure.Writes); Assert.Equal(0, secure.Removes);
            Assert.Equal(original, await File.ReadAllBytesAsync(path, ct));
            Assert.Equal(kind == 3, actual.IsCanceled);
        });
    }

    [Fact]
    public async Task ExistingNonemptyOriginalWithoutKeyRefusesBeforeAnySqliteOpen()
    {
        await InOriginalDirectoryAsync(async directory =>
        {
            var ct = CancellationToken.None;
            var path = Path.Combine(directory, "aquavelle.db");
            byte[] original = [91, 82, 73, 64];
            await File.WriteAllBytesAsync(path, original, ct);
            var secure = new RecordingSecureStorage(); var initialized = 0; var prepared = 0;
            // Public construction exercises the actual File.GetAttributes/Length path.
            var factory = new LocalDatabaseFactory(path, true, new EncryptionKeyProvider(secure),
                observed => { Assert.Equal(directory, observed); prepared++; }, () => initialized++);

            await Assert.ThrowsAsync<LocalStorageException>(() => factory.CreateAsync(ct));

            Assert.Equal(1, initialized); Assert.Equal(1, prepared);
            Assert.Equal(1, secure.Reads); Assert.Equal(0, secure.Writes); Assert.Equal(0, secure.Removes);
            Assert.Equal(original, await File.ReadAllBytesAsync(path, ct));
            Assert.Equal(new[] { "aquavelle.db.key" }, secure.ReadNames);
        });
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task GenuineMissingOrEmptyOriginalRetainsKeyCreationPolicyButStopsAtSecureSet(bool emptyFile)
    {
        await InOriginalDirectoryAsync(async directory =>
        {
            var ct = CancellationToken.None;
            var parent = Path.Combine(directory, "first-use");
            var path = Path.Combine(parent, "aquavelle.db");
            if (emptyFile) { Directory.CreateDirectory(parent); await File.WriteAllBytesAsync(path, [], ct); }
            var first = new IOException("Secure Set sentinel before quote/open");
            var secure = new RecordingSecureStorage { WriteFailure = first };
            var initialized = 0; var prepared = 0;
            var factory = new LocalDatabaseFactory(path, true, new EncryptionKeyProvider(secure),
                observed => { Assert.Equal(parent, observed); Assert.True(Directory.Exists(parent)); prepared++; },
                () => initialized++);

            var caught = await Assert.ThrowsAsync<IOException>(() => factory.CreateAsync(ct));

            Assert.Same(first, caught); Assert.Equal(1, initialized); Assert.Equal(1, prepared);
            Assert.Equal(1, secure.Reads); Assert.Equal(1, secure.Writes); Assert.Equal(0, secure.Removes);
            Assert.Equal(new[] { "aquavelle.db.key" }, secure.ReadNames);
            Assert.Equal(new[] { "aquavelle.db.key" }, secure.WriteNames);
            Assert.Equal(emptyFile, File.Exists(path));
            if (emptyFile) Assert.Empty(await File.ReadAllBytesAsync(path, ct));
            // This is only observed eligibility to call the original secure Set.
            // No key persistence, SQLite cipher/open or native success is asserted.
        });
    }

    [Fact]
    public async Task DirectoryAtTheDatabasePathCannotBeMistakenForAFileNotFoundResult()
    {
        await InOriginalDirectoryAsync(async directory =>
        {
            var path = Path.Combine(directory, "aquavelle.db"); Directory.CreateDirectory(path);
            var marker = Path.Combine(path, "keep.bin"); byte[] original = [3, 5, 8];
            await File.WriteAllBytesAsync(marker, original, CancellationToken.None);
            var secure = new RecordingSecureStorage();
            var factory = new LocalDatabaseFactory(path, true, new EncryptionKeyProvider(secure),
                prepareDirectory: null, initializeNativeProvider: () => { });

            await Assert.ThrowsAsync<IOException>(() => factory.CreateAsync(CancellationToken.None));

            Assert.Equal(0, secure.Reads); Assert.Equal(0, secure.Writes); Assert.Equal(0, secure.Removes);
            Assert.Equal(original, await File.ReadAllBytesAsync(marker, CancellationToken.None));
        });
    }

    [Fact]
    public async Task UnencryptedContextStaysLazyWithoutMetadataOrKeyAccess()
    {
        await InOriginalDirectoryAsync(async directory =>
        {
            var path = Path.Combine(directory, "plain", "aquavelle.db");
            var secure = new RecordingSecureStorage(); var initialized = 0; var prepared = 0; var metadata = 0;
            var factory = new LocalDatabaseFactory(path, false, new EncryptionKeyProvider(secure),
                _ => prepared++, () => initialized++, _ => { metadata++; throw new IOException("Must remain unused"); });
            var context = await factory.CreateAsync(CancellationToken.None);
            Exception? first = null;
            try
            {
                Assert.NotNull(context); Assert.False(File.Exists(path));
                Assert.Equal(1, initialized); Assert.Equal(1, prepared); Assert.Equal(0, metadata);
                Assert.Equal(0, secure.Reads); Assert.Equal(0, secure.Writes); Assert.Equal(0, secure.Removes);
            }
            catch (Exception error) { first = error; }
            try { await context.DisposeAsync(); }
            catch (Exception error) { first = first is null ? error : new AggregateException(first, error); }
            if (first is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
        });
    }

    [Fact]
    public async Task CancelledEntryPerformsNoInitializerPreparationMetadataOrKeyWork()
    {
        await InOriginalDirectoryAsync(async directory =>
        {
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            var path = Path.Combine(directory, "not-created", "aquavelle.db");
            var secure = new RecordingSecureStorage(); var initialized = 0; var prepared = 0; var metadata = 0;
            var factory = new LocalDatabaseFactory(path, true, new EncryptionKeyProvider(secure),
                _ => prepared++, () => initialized++, _ => { metadata++; return null; });

            var caught = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => factory.CreateAsync(cancellation.Token));

            Assert.Equal(cancellation.Token, caught.CancellationToken);
            Assert.Equal(0, initialized); Assert.Equal(0, prepared); Assert.Equal(0, metadata);
            Assert.Equal(0, secure.Reads); Assert.Equal(0, secure.Writes); Assert.Equal(0, secure.Removes);
            Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
        });
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task EarlierInitializationOrPreparationFailureKeepsItsFirstWithoutMetadataOrKeys(bool prepareFails)
    {
        await InOriginalDirectoryAsync(async directory =>
        {
            var path = Path.Combine(directory, "aquavelle.db");
            var first = new IOException("Original earlier factory failure");
            var secure = new RecordingSecureStorage(); var initialized = 0; var prepared = 0; var metadata = 0;
            var factory = new LocalDatabaseFactory(path, true, new EncryptionKeyProvider(secure),
                _ => { prepared++; if (prepareFails) throw first; },
                () => { initialized++; if (!prepareFails) throw first; },
                _ => { metadata++; return 3; });

            var caught = await Assert.ThrowsAsync<IOException>(() => factory.CreateAsync(CancellationToken.None));

            Assert.Same(first, caught); Assert.Equal(1, initialized); Assert.Equal(prepareFails ? 1 : 0, prepared);
            Assert.Equal(0, metadata); Assert.Equal(0, secure.Reads); Assert.Equal(0, secure.Writes); Assert.Equal(0, secure.Removes);
            Assert.False(File.Exists(path));
        });
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task MissingOrWrongTypePreparedParentRefusesBeforeEveryKeyOperation(bool replaceParentWithFile)
    {
        await InOriginalDirectoryAsync(async directory =>
        {
            var ct = CancellationToken.None;
            var parent = Path.Combine(directory, "prepared-parent");
            var held = Path.Combine(directory, "held-original-parent");
            Directory.CreateDirectory(parent);
            var path = Path.Combine(parent, "aquavelle.db");
            byte[] original = [28, 46, 64, 82];
            byte[] conflict = [19, 37, 55];
            await File.WriteAllBytesAsync(path, original, ct);
            var unexpectedSet = new IOException("Unexpected secure Set before quote/open");
            var secure = new RecordingSecureStorage { WriteFailure = unexpectedSet };
            var initialized = 0; var prepared = 0;
            // Public construction reaches the DEFAULT throwing metadata observer.
            // The existing preparation callback changes only this fixture's owned namespace.
            var factory = new LocalDatabaseFactory(path, true, new EncryptionKeyProvider(secure),
                observed =>
                {
                    Assert.Equal(parent, observed); Assert.True(Directory.Exists(parent));
                    prepared++;
                    Directory.Move(parent, held);
                    if (replaceParentWithFile) File.WriteAllBytes(parent, conflict);
                },
                () => initialized++);

            var actual = factory.CreateAsync(ct);
            await Assert.ThrowsAsync<DirectoryNotFoundException>(() => actual);

            Assert.True(actual.IsFaulted); Assert.False(actual.IsCanceled);
            Assert.Equal(1, initialized); Assert.Equal(1, prepared);
            Assert.Equal(0, secure.Reads); Assert.Equal(0, secure.Writes); Assert.Equal(0, secure.Removes);
            Assert.Empty(secure.ReadNames); Assert.Empty(secure.WriteNames);
            Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(held, "aquavelle.db"), ct));
            if (replaceParentWithFile) Assert.Equal(conflict, await File.ReadAllBytesAsync(parent, ct));
            else Assert.False(Directory.Exists(parent));
            // On the predecessor both unknown ancestors can reach the secure Set sentinel.
            // Neither branch requires QuoteKey, a SQLite open, native initialization or a symlink.
        });
    }

    private static async Task InOriginalDirectoryAsync(Func<string, Task> body)
    {
        var directory = Path.Combine(Path.GetTempPath(), "Aquavelle-database-metadata-" + Guid.NewGuid().ToString("N"));
        var created = false; Exception? first = null;
        try { Directory.CreateDirectory(directory); created = true; await body(directory); }
        catch (Exception error) { first = error; }
        if (created)
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (Exception error) { first = first is null ? error : new AggregateException(first, error); }
        }
        if (first is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
    }

    private sealed class RecordingSecureStorage : ISecureStorageService
    {
        internal int Reads { get; private set; }
        internal int Writes { get; private set; }
        internal int Removes { get; private set; }
        internal List<string> ReadNames { get; } = [];
        internal List<string> WriteNames { get; } = [];
        internal Exception? WriteFailure { get; init; }
        public Task<string?> GetAsync(string key) { Reads++; ReadNames.Add(key); return Task.FromResult<string?>(null); }
        public Task SetAsync(string key, string value)
        {
            Writes++; WriteNames.Add(key);
            return Task.FromException(WriteFailure ?? new InvalidOperationException("Unexpected secure Set"));
        }
        public Task<bool> RemoveAsync(string key) { Removes++; throw new InvalidOperationException("Factory must not remove a key"); }
    }
}

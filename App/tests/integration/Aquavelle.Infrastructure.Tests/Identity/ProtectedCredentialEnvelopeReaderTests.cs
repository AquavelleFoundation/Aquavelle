// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Infrastructure.Identity;

namespace Aquavelle.Infrastructure.Tests.Identity;

public sealed class ProtectedCredentialEnvelopeReaderTests
{
    private const string Path = "synthetic-protected-envelope.bin";

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ExplicitMissingReadsKeepActualTaskOrSynchronousNoReturn(bool directory, bool synchronous)
    {
        Exception missing = directory ? new DirectoryNotFoundException("Missing synthetic parent")
            : new FileNotFoundException("Missing synthetic envelope");
        var actual = synchronous ? null : Task.FromException<byte[]>(missing); var calls = 0;
        var reader = Reader(_ => { calls++; if (synchronous) throw missing; return actual!; });

        Assert.Null(await reader.ReadAsync(Path));
        var observation = Assert.IsType<ProtectedCredentialEnvelopeReader.ReadObservation>(reader.LatestRead);
        Assert.Equal(1, calls); Assert.True(observation.Entered); Assert.True(observation.Completed);
        Assert.True(observation.AbsenceObserved); Assert.False(observation.BytesReturned);
        Assert.Same(missing, observation.Error); Assert.Null(reader.FirstFailedRead);
        Assert.Equal(!synchronous, observation.TaskReturned);
        if (synchronous) Assert.Null(observation.OriginalTask); else Assert.Same(actual, observation.OriginalTask);
    }

    [Theory]
    [InlineData("access", false)]
    [InlineData("access", true)]
    [InlineData("io", false)]
    [InlineData("io", true)]
    [InlineData("path", false)]
    [InlineData("path", true)]
    [InlineData("cancel", false)]
    [InlineData("cancel", true)]
    public async Task NonMissingReadFailuresPropagateOriginalWithoutAnAbsenceObservation(string kind, bool synchronous)
    {
        var first = Error(kind); var actual = synchronous ? null : Task.FromException<byte[]>(first); var calls = 0;
        var reader = Reader(_ => { calls++; if (synchronous) throw first; return actual!; });

        var caught = await Record.ExceptionAsync(() => reader.ReadAsync(Path));
        Assert.Same(first, caught); Assert.Equal(1, calls);
        var observation = Assert.IsType<ProtectedCredentialEnvelopeReader.ReadObservation>(reader.LatestRead);
        Assert.Same(first, observation.Error); Assert.Same(observation, reader.FirstFailedRead);
        Assert.False(observation.AbsenceObserved); Assert.False(observation.BytesReturned); Assert.True(observation.Completed);
        Assert.Equal(!synchronous, observation.TaskReturned);
        if (synchronous) Assert.Null(observation.OriginalTask); else Assert.Same(actual, observation.OriginalTask);
    }

    [Fact]
    public async Task DelayedOriginalReadRemainsOwnedUntilItsExactReturnedBytes()
    {
        var pending = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bytes = new byte[] { 1, 9, 8, 7 }; var calls = 0;
        var reader = Reader(_ => { calls++; return pending.Task; });
        var full = reader.ReadAsync(Path);
        var original = Assert.IsType<ProtectedCredentialEnvelopeReader.ReadObservation>(reader.LatestRead);
        Assert.Same(pending.Task, original.OriginalTask); Assert.True(original.TaskReturned);
        Assert.False(full.IsCompleted); Assert.False(original.Completed); Assert.False(original.BytesReturned);
        pending.SetResult(bytes);

        Assert.Same(bytes, await full); Assert.Same(pending.Task, original.OriginalTask);
        Assert.Same(original, reader.LatestRead); Assert.True(original.Completed); Assert.True(original.BytesReturned);
        Assert.False(original.AbsenceObserved); Assert.Null(original.Error); Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ACancelledOriginalReadTaskRetainsItsCancellationWithoutBecomingMissing()
    {
        var token = new CancellationToken(canceled: true); var actual = Task.FromCanceled<byte[]>(token);
        var reader = Reader(_ => actual); var full = reader.ReadAsync(Path);
        var caught = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => full);
        var original = Assert.IsType<ProtectedCredentialEnvelopeReader.ReadObservation>(reader.LatestRead);
        Assert.Same(actual, original.OriginalTask); Assert.Same(caught, original.Error);
        Assert.Equal(token, caught.CancellationToken); Assert.True(actual.IsCanceled); Assert.True(full.IsCanceled);
        Assert.False(original.AbsenceObserved); Assert.True(original.Completed);
    }

    [Fact]
    public async Task FirstAndLatestReadFailureFactsRemainBoundedAndDistinct()
    {
        Task<byte[]> actual = Task.FromException<byte[]>(new IOException("Original read FIRST"));
        var reader = Reader(_ => actual); await Record.ExceptionAsync(() => reader.ReadAsync(Path));
        var first = reader.FirstFailedRead; var firstTask = actual;
        for (var index = 0; index < 32; index++)
        {
            actual = Task.FromException<byte[]>(new IOException("Later synthetic read"));
            await Record.ExceptionAsync(() => reader.ReadAsync(Path));
        }
        Assert.Same(first, reader.FirstFailedRead); Assert.Same(firstTask, first!.OriginalTask);
        Assert.NotSame(first, reader.LatestRead); Assert.Same(actual, reader.LatestRead!.OriginalTask);
        var bytes = new byte[] { 1, 2 }; actual = Task.FromResult(bytes);
        Assert.Same(bytes, await reader.ReadAsync(Path)); Assert.Same(first, reader.FirstFailedRead);
        Assert.Null(reader.LatestRead!.Error); Assert.Same(actual, reader.LatestRead.OriginalTask);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnInvalidReadReturnDoesNotBecomeMissing(bool nullBytes)
    {
        var reader = Reader(_ => nullBytes ? Task.FromResult<byte[]>(null!) : null!);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync(Path));
        Assert.True(reader.LatestRead!.TaskReturned); Assert.False(reader.LatestRead.AbsenceObserved);
        Assert.False(reader.LatestRead.BytesReturned); Assert.True(reader.LatestRead.Completed);
        if (nullBytes) Assert.NotNull(reader.LatestRead.OriginalTask); else Assert.Null(reader.LatestRead.OriginalTask);
    }

    [Theory]
    [InlineData(FileAttributes.Normal)]
    [InlineData(FileAttributes.ReadOnly)]
    public void PresenceAcceptsAnExistingFileWithoutEnteringReadOrDelete(FileAttributes attributes)
    {
        var checks = 0;
        var reader = Reader(attributes: _ => { checks++; return attributes; });
        Assert.True(reader.ObservePresence(Path)); Assert.Equal(1, checks);
        Assert.True(reader.LatestPresence!.AttributesReturned); Assert.True(reader.LatestPresence.Present);
        Assert.False(reader.LatestPresence.AbsenceObserved); Assert.Null(reader.LatestRead); Assert.Null(reader.LatestDelete);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PresenceClassifiesOnlyExplicitMissingOutcomes(bool directory)
    {
        Exception missing = directory ? new DirectoryNotFoundException("Missing parent") : new FileNotFoundException("Missing envelope");
        var reader = Reader(attributes: _ => throw missing);
        Assert.False(reader.ObservePresence(Path)); Assert.Same(missing, reader.LatestPresence!.Error);
        Assert.True(reader.LatestPresence.AbsenceObserved); Assert.False(reader.LatestPresence.AttributesReturned);
        Assert.False(reader.LatestPresence.Present);
    }

    [Theory]
    [InlineData("access")]
    [InlineData("io")]
    [InlineData("path")]
    [InlineData("cancel")]
    public void PresenceFailuresRefuseKeyCreationChoiceAndDeletion(string kind)
    {
        var first = Error(kind); var checks = 0; var deletes = 0; var creationChoiceReturned = false;
        var reader = Reader(attributes: _ => { checks++; throw first; }, delete: _ => deletes++);
        var caught = Record.Exception(() => { _ = !reader.ObservePresence(Path); creationChoiceReturned = true; });
        Assert.Same(first, caught); Assert.False(creationChoiceReturned);
        Assert.False(reader.LatestPresence!.AbsenceObserved);
        Assert.Same(first, Record.Exception(() => reader.RemoveExisting(Path)));
        Assert.Equal(2, checks); Assert.Equal(0, deletes); Assert.False(reader.LatestDelete!.Entered);
        Assert.Same(first, reader.LatestDelete.Error); Assert.False(reader.LatestDelete.Returned);
    }

    [Fact]
    public void DirectoryConflictCannotBeAnAbsentEnvelopeOrBeDeleted()
    {
        var deletes = 0; var reader = Reader(attributes: _ => FileAttributes.Directory, delete: _ => deletes++);
        Assert.Throws<IOException>(() => reader.ObservePresence(Path));
        Assert.True(reader.LatestPresence!.AttributesReturned); Assert.False(reader.LatestPresence.AbsenceObserved);
        Assert.False(reader.LatestPresence.Present);
        Assert.Throws<IOException>(() => reader.RemoveExisting(Path)); Assert.Equal(0, deletes);
        Assert.False(reader.LatestDelete!.Entered); Assert.False(reader.LatestDelete.Returned);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingEnvelopeRemovalHasNoDeleteEntry(bool directory)
    {
        var deletes = 0; Exception missing = directory ? new DirectoryNotFoundException() : new FileNotFoundException();
        var reader = Reader(attributes: _ => throw missing, delete: _ => deletes++);
        Assert.False(reader.RemoveExisting(Path)); Assert.Equal(0, deletes);
        Assert.False(reader.LatestDelete!.Entered); Assert.True(reader.LatestDelete.Completed);
        Assert.True(reader.LatestPresence!.AbsenceObserved);
    }

    [Fact]
    public void ExistingEnvelopeRemovalCallsTheOriginalDeleteOnce()
    {
        var checks = 0; var deletes = 0;
        var reader = Reader(attributes: _ => { checks++; return FileAttributes.Normal; }, delete: path => { Assert.Equal(Path, path); deletes++; });
        Assert.True(reader.RemoveExisting(Path)); Assert.Equal(1, checks); Assert.Equal(1, deletes);
        Assert.True(reader.LatestDelete!.Entered); Assert.True(reader.LatestDelete.Returned);
        Assert.True(reader.LatestDelete.Completed); Assert.Null(reader.LatestDelete.Error);
    }

    [Theory]
    [InlineData("access")]
    [InlineData("io")]
    [InlineData("missing-after-entry")]
    public void DeleteFailurePropagatesOriginalAndDoesNotRetry(string kind)
    {
        Exception first = kind == "missing-after-entry" ? new FileNotFoundException("Original delete outcome") : Error(kind);
        var checks = 0; var deletes = 0;
        var reader = Reader(attributes: _ => { checks++; return FileAttributes.Normal; }, delete: _ => { deletes++; throw first; });
        Assert.Same(first, Record.Exception(() => reader.RemoveExisting(Path)));
        Assert.Equal(1, checks); Assert.Equal(1, deletes); Assert.True(reader.LatestDelete!.Entered);
        Assert.False(reader.LatestDelete.Returned); Assert.Same(first, reader.LatestDelete.Error);
        Assert.True(reader.LatestDelete.Completed); Assert.False(reader.LatestPresence!.AbsenceObserved);
    }

    [Theory]
    [InlineData("access")]
    [InlineData("io")]
    [InlineData("path")]
    [InlineData("cancel")]
    public async Task UnknownReadPreventsTheActualKeyProviderFromProvisioning(string kind)
    {
        var first = Error(kind); var actual = Task.FromException<byte[]>(first);
        var reader = Reader(_ => actual); var secure = new ReaderStorage(reader);
        var provider = new EncryptionKeyProvider(secure);
        Assert.Same(first, await Record.ExceptionAsync(() => provider.GetOrCreateAsync(databaseExists: false)));
        Assert.Equal(1, secure.ReadCalls); Assert.Equal(0, secure.SetCalls);
        Assert.Same(actual, reader.LatestRead!.OriginalTask); Assert.False(reader.LatestRead.AbsenceObserved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChangedPreparedParentCannotReturnAKeyCreationChoice(bool replaceWithFile)
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Aquavelle-prepared-envelope-" + Guid.NewGuid().ToString("N"));
        var parent = System.IO.Path.Combine(root, "prepared");
        var moved = System.IO.Path.Combine(root, "preserved-parent");
        var path = System.IO.Path.Combine(parent, "envelope.bin");
        var marker = new byte[] { 7, 1, 9 }; Exception? firstFailure = null;
        try
        {
            Directory.CreateDirectory(parent);
            File.WriteAllBytes(path, marker);
            Directory.Move(parent, moved);
            if (replaceWithFile) File.WriteAllBytes(parent, marker);
            var reader = new ProtectedCredentialEnvelopeReader(); var creationChoiceReturned = false;

            var caught = Assert.Throws<DirectoryNotFoundException>(() =>
            {
                _ = !reader.ObservePresenceInPreparedDirectory(path);
                creationChoiceReturned = true;
            });

            var observation = Assert.IsType<ProtectedCredentialEnvelopeReader.PresenceObservation>(reader.LatestPresence);
            Assert.False(creationChoiceReturned); Assert.Same(caught, observation.Error);
            Assert.True(observation.Entered); Assert.True(observation.Completed);
            Assert.False(observation.AttributesReturned); Assert.False(observation.Present); Assert.False(observation.AbsenceObserved);
            Assert.Null(reader.LatestRead); Assert.Null(reader.LatestDelete);
            Assert.Equal(marker, File.ReadAllBytes(System.IO.Path.Combine(moved, "envelope.bin")));
            if (replaceWithFile) Assert.Equal(marker, File.ReadAllBytes(parent));
            else Assert.False(Directory.Exists(parent));
        }
        catch (Exception error) { firstFailure = error; throw; }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (Exception cleanupFailure)
            {
                if (firstFailure is not null) throw new AggregateException(firstFailure, cleanupFailure);
                throw;
            }
        }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("file")]
    [InlineData("directory")]
    public void APreparedParentDistinguishesItsMissingLeafFileAndDirectory(string leaf)
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Aquavelle-envelope-leaf-" + Guid.NewGuid().ToString("N"));
        var path = System.IO.Path.Combine(root, "envelope.bin");
        var marker = new byte[] { 3, 8, 2 }; Exception? firstFailure = null;
        try
        {
            Directory.CreateDirectory(root);
            if (leaf == "file") File.WriteAllBytes(path, marker);
            if (leaf == "directory") Directory.CreateDirectory(path);
            var reader = new ProtectedCredentialEnvelopeReader();

            if (leaf == "directory")
            {
                var caught = Assert.Throws<IOException>(() => reader.ObservePresenceInPreparedDirectory(path));
                Assert.Same(caught, reader.LatestPresence!.Error);
                Assert.True(reader.LatestPresence.AttributesReturned); Assert.False(reader.LatestPresence.Present);
                Assert.False(reader.LatestPresence.AbsenceObserved); Assert.True(Directory.Exists(path));
            }
            else
            {
                Assert.Equal(leaf == "file", reader.ObservePresenceInPreparedDirectory(path));
                Assert.Equal(leaf == "file", reader.LatestPresence!.AttributesReturned);
                Assert.Equal(leaf == "file", reader.LatestPresence.Present);
                Assert.Equal(leaf == "missing", reader.LatestPresence.AbsenceObserved);
                if (leaf == "file")
                {
                    Assert.Null(reader.LatestPresence.Error); Assert.Equal(marker, File.ReadAllBytes(path));
                }
                else Assert.IsType<FileNotFoundException>(reader.LatestPresence.Error);
            }
            Assert.True(reader.LatestPresence!.Entered); Assert.True(reader.LatestPresence.Completed);
            Assert.Null(reader.LatestRead); Assert.Null(reader.LatestDelete);
        }
        catch (Exception error) { firstFailure = error; throw; }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (Exception cleanupFailure)
            {
                if (firstFailure is not null) throw new AggregateException(firstFailure, cleanupFailure);
                throw;
            }
        }
    }

    [Theory]
    [InlineData("directory")]
    [InlineData("access")]
    [InlineData("io")]
    [InlineData("path")]
    [InlineData("cancel")]
    public void APreparedParentFailureKeepsItsOriginalErrorWithoutAKeyCreationChoice(string kind)
    {
        var first = kind == "directory" ? new DirectoryNotFoundException("Prepared parent no longer resolves") : Error(kind);
        var checks = 0; var creationChoiceReturned = false;
        var reader = Reader(attributes: _ => { checks++; throw first; });

        var caught = Record.Exception(() =>
        {
            _ = !reader.ObservePresenceInPreparedDirectory(Path);
            creationChoiceReturned = true;
        });

        Assert.Same(first, caught); Assert.False(creationChoiceReturned); Assert.Equal(1, checks);
        var observation = Assert.IsType<ProtectedCredentialEnvelopeReader.PresenceObservation>(reader.LatestPresence);
        Assert.Same(first, observation.Error); Assert.True(observation.Entered); Assert.True(observation.Completed);
        Assert.False(observation.AttributesReturned); Assert.False(observation.Present); Assert.False(observation.AbsenceObserved);
        Assert.Null(reader.LatestRead); Assert.Null(reader.LatestDelete);
    }

    [Fact]
    public async Task OrdinaryMissingParentLookupsAndRemovalRemainCompatible()
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Aquavelle-envelope-ordinary-" + Guid.NewGuid().ToString("N"));
        var parent = System.IO.Path.Combine(root, "not-prepared");
        var path = System.IO.Path.Combine(parent, "envelope.bin"); Exception? firstFailure = null;
        try
        {
            Directory.CreateDirectory(root);
            var reader = new ProtectedCredentialEnvelopeReader();
            var originalRead = reader.ReadAsync(path);
            Assert.Null(await originalRead);
            Assert.Equal(reader.LatestRead!.OriginalTask is not null, reader.LatestRead.TaskReturned);
            Assert.True(reader.LatestRead.AbsenceObserved); Assert.True(reader.LatestRead.Completed);
            Assert.IsType<DirectoryNotFoundException>(reader.LatestRead.Error); Assert.Null(reader.FirstFailedRead);
            Assert.False(reader.ObservePresence(path));
            Assert.True(reader.LatestPresence!.AbsenceObserved); Assert.True(reader.LatestPresence.Completed);
            Assert.IsType<DirectoryNotFoundException>(reader.LatestPresence.Error);
            Assert.False(reader.RemoveExisting(path));
            Assert.True(reader.LatestPresence!.AbsenceObserved); Assert.True(reader.LatestPresence.Completed);
            Assert.IsType<DirectoryNotFoundException>(reader.LatestPresence.Error);
            Assert.False(reader.LatestDelete!.Entered); Assert.False(reader.LatestDelete.Returned);
            Assert.True(reader.LatestDelete.Completed); Assert.Null(reader.LatestDelete.Error);
            Assert.False(Directory.Exists(parent));
        }
        catch (Exception error) { firstFailure = error; throw; }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (Exception cleanupFailure)
            {
                if (firstFailure is not null) throw new AggregateException(firstFailure, cleanupFailure);
                throw;
            }
        }
    }

    private static ProtectedCredentialEnvelopeReader Reader(Func<string, Task<byte[]>>? read = null,
        Func<string, FileAttributes>? attributes = null, Action<string>? delete = null) => new(
        read ?? (_ => throw new InvalidOperationException("Unexpected synthetic read")),
        attributes ?? (_ => throw new InvalidOperationException("Unexpected synthetic attributes")),
        delete ?? (_ => throw new InvalidOperationException("Unexpected synthetic delete")));

    private static Exception Error(string kind) => kind switch
    {
        "access" => new UnauthorizedAccessException("Original access refusal"),
        "io" => new IOException("Original IO failure"),
        "path" => new ArgumentException("Original path refusal"),
        "cancel" => new OperationCanceledException("Original cancellation", new CancellationToken(canceled: true)),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private sealed class ReaderStorage(ProtectedCredentialEnvelopeReader reader) : ISecureStorageService
    {
        internal int ReadCalls, SetCalls;
        public async Task<string?> GetAsync(string key)
        {
            ReadCalls++;
            var bytes = await reader.ReadAsync(Path);
            return bytes is null ? null : Convert.ToBase64String(bytes);
        }
        public Task SetAsync(string key, string value) { SetCalls++; throw new InvalidOperationException("Unexpected key creation"); }
        public Task<bool> RemoveAsync(string key) => throw new InvalidOperationException("Unexpected key deletion");
    }
}

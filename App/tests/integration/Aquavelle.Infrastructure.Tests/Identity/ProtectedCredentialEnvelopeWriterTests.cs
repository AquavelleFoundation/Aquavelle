// SPDX-License-Identifier: MPL-2.0
using System.Runtime.ExceptionServices;
using Aquavelle.Infrastructure.Identity;

namespace Aquavelle.Infrastructure.Tests.Identity;

// Opaque synthetic envelope bytes and real temporary files only. No native protector,
// keystore/keychain, credential value, database or device-provider execution.
public sealed class ProtectedCredentialEnvelopeWriterTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-protected-envelope-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public async Task WriteMoveOrCancellationFailurePreservesOriginalAndOrderedCleanup(int phase, bool cleanupFails)
    {
        var (temporary, destination) = Paths(android: false);
        var original = Envelope(10); var candidate = Envelope(70);
        await File.WriteAllBytesAsync(destination, original, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var files = new FaultFiles(phase, cleanupFails, cancellation);
        var writer = new ProtectedCredentialEnvelopeWriter(files.Calls); files.Writer = writer;
        var actual = writer.WriteAsync(temporary, destination, candidate, cancellation.Token);

        Exception caught;
        if (cleanupFails)
        {
            var combined = await Assert.ThrowsAsync<ProtectedCredentialEnvelopeWriter.CleanupException>(() => actual);
            caught = combined;
            Assert.Collection(combined.InnerExceptions,
                first => Assert.Same(files.BodySeenBeforeDelete, first),
                second => Assert.Same(files.CleanupFailure, second));
            Assert.True(actual.IsFaulted); Assert.False(actual.IsCanceled);
        }
        else
        {
            caught = await Assert.ThrowsAnyAsync<Exception>(() => actual);
            Assert.Same(files.BodySeenBeforeDelete, caught);
            Assert.Equal(phase == 2, actual.IsCanceled);
            if (phase == 0) Assert.Contains(nameof(FaultFiles.FailAfterFileWriteAsync), caught.StackTrace!);
            if (phase == 1) Assert.Contains(nameof(FaultFiles.FailMove), caught.StackTrace!);
        }
        var receipt = Assert.IsType<ProtectedCredentialEnvelopeWriter.WriteReceipt>(writer.LastWriteReceipt);
        Assert.Same(files.ReturnedWriteTask, receipt.ActualWriteTask);
        Assert.True(receipt.WriteEntered); Assert.True(receipt.WriteTaskReturned);
        Assert.Same(files.BodySeenBeforeDelete, receipt.BodyFailure);
        Assert.Same(receipt.BodyFailure, receipt.FirstFailure);
        if (phase == 2)
            Assert.Equal(cancellation.Token, Assert.IsAssignableFrom<OperationCanceledException>(receipt.BodyFailure).CancellationToken);
        else Assert.Same(files.PrimaryFailure, receipt.BodyFailure);
        Assert.Equal(phase == 1, receipt.MoveEntered); Assert.False(receipt.MoveReturned);
        Assert.True(receipt.DeleteAttempted); Assert.Equal(!cleanupFails, receipt.DeleteReturned);
        Assert.Equal(1, files.Writes); Assert.Equal(phase == 1 ? 1 : 0, files.Moves); Assert.Equal(1, files.Deletes);
        Assert.Equal(original, await File.ReadAllBytesAsync(destination, CancellationToken.None));
        Assert.Equal(cleanupFails, File.Exists(temporary));
        if (cleanupFails)
        {
            Assert.Same(caught, await Assert.ThrowsAsync<ProtectedCredentialEnvelopeWriter.CleanupException>(() =>
                writer.WriteAsync(temporary, destination, Envelope(90), CancellationToken.None)));
            Assert.Same(receipt, writer.LastWriteReceipt);
            Assert.Equal(1, files.Writes); Assert.Equal(1, files.Deletes);
            Assert.Equal(candidate, await File.ReadAllBytesAsync(temporary, CancellationToken.None));
        }
        else
        {
            files.FailuresEnabled = false;
            await writer.WriteAsync(temporary, destination, candidate, CancellationToken.None);
            Assert.Equal(candidate, await File.ReadAllBytesAsync(destination, CancellationToken.None));
            Assert.False(File.Exists(temporary));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SynchronousWriteThrowHasNoReturnedFileTaskAndKeepsFirst(bool cleanupFails)
    {
        var (temporary, destination) = Paths(android: true);
        var original = Envelope(10); var candidate = Envelope(70);
        await File.WriteAllBytesAsync(destination, original, CancellationToken.None);
        var first = new IOException("Synthetic synchronous envelope write failure");
        var cleanup = new IOException("Synthetic envelope delete failure");
        var writes = 0; var deletes = 0;
        var calls = new ProtectedCredentialEnvelopeWriter.FileCalls((path, bytes, _) =>
        {
            writes++; File.WriteAllBytes(path, bytes);
            ExceptionDispatchInfo.Capture(first).Throw();
            throw new InvalidOperationException("Unreachable after original failure");
        }, File.Move, path =>
        {
            deletes++;
            if (cleanupFails) throw cleanup;
            File.Delete(path);
        });
        var writer = new ProtectedCredentialEnvelopeWriter(calls);
        var actual = writer.WriteAsync(temporary, destination, candidate);
        if (cleanupFails)
        {
            var combined = await Assert.ThrowsAsync<ProtectedCredentialEnvelopeWriter.CleanupException>(() => actual);
            Assert.Collection(combined.InnerExceptions, error => Assert.Same(first, error), error => Assert.Same(cleanup, error));
        }
        else Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => actual));
        var receipt = Assert.IsType<ProtectedCredentialEnvelopeWriter.WriteReceipt>(writer.LastWriteReceipt);
        Assert.True(receipt.WriteEntered); Assert.False(receipt.WriteTaskReturned); Assert.Null(receipt.ActualWriteTask);
        Assert.Same(first, receipt.BodyFailure); Assert.Contains(nameof(SynchronousWriteThrowHasNoReturnedFileTaskAndKeepsFirst), first.StackTrace!);
        Assert.False(receipt.MoveEntered); Assert.False(receipt.MoveReturned);
        Assert.Equal(1, writes); Assert.Equal(1, deletes); Assert.Equal(!cleanupFails, receipt.DeleteReturned);
        Assert.Equal(original, await File.ReadAllBytesAsync(destination, CancellationToken.None));
        Assert.Equal(cleanupFails, File.Exists(temporary));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DelayedOriginalFileTaskIsRetainedAndAwaitedBeforeMove(bool writeFails)
    {
        var (temporary, destination) = Paths(android: true); var candidate = Envelope(70);
        var returned = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new IOException("Synthetic delayed envelope failure"); var moves = 0; var deletes = 0;
        var calls = new ProtectedCredentialEnvelopeWriter.FileCalls((path, bytes, _) =>
        {
            File.WriteAllBytes(path, bytes); return returned.Task;
        }, (source, target, overwrite) => { moves++; File.Move(source, target, overwrite); },
            path => { deletes++; File.Delete(path); });
        var writer = new ProtectedCredentialEnvelopeWriter(calls);
        var actual = writer.WriteAsync(temporary, destination, candidate);
        var receipt = Assert.IsType<ProtectedCredentialEnvelopeWriter.WriteReceipt>(writer.LastWriteReceipt);
        Assert.Same(returned.Task, receipt.ActualWriteTask); Assert.False(actual.IsCompleted);
        Assert.Equal(0, moves); Assert.Equal(0, deletes); Assert.False(File.Exists(destination));
        if (writeFails) returned.SetException(first); else returned.SetResult(true);
        if (writeFails)
        {
            Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => actual));
            Assert.Equal(0, moves); Assert.Equal(1, deletes); Assert.False(receipt.MoveReturned);
            Assert.False(File.Exists(destination)); Assert.True(receipt.DeleteReturned);
        }
        else
        {
            await actual; Assert.Equal(1, moves); Assert.Equal(1, deletes); Assert.True(receipt.MoveReturned);
            Assert.Equal(candidate, await File.ReadAllBytesAsync(destination, CancellationToken.None));
        }
        Assert.False(File.Exists(temporary)); Assert.Same(returned.Task, receipt.ActualWriteTask);
    }

    [Fact]
    public async Task DeleteFailureAfterKnownMoveKeepsCommittedEnvelopeAndUncertainTemporary()
    {
        var (temporary, destination) = Paths(android: false); var candidate = Envelope(70);
        var files = new FaultFiles(-1, true) { RecreateTemporaryAfterMove = true };
        var writer = new ProtectedCredentialEnvelopeWriter(files.Calls); files.Writer = writer;
        var error = await Assert.ThrowsAsync<ProtectedCredentialEnvelopeWriter.CleanupException>(() => writer.WriteAsync(temporary, destination, candidate));
        var receipt = error.Receipt;
        Assert.Null(receipt.BodyFailure); Assert.Same(files.CleanupFailure, Assert.Single(error.InnerExceptions));
        Assert.Same(files.CleanupFailure, receipt.FirstFailure); Assert.Same(files.ReturnedWriteTask, receipt.ActualWriteTask);
        Assert.True(receipt.MoveEntered); Assert.True(receipt.MoveReturned); Assert.True(receipt.DeleteAttempted); Assert.False(receipt.DeleteReturned);
        Assert.Equal(candidate, await File.ReadAllBytesAsync(destination, CancellationToken.None));
        Assert.Equal(candidate, await File.ReadAllBytesAsync(temporary, CancellationToken.None));
        Assert.Same(error, await Assert.ThrowsAsync<ProtectedCredentialEnvelopeWriter.CleanupException>(() => writer.WriteAsync(temporary, destination, Envelope(90))));
        Assert.Equal(1, files.Writes); Assert.Equal(1, files.Moves); Assert.Equal(1, files.Deletes);
    }

    [Fact]
    public async Task SuccessfulWriteForwardsOriginalEnvelopeAndFileTaskWithoutChangingFormat()
    {
        var (temporary, destination) = Paths(android: true); var candidate = Envelope(70); var before = candidate.ToArray();
        Task? returned = null; byte[]? supplied = null; var moves = 0; var deletes = 0;
        var writer = new ProtectedCredentialEnvelopeWriter(new((path, bytes, ct) =>
        {
            supplied = bytes; return returned = File.WriteAllBytesAsync(path, bytes, ct);
        }, (source, target, overwrite) => { moves++; File.Move(source, target, overwrite); }, path => { deletes++; File.Delete(path); }));
        await writer.WriteAsync(temporary, destination, candidate, CancellationToken.None);
        var receipt = Assert.IsType<ProtectedCredentialEnvelopeWriter.WriteReceipt>(writer.LastWriteReceipt);
        Assert.Same(candidate, supplied); Assert.Equal(before, candidate); Assert.Same(returned, receipt.ActualWriteTask);
        Assert.True(receipt.ActualWriteTask!.IsCompletedSuccessfully); Assert.True(receipt.MoveReturned); Assert.Null(receipt.FirstFailure);
        Assert.True(receipt.DeleteAttempted); Assert.True(receipt.DeleteReturned); Assert.Equal(1, moves); Assert.Equal(1, deletes);
        Assert.Equal(before, await File.ReadAllBytesAsync(destination, CancellationToken.None)); Assert.False(File.Exists(temporary));
    }

    [Fact]
    public async Task MoveThatChangesDestinationThenThrowsDoesNotClaimReturnedCommitOrReplay()
    {
        var (temporary, destination) = Paths(android: false); var candidate = Envelope(70);
        var first = new IOException("Synthetic move threw after changing destination"); var moves = 0;
        var writer = new ProtectedCredentialEnvelopeWriter(new(File.WriteAllBytesAsync, (source, target, overwrite) =>
        {
            moves++; File.Move(source, target, overwrite); ExceptionDispatchInfo.Capture(first).Throw();
        }, File.Delete));
        Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => writer.WriteAsync(temporary, destination, candidate)));
        var receipt = Assert.IsType<ProtectedCredentialEnvelopeWriter.WriteReceipt>(writer.LastWriteReceipt);
        Assert.True(receipt.MoveEntered); Assert.False(receipt.MoveReturned); Assert.Same(first, receipt.BodyFailure);
        Assert.True(receipt.DeleteAttempted); Assert.True(receipt.DeleteReturned); Assert.Equal(1, moves);
        Assert.Equal(candidate, await File.ReadAllBytesAsync(destination, CancellationToken.None));
        Assert.False(File.Exists(temporary)); // No observed return is promoted to a known commit.
    }

    private (string Temporary, string Destination) Paths(bool android)
    {
        Directory.CreateDirectory(_directory);
        var destination = Path.Combine(_directory, new string('A', 64) + (android ? ".bin" : ".dpapi"));
        return (destination + "." + Guid.NewGuid().ToString("N") + ".tmp", destination);
    }
    private static byte[] Envelope(byte start) => Enumerable.Range(0, 73).Select(i => unchecked((byte)(start + i))).ToArray();

    private sealed class FaultFiles
    {
        private readonly int _phase; private readonly bool _cleanupFails; private readonly CancellationTokenSource? _cancellation;
        internal FaultFiles(int phase, bool cleanupFails, CancellationTokenSource? cancellation = null)
        {
            _phase = phase; _cleanupFails = cleanupFails; _cancellation = cancellation;
            Calls = new(Write, Move, Delete);
        }
        internal ProtectedCredentialEnvelopeWriter.FileCalls Calls { get; }
        internal ProtectedCredentialEnvelopeWriter? Writer { get; set; }
        internal IOException PrimaryFailure { get; } = new("Synthetic original protected-envelope failure");
        internal IOException CleanupFailure { get; } = new("Synthetic original protected-envelope delete failure");
        internal Exception? BodySeenBeforeDelete { get; private set; }
        internal Task? ReturnedWriteTask { get; private set; }
        internal int Writes { get; private set; }
        internal int Moves { get; private set; }
        internal int Deletes { get; private set; }
        internal bool FailuresEnabled { get; set; } = true;
        internal bool RecreateTemporaryAfterMove { get; set; }
        private Task Write(string path, byte[] bytes, CancellationToken ct)
        {
            Writes++; var actual = File.WriteAllBytesAsync(path, bytes, ct);
            return ReturnedWriteTask = FailuresEnabled && _phase == 0 ? FailAfterFileWriteAsync(actual)
                : FailuresEnabled && _phase == 2 ? CancelAfterFileWriteAsync(actual) : actual;
        }
        internal async Task FailAfterFileWriteAsync(Task actual)
        { await actual; ExceptionDispatchInfo.Capture(PrimaryFailure).Throw(); }
        private async Task CancelAfterFileWriteAsync(Task actual)
        { await actual; _cancellation!.Cancel(); }
        private void Move(string source, string target, bool overwrite)
        {
            Moves++; if (FailuresEnabled && _phase == 1) FailMove(PrimaryFailure);
            File.Move(source, target, overwrite);
            // Explicit synthetic later entry; normal File.Move consumes the source.
            // This does not establish native/concurrent-writer or provider behavior.
            if (RecreateTemporaryAfterMove) File.WriteAllBytes(source, File.ReadAllBytes(target));
        }
        internal static void FailMove(Exception original) => ExceptionDispatchInfo.Capture(original).Throw();
        private void Delete(string path)
        {
            Deletes++; BodySeenBeforeDelete = Writer!.LastWriteReceipt!.BodyFailure;
            if (FailuresEnabled && _cleanupFails) throw CleanupFailure;
            File.Delete(path);
        }
    }

    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true); }
}

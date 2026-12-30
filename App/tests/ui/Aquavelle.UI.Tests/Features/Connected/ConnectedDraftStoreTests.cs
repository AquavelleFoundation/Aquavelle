// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.UI.Features.Connected;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed class ConnectedDraftStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-draft-tests-" + Guid.NewGuid().ToString("N"));
    [Fact] public async Task DraftsAreEncryptedAndPartitionedByGatewayAccountProfileAndFeature()
    {
        var secure = new MemorySecureStorage(); var store = new ConnectedDraftStore(secure, _directory);
        var account = Guid.NewGuid(); var profile = Guid.NewGuid();
        await store.WriteAsync("https://one.example/", account, profile, "bloom", new() { ["body"] = "private biology notes" }, TestContext.Current.CancellationToken);
        Assert.Equal("private biology notes", (await store.ReadAsync("https://one.example/", account, profile, "bloom", TestContext.Current.CancellationToken))!["body"]!.GetValue<string>());
        Assert.Null(await store.ReadAsync("https://two.example/", account, profile, "bloom", TestContext.Current.CancellationToken));
        Assert.Null(await store.ReadAsync("https://one.example/", Guid.NewGuid(), profile, "bloom", TestContext.Current.CancellationToken));
        Assert.Null(await store.ReadAsync("https://one.example/", account, Guid.NewGuid(), "bloom", TestContext.Current.CancellationToken));
        Assert.Null(await store.ReadAsync("https://one.example/", account, profile, "atlas", TestContext.Current.CancellationToken));
        var bytes = await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(_directory)), TestContext.Current.CancellationToken);
        Assert.DoesNotContain("private biology notes", System.Text.Encoding.UTF8.GetString(bytes));
    }
    [Fact] public async Task TamperedDraftIsRefusedWithoutDeletingIt()
    {
        var store = new ConnectedDraftStore(new MemorySecureStorage(), _directory); var account = Guid.NewGuid(); var profile = Guid.NewGuid();
        await store.WriteAsync("https://one.example/", account, profile, "grove", new() { ["body"] = "draft" }, TestContext.Current.CancellationToken);
        var path = Assert.Single(Directory.GetFiles(_directory)); var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken); bytes[^1] ^= 1;
        await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<AuthenticationTagMismatchException>(() => store.ReadAsync("https://one.example/", account, profile, "grove", TestContext.Current.CancellationToken));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }
    [Fact] public async Task LostDraftKeyNeverCreatesReplacementOverExistingCiphertext()
    {
        var secure = new MemorySecureStorage(); var store = new ConnectedDraftStore(secure, _directory); var account = Guid.NewGuid(); var profile = Guid.NewGuid();
        await store.WriteAsync("https://one.example/", account, profile, "ask", new() { ["prompt"] = "keep me" }, TestContext.Current.CancellationToken);
        var path = Assert.Single(Directory.GetFiles(_directory)); var original = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken); secure.Values.Clear();
        await Assert.ThrowsAsync<InvalidDataException>(() => store.WriteAsync("https://one.example/", account, profile, "ask", new() { ["prompt"] = "new" }, TestContext.Current.CancellationToken));
        Assert.Empty(secure.Values); Assert.Equal(original, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }
    [Fact] public async Task ExistingTamperedOrNewerDraftIsNeverOverwritten()
    {
        var store = new ConnectedDraftStore(new MemorySecureStorage(), _directory); var account = Guid.NewGuid(); var profile = Guid.NewGuid();
        await store.WriteAsync("https://one.example/", account, profile, "people", new() { ["version"] = 2, ["bio"] = "newer editor" }, TestContext.Current.CancellationToken);
        var path = Assert.Single(Directory.GetFiles(_directory)); var newer = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.WriteAsync("https://one.example/", account, profile, "people", new() { ["version"] = 1 }, TestContext.Current.CancellationToken));
        Assert.Equal(newer, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken)); newer[^1] ^= 1; await File.WriteAllBytesAsync(path, newer, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<AuthenticationTagMismatchException>(() => store.WriteAsync("https://one.example/", account, profile, "people", new() { ["version"] = 1 }, TestContext.Current.CancellationToken));
        Assert.Equal(newer, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }
    [Fact] public async Task SignOutDraftPurgeKeepsOtherAccountsAndLocalFiles()
    {
        var secure = new MemorySecureStorage(); var store = new ConnectedDraftStore(secure, _directory); var account = Guid.NewGuid(); var other = Guid.NewGuid(); var profile = Guid.NewGuid();
        await store.WriteAsync("https://one.example/", account, profile, "bloom", new() { ["body"] = "account A" }, TestContext.Current.CancellationToken);
        await store.WriteAsync("https://one.example/", other, profile, "bloom", new() { ["body"] = "account B" }, TestContext.Current.CancellationToken);
        var local = Path.Combine(_directory, "local-work.aquavelle"); await File.WriteAllBytesAsync(local, [1, 2, 3], TestContext.Current.CancellationToken);
        await store.ClearAccountAsync("https://one.example/", account, TestContext.Current.CancellationToken);
        Assert.Null(await store.ReadAsync("https://one.example/", account, profile, "bloom", TestContext.Current.CancellationToken));
        Assert.Equal("account B", (await store.ReadAsync("https://one.example/", other, profile, "bloom", TestContext.Current.CancellationToken))!["body"]!.GetValue<string>());
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(local, TestContext.Current.CancellationToken)); Assert.Single(secure.Values);
    }
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public async Task FailedWriteMoveOrPostWriteCancellationKeepsFirstAndCleansOnlyOnce(int failurePhase, bool cleanupFails)
    {
        var ct = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var secure = new MemorySecureStorage(); var account = Guid.NewGuid(); var profile = Guid.NewGuid();
        var previous = new ConnectedDraftStore(secure, _directory);
        await previous.WriteAsync("https://one.example/", account, profile, "grove", new() { ["body"] = "previous saved draft" }, ct);
        var destination = Assert.Single(Directory.GetFiles(_directory, "*.draft"));
        var originalBytes = await File.ReadAllBytesAsync(destination, ct);
        var originalKeys = secure.Values.ToDictionary(pair => pair.Key, pair => pair.Value);
        var files = new DraftWriteFaults(failurePhase, cleanupFails, cancellation);
        var store = new ConnectedDraftStore(secure, _directory, files.Files); files.Store = store;
        var actual = store.WriteAsync("https://one.example/", account, profile, "grove", new() { ["body"] = "unsaved later draft" },
            failurePhase == 2 ? cancellation.Token : ct);
        Exception error;
        if (cleanupFails)
        {
            var combined = await Assert.ThrowsAsync<ConnectedDraftStore.DraftWriteCleanupException>(() => actual);
            error = combined;
            Assert.Collection(combined.InnerExceptions,
                first => Assert.Same(files.BodySeenBeforeDelete, first),
                second => Assert.Same(files.CleanupError, second));
            Assert.Same(combined.BodyFailure, combined.Receipt.BodyFailure);
            Assert.Same(files.CleanupError, combined.CleanupFailure);
            Assert.True(actual.IsFaulted); Assert.False(actual.IsCanceled);
        }
        else
        {
            error = await Assert.ThrowsAnyAsync<Exception>(() => actual);
            Assert.Same(files.BodySeenBeforeDelete, error);
            Assert.Equal(failurePhase == 2, actual.IsCanceled);
            if (failurePhase == 0) Assert.Contains(nameof(DraftWriteFaults.ThrowAfterStoredBytesAsync), error.StackTrace!);
            if (failurePhase == 1) Assert.Contains(nameof(DraftWriteFaults.ThrowBeforeRename), error.StackTrace!);
        }
        var receipt = Assert.IsType<ConnectedDraftStore.DraftWriteReceipt>(store.LastWriteReceipt);
        Assert.True(receipt.WriteEntered); Assert.True(receipt.WriteTaskReturned);
        Assert.Same(files.ReturnedWriteTask, receipt.ActualWriteTask);
        Assert.Same(files.BodySeenBeforeDelete, receipt.BodyFailure);
        Assert.Same(files.BodySeenBeforeDelete, receipt.FirstFailure);
        if (failurePhase == 2)
            Assert.Equal(cancellation.Token, Assert.IsAssignableFrom<OperationCanceledException>(receipt.BodyFailure).CancellationToken);
        else Assert.Same(files.PrimaryError, receipt.BodyFailure);
        Assert.False(receipt.MoveReturned); Assert.True(receipt.DeleteAttempted);
        Assert.Equal(!cleanupFails, receipt.DeleteReturned);
        Assert.Equal(1, files.WriteCount); Assert.Equal(failurePhase == 1 ? 1 : 0, files.MoveCount); Assert.Equal(1, files.DeleteCount);
        Assert.Equal(cleanupFails, File.Exists(receipt.TemporaryPath));
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(destination, ct));
        Assert.Equal(originalKeys.OrderBy(pair => pair.Key), secure.Values.OrderBy(pair => pair.Key));
        Assert.Equal("previous saved draft", (await store.ReadAsync("https://one.example/", account, profile, "grove", ct)
            .WaitAsync(TimeSpan.FromSeconds(10), ct))!["body"]!.GetValue<string>());
        if (cleanupFails)
        {
            var held = await Assert.ThrowsAsync<ConnectedDraftStore.DraftWriteCleanupException>(() =>
                store.WriteAsync("https://one.example/", account, profile, "grove", new() { ["body"] = "must not retry" }, ct));
            Assert.Same(error, held); Assert.Same(receipt, store.LastWriteReceipt);
            Assert.Equal(1, files.WriteCount); Assert.Equal(1, files.DeleteCount);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(destination, ct));
            Assert.True(File.Exists(receipt.TemporaryPath));
        }
        else
        {
            files.FaultEnabled = false;
            await store.WriteAsync("https://one.example/", account, profile, "grove", new() { ["body"] = "explicit later save" }, ct)
                .WaitAsync(TimeSpan.FromSeconds(10), ct);
            Assert.Equal("explicit later save", (await store.ReadAsync("https://one.example/", account, profile, "grove", ct))!["body"]!.GetValue<string>());
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(-1)]
    public async Task HeldWriteCleanupRefusesPurgeBeforeEffectsAndKeepsOriginalReceiptAndReadableDrafts(int failurePhase)
    {
        var ct = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        const string gateway = "https://one.example/";
        var secure = new KeyEffectsStorage(); var account = Guid.NewGuid(); var other = Guid.NewGuid(); var profile = Guid.NewGuid();
        var originalStore = new ConnectedDraftStore(secure, _directory);
        await originalStore.WriteAsync(gateway, account, profile, "grove", new() { ["body"] = "previous saved draft" }, ct);
        await originalStore.WriteAsync(gateway, other, profile, "grove", new() { ["body"] = "other account draft" }, ct);
        var otherPrefix = ConnectedDraftStore.AccountPartition(gateway, other);
        var otherPath = Assert.Single(Directory.GetFiles(_directory, otherPrefix + "-*.draft"));
        var otherBytes = await File.ReadAllBytesAsync(otherPath, ct);
        var localPath = Path.Combine(_directory, "local-work.aquavelle");
        await File.WriteAllBytesAsync(localPath, [4, 5, 6], ct);
        var files = new DraftWriteFaults(failurePhase, true, cancellation)
        { RecreateTemporaryAfterMove = failurePhase == -1 };
        var directories = new DraftDirectoryCalls();
        var store = new ConnectedDraftStore(secure, _directory, files.Files, directories.Directory); files.Store = store;
        var original = store.WriteAsync(gateway, account, profile, "grove", new() { ["body"] = "later original draft" },
            failurePhase == 2 ? cancellation.Token : ct);
        var failure = await Assert.ThrowsAsync<ConnectedDraftStore.DraftWriteCleanupException>(() => original);
        var receipt = failure.Receipt; var actualWrite = receipt.ActualWriteTask;
        Assert.True(original.IsFaulted); Assert.False(original.IsCanceled);
        Assert.NotNull(actualWrite); Assert.True(actualWrite.IsCompleted);
        Assert.Same(files.ReturnedWriteTask, actualWrite); Assert.Same(failure, receipt.CleanupCarrier);
        Assert.Same(files.CleanupError, receipt.CleanupFailure);
        if (failurePhase == -1)
        {
            Assert.Null(receipt.BodyFailure); Assert.True(receipt.MoveReturned);
            Assert.Same(files.CleanupError, receipt.FirstFailure);
        }
        else
        {
            Assert.NotNull(receipt.BodyFailure); Assert.Same(receipt.BodyFailure, receipt.FirstFailure);
            Assert.False(receipt.MoveReturned);
            if (failurePhase == 2)
                Assert.Equal(cancellation.Token, Assert.IsAssignableFrom<OperationCanceledException>(receipt.BodyFailure).CancellationToken);
            else Assert.Same(files.PrimaryError, receipt.BodyFailure);
        }
        Assert.True(receipt.DeleteAttempted); Assert.False(receipt.DeleteReturned);
        Assert.Equal(1, files.WriteCount); Assert.Equal(1, files.DeleteCount);
        var temporaryBytes = await File.ReadAllBytesAsync(receipt.TemporaryPath, ct);
        var destinationBytes = await File.ReadAllBytesAsync(receipt.DestinationPath, ct);
        var keys = secure.Values.ToDictionary(pair => pair.Key, pair => pair.Value);
        secure.ResetEffects();
        var writes = files.WriteCount; var moves = files.MoveCount; var deletes = files.DeleteCount;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var actualPurge = store.ClearAccountAsync(gateway, account, ct);
            Assert.Same(failure, await Assert.ThrowsAsync<ConnectedDraftStore.DraftWriteCleanupException>(() => actualPurge));
            Assert.True(actualPurge.IsFaulted);
            Assert.Same(receipt, store.LastWriteReceipt); Assert.Same(actualWrite, receipt.ActualWriteTask);
            Assert.Equal(temporaryBytes, await File.ReadAllBytesAsync(receipt.TemporaryPath, ct));
            Assert.Equal(destinationBytes, await File.ReadAllBytesAsync(receipt.DestinationPath, ct));
            Assert.Equal(keys.OrderBy(pair => pair.Key), secure.Values.OrderBy(pair => pair.Key));
            Assert.Equal(0, directories.PrepareCount); Assert.Equal(0, directories.EnumerateCount);
            Assert.Equal(0, secure.SetCount); Assert.Equal(0, secure.RemoveCount);
            Assert.Equal(writes, files.WriteCount); Assert.Equal(moves, files.MoveCount); Assert.Equal(deletes, files.DeleteCount);
        }
        // Read is still admitted after the refused purge has returned and released the original gate.
        var expected = failurePhase == -1 ? "later original draft" : "previous saved draft";
        using var readCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        readCancellation.CancelAfter(TimeSpan.FromSeconds(10));
        var read = store.ReadAsync(gateway, account, profile, "grove", readCancellation.Token);
        try
        {
            Assert.Equal(expected, (await read)!["body"]!.GetValue<string>());
        }
        finally
        {
            readCancellation.Cancel();
            try { await read; } catch { /* Retain the directly observed failure or earlier assertion FIRST. */ }
        }
        Assert.Equal("other account draft", (await store.ReadAsync(gateway, other, profile, "grove", ct))!["body"]!.GetValue<string>());
        var laterWrite = store.WriteAsync(gateway, account, profile, "grove", new() { ["body"] = "must remain unentered" }, ct);
        Assert.Same(failure, await Assert.ThrowsAsync<ConnectedDraftStore.DraftWriteCleanupException>(() => laterWrite));
        Assert.Same(receipt, store.LastWriteReceipt); Assert.Same(actualWrite, receipt.ActualWriteTask);
        Assert.Equal(writes, files.WriteCount); Assert.Equal(moves, files.MoveCount); Assert.Equal(deletes, files.DeleteCount);
        Assert.Equal(0, directories.PrepareCount); Assert.Equal(0, directories.EnumerateCount);
        Assert.Equal(0, secure.SetCount); Assert.Equal(0, secure.RemoveCount);
        Assert.Equal(keys.OrderBy(pair => pair.Key), secure.Values.OrderBy(pair => pair.Key));
        Assert.Equal(temporaryBytes, await File.ReadAllBytesAsync(receipt.TemporaryPath, ct));
        Assert.Equal(destinationBytes, await File.ReadAllBytesAsync(receipt.DestinationPath, ct));
        Assert.Equal(otherBytes, await File.ReadAllBytesAsync(otherPath, ct));
        Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(localPath, ct));
    }

    [Fact] public async Task CleanupOnlyFailureKeepsReceivedMoveAndRetainsTemporaryWithoutReplay()
    {
        var ct = TestContext.Current.CancellationToken; var secure = new MemorySecureStorage();
        var account = Guid.NewGuid(); var profile = Guid.NewGuid();
        var files = new DraftWriteFaults(-1, true) { RecreateTemporaryAfterMove = true };
        var store = new ConnectedDraftStore(secure, _directory, files.Files); files.Store = store;
        var error = await Assert.ThrowsAsync<ConnectedDraftStore.DraftWriteCleanupException>(() =>
            store.WriteAsync("https://one.example/", account, profile, "grove", new() { ["body"] = "received committed draft" }, ct));
        var receipt = error.Receipt;
        Assert.Null(error.BodyFailure); Assert.Same(files.CleanupError, Assert.Single(error.InnerExceptions));
        Assert.Same(files.CleanupError, receipt.FirstFailure); Assert.Same(files.ReturnedWriteTask, receipt.ActualWriteTask);
        Assert.True(receipt.MoveReturned); Assert.True(receipt.DeleteAttempted); Assert.False(receipt.DeleteReturned);
        Assert.True(File.Exists(receipt.TemporaryPath)); Assert.Equal(1, files.MoveCount); Assert.Equal(1, files.DeleteCount);
        Assert.Equal("received committed draft", (await store.ReadAsync("https://one.example/", account, profile, "grove", ct)
            .WaitAsync(TimeSpan.FromSeconds(10), ct))!["body"]!.GetValue<string>());
        var currentBytes = await File.ReadAllBytesAsync(receipt.DestinationPath, ct);
        Assert.Same(error, await Assert.ThrowsAsync<ConnectedDraftStore.DraftWriteCleanupException>(() =>
            store.WriteAsync("https://one.example/", account, profile, "grove", new() { ["body"] = "no automatic replay" }, ct)));
        Assert.Equal(currentBytes, await File.ReadAllBytesAsync(receipt.DestinationPath, ct));
        Assert.Equal(1, files.WriteCount); Assert.Equal(1, files.MoveCount); Assert.Equal(1, files.DeleteCount);
    }

    [Fact] public async Task SynchronousWriteThrowRetainsNoInventedTaskAndReleasesOriginalGate()
    {
        var ct = TestContext.Current.CancellationToken; var primary = new IOException("Synthetic synchronous write failure");
        var secure = new MemorySecureStorage(); var account = Guid.NewGuid(); var profile = Guid.NewGuid();
        var previous = new ConnectedDraftStore(secure, _directory);
        await previous.WriteAsync("https://one.example/", account, profile, "grove", new() { ["body"] = "previous saved draft" }, ct);
        var destination = Assert.Single(Directory.GetFiles(_directory, "*.draft")); var bytes = await File.ReadAllBytesAsync(destination, ct);
        var writes = 0; var deletes = 0;
        var files = new ConnectedDraftStore.WriteFiles((path, payload, _) =>
        {
            writes++; File.WriteAllBytes(path, payload);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();
            throw new InvalidOperationException("Unreachable after original throw");
        }, File.Move, path => { deletes++; File.Delete(path); });
        var store = new ConnectedDraftStore(secure, _directory, files);
        Assert.Same(primary, await Assert.ThrowsAsync<IOException>(() =>
            store.WriteAsync("https://one.example/", account, profile, "grove", new() { ["body"] = "unsaved" }, ct)));
        var receipt = Assert.IsType<ConnectedDraftStore.DraftWriteReceipt>(store.LastWriteReceipt);
        Assert.True(receipt.WriteEntered); Assert.False(receipt.WriteTaskReturned); Assert.Null(receipt.ActualWriteTask);
        Assert.Same(primary, receipt.BodyFailure); Assert.True(receipt.DeleteReturned);
        Assert.Equal(1, writes); Assert.Equal(1, deletes); Assert.False(File.Exists(receipt.TemporaryPath));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(destination, ct));
        Assert.Equal("previous saved draft", (await store.ReadAsync("https://one.example/", account, profile, "grove", ct)
            .WaitAsync(TimeSpan.FromSeconds(10), ct))!["body"]!.GetValue<string>());
    }

    [Fact] public async Task SuccessfulWriteKeepsExactReturnedFileTaskAndMovesOnlyOnce()
    {
        var ct = TestContext.Current.CancellationToken; var files = new DraftWriteFaults(-1, false);
        var account = Guid.NewGuid(); var profile = Guid.NewGuid();
        var store = new ConnectedDraftStore(new MemorySecureStorage(), _directory, files.Files); files.Store = store;
        await store.WriteAsync("https://one.example/", account, profile, "grove", new() { ["body"] = "saved sibling" }, ct);
        var receipt = Assert.IsType<ConnectedDraftStore.DraftWriteReceipt>(store.LastWriteReceipt);
        Assert.Same(files.ReturnedWriteTask, receipt.ActualWriteTask); Assert.True(receipt.ActualWriteTask!.IsCompletedSuccessfully);
        Assert.True(receipt.WriteTaskReturned); Assert.True(receipt.MoveReturned); Assert.Null(receipt.FirstFailure);
        Assert.True(receipt.DeleteAttempted); Assert.True(receipt.DeleteReturned); Assert.False(File.Exists(receipt.TemporaryPath));
        Assert.Equal(1, files.WriteCount); Assert.Equal(1, files.MoveCount); Assert.Equal(1, files.DeleteCount);
        Assert.Equal("saved sibling", (await store.ReadAsync("https://one.example/", account, profile, "grove", ct))!["body"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task AConflictingTemporaryDirectoryRetainsCleanupFailureAndBlocksReplay(bool afterReturnedMove)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var ct = cancellation.Token;
        const string gateway = "https://one.example/";
        var secure = new MemorySecureStorage(); var account = Guid.NewGuid(); var profile = Guid.NewGuid();
        var previous = new ConnectedDraftStore(secure, _directory);
        await previous.WriteAsync(gateway, account, profile, "grove", new() { ["body"] = "previous saved draft" }, ct);
        var destination = Assert.Single(Directory.GetFiles(_directory, "*.draft"));
        var previousBytes = await File.ReadAllBytesAsync(destination, ct);
        var previousKeys = secure.Values.ToDictionary(pair => pair.Key, pair => pair.Value);
        var primary = new IOException("Original write failed with its temporary path retained");
        byte[] retainedMarker = [3, 8, 13];
        Task? returnedWrite = null; Exception? actualCleanup = null; Exception? bodySeenBeforeDelete = null;
        var writes = 0; var moves = 0; var deletes = 0;
        ConnectedDraftStore? store = null;
        var files = new ConnectedDraftStore.WriteFiles((path, payload, token) =>
        {
            writes++;
            if (afterReturnedMove) return returnedWrite = File.WriteAllBytesAsync(path, payload, token);
            Directory.CreateDirectory(path);
            File.WriteAllBytes(Path.Combine(path, "keep.bin"), retainedMarker);
            return returnedWrite = Task.FromException(primary);
        }, (source, target, overwrite) =>
        {
            moves++; File.Move(source, target, overwrite);
            // An owned synthetic conflict after the original move, not a native race proof.
            Directory.CreateDirectory(source);
            File.WriteAllBytes(Path.Combine(source, "keep.bin"), retainedMarker);
        }, path =>
        {
            deletes++; bodySeenBeforeDelete = store!.LastWriteReceipt!.BodyFailure;
            try { File.Delete(path); } // Actual BCL directory conflict, not an injected delete error.
            catch (Exception failure) { actualCleanup = failure; throw; }
        });
        store = new ConnectedDraftStore(secure, _directory, files);
        var actual = store.WriteAsync(gateway, account, profile, "grove", new() { ["body"] = "later saved draft" }, ct);
        Task<JsonObject?>? readTask = null; Task? later = null;
        Exception? firstFailure = null;
        try
        {
            var error = await Assert.ThrowsAsync<ConnectedDraftStore.DraftWriteCleanupException>(() => actual);
            var receipt = error.Receipt;

            Assert.True(actual.IsFaulted); Assert.False(actual.IsCanceled);
            Assert.True(receipt.WriteEntered); Assert.True(receipt.WriteTaskReturned);
            Assert.Same(returnedWrite, receipt.ActualWriteTask); Assert.NotNull(returnedWrite);
            Assert.Equal(afterReturnedMove, returnedWrite!.IsCompletedSuccessfully);
            Assert.Equal(afterReturnedMove, receipt.MoveReturned);
            Assert.True(receipt.DeleteAttempted); Assert.False(receipt.DeleteReturned);
            Assert.NotNull(actualCleanup); Assert.Same(actualCleanup, receipt.CleanupFailure);
            Assert.Same(error, receipt.CleanupCarrier);
            if (afterReturnedMove)
            {
                Assert.Null(receipt.BodyFailure); Assert.Null(bodySeenBeforeDelete);
                Assert.Same(actualCleanup, receipt.FirstFailure);
                Assert.Same(actualCleanup, Assert.Single(error.InnerExceptions));
            }
            else
            {
                Assert.Same(primary, receipt.BodyFailure); Assert.Same(primary, bodySeenBeforeDelete);
                Assert.Same(primary, receipt.FirstFailure);
                Assert.Collection(error.InnerExceptions,
                    first => Assert.Same(primary, first), second => Assert.Same(actualCleanup, second));
            }
            Assert.Equal(1, writes); Assert.Equal(afterReturnedMove ? 1 : 0, moves); Assert.Equal(1, deletes);
            Assert.True(Directory.Exists(receipt.TemporaryPath));
            Assert.Equal(retainedMarker, await File.ReadAllBytesAsync(Path.Combine(receipt.TemporaryPath, "keep.bin"), ct));
            var destinationBytes = await File.ReadAllBytesAsync(destination, ct);
            if (!afterReturnedMove) Assert.Equal(previousBytes, destinationBytes);
            Assert.Equal(previousKeys.OrderBy(pair => pair.Key), secure.Values.OrderBy(pair => pair.Key));
            readTask = store.ReadAsync(gateway, account, profile, "grove", ct);
            Assert.Equal(afterReturnedMove ? "later saved draft" : "previous saved draft",
                (await readTask.WaitAsync(TimeSpan.FromSeconds(10), ct))!["body"]!.GetValue<string>());

            later = store.WriteAsync(gateway, account, profile, "grove", new() { ["body"] = "must remain blocked" }, ct);
            Assert.Same(error, await Assert.ThrowsAsync<ConnectedDraftStore.DraftWriteCleanupException>(() =>
                later.WaitAsync(TimeSpan.FromSeconds(10), ct)));
            Assert.Same(receipt, store.LastWriteReceipt);
            Assert.Equal(1, writes); Assert.Equal(afterReturnedMove ? 1 : 0, moves); Assert.Equal(1, deletes);
            Assert.Equal(destinationBytes, await File.ReadAllBytesAsync(destination, ct));
            Assert.Equal(retainedMarker, await File.ReadAllBytesAsync(Path.Combine(receipt.TemporaryPath, "keep.bin"), ct));
            Assert.Equal(previousKeys.OrderBy(pair => pair.Key), secure.Values.OrderBy(pair => pair.Key));
        }
        catch (Exception failure) { firstFailure = failure; }
        finally
        {
            // Release any original gate wait after an assertion fails, then join the SAME Tasks.
            try { cancellation.Cancel(); }
            catch (Exception failure) { firstFailure = firstFailure is null ? failure : new AggregateException(firstFailure, failure); }
            foreach (var original in new Task?[] { actual, readTask, later })
                if (original is not null)
                    try { await original; }
                    catch { /* These original outcomes are asserted above or retained by firstFailure. */ }
        }
        if (firstFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstFailure).Throw();
        // The existing fixture owns the synthetic tree; no recursive deletion is a product cleanup.
    }

    [Theory]
    [InlineData(false, 0, false)]
    [InlineData(false, 0, true)]
    [InlineData(false, 1, false)]
    [InlineData(false, 1, true)]
    [InlineData(true, 0, false)]
    [InlineData(true, 0, true)]
    [InlineData(true, 1, false)]
    [InlineData(true, 1, true)]
    public async Task DirectoryPreparationOrEnumerationFailureKeepsCiphertextAndKeysBeforeAnyEffect(bool purge, int phase, bool accessDenied)
    {
        var ct = TestContext.Current.CancellationToken;
        const string gateway = "https://one.example/";
        var secure = new KeyEffectsStorage(); var account = Guid.NewGuid(); var other = Guid.NewGuid(); var profile = Guid.NewGuid();
        var original = new ConnectedDraftStore(secure, _directory);
        await original.WriteAsync(gateway, account, profile, "grove", new() { ["body"] = "selected private draft" }, ct);
        await original.WriteAsync(gateway, other, profile, "grove", new() { ["body"] = "other private draft" }, ct);
        var local = Path.Combine(_directory, "local-work.aquavelle");
        await File.WriteAllBytesAsync(local, [1, 2, 3], ct);
        var originalFiles = Directory.GetFiles(_directory).ToDictionary(path => path, File.ReadAllBytes);
        var prefix = ConnectedDraftStore.AccountPartition(gateway, account);
        if (!purge) secure.Values.Remove("cloud-drafts.v1." + prefix); // Synthetic lost-key setup, never native storage.
        var originalKeys = secure.Values.ToDictionary(pair => pair.Key, pair => pair.Value);
        secure.ResetEffects();
        Exception primary = accessDenied ? new UnauthorizedAccessException("Synthetic original directory denial")
            : new IOException("Synthetic original directory I/O failure");
        var files = new DraftDirectoryCalls(primary, phase);
        var store = new ConnectedDraftStore(secure, _directory, files.Writes, files.Directory);
        Func<CancellationToken, Task> invoke = token => purge ? store.ClearAccountAsync(gateway, account, token)
            : store.WriteAsync(gateway, account, profile, "grove", new() { ["body"] = "must not replace bytes" }, token);
        var actual = invoke(ct);
        Assert.Same(primary, await Assert.ThrowsAnyAsync<Exception>(() => actual));
        Assert.True(actual.IsFaulted); Assert.False(actual.IsCanceled);
        Assert.Equal(1, files.PrepareCount); Assert.Equal(phase == 0 ? 0 : 1, files.EnumerateCount);
        Assert.All(files.Patterns, pattern => Assert.Equal(prefix + "-*.draft", pattern));
        Assert.Equal(0, secure.SetCount); Assert.Equal(0, secure.RemoveCount);
        Assert.Equal(0, files.WriteCount); Assert.Equal(0, files.MoveCount); Assert.Equal(0, files.DeleteCount);
        Assert.Null(store.LastWriteReceipt);
        Assert.Equal(originalKeys.OrderBy(pair => pair.Key), secure.Values.OrderBy(pair => pair.Key));
        Assert.Equal(originalFiles.Keys.OrderBy(path => path), Directory.GetFiles(_directory).OrderBy(path => path));
        foreach (var pair in originalFiles) Assert.Equal(pair.Value, await File.ReadAllBytesAsync(pair.Key, ct));

        // A distinct explicit call reaches the same throwing boundary, proving the original gate returned.
        // If gate release regresses, cancellation settles this exact retained Task even when the assertion fails.
        using var retryCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var retry = invoke(retryCancellation.Token);
        try
        {
            Assert.True(retry.IsCompleted, "The original draft gate was not released after the directory failure.");
            Assert.Same(primary, await Assert.ThrowsAnyAsync<Exception>(() => retry));
            Assert.Equal(2, files.PrepareCount); Assert.Equal(phase == 0 ? 0 : 2, files.EnumerateCount);
            Assert.Equal(0, secure.SetCount); Assert.Equal(0, secure.RemoveCount);
            Assert.Equal(0, files.WriteCount); Assert.Equal(0, files.MoveCount); Assert.Equal(0, files.DeleteCount);
        }
        finally
        {
            retryCancellation.Cancel();
            try { await retry; } catch { /* The retained original failure was asserted; keep an earlier assertion FIRST. */ }
        }
    }

    [Fact] public async Task FirstSavePreparesAndEnumeratesMissingDirectoryBeforeCreatingItsKey()
    {
        var ct = TestContext.Current.CancellationToken;
        const string gateway = "https://one.example/";
        var secure = new KeyEffectsStorage(); var account = Guid.NewGuid(); var profile = Guid.NewGuid();
        var files = new DraftDirectoryCalls();
        Assert.False(Directory.Exists(_directory));
        secure.BeforeSet = () =>
        {
            Assert.True(Directory.Exists(_directory)); Assert.Empty(Directory.GetFiles(_directory));
            Assert.Equal(1, files.PrepareCount); Assert.Equal(1, files.EnumerateCount);
        };
        var store = new ConnectedDraftStore(secure, _directory, files.Writes, files.Directory);
        await store.WriteAsync(gateway, account, profile, "grove", new() { ["body"] = "first private leaf" }, ct);
        Assert.Equal(1, secure.SetCount); Assert.Equal(0, secure.RemoveCount);
        Assert.Equal(1, files.PrepareCount); Assert.Equal(1, files.EnumerateCount);
        Assert.Equal(1, files.WriteCount); Assert.Equal(1, files.MoveCount);
        Assert.Equal("first private leaf", (await store.ReadAsync(gateway, account, profile, "grove", ct))!["body"]!.GetValue<string>());
        Assert.Single(Directory.GetFiles(_directory, "*.draft"));
    }

    [Fact] public async Task MissingDirectoryPurgePreparesEmptyDirectoryThenRemovesOnlyTheSelectedKey()
    {
        var ct = TestContext.Current.CancellationToken;
        const string gateway = "https://one.example/";
        var secure = new KeyEffectsStorage(); var account = Guid.NewGuid(); var other = Guid.NewGuid();
        var selectedKey = "cloud-drafts.v1." + ConnectedDraftStore.AccountPartition(gateway, account);
        var otherKey = "cloud-drafts.v1." + ConnectedDraftStore.AccountPartition(gateway, other);
        secure.Values[selectedKey] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        secure.Values[otherKey] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var otherValue = secure.Values[otherKey]; var files = new DraftDirectoryCalls();
        Assert.False(Directory.Exists(_directory));
        secure.BeforeRemove = () =>
        {
            Assert.True(Directory.Exists(_directory)); Assert.Empty(Directory.GetFiles(_directory));
            Assert.Equal(1, files.PrepareCount); Assert.Equal(1, files.EnumerateCount);
        };
        var store = new ConnectedDraftStore(secure, _directory, files.Writes, files.Directory);
        await store.ClearAccountAsync(gateway, account, ct);
        Assert.True(Directory.Exists(_directory)); Assert.Empty(Directory.GetFiles(_directory));
        Assert.False(secure.Values.ContainsKey(selectedKey)); Assert.Equal(otherValue, secure.Values[otherKey]);
        Assert.Equal(0, secure.SetCount); Assert.Equal(1, secure.RemoveCount);
        Assert.Equal(0, files.WriteCount); Assert.Equal(0, files.MoveCount); Assert.Equal(0, files.DeleteCount);
        Assert.Equal(ConnectedDraftStore.AccountPartition(gateway, account) + "-*.draft", Assert.Single(files.Patterns));
    }

    [Fact] public async Task OtherAccountCiphertextAllowsFirstSaveAndSurvivesSelectedAccountPurge()
    {
        var ct = TestContext.Current.CancellationToken;
        const string gateway = "https://one.example/";
        var secure = new KeyEffectsStorage(); var account = Guid.NewGuid(); var other = Guid.NewGuid(); var profile = Guid.NewGuid();
        var original = new ConnectedDraftStore(secure, _directory);
        await original.WriteAsync(gateway, other, profile, "grove", new() { ["body"] = "other account remains" }, ct);
        var otherPath = Assert.Single(Directory.GetFiles(_directory, "*.draft")); var otherBytes = await File.ReadAllBytesAsync(otherPath, ct);
        var otherKey = Assert.Single(secure.Values); secure.ResetEffects();
        var local = Path.Combine(_directory, "local-work.aquavelle"); await File.WriteAllBytesAsync(local, [4, 5, 6], ct);
        var files = new DraftDirectoryCalls(); var store = new ConnectedDraftStore(secure, _directory, files.Writes, files.Directory);
        await store.WriteAsync(gateway, account, profile, "grove", new() { ["body"] = "new account draft" }, ct);
        Assert.Equal(1, secure.SetCount);
        Assert.Equal("new account draft", (await store.ReadAsync(gateway, account, profile, "grove", ct))!["body"]!.GetValue<string>());
        await store.ClearAccountAsync(gateway, account, ct);
        Assert.Equal(1, secure.RemoveCount); Assert.Equal(otherKey, Assert.Single(secure.Values));
        Assert.Equal(otherBytes, await File.ReadAllBytesAsync(otherPath, ct));
        Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(local, ct));
        Assert.Equal("other account remains", (await store.ReadAsync(gateway, other, profile, "grove", ct))!["body"]!.GetValue<string>());
        Assert.Single(Directory.GetFiles(_directory, "*.draft"));
    }

    private sealed class DraftDirectoryCalls
    {
        private readonly Exception? _failure; private readonly int _phase;
        internal DraftDirectoryCalls(Exception? failure = null, int phase = -1)
        {
            _failure = failure; _phase = phase;
            Directory = new(Prepare, Enumerate); Writes = new(Write, Move, Delete);
        }
        internal ConnectedDraftStore.DraftDirectory Directory { get; }
        internal ConnectedDraftStore.WriteFiles Writes { get; }
        internal int PrepareCount { get; private set; }
        internal int EnumerateCount { get; private set; }
        internal int WriteCount { get; private set; }
        internal int MoveCount { get; private set; }
        internal int DeleteCount { get; private set; }
        internal List<string> Patterns { get; } = [];
        private void Prepare(string path)
        {
            PrepareCount++;
            if (_phase == 0) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(_failure!).Throw();
            System.IO.Directory.CreateDirectory(path);
        }
        private string[] Enumerate(string path, string pattern)
        {
            EnumerateCount++; Patterns.Add(pattern);
            var received = System.IO.Directory.GetFiles(path, pattern);
            if (_phase == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(_failure!).Throw();
            return received;
        }
        private Task Write(string path, byte[] bytes, CancellationToken ct)
        { WriteCount++; return File.WriteAllBytesAsync(path, bytes, ct); }
        private void Move(string source, string destination, bool overwrite)
        { MoveCount++; File.Move(source, destination, overwrite); }
        private void Delete(string path) { DeleteCount++; File.Delete(path); }
    }

    private sealed class KeyEffectsStorage : ISecureStorageService
    {
        internal Dictionary<string, string> Values { get; } = [];
        internal int SetCount { get; private set; }
        internal int RemoveCount { get; private set; }
        internal Action? BeforeSet { get; set; }
        internal Action? BeforeRemove { get; set; }
        internal void ResetEffects() { SetCount = 0; RemoveCount = 0; }
        public Task<string?> GetAsync(string key) => Task.FromResult(Values.GetValueOrDefault(key));
        public Task SetAsync(string key, string value)
        { SetCount++; BeforeSet?.Invoke(); Values[key] = value; return Task.CompletedTask; }
        public Task<bool> RemoveAsync(string key)
        { RemoveCount++; BeforeRemove?.Invoke(); return Task.FromResult(Values.Remove(key)); }
    }

    private sealed class DraftWriteFaults
    {
        private readonly int _phase; private readonly bool _cleanupFails;
        private readonly CancellationTokenSource? _cancelAfterWrite;
        internal DraftWriteFaults(int phase, bool cleanupFails, CancellationTokenSource? cancelAfterWrite = null)
        {
            _phase = phase; _cleanupFails = cleanupFails; _cancelAfterWrite = cancelAfterWrite;
            Files = new(Write, Move, Delete);
        }
        internal ConnectedDraftStore.WriteFiles Files { get; }
        internal ConnectedDraftStore? Store { get; set; }
        internal IOException PrimaryError { get; } = new("Synthetic original draft write/move failure");
        internal IOException CleanupError { get; } = new("Synthetic original temporary-delete failure");
        internal Exception? BodySeenBeforeDelete { get; private set; }
        internal Task? ReturnedWriteTask { get; private set; }
        internal int WriteCount { get; private set; }
        internal int MoveCount { get; private set; }
        internal int DeleteCount { get; private set; }
        internal bool FaultEnabled { get; set; } = true;
        internal bool RecreateTemporaryAfterMove { get; set; }
        private Task Write(string path, byte[] bytes, CancellationToken ct)
        {
            WriteCount++;
            var actualFileTask = File.WriteAllBytesAsync(path, bytes, ct);
            return ReturnedWriteTask = FaultEnabled && _phase == 0 ? ThrowAfterStoredBytesAsync(actualFileTask)
                : FaultEnabled && _phase == 2 ? CancelAfterStoredBytesAsync(actualFileTask) : actualFileTask;
        }
        internal async Task ThrowAfterStoredBytesAsync(Task actualFileTask)
        {
            await actualFileTask;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(PrimaryError).Throw();
        }
        private async Task CancelAfterStoredBytesAsync(Task actualFileTask)
        { await actualFileTask; _cancelAfterWrite!.Cancel(); }
        private void Move(string source, string destination, bool overwrite)
        {
            MoveCount++;
            if (FaultEnabled && _phase == 1) ThrowBeforeRename(PrimaryError);
            File.Move(source, destination, overwrite);
            // Model a later temporary entry explicitly; File.Move normally consumes its source.
            // This synthetic fault setup grants no concurrent-writer/native qualification.
            if (RecreateTemporaryAfterMove) File.WriteAllBytes(source, File.ReadAllBytes(destination));
        }
        internal static void ThrowBeforeRename(Exception primary) => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();
        private void Delete(string path)
        {
            DeleteCount++; BodySeenBeforeDelete = Store!.LastWriteReceipt!.BodyFailure;
            if (FaultEnabled && _cleanupFails) throw CleanupError;
            File.Delete(path);
        }
    }

    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    private sealed class MemorySecureStorage : ISecureStorageService
    {
        public Dictionary<string, string> Values { get; } = [];
        public Task<string?> GetAsync(string key) => Task.FromResult(Values.GetValueOrDefault(key));
        public Task SetAsync(string key, string value) { Values[key] = value; return Task.CompletedTask; }
        public Task<bool> RemoveAsync(string key) => Task.FromResult(Values.Remove(key));
    }
}

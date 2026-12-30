// SPDX-License-Identifier: MPL-2.0
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Aquavelle.Infrastructure.Data;

namespace Aquavelle.Infrastructure.Tests.Services;

// Managed failure cases for the exact cleanup helper used by both factory catch
// frames. These do not simulate or establish native SQLite close completion.
public sealed class LocalDatabaseAcquisitionCleanupTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SuccessfulCleanupPreservesOriginalFailureAndAcquisitionStack(bool cancelled)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Exception original = cancelled
            ? new OperationCanceledException(cancellation.Token)
            : new IOException("Original open failure");
        var connection = new RecordingConnection(() => ValueTask.CompletedTask);

        var caught = await Record.ExceptionAsync(() => FailedAcquisitionAsync(connection, original));

        Assert.Same(original, caught);
        Assert.Contains(nameof(ThrowAcquisitionFailure), caught!.StackTrace!);
        Assert.Equal(1, connection.DisposalCalls);
        if (cancelled)
            Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(caught).CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DualFailureRetainsSameConnectionAndExactOrderedErrors(bool synchronousCleanupFailure)
    {
        var original = new IOException("Original key-command failure");
        var cleanup = new InvalidOperationException("Original close failure");
        var connection = FailingConnection(cleanup, synchronousCleanupFailure);

        var caught = await Assert.ThrowsAsync<LocalDatabaseAcquisitionCleanupException>(
            () => FailedAcquisitionAsync(connection, original));

        Assert.Same(connection, caught.RetainedConnection);
        Assert.Same(original, caught.AcquisitionFailure);
        Assert.Same(cleanup, caught.CleanupFailure);
        Assert.Collection(caught.InnerExceptions, error => Assert.Same(original, error),
            error => Assert.Same(cleanup, error));
        Assert.Contains(nameof(ThrowAcquisitionFailure), original.StackTrace!);
        Assert.Equal(1, connection.DisposalCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledAcquisitionWithCleanupFaultRetainsOriginalTokenFirst(bool synchronousCleanupFailure)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var original = new OperationCanceledException(cancellation.Token);
        var cleanup = new IOException("Close failed after cancellation");
        var connection = FailingConnection(cleanup, synchronousCleanupFailure);

        var caught = await Assert.ThrowsAsync<LocalDatabaseAcquisitionCleanupException>(
            () => FailedAcquisitionAsync(connection, original));

        Assert.Same(original, caught.InnerExceptions[0]);
        Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(caught.AcquisitionFailure).CancellationToken);
        Assert.Same(cleanup, caught.InnerExceptions[1]);
        Assert.Same(connection, caught.RetainedConnection);
        Assert.Equal(1, connection.DisposalCalls);
    }

    [Fact]
    public async Task DelayedSuccessfulCleanupIsAwaitedBeforeOriginalRethrow()
    {
        var cleanupFlight = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = new IOException("Original context-construction failure");
        var connection = new RecordingConnection(() => new ValueTask(cleanupFlight.Task));

        var acquisition = FailedAcquisitionAsync(connection, original);
        Assert.Equal(1, connection.DisposalCalls);
        Assert.Same(cleanupFlight.Task, connection.ReturnedCleanupTask);
        Assert.False(acquisition.IsCompleted);
        cleanupFlight.SetResult(true);

        var caught = await Assert.ThrowsAsync<IOException>(() => acquisition);
        Assert.Same(original, caught);
        Assert.Contains(nameof(ThrowAcquisitionFailure), caught.StackTrace!);
        Assert.Equal(1, connection.DisposalCalls);
    }

    [Fact]
    public async Task DelayedCleanupFaultIsAwaitedAndRetainedWithoutRetry()
    {
        var cleanupFlight = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = new IOException("Original open failure");
        var cleanup = new IOException("Original delayed close failure");
        var connection = new RecordingConnection(() => new ValueTask(cleanupFlight.Task));

        var acquisition = FailedAcquisitionAsync(connection, original);
        Assert.Equal(1, connection.DisposalCalls);
        Assert.Same(cleanupFlight.Task, connection.ReturnedCleanupTask);
        Assert.False(acquisition.IsCompleted);
        cleanupFlight.SetException(cleanup);

        var caught = await Assert.ThrowsAsync<LocalDatabaseAcquisitionCleanupException>(() => acquisition);
        Assert.Same(original, caught.AcquisitionFailure);
        Assert.Same(cleanup, caught.CleanupFailure);
        Assert.Same(connection, caught.RetainedConnection);
        Assert.Same(cleanupFlight.Task, connection.ReturnedCleanupTask);
        Assert.Equal(1, connection.DisposalCalls);
    }

    private static RecordingConnection FailingConnection(Exception cleanup, bool synchronous)
        => new(() => synchronous ? throw cleanup : new ValueTask(Task.FromException(cleanup)));

    private static async Task FailedAcquisitionAsync(DbConnection connection, Exception original)
    {
        try
        {
            ThrowAcquisitionFailure(original);
        }
        catch (Exception acquisitionFailure)
        {
            await LocalDatabaseFactory.DisposeFailedAcquisitionAsync(connection, acquisitionFailure);
            throw;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowAcquisitionFailure(Exception original) => throw original;

    private sealed class RecordingConnection(Func<ValueTask> dispose) : DbConnection
    {
        public int DisposalCalls { get; private set; }
        public Task? ReturnedCleanupTask { get; private set; }

        public override ValueTask DisposeAsync()
        {
            DisposalCalls++;
            var flight = dispose();
            ReturnedCleanupTask = flight.AsTask();
            return new ValueTask(ReturnedCleanupTask);
        }

        [AllowNull]
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => string.Empty;
        public override string DataSource => string.Empty;
        public override string ServerVersion => string.Empty;
        public override ConnectionState State => ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        public override void Close() => throw new NotSupportedException();
        public override void Open() => throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
    }
}

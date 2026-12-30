// SPDX-License-Identifier: MPL-2.0
using System.Data;
using Aquavelle.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aquavelle.Infrastructure.Tests.Services;

public sealed class LocalDatabaseOwnedConnectionLifetimeTests
{
    [Fact]
    public async Task PlainOperationClosesItsWalBeforeTheNextOperationAndPreservesCommittedData()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Aquavelle-owned-connection-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "workspace.db");
        var walPath = path + "-wal";
        var sharedMemoryPath = path + "-shm";
        var marker = Guid.NewGuid().ToString("N");
        var factory = new LocalDatabaseFactory(path, useEncryption: false, keyProvider: null);

        await RunWithCleanupAsync(async () =>
        {
            Assert.False(File.Exists(path));
            var first = await factory.CreateAsync();
            await RunWithCleanupAsync(async () =>
            {
                var connection = Assert.IsType<SqliteConnection>(first.Database.GetDbConnection());
                Assert.Equal(ConnectionState.Closed, connection.State);
                Assert.False(File.Exists(path));
                await first.Database.OpenConnectionAsync();

                await using (var journal = connection.CreateCommand())
                {
                    journal.CommandText = "PRAGMA journal_mode = WAL;";
                    Assert.Equal("wal", Assert.IsType<string>(await journal.ExecuteScalarAsync()));
                }
                await using (var create = connection.CreateCommand())
                {
                    create.CommandText = "CREATE TABLE operation_marker (value TEXT NOT NULL);";
                    await create.ExecuteNonQueryAsync();
                }
                await using (var insert = connection.CreateCommand())
                {
                    insert.CommandText = "INSERT INTO operation_marker (value) VALUES ($marker);";
                    insert.Parameters.AddWithValue("$marker", marker);
                    Assert.Equal(1, await insert.ExecuteNonQueryAsync());
                }

                // No statement remains alive when the operation-owned context closes.
                Assert.True(File.Exists(walPath));
                Assert.True(new FileInfo(walPath).Length > 0);
                Assert.True(File.Exists(sharedMemoryPath));
            }, () => first.DisposeAsync());

            // Observe close cleanup before another connection can change either sidecar.
            Assert.False(File.Exists(walPath));
            Assert.False(File.Exists(sharedMemoryPath));

            var second = await factory.CreateAsync();
            await RunWithCleanupAsync(async () =>
            {
                var connection = Assert.IsType<SqliteConnection>(second.Database.GetDbConnection());
                Assert.Equal(ConnectionState.Closed, connection.State);
                await second.Database.OpenConnectionAsync();
                await using (var read = connection.CreateCommand())
                {
                    read.CommandText = "SELECT value FROM operation_marker;";
                    Assert.Equal(marker, Assert.IsType<string>(await read.ExecuteScalarAsync()));
                }
            }, () => second.DisposeAsync());

            Assert.False(File.Exists(walPath));
            Assert.False(File.Exists(sharedMemoryPath));
        }, () =>
        {
            // Only this unique fixture is removed, after the behavioral observations.
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
            return ValueTask.CompletedTask;
        });
    }

    private static async Task RunWithCleanupAsync(Func<Task> body, Func<ValueTask> cleanup)
    {
        Exception? originalFailure = null;
        try
        {
            await body();
        }
        catch (Exception failure)
        {
            originalFailure = failure;
            throw;
        }
        finally
        {
            try
            {
                await cleanup();
            }
            catch (Exception cleanupFailure) when (originalFailure is not null)
            {
                throw new AggregateException("The scenario failed before its owned cleanup also failed.",
                    originalFailure, cleanupFailure);
            }
        }
    }
}

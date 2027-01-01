// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Services;
using System.Data;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aquavelle.Infrastructure.Data;

// Contexts belong to one operation. The factory retains only configuration and the device key.
public sealed class LocalDatabaseFactory(string databasePath, bool useEncryption, EncryptionKeyProvider? keyProvider,
    Action<string>? prepareDirectory = null, Action? initializeNativeProvider = null)
{
    private static readonly Lazy<bool> DefaultNativeProvider = new(() =>
    {
        SQLitePCL.Batteries_V2.Init();
        return true;
    });

    private readonly Lazy<bool> _nativeProvider = new(() =>
    {
        if (initializeNativeProvider is null)
            return DefaultNativeProvider.Value;
        initializeNativeProvider();
        return true;
    });

    private readonly Func<string, long?> _observeDatabaseLength = ObserveOriginalDatabaseLength;

    // The original per-instance metadata boundary is substitutable only by the internal
    // managed fixture. Public construction and native/provider ownership are unchanged.
    internal LocalDatabaseFactory(string databasePath, bool useEncryption, EncryptionKeyProvider? keyProvider,
        Action<string>? prepareDirectory, Action? initializeNativeProvider, Func<string, long?> observeDatabaseLength)
        : this(databasePath, useEncryption, keyProvider, prepareDirectory, initializeNativeProvider)
    {
        _observeDatabaseLength = observeDatabaseLength ?? throw new ArgumentNullException(nameof(observeDatabaseLength));
    }

    private static long? ObserveOriginalDatabaseLength(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        // FileInfo.Length can also report FileNotFound for a directory. That conflict,
        // or a failure after this observation, is not evidence of a missing database.
        if ((attributes & FileAttributes.Directory) != 0)
            throw new IOException("The local database path is a directory. Existing data has been kept.");
        return new FileInfo(path).Length;
    }

    public bool UsesEncryption => useEncryption;
    internal string DatabasePath => Path.GetFullPath(databasePath);

    // Read an existing store without initializing storage or creating a device key.
    // Read-only WAL access can still require SQLite's coordination files; this is not
    // a whole-instance snapshot or native filesystem admission boundary.
    public async Task<AquavelleDbContext> OpenExistingReadOnlyAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var path = Path.GetFullPath(databasePath);
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
            throw new LocalStorageException("Your existing local workspace is unavailable. No local data was changed.");

        ct.ThrowIfCancellationRequested();
        _ = _nativeProvider.Value;
        string? quotedKey = null;
        if (useEncryption)
        {
            var key = await (keyProvider ?? throw new LocalStorageException("Encrypted local storage requires a persistent device key provider."))
                .GetOrCreateAsync(databaseExists: true, ct).ConfigureAwait(false);
            quotedKey = await QuoteKeyAsync(key, ct).ConfigureAwait(false);
        }

        var connectionString = new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        var connection = new SqliteConnection(connectionString.ToString());
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            if (quotedKey is not null)
            {
                using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA key = " + quotedKey + ";";
                await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();

            var options = new DbContextOptionsBuilder<AquavelleDbContext>()
                .UseSqlite(connection, contextOwnsConnection: true).Options;
            return new AquavelleDbContext(options);
        }
        catch (Exception acquisitionFailure)
        {
            await DisposeFailedAcquisitionAsync(connection, acquisitionFailure).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<AquavelleDbContext> CreateAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _ = _nativeProvider.Value;
        var path = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        prepareDirectory?.Invoke(directory);

        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false };
        if (!useEncryption)
            return new AquavelleDbContext(new DbContextOptionsBuilder<AquavelleDbContext>()
                .UseSqlite(connectionString.ToString()).Options);

        // Only a completed original observation can authorize missing/empty-store key policy.
        // This ordinary metadata guard is not a native custody or atomic namespace grant.
        var databaseExists = _observeDatabaseLength(path) is > 0;
        var key = await (keyProvider ?? throw new LocalStorageException("Encrypted local storage requires a persistent device key provider."))
            .GetOrCreateAsync(databaseExists, ct).ConfigureAwait(false);
        var quotedKey = await QuoteKeyAsync(key, ct).ConfigureAwait(false);

        // Apply the key directly instead of using connection-string Password quoting.
        // SQLite >= 3.48 reads that file even for SELECT quote, so key it first instead.
        // An operation owns its keyed connection; it must never enter an unkeyed pool.
        var connection = new SqliteConnection(connectionString.ToString());
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA key = " + quotedKey + ";";
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            // Re-apply SQLCipher key if a guard (e.g. pre-migration snapshot capture/restore) closes and reopens this connection.
            connection.StateChange += (_, args) =>
            {
                if (args.OriginalState != ConnectionState.Open && args.CurrentState == ConnectionState.Open)
                {
                    using var rekey = connection.CreateCommand();
                    rekey.CommandText = "PRAGMA key = " + quotedKey + ";";
                    rekey.ExecuteNonQuery();
                }
            };

            var options = new DbContextOptionsBuilder<AquavelleDbContext>()
                .UseSqlite(connection, contextOwnsConnection: true).Options;
            return new AquavelleDbContext(options);
        }
        catch (Exception acquisitionFailure)
        {
            await DisposeFailedAcquisitionAsync(connection, acquisitionFailure).ConfigureAwait(false);
            throw;
        }
    }

    // Only the already acquired persistent connection belongs to these catch frames.
    // A cleanup fault retains that receiver; it does not establish native retirement.
    internal static async Task DisposeFailedAcquisitionAsync(DbConnection connection, Exception acquisitionFailure)
    {
        try
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception cleanupFailure)
        {
            throw new LocalDatabaseAcquisitionCleanupException(connection, acquisitionFailure, cleanupFailure);
        }
    }

    private static async Task<string> QuoteKeyAsync(string key, CancellationToken ct)
    {
        // Use SQLite's escaping rules without touching any persistent database.
        await using var memory = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = ":memory:", Mode = SqliteOpenMode.Memory, Pooling = false }.ToString());
        await memory.OpenAsync(ct).ConfigureAwait(false);
        using var command = memory.CreateCommand();
        command.CommandText = "SELECT quote($password);";
        command.Parameters.AddWithValue("$password", key);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string
            ?? throw new LocalStorageException("The device could not prepare its local storage key. Your data has been kept.");
    }
}

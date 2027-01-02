// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Infrastructure.Data;
using Microsoft.Data.Sqlite;

namespace Aquavelle.Infrastructure.Recovery;

/// <summary>
/// Produces and verifies SQLCipher-encrypted workspace database snapshots normalized to
/// <c>journal_mode=DELETE</c> (eliminating <c>-wal</c>/<c>-shm</c> sidecars for cloud folders),
/// runs read-only <c>PRAGMA integrity_check</c> validation, preserves workspace key fingerprints,
/// and supports verified atomic restore without touching live data on failure.
/// </summary>
public sealed class SqliteBackupSnapshotVaultService : IBackupSnapshotVaultService
{
    public const string SnapshotFileName = "aquavelle-vault.sqlcipher.db";
    internal const string BackupKeyStorageName = "aquavelle.backup.sqlcipher.key";
    private const string FallbackKeyFileName = ".aquavelle-backup-key";
    private const int SchemaVersion = 3;

    private static readonly Lazy<bool> NativeProviderInitialized = new(() =>
    {
        SQLitePCL.Batteries_V2.Init();
        return true;
    });

    private static readonly byte[] PlainSqliteHeader = "SQLite format 3\0"u8.ToArray();

    private readonly LocalDatabaseFactory _factory;
    private readonly ISecureStorageService? _secureStorage;
    private readonly EncryptionKeyProvider? _dbKeyProvider;
    private readonly SemaphoreSlim _keyGate = new(1, 1);
    private string? _cachedKey;

    public SqliteBackupSnapshotVaultService(
        LocalDatabaseFactory factory,
        ISecureStorageService? secureStorage = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _secureStorage = secureStorage;
        _dbKeyProvider = secureStorage is null ? null : new EncryptionKeyProvider(secureStorage);
    }

    public int CurrentDatabaseSchemaVersion => SchemaVersion;

    public async Task<string> GetOrCreateKeyFingerprintSha256Async(CancellationToken ct = default)
    {
        var key = await GetOrCreateSnapshotKeyAsync(allowCreate: true, ct).ConfigureAwait(false);
        return ComputeKeyFingerprintSha256(key);
    }

    public Task<long> EstimateBackupSizeBytesAsync(string liveVaultDirectory, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(liveVaultDirectory);
        ct.ThrowIfCancellationRequested();

        var dbPath = ResolveLiveDatabasePath(liveVaultDirectory);
        long total = 0;
        foreach (var candidate in new[] { dbPath, dbPath + "-wal", dbPath + "-shm" })
        {
            if (File.Exists(candidate))
            {
                total += new FileInfo(candidate).Length;
            }
        }

        return Task.FromResult(Math.Max(total, 8192L));
    }

    public async Task<AquavelleBackupSnapshotExportResult> ExportConsistentSnapshotAsync(
        string liveVaultDirectory,
        string stagingDirectory,
        string backupId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(liveVaultDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupId);
        ct.ThrowIfCancellationRequested();

        _ = NativeProviderInitialized.Value;
        EnsureNotSymlinkDirectory(stagingDirectory);
        Directory.CreateDirectory(stagingDirectory);

        var snapshotKey = await GetOrCreateSnapshotKeyAsync(allowCreate: true, ct).ConfigureAwait(false);
        var fingerprint = ComputeKeyFingerprintSha256(snapshotKey);
        var quotedSnapshotKey = await QuoteSqlLiteralAsync(snapshotKey, ct).ConfigureAwait(false);

        var stagedDbPath = Path.Combine(Path.GetFullPath(stagingDirectory), SnapshotFileName);
        DeleteDatabaseAndSidecars(stagedDbPath);

        var liveDbPath = ResolveLiveDatabasePath(liveVaultDirectory);
        var resolvedSchemaVersion = SchemaVersion;

        if (File.Exists(liveDbPath) && new FileInfo(liveDbPath).Length > 0)
        {
            if (_factory.UsesEncryption)
            {
                var dbKey = await GetLiveDatabaseKeyAsync(databaseExists: true, ct).ConfigureAwait(false);
                var quotedDbKey = await QuoteSqlLiteralAsync(dbKey, ct).ConfigureAwait(false);

                var srcConn = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = liveDbPath,
                    Mode = SqliteOpenMode.ReadWrite,
                    Pooling = false,
                }.ToString());
                var dstConn = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = stagedDbPath,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    Pooling = false,
                }.ToString());
                try
                {
                    await srcConn.OpenAsync(ct).ConfigureAwait(false);
                    await ExecuteNonQueryAsync(srcConn, "PRAGMA key = " + quotedDbKey + ";", ct).ConfigureAwait(false);
                    resolvedSchemaVersion = await ReadUserVersionOrDefaultAsync(srcConn, SchemaVersion, ct).ConfigureAwait(false);

                    await dstConn.OpenAsync(ct).ConfigureAwait(false);
                    await ExecuteNonQueryAsync(dstConn, "PRAGMA key = " + quotedSnapshotKey + ";", ct).ConfigureAwait(false);
                    srcConn.BackupDatabase(dstConn);
                    await NormalizeDeleteJournalAndVerifyAsync(dstConn, ct).ConfigureAwait(false);
                }
                finally
                {
                    SqliteConnection.ClearPool(dstConn);
                    SqliteConnection.ClearPool(srcConn);
                    await dstConn.DisposeAsync().ConfigureAwait(false);
                    await srcConn.DisposeAsync().ConfigureAwait(false);
                }
            }
            else
            {
                var liveDir = Path.GetDirectoryName(liveDbPath)!;
                var tempPlainWork = Path.Combine(liveDir, $".{Path.GetFileName(liveDbPath)}.plainwork-{Guid.NewGuid():N}.tmp");
                try
                {
                    var srcConn = new SqliteConnection(new SqliteConnectionStringBuilder
                    {
                        DataSource = liveDbPath,
                        Mode = SqliteOpenMode.ReadWrite,
                        Pooling = false,
                    }.ToString());
                    var workConn = new SqliteConnection(new SqliteConnectionStringBuilder
                    {
                        DataSource = tempPlainWork,
                        Mode = SqliteOpenMode.ReadWriteCreate,
                        Pooling = false,
                    }.ToString());
                    try
                    {
                        await srcConn.OpenAsync(ct).ConfigureAwait(false);
                        resolvedSchemaVersion = await ReadUserVersionOrDefaultAsync(srcConn, SchemaVersion, ct).ConfigureAwait(false);

                        await workConn.OpenAsync(ct).ConfigureAwait(false);
                        srcConn.BackupDatabase(workConn);
                    }
                    finally
                    {
                        SqliteConnection.ClearPool(srcConn);
                        await srcConn.DisposeAsync().ConfigureAwait(false);
                    }

                    try
                    {
                        var quotedStagedPath = await QuoteSqlLiteralAsync(stagedDbPath, ct).ConfigureAwait(false);
                        await ExecuteNonQueryAsync(
                            workConn,
                            $"ATTACH DATABASE {quotedStagedPath} AS aquavelle_enc KEY {quotedSnapshotKey};",
                            ct).ConfigureAwait(false);
                        try
                        {
                            await ExecuteScalarStringAsync(workConn, "SELECT sqlcipher_export('aquavelle_enc');", ct).ConfigureAwait(false);
                            await ExecuteNonQueryAsync(
                                workConn,
                                $"PRAGMA aquavelle_enc.user_version = {resolvedSchemaVersion.ToString(CultureInfo.InvariantCulture)};",
                                ct).ConfigureAwait(false);
                        }
                        finally
                        {
                            await ExecuteNonQueryAsync(workConn, "DETACH DATABASE aquavelle_enc;", ct).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        SqliteConnection.ClearPool(workConn);
                        await workConn.DisposeAsync().ConfigureAwait(false);
                    }
                }
                finally
                {
                    DeleteDatabaseAndSidecars(tempPlainWork);
                }

                await NormalizeExistingEncryptedSnapshotAsync(stagedDbPath, quotedSnapshotKey, ct).ConfigureAwait(false);
            }
        }
        else
        {
            var dstConn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = stagedDbPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
            }.ToString());
            try
            {
                await dstConn.OpenAsync(ct).ConfigureAwait(false);
                await ExecuteNonQueryAsync(dstConn, "PRAGMA key = " + quotedSnapshotKey + ";", ct).ConfigureAwait(false);
                await ExecuteNonQueryAsync(dstConn, "PRAGMA journal_mode = DELETE;", ct).ConfigureAwait(false);
                await ExecuteNonQueryAsync(
                    dstConn,
                    "CREATE TABLE IF NOT EXISTS __aquavelle_backup_marker (id INTEGER PRIMARY KEY, backup_id TEXT NOT NULL);",
                    ct).ConfigureAwait(false);
                await using (var insert = dstConn.CreateCommand())
                {
                    insert.CommandText = "INSERT OR REPLACE INTO __aquavelle_backup_marker (id, backup_id) VALUES (1, $backupId);";
                    insert.Parameters.AddWithValue("$backupId", backupId.Trim());
                    await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
                await ExecuteNonQueryAsync(
                    dstConn,
                    $"PRAGMA user_version = {SchemaVersion.ToString(CultureInfo.InvariantCulture)};",
                    ct).ConfigureAwait(false);
            }
            finally
            {
                SqliteConnection.ClearPool(dstConn);
                await dstConn.DisposeAsync().ConfigureAwait(false);
            }
        }

        DeleteSidecars(stagedDbPath);
        EnsureNoSidecarsPresent(stagingDirectory);

        var ok = await VerifySnapshotArtifactAsync(stagedDbPath, fingerprint, ct).ConfigureAwait(false);
        if (!ok)
        {
            throw new IOException("Exported SQLCipher workspace snapshot failed read-only integrity verification.");
        }

        var sizeBytes = new FileInfo(stagedDbPath).Length;
        return new AquavelleBackupSnapshotExportResult(
            ArtifactRelativePaths: [SnapshotFileName],
            TotalBytes: sizeBytes,
            DatabaseSchemaVersion: resolvedSchemaVersion);
    }

    public async Task<bool> VerifySnapshotArtifactAsync(
        string artifactPath,
        string expectedKeyFingerprintSha256,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedKeyFingerprintSha256);
        ct.ThrowIfCancellationRequested();

        var fullPath = Path.GetFullPath(artifactPath);
        if (!File.Exists(fullPath))
        {
            return false;
        }

        var info = new FileInfo(fullPath);
        if (info.Length == 0 || info.LinkTarget is not null)
        {
            return false;
        }

        if (fullPath.EndsWith(".aquavelle-pqc.json", StringComparison.OrdinalIgnoreCase))
        {
            return await VerifyPqcEnvelopeStructureAsync(fullPath, ct).ConfigureAwait(false);
        }

        if (!fullPath.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
        {
            return info.Length > 0;
        }

        if (info.Length < PlainSqliteHeader.Length)
        {
            return false;
        }

        var key = await GetOrCreateSnapshotKeyAsync(allowCreate: false, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }

        var actualFingerprint = ComputeKeyFingerprintSha256(key);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(actualFingerprint),
                Encoding.UTF8.GetBytes(expectedKeyFingerprintSha256.Trim())))
        {
            return false;
        }

        var header = new byte[PlainSqliteHeader.Length];
        await using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var read = await fs.ReadAsync(header, ct).ConfigureAwait(false);
            if (read < PlainSqliteHeader.Length || header.AsSpan().SequenceEqual(PlainSqliteHeader))
            {
                return false;
            }
        }

        _ = NativeProviderInitialized.Value;
        var quotedKey = await QuoteSqlLiteralAsync(key, ct).ConfigureAwait(false);
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        try
        {
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await ExecuteNonQueryAsync(conn, "PRAGMA key = " + quotedKey + ";", ct).ConfigureAwait(false);
            var check = await ExecuteScalarStringAsync(conn, "PRAGMA integrity_check;", ct).ConfigureAwait(false);
            return string.Equals(check, "ok", StringComparison.OrdinalIgnoreCase);
        }
        catch (SqliteException)
        {
            return false;
        }
        finally
        {
            SqliteConnection.ClearPool(conn);
            await conn.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async Task RestoreVerifiedSnapshotAsync(
        string sourceDirectory,
        string liveVaultDirectory,
        IReadOnlyList<string> artifactRelativePaths,
        string expectedKeyFingerprintSha256,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(liveVaultDirectory);
        ArgumentNullException.ThrowIfNull(artifactRelativePaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedKeyFingerprintSha256);
        ct.ThrowIfCancellationRequested();

        _ = NativeProviderInitialized.Value;
        var canonicalSourceDir = Path.GetFullPath(sourceDirectory);
        var relativeDb = artifactRelativePaths.FirstOrDefault(static p => p.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
            ?? SnapshotFileName;
        var sourceDbPath = Path.GetFullPath(Path.Combine(canonicalSourceDir, relativeDb));
        var sourcePrefix = canonicalSourceDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!sourceDbPath.StartsWith(sourcePrefix, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Backup artifact path escapes the verified source directory.");
        }

        if (!await VerifySnapshotArtifactAsync(sourceDbPath, expectedKeyFingerprintSha256, ct).ConfigureAwait(false))
        {
            throw new InvalidDataException("Backup SQLCipher snapshot failed verification or key fingerprint validation.");
        }

        var snapshotKey = await GetOrCreateSnapshotKeyAsync(allowCreate: false, ct).ConfigureAwait(false);
        var quotedSnapshotKey = await QuoteSqlLiteralAsync(snapshotKey, ct).ConfigureAwait(false);

        Directory.CreateDirectory(liveVaultDirectory);
        var liveDbPath = ResolveLiveDatabasePath(liveVaultDirectory);
        var liveDir = Path.GetDirectoryName(liveDbPath)!;
        var tempRestorePath = Path.Combine(liveDir, $".{Path.GetFileName(liveDbPath)}.restore-{Guid.NewGuid():N}.tmp");

        try
        {
            if (_factory.UsesEncryption)
            {
                var dbKey = await GetLiveDatabaseKeyAsync(databaseExists: File.Exists(liveDbPath) && new FileInfo(liveDbPath).Length > 0, ct).ConfigureAwait(false);
                var quotedDbKey = await QuoteSqlLiteralAsync(dbKey, ct).ConfigureAwait(false);
                var srcConn = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = sourceDbPath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString());
                var dstConn = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = tempRestorePath,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    Pooling = false,
                }.ToString());
                try
                {
                    await srcConn.OpenAsync(ct).ConfigureAwait(false);
                    await ExecuteNonQueryAsync(srcConn, "PRAGMA key = " + quotedSnapshotKey + ";", ct).ConfigureAwait(false);

                    await dstConn.OpenAsync(ct).ConfigureAwait(false);
                    await ExecuteNonQueryAsync(dstConn, "PRAGMA key = " + quotedDbKey + ";", ct).ConfigureAwait(false);
                    srcConn.BackupDatabase(dstConn);
                    await NormalizeDeleteJournalAndVerifyAsync(dstConn, ct).ConfigureAwait(false);
                }
                finally
                {
                    SqliteConnection.ClearPool(dstConn);
                    SqliteConnection.ClearPool(srcConn);
                    await dstConn.DisposeAsync().ConfigureAwait(false);
                    await srcConn.DisposeAsync().ConfigureAwait(false);
                }
            }
            else
            {
                var tempEncWork = Path.Combine(liveDir, $".{Path.GetFileName(liveDbPath)}.encwork-{Guid.NewGuid():N}.tmp");
                try
                {
                    File.Copy(sourceDbPath, tempEncWork, overwrite: true);
                    var quotedTempPath = await QuoteSqlLiteralAsync(tempRestorePath, ct).ConfigureAwait(false);
                    var encWorkConn = new SqliteConnection(new SqliteConnectionStringBuilder
                    {
                        DataSource = tempEncWork,
                        Mode = SqliteOpenMode.ReadWriteCreate,
                        Pooling = false,
                    }.ToString());
                    try
                    {
                        await encWorkConn.OpenAsync(ct).ConfigureAwait(false);
                        await ExecuteNonQueryAsync(encWorkConn, "PRAGMA key = " + quotedSnapshotKey + ";", ct).ConfigureAwait(false);
                        var schemaVersion = await ReadUserVersionOrDefaultAsync(encWorkConn, SchemaVersion, ct).ConfigureAwait(false);
                        await ExecuteNonQueryAsync(
                            encWorkConn,
                            $"ATTACH DATABASE {quotedTempPath} AS aquavelle_plain KEY '';",
                            ct).ConfigureAwait(false);
                        try
                        {
                            await ExecuteScalarStringAsync(encWorkConn, "SELECT sqlcipher_export('aquavelle_plain');", ct).ConfigureAwait(false);
                            await ExecuteNonQueryAsync(
                                encWorkConn,
                                $"PRAGMA aquavelle_plain.user_version = {schemaVersion.ToString(CultureInfo.InvariantCulture)};",
                                ct).ConfigureAwait(false);
                        }
                        finally
                        {
                            await ExecuteNonQueryAsync(encWorkConn, "DETACH DATABASE aquavelle_plain;", ct).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        SqliteConnection.ClearPool(encWorkConn);
                        await encWorkConn.DisposeAsync().ConfigureAwait(false);
                    }
                }
                finally
                {
                    DeleteDatabaseAndSidecars(tempEncWork);
                }

                await NormalizePlainRestoreJournalAsync(tempRestorePath, ct).ConfigureAwait(false);
            }

            DeleteSidecars(tempRestorePath);
            SqliteConnection.ClearAllPools();
            DeleteSidecars(liveDbPath);
            File.Move(tempRestorePath, liveDbPath, overwrite: true);
        }
        finally
        {
            DeleteDatabaseAndSidecars(tempRestorePath);
        }
    }

    private string ResolveLiveDatabasePath(string liveVaultDirectory)
    {
        var liveDirFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(liveVaultDirectory));
        var factoryDir = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(Path.GetFullPath(_factory.DatabasePath)) ?? liveDirFull);
        var leaf = Path.GetFileName(_factory.DatabasePath);
        if (string.Equals(liveDirFull, factoryDir, StringComparison.Ordinal))
        {
            return Path.GetFullPath(_factory.DatabasePath);
        }

        return Path.Combine(liveDirFull, leaf);
    }

    private async Task<string> GetLiveDatabaseKeyAsync(bool databaseExists, CancellationToken ct)
    {
        if (_dbKeyProvider is null)
        {
            throw new LocalStorageException("Encrypted local storage requires a persistent device key provider.");
        }

        return await _dbKeyProvider.GetOrCreateAsync(databaseExists, ct).ConfigureAwait(false);
    }

    private async Task<string> GetOrCreateSnapshotKeyAsync(bool allowCreate, CancellationToken ct)
    {
        if (_factory.UsesEncryption)
        {
            return await GetLiveDatabaseKeyAsync(
                databaseExists: !allowCreate || (File.Exists(_factory.DatabasePath) && new FileInfo(_factory.DatabasePath).Length > 0),
                ct).ConfigureAwait(false);
        }

        await _keyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cachedKey is not null)
            {
                return _cachedKey;
            }

            if (_secureStorage is not null)
            {
                var existing = await _secureStorage.GetAsync(BackupKeyStorageName).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(existing))
                {
                    return _cachedKey = existing;
                }

                if (!allowCreate)
                {
                    return string.Empty;
                }

                var created = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                await _secureStorage.SetAsync(BackupKeyStorageName, created).ConfigureAwait(false);
                var persisted = await _secureStorage.GetAsync(BackupKeyStorageName).ConfigureAwait(false);
                if (!string.Equals(created, persisted, StringComparison.Ordinal))
                {
                    throw new LocalStorageException("The device could not persist the encrypted backup snapshot key.");
                }

                return _cachedKey = created;
            }

            var dataDir = Path.GetDirectoryName(Path.GetFullPath(_factory.DatabasePath))!;
            var keyPath = Path.Combine(dataDir, FallbackKeyFileName);
            if (File.Exists(keyPath))
            {
                var keyInfo = new FileInfo(keyPath);
                if (keyInfo.LinkTarget is not null)
                {
                    throw new LocalStorageException("Refusing symlinked backup custody key file.");
                }

                var existingFileKey = (await File.ReadAllTextAsync(keyPath, ct).ConfigureAwait(false)).Trim();
                if (!string.IsNullOrWhiteSpace(existingFileKey))
                {
                    return _cachedKey = existingFileKey;
                }
            }

            if (!allowCreate)
            {
                return string.Empty;
            }

            Directory.CreateDirectory(dataDir);
            var generated = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            var tmpPath = Path.Combine(dataDir, $".{FallbackKeyFileName}.{Guid.NewGuid():N}.tmp");
            try
            {
                var opts = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    Options = FileOptions.WriteThrough,
                };
                if (!OperatingSystem.IsWindows())
                {
                    opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }

                await using (var fs = new FileStream(tmpPath, opts))
                await using (var writer = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    await writer.WriteAsync(generated.AsMemory(), ct).ConfigureAwait(false);
                    await writer.FlushAsync(ct).ConfigureAwait(false);
                    fs.Flush(flushToDisk: true);
                }

                File.Move(tmpPath, keyPath, overwrite: true);
                return _cachedKey = generated;
            }
            finally
            {
                if (File.Exists(tmpPath))
                {
                    File.Delete(tmpPath);
                }
            }
        }
        finally
        {
            _keyGate.Release();
        }
    }

    private static string ComputeKeyFingerprintSha256(string key)
    {
        var material = Encoding.UTF8.GetBytes("aquavelle-sqlcipher-fp-v1:" + key);
        try
        {
            return Convert.ToHexStringLower(SHA256.HashData(material));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(material);
        }
    }

    private static async Task NormalizeExistingEncryptedSnapshotAsync(string path, string quotedKey, CancellationToken ct)
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString());
        try
        {
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await ExecuteNonQueryAsync(conn, "PRAGMA key = " + quotedKey + ";", ct).ConfigureAwait(false);
            await NormalizeDeleteJournalAndVerifyAsync(conn, ct).ConfigureAwait(false);
        }
        finally
        {
            SqliteConnection.ClearPool(conn);
            await conn.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task NormalizePlainRestoreJournalAsync(string path, CancellationToken ct)
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString());
        try
        {
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await NormalizeDeleteJournalAndVerifyAsync(conn, ct).ConfigureAwait(false);
        }
        finally
        {
            SqliteConnection.ClearPool(conn);
            await conn.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task NormalizeDeleteJournalAndVerifyAsync(SqliteConnection conn, CancellationToken ct)
    {
        await ExecuteScalarStringAsync(conn, "PRAGMA wal_checkpoint(TRUNCATE);", ct).ConfigureAwait(false);
        var mode = await ExecuteScalarStringAsync(conn, "PRAGMA journal_mode = DELETE;", ct).ConfigureAwait(false);
        if (!string.Equals(mode, "delete", StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException($"Expected journal_mode=DELETE on backup snapshot, got '{mode}'.");
        }

        var integrity = await ExecuteScalarStringAsync(conn, "PRAGMA integrity_check;", ct).ConfigureAwait(false);
        if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException($"Snapshot integrity check failed: {integrity ?? "null"}.");
        }
    }

    private static async Task<int> ReadUserVersionOrDefaultAsync(SqliteConnection conn, int fallback, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        var raw = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return raw switch
        {
            long v and > 0 and <= int.MaxValue => (int)v,
            int v and > 0 => v,
            _ => fallback,
        };
    }

    private static async Task<string> QuoteSqlLiteralAsync(string value, CancellationToken ct)
    {
        await using var mem = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = ":memory:",
            Mode = SqliteOpenMode.Memory,
            Pooling = false,
        }.ToString());
        await mem.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = mem.CreateCommand();
        cmd.CommandText = "SELECT quote($v);";
        cmd.Parameters.AddWithValue("$v", value);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string
            ?? throw new InvalidOperationException("Unable to SQL-quote value safely.");
    }

    private static async Task ExecuteNonQueryAsync(SqliteConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<string?> ExecuteScalarStringAsync(SqliteConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var res = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return res?.ToString();
    }

    private static async Task<bool> VerifyPqcEnvelopeStructureAsync(string path, CancellationToken ct)
    {
        try
        {
            await using var fs = File.OpenRead(path);
            using var doc = await JsonDocument.ParseAsync(fs, cancellationToken: ct).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            string? schema = null;
            string? magic = null;
            string? sig = null;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (string.Equals(prop.Name, "schema", StringComparison.OrdinalIgnoreCase)) schema = prop.Value.GetString();
                else if (string.Equals(prop.Name, "envelopeMagic", StringComparison.OrdinalIgnoreCase)) magic = prop.Value.GetString();
                else if (string.Equals(prop.Name, "signatureBase64", StringComparison.OrdinalIgnoreCase)) sig = prop.Value.GetString();
            }

            return string.Equals(schema, PqcWorkspaceBackupCodec.BackupSchema, StringComparison.Ordinal)
                && string.Equals(magic, PqcWorkspaceBackupCodec.HybridEnvelopeMagic, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(sig);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return false;
        }
    }

    private static void EnsureNotSymlinkDirectory(string path)
    {
        var current = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            if (!IsMacSystemRootSymlink(current) && Directory.Exists(current) && new DirectoryInfo(current).LinkTarget is not null)
            {
                throw new IOException("Refusing symlinked backup staging directory.");
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
            {
                break;
            }

            current = parent;
        }
    }

    private static bool IsMacSystemRootSymlink(string fullPath) =>
        OperatingSystem.IsMacOS()
        && (string.Equals(fullPath, "/var", StringComparison.Ordinal)
            || string.Equals(fullPath, "/tmp", StringComparison.Ordinal)
            || string.Equals(fullPath, "/etc", StringComparison.Ordinal));

    private static void DeleteSidecars(string dbPath)
    {
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
        {
            var sidecar = dbPath + suffix;
            if (File.Exists(sidecar))
            {
                File.Delete(sidecar);
            }
        }
    }

    private static void DeleteDatabaseAndSidecars(string dbPath)
    {
        DeleteSidecars(dbPath);
        if (File.Exists(dbPath))
        {
            File.Delete(dbPath);
        }
    }

    private static void EnsureNoSidecarsPresent(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory))
        {
            if (file.EndsWith("-wal", StringComparison.OrdinalIgnoreCase)
                || file.EndsWith("-shm", StringComparison.OrdinalIgnoreCase)
                || file.EndsWith("-journal", StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"Unexpected SQLite sidecar '{Path.GetFileName(file)}' remained after journal_mode=DELETE normalization.");
            }
        }
    }
}

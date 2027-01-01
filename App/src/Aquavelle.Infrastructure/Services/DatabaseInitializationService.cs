// SPDX-License-Identifier: MPL-2.0
using System.Data.Common;
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces;
using Aquavelle.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Innvt.Framework.Abstractions.Lifecycle;
#if !INNVT_FRAMEWORK_OPENSOURCE
using Innvt.Framework.Core.Recovery;
#else
using Innvt.Framework.Contracts.Storage;
#endif

namespace Aquavelle.Infrastructure.Services;

public sealed class DatabaseInitializationService : IDatabaseInitializationService
{
    private const int CurrentSchemaVersion = 3;
    private readonly LocalDatabaseFactory factory;
    private readonly Func<DbConnection, int, CancellationToken, ValueTask>? _postStepHook;

    public DatabaseInitializationService(LocalDatabaseFactory factory)
        : this(factory, null)
    {
    }

    internal DatabaseInitializationService(
        LocalDatabaseFactory factory,
        Func<DbConnection, int, CancellationToken, ValueTask>? postStepHook)
    {
        this.factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _postStepHook = postStepHook;
    }

    internal string? LastPreMigrationSnapshotPath { get; private set; }
    internal string? LastPreMigrationSnapshotSha384 { get; private set; }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        LastPreMigrationSnapshotPath = null;
        LastPreMigrationSnapshotSha384 = null;

        await using var db = await factory.CreateAsync(ct).ConfigureAwait(false);
        await db.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        var connection = db.Database.GetDbConnection();

        if (factory.UsesEncryption)
        {
            using var command = connection.CreateCommand();
            command.CommandText = CipherVersionSql;
            var cipherVersion = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (cipherVersion is not string { Length: > 0 })
                throw new LocalStorageException("This app cannot enable encrypted storage because its SQLCipher provider is unavailable. Your existing data has been kept.");
        }

        // A version marker alone does not establish a recognized App layout. Classify
        // this same open store before any migration SQL, including versioned stores.
        var observation = await LocalDatabaseSchemaObserver.ObserveAsync(connection, ct).ConfigureAwait(false);
        var version = observation.UserVersion;

        if (observation.Disposition == LocalDatabaseSchemaDisposition.ObservedEmpty)
        {
            await ApplyPendingSchemaStepsAsync(connection, version, runHook: false, ct).ConfigureAwait(false);
            await ExecuteProjectionChecksAsync(connection, ct).ConfigureAwait(false);
            return;
        }

        if (observation.Disposition == LocalDatabaseSchemaDisposition.UpgradeRequired)
        {
            await RunProtectedUpgradeAsync(connection, version, ct).ConfigureAwait(false);
            return;
        }

        // Even a versioned database must have the expected table before startup is declared ready.
        await ExecuteProjectionChecksAsync(connection, ct).ConfigureAwait(false);
    }

    private async Task RunProtectedUpgradeAsync(DbConnection connection, int baselineVersion, CancellationToken ct)
    {
        var appVersion = typeof(DatabaseInitializationService).Assembly.GetName().Version?.ToString(3) ?? "0.4.4";
#if !INNVT_FRAMEWORK_OPENSOURCE
        var options = new InnvtDatabaseMigrationOptions
        {
            ApplicationId = "com.innvt.aquavelle",
            CurrentAppVersion = appVersion,
            DatabaseFilePath = factory.DatabasePath,
            MaxRetainedSnapshots = InnvtDatabaseMigrationOptions.DefaultMaxRetainedSnapshots,
            RequireIntegrityCheckBeforeAndAfter = true,
            DeleteTemporarySnapshotAfterVerifiedSuccess = true,
            LegacyBaselineVersionProbeAsync = (_, _) => ValueTask.FromResult(baselineVersion),
            PrepareDatabaseFileReplacementAsync = _ =>
            {
                SqliteConnection.ClearAllPools();
                return ValueTask.CompletedTask;
            },
        };

        var report = await InnvtDatabaseMigrationSnapshotGuard.ExecuteProtectedUpgradeAsync(
            connection,
            options,
            CurrentSchemaVersion,
            (conn, innerCt) => ApplyProtectedUpgradeStepsAsync(conn, baselineVersion, innerCt),
            ct).ConfigureAwait(false);

        LastPreMigrationSnapshotPath = report.PreMigrationSnapshotPath;
        LastPreMigrationSnapshotSha384 = report.PreMigrationSnapshotSha384;

        switch (report.Outcome)
        {
            case InnvtMigrationOutcome.Migrated:
            case InnvtMigrationOutcome.UpToDate:
                return;
            case InnvtMigrationOutcome.RestoredPreMigrationSnapshotAfterFailure:
                throw new LocalStorageException(
                    $"Database update paused and automatically restored your pre-update snapshot with zero data loss. {report.DiagnosticMessage}");
            case InnvtMigrationOutcome.IntegrityCheckFailedBeforeMigration:
                throw new LocalStorageException(
                    $"Pre-migration database integrity check failed; no changes were made. {report.DiagnosticMessage}");
            case InnvtMigrationOutcome.DowngradeDetected:
                throw new LocalStorageException(
                    $"Your local data was saved by a newer version of Aquavelle. {report.DiagnosticMessage}");
            default:
                throw new LocalStorageException(
                    $"Database update could not finish cleanly. {report.DiagnosticMessage}");
        }
#else
        var options = new InnvtContractDatabaseMigrationOptions
        {
            ApplicationId = "com.innvt.aquavelle",
            CurrentAppVersion = appVersion,
            DatabaseFilePath = factory.DatabasePath,
            MaxRetainedSnapshots = InnvtContractDatabaseMigrationOptions.DefaultMaxRetainedSnapshots,
            RequireIntegrityCheckBeforeAndAfter = true,
            DeleteTemporarySnapshotAfterVerifiedSuccess = true,
            LegacyBaselineVersionProbeAsync = (_, _) => ValueTask.FromResult(baselineVersion),
            PrepareDatabaseFileReplacementAsync = _ =>
            {
                SqliteConnection.ClearAllPools();
                return ValueTask.CompletedTask;
            },
        };

        var report = await InnvtContractDatabaseMigrationSnapshotGuard.ExecuteProtectedUpgradeAsync(
            connection,
            options,
            CurrentSchemaVersion,
            (conn, innerCt) => ApplyProtectedUpgradeStepsAsync(conn, baselineVersion, innerCt),
            ct).ConfigureAwait(false);

        LastPreMigrationSnapshotPath = report.PreMigrationSnapshotPath;
        LastPreMigrationSnapshotSha384 = report.PreMigrationSnapshotSha384;

        switch (report.Outcome)
        {
            case InnvtContractMigrationOutcome.Migrated:
            case InnvtContractMigrationOutcome.UpToDate:
                return;
            case InnvtContractMigrationOutcome.RestoredPreMigrationSnapshotAfterFailure:
                throw new LocalStorageException(
                    $"Database update paused and automatically restored your pre-update snapshot with zero data loss. {report.DiagnosticMessage}");
            case InnvtContractMigrationOutcome.IntegrityCheckFailedBeforeMigration:
                throw new LocalStorageException(
                    $"Pre-migration database integrity check failed; no changes were made. {report.DiagnosticMessage}");
            case InnvtContractMigrationOutcome.DowngradeDetected:
                throw new LocalStorageException(
                    $"Your local data was saved by a newer version of Aquavelle. {report.DiagnosticMessage}");
            default:
                throw new LocalStorageException(
                    $"Database update could not finish cleanly. {report.DiagnosticMessage}");
        }
#endif
    }

    private async ValueTask<int> ApplyProtectedUpgradeStepsAsync(DbConnection connection, int startVersion, CancellationToken ct)
    {
        await ApplyPendingSchemaStepsAsync(connection, startVersion, runHook: true, ct).ConfigureAwait(false);
        await ExecuteProjectionChecksAsync(connection, ct).ConfigureAwait(false);
        return CurrentSchemaVersion;
    }

    private async Task ApplyPendingSchemaStepsAsync(DbConnection connection, int version, bool runHook, CancellationToken ct)
    {
        if (version == 0)
        {
            // The same observation already validated empty or recognized legacy metadata.
            // The factory has opened the connection; this is not pre-open ownership admission.
            await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await ExecuteSqlAsync(connection, transaction, CreateProfilesSql, ct).ConfigureAwait(false);
            await ExecuteSqlAsync(connection, transaction, ProfileProjectionSql, ct).ConfigureAwait(false);
            await ExecuteSqlAsync(connection, transaction, ProfileVersionSql, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            version = 1;
        }

        if (version == 1)
        {
            await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await ExecuteSqlAsync(connection, transaction, CreateWorkspaceSql, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            version = 2;
        }

        if (version == 2)
        {
            await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await ExecuteSqlAsync(connection, transaction, CreateAttachmentsSql, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }

        if (runHook && _postStepHook is not null)
        {
            await _postStepHook(connection, CurrentSchemaVersion, ct).ConfigureAwait(false);
        }
    }

    private static async Task ExecuteProjectionChecksAsync(DbConnection connection, CancellationToken ct)
    {
        await ExecuteSqlAsync(connection, null, ProfileProjectionSql, ct).ConfigureAwait(false);
        await ExecuteSqlAsync(connection, null, ProjectProjectionSql, ct).ConfigureAwait(false);
        await ExecuteSqlAsync(connection, null, EntryProjectionSql, ct).ConfigureAwait(false);
        await ExecuteSqlAsync(connection, null, AttachmentProjectionSql, ct).ConfigureAwait(false);
    }

    private static async Task ExecuteSqlAsync(DbConnection connection, DbTransaction? transaction, string sql, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
    /// <summary>Runs the canonical App migration SQL in the caller's already-open, still-owned transaction.</summary>
    /// <remarks>The caller must invoke this inside its actual admitted synchronous store scope.
    /// No factory/open/native-provider/key operation or replacement transaction occurs. Commit,
    /// rollback, connection/transaction close and full native/recovery ownership stay with that caller.
    /// A current schema is validated without pretending a migration/baseline was needed.</remarks>
    public LocalDatabaseSchemaObservation InitializeOriginalOpen(DbConnection connection, DbTransaction transaction,
        IOriginalBaselineCapture? originalBaseline, CancellationToken ct = default) =>
        InitializeOriginalOpenCore(connection, transaction,
            () => (originalBaseline ?? throw new LocalStorageException("The complete original baseline is unavailable. No schema changes were made."))
                .VerifyBeforeMigratoryOpen(), null, null, ct);

    /// <summary>Selected migration inside the caller's first actual mutable SQL frame.</summary>
    /// <remarks>Uses the published original migration boundary. The caller supplies the
    /// exact receipt returned by its original mutable scope; no token or replacement transaction is invented.
    /// Shared historical recovery has already survived cold-reader return. This method does not reuse an
    /// ended IOriginalBaselineCapture, commit, roll back, close, create a Task or manufacture Current evidence.
    /// A failure after mutation leaves the real transaction/partial outcome in that original caller's custody.</remarks>
    public LocalDatabaseSchemaObservation InitializeOriginalMigrationOpen(DbConnection connection, DbTransaction transaction,
        object sameFirstActualSqlFrame, IOriginalProfileMigrationBoundary actualMigrationBoundary,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sameFirstActualSqlFrame);
        ArgumentNullException.ThrowIfNull(actualMigrationBoundary);
        return InitializeOriginalOpenCore(connection, transaction,
            () => actualMigrationBoundary.CheckOriginalMigrationBoundary(sameFirstActualSqlFrame, OriginalProfileMigrationBoundary.BeforeFirstMutation),
            () => actualMigrationBoundary.CheckOriginalMigrationBoundary(sameFirstActualSqlFrame, OriginalProfileMigrationBoundary.MigrationProgress),
            () => actualMigrationBoundary.CheckOriginalMigrationBoundary(sameFirstActualSqlFrame, OriginalProfileMigrationBoundary.PostMutationValidation), ct);
    }

    private LocalDatabaseSchemaObservation InitializeOriginalOpenCore(DbConnection connection, DbTransaction transaction,
        Action beforeFirstMutation, Action? migrationProgress, Action? postMutationValidation, CancellationToken ct)
    {
        UnversionedDatabaseSchemaValidator.RequireOriginalTransaction(connection, transaction, ct);
        if (factory.UsesEncryption)
        {
            var cipher = UnversionedDatabaseSchemaValidator.UseOriginalCommand(connection, transaction,
                CipherVersionSql, ct, false, (command, _) => command.ExecuteScalar());
            if (cipher is not string { Length: > 0 })
                throw new LocalStorageException("This app cannot enable encrypted storage because its SQLCipher provider is unavailable. Your existing data has been kept.");
        }
        var observation = LocalDatabaseSchemaObserver.Observe(connection, transaction, ct);
        var version = observation.UserVersion;
        if (version == CurrentSchemaVersion) return observation;
        var verified = false;
        void Execute(string sql, bool mutation)
        {
            UnversionedDatabaseSchemaValidator.UseOriginalCommand(connection, transaction, sql, ct, false, (command, _) =>
            {
                if (mutation && !verified)
                {
                    beforeFirstMutation();
                    // The original first mutation is checked while this SAME transaction/frame is live.
                    verified = true;
                }
                else if (verified) migrationProgress?.Invoke();
                UnversionedDatabaseSchemaValidator.RequireOriginalTransaction(connection, transaction, ct);
                return command.ExecuteNonQuery();
            });
        }
        if (version == 0)
        {
            Execute(CreateProfilesSql, true);
            Execute(ProfileProjectionSql, false);
            Execute(ProfileVersionSql, true);
            version = 1;
        }
        if (version == 1) { Execute(CreateWorkspaceSql, true); version = 2; }
        if (version == 2) Execute(CreateAttachmentsSql, true);
        Execute(ProfileProjectionSql, false); Execute(ProjectProjectionSql, false);
        Execute(EntryProjectionSql, false); Execute(AttachmentProjectionSql, false);
        if (postMutationValidation is not null)
        {
            postMutationValidation();
            UnversionedDatabaseSchemaValidator.RequireOriginalTransaction(connection, transaction, ct);
        }
        return new(CurrentSchemaVersion, LocalDatabaseSchemaDisposition.CurrentSchema);
    }

    private const string CreateProfilesSql = """
        CREATE TABLE IF NOT EXISTS "app_profiles" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_app_profiles" PRIMARY KEY,
            "DisplayName" TEXT NOT NULL,
            "PreferredCurrency" TEXT NOT NULL,
            "CreatedAtUtc" TEXT NOT NULL
        );
        """;
    private const string CreateWorkspaceSql = """
        CREATE TABLE IF NOT EXISTS "local_projects" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_local_projects" PRIMARY KEY,
            "Title" TEXT NOT NULL, "Description" TEXT NOT NULL,
            "CreatedAtUtc" TEXT NOT NULL, "UpdatedAtUtc" TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS "workspace_entries" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_workspace_entries" PRIMARY KEY,
            "ProjectId" TEXT NOT NULL, "Kind" TEXT NOT NULL,
            "Title" TEXT NOT NULL, "Body" TEXT NOT NULL, "IsCompleted" INTEGER NOT NULL,
            "CreatedAtUtc" TEXT NOT NULL, "UpdatedAtUtc" TEXT NOT NULL,
            CONSTRAINT "FK_workspace_entries_local_projects_ProjectId" FOREIGN KEY ("ProjectId")
                REFERENCES "local_projects" ("Id") ON DELETE CASCADE
        );
        CREATE INDEX IF NOT EXISTS "IX_workspace_entries_ProjectId" ON "workspace_entries" ("ProjectId");
        SELECT "Id", "Title", "Description", "CreatedAtUtc", "UpdatedAtUtc" FROM "local_projects" LIMIT 0;
        SELECT "Id", "ProjectId", "Kind", "Title", "Body", "IsCompleted", "CreatedAtUtc", "UpdatedAtUtc" FROM "workspace_entries" LIMIT 0;
        PRAGMA user_version = 2;
        """;
    private const string CreateAttachmentsSql = """
        CREATE TABLE IF NOT EXISTS "local_attachments" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_local_attachments" PRIMARY KEY,
            "EntryId" TEXT NOT NULL, "FileName" TEXT NOT NULL, "ContentType" TEXT NOT NULL,
            "Data" BLOB NOT NULL, "CreatedAtUtc" TEXT NOT NULL,
            CONSTRAINT "FK_local_attachments_workspace_entries_EntryId" FOREIGN KEY ("EntryId")
                REFERENCES "workspace_entries" ("Id") ON DELETE CASCADE
        );
        CREATE INDEX IF NOT EXISTS "IX_local_attachments_EntryId" ON "local_attachments" ("EntryId");
        SELECT "Id", "EntryId", "FileName", "ContentType", "Data", "CreatedAtUtc" FROM "local_attachments" LIMIT 0;
        PRAGMA user_version = 3;
        """;
    private const string CipherVersionSql = "PRAGMA cipher_version;";
    private const string ProfileVersionSql = "PRAGMA user_version = 1;";
    private const string ProfileProjectionSql = "SELECT \"Id\", \"DisplayName\", \"PreferredCurrency\", \"CreatedAtUtc\" FROM \"app_profiles\" LIMIT 0;";
    private const string ProjectProjectionSql = "SELECT \"Id\", \"Title\", \"Description\", \"CreatedAtUtc\", \"UpdatedAtUtc\" FROM \"local_projects\" LIMIT 0;";
    private const string EntryProjectionSql = "SELECT \"Id\", \"ProjectId\", \"Kind\", \"Title\", \"Body\", \"IsCompleted\", \"CreatedAtUtc\", \"UpdatedAtUtc\" FROM \"workspace_entries\" LIMIT 0;";
    private const string AttachmentProjectionSql = "SELECT \"Id\", \"EntryId\", \"FileName\", \"ContentType\", \"Data\", \"CreatedAtUtc\" FROM \"local_attachments\" LIMIT 0;";
}

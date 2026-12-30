// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces;
using Aquavelle.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using System.Data.Common;
using Innvt.Framework.Abstractions.Lifecycle;

namespace Aquavelle.Infrastructure.Services;

public sealed class DatabaseInitializationService(LocalDatabaseFactory factory) : IDatabaseInitializationService
{
    private const int CurrentSchemaVersion = 3;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(ct).ConfigureAwait(false);
        await db.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        using var command = db.Database.GetDbConnection().CreateCommand();

        if (factory.UsesEncryption)
        {
            command.CommandText = CipherVersionSql;
            var cipherVersion = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (cipherVersion is not string { Length: > 0 })
                throw new LocalStorageException("This app cannot enable encrypted storage because its SQLCipher provider is unavailable. Your existing data has been kept.");
        }

        // A version marker alone does not establish a recognized App layout. Classify
        // this same open store before any migration SQL, including versioned stores.
        var observation = await LocalDatabaseSchemaObserver.ObserveAsync(db.Database.GetDbConnection(), ct).ConfigureAwait(false);
        var version = observation.UserVersion;

        if (version == 0)
        {
            // The same observation already validated empty or recognized legacy metadata.
            // The factory has opened the connection; this is not pre-open ownership admission.
            await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            await db.Database.ExecuteSqlRawAsync(CreateProfilesSql, ct).ConfigureAwait(false);

            // Validate the original EnsureCreated schema before adopting it; never recreate user tables.
            await db.Database.ExecuteSqlRawAsync(ProfileProjectionSql, ct).ConfigureAwait(false);
            await db.Database.ExecuteSqlRawAsync(ProfileVersionSql, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            version = 1;
        }

        if (version == 1)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            await db.Database.ExecuteSqlRawAsync(CreateWorkspaceSql, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            version = 2;
        }

        if (version == 2)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            await db.Database.ExecuteSqlRawAsync(CreateAttachmentsSql, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }

        // Even a versioned database must have the expected table before startup is declared ready.
        await db.Database.ExecuteSqlRawAsync(ProfileProjectionSql, ct).ConfigureAwait(false);
        await db.Database.ExecuteSqlRawAsync(ProjectProjectionSql, ct).ConfigureAwait(false);
        await db.Database.ExecuteSqlRawAsync(EntryProjectionSql, ct).ConfigureAwait(false);
        await db.Database.ExecuteSqlRawAsync(AttachmentProjectionSql, ct).ConfigureAwait(false);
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

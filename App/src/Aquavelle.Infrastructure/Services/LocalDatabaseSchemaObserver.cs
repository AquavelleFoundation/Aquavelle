// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Exceptions;
using System.Data;
using System.Data.Common;
using Innvt.Framework.Abstractions.Lifecycle;

namespace Aquavelle.Infrastructure.Services;

public enum LocalDatabaseSchemaDisposition { ObservedEmpty, UpgradeRequired, CurrentSchema }

// Descriptive metadata only. This record carries no connection, admission or baseline authority.
public sealed record LocalDatabaseSchemaObservation(int UserVersion, LocalDatabaseSchemaDisposition Disposition);

/// <summary>Reads fixed App schema metadata through the caller's already-open existing connection.</summary>
/// <remarks>No factory, connection opening/closing, initialization, migration, key or explicit
/// filesystem access is added. The provider still owns its underlying I/O. The caller owns the
/// original connection and supplies any required consistency/native/recovery ownership. This
/// observer establishes no multi-query snapshot and does not prevent concurrent writers.
/// ObservedEmpty describes only the SQL schema, never whole-profile absence or NoPriorData.
/// Supported metadata cannot establish recovery state, native ownership, CHECK/deferred/full-SQL
/// equivalence or permission to initialize/migrate. Provider errors and cancellation remain failures.</remarks>
public static class LocalDatabaseSchemaObserver
{
    internal const string UserVersionQuery = "PRAGMA user_version;";
    public static async Task<LocalDatabaseSchemaObservation> ObserveAsync(DbConnection connection, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ct.ThrowIfCancellationRequested();
        if (connection.State != ConnectionState.Open)
            throw new LocalStorageException("Schema observation requires an existing open local store. No schema changes were made.");

        using var command = connection.CreateCommand();
        command.CommandText = UserVersionQuery;
        var value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        var version = ReadSupportedVersion(value);

        var layout = await UnversionedDatabaseSchemaValidator.ObserveLayoutAsync(connection, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return Classify(version, layout);
    }

    /// <summary>Same fixed metadata checks inside the caller's live original synchronous transaction scope.</summary>
    /// <remarks>Does not open, create, migrate, key, commit, roll back or close the supplied store.
    /// No async query/task replaces this synchronous continuation. Active transaction/connection
    /// observations are not namespace, all-writer, key, snapshot or native authority.</remarks>
    public static LocalDatabaseSchemaObservation Observe(DbConnection connection, DbTransaction transaction,
        CancellationToken ct = default)
    {
        UnversionedDatabaseSchemaValidator.RequireOriginalTransaction(connection, transaction, ct);
        var version = UnversionedDatabaseSchemaValidator.UseOriginalCommand(connection, transaction, UserVersionQuery,
            ct, false, (command, _) => ReadSupportedVersion(command.ExecuteScalar()));
        var layout = UnversionedDatabaseSchemaValidator.ObserveLayout(connection, transaction, ct);
        ct.ThrowIfCancellationRequested();
        return Classify(version, layout);
    }
    /// <summary>Classifies this same existing synchronous store for the common existing-profile route.</summary>
    /// <remarks>The caller retains the actual open connection/transaction and qualified original
    /// namespace, provider, all-writer, consistency and recovery owners. This metadata mapping
    /// neither opens/migrates a store nor admits first-use initialization. SQL-empty is refused
    /// here even though it can be described by the ordinary schema observer.</remarks>
    public static StartupDisposition ObserveOriginalExistingProfile(DbConnection connection,
        DbTransaction transaction, CancellationToken ct = default)
    {
        var observed = Observe(connection, transaction, ct);
        return observed.Disposition switch
        {
            LocalDatabaseSchemaDisposition.CurrentSchema => StartupDisposition.CurrentSchemaNoMigration,
            LocalDatabaseSchemaDisposition.UpgradeRequired => StartupDisposition.UpgradeRequiresVerifiedBaseline,
            _ => throw new LocalStorageException(
                "The existing-profile route requires a recognized existing Aquavelle workspace. No local data was initialized or changed.")
        };
    }

    private static long ReadSupportedVersion(object? value)
    {
        long version = value switch
        {
            long integer => integer,
            int integer => integer,
            _ => throw UnsupportedLayout()
        };
        if (version < 0 || version > 3)
            throw new LocalStorageException("Your local data was saved by a newer version of Aquavelle. Update the app to open it. Your data has been kept.");
        return version;
    }
    private static LocalDatabaseSchemaObservation Classify(long version, UnversionedDatabaseSchemaValidator.RecognizedLayout layout)
    {
        if (version == 0)
            return new(0, layout.HasProfiles ? LocalDatabaseSchemaDisposition.UpgradeRequired : LocalDatabaseSchemaDisposition.ObservedEmpty);

        // Known later tables may already exist at an older marker. They must pass all
        // original metadata checks, but only each version's minimum indexes are required.
        if (!layout.HasProfiles
            || version >= 2 && (!layout.HasWorkspace || !layout.HasWorkspaceIndex)
            || version == 3 && (!layout.HasAttachments || !layout.HasAttachmentIndex))
            throw UnsupportedLayout();

        return new((int)version, version == 3 ? LocalDatabaseSchemaDisposition.CurrentSchema : LocalDatabaseSchemaDisposition.UpgradeRequired);
    }

    private static LocalStorageException UnsupportedLayout() => new(
        "The stored schema does not match a supported Aquavelle workspace. No schema changes were made. Your existing data has been kept.");
}

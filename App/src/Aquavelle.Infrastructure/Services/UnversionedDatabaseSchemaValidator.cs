// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Exceptions;
using System.Data;
using System.Data.Common;
using System.Runtime.ExceptionServices;

namespace Aquavelle.Infrastructure.Services;

internal static class UnversionedDatabaseSchemaValidator
{
    private sealed record LegacyColumn(string Name, string Type, bool PrimaryKey = false);
    private sealed record LegacyForeignKey(string ParentTable, string SourceColumn, string TargetColumn);
    private sealed record TableRule(string Name, string ColumnsQuery, string IndexQuery, string ForeignKeyQuery,
        LegacyColumn[] Columns, string? PermittedIndex = null, string? PermittedColumn = null, LegacyForeignKey? ForeignKey = null);
    private const string SchemaQuery = "SELECT \"type\", \"name\", \"tbl_name\" FROM \"sqlite_schema\" WHERE \"name\" NOT GLOB 'sqlite_*';";
    private const string IndexInfoQuery = "SELECT \"seqno\", \"cid\", \"name\" FROM pragma_index_info(@index);";
    // One canonical App metadata specification for both original async and supplied-transaction sync reads.
    private static readonly TableRule[] Rules =
    [
        new("app_profiles", "PRAGMA table_xinfo(\"app_profiles\");", "PRAGMA index_list(\"app_profiles\");", "PRAGMA foreign_key_list(\"app_profiles\");",
            [new("Id", "TEXT", true), new("DisplayName", "TEXT"), new("PreferredCurrency", "TEXT"), new("CreatedAtUtc", "TEXT")]),
        new("local_projects", "PRAGMA table_xinfo(\"local_projects\");", "PRAGMA index_list(\"local_projects\");", "PRAGMA foreign_key_list(\"local_projects\");",
            [new("Id", "TEXT", true), new("Title", "TEXT"), new("Description", "TEXT"), new("CreatedAtUtc", "TEXT"), new("UpdatedAtUtc", "TEXT")]),
        new("workspace_entries", "PRAGMA table_xinfo(\"workspace_entries\");", "PRAGMA index_list(\"workspace_entries\");", "PRAGMA foreign_key_list(\"workspace_entries\");",
            [new("Id", "TEXT", true), new("ProjectId", "TEXT"), new("Kind", "TEXT"), new("Title", "TEXT"), new("Body", "TEXT"), new("IsCompleted", "INTEGER"), new("CreatedAtUtc", "TEXT"), new("UpdatedAtUtc", "TEXT")],
            "IX_workspace_entries_ProjectId", "ProjectId", new("local_projects", "ProjectId", "Id")),
        new("local_attachments", "PRAGMA table_xinfo(\"local_attachments\");", "PRAGMA index_list(\"local_attachments\");", "PRAGMA foreign_key_list(\"local_attachments\");",
            [new("Id", "TEXT", true), new("EntryId", "TEXT"), new("FileName", "TEXT"), new("ContentType", "TEXT"), new("Data", "BLOB"), new("CreatedAtUtc", "TEXT")],
            "IX_local_attachments_EntryId", "EntryId", new("workspace_entries", "EntryId", "Id"))
    ];
    internal static async Task ValidateAsync(DbConnection connection, CancellationToken ct)
    {
        _ = await ObserveLayoutAsync(connection, ct).ConfigureAwait(false);
    }

    internal readonly record struct RecognizedLayout(bool HasProfiles, bool HasWorkspace,
        bool HasAttachments, bool HasWorkspaceIndex, bool HasAttachmentIndex);

    internal static async Task<RecognizedLayout> ObserveLayoutAsync(DbConnection connection, CancellationToken ct)
    {
        var schema = new SchemaRows();
        await ReadRowsAsync(connection, SchemaQuery, schema.Accept, ct).ConfigureAwait(false);
        if (schema.IsEmpty) return default;
        schema.Verify();
        foreach (var rule in Rules)
        {
            if (!schema.Tables.Contains(rule.Name)) continue;
            var columns = new ColumnRows(rule.Columns);
            await ReadColumnsAsync(connection, rule, columns, ct).ConfigureAwait(false);
        }
        foreach (var rule in Rules)
        {
            if (!schema.Tables.Contains(rule.Name)) continue;
            var indexes = new IndexRows(rule);
            await ReadIndexesAsync(connection, rule, indexes, ct).ConfigureAwait(false);
        }
        foreach (var rule in Rules)
        {
            if (!schema.Tables.Contains(rule.Name)) continue;
            var keys = new ForeignKeyRows(rule.ForeignKey);
            await ReadForeignKeysAsync(connection, rule, keys, ct).ConfigureAwait(false);
        }
        return schema.Layout;
    }

    internal static RecognizedLayout ObserveLayout(DbConnection connection, DbTransaction transaction, CancellationToken ct)
    {
        RequireOriginalTransaction(connection, transaction, ct);
        var schema = new SchemaRows();
        ReadOriginalRows(connection, transaction, SchemaQuery, schema.Accept, ct);
        if (schema.IsEmpty) return default;
        schema.Verify();
        foreach (var rule in Rules)
        {
            if (!schema.Tables.Contains(rule.Name)) continue;
            var columns = new ColumnRows(rule.Columns);
            ReadOriginalRows(connection, transaction, rule.ColumnsQuery, columns.Accept, ct, verify: columns.Verify);
        }
        foreach (var rule in Rules)
        {
            if (!schema.Tables.Contains(rule.Name)) continue;
            var indexes = new IndexRows(rule);
            ReadOriginalRows(connection, transaction, rule.IndexQuery, indexes.Accept, ct);
            indexes.Verify();
            foreach (var (index, column) in indexes.Columns)
            {
                var info = new IndexInfoRows(column);
                ReadOriginalRows(connection, transaction, IndexInfoQuery, info.Accept, ct, index, info.Verify);
            }
        }
        foreach (var rule in Rules)
        {
            if (!schema.Tables.Contains(rule.Name)) continue;
            var keys = new ForeignKeyRows(rule.ForeignKey);
            ReadOriginalRows(connection, transaction, rule.ForeignKeyQuery, keys.Accept, ct, verify: keys.Verify);
        }
        return schema.Layout;
    }

    private sealed class SchemaRows
    {
        internal readonly HashSet<string> Tables = new(StringComparer.Ordinal);
        private readonly HashSet<string> _indexes = new(StringComparer.Ordinal);
        internal bool IsEmpty => Tables.Count == 0 && _indexes.Count == 0;
        internal void Accept(DbDataReader reader)
        {
            var kind = reader.GetString(0); var name = reader.GetString(1); var owner = reader.GetString(2);
            if (kind == "table" && name == owner && name is "app_profiles" or "local_projects" or "workspace_entries" or "local_attachments") Tables.Add(name);
            else if (kind == "index" && (name == "IX_workspace_entries_ProjectId" && owner == "workspace_entries"
                || name == "IX_local_attachments_EntryId" && owner == "local_attachments")) _indexes.Add(name);
            else throw UnrecognizedLegacySchema();
        }
        internal void Verify()
        {
            if (!Tables.Contains("app_profiles") || Tables.Contains("local_projects") != Tables.Contains("workspace_entries")
                || Tables.Contains("local_attachments") && !Tables.Contains("workspace_entries")
                || _indexes.Contains("IX_workspace_entries_ProjectId") && !Tables.Contains("workspace_entries")
                || _indexes.Contains("IX_local_attachments_EntryId") && !Tables.Contains("local_attachments")) throw UnrecognizedLegacySchema();
        }
        internal RecognizedLayout Layout => new(Tables.Contains("app_profiles"), Tables.Contains("local_projects"),
            Tables.Contains("local_attachments"), _indexes.Contains("IX_workspace_entries_ProjectId"), _indexes.Contains("IX_local_attachments_EntryId"));
    }
    private sealed class ColumnRows(LegacyColumn[] expected)
    {
        private readonly Dictionary<string, LegacyColumn> _remaining = expected.ToDictionary(column => column.Name, StringComparer.Ordinal);
        internal void Accept(DbDataReader reader)
        {
            if (!_remaining.Remove(reader.GetString(1), out var column)
                || !string.Equals(reader.GetString(2), column.Type, StringComparison.OrdinalIgnoreCase)
                || reader.GetInt64(3) != 1 || !reader.IsDBNull(4) || reader.GetInt64(5) != (column.PrimaryKey ? 1 : 0)
                || reader.GetInt64(6) != 0) throw UnrecognizedLegacySchema();
        }
        internal void Verify() { if (_remaining.Count != 0) throw UnrecognizedLegacySchema(); }
    }
    private sealed class IndexRows(TableRule rule)
    {
        private readonly HashSet<string> _found = new(StringComparer.Ordinal);
        private int _primaryKeys;
        internal readonly List<(string Index, string Column)> Columns = [];
        internal void Accept(DbDataReader reader)
        {
            var name = reader.GetString(1); var unique = reader.GetInt64(2); var origin = reader.GetString(3);
            if (!_found.Add(name) || reader.GetInt64(4) != 0) throw UnrecognizedLegacySchema();
            if (origin == "pk" && unique == 1 && name.StartsWith("sqlite_autoindex_" + rule.Name + "_", StringComparison.Ordinal))
            { if (++_primaryKeys != 1) throw UnrecognizedLegacySchema(); Columns.Add((name, "Id")); }
            else if (origin == "c" && unique == 0 && name == rule.PermittedIndex && rule.PermittedColumn is not null)
                Columns.Add((name, rule.PermittedColumn));
            else throw UnrecognizedLegacySchema();
        }
        internal void Verify() { if (_primaryKeys != 1) throw UnrecognizedLegacySchema(); }
    }
    private sealed class IndexInfoRows(string column)
    {
        private int _rows;
        internal void Accept(DbDataReader reader)
        {
            if (++_rows != 1 || reader.GetInt64(0) != 0 || reader.IsDBNull(2) || reader.GetString(2) != column) throw UnrecognizedLegacySchema();
        }
        internal void Verify() { if (_rows != 1) throw UnrecognizedLegacySchema(); }
    }
    private sealed class ForeignKeyRows(LegacyForeignKey? expected)
    {
        private int _rows;
        internal void Accept(DbDataReader reader)
        {
            if (expected is null || ++_rows != 1 || reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2)
                || reader.IsDBNull(3) || reader.IsDBNull(4) || reader.IsDBNull(5) || reader.IsDBNull(6) || reader.IsDBNull(7)
                || reader.GetInt64(0) != 0 || reader.GetInt64(1) != 0 || reader.GetString(2) != expected.ParentTable
                || reader.GetString(3) != expected.SourceColumn || reader.GetString(4) != expected.TargetColumn
                || reader.GetString(5) != "NO ACTION" || reader.GetString(6) != "CASCADE" || reader.GetString(7) != "NONE") throw UnrecognizedLegacySchema();
        }
        internal void Verify() { if (expected is not null && _rows != 1) throw UnrecognizedLegacySchema(); }
        // Exposed NONE metadata still does not verify declared MATCH/deferred/CHECK or full SQL.
    }

    private static async Task ReadColumnsAsync(DbConnection connection, TableRule rule, ColumnRows columns, CancellationToken ct)
    {
        using var command = connection.CreateCommand(); command.CommandText = rule.ColumnsQuery;
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) columns.Accept(reader);
        columns.Verify();
    }
    private static async Task ReadIndexesAsync(DbConnection connection, TableRule rule, IndexRows indexes, CancellationToken ct)
    {
        using var command = connection.CreateCommand(); command.CommandText = rule.IndexQuery;
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await reader.ReadAsync(ct).ConfigureAwait(false)) indexes.Accept(reader);
        indexes.Verify();
        command.CommandText = IndexInfoQuery;
        var parameter = command.CreateParameter(); parameter.ParameterName = "@index"; command.Parameters.Add(parameter);
        foreach (var (index, column) in indexes.Columns)
        {
            parameter.Value = index; var rows = new IndexInfoRows(column);
            await using var info = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await info.ReadAsync(ct).ConfigureAwait(false)) rows.Accept(info);
            rows.Verify();
        }
    }
    private static async Task ReadForeignKeysAsync(DbConnection connection, TableRule rule, ForeignKeyRows keys, CancellationToken ct)
    {
        using var command = connection.CreateCommand(); command.CommandText = rule.ForeignKeyQuery;
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) keys.Accept(reader);
        keys.Verify();
    }
    private static async Task ReadRowsAsync(DbConnection connection, string query, Action<DbDataReader> accept,
        CancellationToken ct, string? index = null)
    {
        using var command = connection.CreateCommand(); command.CommandText = query;
        if (index is not null) SetIndexParameter(command, index);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) accept(reader);
    }
    private static void ReadOriginalRows(DbConnection connection, DbTransaction transaction, string query,
        Action<DbDataReader> accept, CancellationToken ct, string? index = null, Action? verify = null)
        => UseOriginalCommand(connection, transaction, query, ct, true, (command, reader) =>
        {
            while (ReadOriginalRow(reader!, ct)) accept(reader!);
            verify?.Invoke();
            return true;
        }, index);
    private static bool ReadOriginalRow(DbDataReader reader, CancellationToken ct)
    { ct.ThrowIfCancellationRequested(); var received = reader.Read(); ct.ThrowIfCancellationRequested(); return received; }
    private static void SetIndexParameter(DbCommand command, string index)
    { var parameter = command.CreateParameter(); parameter.ParameterName = "@index"; parameter.Value = index; command.Parameters.Add(parameter); }

    internal static void RequireOriginalTransaction(DbConnection connection, DbTransaction transaction, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection); ArgumentNullException.ThrowIfNull(transaction); ct.ThrowIfCancellationRequested();
        if (connection.State != ConnectionState.Open || !ReferenceEquals(transaction.Connection, connection))
            throw new LocalStorageException("Schema work requires the same existing open connection and active caller transaction. The caller retains any earlier transaction outcome.");
    }
    // Only original synchronous App SQL commands/readers are owned here. The caller's connection/transaction stay borrowed.
    internal static T UseOriginalCommand<T>(DbConnection connection, DbTransaction transaction, string query,
        CancellationToken ct, bool readRows, Func<DbCommand, DbDataReader?, T> body, string? index = null)
    {
        RequireOriginalTransaction(connection, transaction, ct);
        DbCommand? command = null; DbDataReader? reader = null;
        ExceptionDispatchInfo? primary = null; Exception? readerFailure = null; Exception? commandFailure = null;
        T result = default!;
        try
        {
            command = connection.CreateCommand() ?? throw new InvalidOperationException("The original schema command was not returned.");
            command.Transaction = transaction; command.CommandText = query;
            if (index is not null) SetIndexParameter(command, index);
            RequireOriginalTransaction(connection, transaction, ct);
            if (readRows) reader = command.ExecuteReader() ?? throw new InvalidOperationException("The original schema reader was not returned.");
            result = body(command, reader);
            ct.ThrowIfCancellationRequested();
        }
        catch (Exception error) { primary = ExceptionDispatchInfo.Capture(error); }
        // Each genuinely returned receiver is attempted once; a failure remains owned in the carrier.
        try { reader?.Dispose(); } catch (Exception error) { readerFailure = error; }
        try { command?.Dispose(); } catch (Exception error) { commandFailure = error; }
        if (readerFailure is not null || commandFailure is not null)
            throw new OriginalSchemaCommandCleanupException(command, reader, primary?.SourceException, readerFailure, commandFailure);
        primary?.Throw();
        return result;
    }
    internal sealed class OriginalSchemaCommandCleanupException : AggregateException
    {
        internal OriginalSchemaCommandCleanupException(DbCommand? command, DbDataReader? reader, Exception? body,
            Exception? readerFailure, Exception? commandFailure)
            : base("The original supplied-transaction App command cleanup did not complete.", Ordered(body, readerFailure, commandFailure))
        { OriginalCommand = command; OriginalReader = reader; BodyFailure = body; ReaderFailure = readerFailure; CommandFailure = commandFailure; }
        internal DbCommand? OriginalCommand { get; }
        internal DbDataReader? OriginalReader { get; }
        internal Exception? BodyFailure { get; }
        internal Exception? ReaderFailure { get; }
        internal Exception? CommandFailure { get; }
        private static IEnumerable<Exception> Ordered(Exception? body, Exception? reader, Exception? command)
        { if (body is not null) yield return body; if (reader is not null) yield return reader; if (command is not null) yield return command; }
    }
    private static LocalStorageException UnrecognizedLegacySchema() => new(
        "This unversioned database does not match a supported Aquavelle workspace. No schema changes were made. Your existing data has been kept.");
}

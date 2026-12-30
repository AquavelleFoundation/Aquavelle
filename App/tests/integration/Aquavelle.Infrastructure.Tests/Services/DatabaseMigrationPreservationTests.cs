// SPDX-License-Identifier: MPL-2.0
using System.Data;
using System.Data.Common;
using Aquavelle.Application.Exceptions;
using Aquavelle.Domain.Entities;
using Aquavelle.Domain.Enums;
using Aquavelle.Infrastructure.Data;
using Aquavelle.Infrastructure.Services;
using Innvt.Framework.Abstractions.Lifecycle;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aquavelle.Infrastructure.Tests.Services;

/// <summary>These fixtures create only isolated synthetic stores, never a user's workspace.</summary>
public sealed class DatabaseMigrationPreservationTests
{
    // Keep genuine earlier layouts here; creating today's EF model and changing its version
    // would not exercise migrations that add the project/entry and attachment tables.
    private const string ProfileSchema = """
        CREATE TABLE "app_profiles" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_app_profiles" PRIMARY KEY,
            "DisplayName" TEXT NOT NULL, "PreferredCurrency" TEXT NOT NULL,
            "CreatedAtUtc" TEXT NOT NULL
        );
        """;

    private const string WorkspaceSchema = """
        CREATE TABLE "local_projects" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_local_projects" PRIMARY KEY,
            "Title" TEXT NOT NULL, "Description" TEXT NOT NULL,
            "CreatedAtUtc" TEXT NOT NULL, "UpdatedAtUtc" TEXT NOT NULL
        );
        CREATE TABLE "workspace_entries" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_workspace_entries" PRIMARY KEY,
            "ProjectId" TEXT NOT NULL, "Kind" TEXT NOT NULL,
            "Title" TEXT NOT NULL, "Body" TEXT NOT NULL, "IsCompleted" INTEGER NOT NULL,
            "CreatedAtUtc" TEXT NOT NULL, "UpdatedAtUtc" TEXT NOT NULL,
            CONSTRAINT "FK_workspace_entries_local_projects_ProjectId" FOREIGN KEY ("ProjectId")
                REFERENCES "local_projects" ("Id") ON DELETE CASCADE
        );
        CREATE INDEX "IX_workspace_entries_ProjectId" ON "workspace_entries" ("ProjectId");
        """;

    private const string AttachmentSchema = """
        CREATE TABLE "local_attachments" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_local_attachments" PRIMARY KEY,
            "EntryId" TEXT NOT NULL, "FileName" TEXT NOT NULL, "ContentType" TEXT NOT NULL,
            "Data" BLOB NOT NULL, "CreatedAtUtc" TEXT NOT NULL,
            CONSTRAINT "FK_local_attachments_workspace_entries_EntryId" FOREIGN KEY ("EntryId")
                REFERENCES "workspace_entries" ("Id") ON DELETE CASCADE
        );
        CREATE INDEX "IX_local_attachments_EntryId" ON "local_attachments" ("EntryId");
        """;

    private const string EntryForeignKey = """
        CONSTRAINT "FK_workspace_entries_local_projects_ProjectId" FOREIGN KEY ("ProjectId")
                REFERENCES "local_projects" ("Id") ON DELETE CASCADE
        """;

    private const string AttachmentForeignKey = """
        CONSTRAINT "FK_local_attachments_workspace_entries_EntryId" FOREIGN KEY ("EntryId")
                REFERENCES "workspace_entries" ("Id") ON DELETE CASCADE
        """;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task GenuineEarlierLayoutsPreserveRecordsAcrossMigrationAndRestart(int version)
    {
        using var workspace = new SyntheticDatabase();
        var records = SampleRecords.Create();
        await using (var db = await workspace.Factory.CreateAsync())
        {
            await db.Database.ExecuteSqlRawAsync(ProfileSchema);
            if (version == 2) await db.Database.ExecuteSqlRawAsync(WorkspaceSchema);
            db.AppProfiles.Add(records.Profile);
            if (version == 2)
            {
                db.LocalProjects.Add(records.Project);
                db.WorkspaceEntries.Add(records.Entry);
            }
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlRawAsync(version switch
            {
                0 => "PRAGMA user_version = 0;",
                1 => "PRAGMA user_version = 1;",
                2 => "PRAGMA user_version = 2;",
                _ => throw new ArgumentOutOfRangeException(nameof(version))
            });
        }

        await new DatabaseInitializationService(workspace.Factory).InitializeAsync();
        await new DatabaseInitializationService(workspace.Factory).InitializeAsync();
        await using var reopened = await workspace.Factory.CreateAsync();
        AssertProfile(records.Profile, await reopened.AppProfiles.SingleAsync());
        if (version == 2)
        {
            AssertProject(records.Project, await reopened.LocalProjects.SingleAsync());
            AssertEntry(records.Entry, await reopened.WorkspaceEntries.SingleAsync());
        }
        else
        {
            Assert.Empty(await reopened.LocalProjects.ToArrayAsync());
            Assert.Empty(await reopened.WorkspaceEntries.ToArrayAsync());
        }
        Assert.Empty(await reopened.LocalAttachments.ToArrayAsync());
        Assert.Equal(3, await ReadVersionAsync(reopened));
    }

    [Fact]
    public async Task FullUnversionedEnsureCreatedLayoutPreservesAttachmentBytes()
    {
        using var workspace = new SyntheticDatabase();
        var records = SampleRecords.Create();
        await SeedFullModelAsync(workspace, records, newerVersion: false);

        await new DatabaseInitializationService(workspace.Factory).InitializeAsync();
        await new DatabaseInitializationService(workspace.Factory).InitializeAsync();
        await AssertFullRecordsAsync(workspace, records, expectedVersion: 3);
    }

    [Fact]
    public async Task GenuinelyEmptyDatabaseReceivesCurrentSchema()
    {
        using var workspace = new SyntheticDatabase();
        await new DatabaseInitializationService(workspace.Factory).InitializeAsync();
        await using var db = await workspace.Factory.CreateAsync();
        Assert.Empty(await db.AppProfiles.ToArrayAsync());
        Assert.Empty(await db.LocalProjects.ToArrayAsync());
        Assert.Empty(await db.WorkspaceEntries.ToArrayAsync());
        Assert.Empty(await db.LocalAttachments.ToArrayAsync());
        Assert.Equal(3, await ReadVersionAsync(db));
    }

    [Theory]
    [InlineData("UnrelatedTable")]
    [InlineData("View")]
    [InlineData("MalformedProfile")]
    [InlineData("GeneratedColumn")]
    [InlineData("UniqueDisplayName")]
    [InlineData("OrphanProjects")]
    [InlineData("AttachmentWithoutWorkspace")]
    [InlineData("UnexpectedIndex")]
    [InlineData("ExpressionIndex")]
    [InlineData("PartialIndex")]
    [InlineData("MisplacedKnownIndex")]
    [InlineData("Trigger")]
    public async Task UnrecognizedVersionZeroKeepsExactDatabaseBytesAndSchema(string shape)
    {
        using var workspace = new SyntheticDatabase();
        await using (var db = await workspace.Factory.CreateAsync())
            await db.Database.ExecuteSqlRawAsync(RejectedVersionZeroSchema(shape));
        var before = await workspace.ReadStateAsync();

        await Assert.ThrowsAsync<LocalStorageException>(() =>
            new DatabaseInitializationService(workspace.Factory).InitializeAsync());

        var after = await workspace.ReadStateAsync();
        Assert.Equal(0, after.Version);
        Assert.Equal(before.Schema, after.Schema);
        Assert.Equal(before.Bytes, after.Bytes);
    }

    [Theory]
    [InlineData("ProfileForeignKey")]
    [InlineData("ProjectForeignKey")]
    [InlineData("EntryMissingForeignKey")]
    [InlineData("EntryExtraForeignKey")]
    [InlineData("EntryWrongParent")]
    [InlineData("EntryWrongSourceColumn")]
    [InlineData("EntryWrongTargetColumn")]
    [InlineData("EntryCompositeForeignKey")]
    [InlineData("EntryImplicitTargetColumn")]
    [InlineData("EntryUpdateCascade")]
    [InlineData("EntryDeleteRestrict")]
    [InlineData("AttachmentMissingForeignKey")]
    [InlineData("AttachmentExtraForeignKey")]
    [InlineData("AttachmentWrongParent")]
    [InlineData("AttachmentWrongSourceColumn")]
    [InlineData("AttachmentWrongTargetColumn")]
    [InlineData("AttachmentCompositeForeignKey")]
    [InlineData("AttachmentImplicitTargetColumn")]
    [InlineData("AttachmentUpdateCascade")]
    [InlineData("AttachmentDeleteRestrict")]
    [InlineData("ProfileColumnDefault")]
    [InlineData("ProjectColumnDefault")]
    [InlineData("EntryColumnDefault")]
    [InlineData("AttachmentColumnDefault")]
    [InlineData("ExplicitNullDefault")]
    public async Task UnsupportedForeignKeyOrDefaultKeepsExactVersionZeroDatabase(string shape)
    {
        using var workspace = new SyntheticDatabase();
        await using (var db = await workspace.Factory.CreateAsync())
            await db.Database.ExecuteSqlRawAsync(UnsupportedForeignKeyOrDefaultSchema(shape));
        var before = await workspace.ReadStateAsync();
        Assert.Equal(0, before.Version);

        await Assert.ThrowsAsync<LocalStorageException>(() =>
            new DatabaseInitializationService(workspace.Factory).InitializeAsync());

        var after = await workspace.ReadStateAsync();
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(before.Schema, after.Schema);
        Assert.Equal(before.Bytes, after.Bytes);
    }

    [Theory]
    [InlineData(1, "MalformedProfile")]
    [InlineData(2, "EntryMissingForeignKey")]
    [InlineData(3, "Trigger")]
    public async Task UnsupportedVersionedLayoutRefusesBeforeChangingSchemaRowsOrVersion(int version, string shape)
    {
        using var workspace = new SyntheticDatabase();
        var records = SampleRecords.Create();
        await using (var db = await workspace.Factory.CreateAsync())
        {
            var schema = shape switch
            {
                "MalformedProfile" => RejectedVersionZeroSchema(shape),
                "EntryMissingForeignKey" => ProfileSchema + WorkspaceSchema.Replace(",\n    " + EntryForeignKey, "", StringComparison.Ordinal),
                "Trigger" => ProfileSchema + WorkspaceSchema + AttachmentSchema + """
                    CREATE TRIGGER unsupported_profile_change AFTER UPDATE ON app_profiles
                    BEGIN SELECT 1; END;
                    """,
                _ => throw new ArgumentOutOfRangeException(nameof(shape))
            };
            await db.Database.ExecuteSqlRawAsync(schema);
            if (shape == "MalformedProfile")
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO app_profiles (Id, DisplayName) VALUES ({records.Profile.Id}, {records.Profile.DisplayName});");
            else
            {
                db.AppProfiles.Add(records.Profile); db.LocalProjects.Add(records.Project); db.WorkspaceEntries.Add(records.Entry);
                if (version == 3) db.LocalAttachments.Add(records.Attachment);
                await db.SaveChangesAsync();
            }
#pragma warning disable EF1003
            await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = " + version.ToString(System.Globalization.CultureInfo.InvariantCulture) + ";");
#pragma warning restore EF1003
        }
        var before = await workspace.ReadStateAsync();
        Assert.Equal(version, before.Version);

        await Assert.ThrowsAsync<LocalStorageException>(() =>
            new DatabaseInitializationService(workspace.Factory).InitializeAsync());

        var after = await workspace.ReadStateAsync();
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(before.Schema, after.Schema);
        Assert.Equal(before.Bytes, after.Bytes);
        await using var preserved = await workspace.Factory.CreateAsync();
        await preserved.Database.OpenConnectionAsync();
        using var command = preserved.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT DisplayName FROM app_profiles;";
        Assert.Equal(records.Profile.DisplayName, await command.ExecuteScalarAsync());
        if (shape != "MalformedProfile")
        {
            AssertProfile(records.Profile, await preserved.AppProfiles.SingleAsync());
            AssertProject(records.Project, await preserved.LocalProjects.SingleAsync());
            AssertEntry(records.Entry, await preserved.WorkspaceEntries.SingleAsync());
            if (version == 3) Assert.Equal(records.Attachment.Data, (await preserved.LocalAttachments.SingleAsync()).Data);
        }
    }

    [Fact]
    public async Task UnsupportedVersionOneViewPreservesRowsVersionAndOriginalObjects()
    {
        using var workspace = new SyntheticDatabase();
        var records = SampleRecords.Create();
        await using (var db = await workspace.Factory.CreateAsync())
        {
            await db.Database.ExecuteSqlRawAsync(ProfileSchema);
            db.AppProfiles.Add(records.Profile);
            await db.SaveChangesAsync();
            // This view is not a recognized workspace layout. Refuse it before the
            // migration can create tables or change the original version marker.
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE "legacy_notes" ("Body" TEXT NOT NULL);
                INSERT INTO "legacy_notes" ("Body") VALUES ('Keep this original observation 🌿');
                CREATE VIEW "workspace_entries" AS SELECT "Body" FROM "legacy_notes";
                PRAGMA user_version = 1;
                """);
        }
        var before = await workspace.ReadStateAsync();

        await Assert.ThrowsAsync<LocalStorageException>(() =>
            new DatabaseInitializationService(workspace.Factory).InitializeAsync());

        var after = await workspace.ReadStateAsync();
        Assert.Equal(1, after.Version);
        Assert.Equal(before.Schema, after.Schema);
        Assert.Equal(before.Bytes, after.Bytes);
        await using var preserved = await workspace.Factory.CreateAsync();
        AssertProfile(records.Profile, await preserved.AppProfiles.SingleAsync());
        using var command = preserved.Database.GetDbConnection().CreateCommand();
        await preserved.Database.OpenConnectionAsync();
        command.CommandText = "SELECT \"Body\" FROM \"legacy_notes\";";
        Assert.Equal("Keep this original observation 🌿", await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task NewerDatabaseRefusalPreservesEveryRecordAndAttachmentByte()
    {
        using var workspace = new SyntheticDatabase();
        var records = SampleRecords.Create();
        await SeedFullModelAsync(workspace, records, newerVersion: true);
        var before = await workspace.ReadStateAsync();

        await Assert.ThrowsAsync<LocalStorageException>(() =>
            new DatabaseInitializationService(workspace.Factory).InitializeAsync());

        var after = await workspace.ReadStateAsync();
        Assert.Equal(4, after.Version);
        Assert.Equal(before.Schema, after.Schema);
        Assert.Equal(before.Bytes, after.Bytes);
        await AssertFullRecordsAsync(workspace, records, expectedVersion: 4);
    }

    [Theory]
    [InlineData(0, "Empty", LocalDatabaseSchemaDisposition.ObservedEmpty)]
    [InlineData(0, "Profile", LocalDatabaseSchemaDisposition.UpgradeRequired)]
    [InlineData(0, "Workspace", LocalDatabaseSchemaDisposition.UpgradeRequired)]
    [InlineData(0, "WorkspaceWithoutEntryIndex", LocalDatabaseSchemaDisposition.UpgradeRequired)]
    [InlineData(0, "FullWithoutIndices", LocalDatabaseSchemaDisposition.UpgradeRequired)]
    [InlineData(0, "Full", LocalDatabaseSchemaDisposition.UpgradeRequired)]
    [InlineData(1, "Profile", LocalDatabaseSchemaDisposition.UpgradeRequired)]
    [InlineData(1, "FullWithoutIndices", LocalDatabaseSchemaDisposition.UpgradeRequired)]
    [InlineData(1, "Full", LocalDatabaseSchemaDisposition.UpgradeRequired)]
    [InlineData(2, "Workspace", LocalDatabaseSchemaDisposition.UpgradeRequired)]
    [InlineData(2, "FullWithoutAttachmentIndex", LocalDatabaseSchemaDisposition.UpgradeRequired)]
    [InlineData(2, "Full", LocalDatabaseSchemaDisposition.UpgradeRequired)]
    [InlineData(3, "Full", LocalDatabaseSchemaDisposition.CurrentSchema)]
    public async Task SchemaObservationClassifiesSupportedLayoutsWithoutChangingTheSuppliedStore(
        int version, string shape, LocalDatabaseSchemaDisposition expected)
    {
        using var workspace = new SyntheticDatabase();
        await SeedObservationSchemaAsync(workspace, shape, version);
        var before = await workspace.ReadStateAsync();

        await using (var db = await workspace.Factory.OpenExistingReadOnlyAsync(CancellationToken.None))
        {
            var connection = db.Database.GetDbConnection();
            Assert.Equal(ConnectionState.Open, connection.State);

            var observation = await LocalDatabaseSchemaObserver.ObserveAsync(connection, CancellationToken.None);

            Assert.Equal(version, observation.UserVersion);
            Assert.Equal(expected, observation.Disposition);
            Assert.Same(connection, db.Database.GetDbConnection());
            await AssertObservationConnectionStillUsableAsync(connection);
        }

        var after = await workspace.ReadStateAsync();
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(before.Schema, after.Schema);
        Assert.Equal(before.Bytes, after.Bytes);
        // ObservedEmpty describes this SQL receiver only; it does not assert that
        // a profile has no files, provider state, keys or recoverable prior data.
    }

    [Fact]
    public async Task SchemaObservationAcceptsTheCurrentEnsureCreatedModelWithoutLosingRecords()
    {
        using var workspace = new SyntheticDatabase();
        var records = SampleRecords.Create();
        await SeedFullModelAsync(workspace, records, newerVersion: false);
        await using (var db = await workspace.Factory.CreateAsync())
            await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = 3;");
        var before = await workspace.ReadStateAsync();

        await using (var db = await workspace.Factory.OpenExistingReadOnlyAsync(CancellationToken.None))
        {
            var connection = db.Database.GetDbConnection();
            var observation = await LocalDatabaseSchemaObserver.ObserveAsync(connection, CancellationToken.None);

            Assert.Equal(3, observation.UserVersion);
            Assert.Equal(LocalDatabaseSchemaDisposition.CurrentSchema, observation.Disposition);
            Assert.Same(connection, db.Database.GetDbConnection());
            await AssertObservationConnectionStillUsableAsync(connection);
        }

        var after = await workspace.ReadStateAsync();
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(before.Schema, after.Schema);
        Assert.Equal(before.Bytes, after.Bytes);
        await AssertFullRecordsAsync(workspace, records, expectedVersion: 3);
    }

    [Theory]
    [InlineData(1, "Empty")]
    [InlineData(2, "Profile")]
    [InlineData(3, "Workspace")]
    [InlineData(0, "UnrelatedTable")]
    [InlineData(1, "MalformedProfile")]
    [InlineData(2, "UnexpectedFullIndex")]
    [InlineData(3, "TriggerFull")]
    [InlineData(1, "EntryWrongParent")]
    [InlineData(2, "AttachmentColumnDefault")]
    [InlineData(3, "ProfileColumnDefault")]
    [InlineData(2, "WorkspaceWithoutEntryIndex")]
    [InlineData(3, "FullWithoutEntryIndex")]
    [InlineData(3, "FullWithoutAttachmentIndex")]
    [InlineData(4, "Full")]
    [InlineData(int.MaxValue, "Full")]
    public async Task SchemaObservationRefusesUnsupportedLayoutsAndVersionsWithoutChangingTheSuppliedStore(
        int version, string shape)
    {
        using var workspace = new SyntheticDatabase();
        await SeedObservationSchemaAsync(workspace, shape, version);
        var before = await workspace.ReadStateAsync();

        await using (var db = await workspace.Factory.OpenExistingReadOnlyAsync(CancellationToken.None))
        {
            var connection = db.Database.GetDbConnection();

            await Assert.ThrowsAsync<LocalStorageException>(() =>
                LocalDatabaseSchemaObserver.ObserveAsync(connection, CancellationToken.None));

            Assert.Same(connection, db.Database.GetDbConnection());
            await AssertObservationConnectionStillUsableAsync(connection);
        }

        var after = await workspace.ReadStateAsync();
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(before.Schema, after.Schema);
        Assert.Equal(before.Bytes, after.Bytes);
    }

    [Theory]
    [InlineData(0, "Profile")]
    [InlineData(3, "Full")]
    public async Task CancelledSchemaObservationRetainsTheOriginalOpenConnectionAndStore(int version, string shape)
    {
        using var workspace = new SyntheticDatabase();
        await SeedObservationSchemaAsync(workspace, shape, version);
        var before = await workspace.ReadStateAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await using (var db = await workspace.Factory.OpenExistingReadOnlyAsync(CancellationToken.None))
        {
            var connection = db.Database.GetDbConnection();

            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                LocalDatabaseSchemaObserver.ObserveAsync(connection, cancellation.Token));

            Assert.Equal(cancellation.Token, failure.CancellationToken);
            Assert.Same(connection, db.Database.GetDbConnection());
            await AssertObservationConnectionStillUsableAsync(connection);
        }

        var after = await workspace.ReadStateAsync();
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(before.Schema, after.Schema);
        Assert.Equal(before.Bytes, after.Bytes);
    }

    [Fact]
    public async Task SchemaObservationRefusesAClosedCallerConnectionWithoutOpeningIt()
    {
        using var workspace = new SyntheticDatabase();
        await SeedObservationSchemaAsync(workspace, "Full", version: 3);
        var before = await workspace.ReadStateAsync();

        await using (var db = await workspace.Factory.OpenExistingReadOnlyAsync(CancellationToken.None))
        {
            var connection = db.Database.GetDbConnection();
            await connection.CloseAsync();
            Assert.Equal(ConnectionState.Closed, connection.State);

            await Assert.ThrowsAsync<LocalStorageException>(() =>
                LocalDatabaseSchemaObserver.ObserveAsync(connection, CancellationToken.None));

            Assert.Same(connection, db.Database.GetDbConnection());
            Assert.Equal(ConnectionState.Closed, connection.State);
        }

        var after = await workspace.ReadStateAsync();
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(before.Schema, after.Schema);
        Assert.Equal(before.Bytes, after.Bytes);
    }

    private static async Task AssertObservationConnectionStillUsableAsync(DbConnection connection)
    {
        Assert.Equal(ConnectionState.Open, connection.State);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 42;";
        Assert.Equal(42, Convert.ToInt32(await command.ExecuteScalarAsync(CancellationToken.None)));
        Assert.Equal(ConnectionState.Open, connection.State);
    }

    private static async Task SeedObservationSchemaAsync(SyntheticDatabase workspace, string shape, int version)
    {
        const string entryIndex = "CREATE INDEX \"IX_workspace_entries_ProjectId\" ON \"workspace_entries\" (\"ProjectId\");";
        const string attachmentIndex = "CREATE INDEX \"IX_local_attachments_EntryId\" ON \"local_attachments\" (\"EntryId\");";
        var full = ProfileSchema + WorkspaceSchema + AttachmentSchema;
        var schema = shape switch
        {
            // Persist an existing file while leaving no SQL objects for the observer.
            "Empty" => "CREATE TABLE observation_empty_seed (Value INTEGER); DROP TABLE observation_empty_seed;",
            "Profile" => ProfileSchema,
            "Workspace" => ProfileSchema + WorkspaceSchema,
            "WorkspaceWithoutEntryIndex" => (ProfileSchema + WorkspaceSchema).Replace(entryIndex, "", StringComparison.Ordinal),
            "Full" => full,
            "FullWithoutEntryIndex" => full.Replace(entryIndex, "", StringComparison.Ordinal),
            "FullWithoutAttachmentIndex" => full.Replace(attachmentIndex, "", StringComparison.Ordinal),
            "FullWithoutIndices" => full.Replace(entryIndex, "", StringComparison.Ordinal).Replace(attachmentIndex, "", StringComparison.Ordinal),
            "UnexpectedFullIndex" => full + "CREATE INDEX unsupported_name_index ON app_profiles (DisplayName);",
            "TriggerFull" => full + "CREATE TRIGGER unsupported_profile_change AFTER UPDATE ON app_profiles BEGIN SELECT 1; END;",
            "UnrelatedTable" or "MalformedProfile" => RejectedVersionZeroSchema(shape),
            "EntryWrongParent" or "AttachmentColumnDefault" or "ProfileColumnDefault" => UnsupportedForeignKeyOrDefaultSchema(shape),
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
        await using var db = await workspace.Factory.CreateAsync();
        if (schema.Length != 0) await db.Database.ExecuteSqlRawAsync(schema);
        await db.Database.OpenConnectionAsync();
        using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA user_version = " + version.ToString(System.Globalization.CultureInfo.InvariantCulture) + ";";
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    private static string RejectedVersionZeroSchema(string shape) => shape switch
    {
        "UnrelatedTable" => "CREATE TABLE unrelated_notes (Body TEXT NOT NULL); INSERT INTO unrelated_notes VALUES ('Retain me');",
        "View" => ProfileSchema + "CREATE VIEW profile_names AS SELECT DisplayName FROM app_profiles;",
        "MalformedProfile" => "CREATE TABLE app_profiles (Id TEXT NOT NULL PRIMARY KEY, DisplayName TEXT NOT NULL);",
        "GeneratedColumn" => """
            CREATE TABLE app_profiles (Id TEXT NOT NULL PRIMARY KEY, DisplayName TEXT NOT NULL,
                PreferredCurrency TEXT NOT NULL, CreatedAtUtc TEXT NOT NULL,
                Extra TEXT GENERATED ALWAYS AS (DisplayName) VIRTUAL);
            """,
        "UniqueDisplayName" => """
            CREATE TABLE app_profiles (Id TEXT NOT NULL PRIMARY KEY, DisplayName TEXT NOT NULL UNIQUE,
                PreferredCurrency TEXT NOT NULL, CreatedAtUtc TEXT NOT NULL);
            """,
        "OrphanProjects" => ProfileSchema + """
            CREATE TABLE local_projects (Id TEXT NOT NULL PRIMARY KEY, Title TEXT NOT NULL,
                Description TEXT NOT NULL, CreatedAtUtc TEXT NOT NULL, UpdatedAtUtc TEXT NOT NULL);
            """,
        "AttachmentWithoutWorkspace" => ProfileSchema + """
            CREATE TABLE local_attachments (Id TEXT NOT NULL PRIMARY KEY, EntryId TEXT NOT NULL,
                FileName TEXT NOT NULL, ContentType TEXT NOT NULL, Data BLOB NOT NULL, CreatedAtUtc TEXT NOT NULL);
            """,
        "UnexpectedIndex" => ProfileSchema + "CREATE INDEX unsupported_name_index ON app_profiles (DisplayName);",
        "ExpressionIndex" => ProfileSchema + WorkspaceSchema.Replace(
            "ON \"workspace_entries\" (\"ProjectId\");", "ON \"workspace_entries\" (lower(\"ProjectId\"));", StringComparison.Ordinal),
        "PartialIndex" => ProfileSchema + WorkspaceSchema.Replace(
            "ON \"workspace_entries\" (\"ProjectId\");", "ON \"workspace_entries\" (\"ProjectId\") WHERE \"IsCompleted\" = 1;", StringComparison.Ordinal),
        "MisplacedKnownIndex" => ProfileSchema + "CREATE INDEX IX_workspace_entries_ProjectId ON app_profiles (Id);",
        "Trigger" => ProfileSchema + """
            CREATE TRIGGER unsupported_profile_change AFTER UPDATE ON app_profiles
            BEGIN SELECT 1; END;
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(shape))
    };

    // Every variant keeps the same four tables, columns and ordinary indexes. Only
    // exposed default/foreign-key metadata changes; MATCH/deferred SQL equivalence
    // and native storage ownership are not established by these synthetic cases.
    private static string UnsupportedForeignKeyOrDefaultSchema(string shape)
    {
        var profile = ProfileSchema;
        var workspace = WorkspaceSchema;
        var attachments = AttachmentSchema;
        switch (shape)
        {
            case "ProfileForeignKey":
                profile = profile.Replace("\"CreatedAtUtc\" TEXT NOT NULL", """
                    "CreatedAtUtc" TEXT NOT NULL,
                    FOREIGN KEY ("Id") REFERENCES "local_projects" ("Id") ON DELETE CASCADE
                    """, StringComparison.Ordinal);
                break;
            case "ProjectForeignKey":
                workspace = workspace.Replace("\"UpdatedAtUtc\" TEXT NOT NULL\n);", """
                    "UpdatedAtUtc" TEXT NOT NULL,
                    FOREIGN KEY ("Id") REFERENCES "app_profiles" ("Id") ON DELETE CASCADE
                );
                """, StringComparison.Ordinal);
                break;
            case "EntryMissingForeignKey":
                workspace = workspace.Replace(",\n    " + EntryForeignKey, "", StringComparison.Ordinal);
                break;
            case "EntryExtraForeignKey":
                workspace = workspace.Replace(EntryForeignKey, EntryForeignKey + """
                    ,
                        FOREIGN KEY ("ProjectId") REFERENCES "app_profiles" ("Id") ON DELETE CASCADE
                    """, StringComparison.Ordinal);
                break;
            case "EntryWrongParent":
                workspace = workspace.Replace("REFERENCES \"local_projects\"", "REFERENCES \"app_profiles\"", StringComparison.Ordinal);
                break;
            case "EntryWrongSourceColumn":
                workspace = workspace.Replace("FOREIGN KEY (\"ProjectId\")", "FOREIGN KEY (\"Title\")", StringComparison.Ordinal);
                break;
            case "EntryWrongTargetColumn":
                workspace = workspace.Replace("REFERENCES \"local_projects\" (\"Id\")", "REFERENCES \"local_projects\" (\"Title\")", StringComparison.Ordinal);
                break;
            case "EntryCompositeForeignKey":
                workspace = workspace.Replace("FOREIGN KEY (\"ProjectId\")", "FOREIGN KEY (\"ProjectId\", \"Title\")", StringComparison.Ordinal)
                    .Replace("REFERENCES \"local_projects\" (\"Id\")", "REFERENCES \"local_projects\" (\"Id\", \"Title\")", StringComparison.Ordinal);
                break;
            case "EntryImplicitTargetColumn":
                workspace = workspace.Replace("REFERENCES \"local_projects\" (\"Id\")", "REFERENCES \"local_projects\"", StringComparison.Ordinal);
                break;
            case "EntryUpdateCascade":
                workspace = workspace.Replace("ON DELETE CASCADE", "ON UPDATE CASCADE ON DELETE CASCADE", StringComparison.Ordinal);
                break;
            case "EntryDeleteRestrict":
                workspace = workspace.Replace("ON DELETE CASCADE", "ON DELETE RESTRICT", StringComparison.Ordinal);
                break;
            case "AttachmentMissingForeignKey":
                attachments = attachments.Replace(",\n    " + AttachmentForeignKey, "", StringComparison.Ordinal);
                break;
            case "AttachmentExtraForeignKey":
                attachments = attachments.Replace(AttachmentForeignKey, AttachmentForeignKey + """
                    ,
                        FOREIGN KEY ("EntryId") REFERENCES "local_projects" ("Id") ON DELETE CASCADE
                    """, StringComparison.Ordinal);
                break;
            case "AttachmentWrongParent":
                attachments = attachments.Replace("REFERENCES \"workspace_entries\"", "REFERENCES \"local_projects\"", StringComparison.Ordinal);
                break;
            case "AttachmentWrongSourceColumn":
                attachments = attachments.Replace("FOREIGN KEY (\"EntryId\")", "FOREIGN KEY (\"FileName\")", StringComparison.Ordinal);
                break;
            case "AttachmentWrongTargetColumn":
                attachments = attachments.Replace("REFERENCES \"workspace_entries\" (\"Id\")", "REFERENCES \"workspace_entries\" (\"Title\")", StringComparison.Ordinal);
                break;
            case "AttachmentCompositeForeignKey":
                attachments = attachments.Replace("FOREIGN KEY (\"EntryId\")", "FOREIGN KEY (\"EntryId\", \"FileName\")", StringComparison.Ordinal)
                    .Replace("REFERENCES \"workspace_entries\" (\"Id\")", "REFERENCES \"workspace_entries\" (\"Id\", \"Title\")", StringComparison.Ordinal);
                break;
            case "AttachmentImplicitTargetColumn":
                attachments = attachments.Replace("REFERENCES \"workspace_entries\" (\"Id\")", "REFERENCES \"workspace_entries\"", StringComparison.Ordinal);
                break;
            case "AttachmentUpdateCascade":
                attachments = attachments.Replace("ON DELETE CASCADE", "ON UPDATE CASCADE ON DELETE CASCADE", StringComparison.Ordinal);
                break;
            case "AttachmentDeleteRestrict":
                attachments = attachments.Replace("ON DELETE CASCADE", "ON DELETE RESTRICT", StringComparison.Ordinal);
                break;
            case "ProfileColumnDefault":
                profile = profile.Replace("\"DisplayName\" TEXT NOT NULL", "\"DisplayName\" TEXT NOT NULL DEFAULT 'Unexpected'", StringComparison.Ordinal);
                break;
            case "ProjectColumnDefault":
                workspace = workspace.Replace("\"Description\" TEXT NOT NULL", "\"Description\" TEXT NOT NULL DEFAULT ''", StringComparison.Ordinal);
                break;
            case "EntryColumnDefault":
                workspace = workspace.Replace("\"IsCompleted\" INTEGER NOT NULL", "\"IsCompleted\" INTEGER NOT NULL DEFAULT 0", StringComparison.Ordinal);
                break;
            case "AttachmentColumnDefault":
                attachments = attachments.Replace("\"Data\" BLOB NOT NULL", "\"Data\" BLOB NOT NULL DEFAULT X''", StringComparison.Ordinal);
                break;
            case "ExplicitNullDefault":
                // SQL NULL is a declared expression in table_xinfo's default field;
                // it differs from the absent default in the original app schema.
                profile = profile.Replace("\"DisplayName\" TEXT NOT NULL", "\"DisplayName\" TEXT NOT NULL DEFAULT NULL", StringComparison.Ordinal);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(shape));
        }
        return profile + workspace + attachments;
    }

    private static async Task SeedFullModelAsync(SyntheticDatabase workspace, SampleRecords records, bool newerVersion)
    {
        await using var db = await workspace.Factory.CreateAsync();
        await db.Database.EnsureCreatedAsync();
        db.AppProfiles.Add(records.Profile);
        db.LocalProjects.Add(records.Project);
        db.WorkspaceEntries.Add(records.Entry);
        db.LocalAttachments.Add(records.Attachment);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync(newerVersion ? "PRAGMA user_version = 4;" : "PRAGMA user_version = 0;");
    }

    private static async Task AssertFullRecordsAsync(SyntheticDatabase workspace, SampleRecords records, int expectedVersion)
    {
        await using var db = await workspace.Factory.CreateAsync();
        AssertProfile(records.Profile, await db.AppProfiles.SingleAsync());
        AssertProject(records.Project, await db.LocalProjects.SingleAsync());
        AssertEntry(records.Entry, await db.WorkspaceEntries.SingleAsync());
        var attachment = await db.LocalAttachments.SingleAsync();
        Assert.Equal(records.Attachment.Id, attachment.Id);
        Assert.Equal(records.Entry.Id, attachment.EntryId);
        Assert.Equal(records.Attachment.FileName, attachment.FileName);
        Assert.Equal(records.Attachment.ContentType, attachment.ContentType);
        Assert.Equal(records.Attachment.CreatedAtUtc, attachment.CreatedAtUtc);
        Assert.Equal(DateTimeKind.Utc, attachment.CreatedAtUtc.Kind);
        Assert.Equal(records.Attachment.Data, attachment.Data);
        Assert.Equal(expectedVersion, await ReadVersionAsync(db));
    }

    private static void AssertProfile(AppProfile expected, AppProfile actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.DisplayName, actual.DisplayName);
        Assert.Equal(expected.PreferredCurrency, actual.PreferredCurrency);
        Assert.Equal(expected.CreatedAtUtc, actual.CreatedAtUtc);
        Assert.Equal(DateTimeKind.Utc, actual.CreatedAtUtc.Kind);
    }

    private static void AssertProject(LocalProject expected, LocalProject actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Title, actual.Title);
        Assert.Equal(expected.Description, actual.Description);
        Assert.Equal(expected.CreatedAtUtc, actual.CreatedAtUtc);
        Assert.Equal(expected.UpdatedAtUtc, actual.UpdatedAtUtc);
        Assert.Equal(DateTimeKind.Utc, actual.CreatedAtUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, actual.UpdatedAtUtc.Kind);
    }

    private static void AssertEntry(WorkspaceEntry expected, WorkspaceEntry actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.ProjectId, actual.ProjectId);
        Assert.Equal(expected.Kind, actual.Kind);
        Assert.Equal(expected.Title, actual.Title);
        Assert.Equal(expected.Body, actual.Body);
        Assert.Equal(expected.IsCompleted, actual.IsCompleted);
        Assert.Equal(expected.CreatedAtUtc, actual.CreatedAtUtc);
        Assert.Equal(expected.UpdatedAtUtc, actual.UpdatedAtUtc);
        Assert.Equal(DateTimeKind.Utc, actual.CreatedAtUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, actual.UpdatedAtUtc.Kind);
    }

    private static async Task<int> ReadVersionAsync(AquavelleDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private sealed record SampleRecords(AppProfile Profile, LocalProject Project, WorkspaceEntry Entry, LocalAttachment Attachment)
    {
        public static SampleRecords Create()
        {
            var created = new DateTime(2024, 2, 8, 9, 10, 11, DateTimeKind.Utc);
            var updated = created.AddDays(2);
            var profile = AppProfile.Create();
            profile.UpdatePreferences("Legacy grower 🌿", Currency.GBP);
            var project = LocalProject.Restore(Guid.NewGuid(), "Water garden", "Retain the original plan", created, updated);
            var entry = WorkspaceEntry.Restore(Guid.NewGuid(), project.Id, WorkspaceEntryKind.Note,
                "Original note", "Water level observation நீர்", false, created, updated);
            var attachment = LocalAttachment.Create(entry.Id, "observation.bin", "application/octet-stream",
                [0, 1, 127, 128, 254, 255], Guid.NewGuid(), created);
            return new(profile, project, entry, attachment);
        }
    }

    private sealed record DatabaseState(byte[] Bytes, string[] Schema, int Version);

    private sealed class SyntheticDatabase : IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "Aquavelle-migration-tests", Guid.NewGuid().ToString("N"));
        private string DatabasePath => System.IO.Path.Combine(_directory, "aquavelle.db");
        public LocalDatabaseFactory Factory => new(DatabasePath, useEncryption: false, keyProvider: null);

        public async Task<DatabaseState> ReadStateAsync()
        {
            string[] schema;
            int version;
            await using (var db = await Factory.CreateAsync())
            {
                version = await ReadVersionAsync(db);
                using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT type, name, tbl_name, coalesce(sql, '') FROM sqlite_schema ORDER BY type, name;";
                await using var reader = await command.ExecuteReaderAsync();
                var rows = new List<string>();
                while (await reader.ReadAsync())
                    rows.Add(string.Join("\n", Enumerable.Range(0, 4).Select(reader.GetString)));
                schema = rows.ToArray();
            }
            ClearOwnPool();
            return new(await File.ReadAllBytesAsync(DatabasePath), schema, version);
        }

        private void ClearOwnPool()
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath }.ToString());
            SqliteConnection.ClearPool(connection);
        }

        public void Dispose()
        {
            ClearOwnPool();
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(0, "Empty", LocalDatabaseSchemaDisposition.ObservedEmpty)]
    [InlineData(0, "Profile", LocalDatabaseSchemaDisposition.UpgradeRequired)]
    [InlineData(1, "Workspace", LocalDatabaseSchemaDisposition.UpgradeRequired)]
    [InlineData(1, "FullWithoutIndices", LocalDatabaseSchemaDisposition.UpgradeRequired)]
    [InlineData(2, "Full", LocalDatabaseSchemaDisposition.UpgradeRequired)]
    [InlineData(3, "Full", LocalDatabaseSchemaDisposition.CurrentSchema)]
    public async Task SynchronousObservationUsesEveryOriginalTransactionAndKeepsCallerOwnership(
        int version, string shape, LocalDatabaseSchemaDisposition expected)
    {
        using var workspace = new SyntheticDatabase(); await SeedObservationSchemaAsync(workspace, shape, version);
        await using var db = await workspace.Factory.CreateAsync(); await db.Database.OpenConnectionAsync();
        var supplied = new RecordedConnection(db.Database.GetDbConnection());
        using var transaction = supplied.Borrow(supplied.Inner.BeginTransaction());
        var observed = LocalDatabaseSchemaObserver.Observe(supplied, transaction);
        Assert.Equal(version, observed.UserVersion); Assert.Equal(expected, observed.Disposition);
        Assert.NotEmpty(supplied.Commands); Assert.All(supplied.Commands, command => Assert.Same(transaction, command.AssignedTransaction));
        Assert.Equal(0, supplied.BeginCalls); Assert.Equal(0, supplied.CommitCalls); Assert.Equal(0, supplied.RollbackCalls);
        Assert.Equal(0, supplied.CloseCalls); Assert.Equal(0, supplied.TransactionDisposeCalls);
        Assert.Same(supplied, transaction.Connection); Assert.Equal(ConnectionState.Open, supplied.State);
        Assert.Equal(version, ReadOriginalVersion(supplied.Inner, transaction.Inner));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task OriginalTransactionMigrationPreservesRowsAndLeavesCommitOrRollbackToCaller(int version)
    {
        using var workspace = new SyntheticDatabase();
        await SeedObservationSchemaAsync(workspace, version == 2 ? "Workspace" : "Profile", version);
        var records = SampleRecords.Create();
        await using var db = await workspace.Factory.CreateAsync();
        db.AppProfiles.Add(records.Profile);
        if (version == 2) { db.LocalProjects.Add(records.Project); db.WorkspaceEntries.Add(records.Entry); }
        await db.SaveChangesAsync(); await db.Database.OpenConnectionAsync();
        var supplied = new RecordedConnection(db.Database.GetDbConnection());
        using var transaction = supplied.Borrow(supplied.Inner.BeginTransaction());
        var baseline = new OriginalBaselineProbe(() => supplied.Trace.Add("verify"));
        var result = UnusedFactoryInitializer().InitializeOriginalOpen(supplied, transaction, baseline);
        Assert.Equal(LocalDatabaseSchemaDisposition.CurrentSchema, result.Disposition); Assert.Equal(3, result.UserVersion);
        Assert.Equal(1, baseline.Calls); var firstWrite = supplied.Trace.FindIndex(entry => entry.StartsWith("write:", StringComparison.Ordinal));
        Assert.True(firstWrite > 0); Assert.Equal("verify", supplied.Trace[firstWrite - 1]);
        Assert.All(supplied.Commands, command => Assert.Same(transaction, command.AssignedTransaction));
        Assert.Equal(0, supplied.BeginCalls); Assert.Equal(0, supplied.CommitCalls); Assert.Equal(0, supplied.RollbackCalls);
        Assert.Equal(0, supplied.CloseCalls); Assert.Equal(0, supplied.TransactionDisposeCalls);
        Assert.Equal(3, ReadOriginalVersion(supplied.Inner, transaction.Inner));
        using (var command = supplied.Inner.CreateCommand())
        {
            command.Transaction = transaction.Inner; command.CommandText = "SELECT Id FROM app_profiles;";
            Assert.Equal(records.Profile.Id, Guid.Parse(Assert.IsType<string>(command.ExecuteScalar())));
        }
        // Only the actual caller settles its original transaction. Rollback restores the original marker/rows.
        transaction.Rollback(); Assert.Equal(1, supplied.RollbackCalls);
        Assert.Equal(version, ReadOriginalVersion(supplied.Inner));
        using var verify = supplied.Inner.CreateCommand(); verify.CommandText = "SELECT Id FROM app_profiles;";
        Assert.Equal(records.Profile.Id, Guid.Parse(Assert.IsType<string>(verify.ExecuteScalar())));
    }

    [Fact]
    public async Task OriginalCurrentSchemaValidationRequiresNoInventedBaselineOrMutation()
    {
        using var workspace = new SyntheticDatabase(); await SeedObservationSchemaAsync(workspace, "Full", 3);
        await using var db = await workspace.Factory.CreateAsync(); await db.Database.OpenConnectionAsync();
        var supplied = new RecordedConnection(db.Database.GetDbConnection()); using var transaction = supplied.Borrow(supplied.Inner.BeginTransaction());
        var result = UnusedFactoryInitializer().InitializeOriginalOpen(supplied, transaction, null);
        Assert.Equal(LocalDatabaseSchemaDisposition.CurrentSchema, result.Disposition);
        Assert.DoesNotContain(supplied.Trace, entry => entry.StartsWith("write:", StringComparison.Ordinal));
        Assert.All(supplied.Commands, command => Assert.Same(transaction, command.AssignedTransaction));
        Assert.Equal(0, supplied.BeginCalls + supplied.CommitCalls + supplied.RollbackCalls + supplied.CloseCalls + supplied.TransactionDisposeCalls);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("failure")]
    [InlineData("cancel")]
    public async Task BaselineRefusalOrCancellationPrecedesAllOriginalWrites(string outcome)
    {
        using var workspace = new SyntheticDatabase(); await SeedObservationSchemaAsync(workspace, "Profile", 1);
        await using var db = await workspace.Factory.CreateAsync(); await db.Database.OpenConnectionAsync();
        var supplied = new RecordedConnection(db.Database.GetDbConnection()); using var transaction = supplied.Borrow(supplied.Inner.BeginTransaction());
        using var cancellation = new CancellationTokenSource(); var first = new IOException("original baseline refusal");
        var baseline = outcome == "missing" ? null : new OriginalBaselineProbe(() =>
        { if (outcome == "failure") throw first; cancellation.Cancel(); });
        var error = Record.Exception(() => UnusedFactoryInitializer().InitializeOriginalOpen(supplied, transaction, baseline, cancellation.Token));
        if (outcome == "failure") Assert.Same(first, error);
        else if (outcome == "cancel") Assert.IsAssignableFrom<OperationCanceledException>(error);
        else Assert.IsType<LocalStorageException>(error);
        Assert.DoesNotContain(supplied.Trace, entry => entry.StartsWith("write:", StringComparison.Ordinal));
        Assert.Equal(1, ReadOriginalVersion(supplied.Inner, transaction.Inner)); Assert.Same(supplied, transaction.Connection);
        Assert.Equal(0, supplied.BeginCalls + supplied.CommitCalls + supplied.RollbackCalls + supplied.CloseCalls + supplied.TransactionDisposeCalls);
    }

    [Theory]
    [InlineData("closed")]
    [InlineData("foreign")]
    [InlineData("completed")]
    public async Task ClosedForeignOrCompletedTransactionsRefuseBeforeCommandEntry(string state)
    {
        using var workspace = new SyntheticDatabase(); await SeedObservationSchemaAsync(workspace, "Profile", 1);
        await using var db = await workspace.Factory.CreateAsync(); await db.Database.OpenConnectionAsync();
        var supplied = new RecordedConnection(db.Database.GetDbConnection());
        using var other = new SqliteConnection("Data Source=:memory:"); other.Open();
        using DbTransaction transaction = state == "foreign" ? other.BeginTransaction() : supplied.Borrow(supplied.Inner.BeginTransaction());
        if (state == "closed") supplied.Inner.Close();
        if (state == "completed") transaction.Commit();
        var baseline = new OriginalBaselineProbe(() => throw new Exception("must not verify"));
        Assert.Throws<LocalStorageException>(() => UnusedFactoryInitializer().InitializeOriginalOpen(supplied, transaction, baseline));
        Assert.Empty(supplied.Commands); Assert.Equal(0, baseline.Calls);
    }

    [Theory]
    [InlineData(4, "Full")]
    [InlineData(0, "MalformedProfile")]
    [InlineData(3, "FullWithoutAttachmentIndex")]
    [InlineData(1, "UnexpectedFullIndex")]
    public async Task SynchronousObservationRefusesFutureOrMalformedMetadataWithoutMutation(int version, string shape)
    {
        using var workspace = new SyntheticDatabase(); await SeedObservationSchemaAsync(workspace, shape, version);
        await using var db = await workspace.Factory.CreateAsync(); await db.Database.OpenConnectionAsync();
        var supplied = new RecordedConnection(db.Database.GetDbConnection()); using var transaction = supplied.Borrow(supplied.Inner.BeginTransaction());
        Assert.Throws<LocalStorageException>(() => UnusedFactoryInitializer().InitializeOriginalOpen(supplied, transaction, null));
        Assert.DoesNotContain(supplied.Trace, entry => entry.StartsWith("write:", StringComparison.Ordinal));
        Assert.Equal(version, ReadOriginalVersion(supplied.Inner, transaction.Inner));
        Assert.All(supplied.Commands, command => Assert.Same(transaction, command.AssignedTransaction));
    }

    [Fact]
    public async Task OriginalReadOnlyMutationFailureRemainsFirstAndCallerCanRollBack()
    {
        using var workspace = new SyntheticDatabase(); await SeedObservationSchemaAsync(workspace, "Profile", 1);
        await using var db = await workspace.Factory.OpenExistingReadOnlyAsync();
        var supplied = new RecordedConnection(db.Database.GetDbConnection());
        // A deferred original read transaction reaches the later write refusal, rather than BEGIN IMMEDIATE refusing first.
        using var transaction = supplied.Borrow(((SqliteConnection)supplied.Inner).BeginTransaction(deferred: true));
        var baseline = new OriginalBaselineProbe(() => supplied.Trace.Add("verify"));
        var error = Assert.Throws<SqliteException>(() => UnusedFactoryInitializer().InitializeOriginalOpen(supplied, transaction, baseline));
        Assert.Same(supplied.LastExecutionFailure, error); Assert.Equal(8, error.SqliteErrorCode); Assert.Equal(1, baseline.Calls);
        Assert.Equal(0, supplied.CommitCalls + supplied.RollbackCalls + supplied.TransactionDisposeCalls);
        Assert.Same(supplied, transaction.Connection); Assert.Equal(1, ReadOriginalVersion(supplied.Inner, transaction.Inner));
        transaction.Rollback(); Assert.Equal(1, supplied.RollbackCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalSchemaBodyAndCommandCleanupFailuresStayOrderedWithoutRetry(bool cleanupFails)
    {
        using var workspace = new SyntheticDatabase(); await SeedObservationSchemaAsync(workspace, "Profile", 1);
        await using var db = await workspace.Factory.CreateAsync(); await db.Database.OpenConnectionAsync();
        var first = new IOException("original scalar body"); var later = new IOException("modeled command dispose return failure");
        var supplied = new RecordedConnection(db.Database.GetDbConnection())
        { FaultQuery = "PRAGMA user_version;", BodyFailure = first, CommandDisposeFailure = cleanupFails ? later : null };
        using var transaction = supplied.Borrow(supplied.Inner.BeginTransaction());
        var error = Record.Exception(() => LocalDatabaseSchemaObserver.Observe(supplied, transaction));
        if (!cleanupFails) Assert.Same(first, error);
        else
        {
            var carrier = Assert.IsType<UnversionedDatabaseSchemaValidator.OriginalSchemaCommandCleanupException>(error);
            Assert.Equal(new Exception[] { first, later }, carrier.InnerExceptions); Assert.Same(first, carrier.BodyFailure);
            Assert.Same(supplied.Commands.Single(), carrier.OriginalCommand); Assert.Null(carrier.OriginalReader);
        }
        Assert.Equal(1, supplied.Commands.Single().DisposeCalls); Assert.Single(supplied.Commands);
        Assert.Equal(0, supplied.CloseCalls + supplied.TransactionDisposeCalls); Assert.Same(supplied, transaction.Connection);
    }

    [Fact]
    public async Task OriginalSchemaReaderAndCommandCleanupRetainBodyThenOrderedFailures()
    {
        using var workspace = new SyntheticDatabase(); await SeedObservationSchemaAsync(workspace, "Profile", 1);
        await using var db = await workspace.Factory.CreateAsync(); await db.Database.OpenConnectionAsync();
        var first = new IOException("original reader body"); var readerError = new IOException("modeled reader dispose return failure");
        var commandError = new IOException("modeled command dispose return failure");
        var supplied = new RecordedConnection(db.Database.GetDbConnection())
        { FaultQuery = "FROM \"sqlite_schema\"", BodyFailure = first, ReaderDisposeFailure = readerError, CommandDisposeFailure = commandError };
        using var transaction = supplied.Borrow(supplied.Inner.BeginTransaction());
        var carrier = Assert.Throws<UnversionedDatabaseSchemaValidator.OriginalSchemaCommandCleanupException>(
            () => LocalDatabaseSchemaObserver.Observe(supplied, transaction));
        Assert.Equal(new Exception[] { first, readerError, commandError }, carrier.InnerExceptions);
        var command = supplied.Commands.Last(); Assert.Same(command, carrier.OriginalCommand);
        Assert.Same(command.OriginalReader, carrier.OriginalReader); Assert.Same(first, carrier.BodyFailure);
        Assert.Equal(1, command.DisposeCalls); Assert.Equal(1, command.OriginalReader!.DisposeCalls);
        Assert.Equal(0, supplied.CloseCalls + supplied.TransactionDisposeCalls); Assert.Same(supplied, transaction.Connection);
    }

    [Fact]
    public async Task OriginalVerifierCannotRetireCallerTransactionAndThenEnterWrite()
    {
        using var workspace = new SyntheticDatabase(); await SeedObservationSchemaAsync(workspace, "Profile", 1);
        await using var db = await workspace.Factory.CreateAsync(); await db.Database.OpenConnectionAsync();
        var supplied = new RecordedConnection(db.Database.GetDbConnection()); using var transaction = supplied.Borrow(supplied.Inner.BeginTransaction());
        var baseline = new OriginalBaselineProbe(transaction.Rollback);
        Assert.Throws<LocalStorageException>(() => UnusedFactoryInitializer().InitializeOriginalOpen(supplied, transaction, baseline));
        Assert.Equal(1, baseline.Calls); Assert.Equal(1, supplied.RollbackCalls);
        Assert.DoesNotContain(supplied.Trace, entry => entry.StartsWith("write:", StringComparison.Ordinal));
        Assert.Equal(1, ReadOriginalVersion(supplied.Inner));
    }

    [Theory]
    [InlineData(0, "Profile", 8)]
    [InlineData(1, "Profile", 5)]
    [InlineData(2, "Workspace", 4)]
    [InlineData(3, "Full", 0)]
    public async Task TypedMigrationKeepsOriginalFrameBoundaryOrderRowsAndCallerSettlement(
        int version, string shape, int progressChecks)
    {
        using var workspace = new SyntheticDatabase(); await SeedObservationSchemaAsync(workspace, shape, version);
        var records = SampleRecords.Create();
        await using var db = await workspace.Factory.CreateAsync();
        db.AppProfiles.Add(records.Profile); await db.SaveChangesAsync(); await db.Database.OpenConnectionAsync();
        var supplied = new RecordedConnection(db.Database.GetDbConnection());
        using var transaction = supplied.Borrow(supplied.Inner.BeginTransaction());
        var firstFrame = new object(); var phases = new List<OriginalProfileMigrationBoundary>();
        var boundary = new OriginalMigrationBoundaryProbe((frame, phase) =>
        {
            Assert.Same(firstFrame, frame); Assert.Same(supplied, transaction.Connection);
            phases.Add(phase); supplied.Trace.Add("boundary:" + phase);
        });

        var result = UnusedFactoryInitializer().InitializeOriginalMigrationOpen(supplied, transaction, firstFrame, boundary);

        // This is in-transaction schema metadata, not commit or native/current-owner evidence.
        Assert.Equal(3, result.UserVersion); Assert.Equal(LocalDatabaseSchemaDisposition.CurrentSchema, result.Disposition);
        if (version == 3)
        {
            Assert.Empty(phases);
            Assert.DoesNotContain(supplied.Trace, entry => entry.StartsWith("write:", StringComparison.Ordinal));
        }
        else
        {
            Assert.Equal(OriginalProfileMigrationBoundary.BeforeFirstMutation, phases[0]);
            Assert.Equal(OriginalProfileMigrationBoundary.PostMutationValidation, phases[^1]);
            Assert.Equal(progressChecks, phases.Count(phase => phase == OriginalProfileMigrationBoundary.MigrationProgress));
            Assert.Equal(progressChecks + 2, phases.Count);
            var firstWrite = supplied.Trace.FindIndex(entry => entry.StartsWith("write:", StringComparison.Ordinal));
            Assert.True(firstWrite > 0); Assert.Equal("boundary:BeforeFirstMutation", supplied.Trace[firstWrite - 1]);
            var postFirst = supplied.Trace.Skip(firstWrite).ToArray();
            for (var i = 1; i < postFirst.Length - 1; i += 2)
            {
                Assert.Equal("boundary:MigrationProgress", postFirst[i]);
                Assert.True(postFirst[i + 1].StartsWith("write:", StringComparison.Ordinal) ||
                    postFirst[i + 1].StartsWith("read:", StringComparison.Ordinal));
            }
            Assert.Equal("boundary:PostMutationValidation", postFirst[^1]);
        }
        Assert.All(supplied.Commands, command => Assert.Same(transaction, command.AssignedTransaction));
        Assert.Equal(0, supplied.BeginCalls + supplied.CommitCalls + supplied.RollbackCalls + supplied.CloseCalls + supplied.TransactionDisposeCalls);
        Assert.Equal(3, ReadOriginalVersion(supplied.Inner, transaction.Inner));
        using (var row = supplied.Inner.CreateCommand())
        {
            row.Transaction = transaction.Inner; row.CommandText = "SELECT Id FROM app_profiles;";
            Assert.Equal(records.Profile.Id, Guid.Parse(Assert.IsType<string>(row.ExecuteScalar())));
        }
        transaction.Rollback(); Assert.Equal(version, ReadOriginalVersion(supplied.Inner));
        using var retainedRow = supplied.Inner.CreateCommand(); retainedRow.CommandText = "SELECT Id FROM app_profiles;";
        Assert.Equal(records.Profile.Id, Guid.Parse(Assert.IsType<string>(retainedRow.ExecuteScalar())));
    }

    [Theory]
    [InlineData(OriginalProfileMigrationBoundary.BeforeFirstMutation, 1, 0)]
    [InlineData(OriginalProfileMigrationBoundary.MigrationProgress, 2, 1)]
    [InlineData(OriginalProfileMigrationBoundary.PostMutationValidation, 3, 2)]
    public async Task TypedMigrationRefusalRetainsRawFirstAndLeavesPartialTransactionToCaller(
        OriginalProfileMigrationBoundary refuseAt, int partialVersion, int writes)
    {
        using var workspace = new SyntheticDatabase(); await SeedObservationSchemaAsync(workspace, "Profile", 1);
        await using var db = await workspace.Factory.CreateAsync(); await db.Database.OpenConnectionAsync();
        var supplied = new RecordedConnection(db.Database.GetDbConnection());
        using var transaction = supplied.Borrow(supplied.Inner.BeginTransaction());
        var firstFrame = new object(); var first = new IOException("original typed boundary refusal");
        var phases = new List<OriginalProfileMigrationBoundary>();
        var boundary = new OriginalMigrationBoundaryProbe((frame, phase) =>
        {
            Assert.Same(firstFrame, frame); phases.Add(phase);
            if (phase == refuseAt) throw first;
        });

        var error = Record.Exception(() => UnusedFactoryInitializer().InitializeOriginalMigrationOpen(
            supplied, transaction, firstFrame, boundary));

        Assert.Same(first, error); Assert.Equal(refuseAt, phases[^1]);
        Assert.Equal(writes, supplied.Trace.Count(entry => entry.StartsWith("write:", StringComparison.Ordinal)));
        Assert.Equal(partialVersion, ReadOriginalVersion(supplied.Inner, transaction.Inner));
        Assert.Same(supplied, transaction.Connection);
        Assert.Equal(0, supplied.BeginCalls + supplied.CommitCalls + supplied.RollbackCalls + supplied.CloseCalls + supplied.TransactionDisposeCalls);
        transaction.Rollback(); Assert.Equal(1, ReadOriginalVersion(supplied.Inner));
    }

    [Theory]
    [InlineData(OriginalProfileMigrationBoundary.BeforeFirstMutation)]
    [InlineData(OriginalProfileMigrationBoundary.MigrationProgress)]
    [InlineData(OriginalProfileMigrationBoundary.PostMutationValidation)]
    public async Task TypedBoundaryCannotReplaceCallerTransactionThenExecuteOrReturnReady(
        OriginalProfileMigrationBoundary retireAt)
    {
        using var workspace = new SyntheticDatabase(); await SeedObservationSchemaAsync(workspace, "Profile", 1);
        await using var db = await workspace.Factory.CreateAsync(); await db.Database.OpenConnectionAsync();
        var supplied = new RecordedConnection(db.Database.GetDbConnection());
        using var transaction = supplied.Borrow(supplied.Inner.BeginTransaction());
        DbTransaction? replacement = null; var firstFrame = new object(); var traceAtReplacement = -1;
        var boundary = new OriginalMigrationBoundaryProbe((frame, phase) =>
        {
            Assert.Same(firstFrame, frame);
            if (phase != retireAt) return;
            transaction.Rollback(); replacement = supplied.Inner.BeginTransaction();
            traceAtReplacement = supplied.Trace.Count;
        });
        try
        {
            Assert.Throws<LocalStorageException>(() => UnusedFactoryInitializer().InitializeOriginalMigrationOpen(
                supplied, transaction, firstFrame, boundary));
            Assert.NotNull(replacement); Assert.Equal(traceAtReplacement, supplied.Trace.Count);
            Assert.Null(transaction.Connection); Assert.Same(supplied.Inner, replacement.Connection);
            Assert.Equal(1, ReadOriginalVersion(supplied.Inner, replacement));
            Assert.Equal(1, supplied.RollbackCalls);
            Assert.Equal(0, supplied.BeginCalls + supplied.CommitCalls + supplied.CloseCalls + supplied.TransactionDisposeCalls);
        }
        finally { replacement?.Dispose(); }
    }

    // Synthetic observations of the public callback surface, never native or historical-recovery authority.
    private sealed class OriginalMigrationBoundaryProbe(Action<object?, OriginalProfileMigrationBoundary> check)
        : IOriginalProfileMigrationBoundary
    {
        public void CheckOriginalMigrationBoundary(object? sameActualSqlFrame, OriginalProfileMigrationBoundary phase)
            => check(sameActualSqlFrame, phase);
    }

    private static DatabaseInitializationService UnusedFactoryInitializer() => new(new LocalDatabaseFactory(
        "unused-original-open-factory.db", false, null, _ => throw new Exception("must not prepare a directory"),
        () => throw new Exception("must not initialize a provider")));
    private static int ReadOriginalVersion(DbConnection connection, DbTransaction? transaction = null)
    { using var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = "PRAGMA user_version;"; return Convert.ToInt32(command.ExecuteScalar()); }
    private sealed class OriginalBaselineProbe(Action verify) : Innvt.Framework.Abstractions.Lifecycle.IOriginalBaselineCapture
    { internal int Calls; public void VerifyBeforeMigratoryOpen() { Calls++; verify(); } }

    // Transparent original SQLite receivers. Cleanup faults below are synthetic post-dispose return faults,
    // not claims that a native close failed or that any personal-store/frame custody was admitted.
    private sealed class RecordedConnection(DbConnection inner) : DbConnection
    {
        internal DbConnection Inner { get; } = inner;
        internal readonly List<RecordedCommand> Commands = [];
        internal readonly List<string> Trace = [];
        internal string? FaultQuery; internal Exception? BodyFailure, ReaderDisposeFailure, CommandDisposeFailure, LastExecutionFailure;
        internal int BeginCalls, CommitCalls, RollbackCalls, CloseCalls, TransactionDisposeCalls;
        internal BorrowedTransaction Borrow(DbTransaction transaction) => new(this, transaction);
        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string ConnectionString { get => Inner.ConnectionString; set => Inner.ConnectionString = value; }
        public override string Database => Inner.Database;
        public override string DataSource => Inner.DataSource;
        public override string ServerVersion => Inner.ServerVersion;
        public override ConnectionState State => Inner.State;
        public override void ChangeDatabase(string databaseName) => Inner.ChangeDatabase(databaseName);
        public override void Open() => throw new InvalidOperationException("must retain the original already-open connection");
        public override void Close() { CloseCalls++; Inner.Close(); }
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        { BeginCalls++; throw new InvalidOperationException("must retain the supplied original transaction"); }
        protected override DbCommand CreateDbCommand()
        { var command = new RecordedCommand(this, Inner.CreateCommand()); Commands.Add(command); return command; }
    }
    private sealed class BorrowedTransaction(RecordedConnection owner, DbTransaction inner) : DbTransaction
    {
        internal DbTransaction Inner { get; } = inner;
        public override IsolationLevel IsolationLevel => Inner.IsolationLevel;
        protected override DbConnection? DbConnection => Inner.Connection is null ? null : owner;
        public override void Commit() { owner.CommitCalls++; Inner.Commit(); }
        public override void Rollback() { owner.RollbackCalls++; Inner.Rollback(); }
        protected override void Dispose(bool disposing)
        { if (disposing) { owner.TransactionDisposeCalls++; Inner.Dispose(); } base.Dispose(disposing); }
    }
    private sealed class RecordedCommand(RecordedConnection owner, DbCommand inner) : DbCommand
    {
        internal DbTransaction? AssignedTransaction; internal int DisposeCalls; internal RecordedReader? OriginalReader;
        private bool FaultedQuery => owner.FaultQuery is { } fragment && CommandText.Contains(fragment, StringComparison.Ordinal);
        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string CommandText { get => inner.CommandText; set => inner.CommandText = value; }
        public override int CommandTimeout { get => inner.CommandTimeout; set => inner.CommandTimeout = value; }
        public override CommandType CommandType { get => inner.CommandType; set => inner.CommandType = value; }
        public override bool DesignTimeVisible { get => inner.DesignTimeVisible; set => inner.DesignTimeVisible = value; }
        public override UpdateRowSource UpdatedRowSource { get => inner.UpdatedRowSource; set => inner.UpdatedRowSource = value; }
        protected override DbConnection? DbConnection { get => owner; set => throw new InvalidOperationException("must retain the original connection"); }
        protected override DbTransaction? DbTransaction
        {
            get => AssignedTransaction;
            set { AssignedTransaction = value; inner.Transaction = value is BorrowedTransaction transaction ? transaction.Inner : value; }
        }
        protected override DbParameterCollection DbParameterCollection => inner.Parameters;
        public override void Cancel() => inner.Cancel();
        public override void Prepare() => inner.Prepare();
        protected override DbParameter CreateDbParameter() => inner.CreateParameter();
        private T Execute<T>(Func<T> operation, bool mutation)
        {
            owner.Trace.Add((mutation ? "write:" : "read:") + CommandText);
            try { if (FaultedQuery && owner.BodyFailure is { } body) throw body; return operation(); }
            catch (Exception error) { owner.LastExecutionFailure = error; throw; }
        }
        public override object? ExecuteScalar() => Execute(inner.ExecuteScalar, false);
        public override int ExecuteNonQuery() => Execute(inner.ExecuteNonQuery,
            CommandText.StartsWith("CREATE", StringComparison.Ordinal) || CommandText.StartsWith("PRAGMA user_version =", StringComparison.Ordinal));
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            owner.Trace.Add("read:" + CommandText);
            var reader = inner.ExecuteReader(behavior);
            OriginalReader = new RecordedReader(reader, FaultedQuery ? owner.BodyFailure : null, FaultedQuery ? owner.ReaderDisposeFailure : null);
            return OriginalReader;
        }
        public override Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("no async loan substitution");
        public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("no async loan substitution");
        protected override Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
            => throw new InvalidOperationException("no async loan substitution");
        protected override void Dispose(bool disposing)
        {
            if (disposing) { DisposeCalls++; inner.Dispose(); if (FaultedQuery && owner.CommandDisposeFailure is { } failure) throw failure; }
            base.Dispose(disposing);
        }
    }
    private sealed class RecordedReader(DbDataReader inner, Exception? bodyFailure, Exception? disposeFailure) : DbDataReader
    {
        internal int DisposeCalls;
        public override bool Read() { if (bodyFailure is not null) throw bodyFailure; return inner.Read(); }
        public override bool NextResult() => inner.NextResult();
        public override int Depth => inner.Depth;
        public override int FieldCount => inner.FieldCount;
        public override bool HasRows => inner.HasRows;
        public override bool IsClosed => inner.IsClosed;
        public override int RecordsAffected => inner.RecordsAffected;
        public override object this[int ordinal] => inner[ordinal];
        public override object this[string name] => inner[name];
        public override bool GetBoolean(int ordinal) => inner.GetBoolean(ordinal);
        public override byte GetByte(int ordinal) => inner.GetByte(ordinal);
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => inner.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);
        public override char GetChar(int ordinal) => inner.GetChar(ordinal);
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => inner.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);
        public override string GetDataTypeName(int ordinal) => inner.GetDataTypeName(ordinal);
        public override DateTime GetDateTime(int ordinal) => inner.GetDateTime(ordinal);
        public override decimal GetDecimal(int ordinal) => inner.GetDecimal(ordinal);
        public override double GetDouble(int ordinal) => inner.GetDouble(ordinal);
        public override System.Collections.IEnumerator GetEnumerator() => ((System.Collections.IEnumerable)inner).GetEnumerator();
        public override Type GetFieldType(int ordinal) => inner.GetFieldType(ordinal);
        public override float GetFloat(int ordinal) => inner.GetFloat(ordinal);
        public override Guid GetGuid(int ordinal) => inner.GetGuid(ordinal);
        public override short GetInt16(int ordinal) => inner.GetInt16(ordinal);
        public override int GetInt32(int ordinal) => inner.GetInt32(ordinal);
        public override long GetInt64(int ordinal) => inner.GetInt64(ordinal);
        public override string GetName(int ordinal) => inner.GetName(ordinal);
        public override int GetOrdinal(string name) => inner.GetOrdinal(name);
        public override string GetString(int ordinal) => inner.GetString(ordinal);
        public override object GetValue(int ordinal) => inner.GetValue(ordinal);
        public override int GetValues(object[] values) => inner.GetValues(values);
        public override bool IsDBNull(int ordinal) => inner.IsDBNull(ordinal);
        public override void Close() => inner.Close();
        protected override void Dispose(bool disposing)
        { if (disposing) { DisposeCalls++; inner.Dispose(); if (disposeFailure is not null) throw disposeFailure; } }
    }

}

// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Domain.Entities;
using Aquavelle.Domain.Enums;
using Aquavelle.Infrastructure.Data;
using Aquavelle.Infrastructure.Services;
using System.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aquavelle.Infrastructure.Tests.Services;

public sealed class LocalStorageTests
{
    [Fact]
    public async Task LegacyPasswordDatabaseReopensWithQuotedKeyAndOwnedConnection()
    {
        using var workspace = new TemporaryWorkspace();
        SQLitePCL.Batteries_V2.Init();
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(workspace.Path)!);
        var storage = new MemoryStorage();
        await storage.SetAsync("aquavelle.db.key", "Existing ' key; with Unicode π");
        var legacyOptions = new DbContextOptionsBuilder<AquavelleDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder
            {
                DataSource = workspace.Path,
                Password = (await storage.GetAsync("aquavelle.db.key"))!,
                Pooling = false
            }.ToString()).Options;
        Guid id;
        await using (var legacy = new AquavelleDbContext(legacyOptions))
        {
            await legacy.Database.EnsureCreatedAsync();
            var profile = AppProfile.Create();
            profile.UpdatePreferences("Preserved legacy user", Currency.GBP);
            id = profile.Id;
            legacy.AppProfiles.Add(profile);
            await legacy.SaveChangesAsync();
            await legacy.Database.ExecuteSqlRawAsync("PRAGMA user_version = 1;");
        }

        var factory = workspace.Factory(storage);
        var context = await factory.CreateAsync();
        var connection = (SqliteConnection)context.Database.GetDbConnection();
        try
        {
            Assert.Equal(ConnectionState.Open, connection.State);
            var options = new SqliteConnectionStringBuilder(connection.ConnectionString);
            Assert.Empty(options.Password);
            Assert.False(options.Pooling);
            var profile = await context.AppProfiles.SingleAsync();
            Assert.Equal(id, profile.Id);
            Assert.Equal("Preserved legacy user", profile.DisplayName);
            Assert.Equal(Currency.GBP, profile.PreferredCurrency);
        }
        finally
        {
            await context.DisposeAsync();
        }

        Assert.Equal(ConnectionState.Closed, connection.State);
        await new DatabaseInitializationService(factory).InitializeAsync();
        Assert.Equal(id, (await new LocalProfileService(factory).GetAsync()).Id);
        Assert.Equal("Existing ' key; with Unicode π", await storage.GetAsync("aquavelle.db.key"));
        await using var migrated = await factory.CreateAsync();
        Assert.Equal(id, (await migrated.AppProfiles.SingleAsync()).Id);
    }

    [Fact]
    public async Task PlatformNativeProviderInitializesOnceForConcurrentConnections()
    {
        using var workspace = new TemporaryWorkspace();
        var initializations = 0;
        var factory = new LocalDatabaseFactory(workspace.Path, false, null,
            initializeNativeProvider: () =>
            {
                Interlocked.Increment(ref initializations);
                SQLitePCL.Batteries_V2.Init();
            });

        var versions = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            await using var db = await factory.CreateAsync();
            await db.Database.OpenConnectionAsync();
            using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "PRAGMA cipher_version;";
            return (string?)await command.ExecuteScalarAsync();
        })));

        Assert.Equal(1, initializations);
        Assert.All(versions, version => Assert.False(string.IsNullOrWhiteSpace(version)));
    }

    [Fact]
    public async Task LocalPreferencesSurviveReopeningAndRejectedSave()
    {
        using var workspace = new TemporaryWorkspace();
        var factory = workspace.Factory();
        await new DatabaseInitializationService(factory).InitializeAsync();
        var service = new LocalProfileService(factory);
        var original = await service.GetAsync();
        var saved = await service.SaveAsync("  JP  ", Currency.USD);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync("", Currency.EUR));

        var reopenedFactory = workspace.Factory();
        await new DatabaseInitializationService(reopenedFactory).InitializeAsync();
        var reopened = await new LocalProfileService(reopenedFactory).GetAsync();
        Assert.Equal(original.Id, reopened.Id);
        Assert.Equal("JP", saved.DisplayName);
        Assert.Equal(saved, reopened);
    }

    [Fact]
    public async Task OriginalEnsureCreatedDatabaseIsAdoptedWithoutLosingProfile()
    {
        using var workspace = new TemporaryWorkspace();
        var factory = workspace.Factory();
        Guid id;
        await using (var db = await factory.CreateAsync())
        {
            await db.Database.EnsureCreatedAsync();
            var profile = AppProfile.Create();
            profile.UpdatePreferences("Existing user", Currency.GBP);
            id = profile.Id;
            db.AppProfiles.Add(profile);
            await db.SaveChangesAsync();
        }

        await new DatabaseInitializationService(factory).InitializeAsync();
        var preserved = await new LocalProfileService(factory).GetAsync();
        Assert.Equal(id, preserved.Id);
        Assert.Equal("Existing user", preserved.DisplayName);
        Assert.Equal(Currency.GBP, preserved.PreferredCurrency);
    }

    [Fact]
    public async Task NewerSchemaRefusesDowngradeWithoutDeletingData()
    {
        using var workspace = new TemporaryWorkspace();
        var factory = workspace.Factory();
        await new DatabaseInitializationService(factory).InitializeAsync();
        var saved = await new LocalProfileService(factory).SaveAsync("Future user", Currency.EUR);
        await using (var db = await factory.CreateAsync())
            await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = 4;");

        await Assert.ThrowsAsync<LocalStorageException>(() => new DatabaseInitializationService(factory).InitializeAsync());
        Assert.True(File.Exists(workspace.Path));
        Assert.Equal(saved, await new LocalProfileService(factory).GetAsync());
    }

    [Fact]
    public async Task SqlCipherPersistsAndMissingKeyDoesNotReplaceDatabase()
    {
        using var workspace = new TemporaryWorkspace();
        var storage = new MemoryStorage();
        var factory = workspace.Factory(storage);
        await new DatabaseInitializationService(factory).InitializeAsync();
        var saved = await new LocalProfileService(factory).SaveAsync("Private user", Currency.INR);
        var reopened = workspace.Factory(storage);
        await new DatabaseInitializationService(reopened).InitializeAsync();
        Assert.Equal(saved, await new LocalProfileService(reopened).GetAsync());

        await using (var db = await factory.CreateAsync())
        {
            await db.Database.OpenConnectionAsync();
            using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "PRAGMA cipher_version;";
            Assert.False(string.IsNullOrWhiteSpace((string?)await command.ExecuteScalarAsync()));
        }

        var before = await File.ReadAllBytesAsync(workspace.Path);
        await Assert.ThrowsAsync<LocalStorageException>(() => new DatabaseInitializationService(workspace.Factory(new MemoryStorage())).InitializeAsync());
        Assert.Equal(before, await File.ReadAllBytesAsync(workspace.Path));

        // SQLCipher must make a nonempty encrypted DB unreadable to a connection without a key.
        await using var unkeyed = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = workspace.Path }.ToString());
        await unkeyed.OpenAsync();
        using var query = unkeyed.CreateCommand();
        query.CommandText = "SELECT count(*) FROM app_profiles;";
        await Assert.ThrowsAsync<SqliteException>(() => query.ExecuteScalarAsync());
    }

    private sealed class TemporaryWorkspace : IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Aquavelle-tests", Guid.NewGuid().ToString("N") + ";local");
        public string Path => System.IO.Path.Combine(_directory, "aquavelle.db");
        public LocalDatabaseFactory Factory(ISecureStorageService? storage = null) => new(Path, storage is not null, storage is null ? null : new EncryptionKeyProvider(storage));
        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }
    }

    private sealed class MemoryStorage : ISecureStorageService
    {
        private string? _value;
        public Task<string?> GetAsync(string key) => Task.FromResult(_value);
        public Task SetAsync(string key, string value) { _value = value; return Task.CompletedTask; }
        public Task<bool> RemoveAsync(string key) { var existed = _value is not null; _value = null; return Task.FromResult(existed); }
    }
}

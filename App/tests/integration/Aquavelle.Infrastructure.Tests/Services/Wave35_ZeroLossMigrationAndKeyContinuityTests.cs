// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Aquavelle contributors.

using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Domain.Entities;
using Aquavelle.Domain.Enums;
using Aquavelle.Infrastructure.Data;
using Aquavelle.Infrastructure.Services;
using Aquavelle.Platform.Desktop.Services;
using Microsoft.EntityFrameworkCore;
#if !INNVT_FRAMEWORK_OPENSOURCE
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Abstractions.Security;
using Innvt.Framework.Core.Protection;
using Innvt.Framework.Profile.Desktop.Security;
#else
using Innvt.Framework.Contracts.Storage;
#endif

namespace Aquavelle.Infrastructure.Tests.Services;

public sealed class Wave35_ZeroLossMigrationAndKeyContinuityTests : IDisposable
{
    private readonly string _rootDir = Path.Combine(
        Path.GetTempPath(),
        "Aquavelle-wave35-infra-" + Guid.NewGuid().ToString("N"));

    public Wave35_ZeroLossMigrationAndKeyContinuityTests()
    {
        Directory.CreateDirectory(_rootDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            try { Directory.Delete(_rootDir, recursive: true); }
            catch { }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Upgrade_CreatesPreMigrationSha384Snapshot_PrunesRollingThree_And_PreservesData(bool useEncryption)
    {
        var dbDir = Path.Combine(_rootDir, useEncryption ? "upgrade-enc" : "upgrade-plain");
        Directory.CreateDirectory(dbDir);
        var dbPath = Path.Combine(dbDir, "aquavelle.db");
        var keyProvider = useEncryption ? new EncryptionKeyProvider(new MemorySecureStorage()) : null;
        var factory = new LocalDatabaseFactory(dbPath, useEncryption, keyProvider);

        var profile = AppProfile.Create();
        profile.UpdatePreferences(useEncryption ? "Encrypted Keeper" : "Plain Keeper", Currency.INR);

        await using (var db = await factory.CreateAsync())
        {
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE "app_profiles" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_app_profiles" PRIMARY KEY,
                    "DisplayName" TEXT NOT NULL,
                    "PreferredCurrency" TEXT NOT NULL,
                    "CreatedAtUtc" TEXT NOT NULL
                );
                """);
            db.AppProfiles.Add(profile);
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = 1;");
        }

        // Seed 3 historical snapshot manifests so the guard prunes the oldest down to MaxRetainedSnapshots = 3.
        var snapshotDir = Path.Combine(dbDir, "migration-snapshots");
        Directory.CreateDirectory(snapshotDir);
        for (var i = 1; i <= 3; i++)
        {
            var oldName = $"aquavelle.db.pre-v3.20260101-00000{i}000Z";
            var oldBak = Path.Combine(snapshotDir, oldName + ".bak");
            var oldManifest = Path.Combine(snapshotDir, oldName + ".sha384.json");
            await File.WriteAllBytesAsync(oldBak, [(byte)i]);
            await File.WriteAllTextAsync(oldManifest, JsonSerializer.Serialize(new { snapshotFileName = Path.GetFileName(oldBak) }));
            File.SetCreationTimeUtc(oldManifest, new DateTime(2026, 1, 1, 0, 0, i, DateTimeKind.Utc));
        }

        var initializer = new DatabaseInitializationService(factory);
        await initializer.InitializeAsync();

        Assert.NotNull(initializer.LastPreMigrationSnapshotPath);
        Assert.NotNull(initializer.LastPreMigrationSnapshotSha384);
        Assert.True(File.Exists(initializer.LastPreMigrationSnapshotPath));

        var snapshotBytes = await File.ReadAllBytesAsync(initializer.LastPreMigrationSnapshotPath!);
        var actualSha = Convert.ToHexStringLower(SHA384.HashData(snapshotBytes));
        Assert.Equal(initializer.LastPreMigrationSnapshotSha384, actualSha);

        var retainedManifests = Directory.GetFiles(snapshotDir, "aquavelle.db.pre-v*.sha384.json");
        Assert.Equal(3, retainedManifests.Length);

        await using var reopened = await factory.CreateAsync();
        var loaded = await reopened.AppProfiles.SingleAsync();
        Assert.Equal(profile.Id, loaded.Id);
        Assert.Equal(profile.DisplayName, loaded.DisplayName);
        Assert.Equal(3, await ReadUserVersionAsync(reopened));
    }

    [Fact]
    public async Task UpgradeFailure_AutomaticallyRestoresExactPreMigrationSnapshot_WithZeroDataLoss()
    {
        var dbDir = Path.Combine(_rootDir, "rollback-restore");
        Directory.CreateDirectory(dbDir);
        var dbPath = Path.Combine(dbDir, "aquavelle.db");
        var factory = new LocalDatabaseFactory(dbPath, useEncryption: false, keyProvider: null);

        var profile = AppProfile.Create();
        profile.UpdatePreferences("Protected Keeper", Currency.USD);

        await using (var db = await factory.CreateAsync())
        {
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE "app_profiles" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_app_profiles" PRIMARY KEY,
                    "DisplayName" TEXT NOT NULL,
                    "PreferredCurrency" TEXT NOT NULL,
                    "CreatedAtUtc" TEXT NOT NULL
                );
                """);
            db.AppProfiles.Add(profile);
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = 1;");
        }

        // Inject a mid-upgrade failure AFTER v1 -> v3 DDL commits on disk.
        var failingInitializer = new DatabaseInitializationService(
            factory,
            static (_, _, _) => throw new InvalidOperationException("Simulated upgrade failure after partial migration."));

        var ex = await Assert.ThrowsAsync<LocalStorageException>(() => failingInitializer.InitializeAsync());
        Assert.Contains("automatically restored your pre-update snapshot", ex.Message, StringComparison.OrdinalIgnoreCase);

        await using var verified = await factory.CreateAsync();
        Assert.Equal(1, await ReadUserVersionAsync(verified));
        var restoredProfile = await verified.AppProfiles.SingleAsync();
        Assert.Equal("Protected Keeper", restoredProfile.DisplayName);
    }

    [Fact]
    public async Task NewerSchemaVersion_RefusesDowngradeWithoutMutatingDatabaseOrCreatingSnapshot()
    {
        var dbDir = Path.Combine(_rootDir, "downgrade-guard");
        Directory.CreateDirectory(dbDir);
        var dbPath = Path.Combine(dbDir, "aquavelle.db");
        var factory = new LocalDatabaseFactory(dbPath, useEncryption: false, keyProvider: null);

        await using (var db = await factory.CreateAsync())
        {
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE "app_profiles" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_app_profiles" PRIMARY KEY,
                    "DisplayName" TEXT NOT NULL,
                    "PreferredCurrency" TEXT NOT NULL,
                    "CreatedAtUtc" TEXT NOT NULL
                );
                PRAGMA user_version = 4;
                """);
        }

        var beforeBytes = await File.ReadAllBytesAsync(dbPath);
        var initializer = new DatabaseInitializationService(factory);
        var ex = await Assert.ThrowsAsync<LocalStorageException>(() => initializer.InitializeAsync());
        Assert.Contains("newer version of Aquavelle", ex.Message, StringComparison.OrdinalIgnoreCase);

        var afterBytes = await File.ReadAllBytesAsync(dbPath);
        Assert.Equal(beforeBytes, afterBytes);
        Assert.False(Directory.Exists(Path.Combine(dbDir, "migration-snapshots")));
    }

#if !INNVT_FRAMEWORK_OPENSOURCE
    [Fact]
    public async Task CustodyUpgradeMasterKeyProvider_PromotesLocal0600KeyToSignedOsCustody_PreservingDesktopSecureStorageSecrets()
    {
        var root = Path.Combine(_rootDir, "custody-upgrade");
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(root, "w35-custody");
        var options = DesktopSecureStorageService.CreateSharedOptions(identity);
        var vaultDir = options.VaultDirectory;
        Directory.CreateDirectory(vaultDir);

        var legacyLocal = new Local0600MasterKeyProvider(vaultDir, InnvtSecureStorageCustodyMode.MacOsAdHocLocal0600);
        const string secretKey = "cloud-session.v1." + "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
        const string secretValue = "{\"token\":\"w35-continuity-token\"}";

        await using (var adHocDesktopStorage = new DesktopSecureStorageService(
            identity,
            new InnvtMasterKeyVaultSecureStorage(options, legacyLocal)))
        {
            await adHocDesktopStorage.SetAsync(secretKey, secretValue);
            Assert.Equal(secretValue, await adHocDesktopStorage.GetAsync(secretKey));
        }

        Assert.True(File.Exists(legacyLocal.KeyFilePath));
        var originalKeyBytes = await File.ReadAllBytesAsync(legacyLocal.KeyFilePath);

        // Simulated unavailable OS store leaves legacy key untouched.
        var unavailableOs = new MemoryTransferOsKeyProvider { ForcedStoreStatus = MasterKeyCustodyStatus.Unavailable };
        await using (var retryStorage = new DesktopSecureStorageService(
            identity,
            new InnvtMasterKeyVaultSecureStorage(options, new CustodyUpgradeMasterKeyProvider(unavailableOs, legacyLocal, vaultDir))))
        {
            Assert.Null(await retryStorage.GetAsync(secretKey));
            Assert.True(File.Exists(legacyLocal.KeyFilePath));
        }

        // Transition to Team-ID / OS custody silently transfers KEK and preserves decrypted secrets.
        var osCustody = new MemoryTransferOsKeyProvider();
        var upgradeProvider = new CustodyUpgradeMasterKeyProvider(osCustody, legacyLocal, vaultDir);
        await using (var signedStorage = new DesktopSecureStorageService(
            identity,
            new InnvtMasterKeyVaultSecureStorage(options, upgradeProvider)))
        {
            Assert.Equal(secretValue, await signedStorage.GetAsync(secretKey));
        }

        Assert.Equal(1, osCustody.StoreCalls);
        Assert.False(File.Exists(legacyLocal.KeyFilePath));
        Assert.True(File.Exists(Path.Combine(vaultDir, CustodyUpgradeMasterKeyProvider.UpgradeMarkerFileName)));

        using var promoted = osCustody.TryReadMasterKey(options.AppIdentity, options.MasterKeyAccount);
        var buf = new byte[MasterKeyOutcome.ExpectedMasterKeyBytes];
        promoted.CopyKeyTo(buf);
        Assert.Equal(originalKeyBytes, buf);
    }

    private sealed class MemoryTransferOsKeyProvider : ICustodyTransferMasterKeyProvider
    {
        private readonly Dictionary<string, byte[]> _store = new(StringComparer.Ordinal);
        public MasterKeyCustodyStatus? ForcedStoreStatus { get; set; }
        public int StoreCalls { get; private set; }
        public InnvtSecureStorageCustodyMode CustodyMode => InnvtSecureStorageCustodyMode.MacOsDataProtectionKeychain;

        public MasterKeyOutcome GetOrCreateMasterKey(InnvtAppIdentity identity, string accountName)
        {
            var existing = TryReadMasterKey(identity, accountName);
            if (existing.IsSucceeded || existing.Status != MasterKeyCustodyStatus.NotFound)
            {
                return existing;
            }

            existing.Dispose();
            var fresh = new byte[MasterKeyOutcome.ExpectedMasterKeyBytes];
            RandomNumberGenerator.Fill(fresh);
            return TryStoreExistingMasterKey(identity, accountName, fresh);
        }

        public MasterKeyOutcome TryReadMasterKey(InnvtAppIdentity identity, string accountName) =>
            _store.TryGetValue($"{identity.KeychainService}:{accountName}", out var key)
                ? MasterKeyOutcome.Success(key, CustodyMode)
                : MasterKeyOutcome.NotFound(CustodyMode);

        public MasterKeyOutcome TryStoreExistingMasterKey(
            InnvtAppIdentity identity,
            string accountName,
            ReadOnlySpan<byte> existingKeyBytes32)
        {
            StoreCalls++;
            if (ForcedStoreStatus == MasterKeyCustodyStatus.Unavailable)
            {
                return MasterKeyOutcome.Unavailable(CustodyMode, "Simulated OS custody unavailable", -34018);
            }

            var bytes = existingKeyBytes32.ToArray();
            _store[$"{identity.KeychainService}:{accountName}"] = bytes;
            return MasterKeyOutcome.Success(bytes, CustodyMode);
        }

        public bool TryDeleteMasterKey(InnvtAppIdentity identity, string accountName, out MasterKeyCustodyStatus status, out int osStatus)
        {
            osStatus = 0;
            var removed = _store.Remove($"{identity.KeychainService}:{accountName}");
            status = removed ? MasterKeyCustodyStatus.Success : MasterKeyCustodyStatus.NotFound;
            return removed;
        }
    }
#endif

    private static async Task<int> ReadUserVersionAsync(AquavelleDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        var result = await cmd.ExecuteScalarAsync();
        return result is null or DBNull ? 0 : Convert.ToInt32(result);
    }

    private sealed class MemorySecureStorage : Aquavelle.Application.Interfaces.Platform.ISecureStorageService
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        public Task<string?> GetAsync(string key) => Task.FromResult(_values.TryGetValue(key, out var value) ? value : null);
        public Task SetAsync(string key, string value) { _values[key] = value; return Task.CompletedTask; }
        public Task<bool> RemoveAsync(string key) => Task.FromResult(_values.Remove(key));
    }
}

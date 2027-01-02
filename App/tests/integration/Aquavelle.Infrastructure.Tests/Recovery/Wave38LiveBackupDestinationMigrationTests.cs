// SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Infrastructure.Data;
using Aquavelle.Infrastructure.Recovery;
using Aquavelle.Infrastructure.Services;
using Aquavelle.UI.Features.Onboarding;
using Microsoft.Data.Sqlite;
#if !INNVT_FRAMEWORK_OPENSOURCE
using Innvt.Framework.Abstractions.Onboarding;
using Innvt.Framework.Core.Onboarding;
#else
using Innvt.Framework.Contracts.Onboarding;
#endif

namespace Aquavelle.Infrastructure.Tests.Recovery;

public sealed class Wave38LiveBackupDestinationMigrationTests : IDisposable
{
    private static readonly byte[] PlainSqliteHeader = "SQLite format 3\0"u8.ToArray();
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"aquavelle-w38-mig-{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

#if !INNVT_FRAMEWORK_OPENSOURCE
    [Fact]
    public async Task LocalSource_UnencryptedWal_To_SqlCipherSnapshot_And_DestinationSwitches_PreserveDeleteJournalAndZeroSidecars()
    {
        var ct = CancellationToken.None;
        var home = Path.Combine(_root, "home-wal");
        var storage = LocalStorageIdentity.ForDevelopmentAtRoot(_root, "w38-wal");
        Directory.CreateDirectory(storage.DataDirectory);
        var probe = CreateMacCloudProbe(home);
        var secureStorage = new InMemorySecureStorage();

        var dbFactory = new LocalDatabaseFactory(storage.DatabasePath, useEncryption: false, keyProvider: null);
        await new DatabaseInitializationService(dbFactory).InitializeAsync(ct);
        await new LocalProfileService(dbFactory).GetAsync(ct);
        await new LocalWorkspaceService(dbFactory).SaveProjectAsync(null, "Coral Sanctuary Alpha", "WAL source dataset", ct);

        // Switch live DB to WAL and leave an active uncheckpointed WAL write prior to export
        await using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = storage.DatabasePath, Pooling = false }.ToString()))
        {
            await conn.OpenAsync(ct);
            await using var pragma = conn.CreateCommand();
            pragma.CommandText = "PRAGMA journal_mode = WAL;";
            var mode = (await pragma.ExecuteScalarAsync(ct))?.ToString();
            Assert.Equal("wal", mode?.ToLowerInvariant());
        }
        await new LocalWorkspaceService(dbFactory).SaveProjectAsync(null, "Uncheckpointed WAL Delta", "Verify WAL checkpointed into SQLCipher DELETE snapshot", ct);

        var vault = new SqliteBackupSnapshotVaultService(dbFactory, secureStorage);
        var coordinator = new AquavelleOnboardingCoordinator(
            storage,
            backupProbe: probe,
            localFallbackRoot: Path.Combine(_root, "local-fallback"),
            snapshotVault: vault);
        coordinator.CompleteOnboarding(InnvtBackupProvider.LocalOnly, null, InnvtBackupCadence.Daily);

        // 1. Initial RunBackupNowAsync on LocalOnly
        var initialBackup = await coordinator.RunBackupNowAsync(ct);
        Assert.True(initialBackup.IsSuccess, initialBackup.Message);
        Assert.NotNull(initialBackup.CommittedManifest);
        var localDir = initialBackup.ActiveEndpoint!.DirectoryPath;
        await AssertSqlCipherSnapshotCleanAndVerifiedAsync(localDir, secureStorage, ct);

        using var migrationCoordinator = coordinator.CreateBackupMigrationCoordinator();

        // 2. LocalOnly -> GoogleDrive (Move / RemoveAfterVerifiedCommit)
        var toGoogle = await coordinator.BuildMigrationRequestAsync(
            InnvtBackupProvider.GoogleDrive,
            null,
            InnvtBackupCadence.Daily,
            InnvtBackupOldDestinationDisposition.RemoveAfterVerifiedCommit,
            ct: ct);
        var googleRes = await migrationCoordinator.MigrateAsync(toGoogle, cancellationToken: ct);
        Assert.True(googleRes.IsSuccess, googleRes.Message);
        Assert.Equal(InnvtBackupProvider.GoogleDrive, coordinator.CurrentState.BackupProvider);
        var googleDir = googleRes.ActiveEndpoint!.DirectoryPath;
        await AssertSqlCipherSnapshotCleanAndVerifiedAsync(googleDir, secureStorage, ct);
        Assert.False(File.Exists(Path.Combine(localDir, SqliteBackupSnapshotVaultService.SnapshotFileName)));
        Assert.False(File.Exists(Path.Combine(localDir, InnvtBackupArchiveManifest.FileName)));

        // 3. GoogleDrive -> OneDrive (KeepOldCopy)
        var toOneDrive = await coordinator.BuildMigrationRequestAsync(
            InnvtBackupProvider.OneDrive,
            null,
            InnvtBackupCadence.Weekly,
            InnvtBackupOldDestinationDisposition.KeepOldCopy,
            ct: ct);
        var oneDriveRes = await migrationCoordinator.MigrateAsync(toOneDrive, cancellationToken: ct);
        Assert.True(oneDriveRes.IsSuccess, oneDriveRes.Message);
        Assert.Equal(InnvtBackupProvider.OneDrive, coordinator.CurrentState.BackupProvider);
        Assert.Equal(InnvtBackupCadence.Weekly, coordinator.CurrentState.BackupCadence);
        var oneDriveDir = oneDriveRes.ActiveEndpoint!.DirectoryPath;
        await AssertSqlCipherSnapshotCleanAndVerifiedAsync(oneDriveDir, secureStorage, ct);
        Assert.True(File.Exists(Path.Combine(googleDir, InnvtBackupArchiveManifest.FileName)));

        // 4. OneDrive -> LocalOnly (Move / RemoveAfterVerifiedCommit)
        var backToLocal = await coordinator.BuildMigrationRequestAsync(
            InnvtBackupProvider.LocalOnly,
            null,
            InnvtBackupCadence.Manual,
            InnvtBackupOldDestinationDisposition.RemoveAfterVerifiedCommit,
            ct: ct);
        var localAgainRes = await migrationCoordinator.MigrateAsync(backToLocal, cancellationToken: ct);
        Assert.True(localAgainRes.IsSuccess, localAgainRes.Message);
        Assert.Equal(InnvtBackupProvider.LocalOnly, coordinator.CurrentState.BackupProvider);
        await AssertSqlCipherSnapshotCleanAndVerifiedAsync(localAgainRes.ActiveEndpoint!.DirectoryPath, secureStorage, ct);
        Assert.False(File.Exists(Path.Combine(oneDriveDir, InnvtBackupArchiveManifest.FileName)));
    }

    [Fact]
    public async Task LocalSource_EncryptedSqlCipherLiveVault_ConflictResolution3Way_And_VerifiedRestore()
    {
        var ct = CancellationToken.None;
        var home = Path.Combine(_root, "home-conflict");
        var storage = LocalStorageIdentity.ForDevelopmentAtRoot(_root, "w38-enc-conflict");
        Directory.CreateDirectory(storage.DataDirectory);
        var probe = CreateMacCloudProbe(home);
        var secureStorage = new InMemorySecureStorage();
        var keyProvider = new EncryptionKeyProvider(secureStorage);

        var dbFactory = new LocalDatabaseFactory(storage.DatabasePath, useEncryption: true, keyProvider);
        await new DatabaseInitializationService(dbFactory).InitializeAsync(ct);
        await new LocalProfileService(dbFactory).GetAsync(ct);
        var wsService = new LocalWorkspaceService(dbFactory);
        await wsService.SaveProjectAsync(null, "Project From Cloud Vault", "Seeded cloud revision", ct);

        var vault = new SqliteBackupSnapshotVaultService(dbFactory, secureStorage);
        var coordinator = new AquavelleOnboardingCoordinator(
            storage,
            backupProbe: probe,
            localFallbackRoot: Path.Combine(_root, "conflict-local"),
            snapshotVault: vault);
        coordinator.CompleteOnboarding(InnvtBackupProvider.GoogleDrive, null, InnvtBackupCadence.Daily);

        // Export verified SQLCipher backup to GoogleDrive with "Project From Cloud Vault"
        var cloudBackup = await coordinator.RunBackupNowAsync(ct);
        Assert.True(cloudBackup.IsSuccess, cloudBackup.Message);
        var googleDir = cloudBackup.ActiveEndpoint!.DirectoryPath;

        // Modify live vault to "Project On Device" while switching active preference to LocalOnly
        coordinator.UpdateBackupPreference(InnvtBackupProvider.LocalOnly, null, InnvtBackupCadence.Daily);
        var existingProjects = await wsService.GetProjectsAsync(ct);
        await wsService.SaveProjectAsync(existingProjects[0].Id, "Project On Device", "Diverged local work", ct);
        var deviceBackup = await coordinator.RunBackupNowAsync(ct);
        Assert.True(deviceBackup.IsSuccess, deviceBackup.Message);

        using var migCoordinator = coordinator.CreateBackupMigrationCoordinator();

        // 1. Prompt -> returns TargetBackupConflict with verified restore eligibility
        var promptReq = await coordinator.BuildMigrationRequestAsync(
            InnvtBackupProvider.GoogleDrive,
            null,
            InnvtBackupCadence.Daily,
            InnvtBackupOldDestinationDisposition.KeepOldCopy,
            InnvtBackupTargetConflictResolution.Prompt,
            ct: ct);
        var promptRes = await migCoordinator.MigrateAsync(promptReq, cancellationToken: ct);
        Assert.Equal(InnvtBackupMigrationStatus.TargetBackupConflict, promptRes.Status);
        Assert.NotNull(promptRes.Conflict);
        Assert.True(promptRes.Conflict.IsVerifiedIntact);
        Assert.True(promptRes.Conflict.KeyFingerprintMatches);
        Assert.Equal(InnvtBackupProvider.LocalOnly, coordinator.CurrentState.BackupProvider);

        // 2. Cancel -> aborts switch and keeps LocalOnly + "Project On Device"
        var cancelRes = await migCoordinator.MigrateAsync(
            promptReq with { ConflictResolution = InnvtBackupTargetConflictResolution.Cancel },
            cancellationToken: ct);
        Assert.Equal(InnvtBackupMigrationStatus.Cancelled, cancelRes.Status);
        Assert.Equal(InnvtBackupProvider.LocalOnly, coordinator.CurrentState.BackupProvider);
        Assert.Equal("Project On Device", (await wsService.GetProjectsAsync(ct))[0].Title);

        // 3. RestoreFromExistingTarget -> verifies SQLCipher integrity + key fingerprint & restores "Project From Cloud Vault"
        var restoreRes = await migCoordinator.MigrateAsync(
            promptReq with { ConflictResolution = InnvtBackupTargetConflictResolution.RestoreFromExistingTarget },
            cancellationToken: ct);
        Assert.True(restoreRes.IsSuccess, restoreRes.Message);
        Assert.Equal(InnvtBackupProvider.GoogleDrive, coordinator.CurrentState.BackupProvider);
        SqliteConnection.ClearAllPools();
        var restoredProjects = await new LocalWorkspaceService(dbFactory).GetProjectsAsync(ct);
        Assert.Equal("Project From Cloud Vault", Assert.Single(restoredProjects).Title);

        // 4. Switch back to CustomFolder with new local edit, then OverwriteTargetWithCurrent back onto GoogleDrive
        var customDir = Path.Combine(_root, "custom-switch");
        Directory.CreateDirectory(customDir);
        var toCustom = await coordinator.BuildMigrationRequestAsync(
            InnvtBackupProvider.CustomFolder,
            customDir,
            InnvtBackupCadence.Daily,
            InnvtBackupOldDestinationDisposition.KeepOldCopy,
            ct: ct);
        Assert.True((await migCoordinator.MigrateAsync(toCustom, cancellationToken: ct)).IsSuccess);

        await wsService.SaveProjectAsync(restoredProjects[0].Id, "Project Overwritten To Cloud", "Fresh device revision", ct);
        var overwriteReq = await coordinator.BuildMigrationRequestAsync(
            InnvtBackupProvider.GoogleDrive,
            null,
            InnvtBackupCadence.Daily,
            InnvtBackupOldDestinationDisposition.RemoveAfterVerifiedCommit,
            InnvtBackupTargetConflictResolution.OverwriteTargetWithCurrent,
            ct: ct);
        var overwriteRes = await migCoordinator.MigrateAsync(overwriteReq, cancellationToken: ct);
        Assert.True(overwriteRes.IsSuccess, overwriteRes.Message);
        await AssertSqlCipherSnapshotCleanAndVerifiedAsync(googleDir, secureStorage, ct);
    }

    [Fact]
    public async Task LocalSource_SafetyGuards_KeyMismatch_Tamper_IcloudStub_NestedPath_InsufficientSpace_And_Recovery()
    {
        var ct = CancellationToken.None;
        var home = Path.Combine(_root, "home-guards");
        var storage = LocalStorageIdentity.ForDevelopmentAtRoot(_root, "w38-guards");
        Directory.CreateDirectory(storage.DataDirectory);
        var probe = CreateMacCloudProbe(home);
        var secureStorage = new InMemorySecureStorage();

        var dbFactory = new LocalDatabaseFactory(storage.DatabasePath, useEncryption: false, keyProvider: null);
        await new DatabaseInitializationService(dbFactory).InitializeAsync(ct);
        await new LocalProfileService(dbFactory).GetAsync(ct);
        var vault = new SqliteBackupSnapshotVaultService(dbFactory, secureStorage);
        var coordinator = new AquavelleOnboardingCoordinator(
            storage,
            backupProbe: probe,
            localFallbackRoot: Path.Combine(_root, "guards-local"),
            snapshotVault: vault);
        coordinator.CompleteOnboarding(InnvtBackupProvider.LocalOnly, null, InnvtBackupCadence.Daily);

        // Pre-seed foreign key fingerprint conflict in target
        var foreignDir = Path.Combine(_root, "foreign-target");
        var foreignResolvedDir = coordinator.ResolveBackupDirectoryFor(InnvtBackupProvider.CustomFolder, foreignDir);
        Directory.CreateDirectory(foreignResolvedDir);
        var foreignBytes = new byte[64];
        System.Security.Cryptography.RandomNumberGenerator.Fill(foreignBytes);
        var foreignDigest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(foreignBytes));
        var foreignManifest = new InnvtBackupArchiveManifest
        {
            AppId = "com.innvt.aquavelle",
            AppVersion = "0.4.4",
            DatabaseSchemaVersion = 3,
            KeyFingerprintSha256 = new string('f', 64),
            CreatedUtc = DateTimeOffset.UtcNow,
            Provider = InnvtBackupProvider.CustomFolder,
            Cadence = InnvtBackupCadence.Daily,
            Files = [new InnvtBackupFileDigest(SqliteBackupSnapshotVaultService.SnapshotFileName, foreignBytes.Length, foreignDigest)],
        };
        await File.WriteAllBytesAsync(
            Path.Combine(foreignResolvedDir, SqliteBackupSnapshotVaultService.SnapshotFileName),
            foreignBytes,
            ct);
        await File.WriteAllTextAsync(
            Path.Combine(foreignResolvedDir, InnvtBackupArchiveManifest.FileName),
            JsonSerializer.Serialize(foreignManifest, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }),
            ct);

        using var migCoordinator = coordinator.CreateBackupMigrationCoordinator();
        var mismatchReq = await coordinator.BuildMigrationRequestAsync(
            InnvtBackupProvider.CustomFolder,
            foreignDir,
            InnvtBackupCadence.Daily,
            conflictResolution: InnvtBackupTargetConflictResolution.RestoreFromExistingTarget,
            ct: ct);
        var mismatchRes = await migCoordinator.MigrateAsync(mismatchReq, cancellationToken: ct);
        Assert.Equal(InnvtBackupMigrationStatus.KeyFingerprintMismatch, mismatchRes.Status);

        // Tampered encrypted snapshot verification fails cleanly
        Assert.True((await coordinator.RunBackupNowAsync(ct)).IsSuccess);
        var localSnapshotPath = Path.Combine(
            coordinator.ResolveActiveBackupDirectory(),
            SqliteBackupSnapshotVaultService.SnapshotFileName);
        var fp = await vault.GetOrCreateKeyFingerprintSha256Async(ct);
        Assert.True(await vault.VerifySnapshotArtifactAsync(localSnapshotPath, fp, ct));
        var corruptPath = Path.Combine(_root, "corrupt-vault.sqlcipher.db");
        var bytes = await File.ReadAllBytesAsync(localSnapshotPath, ct);
        bytes[^128] ^= 0xFF;
        await File.WriteAllBytesAsync(corruptPath, bytes, ct);
        Assert.False(await vault.VerifySnapshotArtifactAsync(corruptPath, fp, ct));

        // Nested / LiveVaultDirectory rejection
        var nestedInsideLive = Path.Combine(storage.DataDirectory, "nested-backups");
        var nestedReq = await coordinator.BuildMigrationRequestAsync(
            InnvtBackupProvider.CustomFolder,
            nestedInsideLive,
            InnvtBackupCadence.Daily,
            ct: ct);
        var nestedRes = await migCoordinator.MigrateAsync(nestedReq, cancellationToken: ct);
        Assert.Equal(InnvtBackupMigrationStatus.InvalidNestedOrLiveVaultPath, nestedRes.Status);

        // Unhydrated .icloud stub blocks RunBackupNowAsync
        var stubPath = Path.Combine(coordinator.ResolveActiveBackupDirectory(), ".aquavelle-vault.sqlcipher.db.icloud");
        await File.WriteAllTextAsync(stubPath, "stub", ct);
        var stubRes = await coordinator.RunBackupNowAsync(ct);
        Assert.Equal(InnvtBackupMigrationStatus.SourceCloudFilesNotDownloaded, stubRes.Status);
        File.Delete(stubPath);

        // Low free space probe rejection
        var lowSpaceCoord = new AquavelleOnboardingCoordinator(
            storage,
            backupProbe: probe,
            localFallbackRoot: Path.Combine(_root, "guards-local"),
            snapshotVault: vault,
            destinationProbe: new ConstrainedSpaceProbe(1024));
        var lowSpaceRes = await lowSpaceCoord.RunBackupNowAsync(ct);
        Assert.Equal(InnvtBackupMigrationStatus.InsufficientSpace, lowSpaceRes.Status);

        // Crash recovery cleans orphaned staging + backup aside + journal
        var googleDir = coordinator.ResolveBackupDirectoryFor(InnvtBackupProvider.GoogleDrive);
        var staleStage = Path.Combine(googleDir, ".innvt-migration-staging-ab12cd34ef56");
        var asideDir = Path.Combine(googleDir, ".innvt-migration-prev-ab12cd34ef56");
        Directory.CreateDirectory(staleStage);
        Directory.CreateDirectory(asideDir);
        await File.WriteAllTextAsync(Path.Combine(staleStage, "partial.tmp"), "partial", ct);
        await File.WriteAllTextAsync(Path.Combine(asideDir, "preserved.db"), "preserved", ct);
        var journalStore = new FileBackupMigrationJournalStore(storage.DataDirectory);
        await journalStore.SaveAsync(new InnvtBackupMigrationJournalEntry
        {
            MigrationId = "ab12cd34ef56",
            Stage = InnvtBackupMigrationStage.VerifyingTarget,
            Source = new InnvtBackupEndpoint(InnvtBackupProvider.LocalOnly, coordinator.ResolveActiveBackupDirectory(), InnvtBackupCadence.Daily),
            Target = new InnvtBackupEndpoint(InnvtBackupProvider.GoogleDrive, googleDir, InnvtBackupCadence.Daily),
            StagingDirectoryPath = staleStage,
            BackupAsideDirectoryPath = asideDir,
            Disposition = InnvtBackupOldDestinationDisposition.RemoveAfterVerifiedCommit,
            UpdatedUtc = DateTimeOffset.UtcNow,
        }, ct);

        var report = await coordinator.RecoverInterruptedMigrationAsync(ct);
        Assert.True(report.FoundInterruptedMigration);
        Assert.False(Directory.Exists(staleStage));
        Assert.False(Directory.Exists(asideDir));
        Assert.True(File.Exists(Path.Combine(googleDir, "preserved.db")));
        Assert.Null(await journalStore.LoadAsync(ct));
    }

    private static TestBackupProbe CreateMacCloudProbe(string home)
    {
        var cloudDocs = Path.Combine(home, "Library", "Mobile Documents", "com~apple~CloudDocs");
        var cloudStorage = Path.Combine(home, "Library", "CloudStorage");
        var gDrive = Path.Combine(cloudStorage, "GoogleDrive-wave38");
        var gDriveMy = Path.Combine(gDrive, "My Drive");
        var oneDrive = Path.Combine(cloudStorage, "OneDrive-Wave38");
        Directory.CreateDirectory(cloudDocs);
        Directory.CreateDirectory(gDriveMy);
        Directory.CreateDirectory(oneDrive);
        return new TestBackupProbe(
            home,
            [cloudDocs, cloudStorage, gDrive, gDriveMy, oneDrive],
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                [cloudStorage] = [gDrive, oneDrive],
            });
    }

    private sealed class TestBackupProbe(
        string home,
        IEnumerable<string> existingDirs,
        IReadOnlyDictionary<string, string[]> children) : IInnvtBackupEnvironmentProbe
    {
        private readonly HashSet<string> _dirs = new(existingDirs, StringComparer.Ordinal);
        public bool IsMacOS => true;
        public bool IsWindows => false;
        public string? UserProfilePath => home;
        public string? GetEnvironmentVariable(string variableName) => null;
        public bool DirectoryExists(string path) => _dirs.Contains(path);
        public IEnumerable<string> EnumerateDirectories(string directoryPath, string searchPattern) =>
            children.TryGetValue(directoryPath, out var entries) ? entries : [];
    }

    private sealed class ConstrainedSpaceProbe(long freeBytes) : IBackupDestinationProbe
    {
        public string NormalizeCanonicalPath(string path) => FileSystemBackupDestinationProbe.Instance.NormalizeCanonicalPath(path);
        public Task<InnvtBackupDestinationProbeResult> ProbeWriteAccessAsync(string targetDirectory, CancellationToken cancellationToken)
        {
            var inner = FileSystemBackupDestinationProbe.Instance.ProbeWriteAccessAsync(targetDirectory, cancellationToken);
            return inner.ContinueWith(t => t.Result with { AvailableFreeBytes = freeBytes }, cancellationToken);
        }
        public Task<IReadOnlyList<string>> DetectUnhydratedCloudStubsAsync(string directory, CancellationToken cancellationToken) =>
            FileSystemBackupDestinationProbe.Instance.DetectUnhydratedCloudStubsAsync(directory, cancellationToken);
        public long? TryGetAvailableFreeSpaceBytes(string targetDirectory) => freeBytes;
    }
#else
    [Fact]
    public async Task OpenSource_LiveMigration_3WayConflict_TamperDetection_And_Recovery()
    {
        var ct = CancellationToken.None;
        var storage = LocalStorageIdentity.ForDevelopmentAtRoot(_root, "w38-oss-mig");
        Directory.CreateDirectory(storage.DataDirectory);
        var secureStorage = new InMemorySecureStorage();

        var dbFactory = new LocalDatabaseFactory(storage.DatabasePath, useEncryption: false, keyProvider: null);
        await new DatabaseInitializationService(dbFactory).InitializeAsync(ct);
        await new LocalProfileService(dbFactory).GetAsync(ct);
        var wsService = new LocalWorkspaceService(dbFactory);
        await wsService.SaveProjectAsync(null, "OSS Seeded Project", "Initial OSS state", ct);

        var vault = new SqliteBackupSnapshotVaultService(dbFactory, secureStorage);
        var coordinator = new AquavelleOnboardingCoordinator(
            storage,
            localFallbackRoot: Path.Combine(_root, "oss-local"),
            snapshotVault: vault);
        coordinator.CompleteOnboarding(InnvtContractBackupProvider.LocalOnly, null, InnvtContractBackupCadence.Daily);

        var localBackup = await coordinator.RunBackupNowAsync(ct);
        Assert.True(localBackup.IsSuccess, localBackup.Message);
        await AssertSqlCipherSnapshotCleanAndVerifiedAsync(localBackup.ActiveEndpoint!.DirectoryPath, secureStorage, ct);

        var customA = Path.Combine(_root, "oss-custom-a");
        var customB = Path.Combine(_root, "oss-custom-b");
        Directory.CreateDirectory(customA);
        Directory.CreateDirectory(customB);

        using var migCoordinator = coordinator.CreateContractBackupMigrationCoordinator();
        var reqA = await coordinator.BuildMigrationRequestAsync(
            InnvtContractBackupProvider.CustomFolder,
            customA,
            InnvtContractBackupCadence.Daily,
            InnvtContractBackupOldDestinationDisposition.RemoveAfterVerifiedCommit,
            ct: ct);
        var resA = await migCoordinator.MigrateAsync(reqA, cancellationToken: ct);
        Assert.True(resA.IsSuccess, resA.Message);
        var resolvedCustomA = resA.ActiveEndpoint!.DirectoryPath;
        await AssertSqlCipherSnapshotCleanAndVerifiedAsync(resolvedCustomA, secureStorage, ct);

        // Diverge local live DB while switching to CustomB, then migrate back to CustomA with conflict Prompt -> Restore
        await wsService.SaveProjectAsync((await wsService.GetProjectsAsync(ct))[0].Id, "Device Modified Title", "Changed locally", ct);
        var reqB = await coordinator.BuildMigrationRequestAsync(
            InnvtContractBackupProvider.CustomFolder,
            customB,
            InnvtContractBackupCadence.Weekly,
            InnvtContractBackupOldDestinationDisposition.KeepOldCopy,
            ct: ct);
        var resB = await migCoordinator.MigrateAsync(reqB, cancellationToken: ct);
        Assert.True(resB.IsSuccess, resB.Message);
        var resolvedCustomB = resB.ActiveEndpoint!.DirectoryPath;

        var conflictPrompt = await coordinator.BuildMigrationRequestAsync(
            InnvtContractBackupProvider.CustomFolder,
            customA,
            InnvtContractBackupCadence.Daily,
            InnvtContractBackupOldDestinationDisposition.RemoveAfterVerifiedCommit,
            InnvtContractBackupTargetConflictResolution.Prompt,
            ct: ct);
        var conflictRes = await migCoordinator.MigrateAsync(conflictPrompt, cancellationToken: ct);
        Assert.Equal(InnvtContractBackupMigrationStatus.TargetBackupConflict, conflictRes.Status);
        Assert.NotNull(conflictRes.Conflict);
        Assert.True(conflictRes.Conflict.IsVerifiedIntact);
        Assert.True(conflictRes.Conflict.KeyFingerprintMatches);

        var restoreRes = await migCoordinator.MigrateAsync(
            conflictPrompt with { ConflictResolution = InnvtContractBackupTargetConflictResolution.RestoreFromExistingTarget },
            cancellationToken: ct);
        Assert.True(restoreRes.IsSuccess, restoreRes.Message);
        SqliteConnection.ClearAllPools();
        var restored = await new LocalWorkspaceService(dbFactory).GetProjectsAsync(ct);
        Assert.Equal("OSS Seeded Project", Assert.Single(restored).Title);

        // Verify tampered artifact fails
        var snap = Path.Combine(resolvedCustomA, SqliteBackupSnapshotVaultService.SnapshotFileName);
        var fp = await vault.GetOrCreateKeyFingerprintSha256Async(ct);
        var tampered = Path.Combine(_root, "oss-tampered.db");
        var bytes = await File.ReadAllBytesAsync(snap, ct);
        bytes[100] ^= 0x55;
        await File.WriteAllBytesAsync(tampered, bytes, ct);
        Assert.False(await vault.VerifySnapshotArtifactAsync(tampered, fp, ct));

        // Verify interrupted crash recovery cleans journal + aside + orphaned staging
        var staleStage = Path.Combine(resolvedCustomB, ".innvt-migration-staging-ossdeadbeef");
        var asideDir = Path.Combine(resolvedCustomB, ".innvt-migration-prev-ossdeadbeef");
        Directory.CreateDirectory(staleStage);
        Directory.CreateDirectory(asideDir);
        await File.WriteAllTextAsync(Path.Combine(staleStage, "partial.tmp"), "stale", ct);
        await File.WriteAllTextAsync(Path.Combine(asideDir, "preserved.db"), "orig", ct);
        var journal = new FileContractBackupMigrationJournalStore(storage.DataDirectory);
        await journal.SaveAsync(new InnvtContractBackupMigrationJournalEntry
        {
            MigrationId = "ossdeadbeef",
            Stage = InnvtContractBackupMigrationStage.VerifyingTarget,
            Source = new InnvtContractBackupEndpoint(InnvtContractBackupProvider.CustomFolder, resolvedCustomA, InnvtContractBackupCadence.Daily, customA),
            Target = new InnvtContractBackupEndpoint(InnvtContractBackupProvider.CustomFolder, resolvedCustomB, InnvtContractBackupCadence.Weekly, customB),
            StagingDirectoryPath = staleStage,
            BackupAsideDirectoryPath = asideDir,
            Disposition = InnvtContractBackupOldDestinationDisposition.RemoveAfterVerifiedCommit,
            UpdatedUtc = DateTimeOffset.UtcNow,
        }, ct);

        var report = await coordinator.RecoverInterruptedMigrationAsync(ct);
        Assert.True(report.FoundInterruptedMigration);
        Assert.False(Directory.Exists(staleStage));
        Assert.False(Directory.Exists(asideDir));
        Assert.True(File.Exists(Path.Combine(resolvedCustomB, "preserved.db")));
        Assert.Null(await journal.LoadAsync(ct));
    }
#endif

    private static async Task AssertSqlCipherSnapshotCleanAndVerifiedAsync(
        string destinationDirectory,
        InMemorySecureStorage secureStorage,
        CancellationToken ct)
    {
        var snapshotPath = Path.Combine(destinationDirectory, SqliteBackupSnapshotVaultService.SnapshotFileName);
        Assert.True(File.Exists(snapshotPath), $"Expected snapshot file at '{snapshotPath}'.");
        Assert.DoesNotContain(
            Directory.EnumerateFiles(destinationDirectory),
            static f => f.EndsWith("-wal", StringComparison.OrdinalIgnoreCase)
                || f.EndsWith("-shm", StringComparison.OrdinalIgnoreCase)
                || f.EndsWith("-journal", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(Directory.EnumerateDirectories(destinationDirectory, ".innvt-migration-*"));

        var header = new byte[PlainSqliteHeader.Length];
        await using (var fs = File.OpenRead(snapshotPath))
        {
            var n = await fs.ReadAsync(header, ct);
            Assert.Equal(PlainSqliteHeader.Length, n);
        }
        Assert.False(header.AsSpan().SequenceEqual(PlainSqliteHeader), "Backup snapshot must be encrypted at rest (SQLCipher), not plaintext SQLite.");

        // Read-only connection verifies SQLCipher journal_mode=delete and PRAGMA integrity_check=ok.
        var key = secureStorage.Values.Values.Single();
        SQLitePCL.Batteries_V2.Init();
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = snapshotPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        try
        {
            await conn.OpenAsync(ct);
            await using (var keyCmd = conn.CreateCommand())
            {
                keyCmd.CommandText = "PRAGMA key = '" + key.Replace("'", "''", StringComparison.Ordinal) + "';";
                await keyCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var modeCmd = conn.CreateCommand())
            {
                modeCmd.CommandText = "PRAGMA journal_mode;";
                Assert.Equal("delete", (await modeCmd.ExecuteScalarAsync(ct))?.ToString()?.ToLowerInvariant());
            }

            await using (var checkCmd = conn.CreateCommand())
            {
                checkCmd.CommandText = "PRAGMA integrity_check;";
                Assert.Equal("ok", (await checkCmd.ExecuteScalarAsync(ct))?.ToString()?.ToLowerInvariant());
            }
        }
        finally
        {
            SqliteConnection.ClearPool(conn);
            await conn.DisposeAsync();
        }
    }

    private sealed class InMemorySecureStorage : ISecureStorageService
    {
        public ConcurrentDictionary<string, string> Values { get; } = new(StringComparer.Ordinal);
        public Task<string?> GetAsync(string key) => Task.FromResult(Values.TryGetValue(key, out var val) ? val : null);
        public Task SetAsync(string key, string value)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }
        public Task<bool> RemoveAsync(string key) => Task.FromResult(Values.TryRemove(key, out _));
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Aquavelle.Application.Services;
using Aquavelle.Domain.Enums;
using Aquavelle.Infrastructure.Data;
using Aquavelle.Infrastructure.Recovery;
using Aquavelle.Infrastructure.Services;
using Aquavelle.Platform.Desktop.Services;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Platform.Desktop.Storage.Darwin;
using Innvt.Framework.Profile.Desktop.Storage;
using Microsoft.Data.Sqlite;

namespace Aquavelle.Infrastructure.Tests.Services;

public sealed class R799_R800_ProfileLifecycleAndRecoveryFenceTests
{
    private static class NativeLibC
    {
        [DllImport("/usr/lib/libSystem.B.dylib", SetLastError = true)]
        internal static extern IntPtr realpath(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string fileName,
            IntPtr resolvedName);

        [DllImport("/usr/lib/libSystem.B.dylib")]
        internal static extern void free(IntPtr ptr);
    }

    private static string ResolveRealPath(string rawPath)
    {
        var ptr = NativeLibC.realpath(rawPath, IntPtr.Zero);
        if (ptr == IntPtr.Zero)
            throw new IOException($"realpath failed for '{rawPath}' with errno={Marshal.GetLastPInvokeError()}.");
        try
        {
            return Marshal.PtrToStringUTF8(ptr)
                ?? throw new IOException("realpath returned invalid UTF-8.");
        }
        finally
        {
            NativeLibC.free(ptr);
        }
    }

    private static string CreatePrivateTempDirectory(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        if (OperatingSystem.IsMacOS())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return ResolveRealPath(path);
    }

    private static void EnsurePrivateDirectoryHierarchy(string rootDirectory, string targetDirectory)
    {
        Directory.CreateDirectory(targetDirectory);
        if (!OperatingSystem.IsMacOS())
            return;

        var current = new DirectoryInfo(targetDirectory);
        var normalizedRoot = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar);
        while (current is not null)
        {
            var full = Path.GetFullPath(current.FullName).TrimEnd(Path.DirectorySeparatorChar);
            File.SetUnixFileMode(full, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (string.Equals(full, normalizedRoot, StringComparison.Ordinal))
                break;
            current = current.Parent;
        }
    }

    private static DarwinFrameUse? CaptureDarwinFrameHead() =>
        (DarwinFrameUse?)typeof(DarwinFrameUse)
            .GetMethod("CaptureOriginalHead", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, null);

    private static async Task CreateSeededV1DatabaseAsync(LocalStorageIdentity identity, string displayName)
    {
        await using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = identity.DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());
        await conn.OpenAsync();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE "app_profiles" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_app_profiles" PRIMARY KEY,
                "DisplayName" TEXT NOT NULL,
                "PreferredCurrency" TEXT NOT NULL,
                "CreatedAtUtc" TEXT NOT NULL
            );
            INSERT INTO "app_profiles" ("Id", "DisplayName", "PreferredCurrency", "CreatedAtUtc")
            VALUES ('11111111-1111-1111-1111-111111111111', $displayName, 'INR', '2026-01-01T00:00:00Z');
            PRAGMA user_version = 1;
            """;
        cmd.Parameters.AddWithValue("$displayName", displayName);
        await cmd.ExecuteNonQueryAsync();
        SqliteConnection.ClearAllPools();
    }

    private static void DeleteDirectoryQuietly(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return;
        try { Directory.Delete(path, recursive: true); }
        catch { }
    }

    [Fact]
    public async Task R800_TransitionToMutableLifecycle_MigratesUnderSameLeaseRunsCooperatingWritersAndReleasesCleanly()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        Assert.Null(CaptureDarwinFrameHead());
        var tempRoot = CreatePrivateTempDirectory("aq-w18-r800");
        try
        {
            var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "w18-r800-life");
            EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
            EnsurePrivateDirectoryHierarchy(tempRoot, identity.ConnectedDraftsDirectory);
            await CreateSeededV1DatabaseAsync(identity, "Wave18 Lifecycle Owner");

            ulong capturedBindingVersion;
            using (var session = DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                       identity,
                       AppContext.BaseDirectory,
                       tempRoot))
            {
                Assert.NotNull(session);
                Assert.Equal(StartupDisposition.UpgradeRequiresVerifiedBaseline, session!.ObservedStartupDisposition);
                Assert.False(session.IsMutableLifecycleActive);
                capturedBindingVersion = session.BindingVersion;

                var migratedVersion = await session.TransitionToMutableLifecycleAsync(identity);
                Assert.Equal(3, migratedVersion);
                Assert.True(session.IsMutableLifecycleActive);
                Assert.Equal(3, session.CurrentSchemaVersion);

                // Concurrent admission on the SAME active lease MUST fail closed without releasing the lease.
                Assert.Throws<ProcessProfileLeaseUnavailableException>(() =>
                    DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(identity, AppContext.BaseDirectory, tempRoot));

                // Same CooperatingProfileWriterRegistry runs DB + file create/replace/delete under the active lease.
                await session.ExecuteCooperatingWriteAsync(0, new object(), async () =>
                {
                    var dbFactory = new LocalDatabaseFactory(identity.DatabasePath, useEncryption: false, keyProvider: null);
                    var workspace = new LocalWorkspaceService(dbFactory);
                    var project = await workspace.SaveProjectAsync(null, "Wave 18 Basin", "Mutable lifecycle write");
                    await workspace.SaveEntryAsync(null, project.Id, WorkspaceEntryKind.Note, "Sampling log", "Dissolved oxygen 7.1 mg/L", false);
                });

                await session.ExecuteCooperatingWriteAsync(1, new object(), async () =>
                {
                    await File.WriteAllTextAsync(identity.LanguagePreferencesPath, "{\"content\":\"en\"}", Encoding.UTF8);
                    var sha1 = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(identity.LanguagePreferencesPath)));
                    session.RecordFileTransition("language.json", "created", sha1);

                    await File.WriteAllTextAsync(identity.LanguagePreferencesPath, "{\"content\":\"ta\"}", Encoding.UTF8);
                    var sha2 = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(identity.LanguagePreferencesPath)));
                    session.RecordFileTransition("language.json", "replaced", sha2);

                    var draftPath = Path.Combine(identity.ConnectedDraftsDirectory, "sample.draft");
                    await File.WriteAllTextAsync(draftPath, "{}", Encoding.UTF8);
                    session.RecordFileTransition("connected-drafts/sample.draft", "created");
                    File.Delete(draftPath);
                    session.RecordFileTransition("connected-drafts/sample.draft", "deleted");
                });

                var preRotationEpoch = 1L;
                var rotEpoch = session.RecordCredentialRotation("cloud-session.v1.primary", "rot-v2");
                var delCredEpoch = session.RecordIntentionalDeletion("cloud-session.v1.primary", isDraftKey: false);
                var delDraftEpoch = session.RecordIntentionalDeletion("cloud-drafts.v1.partition", isDraftKey: true);
                session.RecordUnknownRemoteEffect("community.message.send", "connection lost after dispatch");

                Assert.False(session.RecoveryFence.CanApplyMetadataForKey("cloud-session.v1.primary", preRotationEpoch));
                Assert.False(session.RecoveryFence.CanApplyMetadataForKey("cloud-session.v1.primary", rotEpoch));
                Assert.True(delCredEpoch > rotEpoch);
                Assert.False(session.RecoveryFence.CanApplyMetadataForKey("cloud-drafts.v1.partition", delDraftEpoch));
                Assert.True(session.RecoveryFence.HasUnknownRemoteEffects);
            }

            SqliteConnection.ClearAllPools();
            Assert.Null(CaptureDarwinFrameHead());

            // Lease is cleanly released: next open succeeds under CurrentSchemaNoMigration and sees migrated project.
            using (var reopened = DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                       identity,
                       AppContext.BaseDirectory,
                       tempRoot))
            {
                Assert.NotNull(reopened);
                Assert.Equal(StartupDisposition.CurrentSchemaNoMigration, reopened!.ObservedStartupDisposition);
                Assert.NotEqual(0UL, capturedBindingVersion);
                var reopenedVersion = await reopened.TransitionToMutableLifecycleAsync(identity);
                Assert.Equal(3, reopenedVersion);

                var dbFactory = new LocalDatabaseFactory(identity.DatabasePath, useEncryption: false, keyProvider: null);
                var projects = await new LocalWorkspaceService(dbFactory).GetProjectsAsync();
                Assert.Equal("Wave 18 Basin", Assert.Single(projects).Title);
            }
            SqliteConnection.ClearAllPools();
            Assert.Null(CaptureDarwinFrameHead());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDirectoryQuietly(tempRoot);
            Assert.Null(CaptureDarwinFrameHead());
        }
    }

    [Fact]
    public async Task R799_ProfileRecoveryMetadataFence_RoundTripsRejectsSecretsFencesStaleBaselineAndPreservesAqvback1()
    {
        var tempDir = CreatePrivateTempDirectory("aq-w18-r799");
        try
        {
            var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempDir, "w18-r799-fence");
            EnsurePrivateDirectoryHierarchy(tempDir, identity.DataDirectory);

            var dbFactory = new LocalDatabaseFactory(identity.DatabasePath, useEncryption: false, keyProvider: null);
            await new DatabaseInitializationService(dbFactory).InitializeAsync();
            await new LocalProfileService(dbFactory).SaveAsync("Protected Archive Owner", Currency.INR);
            var workspace = new LocalWorkspaceService(dbFactory);
            await workspace.SaveProjectAsync(null, "Protected Archive Project", "AQVBACK1 check");

            var fence = new ProfileRecoveryMetadataFence(42UL, identity.CredentialService, initialSchemaUserVersion: 1);
            Assert.True(fence.ColdBaselineRetained);
            Assert.True(fence.PortableArchiveScopePreserved);

            var migEpoch = fence.RecordSchemaMigrationCommitted(1, 3);
            var fileEpoch = fence.RecordStoreFileTransition("presentation.json", "replaced", new string('a', 64));
            var credRotEpoch = fence.RecordCredentialRotation("cloud-session.v1.k1", "rev-2");
            var draftDelEpoch = fence.RecordIntentionalSignOutOrDeletion("cloud-drafts.v1.d1", isDraftKey: true);
            var unknownEpoch = fence.RecordUnknownRemoteEffect("listing.save", "timeout before reply");

            Assert.True(migEpoch > 1 && fileEpoch > migEpoch && credRotEpoch > fileEpoch && draftDelEpoch > credRotEpoch && unknownEpoch > draftDelEpoch);
            Assert.True(fence.HasUnknownRemoteEffects);
            Assert.False(fence.CanApplyMetadataForKey("cloud-session.v1.k1", 1));
            Assert.False(fence.CanApplyMetadataForKey("cloud-session.v1.k1", credRotEpoch));
            Assert.True(fence.CanApplyMetadataForKey("cloud-session.v1.k1", credRotEpoch + 1));
            Assert.False(fence.CanApplyMetadataForKey("cloud-drafts.v1.d1", draftDelEpoch));

            // Secrets must never enter fence metadata.
            Assert.Throws<ArgumentException>(() => fence.RecordCredentialRotation("access_token", "tok"));
            Assert.Throws<ArgumentException>(() => fence.RecordUnknownRemoteEffect("auth", "Bearer secret-jwt"));

            var snapshot = fence.CaptureSnapshot();
            var serialized = ProfileRecoveryMetadataFence.Serialize(snapshot);
            Assert.DoesNotContain("access_token", serialized, StringComparison.OrdinalIgnoreCase);
            var roundTripped = ProfileRecoveryMetadataFence.Deserialize(serialized);
            Assert.Equal(snapshot.Format, roundTripped.Format);
            Assert.Equal(snapshot.CurrentEpoch, roundTripped.CurrentEpoch);
            Assert.Equal(snapshot.Entries.Count, roundTripped.Entries.Count);
            Assert.True(roundTripped.ColdBaselineRetained);
            Assert.True(roundTripped.PortableArchiveScopePreserved);
            Assert.Contains(roundTripped.Entries, e => e.PreservesUnknownRemoteEffect && e.LogicalTarget == "listing.save");

            // Existing AQVBACK1 portable archive scope remains completely preserved.
            var archiveService = new WorkspaceArchiveService(dbFactory);
            await using var ms = new MemoryStream();
            await archiveService.ExportAsync(ms, "correct-horse-battery-staple-12");
            ms.Position = 0;
            var preview = await archiveService.PreviewRestoreAsync(ms, "correct-horse-battery-staple-12");
            Assert.Equal(1, preview.ProjectCount);
            Assert.Equal("Protected Archive Project", Assert.Single(preview.Archive.Projects).Title);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDirectoryQuietly(tempDir);
        }
    }
}

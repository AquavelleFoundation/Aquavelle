// SPDX-License-Identifier: MPL-2.0

using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Recovery;
using Aquavelle.Application.Services;
using Aquavelle.Domain.Enums;
using Aquavelle.Infrastructure.Data;
using Aquavelle.Infrastructure.Recovery;
using Aquavelle.Infrastructure.Services;
using Aquavelle.Platform.Desktop;
using Aquavelle.Platform.Desktop.Services;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Abstractions.Security;
using Innvt.Framework.Abstractions.Transport;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Core.Recovery;
using Innvt.Framework.Platform.Desktop.Storage.Darwin;
using Innvt.Framework.Profile.Desktop.Storage;
using Microsoft.Data.Sqlite;

namespace Aquavelle.Infrastructure.Tests.Services;

public sealed class DarwinProfileNativeSupplierIntegrationTests
{
    private const long ExpectedRootManifestLength = 12_449L;
    private const long ExpectedPerRidManifestLength = 3_889L;
    private const long ExpectedDarwinBinaryLength = 59_120L;
    private const string ExpectedDarwinBinarySha256 =
        "8ad177d77bcb1423b12a2b9af5d5dfd16919e918f0fc7d110b77188001f6bec1";
    private const string ExpectedRootManifestSha256Prefix = "e182297b";
    private const string ExpectedRootManifestSha256 =
        "e182297bc8e9d652f90b46821fddbcd436820665b38d355609ce98eadbeb6833";
    private const string ExpectedPerRidManifestSha256Prefix = "3fcbb751";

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

    private static string ComputeSha256Hex(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string ResolvePython3() =>
        File.Exists("/usr/bin/python3") ? "/usr/bin/python3" : "python3";

    private static int ProbeChildFlockNonBlocking(string filePath)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ResolvePython3(),
            ArgumentList =
            {
                "-B", "-c",
                "import fcntl, sys\nfd = open(sys.argv[1], 'rb')\ntry:\n    fcntl.flock(fd.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)\n    fcntl.flock(fd.fileno(), fcntl.LOCK_UN)\nexcept BlockingIOError:\n    sys.exit(42)\nfinally:\n    fd.close()\n",
                filePath
            },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        psi.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to invoke python3.");
        proc.WaitForExit();
        return proc.ExitCode;
    }

    private static void DeleteDirectoryQuietly(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return;
        try { Directory.Delete(path, recursive: true); }
        catch { }
    }

    [Fact]
    public void Staged_ProfileNativeArtifacts_And_TryResolveVerifiedImagePath_ResolveExpectedDarwinImage_And_RejectInvalid()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        var baseDir = AppContext.BaseDirectory;
        var rootManifestPath = Path.Combine(baseDir, "runtimes", "profile-native-manifest.json");
        var perRidManifestPath = Path.Combine(baseDir, "runtimes", "osx-arm64", "profile-native-manifest.json");
        var stagedBinaryPath = Path.Combine(baseDir, "runtimes", "osx-arm64", "native", "libinnvt_profile_darwin.dylib");

        Assert.True(File.Exists(rootManifestPath), $"Missing staged root manifest at '{rootManifestPath}'.");
        Assert.True(File.Exists(perRidManifestPath), $"Missing staged per-RID manifest at '{perRidManifestPath}'.");
        Assert.True(File.Exists(stagedBinaryPath), $"Missing staged native binary at '{stagedBinaryPath}'.");

        Assert.Equal(ExpectedRootManifestLength, new FileInfo(rootManifestPath).Length);
        Assert.Equal(ExpectedPerRidManifestLength, new FileInfo(perRidManifestPath).Length);
        Assert.StartsWith(ExpectedRootManifestSha256Prefix, ComputeSha256Hex(rootManifestPath), StringComparison.Ordinal);
        Assert.Equal(ExpectedRootManifestSha256, ComputeSha256Hex(rootManifestPath));
        Assert.StartsWith(ExpectedPerRidManifestSha256Prefix, ComputeSha256Hex(perRidManifestPath), StringComparison.Ordinal);
        Assert.Equal(ExpectedDarwinBinaryLength, new FileInfo(stagedBinaryPath).Length);
        Assert.Equal(ExpectedDarwinBinarySha256, ComputeSha256Hex(stagedBinaryPath));

        Assert.True(
            DarwinProfileNativeSupplier.TryResolveVerifiedImagePath(
                baseDir,
                out var supplierImagePath,
                out var supplierManifest,
                out var supplierError),
            supplierError);
        Assert.Null(supplierError);
        Assert.NotNull(supplierManifest);
        Assert.Equal("osx-arm64", supplierManifest.Rid);
        Assert.Equal(1u, supplierManifest.AbiVersion);
        Assert.Equal(ExpectedDarwinBinarySha256, supplierManifest.LibrarySha256);
        Assert.Equal(34, supplierManifest.ExportedSymbols.Count);
        Assert.Equal(ResolveRealPath(stagedBinaryPath), ResolveRealPath(supplierImagePath));

        Assert.True(
            DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                baseDir,
                out var admittedImagePath,
                out var admittedManifest,
                out var admittedError),
            admittedError);
        Assert.Null(admittedError);
        Assert.NotNull(admittedManifest);
        Assert.Equal(supplierImagePath, admittedImagePath);

        Assert.False(
            DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                "runtimes",
                out var relPath,
                out var relManifest,
                out var relError));
        Assert.Null(relPath);
        Assert.Null(relManifest);
        Assert.NotNull(relError);

        var tempRoot = CreatePrivateTempDirectory("aq-profile-stage-neg");
        try
        {
            var tamperedRoot = Path.Combine(tempRoot, "tampered");
            var tamperedRidDir = Path.Combine(tamperedRoot, "osx-arm64");
            Directory.CreateDirectory(tamperedRidDir);
            File.Copy(perRidManifestPath, Path.Combine(tamperedRidDir, "profile-native-manifest.json"));
            var tamperedBytes = File.ReadAllBytes(stagedBinaryPath);
            tamperedBytes[^1] ^= 0xFF;
            File.WriteAllBytes(Path.Combine(tamperedRidDir, "libinnvt_profile_darwin.dylib"), tamperedBytes);

            Assert.False(
                DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                    tamperedRoot,
                    out var tamperedPath,
                    out var tamperedManifest,
                    out var tamperedError));
            Assert.Null(tamperedPath);
            Assert.Null(tamperedManifest);
            Assert.Contains("SHA-256", tamperedError, StringComparison.OrdinalIgnoreCase);

            var symlinkLeafRoot = Path.Combine(tempRoot, "symlink-leaf");
            var symlinkLeafRidDir = Path.Combine(symlinkLeafRoot, "osx-arm64");
            Directory.CreateDirectory(symlinkLeafRidDir);
            File.Copy(perRidManifestPath, Path.Combine(symlinkLeafRidDir, "profile-native-manifest.json"));
            File.CreateSymbolicLink(
                Path.Combine(symlinkLeafRidDir, "libinnvt_profile_darwin.dylib"),
                stagedBinaryPath);

            Assert.False(
                DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                    symlinkLeafRoot,
                    out var symLeafPath,
                    out var symLeafManifest,
                    out var symLeafError));
            Assert.Null(symLeafPath);
            Assert.Null(symLeafManifest);
            Assert.Contains("symlink", symLeafError, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteDirectoryQuietly(tempRoot);
        }
    }

    [Fact]
    public void DarwinProfileNativeAdmission_With_ProcessProfileLeaseProvider_Enforces_ExclusiveFlock_And_FailClosedNullBinding()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        var realTempDir = CreatePrivateTempDirectory("aq-darwin-lease");
        try
        {
            var sentinelPath = Path.Combine(realTempDir, "profile.lock");
            Assert.False(File.Exists(sentinelPath));

            var nullBindingEx = Assert.Throws<ProcessProfileLeaseUnavailableException>(
                () => new ProcessProfileLeaseProvider(null).Acquire(sentinelPath));
            Assert.Equal(ProcessProfileLeaseUnavailableReason.LockingUnverified, nullBindingEx.Reason);

            using (var initialSession = DarwinProfileNativeAdmission.AcquireExclusive(
                       AppContext.BaseDirectory,
                       realTempDir,
                       "profile.lock",
                       anchorOwner: DarwinOwnerSelection.RootOnly,
                       sentinelIntent: DarwinEntryIntent.ExplicitExclusiveCreate))
            {
                Assert.True(File.Exists(sentinelPath));
                Assert.Equal(42, ProbeChildFlockNonBlocking(sentinelPath));
            }
            Assert.Equal(0, ProbeChildFlockNonBlocking(sentinelPath));

            var holderPsi = new ProcessStartInfo
            {
                FileName = ResolvePython3(),
                ArgumentList =
                {
                    "-B", "-u", "-c",
                    "import fcntl, sys, time\nfd = open(sys.argv[1], 'r+b')\nfcntl.flock(fd.fileno(), fcntl.LOCK_EX)\nprint('LOCKED', flush=True)\ntime.sleep(30)\n",
                    sentinelPath
                },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            holderPsi.Environment["PYTHONDONTWRITEBYTECODE"] = "1";

            using var holderProc = Process.Start(holderPsi)
                ?? throw new InvalidOperationException("Failed to launch flock holder process.");
            try
            {
                var line = holderProc.StandardOutput.ReadLine();
                if (!string.Equals(line, "LOCKED", StringComparison.Ordinal))
                    Assert.Fail($"Expected LOCKED from python3 lock holder, got '{line}'. Err: {holderProc.StandardError.ReadToEnd()}");

                var contendedEx = Assert.Throws<ProcessProfileLeaseUnavailableException>(
                    () => DarwinProfileNativeAdmission.AcquireExclusive(
                        AppContext.BaseDirectory,
                        realTempDir,
                        "profile.lock",
                        anchorOwner: DarwinOwnerSelection.RootOnly,
                        sentinelIntent: DarwinEntryIntent.ExistingOnly));
                Assert.Equal(ProcessProfileLeaseUnavailableReason.AlreadyOwned, contendedEx.Reason);
            }
            finally
            {
                try { holderProc.Kill(entireProcessTree: true); } catch { }
                try { holderProc.WaitForExit(); } catch { }
            }

            Assert.True(
                DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                    AppContext.BaseDirectory,
                    out var verifiedImagePath,
                    out _,
                    out var resolveError),
                resolveError);

            var frame = DarwinProfileNativeAdmission.CreateAndBindProfileFrame(
                verifiedImagePath,
                new object(),
                realTempDir,
                "profile.lock",
                DarwinOwnerSelection.RootOnly,
                DarwinEntryIntent.ExistingOnly,
                ReadOnlySpan<DarwinEntrySelection>.Empty,
                out _,
                out var segmentCount);

            frame.ConstructOriginalGraphOnce();
            frame.PrepareStorageOnce();
            frame.InspectAcquireOnce();
            Assert.Equal(DarwinProfileObservation.FitsSelectedRosterObservations, frame.ReadReceivedResultOnce());

            using (var reacquired = DarwinProfileNativeAdmission.AcquireLeaseFromPreparedFrame(frame, sentinelPath))
            {
                Assert.Equal(42, ProbeChildFlockNonBlocking(sentinelPath));
            }
            Assert.Equal(0, ProbeChildFlockNonBlocking(sentinelPath));
            DarwinProfileNativeAdmission.RetireFrameCleanly(frame, segmentCount);
        }
        finally
        {
            DeleteDirectoryQuietly(realTempDir);
        }
    }

    [Fact]
    public void LocalStorageIdentity_Default_And_ForDevelopment_Maintain_Disjoint_Sentinels_Databases_And_Drafts()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        var prodDefault = LocalStorageIdentity.Default;
        var prodAlpha = LocalStorageIdentity.ForDevelopment("Pond-Lab");
        var prodBeta = LocalStorageIdentity.ForDevelopment("Meadow-Lab");

        Assert.Equal(
            Path.Combine(prodDefault.DataDirectory, "development", "pond-lab"),
            prodAlpha.DataDirectory);
        Assert.Equal(
            Path.Combine(prodDefault.DataDirectory, "development", "meadow-lab"),
            prodBeta.DataDirectory);
        Assert.NotEqual(prodDefault.DatabasePath, prodAlpha.DatabasePath);
        Assert.NotEqual(prodAlpha.DatabasePath, prodBeta.DatabasePath);
        Assert.NotEqual(prodDefault.ConnectedDraftsDirectory, prodAlpha.ConnectedDraftsDirectory);
        Assert.NotEqual(prodAlpha.ConnectedDraftsDirectory, prodBeta.ConnectedDraftsDirectory);
        Assert.NotEqual(prodDefault.CloudCredentialsDirectory, prodAlpha.CloudCredentialsDirectory);
        Assert.NotEqual(prodDefault.CredentialService, prodAlpha.CredentialService);
        Assert.NotEqual(prodAlpha.CredentialService, prodBeta.CredentialService);

        var tempRoot = CreatePrivateTempDirectory("aq-r702-root");

        try
        {
            var defaultIdentity = LocalStorageIdentity.DefaultAtRoot(tempRoot);
            var devAlpha = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "Pond-Lab");
            var devBeta = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "Meadow-Lab");

            Assert.StartsWith(tempRoot, defaultIdentity.DataDirectory, StringComparison.Ordinal);
            Assert.StartsWith(tempRoot, devAlpha.DataDirectory, StringComparison.Ordinal);
            Assert.StartsWith(tempRoot, devBeta.DataDirectory, StringComparison.Ordinal);

            Assert.NotEqual(defaultIdentity.DataDirectory, devAlpha.DataDirectory);
            Assert.NotEqual(defaultIdentity.DataDirectory, devBeta.DataDirectory);
            Assert.NotEqual(devAlpha.DataDirectory, devBeta.DataDirectory);

            Assert.NotEqual(defaultIdentity.DatabasePath, devAlpha.DatabasePath);
            Assert.NotEqual(devAlpha.DatabasePath, devBeta.DatabasePath);
            Assert.NotEqual(defaultIdentity.ConnectedDraftsDirectory, devAlpha.ConnectedDraftsDirectory);
            Assert.NotEqual(devAlpha.ConnectedDraftsDirectory, devBeta.ConnectedDraftsDirectory);
            Assert.NotEqual(defaultIdentity.CredentialService, devAlpha.CredentialService);
            Assert.NotEqual(devAlpha.CredentialService, devBeta.CredentialService);

            var identities = new[] { defaultIdentity, devAlpha, devBeta };
            var realProfileDirs = new string[identities.Length];
            for (var i = 0; i < identities.Length; i++)
            {
                EnsurePrivateDirectoryHierarchy(tempRoot, identities[i].DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, identities[i].ConnectedDraftsDirectory);
                realProfileDirs[i] = ResolveRealPath(identities[i].DataDirectory);
                File.WriteAllBytes(identities[i].DatabasePath, []);
            }

            var alphaDraftMarker = Path.Combine(devAlpha.ConnectedDraftsDirectory, "draft-alpha.json");
            File.WriteAllText(alphaDraftMarker, "{\"profile\":\"pond-lab\"}");
            Assert.True(File.Exists(alphaDraftMarker));
            Assert.False(File.Exists(Path.Combine(defaultIdentity.ConnectedDraftsDirectory, "draft-alpha.json")));
            Assert.False(File.Exists(Path.Combine(devBeta.ConnectedDraftsDirectory, "draft-alpha.json")));

            using var defaultSession = DarwinProfileNativeAdmission.AcquireExclusive(
                AppContext.BaseDirectory,
                realProfileDirs[0],
                "profile.lock",
                anchorOwner: DarwinOwnerSelection.RootOnly,
                sentinelIntent: DarwinEntryIntent.ExplicitExclusiveCreate);
            var alphaSession = DarwinProfileNativeAdmission.AcquireExclusive(
                AppContext.BaseDirectory,
                realProfileDirs[1],
                "profile.lock",
                anchorOwner: DarwinOwnerSelection.RootOnly,
                sentinelIntent: DarwinEntryIntent.ExplicitExclusiveCreate);
            using var betaSession = DarwinProfileNativeAdmission.AcquireExclusive(
                AppContext.BaseDirectory,
                realProfileDirs[2],
                "profile.lock",
                anchorOwner: DarwinOwnerSelection.RootOnly,
                sentinelIntent: DarwinEntryIntent.ExplicitExclusiveCreate);

            try
            {
                Assert.Equal(42, ProbeChildFlockNonBlocking(defaultSession.SentinelPath));
                Assert.Equal(42, ProbeChildFlockNonBlocking(alphaSession.SentinelPath));
                Assert.Equal(42, ProbeChildFlockNonBlocking(betaSession.SentinelPath));

                var betaContended = Assert.Throws<ProcessProfileLeaseUnavailableException>(
                    () => DarwinProfileNativeAdmission.AcquireExclusive(
                        AppContext.BaseDirectory,
                        realProfileDirs[2],
                        "profile.lock",
                        anchorOwner: DarwinOwnerSelection.RootOnly,
                        sentinelIntent: DarwinEntryIntent.ExistingOnly));
                Assert.Equal(ProcessProfileLeaseUnavailableReason.AlreadyOwned, betaContended.Reason);

                alphaSession.Dispose();
                Assert.Equal(0, ProbeChildFlockNonBlocking(alphaSession.SentinelPath));
                Assert.Equal(42, ProbeChildFlockNonBlocking(defaultSession.SentinelPath));
                Assert.Equal(42, ProbeChildFlockNonBlocking(betaSession.SentinelPath));

                using var reacquiredAlpha = DarwinProfileNativeAdmission.AcquireExclusive(
                    AppContext.BaseDirectory,
                    realProfileDirs[1],
                    "profile.lock",
                    anchorOwner: DarwinOwnerSelection.RootOnly,
                    sentinelIntent: DarwinEntryIntent.ExistingOnly);
                Assert.Equal(42, ProbeChildFlockNonBlocking(reacquiredAlpha.SentinelPath));
            }
            finally
            {
                alphaSession.Dispose();
            }
        }
        finally
        {
            DeleteDirectoryQuietly(tempRoot);
        }
    }

    [Fact]
    public async Task LocalOriginalProfileSqlScope_And_DesktopExistingProfileCallFrame_Validate_Capture_And_RetireCleanly()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        var tempRoot = CreatePrivateTempDirectory("aq-r940-root");

        try
        {
            var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "sql-scope-r940");
            Assert.StartsWith(tempRoot, identity.DataDirectory, StringComparison.Ordinal);

            EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
            var baselineOutDir = Path.Combine(identity.DataDirectory, "baseline-out");
            EnsurePrivateDirectoryHierarchy(tempRoot, baselineOutDir);

            var realProfileDir = ResolveRealPath(identity.DataDirectory);
            Assert.Equal(realProfileDir, identity.DataDirectory);

            var dbFactory = new LocalDatabaseFactory(identity.DatabasePath, useEncryption: false, keyProvider: null);
            var initializer = new DatabaseInitializationService(dbFactory);
            await initializer.InitializeAsync();
            SqliteConnection.ClearAllPools();

            Assert.True(File.Exists(identity.DatabasePath));
            using (DarwinProfileNativeAdmission.AcquireExclusive(
                       AppContext.BaseDirectory,
                       realProfileDir,
                       "profile.lock",
                       anchorOwner: DarwinOwnerSelection.RootOnly,
                       sentinelIntent: DarwinEntryIntent.ExplicitExclusiveCreate))
            {
            }

            var sentinelPath = Path.Combine(realProfileDir, "profile.lock");
            Assert.True(File.Exists(sentinelPath));

            // Confirm the initialized unencrypted schema v3 database satisfies non-migrating observation.
            var readOnlyConnString = new SqliteConnectionStringBuilder
            {
                DataSource = identity.DatabasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString();
            await using (var probeConn = new SqliteConnection(readOnlyConnString))
            {
                await probeConn.OpenAsync();
                await using var probeTx = probeConn.BeginTransaction(deferred: true);
                var directDisposition = LocalDatabaseSchemaObserver.ObserveOriginalExistingProfile(probeConn, probeTx);
                Assert.Equal(StartupDisposition.CurrentSchemaNoMigration, directDisposition);
                await probeTx.RollbackAsync();
            }
            SqliteConnection.ClearAllPools();

            Assert.True(
                DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                    AppContext.BaseDirectory,
                    out var verifiedImagePath,
                    out _,
                    out var resolveError),
                resolveError);

            var baselineLimits = new OriginalBaselineLimits(
                maximumDirectoryRows: 16,
                maximumContributions: 1,
                maximumOriginalTasks: 4,
                maximumResultReaders: 2,
                maximumErrorPairs: 16,
                chunkBytes: 4096);
            var discoveryLimits = new OriginalBaselineDiscoveryLimits(
                directories: 0,
                files: 0,
                depth: 1,
                rowsPerDirectory: 16,
                totalRowsPerPass: 16,
                pathBytes: 128,
                references: 1,
                contributions: 1,
                outputs: 2,
                rules: 0,
                patternBytes: 1,
                capturedTokensPerRule: 0,
                binderRosterReadCalls: 4);
            var sqlBudget = new LocalOriginalProfileSqlBudget(
                baselineLimits,
                discoveryLimits,
                actualMaximumProtectedProviderChecks: 4,
                actualMaximumIndependentSchemaObservations: 1);

            var dbMemberOwner = new object();
            var dbMemberRef = new object();
            var dbMember = new OriginalBaselineStorageMember(
                dbMemberOwner,
                dbMemberRef,
                Path.GetFileName(identity.DatabasePath),
                OriginalBaselineMemberKind.CurrentData,
                OriginalBaselineAbsencePolicy.RefuseMissing,
                outputSlot: 0);

            await using var provider = new DesktopSecureStorageService(identity);
            var providerOwner = new object();
            var instance = new object();

            Assert.Throws<ArgumentException>(() => new LocalOriginalProfileSqlScope(
                identity, instance, 0UL, providerOwner, provider, dbMember, sqlBudget));
            Assert.Throws<ArgumentException>(() => new LocalOriginalProfileSqlScope(
                identity, instance, 1UL, providerOwner, provider,
                new OriginalBaselineStorageMember(
                    dbMemberOwner,
                    dbMemberRef,
                    "wrong-db.db",
                    OriginalBaselineMemberKind.CurrentData,
                    OriginalBaselineAbsencePolicy.RefuseMissing,
                    outputSlot: 0),
                sqlBudget));

            // Subcase A: ConstructOnce + unstarted ReturnOnceAsync aborts safely without SQL Open.
            await RunUnstartedAbortSubcaseAsync(
                identity,
                realProfileDir,
                sentinelPath,
                verifiedImagePath,
                provider,
                providerOwner,
                dbMember,
                baselineLimits,
                discoveryLimits,
                sqlBudget);

            // Subcase B: ConstructOnce + CaptureOnceAsync drives real ReadOnly SqliteConnection + cleanup.
            await RunCaptureAndCleanupSubcaseAsync(
                identity,
                realProfileDir,
                sentinelPath,
                verifiedImagePath,
                provider,
                providerOwner,
                dbMember,
                baselineLimits,
                discoveryLimits,
                sqlBudget);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDirectoryQuietly(tempRoot);
        }
    }

    private static async Task RunUnstartedAbortSubcaseAsync(
        LocalStorageIdentity identity,
        string realProfileDir,
        string sentinelPath,
        string verifiedImagePath,
        DesktopSecureStorageService provider,
        object providerOwner,
        OriginalBaselineStorageMember dbMember,
        OriginalBaselineLimits baselineLimits,
        OriginalBaselineDiscoveryLimits discoveryLimits,
        LocalOriginalProfileSqlBudget sqlBudget)
    {
        var instance = new object();
        var sqlScope = new LocalOriginalProfileSqlScope(
            identity, instance, 1UL, providerOwner, provider, dbMember, sqlBudget);
        var domainPolicy = new TestColdProfileDomainPolicy(sqlScope);
        var continuation = new TestContinuingChildInputs();
        var providerScope = new TestContinuingProviderScope();

        using var providerGate = new SemaphoreSlim(1, 1);
        using var writerGate = new SemaphoreSlim(1, 1);
        var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

        var options = BuildContinuingUnkeyedOptions(
            identity,
            instance,
            provider,
            providerOwner,
            providerGate,
            providerScope,
            continuation,
            dbMember,
            realProfileDir,
            sentinelPath,
            verifiedImagePath,
            baselineLimits,
            discoveryLimits);

        var frame = new DesktopExistingProfileCallFrame(options, sqlScope, domainPolicy, writers, provider);
        try
        {
            frame.ConstructOnce();
            Assert.NotNull(frame.Construction);
            Assert.Same(frame.Construction, sqlScope.OriginalOwnerFrame);
            Assert.False(sqlScope.OriginalConnectionConstructionEntered);

            await Assert.ThrowsAsync<InvalidOperationException>(() => frame.ReturnOnceAsync());
            if (frame.LifecycleFullTask is { } lifecycleTask)
                await Assert.ThrowsAsync<InvalidOperationException>(() => lifecycleTask);

            Assert.False(sqlScope.OriginalConnectionConstructionEntered);
            Assert.False(sqlScope.OriginalOpenEntered);
        }
        finally
        {
            continuation.Complete();
        }
    }

    private static async Task RunCaptureAndCleanupSubcaseAsync(
        LocalStorageIdentity identity,
        string realProfileDir,
        string sentinelPath,
        string verifiedImagePath,
        DesktopSecureStorageService provider,
        object providerOwner,
        OriginalBaselineStorageMember dbMember,
        OriginalBaselineLimits baselineLimits,
        OriginalBaselineDiscoveryLimits discoveryLimits,
        LocalOriginalProfileSqlBudget sqlBudget)
    {
        var instance = new object();
        var sqlScope = new LocalOriginalProfileSqlScope(
            identity, instance, 2UL, providerOwner, provider, dbMember, sqlBudget);
        var domainPolicy = new TestColdProfileDomainPolicy(sqlScope);
        var continuation = new TestContinuingChildInputs();
        var providerScope = new TestContinuingProviderScope();

        using var providerGate = new SemaphoreSlim(1, 1);
        using var writerGate = new SemaphoreSlim(1, 1);
        var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

        var options = BuildContinuingUnkeyedOptions(
            identity,
            instance,
            provider,
            providerOwner,
            providerGate,
            providerScope,
            continuation,
            dbMember,
            realProfileDir,
            sentinelPath,
            verifiedImagePath,
            baselineLimits,
            discoveryLimits,
            bindingVersion: 2UL);

        var frame = new DesktopExistingProfileCallFrame(options, sqlScope, domainPolicy, writers, provider);
        try
        {
            frame.ConstructOnce();
            Assert.NotNull(frame.Construction);
            Assert.Same(frame.Construction, sqlScope.OriginalOwnerFrame);

            Exception? captureFailure = null;
            try
            {
                _ = await frame.CaptureOnceAsync();
            }
            catch (Exception error)
            {
                captureFailure = error;
            }

            Assert.Null(captureFailure);
            Assert.True(sqlScope.OriginalConnectionConstructionEntered);
            Assert.True(sqlScope.OriginalConnectionConstructionReturned);
            Assert.True(sqlScope.OriginalOpenEntered);
            Assert.True(sqlScope.OriginalOpenReturned);
            Assert.True(sqlScope.OriginalTransactionConstructionEntered);
            Assert.True(sqlScope.OriginalTransactionConstructionReturned);

            Assert.True(domainPolicy.SchemaObservationCount >= 1);
            Assert.Equal(StartupDisposition.CurrentSchemaNoMigration, domainPolicy.LastObservedStartup);
            Assert.Equal(0, domainPolicy.FailedPartialCleanupInvocations);

            frame.ReceiveOriginalCompletedCaptureOnce();
            Assert.True(frame.CompletedCaptureReceived);
            Assert.Same(provider, frame.CapturedOriginalProvider);
            Assert.Equal(StartupDisposition.CurrentSchemaNoMigration, frame.CapturedOriginalStartup);

            frame.CompleteOriginalBootstrapReturnOnce();
            Assert.True(frame.BootstrapReturned);

            continuation.Complete();
            await frame.ReturnOnceAsync();
            Assert.NotNull(frame.LifecycleFullTask);
            await frame.LifecycleFullTask!;

            Assert.True(sqlScope.OriginalRollbackEntered);
            Assert.True(sqlScope.OriginalRollbackReturned);
            Assert.Null(sqlScope.OriginalRollbackError);
            Assert.True(sqlScope.OriginalTransactionDisposeEntered);
            Assert.True(sqlScope.OriginalTransactionDisposeReturned);
            Assert.Null(sqlScope.OriginalTransactionDisposeError);
            Assert.True(sqlScope.OriginalCloseEntered);
            Assert.True(sqlScope.OriginalCloseReturned);
            Assert.Null(sqlScope.OriginalCloseError);
            Assert.True(sqlScope.OriginalConnectionDisposeEntered);
            Assert.True(sqlScope.OriginalConnectionDisposeReturned);
            Assert.Null(sqlScope.OriginalConnectionDisposeError);
        }
        finally
        {
            continuation.Complete();
            SqliteConnection.ClearAllPools();
        }
    }

    private static DarwinColdProfileConstructionOptions BuildContinuingUnkeyedOptions(
        LocalStorageIdentity identity,
        object instance,
        DesktopSecureStorageService provider,
        object providerOwner,
        SemaphoreSlim providerGate,
        IOriginalContinuingProtectedProviderMutationScope providerScope,
        IOriginalContinuingProfileChildInputs continuationScope,
        OriginalBaselineStorageMember dbMember,
        string realProfileDir,
        string sentinelPath,
        string verifiedImagePath,
        OriginalBaselineLimits baselineLimits,
        OriginalBaselineDiscoveryLimits discoveryLimits,
        ulong bindingVersion = 1UL,
        OriginalBaselineStorageMember[]? fixedMembersOverride = null,
        OriginalBaselineDiscoveryRule[]? rulesOverride = null,
        OriginalBaselineDestinationSelection? destinationOverride = null,
        int maximumStorageMembers = 1,
        int providerOutputSlot = 1,
        IOriginalBaselineProviderPlanBinder? additionalDomainMetadataBinder = null,
        OriginalBaselineCopiedMemberFactsLimits? copiedFactsLimits = null,
        string[]? otherProfileLeaves = null,
        object? hostPolicyOwner = null,
        Action? nativeCallingContextPolicy = null)
    {
        var continuingSelection = new DarwinProtectedProviderContinuingSelection(
            maximumOpenChildren: 1,
            maximumConcurrentPreparations: 1,
            maximumEpochsPerChild: 1,
            maximumConsumersPerChild: 1,
            maximumWorksPerChild: 1,
            maximumReadersPerChild: 1,
            maximumLegsPerCompound: 1,
            maximumParticipantsPerCompound: 1,
            maximumCurrentTargets: 1,
            maximumStatePayloads: 1,
            maximumValueBytes: 1024,
            maximumNameBytes: 128,
            maximumAttributeKeys: 4,
            maximumSearchListEntries: 16,
            maximumIntentBytes: 64,
            maximumCreationApplications: 1,
            maximumCreationDescriptorBytes: 64,
            maximumCreationPathBytes: 128,
            selectedKeychainIndex: 0,
            enableOriginalMigrationHandoff: false);

        var providerSelection = DarwinProtectedProviderSelection.CreateContinuingExactAccountsOnly(
            providerOwner,
            new object(),
            new object(),
            providerGate,
            providerScope,
            identity.CredentialService,
            ["acct-a"],
            [providerOutputSlot],
            maximumRows: 1,
            maximumWorks: 1,
            maximumReaders: 1,
            maximumSearchListEntries: 16,
            maximumValueBytes: 1024,
            maximumStorageMembers: maximumStorageMembers,
            maximumAttributeKeys: 4,
            attributeMask: 14u,
            continuingSelection);

        var roots = DarwinProfileNativeAdmission.CreateRootWalkSegments(
            realProfileDir,
            DarwinOwnerSelection.RootOrEffectiveUser);
        var effectiveMembers = fixedMembersOverride ?? [dbMember];
        var roster = LocalOriginalProfileDiscoveryInputs.CreateRosterEntries(
            Path.GetFileName(sentinelPath),
            effectiveMembers,
            DarwinEntryIntent.ExistingOnly);

        var destination = destinationOverride ?? new OriginalBaselineDestinationSelection(
            "baseline-out",
            OriginalBaselineDestinationOwner.EffectiveUserOnly,
            [
                new OriginalBaselineOutputSelection("db.tmp", "db.bin", 65536UL, 32, 32, 32),
                new OriginalBaselineOutputSelection("cred.tmp", "cred.bin", 65536UL, 32, 32, 32),
            ]);

        return new DarwinColdProfileConstructionOptions(
            DarwinColdProfileConstructionMode.ContinuingExistingUnkeyedStore,
            hostPolicyOwner: hostPolicyOwner ?? new object(),
            originalInstance: instance,
            bindingVersion: bindingVersion,
            imageDependencyOwner: new object(),
            credentialOwner: new object(),
            recoveryPolicyOwner: new object(),
            providerOwner: providerOwner,
            createInertOriginalProvider: () => provider,
            credentialProviderResources: [],
            imagePath: verifiedImagePath,
            sentinelPath: sentinelPath,
            anchorOwner: DarwinOwnerSelection.RootOnly,
            roots: roots,
            roster: roster,
            fixedMembers: effectiveMembers,
            otherProfileLeaves: otherProfileLeaves ?? [],
            rules: rulesOverride ?? [],
            destination: destination,
            exactContinuingProviderSelection: providerSelection,
            exactExistingKeySelection: null,
            actualOriginalContinuationScope: continuationScope,
            nativeCallingContextPolicy: nativeCallingContextPolicy ?? (static () => { }),
            providerCallingContextPolicy: static () => { },
            additionalDomainMetadataBinder: additionalDomainMetadataBinder,
            maximumLifetimeWriters: 1,
            maximumErrors: 16,
            maximumDataLeaves: effectiveMembers.Length,
            maximumResourcesPerCut: 0,
            externalUseCapacity: 4,
            baselineLimits: baselineLimits,
            discoveryLimits: discoveryLimits,
            copiedFactsLimits: copiedFactsLimits ?? new OriginalBaselineCopiedMemberFactsLimits(0, 0));
    }

    private sealed class TestColdProfileDomainPolicy(LocalOriginalProfileSqlScope sqlScope)
        : IDarwinColdProfileDomainPolicy
    {
        public int SchemaObservationCount { get; private set; }
        public StartupDisposition LastObservedStartup { get; private set; }
        public int FailedPartialCleanupInvocations { get; private set; }

        public StartupDisposition ObserveOriginalNonMigratingSchema()
        {
            SchemaObservationCount++;
            var disposition = sqlScope.ObserveOriginalNonMigratingSchema();
            LastObservedStartup = disposition;
            return disposition;
        }

        public void CheckOriginalPrivateOutputPolicy() { }

        public void CheckOriginalExistingKeyUsabilityAndRecovery(IOriginalBaselineReferenceCensus sameCensus)
        {
            ArgumentNullException.ThrowIfNull(sameCensus);
        }

        public void CheckOriginalEarlyExistingKeyAccessAndRecovery(
            object sameOwner,
            object sameInstance,
            ulong sameVersion,
            object sameProviderOwner,
            object sameProvider,
            IOriginalBaselineReferenceCensus sameCensus,
            OriginalBaselineExistingKeySelection sameSelection)
        {
            ArgumentNullException.ThrowIfNull(sameOwner);
            ArgumentNullException.ThrowIfNull(sameSelection);
        }

        public void CheckOriginalEarlyExistingKeyDelivery(
            object sameOwner,
            object sameInstance,
            ulong sameVersion,
            object sameProviderOwner,
            object sameProvider,
            IOriginalBaselineReferenceCensus sameCensus,
            OriginalBaselineExistingKeySelection sameSelection,
            object sameSqlScope)
        {
            ArgumentNullException.ThrowIfNull(sameSqlScope);
        }

        public void CheckOriginalEarlyStoreReturnContext(
            object sameOwner,
            object sameInstance,
            ulong sameVersion,
            object sameProviderOwner,
            object sameProvider,
            object sameSqlScope)
        {
            ArgumentNullException.ThrowIfNull(sameSqlScope);
        }

        public Task ReturnKnownFailedSqlPartialsOnceAsync(Exception actualOriginalFirst)
        {
            FailedPartialCleanupInvocations++;
            return sqlScope.ReturnKnownFailedSqlPartialsOnceAsync(actualOriginalFirst);
        }
    }

    private sealed class TestContinuingProviderScope : IOriginalContinuingProtectedProviderMutationScope
    {
        public void CheckOriginalMaintenanceCallingContext(object actualOwner, object actualProvider)
        {
            ArgumentNullException.ThrowIfNull(actualOwner);
            ArgumentNullException.ThrowIfNull(actualProvider);
        }

        public void CheckOriginalContinuingResources(object actualOwner, object actualProvider)
        {
            ArgumentNullException.ThrowIfNull(actualOwner);
            ArgumentNullException.ThrowIfNull(actualProvider);
        }

        public void RequireOriginalExistingReadAccess(object actualOwner, object actualProvider)
        {
            ArgumentNullException.ThrowIfNull(actualOwner);
            ArgumentNullException.ThrowIfNull(actualProvider);
        }

        public void CheckOriginalSensitiveReader(object actualOwner, object actualProvider)
        {
            ArgumentNullException.ThrowIfNull(actualOwner);
            ArgumentNullException.ThrowIfNull(actualProvider);
        }

        public string ReceiveOriginalExistingAccount(IOriginalHttpRequestBinding sameOriginalRequest)
        {
            ArgumentNullException.ThrowIfNull(sameOriginalRequest);
            return "acct-a";
        }

        public ExistingProviderObservation ProjectOriginalReceivedValue(
            object actualOwner,
            object actualProvider,
            IOriginalHttpRequestBinding sameOriginalRequest,
            ReadOnlySpan<byte> exactReceivedValue)
        {
            ArgumentNullException.ThrowIfNull(actualOwner);
            ArgumentNullException.ThrowIfNull(actualProvider);
            ArgumentNullException.ThrowIfNull(sameOriginalRequest);
            return new ExistingProviderObservation(ExistingProviderObservationKind.NotFound);
        }

        public void CheckOriginalProviderMutation(
            object actualProviderOwner,
            object actualProvider,
            object originalOperation,
            int providerLegIndex,
            OriginalProviderEpochRequest exactRequest)
        {
            ArgumentNullException.ThrowIfNull(actualProviderOwner);
            ArgumentNullException.ThrowIfNull(actualProvider);
        }

        public void CheckOriginalContinuingProviderMutation(
            object actualProviderOwner,
            object actualProvider,
            object originalOperation,
            int providerLegIndex,
            OriginalContinuingProviderEpochRequest exactRequest)
        {
            ArgumentNullException.ThrowIfNull(actualProviderOwner);
            ArgumentNullException.ThrowIfNull(actualProvider);
        }
    }

    private sealed class TestContinuingChildInputs : IOriginalContinuingProfileChildInputs
    {
        private readonly TaskCompletionSource<bool> _continuation =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public object OriginalContinuationOperation { get; } = new();
        public Task OriginalContinuationFullTask => _continuation.Task;
        public object OriginalContinuingRecoveryOwner { get; } = new();

        public void Complete() => _continuation.TrySetResult(true);

        public void CheckOriginalMutableUse(object sameOriginalOwnerFrame, object sameOriginalInstance, ulong sameOriginalBindingVersion) { }
        public void CheckOriginalMutableDrain(object sameOriginalOwnerFrame, object sameOriginalInstance, ulong sameOriginalBindingVersion) { }
        public void CheckOriginalMutableReturn(object sameOriginalOwnerFrame, object sameOriginalInstance, ulong sameOriginalBindingVersion) { }

        public void CheckOriginalNonReenteringContinuation(
            object sameOwner, object sameInstance, ulong sameVersion, object sameOperation, Task sameFullTask)
        { }

        public void CheckOriginalIndependentContinuationJoin(
            object sameOwner, object sameInstance, ulong sameVersion, object sameOperation, Task sameFullTask)
        { }

        public void CheckOriginalChildPreparationEntry(
            object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation,
            Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId)
        { }

        public void CheckOriginalIndependentPreparationJoin(
            object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation,
            Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId, Task samePreparationFullTask)
        { }

        public void CheckOriginalChildAttachment(
            object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation,
            Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId,
            object sameChildOperation, Task actualChildFullTask)
        { }

        public void CheckOriginalChildUse(
            object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation,
            Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId,
            object sameChildOperation, Task actualChildFullTask, OriginalContinuingChildUsePhase phase)
        { }

        public void CheckOriginalIndependentChildEnd(
            object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation,
            Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId,
            object sameChildOperation, Task actualChildFullTask)
        { }

        public void CheckOriginalIndependentConsumerEnd(
            object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation,
            Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId,
            object actualConsumerOperation, Task actualConsumerFullTask)
        { }

        public void CheckOriginalFinalChildReceptionBarrier(
            object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation,
            Task sameGlobalFullTask, ulong closingIssuedThrough)
        { }

        public void CheckOriginalContinuingRecoveryUse(
            object sameRecoveryOwner, object sameOwner, object sameInstance, ulong sameBindingVersion,
            object sameGlobalOperation, Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest,
            ulong sameChildId, int actualLegOrdinal, OriginalCompoundLegKind actualLegKind,
            OriginalCompoundIntentKind actualIntent, OriginalContinuingTargetToken sameTarget,
            OriginalContinuingRecoveryPhase phase)
        { }

        public void CheckOriginalIndependentCurrentRecoveryReturn(
            object sameRecoveryOwner, object sameOwner, object sameInstance, ulong sameBindingVersion,
            object sameGlobalOperation, Task sameGlobalFullTask, ulong closingTargetIssuedThrough,
            ulong closingStateRevision)
        { }
    }

    [Fact]
    public async Task DarwinProfileNativeAdmission_SameThreadContendedRefusal_LeavesDarwinFrameUseCurrentClean_ForSubsequentLeaseAndSqlCapture()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        Assert.Null(CaptureDarwinFrameHead());
        var tempRoot = CreatePrivateTempDirectory("aq-w5d-contend");
        try
        {
            var identityA = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "contended-a");
            var identityB = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "contended-b");

            EnsurePrivateDirectoryHierarchy(tempRoot, identityA.DataDirectory);
            EnsurePrivateDirectoryHierarchy(tempRoot, identityB.DataDirectory);
            EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identityB.DataDirectory, "baseline-out"));

            var realDirA = ResolveRealPath(identityA.DataDirectory);
            var realDirB = ResolveRealPath(identityB.DataDirectory);

            await CreateInitializedSeededDatabaseAsync(identityB);

            var sentinelB = Path.Combine(realDirB, "profile.lock");
            File.WriteAllBytes(sentinelB, []);

            using var leaseSessionA = DarwinProfileNativeAdmission.AcquireExclusive(
                AppContext.BaseDirectory,
                realDirA,
                "profile.lock",
                anchorOwner: DarwinOwnerSelection.RootOnly,
                sentinelIntent: DarwinEntryIntent.ExplicitExclusiveCreate);
            Assert.Equal(42, ProbeChildFlockNonBlocking(leaseSessionA.SentinelPath));

            var callerThreadBeforeRefusal = Environment.CurrentManagedThreadId;

            var holderPsi = new ProcessStartInfo
            {
                FileName = ResolvePython3(),
                ArgumentList =
                {
                    "-B", "-u", "-c",
                    "import fcntl, sys, time\nfd = open(sys.argv[1], 'r+b')\nfcntl.flock(fd.fileno(), fcntl.LOCK_EX)\nprint('LOCKED', flush=True)\ntime.sleep(30)\n",
                    sentinelB
                },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            holderPsi.Environment["PYTHONDONTWRITEBYTECODE"] = "1";

            using (var holderProc = Process.Start(holderPsi)
                       ?? throw new InvalidOperationException("Failed to launch flock holder process."))
            {
                try
                {
                    var readyLine = holderProc.StandardOutput.ReadLine();
                    if (!string.Equals(readyLine, "LOCKED", StringComparison.Ordinal))
                        Assert.Fail($"Expected LOCKED from python3 lock holder, got '{readyLine}'. Err: {holderProc.StandardError.ReadToEnd()}");

                    var contendedEx = Assert.Throws<ProcessProfileLeaseUnavailableException>(
                        () => DarwinProfileNativeAdmission.AcquireExclusive(
                            AppContext.BaseDirectory,
                            realDirB,
                            "profile.lock",
                            anchorOwner: DarwinOwnerSelection.RootOnly,
                            sentinelIntent: DarwinEntryIntent.ExistingOnly));
                    Assert.Equal(ProcessProfileLeaseUnavailableReason.AlreadyOwned, contendedEx.Reason);
                }
                finally
                {
                    try { holderProc.Kill(entireProcessTree: true); } catch { }
                    try { holderProc.WaitForExit(); } catch { }
                }
            }

            Assert.Equal(callerThreadBeforeRefusal, Environment.CurrentManagedThreadId);
            Assert.Equal(0, ProbeChildFlockNonBlocking(sentinelB));

            // Acquire Profile B lease immediately on the EXACT same thread/EC, verify held, then release
            // so DesktopExistingProfileCallFrame + LocalOriginalProfileSqlScope acquire Profile B on that same thread.
            using (var leaseSessionB = DarwinProfileNativeAdmission.AcquireExclusive(
                       AppContext.BaseDirectory,
                       realDirB,
                       "profile.lock",
                       anchorOwner: DarwinOwnerSelection.RootOnly,
                       sentinelIntent: DarwinEntryIntent.ExistingOnly))
            {
                Assert.Equal(42, ProbeChildFlockNonBlocking(leaseSessionB.SentinelPath));
            }
            Assert.Equal(0, ProbeChildFlockNonBlocking(sentinelB));
            Assert.Equal(42, ProbeChildFlockNonBlocking(leaseSessionA.SentinelPath));

            Assert.True(
                DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                    AppContext.BaseDirectory,
                    out var verifiedImagePath,
                    out _,
                    out var resolveError),
                resolveError);

            CreateDefaultSingleMemberSqlConfig(
                identityB,
                out var dbMember,
                out var baselineLimits,
                out var discoveryLimits,
                out var sqlBudget);

            await using var providerB = new DesktopSecureStorageService(identityB);
            await RunCaptureAndCleanupSubcaseAsync(
                identityB,
                realDirB,
                sentinelB,
                verifiedImagePath,
                providerB,
                new object(),
                dbMember,
                baselineLimits,
                discoveryLimits,
                sqlBudget);

            Assert.Equal(0, ProbeChildFlockNonBlocking(sentinelB));
            Assert.Equal(42, ProbeChildFlockNonBlocking(leaseSessionA.SentinelPath));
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
    public async Task LocalOriginalProfileSqlScope_SeededEfCoreDatabase_ExecutesLiveNonMigratingObservation_AndRefusesCrossThreadAndReentry()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        Assert.Null(CaptureDarwinFrameHead());
        var tempRoot = CreatePrivateTempDirectory("aq-r914-seeded");
        try
        {
            var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r914-seeded");
            EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
            EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));

            await CreateInitializedSeededDatabaseAsync(identity, displayName: "Aquavelle Live Owner");

            var realDir = ResolveRealPath(identity.DataDirectory);
            var sentinelPath = Path.Combine(realDir, "profile.lock");
            File.WriteAllBytes(sentinelPath, []);

            Assert.True(
                DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                    AppContext.BaseDirectory,
                    out var verifiedImagePath,
                    out _,
                    out var resolveError),
                resolveError);

            CreateDefaultSingleMemberSqlConfig(
                identity,
                out var dbMember,
                out var baselineLimits,
                out var discoveryLimits,
                out var sqlBudget);

            await using var provider = new DesktopSecureStorageService(identity);

            // Subcase A: Positive live CheckUse -> SQLite PRAGMA/table observation -> CheckUse + normal capture/retirement.
            {
                var providerOwner = new object();
                var instance = new object();
                var sqlScope = new LocalOriginalProfileSqlScope(
                    identity, instance, 10UL, providerOwner, provider, dbMember, sqlBudget);
                var domainPolicy = new CallbackInterceptDomainPolicy(sqlScope, () =>
                {
                    Assert.NotNull(sqlScope.OriginalConnection);
                    Assert.NotNull(sqlScope.OriginalTransaction);

                    // Verify live seeded profile row is readable inside the caller's same readonly transaction.
                    using var queryCmd = sqlScope.OriginalConnection!.CreateCommand();
                    queryCmd.Transaction = sqlScope.OriginalTransaction;
                    queryCmd.CommandText = "SELECT \"DisplayName\" FROM \"app_profiles\" LIMIT 1;";
                    var observedName = queryCmd.ExecuteScalar() as string;
                    Assert.Equal("Aquavelle Live Owner", observedName);

                    sqlScope.CheckOriginalContinuingScope();
                    return sqlScope.ObserveOriginalNonMigratingSchema();
                });

                var continuation = new TestContinuingChildInputs();
                var providerScope = new TestContinuingProviderScope();
                using var providerGate = new SemaphoreSlim(1, 1);
                using var writerGate = new SemaphoreSlim(1, 1);
                var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

                var options = BuildContinuingUnkeyedOptions(
                    identity, instance, provider, providerOwner, providerGate, providerScope, continuation,
                    dbMember, realDir, sentinelPath, verifiedImagePath, baselineLimits, discoveryLimits, bindingVersion: 10UL);
                var frame = new DesktopExistingProfileCallFrame(options, sqlScope, domainPolicy, writers, provider);

                try
                {
                    frame.ConstructOnce();
                    _ = await frame.CaptureOnceAsync();

                    Assert.Equal(StartupDisposition.CurrentSchemaNoMigration, domainPolicy.LastObservedStartup);

                    frame.ReceiveOriginalCompletedCaptureOnce();
                    frame.CompleteOriginalBootstrapReturnOnce();
                    continuation.Complete();
                    await frame.ReturnOnceAsync();
                    await frame.LifecycleFullTask!;

                    AssertAllEightSqlTeardownFlags(sqlScope);
                }
                finally
                {
                    continuation.Complete();
                    SqliteConnection.ClearAllPools();
                }
            }

            // Subcase B: Reentrant InvokeOriginalBeforeMigrationCheck during active observation fails closed and cleans up.
            {
                foreach (var file in Directory.GetFiles(Path.Combine(identity.DataDirectory, "baseline-out")))
                    File.Delete(file);

                var providerOwner = new object();
                var instance = new object();
                var sqlScope = new LocalOriginalProfileSqlScope(
                    identity, instance, 11UL, providerOwner, provider, dbMember, sqlBudget);
                var domainPolicy = new CallbackInterceptDomainPolicy(sqlScope, () =>
                {
                    // Attempting nested Borrow/InvokeOriginalBeforeMigrationCheck while already inside Borrow refuses reentry cleanly.
                    Assert.Throws<InvalidOperationException>(() =>
                        sqlScope.InvokeOriginalBeforeMigrationCheck(() =>
                        {
                            sqlScope.InvokeOriginalBeforeMigrationCheck(static () => { });
                        }));
                    return StartupDisposition.CurrentSchemaNoMigration;
                });

                var continuation = new TestContinuingChildInputs();
                var providerScope = new TestContinuingProviderScope();
                using var providerGate = new SemaphoreSlim(1, 1);
                using var writerGate = new SemaphoreSlim(1, 1);
                var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

                var options = BuildContinuingUnkeyedOptions(
                    identity, instance, provider, providerOwner, providerGate, providerScope, continuation,
                    dbMember, realDir, sentinelPath, verifiedImagePath, baselineLimits, discoveryLimits, bindingVersion: 11UL);
                var frame = new DesktopExistingProfileCallFrame(options, sqlScope, domainPolicy, writers, provider);

                try
                {
                    frame.ConstructOnce();
                    _ = await Assert.ThrowsAnyAsync<Exception>(() => frame.CaptureOnceAsync());

                    continuation.Complete();
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.ReturnOnceAsync());
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.LifecycleFullTask!);

                    Assert.True(domainPolicy.FailedPartialCleanupInvocations >= 1);
                    Assert.NotNull(sqlScope.OriginalFailedReturnTask);
                    AssertAllEightSqlTeardownFlags(sqlScope);
                }
                finally
                {
                    continuation.Complete();
                    SqliteConnection.ClearAllPools();
                }
            }

            // Subcase C: Cross-thread CheckOriginalContinuingScope entry during live SQL callback refuses fail-closed and cleans up.
            // Subcase B intentionally left its failed-capture profile.lock held fail-closed, so Subcase C uses a fresh profile directory under tempRoot on the same thread/EC.
            {
                var subcaseCIdentity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r914-seeded-c");
                EnsurePrivateDirectoryHierarchy(tempRoot, subcaseCIdentity.DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(subcaseCIdentity.DataDirectory, "baseline-out"));
                await CreateInitializedSeededDatabaseAsync(subcaseCIdentity, displayName: "Aquavelle Live Owner");
                var realDirC = ResolveRealPath(subcaseCIdentity.DataDirectory);
                var sentinelPathC = Path.Combine(realDirC, "profile.lock");
                File.WriteAllBytes(sentinelPathC, []);
                CreateDefaultSingleMemberSqlConfig(
                    subcaseCIdentity,
                    out var dbMemberC,
                    out var baselineLimitsC,
                    out var discoveryLimitsC,
                    out var sqlBudgetC);
                await using var providerC = new DesktopSecureStorageService(subcaseCIdentity);

                var providerOwner = new object();
                var instance = new object();
                var sqlScope = new LocalOriginalProfileSqlScope(
                    subcaseCIdentity, instance, 12UL, providerOwner, providerC, dbMemberC, sqlBudgetC);
                Exception? crossThreadError = null;
                var domainPolicy = new CallbackInterceptDomainPolicy(sqlScope, () =>
                {
                    var offThread = new Thread(() =>
                    {
                        try { sqlScope.CheckOriginalContinuingScope(); }
                        catch (Exception ex) { crossThreadError = ex; }
                    }) { IsBackground = true };
                    offThread.Start();
                    Assert.True(offThread.Join(TimeSpan.FromSeconds(10)));

                    return sqlScope.ObserveOriginalNonMigratingSchema();
                });

                var continuation = new TestContinuingChildInputs();
                var providerScope = new TestContinuingProviderScope();
                using var providerGate = new SemaphoreSlim(1, 1);
                using var writerGate = new SemaphoreSlim(1, 1);
                var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

                var options = BuildContinuingUnkeyedOptions(
                    subcaseCIdentity, instance, providerC, providerOwner, providerGate, providerScope, continuation,
                    dbMemberC, realDirC, sentinelPathC, verifiedImagePath, baselineLimitsC, discoveryLimitsC, bindingVersion: 12UL);
                var frame = new DesktopExistingProfileCallFrame(options, sqlScope, domainPolicy, writers, providerC);

                try
                {
                    frame.ConstructOnce();
                    _ = await Assert.ThrowsAnyAsync<Exception>(() => frame.CaptureOnceAsync());
                    Assert.IsType<InvalidOperationException>(crossThreadError);

                    continuation.Complete();
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.ReturnOnceAsync());
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.LifecycleFullTask!);
                    AssertAllEightSqlTeardownFlags(sqlScope);
                }
                finally
                {
                    continuation.Complete();
                    SqliteConnection.ClearAllPools();
                }
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDirectoryQuietly(tempRoot);
            Assert.Null(CaptureDarwinFrameHead());
        }
    }

    [Fact]
    public async Task DarwinColdProfileConstruction_PostSqlOpenFailure_PreservesFirstFailure_CleansUpSqlPartials_AndLeavesNoStrandedActiveSqlAttempt()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        Assert.Null(CaptureDarwinFrameHead());
        var tempRoot = CreatePrivateTempDirectory("aq-r915-fault");
        try
        {
            var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r915-fault");
            EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
            EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));

            await CreateInitializedSeededDatabaseAsync(identity);

            var realDir = ResolveRealPath(identity.DataDirectory);
            var sentinelPath = Path.Combine(realDir, "profile.lock");
            File.WriteAllBytes(sentinelPath, []);

            Assert.True(
                DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                    AppContext.BaseDirectory,
                    out var verifiedImagePath,
                    out _,
                    out var resolveError),
                resolveError);

            CreateDefaultSingleMemberSqlConfig(
                identity,
                out var dbMember,
                out var baselineLimits,
                out var discoveryLimits,
                out var sqlBudget);

            await using var provider = new DesktopSecureStorageService(identity);

            // Run 1: Throw simulated failure AFTER SqliteConnection.Open() & transaction start.
            var expectedFirst = new InvalidOperationException("Simulated R915 failure after SqliteConnection.Open.");
            var providerOwner1 = new object();
            var instance1 = new object();
            var sqlScope1 = new LocalOriginalProfileSqlScope(
                identity, instance1, 20UL, providerOwner1, provider, dbMember, sqlBudget);
            var domainPolicy1 = new CallbackInterceptDomainPolicy(sqlScope1, () =>
            {
                Assert.True(sqlScope1.OriginalOpenEntered);
                Assert.True(sqlScope1.OriginalOpenReturned);
                Assert.True(sqlScope1.OriginalTransactionConstructionReturned);
                Assert.Equal(StartupDisposition.CurrentSchemaNoMigration, sqlScope1.ObserveOriginalNonMigratingSchema());
                throw expectedFirst;
            });

            var continuation1 = new TestContinuingChildInputs();
            var providerScope1 = new TestContinuingProviderScope();
            using var providerGate1 = new SemaphoreSlim(1, 1);
            using var writerGate1 = new SemaphoreSlim(1, 1);
            var writers1 = new CooperatingProfileWriterRegistry(writerGate1, 1, 4);

            var options1 = BuildContinuingUnkeyedOptions(
                identity, instance1, provider, providerOwner1, providerGate1, providerScope1, continuation1,
                dbMember, realDir, sentinelPath, verifiedImagePath, baselineLimits, discoveryLimits, bindingVersion: 20UL);
            var frame1 = new DesktopExistingProfileCallFrame(options1, sqlScope1, domainPolicy1, writers1, provider);

            try
            {
                frame1.ConstructOnce();
                var captureError = await Assert.ThrowsAnyAsync<Exception>(() => frame1.CaptureOnceAsync());
                Assert.Same(expectedFirst, captureError);
                Assert.Same(expectedFirst, sqlScope1.OriginalBodyFirst);

                continuation1.Complete();
                await Assert.ThrowsAnyAsync<Exception>(() => frame1.ReturnOnceAsync());
                await Assert.ThrowsAnyAsync<Exception>(() => frame1.LifecycleFullTask!);

                Assert.True(domainPolicy1.FailedPartialCleanupInvocations >= 1);
                Assert.NotNull(sqlScope1.OriginalFailedReturnTask);
                Assert.True(sqlScope1.OriginalFailedReturnTask!.IsCompletedSuccessfully);
                AssertAllEightSqlTeardownFlags(sqlScope1);
            }
            finally
            {
                continuation1.Complete();
                SqliteConnection.ClearAllPools();
            }

            // Run 1's failed capture intentionally retains its native sentinel fail-closed (flock held -> 42).
            Assert.Equal(42, ProbeChildFlockNonBlocking(sentinelPath));

            // Run 2: Immediate subsequent run on the SAME thread/EC against a fresh profile proves zero stranded _activeSqlAttempt or AsyncLocal state.
            var run2Identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r915-fault-run2");
            EnsurePrivateDirectoryHierarchy(tempRoot, run2Identity.DataDirectory);
            EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(run2Identity.DataDirectory, "baseline-out"));
            await CreateInitializedSeededDatabaseAsync(run2Identity);
            var realDir2 = ResolveRealPath(run2Identity.DataDirectory);
            var sentinelPath2 = Path.Combine(realDir2, "profile.lock");
            File.WriteAllBytes(sentinelPath2, []);
            CreateDefaultSingleMemberSqlConfig(
                run2Identity,
                out var dbMember2,
                out var baselineLimits2,
                out var discoveryLimits2,
                out var sqlBudget2);
            await using var provider2 = new DesktopSecureStorageService(run2Identity);

            Assert.Equal(0, ProbeChildFlockNonBlocking(sentinelPath2));
            await RunCaptureAndCleanupSubcaseAsync(
                run2Identity,
                realDir2,
                sentinelPath2,
                verifiedImagePath,
                provider2,
                new object(),
                dbMember2,
                baselineLimits2,
                discoveryLimits2,
                sqlBudget2);
            Assert.Equal(0, ProbeChildFlockNonBlocking(sentinelPath2));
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
    public async Task DesktopOriginalLoop_PrepareExistingProfileLoop_ValidatesContinuingBootstrap_Entry_AndOuterProviderEligibility()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        var tempRoot = CreatePrivateTempDirectory("aq-loop-life");
        try
        {
            var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "desktop-loop");
            EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
            EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));
            await CreateInitializedSeededDatabaseAsync(identity);

            var realDir = ResolveRealPath(identity.DataDirectory);
            var sentinelPath = Path.Combine(realDir, "profile.lock");
            File.WriteAllBytes(sentinelPath, []);

            Assert.True(
                DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                    AppContext.BaseDirectory,
                    out var verifiedImagePath,
                    out _,
                    out var resolveError),
                resolveError);

            var stage = "init";
            Exception? workerFailure = null;
            using var done = new ManualResetEventSlim(false);
            var loopThread = new Thread(() =>
            {
                var syncCtx = new SingleThreadSynchronizationContext();
                var priorCtx = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(syncCtx);
                try
                {
                    syncCtx.Run(RunLoopLifecycleAsync);
                }
                catch (Exception ex)
                {
                    workerFailure = ex;
                }
                finally
                {
                    SynchronizationContext.SetSynchronizationContext(priorCtx);
                    done.Set();
                }
            });
            loopThread.IsBackground = true;
            loopThread.Start();
            Assert.True(done.Wait(TimeSpan.FromSeconds(15)), $"Timed out at stage={stage}");
            if (workerFailure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(workerFailure).Throw();

            async Task RunLoopLifecycleAsync()
            {
                stage = "PrepareLoop";
                var loopOwner = new object();
                var loopInstance = new object();
                var outerPolicyChecks = 0;

                var loop = global::Aquavelle.Platform.Desktop.Program.PrepareExistingProfileLoop(
                    identity,
                    ["--verbose"],
                    loopOwner,
                    loopInstance,
                    bindingVersion: 30UL,
                    actualContinuingServices: static _ => { },
                    actualOuterProviderDisposalPolicy: () => outerPolicyChecks++,
                    laterFailureCapacity: 4);

                Assert.NotNull(loop.Producer);
                Assert.False(loop.Producer.FullTask.IsCompleted);

                CreateDefaultSingleMemberSqlConfig(
                    identity,
                    out var dbMember,
                    out var baselineLimits,
                    out var discoveryLimits,
                    out var sqlBudget);

                await using var provider = new DesktopSecureStorageService(identity);
                var providerOwner = new object();
                var sqlScope = new LocalOriginalProfileSqlScope(
                    identity, loopInstance, 30UL, providerOwner, provider, dbMember, sqlBudget);
                var domainPolicy = new TestColdProfileDomainPolicy(sqlScope);
                var loopContinuation = new LoopBoundContinuingChildInputs(loop, loop.Producer.FullTask);
                var providerScope = new TestContinuingProviderScope();
                using var providerGate = new SemaphoreSlim(1, 1);
                using var writerGate = new SemaphoreSlim(1, 1);
                var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

                var options = BuildContinuingUnkeyedOptions(
                    identity,
                    loopInstance,
                    provider,
                    providerOwner,
                    providerGate,
                    providerScope,
                    loopContinuation,
                    dbMember,
                    realDir,
                    sentinelPath,
                    verifiedImagePath,
                    baselineLimits,
                    discoveryLimits,
                    bindingVersion: 30UL,
                    hostPolicyOwner: loopOwner);

                var frame = new DesktopExistingProfileCallFrame(options, sqlScope, domainPolicy, writers, provider);
                loop.ReceiveOriginalProfileOnce(frame, loopContinuation);

                // Before capture completes, CheckOriginalEntry must refuse cleanly.
                stage = "CheckEntryBeforeCapture";
                Assert.Throws<InvalidOperationException>(() => loop.CheckOriginalEntry(loop.Producer));

                stage = "ConstructOnce";
                frame.ConstructOnce();
                stage = "CaptureOnceAsync";
                _ = await frame.CaptureOnceAsync();

                // Received capture without bootstrap return still refuses entry.
                stage = "ReceiveCompleted";
                frame.ReceiveOriginalCompletedCaptureOnce();
                Assert.Throws<InvalidOperationException>(() => loop.CheckOriginalEntry(loop.Producer));

                stage = "BootstrapReturn";
                frame.CompleteOriginalBootstrapReturnOnce();

                // After bootstrap return on the exact loop thread, CheckOriginalEntry passes!
                stage = "CheckEntry";
                loop.CheckOriginalEntry(loop.Producer);
                Assert.Equal(2, loopContinuation.NonReenteringCheckCount);

                // Cross-thread entry must refuse.
                stage = "CrossThread";
                var crossThreadEx = await Task.Run(() =>
                {
                    try { loop.CheckOriginalEntry(loop.Producer); return (Exception?)null; }
                    catch (Exception ex) { return ex; }
                });
                Assert.IsType<InvalidOperationException>(crossThreadEx);

                // Outer provider eligibility refuses before RunOnce and common final completion.
                stage = "OuterEligibility";
                Assert.Throws<InvalidOperationException>(() =>
                    loop.CheckOriginalOuterProviderEligibility(null!, loop.Producer));
                Assert.Equal(0, outerPolicyChecks);

                // ReturnOnceAsync drains OriginalContinuationFullTask (loop.Producer.FullTask) in DrainBodyAsync,
                // which stays pending until an Avalonia RunOnce loop exits; verify it stays truthfully pending without blocking,
                // while CompleteOriginalBootstrapReturnOnce already completed all 8 readonly SQLite teardown flags cleanly.
                stage = "ReturnOnceAsync";
                var returnTask = frame.ReturnOnceAsync();
                Assert.Same(returnTask, frame.ReturnFullTask);
                Assert.NotNull(frame.LifecycleFullTask);
                Assert.False(returnTask.IsCompleted);
                Assert.False(frame.LifecycleFullTask!.IsCompleted);
                stage = "TeardownAssert";
                AssertAllEightSqlTeardownFlags(sqlScope);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDirectoryQuietly(tempRoot);
        }
    }

    [Fact]
    public async Task DarwinColdBaselineSource_OutputDirectorySteps_UseHostOriginalContext_AndRefuseForeignFrames()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        var tempRoot = CreatePrivateTempDirectory("aq-r790-ctx");
        try
        {
            var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r790-ctx");
            EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
            var baselineOutDir = Path.Combine(identity.DataDirectory, "baseline-out");
            EnsurePrivateDirectoryHierarchy(tempRoot, baselineOutDir);

            await CreateInitializedSeededDatabaseAsync(identity);

            var realDir = ResolveRealPath(identity.DataDirectory);
            var sentinelPath = Path.Combine(realDir, "profile.lock");
            File.WriteAllBytes(sentinelPath, []);

            Assert.True(
                DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                    AppContext.BaseDirectory,
                    out var verifiedImagePath,
                    out _,
                    out var resolveError),
                resolveError);

            CreateDefaultSingleMemberSqlConfig(
                identity,
                out var dbMember,
                out var baselineLimits,
                out var discoveryLimits,
                out var sqlBudget);

            await using var provider = new DesktopSecureStorageService(identity);

            // Subcase A: Verify OutputParent & OutputCursorStep carry host.OriginalContext (not BaselineSource) and succeed live.
            {
                var providerOwner = new object();
                var instance = new object();
                var sqlScope = new LocalOriginalProfileSqlScope(
                    identity, instance, 40UL, providerOwner, provider, dbMember, sqlBudget);
                var domainPolicy = new TestColdProfileDomainPolicy(sqlScope);
                var continuation = new TestContinuingChildInputs();
                var providerScope = new TestContinuingProviderScope();
                using var providerGate = new SemaphoreSlim(1, 1);
                using var writerGate = new SemaphoreSlim(1, 1);
                var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

                var options = BuildContinuingUnkeyedOptions(
                    identity, instance, provider, providerOwner, providerGate, providerScope, continuation,
                    dbMember, realDir, sentinelPath, verifiedImagePath, baselineLimits, discoveryLimits, bindingVersion: 40UL);
                var frame = new DesktopExistingProfileCallFrame(options, sqlScope, domainPolicy, writers, provider);

                try
                {
                    frame.ConstructOnce();
                    _ = await frame.CaptureOnceAsync();

                    var construction = frame.Construction!;
                    var flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                    var baselineSource = typeof(DarwinColdProfileConstruction)
                        .GetField("BaselineSource", flags)!
                        .GetValue(construction)!;
                    var baselineSourceType = baselineSource.GetType();
                    var host = baselineSourceType.GetField("Host", flags)!.GetValue(baselineSource)!;
                    var hostOriginalContext = host.GetType().GetField("OriginalContext", flags)!.GetValue(host)!;

                    var outputParent = baselineSourceType.GetField("OutputParent", flags)!.GetValue(baselineSource)!;
                    var outputCursorStep = baselineSourceType.GetField("OutputCursorStep", flags)!.GetValue(baselineSource)!;
                    var outputParentCtx = outputParent.GetType().GetField("OriginalContext", flags)!.GetValue(outputParent);
                    var outputCursorCtx = outputCursorStep.GetType().GetField("OriginalContext", flags)!.GetValue(outputCursorStep);

                    Assert.Same(hostOriginalContext, outputParentCtx);
                    Assert.Same(hostOriginalContext, outputCursorCtx);
                    Assert.NotSame(baselineSource, outputParentCtx);
                    Assert.NotSame(baselineSource, outputCursorCtx);

                    frame.ReceiveOriginalCompletedCaptureOnce();
                    frame.CompleteOriginalBootstrapReturnOnce();
                    continuation.Complete();
                    await frame.ReturnOnceAsync();
                    await frame.LifecycleFullTask!;
                    AssertAllEightSqlTeardownFlags(sqlScope);
                }
                finally
                {
                    continuation.Complete();
                    SqliteConnection.ClearAllPools();
                }
            }

            // Subcase B: Foreign interval/frame checks refuse cleanly.
            var frameA = DarwinProfileNativeAdmission.CreateAndBindProfileFrame(
                verifiedImagePath,
                new object(),
                realDir,
                "profile.lock",
                DarwinOwnerSelection.RootOnly,
                DarwinEntryIntent.ExistingOnly,
                ReadOnlySpan<DarwinEntrySelection>.Empty,
                out var intervalA,
                out var segCountA);
            var frameB = DarwinProfileNativeAdmission.CreateAndBindProfileFrame(
                verifiedImagePath,
                new object(),
                realDir,
                "profile.lock",
                DarwinOwnerSelection.RootOnly,
                DarwinEntryIntent.ExistingOnly,
                ReadOnlySpan<DarwinEntrySelection>.Empty,
                out _,
                out var segCountB);
            try
            {
                Assert.Throws<InvalidOperationException>(() => intervalA.CheckBeforeNativeUse(frameB, 0));
                Assert.Throws<InvalidOperationException>(() => intervalA.CheckBeforeResultUse(frameB));
                Assert.NotNull(intervalA.FirstFailure);
            }
            finally
            {
                DarwinProfileNativeAdmission.RetireFrameCleanly(frameA, segCountA, ignoreStorageFailure: true, allowHeldRefusalCleanup: true);
                DarwinProfileNativeAdmission.RetireFrameCleanly(frameB, segCountB, ignoreStorageFailure: true, allowHeldRefusalCleanup: true);
            }

            // Subcase C: Replacing baseline-out confidential directory with a regular file fails closed before publication.
            DeleteDirectoryQuietly(baselineOutDir);
            await File.WriteAllTextAsync(baselineOutDir, "conflict-file");
            try
            {
                var providerOwner = new object();
                var instance = new object();
                var sqlScope = new LocalOriginalProfileSqlScope(
                    identity, instance, 41UL, providerOwner, provider, dbMember, sqlBudget);
                var domainPolicy = new TestColdProfileDomainPolicy(sqlScope);
                var continuation = new TestContinuingChildInputs();
                var providerScope = new TestContinuingProviderScope();
                using var providerGate = new SemaphoreSlim(1, 1);
                using var writerGate = new SemaphoreSlim(1, 1);
                var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

                var options = BuildContinuingUnkeyedOptions(
                    identity, instance, provider, providerOwner, providerGate, providerScope, continuation,
                    dbMember, realDir, sentinelPath, verifiedImagePath, baselineLimits, discoveryLimits, bindingVersion: 41UL);
                var frame = new DesktopExistingProfileCallFrame(options, sqlScope, domainPolicy, writers, provider);

                try
                {
                    frame.ConstructOnce();
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.CaptureOnceAsync());

                    continuation.Complete();
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.ReturnOnceAsync());
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.LifecycleFullTask!);
                    AssertAllEightSqlTeardownFlags(sqlScope);
                }
                finally
                {
                    continuation.Complete();
                }
            }
            finally
            {
                if (File.Exists(baselineOutDir))
                    File.Delete(baselineOutDir);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDirectoryQuietly(tempRoot);
        }
    }

    [Fact]
    public async Task LocalOriginalProfileDiscoveryInputs_LiveNestedDiscovery_CoversDraftsTempAbsentAndAmbiguousRefusals()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        var tempRoot = CreatePrivateTempDirectory("aq-r784-disc");
        try
        {
            Assert.True(
                DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                    AppContext.BaseDirectory,
                    out var verifiedImagePath,
                    out _,
                    out var resolveError),
                resolveError);

            // Subcase A: Present nested committed .draft, pending .draft.<hex>.tmp, and settings .tmp + identity check on LocalOriginalProfileDiscoveryInputs.
            {
                var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r784-present");
                EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, identity.ConnectedDraftsDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));

                await CreateInitializedSeededDatabaseAsync(identity);
                var realDir = ResolveRealPath(identity.DataDirectory);
                var sentinelPath = Path.Combine(realDir, "profile.lock");
                File.WriteAllBytes(sentinelPath, []);

                var accountHex = new string('a', 64);
                var draftHex = new string('b', 64);
                var tmpHex1 = new string('c', 32);
                var tmpHex2 = new string('d', 32);
                await File.WriteAllTextAsync(
                    Path.Combine(identity.ConnectedDraftsDirectory, $"{accountHex}-{draftHex}.draft"),
                    "{\"title\":\"committed\"}");
                await File.WriteAllTextAsync(
                    Path.Combine(identity.ConnectedDraftsDirectory, $"{accountHex}-{draftHex}.draft.{tmpHex1}.tmp"),
                    "{\"partial\":true}");
                await File.WriteAllTextAsync(
                    Path.Combine(realDir, $"language.json.{tmpHex2}.tmp"),
                    "{\"lang\":\"en\"}");

                await RunDiscoverySubcaseAsync(identity, realDir, sentinelPath, verifiedImagePath, expectSuccess: true, verifyAdapterIdentity: true);
            }

            // Subcase B: Absent connected-drafts directory -> preserves confirmed directory absence cleanly.
            {
                var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r784-absent");
                EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));
                Assert.False(Directory.Exists(identity.ConnectedDraftsDirectory));

                await CreateInitializedSeededDatabaseAsync(identity);
                var realDir = ResolveRealPath(identity.DataDirectory);
                var sentinelPath = Path.Combine(realDir, "profile.lock");
                File.WriteAllBytes(sentinelPath, []);

                await RunDiscoverySubcaseAsync(identity, realDir, sentinelPath, verifiedImagePath, expectSuccess: true, verifyAdapterIdentity: false);
            }

            // Subcase C: Ambiguous / unrecognized entry inside connected-drafts -> fails closed before publication & cleans up SQL.
            {
                var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r784-ambig");
                EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, identity.ConnectedDraftsDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));

                await CreateInitializedSeededDatabaseAsync(identity);
                var realDir = ResolveRealPath(identity.DataDirectory);
                var sentinelPath = Path.Combine(realDir, "profile.lock");
                File.WriteAllBytes(sentinelPath, []);

                await File.WriteAllTextAsync(
                    Path.Combine(identity.ConnectedDraftsDirectory, "non-hex-unknown.draft"),
                    "invalid");

                await RunDiscoverySubcaseAsync(identity, realDir, sentinelPath, verifiedImagePath, expectSuccess: false, verifyAdapterIdentity: false);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDirectoryQuietly(tempRoot);
        }
    }

    private static async Task RunDiscoverySubcaseAsync(
        LocalStorageIdentity identity,
        string realDir,
        string sentinelPath,
        string verifiedImagePath,
        bool expectSuccess,
        bool verifyAdapterIdentity)
    {
        var baselineLimits = new OriginalBaselineLimits(
            maximumDirectoryRows: 64,
            maximumContributions: 2,
            maximumOriginalTasks: 6,
            maximumResultReaders: 2,
            maximumErrorPairs: 16,
            chunkBytes: 4096);
        const int maxDynamic = 4;
        const int totalOutputs = 13; // 7 fixed + 4 dynamic + 1 provider + 1 spare
        var discoveryLimits = new OriginalBaselineDiscoveryLimits(
            directories: 1,
            files: maxDynamic,
            depth: 3,
            rowsPerDirectory: 64,
            totalRowsPerPass: 128,
            pathBytes: 512,
            references: 1,
            contributions: 2,
            outputs: totalOutputs,
            rules: 7,
            patternBytes: 256,
            capturedTokensPerRule: 1,
            binderRosterReadCalls: 64);
        var sqlBudget = new LocalOriginalProfileSqlBudget(
            baselineLimits,
            discoveryLimits,
            actualMaximumProtectedProviderChecks: 12,
            actualMaximumIndependentSchemaObservations: 4);

        var outputs = new OriginalBaselineOutputSelection[totalOutputs];
        for (var i = 0; i < outputs.Length; i++)
            outputs[i] = new OriginalBaselineOutputSelection($"disc-{i}.tmp", $"disc-{i}.bin", 256UL * 1024UL, 32, 32, 32);
        var destination = new OriginalBaselineDestinationSelection(
            "baseline-out",
            OriginalBaselineDestinationOwner.EffectiveUserOnly,
            outputs);

        await using var provider = new DesktopSecureStorageService(identity);
        var providerOwner = new object();
        var instance = new object();
        var ownerFrame = new object();

        var dbMemberForSql = new OriginalBaselineStorageMember(
            ownerFrame,
            new object(),
            Path.GetFileName(identity.DatabasePath),
            OriginalBaselineMemberKind.CurrentData,
            OriginalBaselineAbsencePolicy.RefuseMissing,
            outputSlot: 0);

        var sqlScope = new LocalOriginalProfileSqlScope(
            identity, instance, 50UL, providerOwner, provider, dbMemberForSql, sqlBudget);
        var continuation = new TestContinuingChildInputs();
        var binderStub = new NoOpBinderStub();
        var fixedRefs = LocalOriginalProfileDiscoveryInputs.CreateDistinctFixedReferences();

        var discoveryInputs = new LocalOriginalProfileDiscoveryInputs(
            identity,
            ownerFrame,
            instance,
            providerOwner,
            () => provider,
            50UL,
            sqlScope,
            baselineLimits,
            discoveryLimits,
            destination,
            fixedRefs,
            [0, 1, 2, 3, 4, 5, 6],
            binderStub,
            continuation,
            requireExistingDatabaseMember: true);

        if (verifyAdapterIdentity)
        {
            Assert.Same(sqlScope, discoveryInputs.OriginalConsistencyScope);
            Assert.Same(sqlScope, discoveryInputs.OriginalDiscoveryConsistencyScope);
            Assert.Equal(7, discoveryInputs.OriginalStorageMembers.Count);
            Assert.Equal(7, discoveryInputs.DiscoverySelection.Rules.Count);
        }

        var composedFixedMembers = discoveryInputs.DiscoverySelection.FixedStorageMembers.ToArray();
        var composedRules = discoveryInputs.DiscoverySelection.Rules.ToArray();
        var primaryDbMember = composedFixedMembers[0];

        var sqlScopeLive = new LocalOriginalProfileSqlScope(
            identity, instance, 51UL, providerOwner, provider, primaryDbMember, sqlBudget);
        var domainPolicy = new TestColdProfileDomainPolicy(sqlScopeLive);
        var providerScope = new TestContinuingProviderScope();
        using var providerGate = new SemaphoreSlim(1, 1);
        using var writerGate = new SemaphoreSlim(1, 1);
        var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

        var options = BuildContinuingUnkeyedOptions(
            identity,
            instance,
            provider,
            providerOwner,
            providerGate,
            providerScope,
            continuation,
            primaryDbMember,
            realDir,
            sentinelPath,
            verifiedImagePath,
            baselineLimits,
            discoveryLimits,
            bindingVersion: 51UL,
            fixedMembersOverride: composedFixedMembers,
            rulesOverride: composedRules,
            destinationOverride: destination,
            maximumStorageMembers: checked(composedFixedMembers.Length + maxDynamic),
            providerOutputSlot: 11);

        var frame = new DesktopExistingProfileCallFrame(options, sqlScopeLive, domainPolicy, writers, provider);
        try
        {
            frame.ConstructOnce();
            if (expectSuccess)
            {
                _ = await frame.CaptureOnceAsync();
                Assert.Equal(StartupDisposition.CurrentSchemaNoMigration, domainPolicy.LastObservedStartup);
                frame.ReceiveOriginalCompletedCaptureOnce();
                frame.CompleteOriginalBootstrapReturnOnce();
                continuation.Complete();
                await frame.ReturnOnceAsync();
                await frame.LifecycleFullTask!;
            }
            else
            {
                _ = await Assert.ThrowsAnyAsync<Exception>(() => frame.CaptureOnceAsync());
                continuation.Complete();
                await Assert.ThrowsAnyAsync<Exception>(() => frame.ReturnOnceAsync());
                await Assert.ThrowsAnyAsync<Exception>(() => frame.LifecycleFullTask!);
                Assert.True(domainPolicy.FailedPartialCleanupInvocations >= 1);
            }

            AssertAllEightSqlTeardownFlags(sqlScopeLive);
        }
        finally
        {
            continuation.Complete();
            SqliteConnection.ClearAllPools();
        }
    }

    [Fact]
    public async Task DarwinProfileNativeAdmission_TryProvisionFirstUseDirectories_DistinguishesNewExistingConflictAndAccessDenied()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        Assert.True(
            DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                AppContext.BaseDirectory,
                out var verifiedImagePath,
                out _,
                out var resolveError),
            resolveError);

        var tempRoot = CreatePrivateTempDirectory("aq-r788-prov");
        try
        {
            // 1. First-use absent user-owned suffix -> newly Created app & connected-drafts, mode 0700, zero scratch leftovers.
            var newIdentity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "first-use");
            Assert.False(Directory.Exists(newIdentity.DataDirectory));
            Assert.False(Directory.Exists(newIdentity.ConnectedDraftsDirectory));

            var newProvision = await DarwinProfileNativeAdmission.TryProvisionFirstUseDirectoriesAsync(
                verifiedImagePath,
                newIdentity,
                tempRoot);
            Assert.True(newProvision.Succeeded, newProvision.ErrorMessage);
            Assert.Equal(DarwinProfileNativeAdmission.DarwinDirectoryProvisioningStatus.Created, newProvision.AppDirectory.Status);
            Assert.NotNull(newProvision.ConnectedDraftsDirectory);
            Assert.Equal(DarwinProfileNativeAdmission.DarwinDirectoryProvisioningStatus.Created, newProvision.ConnectedDraftsDirectory!.Status);
            Assert.True(Directory.Exists(newIdentity.DataDirectory));
            Assert.True(Directory.Exists(newIdentity.ConnectedDraftsDirectory));
            Assert.Empty(Directory.GetFiles(newIdentity.DataDirectory, ".aquavelle-provision-*"));
            Assert.Empty(Directory.GetFiles(newIdentity.ConnectedDraftsDirectory, ".aquavelle-provision-*"));

            // 2. Existing user-owned directories (even populated with aquavelle.db, profile.lock, .draft) -> Existing.
            await CreateInitializedSeededDatabaseAsync(newIdentity);
            File.WriteAllBytes(Path.Combine(newIdentity.DataDirectory, "profile.lock"), []);
            var draftName = $"{new string('a', 64)}-{new string('b', 64)}.draft";
            await File.WriteAllTextAsync(Path.Combine(newIdentity.ConnectedDraftsDirectory, draftName), "{\"draft\":1}");

            Assert.True(DarwinProfileNativeAdmission.TryProvisionFirstUseDirectories(
                verifiedImagePath,
                newIdentity,
                out var existingProvision,
                tempRoot), existingProvision.ErrorMessage);
            Assert.Equal(DarwinProfileNativeAdmission.DarwinDirectoryProvisioningStatus.Existing, existingProvision.AppDirectory.Status);
            Assert.NotNull(existingProvision.ConnectedDraftsDirectory);
            Assert.Equal(DarwinProfileNativeAdmission.DarwinDirectoryProvisioningStatus.Existing, existingProvision.ConnectedDraftsDirectory!.Status);
            Assert.True(File.Exists(Path.Combine(newIdentity.ConnectedDraftsDirectory, draftName)));

            // 3a. Conflict: regular file at DataDirectory -> fails closed as Conflict with PriorDataPresencePossible=true.
            var fileConflictBase = Path.Combine(tempRoot, "conflict-app-base");
            EnsurePrivateDirectoryHierarchy(tempRoot, fileConflictBase);
            var fileConflictIdentity = LocalStorageIdentity.ForDevelopmentAtRoot(fileConflictBase, "blocked-app");
            EnsurePrivateDirectoryHierarchy(fileConflictBase, Path.GetDirectoryName(fileConflictIdentity.DataDirectory)!);
            await File.WriteAllTextAsync(fileConflictIdentity.DataDirectory, "regular-file-conflict");

            var appConflict = await DarwinProfileNativeAdmission.TryProvisionFirstUseDirectoriesAsync(
                verifiedImagePath,
                fileConflictIdentity,
                fileConflictBase);
            Assert.False(appConflict.Succeeded);
            Assert.Equal(DarwinProfileNativeAdmission.DarwinDirectoryProvisioningStatus.Conflict, appConflict.AppDirectory.Status);
            Assert.True(appConflict.PriorDataPresencePossible);
            Assert.NotNull(appConflict.FirstFailure);

            // 3b. Conflict: regular file at ConnectedDraftsDirectory -> App Existing, ConnectedDrafts Conflict.
            var draftsConflictBase = Path.Combine(tempRoot, "conflict-drafts-base");
            EnsurePrivateDirectoryHierarchy(tempRoot, draftsConflictBase);
            var draftsConflictIdentity = LocalStorageIdentity.ForDevelopmentAtRoot(draftsConflictBase, "blocked-drafts");
            EnsurePrivateDirectoryHierarchy(draftsConflictBase, draftsConflictIdentity.DataDirectory);
            await File.WriteAllTextAsync(draftsConflictIdentity.ConnectedDraftsDirectory, "drafts-file-conflict");

            var draftsConflict = await DarwinProfileNativeAdmission.TryProvisionFirstUseDirectoriesAsync(
                verifiedImagePath,
                draftsConflictIdentity,
                draftsConflictBase);
            Assert.False(draftsConflict.Succeeded);
            Assert.Equal(DarwinProfileNativeAdmission.DarwinDirectoryProvisioningStatus.Existing, draftsConflict.AppDirectory.Status);
            Assert.NotNull(draftsConflict.ConnectedDraftsDirectory);
            Assert.Equal(DarwinProfileNativeAdmission.DarwinDirectoryProvisioningStatus.Conflict, draftsConflict.ConnectedDraftsDirectory!.Status);
            Assert.True(draftsConflict.PriorDataPresencePossible);
            Assert.NotNull(draftsConflict.FirstFailure);

            // 4. AccessDenied: chmod 0500 read-only parent blocks provisioning cleanly as AccessDenied.
            var accessBase = Path.Combine(tempRoot, "access-base");
            EnsurePrivateDirectoryHierarchy(tempRoot, accessBase);
            var accessIdentity = LocalStorageIdentity.ForDevelopmentAtRoot(accessBase, "denied-dir");
            if (OperatingSystem.IsMacOS())
                File.SetUnixFileMode(accessBase, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                var accessResult = await DarwinProfileNativeAdmission.TryProvisionFirstUseDirectoriesAsync(
                    verifiedImagePath,
                    accessIdentity,
                    accessBase);
                Assert.False(accessResult.Succeeded);
                Assert.Equal(DarwinProfileNativeAdmission.DarwinDirectoryProvisioningStatus.AccessDenied, accessResult.AppDirectory.Status);
                Assert.True(accessResult.PriorDataPresencePossible);
                Assert.NotNull(accessResult.FirstFailure);
                Assert.False(Directory.Exists(accessIdentity.DataDirectory));
            }
            finally
            {
                if (OperatingSystem.IsMacOS())
                    File.SetUnixFileMode(accessBase, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
        finally
        {
            DeleteDirectoryQuietly(tempRoot);
        }
    }

    [Fact]
    public async Task InitialProfileBaselineMetadataBinder_LiveDesktopConstruction_ProducesVerifiedSha256PrefixesAndProviderBindings()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        Assert.True(
            DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                AppContext.BaseDirectory,
                out var verifiedImagePath,
                out _,
                out var resolveError),
            resolveError);

        var tempRoot = CreatePrivateTempDirectory("aq-r798-meta");
        try
        {
            // Subcase A: Positive live capture producing verified multi-prefix SHA-256 digests and provider metadata.
            {
                var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r798-meta");
                EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, identity.ConnectedDraftsDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));

                await CreateInitializedSeededDatabaseAsync(identity);
                var realDir = ResolveRealPath(identity.DataDirectory);
                var sentinelPath = Path.Combine(realDir, "profile.lock");
                File.WriteAllBytes(sentinelPath, []);

                // Multi-prefix file (> 4096 bytes -> forces >= 3 accepted prefix copies inside InitialProfileBaselineMetadataContribution).
                var languagePayload = new string('L', 10_000);
                var languagePath = Path.Combine(realDir, "language.json");
                await File.WriteAllTextAsync(languagePath, $"{{\"payload\":\"{languagePayload}\"}}", Encoding.UTF8);

                var presentationPath = Path.Combine(realDir, "presentation.json");
                await File.WriteAllTextAsync(presentationPath, "{\"theme\":\"glass-light\"}", Encoding.UTF8);

                var pendingLangTmpName = $"language.json.{new string('e', 32)}.tmp";
                var pendingLangTmpPath = Path.Combine(realDir, pendingLangTmpName);
                await File.WriteAllTextAsync(pendingLangTmpPath, "{\"pending\":true}", Encoding.UTF8);

                var accountHex = new string('a', 64);
                var pendingDraftName = $"{accountHex}-{new string('b', 64)}.draft.{new string('f', 32)}.tmp";
                var pendingDraftPath = Path.Combine(identity.ConnectedDraftsDirectory, pendingDraftName);
                await File.WriteAllTextAsync(pendingDraftPath, "{\"draftBody\":\"pending-offline\"}", Encoding.UTF8);

                var baselineLimits = new OriginalBaselineLimits(
                    maximumDirectoryRows: 64,
                    maximumContributions: 2,
                    maximumOriginalTasks: 6,
                    maximumResultReaders: 2,
                    maximumErrorPairs: 16,
                    chunkBytes: 4096);
                const int maxDynamic = 4;
                const int totalOutputs = 13; // 0..6 fixed, 7..10 dynamic, 11 provider, 12 metadata
                var discoveryLimits = new OriginalBaselineDiscoveryLimits(
                    directories: 1,
                    files: maxDynamic,
                    depth: 3,
                    rowsPerDirectory: 64,
                    totalRowsPerPass: 128,
                    pathBytes: 512,
                    references: 1,
                    contributions: 2,
                    outputs: totalOutputs,
                    rules: 7,
                    patternBytes: 256,
                    capturedTokensPerRule: 1,
                    binderRosterReadCalls: 64);
                var sqlBudget = new LocalOriginalProfileSqlBudget(
                    baselineLimits,
                    discoveryLimits,
                    actualMaximumProtectedProviderChecks: 12,
                    actualMaximumIndependentSchemaObservations: 4);

                var outputs = new OriginalBaselineOutputSelection[totalOutputs];
                for (var i = 0; i < outputs.Length; i++)
                    outputs[i] = new OriginalBaselineOutputSelection($"m-{i}.tmp", $"m-{i}.bin", 256UL * 1024UL, 64, 64, 64);
                var destination = new OriginalBaselineDestinationSelection(
                    "baseline-out",
                    OriginalBaselineDestinationOwner.EffectiveUserOnly,
                    outputs);

                await using var provider = new DesktopSecureStorageService(identity);
                var providerOwner = new object();
                var metadataOwner = new object();
                var instance = new object();
                var fixedOwner = new object();

                var binderSelection = LocalOriginalProfileDiscoveryInputs.CreateAquavelleDiscoverySelection(
                    fixedOwner,
                    destination,
                    LocalOriginalProfileDiscoveryInputs.CreateDistinctFixedReferences(),
                    [0, 1, 2, 3, 4, 5, 6],
                    new NoOpBinderStub(),
                    requireExistingDatabaseMember: true);
                var fixedMembers = binderSelection.FixedStorageMembers.ToArray();
                var rules = binderSelection.Rules.ToArray();
                var dbMember = fixedMembers[0];

                var sqlScope = new LocalOriginalProfileSqlScope(
                    identity, instance, 60UL, providerOwner, provider, dbMember, sqlBudget);
                var metadataLimits = new InitialProfileBaselineMetadataLimits(
                    MaximumMembers: 16,
                    MaximumProviders: 2,
                    MaximumMetadataBytes: 32768,
                    MaximumTotalFileBytes: 1024L * 1024L);
                var copiedFactsLimits = new OriginalBaselineCopiedMemberFactsLimits(1, 128);
                var metadataBinder = new InitialProfileBaselineMetadataBinder(
                    metadataOwner,
                    providerOwner,
                    sqlScope,
                    identity.CredentialService,
                    metadataLimits,
                    metadataOutputSlot: 12,
                    maximumMemberRequests: 128,
                    maximumPrefixBytes: 4096,
                    selectedCopiedMemberFactsLimits: copiedFactsLimits);

                var domainPolicy = new TestColdProfileDomainPolicy(sqlScope);
                var continuation = new TestContinuingChildInputs();
                var providerScope = new TestContinuingProviderScope();
                using var providerGate = new SemaphoreSlim(1, 1);
                using var writerGate = new SemaphoreSlim(1, 1);
                var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

                var options = BuildContinuingUnkeyedOptions(
                    identity,
                    instance,
                    provider,
                    providerOwner,
                    providerGate,
                    providerScope,
                    continuation,
                    dbMember,
                    realDir,
                    sentinelPath,
                    verifiedImagePath,
                    baselineLimits,
                    discoveryLimits,
                    bindingVersion: 60UL,
                    fixedMembersOverride: fixedMembers,
                    rulesOverride: rules,
                    destinationOverride: destination,
                    maximumStorageMembers: checked(fixedMembers.Length + maxDynamic),
                    providerOutputSlot: 11,
                    additionalDomainMetadataBinder: metadataBinder,
                    copiedFactsLimits: copiedFactsLimits);

                var frame = new DesktopExistingProfileCallFrame(
                    options, sqlScope, domainPolicy, writers, provider, metadataBinder);

                try
                {
                    Assert.Same(metadataBinder, frame.DomainMetadataBinder);
                    frame.ConstructOnce();
                    _ = await frame.CaptureOnceAsync();

                    Assert.True(metadataBinder.ContributionConstructionReturned);
                    Assert.True(metadataBinder.ContributionReceptionReturned);
                    Assert.Equal(60UL, metadataBinder.OriginalBindingVersion);
                    Assert.True(metadataBinder.OriginalStorageMemberCount >= 9);

                    var contribution = metadataBinder.Contribution!;
                    Assert.True(contribution.MetadataWriteReturned);
                    Assert.True(contribution.MemberRequestAttempts >= 9 + 3);
                    Assert.Null(contribution.FirstFailure);

                    var snapshot = contribution.InitialSnapshot!;
                    Assert.Equal(identity.CredentialService, snapshot.SelectedCredentialService);
                    Assert.Equal(60UL, snapshot.BindingVersion);
                    Assert.Equal(12, snapshot.MetadataOutputSlot);
                    Assert.Empty(snapshot.Providers); // Absent in Keychain (-25300) must not fabricate providers.

                    var membersByPath = snapshot.Members.ToDictionary(m => m.RelativePath, StringComparer.Ordinal);
                    Assert.Equal(InitialProfileBaselinePresence.CopiedPresent, membersByPath["aquavelle.db"].Presence);
                    Assert.Equal(ComputeSha256Hex(identity.DatabasePath), membersByPath["aquavelle.db"].Sha256);
                    Assert.Equal(new FileInfo(identity.DatabasePath).Length, membersByPath["aquavelle.db"].ByteLength);

                    Assert.Equal(InitialProfileBaselinePresence.CopiedPresent, membersByPath["language.json"].Presence);
                    Assert.Equal(ComputeSha256Hex(languagePath), membersByPath["language.json"].Sha256);
                    Assert.Equal(new FileInfo(languagePath).Length, membersByPath["language.json"].ByteLength);

                    Assert.Equal(InitialProfileBaselinePresence.CopiedPresent, membersByPath["presentation.json"].Presence);
                    Assert.Equal(ComputeSha256Hex(presentationPath), membersByPath["presentation.json"].Sha256);

                    Assert.Equal(InitialProfileBaselinePresence.CopiedPresent, membersByPath[pendingLangTmpName].Presence);
                    Assert.Equal(InitialProfileBaselineFileClass.PendingLanguage, membersByPath[pendingLangTmpName].FileClass);
                    Assert.Equal(ComputeSha256Hex(pendingLangTmpPath), membersByPath[pendingLangTmpName].Sha256);

                    var relativePendingDraft = $"connected-drafts/{pendingDraftName}";
                    Assert.Equal(InitialProfileBaselinePresence.CopiedPresent, membersByPath[relativePendingDraft].Presence);
                    Assert.Equal(InitialProfileBaselineFileClass.PendingDraft, membersByPath[relativePendingDraft].FileClass);
                    Assert.Equal(InitialDraftKeyAssociation.ExactKeyNotInInitialProviderRoster, membersByPath[relativePendingDraft].DraftKeyAssociation);
                    Assert.Equal($"cloud-drafts.v1.{accountHex}", membersByPath[relativePendingDraft].DraftKeyName);
                    Assert.Equal(ComputeSha256Hex(pendingDraftPath), membersByPath[relativePendingDraft].Sha256);

                    foreach (var absentPath in new[] { "aquavelle.db-wal", "aquavelle.db-shm", "language.json.aqpack.json", "gateway.json" })
                    {
                        Assert.Equal(InitialProfileBaselinePresence.KnownAbsent, membersByPath[absentPath].Presence);
                        Assert.Null(membersByPath[absentPath].Sha256);
                        Assert.Null(membersByPath[absentPath].ByteLength);
                    }

                    // Verify published metadata file inside baseline-out decodes round-trip cleanly via InitialProfileBaselineManifestCodec.
                    var serialized = InitialProfileBaselineManifestCodec.Serialize(snapshot, metadataLimits);
                    var roundTrip = InitialProfileBaselineManifestCodec.Parse(serialized, metadataLimits);
                    Assert.Equal(snapshot.Members.Count, roundTrip.Members.Count);

                    frame.ReceiveOriginalCompletedCaptureOnce();
                    frame.CompleteOriginalBootstrapReturnOnce();
                    continuation.Complete();
                    await frame.ReturnOnceAsync();
                    await frame.LifecycleFullTask!;
                    AssertAllEightSqlTeardownFlags(sqlScope);
                }
                finally
                {
                    continuation.Complete();
                    SqliteConnection.ClearAllPools();
                }
            }

            // Subcase B: Committed .draft missing its Keychain logical provider fails closed before publication.
            {
                var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r798-missing-key");
                EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, identity.ConnectedDraftsDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));

                await CreateInitializedSeededDatabaseAsync(identity);
                var realDir = ResolveRealPath(identity.DataDirectory);
                var sentinelPath = Path.Combine(realDir, "profile.lock");
                File.WriteAllBytes(sentinelPath, []);

                var accountHex = new string('a', 64);
                var committedDraftPath = Path.Combine(
                    identity.ConnectedDraftsDirectory,
                    $"{accountHex}-{new string('b', 64)}.draft");
                await File.WriteAllTextAsync(committedDraftPath, "{\"committed\":true}", Encoding.UTF8);

                var baselineLimits = new OriginalBaselineLimits(64, 2, 6, 2, 16, 4096);
                const int maxDynamic = 4;
                const int totalOutputs = 13;
                var discoveryLimits = new OriginalBaselineDiscoveryLimits(1, maxDynamic, 3, 64, 128, 512, 1, 2, totalOutputs, 7, 256, 1, 64);
                var sqlBudget = new LocalOriginalProfileSqlBudget(baselineLimits, discoveryLimits, 12, 4);

                var outputs = new OriginalBaselineOutputSelection[totalOutputs];
                for (var i = 0; i < outputs.Length; i++)
                    outputs[i] = new OriginalBaselineOutputSelection($"mf-{i}.tmp", $"mf-{i}.bin", 256UL * 1024UL, 64, 64, 64);
                var destination = new OriginalBaselineDestinationSelection(
                    "baseline-out",
                    OriginalBaselineDestinationOwner.EffectiveUserOnly,
                    outputs);

                await using var provider = new DesktopSecureStorageService(identity);
                var providerOwner = new object();
                var instance = new object();

                var binderSelection = LocalOriginalProfileDiscoveryInputs.CreateAquavelleDiscoverySelection(
                    new object(),
                    destination,
                    LocalOriginalProfileDiscoveryInputs.CreateDistinctFixedReferences(),
                    [0, 1, 2, 3, 4, 5, 6],
                    new NoOpBinderStub(),
                    requireExistingDatabaseMember: true);
                var fixedMembers = binderSelection.FixedStorageMembers.ToArray();
                var rules = binderSelection.Rules.ToArray();
                var dbMember = fixedMembers[0];

                var sqlScope = new LocalOriginalProfileSqlScope(
                    identity, instance, 61UL, providerOwner, provider, dbMember, sqlBudget);
                var metadataLimits = new InitialProfileBaselineMetadataLimits(16, 2, 32768, 1024L * 1024L);
                var copiedFactsLimits = new OriginalBaselineCopiedMemberFactsLimits(1, 128);
                var metadataBinder = new InitialProfileBaselineMetadataBinder(
                    new object(), providerOwner, sqlScope, identity.CredentialService,
                    metadataLimits, metadataOutputSlot: 12, maximumMemberRequests: 128,
                    maximumPrefixBytes: 4096, selectedCopiedMemberFactsLimits: copiedFactsLimits);

                var domainPolicy = new TestColdProfileDomainPolicy(sqlScope);
                var continuation = new TestContinuingChildInputs();
                var providerScope = new TestContinuingProviderScope();
                using var providerGate = new SemaphoreSlim(1, 1);
                using var writerGate = new SemaphoreSlim(1, 1);
                var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

                var options = BuildContinuingUnkeyedOptions(
                    identity, instance, provider, providerOwner, providerGate, providerScope, continuation,
                    dbMember, realDir, sentinelPath, verifiedImagePath, baselineLimits, discoveryLimits,
                    bindingVersion: 61UL,
                    fixedMembersOverride: fixedMembers,
                    rulesOverride: rules,
                    destinationOverride: destination,
                    maximumStorageMembers: checked(fixedMembers.Length + maxDynamic),
                    providerOutputSlot: 11,
                    additionalDomainMetadataBinder: metadataBinder,
                    copiedFactsLimits: copiedFactsLimits);

                var frame = new DesktopExistingProfileCallFrame(
                    options, sqlScope, domainPolicy, writers, provider, metadataBinder);

                try
                {
                    frame.ConstructOnce();
                    _ = await Assert.ThrowsAnyAsync<Exception>(() => frame.CaptureOnceAsync());
                    Assert.NotNull(metadataBinder.Contribution?.FirstFailure);
                    Assert.False(metadataBinder.Contribution!.MetadataWriteReturned);

                    continuation.Complete();
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.ReturnOnceAsync());
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.LifecycleFullTask!);
                    AssertAllEightSqlTeardownFlags(sqlScope);
                }
                finally
                {
                    continuation.Complete();
                    SqliteConnection.ClearAllPools();
                }
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDirectoryQuietly(tempRoot);
        }
    }

    private static async Task CreateInitializedSeededDatabaseAsync(
        LocalStorageIdentity identity,
        string? displayName = null)
    {
        var dbFactory = new LocalDatabaseFactory(identity.DatabasePath, useEncryption: false, keyProvider: null);
        var initializer = new DatabaseInitializationService(dbFactory);
        await initializer.InitializeAsync();
        if (!string.IsNullOrEmpty(displayName))
            _ = await new LocalProfileService(dbFactory).SaveAsync(displayName, Currency.INR);
        SqliteConnection.ClearAllPools();
    }

    private static void CreateDefaultSingleMemberSqlConfig(
        LocalStorageIdentity identity,
        out OriginalBaselineStorageMember dbMember,
        out OriginalBaselineLimits baselineLimits,
        out OriginalBaselineDiscoveryLimits discoveryLimits,
        out LocalOriginalProfileSqlBudget sqlBudget)
    {
        baselineLimits = new OriginalBaselineLimits(
            maximumDirectoryRows: 16,
            maximumContributions: 1,
            maximumOriginalTasks: 4,
            maximumResultReaders: 2,
            maximumErrorPairs: 16,
            chunkBytes: 4096);
        discoveryLimits = new OriginalBaselineDiscoveryLimits(
            directories: 0,
            files: 0,
            depth: 1,
            rowsPerDirectory: 16,
            totalRowsPerPass: 16,
            pathBytes: 128,
            references: 1,
            contributions: 1,
            outputs: 2,
            rules: 0,
            patternBytes: 1,
            capturedTokensPerRule: 0,
            binderRosterReadCalls: 4);
        sqlBudget = new LocalOriginalProfileSqlBudget(
            baselineLimits,
            discoveryLimits,
            actualMaximumProtectedProviderChecks: 12,
            actualMaximumIndependentSchemaObservations: 4);
        dbMember = new OriginalBaselineStorageMember(
            new object(),
            new object(),
            Path.GetFileName(identity.DatabasePath),
            OriginalBaselineMemberKind.CurrentData,
            OriginalBaselineAbsencePolicy.RefuseMissing,
            outputSlot: 0);
    }

    private static void AssertAllEightSqlTeardownFlags(LocalOriginalProfileSqlScope sqlScope)
    {
        Assert.True(sqlScope.OriginalRollbackEntered);
        Assert.True(sqlScope.OriginalRollbackReturned);
        Assert.Null(sqlScope.OriginalRollbackError);
        Assert.True(sqlScope.OriginalTransactionDisposeEntered);
        Assert.True(sqlScope.OriginalTransactionDisposeReturned);
        Assert.Null(sqlScope.OriginalTransactionDisposeError);
        Assert.True(sqlScope.OriginalCloseEntered);
        Assert.True(sqlScope.OriginalCloseReturned);
        Assert.Null(sqlScope.OriginalCloseError);
        Assert.True(sqlScope.OriginalConnectionDisposeEntered);
        Assert.True(sqlScope.OriginalConnectionDisposeReturned);
        Assert.Null(sqlScope.OriginalConnectionDisposeError);
    }

    private sealed class NoOpBinderStub : IOriginalBaselineProviderPlanBinder
    {
        public void BindOriginalExistingContributions(
            IOriginalBaselineReferenceCensus sameCensus,
            IOriginalBaselineDiscoveredStorageRoster sameRoster,
            IOriginalBaselineContributionPlanSink fixedSink)
        { }
    }

    private sealed class CallbackInterceptDomainPolicy(
        LocalOriginalProfileSqlScope sqlScope,
        Func<StartupDisposition> onObserve,
        Action<Exception>? onReturnFailedSqlPartials = null) : IDarwinColdProfileDomainPolicy
    {
        public StartupDisposition LastObservedStartup { get; private set; }
        public int FailedPartialCleanupInvocations { get; private set; }

        public StartupDisposition ObserveOriginalNonMigratingSchema()
        {
            var result = onObserve();
            LastObservedStartup = result;
            return result;
        }

        public void CheckOriginalPrivateOutputPolicy() { }
        public void CheckOriginalExistingKeyUsabilityAndRecovery(IOriginalBaselineReferenceCensus sameCensus) =>
            ArgumentNullException.ThrowIfNull(sameCensus);

        public void CheckOriginalEarlyExistingKeyAccessAndRecovery(
            object sameOwner, object sameInstance, ulong sameVersion,
            object sameProviderOwner, object sameProvider,
            IOriginalBaselineReferenceCensus sameCensus, OriginalBaselineExistingKeySelection sameSelection)
        { }

        public void CheckOriginalEarlyExistingKeyDelivery(
            object sameOwner, object sameInstance, ulong sameVersion,
            object sameProviderOwner, object sameProvider,
            IOriginalBaselineReferenceCensus sameCensus, OriginalBaselineExistingKeySelection sameSelection,
            object sameSqlScope)
        { }

        public void CheckOriginalEarlyStoreReturnContext(
            object sameOwner, object sameInstance, ulong sameVersion,
            object sameProviderOwner, object sameProvider, object sameSqlScope)
        { }

        public Task ReturnKnownFailedSqlPartialsOnceAsync(Exception actualOriginalFirst)
        {
            FailedPartialCleanupInvocations++;
            onReturnFailedSqlPartials?.Invoke(actualOriginalFirst);
            return sqlScope.ReturnKnownFailedSqlPartialsOnceAsync(actualOriginalFirst);
        }
    }

    private sealed class LoopBoundContinuingChildInputs(
        object continuationOperation,
        Task continuationFullTask) : IOriginalContinuingProfileChildInputs
    {
        public object OriginalContinuationOperation { get; } = continuationOperation;
        public Task OriginalContinuationFullTask { get; } = continuationFullTask;
        public object OriginalContinuingRecoveryOwner { get; } = new();
        public int NonReenteringCheckCount { get; private set; }

        public void CheckOriginalMutableUse(object sameOriginalOwnerFrame, object sameOriginalInstance, ulong sameOriginalBindingVersion) { }
        public void CheckOriginalMutableDrain(object sameOriginalOwnerFrame, object sameOriginalInstance, ulong sameOriginalBindingVersion) { }
        public void CheckOriginalMutableReturn(object sameOriginalOwnerFrame, object sameOriginalInstance, ulong sameOriginalBindingVersion) { }

        public void CheckOriginalNonReenteringContinuation(
            object sameOwner, object sameInstance, ulong sameVersion, object sameOperation, Task sameFullTask) =>
            NonReenteringCheckCount++;

        public void CheckOriginalIndependentContinuationJoin(
            object sameOwner, object sameInstance, ulong sameVersion, object sameOperation, Task sameFullTask) { }
        public void CheckOriginalChildPreparationEntry(object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation, Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId) { }
        public void CheckOriginalIndependentPreparationJoin(object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation, Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId, Task samePreparationFullTask) { }
        public void CheckOriginalChildAttachment(object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation, Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId, object sameChildOperation, Task actualChildFullTask) { }
        public void CheckOriginalChildUse(object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation, Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId, object sameChildOperation, Task actualChildFullTask, OriginalContinuingChildUsePhase phase) { }
        public void CheckOriginalIndependentChildEnd(object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation, Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId, object sameChildOperation, Task actualChildFullTask) { }
        public void CheckOriginalIndependentConsumerEnd(object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation, Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId, object actualConsumerOperation, Task actualConsumerFullTask) { }
        public void CheckOriginalFinalChildReceptionBarrier(object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation, Task sameGlobalFullTask, ulong closingIssuedThrough) { }
        public void CheckOriginalContinuingRecoveryUse(object sameRecoveryOwner, object sameOwner, object sameInstance, ulong sameBindingVersion, object sameGlobalOperation, Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong sameChildId, int actualLegOrdinal, OriginalCompoundLegKind actualLegKind, OriginalCompoundIntentKind actualIntent, OriginalContinuingTargetToken sameTarget, OriginalContinuingRecoveryPhase phase) { }
        public void CheckOriginalIndependentCurrentRecoveryReturn(object sameRecoveryOwner, object sameOwner, object sameInstance, ulong sameBindingVersion, object sameGlobalOperation, Task sameGlobalFullTask, ulong closingTargetIssuedThrough, ulong closingStateRevision) { }
    }

    private sealed class SingleThreadSynchronizationContext : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public override void Send(SendOrPostCallback d, object? state) =>
            throw new NotSupportedException("Synchronous cross-thread Send is supported.");

        public void Run(Func<Task> body)
        {
            var task = body();
            task.ContinueWith(_ => _queue.CompleteAdding(), TaskScheduler.Default);
            foreach (var (callback, state) in _queue.GetConsumingEnumerable())
                callback(state);
            task.GetAwaiter().GetResult();
        }
    }

    [Fact]
    public async Task LocalOriginalProfileSqlScope_R940_OpenedHandleVerification_DetectsInodeSwapWritableMemoryAndSymlink()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        Assert.Null(CaptureDarwinFrameHead());
        Assert.True(
            DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                AppContext.BaseDirectory,
                out var verifiedImagePath,
                out _,
                out var resolveError),
            resolveError);

        var tempRoot = CreatePrivateTempDirectory("aq-r940-handle");
        try
        {
            // 1) Direct negative handle checks against real SqliteConnection instances (writable, :memory:, leaf symlink).
            var directDir = Path.Combine(tempRoot, "direct");
            EnsurePrivateDirectoryHierarchy(tempRoot, directDir);
            var realDb = Path.Combine(directDir, "aquavelle.db");
            await using (var rwConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = realDb, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString()))
            {
                rwConn.Open();
                using var cmd = rwConn.CreateCommand();
                cmd.CommandText = "CREATE TABLE IF NOT EXISTS T(Id INTEGER PRIMARY KEY);";
                cmd.ExecuteNonQuery();
                Assert.Throws<InvalidOperationException>(() =>
                    LocalOriginalProfileSqlScope.VerifyOpenedHandleCorrespondence(rwConn, realDb, "aquavelle.db"));
            }

            await using (var memConn = new SqliteConnection("Data Source=:memory:"))
            {
                memConn.Open();
                Assert.Throws<InvalidOperationException>(() =>
                    LocalOriginalProfileSqlScope.VerifyOpenedHandleCorrespondence(memConn, realDb, "aquavelle.db"));
            }

            var symDir = Path.Combine(tempRoot, "sym");
            EnsurePrivateDirectoryHierarchy(tempRoot, symDir);
            var symDb = Path.Combine(symDir, "aquavelle.db");
            File.CreateSymbolicLink(symDb, realDb);
            await using (var roSymConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = symDb, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
            {
                roSymConn.Open();
                Assert.Throws<InvalidOperationException>(() =>
                    LocalOriginalProfileSqlScope.VerifyOpenedHandleCorrespondence(roSymConn, symDb, "aquavelle.db"));
            }

            // 2) Live SQL scope verifies opened handle (dev, ino, sqlite3_db_readonly, sqlite3_db_filename) and fails if file inode swaps mid-loan.
            var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r940-swap");
            EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
            EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));
            await CreateInitializedSeededDatabaseAsync(identity);

            var realProfileDir = ResolveRealPath(identity.DataDirectory);
            var realDbPath = Path.Combine(realProfileDir, "aquavelle.db");
            var hostFacts = LocalOriginalProfileSqlScope.InspectDarwinHostFileIdentity(realDbPath);
            var sentinelPath = Path.Combine(realProfileDir, "profile.lock");
            File.WriteAllBytes(sentinelPath, []);

            // Create replacement database with distinct inode before Capture so swapping during Observe fails correspondence cleanly.
            var swapSourcePath = Path.Combine(tempRoot, "replacement.db");
            await using (var repl = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = swapSourcePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString()))
            {
                repl.Open();
                using var cmd = repl.CreateCommand();
                cmd.CommandText = "CREATE TABLE Repl(Id INTEGER PRIMARY KEY);";
                cmd.ExecuteNonQuery();
            }

            CreateDefaultSingleMemberSqlConfig(
                identity,
                out var dbMember,
                out var baselineLimits,
                out var discoveryLimits,
                out var sqlBudget);

            var provider = new DesktopSecureStorageService(identity);
            try
            {
                // Subcase A: mismatched expected host inode must fail during Prepare before BeginTransaction/Observe.
                var mismatchInstance = new object();
                var mismatchProviderOwner = new object();
                var mismatchScope = new LocalOriginalProfileSqlScope(
                    identity, mismatchInstance, 901UL, mismatchProviderOwner, provider, dbMember, sqlBudget);
                mismatchScope.BindExpectedHostFileIdentityOnce(hostFacts.Device, hostFacts.Inode + 9999UL, hostFacts.CanonicalParentDirectory);
                var mismatchPolicy = new CallbackInterceptDomainPolicy(mismatchScope, () => StartupDisposition.CurrentSchemaNoMigration);
                var mismatchCont = new TestContinuingChildInputs();
                using var pgMismatch = new SemaphoreSlim(1, 1);
                using var wgMismatch = new SemaphoreSlim(1, 1);
                var mismatchOptions = BuildContinuingUnkeyedOptions(
                    identity, mismatchInstance, provider, mismatchProviderOwner, pgMismatch, new TestContinuingProviderScope(),
                    mismatchCont, dbMember, realProfileDir, sentinelPath, verifiedImagePath,
                    baselineLimits, discoveryLimits, bindingVersion: 901UL);
                var mismatchFrame = new DesktopExistingProfileCallFrame(
                    mismatchOptions, mismatchScope, mismatchPolicy, new CooperatingProfileWriterRegistry(wgMismatch, 1, 4), provider);

                mismatchFrame.ConstructOnce();
                await Assert.ThrowsAnyAsync<Exception>(() => mismatchFrame.CaptureOnceAsync());
                mismatchCont.Complete();
                await Assert.ThrowsAnyAsync<Exception>(() => mismatchFrame.ReturnOnceAsync());
                await Assert.ThrowsAnyAsync<Exception>(() => mismatchFrame.LifecycleFullTask!);
                Assert.True(mismatchScope.OriginalOpenReturned);
                Assert.False(mismatchScope.OriginalTransactionConstructionEntered);
                Assert.False(mismatchScope.OriginalRollbackEntered);
                Assert.False(mismatchScope.OriginalTransactionDisposeEntered);
                Assert.True(mismatchScope.OriginalCloseEntered);
                Assert.True(mismatchScope.OriginalCloseReturned);
                Assert.Null(mismatchScope.OriginalCloseError);
                Assert.True(mismatchScope.OriginalConnectionDisposeEntered);
                Assert.True(mismatchScope.OriginalConnectionDisposeReturned);
                Assert.Null(mismatchScope.OriginalConnectionDisposeError);

                // Subcase B: swapping aquavelle.db inode after Open fails ObserveOriginalNonMigratingSchema immediately.
                var swapIdentity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r940-swap-b");
                EnsurePrivateDirectoryHierarchy(tempRoot, swapIdentity.DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(swapIdentity.DataDirectory, "baseline-out"));
                await CreateInitializedSeededDatabaseAsync(swapIdentity);

                var swapRealDir = ResolveRealPath(swapIdentity.DataDirectory);
                var swapDbPath = Path.Combine(swapRealDir, "aquavelle.db");
                var swapHostFacts = LocalOriginalProfileSqlScope.InspectDarwinHostFileIdentity(swapDbPath);
                var swapSentinelPath = Path.Combine(swapRealDir, "profile.lock");
                File.WriteAllBytes(swapSentinelPath, []);

                var swapInstance = new object();
                var swapProviderOwner = new object();
                var swapProvider = new DesktopSecureStorageService(swapIdentity);
                try
                {
                    var swapScope = new LocalOriginalProfileSqlScope(
                        swapIdentity, swapInstance, 902UL, swapProviderOwner, swapProvider, dbMember, sqlBudget);
                    swapScope.BindExpectedHostFileIdentityOnce(swapHostFacts.Device, swapHostFacts.Inode, swapHostFacts.CanonicalParentDirectory);

                    var observeCalls = 0;
                    var swapPolicy = new CallbackInterceptDomainPolicy(swapScope, () =>
                    {
                        observeCalls++;
                        var initialObs = swapScope.ObserveOriginalNonMigratingSchema();
                        Assert.Equal(StartupDisposition.CurrentSchemaNoMigration, initialObs);
                        Assert.NotNull(swapScope.OpenedHandleObservation);
                        Assert.Equal(1, swapScope.OpenedHandleObservation!.Value.MainReadOnlyState);
                        Assert.Equal(swapHostFacts.Inode, swapScope.OpenedHandleObservation!.Value.FileInode);

                        // Swap the underlying file at the same path to allocate a different Darwin inode.
                        File.Move(swapSourcePath, swapDbPath, overwrite: true);
                        _ = swapScope.ObserveOriginalNonMigratingSchema();
                        return StartupDisposition.CurrentSchemaNoMigration;
                    });

                    var swapCont = new TestContinuingChildInputs();
                    using var pgSwap = new SemaphoreSlim(1, 1);
                    using var wgSwap = new SemaphoreSlim(1, 1);
                    var swapOptions = BuildContinuingUnkeyedOptions(
                        swapIdentity, swapInstance, swapProvider, swapProviderOwner, pgSwap, new TestContinuingProviderScope(),
                        swapCont, dbMember, swapRealDir, swapSentinelPath, verifiedImagePath,
                        baselineLimits, discoveryLimits, bindingVersion: 902UL);
                    var swapFrame = new DesktopExistingProfileCallFrame(
                        swapOptions, swapScope, swapPolicy, new CooperatingProfileWriterRegistry(wgSwap, 1, 4), swapProvider);

                    swapFrame.ConstructOnce();
                    await Assert.ThrowsAnyAsync<Exception>(() => swapFrame.CaptureOnceAsync());
                    Assert.True(observeCalls >= 1);
                    swapCont.Complete();
                    await Assert.ThrowsAnyAsync<Exception>(() => swapFrame.ReturnOnceAsync());
                    await Assert.ThrowsAnyAsync<Exception>(() => swapFrame.LifecycleFullTask!);
                    AssertAllEightSqlTeardownFlags(swapScope);
                }
                finally
                {
                    await swapProvider.DisposeAsync();
                }

                // 3) Wrong leaf, positive InspectDarwinHostFileIdentity + VerifyOpenedHandleCorrespondence,
                // and Desktop startup (AcquireProtectedDesktopSession / RunDesktopMain) SQL schema/handle verification.
                var v3Identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r940-desktop-v3");
                EnsurePrivateDirectoryHierarchy(tempRoot, v3Identity.DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, v3Identity.ConnectedDraftsDirectory);
                await CreateInitializedSeededDatabaseAsync(v3Identity, displayName: "Desktop R940 Owner");

                var realV3Dir = ResolveRealPath(v3Identity.DataDirectory);
                var realV3Db = Path.Combine(realV3Dir, "aquavelle.db");
                var v3HostFacts = LocalOriginalProfileSqlScope.InspectDarwinHostFileIdentity(realV3Db);
                Assert.True(v3HostFacts.Inode != 0);
                Assert.Equal(realV3Dir, v3HostFacts.CanonicalParentDirectory);

                await using (var roV3Conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = realV3Db, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
                {
                    roV3Conn.Open();
                    var obs = LocalOriginalProfileSqlScope.VerifyOpenedHandleCorrespondence(roV3Conn, realV3Db, "aquavelle.db", v3HostFacts);
                    Assert.Equal(1, obs.MainReadOnlyState);
                    Assert.Equal(v3HostFacts.Device, obs.FileDevice);
                    Assert.Equal(v3HostFacts.Inode, obs.FileInode);
                    Assert.Equal(realV3Dir, obs.CanonicalParentPath);

                    // Wrong leaf mismatch MUST refuse.
                    Assert.Throws<InvalidOperationException>(() =>
                        LocalOriginalProfileSqlScope.VerifyOpenedHandleCorrespondence(roV3Conn, realV3Db, "other.db", v3HostFacts));

                    // Parent inode drift against priorCaptured MUST refuse.
                    var driftedPrior = obs with { ParentInode = obs.ParentInode + 1UL };
                    Assert.Throws<InvalidOperationException>(() =>
                        LocalOriginalProfileSqlScope.VerifyOpenedHandleCorrespondence(roV3Conn, realV3Db, "aquavelle.db", v3HostFacts, driftedPrior));
                }
                SqliteConnection.ClearAllPools();

                using (var desktopSession = DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                           v3Identity,
                           AppContext.BaseDirectory,
                           tempRoot))
                {
                    Assert.NotNull(desktopSession);
                    Assert.Equal(StartupDisposition.CurrentSchemaNoMigration, desktopSession!.ObservedStartupDisposition);
                    desktopSession.Admission.VerifyCurrentProfileAccess(desktopSession.SelectedInstance);
                }
                Assert.Null(CaptureDarwinFrameHead());

                // Replacing aquavelle.db with a symlink MUST fail closed during Desktop startup before entering desktop lifetime.
                var symDesktopIdentity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r940-desktop-sym");
                EnsurePrivateDirectoryHierarchy(tempRoot, symDesktopIdentity.DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, symDesktopIdentity.ConnectedDraftsDirectory);
                File.CreateSymbolicLink(symDesktopIdentity.DatabasePath, realV3Db);
                Assert.ThrowsAny<Exception>(() =>
                    DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                        symDesktopIdentity,
                        AppContext.BaseDirectory,
                        tempRoot));
                Assert.Throws<InvalidOperationException>(() =>
                    LocalOriginalProfileSqlScope.InspectDarwinHostFileIdentity(symDesktopIdentity.DatabasePath));
                var symEntered = false;
                Assert.ThrowsAny<Exception>(() =>
                    Program.RunDesktopMain(
                        ["--development-profile", "r940-desktop-sym"],
                        startDesktopLifetime: (_, _) => { symEntered = true; },
                        identityScopeOverride: _ => symDesktopIdentity,
                        existingAncestorRootOverride: tempRoot,
                        stagedOrArtifactsRoot: AppContext.BaseDirectory));
                Assert.False(symEntered);
                Assert.Null(CaptureDarwinFrameHead());
            }
            finally
            {
                await provider.DisposeAsync();
                SqliteConnection.ClearAllPools();
            }
        }
        finally
        {
            DeleteDirectoryBestEffort(tempRoot);
            Assert.Null(CaptureDarwinFrameHead());
        }
    }

    [Fact]
    public async Task DesktopSecureStorageService_R785_LiveKeychainScopeC1452OptionalReadAndDiscoveryCensus_EnforceCanonicalAccountsAndZeroLeak()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        Assert.Null(CaptureDarwinFrameHead());

        Assert.True(
            DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                AppContext.BaseDirectory,
                out var verifiedImagePath,
                out _,
                out var resolveError),
            resolveError);

        var tempRoot = CreatePrivateTempDirectory("aq-r785-keychain");
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, $"r785-{Guid.NewGuid():N}"[..16]);
        var sessionKey = "cloud-session.v1." + Convert.ToHexString(SHA256.HashData("https://gateway.example\nnative\ncallback"u8));
        var draftPartition = new string('a', 64);
        var draftKey = "cloud-drafts.v1." + draftPartition;
        var wrongCaseSessionKey = "cloud-session.v1." + new string('a', 64);
        var wrongCaseDraftKey = "cloud-drafts.v1." + new string('A', 64);
        const string unknownAccount = "aquavelle.db.key";

        var createdAccounts = new List<string>();
        try
        {
            EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
            EnsurePrivateDirectoryHierarchy(tempRoot, identity.ConnectedDraftsDirectory);
            EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));
            await CreateInitializedSeededDatabaseAsync(identity);

            var realProfileDir = ResolveRealPath(identity.DataDirectory);
            var sentinelPath = Path.Combine(realProfileDir, "profile.lock");
            File.WriteAllBytes(sentinelPath, []);

            await using var provider = new DesktopSecureStorageService(identity);
            var providerOwner = new object();
            var baselineLimits = new OriginalBaselineLimits(16, 2, 4, 2, 16, 4096);
            var discoveryLimits = new OriginalBaselineDiscoveryLimits(1, 1, 3, 32, 64, 512, 2, 2, 7, 2, 64, 1, 8);
            var sqlBudget = new LocalOriginalProfileSqlBudget(baselineLimits, discoveryLimits, 6, 4);
            var destination = new OriginalBaselineDestinationSelection(
                "baseline-out",
                OriginalBaselineDestinationOwner.EffectiveUserOnly,
                [
                    new OriginalBaselineOutputSelection("f0.tmp", "f0.bin", 65536UL, 32, 32, 32),
                    new OriginalBaselineOutputSelection("f1.tmp", "f1.bin", 65536UL, 32, 32, 32),
                    new OriginalBaselineOutputSelection("f2.tmp", "f2.bin", 65536UL, 32, 32, 32),
                    new OriginalBaselineOutputSelection("f3.tmp", "f3.bin", 65536UL, 32, 32, 32),
                    new OriginalBaselineOutputSelection("f4.tmp", "f4.bin", 65536UL, 32, 32, 32),
                    new OriginalBaselineOutputSelection("f5.tmp", "f5.bin", 65536UL, 32, 32, 32),
                    new OriginalBaselineOutputSelection("f6.tmp", "f6.bin", 65536UL, 32, 32, 32)
                ]);

            var selection = LocalOriginalProfileDiscoveryInputs.CreateAquavelleDiscoverySelection(
                new object(),
                destination,
                LocalOriginalProfileDiscoveryInputs.CreateDistinctFixedReferences(),
                [0, 1, 2, 3, 4, 5, 6],
                new NoOpBinderStub(),
                requireExistingDatabaseMember: true);
            var sqlScope = new LocalOriginalProfileSqlScope(
                identity, new object(), 785UL, providerOwner, provider, selection.FixedStorageMembers[0], sqlBudget);
            var discoveryInputs = new LocalOriginalProfileDiscoveryInputs(
                identity,
                new object(),
                new object(),
                providerOwner,
                () => provider,
                785UL,
                sqlScope,
                baselineLimits,
                discoveryLimits,
                destination,
                LocalOriginalProfileDiscoveryInputs.CreateDistinctFixedReferences(),
                [0, 1, 2, 3, 4, 5, 6],
                new NoOpBinderStub(),
                continuationScope: new TestContinuingChildInputs(),
                requireExistingDatabaseMember: true);

            // 1) -25300 absent key -> enumeration & census return 0 rows cleanly without error.
            Assert.Empty(provider.EnumerateValidatedKeychainAccountsNonInteractive());
            var emptyErrors = new RecordingFailureReceiver();
            var emptyCensus = await discoveryInputs.StartOriginalExistingReferenceCensus(emptyErrors);
            Assert.Empty(emptyCensus.ReceivedDistinctReferences);
            discoveryInputs.CheckOriginalExistingKeyUsabilityAndRecovery(emptyCensus);
            emptyCensus.ReturnOriginalCensusReadUseOnce();
            Assert.Null(emptyErrors.First);

            // 2) Orphan committed .draft file missing Keychain draft key -> census refuses & records failure.
            var orphanDraftPath = Path.Combine(identity.ConnectedDraftsDirectory, $"{draftPartition}-{new string('b', 64)}.draft");
            await File.WriteAllTextAsync(orphanDraftPath, "{\"draft\":\"orphan\"}", Encoding.UTF8);
            var orphanErrors = new RecordingFailureReceiver();
            await Assert.ThrowsAsync<InvalidDataException>(() => discoveryInputs.StartOriginalExistingReferenceCensus(orphanErrors));
            Assert.IsType<InvalidDataException>(orphanErrors.First);

            // 3) Store canonical draft + session keys in live macOS Keychain; verify census + C1452 optional read (absent vs present) with zero AsyncLocal leak.
            await provider.SetAsync(draftKey, "{\"body\":\"draft-secret\"}");
            createdAccounts.Add(draftKey);
            var presentSessionPayload = "{\"accessToken\":\"tok-live-r785\",\"refreshToken\":null,\"expiresAtUtc\":\"2030-01-01T00:00:00Z\"}";
            await provider.SetAsync(sessionKey, presentSessionPayload);
            createdAccounts.Add(sessionKey);

            var presentErrors = new RecordingFailureReceiver();
            var presentCensus = await discoveryInputs.StartOriginalExistingReferenceCensus(presentErrors);
            Assert.Equal(2, presentCensus.ReceivedDistinctReferences.Count);
            discoveryInputs.CheckOriginalInputsCurrent();
            discoveryInputs.CheckOriginalExistingKeyUsabilityAndRecovery(presentCensus);
            presentCensus.ReturnOriginalCensusReadUseOnce();

            // Verify no-UI read access enforcement when denied.
            provider.SetDenyNonInteractiveReadAccessForTest(true);
            Assert.Throws<InvalidOperationException>(() => provider.RequireOriginalExistingReadAccess(providerOwner, provider));
            provider.SetDenyNonInteractiveReadAccessForTest(false);

            // C1452 live optional Keychain read via DarwinProtectedProviderSelection.CreateContinuingWithCloudFamily:
            Assert.Null(CaptureDarwinFrameHead());
            Assert.Throws<ArgumentException>(() =>
                provider.CreateContinuingWithCloudFamilySelection(
                    providerOwner, new object(), new object(), new SemaphoreSlim(1, 1),
                    exactCloudAccounts: [unknownAccount]));
            Assert.Throws<ArgumentException>(() =>
                provider.CreateContinuingWithCloudFamilySelection(
                    providerOwner, new object(), new object(), new SemaphoreSlim(1, 1),
                    exactCloudAccounts: [wrongCaseSessionKey]));

            // Remove ConnectedDrafts before unruled C1452 baseline discovery so DataDirectory holds only aquavelle.db, profile.lock, baseline-out.
            if (Directory.Exists(identity.ConnectedDraftsDirectory))
                Directory.Delete(identity.ConnectedDraftsDirectory, recursive: true);

            using var c1452Gate = new SemaphoreSlim(1, 1);
            using var writerGate = new SemaphoreSlim(1, 1);
            var c1452Instance = new object();
            var c1452DbOnly = new[]
            {
                new OriginalBaselineStorageMember(
                    new object(), new object(), "aquavelle.db",
                    OriginalBaselineMemberKind.CurrentData, OriginalBaselineAbsencePolicy.RefuseMissing, outputSlot: 0)
            };
            var c1452BaselineLimits = new OriginalBaselineLimits(16, 2, 4, 2, 16, 4096);
            var c1452DiscoveryLimits = new OriginalBaselineDiscoveryLimits(0, 0, 1, 16, 32, 256, 2, 2, 4, 0, 64, 0, 8);
            var c1452SqlBudget = new LocalOriginalProfileSqlBudget(c1452BaselineLimits, c1452DiscoveryLimits, 6, 4);
            var c1452SqlScope = new LocalOriginalProfileSqlScope(
                identity, c1452Instance, 786UL, providerOwner, provider, c1452DbOnly[0], c1452SqlBudget);
            var c1452Policy = new TestColdProfileDomainPolicy(c1452SqlScope);
            var c1452Cont = new TestContinuingChildInputs();
            var c1452ContinuingSel = new DarwinProtectedProviderContinuingSelection(
                maximumOpenChildren: 4, maximumConcurrentPreparations: 1, maximumEpochsPerChild: 3,
                maximumConsumersPerChild: 1, maximumWorksPerChild: 1, maximumReadersPerChild: 1,
                maximumLegsPerCompound: 3, maximumParticipantsPerCompound: 2, maximumCurrentTargets: 4,
                maximumStatePayloads: 4, maximumValueBytes: 4096, maximumNameBytes: 128,
                maximumAttributeKeys: 13, maximumSearchListEntries: 16, maximumIntentBytes: 64,
                maximumCreationApplications: 1, maximumCreationDescriptorBytes: 64, maximumCreationPathBytes: 1024,
                selectedKeychainIndex: 0);
            var c1452ProviderSel = provider.CreateContinuingWithCloudFamilySelection(
                providerOwner, new object(), new object(), c1452Gate,
                exactCloudAccounts: [sessionKey],
                contributionOutputSlots: [2, 3],
                exactContinuingSelection: c1452ContinuingSel,
                maximumRows: 2,
                maximumValueBytes: 4096,
                maximumStorageMembers: 1);

            var c1452Roots = DarwinProfileNativeAdmission.CreateRootWalkSegments(realProfileDir, DarwinOwnerSelection.RootOrEffectiveUser);
            var c1452Roster = LocalOriginalProfileDiscoveryInputs.CreateRosterEntries("profile.lock", c1452DbOnly, DarwinEntryIntent.ExistingOnly);
            var c1452Dest = new OriginalBaselineDestinationSelection(
                "baseline-out",
                OriginalBaselineDestinationOwner.EffectiveUserOnly,
                [
                    new OriginalBaselineOutputSelection("db.tmp", "db.bin", 256UL * 1024UL, 64, 64, 128),
                    new OriginalBaselineOutputSelection("p1.tmp", "p1.bin", 65536UL, 32, 32, 32),
                    new OriginalBaselineOutputSelection("p2.tmp", "p2.bin", 65536UL, 32, 32, 32),
                    new OriginalBaselineOutputSelection("p3.tmp", "p3.bin", 65536UL, 32, 32, 32)
                ]);
            var c1452Options = new DarwinColdProfileConstructionOptions(
                DarwinColdProfileConstructionMode.ContinuingExistingUnkeyedStore,
                new object(), c1452Instance, 786UL, new object(), new object(), new object(), providerOwner,
                () => provider, [new object()], verifiedImagePath, sentinelPath, DarwinOwnerSelection.RootOnly,
                c1452Roots, c1452Roster, c1452DbOnly, [], [], c1452Dest, c1452ProviderSel, null, c1452Cont,
                static () => { }, static () => { }, null,
                maximumLifetimeWriters: 1, maximumErrors: 16, maximumDataLeaves: 1, maximumResourcesPerCut: 1, externalUseCapacity: 4,
                baselineLimits: c1452BaselineLimits,
                discoveryLimits: c1452DiscoveryLimits,
                copiedFactsLimits: new OriginalBaselineCopiedMemberFactsLimits(0, 0));

            var construction = DarwinColdProfileConstruction.CreateContinuingExistingProfile(
                c1452Options, c1452SqlScope, c1452Policy, new CooperatingProfileWriterRegistry(writerGate, 1, 4),
                c1452SqlScope.SelectedCurrentDataMember, c1452SqlScope.MaximumSqlCheckAttempts);
            c1452SqlScope.BindOriginalConstructionOnce(construction);
            construction.ConstructOnce();
            var captureTask = construction.CaptureOnceAsync();
            await captureTask;
            construction.BorrowOriginalCompletedContinuingCapture(captureTask, out _, out _, out _, out var startup);
            Assert.Equal(StartupDisposition.CurrentSchemaNoMigration, startup);
            var binding = construction.OriginalContinuingCompoundProviderBinding;
            binding.CompleteOriginalBootstrapReturnOnce();

            // Subcase C1452-Absent (-25300): domain tail MUST remain unentered.
            var absentTargetAccount = "cloud-session.v1." + new string('F', 64);
            var absChildOwner = new object();
            var absChildOp = new object();
            var absDecoderOwner = new object();
            var absPrepTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var absFullTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var absIntent = provider.CreateOptionalProviderReadThenDomainDecodeIntent(
                absChildOwner, absChildOp, new object(), absentTargetAccount,
                new OriginalCompoundParticipant(absChildOwner, new object()),
                new OriginalCompoundParticipant(absDecoderOwner, new object()),
                "aq-r785-abs"u8);
            var absReq = new OriginalContinuingChildRequest(
                absChildOwner, new object(), absChildOp, absPrepTcs.Task, absIntent,
                c1452Cont.OriginalContinuingRecoveryOwner, OriginalContinuingRecoveryRetention.SourceOwnedCurrentPrefix,
                epochs: 1, consumers: 1, works: 0, readers: 1);
            Assert.Equal(OriginalCompoundReservationDisposition.AdmittedMemoryOnly, binding.TryReserveOriginalChild(absReq, out var rawAbsent));
            var absOp = Assert.IsAssignableFrom<IOriginalContinuingOptionalReadThenDecodeOperation>(rawAbsent);
            absOp.PrepareOriginalChildGraphOnce();
            absPrepTcs.SetResult();
            absOp.CompleteOriginalPreparationReturnOnce();
            absOp.AttachOriginalFullTask(absChildOp, absFullTcs.Task);
            var absToken = absOp.ReadOriginalTargetToken(0);
            absOp.BeginOriginalLeg(0);
            var absObs = absOp.ExecuteOriginalProviderEpoch(0, 0, new OriginalContinuingProviderEpochRequest(
                OriginalProviderEpochKind.ReadExisting, 0, absToken, absToken.SourceStateRevision, new object(), 4096,
                ReadOnlySpan<byte>.Empty, null, null));
            Assert.Equal(-25300, absObs.NativeStatus);
            var absReceipt = absOp.ReadOriginalOptionalReadReceipt(0);
            Assert.Equal(OriginalOptionalProviderReadPresence.ObservedAbsent, absReceipt.Presence);
            Assert.Equal(OriginalOptionalDomainTailState.NotEnteredBecauseObservedAbsent, absReceipt.DomainTailState);
            Assert.Equal(OriginalCompoundDisposition.AdmittedNotStarted, absOp.ReadOriginalLeg(1).Disposition);
            absFullTcs.SetResult();
            absOp.EndOriginalChildUseOnce();

            // Subcase C1452-Present: domain leg decodes exact Keychain session payload via reader.
            var presChildOwner = new object();
            var presChildOp = new object();
            var presDecoderOwner = new object();
            var presDecoderReceipt = new object();
            var presPrepTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var presFullTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var presDomainTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var presIntent = provider.CreateOptionalProviderReadThenDomainDecodeIntent(
                presChildOwner, presChildOp, new object(), sessionKey,
                new OriginalCompoundParticipant(presChildOwner, new object()),
                new OriginalCompoundParticipant(presDecoderOwner, new object()),
                "aq-r785-pres"u8);
            var presReq = new OriginalContinuingChildRequest(
                presChildOwner, new object(), presChildOp, presPrepTcs.Task, presIntent,
                c1452Cont.OriginalContinuingRecoveryOwner, OriginalContinuingRecoveryRetention.SourceOwnedCurrentPrefix,
                epochs: 1, consumers: 1, works: 0, readers: 1);
            Assert.Equal(OriginalCompoundReservationDisposition.AdmittedMemoryOnly, binding.TryReserveOriginalChild(presReq, out var rawPres));
            var presOp = Assert.IsAssignableFrom<IOriginalContinuingOptionalReadThenDecodeOperation>(rawPres);
            presOp.PrepareOriginalChildGraphOnce();
            presPrepTcs.SetResult();
            presOp.CompleteOriginalPreparationReturnOnce();
            presOp.AttachOriginalFullTask(presChildOp, presFullTcs.Task);
            var presToken = presOp.ReadOriginalTargetToken(0);
            presOp.BeginOriginalLeg(0);
            var presObs = presOp.ExecuteOriginalProviderEpoch(0, 0, new OriginalContinuingProviderEpochRequest(
                OriginalProviderEpochKind.ReadExisting, 0, presToken, presToken.SourceStateRevision, new object(), 4096,
                ReadOnlySpan<byte>.Empty, null, null));
            Assert.Equal(0, presObs.NativeStatus);
            var presReceipt = presOp.ReadOriginalOptionalReadReceipt(0);
            Assert.Equal(OriginalOptionalProviderReadPresence.Present, presReceipt.Presence);
            Assert.Equal(OriginalOptionalDomainTailState.Required, presReceipt.DomainTailState);

            presOp.BeginOriginalLeg(1);
            presOp.ReceiveOriginalParticipantReceipt(1, presDecoderReceipt, presDomainTcs.Task);
            var consumer = presOp.AttachOriginalScopedConsumerOnce(0, 0, presDecoderOwner, presChildOp, presDecoderReceipt, presDomainTcs.Task);
            var reader = presOp.BorrowOriginalEpochReadUseOnce(0, consumer);
            var readBuf = new byte[reader.ReceivedByteCount];
            var copied = reader.CopyOriginalReceivedBytes(readBuf);
            Assert.Equal(Encoding.UTF8.GetBytes(presentSessionPayload).Length, copied);
            Assert.Equal(presentSessionPayload, Encoding.UTF8.GetString(readBuf, 0, copied));
            reader.ReturnOriginalReadUseOnce();
            presDomainTcs.SetResult();
            presOp.ReceiveOriginalParticipantOutcome(1, new OriginalCompoundLegObservation(
                presDecoderOwner, presChildOp, presDecoderReceipt, presDomainTcs.Task, presDecoderReceipt,
                null, null, OriginalCompoundDisposition.KnownOrderedReturn,
                true, true, true, true, true, false));
            consumer.EndOriginalConsumerUseOnce();
            presFullTcs.SetResult();
            presOp.EndOriginalChildUseOnce();

            c1452Cont.Complete();
            await construction.ReturnOnceAsync();
            if (construction.OriginalLifecycleFullTask is { } c1452Lifecycle)
                await c1452Lifecycle;
            AssertAllEightSqlTeardownFlags(c1452SqlScope);
            Assert.Null(CaptureDarwinFrameHead());

            // 4) Wrong case and unknown account ("aquavelle.db.key") in Keychain MUST refuse enumeration and census cleanly.
            await provider.SetAsync(wrongCaseSessionKey, "{\"accessToken\":\"bad-case\"}");
            createdAccounts.Add(wrongCaseSessionKey);
            Assert.Throws<InvalidOperationException>(() => provider.EnumerateValidatedKeychainAccountsNonInteractive());
            Assert.True(await provider.RemoveAsync(wrongCaseSessionKey));

            await provider.SetAsync(wrongCaseDraftKey, "{\"body\":\"bad-case-draft\"}");
            createdAccounts.Add(wrongCaseDraftKey);
            Assert.Throws<InvalidOperationException>(() => provider.EnumerateValidatedKeychainAccountsNonInteractive());
            Assert.True(await provider.RemoveAsync(wrongCaseDraftKey));

            MacKeychain.Write(identity.CredentialService, unknownAccount, "forbidden-db-key-material");
            createdAccounts.Add(unknownAccount);
            Assert.Throws<InvalidOperationException>(() => provider.EnumerateValidatedKeychainAccountsNonInteractive());
            var badAccountErrors = new RecordingFailureReceiver();
            await Assert.ThrowsAsync<InvalidOperationException>(() => discoveryInputs.StartOriginalExistingReferenceCensus(badAccountErrors));
            Assert.IsType<InvalidOperationException>(badAccountErrors.First);
            Assert.Null(CaptureDarwinFrameHead());
        }
        finally
        {
            foreach (var acct in createdAccounts)
            {
                try { _ = MacKeychain.Remove(identity.CredentialService, acct); }
                catch { }
            }
            SqliteConnection.ClearAllPools();
            DeleteDirectoryBestEffort(tempRoot);
            Assert.Null(CaptureDarwinFrameHead());
        }
    }

    [Fact]
    public async Task Program_R702_DesktopStartup_IsolatesDevelopmentProfilesEnforcesFlockAndFailsClosedOnBadArgs()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        Assert.Null(CaptureDarwinFrameHead());
        var tempRoot = CreatePrivateTempDirectory("aq-r702-startup");
        try
        {
            LocalStorageIdentity ScopeToTempRoot(LocalStorageIdentity resolved) =>
                string.Equals(resolved.Channel, "development", StringComparison.Ordinal)
                    ? LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, resolved.Profile)
                    : LocalStorageIdentity.DefaultAtRoot(tempRoot);

            // 1) Malformed / traversal / duplicate args MUST fail closed BEFORE provisioning directories or DB.
            string[][] badArgSets =
            [
                ["--development-profile"],
                ["--development-profile", "../escape"],
                ["--development-profile=nul"],
                ["--development-profile", "alpha", "--development-profile", "beta"]
            ];
            foreach (var badArgs in badArgSets)
            {
                Assert.Throws<ArgumentException>(() =>
                    Program.RunDesktopMain(
                        badArgs,
                        startDesktopLifetime: (_, _) => throw new InvalidOperationException("Must not enter desktop lifetime."),
                        identityScopeOverride: ScopeToTempRoot,
                        existingAncestorRootOverride: tempRoot,
                        stagedOrArtifactsRoot: AppContext.BaseDirectory));
                Assert.Null(CaptureDarwinFrameHead());
            }
            Assert.False(Directory.Exists(Path.Combine(tempRoot, "development")));
            Assert.False(File.Exists(Path.Combine(tempRoot, "aquavelle.db")));

            // 2) Valid --development-profile alpha provisions isolated paths, partitions service from Default,
            // holds OS flock during lifetime, rejects contended same-profile launch, allows distinct profile beta,
            // and releases lock cleanly on exit so relaunch succeeds.
            LocalStorageIdentity? observedAlpha = null;
            LocalStorageIdentity? observedBeta = null;
            var defaultExpected = LocalStorageIdentity.DefaultAtRoot(tempRoot);

            var exitCode = Program.RunDesktopMain(
                ["--development-profile", "dev-alpha", "--help"],
                startDesktopLifetime: (alphaIdentity, forwardedArgs) =>
                {
                    Assert.Null(CaptureDarwinFrameHead());
                    observedAlpha = alphaIdentity;
                    Assert.Equal(["--help"], forwardedArgs);
                    Assert.Equal("development", alphaIdentity.Channel);
                    Assert.Equal("dev-alpha", alphaIdentity.Profile);
                    Assert.NotEqual(defaultExpected.DataDirectory, alphaIdentity.DataDirectory);
                    Assert.NotEqual(defaultExpected.DatabasePath, alphaIdentity.DatabasePath);
                    Assert.NotEqual(defaultExpected.LanguagePreferencesPath, alphaIdentity.LanguagePreferencesPath);
                    Assert.NotEqual(defaultExpected.PresentationPreferencesPath, alphaIdentity.PresentationPreferencesPath);
                    Assert.NotEqual(defaultExpected.CloudConfigurationPath, alphaIdentity.CloudConfigurationPath);
                    Assert.NotEqual(defaultExpected.ConnectedDraftsDirectory, alphaIdentity.ConnectedDraftsDirectory);
                    Assert.NotEqual(defaultExpected.CredentialService, alphaIdentity.CredentialService);
                    Assert.True(Directory.Exists(alphaIdentity.DataDirectory));
                    Assert.True(Directory.Exists(alphaIdentity.ConnectedDraftsDirectory));

                    var alphaLock = Path.Combine(ResolveRealPath(alphaIdentity.DataDirectory), "profile.lock");
                    Assert.True(File.Exists(alphaLock));
                    Assert.Equal(42, ProbeChildFlockNonBlocking(alphaLock));

                    // Contended launch on the SAME dev-alpha profile without SuppressFlow (Framework Wave 8 keeps AsyncLocal clean)
                    // MUST refuse on flock before entering startDesktopLifetime or touching DB/settings.
                    var contendedEntered = false;
                    var contendedError = Task.Run(() =>
                    {
                        try
                        {
                            Program.RunDesktopMain(
                                ["--development-profile=dev-alpha"],
                                startDesktopLifetime: (_, _) => { contendedEntered = true; },
                                identityScopeOverride: ScopeToTempRoot,
                                existingAncestorRootOverride: tempRoot,
                                stagedOrArtifactsRoot: AppContext.BaseDirectory);
                            return (Exception?)null;
                        }
                        catch (Exception ex)
                        {
                            return ex;
                        }
                    }).GetAwaiter().GetResult();
                    Assert.False(contendedEntered);
                    var leaseUnavailable = Assert.IsType<ProcessProfileLeaseUnavailableException>(contendedError);
                    Assert.Equal(ProcessProfileLeaseUnavailableReason.AlreadyOwned, leaseUnavailable.Reason);
                    Assert.Null(CaptureDarwinFrameHead());

                    // Distinct --development-profile dev-beta runs cleanly concurrently under its own isolated profile.lock!
                    Task.Run(() =>
                    {
                        var betaExit = Program.RunDesktopMain(
                            ["--development-profile", "dev-beta"],
                            startDesktopLifetime: (betaIdentity, _) =>
                            {
                                Assert.Null(CaptureDarwinFrameHead());
                                observedBeta = betaIdentity;
                                var betaLock = Path.Combine(ResolveRealPath(betaIdentity.DataDirectory), "profile.lock");
                                Assert.Equal(42, ProbeChildFlockNonBlocking(betaLock));
                            },
                            identityScopeOverride: ScopeToTempRoot,
                            existingAncestorRootOverride: tempRoot,
                            stagedOrArtifactsRoot: AppContext.BaseDirectory);
                        Assert.Equal(0, betaExit);
                    }).GetAwaiter().GetResult();
                    Assert.Null(CaptureDarwinFrameHead());
                },
                identityScopeOverride: ScopeToTempRoot,
                existingAncestorRootOverride: tempRoot,
                stagedOrArtifactsRoot: AppContext.BaseDirectory);

            Assert.Equal(0, exitCode);
            Assert.NotNull(observedAlpha);
            Assert.NotNull(observedBeta);
            Assert.NotEqual(observedAlpha!.CredentialService, observedBeta!.CredentialService);
            Assert.Equal(0, ProbeChildFlockNonBlocking(Path.Combine(ResolveRealPath(observedAlpha.DataDirectory), "profile.lock")));
            Assert.Null(CaptureDarwinFrameHead());

            // Relaunch on dev-alpha AFTER exit succeeds cleanly because lease was released.
            var relaunchEntered = false;
            Assert.Equal(0, Program.RunDesktopMain(
                ["--development-profile", "dev-alpha"],
                startDesktopLifetime: (_, _) => { relaunchEntered = true; },
                identityScopeOverride: ScopeToTempRoot,
                existingAncestorRootOverride: tempRoot,
                stagedOrArtifactsRoot: AppContext.BaseDirectory));
            Assert.True(relaunchEntered);
            Assert.False(File.Exists(defaultExpected.DatabasePath));
            Assert.Null(CaptureDarwinFrameHead());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDirectoryBestEffort(tempRoot);
            Assert.Null(CaptureDarwinFrameHead());
        }
    }

    [Fact]
    public async Task DarwinProtectedProfileAdmission_R702_LifecycleContentionRoleMismatchUpgradeAndCorruption_EnforcesFailClosedZeroLeak()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        Assert.Null(CaptureDarwinFrameHead());
        var tempRoot = CreatePrivateTempDirectory("aq-r702-factory");
        string? tmpSymlinkCaseRoot = null;
        try
        {
            // 1) Installed role lifecycle via AcquireProtectedDesktopSession
            var installedDataDir = Path.Combine(tempRoot, "InstalledApp");
            var installedIdentity = LocalStorageIdentity.DefaultAtRoot(installedDataDir);
            using (var installedSession = DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                       installedIdentity,
                       AppContext.BaseDirectory,
                       tempRoot))
            {
                Assert.NotNull(installedSession);
                Assert.Equal(LocalInstanceRole.Installed, installedSession!.RoleBinding.Role);
                Assert.Equal(LocalInstanceHostKind.Desktop, installedSession.RoleBinding.HostKind);
                Assert.Equal("com.innvt.aquavelle", installedSession.RoleBinding.HostIdentifier);
                Assert.Equal(LocalInstanceRole.Installed, installedSession.SelectedInstance.Role);
                Assert.Equal(StartupDisposition.NoPriorDataVerified, installedSession.ObservedStartupDisposition);
                Assert.Same(installedSession.Admission.RoleBinding, installedSession.RoleBinding);
                Assert.Equal(installedIdentity.CredentialService, installedSession.ProtectedProvider.CredentialService);
                installedSession.Admission.VerifyCurrentProfileAccess(installedSession.SelectedInstance);

                Assert.True(Directory.Exists(installedIdentity.ConnectedDraftsDirectory));
                var lockPath = Path.Combine(ResolveRealPath(installedDataDir), "profile.lock");
                Assert.True(File.Exists(lockPath));
                Assert.Equal(42, ProbeChildFlockNonBlocking(lockPath));

                // Idempotent Dispose() releases flock cleanly.
                installedSession.Dispose();
                installedSession.Dispose();
                Assert.Equal(0, ProbeChildFlockNonBlocking(lockPath));
            }
            Assert.Null(CaptureDarwinFrameHead());

            // 2) Development role lifecycle + fail-closed Development -> Installed mismatch
            var devIdentity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "factory-dev");
            using (var devSession = DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                       devIdentity,
                       AppContext.BaseDirectory,
                       tempRoot))
            {
                Assert.NotNull(devSession);
                Assert.Equal(LocalInstanceRole.Development, devSession!.RoleBinding.Role);
                Assert.Equal("com.innvt.aquavelle.development.factory-dev", devSession.RoleBinding.HostIdentifier);
                Assert.Equal(StartupDisposition.NoPriorDataVerified, devSession.ObservedStartupDisposition);

                // Contention-first check: remove connected-drafts while devSession holds profile.lock;
                // a second concurrent launch MUST fail on AlreadyOwned BEFORE re-creating connected-drafts or opening DB.
                DeleteDirectoryQuietly(devIdentity.ConnectedDraftsDirectory);
                Assert.False(Directory.Exists(devIdentity.ConnectedDraftsDirectory));

                var contendedEx = await Task.Run(() =>
                {
                    try
                    {
                        _ = DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                            devIdentity,
                            AppContext.BaseDirectory,
                            tempRoot);
                        return (Exception?)null;
                    }
                    catch (Exception ex)
                    {
                        return ex;
                    }
                });
                var leaseEx = Assert.IsType<ProcessProfileLeaseUnavailableException>(contendedEx);
                Assert.Equal(ProcessProfileLeaseUnavailableReason.AlreadyOwned, leaseEx.Reason);
                Assert.False(Directory.Exists(devIdentity.ConnectedDraftsDirectory));
                Assert.Null(CaptureDarwinFrameHead());
            }
            Assert.Null(CaptureDarwinFrameHead());

            // Role mismatch: Development role cannot reuse installedHostIdentifier, and Installed role cannot use mismatched hostIdentifier.
            var mismatchDir = Path.Combine(tempRoot, "mismatch-role");
            EnsurePrivateDirectoryHierarchy(tempRoot, mismatchDir);
            Assert.Throws<InvalidOperationException>(() =>
                DarwinProtectedProfileAdmissionFactory.CreateAndAcquire<DesktopSecureStorageService>(
                    expectedRole: LocalInstanceRole.Development,
                    hostIdentifier: "com.innvt.aquavelle",
                    absoluteProfileDirectory: mismatchDir,
                    persistentLockLeaf: "profile.lock",
                    dataLeaves: ["aquavelle.db"],
                    installedHostIdentifier: "com.innvt.aquavelle",
                    stagedOrArtifactsRoot: AppContext.BaseDirectory));
            Assert.Throws<InvalidOperationException>(() =>
                DarwinProtectedProfileAdmissionFactory.CreateAndAcquire<DesktopSecureStorageService>(
                    expectedRole: LocalInstanceRole.Installed,
                    hostIdentifier: "com.innvt.aquavelle.development.spoof",
                    absoluteProfileDirectory: mismatchDir,
                    persistentLockLeaf: "profile.lock",
                    dataLeaves: ["aquavelle.db"],
                    installedHostIdentifier: "com.innvt.aquavelle",
                    stagedOrArtifactsRoot: AppContext.BaseDirectory));
            Assert.Null(CaptureDarwinFrameHead());

            // 3) UpgradeRequiresVerifiedBaseline (user_version = 1 DB) invokes VerifyBeforeMigratoryOpen cleanly
            var v1Identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r702-upgrade-v1");
            EnsurePrivateDirectoryHierarchy(tempRoot, v1Identity.DataDirectory);
            EnsurePrivateDirectoryHierarchy(tempRoot, v1Identity.ConnectedDraftsDirectory);
            await CreateSeededV1DatabaseAsync(v1Identity, "V1 Profile Owner");

            using (var v1Session = DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                       v1Identity,
                       AppContext.BaseDirectory,
                       tempRoot))
            {
                Assert.NotNull(v1Session);
                Assert.Equal(StartupDisposition.UpgradeRequiresVerifiedBaseline, v1Session!.ObservedStartupDisposition);
                v1Session.Baseline.VerifyBeforeMigratoryOpen();
                v1Session.Admission.VerifyCurrentProfileAccess(v1Session.SelectedInstance);
            }
            Assert.Null(CaptureDarwinFrameHead());

            // 4) Fail-closed RefusedOrUnknown on corrupt, unrecognized-schema, and 0-byte empty aquavelle.db
            var corruptIdentity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r702-corrupt");
            EnsurePrivateDirectoryHierarchy(tempRoot, corruptIdentity.DataDirectory);
            EnsurePrivateDirectoryHierarchy(tempRoot, corruptIdentity.ConnectedDraftsDirectory);
            await File.WriteAllBytesAsync(corruptIdentity.DatabasePath, "NOT_SQLITE_CORRUPT_HEADER"u8.ToArray());

            Assert.Throws<LocalStorageException>(() =>
                DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                    corruptIdentity,
                    AppContext.BaseDirectory,
                    tempRoot));
            Assert.Equal(0, ProbeChildFlockNonBlocking(Path.Combine(ResolveRealPath(corruptIdentity.DataDirectory), "profile.lock")));
            Assert.Null(CaptureDarwinFrameHead());

            var corruptLifetimeEntered = false;
            Assert.Throws<LocalStorageException>(() =>
                Program.RunDesktopMain(
                    ["--development-profile", "r702-corrupt"],
                    startDesktopLifetime: (_, _) => { corruptLifetimeEntered = true; },
                    identityScopeOverride: _ => corruptIdentity,
                    existingAncestorRootOverride: tempRoot,
                    stagedOrArtifactsRoot: AppContext.BaseDirectory));
            Assert.False(corruptLifetimeEntered);
            Assert.Null(CaptureDarwinFrameHead());

            var unknownSchemaIdentity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r702-unknown-schema");
            EnsurePrivateDirectoryHierarchy(tempRoot, unknownSchemaIdentity.DataDirectory);
            EnsurePrivateDirectoryHierarchy(tempRoot, unknownSchemaIdentity.ConnectedDraftsDirectory);
            await using (var foreignConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = unknownSchemaIdentity.DatabasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString()))
            {
                foreignConn.Open();
                using var cmd = foreignConn.CreateCommand();
                cmd.CommandText = "CREATE TABLE ForeignTable(Id INTEGER PRIMARY KEY); PRAGMA user_version = 1;";
                cmd.ExecuteNonQuery();
            }
            SqliteConnection.ClearAllPools();

            Assert.Throws<LocalStorageException>(() =>
                DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                    unknownSchemaIdentity,
                    AppContext.BaseDirectory,
                    tempRoot));
            Assert.Equal(0, ProbeChildFlockNonBlocking(Path.Combine(ResolveRealPath(unknownSchemaIdentity.DataDirectory), "profile.lock")));
            Assert.Null(CaptureDarwinFrameHead());

            var zeroByteIdentity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r702-zero-byte");
            EnsurePrivateDirectoryHierarchy(tempRoot, zeroByteIdentity.DataDirectory);
            EnsurePrivateDirectoryHierarchy(tempRoot, zeroByteIdentity.ConnectedDraftsDirectory);
            await File.WriteAllBytesAsync(zeroByteIdentity.DatabasePath, []);
            Assert.Throws<LocalStorageException>(() =>
                DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                    zeroByteIdentity,
                    AppContext.BaseDirectory,
                    tempRoot));
            Assert.Null(CaptureDarwinFrameHead());

            // 5) User symlink parent fails closed in TryProvisionFirstUseDirectories and AcquireProtectedDesktopSession,
            // while macOS /tmp system root symlink prefix resolves cleanly without user symlinks.
            Assert.True(
                DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                    AppContext.BaseDirectory,
                    out var verifiedImagePath,
                    out _,
                    out var resolveError),
                resolveError);

            var realTargetParent = Path.Combine(tempRoot, "real-parent");
            var symParent = Path.Combine(tempRoot, "sym-parent");
            EnsurePrivateDirectoryHierarchy(tempRoot, realTargetParent);
            File.CreateSymbolicLink(symParent, realTargetParent);
            var symParentIdentity = LocalStorageIdentity.ForDevelopmentAtRoot(symParent, "blocked-sym-parent");

            var symProv = await DarwinProfileNativeAdmission.TryProvisionFirstUseDirectoriesAsync(
                verifiedImagePath,
                symParentIdentity,
                tempRoot);
            Assert.False(symProv.Succeeded);
            Assert.Equal(DarwinProfileNativeAdmission.DarwinDirectoryProvisioningStatus.Conflict, symProv.AppDirectory.Status);
            Assert.ThrowsAny<Exception>(() =>
                DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                    symParentIdentity,
                    AppContext.BaseDirectory,
                    tempRoot));
            Assert.Null(CaptureDarwinFrameHead());

            if (OperatingSystem.IsMacOS() && new DirectoryInfo("/var").LinkTarget is "private/var")
            {
                var realVarCaseRoot = CreatePrivateTempDirectory("aq-r702-sysvar");
                if (realVarCaseRoot.StartsWith("/private/var/", StringComparison.Ordinal))
                {
                    var varSymlinkCaseRoot = "/var" + realVarCaseRoot["/private/var".Length..];
                    try
                    {
                        var varSysIdentity = LocalStorageIdentity.ForDevelopmentAtRoot(varSymlinkCaseRoot, "sys-var");
                        using var sysVarSession = DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                            varSysIdentity,
                            AppContext.BaseDirectory,
                            varSymlinkCaseRoot);
                        Assert.NotNull(sysVarSession);
                        Assert.Equal(StartupDisposition.NoPriorDataVerified, sysVarSession!.ObservedStartupDisposition);
                        Assert.True(Directory.Exists(varSysIdentity.ConnectedDraftsDirectory));
                    }
                    finally
                    {
                        SqliteConnection.ClearAllPools();
                        DeleteDirectoryQuietly(realVarCaseRoot);
                    }
                }
            }

            if (OperatingSystem.IsMacOS() && new DirectoryInfo("/tmp").LinkTarget is "private/tmp")
            {
                tmpSymlinkCaseRoot = $"/tmp/aq-r702-systmp-{Guid.NewGuid():N}";
                Directory.CreateDirectory(tmpSymlinkCaseRoot);
                File.SetUnixFileMode(tmpSymlinkCaseRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                var tmpSysIdentity = LocalStorageIdentity.ForDevelopmentAtRoot(tmpSymlinkCaseRoot, "sys-tmp");
                // World-writable /tmp (01777) ancestor fails closed without leaking Ambient AsyncLocal.
                Assert.ThrowsAny<Exception>(() =>
                    DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                        tmpSysIdentity,
                        AppContext.BaseDirectory,
                        tmpSymlinkCaseRoot));
            }
            Assert.Null(CaptureDarwinFrameHead());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDirectoryQuietly(tmpSymlinkCaseRoot);
            DeleteDirectoryQuietly(tempRoot);
            Assert.Null(CaptureDarwinFrameHead());
        }
    }

    [Fact]
    public async Task LocalOriginalProfileSqlScope_R914_SameThreadNestedCheckAndObserveSucceed_WhileRecursiveLoanAndCheckCallbackRefuseWithZeroLeak()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        Assert.Null(CaptureDarwinFrameHead());
        Assert.True(
            DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                AppContext.BaseDirectory,
                out var verifiedImagePath,
                out _,
                out var resolveError),
            resolveError);

        var tempRoot = CreatePrivateTempDirectory("aq-r914-nested");
        try
        {
            // Subcase A: Legitimate same-thread nested CheckOriginalContinuingScope + ObserveOriginalNonMigratingSchema succeed on the SAME connection/transaction.
            {
                var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r914-nested-ok");
                EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));
                await CreateInitializedSeededDatabaseAsync(identity, displayName: "R914 Nested Owner");

                var realDir = ResolveRealPath(identity.DataDirectory);
                var sentinelPath = Path.Combine(realDir, "profile.lock");
                File.WriteAllBytes(sentinelPath, []);

                CreateDefaultSingleMemberSqlConfig(
                    identity,
                    out var dbMember,
                    out var baselineLimits,
                    out var discoveryLimits,
                    out var sqlBudget);

                await using var provider = new DesktopSecureStorageService(identity);
                var providerOwner = new object();
                var instance = new object();
                var sqlScope = new LocalOriginalProfileSqlScope(
                    identity, instance, 9140UL, providerOwner, provider, dbMember, sqlBudget);
                var nestedObservations = 0;

                var policy = new CallbackInterceptDomainPolicy(sqlScope, () =>
                {
                    var expectedConn = sqlScope.OriginalConnection!;
                    var expectedTx = sqlScope.OriginalTransaction!;

                    // Same-thread nested CheckUse + ObserveOriginalNonMigratingSchema inside Borrow succeed on same conn/tx.
                    sqlScope.CheckOriginalContinuingScope();
                    var firstObs = sqlScope.ObserveOriginalNonMigratingSchema();
                    sqlScope.CheckOriginalContinuingScope();
                    var secondObs = sqlScope.ObserveOriginalNonMigratingSchema();

                    Assert.Equal(StartupDisposition.CurrentSchemaNoMigration, firstObs);
                    Assert.Equal(StartupDisposition.CurrentSchemaNoMigration, secondObs);
                    Assert.Same(expectedConn, sqlScope.OriginalConnection);
                    Assert.Same(expectedTx, sqlScope.OriginalTransaction);
                    nestedObservations++;
                    return secondObs;
                });

                var continuation = new TestContinuingChildInputs();
                var providerScope = new TestContinuingProviderScope();
                using var providerGate = new SemaphoreSlim(1, 1);
                using var writerGate = new SemaphoreSlim(1, 1);
                var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

                var options = BuildContinuingUnkeyedOptions(
                    identity, instance, provider, providerOwner, providerGate, providerScope, continuation,
                    dbMember, realDir, sentinelPath, verifiedImagePath, baselineLimits, discoveryLimits, bindingVersion: 9140UL);
                var frame = new DesktopExistingProfileCallFrame(options, sqlScope, policy, writers, provider);

                try
                {
                    frame.ConstructOnce();
                    _ = await frame.CaptureOnceAsync();
                    Assert.True(nestedObservations >= 1);
                    frame.ReceiveOriginalCompletedCaptureOnce();
                    frame.CompleteOriginalBootstrapReturnOnce();
                    continuation.Complete();
                    await frame.ReturnOnceAsync();
                    await frame.LifecycleFullTask!;
                    AssertAllEightSqlTeardownFlags(sqlScope);
                }
                finally
                {
                    continuation.Complete();
                    SqliteConnection.ClearAllPools();
                }
                Assert.Null(CaptureDarwinFrameHead());
            }

            // Subcase B: Recursive discovery/capture/verification/return inside active Borrow refuse on the same connection/transaction (even if swallowed),
            // retain failure, clean up all 8 SQL teardown flags, and leave AsyncLocal clean.
            {
                var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r914-rec-borrow");
                EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));
                await CreateInitializedSeededDatabaseAsync(identity);

                var realDir = ResolveRealPath(identity.DataDirectory);
                var sentinelPath = Path.Combine(realDir, "profile.lock");
                File.WriteAllBytes(sentinelPath, []);

                CreateDefaultSingleMemberSqlConfig(
                    identity,
                    out var dbMember,
                    out var baselineLimits,
                    out var discoveryLimits,
                    out var sqlBudget);

                await using var provider = new DesktopSecureStorageService(identity);
                var providerOwner = new object();
                var instance = new object();
                var sqlScope = new LocalOriginalProfileSqlScope(
                    identity, instance, 9141UL, providerOwner, provider, dbMember, sqlBudget);
                var recursiveRefusals = 0;
                var observeCalls = 0;

                var policy = new CallbackInterceptDomainPolicy(sqlScope, () =>
                {
                    observeCalls++;
                    var sameConn = sqlScope.OriginalConnection!;
                    var sameTx = sqlScope.OriginalTransaction!;

                    Assert.Throws<InvalidOperationException>(() => sqlScope.InvokeOriginalConsistentDiscovery(static () => { }));
                    recursiveRefusals++;
                    Assert.Throws<InvalidOperationException>(() => sqlScope.InvokeOriginalConsistentCapture(static () => { }));
                    recursiveRefusals++;
                    Assert.Throws<InvalidOperationException>(() => sqlScope.InvokeOriginalBeforeMigrationCheck(static () => { }));
                    recursiveRefusals++;
                    Assert.Throws<InvalidOperationException>(() => sqlScope.ReturnOriginalBaselineReadUseOnce());
                    recursiveRefusals++;

                    Assert.Same(sameConn, sqlScope.OriginalConnection);
                    Assert.Same(sameTx, sqlScope.OriginalTransaction);
                    return StartupDisposition.CurrentSchemaNoMigration;
                });

                var continuation = new TestContinuingChildInputs();
                var providerScope = new TestContinuingProviderScope();
                using var providerGate = new SemaphoreSlim(1, 1);
                using var writerGate = new SemaphoreSlim(1, 1);
                var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

                var options = BuildContinuingUnkeyedOptions(
                    identity, instance, provider, providerOwner, providerGate, providerScope, continuation,
                    dbMember, realDir, sentinelPath, verifiedImagePath, baselineLimits, discoveryLimits, bindingVersion: 9141UL);
                var frame = new DesktopExistingProfileCallFrame(options, sqlScope, policy, writers, provider);

                try
                {
                    frame.ConstructOnce();
                    _ = await Assert.ThrowsAnyAsync<Exception>(() => frame.CaptureOnceAsync());
                    Assert.True(observeCalls >= 1);
                    Assert.Equal(observeCalls * 4, recursiveRefusals);
                    continuation.Complete();
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.ReturnOnceAsync());
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.LifecycleFullTask!);
                    Assert.True(policy.FailedPartialCleanupInvocations >= 1);
                    AssertAllEightSqlTeardownFlags(sqlScope);
                }
                finally
                {
                    continuation.Complete();
                    SqliteConnection.ClearAllPools();
                }
                Assert.Null(CaptureDarwinFrameHead());
            }

            // Subcase C: Check-callback recursion (CheckOriginalContinuingScope / ObserveOriginalNonMigratingSchema / ReturnOriginalBaselineReadUseOnce
            // invoked inside CheckOriginalReadOnlySqlUse callback) refuses fail-closed with zero AsyncLocal leak.
            {
                var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r914-check-rec");
                EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));
                await CreateInitializedSeededDatabaseAsync(identity);

                var realDir = ResolveRealPath(identity.DataDirectory);
                var sentinelPath = Path.Combine(realDir, "profile.lock");
                File.WriteAllBytes(sentinelPath, []);

                CreateDefaultSingleMemberSqlConfig(
                    identity,
                    out var dbMember,
                    out var baselineLimits,
                    out var discoveryLimits,
                    out var sqlBudget);

                await using var provider = new DesktopSecureStorageService(identity);
                var providerOwner = new object();
                var instance = new object();
                var sqlScope = new LocalOriginalProfileSqlScope(
                    identity, instance, 9142UL, providerOwner, provider, dbMember, sqlBudget);
                var policy = new TestColdProfileDomainPolicy(sqlScope);
                var checkCallbackTriggered = false;
                var prepareEnteredField = typeof(LocalOriginalProfileSqlScope)
                    .GetField("_prepareEntered", BindingFlags.Instance | BindingFlags.NonPublic)!;

                var continuation = new TestContinuingChildInputs();
                var providerScope = new TestContinuingProviderScope();
                using var providerGate = new SemaphoreSlim(1, 1);
                using var writerGate = new SemaphoreSlim(1, 1);
                var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

                var options = BuildContinuingUnkeyedOptions(
                    identity, instance, provider, providerOwner, providerGate, providerScope, continuation,
                    dbMember, realDir, sentinelPath, verifiedImagePath, baselineLimits, discoveryLimits,
                    bindingVersion: 9142UL,
                    nativeCallingContextPolicy: () =>
                    {
                        if (!checkCallbackTriggered &&
                            (bool)prepareEnteredField.GetValue(sqlScope)!)
                        {
                            checkCallbackTriggered = true;
                            Assert.Throws<InvalidOperationException>(() => sqlScope.CheckOriginalContinuingScope());
                            Assert.Throws<InvalidOperationException>(() => sqlScope.ObserveOriginalNonMigratingSchema());
                            Assert.Throws<InvalidOperationException>(() => sqlScope.ReturnOriginalBaselineReadUseOnce());
                        }
                    });
                var frame = new DesktopExistingProfileCallFrame(options, sqlScope, policy, writers, provider);

                try
                {
                    frame.ConstructOnce();
                    _ = await Assert.ThrowsAnyAsync<Exception>(() => frame.CaptureOnceAsync());
                    Assert.True(checkCallbackTriggered);
                    continuation.Complete();
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.ReturnOnceAsync());
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.LifecycleFullTask!);
                    Assert.NotNull(sqlScope.OriginalBodyFirst);
                    Assert.False(sqlScope.OriginalConnectionConstructionEntered);
                }
                finally
                {
                    continuation.Complete();
                    SqliteConnection.ClearAllPools();
                }
                Assert.Null(CaptureDarwinFrameHead());
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDirectoryQuietly(tempRoot);
            Assert.Null(CaptureDarwinFrameHead());
        }
    }

    [Fact]
    public async Task LocalOriginalProfileSqlScope_R915_AdmissionBeforeReturn_FirstPlusLaterRawFailures_AndPreCtorCheckUse_WithZeroLeak()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        Assert.Null(CaptureDarwinFrameHead());
        Assert.True(
            DarwinProfileNativeAdmission.TryResolveVerifiedImagePath(
                AppContext.BaseDirectory,
                out var verifiedImagePath,
                out _,
                out var resolveError),
            resolveError);

        var tempRoot = CreatePrivateTempDirectory("aq-r915-edge");
        try
        {
            // Subcase A1: Admission-before-return reservation:
            // Premature ReturnOriginalBaselineReadUseOnce outside cleanup window and recursive Return inside Borrow
            // both refuse WITHOUT consuming _returnClaimed, so subsequent ReturnOnceAsync -> FailedPartialCleanup succeeds
            // and executes all 8 SQL teardown flags cleanly.
            {
                var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r915-admit-return");
                EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));
                await CreateInitializedSeededDatabaseAsync(identity);

                var realDir = ResolveRealPath(identity.DataDirectory);
                var sentinelPath = Path.Combine(realDir, "profile.lock");
                File.WriteAllBytes(sentinelPath, []);

                CreateDefaultSingleMemberSqlConfig(
                    identity,
                    out var dbMember,
                    out var baselineLimits,
                    out var discoveryLimits,
                    out var sqlBudget);

                await using var provider = new DesktopSecureStorageService(identity);
                var providerOwner = new object();
                var instance = new object();
                var sqlScope = new LocalOriginalProfileSqlScope(
                    identity, instance, 9150UL, providerOwner, provider, dbMember, sqlBudget);
                var recursiveReturnRefused = false;

                var policy = new CallbackInterceptDomainPolicy(
                    sqlScope,
                    onObserve: () =>
                    {
                        // Attempt recursive return inside Borrow; must refuse without consuming _returnClaimed.
                        Assert.Throws<InvalidOperationException>(() => sqlScope.ReturnOriginalBaselineReadUseOnce());
                        recursiveReturnRefused = true;
                        return StartupDisposition.CurrentSchemaNoMigration;
                    });

                var continuation = new TestContinuingChildInputs();
                var providerScope = new TestContinuingProviderScope();
                using var providerGate = new SemaphoreSlim(1, 1);
                using var writerGate = new SemaphoreSlim(1, 1);
                var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

                var options = BuildContinuingUnkeyedOptions(
                    identity, instance, provider, providerOwner, providerGate, providerScope, continuation,
                    dbMember, realDir, sentinelPath, verifiedImagePath, baselineLimits, discoveryLimits,
                    bindingVersion: 9150UL);
                var frame = new DesktopExistingProfileCallFrame(options, sqlScope, policy, writers, provider);

                try
                {
                    frame.ConstructOnce();
                    _ = await Assert.ThrowsAnyAsync<Exception>(() => frame.CaptureOnceAsync());
                    Assert.True(recursiveReturnRefused);
                    Assert.NotNull(sqlScope.OriginalBodyFirst);

                    continuation.Complete();
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.ReturnOnceAsync());
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.LifecycleFullTask!);

                    Assert.True(policy.FailedPartialCleanupInvocations >= 1);
                    Assert.NotNull(sqlScope.OriginalFailedReturnTask);
                    Assert.True(sqlScope.OriginalFailedReturnTask!.IsCompletedSuccessfully);
                    AssertAllEightSqlTeardownFlags(sqlScope);
                    Assert.Null(CaptureDarwinFrameHead());
                }
                finally
                {
                    continuation.Complete();
                    SqliteConnection.ClearAllPools();
                }
            }

            // Subcase A1b: Premature ReturnOriginalBaselineReadUseOnce outside cleanup window refuses without burning cleanup eligibility.
            {
                var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r915-premature-return");
                EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));
                await CreateInitializedSeededDatabaseAsync(identity);

                var realDir = ResolveRealPath(identity.DataDirectory);
                var sentinelPath = Path.Combine(realDir, "profile.lock");
                File.WriteAllBytes(sentinelPath, []);

                CreateDefaultSingleMemberSqlConfig(
                    identity,
                    out var dbMember,
                    out var baselineLimits,
                    out var discoveryLimits,
                    out var sqlBudget);

                await using var provider = new DesktopSecureStorageService(identity);
                var providerOwner = new object();
                var instance = new object();
                var sqlScope = new LocalOriginalProfileSqlScope(
                    identity, instance, 9151UL, providerOwner, provider, dbMember, sqlBudget);
                var policy = new CallbackInterceptDomainPolicy(sqlScope, () => StartupDisposition.CurrentSchemaNoMigration);

                var continuation = new TestContinuingChildInputs();
                var providerScope = new TestContinuingProviderScope();
                using var providerGate = new SemaphoreSlim(1, 1);
                using var writerGate = new SemaphoreSlim(1, 1);
                var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

                var options = BuildContinuingUnkeyedOptions(
                    identity, instance, provider, providerOwner, providerGate, providerScope, continuation,
                    dbMember, realDir, sentinelPath, verifiedImagePath, baselineLimits, discoveryLimits,
                    bindingVersion: 9151UL);
                var frame = new DesktopExistingProfileCallFrame(options, sqlScope, policy, writers, provider);

                try
                {
                    frame.ConstructOnce();
                    var premature1 = Assert.Throws<InvalidOperationException>(() => sqlScope.ReturnOriginalBaselineReadUseOnce());
                    Assert.NotEqual("Original SQL resource return cannot replay.", premature1.Message);
                    Assert.Null(CaptureDarwinFrameHead());

                    // A second premature return still hits CheckOriginalReadOnlySqlCleanup rather than the replay guard,
                    // proving the first rejected return did NOT consume _returnClaimed.
                    var premature2 = Assert.Throws<InvalidOperationException>(() => sqlScope.ReturnOriginalBaselineReadUseOnce());
                    Assert.NotEqual("Original SQL resource return cannot replay.", premature2.Message);
                    Assert.Null(CaptureDarwinFrameHead());

                    _ = await Assert.ThrowsAnyAsync<Exception>(() => frame.CaptureOnceAsync());
                    continuation.Complete();
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.ReturnOnceAsync());
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.LifecycleFullTask!);

                    Assert.Equal(0, policy.FailedPartialCleanupInvocations);
                    Assert.False(sqlScope.OriginalOpenEntered);
                    Assert.False(sqlScope.OriginalConnectionConstructionEntered);
                    Assert.Null(sqlScope.OriginalFailedReturnTask);
                    var postLifecycle = Assert.Throws<InvalidOperationException>(() => sqlScope.ReturnOriginalBaselineReadUseOnce());
                    Assert.NotEqual("Original SQL resource return cannot replay.", postLifecycle.Message);
                    Assert.Null(CaptureDarwinFrameHead());
                }
                finally
                {
                    continuation.Complete();
                    SqliteConnection.ClearAllPools();
                }
            }

            // Subcase A2: FIRST + later raw failure preservation:
            // Preserve expectedFirst after Open/BeginTransaction, run Rollback/TxDispose/ConnClose,
            // inject expectedLaterCleanup during post-Close cleanup Context(), and verify ordered [expectedFirst, expectedLaterCleanup].
            {
                var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r915-first-later");
                EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));
                await CreateInitializedSeededDatabaseAsync(identity);

                var realDir = ResolveRealPath(identity.DataDirectory);
                var sentinelPath = Path.Combine(realDir, "profile.lock");
                File.WriteAllBytes(sentinelPath, []);

                CreateDefaultSingleMemberSqlConfig(
                    identity,
                    out var dbMember,
                    out var baselineLimits,
                    out var discoveryLimits,
                    out var sqlBudget);

                await using var provider = new DesktopSecureStorageService(identity);
                var providerOwner = new object();
                var instance = new object();
                var sqlScope = new LocalOriginalProfileSqlScope(
                    identity, instance, 9152UL, providerOwner, provider, dbMember, sqlBudget);

                var expectedFirst = new InvalidOperationException("R915 original FIRST error after Open");
                var expectedLaterCleanup = new InvalidOperationException("R915 LATER cleanup context error");
                var armLaterCleanupError = false;

                var policy = new CallbackInterceptDomainPolicy(
                    sqlScope,
                    onObserve: () =>
                    {
                        Assert.True(sqlScope.OriginalOpenReturned);
                        Assert.True(sqlScope.OriginalTransactionConstructionReturned);
                        throw expectedFirst;
                    },
                    onReturnFailedSqlPartials: first =>
                    {
                        Assert.Same(expectedFirst, first);
                        armLaterCleanupError = true;
                    });

                var continuation = new TestContinuingChildInputs();
                var providerScope = new TestContinuingProviderScope();
                using var providerGate = new SemaphoreSlim(1, 1);
                using var writerGate = new SemaphoreSlim(1, 1);
                var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

                var options = BuildContinuingUnkeyedOptions(
                    identity, instance, provider, providerOwner, providerGate, providerScope, continuation,
                    dbMember, realDir, sentinelPath, verifiedImagePath, baselineLimits, discoveryLimits,
                    bindingVersion: 9152UL,
                    nativeCallingContextPolicy: () =>
                    {
                        if (armLaterCleanupError && sqlScope.OriginalCloseReturned)
                        {
                            armLaterCleanupError = false;
                            throw expectedLaterCleanup;
                        }
                    });
                var frame = new DesktopExistingProfileCallFrame(options, sqlScope, policy, writers, provider);

                try
                {
                    frame.ConstructOnce();
                    var capEx = await Assert.ThrowsAnyAsync<Exception>(() => frame.CaptureOnceAsync());
                    Assert.Same(expectedFirst, capEx);
                    Assert.Same(expectedFirst, sqlScope.OriginalBodyFirst);

                    continuation.Complete();
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.ReturnOnceAsync());
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.LifecycleFullTask!);

                    Assert.True(policy.FailedPartialCleanupInvocations >= 1);
                    Assert.True(sqlScope.OriginalRollbackReturned);
                    Assert.True(sqlScope.OriginalTransactionDisposeReturned);
                    Assert.True(sqlScope.OriginalCloseReturned);
                    Assert.False(sqlScope.OriginalConnectionDisposeEntered);
                    Assert.NotNull(sqlScope.OriginalFailedReturnTask);
                    Assert.True(sqlScope.OriginalFailedReturnTask!.IsFaulted);
                    var cleanupAgg = Assert.IsType<LocalOriginalProfileSqlScope.OriginalSqlResourceCleanupException>(
                        sqlScope.OriginalFailedReturnTask.Exception!.InnerException);
                    Assert.Same(sqlScope, cleanupAgg.OriginalScope);
                    Assert.Same(expectedFirst, cleanupAgg.OriginalBodyFirst);
                    Assert.Equal(2, cleanupAgg.InnerExceptions.Count);
                    Assert.Same(expectedFirst, cleanupAgg.InnerExceptions[0]);
                    Assert.Same(expectedLaterCleanup, cleanupAgg.InnerExceptions[1]);
                    Assert.Null(CaptureDarwinFrameHead());
                }
                finally
                {
                    continuation.Complete();
                    sqlScope.OriginalConnection?.Dispose();
                    SqliteConnection.ClearAllPools();
                }
            }

            // Subcase B: CheckUse(false) before SqliteConnection ctor throws before any SqliteConnection is constructed.
            {
                var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r915-prector");
                EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
                EnsurePrivateDirectoryHierarchy(tempRoot, Path.Combine(identity.DataDirectory, "baseline-out"));
                await CreateInitializedSeededDatabaseAsync(identity);

                var realDir = ResolveRealPath(identity.DataDirectory);
                var sentinelPath = Path.Combine(realDir, "profile.lock");
                File.WriteAllBytes(sentinelPath, []);

                CreateDefaultSingleMemberSqlConfig(
                    identity,
                    out var dbMember,
                    out var baselineLimits,
                    out var discoveryLimits,
                    out var sqlBudget);

                await using var provider = new DesktopSecureStorageService(identity);
                var providerOwner = new object();
                var instance = new object();
                var sqlScope = new LocalOriginalProfileSqlScope(
                    identity, instance, 9151UL, providerOwner, provider, dbMember, sqlBudget);
                var policy = new TestColdProfileDomainPolicy(sqlScope);
                var preCtorError = new InvalidOperationException("R915 pre-SqliteConnection-ctor CheckUse(false) refusal");
                var prepareEnteredField = typeof(LocalOriginalProfileSqlScope)
                    .GetField("_prepareEntered", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var threwPreCtor = false;

                var continuation = new TestContinuingChildInputs();
                var providerScope = new TestContinuingProviderScope();
                using var providerGate = new SemaphoreSlim(1, 1);
                using var writerGate = new SemaphoreSlim(1, 1);
                var writers = new CooperatingProfileWriterRegistry(writerGate, 1, 4);

                var options = BuildContinuingUnkeyedOptions(
                    identity, instance, provider, providerOwner, providerGate, providerScope, continuation,
                    dbMember, realDir, sentinelPath, verifiedImagePath, baselineLimits, discoveryLimits,
                    bindingVersion: 9151UL,
                    nativeCallingContextPolicy: () =>
                    {
                        if (!threwPreCtor && (bool)prepareEnteredField.GetValue(sqlScope)!)
                        {
                            threwPreCtor = true;
                            throw preCtorError;
                        }
                    });
                var frame = new DesktopExistingProfileCallFrame(options, sqlScope, policy, writers, provider);

                try
                {
                    frame.ConstructOnce();
                    var capEx = await Assert.ThrowsAnyAsync<Exception>(() => frame.CaptureOnceAsync());
                    Assert.Same(preCtorError, capEx);
                    Assert.True(threwPreCtor);
                    Assert.False(sqlScope.OriginalConnectionConstructionEntered);
                    Assert.False(sqlScope.OriginalOpenEntered);
                    Assert.False(sqlScope.OriginalTransactionConstructionEntered);
                    Assert.Same(preCtorError, sqlScope.OriginalBodyFirst);

                    continuation.Complete();
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.ReturnOnceAsync());
                    await Assert.ThrowsAnyAsync<Exception>(() => frame.LifecycleFullTask!);

                    Assert.True(policy.FailedPartialCleanupInvocations >= 1);
                    // Because CheckUse(false) itself failed inside nativeCallingContextPolicy, Framework's SQL attempt
                    // history refuses subsequent CheckOriginalReadOnlySqlCleanup before _returnClaimed or _failedReturnTask
                    // is set, leaving zero SQLite resources constructed or leaked.
                    Assert.Null(sqlScope.OriginalFailedReturnTask);
                    Assert.Null(sqlScope.OriginalConnection);
                    Assert.Null(sqlScope.OriginalTransaction);
                    Assert.False(sqlScope.OriginalRollbackEntered);
                    Assert.False(sqlScope.OriginalCloseEntered);
                    Assert.Null(CaptureDarwinFrameHead());
                }
                finally
                {
                    continuation.Complete();
                    SqliteConnection.ClearAllPools();
                }
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDirectoryQuietly(tempRoot);
            Assert.Null(CaptureDarwinFrameHead());
        }
    }

    [Fact]
    public async Task DarwinProtectedProfileAdmission_R785_LiveKeychainRotationSignOutAndDbKeyExclusion_EnforcesCanonicalAccountsAndZeroLeak()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        Assert.Null(CaptureDarwinFrameHead());
        var tempRoot = CreatePrivateTempDirectory("aq-r785-rot");
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, $"r785r-{Guid.NewGuid():N}"[..18]);
        var sessionKey = "cloud-session.v1." + Convert.ToHexString(SHA256.HashData("https://gateway.example\nr785\nrotation"u8));
        var wrongCaseSessionKey = "cloud-session.v1." + new string('b', 64);
        const string forbiddenDbKey = "aquavelle.db.key";
        var createdAccounts = new List<string>();

        try
        {
            EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
            EnsurePrivateDirectoryHierarchy(tempRoot, identity.ConnectedDraftsDirectory);
            await CreateInitializedSeededDatabaseAsync(identity);

            using (var session = DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                       identity,
                       AppContext.BaseDirectory,
                       tempRoot))
            {
                Assert.NotNull(session);
                var provider = session!.ProtectedProvider;
                session.Admission.VerifyCurrentProfileAccess(session.SelectedInstance);

                // Unencrypted Desktop MUST NOT accept or store aquavelle.db.key.
                await Assert.ThrowsAsync<ArgumentException>(() => provider.SetAsync(forbiddenDbKey, "forbidden"));
                await Assert.ThrowsAsync<ArgumentException>(() => provider.GetAsync(forbiddenDbKey));
                await Assert.ThrowsAsync<ArgumentException>(() => provider.RemoveAsync(forbiddenDbKey));
                Assert.Null(MacKeychain.Read(identity.CredentialService, forbiddenDbKey));
                Assert.Empty(provider.EnumerateValidatedKeychainAccountsNonInteractive());

                // Initial sign-in write + live macOS Keychain rotation + canonical single-entry enumeration.
                var payloadV1 = "{\"accessToken\":\"tok-v1-r785\",\"refreshToken\":\"ref-v1\",\"expiresAtUtc\":\"2030-01-01T00:00:00Z\"}";
                var payloadV2 = "{\"accessToken\":\"tok-v2-rotated\",\"refreshToken\":\"ref-v2\",\"expiresAtUtc\":\"2030-06-01T00:00:00Z\"}";
                await provider.SetAsync(sessionKey, payloadV1);
                createdAccounts.Add(sessionKey);
                Assert.Equal(payloadV1, await provider.GetAsync(sessionKey));
                Assert.Equal(sessionKey, Assert.Single(provider.EnumerateValidatedKeychainAccountsNonInteractive()));

                await provider.SetAsync(sessionKey, payloadV2);
                Assert.Equal(payloadV2, await provider.GetAsync(sessionKey));
                Assert.Equal(sessionKey, Assert.Single(provider.EnumerateValidatedKeychainAccountsNonInteractive()));

                // Exact-case and unknown-account Keychain pollution MUST fail closed during enumeration.
                MacKeychain.Write(identity.CredentialService, wrongCaseSessionKey, "{\"accessToken\":\"wrong-case\"}");
                createdAccounts.Add(wrongCaseSessionKey);
                Assert.Throws<InvalidOperationException>(() => provider.EnumerateValidatedKeychainAccountsNonInteractive());
                Assert.True(MacKeychain.Remove(identity.CredentialService, wrongCaseSessionKey));

                MacKeychain.Write(identity.CredentialService, forbiddenDbKey, "forbidden-raw-db-key");
                createdAccounts.Add(forbiddenDbKey);
                Assert.Throws<InvalidOperationException>(() => provider.EnumerateValidatedKeychainAccountsNonInteractive());
                Assert.True(MacKeychain.Remove(identity.CredentialService, forbiddenDbKey));

                // Intentional sign-out deletion removes key cleanly without touching unencrypted DB or leaving stale accounts.
                Assert.True(await provider.RemoveAsync(sessionKey));
                Assert.Null(await provider.GetAsync(sessionKey));
                Assert.False(await provider.RemoveAsync(sessionKey));
                Assert.Empty(provider.EnumerateValidatedKeychainAccountsNonInteractive());
                Assert.Null(MacKeychain.Read(identity.CredentialService, forbiddenDbKey));

                session.Admission.VerifyCurrentProfileAccess(session.SelectedInstance);
            }
            Assert.Null(CaptureDarwinFrameHead());
        }
        finally
        {
            foreach (var account in createdAccounts)
            {
                try { _ = MacKeychain.Remove(identity.CredentialService, account); }
                catch { }
            }
            SqliteConnection.ClearAllPools();
            DeleteDirectoryQuietly(tempRoot);
            Assert.Null(CaptureDarwinFrameHead());
        }
    }

    [Fact]
    public async Task DatabaseInitializationService_R799_R800_OriginalMigrationOpenUpgradesV1ToV3_AndManifestCodecsRoundTrip()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        Assert.Null(CaptureDarwinFrameHead());
        var tempRoot = CreatePrivateTempDirectory("aq-r799-r800");
        try
        {
            var identity = LocalStorageIdentity.ForDevelopmentAtRoot(tempRoot, "r799-v1-to-v3");
            EnsurePrivateDirectoryHierarchy(tempRoot, identity.DataDirectory);
            EnsurePrivateDirectoryHierarchy(tempRoot, identity.ConnectedDraftsDirectory);

            await CreateSeededV1DatabaseAsync(identity, "Migrating V1 Owner");

            using (var preMigrationSession = DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                       identity,
                       AppContext.BaseDirectory,
                       tempRoot))
            {
                Assert.NotNull(preMigrationSession);
                Assert.Equal(StartupDisposition.UpgradeRequiresVerifiedBaseline, preMigrationSession!.ObservedStartupDisposition);
                preMigrationSession.Baseline.VerifyBeforeMigratoryOpen();
                preMigrationSession.Admission.VerifyCurrentProfileAccess(preMigrationSession.SelectedInstance);

                // Upgrade user_version = 1 -> 3 inside a caller-owned transaction via InitializeOriginalMigrationOpen.
                var dbFactory = new LocalDatabaseFactory(identity.DatabasePath, useEncryption: false, keyProvider: null);
                var initializer = new DatabaseInitializationService(dbFactory);
                var firstSqlFrame = new object();
                var recordedPhases = new List<OriginalProfileMigrationBoundary>();
                var boundaryProbe = new RecordingMigrationBoundary((frame, phase) =>
                {
                    Assert.Same(firstSqlFrame, frame);
                    recordedPhases.Add(phase);
                });

                await using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = identity.DatabasePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString()))
                {
                    await conn.OpenAsync();
                    using var tx = conn.BeginTransaction();
                    var observation = initializer.InitializeOriginalMigrationOpen(conn, tx, firstSqlFrame, boundaryProbe);
                    Assert.Equal(3, observation.UserVersion);
                    Assert.Equal(LocalDatabaseSchemaDisposition.CurrentSchema, observation.Disposition);
                    Assert.Equal(OriginalProfileMigrationBoundary.BeforeFirstMutation, recordedPhases[0]);
                    Assert.Equal(OriginalProfileMigrationBoundary.PostMutationValidation, recordedPhases[^1]);
                    Assert.Equal(5, recordedPhases.Count(p => p == OriginalProfileMigrationBoundary.MigrationProgress));
                    tx.Commit();
                }
                SqliteConnection.ClearAllPools();
            }

            // Re-acquire Desktop session after migration -> must observe CurrentSchemaNoMigration and preserved v1 row.
            using (var postMigrationSession = DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                       identity,
                       AppContext.BaseDirectory,
                       tempRoot))
            {
                Assert.NotNull(postMigrationSession);
                Assert.Equal(StartupDisposition.CurrentSchemaNoMigration, postMigrationSession!.ObservedStartupDisposition);
                await using var roConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = identity.DatabasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
                await roConn.OpenAsync();
                using var cmd = roConn.CreateCommand();
                cmd.CommandText = "SELECT \"DisplayName\" FROM \"app_profiles\" LIMIT 1;";
                Assert.Equal("Migrating V1 Owner", cmd.ExecuteScalar() as string);
            }
            SqliteConnection.ClearAllPools();
            Assert.Null(CaptureDarwinFrameHead());

            // R800: InitialProfileBaselineManifestCodec (v2) & LocalProfileBaselineManifestCodec (v1) round-trip.
            var dbBytes = await File.ReadAllBytesAsync(identity.DatabasePath);
            var dbSha = Convert.ToHexStringLower(SHA256.HashData(dbBytes));
            var langBytes = "{\"language\":\"en\"}"u8.ToArray();
            var langSha = Convert.ToHexStringLower(SHA256.HashData(langBytes));
            var draftPartition = new string('a', 64);
            var draftHash = new string('b', 64);
            var draftBytes = "{\"draft\":true}"u8.ToArray();
            var draftSha = Convert.ToHexStringLower(SHA256.HashData(draftBytes));
            var draftRelPath = $"connected-drafts/{draftPartition}-{draftHash}.draft";
            var draftKeyName = $"cloud-drafts.v1.{draftPartition}";
            var sessionKeyName = "cloud-session.v1." + new string('A', 64);

            var v2Limits = new InitialProfileBaselineMetadataLimits(16, 4, 65536, 10L * 1024L * 1024L);
            var v2Members = new[]
            {
                new InitialProfileBaselineMember(0, "aquavelle.db", InitialProfileBaselineFileClass.Database, InitialProfileBaselinePresence.CopiedPresent, 0, 0, 0, -1, dbBytes.LongLength, dbSha, InitialDraftKeyAssociation.NotApplicable, null),
                new InitialProfileBaselineMember(1, "aquavelle.db-shm", InitialProfileBaselineFileClass.DatabaseShm, InitialProfileBaselinePresence.KnownAbsent, 1, null, 0, 0, null, null, InitialDraftKeyAssociation.NotApplicable, null),
                new InitialProfileBaselineMember(2, "aquavelle.db-wal", InitialProfileBaselineFileClass.DatabaseWal, InitialProfileBaselinePresence.KnownAbsent, 2, null, 0, 0, null, null, InitialDraftKeyAssociation.NotApplicable, null),
                new InitialProfileBaselineMember(3, draftRelPath, InitialProfileBaselineFileClass.CommittedDraft, InitialProfileBaselinePresence.CopiedPresent, 3, 3, 1, -1, draftBytes.LongLength, draftSha, InitialDraftKeyAssociation.ExactKeyReceived, draftKeyName),
                new InitialProfileBaselineMember(4, "gateway.json", InitialProfileBaselineFileClass.Gateway, InitialProfileBaselinePresence.KnownAbsent, 4, null, 0, 0, null, null, InitialDraftKeyAssociation.NotApplicable, null),
                new InitialProfileBaselineMember(5, "language.json", InitialProfileBaselineFileClass.Language, InitialProfileBaselinePresence.CopiedPresent, 5, 5, 0, -1, langBytes.LongLength, langSha, InitialDraftKeyAssociation.NotApplicable, null),
                new InitialProfileBaselineMember(6, "language.json.aqpack.json", InitialProfileBaselineFileClass.LanguagePack, InitialProfileBaselinePresence.KnownAbsent, 6, null, 0, 0, null, null, InitialDraftKeyAssociation.NotApplicable, null),
                new InitialProfileBaselineMember(7, "presentation.json", InitialProfileBaselineFileClass.Presentation, InitialProfileBaselinePresence.KnownAbsent, 7, null, 0, 0, null, null, InitialDraftKeyAssociation.NotApplicable, null)
            };
            var v2Providers = new[]
            {
                new InitialProfileBaselineProvider(0, 10, identity.CredentialService, sessionKeyName),
                new InitialProfileBaselineProvider(1, 11, identity.CredentialService, draftKeyName)
            };
            var v2Manifest = InitialProfileBaselineManifestCodec.Create(
                identity.CredentialService, 800UL, metadataPhaseOrdinal: 1, metadataOutputSlot: 12,
                v2Members, v2Providers, v2Limits);
            var v2Serialized = InitialProfileBaselineManifestCodec.Serialize(v2Manifest, v2Limits);
            var v2Parsed = InitialProfileBaselineManifestCodec.Parse(v2Serialized, v2Limits);
            Assert.Equal(v2Manifest.SelectedCredentialService, v2Parsed.SelectedCredentialService);
            Assert.Equal(v2Manifest.BindingVersion, v2Parsed.BindingVersion);
            Assert.Equal(v2Manifest.Members.Count, v2Parsed.Members.Count);
            Assert.Equal(v2Manifest.Providers.Count, v2Parsed.Providers.Count);
            Assert.Equal(v2Serialized, InitialProfileBaselineManifestCodec.Serialize(v2Parsed, v2Limits));

            var v1Entries = new[]
            {
                new LocalProfileBaselineEntry("aquavelle.db", LocalProfileBaselinePresence.Present, dbBytes.LongLength, dbSha),
                new LocalProfileBaselineEntry("language.json", LocalProfileBaselinePresence.Present, langBytes.LongLength, langSha),
                new LocalProfileBaselineEntry("language.json.aqpack.json", LocalProfileBaselinePresence.Absent, null, null),
                new LocalProfileBaselineEntry("presentation.json", LocalProfileBaselinePresence.Absent, null, null),
                new LocalProfileBaselineEntry("gateway.json", LocalProfileBaselinePresence.Absent, null, null),
                new LocalProfileBaselineEntry(draftRelPath, LocalProfileBaselinePresence.Present, draftBytes.LongLength, draftSha)
            };
            var v1Keys = new[]
            {
                new LocalProfileBaselineKeyReference(identity.CredentialService, draftKeyName)
            };
            var v1Manifest = LocalProfileBaselineManifestCodec.Create(v1Entries, v1Keys, 10L * 1024L * 1024L);
            var v1Serialized = LocalProfileBaselineManifestCodec.Serialize(v1Manifest, 10L * 1024L * 1024L);
            var v1Parsed = LocalProfileBaselineManifestCodec.Parse(v1Serialized, 10L * 1024L * 1024L);
            Assert.Equal(v1Manifest.Entries.Count, v1Parsed.Entries.Count);
            Assert.Equal(v1Manifest.KeyReferences.Count, v1Parsed.KeyReferences.Count);
            Assert.Equal(v1Serialized, LocalProfileBaselineManifestCodec.Serialize(v1Parsed, 10L * 1024L * 1024L));
            Assert.Null(CaptureDarwinFrameHead());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDirectoryQuietly(tempRoot);
            Assert.Null(CaptureDarwinFrameHead());
        }
    }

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

    private sealed class RecordingMigrationBoundary(
        Action<object?, OriginalProfileMigrationBoundary> check) : IOriginalProfileMigrationBoundary
    {
        public void CheckOriginalMigrationBoundary(object? sameActualSqlFrame, OriginalProfileMigrationBoundary phase) =>
            check(sameActualSqlFrame, phase);
    }

    private static DarwinFrameUse? CaptureDarwinFrameHead() =>
        (DarwinFrameUse?)typeof(DarwinFrameUse)
            .GetMethod("CaptureOriginalHead", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, null);

    private sealed class RecordingFailureReceiver : IOriginalBaselineFailureReceiver
    {
        public Exception? First { get; private set; }
        public Exception? Later { get; private set; }

        public void ReceiveOriginalFailure(object actualOperationReceiver, Exception originalFirst, Exception? actualLater)
        {
            First ??= originalFirst;
            Later ??= actualLater;
        }
    }

    private static void DeleteDirectoryBestEffort(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }
}

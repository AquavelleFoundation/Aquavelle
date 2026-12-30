// SPDX-License-Identifier: MPL-2.0

using System.Reflection;
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Services;
using Aquavelle.Platform.Desktop;
using Aquavelle.Platform.Desktop.Services;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Platform.Desktop.Storage.Darwin;

namespace Aquavelle.Infrastructure.Tests.Services;

public sealed class Wave25_FirstUseDarwinAdmissionRegressionTests
{
    private static DarwinFrameUse? CaptureDarwinFrameHead() =>
        (DarwinFrameUse?)typeof(DarwinFrameUse)
            .GetMethod("CaptureOriginalHead", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, null);

    private static string CreateTempDirectory(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteDirectoryQuietly(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return;

        try { Directory.Delete(path, recursive: true); }
        catch { }
    }

    [Fact]
    public void LocalStorageIdentity_Default_ResolvesRootedAquavellePath_NeverEmpty()
    {
        var identity = LocalStorageIdentity.Default;
        Assert.False(string.IsNullOrWhiteSpace(identity.DataDirectory));
        Assert.True(Path.IsPathFullyQualified(identity.DataDirectory), $"Expected rooted path, got '{identity.DataDirectory}'.");
        Assert.Equal("Aquavelle", Path.GetFileName(Path.TrimEndingDirectorySeparator(identity.DataDirectory)));
        Assert.Equal("default", identity.Channel);
        Assert.Equal("default", identity.Profile);

        var desktopSelection = LocalStorageIdentity.ResolveDesktopArguments([]);
        Assert.Equal(identity.DataDirectory, desktopSelection.Identity.DataDirectory);
        Assert.Equal("default", desktopSelection.Identity.Channel);
        Assert.Empty(desktopSelection.ForwardedArguments);
    }

    [Fact]
    public void TryComputeUserOwnedRootSuffix_ResolvesMissingUserOwnedAncestors_WithoutEscapingHome()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        var rawProfile = Environment.GetFolderPath(
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolderOption.DoNotVerify);
        if (!string.IsNullOrWhiteSpace(rawProfile) && Path.IsPathFullyQualified(rawProfile))
        {
            var normalizedHome = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawProfile));
            var homeSegmentCount = DarwinProfileNativeAdmission
                .CreateRootWalkSegments(normalizedHome, DarwinOwnerSelection.RootOrEffectiveUser)
                .Length;

            var missingDeepDataDir = Path.Combine(
                normalizedHome,
                $"aq-w25-nonexistent-{Guid.NewGuid():N}",
                "Application Support",
                "Aquavelle");

            Assert.True(
                DarwinProfileNativeAdmission.TryComputeUserOwnedRootSuffix(
                    missingDeepDataDir,
                    "default",
                    existingAncestorRoot: null,
                    out var firstSegment,
                    out var error),
                error);
            Assert.Null(error);
            Assert.Equal(homeSegmentCount, firstSegment);
        }

        // Explicit ancestor root preserves exact segment offset and rejects non-matching/relative roots.
        var explicitRoot = CreateTempDirectory("aq-w25-ancestor");
        try
        {
            var nestedTarget = Path.Combine(explicitRoot, "Library", "Application Support", "Aquavelle");
            var expectedOffset = DarwinProfileNativeAdmission
                .CreateRootWalkSegments(explicitRoot, DarwinOwnerSelection.RootOrEffectiveUser)
                .Length;

            Assert.True(
                DarwinProfileNativeAdmission.TryComputeUserOwnedRootSuffix(
                    nestedTarget,
                    "default",
                    explicitRoot,
                    out var explicitSegment,
                    out var explicitErr),
                explicitErr);
            Assert.Equal(expectedOffset, explicitSegment);

            Assert.False(
                DarwinProfileNativeAdmission.TryComputeUserOwnedRootSuffix(
                    nestedTarget,
                    "default",
                    "relative/root",
                    out _,
                    out var relErr));
            Assert.NotNull(relErr);

            Assert.False(
                DarwinProfileNativeAdmission.TryComputeUserOwnedRootSuffix(
                    nestedTarget,
                    "default",
                    Path.Combine(explicitRoot, "OtherPrefix"),
                    out _,
                    out var mismatchErr));
            Assert.NotNull(mismatchErr);
        }
        finally
        {
            DeleteDirectoryQuietly(explicitRoot);
        }
    }

    [Fact]
    public void CollectProvisioningOtherLeaves_IncludesToolsDevelopmentAndLargeDb_WhileExcludingSymlinksAndScratchNames()
    {
        var tempRoot = CreateTempDirectory("aq-w25-leaves");
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "Tools"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "development"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "session-workspace"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "session-workspace-ava-state"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "MediaPlayer"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "cloud-credentials"));
            var draftsDir = Path.Combine(tempRoot, "connected-drafts");
            Directory.CreateDirectory(draftsDir);

            // Large (>256 KiB) pre-existing database + companion files + previous crashed scratch file + .DS_Store
            File.WriteAllBytes(Path.Combine(tempRoot, "aquavelle.db"), new byte[350 * 1024]);
            File.WriteAllText(Path.Combine(tempRoot, "presentation.json"), "{}");
            File.WriteAllText(Path.Combine(tempRoot, "language.json"), "{}");
            File.WriteAllText(Path.Combine(tempRoot, "gateway.json"), "{}");
            File.WriteAllText(Path.Combine(tempRoot, "custom-companion.json"), "{}");
            File.WriteAllBytes(Path.Combine(tempRoot, ".DS_Store"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(tempRoot, ".instance.lock"), []);
            File.WriteAllBytes(Path.Combine(tempRoot, ".aquavelle-provision-old123.lock"), []);

            // Populate >12 connected drafts to ensure no 8-file discovery ceiling exists.
            for (var i = 0; i < 12; i++)
            {
                var hexA = new string((char)('a' + (i % 6)), 64);
                var hexB = $"{i:x2}" + new string('0', 62);
                File.WriteAllText(Path.Combine(draftsDir, $"{hexA}-{hexB}.draft"), "{}");
            }

            // Symlink inside DataDirectory MUST NOT be whitelisted in otherLeaves.
            var linkPath = Path.Combine(tempRoot, "evil-link");
            File.CreateSymbolicLink(linkPath, Path.Combine(tempRoot, "presentation.json"));

            const string curSentinel = ".aquavelle-provision-cur999.lock";
            const string curOutDir = ".aquavelle-provision-out-cur999";
            const string curTemp = ".aquavelle-prov-cur999-0.tmp";
            const string curPub = ".aquavelle-prov-cur999-0.bin";

            var appLeaves = DarwinProfileNativeAdmission.CollectProvisioningOtherLeaves(
                tempRoot,
                includeAppBaselineRules: true,
                curSentinel,
                curOutDir,
                curTemp,
                curPub);

            Assert.Equal(appLeaves.Length, appLeaves.Distinct(StringComparer.Ordinal).Count());
            Assert.Contains("Tools", appLeaves);
            Assert.Contains("development", appLeaves);
            Assert.Contains("session-workspace", appLeaves);
            Assert.Contains("session-workspace-ava-state", appLeaves);
            Assert.Contains("aquavelle.db", appLeaves);
            Assert.Contains("presentation.json", appLeaves);
            Assert.Contains("custom-companion.json", appLeaves);
            Assert.Contains(".DS_Store", appLeaves);
            Assert.Contains(".instance.lock", appLeaves);
            Assert.Contains(".aquavelle-provision-old123.lock", appLeaves);

            Assert.DoesNotContain(curSentinel, appLeaves);
            Assert.DoesNotContain(curOutDir, appLeaves);
            Assert.DoesNotContain(curTemp, appLeaves);
            Assert.DoesNotContain(curPub, appLeaves);
            Assert.DoesNotContain("evil-link", appLeaves);

            var draftLeaves = DarwinProfileNativeAdmission.CollectProvisioningOtherLeaves(
                draftsDir,
                includeAppBaselineRules: false,
                curSentinel,
                curOutDir,
                curTemp,
                curPub);
            Assert.Contains(".DS_Store", draftLeaves);
            Assert.Equal(12, draftLeaves.Count(static x => x.EndsWith(".draft", StringComparison.Ordinal)));
        }
        finally
        {
            DeleteDirectoryQuietly(tempRoot);
        }
    }

    [Fact]
    public void ProvisioningGraphConstruction_SucceedsForCleanDefaultAndPopulatedLegacyDirectories_WithIsolatedKeychainService()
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

        var tempRoot = CreateTempDirectory("aq-w25-graph");
        try
        {
            // 1) Clean non-existent macOS Application Support/Aquavelle (app + connected-drafts)
            var cleanAppSupportIdentity = LocalStorageIdentity.DefaultAtRoot(
                Path.Combine(tempRoot, "clean-case", "Library", "Application Support", "Aquavelle"));
            Assert.True(
                DarwinProfileNativeAdmission.TryComputeUserOwnedRootSuffix(
                    cleanAppSupportIdentity.DataDirectory,
                    cleanAppSupportIdentity.Channel,
                    tempRoot,
                    out var appSupportFirstSeg,
                    out var appSupportErr),
                appSupportErr);

            DarwinProfileNativeAdmission.ValidateProvisioningGraphConstruction(
                verifiedImagePath,
                cleanAppSupportIdentity,
                cleanAppSupportIdentity.DataDirectory,
                appSupportFirstSeg,
                includeAppBaselineRules: true);
            DarwinProfileNativeAdmission.ValidateProvisioningGraphConstruction(
                verifiedImagePath,
                cleanAppSupportIdentity,
                cleanAppSupportIdentity.ConnectedDraftsDirectory,
                appSupportFirstSeg,
                includeAppBaselineRules: false);
            Assert.Null(CaptureDarwinFrameHead());

            // 2) Clean non-existent ~/.local/share/Aquavelle
            var cleanXdgIdentity = LocalStorageIdentity.DefaultAtRoot(
                Path.Combine(tempRoot, "clean-xdg", ".local", "share", "Aquavelle"));
            Assert.True(
                DarwinProfileNativeAdmission.TryComputeUserOwnedRootSuffix(
                    cleanXdgIdentity.DataDirectory,
                    cleanXdgIdentity.Channel,
                    tempRoot,
                    out var xdgFirstSeg,
                    out var xdgErr),
                xdgErr);

            DarwinProfileNativeAdmission.ValidateProvisioningGraphConstruction(
                verifiedImagePath,
                cleanXdgIdentity,
                cleanXdgIdentity.DataDirectory,
                xdgFirstSeg,
                includeAppBaselineRules: true);
            Assert.Null(CaptureDarwinFrameHead());

            // 3) Pre-existing populated legacy directory without profile.lock (Tools/, development/, .DS_Store, >256 KiB DB, >70 entries)
            var legacyDir = Path.Combine(tempRoot, "legacy-populated", "Aquavelle");
            Directory.CreateDirectory(Path.Combine(legacyDir, "Tools"));
            Directory.CreateDirectory(Path.Combine(legacyDir, "development", "p8d-wave15-pilot"));
            Directory.CreateDirectory(Path.Combine(legacyDir, "session-workspace"));
            File.WriteAllBytes(Path.Combine(legacyDir, "aquavelle.db"), new byte[350 * 1024]);
            File.WriteAllText(Path.Combine(legacyDir, "presentation.json"), "{}");
            File.WriteAllBytes(Path.Combine(legacyDir, ".DS_Store"), [1]);
            File.WriteAllBytes(Path.Combine(legacyDir, ".aquavelle-provision-stale123.lock"), []);
            for (var i = 0; i < 75; i++)
                File.WriteAllText(Path.Combine(legacyDir, $"custom-{i:D3}.dat"), "ok");

            var legacyIdentity = LocalStorageIdentity.DefaultAtRoot(legacyDir);
            Assert.True(
                DarwinProfileNativeAdmission.TryComputeUserOwnedRootSuffix(
                    legacyIdentity.DataDirectory,
                    legacyIdentity.Channel,
                    tempRoot,
                    out var legacyFirstSeg,
                    out var legacyErr),
                legacyErr);

            DarwinProfileNativeAdmission.ValidateProvisioningGraphConstruction(
                verifiedImagePath,
                legacyIdentity,
                legacyIdentity.DataDirectory,
                legacyFirstSeg,
                includeAppBaselineRules: true);
            DarwinProfileNativeAdmission.ValidateProvisioningGraphConstruction(
                verifiedImagePath,
                legacyIdentity,
                legacyIdentity.ConnectedDraftsDirectory,
                legacyFirstSeg,
                includeAppBaselineRules: false);
            Assert.Null(CaptureDarwinFrameHead());
        }
        finally
        {
            DeleteDirectoryQuietly(tempRoot);
            Assert.Null(CaptureDarwinFrameHead());
        }
    }

    [Fact]
    public void Program_RunDesktopMainEntry_MapsRefusalsToCleanNonZeroExitCodes_WithoutSigabrt()
    {
        using var okErr = new StringWriter();
        Assert.Equal(0, Program.RunDesktopMainEntry(["--help"], okErr, static _ => 0));
        Assert.Equal(string.Empty, okErr.ToString());

        using var argErr = new StringWriter();
        Assert.Equal(2, Program.RunDesktopMainEntry(["--bad"], argErr, static _ => throw new ArgumentException("bad flag")));
        Assert.Contains("invalid arguments", argErr.ToString(), StringComparison.Ordinal);

        using var leaseErr = new StringWriter();
        Assert.Equal(
            3,
            Program.RunDesktopMainEntry(
                [],
                leaseErr,
                static _ => throw new ProcessProfileLeaseUnavailableException(
                    ProcessProfileLeaseUnavailableReason.AlreadyOwned,
                    new IOException("locked"))));
        Assert.Contains("profile already in use: AlreadyOwned", leaseErr.ToString(), StringComparison.Ordinal);

        using var storageErr = new StringWriter();
        Assert.Equal(4, Program.RunDesktopMainEntry([], storageErr, static _ => throw new LocalStorageException("corrupt db")));
        Assert.Contains("local storage check failed", storageErr.ToString(), StringComparison.Ordinal);

        Exception[] admissionRefusals =
        [
            new InvalidOperationException("The complete original baseline plan is unavailable or unsupported."),
            new UnauthorizedAccessException("permission denied"),
            new IOException("io refused"),
            new PlatformNotSupportedException("unsupported host")
        ];
        foreach (var refusal in admissionRefusals)
        {
            using var err = new StringWriter();
            Assert.Equal(5, Program.RunDesktopMainEntry([], err, _ => throw refusal));
            Assert.Contains("storage admission unavailable", err.ToString(), StringComparison.Ordinal);
        }

        // Preserve existing RunDesktopMain contract while RunDesktopMainEntry catches malformed CLI invocations cleanly.
        Assert.Throws<ArgumentException>(() => Program.RunDesktopMain(["--development-profile"]));
        using var realCliErr = new StringWriter();
        Assert.Equal(2, Program.RunDesktopMainEntry(["--development-profile"], realCliErr));
        Assert.Contains("invalid arguments", realCliErr.ToString(), StringComparison.Ordinal);
        Assert.Null(CaptureDarwinFrameHead());
    }

    [Fact]
    public async Task DarwinProfileNativeAdmission_Wave25_CleanDefaultAndPopulatedLegacy_AcquireAndTransition_WhenRootWalkPermitted()
    {
        if (!DarwinProfileNativeAdmission.IsSupportedDarwinArm64)
            return;

        Assert.Null(CaptureDarwinFrameHead());
        var tempRoot = CreateTempDirectory("aq-w25-e2e");
        if (OperatingSystem.IsMacOS())
            File.SetUnixFileMode(tempRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var cleanIdentity = LocalStorageIdentity.DefaultAtRoot(
                Path.Combine(tempRoot, "clean", "Library", "Application Support", "Aquavelle"));

            using (var session = DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                cleanIdentity,
                AppContext.BaseDirectory,
                existingAncestorRoot: tempRoot))
            {
                Assert.NotNull(session);
                Assert.Equal(StartupDisposition.NoPriorDataVerified, session!.ObservedStartupDisposition);
                var schemaVersion = await session.TransitionToMutableLifecycleAsync(cleanIdentity);
                Assert.Equal(0, schemaVersion);
                Assert.True(session.IsMutableLifecycleActive);
                Assert.True(Directory.Exists(cleanIdentity.DataDirectory));
                Assert.True(Directory.Exists(cleanIdentity.ConnectedDraftsDirectory));
            }
            Assert.Null(CaptureDarwinFrameHead());

            // Simulate pre-existing Wave 15 artifacts without profile.lock (Tools/, development/, .DS_Store) + re-acquire.
            var legacyDir = Path.Combine(tempRoot, "legacy", "Aquavelle");
            Directory.CreateDirectory(legacyDir);
            Directory.CreateDirectory(Path.Combine(legacyDir, "Tools"));
            Directory.CreateDirectory(Path.Combine(legacyDir, "development", "pilot"));
            File.WriteAllBytes(Path.Combine(legacyDir, ".DS_Store"), [1]);
            File.WriteAllText(Path.Combine(legacyDir, "presentation.json"), "{}");
            if (OperatingSystem.IsMacOS())
            {
                File.SetUnixFileMode(Path.GetDirectoryName(legacyDir)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(legacyDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            var legacyIdentity = LocalStorageIdentity.DefaultAtRoot(legacyDir);
            using (var legacySession = DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
                legacyIdentity,
                AppContext.BaseDirectory,
                existingAncestorRoot: tempRoot))
            {
                Assert.NotNull(legacySession);
                var legacySchema = await legacySession!.TransitionToMutableLifecycleAsync(legacyIdentity);
                Assert.Equal(0, legacySchema);
                Assert.True(legacySession.IsMutableLifecycleActive);
            }
            Assert.Null(CaptureDarwinFrameHead());
        }
        finally
        {
            DeleteDirectoryQuietly(tempRoot);
            Assert.Null(CaptureDarwinFrameHead());
        }
    }
}

// SPDX-License-Identifier: MPL-2.0

using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Recovery;
using Aquavelle.Application.Services;
using Aquavelle.Infrastructure.Data;
using Aquavelle.Infrastructure.Recovery;
using Aquavelle.Infrastructure.Services;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Abstractions.Security;
using Innvt.Framework.Abstractions.Transport;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Core.Recovery;
using Innvt.Framework.Platform.Desktop.Storage.Darwin;
using Innvt.Framework.Profile.Desktop.Storage;
using Microsoft.Data.Sqlite;

namespace Aquavelle.Platform.Desktop.Services;

/// <summary>
/// Verified ABI1 Darwin profile native admission adapter wrapping <see cref="DarwinProfileNativeSupplier"/>
/// and <see cref="ProcessProfileLeaseProvider"/> with fail-closed symlink/tampering rejection and deterministic teardown.
/// </summary>
internal static class DarwinProfileNativeAdmission
{
    private static readonly UTF8Encoding StrictUtf8NoBom = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    internal static bool IsSupportedDarwinArm64 =>
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    internal static bool TryResolveVerifiedImagePath(
        string? stagedOrArtifactsRoot,
        [NotNullWhen(true)] out string? verifiedImagePath,
        [NotNullWhen(true)] out DarwinProfileNativeManifest? manifest,
        out string? errorMessage)
    {
        if (!IsSupportedDarwinArm64)
        {
            verifiedImagePath = null;
            manifest = null;
            errorMessage = "Darwin native profile admission requires macOS arm64.";
            return false;
        }

        return DarwinProfileNativeSupplier.TryResolveVerifiedImagePath(
            stagedOrArtifactsRoot,
            out verifiedImagePath,
            out manifest,
            out errorMessage);
    }

    internal static DarwinDirectorySelection[] CreateRootWalkSegments(
        string absoluteRealProfileDirectory,
        DarwinOwnerSelection directoryOwner = DarwinOwnerSelection.RootOrEffectiveUser)
    {
        if (!IsSupportedDarwinArm64)
            throw new PlatformNotSupportedException("Darwin native profile admission requires macOS arm64.");

        return DarwinProfileNativeSupplier.CreateRootWalkSegments(absoluteRealProfileDirectory, directoryOwner);
    }

    internal static int ComputeMinimumFundedReceiptCapacity(int dataEntryCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(dataEntryCount);
        return checked(8 * dataEntryCount + 13);
    }

    internal static DarwinProfileFrame CreateAndBindProfileFrame(
        string verifiedImagePath,
        object originalContext,
        string absoluteRealProfileDirectory,
        string sentinelLeaf,
        DarwinOwnerSelection anchorOwner,
        DarwinEntryIntent sentinelIntent,
        ReadOnlySpan<DarwinEntrySelection> dataEntries,
        out SupplierProfileInterval interval,
        out int segmentCount,
        DarwinOwnerSelection directoryOwner = DarwinOwnerSelection.RootOrEffectiveUser,
        int? fundedHostCheckReceiptCapacity = null,
        int externalUseCapacity = 4)
    {
        if (!IsSupportedDarwinArm64)
            throw new PlatformNotSupportedException("Darwin native profile admission requires macOS arm64.");

        ArgumentException.ThrowIfNullOrWhiteSpace(verifiedImagePath);
        ArgumentNullException.ThrowIfNull(originalContext);
        ArgumentException.ThrowIfNullOrWhiteSpace(absoluteRealProfileDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(sentinelLeaf);

        segmentCount = DarwinProfileNativeSupplier
            .CreateRootWalkSegments(absoluteRealProfileDirectory, directoryOwner)
            .Length;

        var minimumCapacity = ComputeMinimumFundedReceiptCapacity(dataEntries.Length);
        var capacity = fundedHostCheckReceiptCapacity ?? minimumCapacity;
        if (capacity < minimumCapacity)
            throw new ArgumentOutOfRangeException(
                nameof(fundedHostCheckReceiptCapacity),
                $"Receipt capacity {capacity} is below the required minimum {minimumCapacity}.");

        interval = new SupplierProfileInterval();
        var frame = DarwinProfileNativeSupplier.CreateVerifiedProfileFrame(
            verifiedImagePath,
            interval,
            originalContext,
            absoluteRealProfileDirectory,
            sentinelLeaf,
            anchorOwner,
            sentinelIntent,
            dataEntries,
            capacity,
            externalUseCapacity,
            directoryOwner);
        interval.BindFrame(frame);
        return frame;
    }

    internal static IProcessProfileLease AcquireLeaseFromPreparedFrame(
        DarwinProfileFrame frame,
        string absolutePersistentLockPath)
    {
        if (!IsSupportedDarwinArm64)
            throw new PlatformNotSupportedException("Darwin native profile admission requires macOS arm64.");

        ArgumentNullException.ThrowIfNull(frame);
        ArgumentException.ThrowIfNullOrWhiteSpace(absolutePersistentLockPath);

        // Bind strictly to the native frame admission binding; never pass a null binding fallback.
        var binding = DarwinProfileNativeSupplier.CreateLeaseBinding(frame);
        var provider = new ProcessProfileLeaseProvider(binding);
        return provider.Acquire(absolutePersistentLockPath);
    }

    internal static DarwinProfileAdmissionSession AcquireExclusive(
        string? stagedOrArtifactsRoot,
        string absoluteRealProfileDirectory,
        string sentinelLeaf,
        DarwinOwnerSelection anchorOwner = DarwinOwnerSelection.RootOnly,
        DarwinEntryIntent sentinelIntent = DarwinEntryIntent.ExplicitExclusiveCreate,
        DarwinOwnerSelection directoryOwner = DarwinOwnerSelection.RootOrEffectiveUser,
        ReadOnlySpan<DarwinEntrySelection> dataEntries = default,
        int externalUseCapacity = 4,
        object? originalContext = null,
        bool? ignoreStorageFailureOnDispose = null)
    {
        if (!TryResolveVerifiedImagePath(
                stagedOrArtifactsRoot,
                out var verifiedImagePath,
                out var manifest,
                out var resolveError))
        {
            throw new InvalidOperationException(
                resolveError ?? "Unable to resolve and verify the Darwin native profile library.");
        }

        var frame = CreateAndBindProfileFrame(
            verifiedImagePath,
            originalContext ?? new object(),
            absoluteRealProfileDirectory,
            sentinelLeaf,
            anchorOwner,
            sentinelIntent,
            dataEntries,
            out var interval,
            out var segmentCount,
            directoryOwner,
            fundedHostCheckReceiptCapacity: null,
            externalUseCapacity: externalUseCapacity);

        var sentinelPath = Path.Combine(absoluteRealProfileDirectory, sentinelLeaf);
        try
        {
            frame.ConstructOriginalGraphOnce();
            frame.PrepareStorageOnce();
            frame.InspectAcquireOnce();

            var lease = AcquireLeaseFromPreparedFrame(frame, sentinelPath);
            return new DarwinProfileAdmissionSession(
                frame,
                interval,
                segmentCount,
                verifiedImagePath,
                manifest,
                sentinelPath,
                lease,
                ignoreStorageFailureOnDispose ?? (sentinelIntent == DarwinEntryIntent.ExplicitExclusiveCreate));
        }
        catch
        {
            RetireFrameCleanly(
                frame,
                segmentCount,
                ignoreStorageFailure: true,
                allowHeldRefusalCleanup: true);
            throw;
        }
    }

    internal static DarwinProtectedDesktopSession? AcquireProtectedDesktopSession(
        LocalStorageIdentity identity,
        string? stagedOrArtifactsRoot = null,
        string? existingAncestorRoot = null)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (!IsSupportedDarwinArm64)
            return null;

        const string installedHostIdentifier = "com.innvt.aquavelle";
        var isDevelopment = string.Equals(identity.Channel, "development", StringComparison.Ordinal);
        var expectedRole = isDevelopment
            ? LocalInstanceRole.Development
            : LocalInstanceRole.Installed;
        var hostIdentifier = isDevelopment
            ? $"com.innvt.aquavelle.development.{identity.Profile}"
            : installedHostIdentifier;

        if (!TryResolveVerifiedImagePath(
                stagedOrArtifactsRoot,
                out var verifiedImagePath,
                out _,
                out var resolveError))
        {
            throw new InvalidOperationException(
                resolveError ?? "Unable to resolve and verify the Darwin native profile library.");
        }

        var normalizedDataDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(identity.DataDirectory));
        var canonicalProfileDir = TryCanonicalizeMacOsSystemPrefix(normalizedDataDir);
        var realDbPath = Path.Combine(canonicalProfileDir, "aquavelle.db");

        StartupDisposition ObserveDesktopSchemaDisposition(StartupDisposition raw)
        {
            if (raw == StartupDisposition.NoPriorDataVerified)
                return IsPathPresentOrSymlink(realDbPath)
                    ? StartupDisposition.RefusedOrUnknown
                    : StartupDisposition.NoPriorDataVerified;

            try
            {
                var expectedHost = LocalOriginalProfileSqlScope.InspectDarwinHostFileIdentity(realDbPath);
                var connectionString = new SqliteConnectionStringBuilder
                {
                    DataSource = realDbPath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false
                }.ToString();

                using var connection = new SqliteConnection(connectionString);
                connection.Open();
                using var transaction = connection.BeginTransaction(deferred: true);
                _ = LocalOriginalProfileSqlScope.VerifyOpenedHandleCorrespondence(
                    connection,
                    realDbPath,
                    "aquavelle.db",
                    expectedHost);

                var observed = LocalDatabaseSchemaObserver.ObserveOriginalExistingProfile(connection, transaction);
                transaction.Rollback();
                return observed;
            }
            catch
            {
                return StartupDisposition.RefusedOrUnknown;
            }
        }

        var hasExistingSymlinkFreeDir = Directory.Exists(normalizedDataDir) &&
                                        TryVerifyDirectoryChainNoUserSymlinks(normalizedDataDir, out _);
        var preLockSentinelExists = hasExistingSymlinkFreeDir &&
                                    IsRegularFileWithoutReparsePoint(Path.Combine(canonicalProfileDir, "profile.lock"));

        ProtectedProfileAdmission<DesktopSecureStorageService> admission;
        var runPostLockProvisioning = false;
        if (preLockSentinelExists)
        {
            // Acquire the compiled admission and OS flock BEFORE touching drafts or provisioning
            // so a second concurrent launch fails immediately on AlreadyOwned contention.
            admission = DarwinProtectedProfileAdmissionFactory.CreateAndAcquire<DesktopSecureStorageService>(
                expectedRole: expectedRole,
                hostIdentifier: hostIdentifier,
                absoluteProfileDirectory: normalizedDataDir,
                persistentLockLeaf: "profile.lock",
                dataLeaves: ["aquavelle.db"],
                installedHostIdentifier: installedHostIdentifier,
                stagedOrArtifactsRoot: stagedOrArtifactsRoot,
                schemaDispositionObserver: ObserveDesktopSchemaDisposition,
                baselineWork: null,
                roleSupplier: null,
                directoryOwner: DarwinOwnerSelection.EffectiveUserOnly,
                anchorOwner: DarwinOwnerSelection.RootOnly);
            runPostLockProvisioning = true;
        }
        else
        {
            if (!TryProvisionFirstUseDirectories(verifiedImagePath, identity, out var provision, existingAncestorRoot))
            {
                throw provision.FirstFailure ?? new InvalidOperationException(
                    provision.ErrorMessage ?? "Unable to provision profile storage directories.");
            }

            admission = DarwinProtectedProfileAdmissionFactory.CreateAndAcquire<DesktopSecureStorageService>(
                expectedRole: expectedRole,
                hostIdentifier: hostIdentifier,
                absoluteProfileDirectory: normalizedDataDir,
                persistentLockLeaf: "profile.lock",
                dataLeaves: ["aquavelle.db"],
                installedHostIdentifier: installedHostIdentifier,
                stagedOrArtifactsRoot: stagedOrArtifactsRoot,
                schemaDispositionObserver: ObserveDesktopSchemaDisposition,
                baselineWork: null,
                roleSupplier: null,
                directoryOwner: DarwinOwnerSelection.EffectiveUserOnly,
                anchorOwner: DarwinOwnerSelection.RootOnly);
        }

        IProcessProfileLease? profileLease = null;
        DesktopSecureStorageService? protectedProvider = null;
        try
        {
            if (runPostLockProvisioning &&
                !TryProvisionFirstUseDirectories(verifiedImagePath, identity, out var postLockProvision, existingAncestorRoot))
            {
                throw postLockProvision.FirstFailure ?? new InvalidOperationException(
                    postLockProvision.ErrorMessage ?? "Unable to verify profile storage directories.");
            }

            var selectedInstance = admission.CaptureSelectedInstance();
            profileLease = new ProcessProfileLeaseProvider(admission)
                .Acquire(admission.RoleBinding.AbsolutePersistentLockPath);
            var coldStartup = selectedInstance.CaptureOriginalColdStartup();
            var disposition = coldStartup.ObserveStartupDisposition();
            if (disposition == StartupDisposition.RefusedOrUnknown)
                throw new LocalStorageException("The profile database is corrupted or has an unsupported layout.");

            var baseline = coldStartup.CaptureColdExistingBaselineAsync().GetAwaiter().GetResult();
            if (disposition == StartupDisposition.UpgradeRequiresVerifiedBaseline)
                baseline.VerifyBeforeMigratoryOpen();

            protectedProvider = admission.CaptureOriginalProtectedProvider(
                selectedInstance,
                coldStartup,
                () => new DesktopSecureStorageService(identity));
            admission.VerifyOriginalProtectedProvider(selectedInstance, coldStartup, baseline, protectedProvider);
            admission.VerifyCurrentProfileAccess(selectedInstance);

            return new DarwinProtectedDesktopSession(
                admission,
                profileLease,
                selectedInstance,
                coldStartup,
                baseline,
                disposition,
                protectedProvider,
                identity.CredentialService);
        }
        catch
        {
            if (protectedProvider is not null)
            {
                try { protectedProvider.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
                catch { }
            }

            if (profileLease is not null)
            {
                try { profileLease.Dispose(); }
                catch { }
            }

            try { admission.Dispose(); }
            catch { }

            throw;
        }
    }

    internal static DarwinProfileAdmissionSession? AcquireExclusiveForDesktopLaunch(
        LocalStorageIdentity identity,
        string? stagedOrArtifactsRoot = null,
        string? existingAncestorRoot = null,
        object? originalContext = null)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (!IsSupportedDarwinArm64)
            return null;

        if (!TryResolveVerifiedImagePath(
                stagedOrArtifactsRoot,
                out var verifiedImagePath,
                out _,
                out var resolveError))
        {
            throw new InvalidOperationException(
                resolveError ?? "Unable to resolve and verify the Darwin native profile library.");
        }

        // If the profile directory and lock sentinel already exist safely without symlinks,
        // acquire the exclusive flock first so a contended second launch never touches drafts/provisioning.
        if (Directory.Exists(identity.DataDirectory) && !IsReparsePointPath(identity.DataDirectory))
        {
            var preRealDir = ResolveRealPath(identity.DataDirectory);
            var existingLockPath = Path.Combine(preRealDir, "profile.lock");
            if (File.Exists(existingLockPath) && !IsReparsePointPath(existingLockPath))
            {
                var earlySession = AcquireExclusive(
                    stagedOrArtifactsRoot,
                    preRealDir,
                    "profile.lock",
                    DarwinOwnerSelection.RootOnly,
                    DarwinEntryIntent.ExistingOnly,
                    DarwinOwnerSelection.RootOrEffectiveUser,
                    originalContext: originalContext,
                    ignoreStorageFailureOnDispose: false);
                try
                {
                    if (!TryProvisionFirstUseDirectories(verifiedImagePath, identity, out var postLockProvision, existingAncestorRoot))
                    {
                        throw postLockProvision.FirstFailure ?? new InvalidOperationException(
                            postLockProvision.ErrorMessage ?? "Unable to verify profile storage directories.");
                    }
                    return earlySession;
                }
                catch
                {
                    earlySession.Dispose();
                    throw;
                }
            }
        }

        if (!TryProvisionFirstUseDirectories(verifiedImagePath, identity, out var provision, existingAncestorRoot))
        {
            throw provision.FirstFailure ?? new InvalidOperationException(
                provision.ErrorMessage ?? "Unable to provision profile storage directories.");
        }

        var realProfileDirectory = ResolveRealPath(identity.DataDirectory);
        var lockPath = Path.Combine(realProfileDirectory, "profile.lock");
        var preferExisting = File.Exists(lockPath);
        var intent = preferExisting
            ? DarwinEntryIntent.ExistingOnly
            : DarwinEntryIntent.ExplicitExclusiveCreate;

        try
        {
            return AcquireExclusive(
                stagedOrArtifactsRoot,
                realProfileDirectory,
                "profile.lock",
                DarwinOwnerSelection.RootOnly,
                intent,
                DarwinOwnerSelection.RootOrEffectiveUser,
                originalContext: originalContext,
                ignoreStorageFailureOnDispose: false);
        }
        catch (Exception ex) when (!preferExisting && ex is not ProcessProfileLeaseUnavailableException && File.Exists(lockPath))
        {
            // Another process won the first-creation race for profile.lock; now contend cleanly on ExistingOnly flock.
            return AcquireExclusive(
                stagedOrArtifactsRoot,
                realProfileDirectory,
                "profile.lock",
                DarwinOwnerSelection.RootOnly,
                DarwinEntryIntent.ExistingOnly,
                DarwinOwnerSelection.RootOrEffectiveUser,
                originalContext: originalContext,
                ignoreStorageFailureOnDispose: false);
        }
    }

    private static bool IsReparsePointPath(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if (attrs.HasFlag(FileAttributes.ReparsePoint))
                return true;
            return new FileInfo(path).LinkTarget is not null || new DirectoryInfo(path).LinkTarget is not null;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsPathPresentOrSymlink(string path)
    {
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
                return true;
            var fileInfo = new FileInfo(path);
            if (fileInfo.LinkTarget is not null)
                return true;
            var attrs = File.GetAttributes(path);
            return attrs != (FileAttributes)(-1);
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch
        {
            return true;
        }
    }

    private static bool IsRegularFileWithoutReparsePoint(string path)
    {
        try
        {
            if (!File.Exists(path))
                return false;
            var info = new FileInfo(path);
            if (info.LinkTarget is not null)
                return false;
            var attrs = info.Attributes;
            return attrs != (FileAttributes)(-1) &&
                   !attrs.HasFlag(FileAttributes.ReparsePoint) &&
                   !attrs.HasFlag(FileAttributes.Directory);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsMacOsSystemRootSymlink(DirectoryInfo dir) =>
        OperatingSystem.IsMacOS() &&
        ((string.Equals(dir.FullName, "/var", StringComparison.Ordinal) &&
          string.Equals(dir.LinkTarget, "private/var", StringComparison.Ordinal)) ||
         (string.Equals(dir.FullName, "/tmp", StringComparison.Ordinal) &&
          string.Equals(dir.LinkTarget, "private/tmp", StringComparison.Ordinal)) ||
         (string.Equals(dir.FullName, "/etc", StringComparison.Ordinal) &&
          string.Equals(dir.LinkTarget, "private/etc", StringComparison.Ordinal)));

    private static string TryCanonicalizeMacOsSystemPrefix(string normalizedPath)
    {
        if (!OperatingSystem.IsMacOS())
            return normalizedPath;

        if (normalizedPath.StartsWith("/var/", StringComparison.Ordinal) &&
            IsMacOsSystemRootSymlink(new DirectoryInfo("/var")))
            return "/private" + normalizedPath;

        if (normalizedPath.StartsWith("/tmp/", StringComparison.Ordinal) &&
            IsMacOsSystemRootSymlink(new DirectoryInfo("/tmp")))
            return "/private" + normalizedPath;

        if (normalizedPath.StartsWith("/etc/", StringComparison.Ordinal) &&
            IsMacOsSystemRootSymlink(new DirectoryInfo("/etc")))
            return "/private" + normalizedPath;

        return normalizedPath;
    }

    private static bool TryVerifyDirectoryChainNoUserSymlinks(string normalizedDirectory, out string? errorMessage)
    {
        errorMessage = null;
        if (!CheckChain(normalizedDirectory, allowMacOsRootSymlinkAncestors: OperatingSystem.IsMacOS(), out errorMessage))
            return false;

        var canonical = TryCanonicalizeMacOsSystemPrefix(normalizedDirectory);
        if (!string.Equals(canonical, normalizedDirectory, StringComparison.Ordinal))
            return CheckChain(canonical, allowMacOsRootSymlinkAncestors: false, out errorMessage);

        return true;

        static bool CheckChain(string path, bool allowMacOsRootSymlinkAncestors, out string? error)
        {
            error = null;
            try
            {
                var current = new DirectoryInfo(path);
                var isTargetLeaf = true;
                while (current is not null)
                {
                    var allowRootSymlink = !isTargetLeaf && allowMacOsRootSymlinkAncestors && IsMacOsSystemRootSymlink(current);
                    if (!allowRootSymlink)
                    {
                        var fileView = new FileInfo(current.FullName);
                        if (current.LinkTarget is not null || fileView.LinkTarget is not null)
                        {
                            error = $"Directory path contains a symbolic link at '{current.FullName}'.";
                            return false;
                        }

                        var attrs = current.Attributes;
                        if (attrs != (FileAttributes)(-1))
                        {
                            if ((attrs & FileAttributes.ReparsePoint) != 0)
                            {
                                error = $"Directory path contains a reparse point at '{current.FullName}'.";
                                return false;
                            }

                            if ((attrs & FileAttributes.Directory) == 0)
                            {
                                error = $"Directory path entry '{current.FullName}' is not a directory.";
                                return false;
                            }
                        }
                    }

                    isTargetLeaf = false;
                    current = current.Parent;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    private static string ResolveRealPath(string rawPath)
    {
        var ptr = NativeLibC.realpath(rawPath, IntPtr.Zero);
        if (ptr == IntPtr.Zero)
            throw new IOException($"realpath failed for '{rawPath}' with errno={Marshal.GetLastWin32Error()}.");
        try
        {
            return Marshal.PtrToStringUTF8(ptr) ?? throw new IOException("realpath returned invalid UTF-8.");
        }
        finally
        {
            NativeLibC.free(ptr);
        }
    }

    private static class NativeLibC
    {
        [DllImport("/usr/lib/libSystem.B.dylib", SetLastError = true)]
        internal static extern IntPtr realpath([MarshalAs(UnmanagedType.LPUTF8Str)] string fileName, IntPtr resolvedName);

        [DllImport("/usr/lib/libSystem.B.dylib")]
        internal static extern void free(IntPtr ptr);
    }

    internal static void RetireFrameCleanly(
        DarwinProfileFrame frame,
        int segmentCount,
        bool ignoreStorageFailure = false,
        bool allowHeldRefusalCleanup = false)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(segmentCount);

        try { frame.CutOriginalUseAdmission(); }
        catch (Exception) when (allowHeldRefusalCleanup) { }

        for (var i = segmentCount - 1; i >= 0; i--)
        {
            DarwinRetainedEntry directory;
            try { directory = frame.Directory(i); }
            catch (Exception) when (allowHeldRefusalCleanup) { continue; }
            try { directory.EndOriginalInspectionBorrow(); }
            catch (Exception) when (allowHeldRefusalCleanup) { }
            try { directory.CloseOnce(); }
            catch (Exception) when (allowHeldRefusalCleanup) { }
        }

        try { frame.Anchor.EndOriginalInspectionBorrow(); }
        catch (Exception) when (allowHeldRefusalCleanup) { }
        try { frame.Anchor.CloseOnce(); }
        catch (Exception) when (allowHeldRefusalCleanup) { }

        try { frame.JoinOriginalUses(); }
        catch (Exception) when (allowHeldRefusalCleanup) { }

        try { frame.RetireOriginalStorageOnce(); }
        catch (Exception) when (ignoreStorageFailure) { }

        try
        {
            frame.RetireReceivedImageReferenceOnce();
        }
        catch (Exception) when (allowHeldRefusalCleanup) { }
    }

    internal enum DarwinDirectoryProvisioningStatus
    {
        Unspecified = 0,
        Existing = 1,
        Created = 2,
        Conflict = 3,
        AccessDenied = 4,
        UnknownOrFailed = 5
    }

    internal sealed record DarwinProvisionedDirectoryResult(
        string TargetPath,
        DarwinDirectoryProvisioningStatus Status,
        int FirstProvisionableRootSegment,
        IReadOnlyList<string> UserOwnedRootSuffixPaths,
        bool PriorDataPresencePossible,
        Exception? FirstFailure,
        string? ErrorMessage);

    internal sealed record DarwinFirstUseDirectoryProvisioningResult(
        bool Succeeded,
        LocalStorageIdentity Identity,
        DarwinProvisionedDirectoryResult AppDirectory,
        DarwinProvisionedDirectoryResult? ConnectedDraftsDirectory,
        bool PriorDataPresencePossible,
        Exception? FirstFailure,
        string? ErrorMessage);

    internal static bool TryProvisionFirstUseDirectories(
        string verifiedImagePath,
        LocalStorageIdentity identity,
        out DarwinFirstUseDirectoryProvisioningResult result,
        string? existingAncestorRoot = null)
    {
        result = TryProvisionFirstUseDirectoriesAsync(verifiedImagePath, identity, existingAncestorRoot)
            .GetAwaiter()
            .GetResult();
        return result.Succeeded;
    }

    internal static async Task<DarwinFirstUseDirectoryProvisioningResult> TryProvisionFirstUseDirectoriesAsync(
        string verifiedImagePath,
        LocalStorageIdentity identity,
        string? existingAncestorRoot = null)
    {
        ArgumentNullException.ThrowIfNull(identity);

        if (!IsSupportedDarwinArm64)
        {
            var failure = new PlatformNotSupportedException("Darwin native profile admission requires macOS arm64.");
            var appFail = new DarwinProvisionedDirectoryResult(
                identity.DataDirectory,
                DarwinDirectoryProvisioningStatus.UnknownOrFailed,
                -1,
                Array.Empty<string>(),
                PriorDataPresencePossible: true,
                failure,
                failure.Message);
            return new DarwinFirstUseDirectoryProvisioningResult(
                Succeeded: false,
                identity,
                appFail,
                ConnectedDraftsDirectory: null,
                PriorDataPresencePossible: true,
                failure,
                failure.Message);
        }

        if (string.IsNullOrWhiteSpace(verifiedImagePath) || !Path.IsPathFullyQualified(verifiedImagePath))
        {
            var failure = new ArgumentException("A fully qualified verified Darwin image path is required.", nameof(verifiedImagePath));
            var appFail = new DarwinProvisionedDirectoryResult(
                identity.DataDirectory,
                DarwinDirectoryProvisioningStatus.UnknownOrFailed,
                -1,
                Array.Empty<string>(),
                PriorDataPresencePossible: true,
                failure,
                failure.Message);
            return new DarwinFirstUseDirectoryProvisioningResult(
                Succeeded: false,
                identity,
                appFail,
                ConnectedDraftsDirectory: null,
                PriorDataPresencePossible: true,
                failure,
                failure.Message);
        }

        var normalizedDataDirectory = TryCanonicalizeMacOsSystemPrefix(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(identity.DataDirectory)));
        var normalizedDraftsDirectory = TryCanonicalizeMacOsSystemPrefix(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(identity.ConnectedDraftsDirectory)));
        var normalizedAncestorRoot = string.IsNullOrWhiteSpace(existingAncestorRoot)
            ? existingAncestorRoot
            : TryCanonicalizeMacOsSystemPrefix(Path.TrimEndingDirectorySeparator(Path.GetFullPath(existingAncestorRoot)));

        if (!TryComputeUserOwnedRootSuffix(
                normalizedDataDirectory,
                identity.Channel,
                normalizedAncestorRoot,
                out var firstProvisionableSegment,
                out var ancestorError))
        {
            var failure = new InvalidOperationException(ancestorError);
            var appFail = new DarwinProvisionedDirectoryResult(
                identity.DataDirectory,
                DarwinDirectoryProvisioningStatus.Conflict,
                -1,
                Array.Empty<string>(),
                PriorDataPresencePossible: true,
                failure,
                ancestorError);
            return new DarwinFirstUseDirectoryProvisioningResult(
                Succeeded: false,
                identity,
                appFail,
                ConnectedDraftsDirectory: null,
                PriorDataPresencePossible: true,
                failure,
                ancestorError);
        }

        var appResult = await ProvisionSingleDirectoryAsync(
            verifiedImagePath,
            identity,
            normalizedDataDirectory,
            firstProvisionableSegment,
            includeAppBaselineRules: true).ConfigureAwait(false);

        if (appResult.Status is not (DarwinDirectoryProvisioningStatus.Existing or DarwinDirectoryProvisioningStatus.Created))
        {
            return new DarwinFirstUseDirectoryProvisioningResult(
                Succeeded: false,
                identity,
                appResult,
                ConnectedDraftsDirectory: null,
                PriorDataPresencePossible: true,
                appResult.FirstFailure,
                appResult.ErrorMessage);
        }

        var draftsResult = await ProvisionSingleDirectoryAsync(
            verifiedImagePath,
            identity,
            normalizedDraftsDirectory,
            firstProvisionableSegment,
            includeAppBaselineRules: false).ConfigureAwait(false);

        var succeeded = draftsResult.Status is DarwinDirectoryProvisioningStatus.Existing or DarwinDirectoryProvisioningStatus.Created;
        var priorDataPossible = !succeeded ||
            appResult.PriorDataPresencePossible ||
            draftsResult.PriorDataPresencePossible;

        return new DarwinFirstUseDirectoryProvisioningResult(
            succeeded,
            identity,
            appResult,
            draftsResult,
            priorDataPossible,
            succeeded ? null : draftsResult.FirstFailure ?? appResult.FirstFailure,
            succeeded ? null : draftsResult.ErrorMessage ?? appResult.ErrorMessage);
    }

    internal static bool TryComputeUserOwnedRootSuffix(
        string dataDirectory,
        string channel,
        string? existingAncestorRoot,
        out int firstProvisionableSegment,
        [NotNullWhen(false)] out string? errorMessage)
    {
        firstProvisionableSegment = -1;
        errorMessage = null;

        var dataSegments = CreateRootWalkSegments(dataDirectory, DarwinOwnerSelection.EffectiveUserOnly);
        string resolvedAncestor;
        if (!string.IsNullOrWhiteSpace(existingAncestorRoot))
        {
            if (!Path.IsPathFullyQualified(existingAncestorRoot))
            {
                errorMessage = "The existing ancestor root path must be fully qualified.";
                return false;
            }

            resolvedAncestor = Path.GetFullPath(existingAncestorRoot).TrimEnd('/');
        }
        else
        {
            var rawUserProfile = Environment.GetFolderPath(
                Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolderOption.DoNotVerify);
            var normalizedUserProfile = string.IsNullOrWhiteSpace(rawUserProfile) || !Path.IsPathFullyQualified(rawUserProfile)
                ? string.Empty
                : TryCanonicalizeMacOsSystemPrefix(Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawUserProfile)));

            string initialCandidate;
            if (string.Equals(channel, "development", StringComparison.Ordinal))
            {
                var devParent = Path.GetDirectoryName(Path.GetFullPath(dataDirectory).TrimEnd('/'));
                var appParent = Path.GetDirectoryName(devParent ?? string.Empty)?.TrimEnd('/') ?? string.Empty;
                initialCandidate = !string.IsNullOrEmpty(appParent) && Directory.Exists(appParent)
                    ? appParent
                    : Path.GetDirectoryName(appParent)?.TrimEnd('/') ?? appParent;
            }
            else
            {
                initialCandidate = Path.GetDirectoryName(Path.GetFullPath(dataDirectory).TrimEnd('/'))?.TrimEnd('/') ?? string.Empty;
            }

            resolvedAncestor = WalkUpToExistingUserOwnedAncestor(initialCandidate, normalizedUserProfile);
        }

        if (string.IsNullOrEmpty(resolvedAncestor) || !resolvedAncestor.StartsWith('/'))
        {
            errorMessage = "Unable to resolve a rooted ancestor directory before the user-owned suffix.";
            return false;
        }

        var ancestorSegments = CreateRootWalkSegments(resolvedAncestor, DarwinOwnerSelection.RootOrEffectiveUser);
        if (ancestorSegments.Length >= dataSegments.Length)
        {
            errorMessage = "The target storage identity must include at least one user-owned suffix segment below the existing ancestor.";
            return false;
        }

        for (var i = 0; i < ancestorSegments.Length; i++)
        {
            if (!string.Equals(ancestorSegments[i].SingleLeaf, dataSegments[i].SingleLeaf, StringComparison.Ordinal))
            {
                errorMessage = "The target storage identity does not share the supplied ancestor directory prefix.";
                return false;
            }
        }

        firstProvisionableSegment = ancestorSegments.Length;
        return true;
    }

    private static string WalkUpToExistingUserOwnedAncestor(string candidate, string normalizedUserProfile)
    {
        if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(normalizedUserProfile))
            return candidate;

        var current = Path.GetFullPath(candidate).TrimEnd('/');
        while (!string.IsNullOrEmpty(current) &&
               !Directory.Exists(current) &&
               current.StartsWith(normalizedUserProfile + "/", StringComparison.Ordinal))
        {
            current = Path.GetDirectoryName(current)?.TrimEnd('/') ?? string.Empty;
        }

        return string.IsNullOrEmpty(current) ? candidate : current;
    }

    internal static string[] CollectProvisioningOtherLeaves(
        string targetDirectory,
        bool includeAppBaselineRules,
        params string[] excludedLeaves)
    {
        var excluded = new HashSet<string>(excludedLeaves ?? Array.Empty<string>(), StringComparer.Ordinal);
        var leaves = new HashSet<string>(StringComparer.Ordinal);

        if (includeAppBaselineRules)
        {
            leaves.Add("profile.lock");
            leaves.Add("cloud-credentials");
            leaves.Add("MediaPlayer");
            leaves.Add("development");
            leaves.Add("Tools");
            leaves.Add("session-workspace");
            leaves.Add("session-workspace-ava-state");
            leaves.Add(".instance.lock");
            leaves.Add("aquavelle.db");
            leaves.Add("aquavelle.db-wal");
            leaves.Add("aquavelle.db-shm");
            leaves.Add("aquavelle.db-journal");
            leaves.Add("language.json");
            leaves.Add("language.json.aqpack.json");
            leaves.Add("presentation.json");
            leaves.Add("gateway.json");
            leaves.Add("connected-drafts");
            leaves.Add("Logs");
            leaves.Add("Cache");
            leaves.Add("Backups");
            leaves.Add("synthetic");
            leaves.Add(".DS_Store");
        }
        else
        {
            leaves.Add(".DS_Store");
        }

        if (!string.IsNullOrWhiteSpace(targetDirectory) &&
            Directory.Exists(targetDirectory) &&
            !IsReparsePointPath(targetDirectory))
        {
            const int maxEnumeratedEntries = 4096;
            try
            {
                var enumerated = 0;
                foreach (var entry in Directory.EnumerateFileSystemEntries(targetDirectory))
                {
                    if (enumerated++ >= maxEnumeratedEntries)
                        break;

                    // Never whitelist symlinks or reparse points; native discovery must fail closed on them.
                    if (IsReparsePointPath(entry))
                        continue;

                    var leaf = Path.GetFileName(entry);
                    if (string.IsNullOrEmpty(leaf) ||
                        leaf is "." or ".." ||
                        leaf.Contains('/') ||
                        leaf.Contains('\0') ||
                        excluded.Contains(leaf))
                    {
                        continue;
                    }

                    try
                    {
                        if (StrictUtf8NoBom.GetByteCount(leaf) is < 1 or > 255)
                            continue;
                    }
                    catch (Exception ex) when (ex is EncoderFallbackException or ArgumentException)
                    {
                        continue;
                    }

                    leaves.Add(leaf);
                }
            }
            catch
            {
                // Directory read failures remain for the native root walk / provisioner to classify faithfully.
            }
        }

        foreach (var leaf in excluded)
            leaves.Remove(leaf);

        var result = leaves.ToArray();
        Array.Sort(result, StringComparer.Ordinal);
        return result;
    }

    private sealed class ProvisioningBaselineGraph : IDisposable
    {
        internal required DarwinDirectorySelection[] Roots { get; init; }
        internal required string[] SuffixPaths { get; init; }
        internal required bool AllSuffixDirsExistedBefore { get; init; }
        internal required string ScratchSentinelPath { get; init; }
        internal required string ScratchOutDirectoryPath { get; init; }
        internal required object ProviderOwner { get; init; }
        internal required SemaphoreSlim ProviderGate { get; init; }
        internal required DesktopSecureStorageService Provider { get; init; }
        internal required ProvisioningContinuationScope ContinuationScope { get; init; }
        internal required ProvisioningBinderAdapter BinderAdapter { get; init; }
        internal required ProvisioningBaselineInputs BaselineInputs { get; init; }
        internal required DarwinOriginalProfileBackend Backend { get; init; }
        internal required OriginalColdProfileBaseline Baseline { get; init; }

        public void Dispose()
        {
            ContinuationScope.Complete();
            try { Provider.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            catch { }
            ProviderGate.Dispose();
        }
    }

    private static ProvisioningBaselineGraph CreateProvisioningGraph(
        string verifiedImagePath,
        LocalStorageIdentity identity,
        string targetDirectory,
        int firstProvisionableSegment,
        bool includeAppBaselineRules)
    {
        var roots = CreateRootWalkSegments(targetDirectory, DarwinOwnerSelection.RootOrEffectiveUser);
        for (var i = firstProvisionableSegment; i < roots.Length; i++)
            roots[i] = new DarwinDirectorySelection(roots[i].SingleLeaf, DarwinOwnerSelection.EffectiveUserOnly);

        var suffixPaths = BuildUserOwnedSuffixPaths(roots, firstProvisionableSegment);
        var allSuffixDirsExistedBefore = AllSuffixDirectoriesExistWithoutReparsePoint(suffixPaths);

        var provisionToken = Guid.NewGuid().ToString("N")[..12];
        var scratchSentinelLeaf = $".aquavelle-provision-{provisionToken}.lock";
        var scratchConfidentialOutLeaf = $".aquavelle-provision-out-{provisionToken}";
        var tempOutputLeaf = $".aquavelle-prov-{provisionToken}-0.tmp";
        var publishedOutputLeaf = $".aquavelle-prov-{provisionToken}-0.bin";
        var provisioningCredentialService = $"com.innvt.aquavelle.provision.{provisionToken}";
        var scratchSentinelPath = "/" + string.Join('/', roots.Select(r => r.SingleLeaf)) + "/" + scratchSentinelLeaf;
        var scratchOutDirectoryPath = "/" + string.Join('/', roots.Select(r => r.SingleLeaf)) + "/" + scratchConfidentialOutLeaf;

        var providerOwner = new object();
        var prepOwner = new object();
        var prepResource = new object();
        var nsResource = new object();
        var writerResource = new object();
        var instance = new object();

        var providerGate = new SemaphoreSlim(1, 1);
        var provider = new DesktopSecureStorageService(identity);
        var continuationScope = new ProvisioningContinuationScope();
        var providerScope = new ProvisioningProviderScope();
        var consistencyScope = new ProvisioningConsistencyScope();
        var binderAdapter = new ProvisioningBinderAdapter();
        try
        {
            var returnPort = new ProvisioningWriterCutReturnPort(prepOwner);
            var cutResult = new DarwinProfileBackendInputs.OriginalCutResult(
                prepOwner,
                nsResource,
                writerResource,
                Array.Empty<object>(),
                static () => { },
                prepResource);
            var writerCut = new DarwinProfileBackendInputs.OriginalWriterCut(
                prepOwner,
                static () => { },
                () => Task.FromResult(cutResult),
                static () => { },
                returnPort);

            var provisioningSelection = new DarwinDirectoryProvisioningSelection(
                firstProvisionableSegment,
                DarwinDirectoryProvisioningSelection.OutputDirectoryPolicy.ExplicitAbsentPrivateDirectory,
                prepOwner,
                prepResource);

            var fixedMembers = Array.Empty<OriginalBaselineStorageMember>();
            var rules = Array.Empty<OriginalBaselineDiscoveryRule>();
            var outputs = new[]
            {
                new OriginalBaselineOutputSelection(tempOutputLeaf, publishedOutputLeaf, 4096UL, 1, 1, 2)
            };
            var destination = new OriginalBaselineDestinationSelection(
                scratchConfidentialOutLeaf,
                OriginalBaselineDestinationOwner.EffectiveUserOnly,
                outputs);
            var roster = LocalOriginalProfileDiscoveryInputs.CreateRosterEntries(
                scratchSentinelLeaf,
                fixedMembers,
                DarwinEntryIntent.ExplicitExclusiveCreate);

            var otherLeaves = CollectProvisioningOtherLeaves(
                targetDirectory,
                includeAppBaselineRules,
                scratchSentinelLeaf,
                scratchConfidentialOutLeaf,
                tempOutputLeaf,
                publishedOutputLeaf);
            var rowBudget = Math.Max(64, checked(otherLeaves.Length + 16));

            var providerSelection = DarwinProtectedProviderSelection.CreateContinuingExactAccountsOnly(
                providerOwner,
                new object(),
                new object(),
                providerGate,
                providerScope,
                provisioningCredentialService,
                ["acct-a"],
                [0],
                maximumRows: 1,
                maximumWorks: 1,
                maximumReaders: 1,
                maximumSearchListEntries: 16,
                maximumValueBytes: 1024,
                maximumStorageMembers: 0,
                maximumAttributeKeys: 4,
                attributeMask: 14u,
                new DarwinProtectedProviderContinuingSelection(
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
                    enableOriginalMigrationHandoff: false));

            var baselineLimits = new OriginalBaselineLimits(
                maximumDirectoryRows: rowBudget,
                maximumContributions: 1,
                maximumOriginalTasks: 4,
                maximumResultReaders: 2,
                maximumErrorPairs: 16,
                chunkBytes: 4096);
            var discoveryLimits = new OriginalBaselineDiscoveryLimits(
                directories: 0,
                files: 0,
                depth: 1,
                rowsPerDirectory: rowBudget,
                totalRowsPerPass: checked(rowBudget * 2),
                pathBytes: 256,
                references: 1,
                contributions: 1,
                outputs: 1,
                rules: 0,
                patternBytes: 1,
                capturedTokensPerRule: 0,
                binderRosterReadCalls: 4);

            var baselineInputs = new ProvisioningBaselineInputs(
                prepOwner,
                instance,
                providerOwner,
                1UL,
                baselineLimits,
                discoveryLimits,
                new OriginalBaselineDiscoverySelection(fixedMembers, rules, binderAdapter),
                destination,
                otherLeaves,
                consistencyScope,
                continuationScope);

            var baseInputs = new DarwinProfileBackendInputs(
                prepOwner,
                new object(),
                new object(),
                new object(),
                new object(),
                new object(),
                verifiedImagePath,
                scratchSentinelPath,
                DarwinOwnerSelection.RootOnly,
                DarwinProfileBackendInputs.NativeLockPolicy.ExplicitAbsentSentinelCreation,
                roots,
                roster,
                [writerCut],
                static () => { },
                static () => { },
                maximumDataLeaves: 0,
                maximumResourcesPerWriterCut: 0,
                externalUseCapacity: 4,
                directoryProvisioning: provisioningSelection);

            var composedInputs = new DarwinProfileBackendInputs(baseInputs, baselineInputs, providerSelection);
            var backend = new DarwinOriginalProfileBackend(composedInputs, baselineInputs);
            var baseline = new OriginalColdProfileBaseline(baselineInputs, backend.OriginalBaselineSource);

            return new ProvisioningBaselineGraph
            {
                Roots = roots,
                SuffixPaths = suffixPaths,
                AllSuffixDirsExistedBefore = allSuffixDirsExistedBefore,
                ScratchSentinelPath = scratchSentinelPath,
                ScratchOutDirectoryPath = scratchOutDirectoryPath,
                ProviderOwner = providerOwner,
                ProviderGate = providerGate,
                Provider = provider,
                ContinuationScope = continuationScope,
                BinderAdapter = binderAdapter,
                BaselineInputs = baselineInputs,
                Backend = backend,
                Baseline = baseline
            };
        }
        catch
        {
            continuationScope.Complete();
            try { provider.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            catch { }
            providerGate.Dispose();
            throw;
        }
    }

    internal static void ValidateProvisioningGraphConstruction(
        string verifiedImagePath,
        LocalStorageIdentity identity,
        string targetDirectory,
        int firstProvisionableSegment,
        bool includeAppBaselineRules)
    {
        ArgumentNullException.ThrowIfNull(identity);
        using var graph = CreateProvisioningGraph(
            verifiedImagePath,
            identity,
            targetDirectory,
            firstProvisionableSegment,
            includeAppBaselineRules);
        try
        {
            var abortTask = graph.Baseline.AbortUnenteredOrJoinCaptureOnce(
                new OperationCanceledException("Graph construction validation complete."),
                out _);
            abortTask.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task<DarwinProvisionedDirectoryResult> ProvisionSingleDirectoryAsync(
        string verifiedImagePath,
        LocalStorageIdentity identity,
        string targetDirectory,
        int firstProvisionableSegment,
        bool includeAppBaselineRules)
    {
        using var graph = CreateProvisioningGraph(
            verifiedImagePath,
            identity,
            targetDirectory,
            firstProvisionableSegment,
            includeAppBaselineRules);

        DarwinProfileFrame? frame = null;
        IProcessProfileLease? lease = null;
        var intervalAcquired = false;

        try
        {
            await graph.Backend.AcquireOriginalIntervalAsync().ConfigureAwait(false);
            intervalAcquired = true;

            _ = graph.Backend.CaptureOriginalProviderOnce(graph.ProviderOwner, () => graph.Provider);
            graph.BaselineInputs.BindCapturedProvider(graph.Provider);

            var providerInterval = (IOriginalProtectedProviderInterval)graph.Backend.OriginalProtectedProviderBinding;
            graph.BinderAdapter.BindProvider(providerInterval);
            graph.BaselineInputs.BindProviderInterval(providerInterval);
            providerInterval.AcquireOriginalMaintenanceGateOnce();

            _ = await graph.Backend.CaptureColdExistingBaselineAsync().ConfigureAwait(false);
            _ = graph.Baseline.ObserveStartupDisposition();

            frame = graph.Backend.AdoptOriginalProfileFrameOnce();
            var leaseProvider = new ProcessProfileLeaseProvider(frame.SentinelBinding);
            lease = leaseProvider.Acquire(graph.ScratchSentinelPath);

            var continuingBinding = frame.OriginalContinuingCompoundProviderBinding;
            continuingBinding.CompleteOriginalBootstrapReturnOnce();

            graph.ContinuationScope.Complete();
            await providerInterval.DrainOriginalProviderUsesOnce().ConfigureAwait(false);
            continuingBinding.CompleteOriginalMutableReturnOnce(lease);

            frame.CutOriginalUseAdmission();
            for (var i = graph.Roots.Length - 1; i >= 0; i--)
            {
                var dir = frame.Directory(i);
                dir.EndOriginalInspectionBorrow();
                dir.CloseOnce();
            }

            frame.Anchor.EndOriginalInspectionBorrow();
            frame.Anchor.CloseOnce();
            graph.Backend.ReturnOriginalWriterCutLoanOnce(0);
            frame.JoinOriginalUses();
            frame.RetireOriginalStorageOnce();
            frame.RetireReceivedImageReferenceOnce();
            lease.Dispose();
            lease = null;

            var status = graph.AllSuffixDirsExistedBefore
                ? DarwinDirectoryProvisioningStatus.Existing
                : DarwinDirectoryProvisioningStatus.Created;
            var priorDataPossible = status == DarwinDirectoryProvisioningStatus.Existing;
            return new DarwinProvisionedDirectoryResult(
                targetDirectory,
                status,
                firstProvisionableSegment,
                graph.SuffixPaths,
                priorDataPossible,
                FirstFailure: null,
                ErrorMessage: null);
        }
        catch (Exception ex)
        {
            var firstFailure = intervalAcquired ? ex : graph.Backend.FirstFailure ?? graph.Backend.ProjectionFailure ?? ex;
            try
            {
                var abortTask = graph.Baseline.AbortUnenteredOrJoinCaptureOnce(firstFailure, out _);
                await abortTask.ConfigureAwait(false);
            }
            catch { }

            if (lease is not null)
            {
                try { lease.Dispose(); }
                catch { }
            }

            if (frame is not null)
                RetireFrameCleanly(frame, graph.Roots.Length, ignoreStorageFailure: true, allowHeldRefusalCleanup: true);

            graph.ContinuationScope.Complete();

            var classified = ClassifyProvisioningFailure(graph.Roots, firstProvisionableSegment, graph.SuffixPaths, firstFailure);
            return new DarwinProvisionedDirectoryResult(
                targetDirectory,
                classified,
                firstProvisionableSegment,
                graph.SuffixPaths,
                PriorDataPresencePossible: true,
                firstFailure,
                firstFailure.Message);
        }
        finally
        {
            graph.ContinuationScope.Complete();
            TryCleanupScratchProvisioningArtifacts(graph.ScratchSentinelPath, graph.ScratchOutDirectoryPath);
        }
    }

    private static string[] BuildUserOwnedSuffixPaths(
        DarwinDirectorySelection[] roots,
        int firstProvisionableSegment)
    {
        var count = checked(roots.Length - firstProvisionableSegment);
        var paths = new string[count];
        var prefix = "/" + string.Join('/', roots.Take(firstProvisionableSegment).Select(r => r.SingleLeaf));
        var current = prefix == "/" ? string.Empty : prefix;
        for (var i = 0; i < count; i++)
        {
            current = current + "/" + roots[firstProvisionableSegment + i].SingleLeaf;
            paths[i] = current;
        }

        return paths;
    }

    private static bool AllSuffixDirectoriesExistWithoutReparsePoint(IReadOnlyList<string> suffixPaths)
    {
        for (var i = 0; i < suffixPaths.Count; i++)
        {
            var path = suffixPaths[i];
            if (!Directory.Exists(path))
                return false;
            try
            {
                var info = new DirectoryInfo(path);
                if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return false;
            }
            catch
            {
                return false;
            }
        }

        return true;
    }

    private static DarwinDirectoryProvisioningStatus ClassifyProvisioningFailure(
        DarwinDirectorySelection[] roots,
        int firstProvisionableSegment,
        IReadOnlyList<string> suffixPaths,
        Exception failure)
    {
        if (failure is UnauthorizedAccessException)
            return DarwinDirectoryProvisioningStatus.AccessDenied;

        for (var i = 0; i < suffixPaths.Count; i++)
        {
            var path = suffixPaths[i];
            try
            {
                if (File.Exists(path))
                    return DarwinDirectoryProvisioningStatus.Conflict;

                var info = new FileInfo(path);
                if (info.LinkTarget is not null ||
                    (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                {
                    return DarwinDirectoryProvisioningStatus.Conflict;
                }

                if (Directory.Exists(path))
                {
                    var dirInfo = new DirectoryInfo(path);
                    if (dirInfo.LinkTarget is not null || dirInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        return DarwinDirectoryProvisioningStatus.Conflict;
                }
            }
            catch (UnauthorizedAccessException)
            {
                return DarwinDirectoryProvisioningStatus.AccessDenied;
            }
            catch { }
        }

        // Reject user symlinks anywhere along the existing ancestor chain as Conflict.
        var ancestorCheck = firstProvisionableSegment == 0
            ? "/"
            : "/" + string.Join('/', roots.Take(firstProvisionableSegment).Select(r => r.SingleLeaf));
        if (!string.Equals(ancestorCheck, "/", StringComparison.Ordinal) &&
            !TryVerifyDirectoryChainNoUserSymlinks(ancestorCheck, out _))
        {
            return DarwinDirectoryProvisioningStatus.Conflict;
        }

        // Inspect existing ancestor/suffix directory permissions to preserve native EACCES/EPERM faithfully.
        var ancestor = firstProvisionableSegment == 0
            ? "/"
            : "/" + string.Join('/', roots.Take(firstProvisionableSegment).Select(r => r.SingleLeaf));
        var candidates = new List<string>(suffixPaths.Count + 1) { ancestor };
        candidates.AddRange(suffixPaths);

        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            try
            {
                if (!Directory.Exists(candidate) || !OperatingSystem.IsMacOS())
                    continue;
                var mode = File.GetUnixFileMode(candidate);
                if (!mode.HasFlag(UnixFileMode.UserWrite) || !mode.HasFlag(UnixFileMode.UserExecute))
                    return DarwinDirectoryProvisioningStatus.AccessDenied;
            }
            catch (UnauthorizedAccessException)
            {
                return DarwinDirectoryProvisioningStatus.AccessDenied;
            }
            catch { }
        }

        if (failure is IOException ioEx && (ioEx.HResult == 13 || ioEx.HResult == 1))
            return DarwinDirectoryProvisioningStatus.AccessDenied;

        if (failure.Message.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) ||
            failure.Message.Contains("Operation not permitted", StringComparison.OrdinalIgnoreCase) ||
            failure.Message.Contains("Access", StringComparison.OrdinalIgnoreCase))
        {
            return DarwinDirectoryProvisioningStatus.AccessDenied;
        }

        return DarwinDirectoryProvisioningStatus.UnknownOrFailed;
    }

    private static void TryCleanupScratchProvisioningArtifacts(string sentinelPath, string outDirPath)
    {
        try
        {
            if (File.Exists(sentinelPath))
                File.Delete(sentinelPath);
        }
        catch { }

        try
        {
            if (Directory.Exists(outDirPath))
                Directory.Delete(outDirPath, recursive: true);
        }
        catch { }
    }

    private sealed class ProvisioningWriterCutReturnPort(object originalOwnerFrame) : DarwinProfileBackendInputs.IOriginalWriterCutLoanReturn
    {
        public object OriginalOwnerFrame { get; } = originalOwnerFrame ?? throw new ArgumentNullException(nameof(originalOwnerFrame));
        public object OriginalReturnOperation { get; } = new();

        public void CheckOriginalReturnContext(
            object sameOriginalBackendFrame,
            int originalCutIndex,
            DarwinProfileBackendInputs.OriginalCutResult sameOriginalResult)
        {
            ArgumentNullException.ThrowIfNull(sameOriginalBackendFrame);
            ArgumentNullException.ThrowIfNull(sameOriginalResult);
        }

        public void ReturnOriginalLoanOnCallingThread(
            object sameOriginalBackendFrame,
            int originalCutIndex,
            DarwinProfileBackendInputs.OriginalCutResult sameOriginalResult)
        {
            ArgumentNullException.ThrowIfNull(sameOriginalBackendFrame);
            ArgumentNullException.ThrowIfNull(sameOriginalResult);
        }
    }

    private sealed class ProvisioningBinderAdapter : IOriginalBaselineProviderPlanBinder
    {
        private IOriginalBaselineProviderPlanBinder? _inner;

        internal void BindProvider(IOriginalBaselineProviderPlanBinder inner) =>
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));

        public void BindOriginalExistingContributions(
            IOriginalBaselineReferenceCensus sameCensus,
            IOriginalBaselineDiscoveredStorageRoster sameRoster,
            IOriginalBaselineContributionPlanSink fixedSink)
        {
            (_inner ?? throw new InvalidOperationException("No provider binder bound for provisioning."))
                .BindOriginalExistingContributions(sameCensus, sameRoster, fixedSink);
        }
    }

    private sealed class ProvisioningConsistencyScope : IOriginalBaselineDiscoveryConsistencyScope
    {
        public object OriginalOwnerFrame { get; } = new();

        public void InvokeOriginalConsistentDiscovery(Action sameSynchronousDiscovery)
        {
            ArgumentNullException.ThrowIfNull(sameSynchronousDiscovery);
            sameSynchronousDiscovery();
        }

        public void InvokeOriginalConsistentCapture(Action sameSynchronousCapture)
        {
            ArgumentNullException.ThrowIfNull(sameSynchronousCapture);
            sameSynchronousCapture();
        }

        public void InvokeOriginalBeforeMigrationCheck(Action sameSynchronousVerification)
        {
            ArgumentNullException.ThrowIfNull(sameSynchronousVerification);
            sameSynchronousVerification();
        }

        public void CheckOriginalContinuingScope() { }
        public void ReturnOriginalBaselineReadUseOnce() { }
    }

    private sealed class ProvisioningProviderScope : IOriginalContinuingProtectedProviderMutationScope
    {
        public void CheckOriginalMaintenanceCallingContext(object actualOwner, object actualProvider) { }
        public void CheckOriginalContinuingResources(object actualOwner, object actualProvider) { }
        public void RequireOriginalExistingReadAccess(object actualOwner, object actualProvider) { }
        public void CheckOriginalSensitiveReader(object actualOwner, object actualProvider) { }

        public string ReceiveOriginalExistingAccount(IOriginalHttpRequestBinding sameOriginalRequest)
        {
            ArgumentNullException.ThrowIfNull(sameOriginalRequest);
            return "acct-a";
        }

        public ExistingProviderObservation ProjectOriginalReceivedValue(
            object actualOwner,
            object actualProvider,
            IOriginalHttpRequestBinding sameOriginalRequest,
            ReadOnlySpan<byte> exactReceivedValue) =>
            new(ExistingProviderObservationKind.NotFound);

        public void CheckOriginalProviderMutation(
            object actualProviderOwner,
            object actualProvider,
            object originalOperation,
            int providerLegIndex,
            OriginalProviderEpochRequest exactRequest) { }

        public void CheckOriginalContinuingProviderMutation(
            object actualProviderOwner,
            object actualProvider,
            object originalOperation,
            int providerLegIndex,
            OriginalContinuingProviderEpochRequest exactRequest) { }
    }

    private sealed class ProvisioningContinuationScope : IOriginalContinuingProfileChildInputs
    {
        private readonly TaskCompletionSource<bool> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public object OriginalContinuationOperation { get; } = new();
        public Task OriginalContinuationFullTask => _tcs.Task;
        public object OriginalContinuingRecoveryOwner { get; } = new();

        internal void Complete() => _tcs.TrySetResult(true);

        public void CheckOriginalMutableUse(object sameOriginalOwnerFrame, object sameOriginalInstance, ulong sameOriginalBindingVersion) { }
        public void CheckOriginalMutableDrain(object sameOriginalOwnerFrame, object sameOriginalInstance, ulong sameOriginalBindingVersion) { }
        public void CheckOriginalMutableReturn(object sameOriginalOwnerFrame, object sameOriginalInstance, ulong sameOriginalBindingVersion) { }
        public void CheckOriginalNonReenteringContinuation(object sameOwner, object sameInstance, ulong sameVersion, object sameOperation, Task sameFullTask) { }
        public void CheckOriginalIndependentContinuationJoin(object sameOwner, object sameInstance, ulong sameVersion, object sameOperation, Task sameFullTask) { }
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

    private sealed class ProvisioningBaselineInputs :
        IOriginalProfileBaselineInputs,
        IOriginalProfileBaselineDiscoveryInputs,
        IOriginalContinuingProfileChildInputs,
        IOriginalBaselineCopiedMemberFactsInputs
    {
        private readonly IReadOnlyList<string> _otherLeaves;
        private readonly IOriginalBaselineDiscoveryConsistencyScope _scope;
        private readonly IOriginalContinuingProfileChildInputs _continuation;
        private object? _provider;
        private IOriginalProtectedProviderInterval? _providerInterval;

        internal ProvisioningBaselineInputs(
            object originalOwnerFrame,
            object originalInstance,
            object originalProviderOwnerFrame,
            ulong originalBindingVersion,
            OriginalBaselineLimits limits,
            OriginalBaselineDiscoveryLimits discoveryLimits,
            OriginalBaselineDiscoverySelection discoverySelection,
            OriginalBaselineDestinationSelection originalDestination,
            IReadOnlyList<string> explicitOtherProfileLeaves,
            IOriginalBaselineDiscoveryConsistencyScope scope,
            IOriginalContinuingProfileChildInputs continuation)
        {
            OriginalOwnerFrame = originalOwnerFrame;
            OriginalInstance = originalInstance;
            OriginalProviderOwnerFrame = originalProviderOwnerFrame;
            OriginalBindingVersion = originalBindingVersion;
            Limits = limits;
            DiscoveryLimits = discoveryLimits;
            DiscoverySelection = discoverySelection;
            OriginalDestination = originalDestination;
            _otherLeaves = explicitOtherProfileLeaves;
            _scope = scope;
            _continuation = continuation;
        }

        internal void BindCapturedProvider(object provider) => _provider = provider;
        internal void BindProviderInterval(IOriginalProtectedProviderInterval providerInterval) => _providerInterval = providerInterval;

        public object OriginalOwnerFrame { get; }
        public object OriginalInstance { get; }
        public object OriginalProviderOwnerFrame { get; }
        public object? OriginalProvider => _provider;
        public ulong OriginalBindingVersion { get; }
        public OriginalBaselineLimits Limits { get; }
        public OriginalBaselineDestinationSelection OriginalDestination { get; }
        public IReadOnlyList<OriginalBaselineStorageMember> OriginalStorageMembers => DiscoverySelection.FixedStorageMembers;
        public IReadOnlyList<string> ExplicitOtherProfileLeaves => _otherLeaves;
        public IReadOnlyList<IOriginalBaselineContribution> OriginalContributions => Array.Empty<IOriginalBaselineContribution>();
        public IOriginalBaselineConsistencyScope OriginalConsistencyScope => _scope;
        public IOriginalBaselineDiscoveryConsistencyScope OriginalDiscoveryConsistencyScope => _scope;
        public OriginalBaselineDiscoveryLimits DiscoveryLimits { get; }
        public OriginalBaselineDiscoverySelection DiscoverySelection { get; }
        public OriginalBaselineCopiedMemberFactsLimits OriginalCopiedMemberFactsLimits => new(0, 0);

        public object OriginalContinuingRecoveryOwner => _continuation.OriginalContinuingRecoveryOwner;
        public object OriginalContinuationOperation => _continuation.OriginalContinuationOperation;
        public Task OriginalContinuationFullTask => _continuation.OriginalContinuationFullTask;

        public Task<IOriginalBaselineReferenceCensus> StartOriginalExistingReferenceCensus(IOriginalBaselineFailureReceiver actualErrors) =>
            (_providerInterval ?? throw new InvalidOperationException("No provider interval bound for provisioning."))
            .StartOriginalExistingReferenceCensus(actualErrors);

        public void CheckOriginalInputsCurrent() { }
        public void CheckOriginalPrivateOutputPolicy() { }
        public StartupDisposition ObserveOriginalNonMigratingSchema() => StartupDisposition.CurrentSchemaNoMigration;
        public void CheckOriginalExistingKeyUsabilityAndRecovery(IOriginalBaselineReferenceCensus sameCensus) { }

        public void CheckOriginalMutableUse(object sameOriginalOwnerFrame, object sameOriginalInstance, ulong sameOriginalBindingVersion) =>
            _continuation.CheckOriginalMutableUse(sameOriginalOwnerFrame, sameOriginalInstance, sameOriginalBindingVersion);

        public void CheckOriginalMutableDrain(object sameOriginalOwnerFrame, object sameOriginalInstance, ulong sameOriginalBindingVersion) =>
            _continuation.CheckOriginalMutableDrain(sameOriginalOwnerFrame, sameOriginalInstance, sameOriginalBindingVersion);

        public void CheckOriginalMutableReturn(object sameOriginalOwnerFrame, object sameOriginalInstance, ulong sameOriginalBindingVersion) =>
            _continuation.CheckOriginalMutableReturn(sameOriginalOwnerFrame, sameOriginalInstance, sameOriginalBindingVersion);

        public void CheckOriginalNonReenteringContinuation(object sameOwner, object sameInstance, ulong sameVersion, object sameOperation, Task sameFullTask) =>
            _continuation.CheckOriginalNonReenteringContinuation(sameOwner, sameInstance, sameVersion, sameOperation, sameFullTask);

        public void CheckOriginalIndependentContinuationJoin(object sameOwner, object sameInstance, ulong sameVersion, object sameOperation, Task sameFullTask) =>
            _continuation.CheckOriginalIndependentContinuationJoin(sameOwner, sameInstance, sameVersion, sameOperation, sameFullTask);

        public void CheckOriginalChildPreparationEntry(object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation, Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId) =>
            _continuation.CheckOriginalChildPreparationEntry(sameOwner, sameInstance, sameVersion, sameGlobalOperation, sameGlobalFullTask, sameRequest, issuedChildId);

        public void CheckOriginalIndependentPreparationJoin(object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation, Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId, Task samePreparationFullTask) =>
            _continuation.CheckOriginalIndependentPreparationJoin(sameOwner, sameInstance, sameVersion, sameGlobalOperation, sameGlobalFullTask, sameRequest, issuedChildId, samePreparationFullTask);

        public void CheckOriginalChildAttachment(object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation, Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId, object sameChildOperation, Task actualChildFullTask) =>
            _continuation.CheckOriginalChildAttachment(sameOwner, sameInstance, sameVersion, sameGlobalOperation, sameGlobalFullTask, sameRequest, issuedChildId, sameChildOperation, actualChildFullTask);

        public void CheckOriginalChildUse(object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation, Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId, object sameChildOperation, Task actualChildFullTask, OriginalContinuingChildUsePhase phase) =>
            _continuation.CheckOriginalChildUse(sameOwner, sameInstance, sameVersion, sameGlobalOperation, sameGlobalFullTask, sameRequest, issuedChildId, sameChildOperation, actualChildFullTask, phase);

        public void CheckOriginalIndependentChildEnd(object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation, Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId, object sameChildOperation, Task actualChildFullTask) =>
            _continuation.CheckOriginalIndependentChildEnd(sameOwner, sameInstance, sameVersion, sameGlobalOperation, sameGlobalFullTask, sameRequest, issuedChildId, sameChildOperation, actualChildFullTask);

        public void CheckOriginalIndependentConsumerEnd(object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation, Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong issuedChildId, object actualConsumerOperation, Task actualConsumerFullTask) =>
            _continuation.CheckOriginalIndependentConsumerEnd(sameOwner, sameInstance, sameVersion, sameGlobalOperation, sameGlobalFullTask, sameRequest, issuedChildId, actualConsumerOperation, actualConsumerFullTask);

        public void CheckOriginalFinalChildReceptionBarrier(object sameOwner, object sameInstance, ulong sameVersion, object sameGlobalOperation, Task sameGlobalFullTask, ulong closingIssuedThrough) =>
            _continuation.CheckOriginalFinalChildReceptionBarrier(sameOwner, sameInstance, sameVersion, sameGlobalOperation, sameGlobalFullTask, closingIssuedThrough);

        public void CheckOriginalContinuingRecoveryUse(object sameRecoveryOwner, object sameOwner, object sameInstance, ulong sameBindingVersion, object sameGlobalOperation, Task sameGlobalFullTask, OriginalContinuingChildRequest sameRequest, ulong sameChildId, int actualLegOrdinal, OriginalCompoundLegKind actualLegKind, OriginalCompoundIntentKind actualIntent, OriginalContinuingTargetToken sameTarget, OriginalContinuingRecoveryPhase phase) =>
            _continuation.CheckOriginalContinuingRecoveryUse(sameRecoveryOwner, sameOwner, sameInstance, sameBindingVersion, sameGlobalOperation, sameGlobalFullTask, sameRequest, sameChildId, actualLegOrdinal, actualLegKind, actualIntent, sameTarget, phase);

        public void CheckOriginalIndependentCurrentRecoveryReturn(object sameRecoveryOwner, object sameOwner, object sameInstance, ulong sameBindingVersion, object sameGlobalOperation, Task sameGlobalFullTask, ulong closingTargetIssuedThrough, ulong closingStateRevision) =>
            _continuation.CheckOriginalIndependentCurrentRecoveryReturn(sameRecoveryOwner, sameOwner, sameInstance, sameBindingVersion, sameGlobalOperation, sameGlobalFullTask, closingTargetIssuedThrough, closingStateRevision);
    }

    internal sealed class SupplierProfileInterval : IDarwinOriginalProfileInterval
    {
        private DarwinProfileFrame? _frame;

        public object OriginalOwnerFrame { get; } = new();
        public Exception? FirstFailure { get; private set; }
        public Exception? ProjectionFailure { get; private set; }

        internal void BindFrame(DarwinProfileFrame frame)
        {
            ArgumentNullException.ThrowIfNull(frame);
            if (_frame is not null)
                throw new InvalidOperationException("This Darwin profile interval is already bound to a frame.");
            _frame = frame;
        }

        public void CheckBeforeNativeUse(DarwinProfileFrame originalFrame, int selectedSegment)
        {
            if (_frame is null || !ReferenceEquals(_frame, originalFrame))
            {
                var mismatch = new InvalidOperationException(
                    "Native use attempted against an unbound or foreign Darwin profile frame.");
                FirstFailure ??= mismatch;
                throw mismatch;
            }
        }

        public void CheckBeforeResultUse(DarwinProfileFrame originalFrame)
        {
            if (_frame is null || !ReferenceEquals(_frame, originalFrame))
            {
                var mismatch = new InvalidOperationException(
                    "Result inspection attempted against an unbound or foreign Darwin profile frame.");
                FirstFailure ??= mismatch;
                throw mismatch;
            }
        }
    }

    internal sealed class DarwinProtectedDesktopSession : IDisposable
    {
        private static long _nextBindingVersion;
        private readonly SemaphoreSlim _mutationGate = new(1, 1);
        private int _currentSchemaVersion;
        private int _disposed;

        internal DarwinProtectedDesktopSession(
            ProtectedProfileAdmission<DesktopSecureStorageService> admission,
            IProcessProfileLease profileLease,
            IOriginalLocalInstanceCapture selectedInstance,
            IOriginalColdStartupCapture coldStartup,
            IOriginalBaselineCapture baseline,
            StartupDisposition observedStartupDisposition,
            DesktopSecureStorageService protectedProvider,
            string? credentialService = null)
        {
            Admission = admission ?? throw new ArgumentNullException(nameof(admission));
            ProfileLease = profileLease ?? throw new ArgumentNullException(nameof(profileLease));
            SelectedInstance = selectedInstance ?? throw new ArgumentNullException(nameof(selectedInstance));
            ColdStartup = coldStartup ?? throw new ArgumentNullException(nameof(coldStartup));
            Baseline = baseline ?? throw new ArgumentNullException(nameof(baseline));
            ObservedStartupDisposition = observedStartupDisposition;
            ProtectedProvider = protectedProvider ?? throw new ArgumentNullException(nameof(protectedProvider));
            BindingVersion = checked((ulong)Interlocked.Increment(ref _nextBindingVersion));
            WriterRegistry = new CooperatingProfileWriterRegistry(_mutationGate, maximumLifetimeWriters: 64, maximumErrors: 16);
            _currentSchemaVersion = observedStartupDisposition switch
            {
                StartupDisposition.CurrentSchemaNoMigration => 3,
                StartupDisposition.UpgradeRequiresVerifiedBaseline => 1,
                _ => 0,
            };
            RecoveryFence = new ProfileRecoveryMetadataFence(
                BindingVersion,
                string.IsNullOrWhiteSpace(credentialService) ? "com.innvt.aquavelle.cloud-session" : credentialService,
                _currentSchemaVersion);
        }

        internal ProtectedProfileAdmission<DesktopSecureStorageService> Admission { get; }
        internal IProcessProfileLease ProfileLease { get; }
        internal IOriginalLocalInstanceCapture SelectedInstance { get; }
        internal IOriginalColdStartupCapture ColdStartup { get; }
        internal IOriginalBaselineCapture Baseline { get; }
        internal StartupDisposition ObservedStartupDisposition { get; }
        internal DesktopSecureStorageService ProtectedProvider { get; }
        internal ulong BindingVersion { get; }
        internal CooperatingProfileWriterRegistry WriterRegistry { get; }
        internal ProfileRecoveryMetadataFence RecoveryFence { get; }
        internal CanonicalLocalInstanceRoleBinding RoleBinding => Admission.RoleBinding;
        internal bool IsMutableLifecycleActive { get; private set; }
        internal int CurrentSchemaVersion => _currentSchemaVersion;

        internal async Task<int> TransitionToMutableLifecycleAsync(LocalStorageIdentity identity, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(identity);
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            Admission.VerifyCurrentProfileAccess(SelectedInstance);

            await _mutationGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                Admission.VerifyCurrentProfileAccess(SelectedInstance);

                if (ObservedStartupDisposition == StartupDisposition.RefusedOrUnknown)
                    throw new LocalStorageException("The profile database is corrupted or has an unsupported layout.");

                if (IsMutableLifecycleActive)
                    return _currentSchemaVersion;

                if (ObservedStartupDisposition == StartupDisposition.UpgradeRequiresVerifiedBaseline)
                {
                    Baseline.VerifyBeforeMigratoryOpen();
                    await using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
                    {
                        DataSource = identity.DatabasePath,
                        Mode = SqliteOpenMode.ReadWrite,
                        Pooling = false,
                    }.ToString());
                    await conn.OpenAsync(ct).ConfigureAwait(false);
                    using var tx = conn.BeginTransaction();
                    var migrationFrame = new object();
                    var boundary = new SessionMigrationBoundary(migrationFrame, Admission, SelectedInstance);
                    var initializer = new DatabaseInitializationService(new LocalDatabaseFactory(identity.DatabasePath, useEncryption: false, keyProvider: null));
                    var observation = initializer.InitializeOriginalMigrationOpen(conn, tx, migrationFrame, boundary, ct);
                    tx.Commit();
                    RecoveryFence.RecordSchemaMigrationCommitted(_currentSchemaVersion, observation.UserVersion);
                    _currentSchemaVersion = observation.UserVersion;
                }

                IsMutableLifecycleActive = true;
                return _currentSchemaVersion;
            }
            finally
            {
                _mutationGate.Release();
            }
        }

        internal Task ExecuteCooperatingWriteAsync(int slot, object operationTag, Func<Task> mutation)
        {
            ArgumentNullException.ThrowIfNull(operationTag);
            ArgumentNullException.ThrowIfNull(mutation);
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (!IsMutableLifecycleActive)
                throw new InvalidOperationException("Transition to the mutable profile lifecycle before executing cooperating writers.");

            Admission.VerifyCurrentProfileAccess(SelectedInstance);
            return WriterRegistry.StartWriterOnce(slot, operationTag, async () =>
            {
                Admission.VerifyCurrentProfileAccess(SelectedInstance);
                await mutation().ConfigureAwait(false);
            });
        }

        internal long RecordCredentialRotation(string logicalKeyName, string rotationMarker)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            Admission.VerifyCurrentProfileAccess(SelectedInstance);
            return RecoveryFence.RecordCredentialRotation(logicalKeyName, rotationMarker);
        }

        internal long RecordIntentionalDeletion(string logicalKeyName, bool isDraftKey)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            Admission.VerifyCurrentProfileAccess(SelectedInstance);
            return RecoveryFence.RecordIntentionalSignOutOrDeletion(logicalKeyName, isDraftKey);
        }

        internal long RecordUnknownRemoteEffect(string logicalOperation, string reason)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            Admission.VerifyCurrentProfileAccess(SelectedInstance);
            return RecoveryFence.RecordUnknownRemoteEffect(logicalOperation, reason);
        }

        internal long RecordFileTransition(string relativePath, string action, string? contentSha256 = null)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            Admission.VerifyCurrentProfileAccess(SelectedInstance);
            return RecoveryFence.RecordStoreFileTransition(relativePath, action, contentSha256);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            Exception? firstFailure = null;
            try
            {
                ProfileLease.Dispose();
            }
            catch (Exception ex)
            {
                firstFailure = ex;
            }

            try
            {
                Admission.Dispose();
            }
            catch (Exception ex)
            {
                firstFailure ??= ex;
            }

            try
            {
                _mutationGate.Dispose();
            }
            catch (Exception ex)
            {
                firstFailure ??= ex;
            }

            if (firstFailure is not null)
                ExceptionDispatchInfo.Capture(firstFailure).Throw();
        }

        private sealed class SessionMigrationBoundary(
            object expectedFrame,
            ProtectedProfileAdmission<DesktopSecureStorageService> admission,
            IOriginalLocalInstanceCapture selectedInstance) : IOriginalProfileMigrationBoundary
        {
            public void CheckOriginalMigrationBoundary(object? sameActualSqlFrame, OriginalProfileMigrationBoundary phase)
            {
                if (!ReferenceEquals(sameActualSqlFrame, expectedFrame))
                    throw new InvalidOperationException("Migration attempted with an unexpected SQL frame.");
                admission.VerifyCurrentProfileAccess(selectedInstance);
            }
        }
    }

    internal sealed class DarwinProfileAdmissionSession : IDisposable
    {
        private readonly bool _ignoreStorageFailureOnDispose;
        private int _disposed;

        internal DarwinProfileAdmissionSession(
            DarwinProfileFrame frame,
            SupplierProfileInterval interval,
            int segmentCount,
            string verifiedImagePath,
            DarwinProfileNativeManifest manifest,
            string sentinelPath,
            IProcessProfileLease lease,
            bool ignoreStorageFailureOnDispose)
        {
            Frame = frame;
            Interval = interval;
            SegmentCount = segmentCount;
            VerifiedImagePath = verifiedImagePath;
            Manifest = manifest;
            SentinelPath = sentinelPath;
            Lease = lease;
            _ignoreStorageFailureOnDispose = ignoreStorageFailureOnDispose;
        }

        internal DarwinProfileFrame Frame { get; }
        internal SupplierProfileInterval Interval { get; }
        internal int SegmentCount { get; }
        internal string VerifiedImagePath { get; }
        internal DarwinProfileNativeManifest Manifest { get; }
        internal string SentinelPath { get; }
        internal IProcessProfileLease Lease { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            try
            {
                Lease.Dispose();
            }
            finally
            {
                RetireFrameCleanly(Frame, SegmentCount, ignoreStorageFailure: _ignoreStorageFailureOnDispose);
            }
        }
    }
}

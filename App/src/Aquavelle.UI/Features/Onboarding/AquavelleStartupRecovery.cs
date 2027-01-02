// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Aquavelle contributors.

using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aquavelle.Application.Services;
#if !INNVT_FRAMEWORK_OPENSOURCE
using Innvt.Framework.Abstractions.Lifecycle;
#else
using Innvt.Framework.Contracts.Onboarding;
#endif

namespace Aquavelle.UI.Features.Onboarding;

#if INNVT_FRAMEWORK_OPENSOURCE
/// <summary>Exclusive startup stage for OpenSource builds matching Framework Wave 34 routing.</summary>
public enum AquavelleStartupStage
{
    Workspace = 0,
    StartupRecovery = 1,
    FirstTimeOnboarding = 2,
    WhatsNew = 3,
}

/// <summary>Startup recovery classification for OpenSource builds aligned to Wave 35 Framework reasons.</summary>
public enum AquavelleStartupRecoveryReason
{
    None = 0,
    KeychainDenied = 1,
    KeychainUnavailable = 2,
    ProfileCorruptOrLocked = 3,
    LegacyMigrationAvailable = 4,
    UnknownStartupFailure = 5,
    DowngradeRequired = 6,
    MigrationFailedRestored = 7,
    BackupAvailable = 8,
}
#endif

/// <summary>
/// Cross-platform Wave 34–36 calm startup-recovery classifier, sanitizer, and verified
/// backup/snapshot recovery helper.
/// </summary>
public static partial class AquavelleStartupRecovery
{
    [GeneratedRegex(@"(?i)(?:password|pragma\s+key|token|secret)\s*=\s*[^\s;]+", RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveAssignmentPattern();

    public static string? BuildSafeDiagnostics(string? explicitDetails, Exception? error)
    {
        if (!string.IsNullOrWhiteSpace(explicitDetails))
        {
            return SanitizeMessage(explicitDetails.Trim());
        }

        if (error is null)
        {
            return null;
        }

        var parts = new List<string>
        {
            $"{error.GetType().Name}: {SanitizeMessage(error.Message)}",
        };
        if (error.InnerException is { } inner)
        {
            parts.Add($"Inner {inner.GetType().Name}: {SanitizeMessage(inner.Message)}");
        }

        return string.Join(Environment.NewLine, parts);
    }

#if !INNVT_FRAMEWORK_OPENSOURCE
    public static InnvtStartupRecoveryReason ClassifyReason(Exception? error, string? details) =>
        ClassifyIndex(error, details) switch
        {
            1 => InnvtStartupRecoveryReason.KeychainDenied,
            2 => InnvtStartupRecoveryReason.KeychainUnavailable,
            3 => InnvtStartupRecoveryReason.ProfileCorruptOrLocked,
            4 => InnvtStartupRecoveryReason.LegacyMigrationAvailable,
            6 => InnvtStartupRecoveryReason.DowngradeRequired,
            7 => InnvtStartupRecoveryReason.MigrationFailedRestored,
            8 => InnvtStartupRecoveryReason.BackupAvailable,
            _ => InnvtStartupRecoveryReason.UnknownStartupFailure,
        };
#else
    public static AquavelleStartupRecoveryReason ClassifyReason(Exception? error, string? details) =>
        ClassifyIndex(error, details) switch
        {
            1 => AquavelleStartupRecoveryReason.KeychainDenied,
            2 => AquavelleStartupRecoveryReason.KeychainUnavailable,
            3 => AquavelleStartupRecoveryReason.ProfileCorruptOrLocked,
            4 => AquavelleStartupRecoveryReason.LegacyMigrationAvailable,
            6 => AquavelleStartupRecoveryReason.DowngradeRequired,
            7 => AquavelleStartupRecoveryReason.MigrationFailedRestored,
            8 => AquavelleStartupRecoveryReason.BackupAvailable,
            _ => AquavelleStartupRecoveryReason.UnknownStartupFailure,
        };

    public static string ResolveDiagnosticCode(AquavelleStartupRecoveryReason reason) => reason switch
    {
        AquavelleStartupRecoveryReason.KeychainDenied => "VAULT_KEY_ACCESS_DENIED",
        AquavelleStartupRecoveryReason.KeychainUnavailable => "VAULT_KEY_MISSING",
        AquavelleStartupRecoveryReason.ProfileCorruptOrLocked => "DATABASE_UNREADABLE",
        AquavelleStartupRecoveryReason.LegacyMigrationAvailable => "MIGRATION_LEGACY_READY",
        AquavelleStartupRecoveryReason.DowngradeRequired => "APP_UPDATE_REQUIRED",
        AquavelleStartupRecoveryReason.MigrationFailedRestored => "MIGRATION_LOCKED",
        AquavelleStartupRecoveryReason.BackupAvailable => "BACKUP_RECOVERY_READY",
        _ => "STARTUP_INCOMPLETE",
    };

    public static (string Title, string Summary) ResolvePlainEnglishCopy(
        string appName,
        AquavelleStartupRecoveryReason reason)
    {
        var displayName = string.IsNullOrWhiteSpace(appName) ? "Aquavelle" : appName.Trim();
        return reason switch
        {
            AquavelleStartupRecoveryReason.KeychainDenied => (
                $"{displayName} needs permission to unlock your workspace",
                "Grant security permission and try again, restore from a backup, or quit safely."),
            AquavelleStartupRecoveryReason.KeychainUnavailable => (
                "We couldn't open your saved workspace",
                "Your saved files are safe and unchanged. Try again, restore from a backup, or quit."),
            AquavelleStartupRecoveryReason.ProfileCorruptOrLocked => (
                "Your saved workspace couldn't open",
                "Your existing files remain untouched. Restore from a backup, try again, or quit."),
            AquavelleStartupRecoveryReason.LegacyMigrationAvailable => (
                "Workspace update ready",
                $"Update your earlier {displayName} workspace in one click or quit safely."),
            AquavelleStartupRecoveryReason.DowngradeRequired => (
                $"Update {displayName} to continue",
                $"This workspace was saved by a newer version of {displayName}. Install the latest release cleanly."),
            AquavelleStartupRecoveryReason.MigrationFailedRestored => (
                $"Update paused — your {displayName} data is safe",
                $"{displayName} restored your previous snapshot with zero data loss. Try again or check details."),
            AquavelleStartupRecoveryReason.BackupAvailable => (
                $"Restore your {displayName} workspace",
                "An encrypted backup is ready to restore cleanly. Existing files remain untouched."),
            _ => (
                $"{displayName} couldn't finish starting",
                "Your saved files are untouched. Pick an option below or quit safely."),
        };
    }
#endif

    public static string? TryDiscoverLatestBackupSummary(AquavelleOnboardingCoordinator? onboarding)
    {
        if (onboarding is null)
        {
            return null;
        }

        DateTimeOffset? bestTimestamp = null;
        string? bestSummary = null;

        void Consider(DateTimeOffset timestamp, string label)
        {
            if (bestTimestamp is null || timestamp > bestTimestamp.Value)
            {
                bestTimestamp = timestamp;
                bestSummary = $"{label} · {timestamp.ToUniversalTime():yyyy-MM-dd HH:mm 'UTC'}";
            }
        }

        try
        {
            var backupDir = Path.GetFullPath(onboarding.ResolveActiveBackupDirectory());
            if (Directory.Exists(backupDir) && !IsPathOrParentSymlink(backupDir))
            {
                foreach (var file in Directory.EnumerateFiles(backupDir, "*.aquavelle-pqc.json", SearchOption.TopDirectoryOnly))
                {
                    if (IsPathSymlink(file))
                    {
                        continue;
                    }

                    var ts = new FileInfo(file).LastWriteTimeUtc;
                    Consider(new DateTimeOffset(ts, TimeSpan.Zero), "Encrypted backup");
                }
            }
        }
        catch
        {
            // Cloud/custom backup path might not exist or be available offline; continue checking local snapshots.
        }

        try
        {
            var identity = onboarding.StorageIdentity;
            var snapshotDir = Path.Combine(Path.GetFullPath(identity.DataDirectory), "migration-snapshots");
            if (Directory.Exists(snapshotDir) && !IsPathOrParentSymlink(snapshotDir))
            {
                var dbLeaf = Path.GetFileName(identity.DatabasePath);
                foreach (var manifest in Directory.EnumerateFiles(snapshotDir, $"{dbLeaf}.pre-v*.sha384.json", SearchOption.TopDirectoryOnly))
                {
                    if (TryReadSnapshotMetadata(snapshotDir, manifest, out _, out _, out var createdUtc))
                    {
                        Consider(createdUtc, "Pre-update snapshot");
                    }
                }
            }
        }
        catch
        {
            // Ignore unreadable local snapshot probe during UI summary lookup.
        }

        return bestSummary;
    }

    public static bool TryRestoreLatestVerifiedMigrationSnapshot(LocalStorageIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);

        var dataDir = Path.GetFullPath(identity.DataDirectory);
        EnsureDirectoryChainNotSymlink(dataDir);
        var snapshotDir = Path.Combine(dataDir, "migration-snapshots");
        if (!Directory.Exists(snapshotDir) || IsPathSymlink(snapshotDir))
        {
            return false;
        }

        var dbPath = Path.GetFullPath(identity.DatabasePath);
        EnsurePathNotSymlink(dbPath);
        var dbLeaf = Path.GetFileName(dbPath);

        var candidates = Directory
            .EnumerateFiles(snapshotDir, $"{dbLeaf}.pre-v*.sha384.json", SearchOption.TopDirectoryOnly)
            .OrderByDescending(static p => new FileInfo(p).CreationTimeUtc)
            .ThenByDescending(static p => p, StringComparer.Ordinal)
            .ToArray();

        foreach (var manifest in candidates)
        {
            if (!TryReadSnapshotMetadata(snapshotDir, manifest, out var snapshotFile, out var expectedSha, out _)
                || IsPathSymlink(snapshotFile))
            {
                continue;
            }

            var bytes = File.ReadAllBytes(snapshotFile);
            var actualSha = Convert.ToHexStringLower(SHA384.HashData(bytes));
            if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            DeleteRegularIfPresent(dbPath + "-wal");
            DeleteRegularIfPresent(dbPath + "-shm");
            DeleteRegularIfPresent(dbPath + "-journal");

            var tempPath = Path.Combine(dataDir, $".restore-snap-{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllBytes(tempPath, bytes);
                File.Move(tempPath, dbPath, overwrite: true);
                return true;
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
        }

        return false;
    }

    private static int ClassifyIndex(Exception? error, string? details)
    {
        var combined = string.Join(
            ' ',
            error?.GetType().Name,
            error?.Message,
            error?.InnerException?.GetType().Name,
            error?.InnerException?.Message,
            details);

        if (string.IsNullOrWhiteSpace(combined))
        {
            return 5;
        }

        if (ContainsAny(
            combined,
            "userdenied",
            "keychainaccessdenied",
            "access denied",
            "declined",
            "-25293",
            "-25308",
            "-25300",
            "-128",
            "permission",
            "unlock it"))
        {
            return 1;
        }

        if (ContainsAny(
            combined,
            "newer version of aquavelle",
            "newer version",
            "downgrade",
            "downgradedetected",
            "update the app to open it"))
        {
            return 6;
        }

        if (ContainsAny(
            combined,
            "restored your pre-update snapshot",
            "automatically restored pre-update snapshot",
            "migrationfailedrestored",
            "update paused"))
        {
            return 7;
        }

        if (ContainsAny(
            combined,
            "backupavailable",
            "encrypted backup is ready"))
        {
            return 8;
        }

        if (ContainsAny(
            combined,
            "legacy migration",
            "legacy key",
            "legacy workspace",
            "migration available",
            "upgrade required"))
        {
            return 4;
        }

        if (ContainsAny(
            combined,
            "device key",
            "key is unavailable",
            "keychain",
            "keystore",
            "sqlcipher",
            "encrypted storage",
            "encrypted local storage",
            "dpapi",
            "secret service",
            "-34018"))
        {
            return 2;
        }

        if (ContainsAny(
            combined,
            "corrupt",
            "locked",
            "already in use",
            "unsupported layout",
            "lease",
            "schema",
            "sqlite_busy",
            "sqlite_corrupt",
            "sqlite_notadb",
            "file is not a database"))
        {
            return 3;
        }

        return 5;
    }

    private static bool ContainsAny(string haystack, params string[] needles)
    {
        foreach (var needle in needles)
        {
            if (haystack.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string SanitizeMessage(string message) =>
        SensitiveAssignmentPattern().Replace(message, "[redacted]");

    private static void EnsureDirectoryChainNotSymlink(string path)
    {
        var allowSystemRootSymlink = OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() || OperatingSystem.IsMacCatalyst();
        var current = new DirectoryInfo(path);
        var isLeaf = true;
        while (current is not null)
        {
            if (current.Exists)
            {
                var isAppleSystemRootLink = !isLeaf
                    && allowSystemRootSymlink
                    && current.Parent is { Parent: null }
                    && current.Name is "var" or "tmp" or "etc";

                if (!isAppleSystemRootLink
                    && (current.Attributes.HasFlag(FileAttributes.ReparsePoint) || current.LinkTarget is not null))
                {
                    throw new InvalidOperationException("Workspace recovery refused a symlinked directory path.");
                }
            }

            isLeaf = false;
            current = current.Parent;
        }
    }

    private static void EnsurePathNotSymlink(string path)
    {
        if (!Path.Exists(path))
        {
            return;
        }

        var attrs = File.GetAttributes(path);
        if (attrs.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidOperationException("Workspace recovery refused a symlinked file or directory.");
        }
    }

    private static bool TryReadSnapshotMetadata(
        string snapshotDir,
        string manifestPath,
        out string snapshotFilePath,
        out string plaintextSha384,
        out DateTimeOffset createdUtc)
    {
        snapshotFilePath = string.Empty;
        plaintextSha384 = string.Empty;
        createdUtc = DateTimeOffset.MinValue;

        if (IsPathSymlink(manifestPath) || !File.Exists(manifestPath))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
            var root = doc.RootElement;
            if (root.TryGetProperty("encrypted", out var enc) && enc.ValueKind == JsonValueKind.True)
            {
                return false;
            }

            var fileName = root.TryGetProperty("snapshotFileName", out var fEl) ? fEl.GetString() : null;
            var sha = root.TryGetProperty("plaintextSha384", out var sEl) ? sEl.GetString() : null;
            var createdRaw = root.TryGetProperty("createdUtc", out var cEl) ? cEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(sha))
            {
                return false;
            }

            var candidate = Path.Combine(snapshotDir, Path.GetFileName(fileName));
            if (!File.Exists(candidate) || IsPathSymlink(candidate))
            {
                return false;
            }

            createdUtc = !string.IsNullOrWhiteSpace(createdRaw)
                && DateTimeOffset.TryParse(createdRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed
                : new DateTimeOffset(File.GetLastWriteTimeUtc(candidate), TimeSpan.Zero);
            snapshotFilePath = candidate;
            plaintextSha384 = sha;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsPathSymlink(string path) =>
        Path.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    private static bool IsPathOrParentSymlink(string path)
    {
        try
        {
            EnsureDirectoryChainNotSymlink(path);
            return false;
        }
        catch
        {
            return true;
        }
    }

    private static void DeleteRegularIfPresent(string path)
    {
        EnsurePathNotSymlink(path);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}

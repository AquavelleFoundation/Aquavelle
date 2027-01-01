// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Aquavelle contributors.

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

/// <summary>Startup recovery classification for OpenSource builds aligned to Wave 34 Framework reasons.</summary>
public enum AquavelleStartupRecoveryReason
{
    None = 0,
    KeychainDenied = 1,
    KeychainUnavailable = 2,
    ProfileCorruptOrLocked = 3,
    LegacyMigrationAvailable = 4,
    UnknownStartupFailure = 5,
}
#endif

/// <summary>
/// Cross-platform Wave 34 calm startup-recovery classifier, sanitizer, and non-destructive
/// archive-and-start-fresh helper.
/// </summary>
public static partial class AquavelleStartupRecovery
{
    [GeneratedRegex(@"(?i)(?:password|pragma\s+key|token|secret)\s*=\s*[^\s;]+", RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveAssignmentPattern();

    public static string GetArchiveDestinationPreview(LocalStorageIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return Path.Combine(identity.DataDirectory, "recovery-archives");
    }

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
            _ => AquavelleStartupRecoveryReason.UnknownStartupFailure,
        };

    public static (string Title, string Summary) ResolvePlainEnglishCopy(
        string appName,
        AquavelleStartupRecoveryReason reason)
    {
        var displayName = string.IsNullOrWhiteSpace(appName) ? "Aquavelle" : appName.Trim();
        return reason switch
        {
            AquavelleStartupRecoveryReason.KeychainDenied => (
                $"{displayName} needs permission to open your saved workspace",
                "Access to your saved security key was declined. Try again after granting permission, keep your existing workspace, or safely archive it to start fresh."),
            AquavelleStartupRecoveryReason.KeychainUnavailable => (
                "We couldn't open your saved workspace",
                $"{displayName} couldn't unlock your saved workspace on this device right now. Your files are safe and unchanged. Try again, safely archive them to start fresh, or quit."),
            AquavelleStartupRecoveryReason.ProfileCorruptOrLocked => (
                "We couldn't open your saved workspace",
                $"Another copy of {displayName} may still be closing, or saved data needs recovery. Your existing files remain untouched — you can safely archive them to start fresh, or quit."),
            AquavelleStartupRecoveryReason.LegacyMigrationAvailable => (
                "Previous workspace update ready",
                $"{displayName} found an earlier workspace on this device that needs a one-time update. Keep your existing data with one click, or safely archive it to start fresh."),
            _ => (
                $"{displayName} couldn't finish starting",
                "Your saved files have not been changed. Choose an option below or quit safely."),
        };
    }
#endif

    public static string ArchiveWorkspaceAndReset(
        LocalStorageIdentity identity,
        AquavelleOnboardingCoordinator? onboarding)
    {
        ArgumentNullException.ThrowIfNull(identity);

        var dataDir = Path.GetFullPath(identity.DataDirectory);
        EnsureDirectoryChainNotSymlink(dataDir);
        Directory.CreateDirectory(dataDir);
        EnsurePathNotSymlink(dataDir);

        var archiveRoot = GetArchiveDestinationPreview(identity);
        EnsurePathNotSymlink(archiveRoot);
        Directory.CreateDirectory(archiveRoot);
        EnsurePathNotSymlink(archiveRoot);

        var stamp = $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24];
        var bundleDir = Path.Combine(archiveRoot, $"workspace-{stamp}");
        Directory.CreateDirectory(bundleDir);
        EnsurePathNotSymlink(bundleDir);

        var dbPath = Path.GetFullPath(identity.DatabasePath);
        string[] candidateFiles =
        [
            dbPath,
            dbPath + "-wal",
            dbPath + "-shm",
            dbPath + "-journal",
            Path.Combine(dataDir, "onboarding-state.v1.json"),
        ];

        foreach (var candidate in candidateFiles)
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            EnsurePathNotSymlink(candidate);
            var target = Path.Combine(bundleDir, Path.GetFileName(candidate));
            File.Move(candidate, target, overwrite: false);
        }

        onboarding?.ResetForFreshStart();
        return bundleDir;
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
}

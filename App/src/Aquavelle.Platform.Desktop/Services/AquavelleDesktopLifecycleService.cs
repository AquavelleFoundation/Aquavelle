// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using System.Runtime.InteropServices;
using Aquavelle.Application.Services;
using Aquavelle.Infrastructure.Recovery;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Abstractions.Storage;
using Innvt.Framework.Core.Lifecycle;
using Innvt.Framework.Platform.Desktop.Storage;

namespace Aquavelle.Platform.Desktop.Services;

/// <summary>
/// Coordinates Phase 9 desktop update manifest validation, uninstall planning, pre-transition
/// drain/backup/rollback gates, and existing-only diagnostic storage reads through shared Framework owners.
/// </summary>
internal sealed class AquavelleDesktopLifecycleService
{
    internal const string AppId = "aquavelle";
    internal const string ProductionBundleIdentifier = "com.innvt.aquavelle";
    internal const string SyntheticBundleIdentifier = "com.innvt.aquavelle.synthetic-preview";

    private readonly IAppUpdateManifestEvaluator _updateEvaluator;
    private readonly IAppUninstallPlanner _uninstallPlanner;
    private readonly IExistingPrivateDiagnosticRootFactory _diagnosticRootFactory;

    internal AquavelleDesktopLifecycleService(
        IAppUpdateManifestEvaluator? updateEvaluator = null,
        IAppUninstallPlanner? uninstallPlanner = null,
        IExistingPrivateDiagnosticRootFactory? diagnosticRootFactory = null)
    {
        _updateEvaluator = updateEvaluator ?? new AppUpdateManifestEvaluator();
        _uninstallPlanner = uninstallPlanner ?? new AppUninstallPlanner();
        _diagnosticRootFactory = diagnosticRootFactory ?? new ExistingOnlyPrivateDiagnosticRootFactory();
    }

    internal AppSemanticVersion GetCurrentVersion()
    {
        var assembly = typeof(AquavelleDesktopLifecycleService).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (AppSemanticVersion.TryParse(informational, out var parsed) && parsed.IsValid)
            return parsed;

        var version = assembly.GetName().Version;
        if (version is not null && version.Major >= 0 && version.Minor >= 0 && version.Build >= 0)
            return new AppSemanticVersion(version.Major, version.Minor, version.Build);

        return new AppSemanticVersion(0, 4, 4);
    }

    internal AppUpdateChannelPolicy CreateDefaultUpdatePolicy(
        string? targetRuntimeIdentifier = null,
        bool requireManifestSignature = true,
        bool requireArtifactDigestVerification = true,
        bool allowPreRelease = false,
        IReadOnlyList<string>? trustedKeyIds = null,
        bool allowBeta = false,
        bool allowInternal = false)
    {
        var rid = string.IsNullOrWhiteSpace(targetRuntimeIdentifier)
            ? ResolveCurrentDesktopRid()
            : targetRuntimeIdentifier.Trim();

        var channels = new List<AppUpdateChannel> { AppUpdateChannel.Stable };
        if (allowPreRelease || allowBeta)
            channels.Add(AppUpdateChannel.Beta);
        if (allowInternal)
            channels.Add(AppUpdateChannel.Internal);

        return new AppUpdateChannelPolicy(
            ExpectedAppId: AppId,
            TargetRuntimeIdentifier: rid,
            AllowedChannels: channels.AsReadOnly(),
            AllowPreRelease: allowPreRelease,
            RequireManifestSignature: requireManifestSignature,
            RequireArtifactSignature: false,
            RequireArtifactDigestVerification: requireArtifactDigestVerification,
            AllowDowngrade: false,
            TrustedKeyIds: trustedKeyIds);
    }

    internal AppUpdateEvaluationResult EvaluateLocalUpdateManifest(
        ReadOnlySpan<byte> manifestJsonUtf8,
        AppSemanticVersion? currentVersionOverride = null,
        AppUpdateChannelPolicy? policyOverride = null,
        ReadOnlySpan<byte> localArtifactBytes = default,
        bool hasLocalArtifactBytes = false,
        AppSignatureVerificationCallback? manifestSignatureVerifier = null,
        AppSignatureVerificationCallback? artifactSignatureVerifier = null)
    {
        var current = currentVersionOverride ?? GetCurrentVersion();
        var policy = policyOverride ?? CreateDefaultUpdatePolicy();
        return _updateEvaluator.Evaluate(
            current,
            policy,
            manifestJsonUtf8,
            localArtifactBytes,
            hasLocalArtifactBytes,
            manifestSignatureVerifier,
            artifactSignatureVerifier);
    }

    internal AppDataFootprintInventory BuildDesktopFootprintInventory(
        LocalStorageIdentity identity,
        string appBundlePath,
        string? cacheDirectory = null,
        string? logsDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentException.ThrowIfNullOrWhiteSpace(appBundlePath);

        var bundleId = string.Equals(identity.Channel, "synthetic", StringComparison.OrdinalIgnoreCase)
            ? SyntheticBundleIdentifier
            : ProductionBundleIdentifier;

        var entries = new List<AppFootprintEntry>
        {
            new(AppFootprintEntryKind.AppBundle, Path.GetFullPath(appBundlePath), IsRequiredForCleanUninstall: true, RequiresExplicitUserConfirmation: false, "Desktop application bundle"),
            new(AppFootprintEntryKind.ApplicationSupportData, identity.DataDirectory, IsRequiredForCleanUninstall: true, RequiresExplicitUserConfirmation: true, "Aquavelle local profile and SQLite database store"),
            new(AppFootprintEntryKind.KeychainServiceIdentifier, identity.CredentialService, IsRequiredForCleanUninstall: true, RequiresExplicitUserConfirmation: true, "Scoped cloud credential keychain service"),
            new(AppFootprintEntryKind.PreferencesDomain, bundleId, IsRequiredForCleanUninstall: true, RequiresExplicitUserConfirmation: false, "Desktop host preferences domain"),
        };

        if (!string.IsNullOrWhiteSpace(cacheDirectory))
            entries.Add(new AppFootprintEntry(AppFootprintEntryKind.CacheDirectory, Path.GetFullPath(cacheDirectory), IsRequiredForCleanUninstall: false, RequiresExplicitUserConfirmation: false, "Ephemeral render and media cache"));

        if (!string.IsNullOrWhiteSpace(logsDirectory))
            entries.Add(new AppFootprintEntry(AppFootprintEntryKind.LogsDirectory, Path.GetFullPath(logsDirectory), IsRequiredForCleanUninstall: false, RequiresExplicitUserConfirmation: false, "Desktop diagnostic logs"));

        return new AppDataFootprintInventory(AppId, bundleId, entries.AsReadOnly());
    }

    internal AppUninstallPlan PlanUninstall(
        LocalStorageIdentity identity,
        string appBundlePath,
        AppUninstallRetentionMode retentionMode,
        string? preUninstallBackupPath = null,
        string? explicitDestructiveConfirmationToken = null,
        bool requireEncryptedBackup = true,
        string? cacheDirectory = null,
        string? logsDirectory = null)
    {
        var inventory = BuildDesktopFootprintInventory(identity, appBundlePath, cacheDirectory, logsDirectory);
        var request = new AppUninstallRequest(
            inventory,
            retentionMode,
            preUninstallBackupPath,
            explicitDestructiveConfirmationToken,
            requireEncryptedBackup);
        return _uninstallPlanner.BuildPlan(request);
    }

    internal AppPreTransitionGateVerdict EvaluatePreTransitionGate(
        AppLifecycleTransitionKind transitionKind,
        AppSemanticVersion currentVersion,
        AppSemanticVersion targetVersion,
        AppWorkDrainStatus workDrainStatus,
        int unresolvedFormRecoveryCount,
        bool hasUnknownHeldOutcomes,
        AppPreTransitionSnapshotProof? snapshotProof,
        ProfileRecoveryMetadataFence? recoveryFence = null,
        bool preservePostUpgradeCredentialRotations = true,
        bool explicitAuthenticatedHistoricalPinRestore = false)
    {
        var hasUnknown = hasUnknownHeldOutcomes || (recoveryFence?.HasUnknownRemoteEffects ?? false);
        var request = new AppPreTransitionGateRequest(
            AppId,
            transitionKind,
            currentVersion,
            targetVersion,
            workDrainStatus,
            unresolvedFormRecoveryCount,
            hasUnknown,
            snapshotProof,
            preservePostUpgradeCredentialRotations,
            explicitAuthenticatedHistoricalPinRestore);
        return AppLifecycleTransitionCoordinator.EvaluatePreTransitionGate(request);
    }

    internal AppReleaseRollbackVerdict EvaluateRollback(
        AppSemanticVersion currentVersion,
        AppSemanticVersion predecessorVersion,
        string expectedPredecessorSha256Hex,
        string actualPredecessorSha256Hex,
        string? explicitOperatorRollbackToken,
        AppPreTransitionSnapshotProof? safetySnapshotProof,
        bool preservePostUpgradeCredentialRotations = true)
    {
        var request = new AppReleaseRollbackRequest(
            AppId,
            currentVersion,
            predecessorVersion,
            expectedPredecessorSha256Hex,
            actualPredecessorSha256Hex,
            explicitOperatorRollbackToken,
            safetySnapshotProof,
            preservePostUpgradeCredentialRotations);
        return AppLifecycleTransitionCoordinator.EvaluateRollback(request);
    }

    internal IRetainedDiagnosticReadRoot PrepareExistingDiagnosticReadRoot(
        string absoluteDiagnosticDirectory,
        DiagnosticReadRequest firstRequest,
        DiagnosticReadRequest secondRequest,
        IOriginalDiagnosticReadOperation originalOperation) =>
        _diagnosticRootFactory.PrepareRoot(absoluteDiagnosticDirectory, firstRequest, secondRequest, originalOperation);

    private static string ResolveCurrentDesktopRid()
    {
        var arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X64 => "x64",
            _ => "x64",
        };
        if (OperatingSystem.IsMacOS()) return $"osx-{arch}";
        if (OperatingSystem.IsWindows()) return $"win-{arch}";
        if (OperatingSystem.IsLinux()) return $"linux-{arch}";
        return $"linux-{arch}";
    }
}

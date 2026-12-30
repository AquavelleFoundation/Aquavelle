// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Aquavelle.Application.Services;
using Aquavelle.Infrastructure.Recovery;
using Aquavelle.Platform.Desktop.Services;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Abstractions.Storage;
using Innvt.Framework.Core.Lifecycle;

namespace Aquavelle.Infrastructure.Tests.Services;

public sealed class Wave21_Phase9LifecycleAndPackagingTests
{
    private static string ResolveRid()
    {
        var arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            _ => "x64",
        };
        if (OperatingSystem.IsMacOS()) return $"osx-{arch}";
        if (OperatingSystem.IsWindows()) return $"win-{arch}";
        return $"linux-{arch}";
    }

    [Fact]
    public void UpdateManifestEvaluator_AdmitsSignedUpgradeAndRefusesDowngradeOrTamper()
    {
        var service = new AquavelleDesktopLifecycleService();
        var current = new AppSemanticVersion(0, 2, 0);
        var rid = ResolveRid();
        var artifactBytes = "aquavelle-0.2.1-package-payload"u8.ToArray();
        var artifactSha = Convert.ToHexStringLower(SHA256.HashData(artifactBytes));

        var manifestJson = $$"""
            {
              "schemaVersion": 1,
              "appId": "aquavelle",
              "version": "0.2.1",
              "channel": "stable",
              "publishedAtUtc": "2026-12-18T10:00:00Z",
              "minimumSupportedVersion": "0.1.0",
              "manifestSignatureBase64": "AQIDBA==",
              "signingKeyId": "aquavelle-rel-2026",
              "artifacts": [
                {
                  "runtimeIdentifier": "{{rid}}",
                  "fileName": "Aquavelle-0.2.1.zip",
                  "sizeBytes": {{artifactBytes.Length}},
                  "sha256": "{{artifactSha}}"
                }
              ]
            }
            """;

        var policy = service.CreateDefaultUpdatePolicy(
            targetRuntimeIdentifier: rid,
            requireManifestSignature: true,
            requireArtifactDigestVerification: true,
            allowPreRelease: false,
            trustedKeyIds: ["aquavelle-rel-2026"]);

        var approved = service.EvaluateLocalUpdateManifest(
            Encoding.UTF8.GetBytes(manifestJson),
            currentVersionOverride: current,
            policyOverride: policy,
            localArtifactBytes: artifactBytes,
            hasLocalArtifactBytes: true,
            manifestSignatureVerifier: (payload, sig, keyId) =>
                !payload.IsEmpty && sig == "AQIDBA==" && keyId == "aquavelle-rel-2026");

        Assert.True(approved.IsApprovedForStaging);
        Assert.Equal(AppUpdateEvaluationDisposition.UpdateAvailable, approved.Disposition);
        Assert.True(approved.StagedPlan!.VerifiedSha256);
        Assert.True(approved.StagedPlan.VerifiedSignature);
        Assert.Equal(new AppSemanticVersion(0, 2, 1), approved.StagedPlan.ToVersion);

        // Tampered payload refuses fail-closed on SHA-256 mismatch.
        var tampered = service.EvaluateLocalUpdateManifest(
            Encoding.UTF8.GetBytes(manifestJson),
            currentVersionOverride: current,
            policyOverride: policy,
            localArtifactBytes: "aquavelle-0.2.1-package-TAMPERE"u8,
            hasLocalArtifactBytes: true,
            manifestSignatureVerifier: (_, _, _) => true);
        Assert.False(tampered.IsApprovedForStaging);
        Assert.Equal(AppUpdateEvaluationDisposition.DigestMismatch, tampered.Disposition);

        // Downgrade refused (0.2.0 -> 0.1.9) and foreign AppId refused.
        var downgradeJson = manifestJson.Replace("\"0.2.1\"", "\"0.1.9\"", StringComparison.Ordinal);
        var downgraded = service.EvaluateLocalUpdateManifest(
            Encoding.UTF8.GetBytes(downgradeJson),
            currentVersionOverride: current,
            policyOverride: policy,
            localArtifactBytes: artifactBytes,
            hasLocalArtifactBytes: true,
            manifestSignatureVerifier: (_, _, _) => true);
        Assert.False(downgraded.IsApprovedForStaging);
        Assert.Equal(AppUpdateEvaluationDisposition.DowngradeBlocked, downgraded.Disposition);

        var wrongAppJson = manifestJson.Replace("\"aquavelle\"", "\"tapal\"", StringComparison.Ordinal);
        var wrongApp = service.EvaluateLocalUpdateManifest(
            Encoding.UTF8.GetBytes(wrongAppJson),
            currentVersionOverride: current,
            policyOverride: policy,
            localArtifactBytes: artifactBytes,
            hasLocalArtifactBytes: true,
            manifestSignatureVerifier: (_, _, _) => true);
        Assert.False(wrongApp.IsApprovedForStaging);
        Assert.Equal(AppUpdateEvaluationDisposition.AppIdMismatch, wrongApp.Disposition);

        // Internal alpha-labeled manifest is refused under Stable-only policy and admitted when allowBeta + allowInternal are enabled.
        var internalJson = $$"""
            {
              "schemaVersion": 1,
              "appId": "aquavelle",
              "version": "0.1.1",
              "channel": "internal",
              "sourceFeedLabel": "alpha",
              "publishedAtUtc": "2026-12-18T17:10:00Z",
              "minimumSupportedVersion": "0.1.0",
              "manifestSignatureBase64": "AQIDBA==",
              "signingKeyId": "aquavelle-phase9-adhoc-2026",
              "artifacts": [
                {
                  "runtimeIdentifier": "{{rid}}",
                  "fileName": "Aquavelle-0.1.1-{{rid}}.app.zip",
                  "sizeBytes": {{artifactBytes.Length}},
                  "sha256": "{{artifactSha}}"
                }
              ]
            }
            """;
        var v010 = new AppSemanticVersion(0, 1, 0);
        var internalDisallowed = service.EvaluateLocalUpdateManifest(
            Encoding.UTF8.GetBytes(internalJson),
            currentVersionOverride: v010,
            policyOverride: policy,
            localArtifactBytes: artifactBytes,
            hasLocalArtifactBytes: true,
            manifestSignatureVerifier: (_, _, _) => true);
        Assert.False(internalDisallowed.IsApprovedForStaging);
        Assert.Equal(AppUpdateEvaluationDisposition.ChannelDisallowed, internalDisallowed.Disposition);

        var internalPolicy = service.CreateDefaultUpdatePolicy(
            targetRuntimeIdentifier: rid,
            requireManifestSignature: true,
            requireArtifactDigestVerification: true,
            allowPreRelease: false,
            trustedKeyIds: ["aquavelle-phase9-adhoc-2026"],
            allowBeta: true,
            allowInternal: true);
        var internalApproved = service.EvaluateLocalUpdateManifest(
            Encoding.UTF8.GetBytes(internalJson),
            currentVersionOverride: v010,
            policyOverride: internalPolicy,
            localArtifactBytes: artifactBytes,
            hasLocalArtifactBytes: true,
            manifestSignatureVerifier: (payload, sig, keyId) =>
                !payload.IsEmpty && sig == "AQIDBA==" && keyId == "aquavelle-phase9-adhoc-2026");
        Assert.True(internalApproved.IsApprovedForStaging);
        Assert.Equal(AppUpdateChannel.Internal, internalApproved.StagedPlan!.Channel);
        Assert.Equal(new AppSemanticVersion(0, 1, 1), internalApproved.StagedPlan.ToVersion);
    }

    [Fact]
    public void UninstallPlanner_EnforcesRetentionAndPreUninstallBackupGates()
    {
        var service = new AquavelleDesktopLifecycleService();
        var root = OperatingSystem.IsWindows() ? @"C:\AquavelleWave21Test\Root" : "/private/tmp/aquavelle-w21-test/root";
        var bundlePath = OperatingSystem.IsWindows() ? @"C:\AquavelleWave21Test\App\Aquavelle.exe" : "/private/tmp/aquavelle-w21-test/Applications/Aquavelle.app";
        var cacheDir = OperatingSystem.IsWindows() ? @"C:\AquavelleWave21Test\Cache" : "/private/tmp/aquavelle-w21-test/Caches";
        var backupPath = OperatingSystem.IsWindows() ? @"C:\AquavelleWave21Test\Backups\aquavelle.aqvback" : "/private/tmp/aquavelle-w21-test/Backups/aquavelle.aqvback";

        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(root, "w21-uninstall");

        var keepDataPlan = service.PlanUninstall(
            identity,
            bundlePath,
            AppUninstallRetentionMode.KeepUserDataAndCredentials,
            cacheDirectory: cacheDir);
        Assert.True(keepDataPlan.IsExecutable);
        Assert.Equal(AppUninstallPlanStatus.Ready, keepDataPlan.Status);
        Assert.Contains(keepDataPlan.PreservedEntries, e => e.Kind == AppFootprintEntryKind.ApplicationSupportData);
        Assert.Contains(keepDataPlan.PreservedEntries, e => e.Kind == AppFootprintEntryKind.KeychainServiceIdentifier);

        var resetMissingBackup = service.PlanUninstall(
            identity,
            bundlePath,
            AppUninstallRetentionMode.FullCleanResetWithPreUninstallBackup,
            preUninstallBackupPath: null);
        Assert.False(resetMissingBackup.IsExecutable);
        Assert.Equal(AppUninstallPlanStatus.MissingPreUninstallBackupDestination, resetMissingBackup.Status);

        var resetWithBackup = service.PlanUninstall(
            identity,
            bundlePath,
            AppUninstallRetentionMode.FullCleanResetWithPreUninstallBackup,
            preUninstallBackupPath: backupPath,
            explicitDestructiveConfirmationToken: AppUninstallPlanner.CreateDestructiveConfirmationToken(AquavelleDesktopLifecycleService.AppId),
            requireEncryptedBackup: true,
            cacheDirectory: cacheDir);
        Assert.True(resetWithBackup.IsExecutable);
        Assert.Equal(AppUninstallPlanStatus.Ready, resetWithBackup.Status);
        Assert.Contains(resetWithBackup.Steps, s => s.StepKind == AppUninstallStepKind.ExportEncryptedBackupArchive && s.MustSucceedBeforeDestructiveSteps);
    }

    [Fact]
    public void PreTransitionAndRollbackGates_EnforceDrainEncryptedBackupUnknownEffectsAndDigest()
    {
        var service = new AquavelleDesktopLifecycleService();
        var fence = new ProfileRecoveryMetadataFence(1UL, "com.innvt.aquavelle.cloud-session", initialSchemaUserVersion: 3);
        var validSha = new string('a', 64);
        var altSha = new string('b', 64);
        var snapshot = new AppPreTransitionSnapshotProof(
            SnapshotRelativeLabel: "backups/pre-update-0.2.1.aqvback",
            IsEncrypted: true,
            IsWholeInstanceSnapshot: true,
            CoversDatabase: true,
            CoversKeyReferences: true,
            CapturedBeforeMutation: true,
            Sha256Hex: validSha);

        var updateGateOk = service.EvaluatePreTransitionGate(
            AppLifecycleTransitionKind.InPlaceUpdate,
            new AppSemanticVersion(0, 2, 0),
            new AppSemanticVersion(0, 2, 1),
            AppWorkDrainStatus.Drained,
            unresolvedFormRecoveryCount: 0,
            hasUnknownHeldOutcomes: false,
            snapshotProof: snapshot,
            recoveryFence: fence);
        Assert.True(updateGateOk.IsApproved);
        Assert.True(updateGateOk.MustPreserveCurrentCredentials);

        // Recording an unknown remote outcome in ProfileRecoveryMetadataFence blocks transition fail-closed.
        fence.RecordUnknownRemoteEffect("grove.post", "timeout before reply");
        var blockedByFence = service.EvaluatePreTransitionGate(
            AppLifecycleTransitionKind.InPlaceUpdate,
            new AppSemanticVersion(0, 2, 0),
            new AppSemanticVersion(0, 2, 1),
            AppWorkDrainStatus.Drained,
            unresolvedFormRecoveryCount: 0,
            hasUnknownHeldOutcomes: false,
            snapshotProof: snapshot,
            recoveryFence: fence);
        Assert.False(blockedByFence.IsApproved);
        Assert.Equal("unknown_held_outcomes_present", blockedByFence.RefusalReason);

        var rollbackApproved = service.EvaluateRollback(
            new AppSemanticVersion(0, 2, 1),
            new AppSemanticVersion(0, 2, 0),
            expectedPredecessorSha256Hex: validSha,
            actualPredecessorSha256Hex: validSha.ToUpperInvariant(),
            explicitOperatorRollbackToken: "operator-confirmed-rollback",
            safetySnapshotProof: snapshot);
        Assert.True(rollbackApproved.IsApproved);
        Assert.True(rollbackApproved.MustPreserveLaterCredentialRotations);

        var rollbackDigestMismatch = service.EvaluateRollback(
            new AppSemanticVersion(0, 2, 1),
            new AppSemanticVersion(0, 2, 0),
            expectedPredecessorSha256Hex: validSha,
            actualPredecessorSha256Hex: altSha,
            explicitOperatorRollbackToken: "operator-confirmed-rollback",
            safetySnapshotProof: snapshot);
        Assert.False(rollbackDigestMismatch.IsApproved);
        Assert.Equal("predecessor_digest_mismatch", rollbackDigestMismatch.RefusalReason);
    }

    [Fact]
    public async Task ExistingDiagnosticRootFactory_PreparesRequestsAndRefusesMissingRootCleanly()
    {
        var service = new AquavelleDesktopLifecycleService();
        var missingDir = Path.Combine(Path.GetTempPath(), "aq-w21-missing-" + Guid.NewGuid().ToString("N"));
        var req1 = DiagnosticReadRequest.Create("startup.json", 4096);
        var req2 = DiagnosticReadRequest.Create("health.json", 4096);
        var op = new NoopDiagnosticOperation();

        var root = service.PrepareExistingDiagnosticReadRoot(missingDir, req1, req2, op);
        Assert.Same(root.FirstAttempt, root.Prepare(req1));
        Assert.Same(root.SecondAttempt, root.Prepare(req2));
        Assert.Throws<InvalidOperationException>(() => root.Prepare(DiagnosticReadRequest.Create("other.json", 4096)));

        var observation = root.ObserveRootOnce(CancellationToken.None);
        Assert.Equal(DiagnosticReadRootKind.Held, observation.Kind);
        await root.ReturnRootOnceAsync();
    }

    private sealed class NoopDiagnosticOperation : IOriginalDiagnosticReadOperation
    {
        public void RunOriginal(DiagnosticReadOriginalInvocation originalInvocation) =>
            throw new DirectoryNotFoundException("Intentional non-existent diagnostic root.");
    }
}

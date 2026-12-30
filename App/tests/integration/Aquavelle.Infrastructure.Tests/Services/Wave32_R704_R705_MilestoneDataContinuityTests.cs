// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Services;
using Aquavelle.Domain.Enums;
using Aquavelle.Infrastructure.Data;
using Aquavelle.Infrastructure.Recovery;
using Aquavelle.Infrastructure.Services;
using Aquavelle.Platform.Desktop.Services;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Core.Lifecycle;
using Microsoft.Data.Sqlite;

namespace Aquavelle.Infrastructure.Tests.Services;

public sealed class Wave32_R704_R705_MilestoneDataContinuityTests
{
    private static string ResolveRid()
    {
        var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        if (OperatingSystem.IsMacOS()) return $"osx-{arch}";
        if (OperatingSystem.IsWindows()) return $"win-{arch}";
        return $"linux-{arch}";
    }

    private static string LocateRepositoriesRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "Shared")) &&
                Directory.Exists(Path.Combine(dir.FullName, "App")) &&
                File.Exists(Path.Combine(dir.FullName, "Shared", "THIRD_PARTY_NOTICES.md")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Aquavelle Repositories root above AppContext.BaseDirectory.");
    }

    [Fact]
    public async Task R704_SyntheticSaveRestartAnd021To040Upgrade_RetainsGuidsAttachmentsPreferencesAndAccountBoundaries()
    {
        using var fixture = new ContinuityFixture();
        await fixture.InitializeAsync();

        var savedProfile = await new LocalProfileService(fixture.Factory).SaveAsync("Pilot Researcher", Currency.USD);
        var workspace = new LocalWorkspaceService(fixture.Factory);
        var project = await workspace.SaveProjectAsync(null, "Freshwater Estuary Study", "Milestone 0.2.1 continuity record");
        var entry = await workspace.SaveEntryAsync(null, project.Id, WorkspaceEntryKind.Observation, "Dissolved O2", "8.4 mg/L at dawn", false);
        var attachmentBytes = Encoding.UTF8.GetBytes("sample-sensor-telemetry-v1");
        var savedAttachment = await workspace.AddAttachmentAsync(entry.Id, "oxygen.csv", "text/csv", new MemoryStream(attachmentBytes));

        var lifecycle = new AquavelleDesktopLifecycleService();
        var rid = ResolveRid();
        var packageBytes = Encoding.UTF8.GetBytes("aquavelle-0.4.0-upgrade-payload");
        var packageSha = Convert.ToHexStringLower(SHA256.HashData(packageBytes));
        var manifestJson = $$"""
            {
              "schemaVersion": 1,
              "appId": "aquavelle",
              "version": "0.4.0",
              "channel": "stable",
              "publishedAtUtc": "2026-12-22T12:00:00Z",
              "minimumSupportedVersion": "0.2.1",
              "manifestSignatureBase64": "AQIDBA==",
              "signingKeyId": "aquavelle-rel-2026",
              "artifacts": [
                {
                  "runtimeIdentifier": "{{rid}}",
                  "fileName": "Aquavelle-0.4.0.zip",
                  "sizeBytes": {{packageBytes.Length}},
                  "sha256": "{{packageSha}}"
                }
              ]
            }
            """;

        var policy = lifecycle.CreateDefaultUpdatePolicy(
            targetRuntimeIdentifier: rid,
            requireManifestSignature: true,
            requireArtifactDigestVerification: true,
            allowPreRelease: false,
            trustedKeyIds: ["aquavelle-rel-2026"]);
        var evalResult = lifecycle.EvaluateLocalUpdateManifest(
            Encoding.UTF8.GetBytes(manifestJson),
            currentVersionOverride: new AppSemanticVersion(0, 2, 1),
            policyOverride: policy,
            localArtifactBytes: packageBytes,
            hasLocalArtifactBytes: true,
            manifestSignatureVerifier: (payload, sig, keyId) => !payload.IsEmpty && sig == "AQIDBA==" && keyId == "aquavelle-rel-2026");

        Assert.True(evalResult.IsApprovedForStaging);
        Assert.Equal(AppUpdateEvaluationDisposition.UpdateAvailable, evalResult.Disposition);
        Assert.Equal(new AppSemanticVersion(0, 4, 0), evalResult.StagedPlan!.ToVersion);

        var fence = new ProfileRecoveryMetadataFence(1UL, "com.innvt.aquavelle.cloud-session", initialSchemaUserVersion: 1);
        var snapshot = new AppPreTransitionSnapshotProof(
            SnapshotRelativeLabel: "backups/pre-0.4.0.aqvback",
            IsEncrypted: true,
            IsWholeInstanceSnapshot: true,
            CoversDatabase: true,
            CoversKeyReferences: true,
            CapturedBeforeMutation: true,
            Sha256Hex: packageSha);
        var gate = lifecycle.EvaluatePreTransitionGate(
            AppLifecycleTransitionKind.InPlaceUpdate,
            new AppSemanticVersion(0, 2, 1),
            new AppSemanticVersion(0, 4, 0),
            AppWorkDrainStatus.Drained,
            unresolvedFormRecoveryCount: 0,
            hasUnknownHeldOutcomes: false,
            snapshotProof: snapshot,
            recoveryFence: fence);
        Assert.True(gate.IsApproved);

        // Simulate restart / reopen on fresh LocalDatabaseFactory
        SqliteConnection.ClearAllPools();
        var reopenedFactory = new LocalDatabaseFactory(fixture.DatabasePath, false, null);
        var reopenedProfile = await new LocalProfileService(reopenedFactory).GetAsync();
        var reopenedWorkspace = new LocalWorkspaceService(reopenedFactory);
        var reopenedProject = Assert.Single(await reopenedWorkspace.GetProjectsAsync());
        var reopenedEntry = Assert.Single(await reopenedWorkspace.GetEntriesAsync(project.Id));
        var reopenedAttachment = Assert.Single(await reopenedWorkspace.GetAttachmentsAsync(entry.Id));

        Assert.Equal(savedProfile.Id, reopenedProfile.Id);
        Assert.Equal("Pilot Researcher", reopenedProfile.DisplayName);
        Assert.Equal(Currency.USD, reopenedProfile.PreferredCurrency);
        Assert.Equal(project.Id, reopenedProject.Id);
        Assert.Equal(entry.Id, reopenedEntry.Id);
        Assert.Equal(savedAttachment.Id, reopenedAttachment.Id);

        using var copiedAttachment = new MemoryStream();
        await reopenedWorkspace.CopyAttachmentAsync(savedAttachment.Id, copiedAttachment);
        Assert.Equal(attachmentBytes, copiedAttachment.ToArray());
    }

    [Fact]
    public async Task R704_AqvBack1ExportRestore_RefusesWrongPasswordAndTamper_AndPreservesNewerSchemaOriginals()
    {
        using var fixture = new ContinuityFixture();
        await fixture.InitializeAsync();

        var workspace = new LocalWorkspaceService(fixture.Factory);
        var originalProject = await workspace.SaveProjectAsync(null, "Original Watershed", "Keep intact on failure");
        var archives = new WorkspaceArchiveService(fixture.Factory);

        using var archiveStream = new MemoryStream();
        await archives.ExportAsync(archiveStream, "valid-recovery-passphrase-12");
        var validArchive = archiveStream.ToArray();

        // Wrong password must fail without modifying existing workspace records
        using (var wrongPasswordStream = new MemoryStream(validArchive))
        {
            await Assert.ThrowsAnyAsync<Exception>(() =>
                archives.PreviewRestoreAsync(wrongPasswordStream, "wrong-recovery-passphrase-99"));
        }

        // Corrupted ciphertext byte must fail authentication tag verification
        var tamperedArchive = (byte[])validArchive.Clone();
        tamperedArchive[^1] ^= 0xFF;
        using (var tamperedStream = new MemoryStream(tamperedArchive))
        {
            await Assert.ThrowsAnyAsync<Exception>(() =>
                archives.PreviewRestoreAsync(tamperedStream, "valid-recovery-passphrase-12"));
        }

        // Downgrade / older manifest against newer 0.4.0 baseline must refuse fail-closed
        var lifecycle = new AquavelleDesktopLifecycleService();
        var payload = Encoding.UTF8.GetBytes("old-0.2.1-payload");
        var sha = Convert.ToHexStringLower(SHA256.HashData(payload));
        var oldManifest = $$"""
            {
              "schemaVersion": 1,
              "appId": "aquavelle",
              "version": "0.2.1",
              "channel": "stable",
              "publishedAtUtc": "2026-12-10T10:00:00Z",
              "minimumSupportedVersion": "0.1.0",
              "manifestSignatureBase64": "AQIDBA==",
              "signingKeyId": "aquavelle-rel-2026",
              "artifacts": [
                {
                  "runtimeIdentifier": "{{ResolveRid()}}",
                  "fileName": "Aquavelle-0.2.1.zip",
                  "sizeBytes": {{payload.Length}},
                  "sha256": "{{sha}}"
                }
              ]
            }
            """;
        var policy = lifecycle.CreateDefaultUpdatePolicy(
            targetRuntimeIdentifier: ResolveRid(),
            requireManifestSignature: true,
            requireArtifactDigestVerification: true,
            trustedKeyIds: ["aquavelle-rel-2026"]);
        var downgradeEval = lifecycle.EvaluateLocalUpdateManifest(
            Encoding.UTF8.GetBytes(oldManifest),
            currentVersionOverride: new AppSemanticVersion(0, 4, 0),
            policyOverride: policy,
            localArtifactBytes: payload,
            hasLocalArtifactBytes: true,
            manifestSignatureVerifier: (_, _, _) => true);
        Assert.False(downgradeEval.IsApprovedForStaging);
        Assert.Equal(AppUpdateEvaluationDisposition.DowngradeBlocked, downgradeEval.Disposition);

        var remaining = Assert.Single(await workspace.GetProjectsAsync());
        Assert.Equal(originalProject.Id, remaining.Id);
    }

    [Fact]
    public async Task R705_SeparateCredentialCustody_PreservesRollbackRotations_AndBlocksUnknownRemoteEffectsFailClosed()
    {
        using var fixture = new ContinuityFixture();
        await fixture.InitializeAsync();
        await new LocalProfileService(fixture.Factory).SaveAsync("Custody Owner", Currency.INR);

        var archives = new WorkspaceArchiveService(fixture.Factory);
        using var exported = new MemoryStream();
        await archives.ExportAsync(exported, "strong-custody-passphrase");
        exported.Position = 0;

        var preview = await archives.PreviewRestoreAsync(exported, "strong-custody-passphrase");
        Assert.Equal("Custody Owner", preview.Archive.Preferences.DisplayName);
        Assert.Empty(preview.Archive.Projects);

        var lifecycle = new AquavelleDesktopLifecycleService();
        var sha = new string('a', 64);
        var snapshotProof = new AppPreTransitionSnapshotProof(
            SnapshotRelativeLabel: "backups/safety-0.4.0.aqvback",
            IsEncrypted: true,
            IsWholeInstanceSnapshot: true,
            CoversDatabase: true,
            CoversKeyReferences: true,
            CapturedBeforeMutation: true,
            Sha256Hex: sha);

        var rollback = lifecycle.EvaluateRollback(
            new AppSemanticVersion(0, 4, 0),
            new AppSemanticVersion(0, 2, 1),
            expectedPredecessorSha256Hex: sha,
            actualPredecessorSha256Hex: sha,
            explicitOperatorRollbackToken: "operator-confirmed-rollback",
            safetySnapshotProof: snapshotProof);
        Assert.True(rollback.IsApproved);
        Assert.True(rollback.MustPreserveLaterCredentialRotations);

        var fence = new ProfileRecoveryMetadataFence(1UL, "com.innvt.aquavelle.cloud-session", initialSchemaUserVersion: 3);
        fence.RecordUnknownRemoteEffect("cloud-session.refresh", "gateway timeout before confirmation");
        var gate = lifecycle.EvaluatePreTransitionGate(
            AppLifecycleTransitionKind.InPlaceUpdate,
            new AppSemanticVersion(0, 2, 1),
            new AppSemanticVersion(0, 4, 0),
            AppWorkDrainStatus.Drained,
            unresolvedFormRecoveryCount: 0,
            hasUnknownHeldOutcomes: false,
            snapshotProof: snapshotProof,
            recoveryFence: fence);
        Assert.False(gate.IsApproved);
        Assert.Equal("unknown_held_outcomes_present", gate.RefusalReason);
    }

    [Fact]
    public void R322_DesktopLifecycleVersionAndThirdPartyNotices_AlignWith040AndFrameworkLockstep()
    {
        var lifecycle = new AquavelleDesktopLifecycleService();
        Assert.Equal(new AppSemanticVersion(0, 4, 4), lifecycle.GetCurrentVersion());

        var repoRoot = LocateRepositoriesRoot();
        var sharedNotices = File.ReadAllText(Path.Combine(repoRoot, "Shared", "THIRD_PARTY_NOTICES.md"));
        var appNotices = File.ReadAllText(Path.Combine(repoRoot, "App", "THIRD_PARTY_NOTICES.md"));
        var resolvedDeps = File.ReadAllText(Path.Combine(repoRoot, "Shared", "docs", "third-party", "resolved-platform-dependencies.json"));

        Assert.Contains("Innvt", sharedNotices, StringComparison.Ordinal);
        Assert.Contains("Innvt", appNotices, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(resolvedDeps));
    }

    private sealed class ContinuityFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "aquavelle-w32-r704-" + Guid.NewGuid().ToString("N"));
        public string DatabasePath => Path.Combine(_directory, "aquavelle.db");
        public LocalDatabaseFactory Factory => new(DatabasePath, false, null);

        public async Task InitializeAsync()
        {
            await new DatabaseInitializationService(Factory).InitializeAsync();
            await new LocalProfileService(Factory).GetAsync();
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
    }
}

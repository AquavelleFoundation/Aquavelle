// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Aquavelle.Application.Services;
using Aquavelle.Domain.Enums;
using Aquavelle.Infrastructure.Data;
using Aquavelle.Infrastructure.Recovery;
using Aquavelle.Infrastructure.Services;
using Aquavelle.UI.Features.Onboarding;
using Innvt.Framework.Contracts.Crypto;
using Microsoft.Data.Sqlite;
#if !INNVT_FRAMEWORK_OPENSOURCE
using Innvt.Framework.Abstractions.Onboarding;
using Innvt.Framework.Core.Onboarding;
#else
using Innvt.Framework.Contracts.Onboarding;
#endif

namespace Aquavelle.Infrastructure.Tests.Recovery;

public sealed class Wave33ConfiguredPqcBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "Aquavelle-w33-pqc-e2e-" + Guid.NewGuid().ToString("N"));

    public Wave33ConfiguredPqcBackupTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task Coordinator_ExportPqcBackupToConfiguredDestination_SealsInnvtke1AndMlDsa87_And_Restores()
    {
        var sourceDbPath = Path.Combine(_root, "source", "aquavelle.db");
        Directory.CreateDirectory(Path.GetDirectoryName(sourceDbPath)!);
        var sourceFactory = new LocalDatabaseFactory(sourceDbPath, false, null);
        await new DatabaseInitializationService(sourceFactory).InitializeAsync();
        await new LocalProfileService(sourceFactory).SaveAsync("Field Keeper", Currency.INR);

        var workspace = new LocalWorkspaceService(sourceFactory);
        var project = await workspace.SaveProjectAsync(null, "Wave 33 Estuary", "Configured destination seal");
        await workspace.SaveEntryAsync(null, project.Id, WorkspaceEntryKind.Task, "DO Sensor Check", "8.6 mg/L steady", false);

        var archives = new WorkspaceArchiveService(sourceFactory, new BouncyCastlePqcCryptoProvider());
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_root, "w33-e2e-pqc");
        var customRoot = Path.Combine(_root, "cloud-mirror-folder");
        Directory.CreateDirectory(customRoot);

        var coordinator = new AquavelleOnboardingCoordinator(identity, archives);
#if !INNVT_FRAMEWORK_OPENSOURCE
        coordinator.CompleteOnboarding(InnvtBackupProvider.CustomFolder, customRoot, InnvtBackupCadence.Weekly);
#else
        coordinator.CompleteOnboarding(InnvtContractBackupProvider.CustomFolder, customRoot, InnvtContractBackupCadence.Weekly);
#endif

        var result = await coordinator.ExportPqcBackupToConfiguredDestinationAsync();
        Assert.True(File.Exists(result.BackupFilePath));
        Assert.True(File.Exists(result.ManifestFilePath));
        Assert.Equal(128, result.EnvelopeSha512Hex.Length);
        Assert.Equal(96, result.SignerFingerprintSha384Hex.Length);

        using (var bundleJson = JsonDocument.Parse(await File.ReadAllTextAsync(result.BackupFilePath)))
        {
            var fileDigest = bundleJson.RootElement.EnumerateObject()
                .First(p => string.Equals(p.Name, "envelopeSha512Hex", StringComparison.OrdinalIgnoreCase))
                .Value.GetString();
            Assert.Equal(result.EnvelopeSha512Hex, fileDigest);
        }

        var manifestJson = await File.ReadAllTextAsync(result.ManifestFilePath);
#if !INNVT_FRAMEWORK_OPENSOURCE
        Assert.True(InnvtBackupLocationResolver.TryParseManifestJson(manifestJson, out var manifest));
        Assert.NotNull(manifest);
        Assert.Equal("com.innvt.aquavelle", manifest!.ApplicationId);
        Assert.Equal(InnvtBackupProvider.CustomFolder, manifest.Provider);
        Assert.Equal(InnvtBackupCadence.Weekly, manifest.Cadence);
#else
        using var parsedDoc = JsonDocument.Parse(manifestJson);
        Assert.Equal("com.innvt.aquavelle", parsedDoc.RootElement.GetProperty("applicationId").GetString());
#endif

        await using var bundleStream = File.OpenRead(result.BackupFilePath);
        var preview = await archives.TryPreviewPqcBackupAsync(
            bundleStream,
            result.RecipientMlKem1024PrivateKey,
            result.SignerMlDsa87PublicKey);
        Assert.True(preview.Succeeded, preview.ErrorMessage);
        Assert.NotNull(preview.Preview);
        Assert.Equal(1, preview.Preview!.ProjectCount);
        Assert.Equal(1, preview.Preview.EntryCount);

        var targetDbPath = Path.Combine(_root, "target", "aquavelle.db");
        Directory.CreateDirectory(Path.GetDirectoryName(targetDbPath)!);
        var targetFactory = new LocalDatabaseFactory(targetDbPath, false, null);
        await new DatabaseInitializationService(targetFactory).InitializeAsync();
        await new LocalProfileService(targetFactory).GetAsync();

        var restoreResult = await new WorkspaceArchiveService(targetFactory).RestoreAsync(preview.Preview, restorePreferences: true);
        Assert.Equal(1, restoreResult.ProjectCount);
        Assert.Equal(1, restoreResult.EntryCount);

        var restoredProjects = await new LocalWorkspaceService(targetFactory).GetProjectsAsync();
        var restored = Assert.Single(restoredProjects);
        Assert.Equal(project.Title, restored.Title);
    }
}

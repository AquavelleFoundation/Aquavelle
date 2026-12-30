// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Domain.Enums;
using Aquavelle.Infrastructure.Data;
using Aquavelle.Infrastructure.Recovery;
using Aquavelle.Infrastructure.Services;
using Innvt.Framework.Contracts.Crypto;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Aquavelle.Infrastructure.Tests.Recovery;

public sealed class PqcWorkspaceBackupTests
{
    [Fact]
    public async Task PqcBackup_SealsInnvtk1AndMlDsa87_RoundTripsWorkspaceAndTimestamps()
    {
        using var sourceFixture = new Fixture();
        await sourceFixture.InitializeAsync();
        await new LocalProfileService(sourceFixture.Factory).SaveAsync("PQC Owner", Currency.INR);

        var workspace = new LocalWorkspaceService(sourceFixture.Factory);
        var project = await workspace.SaveProjectAsync(null, "CNSA 2.0 Estuary", "Post-quantum sealed logbook");
        var entry = await workspace.SaveEntryAsync(null, project.Id, WorkspaceEntryKind.Task, "Verify biofilter flow", "8.4 mg/L dissolved oxygen", true);
        var attachmentBytes = new byte[] { 10, 20, 30, 40, 50 };
        var attachment = await workspace.AddAttachmentAsync(entry.Id, "probe.bin", "application/octet-stream", new MemoryStream(attachmentBytes));

        var archives = new WorkspaceArchiveService(sourceFixture.Factory, new BouncyCastlePqcCryptoProvider());
        var kemKeys = archives.GenerateBackupEncryptionKeyPair();
        var signKeys = archives.GenerateBackupSigningKeyPair();

        using var stream = new MemoryStream();
        await archives.ExportPqcBackupStreamAsync(stream, kemKeys.PublicKey, signKeys.PublicKey, signKeys.PrivateKey, "aqv-pqc-backup-01");
        var rawJson = stream.ToArray();
        Assert.DoesNotContain("Post-quantum sealed logbook", Encoding.UTF8.GetString(rawJson));

        var bundle = await archives.ExportPqcBackupAsync(kemKeys.PublicKey, signKeys.PublicKey, signKeys.PrivateKey, "aqv-pqc-backup-02");
        Assert.Equal("aquavelle.pqc-backup.v1", bundle.Schema);
        Assert.Equal("com.innvt.aquavelle", bundle.AppId);
        Assert.Equal("ML-KEM-1024", bundle.KemAlgorithm);
        Assert.Equal("INNVTKE1", bundle.EnvelopeMagic);
        Assert.Equal("ML-DSA-87", bundle.SignatureAlgorithm);
        Assert.Equal("aquavelle-backup-v1", bundle.SignatureContext);
        Assert.Equal(96, bundle.SignerPublicKeyFingerprintSha384Hex.Length);
        Assert.Equal(128, bundle.EnvelopeSha512Hex.Length);

        var rawEnvelope = Convert.FromBase64String(bundle.EnvelopeBase64);
        Assert.StartsWith("INNVTKE1", Encoding.ASCII.GetString(rawEnvelope, 0, 8), StringComparison.Ordinal);

        stream.Position = 0;
        var previewResult = await archives.TryPreviewPqcBackupAsync(stream, kemKeys.PrivateKey, signKeys.PublicKey);
        Assert.True(previewResult.Succeeded, previewResult.ErrorMessage);
        Assert.NotNull(previewResult.Preview);
        Assert.Equal(1, previewResult.Preview.ProjectCount);
        Assert.Equal(1, previewResult.Preview.EntryCount);

        using var restoreFixture = new Fixture();
        await restoreFixture.InitializeAsync();
        var targetArchives = new WorkspaceArchiveService(restoreFixture.Factory);
        var restoreResult = await targetArchives.RestoreAsync(previewResult.Preview, restorePreferences: true);
        Assert.Equal(1, restoreResult.ProjectCount);
        Assert.Equal(1, restoreResult.EntryCount);
        Assert.True(restoreResult.PreferencesRestored);

        var restoredProfile = await new LocalProfileService(restoreFixture.Factory).GetAsync();
        Assert.Equal("PQC Owner", restoredProfile.DisplayName);
        Assert.Equal(Currency.INR, restoredProfile.PreferredCurrency);

        var restoredWorkspace = new LocalWorkspaceService(restoreFixture.Factory);
        var restoredProject = Assert.Single(await restoredWorkspace.GetProjectsAsync());
        Assert.Equal(project.Title, restoredProject.Title);
        Assert.Equal(project.CreatedAtUtc.Ticks, restoredProject.CreatedAtUtc.Ticks);
        var restoredEntry = Assert.Single(await restoredWorkspace.GetEntriesAsync(restoredProject.Id));
        Assert.Equal(entry.Body, restoredEntry.Body);
        var restoredAttachment = Assert.Single(await restoredWorkspace.GetAttachmentsAsync(restoredEntry.Id));
        using var savedAttachment = new MemoryStream();
        await restoredWorkspace.CopyAttachmentAsync(restoredAttachment.Id, savedAttachment);
        Assert.Equal(attachmentBytes, savedAttachment.ToArray());
        Assert.Equal(attachment.FileName, restoredAttachment.FileName);
    }

    [Fact]
    public async Task PqcBackup_RejectsEveryTamperVectorAndWrongKeyFailClosed()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        var workspace = new LocalWorkspaceService(fixture.Factory);
        await workspace.SaveProjectAsync(null, "Tamper Guard", "Sensitive telemetry");

        var archives = new WorkspaceArchiveService(fixture.Factory, new BouncyCastlePqcCryptoProvider());
        var kemKeys = archives.GenerateBackupEncryptionKeyPair();
        var wrongKemKeys = archives.GenerateBackupEncryptionKeyPair();
        var signKeys = archives.GenerateBackupSigningKeyPair();
        var rogueSignKeys = archives.GenerateBackupSigningKeyPair();

        var bundle = await archives.ExportPqcBackupAsync(kemKeys.PublicKey, signKeys.PublicKey, signKeys.PrivateKey, "tamper-test-01");
        var provider = new BouncyCastlePqcCryptoProvider();

        // 1. Flip 1 bit in INNVTKE1 ciphertext without updating SHA-512
        var tamperedEnvelope = Convert.FromBase64String(bundle.EnvelopeBase64);
        tamperedEnvelope[^1] ^= 0x01;
        var hashMismatch = archives.TryPreviewPqcBackupBundle(
            bundle with { EnvelopeBase64 = Convert.ToBase64String(tamperedEnvelope) },
            kemKeys.PrivateKey,
            signKeys.PublicKey);
        Assert.False(hashMismatch.Succeeded);
        Assert.Equal("envelope_hash_mismatch", hashMismatch.ErrorCode);

        // 2. Flip 1 bit in INNVTKE1 ciphertext + update SHA-512 -> rejected at ML-DSA-87 verification before decrypt
        var updatedSha = Convert.ToHexStringLower(provider.HashSha512(tamperedEnvelope));
        var sigFailCiphertext = archives.TryPreviewPqcBackupBundle(
            bundle with { EnvelopeBase64 = Convert.ToBase64String(tamperedEnvelope), EnvelopeSha512Hex = updatedSha },
            kemKeys.PrivateKey,
            signKeys.PublicKey);
        Assert.False(sigFailCiphertext.Succeeded);
        Assert.Equal("signature_verification_failed", sigFailCiphertext.ErrorCode);

        // 3. Flip 1 bit in ML-DSA-87 signature -> rejected before decrypt
        var tamperedSignature = Convert.FromBase64String(bundle.SignatureBase64);
        tamperedSignature[^1] ^= 0x01;
        var sigFailBit = archives.TryPreviewPqcBackupBundle(
            bundle with { SignatureBase64 = Convert.ToBase64String(tamperedSignature) },
            kemKeys.PrivateKey,
            signKeys.PublicKey);
        Assert.False(sigFailBit.Succeeded);
        Assert.Equal("signature_verification_failed", sigFailBit.ErrorCode);

        // 4. Metadata tamper (BackupId or CreatedAtUtc) -> rejected by AAD/signature verification
        var metadataTamperId = archives.TryPreviewPqcBackupBundle(
            bundle with { BackupId = "tampered-id" },
            kemKeys.PrivateKey,
            signKeys.PublicKey);
        Assert.False(metadataTamperId.Succeeded);
        Assert.Equal("signature_verification_failed", metadataTamperId.ErrorCode);

        var metadataTamperTime = archives.TryPreviewPqcBackupBundle(
            bundle with { CreatedAtUtc = bundle.CreatedAtUtc.AddSeconds(1) },
            kemKeys.PrivateKey,
            signKeys.PublicKey);
        Assert.False(metadataTamperTime.Succeeded);
        Assert.Equal("signature_verification_failed", metadataTamperTime.ErrorCode);

        // 5. Wrong expected signer public key -> fails closed on fingerprint mismatch
        var wrongSigner = archives.TryPreviewPqcBackupBundle(bundle, kemKeys.PrivateKey, rogueSignKeys.PublicKey);
        Assert.False(wrongSigner.Succeeded);
        Assert.Equal("signer_fingerprint_mismatch", wrongSigner.ErrorCode);

        // 6. Rogue signer signs tampered ciphertext with rogue key -> expected signer still rejects
        var rogueSigned = await archives.ExportPqcBackupAsync(kemKeys.PublicKey, rogueSignKeys.PublicKey, rogueSignKeys.PrivateKey, "rogue-01");
        var rogueRejected = archives.TryPreviewPqcBackupBundle(rogueSigned, kemKeys.PrivateKey, signKeys.PublicKey);
        Assert.False(rogueRejected.Succeeded);
        Assert.Equal("signer_fingerprint_mismatch", rogueRejected.ErrorCode);

        // 7. Wrong ML-KEM-1024 recipient private key -> fails closed at INNVTKE1 decapsulation
        var wrongKem = archives.TryPreviewPqcBackupBundle(bundle, wrongKemKeys.PrivateKey, signKeys.PublicKey);
        Assert.False(wrongKem.Succeeded);
        Assert.Equal("envelope_decryption_failed", wrongKem.ErrorCode);
    }

    [Fact]
    public async Task LegacyAqvBack1AndPqcStreams_CoexistAndRefuseCrossFormatInput()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await new LocalWorkspaceService(fixture.Factory).SaveProjectAsync(null, "Coexistence Check", "Dual format");

        var services = new ServiceCollection();
        services.AddInfrastructure(fixture.Path, useEncryption: false);
        await using var provider = services.BuildServiceProvider();

        var legacyService = provider.GetRequiredService<IWorkspaceArchiveService>();
        var pqcService = provider.GetRequiredService<IPqcWorkspaceArchiveService>();
        Assert.Same(legacyService, pqcService);

        using var legacyStream = new MemoryStream();
        await legacyService.ExportAsync(legacyStream, "valid-legacy-password-12");
        legacyStream.Position = 0;

        var legacyPreview = await legacyService.PreviewRestoreAsync(legacyStream, "valid-legacy-password-12");
        Assert.Equal(1, legacyPreview.ProjectCount);

        var kemKeys = pqcService.GenerateBackupEncryptionKeyPair();
        var signKeys = pqcService.GenerateBackupSigningKeyPair();
        legacyStream.Position = 0;
        var crossFormat = await pqcService.TryPreviewPqcBackupAsync(legacyStream, kemKeys.PrivateKey, signKeys.PublicKey);
        Assert.False(crossFormat.Succeeded);
        Assert.Equal("malformed_bundle", crossFormat.ErrorCode);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Aquavelle-pqc-backup-tests", Guid.NewGuid().ToString("N"));
        public string Path => System.IO.Path.Combine(_directory, "aquavelle.db");
        public LocalDatabaseFactory Factory => new(Path, false, null);

        public async Task InitializeAsync()
        {
            await new DatabaseInitializationService(Factory).InitializeAsync();
            await new LocalProfileService(Factory).GetAsync();
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, true);
        }
    }
}

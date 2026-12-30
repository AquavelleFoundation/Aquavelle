// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Innvt.Framework.Contracts.Crypto;

namespace Aquavelle.Infrastructure.Recovery;

/// <summary>
/// NSA CNSA 2.0 hybrid KEM + ML-DSA-87 codec for portable Aquavelle workspace backups.
/// Seals plaintext <see cref="WorkspaceArchive"/> JSON in <c>INNVTKE1</c> (<c>ML-KEM-1024 + HKDF-SHA-512 + AES-256-GCM</c>),
/// signs the canonical AAD + ciphertext transcript with FIPS 204 <c>ML-DSA-87</c> (<c>"aquavelle-backup-v1"</c>),
/// and enforces strict verify-before-decrypt with memory zeroization on restore preview.
/// </summary>
internal sealed class PqcWorkspaceBackupCodec
{
    internal const string BackupSchema = "aquavelle.pqc-backup.v1";
    internal const string ApplicationId = "com.innvt.aquavelle";
    internal const string SigningContext = "aquavelle-backup-v1";
    internal const string HybridEnvelopeMagic = "INNVTKE1";
    internal const string KemAlgorithmName = "ML-KEM-1024";
    internal const string SignatureAlgorithmName = "ML-DSA-87";
    internal const int MaximumBundleBytes = 48 * 1024 * 1024;

    private static readonly byte[] MagicBytes = "INNVTKE1"u8.ToArray();
    private static readonly byte[] SigningContextBytes = Encoding.UTF8.GetBytes(SigningContext);

    private readonly IPqcCryptoProvider _crypto;

    internal PqcWorkspaceBackupCodec(IPqcCryptoProvider? cryptoProvider = null)
    {
        _crypto = cryptoProvider ?? new BouncyCastlePqcCryptoProvider(preferNativeNet10: true);
    }

    internal (byte[] PublicKey, byte[] PrivateKey) GenerateEncryptionKeyPair() =>
        _crypto.GenerateMlKem1024KeyPair();

    internal (byte[] PublicKey, byte[] PrivateKey) GenerateSigningKeyPair() =>
        _crypto.GenerateSigningKeyPair(InnvtPqcSignatureAlgorithm.MlDsa87);

    internal PqcWorkspaceBackupBundle SealWorkspaceArchive(
        WorkspaceArchive archive,
        ReadOnlySpan<byte> recipientMlKem1024PublicKey,
        ReadOnlySpan<byte> signerMlDsa87PublicKey,
        ReadOnlySpan<byte> signerMlDsa87PrivateKey,
        string? backupId = null)
    {
        WorkspaceArchiveService.ValidateArchive(archive);
        if (recipientMlKem1024PublicKey.Length != InnvtPqcConstants.MlKem1024PublicKeyBytes)
            throw new ArgumentException($"ML-KEM-1024 public key must be {InnvtPqcConstants.MlKem1024PublicKeyBytes} bytes.", nameof(recipientMlKem1024PublicKey));
        if (signerMlDsa87PublicKey.Length != InnvtPqcConstants.MlDsa87PublicKeyBytes)
            throw new ArgumentException($"ML-DSA-87 public key must be {InnvtPqcConstants.MlDsa87PublicKeyBytes} bytes.", nameof(signerMlDsa87PublicKey));

        var resolvedBackupId = string.IsNullOrWhiteSpace(backupId) ? Guid.NewGuid().ToString("N") : backupId.Trim();
        var utcTimestamp = archive.ExportedAtUtc.Kind == DateTimeKind.Utc
            ? archive.ExportedAtUtc
            : DateTime.SpecifyKind(archive.ExportedAtUtc.ToUniversalTime(), DateTimeKind.Utc);
        var createdAtUtc = new DateTimeOffset(utcTimestamp, TimeSpan.Zero);

        var plaintext = JsonSerializer.SerializeToUtf8Bytes(archive, WorkspaceArchiveJsonContext.Default.WorkspaceArchive);
        try
        {
            if (plaintext.Length > WorkspaceArchiveService.MaximumPayloadBytes)
                throw new InvalidDataException("This workspace is too large for a portable archive. No local data was changed.");

            var aad = BuildAssociatedData(BackupSchema, ApplicationId, resolvedBackupId, createdAtUtc);
            var envelope = _crypto.SealHybridEnvelope(recipientMlKem1024PublicKey, plaintext, aad);
            var envelopeSha512 = _crypto.HashSha512(envelope);
            var signingTranscript = BuildSigningTranscript(aad, envelope);
            var signature = _crypto.Sign(
                InnvtPqcSignatureAlgorithm.MlDsa87,
                signerMlDsa87PrivateKey,
                signingTranscript,
                SigningContextBytes);
            var signerFingerprint = Convert.ToHexStringLower(_crypto.HashSha384(signerMlDsa87PublicKey));

            return new PqcWorkspaceBackupBundle(
                Schema: BackupSchema,
                BackupId: resolvedBackupId,
                AppId: ApplicationId,
                CreatedAtUtc: createdAtUtc,
                KemAlgorithm: KemAlgorithmName,
                EnvelopeMagic: HybridEnvelopeMagic,
                SignatureAlgorithm: SignatureAlgorithmName,
                SignatureContext: SigningContext,
                SignerPublicKeyFingerprintSha384Hex: signerFingerprint,
                EnvelopeSha512Hex: Convert.ToHexStringLower(envelopeSha512),
                EnvelopeBase64: Convert.ToBase64String(envelope),
                SignatureBase64: Convert.ToBase64String(signature));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    internal PqcWorkspaceBackupPreviewResult TryOpenWorkspaceArchive(
        PqcWorkspaceBackupBundle bundle,
        ReadOnlySpan<byte> recipientMlKem1024PrivateKey,
        ReadOnlySpan<byte> expectedSignerMlDsa87PublicKey)
    {
        if (bundle is null)
            return PqcWorkspaceBackupPreviewResult.Fail("invalid_bundle", "Backup bundle is null.");
        if (!string.Equals(bundle.Schema, BackupSchema, StringComparison.Ordinal))
            return PqcWorkspaceBackupPreviewResult.Fail("unsupported_schema", $"Unsupported backup schema '{bundle.Schema}'.");
        if (!string.Equals(bundle.AppId, ApplicationId, StringComparison.Ordinal))
            return PqcWorkspaceBackupPreviewResult.Fail("app_id_mismatch", $"Backup AppId '{bundle.AppId}' does not match '{ApplicationId}'.");
        if (string.IsNullOrWhiteSpace(bundle.BackupId))
            return PqcWorkspaceBackupPreviewResult.Fail("invalid_backup_id", "BackupId must be non-empty.");
        if (!string.Equals(bundle.EnvelopeMagic, HybridEnvelopeMagic, StringComparison.Ordinal) ||
            !string.Equals(bundle.KemAlgorithm, KemAlgorithmName, StringComparison.Ordinal))
            return PqcWorkspaceBackupPreviewResult.Fail("unsupported_envelope", "Backup bundle does not declare INNVTKE1 / ML-KEM-1024.");
        if (!string.Equals(bundle.SignatureAlgorithm, SignatureAlgorithmName, StringComparison.Ordinal) ||
            !string.Equals(bundle.SignatureContext, SigningContext, StringComparison.Ordinal))
            return PqcWorkspaceBackupPreviewResult.Fail("unsupported_signature", "Backup bundle does not declare ML-DSA-87 with context 'aquavelle-backup-v1'.");
        if (expectedSignerMlDsa87PublicKey.Length != InnvtPqcConstants.MlDsa87PublicKeyBytes)
            return PqcWorkspaceBackupPreviewResult.Fail("invalid_signer_key", "Expected signer ML-DSA-87 public key length is invalid.");

        byte[] envelopeBytes;
        byte[] signatureBytes;
        byte[] expectedEnvelopeSha512;
        byte[] declaredSignerFingerprint;
        try
        {
            envelopeBytes = Convert.FromBase64String(bundle.EnvelopeBase64);
            signatureBytes = Convert.FromBase64String(bundle.SignatureBase64);
            expectedEnvelopeSha512 = Convert.FromHexString(bundle.EnvelopeSha512Hex);
            declaredSignerFingerprint = Convert.FromHexString(bundle.SignerPublicKeyFingerprintSha384Hex);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentNullException)
        {
            return PqcWorkspaceBackupPreviewResult.Fail("malformed_encoding", "Backup envelope, signature, or digest encoding is invalid.");
        }

        if (envelopeBytes.Length < InnvtPqcConstants.HybridEnvelopeHeaderBytes ||
            !envelopeBytes.AsSpan(0, MagicBytes.Length).SequenceEqual(MagicBytes))
            return PqcWorkspaceBackupPreviewResult.Fail("invalid_magic", "Encrypted backup envelope missing INNVTKE1 magic header.");

        if (signatureBytes.Length != InnvtPqcConstants.MlDsa87SignatureBytes)
            return PqcWorkspaceBackupPreviewResult.Fail("invalid_signature_length", "ML-DSA-87 signature length is invalid.");

        // 1. Constant-time SHA-384 signer public key fingerprint check BEFORE verification
        var actualSignerFingerprint = _crypto.HashSha384(expectedSignerMlDsa87PublicKey);
        if (actualSignerFingerprint.Length != declaredSignerFingerprint.Length ||
            !CryptographicOperations.FixedTimeEquals(actualSignerFingerprint, declaredSignerFingerprint))
            return PqcWorkspaceBackupPreviewResult.Fail("signer_fingerprint_mismatch", "Backup signer public key fingerprint does not match expected signer.");

        // 2. Constant-time SHA-512 ciphertext envelope integrity check
        var actualEnvelopeSha512 = _crypto.HashSha512(envelopeBytes);
        if (actualEnvelopeSha512.Length != expectedEnvelopeSha512.Length ||
            !CryptographicOperations.FixedTimeEquals(actualEnvelopeSha512, expectedEnvelopeSha512))
            return PqcWorkspaceBackupPreviewResult.Fail("envelope_hash_mismatch", "Encrypted backup SHA-512 integrity check failed.");

        // 3. Verify-before-decrypt under FIPS 204 ML-DSA-87 with context "aquavelle-backup-v1"
        var aad = BuildAssociatedData(bundle.Schema, bundle.AppId, bundle.BackupId, bundle.CreatedAtUtc);
        var signingTranscript = BuildSigningTranscript(aad, envelopeBytes);
        if (!_crypto.Verify(
                InnvtPqcSignatureAlgorithm.MlDsa87,
                expectedSignerMlDsa87PublicKey,
                signingTranscript,
                signatureBytes,
                SigningContextBytes))
            return PqcWorkspaceBackupPreviewResult.Fail("signature_verification_failed", "ML-DSA-87 backup signature verification failed.");

        // 4. Decapsulate ML-KEM-1024 + HKDF-SHA-512 + AES-256-GCM decrypt
        if (!_crypto.TryOpenHybridEnvelope(recipientMlKem1024PrivateKey, envelopeBytes, aad, out var plaintext))
            return PqcWorkspaceBackupPreviewResult.Fail("envelope_decryption_failed", "INNVTKE1 hybrid envelope decryption failed.");

        try
        {
            var archive = JsonSerializer.Deserialize(plaintext, WorkspaceArchiveJsonContext.Default.WorkspaceArchive);
            if (archive is null)
                return PqcWorkspaceBackupPreviewResult.Fail("payload_corrupt", "Decrypted backup archive payload is empty.");

            WorkspaceArchiveService.ValidateArchive(archive);
            var archiveUtc = new DateTimeOffset(
                archive.ExportedAtUtc.Kind == DateTimeKind.Utc
                    ? archive.ExportedAtUtc
                    : DateTime.SpecifyKind(archive.ExportedAtUtc.ToUniversalTime(), DateTimeKind.Utc),
                TimeSpan.Zero);
            if (archiveUtc != bundle.CreatedAtUtc.ToUniversalTime())
                return PqcWorkspaceBackupPreviewResult.Fail("payload_binding_mismatch", "Decrypted payload metadata does not match signed envelope metadata.");

            return PqcWorkspaceBackupPreviewResult.Success(new WorkspaceRestorePreview(archive, archive.Projects.Count, archive.Entries.Count));
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException)
        {
            return PqcWorkspaceBackupPreviewResult.Fail("payload_corrupt", "Decrypted backup payload is malformed or invalid.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static byte[] BuildAssociatedData(string schema, string appId, string backupId, DateTimeOffset createdAtUtc)
    {
        var timestamp = createdAtUtc.ToUniversalTime().ToString("O");
        var s = Encoding.UTF8.GetBytes(schema);
        var a = Encoding.UTF8.GetBytes(appId);
        var b = Encoding.UTF8.GetBytes(backupId);
        var t = Encoding.UTF8.GetBytes(timestamp);
        var aad = new byte[16 + s.Length + a.Length + b.Length + t.Length];
        var offset = 0;
        WriteLengthPrefixed(aad, ref offset, s);
        WriteLengthPrefixed(aad, ref offset, a);
        WriteLengthPrefixed(aad, ref offset, b);
        WriteLengthPrefixed(aad, ref offset, t);
        return aad;
    }

    private static byte[] BuildSigningTranscript(byte[] aad, byte[] envelope)
    {
        var transcript = new byte[SigningContextBytes.Length + 1 + 8 + aad.Length + envelope.Length];
        var offset = 0;
        SigningContextBytes.CopyTo(transcript.AsSpan(offset));
        offset += SigningContextBytes.Length;
        transcript[offset++] = 0;
        WriteLengthPrefixed(transcript, ref offset, aad);
        WriteLengthPrefixed(transcript, ref offset, envelope);
        return transcript;
    }

    private static void WriteLengthPrefixed(byte[] destination, ref int offset, byte[] data)
    {
        BinaryPrimitives.WriteInt32BigEndian(destination.AsSpan(offset, 4), data.Length);
        offset += 4;
        data.CopyTo(destination.AsSpan(offset));
        offset += data.Length;
    }
}

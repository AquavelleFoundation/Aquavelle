// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Infrastructure.Identity;
using Android.Content;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using System.Security.Cryptography;
using System.Text;
using CipherMode = Javax.Crypto.CipherMode;
using SecureStorageRequestText = Innvt.Framework.Abstractions.Security.SecureStorageRequestText;

namespace Aquavelle.Platform.Android.Services;

public sealed class AndroidSecureStorageService(Context context) : ISecureStorageService
{
    private const string KeyAlias = "com.innvt.aquavelle.secure-storage.v1";
    private const int NonceLength = 12;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly ProtectedCredentialEnvelopeWriter _envelopeWriter = new();
    private readonly ProtectedCredentialEnvelopeReader _envelopeReader = new();

    public async Task<string?> GetAsync(string key)
    {
        ValidateKey(key);
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var path = GetPath(key);
            var envelope = await _envelopeReader.ReadAsync(path).ConfigureAwait(false);
            if (envelope is null)
                return null;
            if (envelope.Length < 1 + NonceLength + 16 || envelope[0] != 1)
                throw new LocalStorageException(Aquavelle.UI.Localization.AppText.Get("ui.native.the.saved.device.key.is.damaged.your.local.data.has.been.kept"));

            using var wrappingKey = GetWrappingKey(create: false);
            using var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
            using var parameters = new GCMParameterSpec(128, envelope[1..(1 + NonceLength)]);
            cipher.Init(CipherMode.DecryptMode, wrappingKey, parameters);
            cipher.UpdateAAD(SecureStorageRequestText.EncodeUtf8(key));
            var plaintext = cipher.DoFinal(envelope[(1 + NonceLength)..])!;
            try { return Encoding.UTF8.GetString(plaintext); }
            finally { CryptographicOperations.ZeroMemory(plaintext); }
        }
        finally { Gate.Release(); }
    }

    public async Task SetAsync(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        ValidateKey(key);
        SecureStorageRequestText.GetUtf8ByteCount(value);
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var path = GetPath(key);
            // A missing wrapping key must not replace the key for an existing secret.
            using var wrappingKey = GetWrappingKey(create: !_envelopeReader.ObservePresenceInPreparedDirectory(path));
            using var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
            cipher.Init(CipherMode.EncryptMode, wrappingKey);
            cipher.UpdateAAD(SecureStorageRequestText.EncodeUtf8(key));
            var plaintext = SecureStorageRequestText.EncodeUtf8(value);
            byte[] ciphertext;
            try { ciphertext = cipher.DoFinal(plaintext)!; }
            finally { CryptographicOperations.ZeroMemory(plaintext); }

            var nonce = cipher.GetIV()!;
            if (nonce.Length != NonceLength)
                throw new LocalStorageException(Aquavelle.UI.Localization.AppText.Get("ui.native.the.device.returned.an.unsupported.secure.storage.format"));
            var envelope = new byte[1 + NonceLength + ciphertext.Length];
            envelope[0] = 1;
            nonce.CopyTo(envelope, 1);
            ciphertext.CopyTo(envelope, 1 + NonceLength);

            var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await _envelopeWriter.WriteAsync(temporaryPath, path, envelope).ConfigureAwait(false);
        }
        finally { Gate.Release(); }
    }

    public async Task<bool> RemoveAsync(string key)
    {
        ValidateKey(key);
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var path = GetPath(key);
            return _envelopeReader.RemoveExisting(path);
        }
        finally { Gate.Release(); }
    }

    private static void ValidateKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        SecureStorageRequestText.GetUtf8ByteCount(key);
    }

    private string GetPath(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var directory = context.NoBackupFilesDir?.AbsolutePath
            ?? throw new LocalStorageException(Aquavelle.UI.Localization.AppText.Get("ui.native.private.device.storage.is.unavailable"));
        directory = Path.Combine(directory, "aquavelle-secrets");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, Convert.ToHexString(SHA256.HashData(SecureStorageRequestText.EncodeUtf8(key))) + ".bin");
    }

    private static IKey GetWrappingKey(bool create)
    {
        using var store = KeyStore.GetInstance("AndroidKeyStore")!;
        store.Load(null);
        var existing = store.GetKey(KeyAlias, null);
        if (existing is not null)
            return existing;
        if (!create)
            throw new LocalStorageException(Aquavelle.UI.Localization.AppText.Get("ui.native.the.original.device.key.is.unavailable.your.local.data.has.been.kept"));

        using var builder = new KeyGenParameterSpec.Builder(KeyAlias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt);
        using var specification = builder.SetBlockModes([KeyProperties.BlockModeGcm!])!
            .SetEncryptionPaddings([KeyProperties.EncryptionPaddingNone!])!
            .SetKeySize(256)!.Build();
        using var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes!, "AndroidKeyStore")!;
        generator.Init(specification!);
        return generator.GenerateKey()!;
    }
}

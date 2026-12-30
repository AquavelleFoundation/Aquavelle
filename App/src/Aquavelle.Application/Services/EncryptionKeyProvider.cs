// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces.Platform;
using System.Security.Cryptography;

namespace Aquavelle.Application.Services;

public sealed class EncryptionKeyProvider(ISecureStorageService secureStorage)
{
    private const string KeyName = "aquavelle.db.key";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _key;

    public async Task<string> GetOrCreateAsync(bool databaseExists, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_key is not null)
                return _key;

            var existing = await secureStorage.GetAsync(KeyName).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(existing))
                return _key = existing;

            // Only an absent stored value permits first-use key creation; preserve a present blank value.
            if (existing is not null || databaseExists)
                throw new LocalStorageException("The key for your existing local data is unavailable. Your data has been kept. Restore the original device key before trying again.");

            ct.ThrowIfCancellationRequested();
            var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            await secureStorage.SetAsync(KeyName, key).ConfigureAwait(false);
            var persisted = await secureStorage.GetAsync(KeyName).ConfigureAwait(false);
            if (!string.Equals(key, persisted, StringComparison.Ordinal))
                throw new LocalStorageException("The device could not safely save the key for local data. Try again after unlocking the device.");

            return _key = key;
        }
        finally
        {
            _gate.Release();
        }
    }
}

// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;

namespace Aquavelle.Application.Tests.Services;

public sealed class EncryptionKeyProviderTests
{
    [Fact]
    public async Task ConcurrentCallersAndNewProviderReusePersistedKey()
    {
        var storage = new MemoryStorage();
        var provider = new EncryptionKeyProvider(storage);
        var keys = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => provider.GetOrCreateAsync(databaseExists: false)));

        Assert.All(keys, key => Assert.Equal(keys[0], key));
        Assert.Equal(32, Convert.FromBase64String(keys[0]).Length);
        Assert.Equal(1, storage.Writes);
        Assert.Equal(keys[0], await new EncryptionKeyProvider(storage).GetOrCreateAsync(databaseExists: true));
    }

    [Fact]
    public async Task ExistingDatabaseWithoutKeyRefusesReplacement()
    {
        var storage = new MemoryStorage();
        await Assert.ThrowsAsync<LocalStorageException>(() => new EncryptionKeyProvider(storage).GetOrCreateAsync(databaseExists: true));
        Assert.Equal(0, storage.Writes);
    }

    [Fact]
    public async Task UnpersistedKeyIsNotReturned()
    {
        var storage = new MemoryStorage { IgnoreWrites = true };
        await Assert.ThrowsAsync<LocalStorageException>(() => new EncryptionKeyProvider(storage).GetOrCreateAsync(databaseExists: false));
        Assert.Equal(1, storage.Writes);
    }

    [Fact]
    public async Task HistoricalKeyIsPreservedWithoutChangingItsFormat()
    {
        var storage = new MemoryStorage();
        await storage.SetAsync("aquavelle.db.key", "historical-key-format");
        Assert.Equal("historical-key-format", await new EncryptionKeyProvider(storage).GetOrCreateAsync(databaseExists: true));
        Assert.Equal(1, storage.Writes);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("", true)]
    [InlineData(" ", false)]
    [InlineData(" ", true)]
    [InlineData("\t\r\n", false)]
    [InlineData("\t\r\n", true)]
    public async Task PresentBlankKeyIsPreservedWithoutProvisioningOrCachingAReplacement(string blank, bool databaseExists)
    {
        var storage = new MemoryStorage();
        await storage.SetAsync("aquavelle.db.key", blank);
        var seededWrites = storage.Writes;
        var provider = new EncryptionKeyProvider(storage);

        var original = provider.GetOrCreateAsync(databaseExists);
        await Assert.ThrowsAsync<LocalStorageException>(() => original);

        Assert.Equal(blank, await storage.GetAsync("aquavelle.db.key"));
        Assert.Equal(seededWrites, storage.Writes);
        Assert.Equal(0, storage.Removes);

        // Only this explicit fixture-owned repair changes storage. A later caller
        // must reuse it through the released gate, not a cached/generated replacement.
        const string restored = "explicitly-restored-historical-key-format";
        await storage.SetAsync("aquavelle.db.key", restored);
        var repairedWrites = storage.Writes;
        var following = provider.GetOrCreateAsync(databaseExists: true);

        Assert.Equal(restored, await following);
        Assert.Equal(restored, await storage.GetAsync("aquavelle.db.key"));
        Assert.Equal(repairedWrites, storage.Writes);
        Assert.Equal(0, storage.Removes);
    }

    private sealed class MemoryStorage : ISecureStorageService
    {
        private string? _value;
        public bool IgnoreWrites { get; init; }
        public int Writes { get; private set; }
        public int Removes { get; private set; }
        public async Task<string?> GetAsync(string key) { await Task.Yield(); return _value; }
        public async Task SetAsync(string key, string value)
        {
            await Task.Yield();
            Writes++;
            if (!IgnoreWrites) _value = value;
        }
        public Task<bool> RemoveAsync(string key) { Removes++; var existed = _value is not null; _value = null; return Task.FromResult(existed); }
    }
}

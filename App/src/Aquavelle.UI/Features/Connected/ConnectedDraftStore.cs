// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json.Nodes;
using Aquavelle.Application.Interfaces.Platform;

namespace Aquavelle.UI.Features.Connected;

/// <summary>Private device drafts, isolated by gateway/account/profile. No local workspace records are copied here.</summary>
public sealed class ConnectedDraftStore
{
    private readonly ISecureStorageService secureStorage;
    private readonly string directory;
    private readonly WriteFiles _files;
    private readonly DraftDirectory _draftDirectory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, byte[]> _cachedKeys = new(StringComparer.Ordinal);
    private const int MaximumBytes = 2 * 1024 * 1024;
    private DraftWriteReceipt? _heldCleanup;
    internal DraftWriteReceipt? LastWriteReceipt { get; private set; }

    public ConnectedDraftStore(ISecureStorageService secureStorage, string directory)
        : this(secureStorage, directory, WriteFiles.Default) { }

    internal ConnectedDraftStore(ISecureStorageService secureStorage, string directory, WriteFiles files)
        : this(secureStorage, directory, files, DraftDirectory.Default) { }

    internal ConnectedDraftStore(ISecureStorageService secureStorage, string directory, WriteFiles files, DraftDirectory draftDirectory)
    {
        this.secureStorage = secureStorage; this.directory = directory;
        ArgumentNullException.ThrowIfNull(files); _files = files;
        ArgumentNullException.ThrowIfNull(draftDirectory); _draftDirectory = draftDirectory;
    }
    public static string AccountPartition(string gateway, Guid account) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(gateway + "\n" + account.ToString("D"))));
    private static string FileName(string gateway, Guid account, Guid profile, string feature) => AccountPartition(gateway, account) + "-"
        + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(profile.ToString("D") + "\n" + feature))) + ".draft";

    public Task WriteAsync(string gateway, Guid account, Guid profile, string feature, JsonObject draft, CancellationToken ct) =>
        WriteCoreAsync(gateway, account, profile, feature, draft, allowColdKeyStorageAccess: true, ct);

    internal Task WriteForShutdownAsync(string gateway, Guid account, Guid profile, string feature, JsonObject draft, CancellationToken ct) =>
        WriteCoreAsync(gateway, account, profile, feature, draft, allowColdKeyStorageAccess: false, ct);

    private async Task WriteCoreAsync(string gateway, Guid account, Guid profile, string feature, JsonObject draft, bool allowColdKeyStorageAccess, CancellationToken ct)
    {
        var plain = Encoding.UTF8.GetBytes(draft.ToJsonString());
        if (plain.Length > MaximumBytes) { CryptographicOperations.ZeroMemory(plain); throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.device.draft.exceeds.its.size.limit.save.it.explicitly.to.the.gateway")); }
        byte[]? key = null; var entered = false;
        try
        {
            await _gate.WaitAsync(ct); entered = true;
            ThrowIfCleanupHeld();
            key = await GetKeyAsync(gateway, account, allowColdKeyStorageAccess, ct, allowColdKeyStorageAccess);
            if (key is null)
            {
                if (!allowColdKeyStorageAccess)
                    return;
                throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.private.draft.storage.is.unavailable"));
            }
            var nonce = RandomNumberGenerator.GetBytes(12); var tag = new byte[16]; var cipher = new byte[plain.Length];
            var name = FileName(gateway, account, profile, feature);
            var path = Path.Combine(directory, name);
            // An unexpected key or a newer private draft must not replace existing recoverable bytes.
            if (File.Exists(path))
            {
                var existing = await ReadEnvelopeAsync(path, ct); var previous = new byte[existing.Length - 28];
                try
                {
                    using (var prior = new AesGcm(key, 16)) prior.Decrypt(existing.AsSpan(0, 12), existing.AsSpan(28), existing.AsSpan(12, 16), previous, Encoding.UTF8.GetBytes(name));
                    var payload = JsonNode.Parse(previous) as JsonObject ?? throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.existing.private.draft.is.invalid.and.has.been.kept"));
                    var maxVersion = feature is "grove" or "community" ? 3 : 1;
                    if (payload["version"] is { } version && (version.GetValue<int>() < 1 || version.GetValue<int>() > maxVersion))
                        throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.update.aquavelle.before.replacing.this.private.draft.its.existing.bytes.have.been.kept"));
                }
                finally { CryptographicOperations.ZeroMemory(previous); }
            }
            using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, cipher, tag, Encoding.UTF8.GetBytes(name));
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(directory);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var receipt = new DraftWriteReceipt(temporary, path);
            LastWriteReceipt = receipt; // Original owner before returned Task or failure.
            try
            {
                receipt.WriteEntered = true;
                var actual = _files.WriteAllBytesAsync(temporary, nonce.Concat(tag).Concat(cipher).ToArray(), ct);
                receipt.ActualWriteTask = actual; receipt.WriteTaskReturned = true;
                await actual;
                ct.ThrowIfCancellationRequested(); _files.Move(temporary, path, true);
                receipt.MoveReturned = true; // Known File.Move return, not durability/native retirement.
            }
            catch (Exception bodyFailure)
            {
                receipt.BodyFailure = bodyFailure; // FIRST before cleanup and optional aggregation.
                DeleteTemporaryOnce(receipt);
                throw; // Sole body failure keeps its identity, stack and cancellation disposition.
            }
            DeleteTemporaryOnce(receipt);
        }
        finally { if (key is not null) CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); if (entered) _gate.Release(); }
    }

    private void ThrowIfCleanupHeld()
    {
        if (_heldCleanup is { } held)
            ExceptionDispatchInfo.Capture(held.CleanupCarrier ?? held.FirstFailure!).Throw();
    }

    private void DeleteTemporaryOnce(DraftWriteReceipt receipt)
    {
        try
        {
            // This original unique path has one cleanup attempt. File.Exists(false)
            // can hide a conflict or lookup failure; only the delete's return is known.
            receipt.DeleteAttempted = true;
            _files.Delete(receipt.TemporaryPath);
            receipt.DeleteReturned = true; // File.Delete also returns for a missing file.
        }
        catch (Exception cleanupFailure)
        {
            receipt.CleanupFailure = cleanupFailure;
            _heldCleanup = receipt; // Retain original Task/errors/path even if carrier allocation fails.
            var carrier = new DraftWriteCleanupException(receipt);
            receipt.CleanupCarrier = carrier;
            throw carrier;
        }
    }

    // Narrow original File call seam; no read, enumeration, native or recovery controller.
    internal sealed class WriteFiles(Func<string, byte[], CancellationToken, Task> write,
        Action<string, string, bool> move, Action<string> delete)
    {
        internal static readonly WriteFiles Default = new(File.WriteAllBytesAsync, File.Move, File.Delete);
        internal Task WriteAllBytesAsync(string path, byte[] bytes, CancellationToken ct) => write(path, bytes, ct);
        internal void Move(string source, string destination, bool overwrite) => move(source, destination, overwrite);
        internal void Delete(string path) => delete(path);
    }

    // Only these original directory calls. Errors propagate before key Set/Remove or purge deletion.
    internal sealed class DraftDirectory(Action<string> prepare, Func<string, string, string[]> enumerate)
    {
        internal static readonly DraftDirectory Default = new(path => Directory.CreateDirectory(path), Directory.GetFiles);
        internal string[] PrepareAndEnumerate(string path, string pattern)
        {
            prepare(path); // Also prepares an empty directory for a missing-directory purge.
            return enumerate(path, pattern); // Eager completion before any destructive step.
        }
    }

    // Sensitive local observations only. No plaintext/key is copied into this receipt.
    internal sealed class DraftWriteReceipt(string temporaryPath, string destinationPath)
    {
        internal string TemporaryPath { get; } = temporaryPath;
        internal string DestinationPath { get; } = destinationPath;
        internal bool WriteEntered { get; set; }
        internal bool WriteTaskReturned { get; set; }
        internal Task? ActualWriteTask { get; set; }
        internal bool MoveReturned { get; set; }
        internal bool DeleteAttempted { get; set; }
        internal bool DeleteReturned { get; set; }
        internal Exception? BodyFailure { get; set; }
        internal Exception? CleanupFailure { get; set; }
        internal Exception? FirstFailure => BodyFailure ?? CleanupFailure;
        internal DraftWriteCleanupException? CleanupCarrier { get; set; }
    }

    internal sealed class DraftWriteCleanupException : AggregateException
    {
        internal DraftWriteCleanupException(DraftWriteReceipt receipt)
            : base("The original connected-draft temporary cleanup did not complete.",
                receipt.BodyFailure is { } body
                    ? new Exception[] { body, receipt.CleanupFailure! }
                    : new Exception[] { receipt.CleanupFailure! }) => Receipt = receipt;
        internal DraftWriteReceipt Receipt { get; }
        internal Exception? BodyFailure => Receipt.BodyFailure;
        internal Exception CleanupFailure => Receipt.CleanupFailure!;
    }
    public async Task<JsonObject?> ReadAsync(string gateway, Guid account, Guid profile, string feature, CancellationToken ct)
    {
        await _gate.WaitAsync(ct); byte[]? key = null; byte[]? plain = null;
        try
        {
            var name = FileName(gateway, account, profile, feature); var path = Path.Combine(directory, name);
            if (!File.Exists(path)) return null;
            key = await GetKeyAsync(gateway, account, false, ct);
            if (key is null) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.private.draft.key.is.unavailable.the.existing.draft.has.been.retained"));
            var envelope = await ReadEnvelopeAsync(path, ct); plain = new byte[envelope.Length - 28];
            using (var aes = new AesGcm(key, 16)) aes.Decrypt(envelope.AsSpan(0, 12), envelope.AsSpan(28), envelope.AsSpan(12, 16), plain, Encoding.UTF8.GetBytes(name));
            return JsonNode.Parse(plain) as JsonObject ?? throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.private.draft.is.invalid"));
        }
        finally { if (key is not null) CryptographicOperations.ZeroMemory(key); if (plain is not null) CryptographicOperations.ZeroMemory(plain); _gate.Release(); }
    }
    public async Task ClearAccountAsync(string gateway, Guid account, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            ThrowIfCleanupHeld();
            ct.ThrowIfCancellationRequested();
            var prefix = AccountPartition(gateway, account);
            foreach (var file in _draftDirectory.PrepareAndEnumerate(directory, prefix + "-*.draft")) File.Delete(file);
            EvictCachedKeyLocked("cloud-drafts.v1." + prefix);
            await secureStorage.RemoveAsync("cloud-drafts.v1." + prefix);
        }
        finally { _gate.Release(); }
    }
    private void CacheKeyLocked(string name, byte[] key)
    {
        if (_cachedKeys.TryGetValue(name, out var existing))
            CryptographicOperations.ZeroMemory(existing);
        _cachedKeys[name] = (byte[])key.Clone();
    }
    private void EvictCachedKeyLocked(string name)
    {
        if (_cachedKeys.Remove(name, out var existing))
            CryptographicOperations.ZeroMemory(existing);
    }
    private async Task<byte[]?> GetKeyAsync(string gateway, Guid account, bool create, CancellationToken ct, bool allowColdKeyStorageAccess = true)
    {
        var name = "cloud-drafts.v1." + AccountPartition(gateway, account);
        if (!allowColdKeyStorageAccess)
            return _cachedKeys.TryGetValue(name, out var cached) ? (byte[])cached.Clone() : null;
        var value = await secureStorage.GetAsync(name);
        if (value is not null) { var key = Convert.FromBase64String(value); if (key.Length != 32) { CryptographicOperations.ZeroMemory(key); throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.private.draft.key.is.invalid")); } CacheKeyLocked(name, key); return key; }
        EvictCachedKeyLocked(name);
        if (!create) return null;
        ct.ThrowIfCancellationRequested();
        var prefix = AccountPartition(gateway, account);
        if (_draftDirectory.PrepareAndEnumerate(directory, prefix + "-*.draft").Length != 0)
            throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.original.private.draft.key.is.unavailable.existing.encrypted.drafts.have.been.kept"));
        var fresh = RandomNumberGenerator.GetBytes(32);
        try
        {
            await secureStorage.SetAsync(name, Convert.ToBase64String(fresh));
            var persisted = await secureStorage.GetAsync(name);
            if (persisted != Convert.ToBase64String(fresh)) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.device.could.not.confirm.its.private.draft.key.no.draft.was.written"));
            CacheKeyLocked(name, fresh);
            return fresh;
        }
        catch { CryptographicOperations.ZeroMemory(fresh); throw; }
    }
    private static async Task<byte[]> ReadEnvelopeAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        if (stream.Length is < 28 or > MaximumBytes + 28) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.private.draft.file.is.invalid.it.has.been.retained"));
        using var bounded = new MemoryStream(); var buffer = new byte[8192];
        while (await stream.ReadAsync(buffer, ct) is var read && read > 0)
        { if (bounded.Length + read > MaximumBytes + 28) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.private.draft.exceeds.its.size.limit.and.has.been.kept")); bounded.Write(buffer, 0, read); }
        if (bounded.Length < 28) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.private.draft.is.truncated.and.has.been.kept"));
        return bounded.ToArray();
    }
}

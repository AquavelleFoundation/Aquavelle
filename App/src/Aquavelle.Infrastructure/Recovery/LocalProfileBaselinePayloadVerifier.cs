// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;

namespace Aquavelle.Infrastructure.Recovery;

/// <summary>Checks supplied payload bytes separately from metadata serialization.</summary>
/// <remarks>
/// Streams remain caller-owned and are consumed from their supplied starting position;
/// this component never seeks, opens or disposes them. No database-sized copy is allocated.
/// The caller supplies original consistency, native/recovery/key ownership and retains
/// actual operations even after cancellation. A successful byte comparison establishes
/// neither complete capture, safe absence, encryption/schema validity nor any admission.
/// </remarks>
public static class LocalProfileBaselinePayloadVerifier
{
    private const int BufferBytes = 64 * 1024;

    public static async Task VerifyAsync(LocalProfileBaselineManifest manifest,
        IReadOnlyDictionary<string, Stream> payloads, long maximumTotalPayloadBytes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(payloads);
        ct.ThrowIfCancellationRequested();
        LocalProfileBaselineManifestCodec.Validate(manifest, maximumTotalPayloadBytes);
        // Snapshot exact ordinal paths AND receiver references before the first await.
        // Later changes to a caller dictionary cannot replace a pending payload receiver.
        var originalStreams = new Dictionary<string, Stream>(StringComparer.Ordinal);
        foreach (var pair in payloads)
        {
            if (originalStreams.Count == LocalProfileBaselineManifestCodec.MaximumEntries
                || pair.Key is null || pair.Value is null || !originalStreams.TryAdd(pair.Key, pair.Value)) throw Invalid();
        }
        var present = manifest.Entries.Where(entry => entry.Presence == LocalProfileBaselinePresence.Present).ToArray();
        if (originalStreams.Count != present.Length) throw Invalid();
        foreach (var entry in present)
        {
            if (!originalStreams.TryGetValue(entry.RelativePath, out var stream) || !stream.CanRead) throw Invalid();
            var length = entry.ByteLength!.Value;
            if (length > PayloadCap(entry.RelativePath)
                || entry.RelativePath.StartsWith(LocalProfileBaselineManifestCodec.DraftPrefix, StringComparison.Ordinal) && length < 28) throw Invalid();
        }

        var buffer = new byte[BufferBytes];
        try
        {
            foreach (var entry in present)
            {
                var stream = originalStreams[entry.RelativePath];
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long consumed = 0;
                var length = entry.ByteLength!.Value;
                while (consumed < length)
                {
                    ct.ThrowIfCancellationRequested();
                    var requested = (int)Math.Min(BufferBytes, length - consumed);
                    var read = await stream.ReadAsync(buffer.AsMemory(0, requested), ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if (read <= 0 || read > requested) throw Invalid();
                    hash.AppendData(buffer, 0, read);
                    consumed += read;
                }
                // One bounded probe byte per present row detects an overlong payload;
                // it is not accepted content or permission to continue past its length/cap.
                ct.ThrowIfCancellationRequested();
                var extra = await stream.ReadAsync(buffer.AsMemory(0, 1), ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (extra != 0 || Convert.ToHexStringLower(hash.GetHashAndReset()) != entry.Sha256) throw Invalid();
            }
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    private static long PayloadCap(string path) => path switch
    {
        "language.json" or "gateway.json" => 8192,
        "presentation.json" => 4096,
        "language.json.aqpack.json" => 48L * 1024 * 1024,
        "aquavelle.db" => long.MaxValue, // The caller's required total limit supplies the DB budget.
        _ => 2L * 1024 * 1024 + 28
    };
    private static InvalidDataException Invalid() => new("The supplied baseline payload roster, length or digest does not match its bounded metadata.");
}

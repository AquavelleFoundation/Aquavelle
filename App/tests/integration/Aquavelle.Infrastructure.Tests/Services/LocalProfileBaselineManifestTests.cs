// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Aquavelle.Infrastructure.Recovery;

namespace Aquavelle.Infrastructure.Tests.Services;

/// <summary>Synthetic metadata and caller-owned streams only; no capture, schema or recovery authority.</summary>
public sealed class LocalProfileBaselineManifestTests
{
    private const string Service = "com.innvt.aquavelle.cloud-session";
    private static readonly string Account = new('a', 64);
    private static readonly string Context = new('b', 64);
    private static readonly string Draft = $"connected-drafts/{Account}-{Context}.draft";
    private static readonly string EmptyHash = Hash([]);

    [Fact]
    public async Task RoundTripPreservesFiveSlotsDraftAssociationAndVerifiesSuppliedBytes()
    {
        byte[] database = [1, 2, 3, 4];
        var envelope = Enumerable.Range(0, 35).Select(i => (byte)i).ToArray();
        var entries = EmptyEntries();
        entries[0] = Present("aquavelle.db", database);
        entries.Add(Present(Draft, envelope));
        LocalProfileBaselineKeyReference[] references =
            [new(Service, "aquavelle.db.key"), new(Service, $"cloud-drafts.v1.{Account}")];
        var captured = LocalProfileBaselineManifestCodec.Create(entries, references, 100);
        var bytes = LocalProfileBaselineManifestCodec.Serialize(captured, 100);
        var parsed = LocalProfileBaselineManifestCodec.Parse(bytes, 100);
        var db = new SyntheticStream(database);
        var draft = new SyntheticStream(envelope);

        await LocalProfileBaselinePayloadVerifier.VerifyAsync(parsed,
            new Dictionary<string, Stream> { ["aquavelle.db"] = db, [Draft] = draft }, 100);

        Assert.Equal(captured.Entries.ToArray(), parsed.Entries.ToArray());
        Assert.Equal(references, parsed.KeyReferences.ToArray());
        Assert.Equal(bytes, LocalProfileBaselineManifestCodec.Serialize(parsed, 100));
        Assert.Equal(database.Length, db.Consumed);
        Assert.Equal(envelope.Length, draft.Consumed);
        AssertCallerOwnership(db, draft);
    }

    [Fact]
    public void CapturesImmutableCollectionsAndParsedMetadataBeforeCallerMutation()
    {
        var entries = EmptyEntries().ToArray();
        LocalProfileBaselineKeyReference[] references = [new(Service, "aquavelle.db.key")];
        var captured = LocalProfileBaselineManifestCodec.Create(entries, references, 1);
        var encoded = LocalProfileBaselineManifestCodec.Serialize(captured, 1);
        var parsed = LocalProfileBaselineManifestCodec.Parse(encoded, 1);
        entries[0] = Present("aquavelle.db", [9]);
        references[0] = new("changed", "aquavelle.db.key");
        Array.Fill(encoded, (byte)0);

        Assert.Equal(LocalProfileBaselinePresence.Absent, captured.Entries[0].Presence);
        Assert.Equal(Service, captured.KeyReferences[0].Service);
        Assert.Equal(captured.Entries.ToArray(), parsed.Entries.ToArray());
        Assert.Equal(captured.KeyReferences.ToArray(), parsed.KeyReferences.ToArray());
        Assert.Throws<NotSupportedException>(() =>
            ((IList<LocalProfileBaselineEntry>)captured.Entries)[0] = entries[0]);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<LocalProfileBaselineKeyReference>)captured.KeyReferences)[0] = references[0]);
    }

    [Theory]
    [InlineData("duplicate-root")]
    [InlineData("duplicate-entry")]
    [InlineData("duplicate-key")]
    [InlineData("unknown-root")]
    [InlineData("unknown-entry")]
    [InlineData("unknown-key")]
    [InlineData("missing-root")]
    [InlineData("wrong-format")]
    [InlineData("unknown-version")]
    [InlineData("fractional-version")]
    [InlineData("null-path")]
    [InlineData("null-service")]
    [InlineData("unknown-presence")]
    [InlineData("overflow-length")]
    [InlineData("non-array")]
    public void ParseRefusesAmbiguousUnknownOrMalformedMetadata(string scenario)
    {
        var source = Encoding.UTF8.GetString(LocalProfileBaselineManifestCodec.Serialize(
            LocalProfileBaselineManifestCodec.Create(EmptyEntries(), [new(Service, "aquavelle.db.key")], 1), 1));
        if (scenario == "duplicate-root") source = source.Replace("\"version\":1", "\"version\":1,\"version\":1", StringComparison.Ordinal);
        else if (scenario == "duplicate-entry") source = source.Replace("\"relativePath\":\"aquavelle.db\"", "\"relativePath\":\"aquavelle.db\",\"relativePath\":\"aquavelle.db\"", StringComparison.Ordinal);
        else if (scenario == "duplicate-key") source = source.Replace($"\"service\":\"{Service}\"", $"\"service\":\"{Service}\",\"service\":\"{Service}\"", StringComparison.Ordinal);
        else
        {
            var root = JsonNode.Parse(source)!.AsObject();
            var entry = root["entries"]![0]!.AsObject();
            var reference = root["keyReferences"]![0]!.AsObject();
            switch (scenario)
            {
                case "unknown-root": root["nativeAuthority"] = true; break;
                case "unknown-entry": entry["payload"] = "secret"; break;
                case "unknown-key": reference["value"] = "secret"; break;
                case "missing-root": root.Remove("version"); break;
                case "wrong-format": root["format"] = "Other"; break;
                case "unknown-version": root["version"] = 2; break;
                case "fractional-version": root["version"] = 1.5; break;
                case "null-path": entry["relativePath"] = null; break;
                case "null-service": reference["service"] = null; break;
                case "unknown-presence": entry["presence"] = "observedEmpty"; break;
                case "overflow-length": entry["byteLength"] = JsonNode.Parse("9223372036854775808"); break;
                case "non-array": root["entries"] = new JsonObject(); break;
                default: throw new ArgumentException(scenario);
            }
            source = root.ToJsonString();
        }
        Assert.Throws<InvalidDataException>(() => LocalProfileBaselineManifestCodec.Parse(Encoding.UTF8.GetBytes(source), 1));
    }

    [Theory]
    [InlineData("missing-slot")]
    [InlineData("duplicate-slot")]
    [InlineData("absolute")]
    [InlineData("traversal")]
    [InlineData("backslash")]
    [InlineData("case-alias")]
    [InlineData("provider")]
    [InlineData("session")]
    [InlineData("draft-uppercase")]
    [InlineData("draft-short")]
    [InlineData("present-null-length")]
    [InlineData("present-null-hash")]
    [InlineData("negative-length")]
    [InlineData("uppercase-hash")]
    [InlineData("short-hash")]
    [InlineData("absent-length")]
    [InlineData("absent-hash")]
    [InlineData("unknown-enum")]
    public void CreateRefusesInvalidRosterPresencePathsOrFacts(string scenario)
    {
        var entries = EmptyEntries();
        switch (scenario)
        {
            case "missing-slot": entries.RemoveAt(0); break;
            case "duplicate-slot": entries.Add(entries[0]); break;
            case "absolute": entries.Add(Absent("/aquavelle.db")); break;
            case "traversal": entries.Add(Absent("connected-drafts/../aquavelle.db")); break;
            case "backslash": entries.Add(Absent("connected-drafts\\payload.draft")); break;
            case "case-alias": entries.Add(Absent("Aquavelle.db")); break;
            case "provider": entries.Add(Absent("cloud-credentials/key.dpapi")); break;
            case "session": entries.Add(Absent("cloud-session.json")); break;
            case "draft-uppercase": entries.Add(Absent(Draft.Replace(Account, Account.ToUpperInvariant(), StringComparison.Ordinal))); break;
            case "draft-short": entries.Add(Absent("connected-drafts/a-b.draft")); break;
            case "present-null-length": entries[0] = new("aquavelle.db", LocalProfileBaselinePresence.Present, null, EmptyHash); break;
            case "present-null-hash": entries[0] = new("aquavelle.db", LocalProfileBaselinePresence.Present, 0, null); break;
            case "negative-length": entries[0] = new("aquavelle.db", LocalProfileBaselinePresence.Present, -1, EmptyHash); break;
            case "uppercase-hash": entries[0] = new("aquavelle.db", LocalProfileBaselinePresence.Present, 0, EmptyHash.ToUpperInvariant()); break;
            case "short-hash": entries[0] = new("aquavelle.db", LocalProfileBaselinePresence.Present, 0, "123"); break;
            case "absent-length": entries[0] = new("aquavelle.db", LocalProfileBaselinePresence.Absent, 0, null); break;
            case "absent-hash": entries[0] = new("aquavelle.db", LocalProfileBaselinePresence.Absent, null, EmptyHash); break;
            case "unknown-enum": entries[0] = new("aquavelle.db", (LocalProfileBaselinePresence)42, null, null); break;
            default: throw new ArgumentException(scenario);
        }
        Assert.Throws<InvalidDataException>(() => LocalProfileBaselineManifestCodec.Create(entries, [], 1));
    }

    [Theory]
    [InlineData("missing-draft-key")]
    [InlineData("wrong-account")]
    [InlineData("duplicate-name")]
    [InlineData("session-name")]
    [InlineData("uppercase-account")]
    [InlineData("service-too-long")]
    [InlineData("service-path")]
    [InlineData("service-empty")]
    public void KeepsExactDraftAccountKeyAssociationAndOnlyKeyReferences(string scenario)
    {
        var entries = EmptyEntries();
        entries.Add(Present(Draft, new byte[28]));
        var references = new List<LocalProfileBaselineKeyReference> { new(Service, $"cloud-drafts.v1.{Account}") };
        switch (scenario)
        {
            case "missing-draft-key": references.Clear(); break;
            case "wrong-account": references[0] = new(Service, $"cloud-drafts.v1.{Context}"); break;
            case "duplicate-name": references.Add(new("other.service", references[0].Name)); break;
            case "session-name": references.Add(new(Service, "cloud.access.token")); break;
            case "uppercase-account": references[0] = new(Service, $"cloud-drafts.v1.{Account.ToUpperInvariant()}"); break;
            case "service-too-long": references[0] = new(new string('s', 129), references[0].Name); break;
            case "service-path": references[0] = new("../provider", references[0].Name); break;
            case "service-empty": references[0] = new("", references[0].Name); break;
            default: throw new ArgumentException(scenario);
        }
        Assert.Throws<InvalidDataException>(() => LocalProfileBaselineManifestCodec.Create(entries, references, 28));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public async Task EveryEntryPointRequiresCallersPositiveTotalBudget(long maximum)
    {
        var valid = LocalProfileBaselineManifestCodec.Create(EmptyEntries(), [], 1);
        var metadata = LocalProfileBaselineManifestCodec.Serialize(valid, 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => LocalProfileBaselineManifestCodec.Create(EmptyEntries(), [], maximum));
        Assert.Throws<ArgumentOutOfRangeException>(() => LocalProfileBaselineManifestCodec.Parse(metadata, maximum));
        Assert.Throws<ArgumentOutOfRangeException>(() => LocalProfileBaselineManifestCodec.Serialize(valid, maximum));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            LocalProfileBaselinePayloadVerifier.VerifyAsync(valid, new Dictionary<string, Stream>(), maximum));
    }

    [Fact]
    public void SupportsLongMetadataLengthsAndRejectsOverflowWithoutAllocatingPayload()
    {
        var entries = EmptyEntries();
        entries[0] = new("aquavelle.db", LocalProfileBaselinePresence.Present, long.MaxValue, EmptyHash);
        var manifest = LocalProfileBaselineManifestCodec.Create(entries, [], long.MaxValue);
        var parsed = LocalProfileBaselineManifestCodec.Parse(
            LocalProfileBaselineManifestCodec.Serialize(manifest, long.MaxValue), long.MaxValue);
        Assert.Equal(long.MaxValue, parsed.Entries[0].ByteLength);
        entries[1] = Present("language.json", [1]);
        Assert.Throws<InvalidDataException>(() => LocalProfileBaselineManifestCodec.Create(entries, [], long.MaxValue));
        Assert.Throws<InvalidDataException>(() => LocalProfileBaselineManifestCodec.Serialize(manifest, long.MaxValue - 1));
    }

    [Fact]
    public void BoundsDraftAndKeyRostersBeforeAcceptingAdditionalRows()
    {
        var entries = EmptyEntries();
        var references = new List<LocalProfileBaselineKeyReference> { new(Service, "aquavelle.db.key") };
        for (var i = 0; i < 4096; i++)
        {
            var account = i.ToString("x64");
            entries.Add(Absent($"connected-drafts/{account}-{Context}.draft"));
            references.Add(new(Service, $"cloud-drafts.v1.{account}"));
        }
        var accepted = LocalProfileBaselineManifestCodec.Create(entries, references, 1);
        Assert.Equal(4101, accepted.Entries.Count);
        Assert.Equal(4097, accepted.KeyReferences.Count);
        entries.Add(Absent($"connected-drafts/{4096.ToString("x64")}-{Context}.draft"));
        Assert.Throws<InvalidDataException>(() => LocalProfileBaselineManifestCodec.Create(entries, references, 1));
        entries.RemoveAt(entries.Count - 1);
        references.Add(new(Service, $"cloud-drafts.v1.{4096.ToString("x64")}"));
        Assert.Throws<InvalidDataException>(() => LocalProfileBaselineManifestCodec.Create(entries, references, 1));
    }

    [Fact]
    public void ParseBoundsUtf8BytesAndDepthWhileAcceptingExactLimit()
    {
        var compact = LocalProfileBaselineManifestCodec.Serialize(
            LocalProfileBaselineManifestCodec.Create(EmptyEntries(), [], 1), 1);
        var boundary = new byte[LocalProfileBaselineManifestCodec.MaximumMetadataBytes];
        Array.Fill(boundary, (byte)' ');
        compact.CopyTo(boundary, 0);
        Assert.Equal(5, LocalProfileBaselineManifestCodec.Parse(boundary, 1).Entries.Count);
        var tooLarge = new byte[boundary.Length + 1];
        Assert.Throws<InvalidDataException>(() => LocalProfileBaselineManifestCodec.Parse(tooLarge, 1));
        var deep = Encoding.UTF8.GetBytes(new string('[', 9) + "0" + new string(']', 9));
        Assert.Throws<InvalidDataException>(() => LocalProfileBaselineManifestCodec.Parse(deep, 1));
    }

    [Fact]
    public void SerializeRefusesMetadataBeyondByteLimitEvenForBoundedRosters()
    {
        var entries = EmptyEntries();
        var references = new List<LocalProfileBaselineKeyReference>();
        for (var i = 0; i < 4096; i++)
        {
            var account = i.ToString("x64");
            entries.Add(new($"connected-drafts/{account}-{Context}.draft", LocalProfileBaselinePresence.Present, 28, EmptyHash));
            references.Add(new(new string('s', 128), $"cloud-drafts.v1.{account}"));
        }
        var manifest = LocalProfileBaselineManifestCodec.Create(entries, references, 4096 * 28);
        Assert.Throws<InvalidDataException>(() => LocalProfileBaselineManifestCodec.Serialize(manifest, 4096 * 28));
    }

    [Theory]
    [InlineData("language.json", 8193L)]
    [InlineData("gateway.json", 8193L)]
    [InlineData("presentation.json", 4097L)]
    [InlineData("language.json.aqpack.json", 50331649L)]
    [InlineData("draft", 2097181L)]
    [InlineData("draft", 27L)]
    public async Task ContributorByteCapsAreCheckedForWholeRosterBeforeAnyRead(string slot, long length)
    {
        var path = slot == "draft" ? Draft : slot;
        var entries = EmptyEntries();
        entries[0] = Present("aquavelle.db", [7]);
        var row = new LocalProfileBaselineEntry(path, LocalProfileBaselinePresence.Present, length, EmptyHash);
        if (slot == "draft") entries.Add(row);
        else entries[entries.FindIndex(entry => entry.RelativePath == slot)] = row;
        LocalProfileBaselineKeyReference[] references = slot == "draft"
            ? new[] { new LocalProfileBaselineKeyReference(Service, $"cloud-drafts.v1.{Account}") } : [];
        var manifest = LocalProfileBaselineManifestCodec.Create(entries, references, long.MaxValue);
        var first = new SyntheticStream([7]);
        var invalid = new SyntheticStream([]);

        await Assert.ThrowsAsync<InvalidDataException>(() => LocalProfileBaselinePayloadVerifier.VerifyAsync(manifest,
            new Dictionary<string, Stream> { ["aquavelle.db"] = first, [path] = invalid }, long.MaxValue));

        Assert.Equal(0, first.ReadCalls);
        Assert.Equal(0, invalid.ReadCalls);
        AssertCallerOwnership(first, invalid);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("absent")]
    [InlineData("case-alias")]
    [InlineData("null-receiver")]
    [InlineData("unreadable")]
    public async Task RequiresExactPresentStreamRosterBeforeReading(string scenario)
    {
        var manifest = ManifestWithDatabase([3]);
        var db = new SyntheticStream([3]);
        var other = new SyntheticStream([]);
        var payloads = new Dictionary<string, Stream> { ["aquavelle.db"] = db };
        switch (scenario)
        {
            case "missing": payloads.Clear(); break;
            case "extra": payloads[Draft] = other; break;
            case "absent": payloads["language.json"] = other; break;
            case "case-alias": payloads.Clear(); payloads["Aquavelle.db"] = db; break;
            case "null-receiver": payloads["aquavelle.db"] = null!; break;
            case "unreadable": db.Readable = false; break;
            default: throw new ArgumentException(scenario);
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => LocalProfileBaselinePayloadVerifier.VerifyAsync(manifest, payloads, 1));
        Assert.Equal(0, db.ReadCalls);
        Assert.Equal(0, other.ReadCalls);
        AssertCallerOwnership(db, other);
    }

    [Fact]
    public async Task SnapshotsCallerRosterAndOriginalReceiversBeforeFirstAwait()
    {
        var first = new SyntheticStream([1]) { PauseFirstRead = true };
        var original = new SyntheticStream([2]);
        var replacement = new SyntheticStream([9]);
        var entries = EmptyEntries();
        entries[0] = Present("aquavelle.db", [1]);
        entries[1] = Present("language.json", [2]);
        var manifest = LocalProfileBaselineManifestCodec.Create(entries, [], 2);
        var payloads = new Dictionary<string, Stream> { ["aquavelle.db"] = first, ["language.json"] = original };
        var pending = LocalProfileBaselinePayloadVerifier.VerifyAsync(manifest, payloads, 2);
        await first.Started.Task;
        payloads.Clear();
        payloads["language.json"] = replacement;
        first.Release.TrySetResult();
        await pending;
        Assert.Equal(1, original.Consumed);
        Assert.Equal(0, replacement.ReadCalls);
        AssertCallerOwnership(first, original, replacement);
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("tampered")]
    public async Task DetectsLengthAndDigestMismatchWithoutTakingStreamOwnership(string scenario)
    {
        byte[] expected = [1, 2, 3];
        byte[] supplied = scenario switch { "short" => [1, 2], "long" => [1, 2, 3, 4], "tampered" => [1, 9, 3], _ => expected };
        var stream = new SyntheticStream(supplied);
        var verification = LocalProfileBaselinePayloadVerifier.VerifyAsync(ManifestWithDatabase(expected),
            new Dictionary<string, Stream> { ["aquavelle.db"] = stream }, 3);
        if (scenario == "exact") await verification;
        else await Assert.ThrowsAsync<InvalidDataException>(() => verification);
        AssertCallerOwnership(stream);
    }

    [Fact]
    public async Task HashesLogicalLargePayloadIncrementallyWithFixedMaximumReadSize()
    {
        const long length = 20L * 1024 * 1024 + 17;
        var entries = EmptyEntries();
        entries[0] = new("aquavelle.db", LocalProfileBaselinePresence.Present, length, GeneratedHash(length));
        var manifest = LocalProfileBaselineManifestCodec.Create(entries, [], length);
        var stream = new SyntheticStream(length);
        await LocalProfileBaselinePayloadVerifier.VerifyAsync(manifest,
            new Dictionary<string, Stream> { ["aquavelle.db"] = stream }, length);
        Assert.Equal(length, stream.Consumed);
        Assert.InRange(stream.MaximumRequested, 1, 64 * 1024);
        Assert.True(stream.ReadCalls > 300);
        AssertCallerOwnership(stream);
    }

    [Fact]
    public async Task CancellationAfterAwaitedReadStopsLaterPayloadsAndRetainsCallerStreams()
    {
        using var cancellation = new CancellationTokenSource();
        var first = new SyntheticStream([1]) { BeforeFirstRead = cancellation.Cancel };
        var later = new SyntheticStream([2]);
        var entries = EmptyEntries();
        entries[0] = Present("aquavelle.db", [1]);
        entries[1] = Present("language.json", [2]);
        var manifest = LocalProfileBaselineManifestCodec.Create(entries, [], 2);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LocalProfileBaselinePayloadVerifier.VerifyAsync(manifest,
            new Dictionary<string, Stream> { ["aquavelle.db"] = first, ["language.json"] = later }, 2, cancellation.Token));
        Assert.Equal(1, first.ReadCalls);
        Assert.Equal(0, later.ReadCalls);
        AssertCallerOwnership(first, later);
    }

    [Fact]
    public async Task PreservesOriginalReadFailureWithoutRetryOrReadingLaterPayloads()
    {
        var originalError = new IOException("synthetic original read failure");
        var first = new SyntheticStream([1]) { ReadFailure = originalError };
        var later = new SyntheticStream([2]);
        var entries = EmptyEntries();
        entries[0] = Present("aquavelle.db", [1]);
        entries[1] = Present("language.json", [2]);
        var manifest = LocalProfileBaselineManifestCodec.Create(entries, [], 2);
        var error = await Assert.ThrowsAsync<IOException>(() => LocalProfileBaselinePayloadVerifier.VerifyAsync(manifest,
            new Dictionary<string, Stream> { ["aquavelle.db"] = first, ["language.json"] = later }, 2));
        Assert.Same(originalError, error);
        Assert.Equal(1, first.ReadCalls);
        Assert.Equal(0, later.ReadCalls);
        AssertCallerOwnership(first, later);
    }

    [Fact]
    public async Task ZeroLengthPresentFactVerifiesEofWithoutGrantingDatabaseSchemaMeaning()
    {
        var stream = new SyntheticStream([]);
        await LocalProfileBaselinePayloadVerifier.VerifyAsync(ManifestWithDatabase([]),
            new Dictionary<string, Stream> { ["aquavelle.db"] = stream }, 1);
        Assert.Equal(1, stream.ReadCalls);
        Assert.Equal(0, stream.Consumed);
        AssertCallerOwnership(stream);
    }

    private static LocalProfileBaselineManifest ManifestWithDatabase(byte[] bytes)
    {
        var entries = EmptyEntries();
        entries[0] = Present("aquavelle.db", bytes);
        return LocalProfileBaselineManifestCodec.Create(entries, [], Math.Max(1, bytes.LongLength));
    }
    private static List<LocalProfileBaselineEntry> EmptyEntries() =>
        [Absent("aquavelle.db"), Absent("language.json"), Absent("language.json.aqpack.json"), Absent("presentation.json"), Absent("gateway.json")];
    private static LocalProfileBaselineEntry Absent(string path) => new(path, LocalProfileBaselinePresence.Absent, null, null);
    private static LocalProfileBaselineEntry Present(string path, byte[] bytes) => new(path, LocalProfileBaselinePresence.Present, bytes.LongLength, Hash(bytes));
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static string GeneratedHash(long length)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        Array.Fill(buffer, (byte)0xa5);
        for (long consumed = 0; consumed < length;)
        {
            var count = (int)Math.Min(buffer.Length, length - consumed);
            hash.AppendData(buffer, 0, count);
            consumed += count;
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
    private static void AssertCallerOwnership(params SyntheticStream[] streams)
    {
        foreach (var stream in streams)
        {
            Assert.False(stream.Disposed);
            Assert.Equal(0, stream.SeekCalls);
            Assert.Equal(0, stream.WriteCalls);
        }
    }

    private sealed class SyntheticStream : Stream
    {
        private readonly byte[]? content;
        private readonly long length;
        public SyntheticStream(byte[] content) { this.content = content; length = content.LongLength; }
        public SyntheticStream(long length) { this.length = length; }
        public long Consumed { get; private set; }
        public int ReadCalls { get; private set; }
        public int MaximumRequested { get; private set; }
        public int SeekCalls { get; private set; }
        public int WriteCalls { get; private set; }
        public bool Disposed { get; private set; }
        public bool Readable { get; set; } = true;
        public bool PauseFirstRead { get; init; }
        public Action? BeforeFirstRead { get; init; }
        public Exception? ReadFailure { get; init; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanRead => Readable;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadCalls++;
            MaximumRequested = Math.Max(MaximumRequested, buffer.Length);
            if (ReadCalls == 1)
            {
                Started.TrySetResult();
                if (PauseFirstRead) await Release.Task.WaitAsync(cancellationToken);
                BeforeFirstRead?.Invoke();
            }
            if (ReadFailure is not null) throw ReadFailure;
            var count = (int)Math.Min(buffer.Length, length - Consumed);
            if (content is not null) content.AsMemory((int)Consumed, count).CopyTo(buffer);
            else buffer.Span[..count].Fill(0xa5);
            Consumed += count;
            return count;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) { SeekCalls++; throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { WriteCalls++; throw new NotSupportedException(); }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
}

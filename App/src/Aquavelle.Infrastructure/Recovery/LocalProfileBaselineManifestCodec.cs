// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Aquavelle.Infrastructure.Recovery;

/// <summary>Bounded metadata only; this codec never reads payload streams, files or providers.</summary>
public static class LocalProfileBaselineManifestCodec
{
    public const int MaximumMetadataBytes = 2 * 1024 * 1024;
    public const int MaximumDraftEntries = 4096;
    public const int MaximumEntries = MaximumDraftEntries + 5;
    public const int MaximumKeyReferences = MaximumDraftEntries + 1;
    private const string Format = "Aquavelle.ProfileBaselineManifest";
    internal const string DraftPrefix = "connected-drafts/";
    internal const string DraftKeyPrefix = "cloud-drafts.v1.";
    private static readonly string[] FixedPaths =
        ["aquavelle.db", "language.json", "language.json.aqpack.json", "presentation.json", "gateway.json"];

    /// <summary>Captures bounded immutable metadata. The caller must choose a positive finite total budget.</summary>
    public static LocalProfileBaselineManifest Create(IEnumerable<LocalProfileBaselineEntry> entries,
        IEnumerable<LocalProfileBaselineKeyReference> keyReferences, long maximumTotalPayloadBytes)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(keyReferences);
        RequireBudget(maximumTotalPayloadBytes);
        var capturedEntries = new List<LocalProfileBaselineEntry>();
        foreach (var entry in entries)
        {
            if (capturedEntries.Count == MaximumEntries || entry is null) throw Invalid();
            capturedEntries.Add(new(entry.RelativePath, entry.Presence, entry.ByteLength, entry.Sha256));
        }
        var capturedReferences = new List<LocalProfileBaselineKeyReference>();
        foreach (var reference in keyReferences)
        {
            if (capturedReferences.Count == MaximumKeyReferences || reference is null) throw Invalid();
            capturedReferences.Add(new(reference.Service, reference.Name));
        }
        var manifest = new LocalProfileBaselineManifest(capturedEntries.ToArray(), capturedReferences.ToArray());
        Validate(manifest, maximumTotalPayloadBytes);
        return manifest;
    }

    public static LocalProfileBaselineManifest Parse(ReadOnlyMemory<byte> metadata, long maximumTotalPayloadBytes)
    {
        RequireBudget(maximumTotalPayloadBytes);
        if (metadata.Length > MaximumMetadataBytes) throw Invalid();
        try
        {
            using var document = JsonDocument.Parse(metadata, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            RequireProperties(root, "format", "version", "entries", "keyReferences");
            if (ReadString(root.GetProperty("format")) != Format
                || root.GetProperty("version").ValueKind != JsonValueKind.Number
                || !root.GetProperty("version").TryGetInt32(out var version) || version != 1) throw Invalid();
            var entries = root.GetProperty("entries");
            var references = root.GetProperty("keyReferences");
            if (entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() > MaximumEntries
                || references.ValueKind != JsonValueKind.Array || references.GetArrayLength() > MaximumKeyReferences) throw Invalid();
            var captured = new List<LocalProfileBaselineEntry>();
            foreach (var row in entries.EnumerateArray())
            {
                RequireProperties(row, "relativePath", "presence", "byteLength", "sha256");
                var presence = ReadString(row.GetProperty("presence")) switch
                {
                    "present" => LocalProfileBaselinePresence.Present,
                    "absent" => LocalProfileBaselinePresence.Absent,
                    _ => throw Invalid()
                };
                var lengthValue = row.GetProperty("byteLength");
                long? length = null;
                if (lengthValue.ValueKind != JsonValueKind.Null)
                {
                    if (lengthValue.ValueKind != JsonValueKind.Number || !lengthValue.TryGetInt64(out var value)) throw Invalid();
                    length = value;
                }
                var hashValue = row.GetProperty("sha256");
                captured.Add(new(ReadString(row.GetProperty("relativePath")), presence, length,
                    hashValue.ValueKind == JsonValueKind.Null ? null : ReadString(hashValue)));
            }
            var keys = new List<LocalProfileBaselineKeyReference>();
            foreach (var row in references.EnumerateArray())
            {
                RequireProperties(row, "service", "name");
                keys.Add(new(ReadString(row.GetProperty("service")), ReadString(row.GetProperty("name"))));
            }
            return Create(captured, keys, maximumTotalPayloadBytes);
        }
        catch (JsonException error) { throw new InvalidDataException("The baseline metadata format is unsupported.", error); }
    }

    public static byte[] Serialize(LocalProfileBaselineManifest manifest, long maximumTotalPayloadBytes)
    {
        Validate(manifest, maximumTotalPayloadBytes);
        // All permitted variable strings are ASCII identifiers/paths/digests without JSON
        // escape characters. Bound every append before allocating the final UTF-8 metadata.
        var text = new StringBuilder();
        void Add(string value)
        {
            if (value.Length > MaximumMetadataBytes - text.Length) throw Invalid();
            text.Append(value);
        }
        Add("{\"format\":\"" + Format + "\",\"version\":1,\"entries\":[");
        for (var i = 0; i < manifest.Entries.Count; i++)
        {
            var entry = manifest.Entries[i];
            if (i != 0) Add(",");
            Add("{\"relativePath\":\""); Add(entry.RelativePath);
            Add("\",\"presence\":\""); Add(entry.Presence == LocalProfileBaselinePresence.Present ? "present" : "absent");
            Add("\",\"byteLength\":"); Add(entry.ByteLength?.ToString(CultureInfo.InvariantCulture) ?? "null");
            Add(",\"sha256\":");
            if (entry.Sha256 is null) Add("null");
            else { Add("\""); Add(entry.Sha256); Add("\""); }
            Add("}");
        }
        Add("],\"keyReferences\":[");
        for (var i = 0; i < manifest.KeyReferences.Count; i++)
        {
            var reference = manifest.KeyReferences[i];
            if (i != 0) Add(",");
            Add("{\"service\":\""); Add(reference.Service); Add("\",\"name\":\""); Add(reference.Name); Add("\"}");
        }
        Add("]}");
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    internal static void Validate(LocalProfileBaselineManifest manifest, long maximumTotalPayloadBytes)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        RequireBudget(maximumTotalPayloadBytes);
        if (manifest.Entries.Count > MaximumEntries || manifest.KeyReferences.Count > MaximumKeyReferences) throw Invalid();
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var keyNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in manifest.KeyReferences)
        {
            if (reference.Service is null || reference.Service.Length is < 1 or > 128
                || reference.Service.Any(c => !IsIdentifier(c)) || reference.Name is null
                || !IsKeyName(reference.Name) || !keyNames.Add(reference.Name)) throw Invalid();
        }
        long total = 0;
        var drafts = 0;
        foreach (var entry in manifest.Entries)
        {
            if (entry.RelativePath is null || !IsPath(entry.RelativePath) || !paths.Add(entry.RelativePath)) throw Invalid();
            var draft = entry.RelativePath.StartsWith(DraftPrefix, StringComparison.Ordinal);
            if (draft && ++drafts > MaximumDraftEntries) throw Invalid();
            if (entry.Presence == LocalProfileBaselinePresence.Absent)
            {
                if (entry.ByteLength is not null || entry.Sha256 is not null) throw Invalid();
            }
            else if (entry.Presence == LocalProfileBaselinePresence.Present)
            {
                if (entry.ByteLength is null or < 0 || entry.Sha256 is null || !IsHex(entry.Sha256)
                    || entry.ByteLength.Value > maximumTotalPayloadBytes - total) throw Invalid();
                total += entry.ByteLength.Value;
                if (draft && !keyNames.Contains(DraftKeyPrefix + entry.RelativePath.Substring(DraftPrefix.Length, 64))) throw Invalid();
            }
            else throw Invalid();
        }
        if (FixedPaths.Any(path => !paths.Contains(path))) throw Invalid();
    }

    private static bool IsPath(string path)
    {
        if (FixedPaths.Contains(path, StringComparer.Ordinal)) return true;
        if (path.Length != DraftPrefix.Length + 135 || !path.StartsWith(DraftPrefix, StringComparison.Ordinal)) return false;
        var name = path[DraftPrefix.Length..];
        return name.Length == 135 && name[64] == '-' && name.EndsWith(".draft", StringComparison.Ordinal)
            && IsHex(name[..64]) && IsHex(name.Substring(65, 64));
    }
    private static bool IsKeyName(string name) => name == "aquavelle.db.key"
        || name.Length == DraftKeyPrefix.Length + 64
            && name.StartsWith(DraftKeyPrefix, StringComparison.Ordinal) && IsHex(name[DraftKeyPrefix.Length..]);
    private static bool IsHex(string value) => value.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static bool IsIdentifier(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '-' or '_';
    private static void RequireBudget(long maximum)
    {
        if (maximum <= 0) throw new ArgumentOutOfRangeException(nameof(maximum), "Choose a positive finite total payload byte limit.");
    }
    private static string ReadString(JsonElement value) => value.ValueKind == JsonValueKind.String
        ? value.GetString() ?? throw Invalid() : throw Invalid();
    private static void RequireProperties(JsonElement value, params string[] names)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Invalid();
        var actual = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
            if (!names.Contains(property.Name, StringComparer.Ordinal) || !actual.Add(property.Name)) throw Invalid();
        if (actual.Count != names.Length) throw Invalid();
    }
    private static InvalidDataException Invalid() => new("The baseline metadata format or bounded roster is unsupported.");
}

// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Aquavelle.Infrastructure.Recovery;

/// <summary>Strict V2 initial metadata only. Reads no files, credentials, copied prefixes or live state.</summary>
public static class InitialProfileBaselineManifestCodec
{
    private const string Service = "com.innvt.aquavelle.cloud-session";
    private const string DevelopmentService = Service + ".development.";
    private const string DraftPrefix = "connected-drafts/";
    private const string DraftKeyPrefix = "cloud-drafts.v1.";
    private const string SessionKeyPrefix = "cloud-session.v1.";
    private static readonly string[] RequiredPaths =
        ["aquavelle.db", "aquavelle.db-wal", "aquavelle.db-shm", "language.json", "language.json.aqpack.json", "presentation.json", "gateway.json"];

    public static InitialProfileBaselineManifest Create(string selectedCredentialService, ulong bindingVersion,
        int metadataPhaseOrdinal, int metadataOutputSlot, IEnumerable<InitialProfileBaselineMember> members,
        IEnumerable<InitialProfileBaselineProvider> providers, InitialProfileBaselineMetadataLimits limits)
    {
        limits.Validate(); ArgumentNullException.ThrowIfNull(members); ArgumentNullException.ThrowIfNull(providers);
        var memberCopy = new List<InitialProfileBaselineMember>();
        foreach (var member in members)
        {
            if (member is null || memberCopy.Count == limits.MaximumMembers) throw Invalid();
            memberCopy.Add(member);
        }
        var providerCopy = new List<InitialProfileBaselineProvider>();
        foreach (var provider in providers)
        {
            if (provider is null || providerCopy.Count == limits.MaximumProviders) throw Invalid();
            providerCopy.Add(provider);
        }
        var result = new InitialProfileBaselineManifest(selectedCredentialService, bindingVersion,
            metadataPhaseOrdinal, metadataOutputSlot, memberCopy.ToArray(), providerCopy.ToArray());
        Validate(result, limits);
        return result;
    }

    public static InitialProfileBaselineManifest Parse(ReadOnlyMemory<byte> metadata, InitialProfileBaselineMetadataLimits limits)
    {
        limits.Validate(); if (metadata.Length > limits.MaximumMetadataBytes) throw Invalid();
        try
        {
            using var document = JsonDocument.Parse(metadata, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            Properties(root, "format", "version", "purpose", "selectedCredentialService", "bindingVersion",
                "metadataPhaseOrdinal", "metadataOutputSlot", "members", "providers");
            if (Text(root.GetProperty("format")) != InitialProfileBaselineManifest.Format
                || Integer(root.GetProperty("version")) != InitialProfileBaselineManifest.Version
                || Text(root.GetProperty("purpose")) != InitialProfileBaselineManifest.Purpose) throw Invalid();
            var version = root.GetProperty("bindingVersion");
            if (version.ValueKind != JsonValueKind.Number || !version.TryGetUInt64(out var bindingVersion)) throw Invalid();
            var memberRows = root.GetProperty("members"); var providerRows = root.GetProperty("providers");
            if (memberRows.ValueKind != JsonValueKind.Array || memberRows.GetArrayLength() > limits.MaximumMembers
                || providerRows.ValueKind != JsonValueKind.Array || providerRows.GetArrayLength() > limits.MaximumProviders) throw Invalid();
            var members = new List<InitialProfileBaselineMember>();
            foreach (var row in memberRows.EnumerateArray())
            {
                Properties(row, "memberOrdinal", "relativePath", "fileClass", "presence", "selectedOutputSlot", "outputSlot",
                    "parentDirectoryIndex", "absenceAncestorDirectoryIndex", "byteLength", "sha256", "draftKeyAssociation", "draftKeyName");
                members.Add(new(Integer(row.GetProperty("memberOrdinal")), Text(row.GetProperty("relativePath")),
                    ReadEnum<InitialProfileBaselineFileClass>(row.GetProperty("fileClass")),
                    ReadEnum<InitialProfileBaselinePresence>(row.GetProperty("presence")), Integer(row.GetProperty("selectedOutputSlot")),
                    NullableInteger(row.GetProperty("outputSlot")), Integer(row.GetProperty("parentDirectoryIndex")),
                    Integer(row.GetProperty("absenceAncestorDirectoryIndex")), NullableLength(row.GetProperty("byteLength")),
                    NullableText(row.GetProperty("sha256")), ReadEnum<InitialDraftKeyAssociation>(row.GetProperty("draftKeyAssociation")),
                    NullableText(row.GetProperty("draftKeyName"))));
            }
            var providers = new List<InitialProfileBaselineProvider>();
            foreach (var row in providerRows.EnumerateArray())
            {
                Properties(row, "contributionOrdinal", "outputSlot", "service", "name");
                providers.Add(new(Integer(row.GetProperty("contributionOrdinal")), Integer(row.GetProperty("outputSlot")),
                    Text(row.GetProperty("service")), Text(row.GetProperty("name"))));
            }
            return Create(Text(root.GetProperty("selectedCredentialService")), bindingVersion,
                Integer(root.GetProperty("metadataPhaseOrdinal")), Integer(root.GetProperty("metadataOutputSlot")), members, providers, limits);
        }
        catch (JsonException) { throw Invalid(); } // Never retain parser details containing private identifiers.
    }

    public static byte[] Serialize(InitialProfileBaselineManifest manifest, InitialProfileBaselineMetadataLimits limits)
    {
        Validate(manifest, limits);
        // Every variable text below is a validated ASCII path/name, enum or lowercase digest.
        // Bound each append before allocating the exact final UTF8 bytes; no secret payload is encoded.
        var text = new StringBuilder();
        void Add(string value)
        {
            if (value.Length > limits.MaximumMetadataBytes - text.Length) throw Invalid();
            text.Append(value);
        }
        void Number(long value) => Add(value.ToString(CultureInfo.InvariantCulture));
        void Quoted(string value) { Add("\""); Add(value); Add("\""); }
        void OptionalText(string? value) { if (value is null) Add("null"); else Quoted(value); }
        Add("{\"format\":"); Quoted(InitialProfileBaselineManifest.Format);
        Add(",\"version\":2,\"purpose\":"); Quoted(InitialProfileBaselineManifest.Purpose);
        Add(",\"selectedCredentialService\":"); Quoted(manifest.SelectedCredentialService);
        Add(",\"bindingVersion\":"); Add(manifest.BindingVersion.ToString(CultureInfo.InvariantCulture));
        Add(",\"metadataPhaseOrdinal\":"); Number(manifest.MetadataPhaseOrdinal);
        Add(",\"metadataOutputSlot\":"); Number(manifest.MetadataOutputSlot); Add(",\"members\":[");
        for (var index = 0; index < manifest.Members.Count; index++)
        {
            var row = manifest.Members[index]; if (index != 0) Add(",");
            Add("{\"memberOrdinal\":"); Number(row.MemberOrdinal); Add(",\"relativePath\":"); Quoted(row.RelativePath);
            Add(",\"fileClass\":"); Quoted(row.FileClass.ToString()); Add(",\"presence\":"); Quoted(row.Presence.ToString());
            Add(",\"selectedOutputSlot\":"); Number(row.SelectedOutputSlot); Add(",\"outputSlot\":");
            if (row.OutputSlot is { } output) Number(output); else Add("null");
            Add(",\"parentDirectoryIndex\":"); Number(row.ParentDirectoryIndex);
            Add(",\"absenceAncestorDirectoryIndex\":"); Number(row.AbsenceAncestorDirectoryIndex);
            Add(",\"byteLength\":"); if (row.ByteLength is { } length) Number(length); else Add("null");
            Add(",\"sha256\":"); OptionalText(row.Sha256);
            Add(",\"draftKeyAssociation\":"); Quoted(row.DraftKeyAssociation.ToString());
            Add(",\"draftKeyName\":"); OptionalText(row.DraftKeyName); Add("}");
        }
        Add("],\"providers\":[");
        for (var index = 0; index < manifest.Providers.Count; index++)
        {
            var row = manifest.Providers[index]; if (index != 0) Add(",");
            Add("{\"contributionOrdinal\":"); Number(row.ContributionOrdinal); Add(",\"outputSlot\":"); Number(row.OutputSlot);
            Add(",\"service\":"); Quoted(row.Service); Add(",\"name\":"); Quoted(row.Name); Add("}");
        }
        Add("]}"); return Encoding.UTF8.GetBytes(text.ToString());
    }

    /// <summary>Classifies only known App spellings. A match supplies no ownership, capture or usable content.</summary>
    public static InitialProfileBaselineFileClass ClassifyPath(string relativePath)
    {
        if (relativePath is null) throw Invalid();
        var fixedClass = relativePath switch
        {
            "aquavelle.db" => InitialProfileBaselineFileClass.Database,
            "aquavelle.db-wal" => InitialProfileBaselineFileClass.DatabaseWal,
            "aquavelle.db-shm" => InitialProfileBaselineFileClass.DatabaseShm,
            "language.json" => InitialProfileBaselineFileClass.Language,
            "language.json.aqpack.json" => InitialProfileBaselineFileClass.LanguagePack,
            "presentation.json" => InitialProfileBaselineFileClass.Presentation,
            "gateway.json" => InitialProfileBaselineFileClass.Gateway,
            _ => (InitialProfileBaselineFileClass?)null
        };
        if (fixedClass is { } known) return known;
        foreach (var (name, kind) in new[]
        {
            ("language.json", InitialProfileBaselineFileClass.PendingLanguage),
            ("language.json.aqpack.json", InitialProfileBaselineFileClass.PendingLanguagePack),
            ("presentation.json", InitialProfileBaselineFileClass.PendingPresentation),
            ("gateway.json", InitialProfileBaselineFileClass.PendingGateway)
        })
            if (relativePath.Length == name.Length + 37 && relativePath.StartsWith(name + ".", StringComparison.Ordinal)
                && LowerHex(relativePath.AsSpan(name.Length + 1, 32)) && relativePath.EndsWith(".tmp", StringComparison.Ordinal)) return kind;
        if (!relativePath.StartsWith(DraftPrefix, StringComparison.Ordinal)) throw Invalid();
        var leaf = relativePath.AsSpan(DraftPrefix.Length);
        if (leaf.Length is not (135 or 172) || leaf[64] != '-' || !LowerHex(leaf[..64]) || !LowerHex(leaf.Slice(65, 64))
            || !leaf.Slice(129, 6).SequenceEqual(".draft")) throw Invalid();
        if (leaf.Length == 135) return InitialProfileBaselineFileClass.CommittedDraft;
        if (leaf[135] != '.' || !LowerHex(leaf.Slice(136, 32)) || !leaf[168..].SequenceEqual(".tmp")) throw Invalid();
        return InitialProfileBaselineFileClass.PendingDraft;
    }

    public static string? GetDraftKeyName(string relativePath) => ClassifyPath(relativePath) is
        InitialProfileBaselineFileClass.CommittedDraft or InitialProfileBaselineFileClass.PendingDraft
        ? DraftKeyPrefix + relativePath.Substring(DraftPrefix.Length, 64) : null;

    private static void Validate(InitialProfileBaselineManifest manifest, InitialProfileBaselineMetadataLimits limits)
    {
        ArgumentNullException.ThrowIfNull(manifest); limits.Validate();
        if (!SelectedService(manifest.SelectedCredentialService) || manifest.MetadataPhaseOrdinal < 0 || manifest.MetadataOutputSlot < 0
            || manifest.Members.Count > limits.MaximumMembers || manifest.Providers.Count > limits.MaximumProviders) throw Invalid();
        var outputs = new HashSet<int> { manifest.MetadataOutputSlot };
        var names = new HashSet<string>(StringComparer.Ordinal); var previousContribution = -1;
        foreach (var row in manifest.Providers)
        {
            if (row.ContributionOrdinal <= previousContribution || row.OutputSlot < 0 || !outputs.Add(row.OutputSlot)
                || row.Service != manifest.SelectedCredentialService || !ProviderName(row.Name) || !names.Add(row.Name)) throw Invalid();
            previousContribution = row.ContributionOrdinal;
        }
        var selectedOutputs = new HashSet<int>(outputs); var paths = new HashSet<string>(StringComparer.Ordinal);
        string? previousPath = null; long total = 0;
        for (var index = 0; index < manifest.Members.Count; index++)
        {
            var row = manifest.Members[index]; var kind = ClassifyPath(row.RelativePath);
            if (row.MemberOrdinal != index || row.FileClass != kind || !paths.Add(row.RelativePath)
                || previousPath is not null && string.CompareOrdinal(previousPath, row.RelativePath) >= 0
                || row.SelectedOutputSlot < 0 || !selectedOutputs.Add(row.SelectedOutputSlot)
                || row.ParentDirectoryIndex < 0 || row.AbsenceAncestorDirectoryIndex < -1) throw Invalid();
            previousPath = row.RelativePath;
            if (row.Presence == InitialProfileBaselinePresence.KnownAbsent)
            {
                if (row.OutputSlot is not null || row.ByteLength is not null || row.Sha256 is not null) throw Invalid();
            }
            else if (row.Presence == InitialProfileBaselinePresence.CopiedPresent)
            {
                if (row.OutputSlot != row.SelectedOutputSlot || row.AbsenceAncestorDirectoryIndex != -1
                    || row.ByteLength is null or < 0 || row.ByteLength.Value > limits.MaximumTotalFileBytes - total
                    || row.Sha256 is null || row.Sha256.Length != 64 || !LowerHex(row.Sha256)) throw Invalid();
                total += row.ByteLength.Value;
            }
            else throw Invalid();
            var key = GetDraftKeyName(row.RelativePath);
            if (row.DraftKeyName != key) throw Invalid();
            var association = key is null || row.Presence == InitialProfileBaselinePresence.KnownAbsent
                ? InitialDraftKeyAssociation.NotApplicable : names.Contains(key) ? InitialDraftKeyAssociation.ExactKeyReceived
                    : InitialDraftKeyAssociation.ExactKeyNotInInitialProviderRoster;
            if (row.DraftKeyAssociation != association || kind == InitialProfileBaselineFileClass.CommittedDraft
                && row.Presence == InitialProfileBaselinePresence.CopiedPresent && association != InitialDraftKeyAssociation.ExactKeyReceived) throw Invalid();
        }
        if (RequiredPaths.Any(path => !paths.Contains(path))) throw Invalid();
    }

    private static bool SelectedService(string value)
    {
        if (value == Service) return true;
        if (value is null || !value.StartsWith(DevelopmentService, StringComparison.Ordinal)) return false;
        var slug = value.AsSpan(DevelopmentService.Length);
        if (slug.Length is < 1 or > 48 || !SlugCharacter(slug[0]) || !SlugCharacter(slug[^1])) return false;
        foreach (var c in slug) if (!SlugCharacter(c) && c != '-') return false;
        if (slug.SequenceEqual("con") || slug.SequenceEqual("prn") || slug.SequenceEqual("aux") || slug.SequenceEqual("nul")) return false;
        return !(slug.Length == 4 && slug[3] is >= '1' and <= '9' && (slug[..3].SequenceEqual("com") || slug[..3].SequenceEqual("lpt")));
    }
    private static bool SlugCharacter(char c) => c is >= 'a' and <= 'z' or >= '0' and <= '9';
    private static bool ProviderName(string value)
    {
        if (value is null) return false;
        var prefix = value.StartsWith(SessionKeyPrefix, StringComparison.Ordinal) ? SessionKeyPrefix
            : value.StartsWith(DraftKeyPrefix, StringComparison.Ordinal) ? DraftKeyPrefix : null;
        if (prefix is null || value.Length != prefix.Length + 64) return false;
        foreach (var c in value.AsSpan(prefix.Length)) if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F')) return false;
        return true;
    }
    private static bool LowerHex(ReadOnlySpan<char> value)
    { foreach (var c in value) if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f')) return false; return true; }
    private static string Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : throw Invalid();
    private static string? NullableText(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : Text(value);
    private static int Integer(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var result) ? result : throw Invalid();
    private static int? NullableInteger(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : Integer(value);
    private static long? NullableLength(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null
        : value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var result) ? result : throw Invalid();
    private static T ReadEnum<T>(JsonElement value) where T : struct, Enum
    {
        var text = Text(value);
        return Enum.TryParse<T>(text, ignoreCase: false, out var result) && Enum.IsDefined(result) && result.ToString() == text ? result : throw Invalid();
    }
    private static void Properties(JsonElement value, params string[] required)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Invalid();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject()) if (!required.Contains(property.Name, StringComparer.Ordinal) || !seen.Add(property.Name)) throw Invalid();
        if (seen.Count != required.Length) throw Invalid();
    }
    private static InvalidDataException Invalid() => new("The initial profile metadata format or complete bounded roster is unsupported.");
}

// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Aquavelle.Platform.Contracts;

/// <summary>Untrusted file claims only. This is not an import, origin, rights or protection receipt.</summary>
public sealed record ProjectSnapshotInspection(Guid ClaimedAccountId, Guid ClaimedOwnerProfileId,
    Guid ClaimedProjectId, long ClaimedRevision, DateTimeOffset ClaimedUpdatedAtUtc,
    DateTimeOffset ClaimedCapturedAtUtc, string ClaimedProjectName, int TaskCount,
    int ObservationCount, int AttachmentMetadataCount, int Utf8Bytes,
    ProjectExportCoverageDto Coverage);

/// <summary>
/// Pure inspection of the existing plaintext schema1 producer. No IO, authority, persistence,
/// ID lookup/allocation, archive decryption or attachment retrieval is performed.
/// </summary>
public static class ProjectSnapshotInspector
{
    public const string Format = "org.innvt.aquavelle/connected-project-snapshot";
    public const int MaximumUtf8Bytes = ProjectExportSnapshotDto.MaximumPlaintextUtf8Bytes;
    public const int MaximumTasks = 100, MaximumObservations = 100, MaximumMedia = 20;

    public static ProjectSnapshotInspection Inspect(ReadOnlyMemory<byte> utf8) => ParseCore(utf8).Inspection;

    public static ProjectSnapshotInspection Inspect(ReadOnlyMemory<byte> utf8, out ProjectExportSnapshotDto snapshot)
    {
        var parsed = ParseCore(utf8);
        snapshot = parsed.Snapshot;
        return parsed.Inspection;
    }

    /// <summary>
    /// Validates plaintext schema1 bytes with the identical strict rules as <see cref="Inspect"/>
    /// and returns a fresh detached DTO tree for explicit local import.
    /// </summary>
    public static ProjectExportSnapshotDto ParseValidatedSnapshot(ReadOnlyMemory<byte> utf8) => ParseCore(utf8).Snapshot;

    private static (ProjectSnapshotInspection Inspection, ProjectExportSnapshotDto Snapshot) ParseCore(ReadOnlyMemory<byte> utf8)
    {
        if (utf8.IsEmpty || utf8.Length > MaximumUtf8Bytes) throw Invalid();
        try
        {
            _ = new UTF8Encoding(false, true).GetCharCount(utf8.Span);
            using var document = JsonDocument.Parse(utf8, new() { MaxDepth = 32 });
            var root = document.RootElement;
            Shape(root, ["format", "schemaVersion", "accountId", "ownerProfileId", "projectId", "revision",
                "updatedAtUtc", "capturedAtUtc", "project", "coverage"]);
            if (String(root, "format") != Format || Integer(root, "schemaVersion", 1, 1) != 1) throw Invalid();
            var account = Id(root, "accountId"); var owner = Id(root, "ownerProfileId");
            var id = Id(root, "projectId"); var revision = Integer(root, "revision", 1, long.MaxValue);
            var updated = Instant(root, "updatedAtUtc"); var captured = Instant(root, "capturedAtUtc");
            var project = root.GetProperty("project");
            Shape(project, ["name", "description", "notes", "plan", "language", "tasks", "observations", "media"]);
            var name = Text(project, "name", 200, 800);
            var description = Text(project, "description", 2000, 8000, true);
            var notes = Text(project, "notes", 20000, 80000, true);
            var plan = Text(project, "plan", 20000, 80000, true);
            var language = Text(project, "language", 255, 512);
            if (!LocaleRules.IsWellFormedLanguageTag(language)
                || LocaleRules.NormalizeLanguageTag(language) != language) throw Invalid();

            var tasks = Rows(project, "tasks", MaximumTasks); var taskIds = new HashSet<Guid>();
            var taskRows = new List<ProjectTaskDto>(tasks.GetArrayLength());
            foreach (var row in tasks.EnumerateArray())
            {
                Shape(row, ["id", "title", "completed"], "expectedRevision");
                var taskId = Id(row, "id");
                if (!taskIds.Add(taskId)) throw Invalid();
                var title = Text(row, "title", 200, 800); var completed = Boolean(row, "completed");
                // The saved-value producer passes null, omitted by WhenWritingNull. Never accept a write guard.
                if (row.TryGetProperty("expectedRevision", out var expected) && expected.ValueKind != JsonValueKind.Null)
                    throw Invalid();
                taskRows.Add(new ProjectTaskDto(taskId, title, completed));
            }
            var observations = Rows(project, "observations", MaximumObservations);
            var observationIds = new HashSet<Guid>();
            var observationRows = new List<ManualObservationDto>(observations.GetArrayLength());
            foreach (var row in observations.EnumerateArray())
            {
                Shape(row, ["id", "subject", "unit", "notes", "observedAtUtc"], "value");
                var obsId = Id(row, "id");
                if (!observationIds.Add(obsId)) throw Invalid();
                var subject = Text(row, "subject", 200, 800);
                var unit = Text(row, "unit", 60, 240, true);
                var obsNotes = Text(row, "notes", 2000, 8000, true);
                var observedAtUtc = Instant(row, "observedAtUtc");
                double? obsValue = null;
                if (row.TryGetProperty("value", out var value) && value.ValueKind != JsonValueKind.Null)
                    obsValue = RequireProducerDouble(value);
                observationRows.Add(new ManualObservationDto(obsId, subject, obsValue, unit, obsNotes, observedAtUtc));
            }
            var media = Rows(project, "media", MaximumMedia); var mediaIds = new HashSet<Guid>();
            var mediaRows = new List<ProjectExportMediaDto>(media.GetArrayLength());
            foreach (var row in media.EnumerateArray())
            {
                Shape(row, ["id", "revision", "contentRevision", "fileName", "contentType", "sizeBytes", "status"]);
                var mediaId = Id(row, "id");
                if (!mediaIds.Add(mediaId)) throw Invalid();
                var mediaRevision = Integer(row, "revision", 1, long.MaxValue);
                var contentRevision = Integer(row, "contentRevision", 1, long.MaxValue);
                var fileName = Text(row, "fileName", 200, 800);
                var type = String(row, "contentType");
                if (type is not ("image/png" or "image/jpeg" or "image/webp" or "video/mp4")) throw Invalid();
                var sizeBytes = Integer(row, "sizeBytes", 1, 20 * 1024 * 1024);
                // Opaque metadata claim: pending-scan/processing/quarantined/ready/processing-failed
                // are all possible. No status grants bytes, availability or permission.
                var status = String(row, "status");
                if (string.IsNullOrWhiteSpace(status) || status.Length > 4096 || status.Contains('\0')) throw Invalid();
                mediaRows.Add(new ProjectExportMediaDto(mediaId, mediaRevision, contentRevision, fileName, type, sizeBytes, status));
            }
            var coverage = root.GetProperty("coverage");
            Shape(coverage, ["savedProjectIncluded", "tasksIncluded", "manualObservationsIncluded",
                "attachmentMetadataIncluded", "attachmentBytesIncluded", "unsavedDraftsIncluded",
                "publicationsIncluded", "conversationAndAccountHistoryIncluded"]);
            foreach (var property in coverage.EnumerateObject())
            {
                var included = Boolean(coverage, property.Name);
                var supported = property.Name is "savedProjectIncluded" or "tasksIncluded"
                    or "manualObservationsIncluded" or "attachmentMetadataIncluded";
                if (included != supported) throw Invalid();
            }
            var parsedCoverage = new ProjectExportCoverageDto(true, true, true, true, false, false, false, false);
            var inspection = new ProjectSnapshotInspection(account, owner, id, revision, updated, captured, name,
                taskRows.Count, observationRows.Count, mediaRows.Count, utf8.Length, parsedCoverage);
            var snapshot = new ProjectExportSnapshotDto(Format, 1, account, owner, id, revision, updated, captured,
                new ProjectExportDataDto(name, description, notes, plan, language, taskRows.ToArray(), observationRows.ToArray(), mediaRows.ToArray()),
                parsedCoverage);
            return (inspection, snapshot);
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException or ArgumentException
            or InvalidOperationException or FormatException or OverflowException)
        { throw Invalid(); }
    }

    private static void Shape(JsonElement value, string[] required, params string[] optional)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Invalid();
        var allowed = new HashSet<string>(required.Concat(optional), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
            if (!allowed.Contains(property.Name) || !seen.Add(property.Name)) throw Invalid();
        if (required.Any(name => !seen.Contains(name))) throw Invalid();
    }
    private static JsonElement Rows(JsonElement owner, string name, int maximum)
    {
        var rows = owner.GetProperty(name);
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > maximum) throw Invalid();
        return rows;
    }
    private static string String(JsonElement owner, string name)
    {
        var value = owner.GetProperty(name);
        if (value.ValueKind != JsonValueKind.String) throw Invalid();
        var raw = value.GetRawText();
        for (var index = 1; index < raw.Length - 1; index++)
        {
            if (raw[index] != '\\' || raw[++index] != 'u') continue;
            var unit = int.Parse(raw.AsSpan(index + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            index += 4;
            if (unit is >= 0xDC00 and <= 0xDFFF) throw Invalid();
            if (unit is not (>= 0xD800 and <= 0xDBFF)) continue;
            if (index + 6 >= raw.Length || raw[index + 1] != '\\' || raw[index + 2] != 'u') throw Invalid();
            var low = int.Parse(raw.AsSpan(index + 3, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (low is < 0xDC00 or > 0xDFFF) throw Invalid();
            index += 6;
        }
        if (value.GetString() is not { } text) throw Invalid();
        for (var index = 0; index < text.Length; index++)
        {
            if (!char.IsSurrogate(text[index])) continue;
            if (!char.IsHighSurrogate(text[index]) || index + 1 == text.Length
                || !char.IsLowSurrogate(text[++index])) throw Invalid();
        }
        return text;
    }
    private static string Text(JsonElement owner, string name, int graphemes, int bytes, bool empty = false)
    {
        var text = String(owner, name);
        if ((!empty && string.IsNullOrWhiteSpace(text)) || text.Contains('\0')
            || !UnicodeLimits.Fits(text, graphemes, bytes)
            || text != text.Trim().Normalize(NormalizationForm.FormC)) throw Invalid();
        return text;
    }
    private static Guid Id(JsonElement owner, string name) =>
        Guid.TryParseExact(String(owner, name), "D", out var id) && id != Guid.Empty ? id : throw Invalid();
    private static long Integer(JsonElement owner, string name, long minimum, long maximum)
    {
        var value = owner.GetProperty(name);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var number)
            || number < minimum || number > maximum) throw Invalid();
        return number;
    }
    private static bool Boolean(JsonElement owner, string name) => owner.GetProperty(name).ValueKind switch
    { JsonValueKind.True => true, JsonValueKind.False => false, _ => throw Invalid() };
    private static DateTimeOffset Instant(JsonElement owner, string name)
    {
        var value = owner.GetProperty(name); var text = String(owner, name);
        if (!text.Contains('T') || !value.TryGetDateTimeOffset(out var instant) || instant.Offset != TimeSpan.Zero)
            throw Invalid();
        // No clock/currentness or causal-order assertion can authenticate file-supplied time.
        return instant;
    }
    private static double RequireProducerDouble(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || !double.IsFinite(number))
            throw Invalid();
        // The current producer's round-trip JSON number must not be silently rounded/underflowed from extra digits.
        var buffer = new ArrayBufferWriter<byte>(32);
        using (var writer = new Utf8JsonWriter(buffer)) writer.WriteNumberValue(number);
        if (!buffer.WrittenSpan.SequenceEqual(Encoding.UTF8.GetBytes(value.GetRawText()))) throw Invalid();
        return number;
    }
    private static InvalidDataException Invalid() => new("The selected bytes are not a supported complete schema1 project snapshot.");
}

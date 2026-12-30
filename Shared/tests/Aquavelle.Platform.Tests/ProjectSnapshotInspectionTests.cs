// SPDX-License-Identifier: MPL-2.0
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.Platform.Contracts;
using Xunit;

namespace Aquavelle.Platform.Tests;

// Source definitions only until the whole coding gate. No Server/DB/network/archive authority is simulated.
public sealed class ProjectSnapshotInspectionTests
{
    private static readonly Guid Id = Guid.Parse("10b2a8da-ec5c-430e-a521-d51070862762");
    private static readonly DateTimeOffset At = new(2026, 10, 23, 0, 0, 0, TimeSpan.Zero);
    private static ProjectExportSnapshotDto Producer(string status = "quarantined") => new(
        ProjectSnapshotInspector.Format, 1, Id, Id, Id, long.MaxValue, At, At,
        new("Café", "Summary", "Private notes excluded from the result", "Private plan", "en",
            [new(Id, "Task", false)], [new(Id, "Temperature", null, "°C", "Private observation", At)],
            [new(Id, 7, 3, "image.png", "image/png", 8, status)]),
        new(true, true, true, true, false, false, false, false));
    private static byte[] Bytes(ProjectExportSnapshotDto? value = null) =>
        JsonSerializer.SerializeToUtf8Bytes(value ?? Producer(), PlatformJsonContext.Default.ProjectExportSnapshotDto);
    private static JsonObject Tree() => JsonNode.Parse(Bytes())!.AsObject();
    private static byte[] Bytes(JsonObject value) => JsonSerializer.SerializeToUtf8Bytes(value, PlatformJsonContext.Default.JsonObject);
    private static void Refuse(JsonObject value) => Assert.Throws<InvalidDataException>(() => ProjectSnapshotInspector.Inspect(Bytes(value)));

    [Fact]
    public void ActualGeneratedNullOmissionsAndIndependentKindIdsRemainSupportedWithoutMutatingInput()
    {
        var bytes = Bytes(); var before = bytes.ToArray(); var text = Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain("expectedRevision", text); Assert.DoesNotContain("\"value\"", text);
        var result = ProjectSnapshotInspector.Inspect(bytes);
        Assert.Equal(before, bytes); Assert.Equal(Id, result.ClaimedProjectId);
        Assert.Equal(long.MaxValue, result.ClaimedRevision); Assert.Equal(1, result.TaskCount);
        Assert.Equal(1, result.ObservationCount); Assert.Equal(1, result.AttachmentMetadataCount);
        Assert.Equal("Café", result.ClaimedProjectName); Assert.Equal(At, result.ClaimedCapturedAtUtc);
        Assert.False(result.Coverage.AttachmentBytesIncluded);
        // The same GUID across different source tables is permitted; it grants no lookup or destination ownership.
    }
    [Theory]
    [InlineData("pending-scan")] [InlineData("processing")] [InlineData("quarantined")]
    [InlineData("ready")] [InlineData("processing-failed")]
    public void ActualUnfilteredMediaStatusesAndSeparateRevisionsAreMetadataClaims(string status) =>
        Assert.Equal(1, ProjectSnapshotInspector.Inspect(Bytes(Producer(status))).AttachmentMetadataCount);

    [Fact]
    public void ExplicitNullableNullIsAllowedButTaskWriteRevisionIsNot()
    {
        var root = Tree(); var project = root["project"]!.AsObject();
        project["tasks"]![0]!["expectedRevision"] = null; project["observations"]![0]!["value"] = null;
        Assert.Equal(1, ProjectSnapshotInspector.Inspect(Bytes(root)).TaskCount);
        project["tasks"]![0]!["expectedRevision"] = 1; Refuse(root);
    }
    [Theory]
    [InlineData("tasks", 100)] [InlineData("observations", 100)] [InlineData("media", 20)]
    public void CompleteCapacityIsAdmittedAndOverCapacityOrSameKindDuplicateIsRefused(string kind, int count)
    {
        var root = Tree(); var rows = root["project"]![kind]!.AsArray(); var original = rows[0]!.DeepClone(); rows.Clear();
        for (var index = 0; index < count; index++)
        { var row = original.DeepClone(); row["id"] = Guid.NewGuid().ToString("D"); rows.Add(row); }
        _ = ProjectSnapshotInspector.Inspect(Bytes(root));
        rows.Add(original.DeepClone()); Refuse(root); rows.RemoveAt(rows.Count - 1);
        rows[1]!["id"] = rows[0]!["id"]!.DeepClone(); Refuse(root);
    }
    [Theory]
    [InlineData("missing")] [InlineData("unmapped")] [InlineData("case")] [InlineData("coverage")]
    [InlineData("format")] [InlineData("version")] [InlineData("wrongType")]
    public void FullRequiredCaseSensitiveSchemaAndCoverageCannotBeDefaulted(string defect)
    {
        var root = Tree();
        switch (defect)
        {
            case "missing": root.Remove("capturedAtUtc"); break;
            case "unmapped": root["sourceOrigin"] = "https://untrusted.example/"; break;
            case "case": root["Format"] = root["format"]!.DeepClone(); root.Remove("format"); break;
            case "coverage": root["coverage"]!["attachmentBytesIncluded"] = true; break;
            case "format": root["format"] = "aquavelle.connected-export/1"; break;
            case "version": root["schemaVersion"] = 2; break;
            case "wrongType": root["project"]!["tasks"] = new JsonObject(); break;
        }
        Refuse(root);
    }
    [Theory]
    [InlineData("emptyId")] [InlineData("revision")] [InlineData("zeroBytes")]
    [InlineData("negativeBytes")] [InlineData("extraMediaAuthority")] [InlineData("noncanonicalText")]
    [InlineData("language")] [InlineData("timestamp")] [InlineData("missingBoolean")]
    public void UnsupportedDomainValuesAreRefusedWithoutRepairOrAuthorityLookups(string defect)
    {
        var root = Tree(); var project = root["project"]!; var media = project["media"]![0]!;
        switch (defect)
        {
            case "emptyId": root["accountId"] = Guid.Empty.ToString("D"); break;
            case "revision": root["revision"] = 0; break;
            case "zeroBytes": media["sizeBytes"] = 0; break;
            case "negativeBytes": media["sizeBytes"] = -1; break;
            case "extraMediaAuthority": media["url"] = "https://untrusted.example/private"; break;
            case "noncanonicalText": project["name"] = "Cafe\u0301"; break;
            case "language": project["language"] = "en_US"; break;
            case "timestamp": root["capturedAtUtc"] = "not a timestamp"; break;
            case "missingBoolean": project["tasks"]![0]!.AsObject().Remove("completed"); break;
        }
        Refuse(root);
    }
    [Theory]
    [InlineData("duplicateRoot")] [InlineData("escapedDuplicate")] [InlineData("nestedDuplicate")]
    [InlineData("trailing")] [InlineData("invalidUnicode")] [InlineData("nonfinite")]
    [InlineData("roundedDouble")] [InlineData("overflowInteger")]
    public void CompleteRawJsonIsCheckedBeforeAnyTypedDefaultOrNumericConversion(string defect)
    {
        var root = Tree(); root["project"]!["name"] = "raw-fixture";
        var original = Encoding.UTF8.GetString(Bytes(root)); var text = original;
        text = defect switch
        {
            "duplicateRoot" => "{\"schemaVersion\":1," + text[1..],
            "escapedDuplicate" => "{\"schema\\u0056ersion\":1," + text[1..],
            "nestedDuplicate" => text.Replace("\"completed\":false", "\"completed\":false,\"completed\":true", StringComparison.Ordinal),
            "trailing" => text + " {}",
            "invalidUnicode" => text.Replace("\"name\":\"raw-fixture\"", "\"name\":\"\\uD800\"", StringComparison.Ordinal),
            "nonfinite" => text.Replace("\"subject\":", "\"value\":1e999,\"subject\":", StringComparison.Ordinal),
            "roundedDouble" => text.Replace("\"subject\":", "\"value\":0.5000000000000000000001,\"subject\":", StringComparison.Ordinal),
            "overflowInteger" => text.Replace(long.MaxValue.ToString(), "9223372036854775808", StringComparison.Ordinal),
            _ => throw new ArgumentOutOfRangeException(nameof(defect))
        };
        Assert.NotEqual(original, text);
        Assert.Throws<InvalidDataException>(() => ProjectSnapshotInspector.Inspect(Encoding.UTF8.GetBytes(text)));
    }
    [Fact]
    public void RawByteLimitAndStrictUtf8DoNotDependOnJsonReserializationOrFileExtension()
    {
        var actual = Bytes(); var exact = new byte[ProjectSnapshotInspector.MaximumUtf8Bytes];
        Array.Fill(exact, (byte)' '); actual.CopyTo(exact, 0);
        Assert.Equal(exact.Length, ProjectSnapshotInspector.Inspect(exact).Utf8Bytes);
        Assert.Throws<InvalidDataException>(() => ProjectSnapshotInspector.Inspect(new byte[exact.Length + 1]));
        Assert.Throws<InvalidDataException>(() => ProjectSnapshotInspector.Inspect(new byte[] { 0xC0, 0xAF }));
        Assert.Throws<InvalidDataException>(() => ProjectSnapshotInspector.Inspect("AQVBACK1"u8.ToArray()));
        Assert.Throws<InvalidDataException>(() => ProjectSnapshotInspector.Inspect(Array.Empty<byte>()));
    }
    [Fact]
    public void ActualProducerFiniteDoubleLiteralAndNonLatinTextRemainSupported()
    {
        var producer = Producer(); var data = producer.Project with
        { Name = "حديقة", Observations = [producer.Project.Observations[0] with { Value = 0.5 }] };
        var bytes = Bytes(producer with { Project = data });
        Assert.Equal("حديقة", ProjectSnapshotInspector.Inspect(bytes).ClaimedProjectName);
    }
}

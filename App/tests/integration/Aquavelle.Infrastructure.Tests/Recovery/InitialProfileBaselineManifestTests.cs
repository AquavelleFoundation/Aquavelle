// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Aquavelle.Application.Services;
using Aquavelle.Infrastructure.Recovery;

namespace Aquavelle.Infrastructure.Tests.Recovery;

// Staged against the real late-capture adapter model; all cases UNRUN/NOT_COMPILED.
// These fixtures compare supplied descriptive facts, never invoke native or provider operations.
public sealed class InitialProfileBaselineManifestTests
{
    private const string Service = "com.innvt.aquavelle.cloud-session";
    private static readonly string Account = new('a', 64);
    private static readonly string Context = new('b', 64);
    private static readonly string Draft = $"connected-drafts/{Account}-{Context}.draft";
    private static readonly string Pending = Draft + "." + new string('c', 32) + ".tmp";
    private static readonly string Key = "cloud-drafts.v1." + Account;
    private static readonly string EmptyHash = Convert.ToHexStringLower(SHA256.HashData([]));
    private static readonly InitialProfileBaselineMetadataLimits Limits = new(64, 16, 65536, 1024);

    [Fact]
    public void RoundTripKeepsInitialOnlyFactsExactProviderOrderAndDefensiveCollections()
    {
        var members = Seven();
        members = With(members, Draft, InitialProfileBaselinePresence.CopiedPresent, 0);
        members = With(members, Pending, InitialProfileBaselinePresence.CopiedPresent, 2);
        InitialProfileBaselineProvider[] providers =
        [new(1, 100, Service, "cloud-session.v1." + new string('D', 64)),
         new(3, 101, Service, Key), new(7, 102, Service, "cloud-drafts.v1." + Account.ToUpperInvariant())];
        var manifest = Create(members, providers);
        var bytes = InitialProfileBaselineManifestCodec.Serialize(manifest, Limits);
        var parsed = InitialProfileBaselineManifestCodec.Parse(bytes, Limits);
        members[0] = members[0] with { RelativePath = "not-the-original" };
        providers[0] = providers[0] with { Name = "changed" };

        Assert.Equal(2, InitialProfileBaselineManifest.Version);
        Assert.Equal("initial-snapshot", InitialProfileBaselineManifest.Purpose);
        Assert.Equal(manifest.Members.ToArray(), parsed.Members.ToArray());
        Assert.Equal(manifest.Providers.ToArray(), parsed.Providers.ToArray());
        Assert.Equal(bytes, InitialProfileBaselineManifestCodec.Serialize(parsed, Limits));
        Assert.Equal(new[] { 1, 3, 7 }, parsed.Providers.Select(row => row.ContributionOrdinal));
        Assert.Equal(Key, parsed.Members.Single(row => row.RelativePath == Draft).DraftKeyName);
        Assert.Throws<NotSupportedException>(() => ((IList<InitialProfileBaselineMember>)parsed.Members)[0] = members[0]);
        Assert.DoesNotContain("not-the-original", Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain("changed", Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain(Account, manifest.ToString());
        Assert.DoesNotContain(Account, parsed.Providers[1].ToString());
    }

    [Fact]
    public void KnownAbsentSidecarAndPresentEmptyOutputAreDifferentFacts()
    {
        var members = Seven();
        var wal = Array.FindIndex(members, row => row.RelativePath == "aquavelle.db-wal");
        var shm = Array.FindIndex(members, row => row.RelativePath == "aquavelle.db-shm");
        members[wal] = members[wal] with { AbsenceAncestorDirectoryIndex = 0 };
        members[shm] = members[shm] with
        { Presence = InitialProfileBaselinePresence.CopiedPresent, OutputSlot = members[shm].SelectedOutputSlot, ByteLength = 0, Sha256 = EmptyHash };
        var parsed = InitialProfileBaselineManifestCodec.Parse(InitialProfileBaselineManifestCodec.Serialize(Create(members), Limits), Limits);
        var absent = parsed.Members[wal]; var empty = parsed.Members[shm];

        Assert.NotEqual(absent.SelectedOutputSlot, empty.SelectedOutputSlot);
        Assert.Null(absent.OutputSlot); Assert.Null(absent.ByteLength); Assert.Null(absent.Sha256);
        Assert.Equal(0, absent.AbsenceAncestorDirectoryIndex);
        Assert.Equal(empty.SelectedOutputSlot, empty.OutputSlot); Assert.Equal(0L, empty.ByteLength); Assert.Equal(EmptyHash, empty.Sha256);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("uppercase-only")]
    public void CommittedDraftCannotUseMissingOrAlternateCaseKey(string scenario)
    {
        var members = With(Seven(), Draft, InitialProfileBaselinePresence.CopiedPresent, 0,
            InitialDraftKeyAssociation.ExactKeyNotInInitialProviderRoster);
        InitialProfileBaselineProvider[] providers = scenario == "missing" ? [] : [new(0, 100, Service, "cloud-drafts.v1." + Account.ToUpperInvariant())];
        Assert.Throws<InvalidDataException>(() => Create(members, providers));
    }

    [Fact]
    public void RawEmptyAndTruncatedPendingFilesDoNotRequireAKeyOrEnvelopeMinimum()
    {
        var members = With(Seven(), Pending, InitialProfileBaselinePresence.CopiedPresent, 0,
            InitialDraftKeyAssociation.ExactKeyNotInInitialProviderRoster);
        members = With(members, "language.json." + new string('d', 32) + ".tmp", InitialProfileBaselinePresence.CopiedPresent, 1);
        var manifest = Create(members);
        var parsed = InitialProfileBaselineManifestCodec.Parse(InitialProfileBaselineManifestCodec.Serialize(manifest, Limits), Limits);
        var pending = parsed.Members.Single(row => row.RelativePath == Pending);
        Assert.Equal(0L, pending.ByteLength); Assert.Equal(EmptyHash, pending.Sha256); Assert.Equal(Key, pending.DraftKeyName);
        Assert.Equal(InitialDraftKeyAssociation.ExactKeyNotInInitialProviderRoster, pending.DraftKeyAssociation);
        Assert.Empty(parsed.Providers);
    }

    [Fact]
    public void AbsentDraftKeepsExpectedNameWithoutClaimingAnExistingKey()
    {
        var members = With(Seven(), Draft, InitialProfileBaselinePresence.KnownAbsent, null);
        var row = Create(members).Members.Single(member => member.RelativePath == Draft);
        Assert.Equal(Key, row.DraftKeyName); Assert.Equal(InitialDraftKeyAssociation.NotApplicable, row.DraftKeyAssociation);
        Assert.Null(row.OutputSlot);
    }

    [Theory]
    [InlineData("unknown-root")]
    [InlineData("secret-member")]
    [InlineData("secret-provider")]
    [InlineData("duplicate-root")]
    [InlineData("duplicate-member-field")]
    [InlineData("version1")]
    [InlineData("future-version")]
    [InlineData("wrong-purpose")]
    [InlineData("wrong-format")]
    [InlineData("unknown-class")]
    [InlineData("numeric-class")]
    [InlineData("unknown-presence")]
    [InlineData("fractional-ordinal")]
    [InlineData("negative-version")]
    [InlineData("unknown-association")]
    public void StrictJsonRejectsAmbiguousUnsupportedOrSecretFields(string scenario)
    {
        var bytes = InitialProfileBaselineManifestCodec.Serialize(Create(Seven(), [new(0, 100, Service, Key)]), Limits);
        var root = JsonNode.Parse(bytes)!.AsObject();
        var member = root["members"]![0]!.AsObject(); var provider = root["providers"]![0]!.AsObject();
        switch (scenario)
        {
            case "unknown-root": root["restoreAllowed"] = true; break;
            case "secret-member": member["payload"] = "must-not-be-metadata"; break;
            case "secret-provider": provider["value"] = "must-not-be-metadata"; break;
            case "version1": root["version"] = 1; break;
            case "future-version": root["version"] = 3; break;
            case "wrong-purpose": root["purpose"] = "restore"; break;
            case "wrong-format": root["format"] = "Other"; break;
            case "unknown-class": member["fileClass"] = "Everything"; break;
            case "numeric-class": member["fileClass"] = "0"; break;
            case "unknown-presence": member["presence"] = "Unknown"; break;
            case "fractional-ordinal": member["memberOrdinal"] = 0.5; break;
            case "negative-version": root["bindingVersion"] = -1; break;
            case "unknown-association": member["draftKeyAssociation"] = "HistoricalKeyConfirmed"; break;
        }
        var json = root.ToJsonString();
        if (scenario == "duplicate-root") json = json.Replace("\"version\":2", "\"version\":2,\"version\":2", StringComparison.Ordinal);
        if (scenario == "duplicate-member-field") json = json.Replace("\"memberOrdinal\":0", "\"memberOrdinal\":0,\"memberOrdinal\":0", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => InitialProfileBaselineManifestCodec.Parse(Encoding.UTF8.GetBytes(json), Limits));
    }

    [Theory]
    [InlineData("missing-wal")]
    [InlineData("missing-shm")]
    [InlineData("class-mismatch")]
    [InlineData("member-order")]
    [InlineData("duplicate-path")]
    [InlineData("duplicate-selected-output")]
    [InlineData("metadata-output-collision")]
    [InlineData("provider-output-collision")]
    [InlineData("provider-order")]
    [InlineData("duplicate-provider")]
    [InlineData("foreign-service")]
    [InlineData("unknown-provider")]
    [InlineData("absent-output")]
    [InlineData("absent-length")]
    [InlineData("present-no-hash")]
    [InlineData("uppercase-hash")]
    [InlineData("present-output-mismatch")]
    [InlineData("present-ancestor")]
    [InlineData("invented-draft-association")]
    public void RosterAndReferenceInconsistenciesRefuse(string scenario)
    {
        var members = Seven(); InitialProfileBaselineProvider[] providers = [];
        switch (scenario)
        {
            case "missing-wal": members = members.Where(row => row.RelativePath != "aquavelle.db-wal")
                .Select((row, index) => row with { MemberOrdinal = index }).ToArray(); break;
            case "missing-shm": members = members.Where(row => row.RelativePath != "aquavelle.db-shm")
                .Select((row, index) => row with { MemberOrdinal = index }).ToArray(); break;
            case "class-mismatch": members[0] = members[0] with { FileClass = InitialProfileBaselineFileClass.Gateway }; break;
            case "member-order": (members[0], members[1]) = (members[1], members[0]); break;
            case "duplicate-path": members[1] = members[1] with { RelativePath = members[0].RelativePath }; break;
            case "duplicate-selected-output": members[1] = members[1] with { SelectedOutputSlot = members[0].SelectedOutputSlot }; break;
            case "metadata-output-collision": members[0] = members[0] with { SelectedOutputSlot = 500 }; break;
            case "provider-output-collision": providers = [new(0, 100, Service, Key), new(1, 100, Service, "cloud-session.v1." + Account)]; break;
            case "provider-order": providers = [new(2, 100, Service, Key), new(1, 101, Service, "cloud-session.v1." + Account)]; break;
            case "duplicate-provider": providers = [new(0, 100, Service, Key), new(1, 101, Service, Key)]; break;
            case "foreign-service": providers = [new(0, 100, Service + ".development.other", Key)]; break;
            case "unknown-provider": providers = [new(0, 100, Service, "aquavelle.db.key")]; break;
            case "absent-output": members[0] = members[0] with { OutputSlot = 0 }; break;
            case "absent-length": members[0] = members[0] with { ByteLength = 0 }; break;
            case "present-no-hash": members[0] = Present(members[0], 0) with { Sha256 = null }; break;
            case "uppercase-hash": members[0] = Present(members[0], 0) with { Sha256 = EmptyHash.ToUpperInvariant() }; break;
            case "present-output-mismatch": members[0] = Present(members[0], 0) with { OutputSlot = 42 }; break;
            case "present-ancestor": members[0] = Present(members[0], 0) with { AbsenceAncestorDirectoryIndex = 0 }; break;
            case "invented-draft-association": members[0] = members[0] with { DraftKeyAssociation = InitialDraftKeyAssociation.ExactKeyReceived }; break;
        }
        Assert.Throws<InvalidDataException>(() => Create(members, providers));
    }

    [Theory]
    [InlineData("aquavelle.db-journal")]
    [InlineData("MediaPlayer/WebView2/cache")]
    [InlineData("cloud-credentials/key.dpapi")]
    [InlineData("../aquavelle.db")]
    [InlineData("Aquavelle.db")]
    [InlineData("language.json.0123.tmp")]
    [InlineData("connected-drafts/a-b.draft")]
    public void UnknownLayoutsAndRollbackJournalAreNotSilentlyOmitted(string path)
    {
        Assert.Throws<InvalidDataException>(() => InitialProfileBaselineManifestCodec.ClassifyPath(path));
    }

    [Theory]
    [InlineData("com.innvt.aquavelle.cloud-session.development.Pond")]
    [InlineData("com.innvt.aquavelle.cloud-session.development.-pond")]
    [InlineData("com.innvt.aquavelle.cloud-session.development.con")]
    [InlineData("com.innvt.aquavelle.cloud-session.development.com1")]
    [InlineData("other.service")]
    public void ServiceSelectionRetainsActualDefaultDevelopmentIdentityGrammar(string service)
    {
        Assert.Throws<InvalidDataException>(() => InitialProfileBaselineManifestCodec.Create(service, 1, 0, 500, Seven(), [], Limits));
    }

    [Fact]
    public void ActualSelectedIdentitySuppliesDefaultAndCanonicalMaximumDevelopmentServices()
    {
        foreach (var identity in new[] { LocalStorageIdentity.Default, LocalStorageIdentity.ForDevelopment("Pond-Lab"),
            LocalStorageIdentity.ForDevelopment(new string('z', 48)) })
        {
            var provider = new InitialProfileBaselineProvider(4, 100, identity.CredentialService, Key);
            var manifest = InitialProfileBaselineManifestCodec.Create(identity.CredentialService, 1, 0, 500, Seven(), [provider], Limits);
            var parsed = InitialProfileBaselineManifestCodec.Parse(InitialProfileBaselineManifestCodec.Serialize(manifest, Limits), Limits);
            Assert.Equal(identity.CredentialService, parsed.SelectedCredentialService);
            Assert.Equal(identity.CredentialService, Assert.Single(parsed.Providers).Service);
            Assert.InRange(Encoding.UTF8.GetByteCount(parsed.SelectedCredentialService), 33, 94);
        }
    }

    [Fact]
    public void ExplicitLimitsBoundCountsTotalBytesAndSerializedUtf8BeforeReturningBytes()
    {
        var members = Seven(); members[0] = Present(members[0], long.MaxValue);
        var maximum = new InitialProfileBaselineMetadataLimits(7, 0, 65536, long.MaxValue);
        var large = InitialProfileBaselineManifestCodec.Create(Service, ulong.MaxValue, 0, 500, members, [], maximum);
        Assert.Equal(long.MaxValue, InitialProfileBaselineManifestCodec.Parse(InitialProfileBaselineManifestCodec.Serialize(large, maximum), maximum).Members[0].ByteLength);
        members[1] = Present(members[1], 1);
        Assert.Throws<InvalidDataException>(() => InitialProfileBaselineManifestCodec.Create(Service, 1, 0, 500, members, [], maximum));
        Assert.Throws<InvalidDataException>(() => Create(With(Seven(), Pending, InitialProfileBaselinePresence.KnownAbsent, null), limits: new(7, 0, 65536, 1)));
        Assert.Throws<InvalidDataException>(() => Create(Seven(), [new(0, 100, Service, Key)], new(7, 0, 65536, 1)));
        var normal = Create(Seven()); var bytes = InitialProfileBaselineManifestCodec.Serialize(normal, Limits);
        var exact = Limits with { MaximumMetadataBytes = bytes.Length };
        Assert.Equal(bytes, InitialProfileBaselineManifestCodec.Serialize(normal, exact));
        Assert.Throws<InvalidDataException>(() => InitialProfileBaselineManifestCodec.Serialize(normal, exact with { MaximumMetadataBytes = bytes.Length - 1 }));
        Assert.Throws<InvalidDataException>(() => InitialProfileBaselineManifestCodec.Parse(bytes, exact with { MaximumMetadataBytes = bytes.Length - 1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => InitialProfileBaselineManifestCodec.Create(Service, 1, 0, 500, Seven(), [], default));
    }

    private static InitialProfileBaselineManifest Create(InitialProfileBaselineMember[] members,
        InitialProfileBaselineProvider[]? providers = null, InitialProfileBaselineMetadataLimits? limits = null) =>
        InitialProfileBaselineManifestCodec.Create(Service, 9, 0, 500, members, providers ?? [], limits ?? Limits);

    private static InitialProfileBaselineMember[] Seven() => new[]
        { "aquavelle.db", "aquavelle.db-wal", "aquavelle.db-shm", "language.json", "language.json.aqpack.json", "presentation.json", "gateway.json" }
        .OrderBy(path => path, StringComparer.Ordinal).Select((path, index) => new InitialProfileBaselineMember(index, path,
            InitialProfileBaselineManifestCodec.ClassifyPath(path), InitialProfileBaselinePresence.KnownAbsent,
            index, null, 0, -1, null, null, InitialDraftKeyAssociation.NotApplicable, null)).ToArray();

    private static InitialProfileBaselineMember Present(InitialProfileBaselineMember row, long length) => row with
    { Presence = InitialProfileBaselinePresence.CopiedPresent, OutputSlot = row.SelectedOutputSlot, ByteLength = length, Sha256 = EmptyHash };

    private static InitialProfileBaselineMember[] With(InitialProfileBaselineMember[] members, string path,
        InitialProfileBaselinePresence presence, long? length, InitialDraftKeyAssociation association = InitialDraftKeyAssociation.ExactKeyReceived)
    {
        var key = InitialProfileBaselineManifestCodec.GetDraftKeyName(path);
        return members.Append(new(0, path, InitialProfileBaselineManifestCodec.ClassifyPath(path), presence,
                members.Length, presence == InitialProfileBaselinePresence.CopiedPresent ? members.Length : null,
                path.StartsWith("connected-drafts/", StringComparison.Ordinal) ? 1 : 0, -1,
                length, presence == InitialProfileBaselinePresence.CopiedPresent ? EmptyHash : null,
                key is null || presence == InitialProfileBaselinePresence.KnownAbsent ? InitialDraftKeyAssociation.NotApplicable : association, key))
            .OrderBy(row => row.RelativePath, StringComparer.Ordinal).Select((row, index) => row with { MemberOrdinal = index }).ToArray();
    }
}

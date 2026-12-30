// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using Aquavelle.Infrastructure.Recovery;
using Innvt.Framework.Abstractions.Lifecycle;

namespace Aquavelle.Infrastructure.Tests.Recovery;

// Authored synthetic managed-port cases only. No filesystem, native provider, all-writer
// interval, actual source seal, final publication or recovery authority is exercised.
public sealed class InitialProfileBaselineMetadataContributionTests
{
    [Fact]
    public async Task PreparesOnlyTheOriginalTaskThenHashesActualOrderedPrefixesInTheLateSink()
    {
        var fixture = new Fixture(); var contribution = fixture.Create();
        Assert.Equal(0, fixture.Source.Reads); Assert.Equal(0, fixture.Scope.Checks);
        var original = contribution.StartOriginalCapture(fixture.Errors);
        Assert.Same(original, contribution.OriginalCaptureTask); Assert.Same(contribution, await original);
        Assert.Equal(0, fixture.Source.Reads); Assert.Equal(0, fixture.Sink.FactsCalls);
        contribution.InvokeOriginalConfidentialCopy(fixture.Sink);

        Assert.Same(fixture.Source.Plan, contribution.OriginalSealedPlan); Assert.Same(fixture.Sink, contribution.OriginalOutput);
        Assert.Equal(0, fixture.Source.Reads); Assert.Equal(7, fixture.Sink.FactsCalls);
        Assert.Equal(Enumerable.Range(0, 7), fixture.Sink.FactsRequests);
        Assert.Equal(1, fixture.Sink.Writes); Assert.True(contribution.MetadataWriteReturned);
        var snapshot = InitialProfileBaselineManifestCodec.Parse(fixture.Sink.Metadata!, fixture.Limits);
        Assert.Equal("initial-snapshot", InitialProfileBaselineManifest.Purpose); Assert.Equal(2, InitialProfileBaselineManifest.Version);
        Assert.Equal(fixture.Service, snapshot.SelectedCredentialService); Assert.Equal((ulong)9, snapshot.BindingVersion);
        Assert.Equal(0, snapshot.MetadataPhaseOrdinal); Assert.Equal(1000, snapshot.MetadataOutputSlot);
        foreach (var member in snapshot.Members)
        {
            var bytes = fixture.Source.Plan.Files[member.MemberOrdinal].Bytes!;
            Assert.Equal(bytes.LongLength, member.ByteLength);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), member.Sha256);
        }
        Assert.Equal(7 + fixture.Sink.PrefixCalls, contribution.MemberRequestAttempts);
        Assert.Null(contribution.FirstFailure); Assert.Empty(snapshot.Providers);
        Assert.Throws<InvalidOperationException>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink));
        Assert.Equal(1, fixture.Sink.Writes); Assert.Equal(0, fixture.Source.Reads);
    }

    [Fact]
    public async Task PresentEmptyAndTypedAbsentKeepDifferentOutputsAndHashes()
    {
        var fixture = new Fixture(); fixture.File("language.json").Bytes = [];
        fixture.File("presentation.json").Bytes = null;
        var contribution = await fixture.Start(); contribution.InvokeOriginalConfidentialCopy(fixture.Sink);
        var snapshot = contribution.InitialSnapshot!;
        var empty = Assert.Single(snapshot.Members, member => member.RelativePath == "language.json");
        var absent = Assert.Single(snapshot.Members, member => member.RelativePath == "presentation.json");
        Assert.Equal(InitialProfileBaselinePresence.CopiedPresent, empty.Presence);
        Assert.NotNull(empty.OutputSlot); Assert.Equal(0L, empty.ByteLength);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Array.Empty<byte>())), empty.Sha256);
        Assert.Equal(InitialProfileBaselinePresence.KnownAbsent, absent.Presence);
        Assert.True(absent.SelectedOutputSlot >= 0); Assert.Null(absent.OutputSlot);
        Assert.Null(absent.ByteLength); Assert.Null(absent.Sha256);
        Assert.DoesNotContain(fixture.Sink.PrefixRequests, ordinal => ordinal == absent.MemberOrdinal || ordinal == empty.MemberOrdinal);
    }

    [Fact]
    public async Task RawPendingSettingsAreCopiedAsInitialRecoveryDataWithoutCommittedJsonAssumptions()
    {
        var fixture = new Fixture(); var suffix = "." + new string('d', 32) + ".tmp";
        foreach (var basename in new[] { "language.json", "language.json.aqpack.json", "presentation.json", "gateway.json" })
            fixture.AddFile(basename + suffix, []);
        var contribution = await fixture.Start(); contribution.InvokeOriginalConfidentialCopy(fixture.Sink);
        var pending = contribution.InitialSnapshot!.Members.Where(member => member.RelativePath.EndsWith(suffix, StringComparison.Ordinal)).ToArray();
        Assert.Equal(4, pending.Length);
        Assert.All(pending, member =>
        {
            Assert.Equal(InitialProfileBaselinePresence.CopiedPresent, member.Presence);
            Assert.Equal(0L, member.ByteLength); Assert.NotNull(member.OutputSlot);
            Assert.Equal(InitialDraftKeyAssociation.NotApplicable, member.DraftKeyAssociation); Assert.Null(member.DraftKeyName);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Array.Empty<byte>())), member.Sha256);
        });
        Assert.Equal(11, fixture.Sink.FactsCalls); Assert.Equal(1, fixture.Sink.Writes);
        Assert.Empty(contribution.InitialSnapshot.Providers);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task InitialProviderMappingPreservesPlanOrderCaseAndKeyOnlyRowsWithoutRelabellingLocalIndex(bool reverseRows)
    {
        var fixture = new Fixture();
        var upper = "cloud-session.v1." + new string('A', 64);
        var lower = "cloud-session.v1." + new string('a', 64);
        fixture.AddProvider(reverseRows ? lower : upper, 17); fixture.AddProvider(reverseRows ? upper : lower, 31);
        var contribution = await fixture.Start(); contribution.InvokeOriginalConfidentialCopy(fixture.Sink);
        var providers = contribution.InitialSnapshot!.Providers;
        Assert.Equal(2, providers.Count); Assert.Equal(reverseRows ? lower : upper, providers[0].Name);
        Assert.Equal(reverseRows ? upper : lower, providers[1].Name);
        Assert.Equal(0, providers[0].ContributionOrdinal); Assert.Equal(1, providers[1].ContributionOrdinal);
        Assert.Equal(17, contribution.ActualProviderObservation(0).ProviderContributionIndex);
        Assert.Equal(31, contribution.ActualProviderObservation(1).ProviderContributionIndex);
        Assert.All(fixture.Source.Plan.Providers, provider => Assert.Equal(1, provider.Projections));
        Assert.DoesNotContain("secret-payload", Encoding.UTF8.GetString(fixture.Sink.Metadata!));
    }

    [Theory]
    [InlineData("committed", true)] [InlineData("pending", true)] [InlineData("pending", false)]
    [InlineData("absent", false)]
    public async Task DraftAssociationUsesOnlyTheExactReceivedInitialKeyAndRetainsRawPending(string kind, bool withKey)
    {
        var fixture = new Fixture(); var partition = new string('a', 64); var key = "cloud-drafts.v1." + partition;
        var path = "connected-drafts/" + partition + "-" + new string('b', 64) + ".draft";
        if (kind == "pending") path += "." + new string('c', 32) + ".tmp";
        fixture.AddFile(path, kind == "absent" ? null : kind == "pending" ? [] : new byte[28]);
        if (withKey) fixture.AddProvider(key, 41);
        var contribution = await fixture.Start(); contribution.InvokeOriginalConfidentialCopy(fixture.Sink);
        var member = Assert.Single(contribution.InitialSnapshot!.Members, item => item.RelativePath == path);
        Assert.Equal(key, member.DraftKeyName);
        Assert.Equal(kind == "absent" ? InitialDraftKeyAssociation.NotApplicable
            : withKey ? InitialDraftKeyAssociation.ExactKeyReceived : InitialDraftKeyAssociation.ExactKeyNotInInitialProviderRoster,
            member.DraftKeyAssociation);
        if (kind == "pending") { Assert.Equal(0L, member.ByteLength); Assert.Equal(InitialProfileBaselineFileClass.PendingDraft, member.FileClass); }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task CommittedDraftCannotUseAnAbsentOrCaseFoldedCurrentKey(bool uppercaseOnly)
    {
        var fixture = new Fixture(); var partition = new string('a', 64);
        fixture.AddFile("connected-drafts/" + partition + "-" + new string('b', 64) + ".draft", new byte[28]);
        if (uppercaseOnly) fixture.AddProvider("cloud-drafts.v1." + partition.ToUpperInvariant(), 5);
        var contribution = await fixture.Start(); Assert.Throws<InvalidDataException>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink));
        Assert.Equal(0, fixture.Sink.Writes); Assert.Null(contribution.InitialSnapshot);
        Assert.NotNull(contribution.FirstFailure); Assert.Equal(uppercaseOnly ? 1 : 0, fixture.Source.Plan.Providers.Count);
    }

    [Theory]
    [InlineData("owner")] [InlineData("reference")] [InlineData("sink")] [InlineData("version")]
    [InlineData("phase")] [InlineData("length")] [InlineData("absence")]
    public async Task MismatchedFactsOrIncompleteAcceptedBytesRefuseWithoutPublishingOrRetry(string fault)
    {
        var fixture = new Fixture(); fixture.Sink.Fault = fault;
        if (fault == "absence") fixture.File("aquavelle.db").Bytes = null;
        var contribution = await fixture.Start();
        Assert.ThrowsAny<Exception>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink));
        Assert.Equal(0, fixture.Sink.Writes); Assert.False(contribution.MetadataWriteReturned);
        var calls = fixture.Sink.FactsCalls; var prefixCalls = fixture.Sink.PrefixCalls;
        Assert.Throws<InvalidOperationException>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink));
        Assert.Equal(calls, fixture.Sink.FactsCalls); Assert.Equal(prefixCalls, fixture.Sink.PrefixCalls);
        Assert.Same(contribution.FirstFailure, fixture.Errors.First);
    }

    [Fact]
    public async Task AThrownPrefixRetainsItsActualPartialDestinationAndOriginalFirst()
    {
        var fixture = new Fixture(); var first = new IOException("Original accepted-prefix observation failed");
        fixture.Sink.PrefixFailure = first; var recorder = new ApplicationException("Failure recorder failed"); fixture.Errors.Throw = recorder;
        var contribution = await fixture.Start();
        Assert.Same(first, Assert.Throws<IOException>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink)));
        Assert.Equal((byte)0x7f, contribution.ActualPrefixDestination.Span[0]);
        Assert.Same(first, contribution.FirstFailure); Assert.Same(recorder, contribution.FailureRecorderFailure);
        Assert.Equal(1, fixture.Sink.PrefixCalls); Assert.Equal(2, contribution.MemberRequestAttempts);
        Assert.Equal(0, fixture.Sink.Writes); Assert.Null(contribution.InitialSnapshot);
    }

    [Fact]
    public async Task ProviderPartialCopyStaysRetainedAndCannotBeProjectedAgain()
    {
        var fixture = new Fixture(); var provider = fixture.AddProvider("cloud-session.v1." + new string('A', 64), 5);
        var first = new IOException("Original logical account copy failed"); provider.Failure = first;
        var contribution = await fixture.Start();
        Assert.Same(first, Assert.Throws<IOException>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink)));
        Assert.Equal((byte)'p', contribution.ActualServiceDestination(0).Span[0]);
        Assert.Equal((byte)'a', contribution.ActualAccountDestination(0).Span[0]);
        Assert.Equal(1, provider.Projections); Assert.Equal(0, fixture.Sink.Writes);
        Assert.Same(first, Assert.Throws<IOException>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink)));
        Assert.Equal(1, provider.Projections); Assert.Same(first, contribution.FirstFailure);
    }

    [Theory]
    [InlineData("provider-owner")] [InlineData("provider-reference")] [InlineData("provider-local-index")]
    [InlineData("unknown-name")] [InlineData("missing-fixed-row")]
    public async Task InvalidProviderMappingOrIncompleteSupportedRosterRefusesWholeMetadata(string fault)
    {
        var fixture = new Fixture();
        if (fault == "missing-fixed-row") fixture.Source.Plan.Files.Remove(fixture.File("aquavelle.db-wal"));
        else
        {
            fixture.AddProvider(fault == "unknown-name" ? "unknown-account" : "cloud-session.v1." + new string('A', 64), 9).Fault = fault;
            if (fault == "provider-local-index") fixture.AddProvider("cloud-session.v1." + new string('B', 64), 9);
        }
        var contribution = await fixture.Start(); Assert.ThrowsAny<Exception>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink));
        Assert.Equal(0, fixture.Sink.Writes); Assert.NotNull(contribution.FirstFailure);
    }

    [Fact]
    public async Task ExplicitRequestBudgetRefusesBeforeAnUnfundedPrefixCall()
    {
        var fixture = new Fixture(); fixture.File("aquavelle.db").Bytes = new byte[128];
        var contribution = fixture.Create(maximumRequests: fixture.Limits.MaximumMembers);
        await contribution.StartOriginalCapture(fixture.Errors);
        Assert.Throws<InvalidOperationException>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink));
        Assert.Equal(1, contribution.MemberRequestAttempts); Assert.Equal(1, fixture.Sink.FactsCalls);
        Assert.Equal(0, fixture.Sink.PrefixCalls); Assert.Equal(0, fixture.Sink.Writes);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ActualWriteAndLaterScopeFailureRetainTheirDistinctKnownOutcomes(bool afterWrite)
    {
        var fixture = new Fixture(); var first = new IOException("Original metadata operation failed");
        if (afterWrite) { fixture.Scope.FailAt = 3; fixture.Scope.Failure = first; } else fixture.Sink.WriteFailure = first;
        var contribution = await fixture.Start();
        Assert.Same(first, Assert.Throws<IOException>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink)));
        Assert.Equal(1, fixture.Sink.Writes); Assert.Equal(afterWrite, contribution.MetadataWriteReturned);
        Assert.NotNull(contribution.InitialSnapshot); Assert.Same(first, contribution.FirstFailure);
        Assert.Same(first, Assert.Throws<IOException>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink)));
        Assert.Equal(1, fixture.Sink.Writes);
    }

    [Fact]
    public async Task EndingOnlyItsReadUseCannotCloseOriginalOwnersOrSupplyRecoveryAuthority()
    {
        var fixture = new Fixture(); var contribution = await fixture.Start(); contribution.ReturnOriginalBaselineReadUseOnce();
        Assert.Equal(0, fixture.Scope.Returns); Assert.Equal(0, fixture.Source.Reads);
        Assert.Throws<InvalidOperationException>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink));
        Assert.Throws<InvalidOperationException>(contribution.ReturnOriginalBaselineReadUseOnce);
        Assert.Throws<NotSupportedException>(contribution.VerifyOriginalRetainedRecovery);
        Assert.Throws<InvalidOperationException>(() => { _ = contribution.StartOriginalCapture(fixture.Errors); });
        Assert.Same(contribution, await contribution.OriginalCaptureTask);
    }

    [Fact]
    public async Task FirstFactFailureRetainsTheActualSinkWithoutDiscoveryOrReplacementPlan()
    {
        var fixture = new Fixture(); var first = new IOException("actual first copied-member fact");
        fixture.Sink.FactsFailure = first; var contribution = await fixture.Start();
        Assert.Same(first, Assert.Throws<IOException>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink)));
        Assert.Same(fixture.Sink, contribution.OriginalOutput); Assert.Null(contribution.OriginalSealedPlan);
        Assert.Null(contribution.InitialSnapshot); Assert.Same(first, contribution.FirstFailure);
        Assert.Equal(1, fixture.Sink.FactsCalls); Assert.Equal(new[] { 0 }, fixture.Sink.FactsRequests);
        Assert.Equal(0, fixture.Source.Reads); Assert.Equal(0, fixture.Sink.PrefixCalls); Assert.Equal(0, fixture.Sink.Writes);
    }

    [Fact]
    public async Task ChangedPlanBetweenActualFactsRetainsFirstPlanAndRefusesExactReferenceMismatch()
    {
        var fixture = new Fixture(); var firstPlan = new Plan(fixture);
        firstPlan.Files.AddRange(fixture.Source.Plan.Files); fixture.Sink.FirstPlanOverride = firstPlan;
        var contribution = await fixture.Start(); firstPlan.Metadata = contribution;
        Assert.Throws<InvalidOperationException>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink));
        Assert.Same(fixture.Sink.FirstPlanOverride, contribution.OriginalSealedPlan);
        Assert.NotSame(fixture.Source.Plan, contribution.OriginalSealedPlan); Assert.Null(contribution.InitialSnapshot);
        Assert.Equal(2, fixture.Sink.FactsCalls); Assert.Equal(new[] { 0, 1 }, fixture.Sink.FactsRequests);
        Assert.Equal(0, fixture.Source.Reads); Assert.NotEmpty(fixture.Sink.PrefixRequests);
        Assert.All(fixture.Sink.PrefixRequests, member => Assert.Equal(0, member)); Assert.Equal(0, fixture.Sink.Writes);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task SwallowedOriginalScopeReentryPoisonsTheOuterCopyBeforeAnyMemberOrSinkWrite(bool returnReadUse)
    {
        var fixture = new Fixture(); var contribution = await fixture.Start(); Exception? reentry = null;
        fixture.Scope.OnCheck = () => reentry = Assert.Throws<InvalidOperationException>(() =>
        {
            if (returnReadUse) contribution.ReturnOriginalBaselineReadUseOnce();
            else contribution.CheckOriginalCurrentness();
        });
        Assert.Same(Assert.Throws<InvalidOperationException>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink)), reentry);
        Assert.Same(reentry, contribution.FirstFailure); Assert.Same(reentry, fixture.Errors.First);
        Assert.Equal(1, fixture.Errors.Calls); Assert.Equal(1, fixture.Scope.Checks);
        Assert.Equal(0, fixture.Sink.FactsCalls); Assert.Equal(0, fixture.Sink.PrefixCalls); Assert.Equal(0, fixture.Sink.Writes);
        Assert.False(contribution.MetadataWriteReturned); Assert.Null(contribution.InitialSnapshot);
        Assert.Same(reentry, Assert.Throws<InvalidOperationException>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink)));
        contribution.ReturnOriginalBaselineReadUseOnce(); // The refused nested caller did not release or consume this owner.
        Assert.Equal(0, fixture.Scope.Returns); Assert.Equal(1, fixture.Scope.Checks); Assert.Equal(0, fixture.Sink.Writes);
    }

    [Fact]
    public async Task FailureRecorderReentryIsBoundedAndRetainsItsSeparateOriginalRefusal()
    {
        var fixture = new Fixture(); var contribution = await fixture.Start(); Exception? original = null, recorder = null;
        fixture.Scope.OnCheck = () => original = Assert.Throws<InvalidOperationException>(contribution.CheckOriginalCurrentness);
        fixture.Errors.OnReceive = () =>
        {
            var actual = Assert.Throws<InvalidOperationException>(contribution.ReturnOriginalBaselineReadUseOnce);
            recorder = actual; throw actual;
        };
        Assert.Same(Assert.Throws<InvalidOperationException>(() => contribution.InvokeOriginalConfidentialCopy(fixture.Sink)), original);
        Assert.Same(original, contribution.FirstFailure); Assert.Same(original, fixture.Errors.First);
        Assert.Same(recorder, contribution.LaterFailure); Assert.Same(recorder, contribution.FailureRecorderFailure);
        Assert.Equal(1, fixture.Errors.Calls); Assert.Equal(0, fixture.Sink.FactsCalls); Assert.Equal(0, fixture.Sink.Writes);
    }

    [Fact]
    public async Task CurrentnessPreservesEarlierSwallowedReentryBeforeTheScopeLaterError()
    {
        var fixture = new Fixture(); var contribution = await fixture.Start(); Exception? reentry = null;
        var later = new IOException("original scope after swallowed nested refusal");
        fixture.Scope.OnCheck = () =>
        {
            reentry = Assert.Throws<InvalidOperationException>(contribution.ReturnOriginalBaselineReadUseOnce);
            throw later;
        };
        Assert.Same(Assert.Throws<InvalidOperationException>(contribution.CheckOriginalCurrentness), reentry);
        Assert.Same(reentry, contribution.FirstFailure); Assert.Same(later, contribution.LaterFailure);
        Assert.Same(reentry, fixture.Errors.First); Assert.Equal(1, fixture.Errors.Calls);
        Assert.Equal(0, fixture.Sink.FactsCalls); Assert.Equal(0, fixture.Sink.Writes);
    }

    private sealed class Fixture
    {
        internal readonly object Owner = new(), BaselineOwner = new(), ProviderOwner = new();
        internal const string SelectedService = "com.innvt.aquavelle.cloud-session";
        internal string Service => SelectedService;
        internal readonly InitialProfileBaselineMetadataLimits Limits = new(32, 8, 65536, 1024 * 1024);
        internal readonly Scope Scope = new(); internal readonly Errors Errors = new();
        internal readonly Discovery Source; internal readonly Sink Sink;
        internal Fixture()
        {
            Source = new(new Plan(this)); Sink = new(this);
            foreach (var path in new[] { "aquavelle.db", "aquavelle.db-shm", "aquavelle.db-wal", "gateway.json", "language.json", "language.json.aqpack.json", "presentation.json" })
                AddFile(path, Encoding.UTF8.GetBytes(path));
        }
        internal FileRow File(string path) => Source.Plan.Files.Single(row => row.Path == path);
        internal void AddFile(string path, byte[]? bytes) { Source.Plan.Files.Add(new(path, bytes)); Source.Plan.Files.Sort((a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path)); }
        internal Provider AddProvider(string name, int localIndex)
        { var provider = new Provider(this, name, localIndex, 200 + Source.Plan.Providers.Count); Source.Plan.Providers.Add(provider); return provider; }
        internal InitialProfileBaselineMetadataContribution Create(int maximumRequests = 256)
        {
            var result = new InitialProfileBaselineMetadataContribution(Owner, BaselineOwner, ProviderOwner, 9,
                Scope, Service, Limits, 1000, maximumRequests, 4);
            Source.Plan.Metadata = result; return result;
        }
        internal async Task<InitialProfileBaselineMetadataContribution> Start()
        { var result = Create(); await result.StartOriginalCapture(Errors); return result; }
    }
    private sealed class FileRow(string path, byte[]? bytes)
    { internal string Path = path; internal byte[]? Bytes = bytes; internal readonly object Reference = new(); }
    private sealed class Discovery(Plan plan) : IOriginalProfileBaselineDiscoverySource
    {
        internal readonly Plan Plan = plan; internal int Reads;
        public void DiscoverAndSealOriginalExistingPlan(IOriginalBaselineReferenceCensus sameReceivedCensus) => throw new NotSupportedException();
        public IOriginalBaselineSealedPlan ReceiveOriginalSealedPlan() { Reads++; return Plan; }
    }
    private sealed class Plan(Fixture fixture) : IOriginalBaselineSealedPlan
    {
        internal readonly List<FileRow> Files = []; internal readonly List<Provider> Providers = [];
        internal InitialProfileBaselineMetadataContribution Metadata = null!;
        public object OriginalOwnerFrame => fixture.BaselineOwner;
        public ulong OriginalBindingVersion => 9;
        public int StorageMemberCount => Files.Count;
        public OriginalBaselineDiscoveredStorageMember ReadStorageMember(int index)
        {
            var row = Files[index]; var path = row.Path; var kind = InitialProfileBaselineManifestCodec.ClassifyPath(path);
            var draft = kind is InitialProfileBaselineFileClass.CommittedDraft or InitialProfileBaselineFileClass.PendingDraft;
            var memberKind = kind switch
            {
                InitialProfileBaselineFileClass.DatabaseWal => OriginalBaselineMemberKind.Wal,
                InitialProfileBaselineFileClass.DatabaseShm => OriginalBaselineMemberKind.Shm,
                InitialProfileBaselineFileClass.PendingDraft or InitialProfileBaselineFileClass.PendingLanguage or InitialProfileBaselineFileClass.PendingLanguagePack
                    or InitialProfileBaselineFileClass.PendingPresentation or InitialProfileBaselineFileClass.PendingGateway => OriginalBaselineMemberKind.RecoveryData,
                _ => OriginalBaselineMemberKind.CurrentData
            };
            return new(fixture.BaselineOwner, row.Reference, draft ? 1 : 0,
                Encoding.UTF8.GetBytes(path[(path.LastIndexOf('/') + 1)..]), Encoding.UTF8.GetBytes(path), draft ? 3 : index,
                memberKind, OriginalBaselineAbsencePolicy.PreserveConfirmedAbsent, index, 0, draft ? 64 : 0, row.Bytes is null);
        }
        public int ContributionCount => Providers.Count + 1;
        public IOriginalBaselineContribution ReadContribution(int index) => index < Providers.Count ? Providers[index] : Metadata;
        private int[] Slots => Files.Select((row, index) => (row, index)).Where(pair => pair.row.Bytes is not null).Select(pair => pair.index)
            .Concat(Providers.Select(provider => provider.OutputSlot)).Append(1000).ToArray();
        public int ActiveOutputCount => Slots.Length;
        public int ReadActiveOutputSlot(int index) => Slots[index];
    }
    private sealed class Sink(Fixture fixture) : IOriginalBaselineByteSink, IOriginalBaselineCopiedMemberFacts
    {
        internal int FactsCalls, PrefixCalls, Writes; internal string? Fault; internal Exception? PrefixFailure, WriteFailure, FactsFailure;
        internal IOriginalBaselineSealedPlan? FirstPlanOverride; internal readonly List<int> FactsRequests = [];
        internal byte[]? Metadata; internal readonly List<int> PrefixRequests = [];
        public void WriteOriginalBytes(ReadOnlySpan<byte> bytes) { Writes++; if (WriteFailure is { } error) throw error; Metadata = bytes.ToArray(); }
        public OriginalBaselineCopiedMemberFacts ReadOriginalCopiedMemberFacts(object originalRequestOwner, int ordinal)
        {
            FactsCalls++; FactsRequests.Add(ordinal); Assert.Same(fixture.Owner, originalRequestOwner);
            if (FactsFailure is { } error) throw error;
            var plan = fixture.Source.Plan; var member = plan.ReadStorageMember(ordinal); var bytes = plan.Files[ordinal].Bytes;
            return new(Fault == "owner" ? new object() : fixture.BaselineOwner, ordinal == 0 ? FirstPlanOverride ?? plan : plan, member.OriginalOwnerFrame,
                Fault == "reference" ? new object() : member.OriginalReference,
                Fault == "sink" ? new Sink(fixture) : this, Fault == "version" ? 10UL : 9UL, ordinal,
                bytes is null ? Fault == "absence" ? ordinal : -1 : ordinal,
                bytes is null ? OriginalBaselineCopiedMemberDisposition.KnownAbsent : OriginalBaselineCopiedMemberDisposition.CopiedPresent,
                bytes is null ? 0 : checked((ulong)bytes.Length + (Fault == "length" ? 1UL : 0)),
                bytes is null ? 0 : (bytes.Length + 3) / 4, Fault == "phase" && ordinal > 0 ? 1 : 0);
        }
        public int CopyOriginalAcceptedMemberPrefix(object owner, int member, int prefix, byte[] destination, int offset)
        {
            PrefixCalls++; PrefixRequests.Add(member); Assert.Same(fixture.Owner, owner);
            if (PrefixFailure is { } error) { destination[offset] = 0x7f; throw error; }
            var bytes = fixture.Source.Plan.Files[member].Bytes!; var count = Math.Min(4, bytes.Length - prefix * 4);
            Array.Copy(bytes, prefix * 4, destination, offset, count); return count;
        }
    }
    private sealed class Provider(Fixture fixture, string name, int localIndex, int slot) : IOriginalBaselineContribution, IOriginalBaselineProviderLogicalMetadata
    {
        private readonly object _row = new(); internal int Projections; internal string? Fault; internal Exception? Failure;
        public object OriginalOwnerFrame => fixture.ProviderOwner;
        public object OriginalReference => _row;
        public OriginalBaselineContributionKind Kind => OriginalBaselineContributionKind.ExistingCredential;
        public OriginalBaselineContributionMode Mode => OriginalBaselineContributionMode.PrivateCopy;
        public int OutputSlot => slot;
        public Task<IOriginalBaselineContributionCapture> StartOriginalCapture(IOriginalBaselineFailureReceiver errors) => throw new NotSupportedException();
        public OriginalBaselineProviderLogicalMetadataObservation CopyOriginalReceivedLogicalMetadata(IOriginalBaselineByteSink sink,
            OriginalBaselineProviderLogicalMetadataReceiver receiver, byte[] service, byte[] account)
        {
            Projections++; Assert.Same(fixture.Owner, receiver.OriginalOwnerFrame);
            Assert.NotSame(service, account); Assert.Equal(1024, service.Length); Assert.Equal(1024, account.Length);
            if (Failure is { } error) { service[0] = (byte)'p'; account[0] = (byte)'a'; throw error; }
            var serviceBytes = Encoding.UTF8.GetBytes(fixture.Service); var nameBytes = Encoding.UTF8.GetBytes(name);
            serviceBytes.CopyTo(service, 0); nameBytes.CopyTo(account, 0);
            return new(fixture.BaselineOwner, Fault == "provider-owner" ? new object() : fixture.ProviderOwner,
                fixture.Source.Plan, this, Fault == "provider-reference" ? new object() : _row, receiver, sink, 9,
                localIndex, slot, 1000, 0, serviceBytes.Length, nameBytes.Length, OriginalBaselineProviderMetadataSampleKind.InitialReceivedBaselineSample);
        }
    }
    private sealed class Scope : IOriginalBaselineConsistencyScope
    {
        public object OriginalOwnerFrame { get; } = new(); internal int Checks, Returns, FailAt; internal Exception? Failure; internal Action? OnCheck;
        public void CheckOriginalContinuingScope() { Checks++; OnCheck?.Invoke(); if (Checks == FailAt) throw Failure!; }
        public void InvokeOriginalConsistentCapture(Action capture) => throw new InvalidOperationException("The adapter must not create another consistency invocation.");
        public void InvokeOriginalBeforeMigrationCheck(Action check) => throw new InvalidOperationException("The adapter does not admit migration.");
        public void ReturnOriginalBaselineReadUseOnce() { Returns++; throw new InvalidOperationException("The original caller owns this return."); }
    }
    private sealed class Errors : IOriginalBaselineFailureReceiver
    {
        internal Exception? First, Throw; internal Action? OnReceive; internal int Calls;
        public void ReceiveOriginalFailure(object receiver, Exception first, Exception? later)
        { Calls++; First ??= first; OnReceive?.Invoke(); if (Throw is { } error) throw error; }
    }
}

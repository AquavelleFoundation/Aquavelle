// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Recovery;
using Aquavelle.Application.Services;
using Innvt.Framework.Abstractions.Lifecycle;

namespace Aquavelle.UI.Tests.Recovery;

// Pure real-contract selection cases only. Synthetic references/outputs supply no native
// owner, capture, absence, SQLite consistency, provider census or lifetime authority.
public sealed class LocalProfileBaselineFixedStorageSelectionTests
{
    [Fact]
    public void AppendingPreservesOwnersAliasedReferencesOrderAndCallerSnapshots()
    {
        var owner = new object(); var firstOwner = new object(); var secondOwner = new object();
        var sharedReference = new object(); var binder = new RefusingBinder();
        var first = new OriginalBaselineStorageMember(firstOwner, sharedReference, "retained-first.bin",
            OriginalBaselineMemberKind.RecoveryData, OriginalBaselineAbsencePolicy.RefuseMissing, 0);
        var second = new OriginalBaselineStorageMember(secondOwner, sharedReference, "retained-second.bin",
            OriginalBaselineMemberKind.LegacyData, OriginalBaselineAbsencePolicy.RefuseMissing, 2);
        var firstRule = OtherRule(9); var secondRule = OtherRule(3);
        var oldMembers = new[] { first, second }; var oldRules = new[] { firstRule, secondRule };
        var original = new OriginalBaselineDiscoverySelection(oldMembers, oldRules, binder);
        object[] references = [sharedReference, sharedReference, sharedReference, sharedReference, sharedReference, sharedReference, sharedReference];
        int[] slots = [12, 3, 15, 1, 7, 9, 5]; var expectedSlots = (int[])slots.Clone();
        var destination = Destination(20); var originalOutput = destination.Outputs[19];

        var selected = LocalProfileBaselineFixedStorageSelection.AppendRequiredFixedMembers(
            original, owner, references, slots, destination);

        Assert.Equal(9, selected.FixedStorageMembers.Count);
        Assert.Same(first, selected.FixedStorageMembers[0]); Assert.Same(second, selected.FixedStorageMembers[1]);
        Assert.Same(firstOwner, selected.FixedStorageMembers[0].OriginalOwnerFrame);
        Assert.Same(secondOwner, selected.FixedStorageMembers[1].OriginalOwnerFrame);
        var leaves = ExpectedLeaves();
        OriginalBaselineMemberKind[] kinds = [OriginalBaselineMemberKind.CurrentData, OriginalBaselineMemberKind.Wal,
            OriginalBaselineMemberKind.Shm, OriginalBaselineMemberKind.CurrentData, OriginalBaselineMemberKind.CurrentData,
            OriginalBaselineMemberKind.CurrentData, OriginalBaselineMemberKind.CurrentData];
        for (var index = 0; index < 7; index++)
        {
            var member = selected.FixedStorageMembers[index + 2];
            Assert.Same(owner, member.OriginalOwnerFrame); Assert.Same(sharedReference, member.OriginalReference);
            Assert.Equal(leaves[index], member.SingleLeaf); Assert.Equal(kinds[index], member.Kind);
            Assert.Equal(OriginalBaselineAbsencePolicy.PreserveConfirmedAbsent, member.AbsencePolicy);
            Assert.Equal(expectedSlots[index], member.OutputSlot);
            references[index] = new object(); slots[index] = -1;
        }
        oldMembers[0] = second; oldMembers[1] = first; oldRules[0] = secondRule; oldRules[1] = firstRule;
        Assert.Same(first, selected.FixedStorageMembers[0]); Assert.Same(second, selected.FixedStorageMembers[1]);
        Assert.Same(firstRule, selected.Rules[0]); Assert.Same(secondRule, selected.Rules[1]);
        Assert.Equal(new[] { 9, 3 }, selected.Rules.Select(rule => rule.Id));
        Assert.Same(first, original.FixedStorageMembers[0]); Assert.Same(second, original.FixedStorageMembers[1]);
        Assert.Same(firstRule, original.Rules[0]); Assert.Same(secondRule, original.Rules[1]);
        for (var index = 0; index < 7; index++)
        {
            Assert.Same(sharedReference, selected.FixedStorageMembers[index + 2].OriginalReference);
            Assert.Equal(expectedSlots[index], selected.FixedStorageMembers[index + 2].OutputSlot);
        }
        Assert.Equal(20, destination.Outputs.Count); Assert.Same(originalOutput, destination.Outputs[19]);
        Assert.Same(binder, selected.OriginalProviderBinder); Assert.Same(binder, original.OriginalProviderBinder);
        Assert.Equal(0, binder.Calls);
    }

    [Theory]
    [InlineData("selection")] [InlineData("owner")] [InlineData("references")]
    [InlineData("slots")] [InlineData("destination")]
    public void NullOperandsCannotSupplyDefaultResources(string missing)
    {
        var binder = new RefusingBinder(); var original = new OriginalBaselineDiscoverySelection([], [], binder);
        Assert.Throws<ArgumentNullException>(() => LocalProfileBaselineFixedStorageSelection.AppendRequiredFixedMembers(
            missing == "selection" ? null! : original, missing == "owner" ? null! : new object(),
            missing == "references" ? null! : References(), missing == "slots" ? null! : Slots(),
            missing == "destination" ? null! : Destination(12)));
        Assert.Empty(original.FixedStorageMembers); Assert.Empty(original.Rules); Assert.Equal(0, binder.Calls);
    }

    [Theory]
    [InlineData("references-short")] [InlineData("references-long")]
    [InlineData("slots-short")] [InlineData("slots-long")]
    [InlineData("null-reference")] [InlineData("negative-slot")]
    [InlineData("equal-capacity")] [InlineData("duplicate-slot")]
    [InlineData("existing-slot")] [InlineData("selected-null")]
    [InlineData("leaf")]
    public void InvalidMemberOrOutputSelectionRefusesWithoutChangingTheOriginal(string invalid)
    {
        var owner = new object(); var binder = new RefusingBinder();
        var references = References(); var slots = Slots(); var destination = Destination(12, invalid == "selected-null" ? 3 : -1);
        var existing = new OriginalBaselineStorageMember(new object(), new object(),
            invalid == "leaf" ? "language.json.aqpack.json" : "retained.bin",
            OriginalBaselineMemberKind.RecoveryData, OriginalBaselineAbsencePolicy.RefuseMissing,
            invalid == "existing-slot" ? 3 : 11);
        var rule = OtherRule(19); var original = new OriginalBaselineDiscoverySelection([existing], [rule], binder);
        if (invalid == "references-short") references = references[..6];
        if (invalid == "references-long") references = [.. references, new object()];
        if (invalid == "slots-short") slots = slots[..6];
        if (invalid == "slots-long") slots = [.. slots, 7];
        if (invalid == "null-reference") references[4] = null!;
        if (invalid == "negative-slot") slots[5] = -1;
        if (invalid == "equal-capacity") slots[5] = destination.Outputs.Count;
        if (invalid == "duplicate-slot") slots[6] = slots[2];

        Assert.ThrowsAny<ArgumentException>(() => LocalProfileBaselineFixedStorageSelection.AppendRequiredFixedMembers(
            original, owner, references, slots, destination));

        Assert.Same(existing, Assert.Single(original.FixedStorageMembers)); Assert.Same(rule, Assert.Single(original.Rules));
        Assert.Same(binder, original.OriginalProviderBinder); Assert.Equal(0, binder.Calls);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void CountsChangingDuringFixedCopyCannotPublishAPartialSelection(bool changeSlots)
    {
        var binder = new RefusingBinder(); var original = new OriginalBaselineDiscoverySelection([], [], binder);
        var references = new CountChangesAfterReads<object>(References(), !changeSlots);
        var slots = new CountChangesAfterReads<int>(Slots(), changeSlots);
        Assert.Throws<InvalidOperationException>(() => LocalProfileBaselineFixedStorageSelection.AppendRequiredFixedMembers(
            original, new object(), references, slots, Destination(12)));
        Assert.Equal(7, references.Reads); Assert.Equal(7, slots.Reads);
        Assert.Empty(original.FixedStorageMembers); Assert.Empty(original.Rules); Assert.Equal(0, binder.Calls);
    }

    [Fact]
    public void FixedDescriptorsComposeWithBothExistingAppDiscoveryPolicies()
    {
        var binder = new RefusingBinder(); var firstRule = OtherRule(9); var secondRule = OtherRule(3);
        var original = new OriginalBaselineDiscoverySelection([], [firstRule, secondRule], binder);
        var fixedSelection = LocalProfileBaselineFixedStorageSelection.AppendRequiredFixedMembers(
            original, new object(), References(), Slots(), Destination(16));
        var drafts = LocalProfileBaselineDraftDiscoverySelection.AppendConnectedDraftRules(fixedSelection, 10, 11, 12);
        var all = LocalProfileBaselineSettingsRecoverySelection.AppendSettingsRecoveryRules(drafts, 13, 14, 15, 16);

        Assert.Equal(ExpectedLeaves(), all.FixedStorageMembers.Select(member => member.SingleLeaf));
        Assert.Equal(7, all.FixedStorageMembers.Count); Assert.Equal(9, all.Rules.Count);
        for (var index = 0; index < 7; index++) Assert.Same(fixedSelection.FixedStorageMembers[index], all.FixedStorageMembers[index]);
        Assert.Equal(new[] { 9, 3, 10, 11, 12, 13, 14, 15, 16 }, all.Rules.Select(rule => rule.Id));
        for (var index = 0; index < drafts.Rules.Count; index++) Assert.Same(drafts.Rules[index], all.Rules[index]);
        Assert.Same(firstRule, all.Rules[0]); Assert.Same(secondRule, all.Rules[1]);
        Assert.Same(binder, all.OriginalProviderBinder); Assert.Equal(0, binder.Calls);
        Assert.Empty(original.FixedStorageMembers); Assert.Equal(2, original.Rules.Count);
    }

    private static object[] References() => [new object(), new object(), new object(), new object(), new object(), new object(), new object()];
    private static int[] Slots() => [0, 1, 2, 3, 4, 5, 6];

    private static string[] ExpectedLeaves()
    {
        var identity = LocalStorageIdentity.ForDevelopment("synthetic-fixed-selection");
        var database = Path.GetFileName(identity.DatabasePath); var language = Path.GetFileName(identity.LanguagePreferencesPath);
        return [database, database + "-wal", database + "-shm", language, language + ".aqpack.json",
            Path.GetFileName(identity.PresentationPreferencesPath), Path.GetFileName(identity.CloudConfigurationPath)];
    }

    private static OriginalBaselineDestinationSelection Destination(int count, int missing = -1)
    {
        var outputs = new OriginalBaselineOutputSelection[count];
        for (var index = 0; index < count; index++)
            outputs[index] = index == missing ? null! : new("temporary-" + index, "published-" + index, 128, 1, 1, 1);
        return new("selected-private-output", OriginalBaselineDestinationOwner.EffectiveUserOnly, outputs);
    }

    private static OriginalBaselineDiscoveryRule OtherRule(int id)
    {
        var leaf = "retained-" + id + ".tmp";
        return new(id, -1, OriginalBaselineDiscoveryRuleKind.StorageMember, OriginalBaselineDiscoveryOwner.EffectiveUserOnly,
            [new(OriginalBaselineNameSegmentKind.ExactLiteral, leaf.Length, leaf)],
            OriginalBaselineMemberKind.RecoveryData, OriginalBaselineAbsencePolicy.RefuseMissing);
    }

    private sealed class RefusingBinder : IOriginalBaselineProviderPlanBinder
    {
        internal int Calls;
        public void BindOriginalExistingContributions(IOriginalBaselineReferenceCensus sameCensus,
            IOriginalBaselineDiscoveredStorageRoster sameRoster, IOriginalBaselineContributionPlanSink fixedSink)
        { Calls++; throw new InvalidOperationException("Selection must not enter the original provider binder."); }
    }

    private sealed class CountChangesAfterReads<T>(T[] items, bool change) : IReadOnlyList<T>
    {
        internal int Reads;
        public int Count => change && Reads == 7 ? items.Length + 1 : items.Length;
        public T this[int index] { get { Reads++; return items[index]; } }
        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)items).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

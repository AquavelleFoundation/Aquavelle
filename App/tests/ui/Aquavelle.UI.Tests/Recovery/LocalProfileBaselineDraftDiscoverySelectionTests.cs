// SPDX-License-Identifier: MPL-2.0
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Recovery;
using Aquavelle.UI.Features.Connected;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Recovery;

// Authored pure-selection/actual draft-writer substitution cases. The test-only grammar
// interpretation is not the native discovery engine, absence evidence or a capture grant.
public sealed class LocalProfileBaselineDraftDiscoverySelectionTests
{
    [Fact]
    public void AppendingPreservesEveryOriginalMemberRuleAndBinderWithoutInvokingThem()
    {
        var owner = new object(); var binder = new RefusingBinder();
        var firstMember = new OriginalBaselineStorageMember(owner, new object(), "presentation.json",
            OriginalBaselineMemberKind.CurrentData, OriginalBaselineAbsencePolicy.RefuseMissing, 5);
        var secondMember = new OriginalBaselineStorageMember(owner, new object(), "aquavelle.db",
            OriginalBaselineMemberKind.CurrentData, OriginalBaselineAbsencePolicy.RefuseMissing, 1);
        var firstRule = OtherRule(9);
        var secondRule = new OriginalBaselineDiscoveryRule(3, -1,
            OriginalBaselineDiscoveryRuleKind.StorageMember, OriginalBaselineDiscoveryOwner.EffectiveUserOnly,
            [new(OriginalBaselineNameSegmentKind.ExactLiteral, 24, "gateway.json.pending.tmp")],
            OriginalBaselineMemberKind.RecoveryData, OriginalBaselineAbsencePolicy.RefuseMissing);
        var memberInput = new[] { firstMember, secondMember }; var ruleInput = new[] { firstRule, secondRule };
        var original = new OriginalBaselineDiscoverySelection(memberInput, ruleInput, binder);

        var appended = LocalProfileBaselineDraftDiscoverySelection.AppendConnectedDraftRules(original, 10, 11, 12);

        Assert.Equal(2, appended.FixedStorageMembers.Count);
        Assert.Same(firstMember, appended.FixedStorageMembers[0]); Assert.Same(secondMember, appended.FixedStorageMembers[1]);
        Assert.Equal(5, appended.Rules.Count); Assert.Same(firstRule, appended.Rules[0]); Assert.Same(secondRule, appended.Rules[1]);
        Assert.Same(binder, appended.OriginalProviderBinder); Assert.Equal(0, binder.Calls);
        Assert.Equal(new[] { 9, 3, 10, 11, 12 }, appended.Rules.Select(rule => rule.Id));
        memberInput[0] = secondMember; memberInput[1] = firstMember;
        ruleInput[0] = secondRule; ruleInput[1] = firstRule;
        Assert.Same(firstMember, appended.FixedStorageMembers[0]); Assert.Same(secondMember, appended.FixedStorageMembers[1]);
        Assert.Same(firstRule, appended.Rules[0]); Assert.Same(secondRule, appended.Rules[1]);
        Assert.Equal(2, original.FixedStorageMembers.Count); Assert.Equal(2, original.Rules.Count);
        Assert.Same(firstMember, original.FixedStorageMembers[0]); Assert.Same(secondMember, original.FixedStorageMembers[1]);
        Assert.Same(firstRule, original.Rules[0]); Assert.Same(secondRule, original.Rules[1]);
        Assert.Equal(new[] { 9, 3 }, original.Rules.Select(rule => rule.Id));
        Assert.Same(binder, original.OriginalProviderBinder); Assert.Equal(0, binder.Calls);
    }

    [Theory]
    [InlineData(-1, 2, 3)] [InlineData(1, -1, 3)] [InlineData(1, 2, -1)]
    [InlineData(1, 1, 3)] [InlineData(1, 2, 1)] [InlineData(1, 2, 2)]
    [InlineData(7, 2, 3)] [InlineData(1, 7, 3)] [InlineData(1, 2, 7)]
    public void InvalidOrCollidingIdentifiersRefuseWithoutCallingTheOriginalBinder(int directory, int committed, int pending)
    {
        var binder = new RefusingBinder(); var otherRule = OtherRule(7);
        var original = new OriginalBaselineDiscoverySelection([], [otherRule], binder);
        Assert.ThrowsAny<ArgumentException>(() =>
            LocalProfileBaselineDraftDiscoverySelection.AppendConnectedDraftRules(original, directory, committed, pending));
        Assert.Same(otherRule, Assert.Single(original.Rules)); Assert.Equal(0, binder.Calls);
    }

    [Fact]
    public void NullSelectionCannotSupplyDefaultInputs()
    {
        Assert.Throws<ArgumentNullException>(() =>
            LocalProfileBaselineDraftDiscoverySelection.AppendConnectedDraftRules(null!, 0, 1, 2));
    }

    [Fact]
    public async Task SelectedGrammarMatchesTheOriginalWriterCommittedAndPendingNamesAndExactAccountToken()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Aquavelle-draft-discovery-" + Guid.NewGuid().ToString("N"));
        var ownedDirectory = false; Exception? first = null;
        try
        {
            Assert.False(Directory.Exists(directory)); Directory.CreateDirectory(directory); ownedDirectory = true;
            var binder = new RefusingBinder();
            var original = new OriginalBaselineDiscoverySelection([], [OtherRule(7)], binder);
            var selection = LocalProfileBaselineDraftDiscoverySelection.AppendConnectedDraftRules(original, 10, 11, 12);
            var committedRule = selection.Rules[2]; var pendingRule = selection.Rules[3]; var directoryRule = selection.Rules[1];
            const string gateway = "https://synthetic.example.invalid/";
            var account = Guid.NewGuid(); var profile = Guid.NewGuid();
            var secure = new ExistingSyntheticKey();
            string? writtenTemporary = null; string? movedTemporary = null; string? committedPath = null;
            var writeTask = Task.CompletedTask; var writes = 0; var moves = 0;
            var files = new ConnectedDraftStore.WriteFiles((path, _, _) =>
            { writtenTemporary = path; writes++; return writeTask; },
                (source, destination, overwrite) =>
                { Assert.True(overwrite); movedTemporary = source; committedPath = destination; moves++; },
                path => Assert.Equal(writtenTemporary, path));
            var store = new ConnectedDraftStore(secure, Path.Combine(directory, "connected-drafts"), files);
            var actual = store.WriteAsync(gateway, account, profile, "atlas-தமிழ்", new JsonObject { ["version"] = 1 }, TestContext.Current.CancellationToken);
            await actual;

            Assert.Equal(1, writes); Assert.Equal(1, moves); Assert.Same(writeTask, store.LastWriteReceipt!.ActualWriteTask);
            Assert.Equal(writtenTemporary, movedTemporary); Assert.Equal(writtenTemporary, store.LastWriteReceipt.TemporaryPath);
            Assert.Equal(committedPath, store.LastWriteReceipt.DestinationPath); Assert.True(store.LastWriteReceipt.MoveReturned);
            var committedLeaf = Path.GetFileName(committedPath!); var pendingLeaf = Path.GetFileName(writtenTemporary!);
            Assert.Equal(135, Encoding.UTF8.GetByteCount(committedLeaf)); Assert.Equal(172, Encoding.UTF8.GetByteCount(pendingLeaf));
            var committed = MatchDeclaredGrammar(committedRule, committedLeaf); var pending = MatchDeclaredGrammar(pendingRule, pendingLeaf);
            Assert.True(committed.Success); Assert.True(pending.Success);
            var partition = ConnectedDraftStore.AccountPartition(gateway, account);
            Assert.Equal(partition, committed.Groups["account"].Value); Assert.Equal(partition, pending.Groups["account"].Value);
            Assert.Equal(partition, committedLeaf[..64]); Assert.Equal(partition, pendingLeaf[..64]);
            Assert.Equal("cloud-drafts.v1." + partition, Assert.Single(secure.ReadNames));
            Assert.False(MatchDeclaredGrammar(committedRule, pendingLeaf).Success);
            Assert.False(MatchDeclaredGrammar(pendingRule, committedLeaf).Success);
            Assert.False(MatchDeclaredGrammar(committedRule, committedLeaf.ToUpperInvariant()).Success);
            Assert.False(MatchDeclaredGrammar(committedRule, "other/" + committedLeaf).Success);
            Assert.False(MatchDeclaredGrammar(committedRule, committedLeaf[1..]).Success);
            Assert.False(MatchDeclaredGrammar(committedRule, committedLeaf[..64] + "_" + committedLeaf[65..]).Success);
            Assert.False(MatchDeclaredGrammar(pendingRule, pendingLeaf[..^4] + "a" + pendingLeaf[^4..]).Success);
            Assert.False(MatchDeclaredGrammar(pendingRule, pendingLeaf[..135] + "-" + pendingLeaf[136..]).Success);
            Assert.False(MatchDeclaredGrammar(pendingRule, pendingLeaf[..^4] + ".bad").Success);
            Assert.True(MatchDeclaredGrammar(directoryRule, "connected-drafts").Success);
            Assert.Equal(-1, directoryRule.ParentDirectoryRuleId); Assert.True(directoryRule.RequireExactLiteralCandidate);
            Assert.Equal(OriginalBaselineAbsencePolicy.PreserveConfirmedAbsent, directoryRule.AbsencePolicy);
            Assert.Equal(OriginalBaselineMemberKind.Unspecified, directoryRule.MemberKind);
            Assert.Equal(10, committedRule.ParentDirectoryRuleId); Assert.Equal(10, pendingRule.ParentDirectoryRuleId);
            Assert.Equal(OriginalBaselineMemberKind.CurrentData, committedRule.MemberKind);
            Assert.Equal(OriginalBaselineMemberKind.RecoveryData, pendingRule.MemberKind);
            foreach (var rule in new[] { committedRule, pendingRule })
            {
                Assert.False(rule.RequireExactLiteralCandidate); Assert.Equal(OriginalBaselineAbsencePolicy.RefuseMissing, rule.AbsencePolicy);
                Assert.Single(rule.Segments, segment => segment.CaptureToken);
                Assert.True(rule.Segments[0].CaptureToken); Assert.Equal(64, rule.Segments[0].Bytes);
            }
            Assert.Equal(0, binder.Calls);
        }
        catch (Exception error) { first = error; }
        var cleanup = new PresentationCleanup(first);
        if (ownedDirectory) cleanup.Attempt(() => Directory.Delete(directory, recursive: true));
        cleanup.ThrowIfFailed();
    }

    private static OriginalBaselineDiscoveryRule OtherRule(int id) => new(id, -1,
        OriginalBaselineDiscoveryRuleKind.StorageMember, OriginalBaselineDiscoveryOwner.EffectiveUserOnly,
        [new(OriginalBaselineNameSegmentKind.ExactLiteral, 25, "language.json.pending.tmp")],
        OriginalBaselineMemberKind.RecoveryData, OriginalBaselineAbsencePolicy.RefuseMissing);

    private static Match MatchDeclaredGrammar(OriginalBaselineDiscoveryRule rule, string leaf)
    {
        var pattern = new StringBuilder("\\A");
        foreach (var segment in rule.Segments)
        {
            var atom = segment.Kind switch
            {
                OriginalBaselineNameSegmentKind.ExactLiteral => Regex.Escape(Encoding.UTF8.GetString(segment.Literal.Span)),
                OriginalBaselineNameSegmentKind.LowerAsciiHex => "[0-9a-f]{" + segment.Bytes + "}",
                _ => throw new InvalidOperationException("Unexpected product test grammar.")
            };
            pattern.Append(segment.CaptureToken ? "(?<account>" + atom + ")" : atom);
        }
        pattern.Append("\\z");
        return Regex.Match(leaf, pattern.ToString(), RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }

    private sealed class RefusingBinder : IOriginalBaselineProviderPlanBinder
    {
        internal int Calls { get; private set; }
        public void BindOriginalExistingContributions(IOriginalBaselineReferenceCensus sameCensus,
            IOriginalBaselineDiscoveredStorageRoster sameRoster, IOriginalBaselineContributionPlanSink fixedSink)
        { Calls++; throw new InvalidOperationException("Selection construction cannot enter the original provider binder."); }
    }

    private sealed class ExistingSyntheticKey : ISecureStorageService
    {
        internal List<string> ReadNames { get; } = [];
        public Task<string?> GetAsync(string key) { ReadNames.Add(key); return Task.FromResult<string?>(Convert.ToBase64String(new byte[32])); }
        public Task SetAsync(string key, string value) => throw new InvalidOperationException("The synthetic existing key must not be replaced.");
        public Task<bool> RemoveAsync(string key) => throw new InvalidOperationException("Selection does not delete a key.");
    }
}

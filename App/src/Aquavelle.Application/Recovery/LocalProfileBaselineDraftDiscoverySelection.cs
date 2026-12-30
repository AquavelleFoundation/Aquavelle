// SPDX-License-Identifier: MPL-2.0
using Innvt.Framework.Abstractions.Lifecycle;

namespace Aquavelle.Application.Recovery;

/// <summary>Appends Aquavelle's draft-name grammar to the caller's selected baseline inputs.</summary>
/// <remarks>
/// This is pure product naming policy, not discovery or permission to capture, restore or clean up.
/// The original caller supplies the selected profile root, complete inventory, capacities, output
/// slots, provider binder and live consistency/ownership resources. Existing rules are retained;
/// the common source remains responsible for ambiguity validation and actual typed absence.
/// </remarks>
public static class LocalProfileBaselineDraftDiscoverySelection
{
    public static OriginalBaselineDiscoverySelection AppendConnectedDraftRules(
        OriginalBaselineDiscoverySelection originalSelection,
        int directoryRuleId, int committedDraftRuleId, int pendingDraftRuleId)
    {
        ArgumentNullException.ThrowIfNull(originalSelection);
        ArgumentOutOfRangeException.ThrowIfNegative(directoryRuleId);
        ArgumentOutOfRangeException.ThrowIfNegative(committedDraftRuleId);
        ArgumentOutOfRangeException.ThrowIfNegative(pendingDraftRuleId);
        if (directoryRuleId == committedDraftRuleId || directoryRuleId == pendingDraftRuleId
            || committedDraftRuleId == pendingDraftRuleId)
            throw new ArgumentException("Choose three distinct draft discovery rule identifiers.");

        var existingRules = originalSelection.Rules;
        foreach (var rule in existingRules)
            if (rule.Id == directoryRuleId || rule.Id == committedDraftRuleId || rule.Id == pendingDraftRuleId)
                throw new ArgumentException("A draft discovery rule identifier is already selected.", nameof(originalSelection));

        var rules = new OriginalBaselineDiscoveryRule[checked(existingRules.Count + 3)];
        for (var index = 0; index < existingRules.Count; index++) rules[index] = existingRules[index];
        // A missing exact directory can produce the common source's original typed evidence.
        // This flag does not require existence, create a directory, or establish NoPriorData.
        rules[existingRules.Count] = new(directoryRuleId, -1,
            OriginalBaselineDiscoveryRuleKind.ExistingDirectory, OriginalBaselineDiscoveryOwner.EffectiveUserOnly,
            [new(OriginalBaselineNameSegmentKind.ExactLiteral, 16, "connected-drafts")],
            OriginalBaselineMemberKind.Unspecified, OriginalBaselineAbsencePolicy.PreserveConfirmedAbsent,
            requireExactLiteralCandidate: true);
        rules[existingRules.Count + 1] = new(committedDraftRuleId, directoryRuleId,
            OriginalBaselineDiscoveryRuleKind.StorageMember, OriginalBaselineDiscoveryOwner.EffectiveUserOnly,
            DraftSegments(), OriginalBaselineMemberKind.CurrentData, OriginalBaselineAbsencePolicy.RefuseMissing);
        rules[existingRules.Count + 2] = new(pendingDraftRuleId, directoryRuleId,
            OriginalBaselineDiscoveryRuleKind.StorageMember, OriginalBaselineDiscoveryOwner.EffectiveUserOnly,
            [.. DraftSegments(), new(OriginalBaselineNameSegmentKind.ExactLiteral, 1, "."),
                new(OriginalBaselineNameSegmentKind.LowerAsciiHex, 32),
                new(OriginalBaselineNameSegmentKind.ExactLiteral, 4, ".tmp")],
            OriginalBaselineMemberKind.RecoveryData, OriginalBaselineAbsencePolicy.RefuseMissing);

        return new(originalSelection.FixedStorageMembers.ToArray(), rules, originalSelection.OriginalProviderBinder);
    }

    private static OriginalBaselineNameSegment[] DraftSegments() =>
    [
        // The only token is the original account-partition spelling in the single leaf.
        // It is not a GUID, path-relative offset, provider reference or key-creation grant.
        new(OriginalBaselineNameSegmentKind.LowerAsciiHex, 64, captureToken: true),
        new(OriginalBaselineNameSegmentKind.ExactLiteral, 1, "-"),
        new(OriginalBaselineNameSegmentKind.LowerAsciiHex, 64),
        new(OriginalBaselineNameSegmentKind.ExactLiteral, 6, ".draft")
    ];
}

// SPDX-License-Identifier: MPL-2.0
using Innvt.Framework.Abstractions.Lifecycle;

namespace Aquavelle.Application.Recovery;

/// <summary>Appends the four existing settings writers' temporary-name families.</summary>
/// <remarks>
/// This is pure product naming policy. Pending bytes may be empty or partial; matching a name
/// does not establish valid JSON, a committed save, safe cleanup, recovery or capture permission.
/// The caller supplies the fixed files, complete inventory, capacities, outputs and original
/// ownership resources. Existing selection objects, order and provider binder are preserved;
/// the common source still validates ambiguity and the actual complete discovered roster.
/// </remarks>
public static class LocalProfileBaselineSettingsRecoverySelection
{
    public static OriginalBaselineDiscoverySelection AppendSettingsRecoveryRules(
        OriginalBaselineDiscoverySelection originalSelection,
        int languageRuleId, int languagePackRuleId, int presentationRuleId, int gatewayRuleId)
    {
        ArgumentNullException.ThrowIfNull(originalSelection);
        ArgumentOutOfRangeException.ThrowIfNegative(languageRuleId);
        ArgumentOutOfRangeException.ThrowIfNegative(languagePackRuleId);
        ArgumentOutOfRangeException.ThrowIfNegative(presentationRuleId);
        ArgumentOutOfRangeException.ThrowIfNegative(gatewayRuleId);
        int[] identifiers = [languageRuleId, languagePackRuleId, presentationRuleId, gatewayRuleId];
        for (var index = 0; index < identifiers.Length; index++)
        {
            for (var previous = 0; previous < index; previous++)
                if (identifiers[index] == identifiers[previous])
                    throw new ArgumentException("Choose four distinct settings recovery rule identifiers.");
            foreach (var rule in originalSelection.Rules)
                if (rule.Id == identifiers[index])
                    throw new ArgumentException("A settings recovery rule identifier is already selected.", nameof(originalSelection));
        }

        var existingRules = originalSelection.Rules;
        var rules = new OriginalBaselineDiscoveryRule[checked(existingRules.Count + 4)];
        for (var index = 0; index < existingRules.Count; index++) rules[index] = existingRules[index];
        rules[existingRules.Count] = RecoveryRule(languageRuleId, "language.json");
        rules[existingRules.Count + 1] = RecoveryRule(languagePackRuleId, "language.json.aqpack.json");
        rules[existingRules.Count + 2] = RecoveryRule(presentationRuleId, "presentation.json");
        rules[existingRules.Count + 3] = RecoveryRule(gatewayRuleId, "gateway.json");
        return new(originalSelection.FixedStorageMembers.ToArray(), rules, originalSelection.OriginalProviderBinder);
    }

    private static OriginalBaselineDiscoveryRule RecoveryRule(int id, string fixedAsciiBasename) => new(id, -1,
        OriginalBaselineDiscoveryRuleKind.StorageMember, OriginalBaselineDiscoveryOwner.EffectiveUserOnly,
        [new(OriginalBaselineNameSegmentKind.ExactLiteral, fixedAsciiBasename.Length + 1, fixedAsciiBasename + "."),
            new(OriginalBaselineNameSegmentKind.LowerAsciiHex, 32),
            new(OriginalBaselineNameSegmentKind.ExactLiteral, 4, ".tmp")],
        OriginalBaselineMemberKind.RecoveryData, OriginalBaselineAbsencePolicy.RefuseMissing);
}

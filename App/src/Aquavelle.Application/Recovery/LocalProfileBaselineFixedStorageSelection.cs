// SPDX-License-Identifier: MPL-2.0
using Innvt.Framework.Abstractions.Lifecycle;

namespace Aquavelle.Application.Recovery;

/// <summary>Appends the seven root-file descriptors required by Aquavelle's initial baseline metadata.</summary>
/// <remarks>
/// This is pure selection, not capture or evidence that any file exists or is absent. The caller
/// supplies the genuine selected App owner, original references and actual destination slots.
/// References may alias; existing member owners and identities are preserved. Remaining namespace,
/// discovery, provider, output, SQLite consistency and lifetime obligations stay with their owners.
/// </remarks>
public static class LocalProfileBaselineFixedStorageSelection
{
    private static readonly (string Leaf, OriginalBaselineMemberKind Kind)[] RequiredMembers =
    [
        ("aquavelle.db", OriginalBaselineMemberKind.CurrentData),
        ("aquavelle.db-wal", OriginalBaselineMemberKind.Wal),
        ("aquavelle.db-shm", OriginalBaselineMemberKind.Shm),
        ("language.json", OriginalBaselineMemberKind.CurrentData),
        ("language.json.aqpack.json", OriginalBaselineMemberKind.CurrentData),
        ("presentation.json", OriginalBaselineMemberKind.CurrentData),
        ("gateway.json", OriginalBaselineMemberKind.CurrentData)
    ];

    public static OriginalBaselineDiscoverySelection AppendRequiredFixedMembers(
        OriginalBaselineDiscoverySelection originalSelection, object originalOwnerFrame,
        IReadOnlyList<object> originalReferences, IReadOnlyList<int> selectedOutputSlots,
        OriginalBaselineDestinationSelection originalDestination)
    {
        ArgumentNullException.ThrowIfNull(originalSelection);
        ArgumentNullException.ThrowIfNull(originalOwnerFrame);
        ArgumentNullException.ThrowIfNull(originalReferences);
        ArgumentNullException.ThrowIfNull(selectedOutputSlots);
        ArgumentNullException.ThrowIfNull(originalDestination);
        var count = RequiredMembers.Length;
        if (originalReferences.Count != count || selectedOutputSlots.Count != count)
            throw new ArgumentException("Supply exactly seven original references and output slots.");

        var references = new object[count]; var slots = new int[count];
        var outputs = originalDestination.Outputs;
        var existingMembers = originalSelection.FixedStorageMembers;
        for (var index = 0; index < count; index++)
        {
            references[index] = originalReferences[index]
                ?? throw new ArgumentException("A required original reference is missing.", nameof(originalReferences));
            var slot = selectedOutputSlots[index];
            if (slot < 0 || slot >= outputs.Count)
                throw new ArgumentOutOfRangeException(nameof(selectedOutputSlots), "Select an existing destination output slot.");
            if (outputs[slot] is null)
                throw new ArgumentException("A selected destination output is missing.", nameof(originalDestination));
            for (var previous = 0; previous < index; previous++)
                if (slots[previous] == slot)
                    throw new ArgumentException("Choose seven distinct output slots.", nameof(selectedOutputSlots));
            foreach (var existing in existingMembers)
                if (existing.OutputSlot == slot || string.Equals(existing.SingleLeaf, RequiredMembers[index].Leaf, StringComparison.Ordinal))
                    throw new ArgumentException("A required leaf or output slot is already selected.", nameof(originalSelection));
            slots[index] = slot;
        }
        if (originalReferences.Count != count || selectedOutputSlots.Count != count)
            throw new InvalidOperationException("The original reference or output-slot count changed during selection.");

        var members = new OriginalBaselineStorageMember[checked(existingMembers.Count + count)];
        for (var index = 0; index < existingMembers.Count; index++) members[index] = existingMembers[index];
        for (var index = 0; index < count; index++)
            members[existingMembers.Count + index] = new(originalOwnerFrame, references[index], RequiredMembers[index].Leaf,
                RequiredMembers[index].Kind, OriginalBaselineAbsencePolicy.PreserveConfirmedAbsent, slots[index]);
        return new(members, originalSelection.Rules.ToArray(), originalSelection.OriginalProviderBinder);
    }
}

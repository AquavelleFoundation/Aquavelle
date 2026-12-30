// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Infrastructure.Recovery;

public enum LocalProfileBaselinePresence { Absent, Present }

/// <summary>Passive facts about one supplied payload; neither absence nor a digest grants authority.</summary>
public sealed record LocalProfileBaselineEntry(string RelativePath, LocalProfileBaselinePresence Presence,
    long? ByteLength, string? Sha256);

/// <summary>A provider service/name reference only. Key values and sessions are never manifest content.</summary>
public sealed record LocalProfileBaselineKeyReference(string Service, string Name);

/// <summary>Immutable App-owned metadata for a possible same-device baseline.</summary>
/// <remarks>
/// Construction, parsing and payload verification establish no complete inventory, snapshot,
/// NoPriorData, native ownership, key availability, supported schema, capture, migration or
/// restore permission. The future original supplier retains actual consistency/recovery
/// owners and operation frames outside this data. Provider state stays protected in place.
/// </remarks>
public sealed class LocalProfileBaselineManifest
{
    internal LocalProfileBaselineManifest(LocalProfileBaselineEntry[] entries,
        LocalProfileBaselineKeyReference[] keyReferences)
    {
        Entries = Array.AsReadOnly((LocalProfileBaselineEntry[])entries.Clone());
        KeyReferences = Array.AsReadOnly((LocalProfileBaselineKeyReference[])keyReferences.Clone());
    }

    public IReadOnlyList<LocalProfileBaselineEntry> Entries { get; }
    public IReadOnlyList<LocalProfileBaselineKeyReference> KeyReferences { get; }
}

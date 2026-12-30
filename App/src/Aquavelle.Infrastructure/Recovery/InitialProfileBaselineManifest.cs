// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Infrastructure.Recovery;

public enum InitialProfileBaselineFileClass
{
    Database, DatabaseWal, DatabaseShm, Language, LanguagePack, Presentation, Gateway,
    CommittedDraft, PendingDraft, PendingLanguage, PendingLanguagePack, PendingPresentation, PendingGateway
}

public enum InitialProfileBaselinePresence { KnownAbsent, CopiedPresent }
public enum InitialDraftKeyAssociation { NotApplicable, ExactKeyReceived, ExactKeyNotInInitialProviderRoster }

/// <summary>Descriptive initial copied-file facts, not a file handle, authority or recovery receipt.</summary>
public sealed record InitialProfileBaselineMember(int MemberOrdinal, string RelativePath,
    InitialProfileBaselineFileClass FileClass, InitialProfileBaselinePresence Presence,
    int SelectedOutputSlot, int? OutputSlot, int ParentDirectoryIndex, int AbsenceAncestorDirectoryIndex,
    long? ByteLength, string? Sha256, InitialDraftKeyAssociation DraftKeyAssociation, string? DraftKeyName)
{
    public override string ToString() => "Initial profile member (private descriptive metadata)";
}

/// <summary>An initial received logical name mapped to its actual protected contribution output.</summary>
/// <remarks>ContributionOrdinal is the sealed-plan ordinal, not a provider's internal row index.
/// No secret payload, payload digest, historical key identity or live usability is described.</remarks>
public sealed record InitialProfileBaselineProvider(int ContributionOrdinal, int OutputSlot, string Service, string Name)
{
    public override string ToString() => "Initial profile provider (private descriptive metadata)";
}

/// <summary>Explicit caller-chosen format bounds; not native funding, an admission or a lifetime quota.</summary>
public readonly record struct InitialProfileBaselineMetadataLimits(
    int MaximumMembers, int MaximumProviders, int MaximumMetadataBytes, long MaximumTotalFileBytes)
{
    public void Validate()
    {
        if (MaximumMembers < 7 || MaximumProviders < 0 || MaximumMetadataBytes <= 0 || MaximumTotalFileBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(InitialProfileBaselineMetadataLimits), "Choose explicit finite initial metadata bounds.");
    }
}

/// <summary>One immutable initial sample. This format has no restoration or mutable-lifecycle authority.</summary>
/// <remarks>
/// Ordinals, slots, version and phase are descriptive only. The actual producer must establish the
/// complete selected census, continuing owner, synchronous metadata phase and original failure custody.
/// Initial capture does not permit replacing a later rotation, sign-out, deletion or unknown outcome.
/// Seven fixed descriptors include WAL/SHM presence or genuine typed absence; neither this roster nor
/// serialization establishes a coherent SQLite copy, a journal mode or permission to ignore other names.
/// </remarks>
public sealed class InitialProfileBaselineManifest
{
    public const string Format = "Aquavelle.ProfileBaselineManifest";
    public const int Version = 2;
    public const string Purpose = "initial-snapshot";

    internal InitialProfileBaselineManifest(string selectedCredentialService, ulong bindingVersion,
        int metadataPhaseOrdinal, int metadataOutputSlot, InitialProfileBaselineMember[] members,
        InitialProfileBaselineProvider[] providers)
    {
        SelectedCredentialService = selectedCredentialService;
        BindingVersion = bindingVersion; MetadataPhaseOrdinal = metadataPhaseOrdinal; MetadataOutputSlot = metadataOutputSlot;
        Members = Array.AsReadOnly((InitialProfileBaselineMember[])members.Clone());
        Providers = Array.AsReadOnly((InitialProfileBaselineProvider[])providers.Clone());
    }

    public string SelectedCredentialService { get; }
    public ulong BindingVersion { get; }
    public int MetadataPhaseOrdinal { get; }
    public int MetadataOutputSlot { get; }
    public IReadOnlyList<InitialProfileBaselineMember> Members { get; }
    public IReadOnlyList<InitialProfileBaselineProvider> Providers { get; }
    public override string ToString() => "Initial profile baseline (private descriptive metadata, no restore authority)";
}

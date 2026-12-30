// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Platform.Contracts;

/// <summary>Product identity only; neither a link nor a room grants resource access.</summary>
public sealed record DiscussionContextReference(string Kind, Guid ResourceId, long SourceRevision);

/// <summary>Exact permitted published snapshot shown in the original message review.</summary>
public sealed record PublishedDiscussionContextDto(DiscussionContextReference Reference, string Title, string Language);

/// <summary>Current reader-scoped presentation. Unavailable context carries no cached source title.</summary>
public sealed record MessageDiscussionContextDto(DiscussionContextReference Reference, string Availability,
    string? Title, string? Language);

// Separate input/capability preserves the original context-free MessageInput wire contract.
public sealed record ContextMessageInput(Guid RecipientProfileId, string Body, string Language,
    DiscussionContextReference Context);
public sealed record ContextMessageArguments(Guid RecipientProfileId, string Body, string Language,
    PublishedDiscussionContextDto Context);

public static class DiscussionContextKinds
{
    public const string BloomTutorial = "bloom-tutorial";
    public const string AtlasEntry = "atlas-entry";
    public static bool IsSupported(DiscussionContextReference? value) => value is not null
        && value.ResourceId != Guid.Empty && value.SourceRevision > 0
        && value.Kind is BloomTutorial or AtlasEntry;
}

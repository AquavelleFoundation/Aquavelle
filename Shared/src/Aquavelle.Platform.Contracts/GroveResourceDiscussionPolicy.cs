// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Platform.Contracts;

/// <summary>
/// Bounded resource-linked Grove discussion context kinds and unavailable/restricted states.
/// Extends document contexts (Bloom tutorial, Atlas entry) with Market/Haven enquiries while keeping
/// published document context validation backward-compatible.
/// </summary>
public static class GroveResourceContextKinds
{
    public const string BloomTutorial = DiscussionContextKinds.BloomTutorial;
    public const string AtlasEntry = DiscussionContextKinds.AtlasEntry;
    public const string MarketEnquiry = "market-enquiry";
    public const string HavenEnquiry = "haven-enquiry";

    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(new[]
    {
        BloomTutorial,
        AtlasEntry,
        MarketEnquiry,
        HavenEnquiry,
    });

    public static bool IsSupportedResourceKind(string? kind) =>
        kind is BloomTutorial or AtlasEntry or MarketEnquiry or HavenEnquiry;

    public static bool IsValidReference(DiscussionContextReference? value) =>
        value is not null
        && value.ResourceId != Guid.Empty
        && value.SourceRevision > 0
        && IsSupportedResourceKind(value.Kind);
}

public static class GroveResourceAvailabilityStates
{
    public const string Available = "available";
    public const string Unavailable = "unavailable";
    public const string Deleted = "deleted";
    public const string RevisionChanged = "revision-changed";
    public const string Blocked = "blocked";
    public const string Revoked = "revoked";
    public const string ChildRestricted = "child-restricted";

    public static IReadOnlyList<string> UnavailableStates { get; } = Array.AsReadOnly(new[]
    {
        Unavailable,
        Deleted,
        RevisionChanged,
        Blocked,
        Revoked,
        ChildRestricted,
    });

    public static bool IsUnavailableOrRestricted(string? availability) =>
        availability is Unavailable or Deleted or RevisionChanged or Blocked or Revoked or ChildRestricted;

    public static bool IsKnownAvailability(string? availability) =>
        availability == Available || IsUnavailableOrRestricted(availability);

    /// <summary>
    /// Ensures deleted, blocked, revoked, revision-changed, child-restricted, or unavailable contexts
    /// never carry cached source titles or languages over the boundary.
    /// </summary>
    public static bool IsValidMessageContext(MessageDiscussionContextDto? value)
    {
        if (value is null) return true;
        if (!GroveResourceContextKinds.IsValidReference(value.Reference)) return false;
        if (value.Availability == Available)
        {
            return !string.IsNullOrWhiteSpace(value.Title)
                && !value.Title.Contains('\0')
                && UnicodeLimits.Fits(value.Title, 200, 800)
                && LocaleRules.IsWellFormedLanguageTag(value.Language);
        }

        return IsUnavailableOrRestricted(value.Availability)
            && value.Title is null
            && value.Language is null;
    }
}

public enum GroveAttachmentCategory
{
    ProjectMedia = 0,
    IdentityEvidence = 1,
    ListingProof = 2,
    PrivateDraft = 3,
}

public sealed record GroveAttachmentShareCandidate(
    Guid MediaId,
    string FileName,
    string ContentType,
    long SizeBytes,
    string MediaStatus,
    GroveAttachmentCategory Category,
    bool SensitiveLocationStripped);

public sealed record GroveAttachmentShareDecision(
    bool Allowed,
    string? RejectionCode,
    string Summary);

/// <summary>
/// Enforces fail-closed attachment sharing boundaries for Grove discussions:
/// forbids automatic sharing, identity evidence, listing proof, private drafts,
/// non-ready media, and attachments retaining sensitive location metadata.
/// </summary>
public static class GroveAttachmentSharingPolicy
{
    public const long MaximumAttachmentBytes = 20L * 1024 * 1024;
    public static readonly TimeSpan MaximumShareWindow = TimeSpan.FromDays(7);

    public static bool IsSupportedMediaType(string? contentType) =>
        contentType is "image/png" or "image/jpeg" or "image/webp" or "video/mp4" or "application/pdf";

    public static GroveAttachmentShareDecision Evaluate(
        GroveAttachmentShareCandidate? candidate,
        DateTimeOffset? expiresAtUtc,
        DateTimeOffset nowUtc)
    {
        if (candidate is null || candidate.MediaId == Guid.Empty || string.IsNullOrWhiteSpace(candidate.FileName))
            return new(false, "invalid-attachment", "Choose an explicit saved project attachment before sharing.");

        if (candidate.Category == GroveAttachmentCategory.IdentityEvidence)
            return new(false, "identity-evidence-forbidden", "Identity verification evidence is restricted to guardian/reviewer workflows and cannot be shared in Grove.");

        if (candidate.Category == GroveAttachmentCategory.ListingProof)
            return new(false, "listing-proof-forbidden", "Private seller proof files cannot be shared in Grove conversations.");

        if (candidate.Category == GroveAttachmentCategory.PrivateDraft)
            return new(false, "private-draft-forbidden", "Private drafts stay on this device until explicitly saved and reviewed.");

        if (!string.Equals(candidate.MediaStatus, "ready", StringComparison.Ordinal))
            return new(false, "media-not-ready", "Only attachments that completed processing and safety checks may be shared.");

        if (!candidate.SensitiveLocationStripped)
            return new(false, "sensitive-location-metadata-present", "Sensitive coordinates and exact location metadata must be stripped before sharing.");

        if (!IsSupportedMediaType(candidate.ContentType))
            return new(false, "unsupported-content-type", "Choose a supported image, video, or PDF attachment.");

        if (candidate.SizeBytes < 1 || candidate.SizeBytes > MaximumAttachmentBytes)
            return new(false, "invalid-size", "Attachment size exceeds the permitted sharing limit.");

        if (expiresAtUtc is not { } expiry || expiry.Offset != TimeSpan.Zero || expiry <= nowUtc || expiry > nowUtc.Add(MaximumShareWindow))
            return new(false, "expiry-required-or-out-of-range", "Set a UTC share expiration within seven days.");

        return new(true, null, "Explicit time-limited project attachment share passes policy checks.");
    }

    public static GroveAttachmentShareDecision EvaluateProjectMedia(
        ProjectDiscussionMediaDto media,
        DateTimeOffset? expiresAtUtc,
        DateTimeOffset nowUtc,
        GroveAttachmentCategory category = GroveAttachmentCategory.ProjectMedia,
        string mediaStatus = "ready",
        bool sensitiveLocationStripped = true)
    {
        ArgumentNullException.ThrowIfNull(media);
        return Evaluate(
            new GroveAttachmentShareCandidate(
                media.Id,
                media.FileName,
                media.ContentType,
                media.SizeBytes,
                mediaStatus,
                category,
                sensitiveLocationStripped),
            expiresAtUtc,
            nowUtc);
    }
}

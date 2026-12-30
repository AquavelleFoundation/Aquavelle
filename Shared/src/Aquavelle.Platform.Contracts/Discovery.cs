// SPDX-License-Identifier: MPL-2.0
using System.Text.Json.Serialization;

namespace Aquavelle.Platform.Contracts;

/// <summary>Public category identifiers; each listing still needs current lawful eligibility review.</summary>
public static class MarketplaceCategories
{
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly<string>(
        ["supplies", "equipment", "feed", "plants", "fish", "invertebrates", "services",
         "seeds", "produce", "living-stock", "regulated-inputs"]);
}

public static class HavenCatalog
{
    public static IReadOnlyList<string> ExperienceTypes { get; } = Array.AsReadOnly<string>(
        ["nature-place", "nature-stay", "nature-experience"]);
    public static IReadOnlyList<string> CurationCriteria { get; } = Array.AsReadOnly<string>(
        ["animal-welfare", "conservation", "community-benefit", "environment", "visitor-safety", "accessibility", "permissions"]);
}

public sealed record ListingProductDto(string Name, string? ScientificName, string? RegulatoryIdentifier);
public sealed record ListingEvidenceInput(string Kind, Guid MediaId, string Description,
    DateTimeOffset ObservedAtUtc, DateTimeOffset? ExpiresAtUtc);
public sealed record ListingEvidenceDto(Guid Id, string Kind, Guid MediaId, string Description,
    DateTimeOffset ObservedAtUtc, DateTimeOffset? ExpiresAtUtc);
/// <summary>Private owner/reviewer response; proof references are never public listing assets.</summary>
public sealed record ListingEligibilityDto(Guid ListingId, long ListingRevision, string Outcome,
    string Reason, string? PolicyId, string? PolicyVersion, string[] RequiredEvidenceKinds,
    ListingEvidenceDto[] Evidence, SourceDto[] PolicySources);
public sealed record ListingEligibilityReviewInput(long ExpectedRevision, string Decision,
    string Reason, string PolicyId, string PolicyVersion, Guid[] AcceptedEvidenceIds);

public sealed record ListingDto
{
    public Guid Id { get; init; }
    public Guid OwnerProfileId { get; init; }
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string Category { get; init; } = "";
    public ListingProductDto? Product { get; init; }
    public string CountryCode { get; init; } = "IN";
    public string Region { get; init; } = "";
    [JsonConverter(typeof(ListingPriceJsonConverter))]
    public decimal? Price { get; init; }
    public string Currency { get; init; } = "INR";
    public string Language { get; init; } = "und";
    public string[] Tags { get; init; } = [];
    public string Availability { get; init; } = "available";
    public string Eligibility { get; init; } = "review-required";
    public string Status { get; init; } = "draft";
    public long Revision { get; init; }
    public DateTimeOffset? PublishedAtUtc { get; init; }
}
public sealed record ListingInput(string Title, string Description, string Category,
    string CountryCode, string Region,
    [property: JsonConverter(typeof(ListingPriceJsonConverter))] decimal? Price, string Currency,
    string Language, string[] Tags, long? ExpectedRevision = null,
    string Availability = "available")
{
    public ListingProductDto? Product { get; init; }
    public ListingEvidenceInput[] EligibilityEvidence { get; init; } = [];
}
public sealed record EnquiryInput(string Body, long ExpectedRevision);
public sealed record ReplyInput(string Body);
/// <summary>Recipient app accepted this exact immutable message; never a human-read receipt.</summary>
public sealed record EnquiryDeliveryInput(string MessageSha256);
public sealed record EnquiryDto(Guid Id, Guid ListingId, Guid SenderProfileId,
    Guid RecipientProfileId, string Body, string Status, DateTimeOffset CreatedAtUtc)
{
    /// <summary>Server digest of immutable message identity/content; delivery does not change it.</summary>
    public string MessageSha256 { get; init; } = "";
    /// <summary>First durable recipient-app acknowledgement, using Server UTC; null means unacknowledged.</summary>
    public DateTimeOffset? DeliveredAtUtc { get; init; }
}

public sealed record PlaceEvidenceDto(Guid Id, string Criterion, string Description,
    string SourceUrl, string License, DateTimeOffset ObservedAtUtc,
    DateTimeOffset? ExpiresAtUtc);
public sealed record PlaceDto
{
    public Guid Id { get; init; }
    public Guid HostProfileId { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string CountryCode { get; init; } = "";
    public string Region { get; init; } = "";
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public bool SensitiveCoordinates { get; init; } = true;
    public string ExperienceType { get; init; } = "";
    public string WildlifePolicy { get; init; } = "";
    public bool NoZooOrCaptiveEntertainment { get; init; }
    public string Accessibility { get; init; } = "";
    public string VisitorGuidance { get; init; } = "";
    public string Language { get; init; } = "und";
    public string Status { get; init; } = "draft";
    public string CurationStatus { get; init; } = "pending-review";
    public string CurationReason { get; init; } = "";
    public long Revision { get; init; }
    public DateTimeOffset? PublishedAtUtc { get; init; }
    public PlaceEvidenceDto[] Evidence { get; init; } = [];
}
public sealed record PlaceInput(string Name, string Description, string CountryCode,
    string Region, double? Latitude, double? Longitude, bool SensitiveCoordinates,
    string ExperienceType, string WildlifePolicy, string Accessibility,
    string VisitorGuidance, string Language, PlaceEvidenceDto[] Evidence,
    long? ExpectedRevision = null)
{
    public bool NoZooOrCaptiveEntertainment { get; init; }
}
public sealed record PlaceEnquiryDto(Guid Id, Guid PlaceId, Guid SenderProfileId,
    Guid RecipientProfileId, string Body, string Status, DateTimeOffset CreatedAtUtc);

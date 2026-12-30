// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;

namespace Aquavelle.Platform.Contracts;

/// <summary>Opaque cursor pagination. Clients never manufacture or interpret cursors.</summary>
public sealed record Page<T>(T[] Items, string? NextCursor, long? Total);

/// <summary>Selections identify intent; only the Server can grant authority.</summary>
public sealed record ActorContext(Guid AccountId, Guid ActingProfileId, Guid? ResourceId);

public sealed record PlatformProblem
{
    public string Type { get; init; } = "about:blank";
    public string Title { get; init; } = "Request unavailable";
    public int? Status { get; init; }
    public string? Detail { get; init; }
    public string? Instance { get; init; }
    public string Code { get; init; } = "unavailable";
    public string? TraceId { get; init; }
}

public sealed record SourceDto
{
    public string Url { get; init; } = "";
    public string Title { get; init; } = "";
    public string Author { get; init; } = "";
    public string License { get; init; } = "";
    public string Identifier { get; init; } = "";
    public string Version { get; init; } = "";
    public string ExternalVersion { get; init; } = "";
    public string? RightsUrl { get; init; }
    public string? PublicationDate { get; init; }
    public string CorrectionStatus { get; init; } = "current";
    public DateTimeOffset? RetrievedAtUtc { get; init; }
    public string SourceLanguage { get; init; } = "und";
}

public sealed record EvidenceReference(Guid ResourceId, long Revision, string Passage,
    string SourceUrl, string SourceLanguage, DateTimeOffset RetrievedAtUtc, string ContentSha256);

public sealed record TranslationDto(string SourceLanguage, string TargetLanguage,
    long SourceRevision, long TranslationRevision, string Quality, bool IsStale);

/// <summary>Every consequence is prepared by the owning Server policy, never by a model.</summary>
public sealed record PreparedActionDto
{
    public Guid Id { get; init; }
    public string CapabilityId { get; init; } = "";
    public Guid OwnerProfileId { get; init; }
    public string Summary { get; init; } = "";
    public string PayloadSha256 { get; init; } = "";
    public JsonElement Arguments { get; init; }
    public Guid? ResourceId { get; init; }
    public long? ResourceRevision { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; init; }
    public string ApprovalToken { get; init; } = "";
}

public sealed record ApprovalRequest(string ApprovalToken, Guid IdempotencyKey);
public sealed record GuardianActionReviewInput(bool Approved, string PayloadSha256);
public sealed record RevisionRequest(long ExpectedRevision);
public sealed record ReportRequest(string Reason, string Details);
/// <summary>Restricted moderation queue metadata, not a public publication record.</summary>
public sealed record ReportDto(Guid Id, Guid? ReporterProfileId, string TargetKind, Guid TargetId,
    string Reason, string Details, string Status, DateTimeOffset CreatedAtUtc, long Revision);
public sealed record ActionReceiptDto
{
    public Guid Id { get; init; }
    public Guid ActionId { get; init; }
    public string Status { get; init; } = "unknown";
    public string Message { get; init; } = "";
    public Guid? ResourceId { get; init; }
    public DateTimeOffset? CompletedAtUtc { get; init; }
    public string CapabilityId { get; init; } = "";
    public string Summary { get; init; } = "";
    public DateTimeOffset? ExpiresAtUtc { get; init; }
}

public sealed record NotificationDto(Guid Id, string Kind, string Summary,
    string Destination, Guid? ResourceId, DateTimeOffset CreatedAtUtc, bool IsRead);
/// <summary>Connection-local sequence. Notification pages are durable; retrieval never acknowledges message delivery.</summary>
public sealed record PlatformUpdateDto(long Sequence, string Type, NotificationDto? Notification, string? Status);

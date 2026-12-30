// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Platform.Contracts;

public enum DomainSyncClass
{
    LocalDrafts = 0,
    CollaborativeEdits = 1,
    ChatEvents = 2,
    ReviewedPublicationRevisions = 3,
    MarketplaceAvailability = 4,
    EquipmentObservationsAndCommands = 5,
}

public enum SyncConflictResolution
{
    PreserveDraftAndRequireExplicitRefresh = 0,
    RefuseAutomaticRetryAndKeepUnconfirmed = 1,
    ConfirmPhysicalStateBeforeReissue = 2,
    RejectStaleActorContext = 3,
    ExplicitImportAsNewCopy = 4,
    ExplicitSkipDuplicateProvenance = 5,
}

public sealed record DomainSyncClassRule(
    DomainSyncClass DomainClass,
    string Id,
    string AuthorityModel,
    string VersioningRule,
    string ConflictRule,
    bool AutoUploadPermitted,
    bool AutoRetryNonIdempotentPermitted,
    bool RequiresExplicitReviewGate);

public sealed record FederationPolicyDescriptor(
    string ContractVersion,
    bool FederationSupported,
    string PortabilityMechanism,
    bool ImplicitCrossAuthoritySyncAllowed,
    string Summary);

/// <summary>
/// Canonical interoperability, versioned sync, fail-closed conflict handling, and non-federated v1
/// portability policy shared across Aquavelle clients and services.
/// </summary>
public static class InteroperabilitySyncPolicy
{
    public const string ContractVersion = "aquavelle.interop.v1";

    public static FederationPolicyDescriptor FederationPolicy { get; } = new(
        ContractVersion,
        FederationSupported: false,
        PortabilityMechanism: "schema-1 project snapshot (aquavelle-project-snapshot + OpaqueV1) and explicit AQVBACK1 local workspace recovery",
        ImplicitCrossAuthoritySyncAllowed: false,
        Summary: "Each deployment authority stays isolated in v1; cross-server federation is disabled and moving projects requires explicit user-initiated snapshot export/import.");

    public static IReadOnlyList<DomainSyncClassRule> Rules { get; } = Array.AsReadOnly(new[]
    {
        new DomainSyncClassRule(
            DomainSyncClass.LocalDrafts,
            "local-drafts",
            "Device-local SQLite workspace and encrypted per-profile draft partitions stay on this device until explicit user submission.",
            "Device-local timestamps and provenance markers on connected snapshot imports.",
            "Never implicitly overwrite or merge connected drafts into local projects; explicit user import creates a new copy or skips duplicate provenance.",
            AutoUploadPermitted: false,
            AutoRetryNonIdempotentPermitted: false,
            RequiresExplicitReviewGate: true),
        new DomainSyncClassRule(
            DomainSyncClass.CollaborativeEdits,
            "collaborative-edits",
            "Server-owned project/tutorial resources enforce exact positive expectedRevision CAS.",
            "Monotonic integer revision checked on every PUT/contribution/apply.",
            "HTTP 409 Conflict or HTTP 410 Gone preserves the user's unsaved local draft and requires explicit refresh; never auto-merges or retries.",
            AutoUploadPermitted: false,
            AutoRetryNonIdempotentPermitted: false,
            RequiresExplicitReviewGate: false),
        new DomainSyncClassRule(
            DomainSyncClass.ChatEvents,
            "chat-events",
            "Participant-only Grove conversations gated by explicit message consent, age/guardian checks, and actor/epoch identity.",
            "Cursor-paginated message sequence with Id and server CreatedAtUtc.",
            "Lost acknowledgements leave message delivery unconfirmed without automatic duplicate resend; stale actor/profile switches retire pending sends.",
            AutoUploadPermitted: false,
            AutoRetryNonIdempotentPermitted: false,
            RequiresExplicitReviewGate: true),
        new DomainSyncClassRule(
            DomainSyncClass.ReviewedPublicationRevisions,
            "reviewed-publication-revisions",
            "Public documentation and media publications enter moderation/publication review before public visibility.",
            "Every mutation creates or invalidates a reviewed revision; exact sourceRevision required.",
            "Revision mismatch resets publication approval and refuses silent carry-forward across edited submissions.",
            AutoUploadPermitted: false,
            AutoRetryNonIdempotentPermitted: false,
            RequiresExplicitReviewGate: true),
        new DomainSyncClassRule(
            DomainSyncClass.MarketplaceAvailability,
            "marketplace-availability",
            "Market listings and Haven curated places remain non-transactional directory entries governed by eligibility and curator review.",
            "Listing/place revision plus explicit enquiry SHA-256 delivery digest acknowledgement.",
            "Mismatched revision, missing eligibility, or invalid SHA-256 digest fails closed without fabricating delivery or checkout.",
            AutoUploadPermitted: false,
            AutoRetryNonIdempotentPermitted: false,
            RequiresExplicitReviewGate: true),
        new DomainSyncClassRule(
            DomainSyncClass.EquipmentObservationsAndCommands,
            "equipment-observations-and-commands",
            "Edge equipment telemetry and reviewed control commands require signed approval tokens and finite expiry windows.",
            "Monotonic observation sequence and one-shot approvalId / command execution state.",
            "Pending or lost command acknowledgements never imply physical actuation and never auto-reissue; operator confirms physical device state first.",
            AutoUploadPermitted: false,
            AutoRetryNonIdempotentPermitted: false,
            RequiresExplicitReviewGate: true),
    });

    public static DomainSyncClassRule GetRule(DomainSyncClass domainClass) =>
        Rules.First(rule => rule.DomainClass == domainClass);

    public static bool IsFederationAllowed(ServerCapabilitiesDto? capabilities) =>
        false && capabilities is { FederationSupported: true };

    public static SyncConflictResolution EvaluateConflict(
        DomainSyncClass domainClass,
        int? httpStatusCode,
        bool lostAcknowledgement,
        bool staleActorContext,
        bool skipDuplicateImport = false)
    {
        if (staleActorContext)
            return SyncConflictResolution.RejectStaleActorContext;

        if (domainClass == DomainSyncClass.LocalDrafts)
        {
            return skipDuplicateImport
                ? SyncConflictResolution.ExplicitSkipDuplicateProvenance
                : SyncConflictResolution.ExplicitImportAsNewCopy;
        }

        if (lostAcknowledgement)
        {
            return domainClass == DomainSyncClass.EquipmentObservationsAndCommands
                ? SyncConflictResolution.ConfirmPhysicalStateBeforeReissue
                : SyncConflictResolution.RefuseAutomaticRetryAndKeepUnconfirmed;
        }

        if (httpStatusCode is 409 or 410 or 412)
            return SyncConflictResolution.PreserveDraftAndRequireExplicitRefresh;

        return domainClass == DomainSyncClass.EquipmentObservationsAndCommands
            ? SyncConflictResolution.ConfirmPhysicalStateBeforeReissue
            : SyncConflictResolution.PreserveDraftAndRequireExplicitRefresh;
    }
}

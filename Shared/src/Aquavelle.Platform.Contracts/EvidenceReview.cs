// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Platform.Contracts;

public sealed record EvidenceRestrictionDto(string Identifier, string Status, long Revision,
    Guid ProposalId, DateTimeOffset UpdatedAtUtc, string? AllowedSourceVersion);
public sealed record EvidenceRestrictionResolutionInput(string Identifier, long ExpectedRevision,
    Guid ReviewedDocumentId, long ReviewedDocumentRevision, string Reason);

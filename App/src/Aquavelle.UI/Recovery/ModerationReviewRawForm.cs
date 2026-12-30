// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.UI.Recovery;

/// <summary>Copied operator input and descriptive facts; no client, credential, task or authority.</summary>
public sealed record ModerationProofRawFact(Guid Id, Guid MediaId, string? Kind, string? Description,
    DateTimeOffset ObservedAtUtc, DateTimeOffset? ExpiresAtUtc, bool Accepted);

/// <summary>
/// An unparsed memory-only clicked review. Null, whitespace and incomplete UTF-16 are retained.
/// Bounds are resource limits, not domain validation or permission to discard live input.
/// Collection members are owned copies; no mutable DTO or proof-choice array is borrowed.
/// </summary>
public sealed class ModerationReviewRawForm
{
    public const int MaximumMembers = 256;
    public ModerationReviewRawForm(Guid? rowId, string? kind, long? revision, string? decision, string? reason,
        IEnumerable<string?> decisions, IEnumerable<ModerationProofRawFact> proof,
        Guid? guardianVerificationId, Guid? listingId, long? listingRevision, string? policyId, string? policyVersion,
        Guid? correctionId, long? correctionRevision, string? correctionPayloadSha256, bool correctionContentAvailable,
        Guid? accountId, Guid? profileId, string? gateway, long contextVersion, long selectionVersion, long inputVersion)
    {
        var remaining = RawFormSnapshotLimits.MaximumSnapshotCodeUnits;
        void Text(string? text)
        {
            var length = text?.Length ?? 0;
            if (length > RawFormSnapshotLimits.MaximumFieldCodeUnits || length > remaining)
                throw new ArgumentException("Raw review input exceeds the snapshot size limit.");
            remaining -= length;
        }
        foreach (var text in new[] { kind, decision, reason, policyId, policyVersion, correctionPayloadSha256, gateway }) Text(text);
        var allowed = new List<string?>();
        foreach (var value in decisions)
        {
            if (allowed.Count == MaximumMembers) throw new ArgumentException("Raw review choices exceed the snapshot size limit.");
            Text(value); allowed.Add(value);
        }
        var copies = new List<ModerationProofRawFact>();
        foreach (var value in proof)
        {
            if (copies.Count == MaximumMembers) throw new ArgumentException("Raw review proof exceeds the snapshot size limit.");
            Text(value.Kind); Text(value.Description);
            copies.Add(new(value.Id, value.MediaId, value.Kind, value.Description, value.ObservedAtUtc, value.ExpiresAtUtc, value.Accepted));
        }
        RowId = rowId; Kind = kind; Revision = revision; Decision = decision; Reason = reason;
        Decisions = allowed.AsReadOnly(); Proof = copies.AsReadOnly(); GuardianVerificationId = guardianVerificationId;
        ListingId = listingId; ListingRevision = listingRevision; PolicyId = policyId; PolicyVersion = policyVersion;
        CorrectionId = correctionId; CorrectionRevision = correctionRevision; CorrectionPayloadSha256 = correctionPayloadSha256;
        CorrectionContentAvailable = correctionContentAvailable; AccountId = accountId; ProfileId = profileId; Gateway = gateway;
        ContextVersion = contextVersion; SelectionVersion = selectionVersion; InputVersion = inputVersion;
    }
    public Guid? RowId { get; }
    public string? Kind { get; }
    public long? Revision { get; }
    public string? Decision { get; }
    public string? Reason { get; }
    public IReadOnlyList<string?> Decisions { get; }
    public IReadOnlyList<ModerationProofRawFact> Proof { get; }
    public Guid? GuardianVerificationId { get; }
    public Guid? ListingId { get; }
    public long? ListingRevision { get; }
    public string? PolicyId { get; }
    public string? PolicyVersion { get; }
    public Guid? CorrectionId { get; }
    public long? CorrectionRevision { get; }
    public string? CorrectionPayloadSha256 { get; }
    public bool CorrectionContentAvailable { get; }
    public Guid? AccountId { get; }
    public Guid? ProfileId { get; }
    public string? Gateway { get; }
    public long ContextVersion { get; }
    public long SelectionVersion { get; }
    public long InputVersion { get; }
}

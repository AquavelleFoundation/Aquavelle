// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;

namespace Aquavelle.UI.Recovery;

/// <summary>Copied editor/context facts, with no account, client, token or permission capability.</summary>
public sealed record MarketListingContextFacts(Guid? AccountId, Guid? ProfileId, string? Gateway,
    long ContextVersion, long EditorGeneration, long ActorPublicationRevision,
    string? NumberCulture, string? ContentLanguage);

/// <summary>Immutable scalar proof facts; text is copied without validation or normalization.</summary>
public sealed record MarketListingProofFacts(string? Kind, Guid MediaId, string? Description,
    DateTimeOffset ObservedAtUtc, DateTimeOffset? ExpiresAtUtc)
{
    internal ListingEvidenceInput ToInput() => new(Kind!, MediaId, Description!, ObservedAtUtc, ExpiresAtUtc);
}

/// <summary>Finite immutable copies of the selected upload's displayed metadata, never media ownership.</summary>
public sealed class MarketUploadedProofFacts
{
    public MarketUploadedProofFacts(MediaDto original)
    {
        ArgumentNullException.ThrowIfNull(original);
        if ((original.Renditions?.Length ?? 0) > MarketListingRawForm.MaximumProofFacts
            || (original.Captions?.Length ?? 0) > MarketListingRawForm.MaximumProofFacts)
            throw new ArgumentException("Uploaded proof metadata exceeds the raw snapshot limit.");
        Id = original.Id; Revision = original.Revision; FileName = original.FileName;
        ContentType = original.ContentType; SizeBytes = original.SizeBytes; Url = original.Url;
        Status = original.Status; PosterUrl = original.PosterUrl;
        Renditions = original.Renditions is null ? null : Array.AsReadOnly(original.Renditions.Select(row => row is null ? null :
            new MediaRenditionDto(row.Kind, row.Url, row.ContentType, row.Width, row.Height, row.Bitrate)).ToArray());
        Captions = original.Captions is null ? null : Array.AsReadOnly(original.Captions.Select(row => row is null ? null :
            new CaptionDto(row.Language, row.Quality, row.Url, row.TranscriptUrl)
            { Id = row.Id, Status = row.Status, SourceRevision = row.SourceRevision }).ToArray());
        RawFormSnapshotLimits.Check(Text().ToArray());
    }
    public Guid Id { get; }
    public long Revision { get; }
    public string? FileName { get; }
    public string? ContentType { get; }
    public long SizeBytes { get; }
    public string? Url { get; }
    public string? Status { get; }
    public string? PosterUrl { get; }
    public IReadOnlyList<MediaRenditionDto?>? Renditions { get; }
    public IReadOnlyList<CaptionDto?>? Captions { get; }
    internal IEnumerable<string?> Text()
    {
        yield return FileName; yield return ContentType; yield return Url; yield return Status; yield return PosterUrl;
        foreach (var row in Renditions ?? [])
        { yield return row?.Kind; yield return row?.Url; yield return row?.ContentType; }
        foreach (var row in Captions ?? [])
        { yield return row?.Language; yield return row?.Quality; yield return row?.Url; yield return row?.TranscriptUrl; yield return row?.Status; }
    }
}

/// <summary>
/// Complete unparsed Market listing/product/proof editor values, separate from ListingInput and live work.
/// Null, whitespace, malformed UTF-16, unknown choices and unfinished price/date edits remain unchanged.
/// UTF-16/copy-count limits bound memory only; they are not domain/Unicode/proof/credential validation.
/// Refusal neither clears the live editor nor permits retirement. No store, restore, serialization or replay.
/// </summary>
public sealed class MarketListingRawForm
{
    public const string Schema = "aquavelle.raw.market-listing/1";
    public const int MaximumProofFacts = 128;

    public MarketListingRawForm(string? name, string? description, string? category, string? countryCode,
        string? region, string? priceText, string? currency, string? tags, string? availability,
        string? productName, string? scientificName, string? regulatoryIdentifier,
        string? proofKind, string? proofDescription, string? proofObservedUtc, string? proofExpiresUtc,
        bool isEditing, Guid? editingId, long? revision, long? proofRevision,
        MarketListingContextFacts context, IEnumerable<ListingEvidenceInput> proof, MediaDto? uploadedProof,
        ListingEvidenceInput? selectedProof = null)
    {
        ArgumentNullException.ThrowIfNull(context); ArgumentNullException.ThrowIfNull(proof);
        var copies = new List<MarketListingProofFacts?>();
        foreach (var row in proof)
        {
            if (copies.Count == MaximumProofFacts) throw new ArgumentException("Proof input exceeds the raw snapshot limit.");
            copies.Add(row is null ? null : new(row.Kind, row.MediaId, row.Description, row.ObservedAtUtc, row.ExpiresAtUtc));
        }
        var upload = uploadedProof is null ? null : new MarketUploadedProofFacts(uploadedProof);
        var selected = selectedProof is null ? null : new MarketListingProofFacts(selectedProof.Kind,
            selectedProof.MediaId, selectedProof.Description, selectedProof.ObservedAtUtc, selectedProof.ExpiresAtUtc);
        var text = new List<string?> { name, description, category, countryCode, region, priceText, currency, tags,
            availability, productName, scientificName, regulatoryIdentifier, proofKind, proofDescription,
            proofObservedUtc, proofExpiresUtc, context.Gateway, context.NumberCulture, context.ContentLanguage };
        foreach (var row in copies) { text.Add(row?.Kind); text.Add(row?.Description); }
        text.Add(selected?.Kind); text.Add(selected?.Description);
        if (upload is not null) text.AddRange(upload.Text());
        RawFormSnapshotLimits.Check(text.ToArray());
        Name = name; Description = description; Category = category; CountryCode = countryCode; Region = region;
        PriceText = priceText; Currency = currency; Tags = tags; Availability = availability; ProductName = productName;
        ScientificName = scientificName; RegulatoryIdentifier = regulatoryIdentifier; ProofKind = proofKind;
        ProofDescription = proofDescription; ProofObservedUtc = proofObservedUtc; ProofExpiresUtc = proofExpiresUtc;
        IsEditing = isEditing; EditingId = editingId; Revision = revision; ProofRevision = proofRevision;
        Context = context; Proof = copies.AsReadOnly(); UploadedProof = upload; SelectedProof = selected;
    }
    public string? Name { get; }
    public string? Description { get; }
    public string? Category { get; }
    public string? CountryCode { get; }
    public string? Region { get; }
    public string? PriceText { get; }
    public string? Currency { get; }
    public string? Tags { get; }
    public string? Availability { get; }
    public string? ProductName { get; }
    public string? ScientificName { get; }
    public string? RegulatoryIdentifier { get; }
    public string? ProofKind { get; }
    public string? ProofDescription { get; }
    public string? ProofObservedUtc { get; }
    public string? ProofExpiresUtc { get; }
    public bool IsEditing { get; }
    public Guid? EditingId { get; }
    public long? Revision { get; }
    public long? ProofRevision { get; }
    public MarketListingContextFacts Context { get; }
    public IReadOnlyList<MarketListingProofFacts?> Proof { get; }
    public MarketUploadedProofFacts? UploadedProof { get; }
    public MarketListingProofFacts? SelectedProof { get; }
}

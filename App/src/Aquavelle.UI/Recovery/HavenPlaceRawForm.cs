// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;

namespace Aquavelle.UI.Recovery;

/// <summary>Plain copied context facts, never a client, actor, token or permission capability.</summary>
public sealed record HavenPlaceContextFacts(Guid? AccountId, Guid? ProfileId, string? Gateway,
    long ContextVersion, long EditorGeneration, long ActorPublicationRevision, string? ContentLanguage);

/// <summary>Original editing-location facts; copying them grants no publication or location authority.</summary>
public sealed record HavenPlaceCoordinateFacts(double? Latitude, double? Longitude, bool SensitiveCoordinates);

/// <summary>Unnormalized scalar copies of the original evidence, including unknown and incomplete values.</summary>
public sealed record HavenPlaceEvidenceFacts(Guid Id, string? Criterion, string? Description,
    string? SourceUrl, string? License, DateTimeOffset ObservedAtUtc, DateTimeOffset? ExpiresAtUtc)
{
    internal PlaceEvidenceDto ToDto() => new(Id, Criterion!, Description!, SourceUrl!, License!, ObservedAtUtc, ExpiresAtUtc);
}

/// <summary>
/// Complete Haven editor and unfinished evidence input, separate from PlaceInput and original live work.
/// Text remains null/empty/whitespace/incomplete UTF-16; choices and coordinate scalars are not validated.
/// UTF-16/copy-count limits bound memory only, with refusal retaining the live editor rather than truncation.
/// No store, serialization, restore, replay, curation or native-retirement authority is provided.
/// </summary>
public sealed class HavenPlaceRawForm
{
    public const string Schema = "aquavelle.raw.haven-place/1";
    public const int MaximumEvidenceFacts = 128;

    public HavenPlaceRawForm(string? name, string? description, string? countryCode, string? region,
        string? experienceType, string? wildlifePolicy, bool noZooOrCaptiveEntertainment,
        string? accessibility, string? visitorGuidance, string? evidenceCriterion,
        string? evidenceDescription, string? evidenceUrl, string? evidenceLicense,
        string? priceText, string? currency, string? tags, string? availability, string? category,
        bool isEditing, Guid? editingId, long? revision, HavenPlaceCoordinateFacts coordinates,
        HavenPlaceContextFacts context, IEnumerable<PlaceEvidenceDto> evidence)
    {
        ArgumentNullException.ThrowIfNull(coordinates); ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(evidence);
        var copies = new List<HavenPlaceEvidenceFacts?>();
        foreach (var row in evidence)
        {
            if (copies.Count == MaximumEvidenceFacts) throw new ArgumentException("Evidence input exceeds the raw snapshot limit.");
            copies.Add(row is null ? null : new(row.Id, row.Criterion, row.Description, row.SourceUrl,
                row.License, row.ObservedAtUtc, row.ExpiresAtUtc));
        }
        var text = new List<string?> { name, description, countryCode, region, experienceType, wildlifePolicy,
            accessibility, visitorGuidance, evidenceCriterion, evidenceDescription, evidenceUrl, evidenceLicense,
            priceText, currency, tags, availability, category, context.Gateway, context.ContentLanguage };
        foreach (var row in copies)
        { text.Add(row?.Criterion); text.Add(row?.Description); text.Add(row?.SourceUrl); text.Add(row?.License); }
        RawFormSnapshotLimits.Check(text.ToArray());
        Name = name; Description = description; CountryCode = countryCode; Region = region;
        ExperienceType = experienceType; WildlifePolicy = wildlifePolicy;
        NoZooOrCaptiveEntertainment = noZooOrCaptiveEntertainment; Accessibility = accessibility;
        VisitorGuidance = visitorGuidance; EvidenceCriterion = evidenceCriterion;
        EvidenceDescription = evidenceDescription; EvidenceUrl = evidenceUrl; EvidenceLicense = evidenceLicense;
        PriceText = priceText; Currency = currency; Tags = tags; Availability = availability; Category = category;
        IsEditing = isEditing; EditingId = editingId; Revision = revision;
        Coordinates = coordinates; Context = context; Evidence = copies.AsReadOnly();
    }
    public string? Name { get; }
    public string? Description { get; }
    public string? CountryCode { get; }
    public string? Region { get; }
    public string? ExperienceType { get; }
    public string? WildlifePolicy { get; }
    public bool NoZooOrCaptiveEntertainment { get; }
    public string? Accessibility { get; }
    public string? VisitorGuidance { get; }
    public string? EvidenceCriterion { get; }
    public string? EvidenceDescription { get; }
    public string? EvidenceUrl { get; }
    public string? EvidenceLicense { get; }
    public string? PriceText { get; }
    public string? Currency { get; }
    public string? Tags { get; }
    public string? Availability { get; }
    public string? Category { get; }
    public bool IsEditing { get; }
    public Guid? EditingId { get; }
    public long? Revision { get; }
    public HavenPlaceCoordinateFacts Coordinates { get; }
    public HavenPlaceContextFacts Context { get; }
    public IReadOnlyList<HavenPlaceEvidenceFacts?> Evidence { get; }
}

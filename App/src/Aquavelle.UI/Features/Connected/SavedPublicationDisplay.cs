// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text.Json;
using Aquavelle.Platform.Contracts;

namespace Aquavelle.UI.Features.Connected;

/// <summary>Read-only text/value copy of one received saved server draft; never approval authority.</summary>
public sealed class SavedPublicationDisplay
{
    public Guid DocumentId { get; }
    public Guid OwnerProfileId { get; }
    public long Revision { get; }
    public string Title { get; }
    public string Kind { get; }
    public string Visibility { get; }
    public string Language { get; }
    public string Summary { get; }
    public string Body { get; }
    public IReadOnlyList<PublicationReviewField> Fields { get; }
    public IReadOnlyList<PublicationReviewItem> Steps { get; }
    public IReadOnlyList<PublicationReviewItem> Media { get; }
    public IReadOnlyList<PublicationReviewItem> Sources { get; }
    public bool HasSteps => Steps.Count != 0;
    public bool HasMedia => Media.Count != 0;
    public bool HasSources => Sources.Count != 0;

    private SavedPublicationDisplay(ContentDocumentDto source)
    {
        DocumentId = source.Id; OwnerProfileId = source.OwnerProfileId; Revision = source.Revision;
        Title = source.Title; Kind = source.Kind; Visibility = source.Visibility;
        Language = source.Language; Summary = source.Summary; Body = source.Body;
        var fields = new List<PublicationReviewField>
        {
            Field("ui.tags", string.Join("\n", source.Tags)),
            Field("ui.review.publication.saved.status", source.Status),
            Field("ui.review.publication.saved.updated", source.UpdatedAtUtc.ToString("O", CultureInfo.InvariantCulture))
        };
        if (source.Research is { } research)
        {
            fields.AddRange([Field("ui.doi", research.Doi), Field("ui.research.method", research.Method),
                Field("ui.evidence.kind", research.EvidenceKind), Field("ui.applicability", research.Applicability),
                Field("ui.review.publication.retracted", research.Retracted ? "true" : "false")]);
        }
        if (source.Showcase is { } showcase)
        {
            fields.AddRange([Field("ui.media.kind", showcase.MediaKind), Field("ui.invention.stage", showcase.InventionStage),
                Field("ui.project.url", showcase.ProjectUrl), Field("ui.review.publication.project.id", showcase.ProjectId?.ToString("D"))]);
        }
        if (source.Knowledge is { } knowledge)
        {
            fields.AddRange([Field("ui.knowledge.topic", knowledge.Topic), Field("ui.scientific.name", knowledge.ScientificName),
                Field("ui.synonyms", string.Join("\n", knowledge.Synonyms)), Field("ui.region", knowledge.Region),
                Field("ui.season", knowledge.Season), Field("ui.environment", knowledge.Environment), Field("ui.scale", knowledge.Scale),
                Field("ui.setting", knowledge.Setting), Field("ui.change.note", knowledge.ChangeNote)]);
            foreach (var mapping in knowledge.TaxonMappings)
                fields.AddRange([Field("ui.review.publication.taxon.source", mapping.Source), Field("ui.dataset", mapping.Dataset),
                    Field("ui.source.version", mapping.Version), Field("ui.source.taxon.id", mapping.TaxonId),
                    Field("ui.source.taxonomy.url", mapping.Url)]);
        }
        Fields = Array.AsReadOnly(fields.ToArray());
        // Project every nested array to new immutable text/value records. Retain no DTO or array alias.
        Steps = Array.AsReadOnly((source.Showcase?.Steps ?? []).Select(step => new PublicationReviewItem(
            step.Title, step.Instructions, [Field("ui.review.publication.step.order", Number(step.Order)),
                Field("ui.review.publication.media.id", step.MediaId?.ToString("D"))])).ToArray());
        Media = Array.AsReadOnly(source.Media.Select(CopyMedia).ToArray());
        Sources = Array.AsReadOnly(source.Sources.Select(CopySource).ToArray());
    }
    internal static SavedPublicationDisplay? Capture(ContentDocumentDto? source, Guid? id, long? revision, Guid? owner)
    {
        if (source is null || id is null || revision is null || owner is null || id == Guid.Empty || owner == Guid.Empty || revision <= 0
            || source.Id != id || source.Revision != revision || source.OwnerProfileId != owner || source.Status != "draft"
            || source.Kind is not ("news" or "research" or "showcase" or "knowledge")
            || (source.Research is not null) != (source.Kind == "research") || (source.Showcase is not null) != (source.Kind == "showcase")
            || (source.Knowledge is not null) != (source.Kind == "knowledge")
            || source.Visibility is not ("private" or "public" or "unlisted") || source.Title is null
            || source.Language is null || source.Summary is null || source.Body is null || source.Tags is null
            || source.Sources is null || source.Media is null || source.Tags.Any(value => value is null)
            || source.Sources.Any(value => value is null || value.Title is null || value.Url is null || value.Author is null
                || value.License is null || value.Identifier is null || value.Version is null || value.ExternalVersion is null
                || value.CorrectionStatus is null || value.SourceLanguage is null)
            || source.Media.Any(value => value is null || value.FileName is null || value.ContentType is null || value.Status is null
                || value.Renditions is null || value.Captions is null
                || value.Renditions.Any(item => item is null || item.Kind is null || item.Url is null || item.ContentType is null)
                || value.Captions.Any(item => item is null || item.Language is null || item.Quality is null || item.Url is null || item.Status is null))
            || source.Showcase is { } showcase && (showcase.MediaKind is null || showcase.InventionStage is null
                || showcase.Steps is null || showcase.Steps.Any(value => value is null || value.Title is null || value.Instructions is null))
            || source.Research is { } research && (research.Method is null || research.EvidenceKind is null || research.Applicability is null)
            || source.Knowledge is { } knowledge && (knowledge.Topic is null || knowledge.Region is null
                || knowledge.Season is null || knowledge.Environment is null || knowledge.Scale is null || knowledge.Setting is null
                || knowledge.ChangeNote is null || knowledge.Synonyms is null || knowledge.TaxonMappings is null
                || knowledge.Synonyms.Any(value => value is null) || knowledge.TaxonMappings.Any(value => value is null
                    || value.Source is null || value.Dataset is null || value.Version is null || value.TaxonId is null))) return null;
        return new(source);
    }
    internal bool Matches(string area, PreparedActionDto preparation, ProfileDto profile)
    {
        if (area != "content" || preparation.CapabilityId != "content.publish" || preparation.OwnerProfileId != OwnerProfileId
            || profile.Id != OwnerProfileId || preparation.ResourceId != DocumentId || preparation.ResourceRevision != Revision
            || preparation.Arguments.ValueKind != JsonValueKind.Object) return false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in preparation.Arguments.EnumerateObject())
            if (!names.Add(property.Name) || property.Name is not ("documentId" or "expectedRevision")) return false;
        if (names.Count != 2) return false;
        var id = preparation.Arguments.GetProperty("documentId"); var revision = preparation.Arguments.GetProperty("expectedRevision");
        return id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var actualId) && actualId == DocumentId
            && revision.ValueKind == JsonValueKind.Number && revision.TryGetInt64(out var actualRevision) && actualRevision == Revision;
    }
    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static PublicationReviewField Field(string key, string? value) => new(key, value ?? "");
    private static PublicationReviewItem CopySource(SourceDto source) => new(source.Title, "",
        [Field("ui.review.publication.url", source.Url), Field("ui.source.author", source.Author), Field("ui.source.licence", source.License),
            Field("ui.source.identifier", source.Identifier), Field("ui.source.version", source.Version),
            Field("ui.review.publication.external.version", source.ExternalVersion), Field("ui.source.rights.url", source.RightsUrl),
            Field("ui.source.publication.date", source.PublicationDate), Field("ui.source.correction.status", source.CorrectionStatus),
            Field("ui.review.publication.retrieved", source.RetrievedAtUtc?.ToString("O", CultureInfo.InvariantCulture)),
            Field("ui.source.language", source.SourceLanguage)]);
    private static PublicationReviewItem CopyMedia(MediaDto media)
    {
        var fields = new List<PublicationReviewField>
        {
            Field("ui.review.publication.media.id", media.Id.ToString("D")), Field("ui.review.publication.media.revision", Number(media.Revision)),
            Field("ui.review.publication.media.type", media.ContentType), Field("ui.review.publication.media.bytes", Number(media.SizeBytes)),
            Field("ui.review.publication.media.status", media.Status), Field("ui.review.publication.url", media.Url),
            Field("ui.review.publication.poster", media.PosterUrl)
        };
        foreach (var rendition in media.Renditions)
            fields.AddRange([Field("ui.review.publication.rendition", rendition.Kind), Field("ui.review.publication.url", rendition.Url),
                Field("ui.review.publication.media.type", rendition.ContentType), Field("ui.review.publication.width", rendition.Width?.ToString(CultureInfo.InvariantCulture)),
                Field("ui.review.publication.height", rendition.Height?.ToString(CultureInfo.InvariantCulture)),
                Field("ui.review.publication.bitrate", rendition.Bitrate?.ToString(CultureInfo.InvariantCulture))]);
        foreach (var caption in media.Captions)
            fields.AddRange([Field("ui.review.publication.caption.id", caption.Id.ToString("D")), Field("ui.source.language", caption.Language),
                Field("ui.review.publication.caption.quality", caption.Quality), Field("ui.review.publication.url", caption.Url),
                Field("ui.review.publication.transcript", caption.TranscriptUrl), Field("ui.review.publication.media.status", caption.Status),
                Field("ui.review.publication.source.revision", Number(caption.SourceRevision))]);
        return new(media.FileName, "", fields.ToArray());
    }
}
public sealed record PublicationReviewField(string Key, string Value)
{
    public string ResourceName => Key["ui.".Length..];
}
public sealed class PublicationReviewItem
{
    public string Title { get; }
    public string Body { get; }
    public IReadOnlyList<PublicationReviewField> Fields { get; }
    internal PublicationReviewItem(string title, string body, PublicationReviewField[] fields)
    { Title = title; Body = body; Fields = Array.AsReadOnly(fields.ToArray()); }
}

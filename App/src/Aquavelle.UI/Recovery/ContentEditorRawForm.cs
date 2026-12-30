// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;

namespace Aquavelle.UI.Recovery;

/// <summary>Unparsed content editor strings, including unfinished step/mapping/translation input.
/// Null, invalid text and incomplete UTF-16 remain distinct. These are not a wire request or authority.</summary>
public sealed record ContentEditorRawFields
{
    public string? Kind { get; init; }
    public string? Language { get; init; }
    public string? Title { get; init; }
    public string? Summary { get; init; }
    public string? Body { get; init; }
    public string? Tags { get; init; }
    public string? Visibility { get; init; }
    public string? SourceUrl { get; init; }
    public string? SourceTitle { get; init; }
    public string? SourceLicense { get; init; }
    public string? SourceAuthor { get; init; }
    public string? SourceIdentifier { get; init; }
    public string? SourceVersion { get; init; }
    public string? SourceExternalVersion { get; init; }
    public string? SourceLanguage { get; init; }
    public string? SourceRightsUrl { get; init; }
    public string? SourcePublicationDate { get; init; }
    public string? SourceCorrectionStatus { get; init; }
    public string? MappingSource { get; init; }
    public string? MappingDataset { get; init; }
    public string? MappingVersion { get; init; }
    public string? MappingTaxonId { get; init; }
    public string? MappingUrl { get; init; }
    public string? Season { get; init; }
    public string? Environment { get; init; }
    public string? Scale { get; init; }
    public string? Setting { get; init; }
    public string? ResearchMethod { get; init; }
    public string? KnowledgeTopic { get; init; }
    public string? EvidenceKind { get; init; }
    public string? Applicability { get; init; }
    public string? Doi { get; init; }
    public string? InventionStage { get; init; }
    public string? ScientificName { get; init; }
    public string? Synonyms { get; init; }
    public string? Region { get; init; }
    public string? ChangeNote { get; init; }
    public string? StepTitle { get; init; }
    public string? StepInstructions { get; init; }
    public string? TranslationLanguage { get; init; }
    public string? TranslationTitle { get; init; }
    public string? TranslationSummary { get; init; }
    public string? TranslationBody { get; init; }
    public bool ResearchRetracted { get; init; }
    public bool IsEditing { get; init; }
    public bool IsCorrection { get; init; }
    public Guid? EditingId { get; init; }
    public long? Revision { get; init; }
    public Guid? LinkedProjectId { get; init; }
    public DateTimeOffset SourceRetrievedAtUtc { get; init; }
    public string? ExistingProjectUrl { get; init; }
    internal IEnumerable<string?> Text => [
Kind, Language, Title, Summary, Body, Tags, Visibility, SourceUrl, SourceTitle, SourceLicense, SourceAuthor, SourceIdentifier, SourceVersion, SourceExternalVersion, SourceLanguage, SourceRightsUrl, SourcePublicationDate, SourceCorrectionStatus, MappingSource, MappingDataset, MappingVersion, MappingTaxonId, MappingUrl, Season, Environment, Scale, Setting, ResearchMethod, KnowledgeTopic, EvidenceKind, Applicability, Doi, InventionStage, ScientificName, Synonyms, Region, ChangeNote, StepTitle, StepInstructions, TranslationLanguage, TranslationTitle, TranslationSummary, TranslationBody, ExistingProjectUrl];
}

/// <summary>Deep immutable copies of uploaded-media metadata, not a playback grant.</summary>
public sealed class ContentEditorMediaRaw
{
    internal ContentEditorMediaRaw(MediaDto value)
    {
        Id = value.Id; Revision = value.Revision; FileName = value.FileName; ContentType = value.ContentType;
        SizeBytes = value.SizeBytes; Url = value.Url; Status = value.Status; PosterUrl = value.PosterUrl;
        Renditions = new System.Collections.ObjectModel.ReadOnlyCollection<MediaRenditionDto>(value.Renditions.Select(item => item with { }).ToArray());
        Captions = new System.Collections.ObjectModel.ReadOnlyCollection<CaptionDto>(value.Captions.Select(item => item with { }).ToArray());
    }
    public Guid Id { get; }
    public long Revision { get; }
    public string? FileName { get; }
    public string? ContentType { get; }
    public long SizeBytes { get; }
    public string? Url { get; }
    public string? Status { get; }
    public string? PosterUrl { get; }
    public IReadOnlyList<MediaRenditionDto> Renditions { get; }
    public IReadOnlyList<CaptionDto> Captions { get; }
    internal IEnumerable<string?> Text => new[] { FileName, ContentType, Url, Status, PosterUrl }
        .Concat(Renditions.SelectMany(item => new[] { item.Kind, item.Url, item.ContentType }))
        .Concat(Captions.SelectMany(item => new[] { item.Language, item.Quality, item.Url, item.TranscriptUrl, item.Status }));
}

/// <summary>
/// Memory-only original content input with bounded deep collection copies. Source/ID/revision values
/// are descriptive, not authenticated context, a committed snapshot, native proof or durable recovery.
/// The original producer/receiver/token/actor are retained separately by DocumentsViewModel.
/// </summary>
public sealed class ContentEditorRawForm
{
    public const string Schema = "aquavelle.raw.content-editor/1";
    // Memory-capture bound; it neither truncates invalid input nor changes Server business limits.
    public const int MaximumCollectionItems = 1024;
    public ContentEditorRawForm(ContentEditorRawFields fields, IEnumerable<MediaDto> uploadedMedia,
        IEnumerable<TutorialStepDto> tutorialSteps, IEnumerable<TaxonMappingDto> taxonMappings,
        IEnumerable<SourceDto> existingSources, MediaDto? pendingStepMedia)
    {
        ArgumentNullException.ThrowIfNull(fields);
        Fields = fields with { };
        var media = CopyBounded(uploadedMedia); var steps = CopyBounded(tutorialSteps);
        var mappings = CopyBounded(taxonMappings); var sources = CopyBounded(existingSources);
        var remainingItems = 4096 - media.Length - steps.Length - mappings.Length - sources.Length;
        void CheckMedia(MediaDto item)
        {
            if (item.Renditions.Length > MaximumCollectionItems || item.Captions.Length > MaximumCollectionItems
                || item.Renditions.Any(value => value is null) || item.Captions.Any(value => value is null))
                throw new ArgumentException("Content media metadata is incomplete or exceeds the raw collection limit.");
            remainingItems -= item.Renditions.Length + item.Captions.Length;
            if (remainingItems < 0) throw new ArgumentException("Content raw metadata exceeds the total collection limit.");
        }
        foreach (var item in media) CheckMedia(item);
        if (pendingStepMedia is not null) CheckMedia(pendingStepMedia);
        UploadedMedia = new System.Collections.ObjectModel.ReadOnlyCollection<ContentEditorMediaRaw>(media.Select(item => new ContentEditorMediaRaw(item)).ToArray());
        TutorialSteps = new System.Collections.ObjectModel.ReadOnlyCollection<TutorialStepDto>(steps.Select(item => item with { }).ToArray());
        TaxonMappings = new System.Collections.ObjectModel.ReadOnlyCollection<TaxonMappingDto>(mappings.Select(item => item with { }).ToArray());
        ExistingSources = new System.Collections.ObjectModel.ReadOnlyCollection<SourceDto>(sources.Select(item => item with { }).ToArray());
        PendingStepMedia = pendingStepMedia is null ? null : new(pendingStepMedia);
        var text = Fields.Text.Concat(UploadedMedia.SelectMany(item => item.Text))
            .Concat(PendingStepMedia?.Text ?? [])
            .Concat(TutorialSteps.SelectMany(item => new[] { item.Title, item.Instructions }))
            .Concat(TaxonMappings.SelectMany(item => new[] { item.Source, item.Dataset, item.Version, item.TaxonId, item.Url }))
            .Concat(ExistingSources.SelectMany(item => new[] { item.Url, item.Title, item.Author, item.License,
                item.Identifier, item.Version, item.ExternalVersion, item.RightsUrl, item.PublicationDate,
                item.CorrectionStatus, item.SourceLanguage })).ToArray();
        RawFormSnapshotLimits.Check(text);
    }
    private static T[] CopyBounded<T>(IEnumerable<T> values) where T : class
    {
        ArgumentNullException.ThrowIfNull(values);
        var copy = new List<T>();
        foreach (var item in values)
        {
            if (item is null || copy.Count == MaximumCollectionItems)
                throw new ArgumentException("Content raw collection is incomplete or exceeds its limit.");
            copy.Add(item);
        }
        return copy.ToArray();
    }
    public ContentEditorRawFields Fields { get; }
    public IReadOnlyList<ContentEditorMediaRaw> UploadedMedia { get; }
    public IReadOnlyList<TutorialStepDto> TutorialSteps { get; }
    public IReadOnlyList<TaxonMappingDto> TaxonMappings { get; }
    public IReadOnlyList<SourceDto> ExistingSources { get; }
    public ContentEditorMediaRaw? PendingStepMedia { get; }
    public bool HasPendingDetail => new[] { Fields.StepTitle, Fields.StepInstructions, Fields.MappingSource,
        Fields.MappingDataset, Fields.MappingVersion, Fields.MappingTaxonId, Fields.MappingUrl }
        .Any(value => !string.IsNullOrWhiteSpace(value)) || PendingStepMedia is not null;
    internal string EditorFingerprint()
    {
        var f = Fields;
        var values = new System.Text.Json.Nodes.JsonArray();
        foreach (var value in new[] { f.Kind, f.Title, f.Summary, f.Body, f.Language, f.Tags, f.Visibility,
            f.SourceUrl, f.SourceTitle, f.SourceLicense, f.SourceAuthor, f.SourceIdentifier, f.SourceVersion,
            f.SourceExternalVersion, f.SourceLanguage, f.SourceRightsUrl, f.SourcePublicationDate,
            f.SourceCorrectionStatus, f.ResearchMethod, f.EvidenceKind, f.Applicability, f.Doi,
            f.ResearchRetracted.ToString(), f.InventionStage, f.KnowledgeTopic, f.ScientificName, f.Synonyms,
            f.Region, f.Season, f.Environment, f.Scale, f.Setting, f.ChangeNote, f.LinkedProjectId?.ToString() }) values.Add(value);
        foreach (var item in UploadedMedia) values.Add(item.Id.ToString());
        foreach (var item in TutorialSteps) values.Add(new System.Text.Json.Nodes.JsonArray(item.Order, item.Title, item.Instructions, item.MediaId?.ToString()));
        foreach (var item in TaxonMappings) values.Add(new System.Text.Json.Nodes.JsonArray(item.Source, item.Dataset, item.Version, item.TaxonId, item.Url));
        return values.ToJsonString();
    }
}

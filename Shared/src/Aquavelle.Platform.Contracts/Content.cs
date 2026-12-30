// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Platform.Contracts;

/// <summary>Server-approved public presentation; private child/account/profile details are excluded.</summary>
public sealed record PublicationAuthorDto(string DisplayName, bool IsPseudonymous, Guid? PublicProfileId);

public sealed record ResearchDetailsDto(string? Doi, string Method, string EvidenceKind,
    string Applicability, bool Retracted);
public sealed record TutorialStepDto(int Order, string Title, string Instructions, Guid? MediaId);
public sealed record DiscoverySelectionInput(long ExpectedRevision, bool Selected);
public sealed record ShowcaseDetailsDto(string MediaKind, string InventionStage,
    string? ProjectUrl, Guid? ProjectId, TutorialStepDto[] Steps)
{
    public bool Equals(ShowcaseDetailsDto? other) =>
        other is not null
        && EqualityComparer<string>.Default.Equals(MediaKind, other.MediaKind)
        && EqualityComparer<string>.Default.Equals(InventionStage, other.InventionStage)
        && EqualityComparer<string?>.Default.Equals(ProjectUrl, other.ProjectUrl)
        && ProjectId == other.ProjectId
        && ContractEquality.SequenceEquals(Steps, other.Steps);

    public override int GetHashCode() => HashCode.Combine(
        MediaKind, InventionStage, ProjectUrl, ProjectId,
        ContractEquality.SequenceHashCode(Steps));
}
public sealed record TaxonMappingDto(string Source, string Dataset, string Version,
    string TaxonId, string? Url);
public sealed record TranslationReviewDto(Guid Id, Guid DocumentId, Guid ContributorProfileId,
    long SourceRevision, string Language, string Title, string Summary, string Body,
    string Quality, string Status, long Revision);
public sealed record KnowledgeDetailsDto(string Topic, string? ScientificName,
    string[] Synonyms, string Region, string Season, string Environment, string Scale,
    string Setting, string ChangeNote, TaxonMappingDto[] TaxonMappings)
{
    public bool Equals(KnowledgeDetailsDto? other) =>
        other is not null
        && EqualityComparer<string>.Default.Equals(Topic, other.Topic)
        && EqualityComparer<string?>.Default.Equals(ScientificName, other.ScientificName)
        && ContractEquality.SequenceEquals(Synonyms, other.Synonyms)
        && EqualityComparer<string>.Default.Equals(Region, other.Region)
        && EqualityComparer<string>.Default.Equals(Season, other.Season)
        && EqualityComparer<string>.Default.Equals(Environment, other.Environment)
        && EqualityComparer<string>.Default.Equals(Scale, other.Scale)
        && EqualityComparer<string>.Default.Equals(Setting, other.Setting)
        && EqualityComparer<string>.Default.Equals(ChangeNote, other.ChangeNote)
        && ContractEquality.SequenceEquals(TaxonMappings, other.TaxonMappings);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Topic);
        hash.Add(ScientificName);
        hash.Add(ContractEquality.SequenceHashCode(Synonyms));
        hash.Add(Region);
        hash.Add(Season);
        hash.Add(Environment);
        hash.Add(Scale);
        hash.Add(Setting);
        hash.Add(ChangeNote);
        hash.Add(ContractEquality.SequenceHashCode(TaxonMappings));
        return hash.ToHashCode();
    }
}

/// <summary>Immutable suggested text; ownership, visibility and media cannot be changed here.</summary>
public sealed record KnowledgeCorrectionInput(long BaseRevision, string Title, string Summary,
    string Body, string Language, string[] Tags, SourceDto[] Sources, KnowledgeDetailsDto Knowledge);
public sealed record KnowledgeCorrectionReviewInput(long ExpectedRevision, string PayloadSha256,
    string Decision, string Reason);
public sealed record KnowledgeCorrectionProposalDto(Guid Id, Guid DocumentId, long BaseRevision,
    KnowledgeCorrectionInput? Content, bool ContentAvailable, PublicationAuthorDto Contributor, string Status, long Revision,
    string PayloadSha256, DateTimeOffset CreatedAtUtc, DateTimeOffset? ReviewedAtUtc,
    string ReviewReason, long? AppliedDraftRevision);
/// <summary>Current safe attribution. A withheld historical source note is empty with NoteAvailable=false.</summary>
public sealed record PublicationContributionDto(PublicationAuthorDto Contributor, string ChangeNote,
    long BaseRevision, long AppliedRevision, bool NoteAvailable);

public sealed record MediaRenditionDto(string Kind, string Url, string ContentType,
    int? Width, int? Height, long? Bitrate);
public sealed record CaptionDto(string Language, string Quality, string Url, string? TranscriptUrl)
{
    public Guid Id { get; init; }
    public string Status { get; init; } = "pending-review";
    public long SourceRevision { get; init; }
}
public sealed record CaptionReviewDto(Guid Id, Guid MediaId, Guid OwnerProfileId,
    string Language, string Transcript, string Quality, string Status,
    long SourceRevision, long Revision);
public sealed record MediaDto
{
    public Guid Id { get; init; }
    public long Revision { get; init; }
    public string FileName { get; init; } = "";
    public string ContentType { get; init; } = "application/octet-stream";
    public long SizeBytes { get; init; }
    public string? Url { get; init; }
    public string Status { get; init; } = "pending";
    public MediaRenditionDto[] Renditions { get; init; } = [];
    public CaptionDto[] Captions { get; init; } = [];
    public string? PosterUrl { get; init; }

    public bool Equals(MediaDto? other) =>
        other is not null
        && Id == other.Id
        && Revision == other.Revision
        && EqualityComparer<string>.Default.Equals(FileName, other.FileName)
        && EqualityComparer<string>.Default.Equals(ContentType, other.ContentType)
        && SizeBytes == other.SizeBytes
        && EqualityComparer<string?>.Default.Equals(Url, other.Url)
        && EqualityComparer<string>.Default.Equals(Status, other.Status)
        && ContractEquality.SequenceEquals(Renditions, other.Renditions)
        && ContractEquality.SequenceEquals(Captions, other.Captions)
        && EqualityComparer<string?>.Default.Equals(PosterUrl, other.PosterUrl);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Id);
        hash.Add(Revision);
        hash.Add(FileName);
        hash.Add(ContentType);
        hash.Add(SizeBytes);
        hash.Add(Url);
        hash.Add(Status);
        hash.Add(ContractEquality.SequenceHashCode(Renditions));
        hash.Add(ContractEquality.SequenceHashCode(Captions));
        hash.Add(PosterUrl);
        return hash.ToHashCode();
    }
}

/// <summary>Publication envelope with mutually exclusive, typed kind details.</summary>
public sealed record ContentDocumentDto
{
    public PublicationAuthorDto Author { get; init; } = new("", true, null);
    /// <summary>Bounded live preview; durable attribution is separate from immutable document snapshots.</summary>
    public PublicationContributionDto[] Contributions { get; init; } = [];
    /// <summary>Continue using this document's exact displayed Revision and the same authorized reader scope.</summary>
    public string? ContributionsNextCursor { get; init; }
    public bool IsDiscoverySelected { get; init; }
    public Guid Id { get; init; }
    public string Kind { get; init; } = "news";
    public Guid OwnerProfileId { get; init; }
    public string Title { get; init; } = "";
    public string Summary { get; init; } = "";
    public string Body { get; init; } = "";
    public string Language { get; init; } = "und";
    public string[] Tags { get; init; } = [];
    public string Visibility { get; init; } = "private";
    public string Status { get; init; } = "draft";
    public long Revision { get; init; }
    public DateTimeOffset? PublishedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; }
    public SourceDto[] Sources { get; init; } = [];
    public MediaDto[] Media { get; init; } = [];
    public ResearchDetailsDto? Research { get; init; }
    public ShowcaseDetailsDto? Showcase { get; init; }
    public KnowledgeDetailsDto? Knowledge { get; init; }
    public TranslationDto[] Translations { get; init; } = [];
    public string? TranslationsNextCursor { get; init; }

    public bool Equals(ContentDocumentDto? other) =>
        other is not null
        && EqualityComparer<PublicationAuthorDto>.Default.Equals(Author, other.Author)
        && ContractEquality.SequenceEquals(Contributions, other.Contributions)
        && EqualityComparer<string?>.Default.Equals(ContributionsNextCursor, other.ContributionsNextCursor)
        && IsDiscoverySelected == other.IsDiscoverySelected
        && Id == other.Id
        && EqualityComparer<string>.Default.Equals(Kind, other.Kind)
        && OwnerProfileId == other.OwnerProfileId
        && EqualityComparer<string>.Default.Equals(Title, other.Title)
        && EqualityComparer<string>.Default.Equals(Summary, other.Summary)
        && EqualityComparer<string>.Default.Equals(Body, other.Body)
        && EqualityComparer<string>.Default.Equals(Language, other.Language)
        && ContractEquality.SequenceEquals(Tags, other.Tags)
        && EqualityComparer<string>.Default.Equals(Visibility, other.Visibility)
        && EqualityComparer<string>.Default.Equals(Status, other.Status)
        && Revision == other.Revision
        && PublishedAtUtc == other.PublishedAtUtc
        && UpdatedAtUtc == other.UpdatedAtUtc
        && ContractEquality.SequenceEquals(Sources, other.Sources)
        && ContractEquality.SequenceEquals(Media, other.Media)
        && EqualityComparer<ResearchDetailsDto?>.Default.Equals(Research, other.Research)
        && EqualityComparer<ShowcaseDetailsDto?>.Default.Equals(Showcase, other.Showcase)
        && EqualityComparer<KnowledgeDetailsDto?>.Default.Equals(Knowledge, other.Knowledge)
        && ContractEquality.SequenceEquals(Translations, other.Translations)
        && EqualityComparer<string?>.Default.Equals(TranslationsNextCursor, other.TranslationsNextCursor);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Author);
        hash.Add(ContractEquality.SequenceHashCode(Contributions));
        hash.Add(ContributionsNextCursor);
        hash.Add(IsDiscoverySelected);
        hash.Add(Id);
        hash.Add(Kind);
        hash.Add(OwnerProfileId);
        hash.Add(Title);
        hash.Add(Summary);
        hash.Add(Body);
        hash.Add(Language);
        hash.Add(ContractEquality.SequenceHashCode(Tags));
        hash.Add(Visibility);
        hash.Add(Status);
        hash.Add(Revision);
        hash.Add(PublishedAtUtc);
        hash.Add(UpdatedAtUtc);
        hash.Add(ContractEquality.SequenceHashCode(Sources));
        hash.Add(ContractEquality.SequenceHashCode(Media));
        hash.Add(Research);
        hash.Add(Showcase);
        hash.Add(Knowledge);
        hash.Add(ContractEquality.SequenceHashCode(Translations));
        hash.Add(TranslationsNextCursor);
        return hash.ToHashCode();
    }
}

public sealed record DocumentInput
{
    public string Kind { get; init; } = "showcase";
    public string Title { get; init; } = "";
    public string Summary { get; init; } = "";
    public string Body { get; init; } = "";
    public string Language { get; init; } = "und";
    public string[] Tags { get; init; } = [];
    public string Visibility { get; init; } = "private";
    public SourceDto[] Sources { get; init; } = [];
    public Guid[] MediaIds { get; init; } = [];
    public ResearchDetailsDto? Research { get; init; }
    public ShowcaseDetailsDto? Showcase { get; init; }
    public KnowledgeDetailsDto? Knowledge { get; init; }
    public long? ExpectedRevision { get; init; }
}

internal static class ContractEquality
{
    internal static bool SequenceEquals<T>(T[]? left, T[]? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null || left.Length != right.Length) return false;
        var comparer = EqualityComparer<T>.Default;
        for (var i = 0; i < left.Length; i++)
            if (!comparer.Equals(left[i], right[i])) return false;
        return true;
    }

    internal static int SequenceHashCode<T>(T[]? items)
    {
        if (items is null) return 0;
        var hash = new HashCode();
        hash.Add(items.Length);
        foreach (var item in items) hash.Add(item);
        return hash.ToHashCode();
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text.Json;
using Aquavelle.Platform.Contracts;

namespace Aquavelle.UI.Features.Connected;

/// <summary>Immutable known saved-resource values for one original publication review; never authority.</summary>
public sealed class SavedResourceDisplay
{
    private readonly Guid actorProfileId;
    private readonly string area, capability, argumentId;
    public string Kind { get; }
    public Guid ResourceId { get; }
    public Guid OwnerProfileId { get; }
    public long Revision { get; }
    public string Title { get; }
    public bool HasTitle => Title.Length != 0;
    public string Body { get; }
    public IReadOnlyList<PublicationReviewField> PrimaryFields { get; }
    public IReadOnlyList<PublicationReviewField> Fields { get; }
    public IReadOnlyList<PublicationReviewItem> Items { get; }
    public bool HasItems => Items.Count != 0;
    public bool HasMoreChannels { get; }

    private SavedResourceDisplay(string kind, string area, string capability, string argumentId,
        Guid id, Guid owner, long revision, Guid actor, string title, string body,
        IEnumerable<PublicationReviewField> primary, IEnumerable<PublicationReviewField> fields,
        IEnumerable<PublicationReviewItem>? items = null, bool moreChannels = false)
    {
        Kind = kind; this.area = area; this.capability = capability; this.argumentId = argumentId;
        ResourceId = id; OwnerProfileId = owner; Revision = revision; actorProfileId = actor;
        Title = title; Body = body;
        PrimaryFields = Array.AsReadOnly(primary.ToArray()); Fields = Array.AsReadOnly(fields.ToArray());
        Items = Array.AsReadOnly((items ?? []).ToArray()); HasMoreChannels = moreChannels;
    }
    private static bool Identity(Guid id, long revision, Guid? expectedId, long? expectedRevision, Guid? actor) =>
        id != Guid.Empty && revision > 0 && id == expectedId && revision == expectedRevision && actor is { } value && value != Guid.Empty;
    private static PublicationReviewField Field(string key, string? value) => new(key, value ?? "");
    private static string Id(Guid value) => value.ToString("D");
    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static string? Date(DateTimeOffset? value) => value?.ToString("O", CultureInfo.InvariantCulture);

    internal static SavedResourceDisplay? CaptureListing(ListingDto? source, Guid? id, long? revision, Guid? actor)
    {
        if (source is null || !Identity(source.Id, source.Revision, id, revision, actor) || source.OwnerProfileId == Guid.Empty
            || source.Title is null || source.Description is null || source.Category is null || source.CountryCode is null
            || source.Region is null || source.Currency is null || source.Language is null || source.Tags is null
            || source.Availability is null || source.Eligibility is null || source.Status is null || source.Tags.Any(value => value is null)
            || source.Product is { Name: null }) return null;
        var fields = new List<PublicationReviewField>
        {
            Field("ui.review.resource.owner.id", Id(source.OwnerProfileId)), Field("ui.category", source.Category),
            Field("ui.country.code", source.CountryCode), Field("ui.language", source.Language),
            Field("ui.tags", string.Join("\n", source.Tags)), Field("ui.review.resource.eligibility", source.Eligibility),
            Field("ui.review.publication.saved.status", source.Status), Field("ui.review.resource.published.at", Date(source.PublishedAtUtc))
        };
        if (source.Product is { } product)
            fields.AddRange([Field("ui.product.name", product.Name), Field("ui.scientific.name", product.ScientificName),
                Field("ui.regulatory.identifier", product.RegulatoryIdentifier)]);
        else fields.Add(Field("ui.review.resource.product.none", ""));
        // Price remains the exact decimal from the received DTO; no binary float or currency substitution.
        return new("listing", "app-services", "market.listing.publish", "listingId", source.Id, source.OwnerProfileId,
            source.Revision, actor!.Value, source.Title, source.Description,
            [Field(source.Price is null ? "ui.review.resource.price.unspecified" : "ui.review.resource.price", source.Price?.ToString(CultureInfo.InvariantCulture)),
                Field("ui.currency", source.Currency), Field("ui.region", source.Region), Field("ui.availability", source.Availability)], fields);
    }
    internal static SavedResourceDisplay? CapturePlace(PlaceDto? source, Guid? id, long? revision, Guid? actor)
    {
        if (source is null || !Identity(source.Id, source.Revision, id, revision, actor) || source.HostProfileId == Guid.Empty
            || source.Name is null || source.Description is null || source.CountryCode is null || source.Region is null
            || source.ExperienceType is null || source.WildlifePolicy is null || source.Accessibility is null
            || source.VisitorGuidance is null || source.Language is null || source.Status is null
            || source.CurationStatus is null || source.CurationReason is null || source.Evidence is null
            || source.Latitude is { } lat && !double.IsFinite(lat) || source.Longitude is { } lon && !double.IsFinite(lon)
            || source.Evidence.Any(value => value is null || value.Criterion is null || value.Description is null
                || value.SourceUrl is null || value.License is null)) return null;
        return new("place", "app-services", "haven.place.publish", "placeId", source.Id, source.HostProfileId,
            source.Revision, actor!.Value, source.Name, source.Description,
            [Field("ui.region", source.Region), Field("ui.experience.type", source.ExperienceType),
                Field(source.SensitiveCoordinates ? "ui.review.resource.coordinates.private" : "ui.review.resource.coordinates.public", "")],
            [Field("ui.review.resource.host.id", Id(source.HostProfileId)), Field("ui.country.code", source.CountryCode),
                Field("ui.latitude.decimal.degrees", source.Latitude?.ToString("R", CultureInfo.InvariantCulture)),
                Field("ui.longitude.decimal.degrees", source.Longitude?.ToString("R", CultureInfo.InvariantCulture)),
                Field("ui.wildlife.policy", source.WildlifePolicy),
                Field(source.NoZooOrCaptiveEntertainment ? "ui.review.resource.no.zoo.declared" : "ui.review.resource.no.zoo.not.declared", ""),
                Field("ui.accessibility", source.Accessibility), Field("ui.visitor.guidance", source.VisitorGuidance),
                Field("ui.language", source.Language), Field("ui.review.publication.saved.status", source.Status),
                Field("ui.review.resource.curation.status", source.CurationStatus), Field("ui.review.resource.curation.reason", source.CurationReason),
                Field("ui.review.resource.published.at", Date(source.PublishedAtUtc))],
            source.Evidence.Select(value => new PublicationReviewItem(value.Criterion, value.Description,
                [Field("ui.review.resource.evidence.id", Id(value.Id)), Field("ui.evidence.source.url", value.SourceUrl),
                    Field("ui.evidence.reuse.licence", value.License), Field("ui.review.resource.observed.at", Date(value.ObservedAtUtc)),
                    Field("ui.review.resource.expires.at", Date(value.ExpiresAtUtc))])));
    }
    internal static SavedResourceDisplay? CaptureGroup(GroupDto? source, Guid? actor)
    {
        if (source is null || !Identity(source.Id, source.Revision, source.Id, source.Revision, actor) || source.OwnerProfileId == Guid.Empty
            || source.Name is null || source.Description is null || source.Language is null || source.Visibility is null
            || source.Status is null || source.Visibility is not ("public" or "private")
            || source.Channels is null || source.Channels.Any(value => value is null
                || value.Id == Guid.Empty || value.GroupId != source.Id || value.Revision <= 0 || value.Name is null || value.Description is null)) return null;
        // A managed group can belong to a different profile. Saved ownership is not acting authority.
        return new("group", "community", "community.group.publish", "groupId", source.Id, source.OwnerProfileId,
            source.Revision, actor!.Value, source.Name, source.Description,
            [Field("ui.group.visibility", source.Visibility), Field("ui.language", source.Language)],
            [Field("ui.review.resource.owner.id", Id(source.OwnerProfileId)), Field("ui.review.resource.membership.role", source.MembershipRole),
                Field("ui.review.publication.saved.status", source.Status)],
            source.Channels.Select(value => new PublicationReviewItem(value.Name, value.Description,
                [Field("ui.review.resource.channel.id", Id(value.Id)), Field("ui.review.resource.group.id", Id(value.GroupId)),
                    Field("ui.review.publication.source.revision", Number(value.Revision))])), source.ChannelsNextCursor is not null);
    }
    internal static SavedResourceDisplay? CapturePost(PostDto? source, Guid? actor)
    {
        if (source is null || !Identity(source.Id, source.Revision, source.Id, source.Revision, actor)
            || source.GroupId == Guid.Empty || source.ChannelId == Guid.Empty || source.Body is null || source.Language is null
            || source.Status is null || source.Author is null || source.Author.DisplayName is null) return null;
        return new("post", "community", "community.post.publish", "postId", source.Id, source.OwnerProfileId,
            source.Revision, actor!.Value, "", source.Body,
            [Field("ui.review.resource.group.id", Id(source.GroupId)), Field("ui.review.resource.channel.id", Id(source.ChannelId)),
                Field(source.ReplyToId is null ? "ui.review.resource.new.post" : "ui.review.resource.reply.id", source.ReplyToId?.ToString("D"))],
            [Field("ui.review.resource.owner.id", Id(source.OwnerProfileId)), Field("ui.language", source.Language),
                Field("ui.review.resource.created.at", Date(source.CreatedAtUtc)), Field("ui.review.publication.saved.status", source.Status),
                Field("ui.review.resource.author", source.Author.DisplayName),
                Field("ui.review.resource.author.pseudonymous", source.Author.IsPseudonymous ? "true" : "false"),
                Field("ui.review.resource.author.public.id", source.Author.PublicProfileId?.ToString("D"))]);
    }
    internal bool Matches(string actualArea, PreparedActionDto preparation, ProfileDto originalActor)
    {
        if (actualArea != area || preparation.CapabilityId != capability || originalActor.Id != actorProfileId
            || preparation.OwnerProfileId != actorProfileId || preparation.ResourceId != ResourceId
            || preparation.ResourceRevision != Revision || preparation.Arguments.ValueKind != JsonValueKind.Object) return false;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in preparation.Arguments.EnumerateObject())
            if (!keys.Add(property.Name) || property.Name != argumentId && property.Name != "expectedRevision") return false;
        if (keys.Count != 2) return false;
        var id = preparation.Arguments.GetProperty(argumentId); var revision = preparation.Arguments.GetProperty("expectedRevision");
        return id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var value) && value == ResourceId
            && revision.ValueKind == JsonValueKind.Number && revision.TryGetInt64(out var expected) && expected == Revision;
    }
}

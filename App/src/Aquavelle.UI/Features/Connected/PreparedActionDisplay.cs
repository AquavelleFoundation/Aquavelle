// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Aquavelle.Platform.Contracts;

namespace Aquavelle.UI.Features.Connected;

/// <summary>Read-only product presentation of one exact preparation; never approval authority.</summary>
public sealed record PreparedActionDisplay
{
    public string Summary { get; init; } = "";
    public string Arguments { get; init; } = "";
    public string Context { get; init; } = "";
    public string PayloadIdentity { get; init; } = "";
    public bool HasReadableMessage { get; init; }
    public SavedPublicationDisplay? Publication { get; init; }
    public bool HasReadablePublication => Publication is not null;
    public SavedResourceDisplay? Resource { get; init; }
    public bool HasReadableResource => Resource is not null;
    public bool HasReadableDetails => HasReadableMessage || HasReadablePublication || HasReadableResource;
    public bool ShowSummary => !HasReadableResource;
    public bool ShowRawArguments => !HasReadableDetails;
    public Guid FromProfileId { get; init; }
    public string FromDisplayName { get; init; } = "";
    public string DestinationKind { get; init; } = "";
    public Guid DestinationId { get; init; }
    public string? RecipientDisplayName { get; init; }
    public bool HasRecipientDisplayName => HasReadableMessage && RecipientDisplayName is not null;
    public bool ShowDestinationKind => !HasRecipientDisplayName;
    public long? ResourceRevision { get; init; }
    public bool HasResourceRevision => ResourceRevision is not null;
    public string Body { get; init; } = "";
    public string? Language { get; init; }
    public bool HasLanguage => Language is not null;
    public PublishedDiscussionContextDto? DiscussionContext { get; init; }
    public bool HasDiscussionContext => DiscussionContext is not null;
    public ProjectDiscussionScopeDto? ProjectDiscussion { get; init; }
    public bool HasProjectDiscussion => ProjectDiscussion is not null;
    public DateTimeOffset ExpiresAtUtc { get; init; }

    internal static PreparedActionDisplay Create(string area, PreparedActionDto preparation,
        ProfileDto originalProfile, string arguments, string context, SavedPublicationDisplay? savedPublication = null,
        PreparedRecipientContext? recipientContext = null, SavedResourceDisplay? savedResource = null)
    {
        var raw = new PreparedActionDisplay
        { Summary = preparation.Summary, Arguments = arguments, Context = context, PayloadIdentity = preparation.PayloadSha256 };
        if (savedPublication is not null && savedPublication.Matches(area, preparation, originalProfile))
            return raw with { Publication = savedPublication, FromProfileId = originalProfile.Id,
                FromDisplayName = originalProfile.DisplayName, ExpiresAtUtc = preparation.ExpiresAtUtc };
        if (savedResource is not null && savedResource.Matches(area, preparation, originalProfile))
            return raw with { Resource = savedResource, FromProfileId = originalProfile.Id,
                FromDisplayName = originalProfile.DisplayName, ExpiresAtUtc = preparation.ExpiresAtUtc };
        if (area == "community" && preparation.CapabilityId is "community.message.context.send" or "community.message.project-summary.send")
        {
            var message = ActionReviewViewModel.DescribeMessage(preparation, originalProfile.Id);
            // The parser is pure wire validation; this display does not expose or grant account authority.
            if (message is null || message.OwnerProfileId != originalProfile.Id) return raw;
            return raw with { HasReadableMessage = true, FromProfileId = originalProfile.Id, FromDisplayName = originalProfile.DisplayName,
                DestinationKind = "profile", DestinationId = message.RecipientProfileId, Body = message.Body, Language = message.Language,
                DiscussionContext = message.DiscussionContext, ProjectDiscussion = message.ProjectDiscussion, ExpiresAtUtc = message.ExpiresAtUtc,
                RecipientDisplayName = recipientContext is { } selectedRecipient && selectedRecipient.ProfileId == message.RecipientProfileId
                    && !string.IsNullOrWhiteSpace(selectedRecipient.DisplayName) && !selectedRecipient.DisplayName.Contains('\0')
                    && UnicodeLimits.Fits(selectedRecipient.DisplayName, 100, 400) ? selectedRecipient.DisplayName : null };
        }
        var schema = preparation.CapabilityId switch
        {
            "community.message.send" when area == "community" => (Id: "recipientProfileId", Kind: "profile", Revision: false, Language: true),
            "market.enquiry.send" when area == "app-services" => (Id: "listingId", Kind: "listing", Revision: true, Language: false),
            "haven.enquiry.send" when area == "app-services" => (Id: "placeId", Kind: "place", Revision: true, Language: false),
            "market.enquiry.reply" or "haven.enquiry.reply" when area == "app-services" => (Id: "enquiryId", Kind: "enquiry", Revision: false, Language: false),
            _ => default
        };
        if (schema.Id is null || originalProfile.Id == Guid.Empty || preparation.OwnerProfileId != originalProfile.Id
            || preparation.Arguments.ValueKind != JsonValueKind.Object) return raw;
        string[] expected = schema.Revision ? [schema.Id, "expectedRevision", "body"]
            : schema.Language ? [schema.Id, "body", "language"] : [schema.Id, "body"];
        var actual = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in preparation.Arguments.EnumerateObject())
            if (!actual.Add(property.Name) || !expected.Contains(property.Name, StringComparer.Ordinal)) return raw;
        if (actual.Count != expected.Length) return raw;
        var id = preparation.Arguments.GetProperty(schema.Id);
        if (id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out var destination) || destination == Guid.Empty
            || preparation.ResourceId != destination) return raw;
        long? revision = null;
        if (schema.Revision)
        {
            var value = preparation.Arguments.GetProperty("expectedRevision");
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var number)
                || preparation.ResourceRevision != number) return raw;
            revision = number;
        }
        else if (preparation.ResourceRevision is not null) return raw;
        var bodyValue = preparation.Arguments.GetProperty("body");
        if (bodyValue.ValueKind != JsonValueKind.String) return raw;
        var body = bodyValue.GetString();
        if (string.IsNullOrWhiteSpace(body) || body.Contains('\0') || !UnicodeLimits.Fits(body, 5000, 20000)) return raw;
        string? language = null;
        if (schema.Language)
        {
            var value = preparation.Arguments.GetProperty("language");
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } tag
                || !LocaleRules.IsWellFormedLanguageTag(tag)) return raw;
            language = tag;
        }
        // No trimming/normalization, recipient lookup, inferred attachment list or invented audience.
        // Disposed JsonElement/other unexpected errors retain the original Present failure policy.
        return raw with
        {
            HasReadableMessage = true, FromProfileId = originalProfile.Id, FromDisplayName = originalProfile.DisplayName,
            DestinationKind = schema.Kind, DestinationId = destination, ResourceRevision = revision,
            RecipientDisplayName = area == "community" && preparation.CapabilityId == "community.message.send"
                && recipientContext is { } selected && selected.ProfileId == destination
                && selected.DisplayName is { } name && !string.IsNullOrWhiteSpace(name) && !name.Contains('\0')
                && UnicodeLimits.Fits(name, 100, 400) ? name : null,
            Body = body, Language = language, ExpiresAtUtc = preparation.ExpiresAtUtc
        };
    }
}

// Optional original selection context only; never a destination lookup or execution authority.
internal readonly record struct PreparedRecipientContext(Guid ProfileId, string DisplayName)
{
    internal static PreparedRecipientContext? Capture(Guid? destination, ConversationDto? conversation, ProfileDto? person) =>
        destination is not { } id ? null : conversation is not null
            ? conversation.ProfileId == id ? new PreparedRecipientContext(id, conversation.DisplayName) : null
            : person is not null && person.Id == id ? new PreparedRecipientContext(id, person.DisplayName) : null;
}

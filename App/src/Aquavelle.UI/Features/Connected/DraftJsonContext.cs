// SPDX-License-Identifier: MPL-2.0
using System.Text.Json.Serialization;
using Aquavelle.Platform.Contracts;
namespace Aquavelle.UI.Features.Connected;
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ContentDocumentDto))]
[JsonSerializable(typeof(PlaceDto))]
[JsonSerializable(typeof(ListingEvidenceInput[]))]
[JsonSerializable(typeof(ListingEligibilityDto))]
[JsonSerializable(typeof(MediaDto))]
[JsonSerializable(typeof(PlaceEvidenceDto[]))]
[JsonSerializable(typeof(MediaDto[]))]
[JsonSerializable(typeof(TutorialStepDto[]))]
[JsonSerializable(typeof(TaxonMappingDto[]))]
[JsonSerializable(typeof(PostDto))]
[JsonSerializable(typeof(GroupDto))]
[JsonSerializable(typeof(ChannelDto))]
[JsonSerializable(typeof(ProjectDto))]
[JsonSerializable(typeof(ProjectTaskDto))]
[JsonSerializable(typeof(PreparedActionDto))]
[JsonSerializable(typeof(ActionReceiptDto))]
[JsonSerializable(typeof(ProfileDto))]
[JsonSerializable(typeof(ConversationDto))]
[JsonSerializable(typeof(PublishedDiscussionContextDto))]
[JsonSerializable(typeof(ProjectDiscussionSourceDto))]
[JsonSerializable(typeof(Guid[]))]
internal partial class DraftJsonContext : JsonSerializerContext;

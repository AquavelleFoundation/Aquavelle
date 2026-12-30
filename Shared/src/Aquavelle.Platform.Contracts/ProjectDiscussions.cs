// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Platform.Contracts;

// Exact saved-summary disclosure only. These records confer no normal project or media authority.
public sealed record ProjectDiscussionCaptionDto(Guid Id, long Revision, long SourceRevision, string Language, string Quality);
public sealed record ProjectDiscussionRenditionDto(string Kind, string ContentType,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)] int? Width,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)] int? Height,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)] long? Bitrate);
public sealed record ProjectDiscussionMediaDto(Guid Id, long Revision, long ContentRevision, string FileName,
    string ContentType, long SizeBytes, string MetadataSha256, ProjectDiscussionCaptionDto[] Captions, ProjectDiscussionRenditionDto[] Renditions);
public sealed record ProjectDiscussionSourceDto(Guid ProjectId, Guid OwnerProfileId, long Revision,
    string Name, string Description, string Language, ProjectDiscussionMediaDto[] Media);
public sealed record ProjectDiscussionScopeDto(ProjectDiscussionSourceDto Summary, DateTimeOffset ExpiresAtUtc);
public sealed record ProjectMessageInput(Guid RecipientProfileId, string Body, string Language,
    Guid ProjectId, long ExpectedRevision, Guid[] MediaIds, DateTimeOffset ExpiresAtUtc);
public sealed record ProjectMessageArguments(Guid RecipientProfileId, string Body, string Language, ProjectDiscussionScopeDto Project);
public sealed record MessageProjectShareDto(
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? ProjectId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? SourceRevision,
    string Availability,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Name,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ExpiresAtUtc,
    bool CanRevoke);
public sealed record SharedProjectSummaryDto(Guid MessageId, ProjectDiscussionScopeDto Project, bool CanRevoke);

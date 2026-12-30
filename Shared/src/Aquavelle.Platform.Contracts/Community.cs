// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Platform.Contracts;

public sealed record ChannelDto(Guid Id, Guid GroupId, string Name,
    string Description, long Revision);
public sealed record GroupDto(Guid Id, Guid OwnerProfileId, string Name,
    string Description, string Language, string Visibility, long Revision,
    string? MembershipRole, ChannelDto[] Channels)
{
    public string Status { get; init; } = "draft";
    public string? ChannelsNextCursor { get; init; }
}
public sealed record GroupInput(string Name, string Description, string Language,
    string Visibility);
public sealed record ChannelInput(string Name, string Description);
public sealed record PostDto(Guid Id, Guid GroupId, Guid ChannelId, Guid OwnerProfileId,
    string Body, string Language, Guid? ReplyToId, long Revision,
    DateTimeOffset CreatedAtUtc, string Status)
{
    public PublicationAuthorDto Author { get; init; } = new("", true, null);
}
public sealed record PostInput(Guid GroupId, Guid ChannelId, string Body,
    string Language, Guid? ReplyToId = null);
public sealed record PostRevisionInput(string Body, string Language, long ExpectedRevision);
public sealed record MessageInput(Guid RecipientProfileId, string Body, string Language);
public sealed record MessageDto(Guid Id, Guid SenderProfileId, Guid RecipientProfileId,
    string Body, string Language, string Status, DateTimeOffset CreatedAtUtc)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MessageDiscussionContextDto? Context { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MessageProjectShareDto? ProjectShare { get; init; }
}
public sealed record ConversationDto(Guid ProfileId, string DisplayName,
    string ConsentStatus, DateTimeOffset? LastMessageAtUtc);
public sealed record InvitationDto(Guid Id, Guid GroupId, Guid RecipientProfileId,
    string Role, string Status, DateTimeOffset ExpiresAtUtc)
{
    public string GroupName { get; init; } = "";
    public string InviterDisplayName { get; init; } = "";
}

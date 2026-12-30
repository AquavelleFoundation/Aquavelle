// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.UI.Recovery;

/// <summary>Copied facts only: no client, actor, token, consent or publication capability.</summary>
public sealed record CommunityRawContext(Guid? AccountId, Guid? ProfileId, string? Gateway,
    long ContextVersion, long EditorGeneration, long ActorRevision, string? ContentLanguage);

/// <summary>Original unfinished Grove inputs and destinations, separate from parsed wire requests.
/// Null, whitespace, incomplete UTF-16 and unknown choices remain distinct. Copy bounds refuse
/// rather than truncate. This memory shape provides no persistence, replay or message authority.</summary>
public sealed class CommunityRawForm
{
    public const string Schema = "aquavelle.raw.community/1";
    public CommunityRawForm(string? groupName, string? groupDescription, string? visibility,
        string? channelName, string? channelDescription, string? postBody, string? messageBody,
        string? invitationRole, bool isReply, Guid? groupId, long? groupRevision,
        Guid? channelId, long? channelRevision, Guid? draftId, long? draftRevision,
        Guid? replyToId, Guid? recipientId, CommunityRawContext context,
        Aquavelle.Platform.Contracts.PublishedDiscussionContextDto? discussionContext = null, ProjectDiscussionRawForm? projectDiscussion = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawFormSnapshotLimits.Check(groupName, groupDescription, visibility, channelName,
            channelDescription, postBody, messageBody, invitationRole, context.Gateway, context.ContentLanguage,
            discussionContext?.Reference.Kind, discussionContext?.Title, discussionContext?.Language);
        GroupName = groupName; GroupDescription = groupDescription; Visibility = visibility;
        ChannelName = channelName; ChannelDescription = channelDescription; PostBody = postBody;
        MessageBody = messageBody; InvitationRole = invitationRole; IsReply = isReply;
        GroupId = groupId; GroupRevision = groupRevision; ChannelId = channelId; ChannelRevision = channelRevision;
        DraftId = draftId; DraftRevision = draftRevision; ReplyToId = replyToId; RecipientId = recipientId;
        Context = context with { };
        if (discussionContext is not null && projectDiscussion is not null) throw new InvalidDataException("Choose one message context.");
        ProjectDiscussion = projectDiscussion?.Copy();
        DiscussionContext = discussionContext is null ? null : discussionContext with { Reference = discussionContext.Reference with { } };
    }
    public string? GroupName { get; }
    public string? GroupDescription { get; }
    public string? Visibility { get; }
    public string? ChannelName { get; }
    public string? ChannelDescription { get; }
    public string? PostBody { get; }
    public string? MessageBody { get; }
    public string? InvitationRole { get; }
    public bool IsReply { get; }
    public Guid? GroupId { get; }
    public long? GroupRevision { get; }
    public Guid? ChannelId { get; }
    public long? ChannelRevision { get; }
    public Guid? DraftId { get; }
    public long? DraftRevision { get; }
    public Guid? ReplyToId { get; }
    public Guid? RecipientId { get; }
    public CommunityRawContext Context { get; }
    public ProjectDiscussionRawForm? ProjectDiscussion { get; }
    public Aquavelle.Platform.Contracts.PublishedDiscussionContextDto? DiscussionContext { get; }
}

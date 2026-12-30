// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.UI.Features.Connected;

namespace Aquavelle.UI.Features.Community;

public partial class CommunityViewModel
{
    public override JsonObject CaptureDraft()
    {
        var draft = new JsonObject { ["version"] = ProjectDiscussion is not null ? 3 : DiscussionContext is null ? 1 : 2 };
        draft["GroupName"] = GroupName;
        draft["GroupDescription"] = GroupDescription;
        draft["Visibility"] = Visibility;
        draft["ChannelName"] = ChannelName;
        draft["ChannelDescription"] = ChannelDescription;
        draft["PostBody"] = PostBody;
        draft["MessageBody"] = MessageBody;
        draft["InvitationRole"] = InvitationRole;
        draft["draft"] = JsonSerializer.SerializeToNode(_draft, DraftJsonContext.Default.PostDto);
        draft["group"] = JsonSerializer.SerializeToNode(Group, DraftJsonContext.Default.GroupDto);
        draft["channel"] = JsonSerializer.SerializeToNode(Channel, DraftJsonContext.Default.ChannelDto);
        draft["isReply"] = IsReply;
        draft["recipient"] = JsonSerializer.SerializeToNode(People.Selected, DraftJsonContext.Default.ProfileDto);
        draft["conversation"] = JsonSerializer.SerializeToNode(Conversation, DraftJsonContext.Default.ConversationDto);
        draft["replyTo"] = JsonSerializer.SerializeToNode(SelectedPost, DraftJsonContext.Default.PostDto);
        if (DiscussionContext is not null) draft["discussionContext"] = JsonSerializer.SerializeToNode(DiscussionContext, DraftJsonContext.Default.PublishedDiscussionContextDto);
        if (CaptureProjectDiscussion() is { } project)
            draft["projectDiscussion"] = new JsonObject {
                ["source"] = JsonSerializer.SerializeToNode(project.Source, DraftJsonContext.Default.ProjectDiscussionSourceDto),
                ["mediaIds"] = JsonSerializer.SerializeToNode(project.MediaIds.ToArray(), DraftJsonContext.Default.GuidArray),
                ["expiresAtUtc"] = project.ExpiresAtUtc };
        return draft;
    }
    public override void RestoreDraft(JsonObject draft)
    {
        var previousBorrow = _postSetupBorrow; _postSetupBorrow = new object();
        try
        {
        var version = draft["version"]?.GetValue<int>();
        if (version is not (1 or 2 or 3)) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.this.private.draft.needs.a.newer.app.version"));
        var contextNode = draft["discussionContext"];
        if (version == 2 && (contextNode is not JsonObject contextObject || contextObject.Count != 3
            || !contextObject.ContainsKey("reference") || !contextObject.ContainsKey("title") || !contextObject.ContainsKey("language")
            || contextObject["reference"] is not JsonObject reference || reference.Count != 3
            || !reference.ContainsKey("kind") || !reference.ContainsKey("resourceId") || !reference.ContainsKey("sourceRevision"))
            || version is 1 or 3 && contextNode is not null)
            throw new InvalidDataException("Invalid discussion context in the private draft.");
        var context = contextNode?.Deserialize(DraftJsonContext.Default.PublishedDiscussionContextDto);
        if (version == 2 && !ValidDiscussionPreview(context)) throw new InvalidDataException("Invalid discussion context in the private draft.");
        Aquavelle.UI.Recovery.ProjectDiscussionRawForm? project = null;
        if (version == 3)
        {
            if (draft["projectDiscussion"] is not JsonObject raw || raw.Count != 3 || raw["source"] is not JsonObject
                || raw["mediaIds"] is not JsonArray || !raw.ContainsKey("expiresAtUtc")) throw new InvalidDataException("Invalid project summary draft.");
            var source = raw["source"]!.Deserialize(DraftJsonContext.Default.ProjectDiscussionSourceDto)
                ?? throw new InvalidDataException("Invalid project summary draft.");
            var ids = raw["mediaIds"]!.Deserialize(DraftJsonContext.Default.GuidArray)
                ?? throw new InvalidDataException("Invalid project attachment draft.");
            project = new(source, ids, raw["expiresAtUtc"]?.GetValue<string>());
        }
        else if (draft["projectDiscussion"] is not null) throw new InvalidDataException("Unexpected project summary draft.");
        if (project is not null) { RestoreProjectMessageDraft(draft, project); return; }
        ResetCommunityMemory(); // A valid v1 restore replaces the editor identity, even for the same IDs.
        if (!TryPublishDiscussionContext(null, requireEmpty: false)) return;
        if (!TryPublishProjectDiscussion(null, false)) return;
        if (!TryPublishDiscussionContext(context, requireEmpty: false)) return;
        GroupName = draft["GroupName"]?.GetValue<string>() ?? "";
        GroupDescription = draft["GroupDescription"]?.GetValue<string>() ?? "";
        Visibility = draft["Visibility"]?.GetValue<string>() ?? "";
        ChannelName = draft["ChannelName"]?.GetValue<string>() ?? "";
        ChannelDescription = draft["ChannelDescription"]?.GetValue<string>() ?? "";
        PostBody = draft["PostBody"]?.GetValue<string>() ?? "";
        MessageBody = draft["MessageBody"]?.GetValue<string>() ?? "";
        InvitationRole = draft["InvitationRole"]?.GetValue<string>() ?? "";
        _draft = draft["draft"]?.Deserialize(DraftJsonContext.Default.PostDto);
        Group = draft["group"]?.Deserialize(DraftJsonContext.Default.GroupDto); Channel = draft["channel"]?.Deserialize(DraftJsonContext.Default.ChannelDto);
        IsReply = draft["isReply"]?.GetValue<bool>() ?? false;
        People.Selected = draft["recipient"]?.Deserialize(DraftJsonContext.Default.ProfileDto);
        if (People.Selected is { } recipient) People.People.Add(recipient);
        Conversation = draft["conversation"]?.Deserialize(DraftJsonContext.Default.ConversationDto);
        if (Conversation is { } conversation) Conversations.Add(conversation);
        SelectedPost = draft["replyTo"]?.Deserialize(DraftJsonContext.Default.PostDto);
        CaptureCommunityInput();
        }
        finally { _postSetupBorrow = previousBorrow; }
    }
    private void RestoreProjectMessageDraft(JsonObject draft, Aquavelle.UI.Recovery.ProjectDiscussionRawForm project)
    {
        ResetCommunityMemory();
        if (!TryPublishDiscussionContext(null, false) || !TryPublishProjectDiscussion(null, false)) return;
        var editor = _communityEditor; var input = _discussionInput; var actor = CapturePublication();
        var expected = _messageInputRevision;
        bool ActorCurrent() => !IsDisposed && !_communityClosed && !_communityCountersFailed && _privatePresentationClear is null
            && ReferenceEquals(editor, _communityEditor) && IsCurrentPublication(actor);
        bool Current() => ActorCurrent() && ReferenceEquals(input, _discussionInput) && expected == _messageInputRevision;
        bool Step(Action apply, int messageChanges = 0)
        {
            if (!Current()) return false;
            expected = checked(expected + messageChanges); apply(); return Current();
        }
        // The existing ordinary setters remain the owners; this v3 continuation stops after any newer message/source attempt.
        if (!Step(() => GroupName = draft["GroupName"]?.GetValue<string>() ?? "")) return;
        if (!Step(() => GroupDescription = draft["GroupDescription"]?.GetValue<string>() ?? "")) return;
        if (!Step(() => Visibility = draft["Visibility"]?.GetValue<string>() ?? "")) return;
        if (!Step(() => ChannelName = draft["ChannelName"]?.GetValue<string>() ?? "")) return;
        if (!Step(() => ChannelDescription = draft["ChannelDescription"]?.GetValue<string>() ?? "")) return;
        if (!Step(() => PostBody = draft["PostBody"]?.GetValue<string>() ?? "")) return;
        var body = draft["MessageBody"]?.GetValue<string>() ?? "";
        if (!Step(() => MessageBody = body, MessageBody == body ? 0 : 1)) return;
        if (!Step(() => InvitationRole = draft["InvitationRole"]?.GetValue<string>() ?? "")) return;
        if (!Step(() => _draft = draft["draft"]?.Deserialize(DraftJsonContext.Default.PostDto))) return;
        if (!Step(() => Group = draft["group"]?.Deserialize(DraftJsonContext.Default.GroupDto))) return;
        if (!Step(() => Channel = draft["channel"]?.Deserialize(DraftJsonContext.Default.ChannelDto))) return;
        if (!Step(() => IsReply = draft["isReply"]?.GetValue<bool>() ?? false)) return;
        var recipient = draft["recipient"]?.Deserialize(DraftJsonContext.Default.ProfileDto);
        if (!Step(() => People.Selected = recipient, Conversation is null && !Equals(People.Selected, recipient) ? 1 : 0)) return;
        if (!Equals(People.Selected, recipient)) return;
        if (recipient is not null && !Step(() => People.People.Add(recipient))) return;
        var conversation = draft["conversation"]?.Deserialize(DraftJsonContext.Default.ConversationDto);
        if (!Step(() => Conversation = conversation, Equals(Conversation, conversation) ? 0 : 1)) return;
        if (!Equals(Conversation, conversation)) return;
        if (conversation is not null && !Step(() => Conversations.Add(conversation))) return;
        if (!Step(() => SelectedPost = draft["replyTo"]?.Deserialize(DraftJsonContext.Default.PostDto))) return;
        if (!Current() || !TryPublishProjectDiscussion(project.Source, false, ActorCurrent)) return;
        input = _discussionInput; expected = _messageInputRevision;
        foreach (var id in project.MediaIds)
        {
            if (!Current() || !TryPublishProjectAttachment(_projectAttachmentChoices.Single(choice => choice.Media.Id == id), true)) return;
            input = _discussionInput; expected = _messageInputRevision;
        }
        if (!Current() || !PublishProjectChoice(() => _projectShareExpiry = project.ExpiresAtUtc, nameof(ProjectShareExpiry))) return;
        CaptureCommunityInput(); // No prepare, approval, send or grant is entered by restore.
    }

}

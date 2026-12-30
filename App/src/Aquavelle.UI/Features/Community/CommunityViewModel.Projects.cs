// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Avalonia.Presentation;
using Aquavelle.Platform.Contracts.Media;
namespace Aquavelle.UI.Features.Community;

public sealed class ProjectAttachmentChoice : ObservableObject
{
    private readonly Action<ProjectAttachmentChoice, bool> publish;
    internal ProjectAttachmentChoice(ProjectDiscussionMediaDto media, Action<ProjectAttachmentChoice, bool> publish)
    { Media = ProjectDiscussionFacts.CopyMedia(media); this.publish = publish; }
    public ProjectDiscussionMediaDto Media { get; }
    private bool selected;
    public bool IsSelected { get => selected; set => publish(this, value); }
    internal void Changing() => OnPropertyChanging(nameof(IsSelected));
    internal void Commit(bool value) => selected = value;
    internal void Changed() => OnPropertyChanged(nameof(IsSelected));
}
public partial class CommunityViewModel
{
    private ProjectDiscussionSourceDto? _projectDiscussionSource;
    private ProjectAttachmentChoice[] _projectAttachmentChoices = [];
    private Guid[] _projectSelection = [];
    private string? _projectShareExpiry = "";
    public ProjectDiscussionSourceDto? ProjectDiscussion => _projectDiscussionSource;
    public bool HasProjectDiscussion => ProjectDiscussion is not null;
    public IReadOnlyList<ProjectAttachmentChoice> ProjectAttachmentChoices => Array.AsReadOnly(_projectAttachmentChoices);
    public IReadOnlyList<ProjectDiscussionMediaDto> SelectedProjectAttachments => _projectSelection.Select(id => _projectAttachmentChoices.Single(row => row.Media.Id == id).Media).ToArray();
    public string? ProjectShareExpiry { get => _projectShareExpiry; set => PublishProjectChoice(() => _projectShareExpiry = value, nameof(ProjectShareExpiry)); }
    private ProjectDiscussionRawForm? CaptureProjectDiscussion() => _projectDiscussionSource is { } source
        ? new(source, _projectSelection, _projectShareExpiry) : null;
    private static ProjectDiscussionScopeDto? ProjectScope(ProjectDiscussionRawForm? raw, bool refuseInvalid = true)
    {
        if (raw is null) return null;
        if (DateTimeOffset.TryParseExact(raw.ExpiresAtUtc, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var expiry)) return raw.Scope(expiry);
        if (refuseInvalid) throw new ArgumentException(AppText.Get("ui.project.discussion.expiry.invalid"));
        return null;
    }
    // Submitted values use the same product parsing/expiry seam; live editor approval above still uses CaptureProjectDiscussion().
    private static ProjectDiscussionScopeDto? ProjectScope(CommunityProjectValues? values, bool refuseInvalid = true)
    {
        if (values is null) return null;
        if (DateTimeOffset.TryParseExact(values.ExpiresAtUtc, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var expiry)) return values.Scope(expiry);
        if (refuseInvalid) throw new ArgumentException(AppText.Get("ui.project.discussion.expiry.invalid"));
        return null;
    }
    public GroveAttachmentShareDecision EvaluateProjectAttachmentShare(
        ProjectDiscussionMediaDto media,
        DateTimeOffset expiresAtUtc,
        GroveAttachmentCategory category = GroveAttachmentCategory.ProjectMedia,
        string mediaStatus = "ready",
        bool sensitiveLocationStripped = true) =>
        GroveAttachmentSharingPolicy.EvaluateProjectMedia(media, expiresAtUtc, DateTimeOffset.UtcNow, category, mediaStatus, sensitiveLocationStripped);

    private Task<PreparedActionDto> PrepareCommunityProjectAsync(CommunitySubmission work)
    {
        var raw = work.Values; var share = ProjectScope(raw.ProjectDiscussion)!;
        var nowUtc = DateTimeOffset.UtcNow;
        if (share.ExpiresAtUtc <= nowUtc || share.ExpiresAtUtc > nowUtc.AddDays(7))
            throw new ArgumentException(AppText.Get("ui.project.discussion.expiry.invalid"));
        foreach (var media in share.Summary.Media)
        {
            var policy = GroveAttachmentSharingPolicy.EvaluateProjectMedia(media, share.ExpiresAtUtc, nowUtc);
            if (!policy.Allowed)
                throw new ArgumentException(AppText.Get("ui.project.discussion.attachment.policy.blocked"));
        }
        return SendCommunityAsync<PreparedActionDto>(work, HttpMethod.Post, "api/v1/community/messages/project-summary/prepare",
            new ProjectMessageInput(raw.RecipientId!.Value, raw.MessageBody!, raw.Context.ContentLanguage!, share.Summary.ProjectId,
                share.Summary.Revision, share.Summary.Media.Select(x => x.Id).ToArray(), share.ExpiresAtUtc));
    }
    internal bool TryPublishProjectDiscussion(ProjectDiscussionSourceDto? source, bool requireEmpty, Func<bool>? sourceCurrent = null)
    {
        var input = _discussionInput = new(); RetirePrivatePresentation();
        var previous = _projectDiscussionSource; var editor = _communityEditor; var actor = CapturePublication();
        var publisher = Session.OriginalPresentationPublisher; var expected = _messageInputRevision;
        var entered = false; var committed = false;
        var next = source is null ? null : ProjectDiscussionFacts.Copy(source);
        bool Current() => !IsDisposed && _privatePresentationClear is null && !_communityClosed && !_communityCountersFailed
            && ReferenceEquals(input, _discussionInput) && ReferenceEquals(editor, _communityEditor) && IsCurrentPublication(actor)
            && ReferenceEquals(publisher, Session.OriginalPresentationPublisher) && expected == _messageInputRevision
            && ReferenceEquals(_projectDiscussionSource, committed ? next : previous) && (sourceCurrent?.Invoke() ?? true);
        void Original()
        {
            if (entered) return; entered = true;
            if (!Current() || next is not null && (!ProjectDiscussionFacts.Valid(next) || next.OwnerProfileId != Session.CurrentProfile?.Id)) return;
            if (requireEmpty && (HasDraft || Review.IsOpen)) return;
            if (next is not null && DiscussionContext is not null) return;
            var choices = next?.Media.Select(media => new ProjectAttachmentChoice(media, PublishProjectAttachment)).ToArray() ?? [];
            expected = checked(expected + 1); OnPropertyChanging(nameof(ProjectDiscussion)); if (!Current()) return;
            _projectDiscussionSource = next; _projectAttachmentChoices = choices; _projectSelection = []; _projectShareExpiry = ""; _messageApproval = null; committed = true;
            foreach (var name in new[] { nameof(ProjectDiscussion), nameof(HasProjectDiscussion), nameof(ProjectAttachmentChoices), nameof(SelectedProjectAttachments), nameof(ProjectShareExpiry) })
            { OnPropertyChanged(name); if (!Current()) return; }
            NotifyMessageApproval(Current);
        }
        PublishDiscussionInput(publisher, Original); return committed && Current();
    }
    private bool PublishProjectChoice(Action commit, string property, ProjectAttachmentChoice? choice = null, bool selected = false)
    {
        var input = _discussionInput = new(); RetirePrivatePresentation();
        var source = _projectDiscussionSource; var choices = _projectAttachmentChoices; var editor = _communityEditor;
        var actor = CapturePublication(); var publisher = Session.OriginalPresentationPublisher; var expected = _messageInputRevision; var entered = false; var committed = false;
        bool Current() => !IsDisposed && _privatePresentationClear is null && !_communityClosed && !_communityCountersFailed
            && ReferenceEquals(input, _discussionInput) && ReferenceEquals(source, _projectDiscussionSource) && source is not null
            && ReferenceEquals(choices, _projectAttachmentChoices) && ReferenceEquals(editor, _communityEditor)
            && ReferenceEquals(publisher, Session.OriginalPresentationPublisher) && IsCurrentPublication(actor)
            && expected == _messageInputRevision && (choice is null || choices.Any(x => ReferenceEquals(x, choice)));
        void Original()
        {
            if (entered) return; entered = true; if (!Current()) return;
            expected = checked(expected + 1); OnPropertyChanging(property); if (!Current()) return;
            choice?.Changing(); if (!Current()) return;
            commit(); committed = true; _messageApproval = null;
            OnPropertyChanged(property); if (!Current()) return; // Original raw capture precedes row callbacks.
            if (choice is not null) { OnPropertyChanged(nameof(SelectedProjectAttachments)); if (!Current()) return; }
            choice?.Changed(); if (Current()) NotifyMessageApproval(Current);
        }
        PublishDiscussionInput(publisher, Original); return committed && Current();
    }
    private void PublishProjectAttachment(ProjectAttachmentChoice choice, bool selected) => TryPublishProjectAttachment(choice, selected);
    private bool TryPublishProjectAttachment(ProjectAttachmentChoice choice, bool selected) =>
        PublishProjectChoice(() =>
        {
            choice.Commit(selected);
            _projectSelection = selected ? _projectSelection.Contains(choice.Media.Id) ? _projectSelection : [.. _projectSelection, choice.Media.Id]
                : _projectSelection.Where(id => id != choice.Media.Id).ToArray();
        }, nameof(ProjectAttachmentChoices), choice, selected);
    [RelayCommand] private void RemoveProjectDiscussion() => TryPublishProjectDiscussion(null, false);

    private SharedProjectSummaryDto? _sharedProject;
    private object _sharedProjectInput = new(), _sharedMediaInput = new();
    public SharedProjectSummaryDto? SharedProject => ReferenceEquals(_sharedProjectInput, _contextMessageInput) ? _sharedProject : null;
    public bool HasSharedProject => SharedProject is not null;
    private ProjectDiscussionMediaDto? _selectedSharedProjectMedia;
    public ProjectDiscussionMediaDto? SelectedSharedProjectMedia
    {
        get => SharedProject?.Project.Summary.Media.Any(row => ReferenceEquals(row, _selectedSharedProjectMedia)) == true ? _selectedSharedProjectMedia : null;
        set
        {
            var input = _sharedMediaInput = new(); RetireProjectPlayback();
            var snapshot = SharedProject; var previous = _selectedSharedProjectMedia; var actor = CapturePublication();
            bool Current() => !IsDisposed && ReferenceEquals(input, _sharedMediaInput) && ReferenceEquals(snapshot, SharedProject)
                && IsCurrentPublication(actor) && ReferenceEquals(_selectedSharedProjectMedia, previous)
                && (value is null || snapshot?.Project.Summary.Media.Any(row => ReferenceEquals(row, value)) == true);
            if (!Current()) return;
            OnPropertyChanging(nameof(SelectedSharedProjectMedia)); if (!Current()) return;
            _selectedSharedProjectMedia = value; OnPropertyChanged(nameof(SelectedSharedProjectMedia));
        }
    }
    internal static bool ValidProjectShare(MessageProjectShareDto? row) => row is null || (row.Availability == "unavailable"
        ? row.ProjectId is null && row.SourceRevision is null && row.ExpiresAtUtc is null && row.Name is null
        : row.Availability == "available" && row.ProjectId is { } id && id != Guid.Empty && row.SourceRevision is > 0
            && row.ExpiresAtUtc is { Offset: var offset } && offset == TimeSpan.Zero && !string.IsNullOrWhiteSpace(row.Name)
            && !row.Name.Contains('\0') && UnicodeLimits.Fits(row.Name, 200, 800));
    private Task OpenProjectSummaryAsync()
    {
        var row = ContextMessage; var input = _contextMessageInput;
        var read = CaptureRead(nameof(ContextMessage), nameof(Conversation)); read.WatchRows(Messages, () => Messages);
        read.TargetCurrent = () => ReferenceEquals(input, _contextMessageInput) && row is not null && Messages.Any(x => ReferenceEquals(x, row));
        return StartRead(read, async (current, client, ct) =>
        {
            if (row?.ProjectShare is not { Availability: "available" } expected) return;
            current.Step(RetireProjectPlayback);
            current.Value(nameof(SharedProject), _sharedProject, (SharedProjectSummaryDto?)null, () => _sharedProject = null);
            current.Notify(nameof(HasSharedProject));
            var snapshot = await client.OpenProjectMessageAsync(row.Id, ct); current.Check();
            if (snapshot.MessageId != row.Id || snapshot.Project is null || !ProjectDiscussionFacts.Valid(snapshot.Project.Summary)
                || snapshot.Project.Summary.ProjectId != expected.ProjectId || snapshot.Project.Summary.Revision != expected.SourceRevision
                || snapshot.Project.ExpiresAtUtc != expected.ExpiresAtUtc || snapshot.CanRevoke != expected.CanRevoke) throw InvalidMessagePage();
            var owned = snapshot with { Project = snapshot.Project with { Summary = ProjectDiscussionFacts.Copy(snapshot.Project.Summary) } };
            current.Value(nameof(SharedProject), _sharedProject, owned, () => { _sharedProject = owned; _sharedProjectInput = input; });
            current.Notify(nameof(HasSharedProject));
        }, true);
    }
    [RelayCommand] private Task RevokeProjectShareAsync()
    {
        var row = ContextMessage; var input = _contextMessageInput; var returned = false;
        var read = CaptureRead(nameof(ContextMessage)); read.WatchRows(Messages, () => Messages);
        read.TargetCurrent = () => ReferenceEquals(input, _contextMessageInput) && row is not null && Messages.Any(x => ReferenceEquals(x, row));
        return StartRead(read, async (current, client, ct) =>
        {
            if (row?.ProjectShare?.CanRevoke != true) return;
            await client.RevokeProjectMessageAsync(row.Id, ct); returned = true; current.Check();
            current.Step(RetireProjectPlayback);
            current.Value(nameof(SharedProject), _sharedProject, (SharedProjectSummaryDto?)null, () => _sharedProject = null);
            current.Notify(nameof(HasSharedProject)); current.Status(AppText.Get("ui.project.discussion.revoked"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.project.discussion.revoked.refresh.failed") : null);
    }
    internal IMediaPlayback? ProjectPlayback { get; init; }
    internal Func<Task> ProjectPlaybackCloseBarrier { get; set; } = () => Task.CompletedTask;
    internal Action? ProjectPlaybackSelectionChanged { get; set; }
    public MediaPreviewViewModel SharedProjectPreview { get; } = new();
    private PlaybackIntent? _projectPlaybackIntent;
    internal Task StopProjectPlaybackIntent() => _projectPlaybackIntent?.Stop() ?? Task.CompletedTask;
    private void RetireProjectPlayback()
    {
        var failures = new PresentationCleanup();
        failures.Attempt(() => StopProjectPlaybackIntent());
        failures.Attempt(SharedProjectPreview.Clear);
        failures.Attempt(() => ProjectPlaybackSelectionChanged?.Invoke());
        failures.ThrowIfFailed();
    }
    [RelayCommand] private Task OpenSharedProjectMediaAsync()
    {
        if (IsDisposed || IsBusy || SharedProject is not { } snapshot || SelectedSharedProjectMedia is not { } selected || ProjectPlayback is not { } playback) return Task.CompletedTask;
        if (_projectPlaybackIntent is { Completion.IsCompletedSuccessfully: false } pending) return pending.Completion;
        var input = _sharedMediaInput; var context = _contextMessageInput;
        var read = CaptureRead(nameof(ContextMessage), nameof(SharedProject), nameof(SelectedSharedProjectMedia));
        var close = ProjectPlaybackCloseBarrier; var intent = _projectPlaybackIntent = new PlaybackIntent(read.Publication.Token);
        read.TargetCurrent = () => intent.IsCurrent && ReferenceEquals(intent, _projectPlaybackIntent) && ReferenceEquals(input, _sharedMediaInput)
            && ReferenceEquals(context, _contextMessageInput) && ReferenceEquals(snapshot, SharedProject) && ReferenceEquals(selected, SelectedSharedProjectMedia)
            && ReferenceEquals(playback, ProjectPlayback) && ReferenceEquals(close, ProjectPlaybackCloseBarrier);
        return intent.Start(() => StartRead(read, async (current, client, _) =>
        {
            var ct = intent.Token;
            var actual = await client.OpenProjectMessageMediaAsync(snapshot.MessageId, selected.Id, ct); current.Check();
            if (actual.Id != selected.Id || actual.Revision != selected.ContentRevision || actual.Status != "ready" || actual.ContentType != selected.ContentType) throw InvalidMessagePage();
            await close().WaitAsync(ct); current.Check();
            if (actual.ContentType.StartsWith("image/", StringComparison.Ordinal))
            {
                if (!Uri.TryCreate(actual.Url, UriKind.Absolute, out var image)) throw InvalidMessagePage();
                await SharedProjectPreview.ShowAsync(image, ct); current.Check(); return;
            }
            MediaPlaybackAvailability? available = null; current.Step(() => available = playback.Availability);
            if (!available!.Available) { current.Status(available.Reason ?? AppText.Get("ui.playback.is.unavailable")); return; }
            var rendition = (available.SupportsHls ? actual.Renditions.FirstOrDefault(x => x.Kind == "hls") : null)
                ?? actual.Renditions.FirstOrDefault(x => x.ContentType == "video/mp4");
            if (!Uri.TryCreate(rendition?.Url ?? actual.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https") throw InvalidMessagePage();
            current.Check();
            await intent.OpenAsync(playback, new(actual.Id, uri, rendition?.ContentType ?? actual.ContentType, TimeSpan.Zero,
                available.SupportsSidecarCaptions ? actual.Captions.Where(x => x.Status == "approved").ToArray() : []));
            current.Check();
        }, true));
    }
}

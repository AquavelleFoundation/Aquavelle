// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;
using CommunityToolkit.Mvvm.Input;

namespace Aquavelle.UI.Features.Community;

public partial class CommunityViewModel
{
    private PublishedDiscussionContextDto? _discussionContext;
    private MessageDto? _contextMessage;
    private object _discussionInput = new(), _contextMessageInput = new();
    public PublishedDiscussionContextDto? DiscussionContext => _discussionContext;
    public bool HasDiscussionContext => DiscussionContext is not null;
    public IEnumerable<MessageDto> ContextMessages => Messages.Where(row => row.Context is not null || row.ProjectShare is not null);
    public Func<ContentDocumentDto, Func<bool>, bool>? OpenDiscussionDocument { get; set; }
    public MessageDto? ContextMessage
    {
        get => _contextMessage;
        set
        {
            var input = new object(); _contextMessageInput = input;
            RetireProjectPlayback();
            var previous = _contextMessage; var rows = Messages; var publisher = Session.OriginalPresentationPublisher;
            var actor = CapturePublication(); var entered = false; var committed = false;
            bool Current() => !IsDisposed && _privatePresentationClear is null && IsCurrentPublication(actor) && ReferenceEquals(input, _contextMessageInput)
                && ReferenceEquals(rows, Messages) && ReferenceEquals(publisher, Session.OriginalPresentationPublisher)
                && ReferenceEquals(_contextMessage, committed ? value : previous)
                && (value is null || rows.Any(row => ReferenceEquals(row, value) && (row.Context is not null || row.ProjectShare is not null)));
            void Original()
            {
                if (entered) return; entered = true;
                if (!Current()) return;
                OnPropertyChanging(nameof(ContextMessage)); if (!Current()) return;
                _contextMessage = value; committed = true;
                OnPropertyChanged(nameof(ContextMessage)); if (!Current()) return;
                OnPropertyChanged(nameof(SharedProject)); if (!Current()) return;
                OnPropertyChanged(nameof(HasSharedProject));
            }
            PublishDiscussionInput(publisher, Original);
        }
    }
    internal static bool ValidDiscussionPreview(PublishedDiscussionContextDto? value) => value is not null
        && DiscussionContextKinds.IsSupported(value.Reference) && !string.IsNullOrWhiteSpace(value.Title)
        && !value.Title.Contains('\0') && UnicodeLimits.Fits(value.Title, 200, 800)
        && LocaleRules.IsWellFormedLanguageTag(value.Language);
    private static bool ValidDiscussionContext(MessageDiscussionContextDto? value) => value is null
        || DiscussionContextKinds.IsSupported(value.Reference) && (value.Availability == GroveResourceAvailabilityStates.Available
            ? ValidDiscussionPreview(new(value.Reference, value.Title!, value.Language!))
            : GroveResourceAvailabilityStates.IsUnavailableOrRestricted(value.Availability) && value.Title is null && value.Language is null);

    // Attempted-input retirement precedes borrowed callbacks, including a refused choice.
    internal bool TryPublishDiscussionContext(PublishedDiscussionContextDto? value, bool requireEmpty, Func<bool>? sourceCurrent = null)
    {
        var input = new object(); _discussionInput = input; RetirePrivatePresentation();
        var previous = _discussionContext; var editor = _communityEditor; var actor = CapturePublication();
        var publisher = Session.OriginalPresentationPublisher; var expected = _messageInputRevision;
        var entered = false; var committed = false;
        bool Current() => !IsDisposed && _privatePresentationClear is null && !_communityClosed && !_communityCountersFailed && IsCurrentPublication(actor)
            && ReferenceEquals(input, _discussionInput) && ReferenceEquals(editor, _communityEditor)
            && ReferenceEquals(publisher, Session.OriginalPresentationPublisher) && expected == _messageInputRevision
            && ReferenceEquals(_discussionContext, committed ? value : previous) && (sourceCurrent?.Invoke() ?? true);
        void Original()
        {
            if (entered) return; entered = true;
            if (!Current() || value is not null && !ValidDiscussionPreview(value)) return;
            if (requireEmpty && (previous is not null || ProjectDiscussion is not null || !string.IsNullOrWhiteSpace(MessageBody) || Review.IsOpen)) return;
            expected = checked(expected + 1); OnPropertyChanging(nameof(DiscussionContext)); if (!Current()) return;
            _discussionContext = value; committed = true; _messageApproval = null;
            OnPropertyChanged(nameof(DiscussionContext)); if (!Current()) return;
            OnPropertyChanged(nameof(HasDiscussionContext)); if (!Current()) return;
            NotifyMessageApproval(Current);
        }
        PublishDiscussionInput(publisher, Original);
        return committed && Current();
    }
    private static void PublishDiscussionInput(Action<Action>? publisher, Action original)
    {
        Exception? first = null;
        void Enter()
        {
            try { original(); }
            catch (Exception error) { first ??= error; throw; }
        }
        bool ContainsFirst(Exception error) => ReferenceEquals(error, first)
            || error is AggregateException aggregate && aggregate.InnerExceptions.Any(ContainsFirst);
        try { if (publisher is null) Enter(); else publisher(Enter); }
        catch (Exception error) when (first is not null && !ContainsFirst(error))
        { throw new AggregateException(first, error); }
        if (first is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
    }
    [RelayCommand] private void RemoveDiscussionContext() => TryPublishDiscussionContext(null, requireEmpty: false);
    [RelayCommand] private Task OpenMessageContextAsync()
    {
        if (ContextMessage?.ProjectShare is not null) return OpenProjectSummaryAsync();
        var message = ContextMessage; var reference = message?.Context?.Reference; var input = _contextMessageInput;
        var open = OpenDiscussionDocument;
        var read = CaptureRead(nameof(ContextMessage), nameof(Conversation)); read.WatchRows(Messages, () => Messages);
        read.TargetCurrent = () => ReferenceEquals(input, _contextMessageInput) && ReferenceEquals(open, OpenDiscussionDocument)
            && message is not null && Messages.Any(row => ReferenceEquals(row, message));
        return StartRead(read, async (current, client, ct) =>
        {
            if (message is null || reference is null || open is null || !DiscussionContextKinds.IsSupported(reference)) return;
            // Unlike conversation retrieval, this participant/public-reader endpoint never marks a message read.
            var snapshot = await client.OpenMessageContextAsync(message.Id, ct); current.Check();
            if (snapshot.Id != reference.ResourceId || snapshot.Revision != reference.SourceRevision
                || !Aquavelle.UI.Features.Content.DocumentsViewModel.MatchesDiscussionKind(snapshot, reference.Kind)) throw InvalidMessagePage();
            var accepted = open(snapshot, () => current.Current); current.Check();
            if (!accepted) current.Status(AppText.Get("ui.discussion.keep.editor"));
        }, true);
    }
}

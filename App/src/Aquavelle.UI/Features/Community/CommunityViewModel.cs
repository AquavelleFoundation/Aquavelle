// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using System.Text;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Client;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Features.Profile;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Recovery;
using Aquavelle.UI.Recovery;
using Aquavelle.Presentation.Preferences;

#pragma warning disable MVVMTK0034 // Explicit original-context publications commit guarded backing fields.
namespace Aquavelle.UI.Features.Community;

public partial class CommunityViewModel : ConnectedFeatureViewModel
{
    private readonly AppLocaleService locale;
    private readonly IVisualEnvironment? notificationEnvironment;
    // Existing non-notification callers may omit the host. Live Listen then stays explicitly unavailable.
    public CommunityViewModel(CloudSessionViewModel session, ActionReviewViewModel review, AppLocaleService locale,
        IVisualEnvironment? notificationEnvironment = null) : base(session)
    {
        this.notificationEnvironment = notificationEnvironment;
        this.locale = locale; Review = review; People = new(session);
        _communityRetentionScope = new(CommunityRetention.MaximumUnresolvedFrames,
            CommunityRetention.MaximumAcknowledgedHistory, this);
        PropertyChanged += OnMessageAdmissionChanged; Review.PropertyChanged += OnMessageAdmissionChanged;
        People.PropertyChanged += OnMessageAdmissionChanged; Session.PropertyChanged += OnMessageAdmissionChanged;
        locale.Changed += OnMessageLanguageChanged;
        Session.PropertyChanging += OnCommunityActorChanging; Session.PropertyChanged += OnCommunityActorChanged;
        People.PropertyChanging += OnCommunityRecipientChanging; People.PropertyChanged += OnCommunityRecipientChanged;
        CaptureCommunityInput();
    }
    private FormRecoverySession<CommunityRawForm>? _communityRecovery;
    internal sealed record CommunityDraftContext(Guid? AccountId, Guid? ProfileId, string? Gateway,
        long ContextVersion, long EditorGeneration, long ActorRevision, string? ContentLanguage);
    internal sealed record CommunityDraftValues(string? GroupName, string? GroupDescription, string? Visibility,
        string? ChannelName, string? ChannelDescription, string? PostBody, string? MessageBody, string? InvitationRole,
        bool IsReply, Guid? GroupId, long? GroupRevision, Guid? ChannelId, long? ChannelRevision,
        Guid? DraftId, long? DraftRevision, Guid? ReplyToId, Guid? RecipientId, CommunityDraftContext Context,
        PublishedDiscussionContextDto? DiscussionContext, CommunityProjectValues? ProjectDiscussion);
    // Independent product values only. Every array is private, deep-copied and copied again for a later scope/request.
    internal sealed class CommunityProjectValues
    {
        private readonly ProjectDiscussionSourceDto source;
        private readonly Guid[] selected;
        internal CommunityProjectValues(ProjectDiscussionRawForm raw)
        {
            source = raw.Source; // This actual getter already returns the complete deep copy; do not revalidate it here.
            selected = raw.MediaIds.ToArray(); ExpiresAtUtc = raw.ExpiresAtUtc;
        }
        internal ProjectDiscussionSourceDto Source => ProjectDiscussionFacts.Copy(source);
        internal IReadOnlyList<Guid> MediaIds => Array.AsReadOnly(selected);
        internal string? ExpiresAtUtc { get; }
        internal ProjectDiscussionScopeDto Scope(DateTimeOffset expiry) => new(ProjectDiscussionFacts.Copy(source) with
            { Media = selected.Select(id => ProjectDiscussionFacts.CopyMedia(source.Media.Single(row => row.Id == id))).ToArray() }, expiry);
        internal bool Matches(ProjectDiscussionRawForm raw)
        {
            var actual = raw.Source;
            if (ExpiresAtUtc != raw.ExpiresAtUtc || !selected.SequenceEqual(raw.MediaIds)
                || source.ProjectId != actual.ProjectId || source.OwnerProfileId != actual.OwnerProfileId
                || source.Revision != actual.Revision || source.Name != actual.Name || source.Description != actual.Description
                || source.Language != actual.Language || source.Media.Length != actual.Media.Length) return false;
            for (var index = 0; index < source.Media.Length; index++)
            {
                var expected = source.Media[index]; var current = actual.Media[index];
                if (expected.Id != current.Id || expected.Revision != current.Revision || expected.ContentRevision != current.ContentRevision
                    || expected.FileName != current.FileName || expected.ContentType != current.ContentType
                    || expected.SizeBytes != current.SizeBytes || expected.MetadataSha256 != current.MetadataSha256
                    || !expected.Captions.SequenceEqual(current.Captions) || !expected.Renditions.SequenceEqual(current.Renditions)) return false;
            }
            return true;
        }
    }
    private sealed record CommunityHistoryDomain(object Editor, long ActorRevision, CancellationToken Token,
        PlatformClient? Client, AccountDto? Account, ProfileDto? Profile, long ContextVersion, string Gateway,
        FormRecoveryRetentionScope.HistoryUseIdentity Use);
    private CommunityHistoryDomain? _communityHistoryDomain;
    private FormRecoverySession<CommunityRawForm>? _communityAcceptedSession;
    private FormRecoverySession<CommunityRawForm>.OwnedInputStamp? _communityAcceptedStamp;
    private CommunityDraftValues? _communityAcceptedValues;
    private object _communityEditor = new();
    private object _privatePresentationInput = new();
    private object? _privatePresentationClear;
    internal object? PrivatePresentationInput => _privatePresentationClear is null ? _privatePresentationInput : null;
    protected override void RetirePrivatePresentation() => _privatePresentationInput = new();
    private long _communityGeneration, _communityActorRevision, _groupInputRevision, _channelInputRevision,
        _postInputRevision, _messageInputRevision, _messageDestinationRevision, _selectionRevision;
    private bool _communityClosed, _communityCountersFailed;
    private readonly List<CommunitySubmission> _communitySubmissions = new(16);
    internal FormRecoverySession<CommunityRawForm>? CommunityRecovery => _communityRecovery;
    internal IReadOnlyList<CommunitySubmission> CommunitySubmissions => _communitySubmissions.AsReadOnly();
    internal Exception? CommunityCaptureFailure { get; private set; }
    internal Exception? FirstCommunityCaptureFailure { get; private set; }
    internal Exception? CommunityClosedSnapshotFailure { get; private set; }
    private bool CurrentCommunityBookkeepingHeld => _communitySubmissions.Any(work => ReferenceEquals(work.Recovery, _communityRecovery) && work.BookkeepingFailure is not null);
    internal enum CommunityAction { Group, Channel, Post, Message }
    internal sealed class CommunitySubmission(CommunityViewModel owner, FeaturePublication publication, CommunityAction kind,
        FormRecoverySession<CommunityRawForm> recovery,
        FormRecoverySession<CommunityRawForm>.OwnedInputStamp inputStamp, CommunityDraftValues values, object editor,
        PlatformClient? client, AccountDto? account, ProfileDto? profile, CancellationToken token,
        ConversationDto? originalConversation, ProfileDto? originalRecipient)
    {
        internal CommunityViewModel OriginalOwner { get; } = owner;
        internal FeaturePublication Publication { get; } = publication;
        internal CommunityAction Kind { get; } = kind;
        internal FormRecoverySession<CommunityRawForm> Recovery { get; } = recovery;
        internal FormRecoverySession<CommunityRawForm>.OwnedInputStamp InputStamp { get; } = inputStamp;
        internal CommunityDraftValues Values { get; } = values;
        internal FormRecoverySession<CommunityRawForm>.SnapshotBorrow? InputReadBorrow { get; set; }
        internal bool InputReadReturned { get; set; }
        internal bool InputReadKnownFailedReturned { get; set; }
        internal Exception? InputReadFailure { get; set; }
        internal Exception? InputReadBorrowFailure { get; set; }
        internal object OriginalEditor { get; } = editor;
        internal PlatformClient? OriginalClient { get; } = client;
        internal AccountDto? OriginalAccount { get; } = account;
        internal ProfileDto? OriginalProfile { get; } = profile;
        internal CancellationToken OriginalToken { get; } = token;
        internal GroupDto? ExpectedGroup { get; set; } = owner.Group;
        internal ChannelDto? ExpectedChannel { get; set; } = owner.Channel;
        internal PostDto? ExpectedDraft { get; set; } = owner._draft;
        internal ConversationDto? OriginalConversation { get; } = originalConversation;
        internal ProfileDto? OriginalRecipient { get; } = originalRecipient;
        internal PreparedRecipientContext? OriginalRecipientContext { get; } = kind == CommunityAction.Message
            ? PreparedRecipientContext.Capture(values.RecipientId, originalConversation, originalRecipient) : null;
        internal long ExpectedSelectionRevision { get; set; } = owner._selectionRevision;
        internal long ExpectedChannelGeneration { get; set; } = owner._channelGeneration;
        internal long GroupInputRevision { get; } = owner._groupInputRevision;
        internal long ChannelInputRevision { get; } = owner._channelInputRevision;
        internal long PostInputRevision { get; } = owner._postInputRevision;
        internal long MessageInputRevision { get; } = owner._messageInputRevision;
        internal object DiscussionInput { get; } = owner._discussionInput;
        internal long MessageDestinationRevision { get; } = owner._messageDestinationRevision;
        internal FormRecoverySession<CommunityRawForm>.OriginalAction Action { get; set; } = null!;
        internal object? ParsedRequest { get; set; }
        internal Task? ProducerTask { get; private set; }
        internal Task? CommandTask { get; set; } // Exact returned admission envelope, separately from the original producer/full Task.
        internal FormRecoverySession<CommunityRawForm>.CaptureAdmission? CaptureAdmission { get; set; }
        internal Task? OriginalRequestTask { get; set; }
        internal Task? SendTask { get; set; }
        internal Task<GroupDto>? FollowupTask { get; set; }
        internal GroupDto? FollowupReturn { get; set; }
        internal object? ReturnedValue { get; private set; }
        internal bool ReturnObserved { get; private set; }
        internal bool BaselineAdopted { get; set; }
        internal FormRecoverySession<CommunityRawForm>.ReturnFacts? CleanPostReturns { get; set; }
        internal Task<PostDto>? PostSendTask { get; set; }
        internal PostDto? SavedPostBaselineAcknowledgement { get; set; }
        internal bool PostResponseRejected { get; set; }
        internal bool PostPublicationBorrowed { get; set; }
        internal Guid? PostTargetId { get; set; }
        internal long? PostExpectedRevision { get; set; }
        internal DateTimeOffset? PostOriginalCreatedAt { get; set; }
        internal string? NormalizedPostBody { get; set; }
        internal string? NormalizedPostLanguage { get; set; }
        internal Exception? PostSendBindingFailure { get; private set; }
        internal Exception? PostSendFailure { get; private set; }
        internal Exception? PostBindingReportingFailure { get; private set; }
        internal Exception? PostBindingDiagnosticFailure { get; private set; }
        internal Exception? PostSendReportingFailure { get; private set; }
        internal Exception? PostSendDiagnosticFailure { get; private set; }
        internal Exception? PostReturnObservationReportingFailure { get; private set; }
        internal Exception? PostRetirementReportingFailure { get; private set; }
        internal Exception? PostRetirementDiagnosticFailure { get; private set; }
        internal Exception? FirstFailure { get; private set; }
        internal object? FirstFailureReceiver { get; private set; }
        internal Exception? BookkeepingFailure { get; private set; }
        internal Exception? DiagnosticFailure { get; private set; }
        private Exception? _lastRecorded;
        internal void RetainProducer(Task actual)
        {
            ProducerTask = actual;
            try { Recovery.RetainActionTask(Action, actual); }
            catch (Exception error) { BookkeepingFailure ??= error; }
        }
        internal void ObserveReturn(object actual)
        {
            ReturnedValue = actual; ReturnObserved = true;
            try { Recovery.ObserveActionReturn(Action, actual); }
            catch (Exception error) { if (Kind == CommunityAction.Post) PostReturnObservationReportingFailure = error; BookkeepingFailure ??= error; }
        }
        internal void BindPostSend()
        {
            try { if (CleanPostReturns is { } facts) Recovery.RetainRequiredTask(facts, 0, PostSendTask!); }
            catch (Exception error)
            {
                PostSendBindingFailure = error; BookkeepingFailure ??= error;
                FirstFailure ??= error; FirstFailureReceiver ??= Recovery;
            }
        }
        internal void ObservePostSendFailure(Exception error)
        { PostSendFailure = error; FirstFailure ??= error; FirstFailureReceiver ??= OriginalClient; }
        private (Exception? Reporting, Exception? Diagnostic) ReportPostFailure(object receiver, Exception error)
        {
            FirstFailure ??= error; FirstFailureReceiver ??= receiver;
            if (ReferenceEquals(_lastRecorded, error)) return (null, null);
            _lastRecorded = error;
            Exception? reporting = null, diagnostic = null;
            try { Recovery.RecordActionFailure(Action, receiver, error); }
            catch (Exception actual) { reporting = actual; BookkeepingFailure ??= actual; }
            try { OriginalOwner.OperationDiagnostic?.Invoke(error); }
            catch (Exception actual) { diagnostic = actual; DiagnosticFailure ??= actual; }
            return (reporting, diagnostic);
        }
        internal void ReportJoinedPostSendFailures()
        {
            if (PostSendBindingFailure is { } binding)
                (PostBindingReportingFailure, PostBindingDiagnosticFailure) = ReportPostFailure(Recovery, binding);
            if (PostSendFailure is { } send)
                (PostSendReportingFailure, PostSendDiagnosticFailure) = ReportPostFailure(OriginalClient!, send);
        }
        internal void HoldPostRetirementFailure(Exception error)
        {
            BookkeepingFailure ??= error;
            (PostRetirementReportingFailure, PostRetirementDiagnosticFailure) = ReportPostFailure(Recovery, error);
        }
        internal void RecordFailure(object receiver, Exception error)
        {
            FirstFailure ??= error; FirstFailureReceiver ??= receiver;
            if (ReferenceEquals(_lastRecorded, error)) return;
            _lastRecorded = error;
            try { if (Action is { } frame) Recovery.RecordActionFailure(frame, receiver, error); }
            catch (Exception bookkeeping) { BookkeepingFailure ??= bookkeeping; }
            try { OriginalOwner.OperationDiagnostic?.Invoke(error); }
            catch (Exception diagnostic) { DiagnosticFailure ??= diagnostic; }
        }
    }
    private static readonly HashSet<string> CommunityRawProperties = [nameof(GroupName), nameof(GroupDescription), nameof(Visibility),
        nameof(ChannelName), nameof(ChannelDescription), nameof(PostBody), nameof(MessageBody), nameof(InvitationRole),
        nameof(Group), nameof(Channel), nameof(IsReply), nameof(SelectedPost), nameof(Conversation), nameof(DiscussionContext), nameof(ProjectDiscussion), nameof(ProjectShareExpiry), nameof(ProjectAttachmentChoices)];
    private void AdvanceCommunityRevision(ref long revision)
    {
        try { revision = checked(revision + 1); }
        catch (Exception error) { _communityCountersFailed = true; FirstCommunityCaptureFailure ??= error; CommunityCaptureFailure = error; }
    }
    protected override void OnPropertyChanging(PropertyChangingEventArgs args)
    {
        // Count original attempts before borrowed listeners, including a failed or A -> B -> A attempt.
        if (args.PropertyName is nameof(GroupName) or nameof(GroupDescription) or nameof(Visibility)) AdvanceCommunityRevision(ref _groupInputRevision);
        if (args.PropertyName is nameof(ChannelName) or nameof(ChannelDescription)) AdvanceCommunityRevision(ref _channelInputRevision);
        if (args.PropertyName is nameof(PostBody) or nameof(IsReply) or nameof(SelectedPost)) AdvanceCommunityRevision(ref _postInputRevision);
        if (args.PropertyName is nameof(MessageBody) or nameof(Conversation) or nameof(DiscussionContext) or nameof(ProjectDiscussion) or nameof(ProjectShareExpiry) or nameof(ProjectAttachmentChoices)) AdvanceCommunityRevision(ref _messageInputRevision);
        if (args.PropertyName == nameof(Conversation)) AdvanceCommunityRevision(ref _messageDestinationRevision);
        if (args.PropertyName is nameof(Group) or nameof(Channel) or nameof(IsReply) or nameof(SelectedPost)) AdvanceCommunityRevision(ref _selectionRevision);
        base.OnPropertyChanging(args);
    }
    protected override void OnPropertyChanged(PropertyChangedEventArgs args)
    {
        if (args.PropertyName is { } property && CommunityRawProperties.Contains(property)) CaptureCommunityInput();
        base.OnPropertyChanged(args);
    }
    private void OnCommunityActorChanging(object? sender, PropertyChangingEventArgs args)
    { if (args.PropertyName is nameof(Session.Account) or nameof(Session.CurrentProfile)) AdvanceCommunityRevision(ref _communityActorRevision); }
    private void OnCommunityActorChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(Session.Account) or nameof(Session.CurrentProfile))
        {
            CaptureCommunityInput();
            if (!IsDisposed) OnPropertyChanged(nameof(CanReviewGroupPosts));
        }
    }
    private void OnCommunityRecipientChanging(object? sender, PropertyChangingEventArgs args)
    {
        if (args.PropertyName == nameof(People.Selected) && Conversation is null)
        { AdvanceCommunityRevision(ref _messageInputRevision); AdvanceCommunityRevision(ref _messageDestinationRevision); }
    }
    private void OnCommunityRecipientChanged(object? sender, PropertyChangedEventArgs args)
    { if (args.PropertyName == nameof(People.Selected)) CaptureCommunityInput(); }
    // This domain follows only the universal original actor/editor fence. Recipients, selections,
    // resource choices and ordinary text/locale edits retain their existing kind-specific owners.
    private bool CommunityHistoryDomainCurrent(CommunityHistoryDomain domain) => ReferenceEquals(domain.Editor, _communityEditor)
        && domain.ActorRevision == _communityActorRevision && domain.Token == ContextToken
        && ReferenceEquals(domain.Client, Session.Client) && ReferenceEquals(domain.Account, Session.Account)
        && ReferenceEquals(domain.Profile, Session.CurrentProfile) && domain.ContextVersion == Session.ContextVersion
        && domain.Gateway == Session.ConfiguredGateway;
    private CommunityHistoryDomain PrepareCommunityHistoryDomain()
    {
        if (_communityHistoryDomain is { } current && CommunityHistoryDomainCurrent(current)) return current;
        var next = new CommunityHistoryDomain(_communityEditor, _communityActorRevision, ContextToken,
            Session.Client, Session.Account, Session.CurrentProfile, Session.ContextVersion, Session.ConfiguredGateway,
            _communityRetentionScope.CreateHistoryUseIdentity(this));
        var previous = _communityRecovery;
        previous?.CloseInput(); // Actual common close marks the old input under its lock; it invokes no ordinary user callback.
        _communityRecovery = null; _communityHistoryDomain = next;
        _communityAcceptedSession = null; _communityAcceptedStamp = null; _communityAcceptedValues = null;
        if (previous is not null)
        {
            try
            {
                if (previous.TryGetOwnedInputStamp(out var closed)) previous.TryRelinquishClosedInput(this, closed, out _);
            }
            catch (Exception error) { CommunityClosedSnapshotFailure ??= error; }
        }
        return next;
    }
    private static CommunityDraftValues CopyCommunityValues(CommunityRawForm raw) => new(raw.GroupName,
        raw.GroupDescription, raw.Visibility, raw.ChannelName, raw.ChannelDescription, raw.PostBody, raw.MessageBody,
        raw.InvitationRole, raw.IsReply, raw.GroupId, raw.GroupRevision, raw.ChannelId, raw.ChannelRevision,
        raw.DraftId, raw.DraftRevision, raw.ReplyToId, raw.RecipientId,
        new(raw.Context.AccountId, raw.Context.ProfileId, raw.Context.Gateway, raw.Context.ContextVersion,
            raw.Context.EditorGeneration, raw.Context.ActorRevision, raw.Context.ContentLanguage),
        raw.DiscussionContext is { } discussion ? discussion with { Reference = discussion.Reference with { } } : null,
        raw.ProjectDiscussion is { } project ? new CommunityProjectValues(project) : null);
    private void CaptureCommunityInput(bool required = false)
    {
        try
        {
            if (_communityClosed || IsDisposed || _communityCountersFailed) throw new InvalidOperationException(AppText.Get("ui.save.or.discard.the.current.connected.draft.first"));
            var raw = new CommunityRawForm(GroupName, GroupDescription, Visibility, ChannelName, ChannelDescription,
                PostBody, MessageBody, InvitationRole, IsReply, Group?.Id, Group?.Revision, Channel?.Id,
                Channel?.Revision, _draft?.Id, _draft?.Revision, ReplyDestination, Conversation?.ProfileId ?? People.Selected?.Id,
                new(Session.Account?.AccountId, Session.CurrentProfile?.Id, Session.ConfiguredGateway,
                    Session.ContextVersion, _communityGeneration, _communityActorRevision, locale.Preferences.ContentLanguage), DiscussionContext, CaptureProjectDiscussion());
            var values = CopyCommunityValues(raw); // All independent allocations precede accepting this exact input.
            var domain = PrepareCommunityHistoryDomain();
            FormRecoverySession<CommunityRawForm>.OwnedInputStamp accepted;
            if (_communityRecovery is null)
            {
                _communityRecovery = new(this, raw, originalStore: null, maximumVersion: long.MaxValue,
                    retentionPolicy: CommunityRetention, retentionScope: _communityRetentionScope,
                    sameOriginalFamilyRoot: this, originalHistoryUseIdentity: domain.Use);
                if (!_communityRecovery.TryGetOwnedInputStamp(out var initial))
                    throw new InvalidOperationException("The original Community input stamp was not received.");
                accepted = initial;
            }
            else accepted = _communityRecovery.AcceptOwnedInput(raw);
            _communityAcceptedSession = _communityRecovery; _communityAcceptedStamp = accepted; _communityAcceptedValues = values;
            CommunityCaptureFailure = null;
        }
        catch (Exception error)
        { FirstCommunityCaptureFailure ??= error; CommunityCaptureFailure = error; if (required) throw; }
    }
    private void ResetCommunityMemory() => ResetCommunityMemory(null);
    private void ResetCommunityMemory(Action<object>? recordOwnedEditor)
    {
        var previous = _communityRecovery;
        previous?.CloseInput(); _communityRecovery = null; _communityHistoryDomain = null;
        _communityAcceptedSession = null; _communityAcceptedStamp = null; _communityAcceptedValues = null;
        _communityEditor = new(); recordOwnedEditor?.Invoke(_communityEditor);
        if (!_communityCountersFailed) CommunityCaptureFailure = null;
        AdvanceCommunityRevision(ref _communityGeneration);
        if (previous is not null)
        {
            try
            {
                if (previous.TryGetOwnedInputStamp(out var exactClosedCurrent))
                    previous.TryRelinquishClosedInput(this, exactClosedCurrent, out _);
            }
            catch (Exception error) { CommunityClosedSnapshotFailure ??= error; }
            // Optional own-root disposition leaves original actions, full Tasks, errors, ACKs and shared charges intact.
        }
    }
    internal void CloseCommunityMemoryInput() { _communityClosed = true; _communityRecovery?.CloseInput(); }
    private bool OriginalCommunityActor(CommunitySubmission work, bool requireReady = true) => !IsDisposed && !_communityClosed && !_communityCountersFailed
        && ReferenceEquals(work.Recovery, _communityRecovery) && ReferenceEquals(work.OriginalEditor, _communityEditor)
        && work.OriginalToken == ContextToken && !work.OriginalToken.IsCancellationRequested
        && work.Values.Context.ContextVersion == Session.ContextVersion && work.Values.Context.Gateway == Session.ConfiguredGateway
        && work.Values.Context.ActorRevision == _communityActorRevision && ReferenceEquals(work.OriginalClient, Session.Client)
        && ReferenceEquals(work.OriginalAccount, Session.Account) && ReferenceEquals(work.OriginalProfile, Session.CurrentProfile)
        && (!requireReady || Session.IsContextReady && !Session.IsChangingContext);
    private bool OriginalCommunityDestination(CommunitySubmission work) => OriginalCommunityActor(work)
        && (work.Kind == CommunityAction.Message
            ? ReferenceEquals(work.DiscussionInput, _discussionInput)
                && ReferenceEquals(work.OriginalConversation, Conversation) && (work.OriginalConversation is not null || ReferenceEquals(work.OriginalRecipient, People.Selected))
                && work.MessageDestinationRevision == _messageDestinationRevision
            : work.ExpectedSelectionRevision == _selectionRevision && work.ExpectedChannelGeneration == _channelGeneration
                && ReferenceEquals(work.ExpectedGroup, Group) && ReferenceEquals(work.ExpectedChannel, Channel)
                && (work.Kind != CommunityAction.Post || ReferenceEquals(work.ExpectedDraft, _draft) && work.Values.ReplyToId == ReplyDestination));
    private void RequireOriginalCommunityDestination(CommunitySubmission work)
    {
        work.OriginalToken.ThrowIfCancellationRequested();
        if (!OriginalCommunityDestination(work)) throw new OperationCanceledException(work.OriginalToken);
    }
    private Task StartCommunityAction(CommunityAction kind)
    {
        if (IsDisposed || IsBusy || _communityClosed) return Task.CompletedTask;
        var publication = CapturePublication();
        var originalActor = _communityActorRevision; var originalEditor = _communityEditor;
        bool CurrentEntry() => IsCurrentPublication(publication) && !_communityClosed && !_communityCountersFailed
            && originalActor == _communityActorRevision && ReferenceEquals(originalEditor, _communityEditor);
        if (RefuseCommunityAdmissionFailure(publication, CurrentEntry)) return Task.CompletedTask;
        if (CurrentCommunityBookkeepingHeld) return Task.CompletedTask;
        if (kind == CommunityAction.Post) RetireCompletedPostSaves();
        var previousBorrow = _postSetupBorrow; _postSetupBorrow = new object();
        try
        {
        CommunitySubmission? work; bool capacityRefused;
        try
        {
            CaptureCommunityInput(required: true);
            if (!CurrentEntry()) return Task.CompletedTask;
            work = CaptureBoundedCommunitySubmission(kind, publication, out capacityRefused);
        }
        catch (Exception error)
        { FirstCommunityCaptureFailure ??= error; CommunityCaptureFailure = error; if (!IsDisposed) TryPublishStatus(publication, error.Message, CurrentEntry); return Task.CompletedTask; }
        if (work is null)
        {
            if (!RefuseCommunityAdmissionFailure(publication, CurrentEntry) && capacityRefused)
                PublishCommunityCaptureFeedback(publication, CurrentEntry, AppText.Get("ui.form.custody.full"));
            return Task.CompletedTask; // Actual nonentry, never bound as an original action's full Task.
        }
        try
        {
            var command = AdmitOperation(() =>
            {
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                try { if (work.CleanPostReturns is { } facts) work.Recovery.BeginOriginalProducer(facts); }
                catch (Exception error) { work.RecordFailure(work.Recovery, error); throw; }
                var actual = ExecuteCommunityActionAsync(work, entered.Task);
                work.RetainProducer(actual); // Direct original full task precedes fallible shared bookkeeping.
                entered.SetResult(); return actual;
            }, () => TryPublishStatus(publication, AppText.Get("retry"), CurrentEntry));
            work.CommandTask = command; return command;
        }
        catch (Exception error) { work.RecordFailure(this, error); throw; }
        }
        finally { _postSetupBorrow = previousBorrow; }
    }
    private async Task ExecuteCommunityActionAsync(CommunitySubmission work, Task entered)
    {
        await entered;
        var ct = work.OriginalToken; var busyAttempted = false; Exception? openingFailure = null;
        try
        {
            // Existing authenticated RequestCore policy and the single original admission owner.
            if (IsDisposed || IsBusy) return;
            if (Session.IsChangingContext || !Session.IsContextReady) { TryPublishStatus(work.Publication, AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"), () => OriginalCommunityActor(work, requireReady: false)); return; }
            if (Session.Client is null) { TryPublishStatus(work.Publication, AppText.Get("ui.configure.a.gateway.in.profile.local.projects.remain.available"), () => OriginalCommunityActor(work, requireReady: false)); return; }
            if (!Session.IsSignedIn || Session.CurrentProfile is null) { TryPublishStatus(work.Publication, AppText.Get("ui.sign.in.and.select.a.profile.for.this.action"), () => OriginalCommunityActor(work, requireReady: false)); return; }
            if (ct.IsCancellationRequested || !OriginalCommunityDestination(work))
            {
                work.RecordFailure(this, new OperationCanceledException(work.OriginalToken));
                return;
            }
            busyAttempted = true;
            var busyEntered = false;
            try { busyEntered = TryEnterBusy(work.Publication, () => OriginalCommunityDestination(work)); }
            catch (Exception error) { openingFailure = error; work.RecordFailure(this, error); throw; }
            if (IsDisposed && busyEntered) return;
            try
            {
                if (ct.IsCancellationRequested || !OriginalCommunityDestination(work))
            {
                work.RecordFailure(this, new OperationCanceledException(work.OriginalToken));
                return;
            }
                if (!busyEntered) return;
                var request = SendCommunityActionAsync(work);
                work.OriginalRequestTask = request;
                await request;
            }
            catch (Exception error) when (work.ReturnObserved
                && (work.Kind != CommunityAction.Post || work.BaselineAdopted && !work.PostResponseRejected))
            {
                work.RecordFailure(this, error);
                if (OriginalCommunityActor(work) && !ct.IsCancellationRequested)
                    TryPublishStatus(work.Publication, CommunityReturnedStatus(work.Kind) + " " + AppText.Get("ui.save.or.discard.the.current.connected.draft.first"), () => OriginalCommunityActor(work));
            }
            catch (OperationCanceledException error) when (ct.IsCancellationRequested) { work.RecordFailure(this, error); }
            catch (PlatformApiException error) { work.RecordFailure(this, error); if (!IsDisposed && !ct.IsCancellationRequested) TryPublishStatus(work.Publication, error.Problem.Detail ?? error.Problem.Title, () => OriginalCommunityActor(work)); }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or NotSupportedException)
            { work.RecordFailure(this, error); if (!IsDisposed && !ct.IsCancellationRequested) TryPublishStatus(work.Publication, error.Message, () => OriginalCommunityActor(work)); }
            catch (Exception error) { work.RecordFailure(this, error); if (!IsDisposed && !ct.IsCancellationRequested) TryPublishStatus(work.Publication, AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), () => OriginalCommunityActor(work)); }
        }
        catch (Exception error) { work.RecordFailure(this, error); throw; }
        finally
        {
            if (busyAttempted && !IsDisposed && work.OriginalToken == ContextToken)
            {
                try { ReleaseBusy(work.Publication); }
                catch (Exception reset)
                {
                    work.RecordFailure(this, reset);
                    if (openingFailure is not null) throw new AggregateException(openingFailure, reset);
                    throw;
                }
            }
        }
    }
    private static string CommunityReturnedStatus(CommunityAction kind) => AppText.Get(kind switch
    {
        CommunityAction.Group => "ui.group.draft.saved.review.its.publication.separately.private.membership.remains",
        CommunityAction.Channel => "ui.channel.created",
        CommunityAction.Post => "ui.post.saved.as.a.private.draft.review.before.publication",
        _ => "ui.community.message.preparation.changed"
    });
    private async Task<T> SendCommunityAsync<T>(CommunitySubmission work, HttpMethod method, string path, object input)
    {
        work.ParsedRequest = input; RequireOriginalCommunityDestination(work);
        try
        {
            var send = work.OriginalClient!.SendAsync<T>(method, path, input, work.OriginalToken); work.SendTask = send;
            var result = await send; work.ObserveReturn(result!); return result;
        }
        catch (Exception error) { work.RecordFailure(work.SendTask ?? (object)work.OriginalClient!, error); throw; }
    }
    private async Task<PreparedActionDto> PrepareCommunityContextAsync(CommunitySubmission work, ContextMessageInput input)
    {
        work.ParsedRequest = input; RequireOriginalCommunityDestination(work);
        try
        {
            var send = work.OriginalClient!.PrepareContextMessageAsync(input, work.OriginalToken);
            work.OriginalRequestTask = send; work.SendTask = send;
            var result = await send; work.ObserveReturn(result); return result;
        }
        catch (Exception error) { work.RecordFailure(work.SendTask ?? (object)work.OriginalClient!, error); throw; }
    }
    private async Task SendCommunityActionAsync(CommunitySubmission work)
    {
        var raw = work.Values; var ct = work.OriginalToken;
        if (work.Kind == CommunityAction.Group)
        {
            var item = await SendCommunityAsync<GroupDto>(work, HttpMethod.Post, "api/v1/community/groups",
                new GroupInput(raw.GroupName!, raw.GroupDescription!, raw.Context.ContentLanguage!, raw.Visibility!));
            ct.ThrowIfCancellationRequested(); if (!OriginalCommunityDestination(work)) return;
            if (!PublishCommunityGroup(work, item)) return;
            var expected = work.GroupInputRevision;
            // The existing group-text clear retains its input-revision and callback-prewrite fences while owning this ref mutation.
            if (ClearOriginalCommunityText(work, nameof(GroupName), ref _groupName, ref _groupInputRevision, ref expected))
                // The existing group-description clear retains its input-revision and callback-prewrite fences while owning this ref mutation.
                ClearOriginalCommunityText(work, nameof(GroupDescription), ref _groupDescription, ref _groupInputRevision, ref expected);
            if (OriginalCommunityDestination(work)) TryPublishStatus(work.Publication, CommunityReturnedStatus(work.Kind), () => OriginalCommunityDestination(work));
            return;
        }
        if (work.Kind == CommunityAction.Channel)
        {
            if (work.ExpectedGroup is not { } group) return;
            var channel = await SendCommunityAsync<ChannelDto>(work, HttpMethod.Post, $"api/v1/community/groups/{group.Id:D}/channels",
                new ChannelInput(raw.ChannelName!, raw.ChannelDescription!));
            ct.ThrowIfCancellationRequested(); if (!OriginalCommunityDestination(work)) return;
            ValidateChannels([channel], group.Id, 1, null, null);
            if (!DenyCreatedChannelContinuation(work, group)) return;
            var expected = work.ChannelInputRevision;
            // The existing channel-text clear retains its input-revision and callback-prewrite fences while owning this ref mutation.
            if (ClearOriginalCommunityText(work, nameof(ChannelName), ref _channelName, ref _channelInputRevision, ref expected))
                // The existing channel-description clear retains its input-revision and callback-prewrite fences while owning this ref mutation.
                ClearOriginalCommunityText(work, nameof(ChannelDescription), ref _channelDescription, ref _channelInputRevision, ref expected);
            if (!OriginalCommunityDestination(work)) return;
            GroupDto fresh;
            try
            {
                var followup = work.OriginalClient!.GetAsync<GroupDto>($"api/v1/community/groups/{group.Id:D}", ct);
                work.FollowupTask = followup;
                fresh = await followup; work.FollowupReturn = fresh;
            }
            catch (Exception error) { work.RecordFailure(work.FollowupTask ?? (object)work.OriginalClient!, error); throw; }
            ct.ThrowIfCancellationRequested(); if (!OriginalCommunityDestination(work)) return;
            if (fresh.Id != group.Id || fresh.Revision <= group.Revision) throw new InvalidDataException(AppText.Get("ui.choose.a.group.and.channel"));
            if (!PublishCommunityGroup(work, fresh)) return;
            if (!Channels.Any(row => row.Id == channel.Id)) { Channels.Add(channel); if (!OriginalCommunityDestination(work)) return; }
            if (!PublishCommunityChannel(work, Channels.Single(row => row.Id == channel.Id))) return;
            TryPublishStatus(work.Publication, CommunityReturnedStatus(work.Kind), () => OriginalCommunityDestination(work)); return;
        }
        if (work.Kind == CommunityAction.Post)
        {
            if (work.ExpectedGroup is not { } group || work.ExpectedChannel is not { } channel) return;
            if (raw.IsReply && raw.ReplyToId is null) throw new ArgumentException(AppText.Get("ui.select.the.post.to.reply.to.before.saving"));
            work.NormalizedPostBody = NormalizeSubmittedPostBody(raw.PostBody);
            work.NormalizedPostLanguage = NormalizeSubmittedPostLanguage(raw.Context.ContentLanguage);
            if (work.ExpectedDraft is { } existing && (existing.GroupId != group.Id || existing.ChannelId != channel.Id || existing.ReplyToId != raw.ReplyToId))
            { TryPublishStatus(work.Publication, AppText.Get("ui.discard.this.editor.draft.explicitly.before.changing.its.group.channel.or.reply.destination"), () => OriginalCommunityDestination(work)); return; }
            var draft = work.ExpectedDraft is { } original
                ? await SendPostAsync(work, HttpMethod.Put, $"api/v1/community/posts/{original.Id:D}",
                    new PostRevisionInput(raw.PostBody!, raw.Context.ContentLanguage!, original.Revision))
                : await SendPostAsync(work, HttpMethod.Post, "api/v1/community/posts",
                    new PostInput(group.Id, channel.Id, raw.PostBody!, raw.Context.ContentLanguage!, raw.ReplyToId));
            ct.ThrowIfCancellationRequested(); if (!OriginalCommunityDestination(work)) return;
            RequireReturnedPostBaseline(work, draft);
            if (!OriginalCommunityDestination(work)) return;
            _draft = draft; work.ExpectedDraft = draft; work.BaselineAdopted = true;
            work.SavedPostBaselineAcknowledgement = draft; CaptureCommunityInput();
            if (OriginalCommunityDestination(work)) TryPublishStatus(work.Publication, CommunityReturnedStatus(work.Kind), () => OriginalCommunityDestination(work)); return;
        }
        var recipient = raw.RecipientId ?? throw new ArgumentException(AppText.Get("ui.search.for.and.select.the.intended.profile.first"));
        var action = raw.ProjectDiscussion is not null
            ? await PrepareCommunityProjectAsync(work)
            : raw.DiscussionContext is null
            ? await SendCommunityAsync<PreparedActionDto>(work, HttpMethod.Post, "api/v1/community/messages/prepare",
                new MessageInput(recipient, raw.MessageBody!, raw.Context.ContentLanguage!))
            : await PrepareCommunityContextAsync(work,
                new ContextMessageInput(recipient, raw.MessageBody!, raw.Context.ContentLanguage!, raw.DiscussionContext.Reference));
        ct.ThrowIfCancellationRequested(); if (!OriginalCommunityActor(work)) return;
        if (!OriginalCommunityDestination(work) || work.MessageInputRevision != _messageInputRevision)
        { TryPublishStatus(work.Publication, AppText.Get("ui.community.message.preparation.changed"), () => OriginalCommunityActor(work)); return; }
        if (raw.Context.AccountId is not { } accountId || raw.Context.ProfileId is not { } profileId) return;
        var identity = ActionReviewViewModel.DescribeMessage(action, accountId);
        if (identity is null || identity.OwnerProfileId != profileId || identity.RecipientProfileId != recipient
            || identity.Body != raw.MessageBody!.Trim().Normalize(NormalizationForm.FormC)
            || identity.Language != LocaleRules.NormalizeLanguageTag(raw.Context.ContentLanguage!)
            || identity.DiscussionContext != raw.DiscussionContext
            || !ProjectDiscussionFacts.Same(identity.ProjectDiscussion, ProjectScope(raw.ProjectDiscussion))) throw InvalidMessagePage();
        // This is original source eligibility, not the domain guard: it deliberately
        // excludes Busy and the not-yet-installed message binding.
        bool PresentationCurrent() => IsPresentationAlive && IsCurrentPublication(work.Publication)
            && OriginalCommunityDestination(work) && work.MessageInputRevision == _messageInputRevision;
        var handoff = Review.PresentOwned("community", action, AcceptsMessagePreparation,
            presentationCurrent: PresentationCurrent, recipientContext: work.OriginalRecipientContext);
        if (handoff is null) return;
        var binding = new MessageApprovalBinding(action.Id, accountId, profileId, raw.Context.ContextVersion, recipient,
            raw.MessageBody!, raw.Context.ContentLanguage!, action.PayloadSha256, raw.DiscussionContext, work.DiscussionInput, identity.ProjectDiscussion);
        // Source first, pure exact callee receipt last; no borrowed call occurs in this write.
        if (!PresentationCurrent() || !handoff.IsCurrent) return;
        _messageApproval = binding;
        bool OwnsBinding() => PresentationCurrent() && ReferenceEquals(binding, _messageApproval) && handoff.IsCurrent;
        NotifyMessageApproval(OwnsBinding);
    }
    private bool ClearOriginalCommunityText(CommunitySubmission work, string property, ref string field, ref long revision, ref long expected)
    {
        if (!OriginalCommunityDestination(work) || expected != revision) return false;
        if (field == "") return true;
        expected = checked(expected + 1); OnPropertyChanging(property);
        if (!OriginalCommunityDestination(work) || expected != revision) return false;
        field = ""; OnPropertyChanged(property);
        return OriginalCommunityDestination(work) && expected == revision;
    }
    private bool PublishCommunityChannel(CommunitySubmission work, ChannelDto? item)
    {
        if (!OriginalCommunityDestination(work)) return false;
        if (ReferenceEquals(Channel, item)) return true;
        work.ExpectedSelectionRevision = checked(work.ExpectedSelectionRevision + 1); OnPropertyChanging(nameof(Channel));
        if (!OriginalCommunityDestination(work)) return false;
        // The original community owner retains its receiver/revision fence and manual notifications; a generated setter would add callbacks inside that commit.
        _channel = item; work.ExpectedChannel = item;
        OnChannelChanged(item); if (!OriginalCommunityDestination(work)) return false;
        OnPropertyChanged(nameof(Channel)); return OriginalCommunityDestination(work);
    }
    private bool PublishCommunityGroup(CommunitySubmission work, GroupDto item)
    {
        if (!OriginalCommunityDestination(work)) return false;
        AdmitFreshChannels(item); ReplaceGroup(item); if (!OriginalCommunityDestination(work)) return false;
        work.ExpectedSelectionRevision = checked(work.ExpectedSelectionRevision + 1); OnPropertyChanging(nameof(Group));
        if (!OriginalCommunityDestination(work)) return false;
        // The original community owner retains its receiver/revision fence and manual notifications; a generated setter would add callbacks inside that commit.
        _group = item; work.ExpectedGroup = item; _channelGeneration++; work.ExpectedChannelGeneration = _channelGeneration;
        // Original OnGroupChanged projection, checked between every borrowed publication.
        Channels.Clear(); if (!OriginalCommunityDestination(work)) return false;
        _channelsCursor = null;
        if (CanReadChannels(item))
        {
            foreach (var row in item.Channels) { Channels.Add(row); if (!OriginalCommunityDestination(work)) return false; }
            _channelsCursor = item.ChannelsNextCursor;
        }
        if (!PublishCommunityChannel(work, Channels.FirstOrDefault())) return false;
        Posts.Clear(); if (!OriginalCommunityDestination(work)) return false;
        _cursor = null; HasMore = false; if (!OriginalCommunityDestination(work)) return false;
        OnPropertyChanged(nameof(HasGroup)); if (!OriginalCommunityDestination(work)) return false;
        OnPropertyChanged(nameof(HasMoreChannels)); if (!OriginalCommunityDestination(work)) return false;
        OnPropertyChanged(nameof(Group)); return OriginalCommunityDestination(work);
    }
    private bool DenyCreatedChannelContinuation(CommunitySubmission work, GroupDto group)
    {
        if (!OriginalCommunityDestination(work)) return false;
        var scope = (group.Id, group.Revision); _freshChannelGroups.Remove(scope);
        if (!_channelsRequireFresh && !_deniedChannels.Contains(scope))
        {
            if (_deniedChannels.Count < ChannelAdmissionLimit) _deniedChannels.Add(scope);
            else { _channelsRequireFresh = true; _deniedChannels.Clear(); _freshChannelGroups.Clear(); }
        }
        Channels.Clear(); if (!OriginalCommunityDestination(work)) return false;
        if (!PublishCommunityChannel(work, null)) return false;
        _channelsCursor = null; Posts.Clear(); if (!OriginalCommunityDestination(work)) return false;
        _cursor = null; HasMore = false; if (!OriginalCommunityDestination(work)) return false;
        OnPropertyChanged(nameof(HasMoreChannels)); return OriginalCommunityDestination(work);
    }
    public Func<Guid, Task>? OpenPublicProfile { get; set; }
    public bool HasPublicCreator => SelectedPost?.Author.PublicProfileId is not null;
    partial void OnSelectedPostChanged(PostDto? value) => OnPropertyChanged(nameof(HasPublicCreator));
    [RelayCommand] private Task OpenCreatorAsync() => IsDisposed ? Task.CompletedTask : AdmitOperation(OpenCreatorCoreAsync);
    private async Task OpenCreatorCoreAsync() { if (SelectedPost?.Author.PublicProfileId is { } id && OpenPublicProfile is not null) await OpenPublicProfile(id); }
    public PeoplePickerViewModel People { get; }
    private PostDto? _draft;
    private string? _cursor;
    private string? _groupsCursor;
    private string? _channelsCursor;
    private long _channelGeneration;
    private const int ChannelAdmissionLimit = 64;
    private readonly HashSet<(Guid Id, long Revision)> _deniedChannels = [];
    private readonly Dictionary<(Guid Id, long Revision), GroupDto> _freshChannelGroups = [];
    private bool _channelsRequireFresh;
    private string? _draftsCursor;
    private string? _conversationsCursor;
    private string? _messagesCursor;
    private Guid? _messageWindowPeer;
    private long _conversationGeneration;
    private MessageApprovalBinding? _messageApproval;
    private const int ConversationWindowLimit = 256;
    private const int MessageWindowLimit = 512;
    public ActionReviewViewModel Review { get; }
    private bool _presentationClosed;
    /// <summary>Borrowed presentation adapters close their cached views when this owner is disposed.</summary>
    public bool IsPresentationAlive => !_presentationClosed && !IsDisposed;
    public bool HasMoreConversations => _conversationsCursor is not null && Conversations.Count < ConversationWindowLimit;
    public bool HasMoreMessages => _messagesCursor is not null && _messageWindowPeer == Conversation?.ProfileId && Messages.Count < MessageWindowLimit;
    public Guid? LoadedMessagePeer => _messageWindowPeer;
    public bool HasCurrentMessageWindow => _messageWindowPeer is not null && _messageWindowPeer == Conversation?.ProfileId;
    public bool CanApproveMessage => Review.CurrentMessageReview is { HasBeenAttempted: false } current
        && AcceptsMessagePreparation(current) && Review.CanApproveCurrentAction && Review.ApproveCommand.CanExecute(null);
    private bool AcceptsMessagePreparation(PreparedMessageReview current) => IsPresentationAlive && !IsBusy
        && Session.Policy.CanMessage && !Session.Policy.IsMinor && Session.IsContextReady && !Session.IsChangingContext
        && _messageApproval is { } binding && MatchesMessageEditor(binding)
        && current.ActionId == binding.ActionId && current.PayloadSha256 == binding.PayloadSha256
        && current.AccountId == binding.AccountId && current.OwnerProfileId == binding.ProfileId
        && current.RecipientProfileId == binding.Recipient && current.DiscussionContext == binding.DiscussionContext
        && ProjectDiscussionFacts.Same(current.ProjectDiscussion, binding.ProjectDiscussion)
        && (binding.ProjectDiscussion is null || binding.ProjectDiscussion.ExpiresAtUtc > DateTimeOffset.UtcNow)
        && current.ExpiresAtUtc > DateTimeOffset.UtcNow;
    private bool ConversationChanged(Func<bool> current)
    {
        _conversationGeneration++; _messageApproval = null;
        OnPropertyChanged(nameof(HasMoreMessages));
        if (!current()) return false;
        OnPropertyChanged(nameof(HasCurrentMessageWindow));
        return current() && NotifyMessageApproval(current);
    }
    partial void OnMessageBodyChanged(string value) { _messageApproval = null; NotifyMessageApproval(); }
    private void OnMessageLanguageChanged(object? sender, EventArgs args)
    {
        AdvanceCommunityRevision(ref _groupInputRevision); AdvanceCommunityRevision(ref _channelInputRevision);
        AdvanceCommunityRevision(ref _postInputRevision); AdvanceCommunityRevision(ref _messageInputRevision); CaptureCommunityInput();
        _messageApproval = null; NotifyMessageApproval();
    }
    private void OnMessageAdmissionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (ReferenceEquals(sender, People) && args.PropertyName == nameof(People.Selected) && Conversation is null) _messageApproval = null;
        if (args.PropertyName is not (nameof(CanApproveMessage) or nameof(ActionReviewViewModel.CanApproveCurrentAction))) NotifyMessageApproval();
    }
    private void NotifyMessageApproval()
    { OnPropertyChanged(nameof(CanApproveMessage)); ApproveMessageCommand.NotifyCanExecuteChanged(); Review.RefreshApprovalAdmission(); }
    private bool NotifyMessageApproval(Func<bool> current)
    {
        if (!current()) return false;
        OnPropertyChanged(nameof(CanApproveMessage));
        if (!current()) return false;
        ApproveMessageCommand.NotifyCanExecuteChanged();
        if (!current()) return false;
        Review.RefreshApprovalAdmission();
        return current();
    }
    private bool MatchesMessageEditor(MessageApprovalBinding binding) => Session.Account?.AccountId == binding.AccountId
        && Session.CurrentProfile?.Id == binding.ProfileId && Session.ContextVersion == binding.ContextVersion
        && (Conversation?.ProfileId ?? People.Selected?.Id) == binding.Recipient
        && MessageBody == binding.Draft && locale.Preferences.ContentLanguage == binding.Language
        && DiscussionContext == binding.DiscussionContext && ReferenceEquals(binding.DiscussionInput, _discussionInput)
        && ProjectDiscussionFacts.Same(ProjectScope(CaptureProjectDiscussion(), refuseInvalid: false), binding.ProjectDiscussion);
    [RelayCommand(CanExecute = nameof(CanApproveMessage))] private Task ApproveMessageAsync() => IsDisposed ? Task.CompletedTask : AdmitOperation(ApproveMessageCoreAsync);
    private async Task ApproveMessageCoreAsync()
    {
        // The actual existing approval path retains its encrypted journal, idempotency and unknown-outcome rules.
        if (!CanApproveMessage) return;
        await Review.ApproveCommand.ExecuteAsync(null);
    }
    private ObservableCollection<GroupDto> _readGroups = [];
    public ObservableCollection<GroupDto> Groups => _readGroups;
    private ObservableCollection<ChannelDto> _readChannels = [];
    public ObservableCollection<ChannelDto> Channels => _readChannels;
    private ObservableCollection<PostDto> _readPosts = [];
    public ObservableCollection<PostDto> Posts => _readPosts;
    private ObservableCollection<PostDto> _readDrafts = [];
    public ObservableCollection<PostDto> Drafts => _readDrafts;
    private ObservableCollection<InvitationDto> _readInvitations = [];
    public ObservableCollection<InvitationDto> Invitations => _readInvitations;
    private ObservableCollection<ConversationDto> _readConversations = [];
    public ObservableCollection<ConversationDto> Conversations => _readConversations;
    private ObservableCollection<MessageDto> _readMessages = [];
    public ObservableCollection<MessageDto> Messages => _readMessages;
    private ObservableCollection<NotificationDto> _readNotifications = [];
    public ObservableCollection<NotificationDto> Notifications => _readNotifications;
    private ObservableCollection<PostDto> _readReviewPosts = [];
    public ObservableCollection<PostDto> ReviewPosts => _readReviewPosts;
    [ObservableProperty] private PostDto? _selectedReviewPost;
    [ObservableProperty] private bool _hasMoreReviewPosts;
    [ObservableProperty] private string _postReviewDecision = "approved";
    [ObservableProperty] private string _postReviewReason = "";
    public string[] PostReviewDecisions { get; } = ["approved", "rejected"];
    private string? _reviewPostsCursor;
    public bool CanReviewGroupPosts => Group is { MembershipRole: "owner" or "moderator" } && Session.Account?.FamilyPolicy is { IsMinor: false };
    public string[] Visibilities { get; } = ["public", "private"];
    public string[] ReportReasons => ReportSubmissionRules.Reasons;
    public override bool HasDraft => ProjectDiscussion is not null || DiscussionContext is not null || CommunityCaptureFailure is not null && !ReferenceEquals(CommunityCaptureFailure, _communityAdmissionFailure?.FirstFailure) || CurrentCommunityBookkeepingHeld || !string.IsNullOrWhiteSpace(PostBody) || !string.IsNullOrWhiteSpace(MessageBody) || !string.IsNullOrWhiteSpace(GroupName) || !string.IsNullOrWhiteSpace(GroupDescription) || !string.IsNullOrWhiteSpace(ChannelName) || !string.IsNullOrWhiteSpace(ChannelDescription);
    [ObservableProperty] private GroupDto? _group;
    [ObservableProperty] private ChannelDto? _channel;
    private PostDto? _selectedPost;
    private static readonly PropertyChangingEventArgs SelectedPostChangingArgs = new(nameof(SelectedPost));
    private static readonly PropertyChangedEventArgs SelectedPostChangedArgs = new(nameof(SelectedPost));
    public PostDto? SelectedPost
    {
        get => _selectedPost;
        set
        {
            if (EqualityComparer<PostDto?>.Default.Equals(_selectedPost, value)) return;
            var previousBorrow = _postSetupBorrow; _postSetupBorrow = new object();
            try
            {
                var previous = _selectedPost;
                OnSelectedPostChanging(value); OnSelectedPostChanging(previous, value);
                OnPropertyChanging(SelectedPostChangingArgs);
                _selectedPost = value;
                OnSelectedPostChanged(value); OnSelectedPostChanged(previous, value);
                OnPropertyChanged(SelectedPostChangedArgs);
            }
            finally { _postSetupBorrow = previousBorrow; }
        }
    }
    partial void OnSelectedPostChanging(PostDto? value);
    partial void OnSelectedPostChanging(PostDto? oldValue, PostDto? newValue);
    partial void OnSelectedPostChanged(PostDto? value);
    partial void OnSelectedPostChanged(PostDto? oldValue, PostDto? newValue);
    private PostDto? _selectedDraft;
    private static readonly PropertyChangingEventArgs SelectedDraftChangingArgs = new(nameof(SelectedDraft));
    private static readonly PropertyChangedEventArgs SelectedDraftChangedArgs = new(nameof(SelectedDraft));
    public PostDto? SelectedDraft
    {
        get => _selectedDraft;
        set
        {
            if (EqualityComparer<PostDto?>.Default.Equals(_selectedDraft, value)) return;
            var previousBorrow = _postSetupBorrow; _postSetupBorrow = new object();
            try
            {
                var previous = _selectedDraft;
                OnSelectedDraftChanging(value); OnSelectedDraftChanging(previous, value);
                OnPropertyChanging(SelectedDraftChangingArgs);
                _selectedDraft = value;
                OnSelectedDraftChanged(value); OnSelectedDraftChanged(previous, value);
                OnPropertyChanged(SelectedDraftChangedArgs);
            }
            finally { _postSetupBorrow = previousBorrow; }
        }
    }
    partial void OnSelectedDraftChanging(PostDto? value);
    partial void OnSelectedDraftChanging(PostDto? oldValue, PostDto? newValue);
    partial void OnSelectedDraftChanged(PostDto? value);
    partial void OnSelectedDraftChanged(PostDto? oldValue, PostDto? newValue);
    [ObservableProperty] private InvitationDto? _invitation;
    private ConversationDto? _conversation;
    private object _conversationInput = new();
    public ConversationDto? Conversation
    {
        get => _conversation;
        set => TryPublishConversationInput(value);
    }
    private bool TryPublishConversationInput(ConversationDto? value)
    {
        // Preserve the generated property's value-equality no-op, including standalone draft restore.
        if (EqualityComparer<ConversationDto?>.Default.Equals(_conversation, value)) return true;
        var original = _conversation; var input = new object(); _conversationInput = input;
        RetirePrivatePresentation(); // An original attempt cannot revive an old same-peer presentation.
        var editor = _communityEditor;
        var publication = IsDisposed ? null : CapturePublication();
        var expectedInput = _messageInputRevision; var expectedDestination = _messageDestinationRevision;
        var entered = false; var committed = false;
        var publisher = Session.OriginalPresentationPublisher;
        bool Current() => ReferenceEquals(input, _conversationInput) && ReferenceEquals(editor, _communityEditor)
            && ReferenceEquals(_conversation, committed ? value : original) && !_communityCountersFailed
            && expectedInput == _messageInputRevision && expectedDestination == _messageDestinationRevision
            && ReferenceEquals(publisher, Session.OriginalPresentationPublisher)
            && (publication is null || IsCurrentPublication(publication));
        void Original()
        {
            // Main's actual retirement/fallback may enter this original source only once.
            if (entered) return;
            entered = true;
            if (!Current()) return;
            expectedInput = unchecked(expectedInput + 1); expectedDestination = unchecked(expectedDestination + 1);
            OnPropertyChanging(nameof(Conversation)); // Original revision attempts precede borrowed listeners.
            if (!Current()) return;
            _conversation = value; committed = true;
            if (!ConversationChanged(Current)) return;
            OnPropertyChanged(nameof(Conversation));
        }
        if (publisher is null) Original(); else publisher(Original);
        return committed && Current();
    }
    [ObservableProperty] private NotificationDto? _notification;
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private string _groupName = "";
    [ObservableProperty] private string _groupDescription = "";
    [ObservableProperty] private string _visibility = "public";
    [ObservableProperty] private string _channelName = "";
    [ObservableProperty] private string _channelDescription = "";
    [ObservableProperty] private string _postBody = "";
    [ObservableProperty] private bool _isReply;
    [ObservableProperty] private string _invitationRole = "member";
    [ObservableProperty] private string _messageBody = "";
    [ObservableProperty] private string _reportReason = "";
    [ObservableProperty] private string _reportDetails = "";
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _hasMoreGroups;
    [ObservableProperty] private bool _hasMoreDrafts;
    [ObservableProperty] private bool _isWatchingUpdates;
    [ObservableProperty] private string _updatesMessage = "";
    public bool HasGroup => Group is not null;
    public bool HasMoreChannels => _channelsCursor is not null && Group is { } group && CanReadChannels(group);
    partial void OnGroupChanged(GroupDto? value)
    {
        _channelGeneration++; Channels.Clear(); _channelsCursor = null;
        if (value is not null && CanReadChannels(value))
        { foreach (var item in value.Channels) Channels.Add(item); _channelsCursor = value.ChannelsNextCursor; }
        Channel = Channels.FirstOrDefault(); Posts.Clear(); _cursor = null; HasMore = false;
        ReviewPosts.Clear(); SelectedReviewPost = null; _reviewPostsCursor = null; HasMoreReviewPosts = false;
        OnPropertyChanged(nameof(HasGroup)); OnPropertyChanged(nameof(HasMoreChannels)); OnPropertyChanged(nameof(CanReviewGroupPosts));
    }
    partial void OnChannelChanged(ChannelDto? value)
    {
        var previousBorrow = _postSetupBorrow; _postSetupBorrow = new object();
        try
        {
            if (value is null) return;
            if (Group is not { } group || !CanReadChannels(group) || value.GroupId != group.Id) { Channel = null; return; }
            if (Channels.Any(row => row.Id == value.Id)) return;
            // The saved private editor may point past the preview; retain its exact destination without admitting a denied group.
            if (_draft is { } draft && draft.GroupId == group.Id && draft.ChannelId == value.Id && draft.OwnerProfileId == Session.CurrentProfile?.Id)
                Channels.Add(value);
            else Channel = null;
        }
        finally { _postSetupBorrow = previousBorrow; }
    }
    private bool CanReadChannels(GroupDto group) => group.Id != Guid.Empty && group.Revision > 0 && group.Channels is { Length: <= 10 }
        && (!_channelsRequireFresh && !_deniedChannels.Contains((group.Id, group.Revision))
        || _freshChannelGroups.TryGetValue((group.Id, group.Revision), out var fresh) && ReferenceEquals(fresh, group));
    private void AdmitFreshChannels(GroupDto group)
    {
        ValidateChannels(group.Channels, group.Id, 10, group.ChannelsNextCursor, null);
        var scope = (group.Id, group.Revision);
        if (!_channelsRequireFresh && !_deniedChannels.Contains(scope)) return;
        if (!_freshChannelGroups.ContainsKey(scope) && _freshChannelGroups.Count >= ChannelAdmissionLimit) _freshChannelGroups.Clear();
        _freshChannelGroups[scope] = group;
    }
    private void DenyChannels(GroupDto group)
    {
        var scope = (group.Id, group.Revision); _freshChannelGroups.Remove(scope);
        if (!_channelsRequireFresh && !_deniedChannels.Contains(scope))
        {
            if (_deniedChannels.Count < ChannelAdmissionLimit) _deniedChannels.Add(scope);
            else { _channelsRequireFresh = true; _deniedChannels.Clear(); _freshChannelGroups.Clear(); }
        }
        if (!ReferenceEquals(Group, group)) return;
        Channels.Clear(); Channel = null; _channelsCursor = null; Posts.Clear(); _cursor = null; HasMore = false;
        OnPropertyChanged(nameof(HasMoreChannels));
    }
    private bool CurrentChannelRead(PlatformClient client, GroupDto? group, long generation, long context, Guid? account, Guid? profile) =>
        IsPresentationAlive && !Session.IsChangingContext && (!Session.IsSignedIn || Session.IsContextReady)
        && ReferenceEquals(Session.Client, client) && Session.ContextVersion == context
        && Session.Account?.AccountId == account && Session.CurrentProfile?.Id == profile
        && ReferenceEquals(Group, group) && _channelGeneration == generation;
    private static void ValidateChannels(ChannelDto[] rows, Guid groupId, int limit, string? next, string? previous)
    {
        if (rows is null || rows.Length > limit || rows.Any(row => row is null || row.Id == Guid.Empty || row.GroupId != groupId || row.Revision <= 0)
            || rows.Select(row => row.Id).Distinct().Count() != rows.Length
            || next is not null && (string.IsNullOrWhiteSpace(next) || next.Length > 2048 || next == previous))
            throw new InvalidDataException(AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"));
    }
    private void ReplaceGroup(GroupDto item)
    {
        var index = Groups.ToList().FindIndex(row => row.Id == item.Id);
        if (index < 0) Groups.Add(item); else Groups[index] = item;
    }
    private void SelectFreshGroup(GroupDto item)
    {
        AdmitFreshChannels(item); ReplaceGroup(item);
        Group = item;
        // Record equality can suppress a setter while the fresh empty projection is a different instance.
        // The fresh group projection retains the original equality-suppressed receiver replacement and explicit OnGroupChanged notification.
        if (!ReferenceEquals(Group, item)) { _group = item; OnPropertyChanged(nameof(Group)); OnGroupChanged(item); }
    }
    private void PublishReadChannel(ReadPublication read, ChannelDto? value) =>
        read.Value(nameof(Channel), _channel, value, () => _channel = value, changed: () => OnChannelChanged(value));
    private void PublishReadGroup(ReadPublication read, GroupDto? value)
    {
        read.Value(nameof(Group), _group, value, () => _group = value, changed: () => ReadGroupChanged(read, value));
        // Preserve the existing equality-suppressed fresh receiver transition.
        if (!ReferenceEquals(_group, value))
        {
            read.Step(() => _group = value); read.OwnedInputTransition(nameof(Group));
            read.Notify(nameof(Group)); ReadGroupChanged(read, value);
        }
    }
    private void ReadGroupChanged(ReadPublication read, GroupDto? value)
    {
        read.Step(() => _channelGeneration++);
        PublishReadChannel(read, null); // owned null precedes ItemsSource Reset
        read.Step(Channels.Clear); read.Step(() => _channelsCursor = null);
        if (value is not null && CanReadChannels(value))
        { read.Rows(Channels, value.Channels); read.Step(() => _channelsCursor = value.ChannelsNextCursor); }
        PublishReadChannel(read, Channels.FirstOrDefault());
        read.Step(Posts.Clear); read.Step(() => _cursor = null);
        read.Value(nameof(HasMore), _hasMore, false, () => _hasMore = false);
        read.Notify(nameof(HasGroup)); read.Notify(nameof(HasMoreChannels));
    }
    private void SelectFreshReadGroup(ReadPublication read, GroupDto item)
    { read.Step(() => AdmitFreshChannels(item)); read.Step(() => ReplaceGroup(item)); PublishReadGroup(read, item); }
    private void DenyReadChannels(ReadPublication read, GroupDto group)
    {
        read.Step(() =>
        {
            var key = (group.Id, group.Revision); _freshChannelGroups.Remove(key);
            if (!_channelsRequireFresh && !_deniedChannels.Contains(key))
            {
                if (_deniedChannels.Count < ChannelAdmissionLimit) _deniedChannels.Add(key);
                else { _channelsRequireFresh = true; _deniedChannels.Clear(); _freshChannelGroups.Clear(); }
            }
        });
        if (!ReferenceEquals(Group, group)) return;
        PublishReadChannel(read, null); read.Step(Channels.Clear);
        read.Step(() => _channelsCursor = null); read.Step(Posts.Clear); read.Step(() => _cursor = null);
        read.Value(nameof(HasMore), _hasMore, false, () => _hasMore = false); read.Notify(nameof(HasMoreChannels));
    }
    [RelayCommand] private Task ReloadChannelsAsync() => LoadChannelsAsync(false);
    [RelayCommand] private Task MoreChannelsAsync() => LoadChannelsAsync(true);
    private Task LoadChannelsAsync(bool append)
    {
        var group = Group; var cursor = _channelsCursor; var hasMore = HasMoreChannels;
        var read = CaptureRead(nameof(Group), nameof(Channel));
        read.WatchRows(Groups, () => Groups);
        read.WatchRows(Channels, () => Channels);
        read.WatchRows(Posts, () => Posts);
        return StartRead(read, async (current, client, ct) =>
        {
            if (group is null || append && !hasMore) return;
            try
            {
                if (!append)
                {
                    var fresh = await client.GetAsync<GroupDto>($"api/v1/community/groups/{group.Id:D}", ct);
                    current.Check();
                    if (fresh.Id != group.Id || fresh.Revision <= 0) throw new InvalidDataException(AppText.Get("ui.choose.a.group.and.channel"));
                    SelectFreshReadGroup(current, fresh);
                }
                else
                {
                    var page = await client.GroupChannelsAsync(group.Id, group.Revision, cursor, 20, ct);
                    current.Check(); ValidateChannels(page.Items, group.Id, 20, page.NextCursor, cursor);
                    foreach (var row in page.Items)
                    {
                        current.Check(); var existing = Channels.FirstOrDefault(item => item.Id == row.Id);
                        current.Step(() => { if (existing is null) Channels.Add(row); else Channels[Channels.IndexOf(existing)] = row; });
                        if (Channel?.Id == row.Id) PublishReadChannel(current, row);
                    }
                    current.Step(() => _channelsCursor = page.NextCursor);
                    if (Channel is null) PublishReadChannel(current, Channels.FirstOrDefault());
                    current.Notify(nameof(HasMoreChannels));
                }
                current.Status(AppText.Get("ui.groups.loaded.select.a.group.and.channel.to.read.discussions"));
            }
            catch (Exception error) when (!ReadPublication.IsPresentationFailure(error))
            {
                current.Check();
                if (error is PlatformApiException api && api.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Conflict) DenyReadChannels(current, group);
                throw;
            }
        });
    }
    [RelayCommand] public Task RefreshAsync() => LoadGroupsAsync(false);
    [RelayCommand] private Task MoreGroupsAsync() => LoadGroupsAsync(true);
    private Task LoadGroupsAsync(bool append)
    {
        var query = Query; var cursor = _groupsCursor; var selected = Group;
        var read = append ? CaptureRead(nameof(Query)) : CaptureRead(nameof(Query), nameof(Group), nameof(Channel));
        var selection = CaptureRead(nameof(Group), nameof(Channel)); selection.TargetCurrent = () => read.Current;
        read.WatchRows(Groups, () => Groups);
        read.WatchRows(Channels, () => Channels);
        read.WatchRows(Posts, () => Posts);
        return StartRead(read, async (current, client, ct) =>
        {
            var page = await client.GetAsync<Page<GroupDto>>("api/v1/community/groups?q=" + Uri.EscapeDataString(query) + "&limit=20"
                + (append && cursor is not null ? "&cursor=" + Uri.EscapeDataString(cursor) : ""), ct);
            current.Check(); foreach (var item in page.Items) current.Step(() => AdmitFreshChannels(item));
            if (!append)
            {
                // Destructive Reset owns only the original selection, never a later choice.
                PublishReadGroup(current, null); current.Step(Groups.Clear);
            }
            foreach (var item in page.Items) current.Step(() => ReplaceGroup(item));
            if ((!append || selection.Current) && selected is not null && page.Items.FirstOrDefault(item => item.Id == selected.Id) is { } fresh)
                SelectFreshReadGroup(append ? selection : current, fresh);
            current.Step(() => _groupsCursor = page.NextCursor);
            current.Value(nameof(HasMoreGroups), _hasMoreGroups, _groupsCursor is not null, () => _hasMoreGroups = _groupsCursor is not null);
            current.Status(Groups.Count == 0 ? Aquavelle.UI.Localization.AppText.Get("ui.no.matching.groups.yet.create.one.if.your.account.is.eligible") : Aquavelle.UI.Localization.AppText.Get("ui.groups.loaded.select.a.group.and.channel.to.read.discussions"));
        });
    }
    [RelayCommand] private Task LoadDraftsAsync() => LoadDraftPageAsync(false);
    [RelayCommand] private Task MoreDraftsAsync() => LoadDraftPageAsync(true);
    private Task LoadDraftPageAsync(bool append)
    {
        var cursor = _draftsCursor; var read = CaptureRead();
        read.WatchRows(Drafts, () => Drafts);
        return StartRead(read, async (current, client, ct) =>
        {
            var page = await client.GetAsync<Page<PostDto>>("api/v1/community/posts/drafts?limit=20"
                + (append && cursor is not null ? "&cursor=" + Uri.EscapeDataString(cursor) : ""), ct);
            current.Check(); if (!append) current.Step(Drafts.Clear);
            foreach (var item in page.Items)
            { current.Check(); if (!Drafts.Any(row => row.Id == item.Id)) current.Step(() => Drafts.Add(item)); }
            current.Step(() => _draftsCursor = page.NextCursor);
            current.Value(nameof(HasMoreDrafts), _hasMoreDrafts, _draftsCursor is not null, () => _hasMoreDrafts = _draftsCursor is not null);
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.your.private.server.post.drafts.are.loaded.editing.keeps.their.original.discussion.and"));
        }, true);
    }
    [RelayCommand] private Task EditDraftAsync()
    {
        var draft = SelectedDraft; var selected = Group; var originalBody = PostBody;
        var originalEditor = _communityEditor;
        var read = CaptureRead(nameof(SelectedDraft), nameof(Group), nameof(Channel), nameof(PostBody), nameof(IsReply), nameof(SelectedPost));
        read.TargetCurrent = () => ReferenceEquals(_communityEditor, originalEditor);
        read.WatchRows(Groups, () => Groups);
        read.WatchRows(Channels, () => Channels);
        read.WatchRows(Posts, () => Posts);
        return StartRead(read, async (current, client, ct) =>
        {
        if (!string.IsNullOrWhiteSpace(originalBody)) { current.Status( Aquavelle.UI.Localization.AppText.Get("ui.save.or.explicitly.discard.the.current.post.editor.first")); return; }
        if (draft is null) return;
        GroupDto? loadedGroup = null;
        try
        {
            var group = await client.GetAsync<GroupDto>($"api/v1/community/groups/{draft.GroupId:D}", ct);
            loadedGroup = group;
            current.Check();
            if (group.Id != draft.GroupId || group.Revision <= 0) throw new InvalidDataException(AppText.Get("ui.choose.a.group.and.channel"));
            ValidateChannels(group.Channels, group.Id, 10, group.ChannelsNextCursor, null);
            var channels = group.Channels.ToList(); var cursor = group.ChannelsNextCursor;
            var seenCursors = new HashSet<string>();
            var channel = channels.SingleOrDefault(item => item.Id == draft.ChannelId);
            while (channel is null && cursor is not null)
            {
                if (!seenCursors.Add(cursor)) throw new InvalidDataException(AppText.Get("ui.choose.a.group.and.channel"));
                var page = await client.GroupChannelsAsync(group.Id, group.Revision, cursor, 20, ct);
                current.Check();
                ValidateChannels(page.Items, group.Id, 20, page.NextCursor, cursor);
                foreach (var item in page.Items) { var index = channels.FindIndex(row => row.Id == item.Id); if (index < 0) channels.Add(item); else channels[index] = item; }
                cursor = page.NextCursor; channel = channels.SingleOrDefault(item => item.Id == draft.ChannelId);
            }
            if (channel is null) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.this.draft.s.channel.is.no.longer.available.the.server.draft.has.been"));
            current.Value(nameof(SelectedPost), _selectedPost, (PostDto?)null, () => _selectedPost = null, changed: () => OnSelectedPostChanged(null));
            SelectFreshReadGroup(current, group); current.Rows(Channels, channels, true);
            current.Step(() => _channelsCursor = cursor); current.Notify(nameof(HasMoreChannels)); PublishReadChannel(current, channel);
            current.Step(() => _draft = draft);
            current.Value(nameof(PostBody), _postBody, draft.Body, () => _postBody = draft.Body);
            current.Value(nameof(IsReply), _isReply, draft.ReplyToId is not null, () => _isReply = draft.ReplyToId is not null);
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.this.saved.draft.keeps.its.original.reply.destination.discard.this.editor.before.choosing"));
        }
        catch (Exception error) when (!ReadPublication.IsPresentationFailure(error))
        {
            current.Check();
            if (error is PlatformApiException api && api.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Conflict)
            {
                if (loadedGroup is not null) DenyReadChannels(current, loadedGroup);
                if (selected?.Id == draft.GroupId) DenyReadChannels(current, selected);
            }
            throw;
        }
        }, true);
    }
    [RelayCommand] private Task CreateGroupAsync() => StartCommunityAction(CommunityAction.Group);
    [RelayCommand] private Task PrepareGroupAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var group = Group; var editor = _communityEditor;
        var read = CaptureRead(nameof(Group)); read.TargetCurrent = () => ReferenceEquals(editor, _communityEditor);
        var savedResource = SavedResourceDisplay.CaptureGroup(group, (read.Publication.Profile as ProfileDto)?.Id);
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (group is null) return;
            var action = await client.SendAsync<PreparedActionDto>(HttpMethod.Post, $"api/v1/community/groups/{group.Id:D}/prepare-publication", new RevisionRequest(group.Revision), ct);
            returned = true; current.Step(() => Review.PresentOwned("community", action,
                presentationCurrent: () => IsPresentationAlive && !_communityClosed && !_communityCountersFailed
                    && current.Current && Session.IsContextReady && !Session.IsChangingContext, savedResource: savedResource));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task JoinAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var group = Group; var read = CaptureRead(nameof(Group)); var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (group is null) return;
            await client.SendAsync(HttpMethod.Post, $"api/v1/community/groups/{group.Id:D}/join", null, ct);
            returned = true; current.Status(AppText.Get("ui.membership.requested.refresh.to.see.the.server.granted.role"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task LeaveAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var group = Group; var read = CaptureRead(nameof(Group), nameof(Channel));
        read.WatchRows(Channels, () => Channels); read.WatchRows(Posts, () => Posts);
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (group is null) return;
            await client.SendAsync(HttpMethod.Delete, $"api/v1/community/groups/{group.Id:D}/membership", null, ct);
            returned = true; PublishReadGroup(current, null);
            current.Status(AppText.Get("ui.group.membership.left"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task CreateChannelAsync() => StartCommunityAction(CommunityAction.Channel);
    [RelayCommand] private Task LoadPostsAsync() => LoadPostsPageAsync(false);
    [RelayCommand] private Task MorePostsAsync() => LoadPostsPageAsync(true);
    private Task LoadPostsPageAsync(bool append)
    {
        var group = Group; var channel = Channel; var cursor = _cursor;
        var read = CaptureRead(nameof(Group), nameof(Channel));
        read.WatchRows(Posts, () => Posts);
        return StartRead(read, async (current, client, ct) =>
        {
            if (group is null || channel is null) { current.Status(Aquavelle.UI.Localization.AppText.Get("ui.choose.a.group.and.channel")); return; }
            var page = await client.GetAsync<Page<PostDto>>($"api/v1/community/groups/{group.Id:D}/posts?channelId={channel.Id:D}&limit=20"
                + (append && cursor is not null ? "&cursor=" + Uri.EscapeDataString(cursor) : ""), ct);
            current.Rows(Posts, page.Items, !append); current.Step(() => _cursor = page.NextCursor);
            current.Value(nameof(HasMore), _hasMore, _cursor is not null, () => _hasMore = _cursor is not null);
            current.Status(Posts.Count == 0 ? Aquavelle.UI.Localization.AppText.Get("ui.no.published.discussions.in.this.channel.yet") : Aquavelle.UI.Localization.AppText.Get("ui.discussion.loaded"));
        });
    }
    [RelayCommand] private Task SavePostDraftAsync() => StartCommunityAction(CommunityAction.Post);
    [RelayCommand] private Task PreparePostAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var draft = _draft; var body = PostBody; var group = Group; var channel = Channel;
        var language = locale.Preferences.ContentLanguage; var reply = ReplyDestination;
        var editor = _communityEditor; var input = _postInputRevision;
        var read = CaptureRead(nameof(PostBody), nameof(Group), nameof(Channel), nameof(IsReply), nameof(SelectedPost));
        read.TargetCurrent = () => ReferenceEquals(editor, _communityEditor) && ReferenceEquals(draft, _draft) && input == _postInputRevision;
        var savedResource = SavedResourceDisplay.CapturePost(draft, (read.Publication.Profile as ProfileDto)?.Id);
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (draft is null || draft.Body != NormalizeSubmittedPostBody(body) || draft.GroupId != group?.Id || draft.ChannelId != channel?.Id
                || draft.Language != NormalizeSubmittedPostLanguage(language) || draft.ReplyToId != reply)
            { current.Status(AppText.Get("ui.save.this.exact.draft.before.publication")); return; }
            var action = await client.SendAsync<PreparedActionDto>(HttpMethod.Post, $"api/v1/community/posts/{draft.Id:D}/prepare-publication", new RevisionRequest(draft.Revision), ct);
            returned = true; current.Step(() =>
            {
                // The actual callee retains current -> read.TargetCurrent -> draft beyond this read.
                // Currentness is not proof of ended custody; no unqualified release is invented.
                foreach (var work in _communitySubmissions)
                    if (ReferenceEquals(work.ReturnedValue, draft)) work.PostPublicationBorrowed = true;
                Review.PresentOwned("community", action,
                    presentationCurrent: () => IsPresentationAlive && !_communityClosed && !_communityCountersFailed
                        && current.Current && Session.IsContextReady && !Session.IsChangingContext, savedResource: savedResource);
            });
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    private Guid? ReplyDestination => IsReply ? SelectedPost?.Id ?? _draft?.ReplyToId : null;
    [RelayCommand] private void DiscardPost()
    {
        var previousBorrow = _postSetupBorrow; _postSetupBorrow = new object();
        try { if (IsDisposed) return; ResetCommunityMemory(); PostBody = ""; _draft = null; IsReply = false; SelectedPost = null; }
        finally { _postSetupBorrow = previousBorrow; }
    }
    [RelayCommand] private Task InviteAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var group = Group; var recipient = People.Selected; var role = InvitationRole;
        var read = CaptureRead(nameof(Group), nameof(InvitationRole)); read.Watch(People, nameof(People.Selected));
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (group is null) return;
            var id = recipient?.Id ?? throw new ArgumentException(AppText.Get("ui.search.for.and.select.the.intended.profile.first"));
            await client.SendAsync<InvitationDto>(HttpMethod.Post, $"api/v1/community/groups/{group.Id:D}/invitations", new InvitationInput(id, role), ct);
            returned = true; current.Status(AppText.Get("ui.invitation.sent"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task LoadInvitationsAsync()
    {
        var read = CaptureRead();
        read.WatchRows(Invitations, () => Invitations);
        return StartRead(read, async (current, client, ct) =>
        { var page = await client.GetAsync<Page<InvitationDto>>("api/v1/community/invitations", ct); current.Rows(Invitations, page.Items, true); }, true);
    }
    [RelayCommand] private Task AcceptInvitationAsync() => RespondToInvitationAsync("accept");
    [RelayCommand] private Task DeclineInvitationAsync() => RespondToInvitationAsync("decline");
    private Task RespondToInvitationAsync(string response)
    {
        if (IsDisposed) return Task.CompletedTask;
        var invitation = Invitation; var rows = Invitations;
        var clicked = CaptureRead(nameof(Invitation)); var rowsPublication = CaptureRead();
        rowsPublication.WatchRows(rows, () => Invitations); var returned = false;
        return StartRead(clicked, async (current, client, ct) =>
        {
            if (invitation is null) return;
            await client.SendAsync(HttpMethod.Post, $"api/v1/community/invitations/{invitation.Id:D}/{response}", null, ct);
            returned = true; rowsPublication.Step(() => rows.Remove(invitation));
            if (clicked.Current) clicked.Status(AppText.Get("ui.invitation.response.saved"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task LoadConversationsAsync() => LoadConversationPageAsync(false);
    [RelayCommand] private Task MoreConversationsAsync() => LoadConversationPageAsync(true);
    private Task LoadConversationPageAsync(bool append)
    {
        var hasMore = HasMoreConversations; var profile = Session.CurrentProfile?.Id;
        var cursor = append ? _conversationsCursor : null;
        var limit = append ? Math.Min(20, ConversationWindowLimit - Conversations.Count) : 20;
        var read = CaptureRead();
        read.WatchRows(Conversations, () => Conversations);
        return StartRead(read, async (current, client, ct) =>
        {
        if (append && !hasMore) return;
        var page = await client.GetAsync<Page<ConversationDto>>("api/v1/community/conversations?limit=" + limit
            + (cursor is not null ? "&cursor=" + Uri.EscapeDataString(cursor) : ""), ct);
        current.Check();
        ValidateMessagePage(page.Items, page.NextCursor, cursor, limit);
        if (page.Items.Any(row => row is null || row.ProfileId == Guid.Empty || row.ProfileId == profile
            || string.IsNullOrWhiteSpace(row.DisplayName) || row.DisplayName.Length > 512
            || row.ConsentStatus is not ("granted" or "not-granted")) || page.Items.Select(row => row.ProfileId).Distinct().Count() != page.Items.Length)
            throw InvalidMessagePage();
        var accepted = append ? Conversations.ToDictionary(row => row.ProfileId) : new Dictionary<Guid, ConversationDto>();
        foreach (var row in page.Items) accepted[row.ProfileId] = row;
        if (accepted.Count > ConversationWindowLimit) throw InvalidMessagePage();
        if (!append) current.Step(Conversations.Clear);
        foreach (var row in page.Items)
        {
            current.Check(); var old = Conversations.FirstOrDefault(item => item.ProfileId == row.ProfileId);
            current.Step(() => { if (old is null) Conversations.Add(row); else Conversations[Conversations.IndexOf(old)] = row; });
        }
        current.Step(() => _conversationsCursor = page.NextCursor); current.Notify(nameof(HasMoreConversations));
        current.Status(AppText.Get(page.NextCursor is not null && Conversations.Count == ConversationWindowLimit
            ? "ui.community.window.limit" : "ui.community.conversations.loaded"));
        }, true);
    }
    [RelayCommand] private Task LoadMessagesAsync() => LoadMessagePageAsync(false);
    [RelayCommand] private Task OlderMessagesAsync() => LoadMessagePageAsync(true);
    [RelayCommand] private async Task SelectConversationAsync(ConversationDto? row)
    {
        if (IsDisposed) return;
        if (row is null || IsBusy || !Conversations.Any(item => ReferenceEquals(item, row))) return;
        if (row.ProfileId != Conversation?.ProfileId && (!string.IsNullOrWhiteSpace(MessageBody) || Review.CurrentMessageReview is not null && Review.IsOpen))
        { Status = AppText.Get("ui.community.selection.kept.draft"); return; }
        if (TryPublishConversationInput(row)) await LoadMessagesAsync();
    }
    private Task LoadMessagePageAsync(bool append)
    {
        var peer = Conversation; var hasMore = HasMoreMessages; var profile = Session.CurrentProfile?.Id;
        var cursor = append ? _messagesCursor : null;
        var limit = append ? Math.Min(20, MessageWindowLimit - Messages.Count) : 20;
        var read = CaptureRead(nameof(Conversation));
        read.WatchRows(Messages, () => Messages);
        return StartRead(read, async (current, client, ct) =>
        {
        if (peer is null || append && !hasMore) return;
        var page = await client.GetAsync<Page<MessageDto>>($"api/v1/community/conversations/{peer.ProfileId:D}/messages?limit={limit}"
            + (cursor is not null ? "&cursor=" + Uri.EscapeDataString(cursor) : ""), ct);
        current.Check();
        ValidateMessagePage(page.Items, page.NextCursor, cursor, limit);
        if (profile is not { } actor || page.Items.Any(row => !ValidMessage(row, actor, peer.ProfileId))
            || page.Items.Select(row => row.Id).Distinct().Count() != page.Items.Length) throw InvalidMessagePage();
        var accepted = append ? Messages.ToDictionary(row => row.Id) : new Dictionary<Guid, MessageDto>();
        foreach (var row in page.Items)
        {
            if (accepted.TryGetValue(row.Id, out var old) && !SameMessage(old, row)) throw InvalidMessagePage();
            accepted[row.Id] = accepted.TryGetValue(row.Id, out old) && old.Status == "read" ? row with { Status = "read" } : row;
        }
        if (accepted.Count > MessageWindowLimit) throw InvalidMessagePage();
        if (_contextMessage is { } chosen && !accepted.Values.Any(row => ReferenceEquals(row, chosen)))
            current.Step(() => ContextMessage = null); // Original before publisher retires the exact old Open input.
        current.Rows(Messages, accepted.Values.OrderBy(row => row.CreatedAtUtc).ThenBy(row => row.Id), true);
        current.Step(() => { _messageWindowPeer = peer.ProfileId; _messagesCursor = page.NextCursor; });
        current.Notify(nameof(LoadedMessagePeer)); current.Notify(nameof(HasMoreMessages)); current.Notify(nameof(HasCurrentMessageWindow));
        current.Notify(nameof(ContextMessages));
        current.Status(AppText.Get(page.NextCursor is not null && Messages.Count == MessageWindowLimit
            ? "ui.community.window.limit" : "ui.community.messages.loaded"));
        }, true);
    }
    private bool CurrentMessageActor(Aquavelle.Platform.Client.PlatformClient client, long context, Guid? account, Guid? profile) => IsPresentationAlive
        && Session.IsContextReady && !Session.IsChangingContext && context == Session.ContextVersion && account == Session.Account?.AccountId && profile == Session.CurrentProfile?.Id
        && ReferenceEquals(client, Session.Client) && account is not null && profile is not null;
    private static void ValidateMessagePage<T>(T[]? items, string? nextCursor, string? requestedCursor, int limit)
    {
        if (items is null || items.Length > limit || nextCursor is not null && (items.Length == 0 || nextCursor == requestedCursor
            || nextCursor.Length is 0 or > 128 || nextCursor.Any(value => !char.IsAsciiLetterOrDigit(value) && value is not ('+' or '/' or '='))))
            throw InvalidMessagePage();
    }
    private static bool ValidMessage(MessageDto? row, Guid actor, Guid peer) => row is not null && row.Id != Guid.Empty
        && (row.SenderProfileId == actor && row.RecipientProfileId == peer || row.SenderProfileId == peer && row.RecipientProfileId == actor)
        && !string.IsNullOrWhiteSpace(row.Body) && UnicodeLimits.Fits(row.Body, 5000, 20000)
        && LocaleRules.IsWellFormedLanguageTag(row.Language) && row.CreatedAtUtc != default && (row.Status is "available" or "read")
        && ValidDiscussionContext(row.Context) && ValidProjectShare(row.ProjectShare);
    private static bool SameMessage(MessageDto first, MessageDto second) => first.Id == second.Id && first.SenderProfileId == second.SenderProfileId
        && first.RecipientProfileId == second.RecipientProfileId && first.Body == second.Body && first.Language == second.Language && first.CreatedAtUtc == second.CreatedAtUtc
        && first.Context?.Reference == second.Context?.Reference;
    private static InvalidDataException InvalidMessagePage() => new(AppText.Get("ui.community.invalid.page"));
    [RelayCommand] private Task GrantMessagingConsentAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var conversation = Conversation; var selected = People.Selected;
        var read = CaptureRead(nameof(Conversation));
        if (conversation is null) read.Watch(People, nameof(People.Selected));
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            var sender = conversation?.ProfileId ?? selected?.Id ?? throw new ArgumentException(AppText.Get("ui.search.for.and.select.the.intended.profile.first"));
            await client.SendAsync(HttpMethod.Put, "api/v1/community/message-consents", new MessageConsentInput(sender, true), ct);
            returned = true; current.Status(AppText.Get("ui.messaging.consent.granted.for.this.sender.server.age.and.family"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task PrepareMessageAsync() => StartCommunityAction(CommunityAction.Message);
    [RelayCommand] private Task BlockAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var conversation = Conversation; var selected = People.Selected;
        var read = CaptureRead(nameof(Conversation), nameof(MessageBody));
        if (conversation is null) read.Watch(People, nameof(People.Selected));
        read.WatchRows(Messages, () => Messages); var returned = false; var unconfirmed = false;
        return StartRead(read, async (current, client, ct) =>
        {
            var id = conversation?.ProfileId ?? selected?.Id ?? throw new ArgumentException(AppText.Get("ui.search.for.and.select.the.intended.profile.first"));
            var entered = false;
            try
            {
                entered = true;
                await client.SendAsync(HttpMethod.Post, $"api/v1/community/blocks/{id:D}", null, ct);
            }
            catch (Exception error) when (entered && !ct.IsCancellationRequested && error is HttpRequestException or OperationCanceledException)
            {
                unconfirmed = true;
                current.Status(AppText.Get("ui.profile.block.confirmation.unavailable"));
                return;
            }
            returned = true;
            current.Step(() => ContextMessage = null);
            current.Step(Messages.Clear);
            current.Step(() => { _messagesCursor = null; _messageWindowPeer = null; _messageApproval = null; });
            current.Notify(nameof(LoadedMessagePeer)); current.Notify(nameof(HasMoreMessages)); current.Notify(nameof(HasCurrentMessageWindow));
            current.Notify(nameof(ContextMessages));
            current.Notify(nameof(CanApproveMessage)); current.Step(ApproveMessageCommand.NotifyCanExecuteChanged);
            current.Step(Review.RefreshApprovalAdmission); current.Status(AppText.Get("ui.profile.blocked"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : unconfirmed ? AppText.Get("ui.profile.block.confirmation.unavailable") : null);
    }
    [RelayCommand] private Task ReportPostAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var post = SelectedPost; var reason = ReportReason; var details = ReportDetails;
        var read = CaptureRead(nameof(SelectedPost), nameof(ReportReason), nameof(ReportDetails)); var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (post is null) return;
            var payload = ReportSubmissionRules.Validate(reason, details);
            await client.SendAsync(HttpMethod.Post, $"api/v1/community/posts/{post.Id:D}/report", payload, ct);
            returned = true; current.Status(AppText.Get("ui.post.reported.for.moderation"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task LoadReviewPostsAsync() => LoadReviewPostsPageAsync(false);
    [RelayCommand] private Task MoreReviewPostsAsync() => LoadReviewPostsPageAsync(true);
    private Task LoadReviewPostsPageAsync(bool append)
    {
        if (IsDisposed) return Task.CompletedTask;
        var group = Group; var cursor = append ? _reviewPostsCursor : null;
        var read = CaptureRead(nameof(Group));
        read.TargetCurrent = () => ReferenceEquals(Group, group);
        read.WatchRows(ReviewPosts, () => ReviewPosts);
        return StartRead(read, async (current, client, ct) =>
        {
            if (group is null) return;
            if (group.MembershipRole is not ("owner" or "moderator") || Session.Account?.FamilyPolicy is not { IsMinor: false })
            {
                current.Status(AppText.Get("ui.group.post.reviews.forbidden"));
                return;
            }
            var page = await client.GetGroupReviewPostsAsync(group.Id, cursor, 20, ct);
            current.Check();
            var rows = ReviewPosts;
            if (!append)
            {
                current.Step(rows.Clear);
                current.Value(nameof(SelectedReviewPost), _selectedReviewPost, (PostDto?)null, () => _selectedReviewPost = null);
            }
            foreach (var post in page.Items)
            {
                current.Check();
                var existing = rows.FirstOrDefault(item => item.Id == post.Id);
                current.Step(() =>
                {
                    if (existing is null) rows.Add(post);
                    else rows[rows.IndexOf(existing)] = post;
                });
            }
            current.Step(() => _reviewPostsCursor = page.NextCursor);
            current.Value(nameof(HasMoreReviewPosts), _hasMoreReviewPosts, _reviewPostsCursor is not null, () => _hasMoreReviewPosts = _reviewPostsCursor is not null);
            current.Status(AppText.Get(rows.Count == 0 ? "ui.group.post.reviews.empty" : "ui.group.post.reviews.loaded"));
        }, true);
    }
    [RelayCommand] private Task ReviewGroupPostAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var group = Group; var post = SelectedReviewPost; var decision = PostReviewDecision?.Trim() ?? "";
        var trimmedReason = (PostReviewReason ?? "").Trim();
        var rows = ReviewPosts;
        var read = CaptureRead(nameof(Group), nameof(SelectedReviewPost), nameof(PostReviewDecision), nameof(PostReviewReason));
        read.TargetCurrent = () => ReferenceEquals(Group, group);
        read.WatchRows(rows, () => ReviewPosts);
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (group is null) { current.Status(AppText.Get("ui.group.post.reviews.selection.required")); return; }
            if (group.MembershipRole is not ("owner" or "moderator") || Session.Account?.FamilyPolicy is not { IsMinor: false })
            {
                current.Status(AppText.Get("ui.group.post.reviews.forbidden"));
                return;
            }
            if (post is null || !rows.Any(item => ReferenceEquals(item, post) && item.Revision == post.Revision))
            {
                current.Status(AppText.Get("ui.group.post.reviews.selection.required"));
                return;
            }
            if (decision is not ("approved" or "rejected"))
            {
                current.Status(AppText.Get("ui.group.post.reviews.decision.required"));
                return;
            }
            if (string.IsNullOrWhiteSpace(trimmedReason) || !Aquavelle.Platform.Contracts.UnicodeLimits.Fits(trimmedReason, 2000, 8000))
            {
                current.Status(AppText.Get("ui.group.post.reviews.reason.required"));
                return;
            }
            await client.ReviewGroupPostAsync(group.Id, post.Id, new ModerationInput(decision, trimmedReason, post.Revision), ct);
            returned = true;
            current.Check();
            current.Step(() => rows.Remove(post));
            current.Value(nameof(SelectedReviewPost), _selectedReviewPost, (PostDto?)null, () => _selectedReviewPost = null);
            current.Value(nameof(PostReviewReason), _postReviewReason, "", () => _postReviewReason = "");
            current.Status(AppText.Get("ui.group.post.reviews.recorded"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task MarkReadAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        _notificationPageInput = new(); // Retire any older page before the original acknowledgement callbacks.
        var notification = Notification; var rows = Notifications;
        var clicked = CaptureRead(nameof(Notification)); var rowsPublication = CaptureRead();
        rowsPublication.WatchRows(rows, () => Notifications); var returned = false;
        return StartRead(clicked, async (current, client, ct) =>
        {
            if (notification is null) return;
            await client.SendAsync(HttpMethod.Post, $"api/v1/community/notifications/{notification.Id:D}/read", null, ct);
            returned = true; rowsPublication.Step(() => rows.Remove(notification));
            // There is no source-owned status/selection continuation after this actual row removal.
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    internal override Task BeginStop(PresentationCleanup failures)
    {
        CloseCommunityMemoryInput();
        var own = base.BeginStop(failures);
        failures.Attempt(WatchUpdatesCommand.Cancel);
        failures.Attempt(SharedProjectPreview.Clear);
        return Task.WhenAll(own, People.BeginStop(failures), StopProjectPlaybackIntent());
    }
    public override void Dispose()
    {
        if (_presentationClosed) return;
        _presentationClosed = true; // Close borrowed presentation before any callback can reenter or throw.
        CloseCommunityMemoryInput();
        try { TryRelinquishClosedCommunityInput(out _); }
        catch (Exception error) { CommunityClosedSnapshotFailure ??= error; }
        var cleanup = new PresentationCleanup();
        cleanup.Attempt(() => PropertyChanged -= OnMessageAdmissionChanged);
        cleanup.Attempt(() => Review.PropertyChanged -= OnMessageAdmissionChanged);
        cleanup.Attempt(() => People.PropertyChanged -= OnMessageAdmissionChanged);
        cleanup.Attempt(() => Session.PropertyChanged -= OnMessageAdmissionChanged);
        cleanup.Attempt(() => locale.Changed -= OnMessageLanguageChanged);
        cleanup.Attempt(() => Session.PropertyChanging -= OnCommunityActorChanging);
        cleanup.Attempt(() => Session.PropertyChanged -= OnCommunityActorChanged);
        cleanup.Attempt(() => People.PropertyChanging -= OnCommunityRecipientChanging);
        cleanup.Attempt(() => People.PropertyChanged -= OnCommunityRecipientChanged);
        cleanup.Attempt(WatchUpdatesCommand.Cancel);
        cleanup.Attempt(() => StopProjectPlaybackIntent());
        cleanup.Attempt(SharedProjectPreview.Dispose);
        cleanup.Attempt(People.Dispose);
        cleanup.Attempt(() => base.Dispose());
        cleanup.Attempt(() => OnPropertyChanged(nameof(IsPresentationAlive)));
        cleanup.ThrowIfFailed();
    }
    public override void ClearPrivateContext()
    {
        var previousBorrow = _postSetupBorrow; _postSetupBorrow = new object();
        try
        {
        var parent = _privatePresentationClear;
        RetirePrivatePresentation();
        var input = _privatePresentationInput; _privatePresentationClear = input;
        var failures = new PresentationCleanup();
        try { failures.Attempt(ClearPrivateContextCore); }
        finally
        {
            // Nested mandatory clears stay unavailable through the outer mandatory sequence.
            if (ReferenceEquals(_privatePresentationClear, input))
            {
                _privatePresentationClear = parent;
                if (parent is null) failures.Attempt(() => OnPropertyChanged(nameof(PrivatePresentationInput)));
            }
        }
        failures.ThrowIfFailed();
        }
        finally { _postSetupBorrow = previousBorrow; }
    }
    private void ClearPrivateContextCore()
    {
        var clear = BeginReadRetirement();
        clear.WatchValues(nameof(DiscussionContext), nameof(ContextMessage), nameof(Group), nameof(Channel), nameof(Conversation), nameof(SelectedPost), nameof(SelectedDraft), nameof(SelectedReviewPost), nameof(Invitation), nameof(Notification), nameof(HasMore), nameof(HasMoreGroups), nameof(HasMoreDrafts)); object? clearEditor = null;
        clear.Step(() => StopProjectPlaybackIntent());
        clear.Step(SharedProjectPreview.Clear);
        clear.Step(() => ResetCommunityMemory(actual => clearEditor = actual));
        clear.TargetCurrent = () => clearEditor is not null && ReferenceEquals(clearEditor, _communityEditor);
        clear.Step(() => { _draft = null; _cursor = _groupsCursor = _draftsCursor = _channelsCursor = _reviewPostsCursor = null;
            _conversationsCursor = _messagesCursor = null; _messageWindowPeer = null; _messageApproval = null;
            _notificationPageInput = new(); _notificationWatchInput = new();
            _notificationPageCursor = _notificationNextCursor = null;
            _deniedChannels.Clear(); _freshChannelGroups.Clear(); _channelsRequireFresh = false;
            _channelGeneration++; _conversationGeneration++; });
        clear.Property(nameof(Groups), () => _readGroups = []);
        clear.Property(nameof(Channels), () => _readChannels = []);
        clear.Property(nameof(Posts), () => _readPosts = []);
        clear.Property(nameof(Drafts), () => _readDrafts = []);
        clear.Property(nameof(Invitations), () => _readInvitations = []);
        clear.Property(nameof(Conversations), () => _readConversations = []);
        clear.Property(nameof(Messages), () => _readMessages = []);
        clear.Property(nameof(Notifications), () => _readNotifications = []);
        clear.Property(nameof(ReviewPosts), () => _readReviewPosts = []);
        clear.Value(nameof(Group), _group, (GroupDto?)null, () => _group = null, viewOnly: true);
        clear.Value(nameof(Channel), _channel, (ChannelDto?)null, () => _channel = null, viewOnly: true);
        clear.Value(nameof(Conversation), _conversation, (ConversationDto?)null, () => _conversation = null, viewOnly: true);
        clear.Value(nameof(DiscussionContext), _discussionContext, (PublishedDiscussionContextDto?)null, () => _discussionContext = null);
        clear.Value(nameof(ContextMessage), _contextMessage, (MessageDto?)null, () => _contextMessage = null, viewOnly: true);
        clear.Property(nameof(ProjectDiscussion), () => _projectDiscussionSource = null);
        clear.Property(nameof(ProjectAttachmentChoices), () => { _projectAttachmentChoices = []; _projectSelection = []; });
        clear.Property(nameof(ProjectShareExpiry), () => _projectShareExpiry = "");
        clear.Property(nameof(SharedProject), () => _sharedProject = null);
        clear.Property(nameof(SelectedSharedProjectMedia), () => _selectedSharedProjectMedia = null);
        clear.Step(() => { _discussionInput = new(); _contextMessageInput = new(); _sharedProjectInput = new(); _sharedMediaInput = new(); });
        clear.Notify(nameof(HasProjectDiscussion)); clear.Notify(nameof(HasSharedProject));
        clear.Notify(nameof(ContextMessages)); clear.Notify(nameof(HasDiscussionContext));
        clear.Value(nameof(SelectedPost), _selectedPost, (PostDto?)null, () => _selectedPost = null, changed: () => OnSelectedPostChanged(null), viewOnly: true);
        clear.Value(nameof(SelectedDraft), _selectedDraft, (PostDto?)null, () => _selectedDraft = null, viewOnly: true);
        clear.Value(nameof(SelectedReviewPost), _selectedReviewPost, (PostDto?)null, () => _selectedReviewPost = null, viewOnly: true);
        clear.Value(nameof(PostReviewDecision), _postReviewDecision, "approved", () => _postReviewDecision = "approved");
        clear.Value(nameof(PostReviewReason), _postReviewReason, "", () => _postReviewReason = "");
        clear.Value(nameof(HasMoreReviewPosts), _hasMoreReviewPosts, false, () => _hasMoreReviewPosts = false, viewOnly: true);
        clear.Value(nameof(Invitation), _invitation, (InvitationDto?)null, () => _invitation = null, viewOnly: true);
        clear.Value(nameof(Notification), _notification, (NotificationDto?)null, () => _notification = null, viewOnly: true);
        clear.Value(nameof(PostBody), _postBody, "", () => _postBody = "");
        clear.Value(nameof(MessageBody), _messageBody, "", () => _messageBody = "");
        clear.Value(nameof(GroupName), _groupName, "", () => _groupName = "");
        clear.Value(nameof(GroupDescription), _groupDescription, "", () => _groupDescription = "");
        clear.Value(nameof(ChannelName), _channelName, "", () => _channelName = "");
        clear.Value(nameof(ChannelDescription), _channelDescription, "", () => _channelDescription = "");
        clear.Value(nameof(Query), _query, "", () => _query = "");
        clear.Value(nameof(ReportReason), _reportReason, "", () => _reportReason = "");
        clear.Value(nameof(ReportDetails), _reportDetails, "", () => _reportDetails = "");
        clear.Value(nameof(UpdatesMessage), _updatesMessage, "", () => _updatesMessage = "");
        clear.Value(nameof(Visibility), _visibility, "public", () => _visibility = "public");
        clear.Value(nameof(InvitationRole), _invitationRole, "member", () => _invitationRole = "member");
        clear.Value(nameof(IsReply), _isReply, false, () => _isReply = false);
        clear.Value(nameof(HasMore), _hasMore, false, () => _hasMore = false, viewOnly: true);
        clear.Value(nameof(HasMoreGroups), _hasMoreGroups, false, () => _hasMoreGroups = false, viewOnly: true);
        clear.Value(nameof(HasMoreDrafts), _hasMoreDrafts, false, () => _hasMoreDrafts = false, viewOnly: true);
        clear.Value(nameof(IsWatchingUpdates), _isWatchingUpdates, false, () => _isWatchingUpdates = false);
        clear.Step(People.ClearPrivateContext);
        foreach (var name in new[] { nameof(HasGroup), nameof(CanReviewGroupPosts), nameof(HasMoreChannels), nameof(HasMoreConversations), nameof(HasMoreMessages), nameof(LoadedMessagePeer), nameof(HasCurrentMessageWindow), nameof(HasMoreNotifications), nameof(IsFirstNotificationPage) }) clear.Notify(name);
        clear.Step(NotifyMessageApproval); clear.Step(WatchUpdatesCommand.Cancel); clear.ThrowIfFailed();
    }

    private sealed record MessageApprovalBinding(Guid ActionId, Guid AccountId, Guid ProfileId, long ContextVersion,
        Guid Recipient, string Draft, string Language, string PayloadSha256, PublishedDiscussionContextDto? DiscussionContext, object DiscussionInput, ProjectDiscussionScopeDto? ProjectDiscussion);
}

#pragma warning restore MVVMTK0034

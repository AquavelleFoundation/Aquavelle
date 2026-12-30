// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Aquavelle.Platform.Client;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Recovery;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Features.Content;
using Aquavelle.Platform.Contracts.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

#pragma warning disable MVVMTK0034 // Explicit original-context publications commit guarded backing fields.
namespace Aquavelle.UI.Features.Connected;

/// <summary>Operator queues use explicit Server permissions, never team-role inference.</summary>
public partial class ModerationViewModel : ConnectedFeatureViewModel
{
    private readonly IMediaPlayback playback;
    public ModerationViewModel(CloudSessionViewModel session, IMediaPlayback playback) : base(session)
    {
        this.playback = playback; Ingestion = new(session);
        _proofRows = new(this, new ListingProofCollection()); // Unexposed, never-mutated fallback, not a retired public alias.
        _proofRows.Retire(this, _readListingProof);
        BindProofRows(_readListingProof);
        Session.PropertyChanging += OnReviewActorChanging;
    }
    private string? _cursor;
    private string? _loadedQueue;
    private string? _contributionsCursor;
    private PlaybackIntent? _playbackIntent;
    internal Func<Task> PlaybackCloseBarrier { get; set; } = () => Task.CompletedTask;
    internal Action? PlaybackSelectionChanged { get; set; }
    internal Task StopPlaybackIntent() => _playbackIntent?.Stop() ?? Task.CompletedTask;
    private void StopSelectedPlayback()
    {
        if (_playbackIntent is not { IsStopped: false } intent) return;
        intent.Stop(); PlaybackSelectionChanged?.Invoke();
    }
    private readonly ContributionReadAccess _contributionAccess = new();
    public ModerationQueue[] Queues { get; } = [new("documents", Aquavelle.UI.Localization.AppText.Get("ui.review.queue.documents")), new("discovery", Aquavelle.UI.Localization.AppText.Get("ui.published.discovery.selection")), new("translations", Aquavelle.UI.Localization.AppText.Get("ui.review.queue.translations")),
        new("correction-proposals", Aquavelle.UI.Localization.AppText.Get("ui.knowledge.correction.review.queue")), new("captions", Aquavelle.UI.Localization.AppText.Get("ui.review.queue.captions")), new("reports", Aquavelle.UI.Localization.AppText.Get("ui.review.queue.reports")), new("listings", Aquavelle.UI.Localization.AppText.Get("ui.india.listings")),
        new("places", Aquavelle.UI.Localization.AppText.Get("ui.nature.places")), new("guardian-verifications", Aquavelle.UI.Localization.AppText.Get("ui.guardian.verification"))];
    private ObservableCollection<ModerationRow> _readRows = [];
    public ObservableCollection<ModerationRow> Rows => _readRows;
    private ObservableCollection<PublicationContributionDto> _readSelectedContributions = [];
    public ObservableCollection<PublicationContributionDto> SelectedContributions => _readSelectedContributions;
    [ObservableProperty] private bool _hasMoreContributions;
    private ActionReviewViewModel? _review;
    public ActionReviewViewModel? Review
    {
        get => _review;
        set
        {
            // A foreign Session cannot lend this parent's privacy/admission to its saved review.
            if (value is not null && !ReferenceEquals(value.Session, Session))
                throw new ArgumentException("The review must belong to this moderation Session.", nameof(value));
            if (ReferenceEquals(_review, value)) return;
            var previous = _review; var input = _reviewInputVersion;
            void PublishOriginal()
            {
                // The original shell's target retirement may enter a genuinely later input, including A/B/A.
                if (input != _reviewInputVersion || !ReferenceEquals(previous, _review)) return;
                AdvanceReviewInput(); input = _reviewInputVersion;
                OnPropertyChanging(nameof(Review));
                if (input != _reviewInputVersion || !ReferenceEquals(previous, _review)) return;
                _review = value;
                OnPropertyChanged(nameof(Review));
            }
            // Reuse the actual Main owner only; no Session context transition or borrowed Review disposal.
            var publisher = Session.OriginalPresentationPublisher;
            if (publisher is null) PublishOriginal(); // Standalone/non-UI callers retain their original setter.
            else publisher(PublishOriginal);
        }
    }
    // Presence is only a construction branch under the already retained Moderation parent.
    // The nonnull child still has to pass its exact association and common publication checks.
    internal bool HasAssociatedReview => _review is { } review && ReferenceEquals(review.Session, Session);
    public MediaPreviewViewModel Preview { get; } = new();
    public IngestionReviewViewModel Ingestion { get; }
    [ObservableProperty] private ModerationQueue? _queue;
    private ModerationRow? _selected;
    [ObservableProperty] private GuardianVerificationDetailDto? _guardianDetail;
    private string _decision = "";
    private string _reason = "";
    public ModerationRow? Selected { get => _selected; set => SetReviewSelection(value); }
    public string Decision { get => _decision; set => SetReviewText(ref _decision, value, nameof(Decision)); }
    public string Reason { get => _reason; set => SetReviewText(ref _reason, value, nameof(Reason)); }
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private string _originalSource = "";
    [ObservableProperty] private string _reportedTargetSummary = "";
    public string[] Decisions => Selected?.Decisions ?? [];
    public bool IsGuardian => Selected?.Kind == "guardian-verifications";
    public bool IsCaption => Selected?.Kind == "captions";
    public bool IsTranslation => Selected?.Kind == "translations";
    public bool IsDocument => Selected?.Kind == "discovery";
    public bool IsReport => Selected?.Kind == "reports";
    public string SelectedReportedTargetKind => Selected?.TargetKind ?? "";
    public string SelectedReportedTargetId => Selected?.TargetId is { } id && id != Guid.Empty ? id.ToString("D") : "";
    public bool CanLoadReportedTarget => IsReport && Selected is { TargetId: { } id } && id != Guid.Empty && !string.IsNullOrWhiteSpace(Selected.TargetKind);
    public bool HasReportedTargetSummary => !string.IsNullOrEmpty(ReportedTargetSummary);
    public bool HasReviewDecision => Decisions.Length > 0;
    public bool IsCorrection => Selected?.Kind == "correction-proposals";
    public KnowledgeCorrectionInput? SelectedCorrectionContent => Selected?.Correction is { ContentAvailable: true, Content: { } content } ? content : null;
    public bool HasCorrectionContent => SelectedCorrectionContent is not null;
    public bool HasUnavailableCorrection => IsCorrection && !HasCorrectionContent;
    public bool CanLoadOriginalSource => IsTranslation || IsCorrection && HasCorrectionContent;
    public bool HasDirectReviewDecision => HasReviewDecision && !IsCorrection;
    public bool CanModerate => Session.Account?.Permissions.Contains("platform.moderate", StringComparer.Ordinal) == true;
    public bool CanVerifyFamily => Session.Account?.Permissions.Contains("family.verify", StringComparer.Ordinal) == true;
    private long _reviewSelectionVersion, _reviewInputVersion, _reviewActorRevision;
    private object _reviewScope = new();
    private bool _reviewEpochFailed, _reviewInputClosed, _reviewAdmitted;
    private readonly Dictionary<ListingProofReviewChoice, ProofMembership> _reviewProofMembers = new(ReferenceEqualityComparer.Instance);
    internal ReviewWork? LastReviewWork { get; private set; }
    internal ReviewWork? FirstFailedReviewWork { get; private set; }
    internal Exception? ReviewCaptureFailure { get; private set; }
    internal Exception? LatestReviewCaptureFailure { get; private set; }
    internal Exception? ReviewCapturePresentationFailure { get; private set; }
    internal long ReviewInputVersion => _reviewInputVersion;
    // Latest and FIRST are bounded outcome custody, not a replay journal or context authority.
    internal sealed class ReviewWork(FeaturePublication publication, ModerationReviewRawForm raw, ModerationRow? row, bool correction,
        PlatformClient client, AccountDto account, ProfileDto profile, CancellationToken token, object scope,
        ActionReviewViewModel? review, long actorRevision,
        ObservableCollection<ListingProofReviewChoice> proofRows, object? proofCohort)
    {
        internal FeaturePublication Publication { get; } = publication;
        internal ModerationReviewRawForm Raw { get; } = raw;
        internal ModerationRow? Row { get; } = row;
        internal bool Correction { get; } = correction;
        internal PlatformClient Client { get; } = client;
        internal AccountDto Account { get; } = account;
        internal ProfileDto Profile { get; } = profile;
        internal CancellationToken Token { get; } = token;
        internal object Scope { get; } = scope;
        internal long ActorRevision { get; } = actorRevision;
        internal ObservableCollection<ListingProofReviewChoice> ProofRows { get; } = proofRows;
        internal object? ProofCohort { get; } = proofCohort;
        internal ActionReviewViewModel? Review { get; } = review;
        internal object? Request { get; set; }
        internal string? Path { get; set; }
        internal string? RefusalMessage { get; set; }
        internal Task? ProducerTask { get; set; }
        internal Task? SendTask { get; set; }
        internal object? ReturnedDto { get; set; }
        internal bool ReturnObserved { get; set; }
        internal Exception? FirstFailure { get; private set; }
        internal object? FirstFailureReceiver { get; private set; }
        private readonly List<Exception> _failures = [];
        internal IReadOnlyList<Exception> Failures => _failures.AsReadOnly();
        internal void Fail(object receiver, Exception error)
        {
            FirstFailure ??= error; FirstFailureReceiver ??= receiver;
            if (!_failures.Any(previous => ReferenceEquals(previous, error))) _failures.Add(error);
        }
    }
    private void FailReview(ReviewWork work, object receiver, Exception error)
    { work.Fail(receiver, error); FirstFailedReviewWork ??= work; }
    private void OnReviewActorChanging(object? sender, PropertyChangingEventArgs args)
    {
        if (IsDisposed || args.PropertyName is not (nameof(Session.Account) or nameof(Session.CurrentProfile))) return;
        try { _reviewActorRevision = checked(_reviewActorRevision + 1); }
        catch (Exception error)
        { _reviewEpochFailed = true; ReviewCaptureFailure ??= error; LatestReviewCaptureFailure = error; }
    }
    private void AdvanceReviewInput()
    {
        try { _reviewInputVersion = checked(_reviewInputVersion + 1); }
        catch { _reviewEpochFailed = true; throw; }
    }
    partial void OnGuardianDetailChanging(GuardianVerificationDetailDto? value) => AdvanceReviewInput();
    private void OnListingEligibilityChanging(ListingEligibilityDto? value) => AdvanceReviewInput();
    private bool SetReviewText(ref string field, string value, string name)
    {
        if (field == value) return true;
        var selection = _reviewSelectionVersion; var scope = _reviewScope; var token = ContextToken;
        AdvanceReviewInput(); var input = _reviewInputVersion;
        OnPropertyChanging(name);
        if (input != _reviewInputVersion || selection != _reviewSelectionVersion
            || !ReferenceEquals(scope, _reviewScope) || token != ContextToken) return false;
        field = value; OnPropertyChanged(name);
        return input == _reviewInputVersion && selection == _reviewSelectionVersion
            && ReferenceEquals(scope, _reviewScope) && token == ContextToken;
    }
    private bool SetReviewSelection(ModerationRow? value, ReviewWork? work = null, ReadPublication? read = null)
    {
        if (work is not null && !ReviewInputCurrent(work)) return false;
        read?.Check();
        if (ReferenceEquals(_selected, value)) return true;
        var result = false; var previous = _selected; var input = _reviewInputVersion;
        var actor = _reviewActorRevision; var scope = _reviewScope; var token = ContextToken;
        PublishOriginalProofInput(() =>
        {
            if (!ReferenceEquals(previous, _selected) || input != _reviewInputVersion
                || actor != _reviewActorRevision || !ReferenceEquals(scope, _reviewScope) || token != ContextToken) return;
            result = SetReviewSelectionCore(value, work, read);
        });
        return result;
    }
    private bool SetReviewSelectionCore(ModerationRow? value, ReviewWork? work, ReadPublication? read)
    {
        if (work is not null && !ReviewInputCurrent(work)) return false;
        read?.Check();
        if (ReferenceEquals(_selected, value)) return true;
        var publication = CapturePublication(); var scope = _reviewScope; var token = ContextToken;
        try { _reviewSelectionVersion = checked(_reviewSelectionVersion + 1); }
        catch { _reviewEpochFailed = true; throw; }
        AdvanceReviewInput(); var selection = _reviewSelectionVersion; var input = _reviewInputVersion;
        if (read is null) OnPropertyChanging(nameof(Selected)); else read.Changing(nameof(Selected));
        // A borrowed pre-write callback may select B then A, edit text or invalidate the actor.
        if (!IsCurrentPublication(publication) || read is not null && !read.Current
            || selection != _reviewSelectionVersion || input != _reviewInputVersion
            || !ReferenceEquals(scope, _reviewScope) || token != ContextToken) return false;
        _selected = value;
        bool Current() => IsCurrentPublication(publication) && (read is null || read.Current) && selection == _reviewSelectionVersion && input == _reviewInputVersion
            && ReferenceEquals(scope, _reviewScope) && token == ContextToken && ReferenceEquals(value, _selected);
        bool Publish(Action action, int inputAdvances = 0)
        {
            if (!Current()) return false;
            var before = input; action();
            if (_reviewInputVersion - before != inputAdvances) return false;
            input = _reviewInputVersion; return Current();
        }
        if (!Publish(StopSelectedPlayback) || !Publish(SelectedContributions.Clear)) return false;
        var credits = value is { Kind: "documents" or "discovery" }
            && _contributionAccess.CanRead(ContributionScope(value), value);
        foreach (var credit in credits ? value!.Contributions : [])
            if (!Publish(() => SelectedContributions.Add(DocumentsViewModel.VisibleContribution(credit)))) return false;
        _contributionsCursor = credits ? value!.ContributionsNextCursor : null;
        if (!Publish(() => HasMoreContributions = _contributionsCursor is not null)
            || !Publish(() => Decision = "", _decision == "" ? 0 : 1)
            || !Publish(() => Reason = "", _reason == "" ? 0 : 1)
            || !Publish(() => OriginalSource = "")
            || !Publish(() => ReportedTargetSummary = "")
            // The review owner passes this field by ref to the existing callback-prewrite/context-fenced metadata clear.
            || !Publish(() => ClearReviewMetadata(ref _guardianDetail, nameof(GuardianDetail)), GuardianDetail is null ? 0 : 1)
            // The review owner passes this field by ref to the existing callback-prewrite/context-fenced metadata clear.
            || !Publish(() => ClearReviewMetadata(ref _listingEligibility, nameof(ListingEligibility)), ListingEligibility is null ? 0 : 1)
            || !Publish(ClearSelectedProofRows, 1)
            || !Publish(() => SelectedListingProof = null) || !Publish(Preview.Clear)) return false;
        foreach (var name in new[] { nameof(Decisions), nameof(IsGuardian), nameof(IsCaption), nameof(IsTranslation),
            nameof(IsDocument), nameof(IsListing), nameof(IsReport), nameof(SelectedReportedTargetKind),
            nameof(SelectedReportedTargetId), nameof(CanLoadReportedTarget), nameof(HasReportedTargetSummary),
            nameof(HasReviewDecision), nameof(IsCorrection),
            nameof(SelectedCorrectionContent), nameof(HasCorrectionContent), nameof(HasUnavailableCorrection),
            nameof(HasDirectReviewDecision), nameof(CanLoadOriginalSource), nameof(Selected) })
            if (!Publish(() => OnPropertyChanged(name))) return false;
        return Current();
    }
    private bool ClearReviewMetadata<T>(ref T? field, string name) where T : class
    {
        if (field is null) return true;
        var selection = _reviewSelectionVersion; var scope = _reviewScope; var token = ContextToken;
        AdvanceReviewInput(); var input = _reviewInputVersion;
        OnPropertyChanging(name);
        // A generated setter cannot cancel its backing write after a callback.
        // Automatic reset owns this one clear and must preserve callback-published metadata.
        if (selection != _reviewSelectionVersion || input != _reviewInputVersion
            || !ReferenceEquals(scope, _reviewScope) || token != ContextToken) return false;
        field = null; OnPropertyChanged(name);
        return selection == _reviewSelectionVersion && input == _reviewInputVersion
            && ReferenceEquals(scope, _reviewScope) && token == ContextToken;
    }
    private void OnReviewProofCollectionChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, ListingProof)) return;
        AdvanceReviewInput();
        if (_ownedProofCollectionChange is { AcceptNextCollection: true } original)
        {
            original.AcceptNextCollection = false;
            // A real Accepted/input attempt inside an earlier BCL property callback is
            // not this one owned collection notice; do not acknowledge it away.
            if (_reviewInputVersion - original.Input == 1) original.Input = _reviewInputVersion;
        }
        ReconcileProofMembership();
    }
    private ModerationReviewRawForm CaptureReviewRaw()
    {
        if (_reviewEpochFailed || _reviewInputClosed) throw new InvalidOperationException(AppText.Get("retry"));
        if (ListingProof.Any(choice => choice.IsAcceptedInputEntered))
            throw new InvalidOperationException("An original proof input is still publishing.");
        var row = _selected; var proposal = row?.Correction;
        return new(row?.Id, row?.Kind, row?.Revision, _decision, _reason, row?.Decisions ?? [],
            ListingProof.Select(choice => new ModerationProofRawFact(choice.Evidence.Id, choice.Evidence.MediaId,
                choice.Evidence.Kind, choice.Evidence.Description, choice.Evidence.ObservedAtUtc, choice.Evidence.ExpiresAtUtc, choice.Accepted)),
            GuardianDetail?.Verification.Id, ListingEligibility?.ListingId, ListingEligibility?.ListingRevision,
            ListingEligibility?.PolicyId, ListingEligibility?.PolicyVersion, proposal?.Id, proposal?.Revision,
            proposal?.PayloadSha256, proposal is { ContentAvailable: true, Content: not null }, Session.Account?.AccountId,
            Session.CurrentProfile?.Id, Session.ConfiguredGateway, Session.ContextVersion, _reviewSelectionVersion, _reviewInputVersion);
    }
    private bool ReviewContextCurrent(ReviewWork work) => !IsDisposed && !_reviewEpochFailed
        && ReferenceEquals(work.Scope, _reviewScope) && ReferenceEquals(work.Client, Session.Client)
        && ReferenceEquals(work.Account, Session.Account) && ReferenceEquals(work.Profile, Session.CurrentProfile)
        && work.Token == ContextToken && work.Raw.ContextVersion == Session.ContextVersion
        && work.Raw.Gateway == Session.ConfiguredGateway && work.ActorRevision == _reviewActorRevision
        && Session.IsSignedIn && Session.IsContextReady && !Session.IsChangingContext;
    private bool ReviewInputCurrent(ReviewWork work) => ReviewContextCurrent(work)
        && work.Raw.SelectionVersion == _reviewSelectionVersion && work.Raw.InputVersion == _reviewInputVersion
        && ReferenceEquals(work.Row, _selected) && IsCurrentProofRows(work.ProofRows, work.ProofCohort);
    private void RequireReviewContext(ReviewWork work)
    {
        work.Token.ThrowIfCancellationRequested();
        if (!ReviewContextCurrent(work)) throw new InvalidOperationException(AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"));
    }
    private Task StartOriginalReview(bool correction)
    {
        if (IsDisposed || IsBusy || _reviewAdmitted || _reviewInputClosed) return Task.CompletedTask;
        var publication = CapturePublication();
        var originalScope = _reviewScope; var originalActor = _reviewActorRevision;
        bool CurrentEntry() => IsCurrentPublication(publication) && !_reviewEpochFailed && !_reviewInputClosed
            && originalActor == _reviewActorRevision && ReferenceEquals(originalScope, _reviewScope);
        if (Session.IsChangingContext || !Session.IsContextReady)
        { TryPublishStatus(publication, AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"), CurrentEntry); return Task.CompletedTask; }
        if (Session.Client is not { } client)
        { TryPublishStatus(publication, AppText.Get("ui.configure.a.gateway.in.profile.local.projects.remain.available"), CurrentEntry); return Task.CompletedTask; }
        if (!Session.IsSignedIn || Session.Account is not { } account || Session.CurrentProfile is not { } profile)
        { TryPublishStatus(publication, AppText.Get("ui.sign.in.and.select.a.profile.for.this.action"), CurrentEntry); return Task.CompletedTask; }
        ModerationReviewRawForm raw;
        ObservableCollection<ListingProofReviewChoice> proofRows; object? proofCohort;
        try { (proofRows, proofCohort) = CaptureProofRows(); raw = CaptureReviewRaw(); }
        catch (Exception error)
        {
            ReviewCaptureFailure ??= error; LatestReviewCaptureFailure = error;
            try { TryPublishStatus(publication, AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), CurrentEntry); }
            catch (Exception presentation)
            {
                ReviewCapturePresentationFailure = presentation;
                throw new AggregateException(error, presentation);
            }
            return Task.CompletedTask; // Refusal: no admitted producer or transport.
        }
        if (!CurrentEntry()) return Task.CompletedTask;
        var work = new ReviewWork(publication, raw, _selected, correction, client, account, profile, ContextToken, _reviewScope, Review, originalActor, proofRows, proofCohort);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try { return AdmitOperation(() =>
        {
            _reviewAdmitted = true; LastReviewWork = work;
            var actual = OriginalReviewCoreAsync(work, entered.Task);
            work.ProducerTask = actual; // Direct original full task, before any borrowed publication.
            return actual;
        }, () => TryPublishStatus(publication, AppText.Get("retry"), CurrentEntry)); }
        finally { entered.TrySetResult(); }
    }
    private async Task OriginalReviewCoreAsync(ReviewWork work, Task entered)
    {
        await entered;
        var opening = false; Exception? unhandled = null;
        try
        {
            FreezeReviewRequest(work); // Parsed request is frozen before borrowed busy publication too.
            opening = true;
            var busyEntered = TryEnterBusy(work.Publication, () => ReviewContextCurrent(work));
            opening = false; RequireReviewContext(work);
            if (!busyEntered) return;
            if (work.Request is null)
            { if (work.RefusalMessage is { } message && ReviewInputCurrent(work)) TryPublishStatus(work.Publication, message, () => ReviewInputCurrent(work)); return; }
            if (work.Correction) await PrepareOriginalCorrectionAsync(work);
            else await SubmitOriginalReviewAsync(work);
        }
        catch (Exception error)
        {
            FailReview(work, this, error); // FIRST precedes borrowed status/reset callbacks.
            if (opening) unhandled = error;
            else if (ReviewInputCurrent(work) && !work.Token.IsCancellationRequested)
            {
                try
                {
                    TryPublishStatus(work.Publication, work.ReturnObserved && !work.Correction
                        ? AppText.Get("ui.review.recorded.by.the.server.refresh.to.see.the.current")
                        : error is PlatformApiException api ? api.Problem.Detail ?? api.Problem.Title
                        : error is ArgumentException or InvalidDataException or NotSupportedException ? error.Message
                        : AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), () => ReviewInputCurrent(work));
                }
                catch (Exception publication) { FailReview(work, this, publication); unhandled = publication; }
            }
        }
        finally
        {
            _reviewAdmitted = false;
            if (!IsDisposed && work.Token == ContextToken)
            {
                try { ReleaseBusy(work.Publication); }
                catch (Exception cleanup) { FailReview(work, this, cleanup); unhandled = unhandled is null ? cleanup : new AggregateException(unhandled, cleanup); }
            }
            if (unhandled is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(unhandled).Throw();
        }
    }
    private void FreezeReviewRequest(ReviewWork work)
    {
        var raw = work.Raw;
        if (work.Correction)
        {
            if (!CanModerate || work.Row is not { Kind: "correction-proposals", Correction: { Status: "proposed" } } || work.Review is null) return;
            if (raw.Decision == "accepted" && !raw.CorrectionContentAvailable)
            { work.RefusalMessage = AppText.Get("ui.knowledge.correction.content.withheld"); return; }
            if (!raw.Decisions.Contains(raw.Decision, StringComparer.Ordinal) || string.IsNullOrWhiteSpace(raw.Reason) || !UnicodeLimits.Fits(raw.Reason, 2000, 8000))
                throw new ArgumentException(AppText.Get("ui.knowledge.correction.review.reason"));
            work.Request = new KnowledgeCorrectionReviewInput(raw.CorrectionRevision!.Value, raw.CorrectionPayloadSha256!, raw.Decision!, raw.Reason);
            work.Path = $"api/v1/content/correction-proposals/{raw.CorrectionId:D}/prepare-review"; return;
        }
        if (raw.Kind == "correction-proposals") return;
        if (work.Row is null || !raw.Decisions.Contains(raw.Decision, StringComparer.Ordinal))
            throw new ArgumentException(AppText.Get("ui.choose.an.allowed.decision.for.the.selected.record"));
        if (string.IsNullOrWhiteSpace(raw.Reason) || !UnicodeLimits.Fits(raw.Reason, 2000, 8000))
            throw new ArgumentException(AppText.Get("ui.record.a.review.reason.within.the.character.and.byte.limit"));
        var area = raw.Kind == "guardian-verifications" ? "identity" : raw.Kind is "places" or "listings" ? "app-services" : "content";
        work.Path = $"api/v1/{area}/moderation/{raw.Kind}/{raw.RowId:D}/review";
        if (raw.Kind == "guardian-verifications")
        {
            if (!CanVerifyFamily || raw.GuardianVerificationId != raw.RowId)
                throw new ArgumentException(AppText.Get("ui.load.the.current.restricted.guardian.detail.before.reviewing.it"));
            work.Request = new GuardianVerificationReviewInput(raw.Decision!, raw.Reason);
        }
        else if (raw.Kind == "listings")
        {
            if (!CanModerate || raw.ListingId != raw.RowId || raw.ListingRevision != raw.Revision)
                throw new ArgumentException(AppText.Get("ui.market.proof.load.review.first"));
            work.Request = new ListingEligibilityReviewInput(raw.Revision!.Value, raw.Decision!, raw.Reason,
                raw.PolicyId ?? "", raw.PolicyVersion ?? "", raw.Proof.Where(proof => proof.Accepted).Select(proof => proof.Id).ToArray());
        }
        else { if (CanModerate) work.Request = new ModerationInput(raw.Decision!, raw.Reason, raw.Revision!.Value); }
    }
    private async Task PrepareOriginalCorrectionAsync(ReviewWork work)
    {
        var raw = work.Raw; var review = work.Review!;
        if (!CanModerate) return;
        RequireReviewContext(work);
        PreparedActionDto preparation;
        try
        {
            var actual = work.Client.PrepareKnowledgeCorrectionReviewAsync(raw.CorrectionId!.Value, (KnowledgeCorrectionReviewInput)work.Request!, work.Token);
            work.SendTask = actual; preparation = await actual;
            work.ReturnedDto = preparation; work.ReturnObserved = true;
        }
        catch (Exception error) { FailReview(work, work.Client, error); throw; }
        work.Token.ThrowIfCancellationRequested();
        if (!ReviewInputCurrent(work) || !ReferenceEquals(Review, review)) return;
        if (preparation.CapabilityId != "content.knowledge.correction.review" || preparation.ResourceId != raw.CorrectionId
            || preparation.ResourceRevision != raw.CorrectionRevision)
            throw new InvalidDataException(AppText.Get("ui.knowledge.correction.review.mismatch"));
        // The exact original caller stays required inside the review publication and
        // each approval/journal/send admission, independently of its Busy producer.
        _ = review.PresentOwned("content", preparation, presentationCurrent: () =>
            !_reviewInputClosed && CanModerate && ReviewInputCurrent(work) && ReferenceEquals(Review, review));
    }
    private async Task SubmitOriginalReviewAsync(ReviewWork work)
    {
        var raw = work.Raw;
        if (raw.Kind == "guardian-verifications" ? !CanVerifyFamily : !CanModerate) return;
        RequireReviewContext(work);
        try
        {
            if (work.Path is not { } path) throw new InvalidOperationException(AppText.Get("retry"));
            if (raw.Kind == "guardian-verifications")
            {
                var actual = work.Client.SendAsync<GuardianVerificationDto>(HttpMethod.Post, path, work.Request, work.Token);
                work.SendTask = actual; work.ReturnedDto = await actual; work.ReturnObserved = true;
            }
            else
            {
                work.SendTask = work.Client.SendAsync(HttpMethod.Post, path, work.Request, work.Token);
                await work.SendTask; work.ReturnObserved = true; // Original no-result Send, never a fabricated DTO.
            }
        }
        catch (Exception error) { FailReview(work, work.Client, error); throw; }
        work.Token.ThrowIfCancellationRequested();
        if (!ReviewInputCurrent(work)) return;
        for (var i = 0; i < Rows.Count; i++)
            if (ReferenceEquals(Rows[i], work.Row)) { Rows.RemoveAt(i); break; }
        if (SetReviewSelection(null, work) && ReviewContextCurrent(work))
            TryPublishStatus(work.Publication, AppText.Get("ui.review.recorded.by.the.server.refresh.to.see.the.current"), () => ReviewContextCurrent(work));
    }
    [RelayCommand] private Task RefreshAsync() => LoadAsync(false);
    [RelayCommand] private Task MoreAsync() => LoadAsync(true);
    private Task LoadAsync(bool append)
    {
        var queue = Queue; var cursor = _cursor; var loadedQueue = _loadedQueue;
        var read = append ? CaptureRead(nameof(Queue)) : CaptureRead(nameof(Queue), nameof(Selected));
        var selection = CaptureRead(nameof(Selected)); selection.TargetCurrent = () => read.Current;
        read.WatchRows(Rows, () => Rows);
        read.WatchRows(SelectedContributions, () => SelectedContributions);
        read.WatchRows(ListingProof, () => ListingProof);
        return StartRead(read, async (current, client, ct) =>
        {
        if (queue is null) { current.Status(Aquavelle.UI.Localization.AppText.Get("ui.choose.the.review.queue")); return; }
        if (queue.Id == "guardian-verifications" ? !CanVerifyFamily : !CanModerate)
        { current.Status(Aquavelle.UI.Localization.AppText.Get("ui.this.account.has.no.server.issued.permission.for.this.operator")); return; }
        read.TargetCurrent = () => queue.Id == "guardian-verifications" ? CanVerifyFamily : CanModerate;
        if (append && loadedQueue != queue.Id) { current.Status(Aquavelle.UI.Localization.AppText.Get("ui.refresh.the.newly.selected.queue.first")); return; }
        var area = queue.Id == "guardian-verifications" ? "identity" : queue.Id is "places" or "listings" ? "app-services" : "content";
        var path = $"api/v1/{area}/moderation/{queue.Id}?limit=20" + (append && cursor is not null ? "&cursor=" + Uri.EscapeDataString(cursor) : "");
        ModerationRow[] rows; string? next;
        switch (queue.Id)
        {
            case "documents":
            case "discovery":
                var documents = await client.GetAsync<Page<ContentDocumentDto>>(path, ct); next = documents.NextCursor;
                rows = documents.Items.Select(item => new ModerationRow(item.Id, queue.Id, item.Revision, item.Title,
                    item.Body + "\n\n" + string.Join("\n", item.Sources.Select(source => $"{source.Title} · {source.Author} · {source.Url} · {source.License} · {source.CorrectionStatus}")), item.Status, queue.Id == "documents" ? ["approved", "rejected", "withdrawn"] : [], IsDiscoverySelected: item.IsDiscoverySelected) { Contributions = item.Contributions, ContributionsNextCursor = item.ContributionsNextCursor }).ToArray(); break;
            case "correction-proposals":
                var corrections = await client.GetAsync<Page<KnowledgeCorrectionProposalDto>>(path, ct); next = corrections.NextCursor;
                rows = corrections.Items.Select(item =>
                {
                    var content = item.ContentAvailable ? item.Content : null;
                    return new ModerationRow(item.Id, queue.Id, item.Revision, content?.Title ?? Aquavelle.UI.Localization.AppText.Get("ui.knowledge.correction.mine"),
                        content is null ? "" : content.Summary + "\n\n" + content.Body, item.Status,
                        item.Status == "proposed" ? content is null ? ["rejected"] : ["accepted", "rejected"] : [],
                        DocumentId: item.DocumentId, SourceRevision: item.BaseRevision, Correction: item);
                }).ToArray(); break;
            case "translations":
                var translations = await client.GetAsync<Page<TranslationReviewDto>>(path, ct); next = translations.NextCursor;
                rows = translations.Items.Select(item => new ModerationRow(item.Id, queue.Id, item.Revision, item.Title + " · " + item.Language,
                    Aquavelle.UI.Localization.AppText.Format("ui.source.revision.0.1.2", item.SourceRevision, item.Summary, item.Body), item.Status, ["approved", "rejected"], DocumentId: item.DocumentId, SourceRevision: item.SourceRevision)).ToArray(); break;
            case "captions":
                var captions = await client.GetAsync<Page<CaptionReviewDto>>(path, ct); next = captions.NextCursor;
                rows = captions.Items.Select(item => new ModerationRow(item.Id, queue.Id, item.Revision, Aquavelle.UI.Localization.AppText.Get("ui.caption") + item.Language,
                    Aquavelle.UI.Localization.AppText.Format("ui.source.revision.0.1.2.515253da", item.SourceRevision, item.Quality, item.Transcript), item.Status, ["approved", "rejected"], item.MediaId, SourceRevision: item.SourceRevision)).ToArray(); break;
            case "reports":
                var reports = await client.GetAsync<Page<ReportDto>>(path, ct); next = reports.NextCursor;
                rows = reports.Items.Select(item => new ModerationRow(item.Id, queue.Id, item.Revision, item.TargetKind + Aquavelle.UI.Localization.AppText.Get("ui.report"), item.Reason + "\n" + item.Details,
                    item.Status, ["dismissed", "withdrawn", "restricted"]) { TargetKind = item.TargetKind, TargetId = item.TargetId }).ToArray(); break;
            case "listings":
                var listings = await client.GetAsync<Page<ListingDto>>(path, ct); next = listings.NextCursor;
                rows = listings.Items.Select(item => new ModerationRow(item.Id, queue.Id, item.Revision, item.Title, item.Description + "\n" + item.Region + " · " + item.Currency,
                    item.Status, ["approved", "evidence-required", "prohibited", "rejected", "restricted"])).ToArray(); break;
            case "places":
                var places = await client.GetAsync<Page<PlaceDto>>(path, ct); next = places.NextCursor;
                rows = places.Items.Select(item => new ModerationRow(item.Id, queue.Id, item.Revision, item.Name,
                    $"{item.Description}\n{item.WildlifePolicy}\n{item.Accessibility}\n{item.VisitorGuidance}\n" + string.Join("\n", item.Evidence.Select(evidence => Aquavelle.UI.Localization.AppText.Format("ui.0.1.2.3.observed.4.expires.5", evidence.Criterion, evidence.Description, evidence.SourceUrl, evidence.License, Aquavelle.UI.Localization.AppText.Value(evidence.ObservedAtUtc, "u"), Aquavelle.UI.Localization.AppText.Value(evidence.ExpiresAtUtc, "u")))),
                    item.Status, ["approved", "rejected", "restricted"])).ToArray(); break;
            case "guardian-verifications":
                var guardians = await client.GetAsync<Page<GuardianVerificationDto>>(path, ct); next = guardians.NextCursor;
                rows = guardians.Items.Select(item => new ModerationRow(item.Id, queue.Id, 0, Aquavelle.UI.Localization.AppText.Get("ui.guardian.verification.05de8bf5") + item.Method,
                    Aquavelle.UI.Localization.AppText.Format("ui.submitted.0.1", Aquavelle.UI.Localization.AppText.Value(item.SubmittedAtUtc, "u"), item.Reason), item.State, ["approved", "rejected"])).ToArray(); break;
            default: throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.this.review.queue.is.unsupported"));
        }
        current.Check();
        if (!append) { current.Step(() => SetReviewSelection(null, read: current)); current.Step(Rows.Clear); }
        foreach (var row in rows)
        {
            current.Check(); if (row.Kind is "documents" or "discovery") current.Step(() => _contributionAccess.AcceptFresh(ContributionScope(row), row));
            var existing = Rows.FirstOrDefault(item => item.Id == row.Id);
            if (existing is null) current.Step(() => Rows.Add(row));
            else if (queue.Id is "correction-proposals" or "documents" or "discovery")
            {
                var wasSelected = ReferenceEquals(Selected, existing) && selection.Current;
                current.Step(() => Rows[Rows.IndexOf(existing)] = row);
                if (wasSelected && selection.Current) selection.Step(() => SetReviewSelection(row, read: selection));
            }
        }
        current.Step(() => { _loadedQueue = queue.Id; _cursor = next; });
        current.Value(nameof(HasMore), _hasMore, next is not null, () => _hasMore = next is not null);
        current.Notify(nameof(CanModerate)); current.Notify(nameof(CanVerifyFamily));
        current.Status(Aquavelle.UI.Localization.AppText.Get("ui.operator.records.loaded.read.the.evidence.and.record.a.reason"));
        }, true);
    }
    private static ContributionReadScope ContributionScope(ModerationRow row) => new(row.Id, row.Revision, row.Kind == "documents");
    [RelayCommand] private Task MoreContributionsAsync()
    {
        var selected = Selected; var requestedCursor = _contributionsCursor; var read = CaptureRead(nameof(Selected), nameof(Queue));
        read.TargetCurrent = () => CanModerate;
        read.WatchRows(SelectedContributions, () => SelectedContributions);
        return StartRead(read, async (current, client, ct) =>
        {
        if (selected is not { Kind: "documents" or "discovery" } row || requestedCursor is not { } cursor) return;
        var scope = ContributionScope(row);
        Page<PublicationContributionDto> page;
        try
        {
            page = row.Kind == "documents"
                ? await client.GetModerationPublicationContributionsAsync(row.Id, row.Revision, cursor, 10, ct)
                : await client.GetPublicationContributionsAsync(row.Id, row.Revision, cursor, 10, false, ct);
        }
        catch (Aquavelle.Platform.Client.PlatformApiException error) when (error.StatusCode is System.Net.HttpStatusCode.Conflict or System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized)
        {
            current.Check(); current.Step(() => _contributionAccess.Deny(scope)); current.Step(SelectedContributions.Clear);
            current.Step(() => _contributionsCursor = null);
            current.Value(nameof(HasMoreContributions), _hasMoreContributions, false, () => _hasMoreContributions = false);
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.knowledge.contribution.reload"));
            return;
        }
        current.Check(); if (_contributionsCursor != cursor) return;
        if (page.Items.Any(credit => row.Contributions.Any(previous => previous.AppliedRevision == credit.AppliedRevision && previous != DocumentsViewModel.VisibleContribution(credit))))
            current.Step(() => _contributionAccess.Deny(scope));
        foreach (var credit in page.Items)
        {
            current.Check(); var safeCredit = DocumentsViewModel.VisibleContribution(credit);
            var existing = SelectedContributions.FirstOrDefault(item => item.AppliedRevision == credit.AppliedRevision);
            current.Step(() => { if (existing is null) SelectedContributions.Add(safeCredit);
                else SelectedContributions[SelectedContributions.IndexOf(existing)] = safeCredit; });
        }
        current.Step(() => _contributionsCursor = page.NextCursor);
        current.Value(nameof(HasMoreContributions), _hasMoreContributions, _contributionsCursor is not null, () => _hasMoreContributions = _contributionsCursor is not null);
        }, true);
    }
    [RelayCommand] private Task LoadGuardianDetailAsync()
    {
        var selected = Selected; var read = CaptureRead(nameof(Selected)); read.TargetCurrent = () => CanVerifyFamily;
        read.WatchRows(Rows, () => Rows);
        return StartRead(read, async (current, client, ct) =>
        {
            if (selected is not { Kind: "guardian-verifications" } row) return;
            var detail = await client.GetAsync<GuardianVerificationDetailDto>($"api/v1/identity/moderation/guardian-verifications/{row.Id:D}", ct);
            current.Value(nameof(GuardianDetail), _guardianDetail, detail, () => _guardianDetail = detail, changing: () => OnGuardianDetailChanging(detail));
        }, true);
    }
    [RelayCommand] private Task LoadOriginalSourceAsync()
    {
        var selected = Selected; var available = HasCorrectionContent; var read = CaptureRead(nameof(Selected)); read.TargetCurrent = () => CanModerate;
        read.WatchRows(Rows, () => Rows);
        return StartRead(read, async (current, client, ct) =>
        {
            if (selected is not { DocumentId: { } id } row || row.Kind == "correction-proposals" && !available) return;
            var source = await client.GetAsync<ContentDocumentDto>($"api/v1/content/documents/{id:D}", ct);
            var text = Aquavelle.UI.Localization.AppText.Format("ui.original.source.revision.0.1.2.3", source.Revision, source.Title, source.Summary, source.Body);
            current.Value(nameof(OriginalSource), _originalSource, text, () => _originalSource = text);
            if (source.Revision != row.SourceRevision) current.Status(Aquavelle.UI.Localization.AppText.Get("ui.the.original.source.has.changed.refresh.this.queue.before.accepting"));
        }, true);
    }
    partial void OnReportedTargetSummaryChanged(string value) => OnPropertyChanged(nameof(HasReportedTargetSummary));
    [RelayCommand] private Task LoadReportedTargetAsync()
    {
        var selected = Selected; var read = CaptureRead(nameof(Selected)); read.TargetCurrent = () => CanModerate;
        read.WatchRows(Rows, () => Rows);
        return StartRead(read, async (current, client, ct) =>
        {
            if (selected is not { Kind: "reports", TargetId: { } targetId } || targetId == Guid.Empty) return;
            try
            {
                string summary;
                switch (selected.TargetKind)
                {
                    case "document":
                        var doc = await client.GetAsync<ContentDocumentDto>($"api/v1/content/documents/{targetId:D}", ct);
                        summary = AppText.Format("ui.moderation.report.target.document", doc.Revision, doc.Status, doc.Title, doc.Body);
                        break;
                    case "listing":
                        var listing = await client.GetAsync<ListingDto>($"api/v1/app-services/listings/{targetId:D}", ct);
                        summary = AppText.Format("ui.moderation.report.target.listing", listing.Revision, listing.Status, listing.Eligibility, listing.Title, listing.Description);
                        break;
                    case "place":
                        var place = await client.GetAsync<PlaceDto>($"api/v1/app-services/places/{targetId:D}", ct);
                        summary = AppText.Format("ui.moderation.report.target.place", place.Revision, place.Status, place.CurationStatus, place.Name, place.Description);
                        break;
                    case "post":
                        var postMessage = AppText.Format("ui.moderation.report.target.post.unavailable", targetId.ToString("D"));
                        current.Check();
                        current.Value(nameof(ReportedTargetSummary), _reportedTargetSummary, postMessage, () => _reportedTargetSummary = postMessage);
                        current.Notify(nameof(HasReportedTargetSummary));
                        current.Status(postMessage);
                        return;
                    default:
                        var unavailableMessage = AppText.Format("ui.moderation.report.target.unavailable", selected.TargetKind ?? "");
                        current.Check();
                        current.Value(nameof(ReportedTargetSummary), _reportedTargetSummary, unavailableMessage, () => _reportedTargetSummary = unavailableMessage);
                        current.Notify(nameof(HasReportedTargetSummary));
                        current.Status(unavailableMessage);
                        return;
                }
                current.Check();
                current.Value(nameof(ReportedTargetSummary), _reportedTargetSummary, summary, () => _reportedTargetSummary = summary);
                current.Notify(nameof(HasReportedTargetSummary));
                current.Status(AppText.Get("ui.moderation.report.target.loaded"));
            }
            catch (PlatformApiException error) when (error.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden)
            {
                current.Check();
                var unavailable = AppText.Format("ui.moderation.report.target.unavailable", ((int)error.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture));
                current.Value(nameof(ReportedTargetSummary), _reportedTargetSummary, unavailable, () => _reportedTargetSummary = unavailable);
                current.Notify(nameof(HasReportedTargetSummary));
                current.Status(unavailable);
            }
        }, true);
    }
    // These facts belong to one actual grant/selection invocation, not a replay authority.
    internal sealed class ReviewerRequestOperation(string kind, ModerationRow? row)
    {
        internal string Kind { get; } = kind;
        internal ModerationRow? Row { get; } = row;
        internal Task? OriginalRequestTask { get; set; }
        internal Task? ActualPostTask { get; set; }
        internal Task? ActualCloseTask { get; set; }
        internal Task? ActualOpenTask { get; set; }
        internal MediaDto? ActualReturnedMedia { get; set; }
        internal bool ResponseReturned { get; set; }
    }
    internal ReviewerRequestOperation? LastReviewerRequest { get; private set; }
    [RelayCommand] private Task PreviewCaptionAsync()
    {
        if (IsDisposed || IsBusy || Selected is not { Kind: "captions" } row || !CanModerate) return Task.CompletedTask;
        if (_playbackIntent is { Completion.IsCompletedSuccessfully: false } previous) return previous.Completion;
        var read = CaptureRead(nameof(Selected), nameof(Queue)); var close = PlaybackCloseBarrier;
        read.WatchRows(Rows, () => Rows);
        var intent = _playbackIntent = new PlaybackIntent(read.Publication.Token);
        read.TargetCurrent = () => intent.IsCurrent && ReferenceEquals(_playbackIntent, intent) && CanModerate;
        var work = new ReviewerRequestOperation("caption", row); LastReviewerRequest = work;
        var original = intent.Start(() => StartRead(read, async (current, client, _) =>
        {
            var ct = intent.Token;
            try
            {
                current.Check();
                if (row.MediaId is not { } expectedMedia || expectedMedia == Guid.Empty || row.SourceRevision is not > 0)
                    throw new InvalidDataException(AppText.Get("ui.media.playback.selection.mismatch"));
                var grant = client.SendAsync<MediaDto>(HttpMethod.Post, $"api/v1/content/moderation/captions/{row.Id:D}/playback", null, ct);
                work.ActualPostTask = grant; var media = await grant; work.ActualReturnedMedia = media; work.ResponseReturned = true;
                current.Check();
                // Compare the grant to the actual selected queue DTO, before borrowing any player work.
                if (media.Id != expectedMedia || media.Revision != row.SourceRevision || media.Status != "ready"
                    || media.ContentType != "video/mp4" || media.Captions is null || media.Renditions is null
                    || media.Captions.Any(caption => caption is null) || media.Renditions.Any(rendition => rendition is null)
                    || !media.Captions.Any(caption => caption.Id == row.Id
                        && caption.Status == "pending-review" && caption.SourceRevision == row.SourceRevision))
                    throw new InvalidDataException(AppText.Get("ui.media.playback.selection.mismatch"));
                // The workspace owns this complete close Task and may be joining this
                // intent in it. Preserve the original cancellable barrier to avoid a cycle.
                try { var closing = close(); work.ActualCloseTask = closing; await closing.WaitAsync(ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception error) { throw ReadPublication.MarkPresentationFailure(error); }
                current.Check();
                MediaPlaybackAvailability? availability = null; current.Step(() => availability = playback.Availability);
                if (!availability!.Available) { current.Status(availability.Reason ?? Aquavelle.UI.Localization.AppText.Get("ui.playback.is.unavailable.on.this.device")); return; }
                var rendition = availability.SupportsHls ? media.Renditions.FirstOrDefault(item => item.Kind == "hls") : null;
                rendition ??= media.Renditions.FirstOrDefault(item => item.ContentType == "video/mp4");
                if (!Uri.TryCreate(rendition?.Url ?? media.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https") throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.no.ready.https.review.rendition.is.available"));
                current.Check();
                try
                {
                    var opening = intent.OpenAsync(playback, new(media.Id, uri, rendition?.ContentType ?? media.ContentType, TimeSpan.Zero, availability.SupportsSidecarCaptions ? media.Captions : []));
                    work.ActualOpenTask = opening; await opening;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception error) { throw ReadPublication.MarkPresentationFailure(error); }
                current.Status(Aquavelle.UI.Localization.AppText.Get("ui.caption.assessment.preview.opened.under.this.reviewer.s.short.lived"));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }, true, presentationFailureStatus: () => work.ResponseReturned ? AppText.Get("ui.operation.response.received.presentation.failed") : null));
        work.OriginalRequestTask = original; return original;
    }
    [RelayCommand] private Task OpenGuardianEvidenceAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var row = Selected; var detail = GuardianDetail;
        var read = CaptureRead(nameof(Selected), nameof(Queue), nameof(GuardianDetail)); read.TargetCurrent = () => CanVerifyFamily;
        read.WatchRows(Rows, () => Rows);
        var work = new ReviewerRequestOperation("guardian", row); LastReviewerRequest = work;
        var original = StartRead(read, async (current, client, ct) =>
        {
            if (row is not { Kind: "guardian-verifications" } || detail is null) return;
            if (detail.Verification.Id != row.Id || detail.EvidenceMediaId == Guid.Empty)
                throw new InvalidDataException(AppText.Get("ui.media.playback.selection.mismatch"));
            var grant = client.SendAsync<MediaDto>(HttpMethod.Post, $"api/v1/identity/moderation/guardian-verifications/{row.Id:D}/evidence", null, ct);
            work.ActualPostTask = grant; var media = await grant; work.ActualReturnedMedia = media; work.ResponseReturned = true;
            current.Check();
            // The restricted detail supplies this ID, but no expected content revision or type.
            if (media.Id != detail.EvidenceMediaId || media.Status != "ready" || media.Revision < 1
                || string.IsNullOrWhiteSpace(media.ContentType))
                throw new InvalidDataException(AppText.Get("ui.media.playback.selection.mismatch"));
            if (!Uri.TryCreate(media.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https") throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.restricted.evidence.has.no.ready.https.grant"));
            try
            {
                var opening = media.ContentType.StartsWith("image/", StringComparison.Ordinal)
                    ? Preview.ShowAsync(uri, ct) : Aquavelle.UI.Platform.PublicLink.OpenAsync(uri.AbsoluteUri, ct);
                work.ActualOpenTask = opening; await opening;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception error) { throw ReadPublication.MarkPresentationFailure(error); }
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.restricted.evidence.opened.through.this.reviewer.bound.short.lived.grant"));
        }, true, presentationFailureStatus: () => work.ResponseReturned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
        work.OriginalRequestTask = original; return original;
    }
    [RelayCommand] private Task PrepareCorrectionReviewAsync() => StartOriginalReview(true);
    [RelayCommand] private Task SubmitReviewAsync() => StartOriginalReview(false);
    [RelayCommand] private Task SelectDiscoveryAsync() => SetDiscoveryAsync(true);
    [RelayCommand] private Task RemoveDiscoveryAsync() => SetDiscoveryAsync(false);
    private Task SetDiscoveryAsync(bool selected)
    {
        if (IsDisposed) return Task.CompletedTask;
        var row = Selected; var read = CaptureRead(nameof(Selected), nameof(Queue)); read.TargetCurrent = () => CanModerate;
        read.WatchRows(Rows, () => Rows);
        var work = new ReviewerRequestOperation("discovery", row); LastReviewerRequest = work;
        var original = StartRead(read, async (current, client, ct) =>
        {
            if (row is not { Kind: "discovery" }) return;
            var actual = client.SendAsync(HttpMethod.Post, $"api/v1/content/moderation/documents/{row.Id:D}/discovery", new DiscoverySelectionInput(row.Revision, selected), ct);
            work.ActualPostTask = actual; await actual; work.ResponseReturned = true;
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.discovery.selection.updated"));
        }, true, presentationFailureStatus: () => work.ResponseReturned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
        work.OriginalRequestTask = original; return original;
    }
    protected override void RetirePrivatePresentation()
    {
        LastReviewerRequest = null; // Original Task/local work remains owned.
        RetireProofInputs(); // Pure hook: release added owner references before borrowed actor/stop callbacks.
    }
    public override void ClearPrivateContext()
    {
        // Inherited clear belongs to the earlier pure hook. A cancellation callback
        // may already have created newer work; never detach that later operation here.
        if (!HasPendingContextClear) RetirePrivatePresentation();
        var clear = BeginReadRetirement();
        clear.WatchValues(nameof(Selected), nameof(GuardianDetail), nameof(ListingEligibility), nameof(SelectedListingProof), nameof(Queue), nameof(OriginalSource), nameof(HasMore), nameof(HasMoreContributions));
        object? clearReview = null; long? clearSelection = null;
        clear.Step(() => { _reviewScope = new(); clearReview = _reviewScope; clearSelection = _reviewSelectionVersion; });
        clear.TargetCurrent = () => clearReview is not null && ReferenceEquals(clearReview, _reviewScope) && clearSelection == _reviewSelectionVersion;
        clear.Step(AdvanceReviewInput);
        clear.Step(() => { _contributionAccess.Clear(); _cursor = _loadedQueue = _contributionsCursor = null; });
        clear.Step(StopSelectedPlayback);
        clear.Property(nameof(Rows), () => _readRows = []);
        clear.Property(nameof(SelectedContributions), () => _readSelectedContributions = []);
        var originalProof = _readListingProof;
        clear.ViewStep(() => DetachProofRows(originalProof));
        clear.Property(nameof(ListingProof), () => InstallProofRows(new ListingProofCollection()));
        clear.Value(nameof(Selected), _selected, (ModerationRow?)null, () => _selected = null,
            changing: () =>
            {
                try { _reviewSelectionVersion = checked(_reviewSelectionVersion + 1); }
                catch { _reviewEpochFailed = true; throw; }
                clearSelection = _reviewSelectionVersion; // actual owned transition before Changing callbacks
                AdvanceReviewInput();
            }, viewOnly: true);
        clear.Value(nameof(GuardianDetail), _guardianDetail, (GuardianVerificationDetailDto?)null, () => _guardianDetail = null,
            changing: () => OnGuardianDetailChanging(null), viewOnly: true);
        clear.Value(nameof(ListingEligibility), _listingEligibility, (ListingEligibilityDto?)null, () => _listingEligibility = null,
            changing: () => OnListingEligibilityChanging(null), viewOnly: true);
        clear.Value(nameof(SelectedListingProof), _selectedListingProof, (ListingProofReviewChoice?)null, () => _selectedListingProof = null, viewOnly: true);
        clear.Value(nameof(Queue), _queue, (ModerationQueue?)null, () => _queue = null, viewOnly: true);
        clear.Value(nameof(Reason), _reason, "", () => _reason = "", changing: AdvanceReviewInput);
        clear.Value(nameof(Decision), _decision, "", () => _decision = "", changing: AdvanceReviewInput);
        clear.Value(nameof(OriginalSource), _originalSource, "", () => _originalSource = "", viewOnly: true);
        clear.Value(nameof(ReportedTargetSummary), _reportedTargetSummary, "", () => _reportedTargetSummary = "", viewOnly: true);
        clear.Value(nameof(HasMore), _hasMore, false, () => _hasMore = false, viewOnly: true);
        clear.Value(nameof(HasMoreContributions), _hasMoreContributions, false, () => _hasMoreContributions = false, viewOnly: true);
        clear.Step(() =>
        {
            if (FirstFailedReviewWork is null && LastReviewWork is { FirstFailure: null, ProducerTask: { IsCompletedSuccessfully: true } } work
                && (work.SendTask is null || work.SendTask.IsCompletedSuccessfully))
                LastReviewWork = null;
        });
        clear.Step(Preview.Clear);
        foreach (var name in new[] { nameof(Decisions), nameof(IsGuardian), nameof(IsCaption), nameof(IsTranslation), nameof(IsDocument),
            nameof(IsListing), nameof(IsReport), nameof(SelectedReportedTargetKind), nameof(SelectedReportedTargetId), nameof(CanLoadReportedTarget),
            nameof(HasReportedTargetSummary), nameof(HasReviewDecision), nameof(IsCorrection), nameof(SelectedCorrectionContent), nameof(HasCorrectionContent),
            nameof(HasUnavailableCorrection), nameof(HasDirectReviewDecision), nameof(CanLoadOriginalSource), nameof(CanModerate), nameof(CanVerifyFamily) }) clear.Notify(name);
        clear.ThrowIfFailed();
    }
    internal override Task BeginStop(Innvt.Framework.Avalonia.Presentation.PresentationCleanup failures) =>
        CloseReviewInputAndStop(failures);
    private Task CloseReviewInputAndStop(Innvt.Framework.Avalonia.Presentation.PresentationCleanup failures)
    { _reviewInputClosed = true; return Task.WhenAll(StopPlaybackIntent(), base.BeginStop(failures)); }
    public override void Dispose()
    {
        _reviewInputClosed = true;
        var cleanup = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup();
        cleanup.Attempt(() => Session.PropertyChanging -= OnReviewActorChanging);
        cleanup.Attempt(() => DetachProofRows(_readListingProof));
        cleanup.Attempt(() => StopPlaybackIntent());
        cleanup.Attempt(Ingestion.Dispose); cleanup.Attempt(Preview.Dispose); cleanup.Attempt(() => base.Dispose());
        cleanup.Attempt(RetireDisposedReviewCustody);
        cleanup.ThrowIfFailed();
    }
    private void RetireDisposedReviewCustody()
    {
        _reviewScope = new();
        _contributionAccess.Clear();
        _reviewProofMembers.Clear();
        _readRows.Clear();
        _readSelectedContributions.Clear();
        _cursor = _loadedQueue = _contributionsCursor = null;
        _selected = null; _guardianDetail = null; _listingEligibility = null; _selectedListingProof = null;
        _queue = null; _reason = ""; _decision = ""; _originalSource = ""; _reportedTargetSummary = "";
        _review = null;
        if (LastReviewWork is { ProducerTask: null } or { ProducerTask: { IsCompleted: true } })
            LastReviewWork = null;
        FirstFailedReviewWork = null;
        ReviewCaptureFailure = null;
        LatestReviewCaptureFailure = null;
        ReviewCapturePresentationFailure = null;
        if (LastReviewerRequest is { OriginalRequestTask: null } or { OriginalRequestTask: { IsCompleted: true } })
            LastReviewerRequest = null;
    }
}
public sealed record ModerationQueue(string Id, string Label);
public sealed record ModerationRow(Guid Id, string Kind, long Revision, string Title, string Body, string Status, string[] Decisions, Guid? MediaId = null, Guid? DocumentId = null, long? SourceRevision = null, bool IsDiscoverySelected = false, KnowledgeCorrectionProposalDto? Correction = null)
{
    public PublicationContributionDto[] Contributions { get; init; } = [];
    public string? ContributionsNextCursor { get; init; }
    public string? TargetKind { get; init; }
    public Guid? TargetId { get; init; }
}

#pragma warning restore MVVMTK0034

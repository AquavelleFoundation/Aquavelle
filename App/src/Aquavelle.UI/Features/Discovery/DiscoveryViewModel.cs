// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Globalization;
using System.Collections.Specialized;
using Aquavelle.Platform.Client;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Core.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

#pragma warning disable MVVMTK0034 // Explicit original-context publications commit guarded backing fields.
namespace Aquavelle.UI.Features.Discovery;

/// <summary>Discovery and adult enquiries. There is deliberately no order, payment or booking state.</summary>
public partial class DiscoveryViewModel : ConnectedFeatureViewModel
{
    private readonly AppLocaleService _locale;
    private Guid? _editingId;
    private long? _revision;
    private PlaceDto? _editingPlace;
    private string? _cursor;
    private string? _enquiryCursor;
    private string _saved = "";
    public DiscoveryViewModel(CloudSessionViewModel session, ActionReviewViewModel review, AppLocaleService locale, bool market, Aquavelle.Application.Interfaces.Platform.ILocalAttachmentFiles? proofFiles = null) : base(session)
    {
        _marketRetentionScope = new(MarketRetention.MaximumUnresolvedFrames, MarketRetention.MaximumAcknowledgedHistory, this);
        _havenRetentionScope = new(HavenRetention.MaximumUnresolvedFrames, HavenRetention.MaximumAcknowledgedHistory, this);
        _enquiryOriginValues = new(this, new(), 2); Review = review; _locale = locale; IsMarket = market; _proofFiles = proofFiles;
        InitializeMarketMemory(); InitializeHavenMemory();
    }
    internal DiscoveryViewModel(CloudSessionViewModel session, ActionReviewViewModel review, AppLocaleService locale,
        bool market, Aquavelle.Application.Interfaces.Platform.ILocalAttachmentFiles? proofFiles, long maximumVersion)
        : base(session)
    {
        if (maximumVersion <= 0) throw new ArgumentOutOfRangeException(nameof(maximumVersion));
        _marketMaximumVersion = maximumVersion; _havenMaximumVersion = maximumVersion;
        _marketRetentionScope = new(MarketRetention.MaximumUnresolvedFrames, MarketRetention.MaximumAcknowledgedHistory, this);
        _havenRetentionScope = new(HavenRetention.MaximumUnresolvedFrames, HavenRetention.MaximumAcknowledgedHistory, this);
        _enquiryOriginValues = new(this, new(), 2); Review = review; _locale = locale; IsMarket = market; _proofFiles = proofFiles;
        InitializeMarketMemory(); InitializeHavenMemory();
    }
    private readonly long _marketMaximumVersion = long.MaxValue;
    private FormRecoverySession<MarketListingRawForm>? _marketRecovery;
    private object _marketEditorScope = new();
    private long _marketEditorGeneration;
    private long _marketActorRevision;
    private long _marketInputRevision;
    private string? _marketSavedProofFingerprint;
    private int? _marketSavedProofCount;
    private bool _marketGenerationFailed, _marketMemoryClosed, _marketActorRevisionFailed;
    private readonly List<MarketListingSubmission> _marketSubmissions = [];
    internal FormRecoverySession<MarketListingRawForm>? MarketRecovery => _marketRecovery;
    internal IReadOnlyList<MarketListingSubmission> MarketSubmissions => _marketSubmissions.AsReadOnly();
    internal Exception? MarketCaptureFailure { get; private set; }
    internal Exception? FirstMarketCaptureFailure { get; private set; }
    internal Exception? MarketClosedSnapshotFailure { get; private set; }

    /// <summary>Live original work/receivers are separate from the immutable portable raw facts.</summary>
    internal sealed class MarketListingSubmission(FeaturePublication publication, FormRecoverySession<MarketListingRawForm> recovery,
        FormRecoverySession<MarketListingRawForm>.OwnedInputStamp inputStamp, MarketDraftValues values, PlatformClient? client, AccountDto? account, ProfileDto? profile,
        object editorScope, CancellationToken token, CultureInfo culture, string fingerprint)
    {
        internal FeaturePublication Publication { get; } = publication;
        internal FormRecoverySession<MarketListingRawForm> Recovery { get; } = recovery;
        internal FormRecoverySession<MarketListingRawForm>.OwnedInputStamp InputStamp { get; } = inputStamp;
        internal MarketDraftValues Values { get; } = values;
        internal MarketCapturePrefix CapturePrefix { get; set; } = null!;
        internal PlatformClient? OriginalClient { get; } = client;
        internal AccountDto? OriginalAccount { get; } = account;
        internal ProfileDto? OriginalProfile { get; } = profile;
        internal object OriginalEditorScope { get; } = editorScope;
        internal CancellationToken OriginalToken { get; } = token;
        internal CultureInfo OriginalNumberCulture { get; } = culture;
        internal string SubmittedFingerprint { get; } = fingerprint;
        internal FormRecoverySession<MarketListingRawForm>.OriginalAction Action { get; set; } = null!;
        internal FormRecoverySession<MarketListingRawForm>.ReturnFacts? CleanSaveReturns { get; set; }
        internal ListingDto? SavedBaselineAcknowledgement { get; set; }
        internal bool ResponseRejected { get; set; }
        internal Task? CommandTask { get; set; }
        internal ListingInput? ParsedRequest { get; set; }
        internal Task<ListingDto>? SendTask { get; set; }
        internal Task? ProducerTask { get; private set; }
        internal ListingDto? ReturnedValue { get; private set; }
        internal bool ReturnObserved { get; private set; }
        internal Exception? FirstFailure { get; private set; }
        internal object? FirstFailureReceiver { get; private set; }
        internal Exception? BookkeepingFailure { get; private set; }
        internal Exception? RequiredSendBindingFailure { get; private set; }
        internal Exception? RequiredSendFailure { get; private set; }
        internal Exception? RequiredSendBindingReportingFailure { get; private set; }
        internal Exception? RequiredSendFailureReportingFailure { get; private set; }
        internal Exception? ReturnObservationReportingFailure { get; private set; }
        private Exception? _lastRecorded;
        internal void RetainProducer(Task actual)
        {
            ProducerTask = actual;
            try { Recovery.RetainActionTask(Action, actual); }
            catch (Exception error) { BookkeepingFailure ??= error; }
        }
        internal void BindRequiredSend()
        {
            try { if (CleanSaveReturns is { } facts) Recovery.RetainRequiredTask(facts, 0, SendTask!); }
            catch (Exception error)
            {
                // Direct custody only: no fallible reporting before the received Send is joined.
                RequiredSendBindingFailure = error;
                BookkeepingFailure ??= error;
                if (FirstFailure is null) { FirstFailure = error; FirstFailureReceiver = Recovery; }
            }
        }
        internal void ReportRequiredSendBindingFailure()
        {
            if (RequiredSendBindingFailure is { } error) RecordFailure(Recovery, error);
        }
        internal void RecordRequiredSendFailure(Exception error)
        {
            RequiredSendFailure = error; // Retain the actual child failure before reporting an earlier error.
            ReportRequiredSendBindingFailure();
            RecordFailure(OriginalClient!, error);
        }
        internal void ObserveReturn(ListingDto actual)
        {
            ReturnedValue = actual; ReturnObserved = true;
            try { Recovery.ObserveActionReturn(Action, actual); BookkeepingFailure ??= Action.BookkeepingFailure; }
            catch (Exception error) { ReturnObservationReportingFailure = error; BookkeepingFailure ??= error; }
        }
        internal Exception? RecordFailure(object receiver, Exception error)
        {
            FirstFailure ??= error; FirstFailureReceiver ??= receiver;
            if (ReferenceEquals(_lastRecorded, error)) return null;
            _lastRecorded = error;
            try { Recovery.RecordActionFailure(Action, receiver, error); }
            catch (Exception bookkeeping)
            {
                BookkeepingFailure ??= bookkeeping;
                if (ReferenceEquals(error, RequiredSendBindingFailure)) RequiredSendBindingReportingFailure ??= bookkeeping;
                if (ReferenceEquals(error, RequiredSendFailure)) RequiredSendFailureReportingFailure ??= bookkeeping;
                return bookkeeping;
            }
            return null;
        }
    }
    private void InitializeMarketMemory()
    {
        if (!IsMarket) return;
        ListingProof.CollectionChanged += OnMarketProofChanged;
        _locale.Changed += OnMarketLocaleChanged;
        Session.PropertyChanging += OnMarketActorChanging;
        Session.PropertyChanged += OnMarketActorChanged;
        CaptureMarketInput();
    }
    private void OnMarketActorChanging(object? sender, System.ComponentModel.PropertyChangingEventArgs args)
    {
        if (args.PropertyName is not (nameof(Session.Account) or nameof(Session.CurrentProfile))) return;
        // Fence even A-to-B-to-A publications before the actor's backing state changes.
        try { _marketActorRevision = checked(_marketActorRevision + 1); }
        catch (Exception error) { _marketActorRevisionFailed = true; _marketGenerationFailed = true; FirstMarketCaptureFailure ??= error; MarketCaptureFailure = error; }
    }
    private void OnMarketActorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    { if (args.PropertyName is nameof(Session.Account) or nameof(Session.CurrentProfile)) CaptureMarketInput(); }
    private void OnMarketProofChanged(object? sender, NotifyCollectionChangedEventArgs args) => CaptureMarketInput();
    private void OnMarketLocaleChanged(object? sender, EventArgs args) => CaptureMarketInput();
    private MarketDraftValues CaptureMarketInput(bool required = false)
    {
        if (!IsMarket) return null!;
        try
        {
            // Failed copies and A-to-B-to-A edits also invalidate an outstanding eligibility read.
            try { _marketInputRevision = checked(_marketInputRevision + 1); }
            catch { _marketGenerationFailed = true; throw; }
            if (_marketMemoryClosed || IsDisposed || _marketGenerationFailed)
                throw new InvalidOperationException(AppText.Get("ui.save.or.discard.the.current.draft.first"));
            var facts = new MarketListingContextFacts(Session.Account?.AccountId, Session.CurrentProfile?.Id,
                Session.ConfiguredGateway, Session.ContextVersion, _marketEditorGeneration, _marketActorRevision,
                _locale.FormattingCulture.Name, _locale.Preferences.ContentLanguage);
            var raw = new MarketListingRawForm(Name, Description, Category, CountryCode, Region, PriceText,
                Currency, Tags, Availability, ProductName, ScientificName, RegulatoryIdentifier,
                ProofKind, ProofDescription, ProofObservedUtc, ProofExpiresUtc, IsEditing,
                _editingId, _revision, _proofRevision, facts, ListingProof, UploadedProof, SelectedProof);
            var values = CopyMarketValues(raw);
            var domain = PrepareMarketHistoryDomain();
            FormRecoverySession<MarketListingRawForm>.OwnedInputStamp accepted;
            if (_marketRecovery is null)
            {
                _marketRecovery = new(this, raw, originalStore: null, maximumVersion: _marketMaximumVersion,
                    retentionPolicy: MarketRetention, retentionScope: _marketRetentionScope,
                    sameOriginalFamilyRoot: this, originalHistoryUseIdentity: domain.Use);
                if (!_marketRecovery.TryGetOwnedInputStamp(out var initial))
                    throw new InvalidOperationException("The original Market input stamp was not received.");
                accepted = initial;
            }
            else accepted = _marketRecovery.AcceptOwnedInput(raw);
            _marketAcceptedSession = _marketRecovery; _marketAcceptedStamp = accepted; _marketAcceptedValues = values;
            MarketCaptureFailure = null; return values;
        }
        catch (Exception error)
        { FirstMarketCaptureFailure ??= error; MarketCaptureFailure = error; if (required) throw; return null!; }
    }
    private void ResetMarketEditorMemory() => ResetMarketEditorMemory(null);
    private void ResetMarketEditorMemory(Action<object>? recordOwnedEditor)
    {
        if (!IsMarket) return;
        var previous = _marketRecovery;
        previous?.CloseInput();
        _marketRecovery = null; _marketHistoryDomain = null;
        _marketAcceptedSession = null; _marketAcceptedStamp = null; _marketAcceptedValues = null;
        _marketEditorScope = new(); recordOwnedEditor?.Invoke(_marketEditorScope);
        _marketSavedProofFingerprint = null; _marketSavedProofCount = null;
        if (!_marketGenerationFailed) MarketCaptureFailure = null;
        try { _marketEditorGeneration = checked(_marketEditorGeneration + 1); }
        catch (Exception error) { _marketGenerationFailed = true; FirstMarketCaptureFailure ??= error; MarketCaptureFailure = error; }
        if (previous is not null)
        {
            try
            {
                if (previous.TryGetOwnedInputStamp(out var exactCurrent))
                    previous.TryRelinquishClosedInput(this, exactCurrent, out _);
            }
            catch (Exception error) { MarketClosedSnapshotFailure ??= error; }
            // Optional own-root reporting never blocks the genuine replacement or retires captured work.
        }
    }
    internal void CloseMarketMemoryInput()
    { if (IsMarket) { _marketMemoryClosed = true; _marketRecovery?.CloseInput(); } }
    private bool OriginalMarketEditor(MarketListingSubmission work, bool requireReady = true) => !IsDisposed && !_marketMemoryClosed && !_marketActorRevisionFailed
        && ReferenceEquals(work.Recovery, _marketRecovery) && ReferenceEquals(work.OriginalEditorScope, _marketEditorScope)
        && ReferenceEquals(work.OriginalClient, Session.Client) && ReferenceEquals(work.OriginalAccount, Session.Account)
        && ReferenceEquals(work.OriginalProfile, Session.CurrentProfile) && work.OriginalToken == ContextToken
        && work.Values.Context.ActorPublicationRevision == _marketActorRevision
        && work.Values.Context.ContextVersion == Session.ContextVersion && work.Values.Context.Gateway == Session.ConfiguredGateway
        && (!requireReady || Session.IsContextReady && !Session.IsChangingContext);
    private void RequireOriginalMarketEditor(MarketListingSubmission work)
    {
        work.OriginalToken.ThrowIfCancellationRequested();
        if (!OriginalMarketEditor(work)) throw new InvalidOperationException(AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"));
    }
    partial void OnNameChanged(string value) => CaptureDiscoveryInput();
    partial void OnDescriptionChanged(string value) => CaptureDiscoveryInput();
    partial void OnPriceTextChanged(string value)
    {
        if (IsMarket && !string.IsNullOrEmpty(MarketPriceValidationMessage))
            MarketPriceValidationMessage = "";
        CaptureDiscoveryInput();
    }
    partial void OnCountryCodeChanged(string value) => CaptureDiscoveryInput();
    partial void OnCurrencyChanged(string value) => CaptureDiscoveryInput();
    partial void OnTagsChanged(string value) => CaptureDiscoveryInput();
    partial void OnRegionChanged(string value) => CaptureDiscoveryInput();
    private bool _hasSuspendedEditorDraft;
    public bool HasPreservedUnsavedDraft => _hasSuspendedEditorDraft;
    internal bool HasPendingUploadWork => IsBusy || _selectedInput is { UseTask: { IsCompleted: false } };
    public Action? NavigateBackFromDiscovery { get; set; }
    partial void OnIsEditingChanged(bool value)
    {
        if (value && _hasSuspendedEditorDraft)
        {
            _hasSuspendedEditorDraft = false;
            OnPropertyChanged(nameof(HasPreservedUnsavedDraft));
        }
        CaptureDiscoveryInput();
    }
    public Func<Guid, Task>? OpenPublicProfile { get; set; }
    public bool IsMarket { get; }
    public bool IsHaven => !IsMarket;
    public ActionReviewViewModel Review { get; }
    private ObservableCollection<ListingDto> _readListings = [];
    public ObservableCollection<ListingDto> Listings => _readListings;
    private ObservableCollection<PlaceDto> _readPlaces = [];
    public ObservableCollection<PlaceDto> Places => _readPlaces;
    private ObservableCollection<EnquiryDto> _readEnquiries = [];
    public ObservableCollection<EnquiryDto> Enquiries => _readEnquiries;
    private ObservableCollection<PlaceEnquiryDto> _readPlaceEnquiries = [];
    public ObservableCollection<PlaceEnquiryDto> PlaceEnquiries => _readPlaceEnquiries;
    public string[] AvailabilityChoices => IncludeSaved(["available", "limited", "unavailable"], Availability);
    public string[] CategoryChoices => IncludeSaved(MarketplaceCategories.All, Category);
    public string[] ExperienceChoices => IncludeSaved(HavenCatalog.ExperienceTypes, ExperienceType);
    public string[] CriterionChoices => IncludeSaved(HavenCatalog.CurationCriteria, EvidenceCriterion);
    private static string[] IncludeSaved(IEnumerable<string> choices, string saved) =>
        string.IsNullOrWhiteSpace(saved) || choices.Contains(saved, StringComparer.Ordinal) ? choices.ToArray() : [.. choices, saved];
    partial void OnCategoryChanged(string value) { CaptureDiscoveryInput(); OnPropertyChanged(nameof(CategoryChoices)); }
    partial void OnAvailabilityChanged(string value) { CaptureDiscoveryInput(); OnPropertyChanged(nameof(AvailabilityChoices)); }
    partial void OnExperienceTypeChanged(string value) { CaptureHavenInput(); OnPropertyChanged(nameof(ExperienceChoices)); }
    partial void OnEvidenceCriterionChanged(string value) { CaptureHavenInput(); OnPropertyChanged(nameof(CriterionChoices)); }
    public override IEnumerable<System.Collections.Specialized.INotifyCollectionChanged> DraftCollections => [DraftEvidence, ListingProof];
    public override bool HasDraft => IsMarket && (MarketCaptureFailure is not null && !ReferenceEquals(MarketCaptureFailure, _marketAdmissionFailure?.FirstFailure) || _marketSubmissions.Any(work =>
            ReferenceEquals(work.OriginalEditorScope, _marketEditorScope) && work.BookkeepingFailure is not null)
        || _marketEligibilityReads.Any(work => ReferenceEquals(work.OriginalEditorScope, _marketEditorScope) && work.BookkeepingFailure is not null))
        || IsHaven && (HavenCaptureFailure is not null && !ReferenceEquals(HavenCaptureFailure, _havenAdmissionFailure?.FirstFailure) || _havenSubmissions.Any(work =>
            ReferenceEquals(work.OriginalEditorScope, _havenEditorScope) && work.BookkeepingFailure is not null))
        || _hasSuspendedEditorDraft
        || UploadedProof is not null || IsEditing && Fingerprint() != _saved || !string.IsNullOrWhiteSpace(EnquiryBody) || !string.IsNullOrWhiteSpace(ReplyBody)
        || new[] { EvidenceCriterion, EvidenceDescription, EvidenceUrl, EvidenceLicense, ProofKind, ProofDescription, ProofObservedUtc, ProofExpiresUtc }.Any(value => !string.IsNullOrWhiteSpace(value));
    private ListingDto? _listing;
    private static readonly System.ComponentModel.PropertyChangingEventArgs ListingChangingArgs = new(nameof(Listing));
    private static readonly System.ComponentModel.PropertyChangedEventArgs ListingChangedArgs = new(nameof(Listing));
    public ListingDto? Listing
    {
        get => _listing;
        set
        {
            if (EqualityComparer<ListingDto?>.Default.Equals(_listing, value)) return;
            var previousBorrow = _discoveryEditorBorrow; _discoveryEditorBorrow = new object();
            try
            {
                var previous = _listing;
                OnListingChanging(value); OnListingChanging(previous, value);
                OnPropertyChanging(ListingChangingArgs);
                _listing = value;
                OnListingChanged(value); OnListingChanged(previous, value);
                OnPropertyChanged(ListingChangedArgs);
            }
            finally { _discoveryEditorBorrow = previousBorrow; }
        }
    }
    // Preserve Toolkit8.4.2 hooks/order while scoping the entire actual incoming setter.
    partial void OnListingChanging(ListingDto? value);
    partial void OnListingChanging(ListingDto? oldValue, ListingDto? newValue);
    partial void OnListingChanged(ListingDto? value);
    partial void OnListingChanged(ListingDto? oldValue, ListingDto? newValue);
    private PlaceDto? _place;
    private static readonly System.ComponentModel.PropertyChangingEventArgs PlaceChangingArgs = new(nameof(Place));
    private static readonly System.ComponentModel.PropertyChangedEventArgs PlaceChangedArgs = new(nameof(Place));
    public PlaceDto? Place
    {
        get => _place;
        set
        {
            if (EqualityComparer<PlaceDto?>.Default.Equals(_place, value)) return;
            var previousBorrow = _discoveryEditorBorrow; _discoveryEditorBorrow = new object();
            try
            {
                var previous = _place;
                OnPlaceChanging(value); OnPlaceChanging(previous, value);
                OnPropertyChanging(PlaceChangingArgs);
                _place = value;
                OnPlaceChanged(value); OnPlaceChanged(previous, value);
                OnPropertyChanged(PlaceChangedArgs);
            }
            finally { _discoveryEditorBorrow = previousBorrow; }
        }
    }
    // Preserve Toolkit8.4.2 hooks/order while scoping the entire actual incoming setter.
    partial void OnPlaceChanging(PlaceDto? value);
    partial void OnPlaceChanging(PlaceDto? oldValue, PlaceDto? newValue);
    partial void OnPlaceChanged(PlaceDto? value);
    partial void OnPlaceChanged(PlaceDto? oldValue, PlaceDto? newValue);
    [ObservableProperty] private EnquiryDto? _enquiry;
    [ObservableProperty] private PlaceEnquiryDto? _placeEnquiry;
    private string _query = "";
    private string _browseRegion = "", _browseCategory = "";
    private object _marketBrowseInput = new();
    private bool _marketBrowseNeedsRefresh;
    // Exact accepted browse-result correspondence; no DTO, client, Task or history/permission owner.
    private sealed record MarketBrowseResult(object Input, object ReadActor, CancellationToken Token,
        long ContextVersion, string Query, string Region, string Category, bool Drafts, string? Cursor);
    private MarketBrowseResult? _marketBrowseResult;
    private bool MarketBrowseResultCurrent()
    {
        var result = _marketBrowseResult;
        if (result is null || IsDisposed || !ReferenceEquals(result.Input, _marketBrowseInput)
            || result.Query != Query || result.Region != BrowseRegion || result.Category != BrowseCategory
            || result.Drafts != _showingDrafts || result.Cursor != _cursor || result.Token.IsCancellationRequested) return false;
        var now = CapturePublication();
        return ReferenceEquals(result.ReadActor, now.ReadActor) && result.Token == now.Token
            && result.ContextVersion == now.ContextVersion;
    }
    public string Query
    {
        get => _query;
        set
        {
            if (IsMarket) SetMarketBrowseValue(ref _query, value, nameof(Query));
            else SetProperty(ref _query, value); // Haven retains its original Query ownership/notification order.
        }
    }
    public string BrowseRegion { get => _browseRegion; set => SetMarketBrowseValue(ref _browseRegion, value, nameof(BrowseRegion)); }
    public string BrowseCategory { get => _browseCategory; set => SetMarketBrowseValue(ref _browseCategory, value, nameof(BrowseCategory)); }
    public string[] BrowseCategoryChoices => IncludeSaved(MarketplaceCategories.All, BrowseCategory);
    public bool MarketBrowseNeedsRefresh => IsMarket && (_marketBrowseNeedsRefresh
        || _marketBrowseResult is not null && !MarketBrowseResultCurrent());

    // A filter edit retires paging before any borrowed notification, including A-to-B-to-A.
    // This identity has no editor, Task, saved-baseline, profile or permission authority.
    private void SetMarketBrowseValue(ref string field, string value, string property)
    {
        if (!IsMarket || IsDisposed || EqualityComparer<string>.Default.Equals(field, value)) return;
        var publication = CapturePublication();
        var input = new object(); _marketBrowseInput = input;
        _cursor = null; _hasMore = false; _marketBrowseNeedsRefresh = true; _marketBrowseResult = null;
        bool Current()
        {
            if (IsDisposed || !ReferenceEquals(input, _marketBrowseInput)) return false;
            var now = CapturePublication();
            return ReferenceEquals(input, _marketBrowseInput)
                && ReferenceEquals(publication.Context, now.Context) && ReferenceEquals(publication.ReadActor, now.ReadActor)
                && ReferenceEquals(publication.Client, now.Client) && ReferenceEquals(publication.Account, now.Account)
                && ReferenceEquals(publication.Profile, now.Profile) && publication.ContextVersion == now.ContextVersion;
        }
        OnPropertyChanging(property);
        if (!Current()) return;
        field = value;
        // A Changing callback may have completed an old-value refresh. This actual commit makes it stale.
        _cursor = null; _hasMore = false; _marketBrowseNeedsRefresh = true; _marketBrowseResult = null;
        OnPropertyChanged(property);
        if (!Current()) return;
        OnPropertyChanged(nameof(HasMore));
        if (!Current()) return;
        OnPropertyChanged(nameof(MarketBrowseNeedsRefresh));
        if (!Current()) return;
        if (property == nameof(BrowseCategory)) OnPropertyChanged(nameof(BrowseCategoryChoices));
    }
    [RelayCommand] private void ClearMarketBrowseCategory() { if (IsMarket) BrowseCategory = ""; }
    [ObservableProperty] private string _category = "";
    [ObservableProperty] private string _region = "";
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private string _priceText = "";
    [ObservableProperty] private string _countryCode = "IN";
    [ObservableProperty] private string _currency = "INR";
    [ObservableProperty] private string _tags = "";
    [ObservableProperty] private string _availability = "available";
    [ObservableProperty] private string _experienceType = "";
    [ObservableProperty] private string _wildlifePolicy = "";
    [ObservableProperty] private bool _noZooOrCaptiveEntertainment;
    [ObservableProperty] private string _accessibility = "";
    [ObservableProperty] private string _visitorGuidance = "";
    [ObservableProperty] private string _evidenceCriterion = "";
    [ObservableProperty] private string _evidenceDescription = "";
    [ObservableProperty] private string _evidenceUrl = "";
    [ObservableProperty] private string _evidenceLicense = "";
    [ObservableProperty] private string _enquiryBody = "";
    [ObservableProperty] private string _replyBody = "";
    [ObservableProperty] private string _reportReason = "";
    [ObservableProperty] private string _reportDetails = "";
    public string[] ReportReasons => ReportSubmissionRules.Reasons;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMarketSaveFeedback))]
    private string _marketSaveFeedback = "";
    public bool HasMarketSaveFeedback => !string.IsNullOrWhiteSpace(MarketSaveFeedback);
    [ObservableProperty] private bool _hasMarketSaveUnconfirmed;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMarketSavedRevisionAwaitingReview))]
    [NotifyPropertyChangedFor(nameof(MarketSavedRevisionText))]
    private long? _marketSavedRevisionAwaitingReview;
    public bool HasMarketSavedRevisionAwaitingReview => MarketSavedRevisionAwaitingReview is not null;
    public string MarketSavedRevisionText => MarketSavedRevisionAwaitingReview is { } revision
        ? AppText.Format("ui.market.save.awaiting.review.0", revision)
        : "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMarketPriceValidation))]
    private string _marketPriceValidationMessage = "";
    public bool HasMarketPriceValidation => !string.IsNullOrWhiteSpace(MarketPriceValidationMessage);
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMarketProofUploadFeedback))]
    private string _marketProofUploadFeedback = "";
    public bool HasMarketProofUploadFeedback => !string.IsNullOrWhiteSpace(MarketProofUploadFeedback);
    [ObservableProperty] private bool _hasMarketProofUploadUnconfirmed;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMarketProofUtcValidation))]
    private string _marketProofUtcValidationMessage = "";
    public bool HasMarketProofUtcValidation => !string.IsNullOrWhiteSpace(MarketProofUtcValidationMessage);
    private void ResetMarketFeedback()
    {
        if (!IsMarket) return;
        MarketSaveFeedback = "";
        HasMarketSaveUnconfirmed = false;
        MarketSavedRevisionAwaitingReview = null;
        MarketPriceValidationMessage = "";
        MarketProofUploadFeedback = "";
        HasMarketProofUploadUnconfirmed = false;
        MarketProofUtcValidationMessage = "";
    }
    private void PublishMarketSaveFeedback(MarketListingSubmission work, string message, long? savedRevision, bool unconfirmed, string? priceValidation = null, bool requireReady = true)
    {
        if (!OriginalMarketEditor(work, requireReady)) return;
        MarketSaveFeedback = message;
        MarketSavedRevisionAwaitingReview = savedRevision;
        HasMarketSaveUnconfirmed = unconfirmed;
        if (priceValidation is not null) MarketPriceValidationMessage = priceValidation;
    }
    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _hasMoreEnquiries;
    [ObservableProperty] private bool _hasNoEnquiries;
    public ObservableCollection<PlaceEvidenceDto> DraftEvidence { get; } = new Aquavelle.UI.Platform.ReentrantObservableCollection<PlaceEvidenceDto>();
    public bool HasSellerProfile => IsMarket && Listing is { OwnerProfileId: var id } && id != Guid.Empty;
    public bool HasHostProfile => IsHaven && Place is { HostProfileId: var id } && id != Guid.Empty;
    public bool HasListing => Listing is not null;
    public bool HasPlace => Place is not null;
    partial void OnListingChanged(ListingDto? value) { Eligibility = null; OnPropertyChanged(nameof(HasListing)); OnPropertyChanged(nameof(HasSellerProfile)); }
    partial void OnPlaceChanged(PlaceDto? value) { OnPropertyChanged(nameof(HasPlace)); OnPropertyChanged(nameof(HasHostProfile)); }
    [RelayCommand] private Task OpenSellerAsync() => IsDisposed || !HasSellerProfile || OpenPublicProfile is not { } open
        ? Task.CompletedTask : AdmitOperation(() => open(Listing!.OwnerProfileId));
    [RelayCommand] private Task OpenHostAsync() => IsDisposed || !HasHostProfile || OpenPublicProfile is not { } open
        ? Task.CompletedTask : AdmitOperation(() => open(Place!.HostProfileId));
    [RelayCommand] public Task RefreshAsync() => LoadAsync(false, false);
    [RelayCommand] private Task LoadDraftsAsync() => LoadAsync(false, true);
    [RelayCommand] private Task MoreAsync() => IsMarket && (_marketBrowseNeedsRefresh || !HasMore || _cursor is null || !MarketBrowseResultCurrent())
        ? Task.CompletedTask : LoadAsync(true, _showingDrafts);
    private bool _showingDrafts;
    private Task LoadAsync(bool append, bool drafts)
    {
        var queryText = Query; var region = IsMarket ? BrowseRegion : Region;
        var category = IsMarket ? BrowseCategory : Category; var cursor = _cursor;
        var browseInput = _marketBrowseInput;
        var read = IsMarket ? CaptureRead(nameof(Query), nameof(BrowseRegion), nameof(BrowseCategory))
            : CaptureRead(nameof(Query), nameof(Region), nameof(Category));
        if (IsMarket) read.TargetCurrent = () => ReferenceEquals(browseInput, _marketBrowseInput)
            && queryText == Query && region == BrowseRegion && category == BrowseCategory;
        read.WatchRows(Listings, () => Listings);
        read.WatchRows(Places, () => Places);
        return StartRead(read, async (current, client, ct) =>
        {
            if (drafts && !Session.IsSignedIn) { current.Status(AppText.Get("ui.market.proof.sign.in.drafts")); return; }
            var query = "?drafts=" + (drafts ? "true" : "false") + "&q=" + Uri.EscapeDataString(queryText) + "&region=" + Uri.EscapeDataString(region) + "&limit=20"
                + (append && cursor is not null ? "&cursor=" + Uri.EscapeDataString(cursor) : "");
            if (IsMarket)
            {
                var page = await client.GetAsync<Page<ListingDto>>("api/v1/app-services/listings" + query + "&category=" + Uri.EscapeDataString(category), ct);
                var accepted = new MarketBrowseResult(browseInput, read.Publication.ReadActor, read.Publication.Token,
                    read.Publication.ContextVersion, queryText, region, category, drafts, page.NextCursor);
                try
                {
                    // HTTP failure before receipt keeps the old accepted cursor. No borrowed mutation may use it after receipt.
                    current.Step(() => { _marketBrowseResult = null; _cursor = null; _hasMore = false; _marketBrowseNeedsRefresh = true; });
                    current.Notify(nameof(HasMore)); current.Notify(nameof(MarketBrowseNeedsRefresh));
                    current.Rows(Listings, page.Items, !append); current.Step(() => _cursor = page.NextCursor);
                    current.Status(Listings.Count == 0 ? Aquavelle.UI.Localization.AppText.Get("ui.no.matching.india.listings.yet") : Aquavelle.UI.Localization.AppText.Get("ui.listings.loaded.eligibility.and.availability.are.server.reviewed.enquiries.are.not.orders"));
                    current.Step(() => _showingDrafts = drafts);
                    current.Value(nameof(HasMore), _hasMore, _cursor is not null, () => _hasMore = _cursor is not null);
                    current.Value(nameof(MarketBrowseNeedsRefresh), _marketBrowseNeedsRefresh, false, () => _marketBrowseNeedsRefresh = false);
                    current.Step(() => _marketBrowseResult = accepted); // ACK only after every original publication callback returns.
                }
                catch (Exception error) when (ReadPublication.IsPresentationFailure(error))
                {
                    var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(ReadPublication.UnwrapPresentationFailure(error));
                    if (current.Current)
                    {
                        _marketBrowseResult = null; _cursor = null; _hasMore = false; _marketBrowseNeedsRefresh = true;
                        failures.Attempt(() => current.Notify(nameof(HasMore)));
                        if (current.Current) failures.Attempt(() => current.Notify(nameof(MarketBrowseNeedsRefresh)));
                    }
                    try { failures.ThrowIfFailed(); }
                    catch (Exception originalAndCleanup) { throw ReadPublication.MarkPresentationFailure(originalAndCleanup); }
                    throw;
                }
                return;
            }
            else
            {
                var page = await client.GetAsync<Page<PlaceDto>>("api/v1/app-services/places" + query, ct);
                current.Rows(Places, page.Items, !append); current.Step(() => _cursor = page.NextCursor);
                current.Status(Places.Count == 0 ? Aquavelle.UI.Localization.AppText.Get("ui.no.matching.curated.places.yet") : Aquavelle.UI.Localization.AppText.Get("ui.nature.places.loaded.review.current.ethics.evidence.and.access.guidance.enquiries.are.not"));
            }
            current.Step(() => _showingDrafts = drafts);
            current.Value(nameof(HasMore), _hasMore, _cursor is not null, () => _hasMore = _cursor is not null);
        });
    }
    [RelayCommand] public void NewDraft()
    {
        var previousBorrow = _discoveryEditorBorrow; _discoveryEditorBorrow = new object();
        try
        {
            if (IsDisposed) return;
            if (HasDraft) { Status = Aquavelle.UI.Localization.AppText.Get("ui.save.or.discard.the.current.draft.first"); return; }
            DiscardDraftCore();
            ResetMarketFeedback();
            Name = Description = Tags = PriceText = WildlifePolicy = Accessibility = VisitorGuidance = ExperienceType = "";
            CountryCode = IsMarket ? "IN" : _locale.Preferences.CountryCode; Currency = IsMarket ? "INR" : _locale.Preferences.Currency;
            DraftEvidence.Clear(); IsEditing = true; _saved = Fingerprint();
            if (IsMarket) RememberMarketSavedProof(ListingProof.Count);
        }
        finally { _discoveryEditorBorrow = previousBorrow; }
    }
    [RelayCommand] private void EditSelected()
    {
        var previousBorrow = _discoveryEditorBorrow; _discoveryEditorBorrow = new object();
        try
        {
            if (IsDisposed) return;
            if (HasDraft) { Status = Aquavelle.UI.Localization.AppText.Get("ui.save.or.discard.the.current.draft.first"); return; }
            if (IsMarket && Listing is { } listing)
            {
                ResetMarketEditorMemory();
                ClearListingProof();
                ResetMarketFeedback();
                ProductName = listing.Product?.Name ?? ""; ScientificName = listing.Product?.ScientificName ?? ""; RegulatoryIdentifier = listing.Product?.RegulatoryIdentifier ?? "";
                _editingId = listing.Id; _revision = listing.Revision; Name = listing.Title; Description = listing.Description;
                CountryCode = listing.CountryCode; Currency = listing.Currency; Region = listing.Region; Category = listing.Category;
                PriceText = listing.Price?.ToString(_locale.FormattingCulture) ?? ""; Tags = string.Join(", ", listing.Tags); Availability = listing.Availability;
            }
            else if (!IsMarket && Place is { } place)
            {
                ResetHavenEditorMemory();
                _editingId = place.Id; _revision = place.Revision; _editingPlace = place;
                Name = place.Name; Description = place.Description; CountryCode = place.CountryCode; Region = place.Region;
                ExperienceType = place.ExperienceType; WildlifePolicy = place.WildlifePolicy; Accessibility = place.Accessibility; VisitorGuidance = place.VisitorGuidance;
                NoZooOrCaptiveEntertainment = place.NoZooOrCaptiveEntertainment;
                DraftEvidence.Clear(); foreach (var evidence in place.Evidence) DraftEvidence.Add(evidence);
            }
            else return;
            IsEditing = true; _saved = Fingerprint();
            if (IsMarket) RememberMarketSavedProof(ListingProof.Count);
        }
        finally { _discoveryEditorBorrow = previousBorrow; }
    }
    [RelayCommand] private void AddEvidence()
    {
        if (IsDisposed) return;
        if (!Uri.TryCreate(EvidenceUrl, UriKind.Absolute, out var uri) || uri.Scheme != "https") { Status = Aquavelle.UI.Localization.AppText.Get("ui.use.an.https.evidence.source.url"); return; }
        var criterion = EvidenceCriterion; var description = EvidenceDescription; var url = EvidenceUrl; var license = EvidenceLicense;
        var editor = IsMarket ? _marketEditorScope : _havenEditorScope;
        var rows = DraftEvidence;
        var read = CaptureRead(nameof(EvidenceCriterion), nameof(EvidenceDescription), nameof(EvidenceUrl), nameof(EvidenceLicense));
        bool OriginalTarget() => ReferenceEquals(editor, IsMarket ? _marketEditorScope : _havenEditorScope)
            && ReferenceEquals(rows, DraftEvidence);
        read.TargetCurrent = OriginalTarget;
        var added = new PlaceEvidenceDto(Guid.NewGuid(), criterion, description, url, license, DateTimeOffset.UtcNow, null);
        rows.Add(added); // The original row is appended once; its observers may publish later input.
        read.TargetCurrent = () => OriginalTarget() && rows.Any(item => ReferenceEquals(item, added));
        // Preserve the original chained-setter order, fencing every borrowed prewrite notice.
        if (!ConsumeAddedEvidenceInput(read, nameof(EvidenceLicense), ref _evidenceLicense, license,
            () => OnEvidenceLicenseChanging(""), () => OnEvidenceLicenseChanging(license, ""),
            () => OnEvidenceLicenseChanged(""), () => OnEvidenceLicenseChanged(license, ""))) return;
        if (!ConsumeAddedEvidenceInput(read, nameof(EvidenceUrl), ref _evidenceUrl, url,
            () => OnEvidenceUrlChanging(""), () => OnEvidenceUrlChanging(url, ""),
            () => OnEvidenceUrlChanged(""), () => OnEvidenceUrlChanged(url, ""))) return;
        if (!ConsumeAddedEvidenceInput(read, nameof(EvidenceDescription), ref _evidenceDescription, description,
            () => OnEvidenceDescriptionChanging(""), () => OnEvidenceDescriptionChanging(description, ""),
            () => OnEvidenceDescriptionChanged(""), () => OnEvidenceDescriptionChanged(description, ""))) return;
        ConsumeAddedEvidenceInput(read, nameof(EvidenceCriterion), ref _evidenceCriterion, criterion,
            () => OnEvidenceCriterionChanging(""), () => OnEvidenceCriterionChanging(criterion, ""),
            () => OnEvidenceCriterionChanged(""), () => OnEvidenceCriterionChanged(criterion, ""));
    }
    private bool ConsumeAddedEvidenceInput(ReadPublication read, string name, ref string field, string original,
        Action changing, Action changingWithOriginal, Action changed, Action changedWithOriginal)
    {
        if (!read.Current || !EqualityComparer<string>.Default.Equals(field, original)) return false;
        if (EqualityComparer<string>.Default.Equals(field, "")) return true;
        changing(); if (!read.Current) return false;
        changingWithOriginal(); if (!read.Current) return false;
        read.NotifyBackingChanging(name); if (!read.Current) return false;
        field = "";
        changed(); if (!read.Current) return false;
        changedWithOriginal(); if (!read.Current) return false;
        OnPropertyChanged(name);
        return read.Current;
    }
    [RelayCommand] private Task SaveDraftAsync() => IsMarket ? SaveMarketDraftAsync() : SaveHavenDraftAsync();
    private readonly long _havenMaximumVersion = long.MaxValue;
    private FormRecoverySession<HavenPlaceRawForm>? _havenRecovery;
    private object _havenEditorScope = new();
    private long _havenEditorGeneration, _havenActorRevision;
    private bool _havenGenerationFailed, _havenMemoryClosed, _havenActorRevisionFailed;
    private readonly List<HavenPlaceSubmission> _havenSubmissions = new(16);
    internal FormRecoverySession<HavenPlaceRawForm>? HavenRecovery => _havenRecovery;
    internal IReadOnlyList<HavenPlaceSubmission> HavenSubmissions => _havenSubmissions.AsReadOnly();
    internal Exception? HavenCaptureFailure { get; private set; }
    internal Exception? FirstHavenCaptureFailure { get; private set; }
    internal Exception? HavenClosedSnapshotFailure { get; private set; }
    internal sealed class HavenPlaceSubmission(FeaturePublication publication, FormRecoverySession<HavenPlaceRawForm> recovery,
        FormRecoverySession<HavenPlaceRawForm>.OwnedInputStamp inputStamp, HavenDraftValues values, PlatformClient? client, AccountDto? account, ProfileDto? profile,
        object editorScope, PlaceDto? originalPlace, CancellationToken token, string fingerprint)
    {
        internal FeaturePublication Publication { get; } = publication;
        internal FormRecoverySession<HavenPlaceRawForm> Recovery { get; } = recovery;
        internal FormRecoverySession<HavenPlaceRawForm>.OwnedInputStamp InputStamp { get; } = inputStamp;
        internal HavenDraftValues Values { get; } = values;
        internal HavenCapturePrefix CapturePrefix { get; set; } = null!;
        internal PlatformClient? OriginalClient { get; } = client;
        internal AccountDto? OriginalAccount { get; } = account;
        internal ProfileDto? OriginalProfile { get; } = profile;
        internal object OriginalEditorScope { get; } = editorScope;
        internal PlaceDto? OriginalEditingPlace { get; private set; } = originalPlace;
        internal void ReleaseConsumedEditingPlace() => OriginalEditingPlace = null;
        internal Guid? ExpectedEditingId { get; set; } = values.EditingId;
        internal long? ExpectedRevision { get; set; } = values.Revision;
        internal PlaceDto? ExpectedEditingPlace { get; set; } = originalPlace;
        internal CancellationToken OriginalToken { get; } = token;
        internal string SubmittedFingerprint { get; } = fingerprint;
        internal FormRecoverySession<HavenPlaceRawForm>.OriginalAction Action { get; set; } = null!;
        internal FormRecoverySession<HavenPlaceRawForm>.CaptureAdmission? CaptureAdmission { get; set; }
        internal Task? CommandTask { get; set; } // Exact returned envelope, distinct from original producer/full Task.
        internal FormRecoverySession<HavenPlaceRawForm>.ReturnFacts? CleanSaveReturns { get; set; }
        internal PlaceDto? SavedBaselineAcknowledgement { get; set; }
        internal bool ResponseRejected { get; set; }
        internal PlaceInput? ParsedRequest { get; set; }
        internal Task<PlaceDto>? SendTask { get; set; }
        internal Task? ProducerTask { get; private set; }
        internal PlaceDto? ReturnedValue { get; private set; }
        internal bool ReturnObserved { get; private set; }
        internal Exception? FirstFailure { get; private set; }
        internal object? FirstFailureReceiver { get; private set; }
        internal Exception? BookkeepingFailure { get; private set; }
        internal Exception? RequiredSendBindingFailure { get; private set; }
        internal Exception? RequiredSendFailure { get; private set; }
        internal Exception? RequiredSendBindingReportingFailure { get; private set; }
        internal Exception? RequiredSendFailureReportingFailure { get; private set; }
        internal Exception? ReturnObservationReportingFailure { get; private set; }
        private Exception? _lastRecorded;
        internal void RetainProducer(Task actual)
        {
            ProducerTask = actual;
            try { Recovery.RetainActionTask(Action, actual); }
            catch (Exception error) { BookkeepingFailure ??= error; }
        }
        internal void BindRequiredSend()
        {
            try { if (CleanSaveReturns is { } facts) Recovery.RetainRequiredTask(facts, 0, SendTask!); }
            catch (Exception error)
            {
                // Direct custody only: no fallible reporting before the received Send is joined.
                RequiredSendBindingFailure = error;
                BookkeepingFailure ??= error;
                if (FirstFailure is null) { FirstFailure = error; FirstFailureReceiver = Recovery; }
            }
        }
        internal void ReportRequiredSendBindingFailure()
        {
            if (RequiredSendBindingFailure is { } error) RecordFailure(Recovery, error);
        }
        internal void RecordRequiredSendFailure(Exception error)
        {
            RequiredSendFailure = error; // Retain the actual child failure before reporting an earlier error.
            ReportRequiredSendBindingFailure();
            RecordFailure(OriginalClient!, error);
        }
        internal void ObserveReturn(PlaceDto actual)
        {
            ReturnedValue = actual; ReturnObserved = true;
            try { Recovery.ObserveActionReturn(Action, actual); BookkeepingFailure ??= Action.BookkeepingFailure; }
            catch (Exception error) { ReturnObservationReportingFailure = error; BookkeepingFailure ??= error; }
        }
        internal Exception? RecordFailure(object receiver, Exception error)
        {
            FirstFailure ??= error; FirstFailureReceiver ??= receiver;
            if (ReferenceEquals(_lastRecorded, error)) return null;
            _lastRecorded = error;
            try { if (Action is { } frame) Recovery.RecordActionFailure(frame, receiver, error); }
            catch (Exception bookkeeping)
            {
                BookkeepingFailure ??= bookkeeping;
                if (ReferenceEquals(error, RequiredSendBindingFailure)) RequiredSendBindingReportingFailure ??= bookkeeping;
                if (ReferenceEquals(error, RequiredSendFailure)) RequiredSendFailureReportingFailure ??= bookkeeping;
                return bookkeeping;
            }
            return null;
        }
    }
    private void InitializeHavenMemory()
    {
        if (IsMarket) return;
        DraftEvidence.CollectionChanged += OnHavenEvidenceChanged;
        _locale.Changed += OnHavenLocaleChanged;
        Session.PropertyChanging += OnHavenActorChanging;
        Session.PropertyChanged += OnHavenActorChanged;
        CaptureHavenInput();
    }
    private void OnHavenActorChanging(object? sender, System.ComponentModel.PropertyChangingEventArgs args)
    {
        if (args.PropertyName is not (nameof(Session.Account) or nameof(Session.CurrentProfile))) return;
        try { _havenActorRevision = checked(_havenActorRevision + 1); }
        catch (Exception error) { _havenActorRevisionFailed = true; _havenGenerationFailed = true; FirstHavenCaptureFailure ??= error; HavenCaptureFailure = error; }
    }
    private void OnHavenActorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    { if (args.PropertyName is nameof(Session.Account) or nameof(Session.CurrentProfile)) CaptureHavenInput(); }
    private void OnHavenEvidenceChanged(object? sender, NotifyCollectionChangedEventArgs args) => CaptureHavenInput();
    private void OnHavenLocaleChanged(object? sender, EventArgs args) => CaptureHavenInput();
    private void CaptureDiscoveryInput() { CaptureMarketInput(); CaptureHavenInput(); }
    private HavenDraftValues CaptureHavenInput(bool required = false)
    {
        if (IsMarket) return null!;
        try
        {
            if (_havenMemoryClosed || IsDisposed || _havenGenerationFailed)
                throw new InvalidOperationException(AppText.Get("ui.save.or.discard.the.current.draft.first"));
            var raw = new HavenPlaceRawForm(Name, Description, CountryCode, Region, ExperienceType,
                WildlifePolicy, NoZooOrCaptiveEntertainment, Accessibility, VisitorGuidance,
                EvidenceCriterion, EvidenceDescription, EvidenceUrl, EvidenceLicense,
                PriceText, Currency, Tags, Availability, Category, IsEditing, _editingId, _revision,
                new(_editingPlace?.Latitude, _editingPlace?.Longitude, _editingPlace?.SensitiveCoordinates ?? true),
                new(Session.Account?.AccountId, Session.CurrentProfile?.Id, Session.ConfiguredGateway,
                    Session.ContextVersion, _havenEditorGeneration, _havenActorRevision, _locale.Preferences.ContentLanguage), DraftEvidence);
            var values = CopyHavenValues(raw);
            var domain = PrepareHavenHistoryDomain();
            FormRecoverySession<HavenPlaceRawForm>.OwnedInputStamp accepted;
            if (_havenRecovery is null)
            {
                _havenRecovery = new(this, raw, originalStore: null, maximumVersion: _havenMaximumVersion,
                    retentionPolicy: HavenRetention, retentionScope: _havenRetentionScope,
                    sameOriginalFamilyRoot: this, originalHistoryUseIdentity: domain.Use);
                if (!_havenRecovery.TryGetOwnedInputStamp(out var initial))
                    throw new InvalidOperationException("The original Haven input stamp was not received.");
                accepted = initial;
            }
            else accepted = _havenRecovery.AcceptOwnedInput(raw);
            _havenAcceptedSession = _havenRecovery; _havenAcceptedStamp = accepted; _havenAcceptedValues = values;
            HavenCaptureFailure = null; return values;
        }
        catch (Exception error)
        { FirstHavenCaptureFailure ??= error; HavenCaptureFailure = error; if (required) throw; return null!; }
    }
    private void ResetHavenEditorMemory() => ResetHavenEditorMemory(null);
    private void ResetHavenEditorMemory(Action<object>? recordOwnedEditor)
    {
        if (IsMarket) return;
        var previous = _havenRecovery;
        previous?.CloseInput();
        _havenRecovery = null; _havenHistoryDomain = null;
        _havenAcceptedSession = null; _havenAcceptedStamp = null; _havenAcceptedValues = null;
        _havenEditorScope = new(); recordOwnedEditor?.Invoke(_havenEditorScope);
        if (!_havenGenerationFailed) HavenCaptureFailure = null;
        try { _havenEditorGeneration = checked(_havenEditorGeneration + 1); }
        catch (Exception error) { _havenGenerationFailed = true; FirstHavenCaptureFailure ??= error; HavenCaptureFailure = error; }
        if (previous is not null)
        {
            try
            {
                if (previous.TryGetOwnedInputStamp(out var exactCurrent))
                    previous.TryRelinquishClosedInput(this, exactCurrent, out _);
            }
            catch (Exception error) { HavenClosedSnapshotFailure ??= error; }
            // Optional own-root reporting never blocks the genuine replacement or retires captured work.
        }
    }
    internal void CloseHavenMemoryInput()
    { if (!IsMarket) { _havenMemoryClosed = true; _havenRecovery?.CloseInput(); } }
    private bool OriginalHavenEditor(HavenPlaceSubmission work, bool requireReady = true) => !IsDisposed && !_havenMemoryClosed && !_havenActorRevisionFailed
        && ReferenceEquals(work.Recovery, _havenRecovery) && ReferenceEquals(work.OriginalEditorScope, _havenEditorScope)
        && ReferenceEquals(work.OriginalClient, Session.Client) && ReferenceEquals(work.OriginalAccount, Session.Account)
        && ReferenceEquals(work.OriginalProfile, Session.CurrentProfile) && work.OriginalToken == ContextToken
        && work.Values.Context.ActorPublicationRevision == _havenActorRevision
        && work.Values.Context.ContextVersion == Session.ContextVersion && work.Values.Context.Gateway == Session.ConfiguredGateway
        && work.ExpectedEditingId == _editingId && work.ExpectedRevision == _revision
        && ReferenceEquals(work.ExpectedEditingPlace, _editingPlace) && work.Values.IsEditing == IsEditing
        && (!requireReady || Session.IsContextReady && !Session.IsChangingContext);
    private void RequireOriginalHavenEditor(HavenPlaceSubmission work)
    {
        work.OriginalToken.ThrowIfCancellationRequested();
        if (!OriginalHavenEditor(work)) throw new InvalidOperationException(AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"));
    }
    partial void OnWildlifePolicyChanged(string value) => CaptureHavenInput();
    partial void OnNoZooOrCaptiveEntertainmentChanged(bool value) => CaptureHavenInput();
    partial void OnAccessibilityChanged(string value) => CaptureHavenInput();
    partial void OnVisitorGuidanceChanged(string value) => CaptureHavenInput();
    partial void OnEvidenceDescriptionChanged(string value) => CaptureHavenInput();
    partial void OnEvidenceUrlChanged(string value) => CaptureHavenInput();
    partial void OnEvidenceLicenseChanged(string value) => CaptureHavenInput();
    private Task SaveHavenDraftAsync()
    {
        if (IsDisposed || _havenMemoryClosed) return Task.CompletedTask;
        var publication = CapturePublication();
        var originalActor = _havenActorRevision; var originalEditor = _havenEditorScope;
        bool CurrentEntry() => IsCurrentPublication(publication) && !_havenMemoryClosed
            && originalActor == _havenActorRevision && ReferenceEquals(originalEditor, _havenEditorScope);
        if (RefuseHavenAdmissionFailure(publication, CurrentEntry)) return Task.CompletedTask;
        RetireCompletedHavenSaves();
        var previousSetup = _havenSaveSetupBorrow; _havenSaveSetupBorrow = new object();
        try
        {
            HavenPlaceSubmission? work; var capacityRefused = false;
            try
            {
                var values = CaptureHavenInput(required: true);
                if (!CurrentEntry()) return Task.CompletedTask;
                work = CaptureBoundedHavenSubmission(publication, values, out capacityRefused);
            }
            catch (Exception error)
            {
                FirstHavenCaptureFailure ??= error; HavenCaptureFailure = error;
                if (!IsDisposed) TryPublishStatus(publication, error.Message, CurrentEntry);
                return Task.CompletedTask; // No real producer or Send entered.
            }
            if (work is null)
            {
                if (!RefuseHavenAdmissionFailure(publication, CurrentEntry) && capacityRefused)
                    PublishHavenCaptureFeedback(publication, CurrentEntry, AppText.Get("ui.form.custody.full"));
                return Task.CompletedTask;
            }
            try
            {
                var command = AdmitOperation(() =>
            {
                try { if (work.CleanSaveReturns is { } facts) work.Recovery.BeginOriginalProducer(facts); }
                catch (Exception error) { work.RecordFailure(work.Recovery, error); throw; }
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var actual = SaveHavenCoreAsync(work, entered.Task);
                work.RetainProducer(actual); // Original full Task is direct before fallible common bookkeeping.
                entered.SetResult();
                return actual;
            }, () => TryPublishStatus(publication, AppText.Get("retry"), CurrentEntry));
                work.CommandTask = command;
                return command;
            }
            catch (Exception error) { work.RecordFailure(this, error); throw; }
        }
        finally { _havenSaveSetupBorrow = previousSetup; }
    }
    private async Task SaveHavenCoreAsync(HavenPlaceSubmission work, Task entered)
    {
        await entered;
        var ct = work.OriginalToken;
        var busyAttempted = false;
        Exception? openingFailure = null;
        try
        {
            // Original authenticated save admission/status policy; one original AdmitOperation owner.
            if (IsDisposed || IsBusy) return;
            if (Session.IsChangingContext || !Session.IsContextReady)
            { TryPublishStatus(work.Publication, AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"), () => OriginalHavenEditor(work, requireReady: false)); return; }
            if (Session.Client is null)
            { TryPublishStatus(work.Publication, AppText.Get("ui.configure.a.gateway.in.profile.local.projects.remain.available"), () => OriginalHavenEditor(work, requireReady: false)); return; }
            if (!Session.IsSignedIn || Session.CurrentProfile is null)
            { TryPublishStatus(work.Publication, AppText.Get("ui.sign.in.and.select.a.profile.for.this.action"), () => OriginalHavenEditor(work, requireReady: false)); return; }
            RequireOriginalHavenEditor(work);
            busyAttempted = true;
            var busyEntered = false;
            try { busyEntered = TryEnterBusy(work.Publication, () => OriginalHavenEditor(work)); }
            catch (Exception error) { openingFailure = error; work.RecordFailure(this, error); throw; }
            if (IsDisposed && busyEntered) return;
            try
            {
                RequireOriginalHavenEditor(work);
                if (!busyEntered) return;
                var raw = work.Values;
                var input = new PlaceInput(raw.Name!, raw.Description!, raw.CountryCode!.ToUpperInvariant(), raw.Region!,
                    raw.Coordinates.Latitude, raw.Coordinates.Longitude, raw.Coordinates.SensitiveCoordinates,
                    raw.ExperienceType!, raw.WildlifePolicy!, raw.Accessibility!, raw.VisitorGuidance!,
                    raw.Context.ContentLanguage!, raw.Evidence.Select(row => row is null ? null! : row.ToDto()).ToArray(), raw.Revision)
                { NoZooOrCaptiveEntertainment = raw.NoZooOrCaptiveEntertainment };
                work.ParsedRequest = input;
                RequireOriginalHavenEditor(work);
                PlaceDto item;
                try
                {
                    try { if (work.CleanSaveReturns is { } entering) work.Recovery.BeginRequiredReturn(entering, 0); }
                    catch (Exception error) { work.RecordFailure(work.Recovery, error); throw; }
                    var send = work.OriginalClient!.SendAsync<PlaceDto>(raw.EditingId is null ? HttpMethod.Post : HttpMethod.Put,
                        raw.EditingId is { } id ? $"api/v1/app-services/places/{id:D}" : "api/v1/app-services/places", input, ct);
                    work.SendTask = send;
                    work.BindRequiredSend();
                    try { item = await send; }
                    catch (Exception error) { work.RecordRequiredSendFailure(error); throw; }
                }
                catch (Exception error) { work.RecordFailure(work.OriginalClient!, error); throw; }
                work.ObserveReturn(item);
                work.ReportRequiredSendBindingFailure();
                ct.ThrowIfCancellationRequested();
                if (!OriginalHavenEditor(work)) return;
                RequireReturnedHavenBaseline(work, item);
                if (!OriginalHavenEditor(work)) return;
                // Commit facts/identity use the submitted original tuple before borrowed publications.
                _editingPlace = item; _editingId = item.Id; _revision = item.Revision;
                work.ExpectedEditingPlace = item; work.ExpectedEditingId = item.Id; work.ExpectedRevision = item.Revision;
                _saved = work.SubmittedFingerprint;
                work.SavedBaselineAcknowledgement = item; // This validated DTO actually became the next Save baseline.
                CaptureHavenInput();
                PublishHavenPlace(work, item);
                if (OriginalHavenEditor(work)) TryPublishStatus(work.Publication, AppText.Get("ui.draft.saved.to.the.server.publication.and.curation.are.separate"), () => OriginalHavenEditor(work));
            }
            catch (Exception error) when (work.ReturnObserved)
            {
                work.RecordFailure(this, error);
                if (OriginalHavenEditor(work) && !ct.IsCancellationRequested)
                    TryPublishStatus(work.Publication, work.SavedBaselineAcknowledgement is not null
                        ? AppText.Get("ui.draft.saved.to.the.server.publication.and.curation.are.separate") + " "
                            + AppText.Get("ui.save.or.discard.the.current.draft.first")
                        : AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), () => OriginalHavenEditor(work));
            }
            catch (OperationCanceledException error) when (ct.IsCancellationRequested) { work.RecordFailure(this, error); }
            catch (PlatformApiException error)
            { work.RecordFailure(this, error); if (!IsDisposed && !ct.IsCancellationRequested) TryPublishStatus(work.Publication, error.Problem.Detail ?? error.Problem.Title, () => OriginalHavenEditor(work)); }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or NotSupportedException)
            { work.RecordFailure(this, error); if (!IsDisposed && !ct.IsCancellationRequested) TryPublishStatus(work.Publication, error.Message, () => OriginalHavenEditor(work)); }
            catch (Exception error)
            { work.RecordFailure(this, error); if (!IsDisposed && !ct.IsCancellationRequested) TryPublishStatus(work.Publication, AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), () => OriginalHavenEditor(work)); }
        }
        catch (Exception error) { work.RecordFailure(this, error); throw; }
        finally
        {
            if (busyAttempted && !IsDisposed && ct == ContextToken)
            {
                try { ReleaseBusy(work.Publication); }
                catch (Exception cleanup)
                {
                    work.RecordFailure(this, cleanup);
                    if (openingFailure is not null) throw new AggregateException("Haven save publication and reset failed.", openingFailure, cleanup);
                    throw;
                }
            }
        }
    }
    private void PublishHavenPlace(HavenPlaceSubmission work, PlaceDto item)
    {
        if (!OriginalHavenEditor(work) || EqualityComparer<PlaceDto?>.Default.Equals(Place, item)) return;
        OnPropertyChanging(nameof(Place));
        if (!OriginalHavenEditor(work)) return;
        // The original returned place/listing owner has already rechecked its input/context after PropertyChanging and controls the following notifications.
        _place = item;
        OnPlaceChanged(item);
        OnPropertyChanged(nameof(Place));
    }
    private Task SaveMarketDraftAsync()
    {
        if (IsDisposed || _marketMemoryClosed) return Task.CompletedTask;
        var publication = CapturePublication();
        var originalActor = _marketActorRevision; var originalEditor = _marketEditorScope;
        bool CurrentEntry() => IsCurrentPublication(publication) && !_marketMemoryClosed
            && originalActor == _marketActorRevision && ReferenceEquals(originalEditor, _marketEditorScope);
        if (RefuseMarketAdmissionFailure(publication, CurrentEntry)) return Task.CompletedTask;
        RetireCompletedMarketSaves();
        var previousSetup = _marketSaveSetupBorrow; _marketSaveSetupBorrow = new object();
        try
        {
            MarketListingSubmission work;
            try
            {
                var values = CaptureMarketInput(required: true);
                if (!CurrentEntry()) return Task.CompletedTask;
                var recovery = _marketRecovery!;
                var captured = CaptureMarketListing(recovery, values, stamp => new MarketListingSubmission(publication, recovery, stamp, values,
                    Session.Client, Session.Account, Session.CurrentProfile, _marketEditorScope, ContextToken,
                    CultureInfo.ReadOnly((CultureInfo)_locale.FormattingCulture.Clone()), Fingerprint()), publication, CurrentEntry);
                if (captured is null) return Task.CompletedTask;
                work = captured;
            }
            catch (Exception error)
            {
                FirstMarketCaptureFailure ??= error; MarketCaptureFailure = error;
                if (!IsDisposed) TryPublishStatus(publication, error.Message, CurrentEntry);
                return Task.CompletedTask; // No actual producer or request entered.
            }
            try
            {
                var command = AdmitOperation(() =>
            {
                // Publish the real full Task before any busy observer or original request can run.
                try { if (work.CleanSaveReturns is { } facts) work.Recovery.BeginOriginalProducer(facts); }
                catch (Exception error) { work.RecordFailure(work.Recovery, error); throw; }
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var actual = SaveMarketCoreAsync(work, entered.Task);
                work.RetainProducer(actual); // Direct field first; common bookkeeping cannot abandon the Task.
                entered.SetResult();
                return actual;
            }, () => TryPublishStatus(publication, AppText.Get("retry"), CurrentEntry));
                work.CommandTask = command;
                return command;
            }
            catch (Exception error) { work.RecordFailure(this, error); throw; }
        }
        finally { _marketSaveSetupBorrow = previousSetup; }
    }
    private async Task SaveMarketCoreAsync(MarketListingSubmission work, Task entered)
    {
        await entered;
        var ct = work.OriginalToken;
        var busyAttempted = false;
        var saveDispatched = false;
        var priceParserRefused = false;
        Exception? openingFailure = null;
        try
        {
            // The original authenticated RequestAsync admission and status policy, for this one save.
            if (IsDisposed || IsBusy) return;
            if (Session.IsChangingContext || !Session.IsContextReady)
            { var msg = AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"); PublishMarketSaveFeedback(work, msg, null, false, "", requireReady: false); TryPublishStatus(work.Publication, msg, () => OriginalMarketEditor(work, requireReady: false)); return; }
            if (Session.Client is null)
            { var msg = AppText.Get("ui.configure.a.gateway.in.profile.local.projects.remain.available"); PublishMarketSaveFeedback(work, msg, null, false, "", requireReady: false); TryPublishStatus(work.Publication, msg, () => OriginalMarketEditor(work, requireReady: false)); return; }
            if (!Session.IsSignedIn || Session.CurrentProfile is null)
            { var msg = AppText.Get("ui.sign.in.and.select.a.profile.for.this.action"); PublishMarketSaveFeedback(work, msg, null, false, "", requireReady: false); TryPublishStatus(work.Publication, msg, () => OriginalMarketEditor(work, requireReady: false)); return; }
            RequireOriginalMarketEditor(work);
            busyAttempted = true;
            var busyEntered = false;
            try { busyEntered = TryEnterBusy(work.Publication, () => OriginalMarketEditor(work)); }
            catch (Exception error) { openingFailure = error; work.RecordFailure(this, error); throw; }
            if (IsDisposed && busyEntered) return;
            try
            {
                RequireOriginalMarketEditor(work);
                if (!busyEntered) return;
                var raw = work.Values;
                if (raw.EditingId is not null && raw.ProofRevision != raw.Revision)
                { var msg = AppText.Get("ui.market.proof.load.before.save"); PublishMarketSaveFeedback(work, msg, null, false, ""); TryPublishStatus(work.Publication, msg, () => OriginalMarketEditor(work)); return; }
                decimal? price = null;
                if (!string.IsNullOrWhiteSpace(raw.PriceText))
                {
                    if (!ListingPrice.TryParseLocalized(raw.PriceText, work.OriginalNumberCulture, out var parsed))
                    {
                        priceParserRefused = true;
                        throw new ArgumentException(AppText.Get("ui.enter.a.price.using.your.selected.regional.number.format"));
                    }
                    price = parsed;
                }
                var input = new ListingInput(raw.Name!, raw.Description!, raw.Category!, "IN", raw.Region!, price, "INR",
                    raw.Context.ContentLanguage!, raw.Tags!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    raw.Revision, raw.Availability!)
                { Product = new(raw.ProductName!, raw.ScientificName, raw.RegulatoryIdentifier),
                    EligibilityEvidence = raw.Proof.Select(row => row is null ? null! : row.ToInput()).ToArray() };
                work.ParsedRequest = input;
                RequireOriginalMarketEditor(work);
                PublishMarketSaveFeedback(work, AppText.Get("ui.market.save.ongoing"), null, false, "");
                ListingDto item;
                try
                {
                    try { if (work.CleanSaveReturns is { } entering) work.Recovery.BeginRequiredReturn(entering, 0); }
                    catch (Exception error) { work.RecordFailure(work.Recovery, error); throw; }
                    saveDispatched = true;
                    var send = work.OriginalClient!.SendAsync<ListingDto>(raw.EditingId is null ? HttpMethod.Post : HttpMethod.Put,
                        raw.EditingId is { } id ? $"api/v1/app-services/listings/{id:D}" : "api/v1/app-services/listings", input, ct);
                    work.SendTask = send;
                    work.BindRequiredSend();
                    try { item = await send; }
                    catch (Exception error) { work.RecordRequiredSendFailure(error); throw; }
                }
                catch (Exception error) { work.RecordFailure(work.OriginalClient!, error); throw; }
                work.ObserveReturn(item); // Exact known return before cancellation or any borrowed publication.
                work.ReportRequiredSendBindingFailure();
                ct.ThrowIfCancellationRequested();
                if (!OriginalMarketEditor(work)) return;
                RequireReturnedMarketBaseline(work, item);
                if (!OriginalMarketEditor(work)) return;
                // Known original-context commit/baseline precedes fallible Listing/property callbacks.
                // The baseline is the submitted tuple, never a later fingerprint recaptured after await.
                _editingId = item.Id; _revision = item.Revision; _proofRevision = item.Revision;
                _saved = work.SubmittedFingerprint;
                work.SavedBaselineAcknowledgement = item; // This validated DTO actually became the next Save baseline.
                RememberMarketSavedProof(work.Values.Proof.Count);
                CaptureMarketInput();
                PublishMarketSaveFeedback(work, AppText.Format("ui.market.save.awaiting.review.0", item.Revision), item.Revision, false, "");
                PublishMarketListing(work, item);
                if (OriginalMarketEditor(work))
                    TryPublishStatus(work.Publication, AppText.Get("ui.draft.saved.to.the.server.publication.and.curation.are.separate"), () => OriginalMarketEditor(work));
            }
            catch (Exception error) when (work.ReturnObserved)
            {
                work.RecordFailure(this, error);
                if (OriginalMarketEditor(work) && !ct.IsCancellationRequested)
                {
                    if (work.SavedBaselineAcknowledgement is { } ack)
                        PublishMarketSaveFeedback(work, AppText.Format("ui.market.save.awaiting.review.0", ack.Revision), ack.Revision, false, "");
                    else
                        PublishMarketSaveFeedback(work, AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), null, false, "");
                    TryPublishStatus(work.Publication, work.SavedBaselineAcknowledgement is not null
                        ? AppText.Get("ui.draft.saved.to.the.server.publication.and.curation.are.separate") + " "
                            + AppText.Get("ui.save.or.discard.the.current.draft.first")
                        : AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), () => OriginalMarketEditor(work));
                }
            }
            catch (OperationCanceledException error) when (ct.IsCancellationRequested) { work.RecordFailure(this, error); }
            catch (PlatformApiException error)
            {
                work.RecordFailure(this, error);
                var problem = error.Problem.Detail ?? error.Problem.Title;
                PublishMarketSaveFeedback(work, problem, null, false, "");
                if (!IsDisposed && !ct.IsCancellationRequested) TryPublishStatus(work.Publication, problem, () => OriginalMarketEditor(work));
            }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or NotSupportedException)
            {
                work.RecordFailure(this, error);
                PublishMarketSaveFeedback(work, error.Message, null, false, priceParserRefused ? error.Message : "");
                if (!IsDisposed && !ct.IsCancellationRequested) TryPublishStatus(work.Publication, error.Message, () => OriginalMarketEditor(work));
            }
            catch (Exception error)
            {
                work.RecordFailure(this, error);
                if (saveDispatched && !ct.IsCancellationRequested && error is HttpRequestException or OperationCanceledException)
                    PublishMarketSaveFeedback(work, AppText.Get("ui.market.save.confirmation.unavailable"), null, true, "");
                else
                    PublishMarketSaveFeedback(work, AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), null, false, "");
                if (!IsDisposed && !ct.IsCancellationRequested) TryPublishStatus(work.Publication, AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), () => OriginalMarketEditor(work));
            }
        }
        catch (Exception error) { work.RecordFailure(this, error); throw; }
        finally
        {
            if (busyAttempted && !IsDisposed && ct == ContextToken)
            {
                try { ReleaseBusy(work.Publication); }
                catch (Exception cleanup)
                {
                    work.RecordFailure(this, cleanup);
                    if (openingFailure is not null) throw new AggregateException("Market save publication and reset failed.", openingFailure, cleanup);
                    throw;
                }
            }
        }
    }
    private void PublishMarketListing(MarketListingSubmission work, ListingDto item)
    {
        if (!OriginalMarketEditor(work) || EqualityComparer<ListingDto?>.Default.Equals(Listing, item)) return;
        OnPropertyChanging(nameof(Listing));
        if (!OriginalMarketEditor(work)) return;
        // The original returned place/listing owner has already rechecked its input/context after PropertyChanging and controls the following notifications.
        _listing = item;
        OnListingChanged(item);
        OnPropertyChanged(nameof(Listing));
    }
    [RelayCommand] private Task PreparePublicationAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var id = _editingId; var revision = _revision;
        var savedListing = Listing; var savedPlace = _editingPlace ?? Place;
        var editor = IsMarket ? _marketEditorScope : _havenEditorScope;
        var marketInput = _marketInputRevision; var havenRecovery = _havenRecovery;
        var havenInput = havenRecovery is not null && havenRecovery.TryGetOwnedInputStamp(out var capturedHavenInput) ? capturedHavenInput : null;
        var captureFailure = IsMarket ? MarketCaptureFailure : HavenCaptureFailure;
        var closed = IsMarket ? _marketMemoryClosed : _havenMemoryClosed;
        var exhausted = IsMarket ? _marketGenerationFailed : _havenGenerationFailed;
        var read = CaptureRead(nameof(IsEditing), nameof(Name), nameof(Description), nameof(PriceText),
            nameof(CountryCode), nameof(Currency), nameof(Tags), nameof(Availability), nameof(Region), nameof(Category),
            nameof(ExperienceType), nameof(WildlifePolicy), nameof(Accessibility), nameof(VisitorGuidance),
            nameof(NoZooOrCaptiveEntertainment), nameof(ProductName), nameof(ScientificName), nameof(RegulatoryIdentifier),
            nameof(EvidenceCriterion), nameof(EvidenceDescription), nameof(EvidenceUrl), nameof(EvidenceLicense),
            nameof(ProofKind), nameof(ProofDescription), nameof(ProofObservedUtc), nameof(ProofExpiresUtc),
            nameof(EnquiryBody), nameof(ReplyBody), nameof(UploadedProof));
        read.TargetCurrent = () => ReferenceEquals(editor, IsMarket ? _marketEditorScope : _havenEditorScope)
            && id == _editingId && revision == _revision && (IsMarket ? marketInput == _marketInputRevision
                : ReferenceEquals(havenRecovery, _havenRecovery) && (havenRecovery is null ? havenInput is null
                    : havenRecovery.TryGetOwnedInputStamp(out var currentHavenInput) && ReferenceEquals(havenInput, currentHavenInput)))
            && ReferenceEquals(captureFailure, IsMarket ? MarketCaptureFailure : HavenCaptureFailure)
            && closed == (IsMarket ? _marketMemoryClosed : _havenMemoryClosed)
            && exhausted == (IsMarket ? _marketGenerationFailed : _havenGenerationFailed);
        var actor = (read.Publication.Profile as ProfileDto)?.Id;
        var savedResource = IsMarket ? SavedResourceDisplay.CaptureListing(savedListing, id, revision, actor)
            : SavedResourceDisplay.CapturePlace(savedPlace, id, revision, actor);
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (HasDraft || id is null || revision is null)
            { current.Status(AppText.Get("ui.save.this.exact.draft.before.publication")); return; }
            const string area = "app-services"; var resource = IsMarket ? "listings" : "places";
            var action = await client.SendAsync<PreparedActionDto>(HttpMethod.Post,
                $"api/v1/{area}/{resource}/{id.Value:D}/prepare-publication", new RevisionRequest(revision.Value), ct);
            returned = true;
            current.Step(() => Review.PresentOwned(area, action,
                presentationCurrent: () => current.Current && Session.IsContextReady && !Session.IsChangingContext, savedResource: savedResource));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task PrepareEnquiryAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var listing = Listing; var place = Place; var body = EnquiryBody;
        var editor = IsMarket ? _marketEditorScope : _havenEditorScope;
        var read = CaptureRead(IsMarket ? nameof(Listing) : nameof(Place), nameof(EnquiryBody));
        read.TargetCurrent = () => ReferenceEquals(editor, IsMarket ? _marketEditorScope : _havenEditorScope);
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (Session.Policy.IsMinor)
            { current.Status(AppText.Get("ui.enquiries.are.available.to.eligible.adults.only")); return; }
            var id = IsMarket ? listing?.Id : place?.Id; var revision = IsMarket ? listing?.Revision : place?.Revision;
            if (id is null || revision is null) return;
            const string area = "app-services"; var resource = IsMarket ? "listings" : "places";
            var action = await client.SendAsync<PreparedActionDto>(HttpMethod.Post,
                $"api/v1/{area}/{resource}/{id.Value:D}/prepare-enquiry", new EnquiryInput(body, revision.Value), ct);
            returned = true;
            current.Step(() => Review.PresentOwned(area, action,
                presentationCurrent: () => current.Current && Session.IsContextReady && !Session.IsChangingContext));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task LoadEnquiriesAsync() => LoadEnquiriesPageAsync(false);
    [RelayCommand] private Task MoreEnquiriesAsync() => LoadEnquiriesPageAsync(true);
    private Task LoadEnquiriesPageAsync(bool append)
    {
        if (IsDisposed) return Task.CompletedTask;
        var requestedCursor = append ? _enquiryCursor : null; var account = Session.Account; var profile = Session.CurrentProfile;
        var selectedEnquiry = Enquiry; var read = CaptureRead(); var selection = CaptureRead(nameof(Enquiry));
        selection.TargetCurrent = () => read.Current;
        read.WatchRows(Enquiries, () => Enquiries);
        read.WatchRows(PlaceEnquiries, () => PlaceEnquiries);
        return StartRead(read, async (current, client, ct) =>
        {
        if (append && requestedCursor is null) return;
        bool IsCurrentContext() => current.Current;
        if (account is null || profile is null || !IsCurrentContext()) return;
        var query = "?limit=20" + (requestedCursor is null ? "" : "&cursor=" + Uri.EscapeDataString(requestedCursor));
        if (!IsMarket)
        {
            var places = await client.GetAsync<Page<PlaceEnquiryDto>>("api/v1/app-services/place-enquiries" + query, ct);
            ct.ThrowIfCancellationRequested(); if (!IsCurrentContext()) return;
            ValidateEnquiryPage(places.Items.Length, places.NextCursor, requestedCursor);
            List<PlaceEnquiryDto> mergedPlaces = append ? PlaceEnquiries.ToList() : [];
            foreach (var item in places.Items)
            {
                if (item.Id == Guid.Empty || item.PlaceId == Guid.Empty || item.SenderProfileId == Guid.Empty || item.RecipientProfileId == Guid.Empty
                    || item.SenderProfileId != profile.Id && item.RecipientProfileId != profile.Id)
                    throw new InvalidDataException(AppText.Get("ui.enquiry.page.invalid"));
                var existing = mergedPlaces.FirstOrDefault(message => message.Id == item.Id);
                if (existing is null) mergedPlaces.Add(item);
                else if (existing != item) throw new InvalidDataException(AppText.Get("ui.enquiry.page.invalid"));
            }
            current.Rows(PlaceEnquiries, mergedPlaces, true);
            AcceptReadEnquiryCursor(current, places.NextCursor, PlaceEnquiries.Count);
            current.Status(AppText.Get("ui.enquiry.host.loaded")); return;
        }
        var page = await client.GetAsync<Page<EnquiryDto>>("api/v1/app-services/enquiries" + query, ct);
        ct.ThrowIfCancellationRequested(); if (!IsCurrentContext()) return;
        ValidateEnquiryPage(page.Items.Length, page.NextCursor, requestedCursor);
        List<EnquiryDto> merged = append ? Enquiries.ToList() : [];
        foreach (var item in page.Items)
        {
            ValidateEnquiryDelivery(item);
            if (item.SenderProfileId != profile.Id && item.RecipientProfileId != profile.Id)
                throw new InvalidDataException(AppText.Get("ui.enquiry.delivery.invalid"));
            var index = merged.FindIndex(existing => existing.Id == item.Id);
            if (index < 0) merged.Add(item);
            else
            {
                var existing = merged[index];
                if (!SameEnquiryMessage(existing, item) || existing.DeliveredAtUtc is not null && item.DeliveredAtUtc is not null
                    && existing.DeliveredAtUtc != item.DeliveredAtUtc)
                    throw new InvalidDataException(AppText.Get("ui.enquiry.delivery.invalid"));
                if (existing.DeliveredAtUtc is null && item.DeliveredAtUtc is not null) merged[index] = item;
            }
        }
        current.Rows(Enquiries, merged, true);
        AcceptReadEnquiryCursor(current, page.NextCursor, Enquiries.Count);
        var unconfirmed = false;
        // Fetching a sent message does not establish delivery. A canonical server receipt is required.
        if (!Session.Policy.IsMinor && Session.Policy.CanTrade && profile.CountryCode.Equals("IN", StringComparison.OrdinalIgnoreCase))
        {
            var receivedIds = page.Items.Select(item => item.Id).ToHashSet();
            foreach (var item in merged.Where(item => receivedIds.Contains(item.Id) && item.RecipientProfileId == profile.Id
                && item.SenderProfileId != profile.Id && item.DeliveredAtUtc is null && item.MessageSha256.Length != 0))
            {
                ct.ThrowIfCancellationRequested(); if (!IsCurrentContext()) return;
                try
                {
                    var receipt = await client.AcknowledgeEnquiryDeliveryAsync(item.Id, new(item.MessageSha256), ct);
                    ct.ThrowIfCancellationRequested(); if (!IsCurrentContext()) return;
                    ValidateEnquiryDelivery(receipt);
                    if (!SameEnquiryMessage(receipt, item) || receipt.Status != "delivered" || receipt.DeliveredAtUtc is null)
                        throw new InvalidDataException(AppText.Get("ui.enquiry.delivery.invalid"));
                    var index = Enquiries.ToList().FindIndex(existing => existing.Id == item.Id && SameEnquiryMessage(existing, item));
                    if (index >= 0) current.Step(() => Enquiries[index] = receipt);
                    if (selection.Current && selectedEnquiry is { } selected && SameEnquiryMessage(selected, item))
                        selection.Value(nameof(Enquiry), _enquiry, receipt, () => _enquiry = receipt);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is Aquavelle.Platform.Client.PlatformApiException or HttpRequestException or InvalidDataException or OperationCanceledException)
                {
                    ct.ThrowIfCancellationRequested(); if (!IsCurrentContext()) return;
                    unconfirmed = true; break; // A lost response may already have recorded delivery; refresh instead of guessing or resending here.
                }
            }
        }
        if (IsCurrentContext()) current.Status(AppText.Get(unconfirmed ? "ui.enquiry.delivery.unconfirmed" : "ui.enquiry.delivery.loaded"));
        }, true);
    }
    private void AcceptReadEnquiryCursor(ReadPublication read, string? next, int count)
    {
        read.Step(() => _enquiryCursor = next);
        read.Value(nameof(HasMoreEnquiries), _hasMoreEnquiries, next is not null, () => _hasMoreEnquiries = next is not null);
        read.Value(nameof(HasNoEnquiries), _hasNoEnquiries, count == 0, () => _hasNoEnquiries = count == 0);
    }

    private void AcceptEnquiryCursor(string? next, int count)
    { _enquiryCursor = next; HasMoreEnquiries = next is not null; HasNoEnquiries = count == 0; }
    private static void ValidateEnquiryPage(int count, string? next, string? requested)
    {
        if (count > 20 || next is { Length: > 4096 } || next is not null && string.IsNullOrWhiteSpace(next)
            || requested is not null && next == requested)
            throw new InvalidDataException(AppText.Get("ui.enquiry.page.invalid"));
    }
    private static bool SameEnquiryMessage(EnquiryDto first, EnquiryDto second) => first.Id == second.Id
        && first.ListingId == second.ListingId && first.SenderProfileId == second.SenderProfileId && first.RecipientProfileId == second.RecipientProfileId
        && first.Body == second.Body && first.CreatedAtUtc == second.CreatedAtUtc
        && first.MessageSha256.Equals(second.MessageSha256, StringComparison.OrdinalIgnoreCase);
    private static void ValidateEnquiryDelivery(EnquiryDto item)
    {
        if (item.Id == Guid.Empty || item.ListingId == Guid.Empty || item.SenderProfileId == Guid.Empty || item.RecipientProfileId == Guid.Empty
            || item.Status is not ("sent" or "delivered") || (item.Status == "delivered") != (item.DeliveredAtUtc is not null)
            || item.DeliveredAtUtc is { } delivered && (delivered < item.CreatedAtUtc || delivered.Offset != TimeSpan.Zero)
            || item.MessageSha256 is null || item.Status == "delivered" && item.MessageSha256.Length == 0 || item.MessageSha256.Length != 0 && (item.MessageSha256.Length != 64
                || item.MessageSha256.Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F'))))
            throw new InvalidDataException(AppText.Get("ui.enquiry.delivery.invalid"));
    }
    [RelayCommand] private Task PrepareReplyAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var enquiry = Enquiry; var placeEnquiry = PlaceEnquiry; var body = ReplyBody;
        var editor = IsMarket ? _marketEditorScope : _havenEditorScope;
        var read = CaptureRead(IsMarket ? nameof(Enquiry) : nameof(PlaceEnquiry), nameof(ReplyBody));
        read.TargetCurrent = () => ReferenceEquals(editor, IsMarket ? _marketEditorScope : _havenEditorScope);
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            var id = IsMarket ? enquiry?.Id : placeEnquiry?.Id; if (id is null) return;
            const string area = "app-services"; var resource = IsMarket ? "enquiries" : "place-enquiries";
            var action = await client.SendAsync<PreparedActionDto>(HttpMethod.Post,
                $"api/v1/{area}/{resource}/{id.Value:D}/prepare-reply", new ReplyInput(body), ct);
            returned = true;
            current.Step(() => Review.PresentOwned(area, action,
                presentationCurrent: () => current.Current && Session.IsContextReady && !Session.IsChangingContext));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task ReportPlaceAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var place = Place; var reason = ReportReason; var details = ReportDetails; var editor = _havenEditorScope;
        var read = CaptureRead(nameof(Place), nameof(ReportReason), nameof(ReportDetails));
        read.TargetCurrent = () => ReferenceEquals(editor, _havenEditorScope);
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (place is null) return;
            var payload = ReportSubmissionRules.Validate(reason, details);
            await client.SendAsync(HttpMethod.Post, $"api/v1/app-services/places/{place.Id:D}/report", payload, ct);
            returned = true;
            current.Status(AppText.Get("ui.place.reported.for.curation.review"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private void Back()
    {
        if (IsDisposed) return;
        if (IsEditing)
        {
            var preserve = HasDraft || _editingId is not null || HasPendingUploadWork || Fingerprint() != _saved;
            IsEditing = false;
            if (preserve)
            {
                _hasSuspendedEditorDraft = true;
                OnPropertyChanged(nameof(HasPreservedUnsavedDraft));
                OnPropertyChanged(nameof(HasDraft));
                Status = AppText.Get("ui.market.draft.preserved.on.back");
            }
            return;
        }
        NavigateBackFromDiscovery?.Invoke();
    }
    [RelayCommand] private void ResumeDraft()
    {
        if (IsDisposed || IsEditing || !_hasSuspendedEditorDraft) return;
        _hasSuspendedEditorDraft = false;
        OnPropertyChanged(nameof(HasPreservedUnsavedDraft));
        IsEditing = true;
        OnPropertyChanged(nameof(HasDraft));
    }
    internal void NotifyDepartureHold(bool waiting) =>
        Status = AppText.Get(waiting ? "ui.departure.wait.discovery" : "ui.departure.discovery");
    [RelayCommand] private void DiscardDraft() { if (IsDisposed) return; DiscardDraftCore(); }
    private void DiscardDraftCore()
    {
        var previousBorrow = _discoveryEditorBorrow; _discoveryEditorBorrow = new object();
        try
        {
            ResetMarketEditorMemory(); ResetHavenEditorMemory();
            ResetMarketFeedback();
            _hasSuspendedEditorDraft = false; OnPropertyChanged(nameof(HasPreservedUnsavedDraft));
            IsEditing = false; _editingId = null; _revision = null; _editingPlace = null; _saved = "";
            Name = Description = PriceText = Tags = Region = Category = ExperienceType = WildlifePolicy = Accessibility = VisitorGuidance = "";
            EvidenceCriterion = EvidenceDescription = EvidenceUrl = EvidenceLicense = EnquiryBody = ReplyBody = "";
            CountryCode = IsMarket ? "IN" : _locale.Preferences.CountryCode; Currency = IsMarket ? "INR" : _locale.Preferences.Currency;
            Availability = "available"; DraftEvidence.Clear();
            NoZooOrCaptiveEntertainment = false; ClearListingProof();
        }
        finally { _discoveryEditorBorrow = previousBorrow; }
    }
    private string Fingerprint()
    {
        var values = new System.Text.Json.Nodes.JsonArray(Name, Description, PriceText, CountryCode, Currency, Tags, Availability,
            Region, Category, ExperienceType, WildlifePolicy, Accessibility, VisitorGuidance, NoZooOrCaptiveEntertainment, ProductName, ScientificName, RegulatoryIdentifier);
        foreach (var proof in ListingProof) values.Add(new System.Text.Json.Nodes.JsonArray(proof.Kind, proof.MediaId.ToString(), proof.Description, proof.ObservedAtUtc.ToString("O"), proof.ExpiresAtUtc?.ToString("O")));
        foreach (var item in DraftEvidence) values.Add(new System.Text.Json.Nodes.JsonArray(item.Id.ToString(), item.Criterion, item.Description, item.SourceUrl, item.License));
        return values.ToJsonString();
    }
    private void RememberMarketSavedProof(int count)
    { _marketSavedProofFingerprint = _saved; _marketSavedProofCount = count; }
    private static string? LoadedMarketProofBaseline(string saved, string? provenFingerprint,
        int? provenCount, IReadOnlyList<ListingEvidenceInput> loaded)
    {
        // v1 restoration carries only a string. Never infer its proof segment from a later live array.
        if (saved != provenFingerprint || provenCount is not { } count) return null;
        var values = System.Text.Json.Nodes.JsonNode.Parse(saved) as System.Text.Json.Nodes.JsonArray
            ?? throw new InvalidDataException(AppText.Get("ui.market.proof.revision.changed"));
        const int scalarCount = 17; // The unchanged Fingerprint tuple above, before proof/evidence rows.
        if (count < 0 || values.Count < scalarCount + count)
            throw new InvalidDataException(AppText.Get("ui.market.proof.revision.changed"));
        for (var i = 0; i < count; i++) values.RemoveAt(scalarCount);
        for (var i = 0; i < loaded.Count; i++)
        {
            var proof = loaded[i];
            values.Insert(scalarCount + i, new System.Text.Json.Nodes.JsonArray(proof.Kind, proof.MediaId.ToString(),
                proof.Description, proof.ObservedAtUtc.ToString("O"), proof.ExpiresAtUtc?.ToString("O")));
        }
        return values.ToJsonString();
    }
    public override void ClearPrivateContext()
    {
        var previousBorrow = _discoveryEditorBorrow; _discoveryEditorBorrow = new object();
        try
        {
            var clear = BeginReadRetirement();
            clear.WatchValues(nameof(Listing), nameof(Place), nameof(Enquiry), nameof(PlaceEnquiry), nameof(HasMore), nameof(HasMoreEnquiries), nameof(HasNoEnquiries));
            if (IsMarket) clear.WatchValues(nameof(Query), nameof(BrowseRegion), nameof(BrowseCategory));
            object? clearBrowse = null;
            if (IsMarket) clear.Step(() => { _marketBrowseInput = new object(); clearBrowse = _marketBrowseInput; _marketBrowseResult = null; });
            object? clearEditor = null;
            if (IsMarket) clear.Step(() => ResetMarketEditorMemory(actual => clearEditor = actual));
            else clear.Step(() => ResetHavenEditorMemory(actual => clearEditor = actual));
            clear.TargetCurrent = () => clearEditor is not null && ReferenceEquals(clearEditor, IsMarket ? _marketEditorScope : _havenEditorScope);
            clear.ViewStep(() => RetireEnquiryOrigin());
            clear.Step(() => { _editingId = null; _revision = null; _editingPlace = null; _saved = "";
                _cursor = _enquiryCursor = null; _showingDrafts = false; });
            ClearMediaUploadReview(clear);
            clear.Property(nameof(Listings), () => _readListings = []);
            clear.Property(nameof(Places), () => _readPlaces = []);
            clear.Property(nameof(Enquiries), () => _readEnquiries = []);
            clear.Property(nameof(PlaceEnquiries), () => _readPlaceEnquiries = []);
            clear.Value(nameof(Listing), _listing, (ListingDto?)null, () => _listing = null, changed: () => { clear.NotifyView(nameof(HasListing)); clear.NotifyView(nameof(HasSellerProfile)); }, viewOnly: true);
            clear.Value(nameof(Place), _place, (PlaceDto?)null, () => _place = null, changed: () => { clear.NotifyView(nameof(HasPlace)); clear.NotifyView(nameof(HasHostProfile)); }, viewOnly: true);
            clear.Value(nameof(Enquiry), _enquiry, (EnquiryDto?)null, () => _enquiry = null, viewOnly: true);
            clear.Value(nameof(PlaceEnquiry), _placeEnquiry, (PlaceEnquiryDto?)null, () => _placeEnquiry = null, viewOnly: true);
            clear.Value(nameof(HasPreservedUnsavedDraft), _hasSuspendedEditorDraft, false, () => _hasSuspendedEditorDraft = false, viewOnly: true);
            clear.Value(nameof(IsEditing), _isEditing, false, () => _isEditing = false, changed: () => OnIsEditingChanged(false));
            clear.Value(nameof(Name), _name, "", () => _name = "", changed: () => OnNameChanged(""));
            clear.Value(nameof(Description), _description, "", () => _description = "", changed: () => OnDescriptionChanged(""));
            clear.Value(nameof(PriceText), _priceText, "", () => _priceText = "", changed: () => OnPriceTextChanged(""));
            clear.Value(nameof(Tags), _tags, "", () => _tags = "", changed: () => OnTagsChanged(""));
            clear.Value(nameof(Region), _region, "", () => _region = "", changed: () => OnRegionChanged(""));
            clear.Value(nameof(Category), _category, "", () => _category = "", changed: () => { clear.Step(CaptureDiscoveryInput); clear.Notify(nameof(CategoryChoices)); });
            clear.Value(nameof(ExperienceType), _experienceType, "", () => _experienceType = "", changed: () => { clear.Step(() => CaptureHavenInput()); clear.Notify(nameof(ExperienceChoices)); });
            clear.Value(nameof(WildlifePolicy), _wildlifePolicy, "", () => _wildlifePolicy = "", changed: () => OnWildlifePolicyChanged(""));
            clear.Value(nameof(Accessibility), _accessibility, "", () => _accessibility = "", changed: () => OnAccessibilityChanged(""));
            clear.Value(nameof(VisitorGuidance), _visitorGuidance, "", () => _visitorGuidance = "", changed: () => OnVisitorGuidanceChanged(""));
            clear.Value(nameof(EvidenceCriterion), _evidenceCriterion, "", () => _evidenceCriterion = "", changed: () => { clear.Step(() => CaptureHavenInput()); clear.Notify(nameof(CriterionChoices)); });
            clear.Value(nameof(EvidenceDescription), _evidenceDescription, "", () => _evidenceDescription = "", changed: () => OnEvidenceDescriptionChanged(""));
            clear.Value(nameof(EvidenceUrl), _evidenceUrl, "", () => _evidenceUrl = "", changed: () => OnEvidenceUrlChanged(""));
            clear.Value(nameof(EvidenceLicense), _evidenceLicense, "", () => _evidenceLicense = "", changed: () => OnEvidenceLicenseChanged(""));
            clear.Value(nameof(EnquiryBody), _enquiryBody, "", () => _enquiryBody = "");
            clear.Value(nameof(ReplyBody), _replyBody, "", () => _replyBody = "");
            clear.Value(nameof(Query), _query, "", () => _query = "");
            if (IsMarket)
            {
                clear.Value(nameof(BrowseRegion), _browseRegion, "", () => _browseRegion = "");
                clear.Value(nameof(BrowseCategory), _browseCategory, "", () => _browseCategory = "", changed: () => clear.Notify(nameof(BrowseCategoryChoices)));
                clear.Value(nameof(MarketSaveFeedback), _marketSaveFeedback, "", () => _marketSaveFeedback = "", changed: () => clear.NotifyView(nameof(HasMarketSaveFeedback)), viewOnly: true);
                clear.Value(nameof(HasMarketSaveUnconfirmed), _hasMarketSaveUnconfirmed, false, () => _hasMarketSaveUnconfirmed = false, viewOnly: true);
                clear.Value(nameof(MarketSavedRevisionAwaitingReview), _marketSavedRevisionAwaitingReview, (long?)null, () => _marketSavedRevisionAwaitingReview = null, changed: () => { clear.NotifyView(nameof(HasMarketSavedRevisionAwaitingReview)); clear.NotifyView(nameof(MarketSavedRevisionText)); }, viewOnly: true);
                clear.Value(nameof(MarketPriceValidationMessage), _marketPriceValidationMessage, "", () => _marketPriceValidationMessage = "", changed: () => clear.NotifyView(nameof(HasMarketPriceValidation)), viewOnly: true);
                clear.Value(nameof(MarketProofUploadFeedback), _marketProofUploadFeedback, "", () => _marketProofUploadFeedback = "", changed: () => clear.NotifyView(nameof(HasMarketProofUploadFeedback)), viewOnly: true);
                clear.Value(nameof(HasMarketProofUploadUnconfirmed), _hasMarketProofUploadUnconfirmed, false, () => _hasMarketProofUploadUnconfirmed = false, viewOnly: true);
                clear.Value(nameof(MarketProofUtcValidationMessage), _marketProofUtcValidationMessage, "", () => _marketProofUtcValidationMessage = "", changed: () => clear.NotifyView(nameof(HasMarketProofUtcValidation)), viewOnly: true);
                clear.Step(() =>
                {
                    // A borrowed clear callback may have finished a read before the direct scalar clears.
                    if (_marketBrowseResult is not null && !MarketBrowseResultCurrent())
                    {
                        _cursor = null; _hasMore = false; _marketBrowseNeedsRefresh = true;
                        clear.Notify(nameof(HasMore)); clear.Notify(nameof(MarketBrowseNeedsRefresh));
                        return;
                    }
                    if (!ReferenceEquals(clearBrowse, _marketBrowseInput)) return;
                    var notify = _marketBrowseNeedsRefresh; _marketBrowseNeedsRefresh = false;
                    if (notify) clear.Notify(nameof(MarketBrowseNeedsRefresh));
                });
            }
            clear.Value(nameof(ReportReason), _reportReason, "", () => _reportReason = "");
            clear.Value(nameof(ReportDetails), _reportDetails, "", () => _reportDetails = "");
            clear.Value(nameof(ProductName), _productName, "", () => _productName = "", changed: () => OnProductNameChanged(""));
            clear.Value(nameof(ScientificName), _scientificName, "", () => _scientificName = "", changed: () => OnScientificNameChanged(""));
            clear.Value(nameof(RegulatoryIdentifier), _regulatoryIdentifier, "", () => _regulatoryIdentifier = "", changed: () => OnRegulatoryIdentifierChanged(""));
            clear.Value(nameof(ProofKind), _proofKind, "", () => _proofKind = "", changed: () => OnProofKindChanged(""));
            clear.Value(nameof(ProofDescription), _proofDescription, "", () => _proofDescription = "", changed: () => OnProofDescriptionChanged(""));
            clear.Value(nameof(ProofObservedUtc), _proofObservedUtc, "", () => _proofObservedUtc = "", changed: () => OnProofObservedUtcChanged(""));
            clear.Value(nameof(ProofExpiresUtc), _proofExpiresUtc, "", () => _proofExpiresUtc = "", changed: () => OnProofExpiresUtcChanged(""));
            clear.Value(nameof(CountryCode), _countryCode, IsMarket ? "IN" : _locale.Preferences.CountryCode, () => _countryCode = IsMarket ? "IN" : _locale.Preferences.CountryCode, changed: () => OnCountryCodeChanged(IsMarket ? "IN" : _locale.Preferences.CountryCode));
            clear.Value(nameof(Currency), _currency, IsMarket ? "INR" : _locale.Preferences.Currency, () => _currency = IsMarket ? "INR" : _locale.Preferences.Currency, changed: () => OnCurrencyChanged(IsMarket ? "INR" : _locale.Preferences.Currency));
            clear.Value(nameof(Availability), _availability, "available", () => _availability = "available", changed: () => { clear.Step(CaptureDiscoveryInput); clear.Notify(nameof(AvailabilityChoices)); });
            clear.Value(nameof(NoZooOrCaptiveEntertainment), _noZooOrCaptiveEntertainment, false, () => _noZooOrCaptiveEntertainment = false, changed: () => OnNoZooOrCaptiveEntertainmentChanged(false));
            clear.Value(nameof(Eligibility), _eligibility, (ListingEligibilityDto?)null, () => _eligibility = null, changed: () => OnEligibilityChanged(null));
            clear.Value(nameof(UploadedProof), _uploadedProof, (MediaDto?)null, () => _uploadedProof = null, changed: () => OnUploadedProofChanged(null));
            clear.Value(nameof(SelectedProof), _selectedProof, (ListingEvidenceInput?)null, () => _selectedProof = null, changed: () => OnSelectedProofChanged(null));
            clear.Value(nameof(HasMore), _hasMore, false, () => _hasMore = false, viewOnly: true);
            clear.Value(nameof(HasMoreEnquiries), _hasMoreEnquiries, false, () => _hasMoreEnquiries = false, viewOnly: true);
            clear.Value(nameof(HasNoEnquiries), _hasNoEnquiries, false, () => _hasNoEnquiries = false, viewOnly: true);
            clear.Step(() => _proofRevision = null); clear.Step(DraftEvidence.Clear); clear.Step(ListingProof.Clear);
            clear.ThrowIfFailed();
        }
        finally { _discoveryEditorBorrow = previousBorrow; }
    }
    internal override Task BeginStop(Innvt.Framework.Avalonia.Presentation.PresentationCleanup failures)
    { CloseMarketMemoryInput(); CloseHavenMemoryInput(); return Aquavelle.UI.Platform.SelectedStorageInputUse.JoinOriginalStopAsync(base.BeginStop(failures), failures, () => _selectedInput); }
    public override void Dispose()
    {
        CloseMarketMemoryInput(); CloseHavenMemoryInput();
        try { TryRelinquishClosedMarketInput(out _); }
        catch (Exception error) { MarketClosedSnapshotFailure ??= error; }
        try { TryRelinquishClosedHavenInput(out _); }
        catch (Exception error) { HavenClosedSnapshotFailure ??= error; }
        if (!IsMarket)
        {
            DraftEvidence.CollectionChanged -= OnHavenEvidenceChanged; _locale.Changed -= OnHavenLocaleChanged;
            Session.PropertyChanging -= OnHavenActorChanging; Session.PropertyChanged -= OnHavenActorChanged;
        }
        if (IsMarket)
        {
            ListingProof.CollectionChanged -= OnMarketProofChanged; _locale.Changed -= OnMarketLocaleChanged;
            Session.PropertyChanging -= OnMarketActorChanging; Session.PropertyChanged -= OnMarketActorChanged;
        }
        base.Dispose();
    }
}

#pragma warning restore MVVMTK0034

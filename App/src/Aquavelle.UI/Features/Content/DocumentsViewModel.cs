// SPDX-License-Identifier: MPL-2.0
using Aquavelle.UI.Platform;
using System.Collections.ObjectModel;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Aquavelle.Platform.Client;
using Innvt.Framework.Core.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Lifetime;
using System.Collections.Specialized;
using Innvt.Framework.Avalonia.Presentation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

#pragma warning disable MVVMTK0034 // Explicit original-context publications commit guarded backing fields.
namespace Aquavelle.UI.Features.Content;

/// <summary>News/research, tutorials/showcases and encyclopedia use the same versioned publication envelope.</summary>
public partial class DocumentsViewModel : ConnectedFeatureViewModel
{
    private sealed record EditorPresentation
    {
        internal MediaDto? SelectedMedia { get; init; } = null;
        internal TutorialStepDto? SelectedTutorialStep { get; init; } = null;
        internal SourceDto? SelectedSource { get; init; } = null;
        internal TranslationReviewDto? SelectedTranslation { get; init; } = null;
        internal bool HasMoreContributions { get; init; } = false;
        internal bool HasMoreTranslationMetadata { get; init; } = false;
        internal ObservableCollection<TranslationReviewDto> TranslationResults { get; init; } = [];
        internal ObservableCollection<TranslationDto> TranslationMetadata { get; init; } = [];
        internal ObservableCollection<ContentDocumentDto> Revisions { get; init; } = [];
        internal ObservableCollection<PublicationContributionDto> SelectedContributions { get; init; } = [];
        internal string? ContributionsCursor { get; init; }
        internal string? TranslationMetadataCursor { get; init; }
        internal string Kind { get; init; } = "";
        internal string Language { get; init; } = "en";
        internal string Title { get; init; } = "";
        internal string Summary { get; init; } = "";
        internal string Body { get; init; } = "";
        internal string Tags { get; init; } = "";
        internal string Visibility { get; init; } = "private";
        internal string SourceUrl { get; init; } = "";
        internal string SourceTitle { get; init; } = "";
        internal string SourceLicense { get; init; } = "";
        internal string SourceAuthor { get; init; } = "";
        internal string SourceIdentifier { get; init; } = "";
        internal string SourceVersion { get; init; } = "";
        internal string SourceExternalVersion { get; init; } = "";
        internal string SourceLanguage { get; init; } = "en";
        internal string SourceRightsUrl { get; init; } = "";
        internal string SourcePublicationDate { get; init; } = "";
        internal string SourceCorrectionStatus { get; init; } = "current";
        internal string MappingSource { get; init; } = "";
        internal string MappingDataset { get; init; } = "";
        internal string MappingVersion { get; init; } = "";
        internal string MappingTaxonId { get; init; } = "";
        internal string MappingUrl { get; init; } = "";
        internal string Season { get; init; } = "";
        internal string Environment { get; init; } = "";
        internal string Scale { get; init; } = "";
        internal string Setting { get; init; } = "";
        internal string ResearchMethod { get; init; } = "";
        internal string KnowledgeTopic { get; init; } = "";
        internal string EvidenceKind { get; init; } = "";
        internal string Applicability { get; init; } = "";
        internal string Doi { get; init; } = "";
        internal string InventionStage { get; init; } = "idea";
        internal string ScientificName { get; init; } = "";
        internal string Synonyms { get; init; } = "";
        internal string Region { get; init; } = "";
        internal string ChangeNote { get; init; } = "";
        internal string StepTitle { get; init; } = "";
        internal string StepInstructions { get; init; } = "";
        internal string TranslationLanguage { get; init; } = "";
        internal string TranslationTitle { get; init; } = "";
        internal string TranslationSummary { get; init; } = "";
        internal string TranslationBody { get; init; } = "";
        internal bool ResearchRetracted { get; init; } = false;
        internal bool IsEditing { get; init; } = false;
        internal bool IsCorrection { get; init; } = false;
        internal MediaDto? StepMedia { get; init; } = null;
        internal ProjectDto? LinkedProject { get; init; } = null;
        internal ContentDocumentDto? Selected { get; init; } = null;
        internal TutorialStepDto? SelectedStep { get; init; } = null;
        internal TaxonMappingDto? SelectedMapping { get; init; } = null;
        internal bool IsSecondaryDetailsExpanded { get; init; } = false;
        internal long EditorGeneration { get; init; } = 0;
        internal Guid? EditingId { get; init; } = null;
        internal long? Revision { get; init; } = null;
        internal string SavedEditor { get; init; } = "";
        internal ContentDocumentDto? EditingSnapshot { get; init; } = null;
        internal DateTimeOffset SourceRetrieved { get; init; } = DateTimeOffset.UtcNow;
        internal Guid? LinkedProjectId { get; init; } = null;
        internal ObservableCollection<MediaDto> UploadedMedia { get; init; } = new ReentrantObservableCollection<MediaDto>();
        internal TutorialStepCollection TutorialSteps { get; init; } = new();
        internal ObservableCollection<TaxonMappingDto> TaxonMappings { get; init; } = new ReentrantObservableCollection<TaxonMappingDto>();
    }
    private readonly ObservablePublication<EditorPresentation> _editorValues;
    private EditorPresentation EditorValue => _editorValues.Value;
    private object? _retiredEditorIdentity;
    private Exception? _editorRetirementFailure;
    private bool _draftCollectionsNoticePending;
    private object? _editorCollectionBinding;
    private readonly List<(INotifyCollectionChanged Target, NotifyCollectionChangedEventHandler Handler)> _editorCollectionSubscriptions = [];
    private void BindEditorCollections()
    {
        // Exact owned ObservableCollection accessors have no dispatcher requirement.
        // The shared PresentationSubscriptions port requires Dispatcher.UIThread;
        // these view models retain their existing original-managed-thread contract.
        ClearTutorialMutationPublisher();
        _editorCollectionBinding = null;
        var cleanup = new PresentationCleanup();
        foreach (var original in _editorCollectionSubscriptions.ToArray())
            cleanup.Attempt(() => { original.Target.CollectionChanged -= original.Handler; _editorCollectionSubscriptions.Remove(original); });
        cleanup.ThrowIfFailed();
        var value = EditorValue; var generation = new object(); _editorCollectionBinding = generation;
        var tutorialRows = value.TutorialSteps; _tutorialMutationRows = tutorialRows;
        tutorialRows.AttachMutationPublisher(original => PublishTutorialMutation(tutorialRows, generation, original));
        foreach (var target in new INotifyCollectionChanged[] { value.UploadedMedia, value.TutorialSteps, value.TaxonMappings })
        {
            NotifyCollectionChangedEventHandler handler = (sender, args) =>
            {
                if (_editorRetirementFailure is not null || !ReferenceEquals(generation, _editorCollectionBinding) || !ReferenceEquals(sender, target)) return;
                var current = EditorValue;
                if (!ReferenceEquals(target, current.UploadedMedia) && !ReferenceEquals(target, current.TutorialSteps) && !ReferenceEquals(target, current.TaxonMappings)) return;
                if (!_editorValues.IsOpen) _editorValues.Begin(this); // an actual new current raw edit, not an old alias
                OnRawCollectionChanged(sender, args);
            };
            _editorCollectionSubscriptions.Add((target, handler)); // retain exact removal before acquisition
            target.CollectionChanged += handler;
        }
    }
    private static bool SameEditorCollections(EditorPresentation a, EditorPresentation b) =>
        ReferenceEquals(a.UploadedMedia, b.UploadedMedia) && ReferenceEquals(a.TutorialSteps, b.TutorialSteps)
        && ReferenceEquals(a.TaxonMappings, b.TaxonMappings);
    // Product-only preparation and binding handover; the common cell owns publication.
    private void PublishRawRowEdit(Func<EditorPresentation, EditorPresentation> prepare, IReadOnlyList<string> names) =>
        PublishEditorEdit(prepare, names);
    private void PublishEditorEdit(Func<EditorPresentation, EditorPresentation> prepare,
        IReadOnlyList<string> names, string? statusKey = null)
    {
        var prior = _contentEditorBorrow; _contentEditorBorrow = new object();
        try { PublishEditorEditCore(prepare, names, statusKey); }
        finally { _contentEditorBorrow = prior; }
    }
    private void PublishEditorEditCore(Func<EditorPresentation, EditorPresentation> prepare,
        IReadOnlyList<string> names, string? statusKey)
    {
        var read = CaptureEditorReceiver();
        if (statusKey is not null) read.Watch(this, nameof(Status));
        if (!read.Current) return;
        var generation = _editorGeneration; var ownedInput = _inputRevision;
        EditorPresentation? prepared = null;
        // A reset may advance the generation only as part of this exact backing commit.
        // Both sides still require the original input/context; an in-place list ABA is later input.
        read.TargetCurrent = () => _editorRetirementFailure is null && _inputRevisionFailure is null
            && ownedInput == _inputRevision
            && (generation == _editorGeneration || ReferenceEquals(EditorValue, prepared));
        EnsureEditorCohort();
        var rowsChange = names.Contains(nameof(TutorialSteps), StringComparer.Ordinal);
        var stamp = rowsChange ? _editorValues.Begin(this) : _editorValues.Capture(this);
        var before = EditorValue;
        var publishTutorialInput = rowsChange && (before.TutorialSteps.Count > 0
            || !ReferenceEquals(names, NewEditorResetProperties) && !ReferenceEquals(names, DiscardEditorResetProperties));
        void Commit() => _editorValues.TryPublish(this, stamp, entry => prepared = prepare(entry), names, () => read.Current,
            (entry, next) => ReferenceEquals(entry, next),
            name => { if (EditorFieldChanged(name, before, prepared!)) read.NotifyBackingChanging(name); },
            name =>
            {
                if (name != nameof(DraftCollections)) return;
                BindEditorCollections();
                ownedInput = AdvanceInputRevision(); CaptureRawInput();
                _draftCollectionsNoticePending = true;
                // One complete scalar/list/selection/dirty/persistence handover, even when
                // a later observer replaces this editor or changes only feedback.
                OnPropertyChanged(string.Empty);
                if (read.Current && ReferenceEquals(EditorValue, prepared))
                {
                    _draftCollectionsNoticePending = false;
                    OnPropertyChanged(nameof(DraftCollections));
                    if (statusKey is not null)
                        TryPublishStatus(read.Publication, AppText.Get(statusKey),
                            () => read.Current && ReferenceEquals(EditorValue, prepared),
                            () => read.NotifyBackingChanging(nameof(Status)));
                }
            });
        if (publishTutorialInput) PublishOriginalTutorialInput(Commit); else Commit();
    }
    private void AnnounceEditorCollections()
    {
        if (!_draftCollectionsNoticePending) return;
        var value = EditorValue; var publication = CapturePublication();
        _draftCollectionsNoticePending = false; // a nested retirement may install its own pending notice
        foreach (var name in new[] { nameof(DraftCollections), nameof(UploadedMedia), nameof(TutorialSteps), nameof(TaxonMappings) })
        {
            if (!IsCurrentPublication(publication) || !SameEditorCollections(value, EditorValue)) return;
            try { OnPropertyChanged(name); }
            catch
            {
                if (SameEditorCollections(value, EditorValue)) _draftCollectionsNoticePending = true;
                throw;
            }
        }
    }
    private void DetachEditorCollections()
    {
        ClearTutorialMutationPublisher();
        _editorCollectionBinding = null;
        var cleanup = new PresentationCleanup();
        foreach (var original in _editorCollectionSubscriptions.ToArray())
            cleanup.Attempt(() => { original.Target.CollectionChanged -= original.Handler; _editorCollectionSubscriptions.Remove(original); });
        cleanup.ThrowIfFailed();
    }
    private void NotifyEditorDerived(params string[] names)
    {
        if (IsDisposed) return;
        var identity = _editorValues.ValueIdentity; var publication = CapturePublication();
        foreach (var name in names)
        {
            if (!IsCurrentPublication(publication) || !_editorValues.IsCurrentValue(this, identity)) return;
            OnPropertyChanged(name);
        }
    }
    private void EnsureEditorCohort()
    {
        if (_editorRetirementFailure is { } failure) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        if (!_editorValues.IsOpen) { _editorValues.Begin(this); BindEditorCollections(); }
    }
    private void WriteEditorBacking(Func<EditorPresentation, EditorPresentation> prepare)
    {
        if (IsDisposed) return;
        EnsureEditorCohort(); var stamp = _editorValues.Capture(this); var publication = CapturePublication();
        _editorValues.TryPublish(this, stamp, prepare, [nameof(HasDraft)], () => IsCurrentPublication(publication),
            (a, b) => a == b, _ => { }, _ => { }); // existing caller owns its separate actual notifications
    }
    private void PublishEditorValue(string name, Func<EditorPresentation, EditorPresentation> prepare,
        Func<EditorPresentation, EditorPresentation, bool> equivalent, Action changed)
    {
        if (IsDisposed) return;
        var publication = CapturePublication();
        if (equivalent(EditorValue, prepare(EditorValue))) return; // preserve equality suppression, including binding null
        EnsureEditorCohort(); var stamp = _editorValues.Capture(this);
        AnnounceEditorCollections();
        _editorValues.TryPublish(this, stamp, prepare, [name], () => IsCurrentPublication(publication), equivalent,
            OnPropertyChanging, property =>
            {
                var identity = _editorValues.ValueIdentity;
                changed();
                if (IsCurrentPublication(publication) && _editorValues.IsCurrentValue(this, identity)) OnPropertyChanged(property);
            });
    }
    protected override void RetirePrivatePresentation()
    {
        if (_editorValues is null) return; // derived constructor is not yet published
        var old = EditorValue;
        ClearTutorialMutationPublisher(); // Pure source-owned field closure, before safe root retirement.
        _editorCollectionBinding = null; _retiredEditorIdentity = null;
        try
        {
            // Install the genuinely unexposed constructor fallback BEFORE allocating a
            // fresh header or advancing the generation. Cancellation observes safe state.
            _retiredEditorIdentity = _editorValues.Retire(this);
            var safe = new EditorPresentation { Kind = old.Kind, Language = old.Language, SourceLanguage = old.SourceLanguage,
                EditorGeneration = checked(old.EditorGeneration + 1) };
            _retiredEditorIdentity = _editorValues.Retire(this, safe);
        }
        catch (Exception error)
        {
            _editorRetirementFailure ??= error; FormBookkeepingFailure ??= error;
            throw; // The real cell already installed its safe fallback; old work stays refused.
        }
        finally { _draftCollectionsNoticePending = true; }
    }

    private SelectedStorageInputUse? _selectedInput;
    internal SelectedStorageInputUse? SelectedInputWork => _selectedInput;

    private readonly AppLocaleService _locale;
    private readonly ILocalAttachmentFiles _files;
    private readonly IMediaPlayback _playback;
    private PlaybackIntent? _playbackIntent;
    internal Func<Task> PlaybackCloseBarrier { get; set; } = () => Task.CompletedTask;
    internal Action? PlaybackSelectionChanged { get; set; }
    internal Task StopPlaybackIntent() => _playbackIntent?.Stop() ?? Task.CompletedTask;
    private void StopSelectedPlayback()
    {
        if (_playbackIntent is not { IsStopped: false } intent) return;
        intent.Stop(); PlaybackSelectionChanged?.Invoke();
    }
    private FormRecoverySession<ContentEditorRawForm>? _formRecovery;
    private bool _contentInputClosed, _contentRecoveryInitialized;
    internal Exception? ClosedSnapshotFailure { get; private set; }
    internal FormRecoverySession<ContentEditorRawForm> FormRecovery => _formRecovery!;
    private long _inputRevision;
    private Exception? _inputRevisionFailure;
    private sealed class EditorRawChange(string name, Action<long> accept)
    { internal string Name { get; } = name; internal Action<long> Accept { get; } = accept; }
    private EditorRawChange? _ownedEditorRawChange;
    private long AdvanceInputRevision()
    {
        if (_inputRevisionFailure is { } held) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(held).Throw();
        try { return _inputRevision = checked(_inputRevision + 1); }
        catch (Exception error) { _inputRevisionFailure ??= error; FormBookkeepingFailure ??= error; throw; }
    }
    private void NotifyEditorReceiverChanged(string name, Action<long> accept, Action notify)
    {
        var receipt = new EditorRawChange(name, accept);
        _ownedEditorRawChange = receipt;
        try { notify(); }
        finally { if (ReferenceEquals(_ownedEditorRawChange, receipt)) _ownedEditorRawChange = null; }
    }
    // Presentation-only disclosure state never enters raw input, dirty fingerprints or draft persistence.
    public bool IsSecondaryDetailsExpanded
    {
        get => EditorValue.IsSecondaryDetailsExpanded;
        set => PublishEditorValue(nameof(IsSecondaryDetailsExpanded), entry => entry with { IsSecondaryDetailsExpanded = value },
            (a, b) => a.IsSecondaryDetailsExpanded == b.IsSecondaryDetailsExpanded, changed: () => { });
    }
    private long _editorGeneration { get => EditorValue.EditorGeneration; set => WriteEditorBacking(entry => entry with { EditorGeneration = value, IsSecondaryDetailsExpanded = false }); }
    private long _actorPublicationRevision;
    private bool _actorPublicationExhausted;
    internal Exception? FormCaptureFailure { get; private set; }
    internal Exception? FirstFormCaptureFailure { get; private set; }
    internal Exception? FormBookkeepingFailure { get; private set; }
    internal Exception? FormDiagnosticFailure { get; private set; }
    internal ContentEditorSubmission? LastEditorSubmission { get; private set; }
    internal sealed class ContentEditorSubmission(DocumentsViewModel owner, FormRecoverySession<ContentEditorRawForm> recovery, ContentCapturePrefix capturePrefix, FeaturePublication publication, bool correction, ContentEditorSubmission? previous)
    {
        internal DocumentsViewModel OriginalOwner { get; } = owner;
        internal FormRecoverySession<ContentEditorRawForm> OriginalRecovery { get; } = recovery;
        internal ContentCapturePrefix CapturePrefix { get; } = capturePrefix;
        internal FeaturePublication Publication { get; } = publication;
        internal ContentEditorSubmission? Previous { get; set; } = previous;
        internal bool IsCorrection { get; } = correction;
        internal PlatformClient? OriginalClient { get; } = owner.Session.Client;
        internal object? OriginalAccount { get; } = owner.Session.Account;
        internal object? OriginalProfile { get; } = owner.Session.CurrentProfile;
        internal long OriginalContext { get; } = owner.Session.ContextVersion;
        internal long OriginalActorPublication { get; } = owner._actorPublicationRevision;
        internal CancellationToken OriginalToken { get; } = owner.ContextToken;
        internal long OriginalEditorGeneration { get; } = owner._editorGeneration;
        internal long? ReturnedEditorGeneration { get; set; }
        internal long SubmittedInputRevision { get; } = owner._inputRevision;
        internal ContentDocumentDto? OriginalBasis { get; } = owner._editingSnapshot;
        internal ReadPublication CorrectionSelection { get; } = owner.CaptureRead(nameof(SelectedCorrection));
        internal ObservableCollection<KnowledgeCorrectionProposalDto> CorrectionRows { get; } = owner.Corrections;
        internal KnowledgeCorrectionProposalDto[] CorrectionRowsAtEntry { get; } = owner.Corrections.ToArray();
        internal ContentInputValues? SubmittedValues { get; set; }
        internal FormRecoverySession<ContentEditorRawForm>.OriginalAction? Frame { get; set; }
        internal object? ParsedRequest { get; set; }
        internal FormRecoverySession<ContentEditorRawForm>.CaptureAdmission? CaptureAdmission { get; set; }
        internal FormRecoverySession<ContentEditorRawForm>.ReturnFacts? RequiredReturns { get; set; }
        internal FormRecoverySession<ContentEditorRawForm>.RetirementPreparation? RetirementPreparation { get; set; }
        internal FormRecoveryRetirementReceipt? RetirementReceipt { get; set; }
        internal object? DomainAcknowledgement { get; set; }
        internal Task? CommandTask { get; set; }
        internal Task? ActualFullTask { get; set; }
        internal Task? OriginalRequestTask { get; set; }
        internal Task? OriginalSendTask { get; set; }
        internal object? ActualReturnedDto { get; set; }
        internal bool SendReturnObserved { get; set; }
        internal bool BaselineAdopted { get; set; }
        internal bool ResponseAccepted { get; set; }
        internal Exception? CaptureFailure { get; set; }
        internal object? FirstFailureReceiver { get; set; }
        internal Exception? FirstFailure { get; set; }
        internal Exception? BookkeepingFailure { get; set; }
    }
    private ContentEditorRawForm CopyRawInput() => new(new()
    {
        Kind = Kind,
        Language = Language,
        Title = Title,
        Summary = Summary,
        Body = Body,
        Tags = Tags,
        Visibility = Visibility,
        SourceUrl = SourceUrl,
        SourceTitle = SourceTitle,
        SourceLicense = SourceLicense,
        SourceAuthor = SourceAuthor,
        SourceIdentifier = SourceIdentifier,
        SourceVersion = SourceVersion,
        SourceExternalVersion = SourceExternalVersion,
        SourceLanguage = SourceLanguage,
        SourceRightsUrl = SourceRightsUrl,
        SourcePublicationDate = SourcePublicationDate,
        SourceCorrectionStatus = SourceCorrectionStatus,
        MappingSource = MappingSource,
        MappingDataset = MappingDataset,
        MappingVersion = MappingVersion,
        MappingTaxonId = MappingTaxonId,
        MappingUrl = MappingUrl,
        Season = Season,
        Environment = Environment,
        Scale = Scale,
        Setting = Setting,
        ResearchMethod = ResearchMethod,
        KnowledgeTopic = KnowledgeTopic,
        EvidenceKind = EvidenceKind,
        Applicability = Applicability,
        Doi = Doi,
        InventionStage = InventionStage,
        ScientificName = ScientificName,
        Synonyms = Synonyms,
        Region = Region,
        ChangeNote = ChangeNote,
        StepTitle = StepTitle,
        StepInstructions = StepInstructions,
        TranslationLanguage = TranslationLanguage,
        TranslationTitle = TranslationTitle,
        TranslationSummary = TranslationSummary,
        TranslationBody = TranslationBody,
        ResearchRetracted = ResearchRetracted, IsEditing = IsEditing, IsCorrection = IsCorrection,
        EditingId = _editingId, Revision = _revision, LinkedProjectId = _linkedProjectId,
        SourceRetrievedAtUtc = _sourceRetrieved, ExistingProjectUrl = _editingSnapshot?.Showcase?.ProjectUrl
    }, UploadedMedia, TutorialSteps, TaxonMappings, _editingSnapshot?.Sources ?? [], StepMedia);
    private static readonly HashSet<string> RawProperties = [
        nameof(Kind), nameof(Language), nameof(Title), nameof(Summary), nameof(Body), nameof(Tags), nameof(Visibility), nameof(SourceUrl), nameof(SourceTitle), nameof(SourceLicense), nameof(SourceAuthor), nameof(SourceIdentifier), nameof(SourceVersion), nameof(SourceExternalVersion), nameof(SourceLanguage), nameof(SourceRightsUrl), nameof(SourcePublicationDate), nameof(SourceCorrectionStatus), nameof(MappingSource), nameof(MappingDataset), nameof(MappingVersion), nameof(MappingTaxonId), nameof(MappingUrl), nameof(Season), nameof(Environment), nameof(Scale), nameof(Setting), nameof(ResearchMethod), nameof(KnowledgeTopic), nameof(EvidenceKind), nameof(Applicability), nameof(Doi), nameof(InventionStage), nameof(ScientificName), nameof(Synonyms), nameof(Region), nameof(ChangeNote), nameof(StepTitle), nameof(StepInstructions), nameof(TranslationLanguage), nameof(TranslationTitle), nameof(TranslationSummary), nameof(TranslationBody), nameof(ResearchRetracted), nameof(IsEditing), nameof(IsCorrection), nameof(StepMedia), nameof(LinkedProject)];
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (_contentRecoveryInitialized && args.PropertyName is { } property && RawProperties.Contains(property))
        {
            var revision = AdvanceInputRevision();
            if (_ownedEditorRawChange is { } owned && owned.Name == property)
            {
                _ownedEditorRawChange = null; // consume before any capture or borrowed/nested notification
                owned.Accept(revision);
            }
            CaptureRawInput();
        }
        if (_editorValues is null || IsDisposed) { base.OnPropertyChanged(args); return; }
        var identity = _editorValues.ValueIdentity; var input = _inputRevision;
        var publication = CapturePublication();
        base.OnPropertyChanged(args);
        if (IsCurrentPublication(publication) && _editorValues.IsCurrentValue(this, identity) && input == _inputRevision
            && (args.PropertyName is null or "" or nameof(SelectedStep) or nameof(TutorialSteps) or nameof(IsEditing) or nameof(Kind) or nameof(IsBusy)))
            NotifyTutorialStepCommands();
    }
    private void OnRawCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
    { AdvanceInputRevision(); CaptureRawInput(); NotifyTutorialStepCommands(); }
    private void OnActorPublishing(object? sender, System.ComponentModel.PropertyChangingEventArgs args)
    {
        if (IsDisposed || args.PropertyName is not (nameof(CloudSessionViewModel.Account) or nameof(CloudSessionViewModel.CurrentProfile))) return;
        // A returned original reference is still a later actor publication, even for A -> B -> A.
        // This local fence is an observation of the real owner; it supplies no actor authority.
        if (_actorPublicationRevision == long.MaxValue)
        {
            _actorPublicationExhausted = true;
            FormBookkeepingFailure ??= new InvalidOperationException("Content actor publication revision is exhausted.");
        }
        else _actorPublicationRevision++;
    }
    private bool CaptureRawInput()
    {
        if (IsDisposed) return false;
        try
        {
            var raw = CopyRawInput(); var values = new ContentInputValues(raw);
            if (_contentInputClosed) throw new InvalidOperationException("The original Content input is closed.");
            var domain = PrepareContentHistoryDomain();
            FormRecoverySession<ContentEditorRawForm>.OwnedInputStamp stamp;
            if (_formRecovery is null)
            {
                _formRecovery = new(this, raw, originalStore: null, maximumVersion: long.MaxValue,
                    retentionPolicy: ContentRetention, retentionScope: _contentRetentionScope,
                    sameOriginalFamilyRoot: this, originalHistoryUseIdentity: domain.Use);
                if (!_formRecovery.TryGetOwnedInputStamp(out var initial)) throw new InvalidOperationException("The original Content input stamp was not received.");
                stamp = initial;
            }
            else stamp = _formRecovery.AcceptOwnedInput(raw);
            _contentAcceptedSession = _formRecovery; _contentAcceptedStamp = stamp; _contentAcceptedValues = values;
            FormCaptureFailure = null; return true;
        }
        catch (Exception error) { FirstFormCaptureFailure ??= error; FormCaptureFailure = error; return false; }
    }
    private void RecordBookkeepingFailure(ContentEditorSubmission operation, Exception error)
    { operation.BookkeepingFailure ??= error; FormBookkeepingFailure ??= error; }
    private void RecordEditorFailure(ContentEditorSubmission operation, object receiver, Exception error)
    {
        if (operation.FirstFailure is null)
        { operation.FirstFailureReceiver = receiver; operation.FirstFailure = error; }
        if (operation.Frame is { } frame)
        {
            try { operation.OriginalRecovery.RecordActionFailure(frame, receiver, error); }
            catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
        }
        // Borrowed diagnostic failure cannot replace original work/error custody.
        try { OperationDiagnostic?.Invoke(error); }
        catch (Exception diagnostic) { FormDiagnosticFailure ??= diagnostic; }
    }
    private bool SameEditorActor(ContentEditorSubmission operation, bool requireReady = true) => !IsDisposed && !_actorPublicationExhausted && _editorRetirementFailure is null
        && operation.OriginalToken == ContextToken && !operation.OriginalToken.IsCancellationRequested
        && operation.OriginalContext == Session.ContextVersion && (!requireReady || !Session.IsChangingContext && Session.IsContextReady)
        && operation.OriginalActorPublication == _actorPublicationRevision
        && ReferenceEquals(operation.OriginalClient, Session.Client) && ReferenceEquals(operation.OriginalAccount, Session.Account)
        && ReferenceEquals(operation.OriginalProfile, Session.CurrentProfile);
    private bool SameEditorContext(ContentEditorSubmission operation, bool requireReady = true) => SameEditorActor(operation, requireReady)
        && operation.OriginalEditorGeneration == _editorGeneration;
    private bool SameReturnedEditorContext(ContentEditorSubmission operation) => SameEditorActor(operation)
        && (operation.OriginalEditorGeneration == _editorGeneration || operation.ReturnedEditorGeneration == _editorGeneration);
    private void RevealSecondaryDetailsForValidation(ContentEditorSubmission operation)
    {
        // Retain the exact submitted editor/input through pending notices and every precommit callback.
        bool Current() => !operation.ResponseAccepted && IsCurrentPublication(operation.Publication) && SameEditorContext(operation) && operation.SubmittedInputRevision == _inputRevision;
        if (!Current() || IsSecondaryDetailsExpanded) return;
        EnsureEditorCohort(); var stamp = _editorValues.Capture(this);
        AnnounceEditorCollections();
        if (!Current()) return;
        _editorValues.TryPublish(this, stamp, entry => entry with { IsSecondaryDetailsExpanded = true },
            [nameof(IsSecondaryDetailsExpanded)], Current, (a, b) => a.IsSecondaryDetailsExpanded == b.IsSecondaryDetailsExpanded,
            OnPropertyChanging, property => { if (Current()) OnPropertyChanged(property); });
    }
    private static string EditorReturnedStatus(ContentEditorSubmission operation) => AppText.Get(operation.IsCorrection
        ? "ui.knowledge.correction.submitted" : "ui.draft.saved.to.the.gateway.it.has.not.been.published")
        + " " + AppText.Get("ui.save.or.discard.the.current.connected.draft.first");
    private Task SubmitEditorAsync(bool correction)
    {
        if (IsDisposed || IsBusy || FormBookkeepingFailure is not null) return Task.CompletedTask;
        if (_contentAdmissionFailure is not null) { PublishContentCaptureFeedback("ui.form.custody.held"); return Task.CompletedTask; }
        RetireCompletedContentSubmissions();
        if (IsDisposed || IsBusy || FormBookkeepingFailure is not null) return Task.CompletedTask;
        var publication = CapturePublication();
        var originalActor = _actorPublicationRevision; var originalEditor = _editorGeneration;
        bool CurrentEntry() => IsCurrentPublication(publication) && !_actorPublicationExhausted
            && originalActor == _actorPublicationRevision && originalEditor == _editorGeneration;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ContentEditorSubmission? receivedOperation = null;
        try
        {
            var command = AdmitOperation(() =>
            {
                var operation = CaptureBoundedContentSubmission(publication, correction, out var capacityRefused);
                if (operation is null)
                {
                    if (capacityRefused) PublishContentCapacityFeedback();
                    return Task.CompletedTask; // Genuine nonentry; no receiver or producer was made.
                }
                receivedOperation = operation;
                var actual = SubmitEditorCoreAsync(operation, entered.Task);
                operation.ActualFullTask = actual;
                if (operation.Frame is { } frame)
                {
                    try { operation.OriginalRecovery.RetainActionTask(frame, actual); }
                    catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
                }
                return actual; // Original admitted producer, never a bookkeeping/refusal replacement Task.
            }, () => TryPublishStatus(publication, AppText.Get("retry"), CurrentEntry));
            if (receivedOperation is not null) receivedOperation.CommandTask = command;
            return command; // Preserve a real original binding-failure wrapper if one was returned.
        }
        finally { entered.TrySetResult(); }
    }
    private async Task SubmitEditorCoreAsync(ContentEditorSubmission operation, Task entered)
    {
        await entered;
        var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup();
        try
        {
            if (operation.CaptureFailure is { } refused) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(refused).Throw();
            operation.OriginalRecovery.BeginOriginalProducer(operation.RequiredReturns!);
            operation.OriginalRecovery.BeginRequiredReturn(operation.RequiredReturns!, 0);
            var request = ExecuteEditorRequestAsync(operation);
            operation.OriginalRequestTask = request;
            try { operation.OriginalRecovery.RetainRequiredTask(operation.RequiredReturns!, 0, request); }
            catch (Exception error) { RecordBookkeepingFailure(operation, error); }
            await request;
        }
        catch (Exception error)
        {
            RecordEditorFailure(operation, this, error);
            failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
            if (operation.CaptureFailure is ArgumentException)
                failures.Attempt(() => RevealSecondaryDetailsForValidation(operation));
        }
        // The encompassing original owner also retires a failed opening notification.
        // A completed inner release cannot retire a newer same-context request.
        if (!IsDisposed && operation.OriginalToken == ContextToken)
            failures.Attempt(() =>
            {
                try { ReleaseBusy(operation.Publication); }
                catch (Exception reset) { RecordEditorFailure(operation, this, reset); throw; }
            });
        failures.ThrowIfFailed();
    }
    // The encompassing save already owns one admission. Preserve the original authenticated
    // request body here without reserving a second slot through RequestAsync.
    private async Task ExecuteEditorRequestAsync(ContentEditorSubmission operation)
    {
        if (IsDisposed || IsBusy) return;
        if (Session.IsChangingContext || !Session.IsContextReady)
        { TryPublishStatus(operation.Publication, AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"), () => SameEditorContext(operation, requireReady: false)); return; }
        if (Session.Client is not { } client)
        { TryPublishStatus(operation.Publication, AppText.Get("ui.configure.a.gateway.in.profile.local.projects.remain.available"), () => SameEditorContext(operation, requireReady: false)); return; }
        if (!Session.IsSignedIn || Session.CurrentProfile is null)
        { TryPublishStatus(operation.Publication, AppText.Get("ui.sign.in.and.select.a.profile.for.this.action"), () => SameEditorContext(operation, requireReady: false)); return; }
        var ct = operation.OriginalToken;
        void PublishFailure(string detail, bool revealDetails = false)
        {
            var presentation = new PresentationCleanup();
            // The wire problem has no field paths: reveal conservatively for validation, before live feedback or any focus.
            if (revealDetails) presentation.Attempt(() => RevealSecondaryDetailsForValidation(operation));
            presentation.Attempt(() => TryPublishStatus(operation.Publication,
                operation.ResponseAccepted ? EditorReturnedStatus(operation) : detail,
                () => operation.ResponseAccepted ? SameReturnedEditorContext(operation) : SameEditorContext(operation)));
            presentation.ThrowIfFailed();
        }
        if (!TryEnterBusy(operation.Publication, () => SameEditorContext(operation)))
        {
            if (!SameEditorContext(operation) || !IsCurrentPublication(operation.Publication))
                RecordEditorFailure(operation, this, new OperationCanceledException(operation.OriginalToken));
            return;
        }
        if (IsDisposed) return;
        try { await SendEditorAsync(operation, client, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (PlatformApiException error)
        { if (!IsDisposed && !ct.IsCancellationRequested) PublishFailure(error.Problem.Detail ?? error.Problem.Title, error.Problem.Code == "invalid_request"); }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or NotSupportedException)
        { if (!IsDisposed && !ct.IsCancellationRequested) PublishFailure(error.Message, error is ArgumentException); }
        catch (Exception)
        { if (!IsDisposed && !ct.IsCancellationRequested) PublishFailure(AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft")); }
        finally { ReleaseBusy(operation.Publication); }
    }
    private async Task SendEditorAsync(ContentEditorSubmission operation, PlatformClient client, CancellationToken ct)
    {
        try
        {
            // The original busy callback may edit the same form, but cannot rebind this request to another actor/editor.
            if (!SameEditorContext(operation) || !ReferenceEquals(operation.OriginalClient, client))
                throw new OperationCanceledException(operation.OriginalToken);
            var raw = operation.SubmittedValues!; var f = raw.Fields;
            if (!operation.IsCorrection)
            {
                if (f.IsCorrection) { TryPublishStatus(operation.Publication, AppText.Get("ui.knowledge.correction.use.submit"), () => SameEditorContext(operation)); return; }
                var input = BuildInput(raw); operation.ParsedRequest = input;
                operation.OriginalRecovery.BeginRequiredReturn(operation.RequiredReturns!, 1);
                var send = client.SendAsync<ContentDocumentDto>(f.EditingId is null ? HttpMethod.Post : HttpMethod.Put,
                    f.EditingId is { } id ? $"api/v1/content/documents/{id:D}" : "api/v1/content/documents", input, ct);
                operation.OriginalSendTask = send;
                try { operation.OriginalRecovery.RetainRequiredTask(operation.RequiredReturns!, 1, send); }
                catch (Exception error) { RecordBookkeepingFailure(operation, error); }
                var item = await send;
                RecordEditorReturn(operation, item); // Known exact DTO precedes cancellation/presentation/bookkeeping.
                operation.ResponseAccepted = true;
                ct.ThrowIfCancellationRequested(); if (!SameEditorContext(operation)) return;
                _contributionAccess.AcceptFresh(new(item.Id, item.Revision, true), item);
                _editingId = item.Id; _revision = item.Revision; _editingSnapshot = item;
                _savedEditor = raw.EditorFingerprint();
                operation.BaselineAdopted = true;
                operation.DomainAcknowledgement = item; // Exact original editor baseline, before borrowed notices.
                CaptureRawInput();
                // Commit the exact selected row before borrowed notifications; never write it after an actor callback.
                // The original content owner commits returned selection/correction state before fenced raw capture and its explicit notifications.
                _selected = item; OnPropertyChanging(nameof(Selected));
                if (!SameEditorContext(operation) || !ReferenceEquals(Selected, item)) return;
                OnSelectedChanged(item);
                if (!SameEditorContext(operation) || !ReferenceEquals(Selected, item)) return;
                OnPropertyChanged(nameof(Selected));
                if (!SameEditorContext(operation)) return;
                TryPublishStatus(operation.Publication, AppText.Get("ui.draft.saved.to.the.gateway.it.has.not.been.published"), () => SameEditorContext(operation));
                return;
            }
            if (!CanProposeKnowledgeCorrection || !f.IsCorrection || !f.IsEditing
                || operation.OriginalBasis is not { Kind: "knowledge", Status: "published", Visibility: "public", Revision: > 0, PublishedAtUtc: not null, Knowledge: not null } basis)
            { TryPublishStatus(operation.Publication, AppText.Get("ui.knowledge.correction.unavailable"), () => SameEditorContext(operation)); return; }
            if (f.Kind != "knowledge") throw new ArgumentException(AppText.Get("ui.knowledge.correction.keep.kind"));
            if (raw.HasPendingDetail) throw new ArgumentException(AppText.Get("ui.knowledge.correction.add.pending.mapping"));
            var correctionInput = BuildInput(raw);
            if (correctionInput.Sources.Length > 20) throw new ArgumentException(AppText.Get("ui.knowledge.correction.sources.limit"));
            var proposalInput = new KnowledgeCorrectionInput(basis.Revision, correctionInput.Title, correctionInput.Summary,
                correctionInput.Body, correctionInput.Language, correctionInput.Tags, correctionInput.Sources, correctionInput.Knowledge!);
            operation.ParsedRequest = proposalInput;
            operation.OriginalRecovery.BeginRequiredReturn(operation.RequiredReturns!, 1);
            var proposalSend = client.ProposeKnowledgeCorrectionAsync(basis.Id, proposalInput, ct);
            operation.OriginalSendTask = proposalSend;
            try { operation.OriginalRecovery.RetainRequiredTask(operation.RequiredReturns!, 1, proposalSend); }
            catch (Exception error) { RecordBookkeepingFailure(operation, error); }
            var proposal = await proposalSend;
            RecordEditorReturn(operation, proposal);
            ct.ThrowIfCancellationRequested(); if (!SameEditorContext(operation)) return;
            if (proposal.DocumentId != basis.Id || proposal.BaseRevision != basis.Revision)
                throw new InvalidDataException(AppText.Get("ui.knowledge.correction.response.mismatch"));
            operation.ResponseAccepted = true;
            // Keep original row publication independent of a later correction choice.
            // Own the normal binding-null transition before this row replacement callback.
            if (operation.CorrectionSelection.Current) PublishOriginalCorrectionSelection(operation.CorrectionSelection, null);
            if (!SameEditorContext(operation)) return;
            var expected = operation.CorrectionRowsAtEntry.FirstOrDefault(item => item.Id == proposal.Id);
            if (!ReplaceCorrection(proposal, operation.CorrectionRows, expected, () => SameEditorContext(operation))) return;
            operation.DomainAcknowledgement = proposal; // Actual accepted original row, before selected-row notifications/clear.
            if (operation.CorrectionSelection.Current) PublishOriginalCorrectionSelection(operation.CorrectionSelection, proposal);
            if (!SameEditorContext(operation)) return;
            // A successful original submission cannot discard input edited while its request was awaited/presented.
            if (_inputRevision == operation.SubmittedInputRevision) DiscardReturnedCorrection(operation);
            if (operation.OriginalContext == Session.ContextVersion && !IsDisposed
                && operation.OriginalActorPublication == _actorPublicationRevision)
                TryPublishStatus(operation.Publication, AppText.Get("ui.knowledge.correction.submitted"), () => SameReturnedEditorContext(operation));
        }
        catch (Exception error)
        {
            RecordEditorFailure(operation, operation.OriginalSendTask ?? (object)this, error);
            if (operation.ResponseAccepted && !ct.IsCancellationRequested && SameReturnedEditorContext(operation))
            {
                // A known returned save/proposal must not become "could not finish" merely
                // because its later presentation failed. The original error remains retained.
                try { TryPublishStatus(operation.Publication, EditorReturnedStatus(operation), () => SameReturnedEditorContext(operation)); }
                catch (Exception presentation)
                {
                    RecordEditorFailure(operation, this, presentation);
                    throw new AggregateException("Content return presentation failed.", error, presentation);
                }
                return;
            }
            throw;
        }
    }
    private void RecordEditorReturn(ContentEditorSubmission operation, object dto)
    {
        operation.ActualReturnedDto = dto; operation.SendReturnObserved = true;
        try { operation.OriginalRecovery.ObserveActionReturn(operation.Frame!, dto); }
        catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
    }
    private void DiscardReturnedCorrection(ContentEditorSubmission operation)
    {
        var prior = _contentEditorBorrow; _contentEditorBorrow = new object();
        try { DiscardReturnedCorrectionCore(operation); }
        finally { _contentEditorBorrow = prior; }
    }
    private void DiscardReturnedCorrectionCore(ContentEditorSubmission operation)
    {
        // Clear only this returned, unchanged correction. Each original setter/collection
        // can call borrowed observers: a newer edit stops the remaining automatic clear.
        var expected = operation.SubmittedInputRevision;
        bool Current() => SameEditorContext(operation) && expected == _inputRevision;
        bool Step(Action action, bool changesRaw)
        {
            if (!Current()) return false;
            if (changesRaw) expected++;
            action();
            return Current();
        }
        void KeepOriginalEditorAvailable()
        {
            if (!SameEditorContext(operation)) return;
            // The original content owner commits returned selection/correction state before fenced raw capture and its explicit notifications.
            _isEditing = true; _isCorrection = true; AdvanceInputRevision(); CaptureRawInput();
            OnPropertyChanged(nameof(IsEditing)); OnPropertyChanged(nameof(IsCorrection)); OnPropertyChanged(nameof(IsOwnerEditing));
        }
        if (!Step(UploadedMedia.Clear, true) || !Step(TutorialSteps.Clear, true) || !Step(TaxonMappings.Clear, true)
            || !Step(() => Title = "", Title != "") || !Step(() => Summary = "", Summary != "")
            || !Step(() => Body = "", Body != "") || !Step(() => StepTitle = "", StepTitle != "")
            || !Step(() => StepInstructions = "", StepInstructions != "")
            || !Step(() => MappingSource = "", MappingSource != "") || !Step(() => MappingDataset = "", MappingDataset != "")
            || !Step(() => MappingVersion = "", MappingVersion != "") || !Step(() => MappingTaxonId = "", MappingTaxonId != "")
            || !Step(() => MappingUrl = "", MappingUrl != "") || !Step(() => StepMedia = null, StepMedia is not null)
            || !Step(() => SelectedStep = null, false)) return;
        try
        {
            if (!Step(() => IsCorrection = false, IsCorrection) || !Step(() => IsEditing = false, IsEditing))
            { KeepOriginalEditorAvailable(); return; }
        }
        catch (Exception error)
        {
            RecordEditorFailure(operation, this, error);
            var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(error);
            failures.Attempt(KeepOriginalEditorAvailable);
            failures.ThrowIfFailed();
            throw;
        }
        // No borrowed notification follows a backing-state write belonging to a changed actor/editor.
        if (!Current()) return;
        _editorGeneration++;
        operation.ReturnedEditorGeneration = _editorGeneration; // Actual owned transition, before fallible capture/presentation.
        _editingId = null; CaptureRawInput();
        NotifyEditorDerived(nameof(IsSecondaryDetailsExpanded));
    }
    private Guid? _editingId { get => EditorValue.EditingId; set => WriteEditorBacking(entry => entry with { EditingId = value }); }
    private long? _revision { get => EditorValue.Revision; set => WriteEditorBacking(entry => entry with { Revision = value }); }
    private string? _cursor;
    private string _savedEditor { get => EditorValue.SavedEditor; set => WriteEditorBacking(entry => entry with { SavedEditor = value }); }
    private ContentDocumentDto? _editingSnapshot { get => EditorValue.EditingSnapshot; set => WriteEditorBacking(entry => entry with { EditingSnapshot = value }); }
    private bool _showingDrafts;
    private string? _correctionCursor;
    private string? _contributionsCursor { get => EditorValue.ContributionsCursor; set => WriteEditorBacking(entry => entry with { ContributionsCursor = value }); }
    private readonly ContributionReadAccess _contributionAccess = new();
    private DateTimeOffset _sourceRetrieved { get => EditorValue.SourceRetrieved; set => WriteEditorBacking(entry => entry with { SourceRetrieved = value }); }
    public DocumentsViewModel(CloudSessionViewModel session, ActionReviewViewModel review, AppLocaleService locale,
        ILocalAttachmentFiles files, IMediaPlayback playback, string[] kinds) : base(session)
    {
        _contentRetentionScope = new(ContentRetention.MaximumUnresolvedFrames, ContentRetention.MaximumAcknowledgedHistory, this);
        Review = review; _locale = locale; _files = files; _playback = playback; Kinds = kinds;
        _editorValues = new(this, new EditorPresentation());
        var initial = _editorValues.Begin(this);
        // A distinct active header owns every mutable roster before the first public
        // setter/notification. Initial aliases never expose the cell's safe fallback.
        _editorValues.TryPublish(this, initial, _ => new EditorPresentation(), [nameof(DraftCollections)],
            () => !IsDisposed, (_, _) => false, _ => { }, _ => { });
        Kind = kinds[0]; Language = SourceLanguage = CaptionLanguage = TranslationLanguage = locale.Preferences.ContentLanguage;
        _contentRecoveryInitialized = true;
        if (!CaptureRawInput()) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(FormCaptureFailure!).Throw();
        BindEditorCollections();
        session.PropertyChanging += OnActorPublishing;
        session.PropertyChanged += OnCorrectionContextChanged;
    }
    public Func<Guid, Task>? OpenPublicProfile { get; set; }
    public Func<Guid, Task>? OpenLinkedProject { get; set; }
    public Aquavelle.UI.Features.Projects.CloudProjectsViewModel? Projects { get; init; }
    private Guid? _linkedProjectId { get => EditorValue.LinkedProjectId; set => WriteEditorBacking(entry => entry with { LinkedProjectId = value }); }
    public ObservableCollection<TaxonMappingDto> TaxonMappings => EditorValue.TaxonMappings;
    private ObservableCollection<TranslationReviewDto> _readTranslationResults { get => EditorValue.TranslationResults; set => WriteEditorBacking(entry => entry with { TranslationResults = value }); }
    public ObservableCollection<TranslationReviewDto> TranslationResults => _readTranslationResults;
    private ObservableCollection<TranslationDto> _readTranslationMetadata { get => EditorValue.TranslationMetadata; set => WriteEditorBacking(entry => entry with { TranslationMetadata = value }); }
    public ObservableCollection<TranslationDto> TranslationMetadata => _readTranslationMetadata;
    private string? _translationMetadataCursor { get => EditorValue.TranslationMetadataCursor; set => WriteEditorBacking(entry => entry with { TranslationMetadataCursor = value }); }
    private bool _hasMoreTranslationMetadata { get => EditorValue.HasMoreTranslationMetadata; set => WriteEditorBacking(entry => entry with { HasMoreTranslationMetadata = value }); }
    public bool HasMoreTranslationMetadata
    {
        get => EditorValue.HasMoreTranslationMetadata;
        set => PublishEditorValue(nameof(HasMoreTranslationMetadata), entry => entry with { HasMoreTranslationMetadata = value }, (a, b) => EqualityComparer<bool>.Default.Equals(a.HasMoreTranslationMetadata, b.HasMoreTranslationMetadata),
            changed: () => {  });
    }
    public MediaPreviewViewModel Preview { get; } = new();
    public bool HasPublicCreator => Selected?.Author.PublicProfileId is not null;
    public ActionReviewViewModel Review { get; }
    private ObservableCollection<ContentDocumentDto> _readDocuments = [];
    public ObservableCollection<ContentDocumentDto> Documents => _readDocuments;
    private ObservableCollection<ContentDocumentDto> _readRevisions { get => EditorValue.Revisions; set => WriteEditorBacking(entry => entry with { Revisions = value }); }
    public ObservableCollection<ContentDocumentDto> Revisions => _readRevisions;
    private ObservableCollection<KnowledgeCorrectionProposalDto> _readCorrections = [];
    public ObservableCollection<KnowledgeCorrectionProposalDto> Corrections => _readCorrections;
    private ObservableCollection<PublicationContributionDto> _readSelectedContributions { get => EditorValue.SelectedContributions; set => WriteEditorBacking(entry => entry with { SelectedContributions = value }); }
    public ObservableCollection<PublicationContributionDto> SelectedContributions => _readSelectedContributions;
    private bool _hasMoreContributions { get => EditorValue.HasMoreContributions; set => WriteEditorBacking(entry => entry with { HasMoreContributions = value }); }
    public bool HasMoreContributions
    {
        get => EditorValue.HasMoreContributions;
        set => PublishEditorValue(nameof(HasMoreContributions), entry => entry with { HasMoreContributions = value }, (a, b) => EqualityComparer<bool>.Default.Equals(a.HasMoreContributions, b.HasMoreContributions),
            changed: () => {  });
    }
    [ObservableProperty] private KnowledgeCorrectionProposalDto? _selectedCorrection;
    [ObservableProperty] private bool _hasMoreCorrections;
    private bool _isCorrection { get => EditorValue.IsCorrection; set => WriteEditorBacking(entry => entry with { IsCorrection = value }); }
    public bool IsCorrection
    {
        get => EditorValue.IsCorrection;
        set => PublishEditorValue(nameof(IsCorrection), entry => entry with { IsCorrection = value }, (a, b) => EqualityComparer<bool>.Default.Equals(a.IsCorrection, b.IsCorrection),
            changed: () => { OnIsCorrectionChanged(value); });
    }
    public bool HasKnowledgeArea => Kinds.Contains("knowledge", StringComparer.Ordinal);
    public bool HasSelectedCorrection => SelectedCorrection is not null;
    public KnowledgeCorrectionInput? SelectedCorrectionContent => SelectedCorrection is { ContentAvailable: true, Content: { } content } ? content : null;
    public bool HasSelectedCorrectionContent => SelectedCorrectionContent is not null;
    public string SelectedCorrectionReviewReason => HasSelectedCorrectionContent ? SelectedCorrection?.ReviewReason ?? "" : "";
    public bool HasUnavailableCorrection => HasSelectedCorrection && !HasSelectedCorrectionContent;
    public bool CanCancelCorrection => SelectedCorrection?.Status == "proposed";
    public bool CanProposeKnowledgeCorrection => !IsDisposed && Session.IsSignedIn && Session.IsContextReady
        && Session.CurrentProfile?.CanProposeKnowledgeCorrection == true;
    public bool CanStartCorrection => CanProposeKnowledgeCorrection && Selected is { Kind: "knowledge", Status: "published", Visibility: "public", Revision: > 0, PublishedAtUtc: not null, Knowledge: not null };
    public bool IsOwnerEditing => IsEditing && !IsCorrection;
    private void OnCorrectionContextChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(CloudSessionViewModel.CurrentProfile) or nameof(CloudSessionViewModel.IsContextReady) or nameof(CloudSessionViewModel.IsSignedIn))
        { OnPropertyChanged(nameof(CanProposeKnowledgeCorrection)); OnPropertyChanged(nameof(CanStartCorrection)); }
    }
    partial void OnSelectedCorrectionChanged(KnowledgeCorrectionProposalDto? value) => NotifyCorrectionSelection();
    private void NotifyCorrectionSelection(Func<bool>? current = null)
    {
        foreach (var name in new[] { nameof(HasSelectedCorrection), nameof(SelectedCorrectionContent), nameof(HasSelectedCorrectionContent),
            nameof(SelectedCorrectionReviewReason), nameof(HasUnavailableCorrection), nameof(CanCancelCorrection) })
        { if (current is not null && !current()) return; OnPropertyChanged(name); }
    }
    private void PublishOriginalCorrectionSelection(ReadPublication selection, KnowledgeCorrectionProposalDto? value)
    {
        if (!selection.Current || EqualityComparer<KnowledgeCorrectionProposalDto?>.Default.Equals(_selectedCorrection, value)) return;
        selection.NotifyBackingChanging(nameof(SelectedCorrection));
        if (!selection.Current) return;
        _selectedCorrection = value;
        NotifyCorrectionSelection(() => selection.Current);
        if (selection.Current) OnPropertyChanged(nameof(SelectedCorrection));
    }
    private void OnIsCorrectionChanged(bool value) => NotifyEditorDerived(nameof(IsOwnerEditing));
    private void OnIsEditingChanged(bool value) => NotifyEditorDerived(nameof(IsOwnerEditing));
    public ObservableCollection<MediaDto> UploadedMedia => EditorValue.UploadedMedia;
    public ObservableCollection<TutorialStepDto> TutorialSteps => EditorValue.TutorialSteps;
    public string[] Kinds { get; }
    public string[] Modes { get; } = ["discovery", "following", "bookmarks"];
    public bool HasFeedModes => Kinds.Contains("news", StringComparer.Ordinal);
    public string[] Visibilities { get; } = ["private", "unlisted", "public"];
    public string[] ReportReasons => ReportSubmissionRules.Reasons;
    private static readonly InventionStageChoice[] StandardInventionStageChoices =
        [new("idea", "idea"), new("prototype", "prototype"), new("tested", "tested"), new("replicated", "replicated")];
    public string[] InventionStages { get; } = ["idea", "prototype", "tested", "replicated"];
    private bool _updatingInventionStageChoices;
    public InventionStageChoice[] InventionStageChoices => InventionStages.Contains(InventionStage, StringComparer.Ordinal)
        ? StandardInventionStageChoices
        : [.. StandardInventionStageChoices, new InventionStageChoice(InventionStage, Aquavelle.UI.Localization.AppText.Format("ui.choice.stage.legacy", InventionStage))];
    public InventionStageChoice? InventionStageChoice
    {
        get => InventionStageChoices.FirstOrDefault(choice => choice.Value == InventionStage);
        set { if (!_updatingInventionStageChoices && value is not null) InventionStage = value.Value; }
    }
    public string InventionStageGuidance => InventionStages.Contains(InventionStage, StringComparer.Ordinal)
        ? "" : Aquavelle.UI.Localization.AppText.Format("ui.unsupported.legacy.stage.0.choose.an.approved.stage.explicitly.before.saving.the.stored", InventionStage);
    private void NotifyInventionStageDerived()
    {
        NotifyEditorDerived(nameof(InventionStageGuidance));
        var previous = _updatingInventionStageChoices;
        _updatingInventionStageChoices = true;
        try { NotifyEditorDerived(nameof(InventionStageChoices)); }
        finally { _updatingInventionStageChoices = previous; }
        NotifyEditorDerived(nameof(InventionStageChoice));
    }
    private void OnInventionStageChanged(string value) => NotifyInventionStageDerived();
    public override IEnumerable<System.Collections.Specialized.INotifyCollectionChanged> DraftCollections => [UploadedMedia, TutorialSteps, TaxonMappings];
    private bool HasPendingDetail => new[] { StepTitle, StepInstructions, MappingSource, MappingDataset, MappingVersion, MappingTaxonId, MappingUrl }
        .Any(value => !string.IsNullOrWhiteSpace(value)) || StepMedia is not null;
    public override bool HasDraft => FormCaptureFailure is not null || FormBookkeepingFailure is not null
        || IsEditing && (IsCorrection || LastEditorSubmission is { BaselineAdopted: true } saved && saved.OriginalEditorGeneration == _editorGeneration && _inputRevision != saved.SubmittedInputRevision || EditorFingerprint() != _savedEditor || HasPendingDetail)
        || !string.IsNullOrWhiteSpace(TranslationBody) || !string.IsNullOrWhiteSpace(TranslationTitle) || !string.IsNullOrWhiteSpace(TranslationSummary);
    private ContentDocumentDto? _selected { get => EditorValue.Selected; set => WriteEditorBacking(entry => PrepareSelectedValue(entry, value)); }
    public ContentDocumentDto? Selected
    {
        get => EditorValue.Selected;
        set => PublishEditorValue(nameof(Selected), entry => PrepareSelectedValue(entry, value), (a, b) => EqualityComparer<ContentDocumentDto?>.Default.Equals(a.Selected, b.Selected),
            changed: () => { OnSelectedChanged(value); });
    }
    private MediaDto? _selectedMedia { get => EditorValue.SelectedMedia; set => WriteEditorBacking(entry => entry with { SelectedMedia = value }); }
    public MediaDto? SelectedMedia
    {
        get => EditorValue.SelectedMedia;
        set => PublishEditorValue(nameof(SelectedMedia), entry => entry with { SelectedMedia = value }, (a, b) => EqualityComparer<MediaDto?>.Default.Equals(a.SelectedMedia, b.SelectedMedia),
            changed: () => { StopSelectedPlayback(); NotifyEditorDerived(nameof(HasSelectedMedia)); });
    }
    private TutorialStepDto? _selectedTutorialStep { get => EditorValue.SelectedTutorialStep; set => WriteEditorBacking(entry => entry with { SelectedTutorialStep = value }); }
    public TutorialStepDto? SelectedTutorialStep
    {
        get => EditorValue.SelectedTutorialStep;
        set => PublishEditorValue(nameof(SelectedTutorialStep), entry => entry with { SelectedTutorialStep = value }, (a, b) => EqualityComparer<TutorialStepDto?>.Default.Equals(a.SelectedTutorialStep, b.SelectedTutorialStep),
            changed: () => { NotifyEditorDerived(nameof(HasSelectedTutorialMedia)); });
    }
    public IReadOnlyList<TutorialStepDto> SelectedTutorialSteps => Selected?.Showcase?.Steps.OrderBy(step => step.Order).ToArray() ?? [];
    public bool HasSelectedShowcase => Selected?.Showcase is not null;
    public bool HasSelectedKnowledge => Selected?.Knowledge is not null;
    public bool HasSelectedConnectedProject => Selected?.Showcase?.ProjectId is { } id && id != Guid.Empty;
    public bool HasSelectedProjectUrl => !string.IsNullOrWhiteSpace(Selected?.Showcase?.ProjectUrl);
    public bool HasSelectedTutorialMedia => SelectedTutorialStep is { MediaId: { } id } step
        && Selected is { Showcase: { } showcase } document && showcase.Steps.Contains(step) && document.Media.Any(media => media.Id == id);
    [ObservableProperty] private MediaDto? _captionMedia;
    [ObservableProperty] private string _captionLanguage = "en";
    [ObservableProperty] private ContentDocumentDto? _selectedRevision;
    private string _kind { get => EditorValue.Kind; set => WriteEditorBacking(entry => entry with { Kind = value }); }
    public string Kind
    {
        get => EditorValue.Kind;
        set => PublishEditorValue(nameof(Kind), entry => entry with { Kind = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.Kind, b.Kind),
            changed: () => { OnKindChanged(value); });
    }
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private string _mode = "discovery";
    private string _language { get => EditorValue.Language; set => WriteEditorBacking(entry => entry with { Language = value }); }
    public string Language
    {
        get => EditorValue.Language;
        set => PublishEditorValue(nameof(Language), entry => entry with { Language = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.Language, b.Language),
            changed: () => {  });
    }
    [ObservableProperty] private bool _hasMore;
    private bool _isEditing { get => EditorValue.IsEditing; set => WriteEditorBacking(entry => entry with { IsEditing = value }); }
    public bool IsEditing
    {
        get => EditorValue.IsEditing;
        set => PublishEditorValue(nameof(IsEditing), entry => entry with { IsEditing = value }, (a, b) => EqualityComparer<bool>.Default.Equals(a.IsEditing, b.IsEditing),
            changed: () => { OnIsEditingChanged(value); });
    }
    private string _title { get => EditorValue.Title; set => WriteEditorBacking(entry => entry with { Title = value }); }
    public string Title
    {
        get => EditorValue.Title;
        set => PublishEditorValue(nameof(Title), entry => entry with { Title = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.Title, b.Title),
            changed: () => {  });
    }
    private string _summary { get => EditorValue.Summary; set => WriteEditorBacking(entry => entry with { Summary = value }); }
    public string Summary
    {
        get => EditorValue.Summary;
        set => PublishEditorValue(nameof(Summary), entry => entry with { Summary = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.Summary, b.Summary),
            changed: () => {  });
    }
    private string _body { get => EditorValue.Body; set => WriteEditorBacking(entry => entry with { Body = value }); }
    public string Body
    {
        get => EditorValue.Body;
        set => PublishEditorValue(nameof(Body), entry => entry with { Body = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.Body, b.Body),
            changed: () => {  });
    }
    private string _tags { get => EditorValue.Tags; set => WriteEditorBacking(entry => entry with { Tags = value }); }
    public string Tags
    {
        get => EditorValue.Tags;
        set => PublishEditorValue(nameof(Tags), entry => entry with { Tags = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.Tags, b.Tags),
            changed: () => {  });
    }
    private string _visibility { get => EditorValue.Visibility; set => WriteEditorBacking(entry => entry with { Visibility = value }); }
    public string Visibility
    {
        get => EditorValue.Visibility;
        set => PublishEditorValue(nameof(Visibility), entry => entry with { Visibility = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.Visibility, b.Visibility),
            changed: () => {  });
    }
    private string _sourceUrl { get => EditorValue.SourceUrl; set => WriteEditorBacking(entry => entry with { SourceUrl = value }); }
    public string SourceUrl
    {
        get => EditorValue.SourceUrl;
        set => PublishEditorValue(nameof(SourceUrl), entry => entry with { SourceUrl = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.SourceUrl, b.SourceUrl),
            changed: () => {  });
    }
    private string _sourceTitle { get => EditorValue.SourceTitle; set => WriteEditorBacking(entry => entry with { SourceTitle = value }); }
    public string SourceTitle
    {
        get => EditorValue.SourceTitle;
        set => PublishEditorValue(nameof(SourceTitle), entry => entry with { SourceTitle = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.SourceTitle, b.SourceTitle),
            changed: () => {  });
    }
    private string _sourceLicense { get => EditorValue.SourceLicense; set => WriteEditorBacking(entry => entry with { SourceLicense = value }); }
    public string SourceLicense
    {
        get => EditorValue.SourceLicense;
        set => PublishEditorValue(nameof(SourceLicense), entry => entry with { SourceLicense = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.SourceLicense, b.SourceLicense),
            changed: () => {  });
    }
    private string _sourceAuthor { get => EditorValue.SourceAuthor; set => WriteEditorBacking(entry => entry with { SourceAuthor = value }); }
    public string SourceAuthor
    {
        get => EditorValue.SourceAuthor;
        set => PublishEditorValue(nameof(SourceAuthor), entry => entry with { SourceAuthor = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.SourceAuthor, b.SourceAuthor),
            changed: () => {  });
    }
    private string _sourceIdentifier { get => EditorValue.SourceIdentifier; set => WriteEditorBacking(entry => entry with { SourceIdentifier = value }); }
    public string SourceIdentifier
    {
        get => EditorValue.SourceIdentifier;
        set => PublishEditorValue(nameof(SourceIdentifier), entry => entry with { SourceIdentifier = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.SourceIdentifier, b.SourceIdentifier),
            changed: () => {  });
    }
    private string _sourceVersion { get => EditorValue.SourceVersion; set => WriteEditorBacking(entry => entry with { SourceVersion = value }); }
    public string SourceVersion
    {
        get => EditorValue.SourceVersion;
        set => PublishEditorValue(nameof(SourceVersion), entry => entry with { SourceVersion = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.SourceVersion, b.SourceVersion),
            changed: () => {  });
    }
    private string _sourceExternalVersion { get => EditorValue.SourceExternalVersion; set => WriteEditorBacking(entry => entry with { SourceExternalVersion = value }); }
    public string SourceExternalVersion
    {
        get => EditorValue.SourceExternalVersion;
        set => PublishEditorValue(nameof(SourceExternalVersion), entry => entry with { SourceExternalVersion = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.SourceExternalVersion, b.SourceExternalVersion),
            changed: () => {  });
    }
    private string _sourceLanguage { get => EditorValue.SourceLanguage; set => WriteEditorBacking(entry => entry with { SourceLanguage = value }); }
    public string SourceLanguage
    {
        get => EditorValue.SourceLanguage;
        set => PublishEditorValue(nameof(SourceLanguage), entry => entry with { SourceLanguage = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.SourceLanguage, b.SourceLanguage),
            changed: () => {  });
    }
    private string _sourceRightsUrl { get => EditorValue.SourceRightsUrl; set => WriteEditorBacking(entry => entry with { SourceRightsUrl = value }); }
    public string SourceRightsUrl
    {
        get => EditorValue.SourceRightsUrl;
        set => PublishEditorValue(nameof(SourceRightsUrl), entry => entry with { SourceRightsUrl = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.SourceRightsUrl, b.SourceRightsUrl),
            changed: () => {  });
    }
    private string _sourcePublicationDate { get => EditorValue.SourcePublicationDate; set => WriteEditorBacking(entry => entry with { SourcePublicationDate = value }); }
    public string SourcePublicationDate
    {
        get => EditorValue.SourcePublicationDate;
        set => PublishEditorValue(nameof(SourcePublicationDate), entry => entry with { SourcePublicationDate = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.SourcePublicationDate, b.SourcePublicationDate),
            changed: () => {  });
    }
    private string _sourceCorrectionStatus { get => EditorValue.SourceCorrectionStatus; set => WriteEditorBacking(entry => entry with { SourceCorrectionStatus = value }); }
    public string SourceCorrectionStatus
    {
        get => EditorValue.SourceCorrectionStatus;
        set => PublishEditorValue(nameof(SourceCorrectionStatus), entry => entry with { SourceCorrectionStatus = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.SourceCorrectionStatus, b.SourceCorrectionStatus),
            changed: () => {  });
    }
    private SourceDto? _selectedSource { get => EditorValue.SelectedSource; set => WriteEditorBacking(entry => entry with { SelectedSource = value }); }
    public SourceDto? SelectedSource
    {
        get => EditorValue.SelectedSource;
        set => PublishEditorValue(nameof(SelectedSource), entry => entry with { SelectedSource = value }, (a, b) => EqualityComparer<SourceDto?>.Default.Equals(a.SelectedSource, b.SelectedSource),
            changed: () => {  });
    }
    [ObservableProperty] private CaptionDto? _selectedCaption;
    private TranslationReviewDto? _selectedTranslation { get => EditorValue.SelectedTranslation; set => WriteEditorBacking(entry => entry with { SelectedTranslation = value }); }
    public TranslationReviewDto? SelectedTranslation
    {
        get => EditorValue.SelectedTranslation;
        set => PublishEditorValue(nameof(SelectedTranslation), entry => entry with { SelectedTranslation = value }, (a, b) => EqualityComparer<TranslationReviewDto?>.Default.Equals(a.SelectedTranslation, b.SelectedTranslation),
            changed: () => {  });
    }
    private ProjectDto? _linkedProject { get => EditorValue.LinkedProject; set => WriteEditorBacking(entry => entry with { LinkedProject = value, LinkedProjectId = value?.Id ?? entry.LinkedProjectId }); }
    public ProjectDto? LinkedProject
    {
        get => EditorValue.LinkedProject;
        set => PublishEditorValue(nameof(LinkedProject), entry => entry with { LinkedProject = value, LinkedProjectId = value?.Id ?? entry.LinkedProjectId }, (a, b) => EqualityComparer<ProjectDto?>.Default.Equals(a.LinkedProject, b.LinkedProject),
            changed: () => { OnLinkedProjectChanged(value); });
    }
    private string _mappingSource { get => EditorValue.MappingSource; set => WriteEditorBacking(entry => entry with { MappingSource = value }); }
    public string MappingSource
    {
        get => EditorValue.MappingSource;
        set => PublishEditorValue(nameof(MappingSource), entry => entry with { MappingSource = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.MappingSource, b.MappingSource),
            changed: () => {  });
    }
    private string _mappingDataset { get => EditorValue.MappingDataset; set => WriteEditorBacking(entry => entry with { MappingDataset = value }); }
    public string MappingDataset
    {
        get => EditorValue.MappingDataset;
        set => PublishEditorValue(nameof(MappingDataset), entry => entry with { MappingDataset = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.MappingDataset, b.MappingDataset),
            changed: () => {  });
    }
    private string _mappingVersion { get => EditorValue.MappingVersion; set => WriteEditorBacking(entry => entry with { MappingVersion = value }); }
    public string MappingVersion
    {
        get => EditorValue.MappingVersion;
        set => PublishEditorValue(nameof(MappingVersion), entry => entry with { MappingVersion = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.MappingVersion, b.MappingVersion),
            changed: () => {  });
    }
    private string _mappingTaxonId { get => EditorValue.MappingTaxonId; set => WriteEditorBacking(entry => entry with { MappingTaxonId = value }); }
    public string MappingTaxonId
    {
        get => EditorValue.MappingTaxonId;
        set => PublishEditorValue(nameof(MappingTaxonId), entry => entry with { MappingTaxonId = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.MappingTaxonId, b.MappingTaxonId),
            changed: () => {  });
    }
    private string _mappingUrl { get => EditorValue.MappingUrl; set => WriteEditorBacking(entry => entry with { MappingUrl = value }); }
    public string MappingUrl
    {
        get => EditorValue.MappingUrl;
        set => PublishEditorValue(nameof(MappingUrl), entry => entry with { MappingUrl = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.MappingUrl, b.MappingUrl),
            changed: () => {  });
    }
    private TaxonMappingDto? _selectedMapping { get => EditorValue.SelectedMapping; set => WriteEditorBacking(entry => entry with { SelectedMapping = value }); }
    public TaxonMappingDto? SelectedMapping
    {
        get => EditorValue.SelectedMapping;
        set => PublishEditorValue(nameof(SelectedMapping), entry => entry with { SelectedMapping = value }, (a, b) => EqualityComparer<TaxonMappingDto?>.Default.Equals(a.SelectedMapping, b.SelectedMapping),
            changed: () => {  });
    }
    private string _season { get => EditorValue.Season; set => WriteEditorBacking(entry => entry with { Season = value }); }
    public string Season
    {
        get => EditorValue.Season;
        set => PublishEditorValue(nameof(Season), entry => entry with { Season = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.Season, b.Season),
            changed: () => {  });
    }
    private string _environment { get => EditorValue.Environment; set => WriteEditorBacking(entry => entry with { Environment = value }); }
    public string Environment
    {
        get => EditorValue.Environment;
        set => PublishEditorValue(nameof(Environment), entry => entry with { Environment = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.Environment, b.Environment),
            changed: () => {  });
    }
    private string _scale { get => EditorValue.Scale; set => WriteEditorBacking(entry => entry with { Scale = value }); }
    public string Scale
    {
        get => EditorValue.Scale;
        set => PublishEditorValue(nameof(Scale), entry => entry with { Scale = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.Scale, b.Scale),
            changed: () => {  });
    }
    private string _setting { get => EditorValue.Setting; set => WriteEditorBacking(entry => entry with { Setting = value }); }
    public string Setting
    {
        get => EditorValue.Setting;
        set => PublishEditorValue(nameof(Setting), entry => entry with { Setting = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.Setting, b.Setting),
            changed: () => {  });
    }
    private string _translationTitle { get => EditorValue.TranslationTitle; set => WriteEditorBacking(entry => entry with { TranslationTitle = value }); }
    public string TranslationTitle
    {
        get => EditorValue.TranslationTitle;
        set => PublishEditorValue(nameof(TranslationTitle), entry => entry with { TranslationTitle = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.TranslationTitle, b.TranslationTitle),
            changed: () => {  });
    }
    private string _translationSummary { get => EditorValue.TranslationSummary; set => WriteEditorBacking(entry => entry with { TranslationSummary = value }); }
    public string TranslationSummary
    {
        get => EditorValue.TranslationSummary;
        set => PublishEditorValue(nameof(TranslationSummary), entry => entry with { TranslationSummary = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.TranslationSummary, b.TranslationSummary),
            changed: () => {  });
    }
    public string[] CorrectionStates { get; } = ["current", "corrected", "retracted"];
    private void OnLinkedProjectChanged(ProjectDto? value) { if (value is not null) _linkedProjectId = value.Id; }

    private string _researchMethod { get => EditorValue.ResearchMethod; set => WriteEditorBacking(entry => entry with { ResearchMethod = value }); }
    public string ResearchMethod
    {
        get => EditorValue.ResearchMethod;
        set => PublishEditorValue(nameof(ResearchMethod), entry => entry with { ResearchMethod = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.ResearchMethod, b.ResearchMethod),
            changed: () => {  });
    }
    private bool _researchRetracted { get => EditorValue.ResearchRetracted; set => WriteEditorBacking(entry => entry with { ResearchRetracted = value }); }
    public bool ResearchRetracted
    {
        get => EditorValue.ResearchRetracted;
        set => PublishEditorValue(nameof(ResearchRetracted), entry => entry with { ResearchRetracted = value }, (a, b) => EqualityComparer<bool>.Default.Equals(a.ResearchRetracted, b.ResearchRetracted),
            changed: () => {  });
    }
    private string _knowledgeTopic { get => EditorValue.KnowledgeTopic; set => WriteEditorBacking(entry => entry with { KnowledgeTopic = value }); }
    public string KnowledgeTopic
    {
        get => EditorValue.KnowledgeTopic;
        set => PublishEditorValue(nameof(KnowledgeTopic), entry => entry with { KnowledgeTopic = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.KnowledgeTopic, b.KnowledgeTopic),
            changed: () => {  });
    }
    private MediaDto? _stepMedia { get => EditorValue.StepMedia; set => WriteEditorBacking(entry => entry with { StepMedia = value }); }
    public MediaDto? StepMedia
    {
        get => EditorValue.StepMedia;
        set => PublishEditorValue(nameof(StepMedia), entry => entry with { StepMedia = value }, (a, b) => EqualityComparer<MediaDto?>.Default.Equals(a.StepMedia, b.StepMedia),
            changed: () => {  });
    }
    private TutorialStepDto? _selectedStep { get => EditorValue.SelectedStep; set => WriteEditorBacking(entry => entry with { SelectedStep = value }); }
    public TutorialStepDto? SelectedStep
    {
        get => EditorValue.SelectedStep;
        set => PublishEditorValue(nameof(SelectedStep), entry => entry with { SelectedStep = value }, (a, b) => EqualityComparer<TutorialStepDto?>.Default.Equals(a.SelectedStep, b.SelectedStep),
            changed: () => {  });
    }
    private string _evidenceKind { get => EditorValue.EvidenceKind; set => WriteEditorBacking(entry => entry with { EvidenceKind = value }); }
    public string EvidenceKind
    {
        get => EditorValue.EvidenceKind;
        set => PublishEditorValue(nameof(EvidenceKind), entry => entry with { EvidenceKind = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.EvidenceKind, b.EvidenceKind),
            changed: () => {  });
    }
    private string _applicability { get => EditorValue.Applicability; set => WriteEditorBacking(entry => entry with { Applicability = value }); }
    public string Applicability
    {
        get => EditorValue.Applicability;
        set => PublishEditorValue(nameof(Applicability), entry => entry with { Applicability = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.Applicability, b.Applicability),
            changed: () => {  });
    }
    private string _doi { get => EditorValue.Doi; set => WriteEditorBacking(entry => entry with { Doi = value }); }
    public string Doi
    {
        get => EditorValue.Doi;
        set => PublishEditorValue(nameof(Doi), entry => entry with { Doi = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.Doi, b.Doi),
            changed: () => {  });
    }
    private string _inventionStage { get => EditorValue.InventionStage; set => WriteEditorBacking(entry => entry with { InventionStage = value }); }
    public string InventionStage
    {
        get => EditorValue.InventionStage;
        set => PublishEditorValue(nameof(InventionStage), entry => entry with { InventionStage = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.InventionStage, b.InventionStage),
            changed: () => { OnInventionStageChanged(value); });
    }
    private string _scientificName { get => EditorValue.ScientificName; set => WriteEditorBacking(entry => entry with { ScientificName = value }); }
    public string ScientificName
    {
        get => EditorValue.ScientificName;
        set => PublishEditorValue(nameof(ScientificName), entry => entry with { ScientificName = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.ScientificName, b.ScientificName),
            changed: () => {  });
    }
    private string _synonyms { get => EditorValue.Synonyms; set => WriteEditorBacking(entry => entry with { Synonyms = value }); }
    public string Synonyms
    {
        get => EditorValue.Synonyms;
        set => PublishEditorValue(nameof(Synonyms), entry => entry with { Synonyms = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.Synonyms, b.Synonyms),
            changed: () => {  });
    }
    private string _region { get => EditorValue.Region; set => WriteEditorBacking(entry => entry with { Region = value }); }
    public string Region
    {
        get => EditorValue.Region;
        set => PublishEditorValue(nameof(Region), entry => entry with { Region = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.Region, b.Region),
            changed: () => {  });
    }
    private string _changeNote { get => EditorValue.ChangeNote; set => WriteEditorBacking(entry => entry with { ChangeNote = value }); }
    public string ChangeNote
    {
        get => EditorValue.ChangeNote;
        set => PublishEditorValue(nameof(ChangeNote), entry => entry with { ChangeNote = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.ChangeNote, b.ChangeNote),
            changed: () => {  });
    }
    private string _stepTitle { get => EditorValue.StepTitle; set => WriteEditorBacking(entry => entry with { StepTitle = value }); }
    public string StepTitle
    {
        get => EditorValue.StepTitle;
        set => PublishEditorValue(nameof(StepTitle), entry => entry with { StepTitle = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.StepTitle, b.StepTitle),
            changed: () => {  });
    }
    private string _stepInstructions { get => EditorValue.StepInstructions; set => WriteEditorBacking(entry => entry with { StepInstructions = value }); }
    public string StepInstructions
    {
        get => EditorValue.StepInstructions;
        set => PublishEditorValue(nameof(StepInstructions), entry => entry with { StepInstructions = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.StepInstructions, b.StepInstructions),
            changed: () => {  });
    }
    [ObservableProperty] private string _reportReason = "";
    [ObservableProperty] private string _reportDetails = "";
    private string _translationLanguage { get => EditorValue.TranslationLanguage; set => WriteEditorBacking(entry => entry with { TranslationLanguage = value }); }
    public string TranslationLanguage
    {
        get => EditorValue.TranslationLanguage;
        set => PublishEditorValue(nameof(TranslationLanguage), entry => entry with { TranslationLanguage = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.TranslationLanguage, b.TranslationLanguage),
            changed: () => {  });
    }
    private string _translationBody { get => EditorValue.TranslationBody; set => WriteEditorBacking(entry => entry with { TranslationBody = value }); }
    public string TranslationBody
    {
        get => EditorValue.TranslationBody;
        set => PublishEditorValue(nameof(TranslationBody), entry => entry with { TranslationBody = value }, (a, b) => EqualityComparer<string>.Default.Equals(a.TranslationBody, b.TranslationBody),
            changed: () => {  });
    }
    public bool IsResearch => Kind == "research";
    public bool IsShowcase => Kind == "showcase";
    public bool IsKnowledge => Kind == "knowledge";
    public bool HasSelected => Selected is not null;
    public bool HasSelectedMedia => SelectedMedia is not null;
    private void OnKindChanged(string value) => NotifyEditorDerived(nameof(IsResearch), nameof(IsShowcase), nameof(IsKnowledge));
    private EditorPresentation PrepareSelectedValue(EditorPresentation entry, ContentDocumentDto? value)
    {
        var canReadCredits = value is not null && _contributionAccess.CanRead(ContributionScope(value), value);
        // Ordinary selection keeps its actual four roster references. Existing owned
        // GET reads watch those receivers; their hook performs the original guarded edits.
        return entry with
        {
            Selected = value,
            ContributionsCursor = canReadCredits ? value!.ContributionsNextCursor : null,
            HasMoreContributions = canReadCredits && value!.ContributionsNextCursor is not null,
            TranslationMetadataCursor = value?.TranslationsNextCursor,
            HasMoreTranslationMetadata = value?.TranslationsNextCursor is not null,
            SelectedMedia = PreserveEditorEqual(entry.SelectedMedia, value?.Media.FirstOrDefault()),
            SelectedSource = PreserveEditorEqual(entry.SelectedSource, value?.Sources.FirstOrDefault()),
            SelectedTranslation = null, SelectedTutorialStep = null
        };
    }
    private void OnSelectedChanged(ContentDocumentDto? value, ReadPublication? receiver = null)
    {
        var readOwner = receiver ?? CaptureRead(nameof(Selected));
        var actorPublication = _actorPublicationRevision;
        bool Current() => readOwner.Current && actorPublication == _actorPublicationRevision && ReferenceEquals(_selected, value);
        StopSelectedPlayback(); if (!Current()) return;
        var canReadCredits = value is not null && _contributionAccess.CanRead(ContributionScope(value), value);
        // The selected writer already committed these scalar facts in its one actual
        // root handover. Do not create dependent commits that retire its own Changed.
        SelectedContributions.Clear(); if (!Current()) return;
        foreach (var credit in canReadCredits ? value!.Contributions : [])
        { if (!Current()) return; SelectedContributions.Add(VisibleContribution(credit)); }
        if (!Current()) return; TranslationMetadata.Clear();
        foreach (var item in value?.Translations ?? [])
        { if (!Current()) return; TranslationMetadata.Add(item); }
        if (!Current()) return; Revisions.Clear();
        if (!Current()) return; TranslationResults.Clear();
        if (!Current()) return; Preview.Clear();
        foreach (var property in new[] { nameof(HasMoreContributions), nameof(HasMoreTranslationMetadata),
            nameof(SelectedMedia), nameof(SelectedTranslation), nameof(SelectedSource), nameof(SelectedTutorialStep),
            nameof(HasSelectedMedia), nameof(SelectedTutorialSteps), nameof(HasSelectedShowcase), nameof(HasSelectedKnowledge),
            nameof(HasSelectedConnectedProject), nameof(HasSelectedProjectUrl), nameof(HasSelectedTutorialMedia),
            nameof(HasSelected), nameof(HasPublicCreator), nameof(CanStartCorrection), nameof(CanDiscussSelected) })
        {
            if (!Current()) return;
            if (receiver is not null) receiver.NotifyBackingChanging(property); else OnPropertyChanging(property);
            if (!Current()) return; OnPropertyChanged(property);
        }
    }

    [RelayCommand] public Task RefreshAsync() => IsDisposed ? Task.CompletedTask : LoadPageAsync(false);
    [RelayCommand] private Task MoreAsync() => _showingDrafts ? LoadDraftsAsync(true) : LoadPageAsync(true);
    private void PublishReadSelected(ReadPublication read, ContentDocumentDto? value) =>
        read.Value(nameof(Selected), _selected, value, () => _selected = value, changed: () => OnSelectedChanged(value));
    private void ReplaceReadDocument(ReadPublication read, ReadPublication selection, ContentDocumentDto item)
    {
        read.Check(); var old = Documents.FirstOrDefault(row => row.Id == item.Id);
        var wasSelected = old is not null && ReferenceEquals(Selected, old) && selection.Current;
        read.Step(() => { if (old is null) Documents.Add(item); else Documents[Documents.IndexOf(old)] = item; });
        if (wasSelected && selection.Current) PublishReadSelected(selection, item);
    }
    private void PublishReadCorrection(ReadPublication read, KnowledgeCorrectionProposalDto? value) =>
        read.Value(nameof(SelectedCorrection), _selectedCorrection, value, () => _selectedCorrection = value, changed: () =>
        {
            foreach (var name in new[] { nameof(HasSelectedCorrection), nameof(SelectedCorrectionContent), nameof(HasSelectedCorrectionContent),
                nameof(SelectedCorrectionReviewReason), nameof(HasUnavailableCorrection), nameof(CanCancelCorrection) }) read.Notify(name);
        });
    private Task LoadPageAsync(bool append)
    {
        var mode = Mode; var kind = Kind; var query = Query; var language = Language; var cursor = _cursor; var feedModes = HasFeedModes;
        var read = append ? CaptureRead(nameof(Mode), nameof(Kind), nameof(Query), nameof(Language))
            : CaptureRead(nameof(Mode), nameof(Kind), nameof(Query), nameof(Language), nameof(Selected));
        var selection = CaptureRead(nameof(Selected)); selection.TargetCurrent = () => read.Current;
        read.WatchRows(Documents, () => Documents);
        read.WatchRows(SelectedContributions, () => SelectedContributions);
        read.WatchRows(TranslationMetadata, () => TranslationMetadata);
        read.WatchRows(Revisions, () => Revisions);
        read.WatchRows(TranslationResults, () => TranslationResults);
        return StartRead(read, async (current, client, ct) =>
        {
            if (mode is "following" or "bookmarks" && !Session.IsSignedIn) { current.Status(Aquavelle.UI.Localization.AppText.Get("ui.sign.in.to.see.following.or.bookmarks")); return; }
            var filter = feedModes && (mode is "following" or "bookmarks") ? "" : "&kind=" + Uri.EscapeDataString(kind);
            var feed = feedModes ? "&mode=" + Uri.EscapeDataString(mode) : "";
            var path = $"api/v1/content/documents?q={Uri.EscapeDataString(query)}&language={Uri.EscapeDataString(language)}&limit=20" + filter + feed
                + (append && cursor is not null ? "&cursor=" + Uri.EscapeDataString(cursor) : "");
            var page = await client.GetAsync<Page<ContentDocumentDto>>(path, ct); current.Check();
            if (!append) { PublishReadSelected(current, null); current.Step(Documents.Clear); current.Step(() => _showingDrafts = false); }
            foreach (var item in page.Items)
            { current.Step(() => _contributionAccess.AcceptFresh(new(item.Id, item.Revision, false), item)); ReplaceReadDocument(current, selection, item); }
            current.Step(() => _cursor = page.NextCursor);
            current.Value(nameof(HasMore), _hasMore, _cursor is not null, () => _hasMore = _cursor is not null);
            current.Status(Documents.Count == 0 ? Aquavelle.UI.Localization.AppText.Get("ui.no.matching.published.content.yet") : Aquavelle.UI.Localization.AppText.Format("ui.0.items.loaded.source.language.and.evidence.remain.visible", Aquavelle.UI.Localization.AppText.Count("count.contentItems", Documents.Count)));
        });
    }
    [RelayCommand] private Task MyDraftsAsync() => IsDisposed ? Task.CompletedTask : LoadDraftsAsync(false);
    private Task LoadDraftsAsync(bool append)
    {
        var cursor = _cursor; var kinds = Kinds.ToArray();
        var read = append ? CaptureRead(nameof(Kind), nameof(Query)) : CaptureRead(nameof(Kind), nameof(Query), nameof(Selected));
        var selection = CaptureRead(nameof(Selected)); selection.TargetCurrent = () => read.Current;
        read.WatchRows(Documents, () => Documents);
        read.WatchRows(SelectedContributions, () => SelectedContributions);
        read.WatchRows(TranslationMetadata, () => TranslationMetadata);
        read.WatchRows(Revisions, () => Revisions);
        read.WatchRows(TranslationResults, () => TranslationResults);
        return StartRead(read, async (current, client, ct) =>
        {
            var path = "api/v1/content/drafts?limit=20" + (append && cursor is not null ? "&cursor=" + Uri.EscapeDataString(cursor) : "");
            var page = await client.GetAsync<Page<ContentDocumentDto>>(path, ct); current.Check();
            if (!append) { PublishReadSelected(current, null); current.Step(Documents.Clear); current.Step(() => _showingDrafts = true); }
            foreach (var item in page.Items.Where(item => kinds.Contains(item.Kind)))
            { current.Step(() => _contributionAccess.AcceptFresh(new(item.Id, item.Revision, true), item)); ReplaceReadDocument(current, selection, item); }
            current.Step(() => _cursor = page.NextCursor);
            current.Value(nameof(HasMore), _hasMore, _cursor is not null, () => _hasMore = _cursor is not null);
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.your.server.drafts.for.this.area.load.more.to.continue"));
        }, true);
    }
    [RelayCommand] public void NewDocument()
    {
        if (IsDisposed) return;
        if (HasDraft) { Status = Aquavelle.UI.Localization.AppText.Get("ui.save.or.discard.the.current.connected.draft.first"); return; }
        PublishEditorEdit(PrepareNewEditor, NewEditorResetProperties,
            "ui.this.editor.is.private.until.you.save.it.to.the");
    }
    [RelayCommand] private void EditSelected()
    {
        if (IsDisposed) return;
        var read = CaptureEditorReceiver();
        if (!read.Current) return;
        if (HasDraft) { TryPublishStatus(read.Publication, AppText.Get("ui.save.or.discard.your.current.draft.first"), () => read.Current); return; }
        if (Selected is not { } item || !Kinds.Contains(item.Kind)) return;
        if (item.OwnerProfileId != Session.CurrentProfile?.Id)
        { TryPublishStatus(read.Publication, AppText.Get("ui.content.owner.edit.only"), () => read.Current); return; }
        LoadEditor(read, item, correction: false);
    }
    [RelayCommand] private void ProposeCorrection()
    {
        if (IsDisposed) return;
        var read = CaptureEditorReceiver();
        if (!read.Current) return;
        if (HasDraft) { TryPublishStatus(read.Publication, AppText.Get("ui.save.or.discard.your.current.draft.first"), () => read.Current); return; }
        if (!CanStartCorrection || Selected is not { } item)
        { TryPublishStatus(read.Publication, AppText.Get("ui.knowledge.correction.unavailable"), () => read.Current); return; }
        if (LoadEditor(read, item, correction: true))
            TryPublishStatus(read.Publication, AppText.Get("ui.knowledge.correction.private.draft"), () => read.Current);
    }
    private ReadPublication CaptureEditorReceiver()
    {
        var read = CaptureRead(EditorPropertyNames);
        var generation = _editorGeneration; var input = _inputRevision;
        read.TargetCurrent = () => _editorRetirementFailure is null && _inputRevisionFailure is null && generation == _editorGeneration && input == _inputRevision;
        return read;
    }
    private static readonly string[] EditorPropertyNames =
    [
        nameof(SelectedMedia),
        nameof(SelectedTutorialStep),
        nameof(SelectedSource),
        nameof(SelectedTranslation),
        nameof(HasMoreContributions),
        nameof(HasMoreTranslationMetadata),
        nameof(TranslationResults),
        nameof(TranslationMetadata),
        nameof(Revisions),
        nameof(SelectedContributions),
        nameof(Kind),
        nameof(Language),
        nameof(Title),
        nameof(Summary),
        nameof(Body),
        nameof(Tags),
        nameof(Visibility),
        nameof(SourceUrl),
        nameof(SourceTitle),
        nameof(SourceLicense),
        nameof(SourceAuthor),
        nameof(SourceIdentifier),
        nameof(SourceVersion),
        nameof(SourceExternalVersion),
        nameof(SourceLanguage),
        nameof(SourceRightsUrl),
        nameof(SourcePublicationDate),
        nameof(SourceCorrectionStatus),
        nameof(MappingSource),
        nameof(MappingDataset),
        nameof(MappingVersion),
        nameof(MappingTaxonId),
        nameof(MappingUrl),
        nameof(Season),
        nameof(Environment),
        nameof(Scale),
        nameof(Setting),
        nameof(ResearchMethod),
        nameof(KnowledgeTopic),
        nameof(EvidenceKind),
        nameof(Applicability),
        nameof(Doi),
        nameof(InventionStage),
        nameof(ScientificName),
        nameof(Synonyms),
        nameof(Region),
        nameof(ChangeNote),
        nameof(StepTitle),
        nameof(StepInstructions),
        nameof(TranslationLanguage),
        nameof(TranslationTitle),
        nameof(TranslationSummary),
        nameof(TranslationBody),
        nameof(ResearchRetracted),
        nameof(IsEditing),
        nameof(IsCorrection),
        nameof(StepMedia),
        nameof(LinkedProject),
        nameof(Selected),
        nameof(SelectedStep),
        nameof(SelectedMapping),
        nameof(UploadedMedia),
        nameof(TutorialSteps),
        nameof(TaxonMappings),
        nameof(IsSecondaryDetailsExpanded),
    ];
    private static T PreserveEditorEqual<T>(T original, T next) => EqualityComparer<T>.Default.Equals(original, next) ? original : next;
    private static bool EditorFieldChanged(string name, EditorPresentation before, EditorPresentation after) => name switch
    {
        nameof(DraftCollections) => !SameEditorCollections(before, after),
        nameof(IsSecondaryDetailsExpanded) => before.IsSecondaryDetailsExpanded != after.IsSecondaryDetailsExpanded,
        nameof(SelectedMedia) => !EqualityComparer<MediaDto?>.Default.Equals(before.SelectedMedia, after.SelectedMedia),
        nameof(SelectedTutorialStep) => !EqualityComparer<TutorialStepDto?>.Default.Equals(before.SelectedTutorialStep, after.SelectedTutorialStep),
        nameof(SelectedSource) => !EqualityComparer<SourceDto?>.Default.Equals(before.SelectedSource, after.SelectedSource),
        nameof(SelectedTranslation) => !EqualityComparer<TranslationReviewDto?>.Default.Equals(before.SelectedTranslation, after.SelectedTranslation),
        nameof(HasMoreContributions) => !EqualityComparer<bool>.Default.Equals(before.HasMoreContributions, after.HasMoreContributions),
        nameof(HasMoreTranslationMetadata) => !EqualityComparer<bool>.Default.Equals(before.HasMoreTranslationMetadata, after.HasMoreTranslationMetadata),
        nameof(TranslationResults) => !EqualityComparer<ObservableCollection<TranslationReviewDto>>.Default.Equals(before.TranslationResults, after.TranslationResults),
        nameof(TranslationMetadata) => !EqualityComparer<ObservableCollection<TranslationDto>>.Default.Equals(before.TranslationMetadata, after.TranslationMetadata),
        nameof(Revisions) => !EqualityComparer<ObservableCollection<ContentDocumentDto>>.Default.Equals(before.Revisions, after.Revisions),
        nameof(SelectedContributions) => !EqualityComparer<ObservableCollection<PublicationContributionDto>>.Default.Equals(before.SelectedContributions, after.SelectedContributions),
        nameof(Kind) => !EqualityComparer<string>.Default.Equals(before.Kind, after.Kind),
        nameof(Language) => !EqualityComparer<string>.Default.Equals(before.Language, after.Language),
        nameof(Title) => !EqualityComparer<string>.Default.Equals(before.Title, after.Title),
        nameof(Summary) => !EqualityComparer<string>.Default.Equals(before.Summary, after.Summary),
        nameof(Body) => !EqualityComparer<string>.Default.Equals(before.Body, after.Body),
        nameof(Tags) => !EqualityComparer<string>.Default.Equals(before.Tags, after.Tags),
        nameof(Visibility) => !EqualityComparer<string>.Default.Equals(before.Visibility, after.Visibility),
        nameof(SourceUrl) => !EqualityComparer<string>.Default.Equals(before.SourceUrl, after.SourceUrl),
        nameof(SourceTitle) => !EqualityComparer<string>.Default.Equals(before.SourceTitle, after.SourceTitle),
        nameof(SourceLicense) => !EqualityComparer<string>.Default.Equals(before.SourceLicense, after.SourceLicense),
        nameof(SourceAuthor) => !EqualityComparer<string>.Default.Equals(before.SourceAuthor, after.SourceAuthor),
        nameof(SourceIdentifier) => !EqualityComparer<string>.Default.Equals(before.SourceIdentifier, after.SourceIdentifier),
        nameof(SourceVersion) => !EqualityComparer<string>.Default.Equals(before.SourceVersion, after.SourceVersion),
        nameof(SourceExternalVersion) => !EqualityComparer<string>.Default.Equals(before.SourceExternalVersion, after.SourceExternalVersion),
        nameof(SourceLanguage) => !EqualityComparer<string>.Default.Equals(before.SourceLanguage, after.SourceLanguage),
        nameof(SourceRightsUrl) => !EqualityComparer<string>.Default.Equals(before.SourceRightsUrl, after.SourceRightsUrl),
        nameof(SourcePublicationDate) => !EqualityComparer<string>.Default.Equals(before.SourcePublicationDate, after.SourcePublicationDate),
        nameof(SourceCorrectionStatus) => !EqualityComparer<string>.Default.Equals(before.SourceCorrectionStatus, after.SourceCorrectionStatus),
        nameof(MappingSource) => !EqualityComparer<string>.Default.Equals(before.MappingSource, after.MappingSource),
        nameof(MappingDataset) => !EqualityComparer<string>.Default.Equals(before.MappingDataset, after.MappingDataset),
        nameof(MappingVersion) => !EqualityComparer<string>.Default.Equals(before.MappingVersion, after.MappingVersion),
        nameof(MappingTaxonId) => !EqualityComparer<string>.Default.Equals(before.MappingTaxonId, after.MappingTaxonId),
        nameof(MappingUrl) => !EqualityComparer<string>.Default.Equals(before.MappingUrl, after.MappingUrl),
        nameof(Season) => !EqualityComparer<string>.Default.Equals(before.Season, after.Season),
        nameof(Environment) => !EqualityComparer<string>.Default.Equals(before.Environment, after.Environment),
        nameof(Scale) => !EqualityComparer<string>.Default.Equals(before.Scale, after.Scale),
        nameof(Setting) => !EqualityComparer<string>.Default.Equals(before.Setting, after.Setting),
        nameof(ResearchMethod) => !EqualityComparer<string>.Default.Equals(before.ResearchMethod, after.ResearchMethod),
        nameof(KnowledgeTopic) => !EqualityComparer<string>.Default.Equals(before.KnowledgeTopic, after.KnowledgeTopic),
        nameof(EvidenceKind) => !EqualityComparer<string>.Default.Equals(before.EvidenceKind, after.EvidenceKind),
        nameof(Applicability) => !EqualityComparer<string>.Default.Equals(before.Applicability, after.Applicability),
        nameof(Doi) => !EqualityComparer<string>.Default.Equals(before.Doi, after.Doi),
        nameof(InventionStage) => !EqualityComparer<string>.Default.Equals(before.InventionStage, after.InventionStage),
        nameof(ScientificName) => !EqualityComparer<string>.Default.Equals(before.ScientificName, after.ScientificName),
        nameof(Synonyms) => !EqualityComparer<string>.Default.Equals(before.Synonyms, after.Synonyms),
        nameof(Region) => !EqualityComparer<string>.Default.Equals(before.Region, after.Region),
        nameof(ChangeNote) => !EqualityComparer<string>.Default.Equals(before.ChangeNote, after.ChangeNote),
        nameof(StepTitle) => !EqualityComparer<string>.Default.Equals(before.StepTitle, after.StepTitle),
        nameof(StepInstructions) => !EqualityComparer<string>.Default.Equals(before.StepInstructions, after.StepInstructions),
        nameof(TranslationLanguage) => !EqualityComparer<string>.Default.Equals(before.TranslationLanguage, after.TranslationLanguage),
        nameof(TranslationTitle) => !EqualityComparer<string>.Default.Equals(before.TranslationTitle, after.TranslationTitle),
        nameof(TranslationSummary) => !EqualityComparer<string>.Default.Equals(before.TranslationSummary, after.TranslationSummary),
        nameof(TranslationBody) => !EqualityComparer<string>.Default.Equals(before.TranslationBody, after.TranslationBody),
        nameof(ResearchRetracted) => !EqualityComparer<bool>.Default.Equals(before.ResearchRetracted, after.ResearchRetracted),
        nameof(IsEditing) => !EqualityComparer<bool>.Default.Equals(before.IsEditing, after.IsEditing),
        nameof(IsCorrection) => !EqualityComparer<bool>.Default.Equals(before.IsCorrection, after.IsCorrection),
        nameof(StepMedia) => !EqualityComparer<MediaDto?>.Default.Equals(before.StepMedia, after.StepMedia),
        nameof(LinkedProject) => !EqualityComparer<ProjectDto?>.Default.Equals(before.LinkedProject, after.LinkedProject),
        nameof(Selected) => !EqualityComparer<ContentDocumentDto?>.Default.Equals(before.Selected, after.Selected),
        nameof(SelectedStep) => !EqualityComparer<TutorialStepDto?>.Default.Equals(before.SelectedStep, after.SelectedStep),
        nameof(SelectedMapping) => !EqualityComparer<TaxonMappingDto?>.Default.Equals(before.SelectedMapping, after.SelectedMapping),
        nameof(UploadedMedia) => !EqualityComparer<ObservableCollection<MediaDto>>.Default.Equals(before.UploadedMedia, after.UploadedMedia),
        nameof(TutorialSteps) => !EqualityComparer<ObservableCollection<TutorialStepDto>>.Default.Equals(before.TutorialSteps, after.TutorialSteps),
        nameof(TaxonMappings) => !EqualityComparer<ObservableCollection<TaxonMappingDto>>.Default.Equals(before.TaxonMappings, after.TaxonMappings),
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };
    private bool LoadEditor(ReadPublication read, ContentDocumentDto item, bool correction)
    {
        var prior = _contentEditorBorrow; _contentEditorBorrow = new object();
        try { return LoadEditorCore(read, item, correction); }
        finally { _contentEditorBorrow = prior; }
    }
    private bool LoadEditorCore(ReadPublication read, ContentDocumentDto item, bool correction)
    {
        if (!read.Current) return false;
        var originalGeneration = _editorGeneration; var originalValue = EditorValue; var ownedInput = _inputRevision;
        EditorPresentation? prepared = null;
        read.TargetCurrent = () => _editorRetirementFailure is null && _inputRevisionFailure is null && ownedInput == _inputRevision
            && (originalGeneration == _editorGeneration || ReferenceEquals(EditorValue, prepared));
        var stamp = _editorValues.Begin(this); // this exact synchronous receiver, before borrowed notifications
        EditorPresentation Prepare(EditorPresentation entry)
        {
            var source = item.Sources.FirstOrDefault();
            var linkedId = item.Showcase?.ProjectId;
            var canReadCredits = _contributionAccess.CanRead(ContributionScope(item), item);
            var value = entry with
            {
                EditorGeneration = checked(entry.EditorGeneration + 1), IsSecondaryDetailsExpanded = false, EditingId = item.Id, Revision = item.Revision,
                EditingSnapshot = item, SourceRetrieved = source?.RetrievedAtUtc ?? DateTimeOffset.UtcNow,
                Selected = PreserveEditorEqual(entry.Selected, item),
                SelectedMedia = PreserveEditorEqual(entry.SelectedMedia, item.Media.FirstOrDefault()),
                SelectedSource = PreserveEditorEqual(entry.SelectedSource, source),
                SelectedTranslation = null, SelectedTutorialStep = null, SelectedStep = null, SelectedMapping = null,
                ContributionsCursor = canReadCredits ? item.ContributionsNextCursor : null,
                HasMoreContributions = canReadCredits && item.ContributionsNextCursor is not null,
                TranslationMetadataCursor = item.TranslationsNextCursor, HasMoreTranslationMetadata = item.TranslationsNextCursor is not null,
                SelectedContributions = [], TranslationMetadata = [], Revisions = [], TranslationResults = [],
                Kind = item.Kind, Title = item.Title, Summary = item.Summary, Body = item.Body,
                Tags = string.Join(", ", item.Tags), Visibility = item.Visibility, Language = item.Language,
                SourceUrl = source?.Url ?? "", SourceTitle = source?.Title ?? "", SourceLicense = source?.License ?? "",
                SourceLanguage = source?.SourceLanguage ?? item.Language, SourceAuthor = source?.Author ?? "",
                SourceIdentifier = source?.Identifier ?? "", SourceVersion = source?.Version ?? "",
                SourceExternalVersion = source?.ExternalVersion ?? "", SourceRightsUrl = source?.RightsUrl ?? "",
                SourcePublicationDate = source?.PublicationDate ?? "", SourceCorrectionStatus = source?.CorrectionStatus ?? "current",
                LinkedProjectId = linkedId, LinkedProject = Projects?.Projects.FirstOrDefault(project => project.Id == linkedId),
                Season = item.Knowledge?.Season ?? "", Environment = item.Knowledge?.Environment ?? "",
                Scale = item.Knowledge?.Scale ?? "", Setting = item.Knowledge?.Setting ?? "",
                ResearchMethod = item.Research?.Method ?? "", EvidenceKind = item.Research?.EvidenceKind ?? "",
                Applicability = item.Research?.Applicability ?? "", Doi = item.Research?.Doi ?? "",
                ResearchRetracted = item.Research?.Retracted ?? false, KnowledgeTopic = item.Knowledge?.Topic ?? "",
                InventionStage = item.Showcase?.InventionStage ?? "idea", ScientificName = item.Knowledge?.ScientificName ?? "",
                Synonyms = string.Join(", ", item.Knowledge?.Synonyms ?? []), Region = item.Knowledge?.Region ?? "",
                ChangeNote = item.Knowledge?.ChangeNote ?? "", IsEditing = true, IsCorrection = correction,
                UploadedMedia = new ReentrantObservableCollection<MediaDto>(item.Media), TutorialSteps = new TutorialStepCollection(item.Showcase?.Steps ?? []),
                TaxonMappings = new ReentrantObservableCollection<TaxonMappingDto>(item.Knowledge?.TaxonMappings ?? [])
            };
            value = value with { SavedEditor = EditorFingerprint(value) };
            if (correction)
                value = value with
                {
                    // Original references remain immutable; these fields are for one additional citation.
                    SourceUrl = "", SourceTitle = "", SourceLicense = "", SourceAuthor = "", SourceIdentifier = "",
                    SourceVersion = "", SourceExternalVersion = "", SourceRightsUrl = "", SourcePublicationDate = "",
                    SourceCorrectionStatus = "current", SourceLanguage = item.Language, SourceRetrieved = DateTimeOffset.UtcNow
                };
            prepared = value;
            return value;
        }
        // DraftCollections is first: the actual persistence consumer rebinds before later field callbacks.
        var names = new[] { nameof(DraftCollections), nameof(UploadedMedia), nameof(TutorialSteps), nameof(TaxonMappings) }
            .Concat(EditorPropertyNames.Where(name => name is not (nameof(UploadedMedia) or nameof(TutorialSteps) or nameof(TaxonMappings))))
            .ToArray();
        void Commit() => _editorValues.TryPublish(this, stamp, Prepare, names, () => read.Current, (_, _) => false,
            name => { if (EditorFieldChanged(name, originalValue, prepared!)) read.NotifyBackingChanging(name); }, name =>
            {
                if (!EditorFieldChanged(name, originalValue, prepared!)) return;
                if (name == nameof(DraftCollections)) { BindEditorCollections(); _draftCollectionsNoticePending = true; }
                if (name == nameof(Selected)) OnSelectedChanged(prepared!.Selected, read);
                else if (name == nameof(Kind)) OnKindChanged(item.Kind);
                else if (name == nameof(InventionStage)) OnInventionStageChanged(InventionStage);
                else if (name is nameof(IsEditing) or nameof(IsCorrection)) NotifyEditorDerived(nameof(IsOwnerEditing));
                if (read.Current && ReferenceEquals(EditorValue, prepared))
                {
                    NotifyEditorReceiverChanged(name, revision => ownedInput = revision, () => OnPropertyChanged(name));
                    if (name == nameof(DraftCollections) && read.Current && ReferenceEquals(EditorValue, prepared)) _draftCollectionsNoticePending = false;
                }
            });
        PublishOriginalTutorialInput(Commit);
        return read.Current && ReferenceEquals(EditorValue, prepared) && IsEditing;
    }
    public bool TryEditDraft(ContentDocumentDto item)
    {
        if (IsDisposed) return false;
        var read = CaptureEditorReceiver();
        if (!read.Current || HasDraft || !Kinds.Contains(item.Kind, StringComparer.Ordinal)
            || item.OwnerProfileId != Session.CurrentProfile?.Id) return false;
        return LoadEditor(read, item, correction: false);
    }
    [RelayCommand] private void DiscardDraft() { if (IsDisposed) return; DiscardDraftCore(); }
    private void DiscardDraftCore() => PublishEditorEdit(PrepareDiscardedEditor, DiscardEditorResetProperties);
    [RelayCommand] private void ClearTranslation()
    {
        if (IsDisposed) return;
        if (TranslationTitle == "" && TranslationSummary == "" && TranslationBody == "") return;
        PublishEditorEdit(entry => entry with { TranslationTitle = "", TranslationSummary = "", TranslationBody = "" },
            [nameof(DraftCollections), nameof(TranslationBody), nameof(TranslationSummary), nameof(TranslationTitle)]);
    }
    [RelayCommand] private void AddStep()
    {
        if (IsDisposed) return;
        if (string.IsNullOrWhiteSpace(StepTitle) || string.IsNullOrWhiteSpace(StepInstructions)) { Status = Aquavelle.UI.Localization.AppText.Get("ui.give.this.tutorial.step.a.title.and.instructions"); return; }
        if (!UnicodeLimits.Fits(StepTitle, 200, 800) || !UnicodeLimits.Fits(StepInstructions, 8000, 32000)) { Status = Aquavelle.UI.Localization.AppText.Get("ui.the.step.text.exceeds.its.character.or.byte.limit"); return; }
        PublishRawRowEdit(entry =>
        {
            var rows = new TutorialStepCollection(entry.TutorialSteps);
            rows.Add(new(rows.Count + 1, entry.StepTitle, entry.StepInstructions, entry.StepMedia?.Id));
            return entry with { TutorialSteps = rows, StepTitle = "", StepInstructions = "", StepMedia = null };
        }, [nameof(DraftCollections), nameof(TutorialSteps), nameof(StepTitle), nameof(StepInstructions), nameof(StepMedia)]);
    }
    [RelayCommand] private void RemoveStep()
    { if (IsDisposed || SelectedStep is not { } step || TutorialSteps.Count == 0) return; PublishRawRowEdit(entry => PrepareLegacyStepRemoval(entry, step), [nameof(DraftCollections), nameof(TutorialSteps)]); }
    [RelayCommand] private Task UploadMediaAsync()
    {
        if (IsDisposed || IsBusy) return Task.CompletedTask;
        var editor = _editorGeneration; var rows = UploadedMedia; var originalFiles = _files;
        var correction = IsCorrection; var canPublish = Session.Policy.CanPublish;
        var uploadRecipients=CaptureReviewedMediaUpload();
        var read = CaptureRead(nameof(IsCorrection)); read.WatchRows(rows, () => UploadedMedia);
        MediaDto? attached = null;
        read.TargetCurrent = () => _editorRetirementFailure is null && editor == _editorGeneration && (attached is null || rows.Any(item => ReferenceEquals(item, attached)));
        WatchMediaUploadReview(read);
        SelectedStorageInputUse? work = _selectedInput; var hasKnownResult = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if(uploadRecipients is null){current.Status(AppText.Get("ui.media.recipients.refresh.required"));return;}
            if (correction) { current.Status(AppText.Get("ui.knowledge.correction.no.media.change")); return; }
            if (!canPublish) { current.Status(AppText.Get("ui.this.account.is.not.eligible.to.upload.publication.media")); return; }
            var presentationFailed = false;
            try
            {
                work = SelectedStorageInputUse.Begin(ref _selectedInput);
                await work.UseAttachmentAsync(originalFiles, ct, async file =>
                {
                    ct.ThrowIfCancellationRequested(); current.Check();
                    var contentType = Path.GetExtension(file.FileName).ToLowerInvariant() switch
                    { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".mp4" => "video/mp4", ".webm" => "video/webm", _ => throw new ArgumentException(AppText.Get("ui.choose.png.jpeg.mp4.or.webm.media")) };
                    var request = client.UploadMediaAsync(file.Stream, file.FileName, contentType, ct, reviewedRecipients: uploadRecipients); work.RequestTask = request;
                    var media = await request; work.ActualReturnedValue = media; hasKnownResult = true; ct.ThrowIfCancellationRequested();
                    try
                    {
                        current.Step(() => { rows.Add(media); attached = media; });
                        current.Status(AppText.Get("ui.media.uploaded.to.this.acting.profile.server.validation.and.processing"));
                    }
                    catch (Exception error) when (ReadPublication.IsPresentationFailure(error))
                    { presentationFailed = true; System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ReadPublication.UnwrapPresentationFailure(error)).Throw(); }
                });
            }
            catch (Exception error) when (presentationFailed || work is { ActualReturnedValue: not null, HasUnknownCleanup: true } && ReferenceEquals(error, work.OutcomeFailure))
            {
                // Only this normal return or this exact retained cleanup refusal supplies known-result wording.
                if (work is { ActualReturnedValue: not null, HasUnknownCleanup: true } && ReferenceEquals(error, work.OutcomeFailure)) hasKnownResult = true;
                throw ReadPublication.MarkPresentationFailure(error);
            }
        }, true, presentationFailureStatus: () => hasKnownResult ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task UploadCaptionAsync()
    {
        if (IsDisposed || IsBusy) return Task.CompletedTask;
        var captionReviewed=HasReviewedCaptionUpload;
        var editor = _editorGeneration; var rows = UploadedMedia; var originalFiles = _files;
        var correction = IsCorrection; var selected = CaptionMedia; var language = CaptionLanguage;
        var originalRow = selected is null ? null : rows.FirstOrDefault(item => item.Id == selected.Id);
        var row = originalRow;
        var read = CaptureRead(nameof(IsCorrection), nameof(CaptionMedia), nameof(CaptionLanguage));
        read.Watch(this,nameof(CaptionDisclosureAccepted));
        read.WatchRows(rows, () => UploadedMedia);
        read.TargetCurrent = () => _editorRetirementFailure is null && editor == _editorGeneration && (row is null || rows.Any(item => ReferenceEquals(item, row)));
        SelectedStorageInputUse? work = _selectedInput; var hasKnownResult = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if(!captionReviewed){current.Status(AppText.Get("ui.media.caption.review.required"));return;}
            if (correction) { current.Status(AppText.Get("ui.knowledge.correction.no.media.change")); return; }
            if (selected is null) { current.Status(AppText.Get("ui.choose.uploaded.video.media.for.this.caption")); return; }
            var presentationFailed = false;
            try
            {
                work = SelectedStorageInputUse.Begin(ref _selectedInput);
                await work.UseAttachmentAsync(originalFiles, ct, async file =>
                {
                    ct.ThrowIfCancellationRequested(); current.Check();
                    if (!Path.GetExtension(file.FileName).Equals(".vtt", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException(AppText.Get("ui.choose.a.utf.8.webvtt.caption.file"));
                    using var bounded = new MemoryStream(); var buffer = new byte[16384];
                    while (await file.Stream.ReadAsync(buffer, ct) is var count && count > 0)
                    { if (bounded.Length + count > 1024 * 1024) throw new InvalidDataException(AppText.Get("ui.caption.files.must.be.at.most.1.mib")); await bounded.WriteAsync(buffer.AsMemory(0, count), ct); }
                    bounded.Position = 0; current.Check();
                    var readTask = client.GetAsync<MediaDto>($"api/v1/content/media/{selected.Id:D}/status", ct); work.ReadTask = readTask;
                    var media = await readTask; ct.ThrowIfCancellationRequested(); current.Check();
                    if (media.Id != selected.Id) throw new InvalidDataException("The returned caption media does not match the selected media.");
                    var request = client.UploadCaptionAsync(media.Id, media.Revision, language, bounded, file.FileName, ct); work.RequestTask = request;
                    var caption = await request; work.ActualReturnedValue = caption; hasKnownResult = true; ct.ThrowIfCancellationRequested();
                    try
                    {
                        current.Check();
                        if (originalRow is not null)
                        {
                            var index = rows.ToList().FindIndex(item => ReferenceEquals(item, originalRow));
                            if (index < 0) return;
                            var updated = media with { Captions = media.Captions.Append(caption).ToArray() };
                            current.Step(() => { try { rows[index] = updated; } finally { row = updated; } });
                            current.Value(nameof(CaptionMedia), _captionMedia, updated, () => _captionMedia = updated);
                        }
                        current.Status(AppText.Get("ui.caption.uploaded.as.unreviewed.pending.review.against.this.media.revision"));
                    }
                    catch (Exception error) when (ReadPublication.IsPresentationFailure(error))
                    { presentationFailed = true; System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ReadPublication.UnwrapPresentationFailure(error)).Throw(); }
                });
            }
            catch (Exception error) when (presentationFailed || work is { ActualReturnedValue: not null, HasUnknownCleanup: true } && ReferenceEquals(error, work.OutcomeFailure))
            {
                // Only this normal return or this exact retained cleanup refusal supplies known-result wording.
                if (work is { ActualReturnedValue: not null, HasUnknownCleanup: true } && ReferenceEquals(error, work.OutcomeFailure)) hasKnownResult = true;
                throw ReadPublication.MarkPresentationFailure(error);
            }
        }, true, presentationFailureStatus: () => hasKnownResult ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task SaveDraftAsync() => SubmitEditorAsync(false);
    [RelayCommand] private Task PreparePublicationAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var read = CaptureEditorReceiver(); var correction = IsCorrection; var hasDraft = HasDraft;
        var id = _editingId; var revision = _revision; var review = Review; var returned = false;
        // Freeze the actual saved DTO before StartRead can publish borrowed Busy notifications.
        var savedPublication = !correction && !hasDraft
            ? SavedPublicationDisplay.Capture(_editingSnapshot, id, revision, Session.CurrentProfile?.Id) : null;
        return StartRead(read, async (current, client, ct) =>
        {
            if (correction) { current.Status(AppText.Get("ui.knowledge.correction.use.submit")); return; }
            if (hasDraft) { current.Status(AppText.Get("ui.save.current.changes.before.preparing.publication")); return; }
            if (id is not { } originalId || revision is not { } originalRevision)
            { current.Status(AppText.Get("ui.save.a.server.draft.first")); return; }
            var request = client.SendAsync<PreparedActionDto>(HttpMethod.Post, $"api/v1/content/documents/{originalId:D}/prepare-publication", new RevisionRequest(originalRevision), ct);
            var action = await request; returned = true;
            current.Step(() =>
            {
                if (action.ResourceId != originalId || action.ResourceRevision != originalRevision || action.CapabilityId != "content.publish")
                    throw new InvalidDataException(AppText.Get("ui.the.server.preparation.has.no.valid.exact.payload.identity"));
            });
            // The real original editor/input predicate remains meaningful after Busy ends.
            // It is not the domain message guard and does not rebind after later edits.
            current.Step(() => review.PresentOwned("content", action, presentationCurrent: () => current.Current, savedPublication: savedPublication));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task SubmitCorrectionAsync() => SubmitEditorAsync(true);
    [RelayCommand] private Task MyCorrectionsAsync() => LoadCorrectionsAsync(false);
    [RelayCommand] private Task MoreCorrectionsAsync() => LoadCorrectionsAsync(true);
    private Task LoadCorrectionsAsync(bool append)
    {
        var allowed = HasKnowledgeArea; var cursor = _correctionCursor;
        var read = append ? CaptureRead() : CaptureRead(nameof(SelectedCorrection));
        var selection = CaptureRead(nameof(SelectedCorrection)); selection.TargetCurrent = () => read.Current;
        read.WatchRows(Corrections, () => Corrections);
        return StartRead(read, async (current, client, ct) =>
        {
            if (!allowed) return;
            var page = await client.GetAsync<Page<KnowledgeCorrectionProposalDto>>("api/v1/content/correction-proposals/mine?limit=20"
                + (append && cursor is not null ? "&cursor=" + Uri.EscapeDataString(cursor) : ""), ct);
            current.Check(); if (!append) { PublishReadCorrection(current, null); current.Step(Corrections.Clear); }
            foreach (var proposal in page.Items)
            {
                current.Check(); var old = Corrections.FirstOrDefault(item => item.Id == proposal.Id);
                var selected = selection.Current && SelectedCorrection?.Id == proposal.Id;
                current.Step(() => { if (old is null) Corrections.Add(proposal); else Corrections[Corrections.IndexOf(old)] = proposal; });
                if (selected && selection.Current) PublishReadCorrection(append ? selection : current, proposal);
            }
            current.Step(() => _correctionCursor = page.NextCursor);
            current.Value(nameof(HasMoreCorrections), _hasMoreCorrections, _correctionCursor is not null, () => _hasMoreCorrections = _correctionCursor is not null);
            current.Status(AppText.Get("ui.knowledge.correction.status.loaded"));
        }, true);
    }
    [RelayCommand] private Task CancelCorrectionAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var proposal = SelectedCorrection; var rows = Corrections;
        var expected = proposal is null ? null : rows.FirstOrDefault(item => item.Id == proposal.Id);
        var read = CaptureRead(nameof(SelectedCorrection)); read.WatchRows(rows, () => Corrections);
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (proposal is not { Status: "proposed" }) return;
            var request = client.CancelKnowledgeCorrectionAsync(proposal.Id, proposal.Revision, ct);
            var updated = await request; returned = true;
            current.Check(); if (updated.Id != proposal.Id) throw new InvalidDataException(AppText.Get("ui.knowledge.correction.response.mismatch"));
            current.Step(() => PublishOriginalCorrectionSelection(current, null));
            var replaced = false; current.Step(() => replaced = ReplaceCorrection(updated, rows, expected, () => current.Current));
            if (!replaced) return;
            current.Step(() => PublishOriginalCorrectionSelection(current, updated));
            current.Status(AppText.Get("ui.knowledge.correction.cancelled"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    private bool ReplaceCorrection(KnowledgeCorrectionProposalDto proposal, ObservableCollection<KnowledgeCorrectionProposalDto> rows,
        KnowledgeCorrectionProposalDto? expected, Func<bool> current)
    {
        if (!current() || !ReferenceEquals(rows, Corrections)) return false;
        var actual = rows.FirstOrDefault(item => item.Id == proposal.Id);
        if (!ReferenceEquals(actual, expected)) return false; // a newer same-ID projection is not the original receiver
        if (actual is null) rows.Add(proposal); else rows[rows.IndexOf(actual)] = proposal;
        return current() && ReferenceEquals(rows, Corrections) && rows.Any(item => ReferenceEquals(item, proposal));
    }
    [RelayCommand] private Task BookmarkAsync() => SubmitDocumentFlagAsync(remove: false, report: false);
    [RelayCommand] private Task RemoveBookmarkAsync() => SubmitDocumentFlagAsync(remove: true, report: false);
    [RelayCommand] private Task ReportAsync() => SubmitDocumentFlagAsync(remove: false, report: true);
    private Task SubmitDocumentFlagAsync(bool remove, bool report)
    {
        if (IsDisposed) return Task.CompletedTask;
        var item = Selected; var reason = ReportReason; var details = ReportDetails;
        var read = report ? CaptureRead(nameof(Selected), nameof(ReportReason), nameof(ReportDetails)) : CaptureRead(nameof(Selected));
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (item is null) return;
            var payload = report ? ReportSubmissionRules.Validate(reason, details) : null;
            var path = $"api/v1/content/documents/{item.Id:D}/" + (report ? "report" : "bookmark");
            var request = client.SendAsync(remove ? HttpMethod.Delete : HttpMethod.Post, path, payload, ct);
            await request; returned = true;
            current.Status(AppText.Get(report ? "ui.report.submitted.for.moderation" : remove ? "ui.bookmark.removed" : "ui.bookmark.saved"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    [RelayCommand] private Task LoadRevisionsAsync()
    {
        var item = Selected; var read = CaptureRead(nameof(Selected));
        read.WatchRows(Revisions, () => Revisions);
        return StartRead(read, async (current, client, ct) =>
        {
            if (item is null) return;
            var page = await client.GetAsync<Page<ContentDocumentDto>>($"api/v1/content/documents/{item.Id:D}/revisions", ct);
            current.Rows(Revisions, page.Items, true);
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.revision.history.loaded.original.evidence.stays.attributed.to.its.revision"));
        });
    }
    [RelayCommand] private Task PlayStepMediaAsync()
    {
        if (IsDisposed || !HasSelectedTutorialMedia) return Task.CompletedTask;
        SelectedMedia = Selected!.Media.First(media => media.Id == SelectedTutorialStep!.MediaId);
        return PlayAsync();
    }
    [RelayCommand] private Task OpenProjectAsync() => IsDisposed || !HasSelectedConnectedProject || OpenLinkedProject is not { } open
        ? Task.CompletedTask : AdmitOperation(() => open(Selected!.Showcase!.ProjectId!.Value));
    [RelayCommand] private Task OpenProjectSourceAsync() => Selected?.Showcase?.ProjectUrl is { } url ? OpenLinkAsync(url, sourceLink: false) : Task.CompletedTask;
    [RelayCommand] private Task PlayAsync()
    {
        if (IsDisposed || IsBusy || Selected is not { } source || SelectedMedia is not { } selected || !source.Media.Any(media => media.Id == selected.Id)) return Task.CompletedTask;
        if (_playbackIntent is { Completion.IsCompletedSuccessfully: false } previous) return previous.Completion;
        var read = CaptureRead(nameof(Selected), nameof(SelectedMedia)); var close = PlaybackCloseBarrier;
        var intent = _playbackIntent = new PlaybackIntent(read.Publication.Token); var returned = false;
        read.TargetCurrent = () => _editorRetirementFailure is null && intent.IsCurrent && ReferenceEquals(_playbackIntent, intent);
        return intent.Start(() => StartRead(read, async (current, client, _) =>
        {
            var ct = intent.Token;
            try
            {
                current.Check();
                var request = client.SendAsync<MediaDto>(HttpMethod.Post, $"api/v1/content/media/{selected.Id:D}/playback", null, ct);
                var media = await request; returned = true;
                current.Check();
                // The workspace owns this complete close Task and can be joining this
                // same intent. Keep its original cancellable barrier, never a cycle.
                var closing = close(); await closing.WaitAsync(ct);
                current.Check();
                if (media.Id != selected.Id) throw new InvalidDataException(AppText.Get("ui.media.playback.selection.mismatch"));
                if (media.ContentType.StartsWith("image/", StringComparison.Ordinal))
                {
                    if (!Uri.TryCreate(media.Url, UriKind.Absolute, out var imageUri)) throw new InvalidDataException(AppText.Get("ui.the.image.has.no.ready.rendition"));
                    current.Check();
                    try { var opening = Preview.ShowAsync(imageUri, ct); await opening; }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception error) { throw ReadPublication.MarkPresentationFailure(error); }
                    current.Status(AppText.Get("ui.image.opened.from.a.short.lived.authorized.rendition")); return;
                }
                Aquavelle.Platform.Contracts.Media.MediaPlaybackAvailability? availability = null;
                current.Step(() => availability = _playback.Availability);
                if (!availability!.Available) { current.Status(availability.Reason ?? AppText.Get("ui.playback.is.unavailable")); return; }
                var rendition = (availability.SupportsHls ? media.Renditions.FirstOrDefault(item => item.Kind == "hls") : null)
                    ?? media.Renditions.FirstOrDefault(item => item.ContentType == "video/mp4");
                if (!Uri.TryCreate(rendition?.Url ?? media.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https")
                { current.Status(AppText.Get("ui.this.media.has.no.ready.https.rendition")); return; }
                current.Check();
                try
                {
                    var opening = intent.OpenAsync(_playback, new(media.Id, uri, rendition?.ContentType ?? media.ContentType, TimeSpan.Zero,
                        availability.SupportsSidecarCaptions ? media.Captions.Where(caption => caption.Status == "approved").ToArray() : []));
                    await opening;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception error) { throw ReadPublication.MarkPresentationFailure(error); }
                current.Status(AppText.Get(availability.UsesExternalBrowser ? "ui.playback.opened.in.your.browser.captions.and.transcripts.remain.linked.here" : "ui.playback.opened.in.the.native.player"));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null));
    }
    [RelayCommand] private async Task OpenCreatorAsync()
    { if (IsDisposed) return; if (Selected?.Author.PublicProfileId is { } id && OpenPublicProfile is not null) await OpenPublicProfile(id); }
    [RelayCommand] private Task SubmitTranslationAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var source = Selected; var language = TranslationLanguage; var title = TranslationTitle; var summary = TranslationSummary; var body = TranslationBody;
        var generation = _editorGeneration;
        var read = CaptureRead(nameof(Selected), nameof(TranslationLanguage), nameof(TranslationTitle), nameof(TranslationSummary), nameof(TranslationBody));
        read.TargetCurrent = () => _editorRetirementFailure is null && generation == _editorGeneration;
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if (source is null) return;
            var request = client.SendAsync(HttpMethod.Post, $"api/v1/content/documents/{source.Id:D}/translations",
                new TranslationInput(language, title, summary, body, source.Revision, "unreviewed"), ct);
            await request; returned = true;
            if (!ClearSubmittedTranslation(current)) return;
            current.Status(AppText.Get("ui.translation.contribution.submitted.for.review.against.this.source.revision.it"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    private bool ClearSubmittedTranslation(ReadPublication read)
    {
        read.Check(); EnsureEditorCohort();
        var stamp = _editorValues.Capture(this); var before = EditorValue; var ownedInput = _inputRevision;
        EditorPresentation? prepared = null;
        bool Current() => read.Current && _inputRevisionFailure is null && _editorRetirementFailure is null && ownedInput == _inputRevision;
        var result = ObservablePublicationResult.Refused;
        read.Step(() => result = _editorValues.TryPublish(this, stamp,
            entry => prepared = entry with { TranslationTitle = "", TranslationSummary = "", TranslationBody = "" },
            [nameof(TranslationTitle), nameof(TranslationSummary), nameof(TranslationBody)], Current, (entry, next) => entry == next,
            name => { if (EditorFieldChanged(name, before, prepared!)) read.NotifyBackingChanging(name); },
            name =>
            {
                if (!EditorFieldChanged(name, before, prepared!)) return;
                NotifyEditorReceiverChanged(name, revision => ownedInput = revision, () => OnPropertyChanged(name));
            }));
        return Current() && _editorValues.IsCurrent(this, stamp)
            && result is ObservablePublicationResult.Committed or ObservablePublicationResult.Unchanged;
    }
    internal override Task BeginStop(Innvt.Framework.Avalonia.Presentation.PresentationCleanup failures) =>
        BeginContentStop(failures);
    internal void CloseContentInput() { _contentInputClosed = true; _formRecovery?.CloseInput(); }
    private Task BeginContentStop(Innvt.Framework.Avalonia.Presentation.PresentationCleanup failures)
    { CloseContentInput(); return SelectedStorageInputUse.JoinOriginalStopAsync(Task.WhenAll(StopPlaybackIntent(), base.BeginStop(failures)), failures, () => _selectedInput); }
    public override void Dispose()
    {
        var cleanup = new PresentationCleanup();
        cleanup.Attempt(RetirePrivatePresentation);
        cleanup.Attempt(CloseContentInput);
        cleanup.Attempt(() => StopPlaybackIntent());
        cleanup.Attempt(DetachEditorCollections);
        cleanup.Attempt(() => Session.PropertyChanging -= OnActorPublishing);
        cleanup.Attempt(() => Session.PropertyChanged -= OnCorrectionContextChanged);
        cleanup.Attempt(Preview.Dispose); cleanup.Attempt(base.Dispose);
        cleanup.ThrowIfFailed();
    }
    private DocumentInput BuildInput(ContentInputValues raw)
    {
        var f = raw.Fields;
        if (f.Kind! == "showcase" && !InventionStages.Contains(f.InventionStage!, StringComparer.Ordinal)) throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.choose.an.approved.invention.stage.explicitly.the.unsupported.stored.stage.has.been.kept"));
        if (!UnicodeLimits.Fits(f.Title!, 200, 800) || !UnicodeLimits.Fits(f.Summary!, 2000, 8000) || !UnicodeLimits.Fits(f.Body!, 100000, 400000)) throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.the.document.exceeds.a.field.s.character.or.byte.limit"));
        return new()
    {
        Kind = f.Kind!, Title = f.Title!, Summary = f.Summary!, Body = f.Body!, Language = f.Language!, Tags = Split(f.Tags!), Visibility = f.Visibility!,
        Sources = (string.IsNullOrWhiteSpace(f.SourceUrl!) ? Enumerable.Empty<SourceDto>() : [new SourceDto { Url = f.SourceUrl!, Title = f.SourceTitle!, License = f.SourceLicense!,
            Author = f.SourceAuthor!, Identifier = f.SourceIdentifier!, Version = f.SourceVersion!, ExternalVersion = f.SourceExternalVersion!, RightsUrl = string.IsNullOrWhiteSpace(f.SourceRightsUrl!) ? null : f.SourceRightsUrl!,
            PublicationDate = string.IsNullOrWhiteSpace(f.SourcePublicationDate!) ? null : f.SourcePublicationDate!, CorrectionStatus = f.SourceCorrectionStatus!, SourceLanguage = f.SourceLanguage!, RetrievedAtUtc = f.SourceRetrievedAtUtc }])
            .Concat(f.IsCorrection ? raw.ExistingSources : raw.ExistingSources.Skip(1)).ToArray(),
        MediaIds = raw.UploadedMedia.Select(item => item.Id).ToArray(), ExpectedRevision = f.Revision,
        Research = f.Kind! == "research" ? new(f.Doi!, f.ResearchMethod!, f.EvidenceKind!, f.Applicability!, f.ResearchRetracted) : null,
        Showcase = f.Kind! == "showcase" ? new(raw.UploadedMedia.Any(item => item.ContentType!.StartsWith("video/")) ? "video" : "article", f.InventionStage!,
            f.ExistingProjectUrl, f.LinkedProjectId, raw.TutorialSteps.ToArray()) : null,
        Knowledge = f.Kind! == "knowledge" ? new(f.KnowledgeTopic!, f.ScientificName!, Split(f.Synonyms!), f.Region!, f.Season!, f.Environment!, f.Scale!, f.Setting!, f.ChangeNote!, raw.TaxonMappings.ToArray()) : null
    };
    }
    private static string[] Split(string value) => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    internal static PublicationContributionDto VisibleContribution(PublicationContributionDto credit) => credit.NoteAvailable ? credit : credit with { ChangeNote = "" };
    private void ReplaceDocument(ContentDocumentDto item)
    {
        var existing = Documents.FirstOrDefault(row => row.Id == item.Id);
        if (existing is null) Documents.Add(item);
        else { var wasSelected = ReferenceEquals(Selected, existing); Documents[Documents.IndexOf(existing)] = item; if (wasSelected) Selected = item; }
    }
    private ContributionReadScope ContributionScope(ContentDocumentDto source) => new(source.Id, source.Revision,
        source.OwnerProfileId == Session.CurrentProfile?.Id && (source.Status != "published" || _showingDrafts));
    [RelayCommand] private Task MoreContributionsAsync()
    {
        var source = Selected; var requestedCursor = _contributionsCursor;
        var read = CaptureRead(nameof(Selected), nameof(Mode));
        var originalScope = source is null ? (ContributionReadScope?)null : ContributionScope(source);
        read.WatchRows(SelectedContributions, () => SelectedContributions);
        return StartRead(read, async (current, client, ct) =>
        {
        if (source is null || requestedCursor is not { } cursor || originalScope is not { } scope) return;
        Page<PublicationContributionDto> page;
        try { page = await client.GetPublicationContributionsAsync(source.Id, source.Revision, cursor, 10, scope.Draft, ct); }
        catch (Aquavelle.Platform.Client.PlatformApiException error) when (error.StatusCode is System.Net.HttpStatusCode.Conflict or System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized)
        {
            current.Check(); current.Step(() => _contributionAccess.Deny(scope)); current.Step(SelectedContributions.Clear);
            current.Step(() => _contributionsCursor = null);
            current.Value(nameof(HasMoreContributions), _hasMoreContributions, false, () => _hasMoreContributions = false);
            current.Status(AppText.Get("ui.knowledge.contribution.reload"));
            return;
        }
        current.Check(); if (_contributionsCursor != cursor) return;
        if (page.Items.Any(credit => source.Contributions.Any(previous => previous.AppliedRevision == credit.AppliedRevision && previous != VisibleContribution(credit))))
            current.Step(() => _contributionAccess.Deny(scope));
        foreach (var credit in page.Items)
        {
            current.Check(); var safeCredit = VisibleContribution(credit);
            var existing = SelectedContributions.FirstOrDefault(item => item.AppliedRevision == credit.AppliedRevision);
            current.Step(() => { if (existing is null) SelectedContributions.Add(safeCredit);
                else SelectedContributions[SelectedContributions.IndexOf(existing)] = safeCredit; });
        }
        current.Step(() => _contributionsCursor = page.NextCursor);
        current.Value(nameof(HasMoreContributions), _hasMoreContributions, _contributionsCursor is not null, () => _hasMoreContributions = _contributionsCursor is not null);
        });
    }
    [RelayCommand] private Task MoreTranslationMetadataAsync()
    {
        var source = Selected; var requestedCursor = _translationMetadataCursor; var drafts = _showingDrafts;
        var read = CaptureRead(nameof(Selected), nameof(Mode));
        read.WatchRows(TranslationMetadata, () => TranslationMetadata);
        return StartRead(read, async (current, client, ct) =>
        {
            if (source is null || requestedCursor is not { } cursor) return;
            var page = await client.GetAsync<Page<TranslationDto>>($"api/v1/content/documents/{source.Id:D}/translation-metadata?draft={drafts.ToString().ToLowerInvariant()}&expectedRevision={source.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture)}&cursor={Uri.EscapeDataString(cursor)}&limit=20", ct);
            current.Check(); if (_showingDrafts != drafts || _translationMetadataCursor != cursor) return;
            foreach (var item in page.Items) { current.Check(); if (!TranslationMetadata.Contains(item)) current.Step(() => TranslationMetadata.Add(item)); }
            current.Step(() => _translationMetadataCursor = page.NextCursor);
            current.Value(nameof(HasMoreTranslationMetadata), _hasMoreTranslationMetadata, _translationMetadataCursor is not null, () => _hasMoreTranslationMetadata = _translationMetadataCursor is not null);
        });
    }
    [RelayCommand] private Task LoadTranslationsAsync()
    {
        var item = Selected; var language = TranslationLanguage;
        var read = CaptureRead(nameof(Selected), nameof(TranslationLanguage), nameof(SelectedTranslation));
        read.WatchRows(TranslationResults, () => TranslationResults);
        return StartRead(read, async (current, client, ct) =>
        {
            if (item is null) return;
            var page = await client.GetAsync<Page<TranslationReviewDto>>($"api/v1/content/documents/{item.Id:D}/translations?language={Uri.EscapeDataString(language)}", ct);
            current.Value(nameof(SelectedTranslation), _selectedTranslation, (TranslationReviewDto?)null, () => _selectedTranslation = null);
            current.Rows(TranslationResults, page.Items, true);
            var first = TranslationResults.FirstOrDefault();
            current.Value(nameof(SelectedTranslation), _selectedTranslation, first, () => _selectedTranslation = first);
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.approved.translations.loaded.for.this.source.revision.the.original.remains"));
        });
    }
    [RelayCommand] private Task OpenSourceAsync() => SelectedSource is { } source ? OpenLinkAsync(source.Url, sourceLink: true) : Task.CompletedTask;
    [RelayCommand] private Task OpenTranscriptAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var selected = SelectedMedia; var caption = SelectedCaption;
        var read = CaptureRead(nameof(Selected), nameof(SelectedMedia), nameof(SelectedCaption)); var returned = false;
        Exception? openFailure = null;
        return StartRead(read, async (current, client, ct) =>
        {
            if (selected is null || caption is not { Status: "approved" }) return;
            // DTO metadata is not a durable grant. Reauthorize this exact original media/caption.
            var request = client.SendAsync<MediaDto>(HttpMethod.Post, $"api/v1/content/media/{selected.Id:D}/playback", null, ct);
            var grant = await request; returned = true;
            current.Check();
            if (grant.Id != selected.Id) throw new InvalidDataException(AppText.Get("ui.media.playback.selection.mismatch"));
            var approved = grant.Captions.SingleOrDefault(item => item.Id == caption.Id && item.Status == "approved" && item.SourceRevision == grant.Revision);
            if (string.IsNullOrWhiteSpace(approved?.TranscriptUrl))
            { current.Status(AppText.Get("ui.this.approved.transcript.is.no.longer.available.for.the.current.media.revision")); return; }
            current.Check();
            try { var opening = Aquavelle.UI.Platform.PublicLink.OpenAsync(approved.TranscriptUrl, ct); await opening; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception error) { openFailure = error; throw ReadPublication.MarkPresentationFailure(error); }
            current.Status(AppText.Get("ui.the.current.approved.transcript.opened.through.a.short.lived.authorized.link"));
        }, presentationFailureStatus: () => openFailure is ArgumentException or NotSupportedException ? openFailure.Message
            : returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
    private Task OpenLinkAsync(string url, bool sourceLink)
    {
        if (IsDisposed) return Task.CompletedTask;
        var read = sourceLink ? CaptureRead(nameof(Selected), nameof(SelectedSource)) : CaptureRead(nameof(Selected));
        Exception? openFailure = null;
        return StartRead(read, async (current, _, ct) =>
        {
            current.Check();
            try { var opening = Aquavelle.UI.Platform.PublicLink.OpenAsync(url, ct); await opening; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception error) { openFailure = error; throw ReadPublication.MarkPresentationFailure(error); }
            current.Status(AppText.Get("ui.link.opened.in.your.browser.source.reuse.rights.remain.those"));
        }, presentationFailureStatus: () => openFailure is ArgumentException or NotSupportedException ? openFailure.Message : null);
    }
    [RelayCommand] private void ClearProjectLink() { if (IsDisposed) return; PublishEditorEdit(entry => entry with { LinkedProject = null, LinkedProjectId = null }, [nameof(DraftCollections), nameof(LinkedProject)]); }
    [RelayCommand] private void AddTaxonMapping()
    {
        if (IsDisposed) return;
        if (new[] { MappingSource, MappingDataset, MappingVersion, MappingTaxonId }.Any(string.IsNullOrWhiteSpace)) { Status = Aquavelle.UI.Localization.AppText.Get("ui.specify.the.source.namespace.dataset.exact.version.and.source.taxon"); return; }
        PublishRawRowEdit(entry =>
        {
            var rows = new ReentrantObservableCollection<TaxonMappingDto>(entry.TaxonMappings);
            rows.Add(new(entry.MappingSource, entry.MappingDataset, entry.MappingVersion, entry.MappingTaxonId,
                string.IsNullOrWhiteSpace(entry.MappingUrl) ? null : entry.MappingUrl));
            return entry with { TaxonMappings = rows, MappingSource = "", MappingDataset = "", MappingVersion = "", MappingTaxonId = "", MappingUrl = "" };
        }, [nameof(DraftCollections), nameof(TaxonMappings), nameof(MappingSource), nameof(MappingDataset),
            nameof(MappingVersion), nameof(MappingTaxonId), nameof(MappingUrl)]);
    }
    [RelayCommand] private void RemoveTaxonMapping() { if (IsDisposed) return; if (SelectedMapping is { } mapping) TaxonMappings.Remove(mapping); }
    private string EditorFingerprint() => EditorFingerprint(EditorValue);
    private static string EditorFingerprint(EditorPresentation editor)
    {
        // JSON escapes separators in user text, so two different edits cannot collide.
        var values = new System.Text.Json.Nodes.JsonArray();
        foreach (var value in new[] { editor.Kind, editor.Title, editor.Summary, editor.Body, editor.Language, editor.Tags, editor.Visibility,
            editor.SourceUrl, editor.SourceTitle, editor.SourceLicense, editor.SourceAuthor, editor.SourceIdentifier, editor.SourceVersion,
            editor.SourceExternalVersion, editor.SourceLanguage, editor.SourceRightsUrl, editor.SourcePublicationDate,
            editor.SourceCorrectionStatus, editor.ResearchMethod, editor.EvidenceKind, editor.Applicability, editor.Doi,
            editor.ResearchRetracted.ToString(), editor.InventionStage, editor.KnowledgeTopic, editor.ScientificName,
            editor.Synonyms, editor.Region, editor.Season, editor.Environment, editor.Scale, editor.Setting, editor.ChangeNote,
            editor.LinkedProjectId?.ToString() }) values.Add(value);
        foreach (var media in editor.UploadedMedia) values.Add(media.Id.ToString());
        foreach (var step in editor.TutorialSteps) values.Add(new System.Text.Json.Nodes.JsonArray(step.Order, step.Title, step.Instructions, step.MediaId?.ToString()));
        foreach (var mapping in editor.TaxonMappings) values.Add(new System.Text.Json.Nodes.JsonArray(mapping.Source, mapping.Dataset, mapping.Version, mapping.TaxonId, mapping.Url));
        return values.ToJsonString();
    }
    public override void ClearPrivateContext()
    {
        if (HasPendingContextClear) { ClearPrivateContextCore(); return; }
        var stamp = _editorValues.Begin(this); var identity = _editorValues.ValueIdentity;
        PublishOriginalTutorialInput(() =>
        {
            if (_editorValues.IsCurrent(this, stamp) && _editorValues.IsCurrentValue(this, identity))
                ClearPrivateContextCore(); // A later original input supersedes only this pending direct clear.
        });
    }
    private void ClearPrivateContextCore()
    {
        var prior = _contentEditorBorrow; _contentEditorBorrow = new object();
        try { ClearPrivateContextBody(); }
        finally
        {
            _contentEditorBorrow = prior;
            // Only this real privacy clear after original input closure may drop redundant
            // editable roots. Active editors and all original submitted work keep this session.
            if (_contentInputClosed && _formRecovery is { } closed)
            {
                RelinquishContentEditable(closed);
            }
        }
    }
    private void ClearPrivateContextBody()
    {
        // A prior pure base hook may already have installed this safe root before cancellation.
        // Never replace an editor installed by a later callback between that retirement and this clear.
        var inheritedClear = HasPendingContextClear; // sample actual parent custody before child entry consumes it
        var failures = new PresentationCleanup();
        if (!inheritedClear) failures.Attempt(RetirePrivatePresentation);
        var identity = _retiredEditorIdentity;
        var clear = BeginReadRetirement();
        bool OwnsEditor() => _editorValues.IsCurrentValue(this, identity);
        clear.TargetCurrent = OwnsEditor;
        ClearMediaUploadReview(clear);
        clear.WatchValues(nameof(SelectedCorrection), nameof(HasMoreCorrections), nameof(SelectedTranslation), nameof(SelectedSource), nameof(SelectedCaption), nameof(SelectedMedia), nameof(SelectedTutorialStep), nameof(HasMore), nameof(HasMoreContributions), nameof(HasMoreTranslationMetadata));
        clear.ViewStep(() => { _contributionAccess.Clear(); _correctionCursor = null; _cursor = null; _showingDrafts = false; });
        clear.Step(StopSelectedPlayback);
        clear.Property(nameof(Corrections), () => _readCorrections = []);
        clear.Property(nameof(Documents), () => _readDocuments = []);
        if (OwnsEditor())
        {
            _retiredEditorIdentity = null; // consume only this actual safe-root retirement receipt
            clear.Step(BindEditorCollections);
            clear.Step(() =>
            {
                _draftCollectionsNoticePending = true;
                OnPropertyChanged(nameof(DraftCollections));
                if (OwnsEditor()) _draftCollectionsNoticePending = false;
            });
            foreach (var name in EditorPropertyNames)
            {
                if (!OwnsEditor()) break;
                clear.Step(() => OnPropertyChanged(name));
            }
            clear.Step(() =>
            {
                NotifyEditorDerived(nameof(IsOwnerEditing), nameof(IsResearch), nameof(IsShowcase), nameof(IsKnowledge));
                NotifyInventionStageDerived();
            });
        }
        clear.Value(nameof(SelectedCorrection), _selectedCorrection, (KnowledgeCorrectionProposalDto?)null, () => _selectedCorrection = null, changed: () => { foreach (var name in new[] { nameof(HasSelectedCorrection), nameof(SelectedCorrectionContent), nameof(HasSelectedCorrectionContent), nameof(SelectedCorrectionReviewReason), nameof(HasUnavailableCorrection), nameof(CanCancelCorrection) }) clear.Notify(name); }, viewOnly: true);
        clear.Value(nameof(HasMoreCorrections), _hasMoreCorrections, false, () => _hasMoreCorrections = false, viewOnly: true);
        clear.Value(nameof(SelectedCaption), _selectedCaption, (CaptionDto?)null, () => _selectedCaption = null, viewOnly: true);
        clear.Value(nameof(CaptionMedia), _captionMedia, (MediaDto?)null, () => _captionMedia = null);
        clear.Value(nameof(Query), _query, "", () => _query = "");
        clear.Value(nameof(ReportReason), _reportReason, "", () => _reportReason = "");
        clear.Value(nameof(ReportDetails), _reportDetails, "", () => _reportDetails = "");
        clear.Value(nameof(HasMore), _hasMore, false, () => _hasMore = false, viewOnly: true);
        clear.Step(Preview.Clear);
        foreach (var name in new[] { nameof(HasSelected), nameof(HasPublicCreator), nameof(CanStartCorrection), nameof(CanDiscussSelected), nameof(CanProposeKnowledgeCorrection),
            nameof(SelectedTutorialSteps), nameof(HasSelectedShowcase), nameof(HasSelectedKnowledge), nameof(HasSelectedConnectedProject),
            nameof(HasSelectedProjectUrl), nameof(HasSelectedTutorialMedia) }) clear.Notify(name);
        clear.Step(() => CaptureRawInput()); failures.Attempt(clear.ThrowIfFailed); failures.ThrowIfFailed();
    }

}
public sealed record InventionStageChoice(string Value, string Label);

internal readonly record struct ContributionReadScope(Guid DocumentId, long Revision, bool Draft);

/// <summary>A denied credit read cannot be revived by selecting an older cached projection.</summary>
internal sealed class ContributionReadAccess
{
    private const int MaximumScopes = 64;
    private readonly HashSet<ContributionReadScope> _denied = [];
    private readonly Dictionary<ContributionReadScope, object> _fresh = [];
    private bool _requireFresh;
    public bool CanRead(ContributionReadScope scope, object projection) => !_denied.Contains(scope) && !_requireFresh
        || _fresh.TryGetValue(scope, out var accepted) && ReferenceEquals(accepted, projection);
    public void Deny(ContributionReadScope scope)
    {
        _fresh.Remove(scope);
        if (_requireFresh || _denied.Contains(scope)) return;
        if (_denied.Count < MaximumScopes) { _denied.Add(scope); return; }
        // Once the bound is reached, hiding cached reads is safer than forgetting a denial.
        _requireFresh = true; _denied.Clear(); _fresh.Clear();
    }
    public void AcceptFresh(ContributionReadScope scope, object projection)
    {
        if (!_requireFresh && !_denied.Contains(scope)) return;
        // Discarding fresh exceptions hides older reads; it never revives their denials.
        if (_fresh.Count >= MaximumScopes && !_fresh.ContainsKey(scope)) _fresh.Clear();
        _fresh[scope] = projection;
    }
    public void Clear() { _denied.Clear(); _fresh.Clear(); _requireFresh = false; }
}

#pragma warning restore MVVMTK0034

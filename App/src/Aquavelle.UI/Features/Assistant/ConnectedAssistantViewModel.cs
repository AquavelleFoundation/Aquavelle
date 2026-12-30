// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Assistant.Core;
using Aquavelle.UI.Platform;
using System.Collections.ObjectModel;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Avalonia.Presentation;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Client;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.AI.Abstractions;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Core.Recovery;
using Innvt.Framework.Abstractions.Recovery;

namespace Aquavelle.UI.Features.Assistant;

/// <summary>No model runs in the client. Server policy decides modality, family eligibility and typed actions.</summary>
public partial class ConnectedAssistantViewModel : ConnectedFeatureViewModel
{
    private SelectedStorageInputUse? _selectedInput;
    internal SelectedStorageInputUse? SelectedInputWork => _selectedInput;

    private readonly AppLocaleService locale;
    private readonly ILocalAttachmentFiles files;
    private FormRecoverySession<ConnectedAssistantRawForm>? _formRecovery;
    private readonly FormRecoveryRetentionScope _assistantRetentionScope;
    private readonly FormRecoveryRetentionScope.HistoryUseIdentity _assistantHistoryUse;
    internal FormRecoveryRetentionScope AssistantRetentionScope => _assistantRetentionScope;
    private WorkspaceOwnerConsentViewModel? _localSessionConsent;
    private bool _ownsLocalSessionConsent;
    public WorkspaceOwnerConsentViewModel LocalSessionConsent
    {
        get
        {
            if (_localSessionConsent is null)
            {
                _localSessionConsent = new(Session);
                _ownsLocalSessionConsent = true;
            }
            return _localSessionConsent;
        }
    }
    internal void AttachWorkspaceOwnerConsent(WorkspaceOwnerConsentViewModel consent)
    {
        ArgumentNullException.ThrowIfNull(consent);
        if (_ownsLocalSessionConsent)
            _localSessionConsent?.Dispose();
        _localSessionConsent = consent;
        _ownsLocalSessionConsent = false;
    }
    private long _inputRevision, _editorGeneration, _actorPublicationRevision;
    private bool _rawInputClosed, _actorPublicationExhausted;
    internal FormRecoverySession<ConnectedAssistantRawForm> FormRecovery => _formRecovery!;
    internal Exception? FormCaptureFailure { get; private set; }
    internal Exception? FirstFormCaptureFailure { get; private set; }
    internal Exception? FormBookkeepingFailure { get; private set; }
    internal Exception? FormDiagnosticFailure { get; private set; }
    internal Exception? ClosedSnapshotFailure { get; private set; }
    internal AssistantSubmission? LastAssistantSubmission { get; private set; }
    internal AssistantSubmission? LastRunSubmission { get; private set; }
    public ConnectedAssistantViewModel(CloudSessionViewModel session, ActionReviewViewModel review,
        AppLocaleService locale, ILocalAttachmentFiles files) : base(session)
    {
        this.locale = locale; this.files = files; Review = review;
        _assistantRetentionScope = new(16, 1, this);
        _assistantHistoryUse = _assistantRetentionScope.CreateHistoryUseIdentity(this);
        _formRecovery = new(this, CopyRawInput(), originalStore: null, maximumVersion: long.MaxValue,
            retentionPolicy: new Innvt.Framework.Abstractions.Recovery.FormRecoveryRetentionPolicy(16, 1),
            retentionScope: _assistantRetentionScope, sameOriginalFamilyRoot: this,
            originalHistoryUseIdentity: _assistantHistoryUse);
        Attachments.CollectionChanged += OnRawCollectionChanged;
        Session.PropertyChanging += OnActorPublishing;
    }
    // A real local body return, not a server receipt, exception, input flag or old-run acknowledgement.
    internal interface IAssistantLocalRequestOutcome { object RunIdentity { get; } }
    internal sealed record AssistantLocalValidationVerdict(object RunIdentity, string RefusalKey) : IAssistantLocalRequestOutcome;
    internal enum AssistantLocalRefusalStage { BusyBeforePublication, Context, Client, Authentication, BusyAdmission, EquipmentPolicy }
    internal sealed record AssistantLocalRefusalVerdict(object RunIdentity, bool IsIntegration,
        AssistantLocalRefusalStage Stage, string? RefusalKey) : IAssistantLocalRequestOutcome;
    internal enum AssistantLocalFailureStage { UnsupportedIntegrationKind, NullIntegrationEntitiesSplit }
    internal sealed record AssistantLocalFailureReceipt(object RunIdentity, AssistantLocalFailureStage Stage,
        Exception Failure) : IAssistantLocalRequestOutcome;
    internal sealed class AssistantSubmission(ConnectedAssistantViewModel owner, bool integration, AssistantSubmission? previous)
    {
        internal ConnectedAssistantViewModel OriginalOwner { get; } = owner;
        internal AssistantSubmission? Previous { get; set; } = previous;
        internal object RunIdentity { get; } = new();
        internal bool IsIntegration { get; } = integration;
        internal object ExternalVersion {get;}=owner._externalVersion;
        internal long ExternalRevision {get;}=owner._externalRevision;
        internal ExternalSearchRecipient[] ExternalSearches {get;set;}=[];
        internal FeaturePublication? Publication { get; set; }
        internal PlatformClient? OriginalClient { get; } = owner.Session.Client;
        internal object? OriginalAccount { get; } = owner.Session.Account;
        internal object? OriginalProfile { get; } = owner.Session.CurrentProfile;
        internal long OriginalContext { get; } = owner.Session.ContextVersion;
        internal long OriginalActorPublication { get; } = owner._actorPublicationRevision;
        internal CancellationToken OriginalToken { get; } = owner.ContextToken;
        internal long OriginalEditorGeneration { get; } = owner._editorGeneration;
        internal long SubmittedInputRevision { get; } = owner._inputRevision;
        internal Func<CancellationToken, Task>? OriginalPersistenceReceiver { get; } = owner.PersistRecoveryAsync;
        // The actual synchronous reader retains a received borrow before its first snapshot getter.
        // No direct raw/snapshot field enters asynchronous request state; failed/unreceived reads retain the issued borrow and its capture here.
        internal FormRecoverySession<ConnectedAssistantRawForm>.SnapshotBorrow? InputReadBorrow { get; set; }
        internal bool InputReadReturned { get; set; }
        internal bool InputReaderEntered { get; set; }
        internal bool LocalNullSplitCallEnded { get; set; }
        internal bool InputReadKnownFailedReturned { get; set; }
        internal Exception? LocalReaderFailureAcknowledgement { get; set; }
        internal FormRecoveryFailure[]? LocalReaderOrderedAcknowledgements { get; set; }
        internal string? InputRefusalKey { get; set; }
        internal Exception? InputReadFailure { get; set; }
        internal FormRecoverySession<ConnectedAssistantRawForm>.OriginalAction? Frame { get; set; }
        internal AssistantRunInput? ParsedRunInput { get; set; }
        internal IntegrationInput? ParsedIntegrationInput { get; set; }
        internal FormRecoverySession<ConnectedAssistantRawForm>.CaptureAdmission? CaptureAdmission { get; set; }
        internal FormRecoverySession<ConnectedAssistantRawForm>.ReturnFacts? RequiredReturns { get; set; }
        internal FormRecoverySession<ConnectedAssistantRawForm>.RetirementPreparation? RetirementPreparation { get; set; }
        internal Innvt.Framework.Abstractions.Recovery.FormRecoveryRetirementReceipt? RetirementReceipt { get; set; }
        internal object? OutcomeAcknowledgement { get; set; }
        internal IAssistantLocalRequestOutcome? LocalRequestReturn { get; set; }
        internal AssistantLocalRefusalVerdict? LocalRefusalBodyReturn { get; set; }
        internal AssistantLocalRefusalVerdict? LocalRefusalAcknowledgement { get; set; }
        internal AssistantLocalFailureStage? LocalFailureStage { get; set; }
        internal Exception? LocalFailure { get; set; }
        internal AssistantLocalFailureReceipt? LocalFailureAcknowledgement { get; set; }
        internal AssistantLocalValidationVerdict? LocalValidationBodyReturn { get; set; }
        internal AssistantLocalValidationVerdict? LocalValidationAcknowledgement { get; set; }
        internal FormRecoverySession<ConnectedAssistantRawForm>.OptionalAdmissionClosure? LocalOptionalClosure { get; set; }
        internal FormRecoverySession<ConnectedAssistantRawForm>.OptionalReturnNonEntryWitness?[] LocalNonEntryWitnesses { get; } = new FormRecoverySession<ConnectedAssistantRawForm>.OptionalReturnNonEntryWitness?[3];
        internal Task? OriginalBodyTask { get; set; }
        internal AssistantEventDto? TerminalReceipt { get; set; }
        internal Task? OriginalProducerTask { get; set; }
        internal int PersistenceCallsEntered { get; set; }
        internal Task? ActualFullTask { get; set; }
        internal Task? OriginalRequestTask { get; set; }
        internal Task? OriginalSendTask { get; set; }
        internal Task? CurrentPersistenceTask { get; set; }
        internal List<Task> OriginalPersistenceTasks { get; } = [];
        internal IAsyncEnumerable<AssistantEventDto>? OriginalEvents { get; set; }
        internal CancellationTokenSource? OriginalRunReceiver { get; set; }
        internal object? ActualReturnedDto { get; set; }
        internal bool SendReturnObserved { get; set; }
        internal bool CreationAttempted { get; set; }
        internal bool KnownRunAdopted { get; set; }
        internal bool TerminalObserved { get; set; }
        internal Exception? CaptureFailure { get; set; }
        internal object? FirstFailureReceiver { get; set; }
        internal Exception? FirstFailure { get; set; }
        internal List<Exception> Failures { get; } = [];
        internal Exception? BookkeepingFailure { get; set; }
    }
    private ConnectedAssistantRawForm CopyRawInput() => new(_prompt, _integrationKind, _integrationName,
        _allowedEntities, locale.Preferences.ContentLanguage, _provider, Attachments,
        _conversationId, _runId, NeedsRecovery);
    private bool CaptureRawInput()
    {
        if (_formRecovery is null || _rawInputClosed || IsDisposed) return false;
        try { _formRecovery.AcceptOwnedInput(CopyRawInput()); FormCaptureFailure = null; return true; }
        catch (Exception error) { FirstFormCaptureFailure ??= error; FormCaptureFailure = error; return false; }
    }
    private void ClearRawField(ref string field, string value, string property)
    {
        if (_rawInputClosed || IsDisposed)
        {
            if (field == value) return;
            field = value; OnPropertyChanged(property); return;
        }
        SetRawText(ref field, value, property);
    }
    private void AdvanceInputRevision()
    {
        if (_inputRevision == long.MaxValue) FormBookkeepingFailure ??= new InvalidOperationException("Assistant input revision is exhausted.");
        else _inputRevision++;
    }
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(Prompt) or nameof(IntegrationKind) or nameof(IntegrationName) or nameof(AllowedEntities))
        { AdvanceInputRevision(); CaptureRawInput(); if(args.PropertyName==nameof(Prompt))ResetExternalChoices(); }
        base.OnPropertyChanged(args);
    }
    private void OnRawCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
    { AdvanceInputRevision(); CaptureRawInput(); ResetExternalChoices(); }
    private void OnActorPublishing(object? sender, System.ComponentModel.PropertyChangingEventArgs args)
    {
        if (IsDisposed || args.PropertyName is not (nameof(CloudSessionViewModel.Account) or nameof(CloudSessionViewModel.CurrentProfile))) return;
        RetireExternalBacking();
        if (_actorPublicationRevision == long.MaxValue)
        { _actorPublicationExhausted = true; FormBookkeepingFailure ??= new InvalidOperationException("Assistant actor publication revision is exhausted."); }
        else _actorPublicationRevision++;
    }
    private void SetRawText(ref string field, string value, string property)
    {
        if (field == value || _rawInputClosed || IsDisposed) return;
        var account = Session.Account; var profile = Session.CurrentProfile; var token = ContextToken;
        var actor = _actorPublicationRevision; var editor = _editorGeneration; var input = _inputRevision;
        OnPropertyChanging(property);
        if (IsDisposed || token != ContextToken || !ReferenceEquals(account, Session.Account)
            || !ReferenceEquals(profile, Session.CurrentProfile) || actor != _actorPublicationRevision
            || editor != _editorGeneration || input != _inputRevision) return;
        field = value; OnPropertyChanged(property); // Raw copy precedes borrowed Changed observers.
    }
    private bool SameOriginalEditor(AssistantSubmission operation) => SameSubmissionIdentity(operation)
        && !Session.IsChangingContext && Session.IsContextReady;
    private bool SameSubmissionIdentity(AssistantSubmission operation) => !IsDisposed && !_actorPublicationExhausted
        && !operation.OriginalToken.IsCancellationRequested
        && operation.OriginalToken == ContextToken && operation.OriginalContext == Session.ContextVersion
        && operation.OriginalActorPublication == _actorPublicationRevision && operation.OriginalEditorGeneration == _editorGeneration
        && ReferenceEquals(operation.OriginalClient, Session.Client) && ReferenceEquals(operation.OriginalAccount, Session.Account)
        && ReferenceEquals(operation.OriginalProfile, Session.CurrentProfile)
        && (operation.IsIntegration||operation.ExternalSearches.Length==0||operation.CreationAttempted
            ||ReferenceEquals(operation.ExternalVersion,_externalVersion)&&operation.ExternalRevision==_externalRevision);
    private void RecordBookkeepingFailure(AssistantSubmission operation, Exception error)
    { operation.BookkeepingFailure ??= error; FormBookkeepingFailure ??= error; }
    private void RecordSubmissionFailure(AssistantSubmission operation, object receiver, Exception error)
    {
        if (operation.FirstFailure is null) { operation.FirstFailure = error; operation.FirstFailureReceiver = receiver; }
        if (operation.Failures.Any(item => ReferenceEquals(item, error))) return;
        try { operation.Failures.Add(error); } catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
        if (operation.Frame is { } frame)
        { try { FormRecovery.RecordActionFailure(frame, receiver, error); } catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); } }
        try { OperationDiagnostic?.Invoke(error); } catch (Exception diagnostic) { FormDiagnosticFailure ??= diagnostic; }
    }
    private void RecordSubmissionReturn(AssistantSubmission operation, object value)
    {
        operation.ActualReturnedDto = value; operation.SendReturnObserved = true;
        if (operation.Frame is { } frame)
        { try { FormRecovery.ObserveActionReturn(frame, value); } catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); } }
    }
    private Task SubmitAssistantAsync(bool integration)
    {
        if (IsDisposed || _rawInputClosed || IsBusy || FormBookkeepingFailure is not null) return Task.CompletedTask;
        RetireCompletedAssistantSubmissions();
        if (IsDisposed || _rawInputClosed || IsBusy || FormBookkeepingFailure is not null) return Task.CompletedTask;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AssistantSubmission? operation = null;
        try
        {
            var original = AdmitOperation(() =>
            {
                operation = CaptureBoundedAssistantSubmission(integration, out var capacityRefused);
                if (operation is null)
                {
                    if (capacityRefused) PublishAssistantCapacityFeedback();
                    return Task.CompletedTask;
                }
                if (operation.CaptureFailure is null)
                {
                    try
                    {
                        FormRecovery.BeginOriginalProducer(operation.RequiredReturns!);
                        BeginAssistantRequired(operation, 0);
                    }
                    catch (Exception error) { operation.CaptureFailure = error; RecordBookkeepingFailure(operation, error); }
                }
                var actual = SubmitAssistantCoreAsync(operation, entered.Task);
                operation.OriginalProducerTask = actual;
                RetainAssistantRequired(operation, 0, actual);
                return actual;
            });
            if (operation is not null)
            {
                operation.ActualFullTask = original; // Exact actual host return, including a real admission failure wrapper.
                if (operation.Frame is { } frame)
                { try { FormRecovery.RetainActionTask(frame, original); } catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); } }
            }
            return original;
        }
        finally { entered.TrySetResult(); }
    }
    private async Task SubmitAssistantCoreAsync(AssistantSubmission operation, Task entered)
    {
        await entered; var failures = new PresentationCleanup();
        try
        {
            if (operation.CaptureFailure is { } error) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            BeginAssistantRequired(operation, 1);
            var request = ExecuteAssistantRequestAsync(operation); operation.OriginalRequestTask = request;
            RetainAssistantRequired(operation, 1, request); await request;
        }
        catch (Exception error)
        { RecordSubmissionFailure(operation, operation.OriginalRequestTask ?? (object)this, error); failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        if (operation.Publication is { } publication)
            failures.Attempt(() => { try { ReleaseBusy(publication); } catch (Exception error) { RecordSubmissionFailure(operation, this, error); throw; } });
        failures.ThrowIfFailed();
    }
    // One encompassing admission; this is the original authenticated request body, not another reservation.
    private async Task<IAssistantLocalRequestOutcome?> ExecuteAssistantRequestAsync(AssistantSubmission operation)
    {
        if (IsDisposed) return null;
        if (IsBusy)
        {
            var refusal = new AssistantLocalRefusalVerdict(operation.RunIdentity, operation.IsIntegration,
                AssistantLocalRefusalStage.BusyBeforePublication, null);
            operation.LocalRequestReturn = refusal; return refusal;
        }
        var publication = CapturePublication(); operation.Publication = publication;
        bool Current() => SameSubmissionIdentity(operation);
        if (Session.IsChangingContext || !Session.IsContextReady)
            return ReturnRequestPreflight(operation, publication, AssistantLocalRefusalStage.Context,
                "ui.profile.context.changed.refresh.to.load.this.profile.s.content", Current);
        if (Session.Client is not { } client)
            return ReturnRequestPreflight(operation, publication, AssistantLocalRefusalStage.Client,
                "ui.configure.a.gateway.in.profile.local.projects.remain.available", Current);
        if (!Session.IsSignedIn || Session.CurrentProfile is null)
            return ReturnRequestPreflight(operation, publication, AssistantLocalRefusalStage.Authentication,
                "ui.sign.in.and.select.a.profile.for.this.action", Current);
        var ct = operation.OriginalToken; var cleanup = new PresentationCleanup();
        IAssistantLocalRequestOutcome? localVerdict = null; var knownLocalFailureHandled = false;
        try
        {
            // Busy's Changing/Changed observers may replace the actor before the original body enters.
            if (TryEnterBusy(publication, () => SameOriginalEditor(operation)))
            {
                try
                {
                    if (!SameOriginalEditor(operation)) throw new OperationCanceledException(operation.OriginalToken);
                    if (operation.IsIntegration)
                    {
                        var body = CreateCapturedIntegrationAsync(operation, client, ct);
                        operation.OriginalBodyTask = body; // Exact returned nested producer before its await.
                        localVerdict = await body;
                    }
                    else
                    {
                        var body = RunCapturedAssistantAsync(operation, client, ct);
                        operation.OriginalBodyTask = body;
                        localVerdict = await body;
                    }
                }
                catch (OperationCanceledException error) when (ct.IsCancellationRequested) { RecordSubmissionFailure(operation, this, error); }
                catch (PlatformApiException error)
                { RecordSubmissionFailure(operation, this, error); TryPublishStatus(publication, error.Problem.Detail ?? error.Problem.Title, Current); }
                catch (Exception error) when (error is ArgumentException or InvalidDataException or NotSupportedException)
                {
                    RecordSubmissionFailure(operation, this, error); TryPublishStatus(publication, error.Message, Current);
                    knownLocalFailureHandled = ReferenceEquals(operation.LocalFailure, error);
                }
                catch (Exception error)
                {
                    RecordSubmissionFailure(operation, this, error); TryPublishStatus(publication, AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), Current);
                    knownLocalFailureHandled = ReferenceEquals(operation.LocalFailure, error);
                }
            }
            else if (SameSubmissionIdentity(operation) && IsCurrentPublication(publication))
                localVerdict = new AssistantLocalRefusalVerdict(operation.RunIdentity, operation.IsIntegration,
                    AssistantLocalRefusalStage.BusyAdmission, null);
        }
        catch (Exception error)
        { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        finally { cleanup.Attempt(() => ReleaseBusy(publication)); }
        cleanup.ThrowIfFailed();
        if (knownLocalFailureHandled && operation.LocalFailureStage is { } stage && operation.LocalFailure is { } failure)
            localVerdict = new AssistantLocalFailureReceipt(operation.RunIdentity, stage, failure);
        operation.LocalValidationBodyReturn = localVerdict as AssistantLocalValidationVerdict;
        operation.LocalRequestReturn = localVerdict;
        return localVerdict; // Slot1's actual typed return occurs after the original cleanup/observer tail.
    }
    private AssistantLocalRefusalVerdict? ReturnRequestPreflight(AssistantSubmission operation,
        FeaturePublication publication, AssistantLocalRefusalStage stage, string refusalKey, Func<bool> current)
    {
        if (!TryPublishStatus(publication, AppText.Get(refusalKey), current)) return null;
        var verdict = new AssistantLocalRefusalVerdict(operation.RunIdentity, operation.IsIntegration, stage, refusalKey);
        operation.LocalRequestReturn = verdict; return verdict;
    }
    private async Task PersistCapturedRecoveryAsync(AssistantSubmission operation, CancellationToken ct)
    {
        if (!SameOriginalEditor(operation)) throw new OperationCanceledException(operation.OriginalToken);
        var receiver = operation.OriginalPersistenceReceiver
            ?? throw new InvalidOperationException(AppText.Get("ui.private.assistant.recovery.is.unavailable.the.request.was.not.sent"));
        try
        {
            var index = 3 + operation.PersistenceCallsEntered++;
            BeginAssistantRequired(operation, index);
            var original = receiver(ct); operation.CurrentPersistenceTask = original;
            RetainAssistantRequired(operation, index, original);
            try { operation.OriginalPersistenceTasks.Add(original); } catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
            await original;
        }
        catch (Exception error) { RecordSubmissionFailure(operation, receiver, error); throw; }
    }

    public ObservableCollection<AssistantConversationDto> Conversations { get; } = new ReentrantObservableCollection<AssistantConversationDto>();
    public ObservableCollection<AssistantRunHistoryDto> History { get; } = new ReentrantObservableCollection<AssistantRunHistoryDto>();
    public ObservableCollection<ToolDescriptor> EquipmentCapabilities { get; } = new ReentrantObservableCollection<ToolDescriptor>();
    public string[] IntegrationKinds { get; } = ["home-assistant", "mqtt"];
    public EquipmentServiceChoice[] HomeServices { get; } = [new(Aquavelle.UI.Localization.AppText.Get("ui.turn.switch.on"), "switch.turn_on"), new(Aquavelle.UI.Localization.AppText.Get("ui.turn.switch.off"), "switch.turn_off"), new(Aquavelle.UI.Localization.AppText.Get("ui.turn.light.on"), "light.turn_on"), new(Aquavelle.UI.Localization.AppText.Get("ui.turn.light.off"), "light.turn_off")];
    private AssistantConversationDto? _conversation;
    private long _conversationSelectionRevision, _providerSelectionRevision;
    private bool _readSelectionExhausted;
    private void AdvanceReadSelection(ref long revision)
    { if (revision == long.MaxValue) _readSelectionExhausted = true; else revision++; }
    public AssistantConversationDto? Conversation
    {
        get => _conversation;
        set
        {
            if (EqualityComparer<AssistantConversationDto?>.Default.Equals(_conversation, value)) return;
            var live = !IsDisposed;
            if (!live && value is not null) return;
            var publication = live ? CapturePublication() : null;
            var actor = _actorPublicationRevision; var selection = _conversationSelectionRevision;
            if (live)
            {
                OnPropertyChanging(nameof(Conversation));
                if (!IsCurrentPublication(publication!) || actor != _actorPublicationRevision
                    || selection != _conversationSelectionRevision) return;
            }
            _conversation = value; AdvanceReadSelection(ref _conversationSelectionRevision);
            OnPropertyChanged(nameof(Conversation));
        }
    }
    [ObservableProperty] private AssistantRunHistoryDto? _historyItem;
    [ObservableProperty] private ToolDescriptor? _equipmentCapability;
    [ObservableProperty] private EquipmentServiceChoice? _homeService;
    [ObservableProperty] private bool _equipmentOn;
    private string _integrationKind = "home-assistant";
    public string IntegrationKind { get => _integrationKind; set => SetRawText(ref _integrationKind, value, nameof(IntegrationKind)); }
    private string _integrationName = "";
    public string IntegrationName { get => _integrationName; set => SetRawText(ref _integrationName, value, nameof(IntegrationName)); }
    private string _allowedEntities = "";
    public string AllowedEntities { get => _allowedEntities; set => SetRawText(ref _allowedEntities, value, nameof(AllowedEntities)); }
    [ObservableProperty] private string _enrollmentToken = "";
    [ObservableProperty] private bool _revealEnrollment;
    public char EnrollmentMask => RevealEnrollment ? '\0' : '●';
    public bool IsHomeAssistant => EquipmentCapability?.Id == "home-assistant.service";
    public bool IsMqtt => EquipmentCapability?.Id == "mqtt.command";
    partial void OnEquipmentCapabilityChanged(ToolDescriptor? value) { AdvanceEquipmentInput(); OnPropertyChanged(nameof(IsHomeAssistant)); OnPropertyChanged(nameof(IsMqtt)); }
    partial void OnObservationChanged(ObservationDto? value) => AdvanceEquipmentInput();
    partial void OnHomeServiceChanged(EquipmentServiceChoice? value) => AdvanceEquipmentInput();
    partial void OnEquipmentOnChanged(bool value) => AdvanceEquipmentInput();
    partial void OnRevealEnrollmentChanged(bool value) => OnPropertyChanged(nameof(EnrollmentMask));
    public string ConnectorGuidance => Connector?.IsReference == true ? Aquavelle.UI.Localization.AppText.Get("ui.development.reference.connector.its.simulated.observations.are.not.physical.measurements.or.proof.of") : Aquavelle.UI.Localization.AppText.Get("ui.physical.integration.status.and.fresh.measured.observations.are.verified.by.the.server.before");
    private long _connectorSelectionRevision, _equipmentInputRevision, _enrollmentPresentationRevision;
    private bool _connectorRevisionExhausted;
    private void AdvanceConnectorRevision(ref long revision)
    { if (revision == long.MaxValue) _connectorRevisionExhausted = true; else revision++; }
    private void AdvanceEquipmentInput() => AdvanceConnectorRevision(ref _equipmentInputRevision);
    public void HideEnrollment()
    {
        AdvanceConnectorRevision(ref _enrollmentPresentationRevision);
        var tokenChanged = EnrollmentToken != string.Empty; var revealChanged = RevealEnrollment;
        // Commit private values before any borrowed notification, including a throwing observer.
#pragma warning disable MVVMTK0034
        _enrollmentToken = ""; _revealEnrollment = false;
#pragma warning restore MVVMTK0034
        var cleanup = new PresentationCleanup();
        if (tokenChanged) cleanup.Attempt(() => OnPropertyChanged(nameof(EnrollmentToken)));
        if (revealChanged) cleanup.Attempt(() => OnPropertyChanged(nameof(RevealEnrollment)));
        if (revealChanged) cleanup.Attempt(() => OnPropertyChanged(nameof(EnrollmentMask)));
        cleanup.ThrowIfFailed();
    }
    private Guid? _conversationId;
    private Guid? _runId;
    private readonly OperationAdmission _cancelOperations = new(2);
    private CancellationTokenSource? _run;
    public Func<CancellationToken, Task>? PersistRecoveryAsync { get; set; }
    [ObservableProperty] private bool _needsRecovery;
    partial void OnNeedsRecoveryChanged(bool value) => CaptureRawInput();
    public ActionReviewViewModel Review { get; }
    public ObservableCollection<ProviderCapabilities> Providers { get; } = new ReentrantObservableCollection<ProviderCapabilities>();
    public ObservableCollection<MediaDto> Attachments { get; } = new ReentrantObservableCollection<MediaDto>();
    public ObservableCollection<EvidenceReference> Evidence { get; } = new ReentrantObservableCollection<EvidenceReference>();
    public ObservableCollection<PreparedActionDto> Proposals { get; } = new ReentrantObservableCollection<PreparedActionDto>();
    public ObservableCollection<ConnectorInstance> Connectors { get; } = new ReentrantObservableCollection<ConnectorInstance>();
    public ObservableCollection<ObservationDto> Observations { get; } = new ReentrantObservableCollection<ObservationDto>();
    public override IEnumerable<System.Collections.Specialized.INotifyCollectionChanged> DraftCollections => [Attachments];
    public override bool HasDraft => FormCaptureFailure is not null || FormBookkeepingFailure is not null || !string.IsNullOrWhiteSpace(Prompt) || IsRunning || NeedsRecovery || Attachments.Count > 0 || !string.IsNullOrWhiteSpace(IntegrationName) || !string.IsNullOrWhiteSpace(AllowedEntities);
    private ProviderCapabilities? _provider;
    public ProviderCapabilities? Provider
    {
        get => _provider;
        set
        {
            if (EqualityComparer<ProviderCapabilities?>.Default.Equals(_provider, value)) return;
            if (!IsDisposed)
            {
                var account = Session.Account; var profile = Session.CurrentProfile; var token = ContextToken;
                var actor = _actorPublicationRevision; var editor = _editorGeneration; var input = _inputRevision;
                OnPropertyChanging(nameof(Provider));
                if (IsDisposed || token != ContextToken || !ReferenceEquals(account, Session.Account)
                    || !ReferenceEquals(profile, Session.CurrentProfile) || actor != _actorPublicationRevision
                    || editor != _editorGeneration || input != _inputRevision) return;
            }
            _provider = value; AdvanceReadSelection(ref _providerSelectionRevision); AdvanceInputRevision(); CaptureRawInput();
            OnProviderChanged(value); OnPropertyChanged(nameof(Provider));
        }
    }
    [ObservableProperty] private PreparedActionDto? _proposal;
    private ConnectorInstance? _connector;
    public ConnectorInstance? Connector
    {
        get => _connector;
        set
        {
            if (EqualityComparer<ConnectorInstance?>.Default.Equals(_connector, value)) return;
            var live = !IsDisposed;
            if (!live && value is not null) return;
            var account = Session.Account; var profile = Session.CurrentProfile; var token = live ? ContextToken : default;
            var actor = _actorPublicationRevision; var revision = _connectorSelectionRevision;
            if (live)
            {
                OnPropertyChanging(nameof(Connector));
                if (IsDisposed || token != ContextToken || actor != _actorPublicationRevision || revision != _connectorSelectionRevision
                    || !ReferenceEquals(account, Session.Account) || !ReferenceEquals(profile, Session.CurrentProfile)) return;
            }
            _connector = value; AdvanceConnectorRevision(ref _connectorSelectionRevision); AdvanceEquipmentInput();
            AdvanceConnectorRevision(ref _enrollmentPresentationRevision);
#pragma warning disable MVVMTK0034
            _equipmentCapability = null; _observation = null; _enrollmentToken = ""; _revealEnrollment = false;
#pragma warning restore MVVMTK0034
            var selected = _connectorSelectionRevision;
            bool Current() => (live ? !IsDisposed && token == ContextToken : IsDisposed && value is null)
                && selected == _connectorSelectionRevision
                && actor == _actorPublicationRevision && ReferenceEquals(value, _connector)
                && ReferenceEquals(account, Session.Account) && ReferenceEquals(profile, Session.CurrentProfile);
            var cleanup = new PresentationCleanup();
            void Publish(Action action) { if (Current()) cleanup.Attempt(action); }
            Publish(EquipmentCapabilities.Clear); Publish(Observations.Clear);
            foreach (var property in new[] { nameof(EquipmentCapability), nameof(IsHomeAssistant), nameof(IsMqtt),
                nameof(Observation), nameof(EnrollmentToken), nameof(RevealEnrollment), nameof(EnrollmentMask),
                nameof(ConnectorGuidance), nameof(Connector) })
                Publish(() => OnPropertyChanged(property));
            cleanup.ThrowIfFailed();
        }
    }
    [ObservableProperty] private ObservationDto? _observation;
    private string _prompt = "";
    public string Prompt { get => _prompt; set => SetRawText(ref _prompt, value, nameof(Prompt)); }
    [ObservableProperty] private string _response = "";
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _runProvenance = "";

    public string ProviderGuidance => Provider is null ? Aquavelle.UI.Localization.AppText.Get("ui.choose.an.actual.available.provider.no.model.weights.are.stored.in.this.app")
        : $"{Provider.DisplayName} · {Provider.Hosting} · {Provider.PrivacyStatus} · {Provider.UnavailableReason ?? AppText.Get(Provider.Available ? "ui.assistant.provider.available" : "ui.assistant.provider.unavailable")}";
    public string ProviderProvenance => Provider is { } provider
        ? DescribeProvenance(ProviderCapabilityMetadataAdapter.Project(provider)[0].Model!) : "";
    public string ProviderRecipients => !CompleteRecipients(Provider?.Recipients) ? AppText.Get("ui.assistant.recipients.refresh")
        : AppText.Format("ui.assistant.recipients.inference", Provider!.Recipients!.InferenceOrigin)
            + (Provider.Recipients.SafetyOrigin is { } safety ? "\n" + AppText.Format("ui.assistant.recipients.safety", safety) : "")
            + "\n" + AppText.Get("ui.assistant.recipients.storage");
    private static bool CompleteRecipients(AssistantRecipientDisclosure? value) => value is { SchemaVersion: 1, ConfigurationSha256.Length: 64 }
        && value.ConfigurationSha256.All(x => x is >= '0' and <= '9' or >= 'a' and <= 'f')
        && RecipientOrigin(value.InferenceOrigin) && (value.SafetyOrigin is null || RecipientOrigin(value.SafetyOrigin))
        && (value.IsMinor || value.SubjectIsMinor) == (value.SafetyOrigin is not null);
    private static bool RecipientOrigin(string? value) => value is { Length: > 0 and <= 2048 }
        && Uri.TryCreate(value, UriKind.Absolute, out var uri) && string.IsNullOrEmpty(uri.UserInfo)
        && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment)
        && (uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback) && value == uri.GetLeftPart(UriPartial.Authority);
    public string HistoryProvenance => HistoryItem is { } item
        ? DescribeProvenance(ProviderCapabilityMetadataAdapter.ModelProvenance(item.ModelId, item.ModelRevision, item.ServingConfigurationSha256)) : "";
    private void OnProviderChanged(ProviderCapabilities? value)
    { ResetExternalChoices(); OnPropertyChanged(nameof(ProviderGuidance)); OnPropertyChanged(nameof(ProviderProvenance)); OnPropertyChanged(nameof(ProviderRecipients)); }
    partial void OnHistoryItemChanged(AssistantRunHistoryDto? value) => OnPropertyChanged(nameof(HistoryProvenance));
    private static string DescribeProvenance(ProviderModelProvenance model) =>
        $"{AppText.Get("ui.assistant.model.id")}: {Known(model.ModelId)} · {AppText.Get("ui.assistant.model.revision")}: {Known(model.ModelRevision)} · {AppText.Get("ui.assistant.serving.configuration")}: {Known(model.ServingConfigurationSha256)}";
    private static string Known(string? value) => value ?? AppText.Get("ui.assistant.provenance.not.recorded");
    internal sealed class AssistantReadOperation(ConnectedAssistantViewModel owner, string kind, bool authenticated)
    {
        internal string Kind { get; } = kind;
        internal bool Authenticated { get; } = authenticated;
        internal FeaturePublication Publication { get; } = owner.CapturePublication();
        internal long Actor { get; } = owner._actorPublicationRevision;
        internal AssistantConversationDto? Conversation { get; } = owner._conversation;
        internal long ConversationSelection { get; } = owner._conversationSelectionRevision;
        internal long ProviderSelection { get; set; } = owner._providerSelectionRevision;
        internal Guid? PendingRun { get; } = owner._runId;
        internal bool NeedsRecovery { get; } = owner.NeedsRecovery;
        internal long EditorGeneration { get; } = owner._editorGeneration;
        internal object? RunSubmissionIdentity { get; } = owner._runSubmissionIdentity;
        internal Task? ActualFullTask { get; set; }
        internal Task? OriginalRequestTask { get; set; }
        internal object? ActualReturnedValue { get; set; }
        internal Exception? BodyFailure { get; set; }
    }
    internal AssistantReadOperation? LastReadOperation { get; private set; }
    private bool SameReadIdentity(AssistantReadOperation operation) => !_actorPublicationExhausted && !_readSelectionExhausted
        && IsCurrentPublication(operation.Publication) && operation.Actor == _actorPublicationRevision
        && (operation.Kind != "providers" || operation.ProviderSelection == _providerSelectionRevision)
        && (operation.Kind != "conversation" || operation.ConversationSelection == _conversationSelectionRevision
            && ReferenceEquals(operation.Conversation, Conversation) && operation.EditorGeneration == _editorGeneration
            && ReferenceEquals(operation.RunSubmissionIdentity, _runSubmissionIdentity) && operation.PendingRun == _runId);
    private bool CurrentRead(AssistantReadOperation operation) => SameReadIdentity(operation) && !Session.IsChangingContext
        && (!(operation.Authenticated || operation.Publication.Account is not null) || Session.IsContextReady);
    private Task StartRead(string kind, Func<AssistantReadOperation, PlatformClient, CancellationToken, Task> body,
        bool authenticated = true)
    {
        if (IsDisposed || IsBusy || _readSelectionExhausted) return Task.CompletedTask;
        // Freeze actual operands before RequestAsync can publish IsBusy or dispatch a request.
        var operation = new AssistantReadOperation(this, kind, authenticated); LastReadOperation = operation;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var original = RequestAsync(async (client, ct) =>
            {
                await entered.Task;
                if (!CurrentRead(operation) || !ReferenceEquals(client, operation.Publication.Client)
                    || ct != operation.Publication.Token) return;
                try { await body(operation, client, ct); }
                catch (Exception error) { operation.BodyFailure ??= error; throw; }
            }, authenticated, () => SameReadIdentity(operation));
            operation.ActualFullTask = original;
            return original;
        }
        finally { entered.TrySetResult(); }
    }
    private bool PublishReadProvider(AssistantReadOperation operation, ProviderCapabilities? value)
    {
        if (!CurrentRead(operation)) return false;
        if (EqualityComparer<ProviderCapabilities?>.Default.Equals(_provider, value)) return true;
        OnPropertyChanging(nameof(Provider));
        if (!CurrentRead(operation)) return false;
        _provider = value; AdvanceReadSelection(ref _providerSelectionRevision);
        operation.ProviderSelection = _providerSelectionRevision;
        AdvanceInputRevision(); CaptureRawInput();
        ResetExternalChoices();
        foreach (var property in new[] { nameof(ProviderGuidance), nameof(ProviderProvenance), nameof(ProviderRecipients), nameof(Provider) })
        { if (!CurrentRead(operation)) return false; OnPropertyChanged(property); }
        return CurrentRead(operation);
    }
    [RelayCommand] public Task RefreshAsync() => StartRead("providers", async (operation, client, ct) =>
    {
        var request = client.GetAsync<ProviderCapabilities[]>("api/v1/app-services/assistant/providers", ct);
        operation.OriginalRequestTask = request; var providers = await request; operation.ActualReturnedValue = providers;
        ct.ThrowIfCancellationRequested(); if (!CurrentRead(operation)) return;
        // Own the null reset before ItemsSource notifies SelectedItem=null; a later choice still invalidates.
        if (!PublishReadProvider(operation, null)) return;
        Providers.Clear(); if (!CurrentRead(operation)) return;
        foreach (var item in providers) { Providers.Add(item); if (!CurrentRead(operation)) return; }
        if (!PublishReadProvider(operation, providers.FirstOrDefault(item => item.Available))) return;
        TryPublishStatus(operation.Publication, AppText.Get("ui.actual.provider.availability.loaded.unavailable.providers.remain.labelled"), () => CurrentRead(operation));
    }, false);
    [RelayCommand] private Task AddImageAsync()
    {
        if (IsDisposed || IsBusy) return Task.CompletedTask;
        var editor = _editorGeneration; var rows = Attachments; var originalFiles = files;
        var provider = Provider; var eligible = CompleteRecipients(provider?.Recipients);
        var uploadRecipients=CaptureReviewedMediaUpload();
        var read = CaptureRead(nameof(Provider)); read.WatchRows(rows, () => Attachments);
        MediaDto? attached = null;
        read.TargetCurrent = () => editor == _editorGeneration && (attached is null || rows.Any(item => ReferenceEquals(item, attached)));
        WatchMediaUploadReview(read);
        SelectedStorageInputUse? work = _selectedInput; var hasKnownResult = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if(uploadRecipients is null){current.Status(AppText.Get("ui.media.recipients.refresh.required"));return;}
            if (!eligible || provider is not { Available: true, SupportsImages: true })
            { current.Status(AppText.Get("ui.image.transmission.is.unavailable.under.the.current.provider.or.family")); return; }
            var presentationFailed = false;
            try
            {
                work = SelectedStorageInputUse.Begin(ref _selectedInput);
                await work.UseAttachmentAsync(originalFiles, ct, async file =>
                {
                    ct.ThrowIfCancellationRequested(); current.Check();
                    var type = Path.GetExtension(file.FileName).ToLowerInvariant() switch { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", _ => throw new ArgumentException(AppText.Get("ui.choose.png.or.jpeg")) };
                    var request = client.UploadMediaAsync(file.Stream, file.FileName, type, ct, reviewedRecipients: uploadRecipients); work.RequestTask = request;
                    var media = await request; work.ActualReturnedValue = media; hasKnownResult = true; ct.ThrowIfCancellationRequested();
                    try
                    {
                        current.Step(() => { rows.Add(media); attached = media; });
                        current.Status(AppText.Get("ui.selected.image.uploaded.to.your.private.profile.running.the.selected"));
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
    [RelayCommand] private Task RunAssistantAsync() => SubmitAssistantAsync(false);

    public async Task<WorkspaceOwnerManagedRunResult> RunLocalConsentedPromptAsync(CancellationToken ct = default)
    {
        if (IsDisposed)
        {
            return new(
                Admitted: false,
                ConsentStatus: LocalSessionConsent.ConsentStatus,
                RuntimeOpenInvoked: false,
                LeaseRemainedCurrentAfterEntry: false,
                Provider: LocalSessionConsent.Provider,
                WorkspaceId: null,
                SessionId: null,
                RunId: null,
                OutputText: string.Empty,
                Completion: null,
                Detail: "Assistant view-model has been disposed.");
        }

        if (IsBusy || IsRunning)
        {
            return new(
                Admitted: false,
                ConsentStatus: LocalSessionConsent.ConsentStatus,
                RuntimeOpenInvoked: false,
                LeaseRemainedCurrentAfterEntry: false,
                Provider: LocalSessionConsent.Provider,
                WorkspaceId: null,
                SessionId: null,
                RunId: null,
                OutputText: string.Empty,
                Completion: null,
                Detail: "Assistant is already busy with another operation.");
        }

        var promptText = Prompt?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(promptText))
        {
            var requiredMessage = AppText.Get("ui.assistant.owner.consent.local.prompt.required");
            Status = requiredMessage;
            return new(
                Admitted: false,
                ConsentStatus: LocalSessionConsent.ConsentStatus,
                RuntimeOpenInvoked: false,
                LeaseRemainedCurrentAfterEntry: false,
                Provider: LocalSessionConsent.Provider,
                WorkspaceId: null,
                SessionId: null,
                RunId: null,
                OutputText: string.Empty,
                Completion: null,
                Detail: requiredMessage);
        }

        if (Attachments.Count > 0 ||
            ExternalSearches.Any(static choice => choice.IsSelected) ||
            EquipmentCapability is not null ||
            HomeService is not null ||
            Observation is not null ||
            EquipmentOn ||
            !string.IsNullOrWhiteSpace(IntegrationName) ||
            !string.IsNullOrWhiteSpace(AllowedEntities))
        {
            var boundaryMessage = AppText.Get("ui.assistant.owner.consent.local.offline.boundary");
            Status = boundaryMessage;
            return new(
                Admitted: false,
                ConsentStatus: LocalSessionConsent.ConsentStatus,
                RuntimeOpenInvoked: false,
                LeaseRemainedCurrentAfterEntry: false,
                Provider: LocalSessionConsent.Provider,
                WorkspaceId: null,
                SessionId: null,
                RunId: null,
                OutputText: string.Empty,
                Completion: null,
                Detail: boundaryMessage);
        }

        IsBusy = true;
        IsRunning = true;
        Response = string.Empty;
        RunProvenance = string.Empty;
        try
        {
            var result = await LocalSessionConsent.RunLocalConsentedTurnAsync(promptText, ct: ct);
            if (!IsDisposed)
            {
                Response = result.OutputText;
                RunProvenance = BuildLocalRunProvenance(result);
                Status = result.Detail ?? string.Empty;
            }
            return result;
        }
        finally
        {
            if (!IsDisposed)
            {
                IsRunning = false;
                IsBusy = false;
            }
        }
    }

    private string BuildLocalRunProvenance(WorkspaceOwnerManagedRunResult result)
    {
        if (result.Admitted && result.Completion is { Succeeded: true })
        {
            return $"Local Ava · Provider: {result.Provider ?? "unspecified"} · Run: {result.RunId ?? "none"} · Epoch: {LocalSessionConsent.CurrentEpoch}";
        }

        return $"Local Ava · {result.ConsentStatus} · Provider: {result.Provider ?? "none"}";
    }
    private async Task<AssistantLocalValidationVerdict?> RunCapturedAssistantAsync(AssistantSubmission operation, PlatformClient client, CancellationToken ct)
    {
        ReadAssistantInputOnce(operation, NeedsRecovery);
        if (operation.InputRefusalKey is { } refusal)
        {
            Status = AppText.Get(refusal);
            return new(operation.RunIdentity, refusal); // Only this successfully read, pre-run branch supplies a local verdict.
        }
        using var run = CancellationTokenSource.CreateLinkedTokenSource(ct);
        operation.OriginalRunReceiver = run; _run = run;
        // Actual recovery/run state is committed before presentation callbacks; no POST has been attempted yet.
        // The original assistant owner commits retained run/recovery or connector-reset facts before raw capture and fenced notifications.
#pragma warning disable MVVMTK0034
        _runId = null; _needsRecovery = true; _isRunning = true; CaptureRawInput();
#pragma warning restore MVVMTK0034
        try
        {
            OnPropertyChanged(nameof(IsRunning)); if (!SameOriginalEditor(operation)) return null;
            OnPropertyChanged(nameof(NeedsRecovery)); if (!SameOriginalEditor(operation)) return null;
            RunProvenance = ""; if (!SameOriginalEditor(operation)) return null;
            Response = ""; if (!SameOriginalEditor(operation)) return null;
            Evidence.Clear(); if (!SameOriginalEditor(operation)) return null;
            Proposals.Clear(); if (!SameOriginalEditor(operation)) return null;
            try { await PersistCapturedRecoveryAsync(operation, run.Token); }
            catch
            {
                if (SameOriginalEditor(operation))
                // The original assistant owner commits retained run/recovery or connector-reset facts before raw capture and fenced notifications.
#pragma warning disable MVVMTK0034
                { _needsRecovery = false; CaptureRawInput(); OnPropertyChanged(nameof(NeedsRecovery)); Status = AppText.Get("ui.assistant.recovery.storage.unavailable"); }
#pragma warning restore MVVMTK0034
                return null;
            }
            if (!SameOriginalEditor(operation)) return null;
            run.Token.ThrowIfCancellationRequested();
            BeginAssistantRequired(operation, 2);
            operation.CreationAttempted = true;
            var send = client.SendAsync<AssistantRunDto>(HttpMethod.Post, "api/v1/app-services/assistant/runs", operation.ParsedRunInput, run.Token);
            operation.OriginalSendTask = send; RetainAssistantRequired(operation, 2, send);
            var created = await send;
            // Known typed return and IDs precede cancellation, common projection and borrowed observers.
            operation.ActualReturnedDto = created; operation.SendReturnObserved = true;
            if (SameOriginalEditor(operation))
            { _runId = created.Id; _conversationId = created.ConversationId; operation.KnownRunAdopted = true; CaptureRawInput(); }
            RecordSubmissionReturn(operation, created);
            run.Token.ThrowIfCancellationRequested(); if (!SameOriginalEditor(operation)) return null;
            RunProvenance = DescribeProvenance(ProviderCapabilityMetadataAdapter.ModelProvenance(created.ModelId, created.ModelRevision, created.ServingConfigurationSha256));
            if (!SameOriginalEditor(operation)) return null;
            await PersistCapturedRecoveryAsync(operation, run.Token);
            run.Token.ThrowIfCancellationRequested(); if (!SameOriginalEditor(operation)) return null;
            var terminal = false;
            var events = client.ReadAssistantEventsAsync(created.Id, run.Token); operation.OriginalEvents = events;
            await foreach (var item in events)
            {
                run.Token.ThrowIfCancellationRequested(); if (!SameOriginalEditor(operation)) return null;
                if (item.Text is not null)
                {
                    if (Response.Length + item.Text.Length > 200000) throw new InvalidDataException(AppText.Get("ui.the.generated.response.exceeds.this.view.s.size.limit"));
                    Response += item.Text;
                }
                if (!SameOriginalEditor(operation)) return null;
                if (item.Evidence is not null)
                {
                    if (Evidence.Count + item.Evidence.Length > 500) throw new InvalidDataException(AppText.Get("ui.the.generated.evidence.exceeds.this.view.s.size.limit"));
                    foreach (var reference in item.Evidence) { if (!SameOriginalEditor(operation)) return null; Evidence.Add(reference); }
                }
                if (!SameOriginalEditor(operation)) return null;
                if (item.Proposal is not null)
                { if (Proposals.Count >= 100) throw new InvalidDataException(AppText.Get("ui.the.generated.proposals.exceed.this.view.s.size.limit")); Proposals.Add(item.Proposal); }
                if (!SameOriginalEditor(operation)) return null;
                if (item.Status is not null) Status = item.Status;
                if (!SameOriginalEditor(operation)) return null;
                if (item.Type == "completion" && (item.Status is "completed" or "failed" or "cancelled" or "unknown"))
                // The original assistant owner commits retained run/recovery or connector-reset facts before raw capture and fenced notifications.
#pragma warning disable MVVMTK0034
                { terminal = true; operation.TerminalObserved = true; operation.TerminalReceipt = item;
                  _needsRecovery = item.Status == "unknown";
                  if (operation.KnownRunAdopted && item.Status != "unknown") operation.OutcomeAcknowledgement = item;
                  CaptureRawInput(); OnPropertyChanged(nameof(NeedsRecovery)); break; }
#pragma warning restore MVVMTK0034
            }
            if (!terminal && SameOriginalEditor(operation)) Status = AppText.Get("ui.the.stream.ended.without.a.completion.receipt.the.result.remains");
        }
        catch (Exception error)
        {
            RecordSubmissionFailure(operation, operation.OriginalSendTask ?? (object)this, error);
            if (SameOriginalEditor(operation) && error is OperationCanceledException && run.IsCancellationRequested && !ct.IsCancellationRequested)
                Status = AppText.Get("ui.the.stream.stopped.locally.server.cancellation.is.confirmed.only.by");
            else if (SameOriginalEditor(operation) && (operation.SendReturnObserved || error is HttpRequestException or IOException or OperationCanceledException or System.Text.Json.JsonException))
                Status = AppText.Get(operation.SendReturnObserved ? "ui.assistant.stream.outcome.unconfirmed" : "ui.assistant.creation.outcome.unconfirmed");
            else throw;
        }
        finally
        {
            if (ReferenceEquals(_run, run)) _run = null;
            if (!operation.CreationAttempted && SameOriginalEditor(operation) && operation.FirstFailure is not null)
            // The original assistant owner commits retained run/recovery or connector-reset facts before raw capture and fenced notifications.
#pragma warning disable MVVMTK0034
            { _needsRecovery = false; CaptureRawInput(); OnPropertyChanged(nameof(NeedsRecovery)); }
#pragma warning restore MVVMTK0034
            if (!IsDisposed && operation.OriginalToken == ContextToken)
            // The original assistant owner commits retained run/recovery or connector-reset facts before raw capture and fenced notifications.
#pragma warning disable MVVMTK0034
            { _isRunning = false; OnPropertyChanged(nameof(IsRunning)); if(SameOriginalEditor(operation))ResetExternalChoices(); }
#pragma warning restore MVVMTK0034
        }
        return null;
    }
    private Task PersistRecoveryAsyncRequired(CancellationToken ct) =>
        (PersistRecoveryAsync ?? throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.private.assistant.recovery.is.unavailable.the.request.was.not.sent")))(ct);
    [RelayCommand] private Task StartSeparateRequestAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var editor = _editorGeneration; var actor = _actorPublicationRevision; var input = _inputRevision;
        var previousRun = _runId; var expectedRun = previousRun; var originalRun = _runSubmissionIdentity;
        var persistence = PersistRecoveryAsync;
        var read = CaptureRead(nameof(NeedsRecovery), nameof(IsRunning), nameof(Prompt), nameof(Provider),
            nameof(IntegrationKind), nameof(IntegrationName), nameof(AllowedEntities));
        read.TargetCurrent = () => !_rawInputClosed && !_actorPublicationExhausted && editor == _editorGeneration
            && actor == _actorPublicationRevision && input == _inputRevision && expectedRun == _runId
            && ReferenceEquals(originalRun, _runSubmissionIdentity);
        var persisted = false;
        return StartRead(read, async (current, _, ct) =>
        {
            if (!NeedsRecovery || IsRunning) return;
            var cleared = false;
            Exception RetainFailureAndRestore(Exception error)
            {
                var failures = new PresentationCleanup(ReadPublication.UnwrapPresentationFailure(error));
                if (cleared && !persisted && current.Current && !ct.IsCancellationRequested)
                {
                    try
                    {
#pragma warning disable MVVMTK0034 // Commit only this guarded publication's backing value.
                        current.Value(nameof(NeedsRecovery), NeedsRecovery, true,
                            () => { _runId = previousRun; expectedRun = previousRun; _needsRecovery = true; },
                            changed: () => CaptureRawInput());
#pragma warning restore MVVMTK0034
                    }
                    // Only this Value's own synthetic retirement is not a new callback failure.
                    // Raw observer failures are marked and stay ordered after the original failure.
                    catch (Exception retired) when (!current.Current && !ReadPublication.IsPresentationFailure(retired)) { }
                    catch (Exception later)
                    { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ReadPublication.UnwrapPresentationFailure(later)).Throw()); }
                }
                Exception settled = ReadPublication.UnwrapPresentationFailure(error);
                try { failures.ThrowIfFailed(); } catch (Exception actual) { settled = actual; }
                return ReadPublication.MarkPresentationFailure(settled);
            }
            try
            {
#pragma warning disable MVVMTK0034 // Commit only this guarded publication's backing value.
                current.Value(nameof(NeedsRecovery), NeedsRecovery, false,
                    () => { _runId = null; expectedRun = null; _needsRecovery = false; cleared = true; },
                    changed: () => CaptureRawInput());
#pragma warning restore MVVMTK0034
            }
            catch (Exception error) when (ReadPublication.IsPresentationFailure(error))
            { throw RetainFailureAndRestore(error); }
            try
            {
                var originalPersistenceTask = (persistence ?? throw new InvalidOperationException(
                    AppText.Get("ui.private.assistant.recovery.is.unavailable.the.request.was.not.sent")))(ct);
                await originalPersistenceTask;
                persisted = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception error) { throw RetainFailureAndRestore(error); }
            // Normal persistence return is a known local result. A later presentation failure
            // must not restore the old run or pretend the original persistence did not finish.
            current.Status(AppText.Get("ui.assistant.separate.request.ready"));
        }, true, presentationFailureStatus: () => AppText.Get(persisted
            ? "ui.assistant.separate.request.ready" : "ui.assistant.recovery.required"));
    }
    [RelayCommand] private Task CancelRunAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        _run?.Cancel(); // Local cancellation remains available even if the POST is refused.
        return IsDisposed ? Task.CompletedTask : StartOwned(_cancelOperations, CancelRunCoreAsync,
            error => { _cancelFailure ??= error; OperationDiagnostic?.Invoke(error); },
            () => { if (!IsDisposed) Status = AppText.Get("retry"); });
    }
    private Exception? _cancelFailure;
    internal Exception? CancelFailure => _cancelFailure;
    private async Task CancelRunCoreAsync()
    {
        if (_runId is not { } id || Session.Client is not { } client) return;
        var version = Session.ContextVersion;
        try { await client.SendAsync(HttpMethod.Post, $"api/v1/app-services/assistant/runs/{id:D}/cancel", null, ContextToken); if (!IsDisposed && version == Session.ContextVersion) Status = Aquavelle.UI.Localization.AppText.Get("ui.cancellation.requested.completed.effects.are.not.rolled.back"); }
        catch (OperationCanceledException) { }
        catch { if (!IsDisposed && version == Session.ContextVersion) Status = Aquavelle.UI.Localization.AppText.Get("ui.the.connection.closed.locally.server.cancellation.could.not.be.confirmed"); }
    }
    [RelayCommand] private void ReviewProposal()
    {
        if (IsDisposed) return;
        if (Proposal is not { } proposal) return;
        var editor = _editorGeneration; var actor = _actorPublicationRevision; var input = _inputRevision;
        var run = _runId; var originalRun = _runSubmissionIdentity;
        var read = CaptureRead(nameof(Proposal), nameof(Prompt), nameof(Provider), nameof(NeedsRecovery), nameof(IsRunning),
            nameof(IntegrationKind), nameof(IntegrationName), nameof(AllowedEntities));
        read.WatchRows(Attachments, () => Attachments);
        read.TargetCurrent = () => !_rawInputClosed && !_actorPublicationExhausted && !_readSelectionExhausted
            && FormCaptureFailure is null && FormBookkeepingFailure is null
            && editor == _editorGeneration && actor == _actorPublicationRevision && input == _inputRevision
            && run == _runId && ReferenceEquals(originalRun, _runSubmissionIdentity) && ReferenceEquals(proposal, Proposal);
        var area = proposal.CapabilityId.StartsWith("content.", StringComparison.Ordinal) ? "content"
            : proposal.CapabilityId.StartsWith("community.", StringComparison.Ordinal) ? "community"
            : proposal.CapabilityId.StartsWith("market.", StringComparison.Ordinal) || proposal.CapabilityId.StartsWith("haven.", StringComparison.Ordinal) || proposal.CapabilityId.StartsWith("integration.", StringComparison.Ordinal) ? "app-services" : null;
        if (area is null) { Status = Aquavelle.UI.Localization.AppText.Get("ui.this.proposed.capability.is.unsupported.by.the.current.app.no"); return; }
        Review.PresentOwned(area, proposal,
            presentationCurrent: () => read.Current && Session.IsContextReady && !Session.IsChangingContext);
    }
    [RelayCommand] private void ClearDraft() { if (IsDisposed) return; _editorGeneration++; Prompt = ""; Attachments.Clear(); if (!NeedsRecovery) _conversationId = null; CaptureRawInput(); }
    [RelayCommand] private Task LoadConnectorsAsync() => StartRead("connectors", async (operation, client, ct) =>
    {
        var request = client.GetAsync<ConnectorInstance[]>("api/v1/app-services/integrations", ct);
        operation.OriginalRequestTask = request; var items = await request; operation.ActualReturnedValue = items;
        ct.ThrowIfCancellationRequested(); if (!CurrentRead(operation)) return;
        Connectors.Clear(); if (!CurrentRead(operation)) return;
        foreach (var item in items) { Connectors.Add(item); if (!CurrentRead(operation)) return; }
    });
    internal sealed class ConnectorOperation(ConnectedAssistantViewModel owner, string kind, ConnectorInstance connector,
        EquipmentCommandInput? input)
    {
        internal string Kind { get; } = kind;
        internal FeaturePublication Publication { get; } = owner.CapturePublication();
        internal ConnectorInstance Connector { get; } = connector;
        internal PlatformClient? Client { get; } = owner.Session.Client;
        internal object? Account { get; } = owner.Session.Account;
        internal object? Profile { get; } = owner.Session.CurrentProfile;
        internal Guid? ProfileId { get; } = owner.Session.CurrentProfile?.Id;
        internal long Context { get; } = owner.Session.ContextVersion;
        internal long Actor { get; } = owner._actorPublicationRevision;
        internal CancellationToken Token { get; } = owner.ContextToken;
        internal long Selection { get; } = owner._connectorSelectionRevision;
        internal long Equipment { get; } = owner._equipmentInputRevision;
        internal long Enrollment { get; } = owner._enrollmentPresentationRevision;
        internal EquipmentCommandInput? Input { get; } = input;
        internal Task? ActualFullTask { get; set; }
        internal Task? OriginalRequestTask { get; set; }
        internal object? ActualReturnedValue { get; set; }
        internal Exception? FirstFailure { get; set; }
    }
    internal ConnectorOperation? LastConnectorOperation { get; private set; }
    private bool CurrentConnector(ConnectorOperation operation) => !IsDisposed && !_connectorRevisionExhausted && !_actorPublicationExhausted
        && !Session.IsChangingContext && Session.IsContextReady && !operation.Token.IsCancellationRequested
        && operation.Token == ContextToken && operation.Context == Session.ContextVersion
        && operation.Actor == _actorPublicationRevision && operation.Selection == _connectorSelectionRevision
        && ReferenceEquals(operation.Client, Session.Client) && ReferenceEquals(operation.Account, Session.Account)
        && ReferenceEquals(operation.Profile, Session.CurrentProfile) && ReferenceEquals(operation.Connector, Connector);
    private bool CurrentEquipment(ConnectorOperation operation) => CurrentConnector(operation)
        && operation.Equipment == _equipmentInputRevision && Session.Policy.CanControlEquipment;
    private bool CurrentEnrollment(ConnectorOperation operation) => CurrentConnector(operation)
        && operation.Enrollment == _enrollmentPresentationRevision && Session.Policy.CanControlEquipment;
    private Task StartConnectorOperation(string kind, Func<ConnectorOperation, PlatformClient, CancellationToken, Task> body,
        EquipmentCommandInput? input = null, Func<ConnectorOperation, string?>? presentationFailureStatus = null)
    {
        if (IsDisposed || IsBusy || _connectorRevisionExhausted || Connector is not { } connector) return Task.CompletedTask;
        // Freeze the actual target/context/input before RequestAsync can publish IsBusy.
        var operation = new ConnectorOperation(this, kind, connector, input); LastConnectorOperation = operation;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var original = RequestAsync(async (client, ct) =>
            {
                await entered.Task;
                if (!CurrentConnector(operation) || !ReferenceEquals(client, operation.Client) || ct != operation.Token) return;
                try { await body(operation, client, ct); }
                catch (Exception error) { operation.FirstFailure ??= ReadPublication.UnwrapPresentationFailure(error); throw; }
            }, true, presentationFailureStatus: presentationFailureStatus is null ? null : () => presentationFailureStatus(operation));
            operation.ActualFullTask = original;
            return original;
        }
        finally { entered.TrySetResult(); }
    }
    [RelayCommand] private Task LoadObservationsAsync() => StartConnectorOperation("observations", async (operation, client, ct) =>
    {
        var request = client.GetAsync<Page<ObservationDto>>($"api/v1/app-services/integrations/{operation.Connector.Id:D}/observations", ct);
        operation.OriginalRequestTask = request; var page = await request; operation.ActualReturnedValue = page;
        ct.ThrowIfCancellationRequested(); if (!CurrentConnector(operation)) return;
        if (page.Items.Any(item => item.ConnectorId != operation.Connector.Id))
            throw new InvalidDataException(AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"));
        Observations.Clear(); if (!CurrentConnector(operation)) return;
        foreach (var item in page.Items) { Observations.Add(item); if (!CurrentConnector(operation)) return; }
    });
    [RelayCommand] private Task PrepareEquipmentCommandAsync()
    {
        if (IsDisposed || IsBusy) return Task.CompletedTask;
        if (!Session.Policy.CanControlEquipment) { Status = Aquavelle.UI.Localization.AppText.Get("ui.this.account.cannot.control.equipment"); return Task.CompletedTask; }
        if (Connector is not { } connector || Observation is not { } observation || observation.ConnectorId != connector.Id) return Task.CompletedTask;
        if (EquipmentCapability is not { Available: true, Version: "1" } capability || !connector.Capabilities.Contains(capability.Id, StringComparer.Ordinal))
        { Status = Aquavelle.UI.Localization.AppText.Get("ui.load.and.select.an.available.registered.command.for.this.connector"); return Task.CompletedTask; }
        System.Text.Json.Nodes.JsonObject arguments;
        if (capability.Id == "home-assistant.service" && HomeService is { } service)
            arguments = new() { ["entityId"] = observation.EntityId, ["service"] = service.Service };
        else if (capability.Id == "mqtt.command")
            arguments = new() { ["entityId"] = observation.EntityId, ["command"] = "set-switch", ["value"] = EquipmentOn ? 1 : 0 };
        else { Status = Aquavelle.UI.Localization.AppText.Get("ui.this.command.version.has.no.supported.editor.nothing.was.sent"); return Task.CompletedTask; }
        using var json = System.Text.Json.JsonDocument.Parse(arguments.ToJsonString());
        var input = new EquipmentCommandInput(capability.Id, json.RootElement.Clone(), observation.Version);
        return StartConnectorOperation("prepare-command", async (operation, client, ct) =>
        {
            if (!CurrentEquipment(operation)) return;
            var request = client.SendAsync<PreparedActionDto>(HttpMethod.Post, $"api/v1/app-services/integrations/{operation.Connector.Id:D}/commands/prepare", operation.Input, ct);
            operation.OriginalRequestTask = request; var prepared = await request; operation.ActualReturnedValue = prepared;
            ct.ThrowIfCancellationRequested(); if (!CurrentEquipment(operation)) return;
            if (prepared.ResourceId != operation.Connector.Id || prepared.OwnerProfileId != operation.ProfileId || prepared.CapabilityId != "integration.command")
                throw new InvalidDataException(AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"));
            Review.PresentOwned("app-services", prepared,
                presentationCurrent: () => IsCurrentPublication(operation.Publication) && CurrentEquipment(operation));
        }, input);
    }
    [RelayCommand] private Task LoadHistoryAsync() => StartRead("conversations", async (operation, client, ct) =>
    {
        var request = client.GetAsync<Page<AssistantConversationDto>>("api/v1/app-services/assistant/conversations", ct);
        operation.OriginalRequestTask = request; var page = await request; operation.ActualReturnedValue = page;
        ct.ThrowIfCancellationRequested(); if (!CurrentRead(operation)) return;
        Conversations.Clear(); if (!CurrentRead(operation)) return;
        foreach (var item in page.Items) { Conversations.Add(item); if (!CurrentRead(operation)) return; }
    });
    [RelayCommand] private Task LoadConversationAsync() => StartRead("conversation", async (operation, client, ct) =>
    {
        if (operation.Conversation is not { } conversation) return;
        var request = client.GetAsync<Page<AssistantRunHistoryDto>>($"api/v1/app-services/assistant/conversations/{conversation.Id:D}/history", ct);
        operation.OriginalRequestTask = request; var page = await request; operation.ActualReturnedValue = page;
        ct.ThrowIfCancellationRequested(); if (!CurrentRead(operation)) return;
        History.Clear(); if (!CurrentRead(operation)) return;
        foreach (var item in page.Items) { History.Add(item); if (!CurrentRead(operation)) return; }
        bool SamePending() => CurrentRead(operation) && operation.EditorGeneration == _editorGeneration
            && ReferenceEquals(operation.RunSubmissionIdentity, _runSubmissionIdentity) && operation.PendingRun == _runId
            && operation.NeedsRecovery == NeedsRecovery;
        if (operation.PendingRun is { } pending && operation.NeedsRecovery && SamePending()
            && page.Items.Any(item => item.Id == pending && item.Status is "completed" or "failed" or "cancelled"))
        {
            OnPropertyChanging(nameof(NeedsRecovery)); if (!SamePending()) return;
#pragma warning disable MVVMTK0034
            _needsRecovery = false;
#pragma warning restore MVVMTK0034
            CaptureRawInput(); if (!CurrentRead(operation)) return;
            OnPropertyChanged(nameof(NeedsRecovery)); if (!CurrentRead(operation)) return;
        }
        TryPublishStatus(operation.Publication, AppText.Get("ui.history.loaded.reading.a.past.run.does.not.rerun.it"), () => CurrentRead(operation));
    });
    [RelayCommand] private void ContinueConversation()
    { if (IsDisposed) return; if (NeedsRecovery) { Status = AppText.Get("ui.assistant.recovery.required"); return; } if (Conversation is { } conversation) { _conversationId = conversation.Id; CaptureRawInput(); Status = Aquavelle.UI.Localization.AppText.Get("ui.the.next.explicit.send.uses.this.conversation.past.effects.are"); } }
    [RelayCommand] private Task LoadEquipmentCapabilitiesAsync() => StartConnectorOperation("capabilities", async (operation, client, ct) =>
    {
        var request = client.GetAsync<ToolDescriptor[]>($"api/v1/app-services/integrations/{operation.Connector.Id:D}/capabilities", ct);
        operation.OriginalRequestTask = request; var tools = await request; operation.ActualReturnedValue = tools;
        ct.ThrowIfCancellationRequested(); var equipment = operation.Equipment;
        bool CurrentPublication() => CurrentConnector(operation) && equipment == _equipmentInputRevision;
        if (!CurrentPublication()) return;
#pragma warning disable MVVMTK0034
        _equipmentCapability = null;
#pragma warning restore MVVMTK0034
        AdvanceEquipmentInput(); equipment = _equipmentInputRevision;
        EquipmentCapabilities.Clear(); if (!CurrentPublication()) return;
        foreach (var item in tools) { EquipmentCapabilities.Add(item); if (!CurrentPublication()) return; }
#pragma warning disable MVVMTK0034
        _equipmentCapability = EquipmentCapabilities.FirstOrDefault(item => item.Available);
#pragma warning restore MVVMTK0034
        AdvanceEquipmentInput(); equipment = _equipmentInputRevision;
        foreach (var property in new[] { nameof(EquipmentCapability), nameof(IsHomeAssistant), nameof(IsMqtt) })
        { OnPropertyChanged(property); if (!CurrentPublication()) return; }
    });
    [RelayCommand] private Task CreateIntegrationAsync() => SubmitAssistantAsync(true);
    private async Task<AssistantLocalRefusalVerdict?> CreateCapturedIntegrationAsync(AssistantSubmission operation, PlatformClient client, CancellationToken ct)
    {
        try
        {
            if (!Session.Policy.CanControlEquipment)
            {
                const string key = "ui.adult.operator.permission.is.required.for.equipment.enrollment";
                Status = AppText.Get(key);
                var verdict = new AssistantLocalRefusalVerdict(operation.RunIdentity, true, AssistantLocalRefusalStage.EquipmentPolicy, key);
                operation.LocalRefusalBodyReturn = verdict; return verdict;
            }
            ReadAssistantInputOnce(operation, needsRecovery: false);
            if (operation.InputRefusalKey is { } refusal)
            {
                var error = new ArgumentException(AppText.Get(refusal));
                operation.LocalFailureStage = AssistantLocalFailureStage.UnsupportedIntegrationKind;
                operation.LocalFailure = error; // Exact deliberate original fault, before its existing throw/report path.
                throw error;
            }
            var input = operation.ParsedIntegrationInput!;
            if (!SameOriginalEditor(operation)) throw new OperationCanceledException(operation.OriginalToken);
            BeginAssistantRequired(operation, 2);
            var send = client.SendAsync<ConnectorInstance>(HttpMethod.Post, "api/v1/app-services/integrations", input, ct);
            operation.OriginalSendTask = send; RetainAssistantRequired(operation, 2, send);
            var connector = await send; RecordSubmissionReturn(operation, connector);
            ct.ThrowIfCancellationRequested(); if (!SameOriginalEditor(operation)) return null;
            Connectors.Add(connector); if (!SameOriginalEditor(operation)) return null;
            AdoptReturnedConnector(operation, connector); if (!SameOriginalEditor(operation) || !ReferenceEquals(Connector, connector)) return null;
            if (_inputRevision == operation.SubmittedInputRevision)
            {
                // Clear the two submitted nonsecret values together, before borrowed publication.
                _integrationName = _allowedEntities = ""; AdvanceInputRevision(); CaptureRawInput();
                var clearedRevision = _inputRevision;
                base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(IntegrationName)));
                if (!SameOriginalEditor(operation) || _inputRevision != clearedRevision) return null;
                base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(AllowedEntities)));
            }
            if (SameOriginalEditor(operation)) Status = AppText.Get("ui.scoped.connector.created.pairing.your.own.outbound.edge.is.a");
        }
        catch (Exception error) { RecordSubmissionFailure(operation, operation.OriginalSendTask ?? (object)this, error); throw; }
        return null;
    }
    private void AdoptReturnedConnector(AssistantSubmission operation, ConnectorInstance connector)
    {
        // Original selection and its private derived resets precede borrowed callbacks. Never resume
        // the generated Connector setter with an old value after a callback publishes another actor.
        // The original assistant owner commits retained run/recovery or connector-reset facts before raw capture and fenced notifications.
#pragma warning disable MVVMTK0034
        _connector = connector; _equipmentCapability = null; _observation = null;
#pragma warning restore MVVMTK0034
        AdvanceConnectorRevision(ref _connectorSelectionRevision); AdvanceEquipmentInput();
        AdvanceConnectorRevision(ref _enrollmentPresentationRevision);
        var selection = _connectorSelectionRevision;
        // The original assistant owner commits retained run/recovery or connector-reset facts before raw capture and fenced notifications.
#pragma warning disable MVVMTK0034
        _enrollmentToken = ""; _revealEnrollment = false;
#pragma warning restore MVVMTK0034
        operation.OutcomeAcknowledgement = connector; // Exact returned connector adopted before borrowed notices.
        bool Current() => SameOriginalEditor(operation) && selection == _connectorSelectionRevision && ReferenceEquals(Connector, connector);
        OnPropertyChanging(nameof(Connector)); if (!Current()) return;
        EquipmentCapabilities.Clear(); if (!Current()) return;
        Observations.Clear(); if (!Current()) return;
        foreach (var property in new[] { nameof(EquipmentCapability), nameof(IsHomeAssistant), nameof(IsMqtt),
            nameof(Observation), nameof(EnrollmentToken), nameof(RevealEnrollment), nameof(EnrollmentMask),
            nameof(ConnectorGuidance), nameof(Connector) })
        { OnPropertyChanged(property); if (!Current()) return; }
    }
    [RelayCommand] private Task PrepareEnrollmentAsync() => StartConnectorOperation("enrollment", async (operation, client, ct) =>
    {
        if (!CurrentEnrollment(operation)) return;
        var request = client.SendAsync<EdgeEnrollmentDto>(HttpMethod.Post, $"api/v1/app-services/integrations/{operation.Connector.Id:D}/enrollment", null, ct);
        operation.OriginalRequestTask = request; var enrollment = await request; operation.ActualReturnedValue = enrollment;
        ct.ThrowIfCancellationRequested(); if (!CurrentEnrollment(operation)) return;
        if (enrollment.IntegrationId != operation.Connector.Id)
            throw new InvalidDataException(AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"));
#pragma warning disable MVVMTK0034
        _enrollmentToken = enrollment.EnrollmentToken; _revealEnrollment = false;
#pragma warning restore MVVMTK0034
        foreach (var property in new[] { nameof(EnrollmentToken), nameof(RevealEnrollment), nameof(EnrollmentMask) })
        { OnPropertyChanged(property); if (!CurrentEnrollment(operation)) return; }
        try
        {
            TryPublishStatus(operation.Publication, AppText.Format("ui.one.use.edge.enrollment.prepared.expires.0.existing.edge.credentials.are.revoked.by",
                AppText.Value(enrollment.ExpiresAtUtc, "u")), () => CurrentEnrollment(operation));
        }
        catch (Exception error) { throw ReadPublication.MarkPresentationFailure(error); }
    }, presentationFailureStatus: operation => operation.ActualReturnedValue is EdgeEnrollmentDto
        ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    public override void ClearPrivateContext()
    {
        try
        {
            var clear=BeginReadRetirement();RetireMediaUploadReview();RetireExternalBacking();
            var cleanup=new PresentationCleanup();
            cleanup.Attempt(()=>{ _editorGeneration++; _run?.Cancel(); _runId = _conversationId = null; ClearRawField(ref _prompt, "", nameof(Prompt)); Response = RunProvenance = ""; IsRunning = NeedsRecovery = false; Attachments.Clear(); Evidence.Clear(); Proposals.Clear(); Connectors.Clear(); Observations.Clear(); Provider = null; Providers.Clear(); Conversations.Clear(); History.Clear(); Conversation = null; HistoryItem = null; EquipmentCapabilities.Clear(); EquipmentCapability = null; EquipmentOn = false; HomeService = null; ClearRawField(ref _integrationName, "", nameof(IntegrationName)); ClearRawField(ref _allowedEntities, "", nameof(AllowedEntities)); Connector = null; Observation = null; HideEnrollment(); CaptureRawInput(); });
            ClearMediaUploadReview(clear);cleanup.Attempt(clear.ThrowIfFailed);cleanup.ThrowIfFailed();
        }
        finally
        {
            // The same original session still owns every action/provider/persistence/Task.
            // Ordinary active clears do not close, replace or relinquish its current input.
            if (_rawInputClosed && _formRecovery is { } closed)
            {
                try
                {
                    if (closed.TryGetOwnedInputStamp(out var exactClosedCurrent))
                        closed.TryRelinquishClosedInput(this, exactClosedCurrent, out _);
                }
                catch (Exception error) { ClosedSnapshotFailure ??= error; }
            }
        }
    }
    internal void CloseAssistantInput() { _rawInputClosed = true; _externalVersion=new object(); _externalDescriptors=[]; _externalChoices=Array.Empty<AssistantExternalSearchChoice>(); _formRecovery?.CloseInput(); }
    internal override Task BeginStop(PresentationCleanup failures)
    {
        CloseAssistantInput();
        var own = base.BeginStop(failures);
        var cancel = _cancelOperations.CloseAdmission();
        failures.Attempt(() => _run?.Cancel());
        // Shutdown never sends or replays a remote cancellation request.
        return SelectedStorageInputUse.JoinOriginalStopAsync(Task.WhenAll(own, cancel), failures, () => _selectedInput);
    }
    public override void Dispose()
    {
        CloseAssistantInput();
        try { TryRelinquishClosedAssistantInput(out _); }
        catch (Exception error) { ClosedSnapshotFailure ??= error; }
        Attachments.CollectionChanged -= OnRawCollectionChanged;
        Session.PropertyChanging -= OnActorPublishing;
        _cancelOperations.CloseAdmission();
        _run?.Cancel();
        if (_ownsLocalSessionConsent) _localSessionConsent?.Dispose();
        base.Dispose();
    }
}

public sealed record EquipmentServiceChoice(string Label, string Service);

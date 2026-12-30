// SPDX-License-Identifier: MPL-2.0
using Aquavelle.UI.Platform;
using System.Collections.ObjectModel;
using System.Globalization;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Client;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Core.Recovery;
using Aquavelle.UI.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

#pragma warning disable MVVMTK0034 // Explicit original-context publications commit guarded backing fields.
namespace Aquavelle.UI.Features.Discovery;

public partial class DiscoveryViewModel
{
    private SelectedStorageInputUse? _selectedInput;
    internal SelectedStorageInputUse? SelectedInputWork => _selectedInput;

    private ILocalAttachmentFiles? _proofFiles;
    private long? _proofRevision;
    public ObservableCollection<ListingEvidenceInput> ListingProof { get; } = new ReentrantObservableCollection<ListingEvidenceInput>();
    [ObservableProperty] private string _productName = "";
    [ObservableProperty] private string _scientificName = "";
    [ObservableProperty] private string _regulatoryIdentifier = "";
    private ListingEligibilityDto? _eligibility;
    private static readonly System.ComponentModel.PropertyChangingEventArgs EligibilityChangingArgs = new(nameof(Eligibility));
    private static readonly System.ComponentModel.PropertyChangedEventArgs EligibilityChangedArgs = new(nameof(Eligibility));
    public ListingEligibilityDto? Eligibility
    {
        get => _eligibility;
        set
        {
            if (EqualityComparer<ListingEligibilityDto?>.Default.Equals(_eligibility, value)) return;
            var previousBorrow = _marketEligibilitySetupBorrow; _marketEligibilitySetupBorrow = new object();
            try
            {
                _marketEligibilityPublicationInput = new object(); // Retire the original query continuation before borrowed setter hooks.
                var previous = _eligibility;
                OnEligibilityChanging(value); OnEligibilityChanging(previous, value);
                OnPropertyChanging(EligibilityChangingArgs);
                _eligibility = value;
                OnEligibilityChanged(value); OnEligibilityChanged(previous, value);
                OnPropertyChanged(EligibilityChangedArgs);
            }
            finally { _marketEligibilitySetupBorrow = previousBorrow; }
        }
    }
    partial void OnEligibilityChanging(ListingEligibilityDto? value);
    partial void OnEligibilityChanging(ListingEligibilityDto? oldValue, ListingEligibilityDto? newValue);
    partial void OnEligibilityChanged(ListingEligibilityDto? value);
    partial void OnEligibilityChanged(ListingEligibilityDto? oldValue, ListingEligibilityDto? newValue);
    [ObservableProperty] private MediaDto? _uploadedProof;
    [ObservableProperty] private ListingEvidenceInput? _selectedProof;
    [ObservableProperty] private string _proofKind = "";
    [ObservableProperty] private string _proofDescription = "";
    [ObservableProperty] private string _proofObservedUtc = "";
    [ObservableProperty] private string _proofExpiresUtc = "";
    partial void OnProductNameChanged(string value) => CaptureMarketInput();
    partial void OnScientificNameChanged(string value) => CaptureMarketInput();
    partial void OnRegulatoryIdentifierChanged(string value) => CaptureMarketInput();
    partial void OnProofKindChanged(string value) => CaptureMarketInput();
    partial void OnProofDescriptionChanged(string value) => CaptureMarketInput();
    partial void OnProofObservedUtcChanged(string value)
    {
        if (IsMarket && !string.IsNullOrEmpty(MarketProofUtcValidationMessage))
            MarketProofUtcValidationMessage = "";
        CaptureMarketInput();
    }
    partial void OnProofExpiresUtcChanged(string value)
    {
        if (IsMarket && !string.IsNullOrEmpty(MarketProofUtcValidationMessage))
            MarketProofUtcValidationMessage = "";
        CaptureMarketInput();
    }
    partial void OnUploadedProofChanged(MediaDto? value) => CaptureMarketInput();
    partial void OnSelectedProofChanged(ListingEvidenceInput? value) => CaptureMarketInput();
    public string[] ProofKinds => Eligibility?.RequiredEvidenceKinds ?? [];
    partial void OnEligibilityChanged(ListingEligibilityDto? value) => OnPropertyChanged(nameof(ProofKinds));

    private readonly List<MarketEligibilityRead> _marketEligibilityReads = [];
    internal IReadOnlyList<MarketEligibilityRead> MarketEligibilityReads => _marketEligibilityReads.AsReadOnly();

    /// <summary>Original read receivers/tasks/results, separate from raw copies and publication authority.</summary>
    internal sealed class MarketEligibilityRead(FeaturePublication publication, FormRecoverySession<MarketListingRawForm> recovery,
        FormRecoverySession<MarketListingRawForm>.OwnedInputStamp inputStamp, MarketDraftValues values, PlatformClient? client, AccountDto? account, ProfileDto? profile,
        object editorScope, CancellationToken token, long inputRevision, bool refuseDirtyReload,
        string saved, string? provenFingerprint, int? provenProofCount, object eligibilityPublicationInput)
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
        internal long ExpectedInputRevision { get; set; } = inputRevision;
        internal object ExpectedEligibilityPublicationInput { get; set; } = eligibilityPublicationInput;
        internal bool RefuseDirtyReload { get; } = refuseDirtyReload;
        internal string SavedFingerprint { get; } = saved;
        internal string? ProvenFingerprint { get; } = provenFingerprint;
        internal int? ProvenProofCount { get; } = provenProofCount;
        internal FormRecoverySession<MarketListingRawForm>.OriginalAction Action { get; set; } = null!;
        internal Task? ProducerTask { get; private set; }
        internal Task<ListingEligibilityDto>? QueryTask { get; set; }
        internal Task? CommandTask { get; set; }
        internal FormRecoverySession<MarketListingRawForm>.ReturnFacts? CleanQueryReturns { get; set; }
        internal ListingEligibilityDto? InstalledResultAcknowledgement { get; set; }
        internal string? ValidatedResultJson { get; set; }
        internal string? InstalledProofBaseline { get; set; }
        internal bool ResponseRejected { get; set; }
        internal Exception? QueryBindingFailure { get; private set; }
        internal Exception? OriginalQueryFailure { get; private set; }
        internal Exception? QueryBindingReportingFailure { get; private set; }
        internal Exception? OriginalQueryReportingFailure { get; private set; }
        internal Exception? ReturnObservationReportingFailure { get; private set; }
        internal Exception? RetirementFailure { get; private set; }
        internal Exception? RetirementReportingFailure { get; private set; }
        internal ListingEligibilityDto? ReturnedValue { get; private set; }
        internal bool ReturnObserved { get; private set; }
        internal Exception? FirstFailure { get; private set; }
        internal object? FirstFailureReceiver { get; private set; }
        internal Exception? BookkeepingFailure { get; private set; }
        private Exception? _lastRecorded;
        internal void RetainProducer(Task actual)
        {
            ProducerTask = actual;
            try { Recovery.RetainActionTask(Action, actual); }
            catch (Exception error) { BookkeepingFailure ??= error; }
        }
        internal void BindRequiredQuery()
        {
            try { if (CleanQueryReturns is { } facts) Recovery.RetainRequiredTask(facts, 0, QueryTask!); }
            catch (Exception error)
            {
                QueryBindingFailure = error; BookkeepingFailure ??= error;
                FirstFailure ??= error; FirstFailureReceiver ??= Recovery;
            }
        }
        internal void ReportQueryBindingFailure()
        { if (QueryBindingFailure is { } error) RecordFailure(Recovery, error); }
        internal void RecordOriginalQueryFailure(Exception error)
        {
            OriginalQueryFailure = error;
            if (FirstFailure is null && QueryBindingFailure is null) { FirstFailure = error; FirstFailureReceiver = OriginalClient; }
            ReportQueryBindingFailure(); RecordFailure(OriginalClient!, error);
        }
        internal void HoldRetirementFailure(Exception error)
        {
            RetirementFailure ??= error; BookkeepingFailure ??= error;
            RecordFailure(Recovery, error);
        }
        internal void ObserveReturn(ListingEligibilityDto actual)
        {
            ReturnedValue = actual; ReturnObserved = true;
            try { Recovery.ObserveActionReturn(Action, actual); }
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
                if (ReferenceEquals(error, QueryBindingFailure)) QueryBindingReportingFailure ??= bookkeeping;
                if (ReferenceEquals(error, OriginalQueryFailure)) OriginalQueryReportingFailure ??= bookkeeping;
                if (ReferenceEquals(error, RetirementFailure)) RetirementReportingFailure ??= bookkeeping;
                return bookkeeping;
            }
            return null;
        }
    }
    private bool OriginalEligibilityEditor(MarketEligibilityRead work, bool requireReady = true) => !IsDisposed && !_marketMemoryClosed
        && ReferenceEquals(work.Recovery, _marketRecovery) && ReferenceEquals(work.OriginalEditorScope, _marketEditorScope)
        && ReferenceEquals(work.OriginalClient, Session.Client) && ReferenceEquals(work.OriginalAccount, Session.Account)
        && ReferenceEquals(work.OriginalProfile, Session.CurrentProfile) && work.OriginalToken == ContextToken
        && work.Values.Context.ActorPublicationRevision == _marketActorRevision
        && work.Values.Context.ContextVersion == Session.ContextVersion && work.Values.Context.Gateway == Session.ConfiguredGateway
        && _editingId == work.Values.EditingId && _revision == work.Values.Revision
        && (!requireReady || Session.IsContextReady && !Session.IsChangingContext);
    private bool OriginalEligibilityOutput(MarketEligibilityRead work) => OriginalEligibilityEditor(work)
        && ReferenceEquals(work.ExpectedEligibilityPublicationInput, _marketEligibilityPublicationInput);
    private bool OriginalEligibilityInput(MarketEligibilityRead work) => OriginalEligibilityOutput(work)
        && MarketCaptureFailure is null && _marketInputRevision == work.ExpectedInputRevision;
    private bool EligibilityFailureFeedbackCurrent(MarketEligibilityRead work) => work.ReturnObserved
        ? OriginalEligibilityOutput(work) : OriginalEligibilityEditor(work);
    private bool AcceptOwnEligibilityCapture(MarketEligibilityRead work)
    {
        // Our collection handler captures once. A borrowed reentrant edit captures again and is never suppressed.
        work.ExpectedInputRevision = checked(work.ExpectedInputRevision + 1);
        return OriginalEligibilityInput(work);
    }
    [RelayCommand] private Task LoadEligibilityAsync()
    {
        if (!IsMarket || IsDisposed || _marketMemoryClosed) return Task.CompletedTask;
        var publication = CapturePublication();
        var originalActor = _marketActorRevision; var originalEditor = _marketEditorScope;
        bool CurrentEntry() => IsCurrentPublication(publication) && !_marketMemoryClosed
            && originalActor == _marketActorRevision && ReferenceEquals(originalEditor, _marketEditorScope);
        if (RefuseMarketAdmissionFailure(publication, CurrentEntry)) return Task.CompletedTask;
        if (_editingId is null || _revision is null) return Task.CompletedTask;
        RetireCompletedEligibilityQueries();
        var previousBorrow = _marketEligibilitySetupBorrow; _marketEligibilitySetupBorrow = new object();
        try
        {
        MarketEligibilityRead work;
        try
        {
            var values = CaptureMarketInput(required: true);
            if (!CurrentEntry()) return Task.CompletedTask;
            var recovery = _marketRecovery!;
            var captured = CaptureMarketEligibility(recovery, values, stamp => new MarketEligibilityRead(publication, recovery, stamp, values,
                Session.Client, Session.Account, Session.CurrentProfile, _marketEditorScope, ContextToken,
                _marketInputRevision, _proofRevision is not null && HasDraft,
                _saved, _marketSavedProofFingerprint, _marketSavedProofCount, _marketEligibilityPublicationInput), publication, CurrentEntry);
            if (captured is null) return Task.CompletedTask;
            work = captured;
        }
        catch (Exception error)
        {
            FirstMarketCaptureFailure ??= error; MarketCaptureFailure = error;
            if (!IsDisposed) TryPublishStatus(publication, error.Message, CurrentEntry);
            return Task.CompletedTask; // No query or producer was entered.
        }
        try
        {
            var command = AdmitOperation(() =>
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try { if (work.CleanQueryReturns is { } facts) work.Recovery.BeginOriginalProducer(facts); }
            catch (Exception error) { work.RecordFailure(work.Recovery, error); throw; }
            var actual = LoadMarketEligibilityCoreAsync(work, entered.Task);
            work.RetainProducer(actual); // Direct full task first; common bookkeeping is secondary.
            entered.SetResult();
            return actual;
        }, () => TryPublishStatus(publication, AppText.Get("retry"), CurrentEntry));
            work.CommandTask = command; return command;
        }
        catch (Exception error) { work.RecordFailure(this, error); throw; }
        }
        finally { _marketEligibilitySetupBorrow = previousBorrow; }
    }
    private async Task LoadMarketEligibilityCoreAsync(MarketEligibilityRead work, Task entered)
    {
        await entered;
        var ct = work.OriginalToken;
        var busyAttempted = false;
        Exception? openingFailure = null;
        try
        {
            // Preserve this command's existing authenticated RequestAsync preflight/status/capacity policy.
            if (IsDisposed || IsBusy) return;
            if (Session.IsChangingContext || !Session.IsContextReady)
            { TryPublishStatus(work.Publication, AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"), () => OriginalEligibilityEditor(work, requireReady: false)); return; }
            if (Session.Client is null)
            { TryPublishStatus(work.Publication, AppText.Get("ui.configure.a.gateway.in.profile.local.projects.remain.available"), () => OriginalEligibilityEditor(work, requireReady: false)); return; }
            if (!Session.IsSignedIn || Session.CurrentProfile is null)
            { TryPublishStatus(work.Publication, AppText.Get("ui.sign.in.and.select.a.profile.for.this.action"), () => OriginalEligibilityEditor(work, requireReady: false)); return; }
            ct.ThrowIfCancellationRequested();
            if (!OriginalEligibilityInput(work)) return;
            busyAttempted = true;
            try { if (!TryEnterBusy(work.Publication, () => OriginalEligibilityInput(work))) return; }
            catch (Exception error) { openingFailure = error; work.RecordFailure(this, error); throw; }
            if (IsDisposed) return;
            try
            {
                if (!OriginalEligibilityInput(work)) return;
                if (work.RefuseDirtyReload) { TryPublishStatus(work.Publication, AppText.Get("ui.market.proof.save.before.reload"), () => OriginalEligibilityInput(work)); return; }
                var id = work.Values.EditingId!.Value; var revision = work.Values.Revision!.Value;
                ct.ThrowIfCancellationRequested();
                try { if (work.CleanQueryReturns is { } facts) work.Recovery.BeginRequiredReturn(facts, 0); }
                catch (Exception error) { work.RecordFailure(work.Recovery, error); throw; }
                Task<ListingEligibilityDto> query;
                try { query = work.OriginalClient!.GetAsync<ListingEligibilityDto>($"api/v1/app-services/listings/{id:D}/eligibility", ct); }
                catch (Exception error) { work.RecordFailure(work.OriginalClient!, error); throw; }
                work.QueryTask = query; work.BindRequiredQuery();
                ListingEligibilityDto result;
                try { result = await query; }
                catch (Exception error) { work.RecordOriginalQueryFailure(error); throw; }
                work.ObserveReturn(result); // Known exact DTO before optional reports/cancellation/publication.
                work.ReportQueryBindingFailure();
                ct.ThrowIfCancellationRequested();
                if (!OriginalEligibilityEditor(work)) return;
                RequireReturnedEligibilityShape(work, result);
                if (!OriginalEligibilityInput(work))
                {
                    if (OriginalEligibilityOutput(work)) TryPublishStatus(work.Publication, AppText.Get("ui.market.proof.load.before.save"), () => OriginalEligibilityOutput(work));
                    return;
                }
                work.ValidatedResultJson = EligibilityResultJson(result); // Exact received metadata, not policy authority.
                var loaded = result.Evidence.Select(proof => new ListingEvidenceInput(proof.Kind, proof.MediaId,
                    proof.Description, proof.ObservedAtUtc, proof.ExpiresAtUtc)).ToArray();
                CheckLoadedProofMemory(work.Values, loaded);
                var baseline = LoadedMarketProofBaseline(work.SavedFingerprint, work.ProvenFingerprint, work.ProvenProofCount, loaded);
                if (!PublishEligibilityResult(work, result)) return;
                // This is the old committed scalar tuple plus accepted server proof, never a later live fingerprint.
                // Unknown v1 provenance preserves the old baseline/dirty state instead of guessing a proof count.
                if (baseline is not null) { _saved = baseline; RememberMarketSavedProof(loaded.Length); }
                ListingProof.Clear();
                if (!AcceptOwnEligibilityCapture(work)) return;
                foreach (var proof in loaded)
                {
                    if (!OriginalEligibilityInput(work)) return;
                    ListingProof.Add(proof);
                    if (!AcceptOwnEligibilityCapture(work)) return;
                }
                _proofRevision = revision;
                CaptureMarketInput();
                if (!AcceptOwnEligibilityCapture(work)) return;
                if (baseline is not null && ReferenceEquals(Eligibility, result) && _proofRevision == revision
                    && _saved == baseline && _marketSavedProofFingerprint == baseline && _marketSavedProofCount == loaded.Length
                    && ListingProof.Count == loaded.Length && ListingProof.Select((row, index) => ReferenceEquals(row, loaded[index])).All(same => same)
                    && work.ValidatedResultJson == EligibilityResultJson(result))
                {
                    work.InstalledProofBaseline = baseline;
                    work.InstalledResultAcknowledgement = result; // Real complete original result/proof installation only.
                }
                TryPublishStatus(work.Publication, result.Reason, () => OriginalEligibilityInput(work)); // Only the actual configured server outcome for this original editor.
            }
            catch (OperationCanceledException error) when (ct.IsCancellationRequested) { work.RecordFailure(this, error); }
            catch (PlatformApiException error)
            { work.RecordFailure(this, error); if (EligibilityFailureFeedbackCurrent(work) && !ct.IsCancellationRequested) TryPublishStatus(work.Publication, error.Problem.Detail ?? error.Problem.Title, () => EligibilityFailureFeedbackCurrent(work)); }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or NotSupportedException)
            { work.RecordFailure(this, error); if (EligibilityFailureFeedbackCurrent(work) && !ct.IsCancellationRequested) TryPublishStatus(work.Publication, error.Message, () => EligibilityFailureFeedbackCurrent(work)); }
            catch (Exception error)
            { work.RecordFailure(this, error); if (EligibilityFailureFeedbackCurrent(work) && !ct.IsCancellationRequested) TryPublishStatus(work.Publication, AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), () => EligibilityFailureFeedbackCurrent(work)); }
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
                    if (openingFailure is not null) throw new AggregateException("Market eligibility publication and reset failed.", openingFailure, cleanup);
                    throw;
                }
            }
        }
    }
    private bool PublishEligibilityResult(MarketEligibilityRead work, ListingEligibilityDto result)
    {
        var previousBorrow = _marketEligibilitySetupBorrow; _marketEligibilitySetupBorrow = new object();
        try
        {
            if (!OriginalEligibilityInput(work)) return false;
            if (ReferenceEquals(Eligibility, result)) return true;
            _marketEligibilityPublicationInput = new object();
            work.ExpectedEligibilityPublicationInput = _marketEligibilityPublicationInput;
            OnPropertyChanging(nameof(Eligibility));
            if (!OriginalEligibilityInput(work)) return false;
            // A fresh query snapshot is genuinely installed/notified even when record-value-equal.
            // Currentness is checked after Changing before this exact original receiver commits.
            _eligibility = result;
            OnEligibilityChanged(result);
            OnPropertyChanged(nameof(Eligibility));
            return OriginalEligibilityInput(work) && ReferenceEquals(Eligibility, result);
        }
        finally { _marketEligibilitySetupBorrow = previousBorrow; }
    }
    private static void CheckLoadedProofMemory(MarketDraftValues raw, IReadOnlyList<ListingEvidenceInput> loaded)
    {
        var text = new List<string?> { raw.Name, raw.Description, raw.Category, raw.CountryCode, raw.Region, raw.PriceText,
            raw.Currency, raw.Tags, raw.Availability, raw.ProductName, raw.ScientificName, raw.RegulatoryIdentifier,
            raw.ProofKind, raw.ProofDescription, raw.ProofObservedUtc, raw.ProofExpiresUtc,
            raw.Context.Gateway, raw.Context.NumberCulture, raw.Context.ContentLanguage,
            raw.SelectedProof?.Kind, raw.SelectedProof?.Description };
        foreach (var proof in loaded) { text.Add(proof.Kind); text.Add(proof.Description); }
        if (raw.UploadedProof is not null) text.AddRange(raw.UploadedProof.Text());
        RawFormSnapshotLimits.Check(text.ToArray()); // Same raw memory limit; no additional proof/domain policy.
    }

    [RelayCommand] private Task UploadProofAsync()
    {
        if (IsDisposed || IsBusy) return Task.CompletedTask;
        var editor = _marketEditorScope; var originalFiles = _proofFiles;
        var supported = IsMarket && IsEditing && originalFiles is not null;
        var uploadRecipients=CaptureReviewedMediaUpload();
        var read = CaptureRead(nameof(IsEditing), nameof(UploadedProof));
        read.TargetCurrent = () => ReferenceEquals(editor, _marketEditorScope);
        WatchMediaUploadReview(read);
        SelectedStorageInputUse? work = _selectedInput; var hasKnownResult = false;
        return StartRead(read, async (current, client, ct) =>
        {
            if(uploadRecipients is null){var msg=AppText.Get("ui.media.recipients.refresh.required");PublishMarketProofUploadFeedback(current,msg,false);current.Status(msg);return;}
            if (!supported)
            {
                var refusal = AppText.Get("ui.market.proof.editor.required");
                PublishMarketProofUploadFeedback(current, refusal, false);
                throw new NotSupportedException(refusal);
            }
            var presentationFailed = false;
            var uploadDispatched = false;
            try
            {
                work = SelectedStorageInputUse.Begin(ref _selectedInput);
                PublishMarketProofUploadFeedback(current, AppText.Get("ui.market.proof.uploading"), false);
                await work.UseAttachmentAsync(originalFiles!, ct, async file =>
                {
                    ct.ThrowIfCancellationRequested(); current.Check();
                    var type = Path.GetExtension(file.FileName).ToLowerInvariant() switch
                    { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".pdf" => "application/pdf", _ => throw new ArgumentException(AppText.Get("ui.market.proof.file.types")) };
                    uploadDispatched = true;
                    var request = client.UploadMediaAsync(file.Stream, file.FileName, type, ct, purpose: "listing-eligibility", reviewedRecipients: uploadRecipients); work.RequestTask = request;
                    var media = await request; work.ActualReturnedValue = media; hasKnownResult = true; ct.ThrowIfCancellationRequested();
                    try
                    {
                        current.Value(nameof(UploadedProof), _uploadedProof, media, () => _uploadedProof = media,
                            changed: () => OnUploadedProofChanged(media));
                        PublishMarketProofUploadFeedback(current, AppText.Format("ui.market.proof.uploaded.id.0", media.Id.ToString("D"), media.FileName ?? string.Empty), false);
                        current.Status(AppText.Get("ui.market.proof.uploaded"));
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
            catch (Exception error)
            {
                if (uploadDispatched && !hasKnownResult && !ct.IsCancellationRequested && error is HttpRequestException or OperationCanceledException)
                    PublishMarketProofUploadFeedback(current, AppText.Get("ui.market.proof.upload.confirmation.unavailable"), true);
                else if (!uploadDispatched && error is OperationCanceledException && !ct.IsCancellationRequested)
                    PublishMarketProofUploadFeedback(current, AppText.Get("ui.market.proof.upload.cancelled"), false);
                else if (!ct.IsCancellationRequested)
                    PublishMarketProofUploadFeedback(current, error is PlatformApiException apiEx ? (apiEx.Problem.Detail ?? apiEx.Problem.Title) : error.Message, false);
                throw;
            }
        }, true, presentationFailureStatus: () => hasKnownResult ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }

    private void PublishMarketProofUploadFeedback(ReadPublication current, string message, bool unconfirmed)
    {
        if (!current.Current) return;
        MarketProofUploadFeedback = message;
        HasMarketProofUploadUnconfirmed = unconfirmed;
    }

    [RelayCommand] private Task RefreshProofAsync()
    {
        var proof = UploadedProof; var read = CaptureRead(nameof(UploadedProof));
        return StartRead(read, async (current, client, ct) =>
        {
            if (proof is null) return;
            var result = await client.GetAsync<MediaDto>($"api/v1/content/media/{proof.Id:D}/status", ct);
            current.Value(nameof(UploadedProof), _uploadedProof, result, () => _uploadedProof = result,
                changed: () => OnUploadedProofChanged(result));
        }, true);
    }

    [RelayCommand] private void AddListingProof()
    {
        var previousBorrow = _marketEligibilitySetupBorrow; _marketEligibilitySetupBorrow = new object();
        try
        {
            if (IsDisposed) return;
            var observedText = ProofObservedUtc; var expiresText = ProofExpiresUtc;
            if (UploadedProof is not { Status: "ready" } media || !ProofKinds.Contains(ProofKind, StringComparer.Ordinal))
            { Status = AppText.Get("ui.market.proof.ready.kind.required"); return; }
            if (ListingProof.Count >= 20 || ListingProof.Any(proof => proof.MediaId == media.Id))
            { Status = AppText.Get("ui.market.proof.unique.limit"); return; }
            if (!UnicodeLimits.Fits(ProofDescription, 1000, 4000) || string.IsNullOrWhiteSpace(ProofDescription))
            { Status = AppText.Get("ui.market.proof.description.required"); return; }
            var hasExpiry = !string.IsNullOrWhiteSpace(expiresText);
            var expiry = default(DateTimeOffset);
            if (!TryUtc(observedText, out var observed) || observed > DateTimeOffset.UtcNow.AddMinutes(5)
                || (hasExpiry && (!TryUtc(expiresText, out expiry) || expiry <= observed)))
            { var utcError = AppText.Get("ui.market.proof.utc.required"); MarketProofUtcValidationMessage = utcError; Status = utcError; return; }
            MarketProofUtcValidationMessage = string.Empty;
            DateTimeOffset? expires = hasExpiry ? expiry : null;
            var kind = ProofKind; var description = ProofDescription; var rows = ListingProof;
            var editor = IsMarket ? _marketEditorScope : _havenEditorScope;
            var read = CaptureRead(nameof(UploadedProof), nameof(ProofKind), nameof(ProofDescription),
                nameof(ProofObservedUtc), nameof(ProofExpiresUtc), nameof(Eligibility));
            bool OriginalTarget() => ReferenceEquals(editor, IsMarket ? _marketEditorScope : _havenEditorScope)
                && ReferenceEquals(rows, ListingProof);
            var added = new ListingEvidenceInput(kind, media.Id, description, observed, expires);
            rows.Add(added); // Keep the original admission and actual appended prefix before borrowed observers.
            read.TargetCurrent = () => OriginalTarget() && rows.Any(row => ReferenceEquals(row, added));
            if (!ConsumeProofReference(read, nameof(UploadedProof), ref _uploadedProof, media,
                () => OnUploadedProofChanging(null), () => OnUploadedProofChanging(media, null),
                () => OnUploadedProofChanged(null), () => OnUploadedProofChanged(media, null))) return;
            // Preserve original uploaded-first, then reverse chained-setter string consumption.
            if (!ConsumeAddedEvidenceInput(read, nameof(ProofExpiresUtc), ref _proofExpiresUtc, expiresText,
                () => OnProofExpiresUtcChanging(""), () => OnProofExpiresUtcChanging(expiresText, ""),
                () => OnProofExpiresUtcChanged(""), () => OnProofExpiresUtcChanged(expiresText, ""))) return;
            if (!ConsumeAddedEvidenceInput(read, nameof(ProofObservedUtc), ref _proofObservedUtc, observedText,
                () => OnProofObservedUtcChanging(""), () => OnProofObservedUtcChanging(observedText, ""),
                () => OnProofObservedUtcChanged(""), () => OnProofObservedUtcChanged(observedText, ""))) return;
            if (!ConsumeAddedEvidenceInput(read, nameof(ProofDescription), ref _proofDescription, description,
                () => OnProofDescriptionChanging(""), () => OnProofDescriptionChanging(description, ""),
                () => OnProofDescriptionChanged(""), () => OnProofDescriptionChanged(description, ""))) return;
            ConsumeAddedEvidenceInput(read, nameof(ProofKind), ref _proofKind, kind,
                () => OnProofKindChanging(""), () => OnProofKindChanging(kind, ""),
                () => OnProofKindChanged(""), () => OnProofKindChanged(kind, ""));
        }
        finally { _marketEligibilitySetupBorrow = previousBorrow; }
    }
    [RelayCommand] private void RemoveListingProof()
    {
        var previousBorrow = _marketEligibilitySetupBorrow; _marketEligibilitySetupBorrow = new object();
        try
        {
            if (IsDisposed) return;
            var selected = SelectedProof; var rows = ListingProof;
            var editor = IsMarket ? _marketEditorScope : _havenEditorScope;
            var read = CaptureRead(nameof(SelectedProof));
            read.TargetCurrent = () => ReferenceEquals(editor, IsMarket ? _marketEditorScope : _havenEditorScope)
                && ReferenceEquals(rows, ListingProof);
            if (selected is not null) rows.Remove(selected); // Original first value-match/nonmember removal semantics.
            ConsumeProofReference(read, nameof(SelectedProof), ref _selectedProof, selected,
                () => OnSelectedProofChanging(null), () => OnSelectedProofChanging(selected, null),
                () => OnSelectedProofChanged(null), () => OnSelectedProofChanged(selected, null));
        }
        finally { _marketEligibilitySetupBorrow = previousBorrow; }
    }
    // A nullable original proof receiver uses the same existing read owner as the four string clears.
    private bool ConsumeProofReference<T>(ReadPublication read, string name, ref T? field, T? original,
        Action changing, Action changingWithOriginal, Action changed, Action changedWithOriginal) where T : class
    {
        if (!read.Current || !ReferenceEquals(field, original)) return false;
        if (field is null) return true;
        changing(); if (!read.Current) return false;
        changingWithOriginal(); if (!read.Current) return false;
        read.NotifyBackingChanging(name); if (!read.Current) return false;
        field = null;
        changed(); if (!read.Current) return false;
        changedWithOriginal(); if (!read.Current) return false;
        OnPropertyChanged(name);
        return read.Current;
    }
    private static bool TryUtc(string? value, out DateTimeOffset result)
    {
        result = default;
        if (value is null || value.Length is < 20 or > 33) return false;
        var suffixLength = value.EndsWith('Z') ? 1 : value.EndsWith("+00:00", StringComparison.Ordinal) ? 6 : 0;
        if (suffixLength == 0) return false;
        var timestampLength = value.Length - suffixLength;
        if (timestampLength is < 19 or > 27 || value[4] != '-' || value[7] != '-'
            || value[10] != 'T' || value[13] != ':' || value[16] != ':') return false;
        for (var index = 0; index < timestampLength; index++)
        {
            if (index is 4 or 7 or 10 or 13 or 16) continue;
            if (index == 19) { if (value[index] != '.' || timestampLength == 20) return false; }
            else if (value[index] is < '0' or > '9') return false;
        }
        var format = timestampLength == 19 ? "yyyy-MM-dd'T'HH:mm:ss" : "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF";
        format += suffixLength == 1 ? "'Z'" : "'+00:00'";
        // Every calendar/time component and the exact zero-UTC suffix were supplied by the user.
        // The invariant Gregorian parser validates dates without filling in today's missing parts.
        return DateTimeOffset.TryParseExact(value, format, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out result) && result.Offset == TimeSpan.Zero;
    }
    private void ClearListingProof()
    {
        ProductName = ScientificName = RegulatoryIdentifier = ""; Eligibility = null; UploadedProof = null; SelectedProof = null;
        ProofKind = ProofDescription = ProofObservedUtc = ProofExpiresUtc = ""; _proofRevision = null; ListingProof.Clear();
    }
}

#pragma warning restore MVVMTK0034

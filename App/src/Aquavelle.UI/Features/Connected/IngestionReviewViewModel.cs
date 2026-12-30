// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using Aquavelle.Platform.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

#pragma warning disable MVVMTK0034 // Explicit original-context publications commit guarded backing fields.
namespace Aquavelle.UI.Features.Connected;

/// <summary>Editorial metadata proposals remain private drafts until the separate publication review.</summary>
public partial class IngestionReviewViewModel : ConnectedFeatureViewModel
{
    public IngestionReviewViewModel(CloudSessionViewModel session) : base(session)
    { _readSources = new(this); }
    private string? _cursor;
    [ObservableProperty] private Func<string, bool>? _canOpenDraft;
    [ObservableProperty] private Func<ContentDocumentDto, Task<bool>>? _openDraft;
    private SourceRoster _readSources;
    public ObservableCollection<KnowledgeSourceDto> Sources => _readSources;
    private ObservableCollection<IngestionProposalDto> _readProposals = [];
    public ObservableCollection<IngestionProposalDto> Proposals => _readProposals;
    [ObservableProperty] private KnowledgeSourceDto? _source;
    [ObservableProperty] private IngestionProposalDto? _selected;
    [ObservableProperty] private ContentDocumentDto? _adoptedDraft;
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private string _reason = "";
    [ObservableProperty] private bool _hasMore;
    public bool CanReview => Session.Account?.Permissions.Contains("platform.moderate", StringComparer.Ordinal) == true;
    [RelayCommand] private Task LoadSourcesAsync()
    {
        if (IsDisposed || IsBusy || _sourceRosterMutating) return Task.CompletedTask;
        RetireQueryReview();
        var version = _queryReviewVersion; var sourceRoot = Sources;
        var read = CaptureRead(nameof(Source), nameof(Query));
        read.TargetCurrent = () => CanReview && !_sourceRosterMutating && ReferenceEquals(version, _queryReviewVersion) && ReferenceEquals(sourceRoot, Sources);
        var work = new SourceReadOperation(); LastSourceRead = work;
        var original = StartRead(read, async (current, client, ct) =>
        {
            current.Changing(nameof(QueryReview)); current.Notify(nameof(QueryReview));
            try
            {
                work.ActualGetTask = client.GetAsync<KnowledgeSourceDto[]>("api/v1/content/ingestion/sources", ct);
                var sources = await work.ActualGetTask; work.Returned = sources;
                ct.ThrowIfCancellationRequested(); current.Check();
                if (sources is null || sources.Length > 5 || sources.Any(x => x is null)
                    || sources.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != sources.Length)
                    throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.ingestion.recipient.refresh"));
                current.Value(nameof(Source), _source, (KnowledgeSourceDto?)null, () => _source = null);
                var receivedRoot = new SourceRoster(this, sources.Select(x => x with
                    { QueryRecipient = x.QueryRecipient is { } recipient ? recipient with { } : null }));
                current.Value(nameof(Sources), _readSources, receivedRoot, () =>
                {
                    _readSources = receivedRoot; sourceRoot = receivedRoot;
                    RetireQueryReview(); version = _queryReviewVersion;
                });
                current.Status(Aquavelle.UI.Localization.AppText.Get("ui.source.capabilities.and.rights.loaded.from.the.configured.server.unavailable.adapters.cannot.be"));
            }
            catch (Exception error) { work.Failure = ReadPublication.UnwrapPresentationFailure(error); throw; }
        }, true, retainOriginalBusyOwner: true);
        work.FullTask = original; return original;
    }
    // These are facts of the original POST invocation, not a retry or a durable recovery ledger.
    internal sealed class FetchRequestOperation(KnowledgeSourceDto? source, string query, KnowledgeQueryRecipient? recipient)
    {
        internal KnowledgeSourceDto? Source { get; } = source;
        internal string Query { get; } = query;
        internal KnowledgeQueryRecipient? ReviewedRecipient { get; } = recipient;
        internal Task? OriginalRequestTask { get; set; }
        internal Task<IngestionProposalDto[]>? ActualPostTask { get; set; }
        internal IngestionProposalDto[]? ActualReturnedValue { get; set; }
        internal bool ResponseReturned { get; set; }
        internal Exception? RequestFailure { get; set; }
        internal bool PublicationRetired { get; set; }
        internal Exception? PresentationFailure { get; set; }
        internal bool PublicationFailed => PresentationFailure is not null;
    }
    internal FetchRequestOperation? LastFetchRequest { get; private set; }
    [RelayCommand] private Task FetchAsync()
    {
        if (IsDisposed || IsBusy || _sourceRosterMutating || QueryReview is not { } choice || !QueryChoiceCurrent(choice)
            || !choice.AcceptedBacking || choice.Consumed) return Task.CompletedTask;
        var version = _queryReviewVersion;
        var work = new FetchRequestOperation(choice.Source, choice.Query, choice.Recipient with { });
        var read = CaptureRead(nameof(Source), nameof(Query));
        read.TargetCurrent = () => CanReview && ReferenceEquals(version, _queryReviewVersion)
            && ReferenceEquals(choice, _queryReview) && Sources.Any(x => ReferenceEquals(x, work.Source));
        // One original submission consumes this review before borrowed entry notifications.
        choice.Consumed = true;
        read.WatchRows(Proposals, () => Proposals);
        LastFetchRequest = work;
        var original = StartRead(read, async (current, client, ct) =>
        {
            current.Step(choice.Changed);
            if (work.Source is not { } source || work.ReviewedRecipient is not { } recipient) return;
            if (string.IsNullOrWhiteSpace(work.Query) || !UnicodeLimits.Fits(work.Query, 300, 1200)) throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.enter.a.bounded.source.query.or.identifier"));
            IngestionProposalDto[] proposals;
            try
            {
                work.ActualPostTask = client.SendAsync<IngestionProposalDto[]>(HttpMethod.Post, "api/v1/content/ingestion/fetch", new KnowledgeFetchInput(source.Id, work.Query) { ReviewedRecipient = recipient }, ct);
                proposals = await work.ActualPostTask;
                work.ActualReturnedValue = proposals; work.ResponseReturned = true;
            }
            catch (Exception error) { work.RequestFailure = error; throw; }
            if (!current.Current) { work.PublicationRetired = true; return; }
            try
            {
                foreach (var proposal in proposals) current.Step(() => Replace(proposal));
                current.Status(Aquavelle.UI.Localization.AppText.Get("ui.metadata.proposals.retrieved.for.editorial.review.full.text.rights.have.not.been.granted"));
            }
            catch (Exception error)
            {
                // A real callback failure and real retirement are separate facts. Neither
                // diagnostic manufactures currentness or changes the original POST outcome.
                if (ReadPublication.IsPresentationFailure(error)) work.PresentationFailure = ReadPublication.UnwrapPresentationFailure(error);
                work.PublicationRetired = !current.Current;
                throw;
            }
        }, true, presentationFailureStatus: () => work.ResponseReturned
            ? Aquavelle.UI.Localization.AppText.Get("ui.operation.response.received.presentation.failed") : null, retainOriginalBusyOwner: true);
        work.OriginalRequestTask = original;
        return original;
    }
    [RelayCommand] private Task RefreshAsync() => LoadAsync(false);
    [RelayCommand] private Task MoreAsync() => LoadAsync(true);
    private Task LoadAsync(bool append)
    {
        var cursor = _cursor; var read = CaptureRead(); read.TargetCurrent = () => CanReview;
        read.WatchRows(Proposals, () => Proposals);
        return StartRead(read, async (current, client, ct) =>
        {
            var page = await client.GetAsync<Page<IngestionProposalDto>>("api/v1/content/ingestion/proposals?limit=20"
                + (append && cursor is not null ? "&cursor=" + Uri.EscapeDataString(cursor) : ""), ct);
            if (!append) current.Step(Proposals.Clear);
            foreach (var item in page.Items) current.Step(() => Replace(item));
            current.Step(() => _cursor = page.NextCursor);
            current.Value(nameof(HasMore), _hasMore, _cursor is not null, () => _hasMore = _cursor is not null);
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.editorial.proposals.loaded.inspect.the.current.candidate.source.version.rights.and.correction.state"));
        }, true);
    }
    [RelayCommand] private Task InspectAsync()
    {
        var selected = Selected; var read = CaptureRead(nameof(Selected)); read.TargetCurrent = () => CanReview;
        read.WatchRows(Proposals, () => Proposals);
        return StartRead(read, async (current, client, ct) =>
        {
            if (selected is null) return;
            var proposal = await client.GetAsync<IngestionProposalDto>($"api/v1/content/ingestion/proposals/{selected.Id:D}", ct);
            current.Step(() => Replace(proposal));
            current.Value(nameof(Selected), _selected, proposal, () => _selected = proposal);
        }, true);
    }
    // Bounded invocation facts retain a normal server return independently of this view's publication.
    internal sealed class ProposalMutation(IngestionProposalDto? proposal, string reason)
    {
        internal IngestionProposalDto? Proposal { get; } = proposal;
        internal string Reason { get; } = reason;
        internal Task? OriginalRequestTask { get; set; }
        internal Task? ActualPostTask { get; set; }
        internal ContentDocumentDto? ActualReturnedDraft { get; set; }
        internal Task<bool>? ActualOpenTask { get; set; }
        internal bool ResponseReturned { get; set; }
    }
    internal ProposalMutation? LastProposalMutation { get; private set; }
    [RelayCommand] private Task AcceptAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var selected = Selected; var canOpen = CanOpenDraft; var open = OpenDraft;
        var read = CaptureRead(nameof(Selected), nameof(AdoptedDraft), nameof(CanOpenDraft), nameof(OpenDraft));
        var proposals = Proposals; var listed = selected is not null && proposals.Any(item => ReferenceEquals(item, selected)); var removed = false;
        read.WatchRows(proposals, () => Proposals);
        read.TargetCurrent = () => CanReview && (!listed || removed || proposals.Any(item => ReferenceEquals(item, selected)));
        var work = new ProposalMutation(selected, ""); LastProposalMutation = work;
        var original = StartRead(read, async (current, client, ct) =>
        {
            if (selected is null) return;
            var allowed = false; current.Step(() => allowed = canOpen?.Invoke(selected.Candidate.Kind) == true);
            if (!allowed) { current.Status(Aquavelle.UI.Localization.AppText.Get("ui.save.or.discard.this.area.s.editor.before.adopting.another.private.draft")); return; }
            var actual = client.SendAsync<ContentDocumentDto>(HttpMethod.Post, $"api/v1/content/ingestion/proposals/{selected.Id:D}/accept", new RevisionRequest(selected.Revision), ct);
            work.ActualPostTask = actual; var item = await actual;
            work.ActualReturnedDraft = item; work.ResponseReturned = true;
            current.Value(nameof(AdoptedDraft), _adoptedDraft, item, () => _adoptedDraft = item);
            current.Value(nameof(Selected), _selected, (IngestionProposalDto?)null, () => _selected = null);
            current.Step(() => { proposals.Remove(selected); removed = true; });
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.a.private.referenced.draft.was.adopted.check.and.edit.it.then.use.the"));
            if (open is null) return;
            current.Check();
            bool opened;
            try { var opening = open(item); work.ActualOpenTask = opening; opened = await opening; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception error) { throw ReadPublication.MarkPresentationFailure(error); }
            current.Check();
            if (!opened) current.Status(Aquavelle.UI.Localization.AppText.Get("ui.the.private.draft.exists.on.the.server.open.it.after.saving.or.discarding"));
        }, true, presentationFailureStatus: () => work.ResponseReturned ? Aquavelle.UI.Localization.AppText.Get("ui.operation.response.received.presentation.failed") : null);
        work.OriginalRequestTask = original; return original;
    }
    [RelayCommand] private async Task OpenAdoptedAsync()
    {
        if (IsDisposed) return;
        var draft = AdoptedDraft; var open = OpenDraft;
        var read = CaptureRead(nameof(AdoptedDraft), nameof(OpenDraft));
        if (draft is not null && open is not null && read.Current) await open(draft);
    }
    [RelayCommand] private Task RejectAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var selected = Selected; var reason = Reason; var proposals = Proposals;
        var listed = selected is not null && proposals.Any(item => ReferenceEquals(item, selected)); var removed = false;
        var read = CaptureRead(nameof(Selected), nameof(Reason)); read.WatchRows(proposals, () => Proposals);
        read.TargetCurrent = () => CanReview && (!listed || removed || proposals.Any(item => ReferenceEquals(item, selected)));
        var work = new ProposalMutation(selected, reason); LastProposalMutation = work;
        var original = StartRead(read, async (current, client, ct) =>
        {
            if (selected is null) return;
            if (string.IsNullOrWhiteSpace(reason) || !UnicodeLimits.Fits(reason, 2000, 8000)) throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.record.a.bounded.rejection.reason"));
            var actual = client.SendAsync(HttpMethod.Post, $"api/v1/content/ingestion/proposals/{selected.Id:D}/reject", new ModerationInput("rejected", reason, selected.Revision), ct);
            work.ActualPostTask = actual; await actual; work.ResponseReturned = true;
            current.Value(nameof(Selected), _selected, (IngestionProposalDto?)null, () => _selected = null);
            current.Step(() => { proposals.Remove(selected); removed = true; });
            current.Value(nameof(Reason), _reason, "", () => _reason = "");
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.the.proposal.rejection.was.recorded"));
        }, true, presentationFailureStatus: () => work.ResponseReturned ? Aquavelle.UI.Localization.AppText.Get("ui.operation.response.received.presentation.failed") : null);
        work.OriginalRequestTask = original; return original;
    }
    private void Replace(IngestionProposalDto item)
    { var old = Proposals.FirstOrDefault(row => row.Id == item.Id); if (old is not null) Proposals[Proposals.IndexOf(old)] = item; else Proposals.Add(item); }
    protected override void RetirePrivatePresentation() { LastProposalMutation = null; RetireQueryReview(); } // Only this view cache; original Task/local work remains owned.
    public override void ClearPrivateContext()
    {
        // Inherited clear belongs to the earlier pure hook. A cancellation callback
        // may already have created newer work; never detach that later operation here.
        if (!HasPendingContextClear) RetirePrivatePresentation();
        var clear = BeginReadRetirement();
        clear.Property(nameof(Sources), () =>
        {
            _readSources = new(this); RetireQueryReview();
        });
        clear.Property(nameof(Proposals), () => _readProposals = []);
        clear.Value(nameof(Source), _source, (KnowledgeSourceDto?)null, () => _source = null);
        clear.Value(nameof(Selected), _selected, (IngestionProposalDto?)null, () => _selected = null);
        clear.Value(nameof(AdoptedDraft), _adoptedDraft, (ContentDocumentDto?)null, () => _adoptedDraft = null);
        clear.Value(nameof(Query), _query, "", () => _query = ""); clear.Value(nameof(Reason), _reason, "", () => _reason = "");
        clear.Step(() => _cursor = null); clear.Value(nameof(HasMore), _hasMore, false, () => _hasMore = false);
        clear.Notify(nameof(QueryReview)); clear.Notify(nameof(CanReview)); clear.ThrowIfFailed();
    }
}

#pragma warning restore MVVMTK0034

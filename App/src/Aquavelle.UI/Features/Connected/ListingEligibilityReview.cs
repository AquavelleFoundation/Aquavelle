// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

#pragma warning disable MVVMTK0034 // Explicit original-context publications commit guarded backing fields.
namespace Aquavelle.UI.Features.Connected;

public partial class ModerationViewModel
{
    public bool IsListing => Selected?.Kind == "listings";
    private ListingEligibilityDto? _listingEligibility;
    public ListingEligibilityDto? ListingEligibility
    {
        get => _listingEligibility;
        set => PublishProofPolicy(value);
    }
    [ObservableProperty] private ListingProofReviewChoice? _selectedListingProof;
    private ListingProofCollection _readListingProof = new();
    public ObservableCollection<ListingProofReviewChoice> ListingProof => _proofRows.Value;

    private sealed class ListingProofReadState(ReadPublication read, long input)
    {
        internal ReadPublication Read { get; } = read;
        internal long Input = input;
        internal bool AcceptNextCollection;
    }
    private ListingProofReadState? _ownedProofCollectionChange;
    private void ChangeReadProofRows(ListingProofReadState state, Action change)
    {
        state.Read.Check(); state.AcceptNextCollection = true; _ownedProofCollectionChange = state;
        try { state.Read.Step(change); }
        finally { if (ReferenceEquals(_ownedProofCollectionChange, state)) _ownedProofCollectionChange = null; }
    }
    [RelayCommand] private Task LoadListingEligibilityAsync()
    {
        var selected = Selected;
        var read = CaptureRead(nameof(Selected), nameof(SelectedListingProof));
        var state = new ListingProofReadState(read, _reviewInputVersion);
        read.TargetCurrent = () => CanModerate && state.Input == _reviewInputVersion;
        read.WatchRows(ListingProof, () => ListingProof);
        read.WatchRows(Rows, () => Rows);
        return StartRead(read, async (current, client, ct) =>
        {
            if (selected is not { Kind: "listings" } row) return;
            var result = await client.GetAsync<ListingEligibilityDto>($"api/v1/app-services/listings/{row.Id:D}/eligibility", ct);
            current.Check();
            if (result.ListingId != row.Id || result.ListingRevision != row.Revision)
                throw new InvalidDataException(AppText.Get("ui.market.proof.revision.changed"));
            PublishOriginalProofInput(() =>
                current.Value(nameof(ListingEligibility), _listingEligibility, result, () => _listingEligibility = result,
                    changing: () => { OnListingEligibilityChanging(result); state.Input = _reviewInputVersion; }));
            current.Value(nameof(SelectedListingProof), _selectedListingProof, (ListingProofReviewChoice?)null, () => _selectedListingProof = null);
            ChangeReadProofRows(state, ListingProof.Clear);
            foreach (var proof in result.Evidence) ChangeReadProofRows(state, () => ListingProof.Add(new(proof)));
        }, true);
    }

    [RelayCommand] private Task OpenListingProofAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var row = Selected; var proof = SelectedListingProof; var eligibility = ListingEligibility;
        var read = CaptureRead(nameof(Selected), nameof(Queue), nameof(SelectedListingProof), nameof(ListingEligibility));
        read.TargetCurrent = () => CanModerate; read.WatchRows(Rows, () => Rows); read.WatchRows(ListingProof, () => ListingProof);
        var work = new ReviewerRequestOperation("listing-proof", row); LastReviewerRequest = work;
        var original = StartRead(read, async (current, client, ct) =>
        {
            if (row is not { Kind: "listings" } || proof is null || eligibility is null
                || eligibility.ListingId != row.Id || eligibility.ListingRevision != row.Revision
                || !eligibility.Evidence.Any(item => item.Id == proof.Evidence.Id && item.MediaId == proof.Evidence.MediaId)) return;
            var grant = client.SendAsync<MediaDto>(HttpMethod.Post,
                $"api/v1/app-services/moderation/listings/{row.Id:D}/evidence/{proof.Evidence.MediaId:D}/playback", null, ct);
            work.ActualPostTask = grant; var media = await grant; work.ActualReturnedMedia = media; work.ResponseReturned = true;
            current.Check();
            if (!Uri.TryCreate(media.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https") throw new InvalidDataException(AppText.Get("ui.market.proof.grant.required"));
            try
            {
                var opening = media.ContentType.StartsWith("image/", StringComparison.Ordinal)
                    ? Preview.ShowAsync(uri, ct) : Aquavelle.UI.Platform.PublicLink.OpenAsync(uri.AbsoluteUri, ct);
                work.ActualOpenTask = opening; await opening;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception error) { throw ReadPublication.MarkPresentationFailure(error); }
            current.Status(AppText.Get("ui.market.proof.restricted.preview"));
        }, true, presentationFailureStatus: () => work.ResponseReturned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
        work.OriginalRequestTask = original; return original;
    }

}

public partial class ListingProofReviewChoice(ListingEvidenceDto evidence) : ObservableObject
{
    public ListingEvidenceDto Evidence { get; } = evidence;
    private bool _accepted;
    private AcceptedAttempt? acceptedAttempt;
    internal bool IsAcceptedInputEntered => acceptedAttempt is not null;
    // Known product membership observers, not a singleton VM owner or permission registry.
    internal event Action<AcceptedAttempt>? OriginalAcceptedChanging;
    public bool Accepted
    {
        get => _accepted;
        set
        {
            if (_accepted == value) return;
            var previous = acceptedAttempt; previous?.Supersede();
            var attempt = new AcceptedAttempt(); acceptedAttempt = attempt;
            var entered = false;
            try
            {
                var invalidation = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup();
                var hooks = OriginalAcceptedChanging?.GetInvocationList() ?? [];
                foreach (var hook in hooks)
                    invalidation.Attempt(() => ((Action<AcceptedAttempt>)hook)(attempt));
                invalidation.ThrowIfFailed(); // All actual owners are closed before any public callback.
                void Original()
                {
                    if (entered) return; entered = true; // Includes original publisher fallback.
                    try
                    {
                        if (!attempt.Current) return;
                        OnPropertyChanging(nameof(Accepted));
                        if (!attempt.Current) return; // Preserve genuinely newer input, including A/B/A.
                        _accepted = value;
                        OnPropertyChanged(nameof(Accepted));
                    }
                    finally { if (ReferenceEquals(acceptedAttempt, attempt)) acceptedAttempt = previous; }
                }
                attempt.Publish(Original);
            }
            finally { if (ReferenceEquals(acceptedAttempt, attempt)) acceptedAttempt = previous; }
        }
    }
    internal sealed class AcceptedAttempt
    {
        private readonly List<Func<bool>> current = [];
        private readonly List<Action<Action>> publishers = [];
        private bool superseded;
        internal bool Current => !superseded && current.All(check => check());
        internal void Supersede() => superseded = true;
        internal void Receive(Func<bool> originalCurrent, Action<Action>? originalPublisher)
        {
            current.Add(originalCurrent);
            if (originalPublisher is not null && !publishers.Any(previous => ReferenceEquals(previous, originalPublisher)))
                publishers.Add(originalPublisher);
        }
        internal void Publish(Action original)
        {
            void Next(int index)
            {
                if (index == publishers.Count) original();
                else publishers[index](() => Next(index + 1));
            }
            Next(0);
        }
    }
}

#pragma warning restore MVVMTK0034

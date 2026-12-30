// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Aquavelle.UI.Features.Connected;

public partial class IngestionReviewViewModel
{
    private object _queryReviewVersion = new();
    private EditorialQueryChoice? _queryReview;
    public EditorialQueryChoice? QueryReview => _queryReview;
    private void RetireQueryReview() { _queryReviewVersion = new(); _queryReview = null; }
    private bool _sourceRosterMutating;
    // The concrete source roster retires permission BEFORE base Count/Item[] notices
    // or mutation. CollectionChanged alone is too late if an earlier observer throws.
    private sealed class SourceRoster(IngestionReviewViewModel owner, IEnumerable<KnowledgeSourceDto>? values = null)
        : System.Collections.ObjectModel.ObservableCollection<KnowledgeSourceDto>(values ?? [])
    {
        private void Mutate(Action original)
        {
            if (!ReferenceEquals(this, owner._readSources)) { original(); return; }
            var previous = owner._sourceRosterMutating; owner._sourceRosterMutating = true;
            owner.RetireQueryReview();
            try
            {
                owner.OnPropertyChanging(nameof(QueryReview));
                if (ReferenceEquals(this, owner._readSources)) owner.OnPropertyChanged(nameof(QueryReview));
                original(); // original collection Task-free seam/error; no retry or disposal work
            }
            finally { owner._sourceRosterMutating = previous; }
        }
        protected override void InsertItem(int index, KnowledgeSourceDto item) => Mutate(() => base.InsertItem(index, item));
        protected override void SetItem(int index, KnowledgeSourceDto item) => Mutate(() => base.SetItem(index, item));
        protected override void RemoveItem(int index) => Mutate(() => base.RemoveItem(index));
        protected override void ClearItems() => Mutate(base.ClearItems);
        protected override void MoveItem(int oldIndex, int newIndex) => Mutate(() => base.MoveItem(oldIndex, newIndex));
    }
    partial void OnSourceChanging(KnowledgeSourceDto? value) => RetireQueryReview();
    partial void OnQueryChanging(string value) => RetireQueryReview();
    partial void OnSourceChanged(KnowledgeSourceDto? value) => PublishQueryChoice();
    partial void OnQueryChanged(string value) => PublishQueryChoice();
    private void PublishQueryChoice()
    {
        var version = _queryReviewVersion; var publication = CapturePublication();
        var source = Source; var query = Query;
        bool Current() => ReferenceEquals(version, _queryReviewVersion) && IsCurrentPublication(publication)
            && ReferenceEquals(source, Source) && query == Query;
        EditorialQueryChoice? choice = source is { Availability: "configured", QueryRecipient: { } recipient }
            && !_sourceRosterMutating && Sources.Any(x => ReferenceEquals(x, source)) && KnowledgeQueryRecipient.IsComplete(recipient)
            && recipient.Source == source.Id && !string.IsNullOrWhiteSpace(query) && UnicodeLimits.Fits(query, 300, 1200)
            ? new(this, version, source, query, recipient with { }) : null;
        OnPropertyChanging(nameof(QueryReview));
        if (!Current()) return;
        _queryReview = choice; OnPropertyChanged(nameof(QueryReview));
    }
    private bool QueryChoiceCurrent(EditorialQueryChoice choice) => !IsDisposed && !_sourceRosterMutating && CanReview
        && ReferenceEquals(_queryReview, choice) && ReferenceEquals(choice.Version, _queryReviewVersion)
        && ReferenceEquals(Source, choice.Source) && Query == choice.Query
        && Sources.Any(x => ReferenceEquals(x, choice.Source))
        && KnowledgeQueryRecipient.IsComplete(choice.Recipient) && choice.Recipient.Source == choice.Source.Id;
    internal bool QueryAccepted(EditorialQueryChoice choice) => QueryChoiceCurrent(choice) && !choice.Consumed && choice.AcceptedBacking;
    internal void SetQueryAccepted(EditorialQueryChoice choice, bool value)
    {
        if (!QueryChoiceCurrent(choice) || IsBusy || choice.Consumed || choice.AcceptedBacking == value) return;
        var publication = CapturePublication(); var revision = choice.Revision;
        bool Current() => QueryChoiceCurrent(choice) && !IsBusy && !choice.Consumed
            && ReferenceEquals(revision, choice.Revision) && IsCurrentPublication(publication);
        choice.Changing(); if (!Current()) return;
        choice.AcceptedBacking = value; choice.Revision = revision = new();
        if (Current()) choice.Changed();
    }
    internal sealed class SourceReadOperation
    {
        internal Task<KnowledgeSourceDto[]>? ActualGetTask;
        internal KnowledgeSourceDto[]? Returned;
        internal Task? FullTask;
        internal Exception? Failure;
    }
    internal SourceReadOperation? LastSourceRead { get; private set; }
}

public sealed class EditorialQueryChoice : ObservableObject
{
    private readonly IngestionReviewViewModel owner;
    internal EditorialQueryChoice(IngestionReviewViewModel owner, object version, KnowledgeSourceDto source,
        string query, KnowledgeQueryRecipient recipient)
    { this.owner = owner; Version = version; Source = source; Query = query; Recipient = recipient; }
    internal object Version { get; }
    internal object Revision { get; set; } = new();
    internal KnowledgeSourceDto Source { get; }
    internal string Query { get; }
    internal bool AcceptedBacking;
    internal bool Consumed;
    public KnowledgeQueryRecipient Recipient { get; }
    public string ContactDisclosure => AppText.Get(Recipient.OperatorContactSent
        ? "ui.ingestion.recipient.contact.sent" : "ui.ingestion.recipient.contact.none");
    public bool IsAccepted { get => owner.QueryAccepted(this); set => owner.SetQueryAccepted(this, value); }
    internal void Changing() => OnPropertyChanging(nameof(IsAccepted));
    internal void Changed() => OnPropertyChanged(nameof(IsAccepted));
}

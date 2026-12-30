// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Localization;
using CommunityToolkit.Mvvm.Input;

namespace Aquavelle.UI.Features.Content;

public partial class DocumentsViewModel
{
    public Func<PublishedDiscussionContextDto, Func<bool>, bool>? OfferDiscussionContext { get; set; }
    internal static bool MatchesDiscussionKind(ContentDocumentDto value, string kind) => kind switch
    {
        DiscussionContextKinds.BloomTutorial => value.Kind == "showcase" && value.Showcase?.MediaKind == "tutorial",
        DiscussionContextKinds.AtlasEntry => value.Kind == "knowledge",
        _ => false
    };
    public bool CanDiscussSelected => Selected is { } selected && (MatchesDiscussionKind(selected, DiscussionContextKinds.BloomTutorial)
        || MatchesDiscussionKind(selected, DiscussionContextKinds.AtlasEntry));
    [RelayCommand] private Task DiscussSelectedAsync()
    {
        var selected = Selected; var offer = OfferDiscussionContext;
        var read = CaptureRead(nameof(Selected));
        read.TargetCurrent = () => ReferenceEquals(selected, Selected) && ReferenceEquals(offer, OfferDiscussionContext);
        return StartRead(read, async (current, client, ct) =>
        {
            if (selected is null || offer is null || !CanDiscussSelected) return;
            var reference = new DiscussionContextReference(selected.Kind == "knowledge" ? DiscussionContextKinds.AtlasEntry
                : DiscussionContextKinds.BloomTutorial, selected.Id, selected.Revision);
            var preview = await client.PreviewDiscussionContextAsync(reference, ct); current.Check();
            if (!CommunityViewModel.ValidDiscussionPreview(preview) || preview.Reference != reference
                || preview.Title != selected.Title || preview.Language != selected.Language)
                throw new InvalidDataException(AppText.Get("ui.discussion.changed"));
            if (!offer(preview, () => current.Current)) current.Status(AppText.Get("ui.discussion.keep.message"));
        }, true);
    }
    internal bool TryOpenDiscussionDocument(ContentDocumentDto value, Func<bool> sourceCurrent)
    {
        if (IsDisposed || HasDraft || !sourceCurrent() || !Kinds.Contains(value.Kind, StringComparer.Ordinal)) return false;
        var rows = Documents;
        var read = CaptureRead(nameof(Selected), nameof(IsEditing)); var generation = _editorGeneration;
        read.WatchRows(rows, () => Documents);
        read.TargetCurrent = () => sourceCurrent() && !HasDraft && generation == _editorGeneration;
        if (!read.Current) return false;
        read.Step(() => _contributionAccess.AcceptFresh(new(value.Id, value.Revision, false), value));
        // Clear through the same owned read before a same-ID collection replacement can
        // feed stock ListBox selection back. Own the received row before selecting it.
        PublishReadSelected(read, null);
        ReplaceReadDocument(read, read, value);
        if (!read.Current || !rows.Any(row => ReferenceEquals(row, value))) return false;
        PublishReadSelected(read, value);
        return read.Current && ReferenceEquals(Selected, value) && rows.Any(row => ReferenceEquals(row, value));
    }
}

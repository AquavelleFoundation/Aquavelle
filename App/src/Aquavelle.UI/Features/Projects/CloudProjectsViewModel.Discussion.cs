// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using CommunityToolkit.Mvvm.Input;
namespace Aquavelle.UI.Features.Projects;
public partial class CloudProjectsViewModel
{
    public Func<ProjectDiscussionSourceDto, Func<bool>, bool>? OfferProjectDiscussion { get; set; }
    [RelayCommand] private Task DiscussSavedSummaryAsync()
    {
        var selected = Selected; var offer = OfferProjectDiscussion;
        var read = CaptureRead(nameof(Selected)); read.WatchRows(Projects, () => Projects);
        read.TargetCurrent = () => selected is not null && ReferenceEquals(selected, Selected)
            && Projects.Any(row => ReferenceEquals(row, selected)) && ReferenceEquals(offer, OfferProjectDiscussion);
        return StartRead(read, async (current, client, ct) =>
        {
            if (selected is null || offer is null) return;
            var source = await client.PreviewProjectDiscussionAsync(selected.Id, selected.Revision, ct); current.Check();
            if (!ProjectDiscussionFacts.Valid(source) || source.ProjectId != selected.Id || source.Revision != selected.Revision
                || source.OwnerProfileId != Session.CurrentProfile?.Id) throw new InvalidDataException(AppText.Get("ui.project.discussion.unavailable"));
            var accepted = offer(ProjectDiscussionFacts.Copy(source), () => current.Current); current.Check();
            if (!accepted) current.Status(AppText.Get("ui.discussion.keep.editor"));
        }, true);
    }
}

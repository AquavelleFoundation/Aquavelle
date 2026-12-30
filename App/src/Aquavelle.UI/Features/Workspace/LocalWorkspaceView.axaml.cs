// SPDX-License-Identifier: MPL-2.0
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Core.Layout;

namespace Aquavelle.UI.Features.Workspace;

public partial class LocalWorkspaceView : UserControl
{
    private bool _placingProjectRegions;

    public LocalWorkspaceView()
    {
        InitializeComponent();
        // This view-local event retains no external source or host subscription.
        // It also observes layout caused by host font-scale/breakpoint changes.
        LayoutUpdated += (_, _) => UpdateProjectRegionPlacement();
    }

    private void UpdateProjectRegionPlacement()
    {
        if (_placingProjectRegions) return;
        var host = this.FindAncestorOfType<AdaptiveShell>();
        if (host is null || !host.IsLayoutCurrent) return;
        var available = ProjectWorkspaceLayout.Bounds.Width;
        if (!double.IsFinite(available) || available <= 0) return;

        // Visibility is the original bound region state, not a new selection or VM.
        var hasDetails = CreateReconciliationRegion.IsVisible || ProjectEntriesRegion.IsVisible;
        var columns = hasDetails && AdaptiveLayoutPolicy.UseMultiColumnContent(
            available, host.AppliedFontScale, host.Breakpoints);
        var columnGap = new GridLength(columns ? ProjectDetailsRegion.Spacing : 0);
        var detailsWidth = columns ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        var rowGap = new GridLength(hasDetails && !columns ? ProjectDetailsRegion.Spacing : 0);
        var detailsHeight = columns ? new GridLength(0) : GridLength.Auto;
        var row = columns ? 0 : 2;
        var column = columns ? 2 : 0;
        if (Grid.GetRow(ProjectDetailsRegion) == row && Grid.GetColumn(ProjectDetailsRegion) == column
            && ProjectWorkspaceLayout.ColumnDefinitions[1].Width == columnGap
            && ProjectWorkspaceLayout.ColumnDefinitions[2].Width == detailsWidth
            && ProjectWorkspaceLayout.RowDefinitions[1].Height == rowGap
            && ProjectWorkspaceLayout.RowDefinitions[2].Height == detailsHeight) return;

        _placingProjectRegions = true;
        try
        {
            // Both regions stay children of this same Grid; only attached placement changes.
            Grid.SetRow(ProjectDetailsRegion, row);
            Grid.SetColumn(ProjectDetailsRegion, column);
            ProjectWorkspaceLayout.ColumnDefinitions[1].Width = columnGap;
            ProjectWorkspaceLayout.ColumnDefinitions[2].Width = detailsWidth;
            ProjectWorkspaceLayout.RowDefinitions[1].Height = rowGap;
            ProjectWorkspaceLayout.RowDefinitions[2].Height = detailsHeight;
        }
        finally { _placingProjectRegions = false; }
    }

    // Exact product declarations only; the original common publication owns source, slots and lifetime.
    internal (Button Target, Func<LocalWorkspaceViewModel, ICommand?> ReadCommand,
        Func<LocalWorkspaceViewModel, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (OpenProjectAction, source => source.OpenProjectCommand, _ => null),
        (NewProjectAction, source => source.NewProjectCommand, _ => null),
        (RefreshAction, source => source.RefreshCommand, _ => null),
        (RequestDeleteProjectAction, source => source.RequestDeleteProjectCommand, _ => null),
        (ConfirmDeleteProjectAction, source => source.ConfirmDeleteProjectCommand, _ => null),
        (CancelDeleteProjectAction, source => source.CancelDeleteProjectCommand, _ => null),
        (SaveProjectAction, source => source.SaveProjectCommand, _ => null),
        (DiscardProjectAction, source => source.DiscardProjectCommand, _ => null),
        (CheckSavedCreateAction, source => source.CheckSavedCreateCommand, _ => null),
        (ContinueSavedCreateAction, source => source.ContinueSavedCreateCommand, _ => null),
        (CreateNewAfterCheckAction, source => source.CreateNewAfterCheckCommand, _ => null),
        (PrepareWatchCopyAction, source => source.PrepareWatchCopyCommand, _ => null),
        (SendWatchCopyAction, source => source.SendWatchCopyCommand, _ => null),
        (CancelWatchCopyAction, source => source.CancelWatchCopyCommand, _ => null),
        (EditEntryAction, source => source.EditEntryCommand, _ => null),
        (NewEntryAction, source => source.NewEntryCommand, _ => null),
        (RequestDeleteEntryAction, source => source.RequestDeleteEntryCommand, _ => null),
        (ConfirmDeleteEntryAction, source => source.ConfirmDeleteEntryCommand, _ => null),
        (CancelDeleteAction, source => source.CancelDeleteCommand, _ => null),
        (SaveEntryAction, source => source.SaveEntryCommand, _ => null),
        (DiscardEntryAction, source => source.DiscardEntryCommand, _ => null),
        (AttachAction, source => source.AttachCommand, _ => null),
        (ExportAttachmentAction, source => source.ExportAttachmentCommand, _ => null),
        (RequestDeleteAttachmentAction, source => source.RequestDeleteAttachmentCommand, _ => null),
        (ConfirmDeleteAttachmentAction, source => source.ConfirmDeleteAttachmentCommand, _ => null),
        (CancelDeleteAttachmentAction, source => source.CancelDeleteAttachmentCommand, _ => null)
    ];
}

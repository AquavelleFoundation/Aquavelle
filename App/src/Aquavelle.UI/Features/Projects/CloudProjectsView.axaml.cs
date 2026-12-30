// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using System.Windows.Input;
namespace Aquavelle.UI.Features.Projects;

public partial class CloudProjectsView : UserControl
{
    public CloudProjectsView() => InitializeComponent();
    internal (Button Target, Func<CloudProjectsViewModel, ICommand?> ReadCommand,
        Func<CloudProjectsViewModel, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (RefreshProjectsAction, source => source.RefreshCommand, _ => null),
        (NewProjectAction, source => source.NewProjectCommand, _ => null),
        (MoreProjectsAction, source => source.MoreCommand, _ => null),
        (EditProjectAction, source => source.EditSelectedCommand, _ => null),
        (DiscussSavedProjectSummaryAction, source => source.DiscussSavedSummaryCommand, _ => null),
        (ReviewProjectExportScopeAction, source => source.ReviewExportScopeCommand, _ => null),
        (ExportProtectedProjectAction, source => source.ExportProtectedProjectCommand, _ => null),
        (SaveProjectAction, source => source.SaveCommand, _ => null),
        (DiscardProjectAction, source => source.DiscardDraftCommand, _ => null),
        (EditTaskAction, source => source.EditTaskCommand, _ => null),
        (NewTaskAction, source => source.NewTaskCommand, _ => null),
        (SaveTaskAction, source => source.SaveTaskCommand, _ => null),
        (AddObservationAction, source => source.AddObservationCommand, _ => null),
        (CheckUploadRecipientsAction, source => source.RefreshMediaUploadRecipientsCommand, _ => null),
        (AttachProjectMediaAction, source => source.AttachMediaCommand, _ => null),
    ];
}

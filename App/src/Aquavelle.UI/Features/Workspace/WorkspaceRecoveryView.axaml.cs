// SPDX-License-Identifier: MPL-2.0
using System.Windows.Input;
using Avalonia.Controls;

namespace Aquavelle.UI.Features.Workspace;

public partial class WorkspaceRecoveryView : UserControl
{
    public WorkspaceRecoveryView() => InitializeComponent();

    // Exact declarations only; the original common publication owns source, slots and lifetime.
    internal (Button Target, Func<WorkspaceRecoveryViewModel, ICommand?> ReadCommand,
        Func<WorkspaceRecoveryViewModel, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (ClearRecoveryAction, source => source.CancelRestoreCommand, _ => null),
        (InspectProjectSnapshotAction, source => source.InspectProjectSnapshotCommand, _ => null),
        (ClearSnapshotInspectionAction, source => source.ClearSnapshotInspectionCommand, _ => null),
        (ImportProjectSnapshotAction, source => source.ImportInspectedProjectLocallyCommand, _ => null),
        (InspectProtectedProjectSnapshotAction, source => source.InspectProtectedProjectSnapshotCommand, _ => null),
        (ClearProtectedProjectInspectionAction, source => source.ClearProtectedProjectInspectionCommand, _ => null),
        (ImportProtectedProjectSnapshotAction, source => source.ImportProtectedProjectLocallyCommand, _ => null),
        (ExportAction, source => source.ExportCommand, _ => null),
        (PreviewAction, source => source.PreviewCommand, _ => null),
        (RestoreAction, source => source.RestoreCommand, _ => null),
        (CancelRestoreAction, source => source.CancelRestoreCommand, _ => null),
        (ExportConfiguredPqcBackupAction, source => source.ExportConfiguredPqcBackupCommand, _ => null),
        (ChangeBackupDestinationAction, source => source.ChangeBackupDestinationCommand, _ => null)
    ];
}

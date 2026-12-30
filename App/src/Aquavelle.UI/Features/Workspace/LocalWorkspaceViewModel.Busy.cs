// SPDX-License-Identifier: MPL-2.0
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Features.Workspace;

public partial class LocalWorkspaceViewModel
{
    private sealed class WorkspaceBusyOperation { }
    private WorkspaceBusyOperation? _workspaceBusyOwner;
    private bool CanReserveWorkspaceBusy() => !_disposed && !_stopping && !IsBusy &&
        _workspaceBusyOwner is null && _deleteBusyOwner is null &&
        (_deleteOperationOwner is null || _deleteOperationOwner.IsRetired);
    private bool CanTakeOverOpeningDeleteBusy() => !_disposed && !_stopping && !IsBusy &&
        _workspaceBusyOwner is null && _deleteBusyOwner is not null;
    private bool WorkspaceBusyCurrent(WorkspaceBusyOperation operation) =>
        ReferenceEquals(_workspaceBusyOwner, operation) && !_disposed && !_stopping;

    private bool TryEnterWorkspaceBusy(WorkspaceBusyOperation operation)
    {
        var takeOverDelete = CanTakeOverOpeningDeleteBusy();
        if (!takeOverDelete && !CanReserveWorkspaceBusy()) return false;
        if (takeOverDelete) { _deleteBusyOwner = null; RetireDelete(); }
        _saveOutcomePublication = null; // A new actual admission retires any older save notice.
        _workspaceBusyOwner = operation; // Reserve before the first borrowed Busy callback.
        RetireReset();
        OnPropertyChanging(nameof(IsBusy));
        if (!WorkspaceBusyCurrent(operation)) return false;
#pragma warning disable MVVMTK0034
        _isBusy = true;
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(IsBusy));
        return WorkspaceBusyCurrent(operation);
    }

    private void ReleaseWorkspaceBusy(WorkspaceBusyOperation operation, PresentationCleanup failures,
        Action<Exception>? retainFailure = null)
    {
        if (!ReferenceEquals(_workspaceBusyOwner, operation)) return;
        void Notify(Action notification)
        {
            try { notification(); }
            catch (Exception error)
            {
                failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
                failures.Attempt(() => retainFailure?.Invoke(error));
            }
        }
        RetireReset();
        if (IsBusy && !_disposed) Notify(() => OnPropertyChanging(nameof(IsBusy)));
        // A callback-created owner is never cleared by the old invocation's finally.
        if (!ReferenceEquals(_workspaceBusyOwner, operation)) return;
        var changed = IsBusy;
#pragma warning disable MVVMTK0034
        _isBusy = false; _workspaceBusyOwner = null;
#pragma warning restore MVVMTK0034
        if (changed && !_disposed) Notify(() => OnPropertyChanged(nameof(IsBusy)));
    }
}

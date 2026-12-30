// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Innvt.Framework.Abstractions.Recovery;

namespace Aquavelle.UI.Features.Projects;

public partial class CloudProjectsViewModel
{
    private object? _projectSetupBorrow;
    private bool _retiringProjectSaves;

    private bool ProjectRetirementUnborrowed() => !IsDisposed && !_formInputClosed && !IsBusy
        && !_saveAdmitted && _projectSetupBorrow is null && !HasRequestBorrow;

    private bool BorrowsReturnedProject(ProjectSubmission work, ProjectDto returned) =>
        ReferenceEquals(SaveCommand.ExecutionTask, work.CommandTask) // Current generated command still owns its actual returned Task.
        || _editingId == returned.Id && _revision == returned.Revision // Actual future PUT tuple; copied metadata is denial only, never ACK.
        || ReferenceEquals(_savedProject, returned) || ReferenceEquals(Selected, returned)
        || Projects.Any(item => ReferenceEquals(item, returned))
        || returned.Tasks.Any(item => ReferenceEquals(SelectedTask, item))
        || Tasks.Any(item => returned.Tasks.Any(prior => ReferenceEquals(prior, item)))
        || Observations.Any(item => returned.Observations.Any(prior => ReferenceEquals(prior, item)))
        || Media.Any(item => returned.Media.Any(prior => ReferenceEquals(prior, item)))
        || _submissions.Concat(_transfers).Any(other => !ReferenceEquals(other, work)
            && ReferenceEquals(other.ReturnedValue, returned));

    // Explicit later Project submission is the consumer. Task settlement alone never calls this.
    // Open/Media/Task/Observation and all failed, unknown or still-borrowed work stay held.
    private void RetireCompletedProjectSaves()
    {
        if (_retiringProjectSaves || !ProjectRetirementUnborrowed()) return;
        _retiringProjectSaves = true;
        try
        {
            for (var index = 0; index < _submissions.Count; index++)
            {
                var work = _submissions[index];
                if (work.Kind != SaveKind.Project || work.FirstFailure is not null || work.BookkeepingFailure is not null
                    || !work.InputReadReturned || work.InputReadBorrow is not null
                    || !work.ReturnObserved || work.ResponseRejected || work.ReturnedValue is not { } returned
                    || !ReferenceEquals(work.SavedBaselineAcknowledgement, returned)
                    || work.CleanProjectReturns is not { } facts
                    || work.ProducerTask is not { IsCompletedSuccessfully: true } full
                    || work.CommandTask is not { IsCompletedSuccessfully: true } command
                    || work.SendTask is not { IsCompletedSuccessfully: true } send
                    || BorrowsReturnedProject(work, returned)) continue;
                ProjectCapturePrefix? child = null, prefix = _projectCaptureHead;
                while (prefix is not null && !ReferenceEquals(prefix.Work, work)) { child = prefix; prefix = prefix.Previous; }
                if (prefix is null || prefix.FirstFailure is not null || prefix.BookkeepingFailure is not null) continue;
                var predecessor = prefix.Previous; var rewired = false;
                void RestoreUncutPrefix()
                {
                    if (!rewired || work.Action.IsExplicitlyRetired) return;
                    if (child is null) _projectCaptureHead = prefix;
                    else child.Previous = prefix;
                    rewired = false;
                }
                try
                {
                    full.GetAwaiter().GetResult(); command.GetAwaiter().GetResult();
                    if (!ReferenceEquals(send.GetAwaiter().GetResult(), returned)) continue;
                    if (!work.Recovery.ObserveRequiredReturn(facts, 0, returned)
                        || !work.Recovery.ObserveFullReturn(facts, full)
                        || !work.Recovery.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn,
                            returned, work.SavedBaselineAcknowledgement!, null, Array.Empty<FormRecoveryFailure>(), out var prepared)) continue;
                    if (!ProjectRetirementUnborrowed() || BorrowsReturnedProject(work, returned)
                        || work.FirstFailure is not null || work.BookkeepingFailure is not null) continue;
                    if (child is null) _projectCaptureHead = predecessor;
                    else child.Previous = predecessor;
                    rewired = true; // Release only this exact completed Product prefix; restore on an uncut refusal.
                    if (!work.Recovery.ConfirmOriginalBorrowRelease(prepared!, this)
                        || !work.Recovery.TryCommitRetirement(prepared!, out _))
                    { RestoreUncutPrefix(); continue; }
                    _submissions.RemoveAt(index--);
                }
                catch (Exception error)
                {
                    RestoreUncutPrefix();
                    if (work.HoldRetirementFailure(error) is { } reporting) prefix.BookkeepingFailure ??= reporting;
                    // E/FIRST stays in actual work; a secondary archive G is rooted directly in this restored prefix.
                }
            }
        }
        finally { _retiringProjectSaves = false; }
    }
}

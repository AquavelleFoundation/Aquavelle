// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Aquavelle.Application.DTOs;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Localization;
using Avalonia.Headless.XUnit;

namespace Aquavelle.UI.Tests.Features.Workspace;

// Maintained actual command/fictional-store cases. Source definitions only; all UNRUN.
public sealed partial class LocalWorkspaceCreateReconciliationTests
{
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task RepeatedCleanWorkspaceSavesJoinExactOriginalsAndRetireOnlyTheEarlierAcknowledgedInput(bool entry)
    {
        var h = await Host.Open(entry); Exception? first = null;
        LocalWorkspaceViewModel.LocalSaveOperation? previous = null; Guid? savedId = null;
        try
        {
            for (var index = 0; index < 48; index++)
            {
                h.Title("Saved " + index); await h.Save(); var work = h.Vm.LastSaveOperation!;
                Assert.Same(h.Tasks[^1], work.ActualFullTask); Assert.True(work.ActualFullTask!.IsCompletedSuccessfully);
                Assert.True(work.InputReadReturned); Assert.Null(work.InputReadBorrow); Assert.Null(work.InputReadFailure);
                Assert.True(work.ActionTask!.IsCompletedSuccessfully); Assert.True(work.ActualServiceTask!.IsCompletedSuccessfully);
                Assert.True(work.OriginalServiceTask!.IsCompletedSuccessfully); Assert.Same(work.ActualReturnedValue, work.SavedBaselineAcknowledgement);
                Assert.True(work.PostSaveReadEntered); Assert.True(work.PostSaveReadTask!.IsCompletedSuccessfully);
                Assert.True(work.PostSaveReadWorkerTask!.IsCompletedSuccessfully); Assert.True(work.OriginalPostSaveReadTask!.IsCompletedSuccessfully);
                Assert.Same(work.ActualPostSaveRows, work.PostSaveReadWorkerTask.GetAwaiter().GetResult());
                Assert.Same(work.ActualPostSaveRows, work.OriginalPostSaveReadTask.GetAwaiter().GetResult());
                Guid id;
                if (entry)
                {
                    var returned = Assert.IsType<WorkspaceEntryDto>(work.ActualReturnedValue); id = returned.Id;
                    Assert.Same(returned, Assert.IsAssignableFrom<Task<WorkspaceEntryDto>>(work.ActualServiceTask).GetAwaiter().GetResult());
                    Assert.Same(returned, Assert.IsAssignableFrom<Task<WorkspaceEntryDto>>(work.OriginalServiceTask).GetAwaiter().GetResult());
                    Assert.Equal(id, h.Raw.EditingEntryId); Assert.False(h.Vm.HasEntryDraft);
                }
                else
                {
                    var returned = Assert.IsType<LocalProjectDto>(work.ActualReturnedValue); id = returned.Id;
                    Assert.Same(returned, Assert.IsAssignableFrom<Task<LocalProjectDto>>(work.ActualServiceTask).GetAwaiter().GetResult());
                    Assert.Same(returned, Assert.IsAssignableFrom<Task<LocalProjectDto>>(work.OriginalServiceTask).GetAwaiter().GetResult());
                    Assert.Equal(id, h.Raw.EditingProjectId); Assert.False(h.Vm.HasProjectDraft);
                }
                savedId ??= id; Assert.Equal(savedId, id);
                Assert.Equal(1, h.Vm.FormRecovery.ChargedCustodyFrames);
                Assert.Equal(index == 0 ? 0 : 1, HistoryCount(h.Vm));
                Assert.False(work.Frame.IsExplicitlyRetired);
                if (previous is not null)
                {
                    Assert.True(previous.Frame.IsExplicitlyRetired); Assert.NotNull(previous.RetirementReceipt);
                    Assert.NotNull(previous.ActualReturnedValue); // A test-held alias is not a claim of no external aliases.
                }
                previous = work;
            }
            Assert.Equal(48, h.Store.Saves); Assert.Single(entry ? h.Store.Entries.Select(x => x.Id) : h.Store.Projects.Select(x => x.Id));
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task PendingPostSaveReadKeepsOriginalSaveUntilItsWholeActionAndReleasedBusyTailReturn(bool entry)
    {
        var h = await Host.Open(entry); Exception? first = null;
        try
        {
            h.Store.HoldRead = true; var old = h.Save(); await Wait(h.Store.ReadStarted.Task);
            var a = h.Vm.LastSaveOperation!;
            Assert.True(a.ReturnObserved); Assert.Same(a.ActualReturnedValue, a.SavedBaselineAcknowledgement);
            Assert.True(a.OriginalServiceTask!.IsCompletedSuccessfully); Assert.False(a.ActionTask!.IsCompleted);
            Assert.False(a.PostSaveReadTask!.IsCompleted); Assert.False(a.ActualFullTask!.IsCompleted);
            h.Vm.IsBusy = false; var newer = h.Save(); var b = h.Vm.LastSaveOperation!;
            Assert.NotSame(a, b); Assert.False(a.Frame.IsExplicitlyRetired); Assert.Null(a.RetirementReceipt);
            h.Store.Release(); await old; await newer;
            Assert.True(a.ActualFullTask.IsCompletedSuccessfully); Assert.True(b.ActualFullTask!.IsCompletedSuccessfully);
            Assert.Same(a.ActualPostSaveRows, a.OriginalPostSaveReadTask!.GetAwaiter().GetResult());
            Assert.False(a.Frame.IsExplicitlyRetired); // No in-task self-certification, even after its service returned.
            await h.Save(); Assert.True(a.Frame.IsExplicitlyRetired); Assert.True(b.Frame.IsExplicitlyRetired);
            Assert.Equal(1, h.Vm.FormRecovery.ChargedCustodyFrames); Assert.Equal(3, h.Store.Saves);
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }

    [AvaloniaFact]
    public async Task UnknownSaveAndFailedOriginalSavedItemChecksShareOneSixteenAttemptQuotaWithoutNewReceiverOnRefusal()
    {
        var h = await Host.Open(false); Exception? first = null;
        try
        {
            await h.Unknown(); var original = h.Vm.LastSaveOperation!; var originalError = original.FirstFailure;
            var failedRead = new IOException("Original saved-item read failure"); h.Store.ReadError = failedRead;
            for (var index = 0; index < 15; index++)
            {
                await h.Check(); var check = h.Vm.LastSavedCreateCheck!; h.Accept(failedRead);
                Assert.Same(failedRead, check.FirstFailure); Assert.Same(failedRead, check.Frame.FirstFailure);
                Assert.True(check.InputReadReturned); Assert.Null(check.InputReadBorrow); Assert.Null(check.InputReadFailure);
                Assert.True(check.OriginalReadTask!.IsFaulted); Assert.True(check.WorkerTask!.IsFaulted);
                Assert.False(check.Frame.IsExplicitlyRetired); Assert.Equal(index + 2, h.Vm.FormRecovery.ChargedCustodyFrames);
            }
            var last = h.Vm.LastSavedCreateCheck; var raw = InputStamp(h.Vm);
            var title = h.Vm.ProjectTitle; var description = h.Vm.ProjectDescription;
            for (var index = 0; index < 64; index++) await h.Check();
            Assert.Same(last, h.Vm.LastSavedCreateCheck); Assert.Same(original, h.Vm.LastSaveOperation);
            Assert.Equal(raw.InputVersion, InputStamp(h.Vm).InputVersion);
            Assert.Equal((title, description), (h.Vm.ProjectTitle, h.Vm.ProjectDescription)); Assert.Equal(1, h.Store.Saves); Assert.Equal(16, h.Vm.FormRecovery.ChargedCustodyFrames);
            Assert.Equal(AppText.Get("ui.local.workspace.custody.full"), h.Vm.Message);
            Assert.False(original.Frame.IsExplicitlyRetired); Assert.Same(originalError, original.FirstFailure);
            Assert.False(original.ReturnObserved); Assert.Null(original.SavedBaselineAcknowledgement);
            h.Title("Current editable input after refusal"); Assert.Equal("Current editable input after refusal", h.Vm.ProjectTitle);
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }

    [AvaloniaTheory]
    [InlineData("none")] [InlineData("raw")] [InlineData("raw-aba")]
    [InlineData("feedback")] [InlineData("feedback-aba")] [InlineData("discard")]
    public async Task FullWorkspaceQuotaNoticeCannotOverwriteActualNewerInputFeedbackAbaOrDiscard(string change)
    {
        var h = await Host.Open(false); Exception? first = null; var fired = false;
        PropertyChangingEventHandler? listener = null;
        try
        {
            h.Title("  ");
            for (var index = 0; index < 16; index++) { await h.Save(); h.Accept(h.Vm.LastSaveOperation!.FirstFailure); }
            var last = h.Vm.LastSaveOperation!; h.Title("Repaired current draft"); h.Vm.Message = "Current feedback";
            listener = (_, e) =>
            {
                if (fired || e.PropertyName != nameof(h.Vm.Message)) return; fired = true;
                if (change == "raw") h.Title("Newer callback draft");
                else if (change == "raw-aba") { h.Title("Intermediate draft"); h.Title("Repaired current draft"); }
                else if (change == "feedback") h.Vm.Message = "Newer callback feedback";
                else if (change == "feedback-aba") { h.Vm.Message = "Intermediate feedback"; h.Vm.Message = "Current feedback"; }
                else if (change == "discard") h.Vm.DiscardProjectCommand.Execute(null);
            };
            h.Vm.PropertyChanging += listener; await h.Save();
            Assert.True(fired); Assert.Same(last, h.Vm.LastSaveOperation); Assert.Equal(0, h.Store.Saves);
            Assert.Equal(16, h.Vm.FormRecovery.ChargedCustodyFrames); Assert.False(last.Frame.IsExplicitlyRetired);
            if (change == "none") Assert.Equal(AppText.Get("ui.local.workspace.custody.full"), h.Vm.Message);
            else if (change == "feedback") Assert.Equal("Newer callback feedback", h.Vm.Message);
            else if (change == "discard")
            {
                Assert.Equal("", h.Vm.ProjectTitle); Assert.False(h.Vm.HasProjectDraft);
                Assert.Equal(AppText.Get("ui.the.unsaved.project.draft.is.cleared"), h.Vm.Message);
            }
            else Assert.Equal("Current feedback", h.Vm.Message);
            if (change == "raw") Assert.Equal("Newer callback draft", h.Vm.ProjectTitle);
            if (change == "raw-aba") Assert.Equal("Repaired current draft", h.Vm.ProjectTitle);
        }
        catch (Exception error) { first = error; }
        finally { if (listener is not null) h.Vm.PropertyChanging -= listener; await h.Finish(first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task AChosenSavedRowNeverAcknowledgesTheOriginalUnknownAndItsLiveCheckViewRemainsBorrowed(bool entry)
    {
        var h = await Host.Open(entry); Exception? first = null;
        try
        {
            await h.Unknown(); var original = h.Vm.LastSaveOperation!; var error = original.FirstFailure;
            await h.Check(); var check = h.Vm.LastSavedCreateCheck!;
            Assert.True(check.Published); Assert.NotNull(check.PublishedAcknowledgement);
            await h.Save(); Assert.False(check.Frame.IsExplicitlyRetired); Assert.Same(check, h.Vm.SavedCreateItems.Check);
            Assert.Equal(1, h.Store.Saves); Assert.Equal(2, h.Vm.FormRecovery.ChargedCustodyFrames);
            h.Vm.SelectedSavedCreate = Assert.Single(h.Vm.SavedCreateItems.Rows); h.Vm.ContinueSavedCreateCommand.Execute(null);
            Assert.True(check.ContinuationCommitted); Assert.False(original.ReturnObserved); Assert.Null(original.SavedBaselineAcknowledgement);
            h.Store.Error = null; await h.Save();
            Assert.True(check.Frame.IsExplicitlyRetired); Assert.NotNull(check.RetirementReceipt);
            Assert.False(original.Frame.IsExplicitlyRetired); Assert.Same(error, original.FirstFailure);
            Assert.Equal(2, h.Store.Saves); Assert.Equal(2, h.Vm.FormRecovery.ChargedCustodyFrames);
            Assert.NotNull(h.Vm.LastSaveOperation!.SavedBaselineAcknowledgement);
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }

    [AvaloniaFact]
    public async Task AnActualResetBorrowBlocksMemoryCutAfterItsCurrentnessMarkerWasRetiredByCallback()
    {
        var h = await Host.Open(false); Exception? first = null; var fired = false; Task? newer = null;
        PropertyChangingEventHandler? listener = null;
        try
        {
            await h.Save(); var original = h.Vm.LastSaveOperation!; h.Title("Newer draft to save");
            listener = (_, e) =>
            {
                if (fired || e.PropertyName != nameof(h.Vm.ProjectTitle)) return; fired = true;
                h.Vm.Message = "Callback retires the reset marker";
                newer = h.Save(); // The real outer reset still borrows original despite RetireReset.
                Assert.False(original.Frame.IsExplicitlyRetired); Assert.Null(original.RetirementReceipt);
            };
            h.Vm.PropertyChanging += listener; h.Vm.DiscardProjectCommand.Execute(null);
            Assert.True(fired); Assert.NotNull(newer); await newer!;
            Assert.False(original.Frame.IsExplicitlyRetired); Assert.Equal("Newer draft to save", h.Vm.ProjectTitle);
            h.Vm.PropertyChanging -= listener; listener = null;
            await h.Save(); Assert.True(original.Frame.IsExplicitlyRetired); Assert.Equal(1, h.Vm.FormRecovery.ChargedCustodyFrames);
        }
        catch (Exception error) { first = error; }
        finally { if (listener is not null) h.Vm.PropertyChanging -= listener; await h.Finish(first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ReleasedBusyCallbackCannotCertifyTheStillRunningOriginalFullSave(bool entry)
    {
        var h = await Host.Open(entry); Exception? first = null; var fired = false; Task? newer = null;
        LocalWorkspaceViewModel.LocalSaveOperation? original = null;
        PropertyChangedEventHandler listener = (_, e) =>
        {
            if (fired || e.PropertyName != nameof(h.Vm.IsBusy) || h.Vm.IsBusy || h.Vm.LastSaveOperation?.ReturnObserved != true) return;
            fired = true; original = h.Vm.LastSaveOperation;
            Assert.NotEqual(true, original.ActualFullTask?.IsCompleted); // A not-yet-returned full Task is also an unreturned original prefix.
            newer = h.Save();
            Assert.False(original.Frame.IsExplicitlyRetired);
        };
        try
        {
            h.Vm.PropertyChanged += listener; await h.Save(); Assert.True(fired); Assert.NotNull(newer); await newer!;
            Assert.NotNull(original); Assert.False(original.Frame.IsExplicitlyRetired);
            h.Vm.PropertyChanged -= listener; await h.Save(); Assert.True(original.Frame.IsExplicitlyRetired);
            Assert.Equal(1, h.Vm.FormRecovery.ChargedCustodyFrames); Assert.Equal(3, h.Store.Saves);
        }
        catch (Exception error) { first = error; }
        finally { h.Vm.PropertyChanged -= listener; await h.Finish(first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task DiscardingBlankUnsavedDraftAnnouncesDraftClearedWithoutClaimingSavedRestore(bool entry)
    {
        var h = await Host.Open(entry); Exception? first = null;
        try
        {
            Assert.Null(entry ? h.Raw.EditingEntryId : h.Raw.EditingProjectId);
            if (entry)
            {
                h.Vm.DiscardEntryCommand.Execute(null);
                Assert.Equal("", h.Vm.EntryTitle); Assert.False(h.Vm.HasEntryDraft);
                Assert.Equal(AppText.Get("ui.the.unsaved.entry.draft.is.cleared"), h.Vm.Message);
            }
            else
            {
                h.Vm.DiscardProjectCommand.Execute(null);
                Assert.Equal("", h.Vm.ProjectTitle); Assert.False(h.Vm.HasProjectDraft);
                Assert.Equal(AppText.Get("ui.the.unsaved.project.draft.is.cleared"), h.Vm.Message);
            }
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task DiscardingEditedSavedRecordRestoresBaselineAndAnnouncesSavedRestore(bool entry)
    {
        var h = await Host.Open(entry); Exception? first = null;
        try
        {
            await h.Save();
            Assert.NotNull(entry ? h.Raw.EditingEntryId : h.Raw.EditingProjectId);
            if (entry)
            {
                h.Title("Modified unsaved entry");
                h.Vm.DiscardEntryCommand.Execute(null);
                Assert.Equal("Original entry", h.Vm.EntryTitle);
                Assert.Equal(AppText.Get("ui.your.saved.entry.is.restored.in.the.editor"), h.Vm.Message);
            }
            else
            {
                h.Title("Modified unsaved project");
                h.Vm.DiscardProjectCommand.Execute(null);
                Assert.Equal("Original project", h.Vm.ProjectTitle);
                Assert.Equal(AppText.Get("ui.the.saved.project.is.restored.in.the.editor"), h.Vm.Message);
            }
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }
}

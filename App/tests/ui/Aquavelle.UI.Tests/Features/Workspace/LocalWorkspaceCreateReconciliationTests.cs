// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.UI.Features.Workspace;
using Innvt.Framework.Core.Recovery;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Avalonia.Presentation;
namespace Aquavelle.UI.Tests.Features.Workspace;

// Actual commands/Tasks; fictional store can commit then fault. Source scenarios UNRUN.
public sealed partial class LocalWorkspaceCreateReconciliationTests
{
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task UnknownCreateCannotRepeatAndExplicitFreshChoiceKeepsRawDraft(bool entry)
    {
        var h = await Host.Open(entry); Exception? first = null;
        try
        {
            await h.Unknown(); var original = h.Vm.LastSaveOperation!;
            h.Title("Newer draft \u2067مرحباً\u2069"); var raw = h.Raw; var rawStamp = InputStamp(h.Vm);
            await h.Save(); Assert.Equal(1, h.Store.Saves); Assert.Same(original, h.Vm.LastSaveOperation);
            Assert.Equal(rawStamp.InputVersion, InputStamp(h.Vm).InputVersion);
            await h.Check(); var check = h.Vm.LastSavedCreateCheck!;
            Assert.Same(check.ActualFullTask, check.Frame.ActualFullTask); Assert.Same(check.ActualReturnedRows, check.Frame.ActualReturnedValue);
            var chosen = Assert.Single(h.Vm.SavedCreateItems.Rows); h.Vm.SelectedSavedCreate = chosen;
            Assert.True(h.Vm.HasFreshSavedCreateCheck); h.Vm.ContinueSavedCreateCommand.Execute(null);
            Assert.True(check.ContinuationCommitted); Assert.Same(chosen, check.ContinuedWith);
            Assert.Equal("Newer draft \u2067مرحباً\u2069", entry ? h.Vm.EntryTitle : h.Vm.ProjectTitle);
            Assert.Equal(raw.EntryBody, h.Raw.EntryBody); Assert.Equal(raw.ProjectDescription, h.Raw.ProjectDescription);
            Assert.Equal(chosen.Id, entry ? h.Raw.EditingEntryId : h.Raw.EditingProjectId);
            Assert.False(original.ReturnObserved); Assert.Same(h.Store.Error, original.FirstFailure);
            h.Store.Error = null; await h.Save(); Assert.Equal(chosen.Id, h.Store.LastId); Assert.Equal(2, h.Store.Saves);
            Assert.Single(entry ? h.Store.Entries.Select(x => x.Id) : h.Store.Projects.Select(x => x.Id));
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }
    [AvaloniaFact]
    public async Task KnownSavedButUnadoptedRequiresTheExactReturnedIdAndNeverBecomesUnknown()
    {
        var h = await Host.Open(false); Exception? first = null; var fired = false;
        var notice = new IOException("Synthetic identity-changing observer");
        PropertyChangingEventHandler listener = (_, e) =>
        { if (!fired && e.PropertyName == nameof(h.Vm.CurrentProject) && h.Vm.LastSaveOperation?.ReturnObserved == true) { fired = true; throw notice; } };
        h.Vm.PropertyChanging += listener;
        try
        {
            await h.Save(); h.Accept(notice); h.Vm.PropertyChanging -= listener;
            var original = h.Vm.LastSaveOperation!; var returned = Assert.IsType<LocalProjectDto>(original.ActualReturnedValue);
            Assert.True(fired); Assert.Null(h.Raw.EditingProjectId); Assert.True(h.Vm.ReconciliationKnownSaved); Assert.False(h.Vm.ReconciliationUnknown);
            h.Store.Projects.Add(returned with { Id = Guid.NewGuid() }); await h.Check();
            h.Vm.SelectedSavedCreate = h.Vm.SavedCreateItems.Rows.Single(x => x.Id != returned.Id);
            h.Vm.ContinueSavedCreateCommand.Execute(null); Assert.Null(h.Raw.EditingProjectId);
            Assert.Equal(AppText.Get("ui.local.reconcile.known.id.required"), h.Vm.Message);
            await h.Vm.CreateNewAfterCheckCommand.ExecuteAsync(null); Assert.Equal(1, h.Store.Saves);
            h.Vm.SelectedSavedCreate = h.Vm.SavedCreateItems.Rows.Single(x => x.Id == returned.Id);
            var title = h.Vm.ProjectTitle; h.Vm.ContinueSavedCreateCommand.Execute(null);
            Assert.Equal(returned.Id, h.Raw.EditingProjectId); Assert.Equal(title, h.Vm.ProjectTitle);
            Assert.True(original.ReturnObserved); Assert.Same(returned, original.ActualReturnedValue);
        }
        catch (Exception error) { first = error; }
        finally { h.Vm.PropertyChanging -= listener; await h.Finish(first); }
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task NoMatchAllowsOnlyExplicitCreateAfterFreshCheckAndRetainsOriginalReceipt(bool entry)
    {
        var h = await Host.Open(entry); Exception? first = null;
        try
        {
            await h.Unknown(); var original = h.Vm.LastSaveOperation!; h.Store.HideRows = true;
            await h.Check(); var check = h.Vm.LastSavedCreateCheck!;
            Assert.Empty(h.Vm.SavedCreateItems.Rows); Assert.True(h.Vm.HasFreshSavedCreateCheck); Assert.Equal(1, h.Store.Saves);
            h.Store.Error = null; var actual = h.Vm.CreateNewAfterCheckCommand.ExecuteAsync(null); h.Tasks.Add(actual); await actual;
            Assert.Equal(2, h.Store.Saves); Assert.Null(h.Store.LastId);
            Assert.Same(original, h.Vm.LastSaveOperation!.PriorUnresolvedCreate); Assert.Same(check, h.Vm.LastSaveOperation.ExplicitCreateCheck);
            Assert.False(original.ReturnObserved); Assert.NotNull(original.FirstFailure);
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task EditedOrOldSelectionCannotUseTheEarlierCheck(bool entry)
    {
        var h = await Host.Open(entry); Exception? first = null;
        try
        {
            await h.Unknown(); await h.Check(); var oldCheck = h.Vm.LastSavedCreateCheck!; var oldRow = Assert.Single(h.Vm.SavedCreateItems.Rows);
            h.Vm.SelectedSavedCreate = oldRow; h.Title("After check"); var raw = h.Raw; var rawStamp = InputStamp(h.Vm);
            Assert.False(h.Vm.HasFreshSavedCreateCheck); h.Vm.ContinueSavedCreateCommand.Execute(null); await h.Vm.CreateNewAfterCheckCommand.ExecuteAsync(null);
            Assert.Equal(1, h.Store.Saves); Assert.Equal(rawStamp.InputVersion, InputStamp(h.Vm).InputVersion); Assert.Equal(raw, h.Raw); Assert.False(oldCheck.ContinuationCommitted);
            await h.Check(); h.Vm.SelectedSavedCreate = oldRow; h.Vm.ContinueSavedCreateCommand.Execute(null);
            Assert.False(h.Vm.LastSavedCreateCheck!.ContinuationCommitted); Assert.Equal(1, h.Store.Saves);
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ReadFailureKeepsOriginalOutcomeDraftAndActualReadTasks(bool entry)
    {
        var h = await Host.Open(entry); Exception? first = null;
        try
        {
            await h.Unknown(); var original = h.Vm.LastSaveOperation!; var raw = h.Raw; var rawStamp = InputStamp(h.Vm);
            var error = new IOException("Synthetic read failure"); h.Store.ReadError = error; await h.Check(); h.Accept(error);
            var check = h.Vm.LastSavedCreateCheck!; Assert.Same(error, check.FirstFailure); Assert.Same(error, check.Frame.FirstFailure);
            Assert.NotNull(check.OriginalReadTask); Assert.NotNull(check.WorkerTask); Assert.False(h.Vm.HasFreshSavedCreateCheck);
            Assert.Equal(rawStamp.InputVersion, InputStamp(h.Vm).InputVersion); Assert.Equal(raw, h.Raw); Assert.Same(original, h.Vm.LastSaveOperation); Assert.False(original.ReturnObserved);
            Assert.Equal(AppText.Get("ui.local.reconcile.read.failed"), h.Vm.Message); Assert.Equal(1, h.Store.Saves);
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task PendingReadCannotPublishAcrossRawOrSelectionAba(bool selection)
    {
        var h = await Host.Open(false); Exception? first = null;
        try
        {
            await h.Unknown(); h.Store.HoldRead = true; var actual = h.Check(); await Wait(h.Store.ReadStarted.Task);
            var check = h.Vm.LastSavedCreateCheck!;
            if (selection) { h.Vm.SelectedSavedCreate = new(h.Store.Projects[0]); h.Vm.SelectedSavedCreate = null; }
            else { var title = h.Vm.ProjectTitle; h.Vm.ProjectTitle = "newer"; h.Vm.ProjectTitle = title; }
            var raw = h.Raw; var rawStamp = InputStamp(h.Vm); h.Vm.Message = "Newer message"; h.Store.Release(); await actual; h.Accept(check.FirstFailure);
            Assert.False(check.Published); Assert.False(h.Vm.HasFreshSavedCreateCheck); Assert.Equal(rawStamp.InputVersion, InputStamp(h.Vm).InputVersion); Assert.Equal(raw, h.Raw);
            Assert.Equal("Newer message", h.Vm.Message); Assert.Equal(1, h.Store.Saves);
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ChoiceChangingCannotBindNewRawOrAbaContext(bool context)
    {
        var h = await Host.Open(false); Exception? first = null; var fired = false;
        PropertyChangingEventHandler listener = (_, e) =>
        {
            if (fired || e.PropertyName != nameof(h.Vm.CurrentProject)) return; fired = true;
            if (context) { h.Vm.CurrentProject = h.Store.Parent; h.Vm.CurrentProject = null; } else h.Title("Callback newer");
        };
        try
        {
            await h.Unknown(); await h.Check(); h.Vm.SelectedSavedCreate = Assert.Single(h.Vm.SavedCreateItems.Rows);
            var check = h.Vm.LastSavedCreateCheck!; h.Vm.PropertyChanging += listener; h.Vm.ContinueSavedCreateCommand.Execute(null);
            Assert.True(fired); Assert.False(check.ContinuationCommitted); Assert.Null(h.Raw.EditingProjectId);
            Assert.False(h.Vm.LastSaveOperation!.ReturnObserved); if (!context) Assert.Equal("Callback newer", h.Vm.ProjectTitle);
        }
        catch (Exception error) { first = error; }
        finally { h.Vm.PropertyChanging -= listener; await h.Finish(first); }
    }
    [AvaloniaFact]
    public async Task IncompatibleEntryKindIsExplainedWithoutConvertingOrDroppingDraft()
    {
        var h = await Host.Open(true); Exception? first = null;
        try
        {
            await h.Unknown(); h.Store.Entries[0] = h.Store.Entries[0] with { Kind = WorkspaceEntryKind.Observation };
            await h.Check(); h.Vm.SelectedSavedCreate = Assert.Single(h.Vm.SavedCreateItems.Rows); var raw = h.Raw; var rawStamp = InputStamp(h.Vm);
            h.Vm.ContinueSavedCreateCommand.Execute(null); Assert.Equal(rawStamp.InputVersion, InputStamp(h.Vm).InputVersion); Assert.Equal(raw, h.Raw); Assert.Null(h.Raw.EditingEntryId);
            Assert.Equal(WorkspaceEntryKind.Note, h.Vm.EntryKind); Assert.Equal(AppText.Get("ui.local.reconcile.kind.differs"), h.Vm.Message);
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }
    [AvaloniaTheory]
    [InlineData("duplicate")] [InlineData("parent")] [InlineData("empty")]
    public async Task InconsistentActualEntryReadCannotSupplyContinuation(string problem)
    {
        var h = await Host.Open(true); Exception? first = null;
        try
        {
            await h.Unknown();
            if (problem == "duplicate") h.Store.Entries.Add(h.Store.Entries[0]);
            if (problem == "parent") h.Store.Entries[0] = h.Store.Entries[0] with { ProjectId = Guid.NewGuid() };
            if (problem == "empty") h.Store.Entries[0] = h.Store.Entries[0] with { Id = Guid.Empty };
            var raw = h.Raw; var rawStamp = InputStamp(h.Vm); await h.Check(); var check = h.Vm.LastSavedCreateCheck!; h.Accept(check.FirstFailure);
            Assert.IsType<InvalidDataException>(check.FirstFailure); Assert.False(h.Vm.HasFreshSavedCreateCheck); Assert.Equal(rawStamp.InputVersion, InputStamp(h.Vm).InputVersion); Assert.Equal(raw, h.Raw); Assert.Equal(1, h.Store.Saves);
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }
    [AvaloniaTheory]
    [InlineData("project-title", false, "ui.local.validation.project.name")]
    [InlineData("project-description", false, "ui.local.validation.project.description")]
    [InlineData("entry-title", true, "ui.local.validation.entry.title")]
    [InlineData("entry-body", true, "ui.local.validation.entry.body")]
    [InlineData("entry-kind", true, "ui.local.validation.entry.kind")]
    [InlineData("entry-completion", true, "ui.local.validation.entry.completion")]
    [InlineData("title-utf8", false, "ui.local.validation.project.name")]
    [InlineData("title-graphemes", false, "ui.local.validation.project.name")]
    public async Task CanonicalPureValidationPrecedesWorkerAndGivesLocalizedFieldFeedback(string field, bool entry, string key)
    {
        var h = await Host.Open(entry); Exception? first = null;
        try
        {
            switch (field)
            {
                case "project-title": h.Vm.ProjectTitle = "  "; break;
                case "project-description": h.Vm.ProjectDescription = new string('x', 8001); break;
                case "entry-title": h.Vm.EntryTitle = "  "; break;
                case "entry-body": h.Vm.EntryBody = new string('x', 100001); break;
                case "entry-kind": h.Vm.EntryKind = (WorkspaceEntryKind)999; break;
                case "entry-completion": h.Vm.IsCompleted = true; break;
                case "title-utf8": h.Vm.ProjectTitle = string.Concat(Enumerable.Repeat("a\u0301\u0302\u0303\u0304", 100)); break;
                case "title-graphemes": h.Vm.ProjectTitle = new string('x', 201); break;
            }
            var raw = h.Raw; var rawStamp = InputStamp(h.Vm); await h.Save(); var work = h.Vm.LastSaveOperation!; h.Accept(work.FirstFailure);
            Assert.IsType<ArgumentException>(work.PrecommitValidationFailure); Assert.Same(work.PrecommitValidationFailure, work.FirstFailure);
            Assert.Same(work.FirstFailure, work.Frame.FirstFailure); Assert.Equal(key, work.ValidationMessageKey);
            Assert.False(work.ServiceInvocationEntered); Assert.False(work.ReturnObserved); Assert.Null(work.OriginalServiceTask); Assert.Null(work.ActualServiceTask);
            Assert.Equal(0, h.Store.Saves); Assert.Equal(work.SubmittedValues, h.Raw);
            Assert.Equal(work.ExpectedInputStamp.InputVersion, InputStamp(h.Vm).InputVersion);
            Assert.True(InputStamp(h.Vm).InputVersion > rawStamp.InputVersion);
            Assert.Equal(raw.ProjectTitle, h.Raw.ProjectTitle); Assert.Equal(raw.EntryTitle, h.Raw.EntryTitle); Assert.Equal(raw.EntryBody, h.Raw.EntryBody);
            Assert.Equal(AppText.Get("ui.local.save.not.started") + " " + AppText.Get(key), h.Vm.Message);
            Assert.False(h.Vm.HasCreateReconciliation); Assert.False(h.Vm.IsBusy);
            h.Vm.ProjectTitle = "Fixed project"; h.Vm.ProjectDescription = "Fixed description";
            h.Vm.EntryKind = WorkspaceEntryKind.Note; h.Vm.EntryTitle = "Fixed entry"; h.Vm.EntryBody = "Fixed body"; h.Vm.IsCompleted = false;
            await h.Save(); Assert.Equal(1, h.Store.Saves); Assert.True(h.Vm.LastSaveOperation!.ReturnObserved);
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }
    [AvaloniaFact]
    public async Task EnteredArgumentExceptionNeverBecomesPreflightEvidence()
    {
        var h = await Host.Open(false); Exception? first = null;
        try
        {
            var error = new ArgumentException("Synthetic late failure", "title"); h.Store.Error = error;
            await h.Save(); h.Accept(error); var work = h.Vm.LastSaveOperation!;
            Assert.True(work.ServiceInvocationEntered); Assert.Null(work.PrecommitValidationFailure); Assert.Null(work.ValidationMessageKey);
            Assert.True(h.Vm.ReconciliationUnknown); Assert.Same(error, work.FirstFailure); Assert.Equal(AppText.Get("ui.local.save.outcome.unknown"), h.Vm.Message);
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task NotStartedDeliberateCreateDoesNotRetireTheEarlierUnknown(bool entry)
    {
        var h = await Host.Open(entry); Exception? first = null;
        try
        {
            await h.Unknown(); var original = h.Vm.LastSaveOperation!;
            h.Title("  "); await h.Check(); Assert.True(h.Vm.HasFreshSavedCreateCheck);
            var attempt = h.Vm.CreateNewAfterCheckCommand.ExecuteAsync(null); h.Tasks.Add(attempt); await attempt;
            var unentered = h.Vm.LastSaveOperation!; h.Accept(unentered.FirstFailure);
            Assert.False(unentered.ServiceInvocationEntered); Assert.Same(original, unentered.PriorUnresolvedCreate);
            Assert.Equal(1, h.Store.Saves); Assert.True(h.Vm.ReconciliationUnknown);
            h.Title("Repaired after not-started attempt"); await h.Save();
            Assert.Equal(1, h.Store.Saves); Assert.Same(unentered, h.Vm.LastSaveOperation);
            Assert.False(original.ReturnObserved); Assert.NotNull(original.FirstFailure);
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }
    [AvaloniaFact]
    public async Task FreshReadCleanupFailureRetainsReceiptButDoesNotAuthorizeChoice()
    {
        var h = await Host.Open(false); Exception? first = null; var fired = false;
        var release = new IOException("Synthetic check release failure");
        PropertyChangedEventHandler listener = (_, e) =>
        {
            if (fired || e.PropertyName != nameof(h.Vm.IsBusy) || h.Vm.IsBusy || h.Vm.LastSavedCreateCheck?.ReadReturned != true) return;
            fired = true; throw release;
        };
        try
        {
            await h.Unknown(); var original = h.Vm.LastSaveOperation!; h.Vm.PropertyChanged += listener;
            try { await h.Check(); throw new InvalidOperationException("Expected actual release failure."); }
            catch (IOException error) { Assert.Same(release, error); h.Accept(error); }
            var check = h.Vm.LastSavedCreateCheck!; Assert.True(fired); Assert.True(check.ReadReturned);
            Assert.Same(release, check.FirstFailure); Assert.Same(release, check.Frame.FirstFailure);
            Assert.False(h.Vm.HasFreshSavedCreateCheck); Assert.False(h.Vm.IsBusy);
            Assert.Same(original, h.Vm.LastSaveOperation); Assert.False(original.ReturnObserved); Assert.Equal(1, h.Store.Saves);
        }
        catch (Exception error) { first = error; }
        finally { h.Vm.PropertyChanged -= listener; await h.Finish(first); }
    }
    [AvaloniaFact]
    public async Task AnUnrelatedProjectUpdateCannotForgetTheOriginalUnknownEntryCreate()
    {
        var h = await Host.Open(true); Exception? first = null;
        try
        {
            await h.Unknown(); var original = h.Vm.LastSaveOperation!; var error = original.FirstFailure;
            h.Store.Error = null; h.Vm.ProjectTitle = "Updated parent";
            var project = h.Vm.SaveProjectCommand.ExecuteAsync(null); h.Tasks.Add(project); await project;
            Assert.True(h.Vm.LastSaveOperation!.ReturnObserved); Assert.False(h.Vm.LastSaveOperation.IsEntry);
            Assert.Equal(2, h.Store.Saves); Assert.Null(h.Raw.EditingEntryId);
            await h.Save(); Assert.Equal(2, h.Store.Saves); Assert.True(h.Vm.ReconciliationUnknown);
            Assert.False(original.ReturnObserved); Assert.Same(error, original.FirstFailure);
            await h.Check(); Assert.Same(original, h.Vm.LastSavedCreateCheck!.OriginalSave);
            h.Vm.SelectedSavedCreate = Assert.Single(h.Vm.SavedCreateItems.Rows); h.Vm.ContinueSavedCreateCommand.Execute(null);
            Assert.NotNull(h.Raw.EditingEntryId); Assert.False(original.ReturnObserved); Assert.Same(error, original.FirstFailure);
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }
    [AvaloniaTheory]
    [InlineData("project", false)] [InlineData("project", true)]
    [InlineData("entry", false)] [InlineData("entry", true)]
    [InlineData("attachment", false)] [InlineData("attachment", true)]
    public async Task ActualChoiceAbaRetiresPendingAndPublishedChecks(string choice, bool published)
    {
        var h = await Host.Open(true); Exception? first = null;
        try
        {
            await h.Unknown(); Task? pending = null;
            if (published) await h.Check();
            else { h.Store.HoldRead = true; pending = h.Check(); await Wait(h.Store.ReadStarted.Task); }
            var check = h.Vm.LastSavedCreateCheck!;
            switch (choice)
            {
                case "project":
                    var project = h.Vm.ProjectChoice; h.Vm.ProjectChoice = h.Store.Parent with { Title = "Other selection" }; h.Vm.ProjectChoice = project; break;
                case "entry":
                    var entry = h.Vm.EntryChoice; h.Vm.EntryChoice = h.Store.Entries[0]; h.Vm.EntryChoice = entry; break;
                case "attachment":
                    var attachment = h.Vm.AttachmentChoice;
                    h.Vm.AttachmentChoice = new(Guid.NewGuid(), h.Store.Entries[0].Id, "Fictional.txt", "text/plain", 0, DateTime.UtcNow);
                    h.Vm.AttachmentChoice = attachment; break;
            }
            Assert.True(check.Retired); Assert.False(h.Vm.HasFreshSavedCreateCheck);
            if (pending is not null) { h.Store.Release(); await pending; h.Accept(check.FirstFailure); }
            if (h.Vm.SavedCreateItems.Rows.Count != 0) h.Vm.SelectedSavedCreate = h.Vm.SavedCreateItems.Rows[0];
            h.Vm.ContinueSavedCreateCommand.Execute(null); await h.Vm.CreateNewAfterCheckCommand.ExecuteAsync(null);
            Assert.False(check.ContinuationCommitted); Assert.Null(h.Raw.EditingEntryId); Assert.Equal(1, h.Store.Saves);
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }
    [AvaloniaFact]
    public async Task ReconciliationNoticeCannotOverwriteMessageAbaDuringItsChangingCallback()
    {
        var h = await Host.Open(false); Exception? first = null; var fired = false; var before = "";
        PropertyChangingEventHandler listener = (_, e) =>
        {
            if (fired || e.PropertyName != nameof(h.Vm.Message) || h.Vm.LastSavedCreateCheck?.ReadReturned != true) return;
            fired = true; h.Vm.Message = "Temporary newer message"; h.Vm.Message = before;
        };
        try
        {
            await h.Unknown(); before = h.Vm.Message; h.Vm.PropertyChanging += listener; await h.Check();
            Assert.True(fired); Assert.Equal(before, h.Vm.Message); Assert.True(h.Vm.LastSavedCreateCheck!.Published);
            Assert.True(h.Vm.HasFreshSavedCreateCheck); Assert.Equal(1, h.Store.Saves);
        }
        catch (Exception error) { first = error; }
        finally { h.Vm.PropertyChanging -= listener; await h.Finish(first); }
    }
    [AvaloniaFact]
    public async Task AReadCannotPublishAfterLosingItsActualBusyOwnerToAnotherRead()
    {
        var h = await Host.Open(false); Exception? first = null;
        try
        {
            await h.Unknown(); h.Store.HoldRead = true; var old = h.Check(); await Wait(h.Store.ReadStarted.Task);
            var check = h.Vm.LastSavedCreateCheck!; h.Vm.IsBusy = false;
            var newer = h.Vm.RefreshCommand.ExecuteAsync(null); h.Tasks.Add(newer); h.Store.Release();
            await old; await newer; h.Accept(check.FirstFailure);
            Assert.False(check.Published); Assert.False(h.Vm.HasFreshSavedCreateCheck);
            Assert.IsType<InvalidOperationException>(check.FirstFailure); Assert.Equal(1, h.Store.Saves); Assert.False(h.Vm.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { await h.Finish(first); }
    }
    private static FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp InputStamp(LocalWorkspaceViewModel vm)
    {
        Assert.True(vm.FormRecovery.TryGetOwnedInputStamp(out var stamp)); return stamp!;
    }
    private static LocalWorkspaceViewModel.LocalWorkspaceSaveValues ReadRaw(LocalWorkspaceViewModel vm)
    {
        var reader = new object(); var recovery = vm.FormRecovery;
        Assert.True(recovery.TryBorrowCurrentSnapshot(vm, reader, out var borrow));
        LocalWorkspaceViewModel.LocalWorkspaceSaveValues values;
        try
        {
            var input = borrow!.Snapshot.ImmutablePayload.ImmutableRawInput;
            values = new(input.CurrentProjectId, input.EditingProjectId, input.EditingEntryId,
                input.ProjectTitle, input.ProjectDescription, input.EntryTitle, input.EntryBody, input.EntryKind, input.IsCompleted);
        }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, vm, reader)); return values;
    }
    private static int HistoryCount(LocalWorkspaceViewModel vm)
    {
        var reader = new object(); var recovery = vm.FormRecovery;
        Assert.True(recovery.TryBorrowCurrentSnapshot(vm, reader, out var borrow));
        int count;
        try { count = borrow!.Snapshot.ImmutablePayload.Submissions.Count; }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, vm, reader)); return count;
    }
    private static Task Wait(Task task) => task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    private sealed class Host(bool entry, Store store, LocalWorkspaceViewModel vm)
    {
        internal Store Store { get; } = store; internal LocalWorkspaceViewModel Vm { get; } = vm;
        internal LocalWorkspaceViewModel.LocalWorkspaceSaveValues Raw => ReadRaw(Vm);
        internal List<Task> Tasks { get; } = [];
        private readonly List<LocalWorkspaceViewModel.LocalSaveOperation> _saves = [];
        private readonly List<LocalWorkspaceViewModel.SavedCreateCheck> _checks = [];
        private readonly HashSet<Exception> _accepted = new(ReferenceEqualityComparer.Instance);
        internal static async Task<Host> Open(bool entry)
        {
            var store = new Store(); var vm = new LocalWorkspaceViewModel(store, new NoFiles());
            try
            {
                if (entry) { await vm.RefreshCommand.ExecuteAsync(null); vm.ProjectChoice = store.Parent; await vm.OpenProjectCommand.ExecuteAsync(null); vm.EntryTitle = "Original entry"; vm.EntryBody = "Original body"; }
                else { vm.ProjectTitle = "Original project"; vm.ProjectDescription = "Original description"; }
                return new(entry, store, vm);
            }
            catch { vm.Dispose(); throw; }
        }
        internal void Title(string value) { if (entry) Vm.EntryTitle = value; else Vm.ProjectTitle = value; }
        private void Retain()
        {
            if (Vm.LastSaveOperation is { } save && !_saves.Contains(save)) _saves.Add(save);
            if (Vm.LastSavedCreateCheck is { } check && !_checks.Contains(check)) _checks.Add(check);
        }
        internal async Task Unknown() { Store.Error = new IOException("Synthetic committed then failed create"); await Save(); Accept(Store.Error); }
        internal async Task Save() { Retain(); var task = entry ? Vm.SaveEntryCommand.ExecuteAsync(null) : Vm.SaveProjectCommand.ExecuteAsync(null); Tasks.Add(task); Retain(); await task; Retain(); }
        internal async Task Check() { Retain(); var task = Vm.CheckSavedCreateCommand.ExecuteAsync(null); Tasks.Add(task); Retain(); await task; Retain(); }
        internal void Accept(Exception? error)
        { if (error is null) return; _accepted.Add(error); if (error is AggregateException all) foreach (var inner in all.InnerExceptions) Accept(inner); }
        internal async Task Finish(Exception? first)
        {
            Retain(); Store.Release(); var failures = new PresentationCleanup(first); var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            async Task Join(Task? actual)
            {
                if (actual is null || !joined.Add(actual)) return;
                try { await actual; } catch (Exception error) { if (!_accepted.Contains(error)) failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
            }
            foreach (var actual in Tasks) await Join(actual);
            foreach (var save in _saves)
            {
                await Join(save.ActualFullTask); await Join(save.ActionTask); await Join(save.ActualServiceTask); await Join(save.OriginalServiceTask);
                await Join(save.PostSaveReadTask); await Join(save.PostSaveReadWorkerTask); await Join(save.OriginalPostSaveReadTask);
            }
            foreach (var check in _checks) { await Join(check.ActualFullTask); await Join(check.WorkerTask); await Join(check.OriginalReadTask); }
            await Join(Vm.CheckSavedCreateCommand.ExecutionTask); await Join(Vm.CreateNewAfterCheckCommand.ExecutionTask);
            failures.Attempt(Vm.Dispose); failures.ThrowIfFailed();
        }
    }
    private sealed class Store : ILocalWorkspaceService
    {
        internal LocalProjectDto Parent { get; } = new(Guid.NewGuid(), "Existing parent", "Description", DateTime.UtcNow, DateTime.UtcNow);
        internal List<LocalProjectDto> Projects { get; } = []; internal List<WorkspaceEntryDto> Entries { get; } = [];
        internal Exception? Error { get; set; } internal Exception? ReadError { get; set; }
        internal bool HideRows { get; set; } internal bool HoldRead { get; set; }
        internal int Saves { get; private set; } internal Guid? LastId { get; private set; }
        internal TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default)
        {
            Saves++; LastId = id; var row = new LocalProjectDto(id ?? Guid.NewGuid(), title.Trim(), description.Trim(), DateTime.UtcNow, DateTime.UtcNow);
            var i = Projects.FindIndex(old => old.Id == row.Id); if (i < 0) Projects.Add(row); else Projects[i] = row;
            return Error is { } error ? Task.FromException<LocalProjectDto>(error) : Task.FromResult(row);
        }
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool completed, CancellationToken ct = default)
        {
            Saves++; LastId = id; var row = new WorkspaceEntryDto(id ?? Guid.NewGuid(), projectId, kind, title.Trim(), body.Trim(), completed, DateTime.UtcNow, DateTime.UtcNow);
            var i = Entries.FindIndex(old => old.Id == row.Id); if (i < 0) Entries.Add(row); else Entries[i] = row;
            return Error is { } error ? Task.FromException<WorkspaceEntryDto>(error) : Task.FromResult(row);
        }
        public async Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default)
        {
            if (HoldRead) { ReadStarted.TrySetResult(); await _release.Task; }
            if (ReadError is { } error) ExceptionDispatchInfo.Capture(error).Throw();
            return Saves == 0 ? [Parent] : HideRows ? [] : Projects.ToArray();
        }
        public async Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid id, CancellationToken ct = default)
        {
            if (HoldRead) { ReadStarted.TrySetResult(); await _release.Task; }
            if (ReadError is { } error) ExceptionDispatchInfo.Capture(error).Throw(); return HideRows ? [] : Entries.ToArray();
        }
        internal void Release() => _release.TrySetResult();
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid id, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalAttachmentDto>>([]);
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid id, string name, string type, Stream input, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid id, Stream output, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
    }
    private sealed class NoFiles : ILocalAttachmentFiles
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string name, Stream content, CancellationToken ct = default) => throw new NotSupportedException();
    }
}

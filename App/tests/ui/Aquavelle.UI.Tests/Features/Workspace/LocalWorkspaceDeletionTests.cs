// SPDX-License-Identifier: MPL-2.0
using System.Collections.Specialized;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.UI.Features.Workspace;
using Innvt.Framework.Core.Recovery;
using Aquavelle.UI.Recovery;
using Aquavelle.UI.Localization;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using System.Windows.Input;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Workspace;

/// <summary>Public commands, synthetic managed service Tasks and real view bindings; no production database/keychain/device/app activation.</summary>
public sealed class LocalWorkspaceDeletionTests
{
    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task CurrentConfirmationDeletesOnlyItsOriginalTargetAndRetainsActualTasks(int kind)
    {
        using var h = await Host.OpenAsync(); h.Request(kind, false);
        var command = h.Confirm(kind); await command;
        var work = Assert.IsType<LocalWorkspaceViewModel.LocalDeleteOperation>(h.Vm.LastDeleteOperation);
        Assert.Same(command, work.AdmissionTask); Assert.Same(command, work.ActualFullTask);
        Assert.Same(h.Service, work.OriginalService); Assert.Equal(h.Target(kind, false), work.TargetId);
        Assert.Same(h.Service.LastDeleteTask, work.UnderlyingServiceTask); Assert.True(work.WorkerTask!.IsCompletedSuccessfully);
        Assert.True(work.ServiceEntered); Assert.True(work.ReturnObserved); Assert.Null(work.FirstFailure);
        Assert.Equal((kind, h.Target(kind, false)), Assert.Single(h.Service.Deletes));
        Assert.False(h.IsOpen(kind)); Assert.False(h.Vm.IsBusy); Assert.Contains("deleted", h.Vm.Message);
        Assert.DoesNotContain(h.Target(kind, false), h.VisibleIds(kind)); Assert.Contains(h.Target(kind, true), h.VisibleIds(kind));
    }

    [AvaloniaTheory]
    [InlineData(0, false, false)] [InlineData(1, false, false)] [InlineData(2, false, false)]
    [InlineData(0, true, false)] [InlineData(1, true, false)] [InlineData(2, true, false)]
    [InlineData(0, false, true)] [InlineData(1, false, true)] [InlineData(2, false, true)]
    [InlineData(0, true, true)] [InlineData(1, true, true)] [InlineData(2, true, true)]
    public async Task BusyCallbackReplacementOrCancelRefusesOriginalWithoutBorrowingB(int kind, bool changing, bool cancel)
    {
        using var h = await Host.OpenAsync(); h.Request(kind, false); var fired = false;
        void Act(string? property)
        {
            if (property != nameof(h.Vm.IsBusy) || fired || h.Vm.IsBusy == changing) return;
            fired = true; var work = h.Vm.LastDeleteOperation!;
            Assert.NotNull(work.ActualFullTask); Assert.NotNull(work.AdmissionTask); Assert.False(work.ActualFullTask!.IsCompleted);
            if (cancel) h.Cancel(kind); else h.Request(kind, true);
        }
        if (changing) h.Vm.PropertyChanging += (_, args) => Act(args.PropertyName);
        else h.Vm.PropertyChanged += (_, args) => Act(args.PropertyName);
        var actual = h.Confirm(kind); await actual;
        Assert.True(fired); Assert.Empty(h.Service.Deletes); Assert.False(h.Vm.LastDeleteOperation!.ServiceEntered);
        Assert.Null(h.Vm.LastDeleteOperation.WorkerTask); Assert.False(h.Vm.IsBusy); Assert.Equal(!cancel, h.IsOpen(kind));
        if (!cancel) { await h.Confirm(kind); Assert.Equal(h.Target(kind, true), Assert.Single(h.Service.Deletes).Id); }
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task SameTargetNewIntentDuringOpeningDoesNotResurrectOriginal(int kind)
    {
        using var h = await Host.OpenAsync(); h.Request(kind, false); var fired = false;
        h.Vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(h.Vm.IsBusy) || !h.Vm.IsBusy || fired) return;
            fired = true; h.Request(kind, true); h.Cancel(kind); h.Request(kind, false);
        };
        await h.Confirm(kind); var original = h.Vm.LastDeleteOperation!;
        Assert.True(fired); Assert.Empty(h.Service.Deletes); Assert.False(original.ServiceEntered); Assert.True(h.IsOpen(kind));
        await h.Confirm(kind); Assert.NotSame(original, h.Vm.LastDeleteOperation);
        Assert.Equal(h.Target(kind, false), Assert.Single(h.Service.Deletes).Id);
    }

    [AvaloniaTheory]
    [InlineData(0, false)] [InlineData(1, false)] [InlineData(2, false)]
    [InlineData(0, true)] [InlineData(1, true)] [InlineData(2, true)]
    public async Task SelectionOnlyBOrABADoesNotRedirectIntactOriginalIntent(int kind, bool aba)
    {
        using var h = await Host.OpenAsync(); h.Request(kind, false); var fired = false;
        h.Vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(h.Vm.IsBusy) || !h.Vm.IsBusy || fired) return;
            fired = true; h.Choose(kind, true); if (aba) h.Choose(kind, false);
        };
        await h.Confirm(kind); Assert.Equal(h.Target(kind, false), Assert.Single(h.Service.Deletes).Id);
        Assert.True(h.Vm.LastDeleteOperation!.ReturnObserved); Assert.False(h.IsOpen(kind));
        if (!aba) Assert.Equal(h.Target(kind, true), h.Choice(kind));
    }

    [AvaloniaTheory]
    [InlineData(1)] [InlineData(2)]
    public async Task RealBoundListBoxKeepsSurvivingBWhenOnlyDeletedAIsRemoved(int kind)
    {
        using var h = await Host.OpenAsync(); h.Request(kind, false);
        var list = new ListBox { ItemsSource = kind == 1 ? h.Vm.Entries : h.Vm.Attachments };
        using var binding = list.Bind(ListBox.SelectedItemProperty,
            new Binding(kind == 1 ? nameof(h.Vm.EntryChoice) : nameof(h.Vm.AttachmentChoice)) { Source = h.Vm, Mode = BindingMode.TwoWay });
        h.Choose(kind, true); var selected = list.SelectedItem; Assert.NotNull(selected);
        await h.Confirm(kind);
        Assert.Equal(h.Target(kind, false), Assert.Single(h.Service.Deletes).Id);
        Assert.Same(selected, list.SelectedItem); Assert.Equal(h.Target(kind, true), h.Choice(kind));
        Assert.Single(kind == 1 ? h.Vm.Entries.Cast<object>() : h.Vm.Attachments.Cast<object>());
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task DuplicateSameTurnAndPendingCommandsCannotReplaceOriginalCoreOrServiceReceiver(int kind)
    {
        using var h = await Host.OpenAsync(); h.Service.HoldDelete = true; h.Request(kind, false);
        var original = h.Confirm(kind); var work = h.Vm.LastDeleteOperation!;
        var duplicate = h.Confirm(kind); Exception? first = null;
        try
        {
            Assert.Same(work, h.Vm.LastDeleteOperation); Assert.Same(original, work.ActualFullTask); await duplicate;
            await Wait(h.Service.DeleteEntered.Task); Assert.False(original.IsCompleted);
            await h.Confirm(kind); Assert.Same(work, h.Vm.LastDeleteOperation); Assert.Single(h.Service.Deletes);
            h.ReleaseAll(); await original; Assert.True(work.ReturnObserved);
        }
        catch (Exception error) { first = error; }
        finally { h.ReleaseAll(); var failures = new PresentationCleanup(first); await Join(original, failures, first); await Join(duplicate, failures, first); failures.ThrowIfFailed(); }
    }

    [AvaloniaTheory]
    [InlineData(0, 0)] [InlineData(1, 0)] [InlineData(2, 0)]
    [InlineData(0, 1)] [InlineData(1, 1)] [InlineData(2, 1)]
    [InlineData(0, 2)] [InlineData(1, 2)] [InlineData(2, 2)]
    public async Task EnteredAKnownReturnDoesNotClearNewIntentRawOrOwnerContext(int kind, int later)
    {
        using var h = await Host.OpenAsync(); h.Service.HoldDelete = true; h.Request(kind, false);
        var actual = h.Confirm(kind); var work = h.Vm.LastDeleteOperation!; Exception? first = null;
        try
        {
            await Wait(h.Service.DeleteEntered.Task);
            if (later == 0) h.Request(kind, true);
            else if (later == 1) h.Vm.EntryBody = "Later raw C";
            else { h.Vm.NewEntryCommand.Execute(null); h.Vm.EntryTitle = "New owner C"; }
            var raw = InputStamp(h.Vm); h.Vm.Message = "Newer local workflow";
            h.ReleaseAll(); await actual;
            Assert.True(work.ReturnObserved); Assert.Same(h.Service.LastDeleteTask, work.UnderlyingServiceTask);
            Assert.Same(raw, InputStamp(h.Vm)); Assert.Equal("Newer local workflow", h.Vm.Message);
            Assert.Equal(h.Target(kind, false), Assert.Single(h.Service.Deletes).Id); Assert.False(h.Vm.IsBusy);
            if (later == 0) Assert.True(h.IsOpen(kind));
            if (later == 1) Assert.Equal("Later raw C", h.Vm.EntryBody);
            if (later == 2) Assert.Equal("New owner C", h.Vm.EntryTitle);
        }
        catch (Exception error) { first = error; }
        finally { h.ReleaseAll(); var failures = new PresentationCleanup(first); await Join(actual, failures, first); failures.ThrowIfFailed(); }
    }

    [AvaloniaTheory]
    [InlineData(0, false)] [InlineData(1, false)] [InlineData(2, false)]
    [InlineData(0, true)] [InlineData(1, true)] [InlineData(2, true)]
    public async Task ReturnedRowOrScalarCallbackCannotContinueIntoNewB(int kind, bool scalar)
    {
        using var h = await Host.OpenAsync(); h.Request(kind, false); var fired = false;
        void Replace() { if (fired) return; fired = true; h.Request(kind, true); h.Vm.EntryBody = "New raw B"; h.Vm.Message = "New B status"; }
        var property = kind == 0 ? nameof(h.Vm.CurrentProject) : kind == 1 ? nameof(h.Vm.EntryTitle) : nameof(h.Vm.AttachmentChoice);
        if (scalar) h.Vm.PropertyChanging += (_, args) => { if (args.PropertyName == property) Replace(); };
        else
        {
            NotifyCollectionChangedEventHandler change = (_, _) => Replace();
            if (kind == 0) h.Vm.Projects.CollectionChanged += change;
            else if (kind == 1) h.Vm.Entries.CollectionChanged += change;
            else h.Vm.Attachments.CollectionChanged += change;
        }
        await h.Confirm(kind); var work = h.Vm.LastDeleteOperation!;
        Assert.True(fired); Assert.True(work.ReturnObserved); Assert.Single(h.Service.Deletes);
        Assert.True(h.IsOpen(kind)); Assert.Equal("New raw B", h.Vm.EntryBody); Assert.Equal("New B status", h.Vm.Message);
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task CompletionMessageChangingKeepsNewConfirmationAndMessage(int kind)
    {
        using var h = await Host.OpenAsync(); h.Request(kind, false); var fired = false;
        h.Vm.PropertyChanging += (_, args) =>
        {
            if (args.PropertyName != nameof(h.Vm.Message) || fired) return;
            fired = true; h.Request(kind, true); h.Vm.Message = "New explicit status";
        };
        await h.Confirm(kind);
        Assert.True(fired); Assert.True(h.Vm.LastDeleteOperation!.ReturnObserved); Assert.True(h.IsOpen(kind));
        Assert.Equal("New explicit status", h.Vm.Message); Assert.Single(h.Service.Deletes);
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task CancelAndOpeningNotificationsCannotHideReplacementOrCreateGhostConfirmation(int kind)
    {
        using var h = await Host.OpenAsync(); h.Request(kind, false); var fired = false;
        h.Vm.PropertyChanging += (_, args) =>
        {
            if (args.PropertyName != h.OpenProperty(kind) || fired) return;
            fired = true; h.Request(kind, true);
        };
        h.Cancel(kind); Assert.True(fired); Assert.True(h.IsOpen(kind));
        await h.Confirm(kind); Assert.Equal(h.Target(kind, true), Assert.Single(h.Service.Deletes).Id);
        using var second = await Host.OpenAsync(); var cancelled = false;
        second.Vm.PropertyChanging += (_, args) =>
        { if (args.PropertyName == second.OpenProperty(kind) && !cancelled) { cancelled = true; second.Cancel(kind); } };
        second.Request(kind, false); Assert.True(cancelled); Assert.False(second.IsOpen(kind));
        await second.Confirm(kind); Assert.Empty(second.Service.Deletes);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task OpeningObserverFailureKeepsActualCoreAndReleasesBusyBeforeAnyDelete(bool changing)
    {
        using var h = await Host.OpenAsync(); h.Request(1, false); var original = new IOException("original opening observer"); var fired = false;
        void Fail(string? property)
        {
            if (property != nameof(h.Vm.IsBusy) || fired || h.Vm.IsBusy == changing) return;
            fired = true; Assert.NotNull(h.Vm.LastDeleteOperation!.ActualFullTask); Assert.NotNull(h.Vm.LastDeleteOperation.AdmissionTask); throw original;
        }
        if (changing) h.Vm.PropertyChanging += (_, args) => Fail(args.PropertyName);
        else h.Vm.PropertyChanged += (_, args) => Fail(args.PropertyName);
        var actual = h.Confirm(1); await actual;
        var work = h.Vm.LastDeleteOperation!;
        Assert.True(actual.IsCompletedSuccessfully); Assert.Same(original, work.OutcomeFailure);
        Assert.Same(actual, work.ActualFullTask); Assert.Same(original, work.FirstFailure);
        Assert.False(work.ServiceEntered); Assert.Null(work.WorkerTask); Assert.Empty(h.Service.Deletes); Assert.False(h.Vm.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ServiceFirstStaysAheadOfMandatoryCleanupEvenWithNestedAggregate(bool nestedBody)
    {
        using var h = await Host.OpenAsync(); h.Request(1, false);
        var a = new IOException("body A"); var b = new IOException("body B");
        Exception original = nestedBody ? new AggregateException(a, b) : a;
        var cleanup = new IOException("release Changing"); h.Service.DeleteFailure = original;
        h.Vm.PropertyChanging += (_, args) => { if (args.PropertyName == nameof(h.Vm.IsBusy) && h.Vm.IsBusy) throw cleanup; };
        var actual = h.Confirm(1); await actual; var work = h.Vm.LastDeleteOperation!;
        Assert.True(actual.IsCompletedSuccessfully); var carrier = Assert.IsType<AggregateException>(work.OutcomeFailure);
        Assert.Collection(carrier.InnerExceptions, error => Assert.Same(original, error), error => Assert.Same(cleanup, error));
        Assert.Same(original, await Assert.ThrowsAnyAsync<Exception>(() => work.WorkerTask!));
        Assert.Same(original, await Assert.ThrowsAnyAsync<Exception>(() => work.UnderlyingServiceTask!));
        Assert.Same(original, work.FirstFailure); Assert.Same(cleanup, work.BusyCleanupFailure);
        Assert.False(work.ReturnObserved); Assert.False(h.Vm.IsBusy); Assert.Single(h.Service.Deletes);
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task KnownDeletePresentationFailureRetainsSuccessFactAndRawFirstWithoutResend(int kind)
    {
        using var h = await Host.OpenAsync(); h.Request(kind, false); var original = new IOException("known delete display"); var fired = false;
        h.Vm.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(h.Vm.Message) && !fired) { fired = true; throw original; } };
        var actual = h.Confirm(kind); await actual;
        var work = h.Vm.LastDeleteOperation!; Assert.True(actual.IsCompletedSuccessfully); Assert.Same(original, work.OutcomeFailure);
        Assert.Same(original, work.FirstFailure); Assert.Same(original, work.PresentationFailure);
        Assert.True(work.ReturnObserved); Assert.True(work.WorkerTask!.IsCompletedSuccessfully); Assert.Single(h.Service.Deletes);
        Assert.Contains("deleted", h.Vm.Message); Assert.Contains("finish displaying", h.Vm.Message); Assert.False(h.Vm.IsBusy);
    }

    [AvaloniaFact]
    public async Task FalseChangingFailureReleasesActualOwnerAndAllowsNextExplicitConfirmation()
    {
        using var h = await Host.OpenAsync(); h.Request(2, false); var original = new IOException("release Changing"); var fired = false;
        h.Vm.PropertyChanging += (_, args) => { if (args.PropertyName == nameof(h.Vm.IsBusy) && h.Vm.IsBusy && !fired) { fired = true; throw original; } };
        var actual = h.Confirm(2); await actual;
        var work = h.Vm.LastDeleteOperation!; Assert.True(actual.IsCompletedSuccessfully); Assert.Same(original, work.OutcomeFailure);
        Assert.True(work.ReturnObserved); Assert.Same(original, work.BusyCleanupFailure); Assert.False(h.Vm.IsBusy);
        h.Request(2, true); await h.Confirm(2); Assert.Equal(2, h.Service.Deletes.Count);
        Assert.Equal(h.Target(2, true), h.Service.Deletes[1].Id);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task NewerRealRefreshOwnsBusyAfterOpeningOrRetirementCallback(bool opening)
    {
        using var h = await Host.OpenAsync(); h.Service.HoldRefresh = true; h.Request(1, false);
        Task? newer = null; var fired = false;
        void Refresh(string? property)
        {
            if (property != nameof(h.Vm.IsBusy) || fired) return;
            if (h.Vm.IsBusy) return;
            fired = true; newer = h.Vm.RefreshCommand.ExecuteAsync(null);
        }
        if (opening) h.Vm.PropertyChanging += (_, args) => Refresh(args.PropertyName);
        else h.Vm.PropertyChanged += (_, args) => Refresh(args.PropertyName);
        var actual = h.Confirm(1); Exception? first = null;
        try
        {
            await Wait(h.Service.RefreshEntered.Task);
            await actual.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(fired); Assert.NotNull(newer); Assert.False(newer!.IsCompleted); Assert.True(h.Vm.IsBusy);
            Assert.Equal(opening ? 0 : 1, h.Service.Deletes.Count);
            h.ReleaseAll(); await newer; Assert.False(h.Vm.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { h.ReleaseAll(); var failures = new PresentationCleanup(first); await Join(actual, failures, first); await Join(newer, failures, first); failures.ThrowIfFailed(); }
    }

    [AvaloniaFact]
    public async Task StopJoinsExactPendingDeleteWhileRetiredLatestCacheIsDetached()
    {
        using var h = await Host.OpenAsync(); h.Service.HoldDelete = true; h.Request(1, false);
        var actual = h.Confirm(1); var work = h.Vm.LastDeleteOperation!; Task? stop = null; Exception? first = null;
        try
        {
            await Wait(h.Service.DeleteEntered.Task); var failures = new PresentationCleanup(); stop = h.Vm.BeginStop(failures); failures.ThrowIfFailed();
            Assert.Null(h.Vm.LastDeleteOperation); Assert.False(stop.IsCompleted); Assert.False(actual.IsCompleted);
            h.ReleaseAll(); await actual; await stop;
            Assert.True(work.ReturnObserved); Assert.Same(actual, work.ActualFullTask); Assert.Single(h.Service.Deletes);
        }
        catch (Exception error) { first = error; }
        finally { h.ReleaseAll(); var failures = new PresentationCleanup(first); await Join(actual, failures, first); await Join(stop, failures, first); failures.ThrowIfFailed(); }
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task OrdinaryICommandExecuteHandlesServiceDisplayAndCleanupFailuresWithoutFaultingPublicCore(int failureKind)
    {
        using var h = await Host.OpenAsync(); h.Request(1, false);
        var original = new IOException("ordinary command failure"); var fired = false;
        if (failureKind == 0) h.Service.DeleteFailure = original;
        else if (failureKind == 1)
            h.Vm.PropertyChanged += (_, args) =>
            { if (args.PropertyName == nameof(h.Vm.Message) && !fired) { fired = true; throw original; } };
        else
            h.Vm.PropertyChanging += (_, args) =>
            { if (args.PropertyName == nameof(h.Vm.IsBusy) && h.Vm.IsBusy && !fired) { fired = true; throw original; } };
        var command = h.Vm.ConfirmDeleteEntryCommand;
        Task? actual = null; LocalWorkspaceViewModel.LocalDeleteOperation? work = null; Exception? first = null;
        try
        {
            ((ICommand)command).Execute(null); // Same default public dispatch as the view's Button.Command.
            actual = Assert.IsAssignableFrom<Task>(command.ExecutionTask);
            work = Assert.IsType<LocalWorkspaceViewModel.LocalDeleteOperation>(h.Vm.LastDeleteOperation);
            await actual; await work.ActualFullTask!; await work.AdmissionTask!;
            if (failureKind == 0)
            {
                Assert.Same(original, await Assert.ThrowsAsync<IOException>(() => work.WorkerTask!));
                Assert.Same(original, await Assert.ThrowsAsync<IOException>(() => work.UnderlyingServiceTask!));
                Assert.False(work.ReturnObserved); Assert.Contains("refresh", h.Vm.Message);
            }
            else
            {
                await work.WorkerTask!; await work.UnderlyingServiceTask!;
                Assert.True(work.ReturnObserved); Assert.Contains("deleted", h.Vm.Message);
            }
            Dispatcher.UIThread.RunJobs();
            Assert.Same(actual, work.ActualFullTask); Assert.Same(actual, work.AdmissionTask);
            Assert.True(actual.IsCompletedSuccessfully); Assert.Same(original, work.FirstFailure); Assert.Same(original, work.OutcomeFailure);
            Assert.Equal(failureKind == 1 ? original : null, work.PresentationFailure);
            Assert.Equal(failureKind == 2 ? original : null, work.BusyCleanupFailure);
            Assert.Single(h.Service.Deletes); Assert.False(h.Vm.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally
        {
            h.ReleaseAll(); var failures = new PresentationCleanup(first);
            await Join(actual, failures, first); await Join(work?.ActualFullTask, failures, first); await Join(work?.AdmissionTask, failures, first);
            if (work is not null)
            {
                try { if (work.WorkerTask is { } worker) await worker; }
                catch (Exception error) { if (!ReferenceEquals(error, original) && !ReferenceEquals(error, first)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
                try { if (work.UnderlyingServiceTask is { } service) await service; }
                catch (Exception error) { if (!ReferenceEquals(error, original) && !ReferenceEquals(error, first)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            }
            failures.Attempt(() => Dispatcher.UIThread.RunJobs()); failures.ThrowIfFailed();
        }
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task ActualConfirmationViewKeepsRequestTimeNameAcrossSelectionReplacementAndCancel(int kind)
    {
        using var h = await Host.OpenAsync(); var view = new LocalWorkspaceView();
        Task? actual = null; Exception? first = null;
        try
        {
            view.DataContext = h.Vm;
            var text = Assert.IsType<TextBlock>(view.FindControl<TextBlock>(h.TargetNameNode(kind)));
            h.Request(kind, false); Dispatcher.UIThread.RunJobs();
            Assert.Equal(h.TargetName(kind, false), text.Text); Assert.Equal(Avalonia.Media.TextWrapping.Wrap, text.TextWrapping);
            Assert.True(Assert.IsType<StackPanel>(text.Parent).IsVisible);
            h.Choose(kind, true); Dispatcher.UIThread.RunJobs();
            Assert.Equal(h.TargetName(kind, false), text.Text); // B selection does not rename the still-original A confirmation.
            const string renamed = "The same original item, with its new name";
            h.RenameAndChooseOriginal(kind, renamed); Dispatcher.UIThread.RunJobs();
            Assert.Equal(h.TargetName(kind, false), text.Text); // Even a same-ID row replacement needs an actual new Request.
            h.RequestCurrent(kind); Dispatcher.UIThread.RunJobs(); Assert.Equal(renamed, text.Text);
            h.Cancel(kind); Dispatcher.UIThread.RunJobs(); Assert.Equal(string.Empty, text.Text); Assert.False(h.IsOpen(kind));
            h.Request(kind, true); Dispatcher.UIThread.RunJobs(); Assert.Equal(h.TargetName(kind, true), text.Text);
            actual = h.Confirm(kind); await actual; Dispatcher.UIThread.RunJobs();
            Assert.Equal(h.Target(kind, true), Assert.Single(h.Service.Deletes).Id);
            Assert.Equal(string.Empty, text.Text); Assert.False(h.IsOpen(kind));
        }
        catch (Exception error) { first = error; }
        finally
        {
            h.ReleaseAll(); var failures = new PresentationCleanup(first); await Join(actual, failures, first);
            failures.Attempt(() => view.DataContext = null); failures.ThrowIfFailed();
        }
    }

    [AvaloniaTheory]
    [InlineData(0, false)] [InlineData(1, false)] [InlineData(2, false)]
    [InlineData(0, true)] [InlineData(1, true)] [InlineData(2, true)]
    public async Task ActualBoundNameNotificationCannotResurrectOldRequestAfterNestedReplacementOrCancel(int kind, bool cancel)
    {
        using var h = await Host.OpenAsync(); var view = new LocalWorkspaceView();
        Exception? first = null; var fired = false;
        try
        {
            view.DataContext = h.Vm;
            var text = Assert.IsType<TextBlock>(view.FindControl<TextBlock>(h.TargetNameNode(kind)));
            h.Request(kind, false);
            h.Vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != h.TargetNameProperty(kind) || fired) return;
                fired = true; if (cancel) h.Cancel(kind); else h.Request(kind, true);
            };
            h.RenameAndChooseOriginal(kind, "Replacement A name"); h.RequestCurrent(kind); Dispatcher.UIThread.RunJobs();
            Assert.True(fired); Assert.Equal(!cancel, h.IsOpen(kind));
            Assert.Equal(cancel ? string.Empty : h.TargetName(kind, true), text.Text); Assert.Empty(h.Service.Deletes);
        }
        catch (Exception error) { first = error; }
        finally
        {
            h.ReleaseAll(); var failures = new PresentationCleanup(first);
            failures.Attempt(() => view.DataContext = null); failures.ThrowIfFailed();
        }
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task EqualNameFreshRequestStillRetiresOldDeleteWithoutInventingNameEvents(int kind)
    {
        using var h = await Host.OpenAsync(); var view = new LocalWorkspaceView();
        Task? original = null, current = null; Exception? first = null; var replaced = false; var nameEvents = 0;
        try
        {
            view.DataContext = h.Vm;
            var text = Assert.IsType<TextBlock>(view.FindControl<TextBlock>(h.TargetNameNode(kind)));
            h.Request(kind, false);
            h.Vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == h.TargetNameProperty(kind)) nameEvents++;
                if (args.PropertyName != nameof(h.Vm.IsBusy) || !h.Vm.IsBusy || replaced) return;
                replaced = true; h.RequestCurrent(kind); // New actual intent, same ID and same captured name.
            };
            original = h.Confirm(kind); await original; Dispatcher.UIThread.RunJobs();
            Assert.True(replaced); Assert.Empty(h.Service.Deletes); Assert.Equal(0, nameEvents);
            Assert.Equal(h.TargetName(kind, false), text.Text); Assert.True(h.IsOpen(kind));
            current = h.Confirm(kind); await current; Dispatcher.UIThread.RunJobs();
            Assert.Equal(h.Target(kind, false), Assert.Single(h.Service.Deletes).Id);
            Assert.Equal(1, nameEvents); Assert.Equal(string.Empty, text.Text); Assert.False(h.IsOpen(kind));
        }
        catch (Exception error) { first = error; }
        finally
        {
            h.ReleaseAll(); var failures = new PresentationCleanup(first);
            await Join(original, failures, first); await Join(current, failures, first);
            failures.Attempt(() => view.DataContext = null); failures.ThrowIfFailed();
        }
    }

    private static FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp InputStamp(LocalWorkspaceViewModel vm)
    {
        Assert.True(vm.FormRecovery.TryGetOwnedInputStamp(out var stamp)); return stamp!;
    }
    private static Task Wait(Task task) => task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    private static async Task Join(Task? task, PresentationCleanup failures, Exception? observed)
    {
        if (task is null) return;
        try { await task; }
        catch (Exception error) { if (!ReferenceEquals(error, observed)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
    }
    private sealed class Host : IDisposable
    {
        internal Store Service { get; } = new();
        internal LocalWorkspaceViewModel Vm { get; }
        private Host() => Vm = new(Service, new NoFiles());
        internal static async Task<Host> OpenAsync()
        {
            var h = new Host(); Task? refresh = null, open = null, edit = null;
            try
            {
                refresh = h.Vm.RefreshCommand.ExecuteAsync(null); await refresh;
                h.Vm.ProjectChoice = h.Service.ProjectA; open = h.Vm.OpenProjectCommand.ExecuteAsync(null); await open;
                h.Vm.EntryChoice = h.Service.EntryA; edit = h.Vm.EditEntryCommand.ExecuteAsync(null); await edit;
                h.Vm.AttachmentChoice = h.Service.AttachmentA; Assert.False(h.Vm.HasProjectDraft); Assert.False(h.Vm.HasEntryDraft); return h;
            }
            catch (Exception first)
            {
                var failures = new PresentationCleanup(first);
                failures.Attempt(h.Service.ReleaseDelete); failures.Attempt(h.Service.ReleaseRefresh);
                await Join(refresh, failures, first); await Join(open, failures, first); await Join(edit, failures, first);
                failures.Attempt(h.Dispose); failures.ThrowIfFailed(); throw;
            }
        }
        internal Guid Target(int kind, bool b) => kind switch { 0 => (b ? Service.ProjectB : Service.ProjectA).Id,
            1 => (b ? Service.EntryB : Service.EntryA).Id, _ => (b ? Service.AttachmentB : Service.AttachmentA).Id };
        internal void Choose(int kind, bool b)
        { if (kind == 0) Vm.ProjectChoice = b ? Service.ProjectB : Service.ProjectA; else if (kind == 1) Vm.EntryChoice = b ? Service.EntryB : Service.EntryA; else Vm.AttachmentChoice = b ? Service.AttachmentB : Service.AttachmentA; }
        internal Guid? Choice(int kind) => kind switch { 0 => Vm.ProjectChoice?.Id, 1 => Vm.EntryChoice?.Id, _ => Vm.AttachmentChoice?.Id };
        internal void Request(int kind, bool b)
        { Choose(kind, b); if (kind == 0) Vm.RequestDeleteProjectCommand.Execute(null); else if (kind == 1) Vm.RequestDeleteEntryCommand.Execute(null); else Vm.RequestDeleteAttachmentCommand.Execute(null); }
        internal string TargetName(int kind, bool b) => kind switch
        { 0 => (b ? Service.ProjectB : Service.ProjectA).Title, 1 => (b ? Service.EntryB : Service.EntryA).Title, _ => (b ? Service.AttachmentB : Service.AttachmentA).FileName };
        internal string TargetNameNode(int kind) => kind switch
        { 0 => "ProjectDeleteTargetNameText", 1 => "EntryDeleteTargetNameText", _ => "AttachmentDeleteTargetNameText" };
        internal string TargetNameProperty(int kind) => kind switch
        { 0 => nameof(Vm.ProjectDeleteTargetName), 1 => nameof(Vm.EntryDeleteTargetName), _ => nameof(Vm.AttachmentDeleteTargetName) };
        internal void RequestCurrent(int kind)
        { if (kind == 0) Vm.RequestDeleteProjectCommand.Execute(null); else if (kind == 1) Vm.RequestDeleteEntryCommand.Execute(null); else Vm.RequestDeleteAttachmentCommand.Execute(null); }
        internal void RenameAndChooseOriginal(int kind, string name)
        {
            if (kind == 0)
            { var row = Service.ProjectA with { Title = name }; Vm.Projects[Vm.Projects.IndexOf(Service.ProjectA)] = row; Vm.ProjectChoice = row; }
            else if (kind == 1)
            { var row = Service.EntryA with { Title = name }; Vm.Entries[Vm.Entries.IndexOf(Service.EntryA)] = row; Vm.EntryChoice = row; }
            else
            { var row = Service.AttachmentA with { FileName = name }; Vm.Attachments[Vm.Attachments.IndexOf(Service.AttachmentA)] = row; Vm.AttachmentChoice = row; }
        }
        internal void Cancel(int kind)
        { if (kind == 0) Vm.CancelDeleteProjectCommand.Execute(null); else if (kind == 1) Vm.CancelDeleteCommand.Execute(null); else Vm.CancelDeleteAttachmentCommand.Execute(null); }
        internal Task Confirm(int kind) => kind switch { 0 => Vm.ConfirmDeleteProjectCommand.ExecuteAsync(null), 1 => Vm.ConfirmDeleteEntryCommand.ExecuteAsync(null), _ => Vm.ConfirmDeleteAttachmentCommand.ExecuteAsync(null) };
        internal bool IsOpen(int kind) => kind switch { 0 => Vm.IsProjectDeleteOpen, 1 => Vm.IsDeleteConfirmationOpen, _ => Vm.IsAttachmentDeleteOpen };
        internal string OpenProperty(int kind) => kind switch { 0 => nameof(Vm.IsProjectDeleteOpen), 1 => nameof(Vm.IsDeleteConfirmationOpen), _ => nameof(Vm.IsAttachmentDeleteOpen) };
        internal IEnumerable<Guid> VisibleIds(int kind) => kind switch { 0 => Vm.Projects.Select(x => x.Id), 1 => Vm.Entries.Select(x => x.Id), _ => Vm.Attachments.Select(x => x.Id) };
        internal void ReleaseAll() { Service.ReleaseDelete(); Service.ReleaseRefresh(); }
        public void Dispose() => Vm.Dispose();
    }
    private sealed class Store : ILocalWorkspaceService
    {
        internal LocalProjectDto ProjectA { get; } = new(Guid.NewGuid(), "Project A", "", DateTime.UnixEpoch, DateTime.UnixEpoch);
        internal LocalProjectDto ProjectB { get; } = new(Guid.NewGuid(), "Project B", "", DateTime.UnixEpoch, DateTime.UnixEpoch);
        internal WorkspaceEntryDto EntryA { get; }
        internal WorkspaceEntryDto EntryB { get; }
        internal LocalAttachmentDto AttachmentA { get; }
        internal LocalAttachmentDto AttachmentB { get; }
        private readonly List<LocalProjectDto> _projects;
        private readonly List<WorkspaceEntryDto> _entries;
        private readonly List<LocalAttachmentDto> _attachments;
        internal Store()
        {
            EntryA = new(Guid.NewGuid(), ProjectA.Id, WorkspaceEntryKind.Note, "Entry A", "Body A", false, DateTime.UnixEpoch, DateTime.UnixEpoch);
            EntryB = new(Guid.NewGuid(), ProjectA.Id, WorkspaceEntryKind.Note, "Entry B", "Body B", false, DateTime.UnixEpoch, DateTime.UnixEpoch);
            AttachmentA = new(Guid.NewGuid(), EntryA.Id, "A.txt", "text/plain", 4, DateTime.UnixEpoch);
            AttachmentB = new(Guid.NewGuid(), EntryA.Id, "B.txt", "text/plain", 4, DateTime.UnixEpoch);
            _projects = [ProjectA, ProjectB]; _entries = [EntryA, EntryB]; _attachments = [AttachmentA, AttachmentB];
        }
        internal bool HoldDelete { get; set; }
        internal bool HoldRefresh { get; set; }
        internal Exception? DeleteFailure { get; set; }
        internal List<(int Kind, Guid Id)> Deletes { get; } = [];
        internal TaskCompletionSource DeleteEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource RefreshEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _deleteReturn = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<IReadOnlyList<LocalProjectDto>> _refreshReturn = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task? LastDeleteTask { get; private set; }
        private Task Delete(int kind, Guid id)
        {
            Deletes.Add((kind, id)); DeleteEntered.TrySetResult();
            if (HoldDelete && Deletes.Count == 1) return LastDeleteTask = _deleteReturn.Task;
            if (DeleteFailure is { } failure) return LastDeleteTask = Task.FromException(failure);
            Remove(kind, id); return LastDeleteTask = Task.CompletedTask;
        }
        private void Remove(int kind, Guid id)
        { if (kind == 0) _projects.RemoveAll(x => x.Id == id); else if (kind == 1) _entries.RemoveAll(x => x.Id == id); else _attachments.RemoveAll(x => x.Id == id); }
        internal void ReleaseDelete()
        { if (_deleteReturn.Task.IsCompleted) return; if (Deletes.Count > 0) Remove(Deletes[0].Kind, Deletes[0].Id); _deleteReturn.TrySetResult(); }
        internal void ReleaseRefresh() => _refreshReturn.TrySetResult(_projects.ToArray());
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default)
        { if (!HoldRefresh) return Task.FromResult<IReadOnlyList<LocalProjectDto>>(_projects.ToArray()); RefreshEntered.TrySetResult(); return _refreshReturn.Task; }
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>(_entries.Where(x => x.ProjectId == projectId).ToArray());
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalAttachmentDto>>(_attachments.Where(x => x.EntryId == entryId).ToArray());
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => Delete(0, id);
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => Delete(1, id);
        public Task DeleteAttachmentAsync(Guid id, CancellationToken ct = default) => Delete(2, id);
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default) => throw new NotSupportedException("Deletion fixture must not save.");
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool completed, CancellationToken ct = default) => throw new NotSupportedException("Deletion fixture must not save.");
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string name, string type, Stream stream, CancellationToken ct = default) => throw new NotSupportedException("No picker/upload belongs to delete.");
        public Task CopyAttachmentAsync(Guid id, Stream stream, CancellationToken ct = default) => throw new NotSupportedException("No export belongs to delete.");
    }
    private sealed class NoFiles : ILocalAttachmentFiles
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => throw new NotSupportedException("No picker belongs to delete.");
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string name, Stream stream, CancellationToken ct = default) => throw new NotSupportedException("No export belongs to delete.");
    }
}

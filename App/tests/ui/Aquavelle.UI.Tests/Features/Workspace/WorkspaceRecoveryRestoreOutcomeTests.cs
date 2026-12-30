// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Localization;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Workspace;

/// <summary>Public-command source cases for normally returned restore outcomes; no database/native execution proof.</summary>
public sealed class WorkspaceRecoveryRestoreOutcomeTests
{
    [Theory]
    [InlineData(nameof(WorkspaceRecoveryViewModel.HasPreview), false)]
    [InlineData(nameof(WorkspaceRecoveryViewModel.HasPreview), true)]
    [InlineData(nameof(WorkspaceRecoveryViewModel.Message), false)]
    [InlineData(nameof(WorkspaceRecoveryViewModel.Message), true)]
    public async Task ReturnedRestoreSurvivesChangingOrChangedFailureAndStillRequestsRefresh(string property, bool failChanged)
    {
        var original = new RecoveryOperations();
        using var recovery = await PreviewAsync(original);
        var previousMessage = recovery.Message;
        var first = new IOException("Restore presentation observer failed");
        var changing = new List<string>(); var changed = new List<string>(); var refreshes = 0;
        PropertyChangingEventHandler before = (_, args) =>
        {
            if (args.PropertyName is not (nameof(recovery.HasPreview) or nameof(recovery.Message))) return;
            changing.Add(args.PropertyName!);
            Assert.Same(original.Result, recovery.LastReturnedRestoreResult);
            if (args.PropertyName == nameof(recovery.HasPreview)) Assert.True(recovery.HasPreview);
            if (args.PropertyName == nameof(recovery.Message)) Assert.Equal(previousMessage, recovery.Message);
            if (!failChanged && args.PropertyName == property) throw first;
        };
        PropertyChangedEventHandler after = (_, args) =>
        {
            if (args.PropertyName is not (nameof(recovery.HasPreview) or nameof(recovery.Message))) return;
            changed.Add(args.PropertyName!);
            Assert.Same(original.Result, recovery.LastReturnedRestoreResult);
            Assert.False(recovery.HasPreview);
            if (args.PropertyName == nameof(recovery.Message)) Assert.Equal(Summary(original.Result), recovery.Message);
            if (failChanged && args.PropertyName == property) throw first;
        };
        EventHandler refreshed = (_, _) =>
        {
            refreshes++;
            Assert.False(recovery.HasPreview); Assert.Equal(Summary(original.Result), recovery.Message);
        };
        recovery.PropertyChanging += before; recovery.PropertyChanged += after; recovery.Restored += refreshed;
        try
        {
            await recovery.RestoreCommand.ExecuteAsync(null);
            Assert.Equal(new[] { nameof(recovery.HasPreview), nameof(recovery.Message) }, changing);
            Assert.Equal(new[] { nameof(recovery.HasPreview), nameof(recovery.Message) }, changed);
            Assert.Same(first, recovery.OperationFailure); Assert.Same(original.Result, recovery.LastReturnedRestoreResult);
            Assert.Equal(Summary(original.Result), recovery.Message); Assert.False(recovery.IsBusy); Assert.False(recovery.HasPreview);
            Assert.Equal(1, refreshes); Assert.Equal(1, original.Restores);
            Assert.Same(original.Preview, original.ReceivedPreview); Assert.True(original.ReceivedPreferences);
            await recovery.RestoreCommand.ExecuteAsync(null);
            Assert.Equal(1, original.Restores); Assert.Equal(1, refreshes); Assert.Equal(0, original.Exports); Assert.Equal(0, original.Saves);
        }
        finally { recovery.PropertyChanging -= before; recovery.PropertyChanged -= after; recovery.Restored -= refreshed; }
    }

    [Fact]
    public async Task EachOriginalRefreshHandlerIsAttemptedAndDiagnosticFailureDoesNotReplaceFirstPublicationFailure()
    {
        var original = new RecoveryOperations();
        using var recovery = await PreviewAsync(original);
        var first = new IOException("HasPreview observer failed");
        var second = new InvalidOperationException("First refresh observer failed");
        var diagnostic = new IOException("Diagnostic observer failed");
        var attempts = new List<string>();
        PropertyChangedEventHandler observer = (_, args) =>
        {
            if (args.PropertyName == nameof(recovery.HasPreview)) { attempts.Add("preview"); throw first; }
            if (args.PropertyName == nameof(recovery.Message)) attempts.Add("message");
        };
        EventHandler failing = (_, _) => { attempts.Add("first refresh"); throw second; };
        EventHandler mandatory = (_, _) => { attempts.Add("second refresh"); Assert.Same(original.Result, recovery.LastReturnedRestoreResult); };
        recovery.PropertyChanged += observer; recovery.Restored += failing; recovery.Restored += mandatory;
        recovery.OperationDiagnostic = _ => throw diagnostic;
        try
        {
            await recovery.RestoreCommand.ExecuteAsync(null);
            Assert.Equal(new[] { "preview", "message", "first refresh", "second refresh" }, attempts);
            var all = Assert.IsType<AggregateException>(recovery.OperationFailure);
            Assert.Equal(2, all.InnerExceptions.Count); Assert.Same(diagnostic, all.InnerExceptions[1]);
            var publication = Assert.IsType<AggregateException>(all.InnerExceptions[0]);
            Assert.Equal(2, publication.InnerExceptions.Count); Assert.Same(first, publication.InnerExceptions[0]); Assert.Same(second, publication.InnerExceptions[1]);
            Assert.Equal(Summary(original.Result), recovery.Message); Assert.False(recovery.HasPreview); Assert.False(recovery.IsBusy);
            Assert.Equal(1, original.Restores); Assert.Same(original.Result, recovery.LastReturnedRestoreResult);
        }
        finally { recovery.PropertyChanged -= observer; recovery.Restored -= failing; recovery.Restored -= mandatory; recovery.OperationDiagnostic = null; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BusyFinallyFailureCannotEraseTheKnownOutcomeOrLeaveBusyTrue(bool failChanged)
    {
        var original = new RecoveryOperations();
        using var recovery = await PreviewAsync(original);
        var first = new IOException("Busy completion observer failed");
        var changing = 0; var changed = 0; var refreshes = 0;
        PropertyChangingEventHandler before = (_, args) =>
        {
            if (args.PropertyName != nameof(recovery.IsBusy) || recovery.LastReturnedRestoreResult is null) return;
            changing++; Assert.True(recovery.IsBusy);
            if (!failChanged) throw first;
        };
        PropertyChangedEventHandler after = (_, args) =>
        {
            if (args.PropertyName != nameof(recovery.IsBusy) || recovery.LastReturnedRestoreResult is null) return;
            changed++; Assert.False(recovery.IsBusy);
            if (failChanged) throw first;
        };
        EventHandler refreshed = (_, _) => refreshes++;
        recovery.PropertyChanging += before; recovery.PropertyChanged += after; recovery.Restored += refreshed;
        try
        {
            await recovery.RestoreCommand.ExecuteAsync(null);
            Assert.Equal(1, changing); Assert.Equal(1, changed); Assert.Equal(1, refreshes);
            Assert.Same(first, recovery.OperationFailure); Assert.Same(original.Result, recovery.LastReturnedRestoreResult);
            Assert.False(recovery.IsBusy); Assert.False(recovery.HasPreview); Assert.Equal(Summary(original.Result), recovery.Message);
            Assert.Equal(1, original.Restores); Assert.Equal(0, original.Saves);
        }
        finally { recovery.PropertyChanging -= before; recovery.PropertyChanged -= after; recovery.Restored -= refreshed; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEarlierReturnedRestoreDoesNotSuppressALaterIndependentPreviewOrExportFailure(bool preview)
    {
        var original = new RecoveryOperations();
        using var recovery = await PreviewAsync(original);
        await recovery.RestoreCommand.ExecuteAsync(null);
        Assert.Same(original.Result, recovery.LastReturnedRestoreResult);
        var later = new IOException("A later independent operation failed");
        if (preview) original.PreviewFailure = later; else original.ExportFailure = later;
        recovery.Password = "another valid recovery password";
        if (preview) await recovery.PreviewCommand.ExecuteAsync(null); else await recovery.ExportCommand.ExecuteAsync(null);
        Assert.Equal(AppText.Get("ui.recovery.could.not.finish.check.the.destination.file.or.refresh"), recovery.Message);
        Assert.Same(original.Result, recovery.LastReturnedRestoreResult); Assert.False(recovery.IsBusy);
        Assert.Equal(1, original.Restores); Assert.Equal(preview ? 2 : 1, original.Previews);
        Assert.Equal(preview ? 0 : 1, original.Exports); Assert.Equal(0, original.Saves);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NormalReturnAfterOriginalStopRetainsResultWithoutLatePublicationAndSettlesOriginalTask(bool dispose)
    {
        var original = new RecoveryOperations { HoldRestore = true };
        var recovery = await PreviewAsync(original);
        var pending = recovery.RestoreCommand.ExecuteAsync(null);
        Task? stopping = null; Exception? first = null;
        var notifications = 0; var refreshes = 0; var failures = new PresentationCleanup();
        PropertyChangedEventHandler changed = (_, _) => notifications++;
        EventHandler restored = (_, _) => refreshes++;
        recovery.PropertyChanged += changed; recovery.Restored += restored;
        try
        {
            var token = await original.RestoreStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(pending.IsCompleted); Assert.Null(recovery.LastReturnedRestoreResult);
            if (dispose) recovery.Dispose(); else stopping = recovery.BeginStop(failures);
            var afterStopNotifications = notifications; var afterStopMessage = recovery.Message;
            Assert.True(token.IsCancellationRequested);
            original.ReleaseRestore.TrySetResult(original.Result);
            await pending;
            if (stopping is not null) await stopping;
            failures.ThrowIfFailed();
            Assert.Same(original.Result, recovery.LastReturnedRestoreResult); Assert.False(recovery.HasPreview);
            Assert.Equal(afterStopNotifications, notifications); Assert.Equal(afterStopMessage, recovery.Message); Assert.Equal(0, refreshes);
            await recovery.RestoreCommand.ExecuteAsync(null);
            Assert.Equal(1, original.Restores); Assert.Equal(0, original.Exports); Assert.Equal(0, original.Saves);
        }
        catch (Exception error) { first = error; }
        finally
        {
            recovery.PropertyChanged -= changed; recovery.Restored -= restored;
            original.ReleaseRestore.TrySetResult(original.Result);
            try { await pending; } catch (Exception error) { first ??= error; }
            if (stopping is not null) try { await stopping; } catch (Exception error) { first ??= error; }
            try { recovery.Dispose(); } catch (Exception error) { first ??= error; }
        }
        if (first is not null) ExceptionDispatchInfo.Capture(first).Throw();
    }

    [Fact]
    public async Task AServiceFaultWithoutNormalReturnDoesNotInventACommittedResultOrAutomaticReplay()
    {
        var original = new RecoveryOperations { RestoreFailure = new IOException("Service did not normally return") };
        using var recovery = await PreviewAsync(original);
        var refreshes = 0; recovery.Restored += (_, _) => refreshes++;
        await recovery.RestoreCommand.ExecuteAsync(null);
        Assert.Null(recovery.LastReturnedRestoreResult); Assert.Equal(0, refreshes); Assert.Equal(1, original.Restores);
        Assert.Equal(AppText.Get("ui.recovery.could.not.finish.check.the.destination.file.or.refresh"), recovery.Message);
        Assert.True(recovery.HasPreview); Assert.False(recovery.IsBusy);
        // A fault alone does not prove rollback; this test does not automatically repeat the restore.
    }

    [Fact]
    public async Task ANewOperationStartedByBusyChangedKeepsItsOwnBusyStateAndOriginalTask()
    {
        var original = new RecoveryOperations { HoldExport = true };
        var recovery = await PreviewAsync(original);
        recovery.Password = "a valid password for the later explicit export";
        Task? later = null; Task? restore = null; Exception? first = null; var entered = false;
        PropertyChangedEventHandler changed = (_, args) =>
        {
            if (args.PropertyName != nameof(recovery.IsBusy) || recovery.IsBusy || recovery.LastReturnedRestoreResult is null || entered) return;
            entered = true; later = recovery.ExportCommand.ExecuteAsync(null);
        };
        recovery.PropertyChanged += changed;
        try
        {
            restore = recovery.RestoreCommand.ExecuteAsync(null);
            await restore;
            await original.ExportStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(entered); Assert.NotNull(later); Assert.False(later.IsCompleted); Assert.True(recovery.IsBusy);
            Assert.Equal(1, original.Restores); Assert.Equal(1, original.Exports); Assert.Same(original.Result, recovery.LastReturnedRestoreResult);
            original.ReleaseExport.TrySetResult(true);
            await later;
            Assert.False(recovery.IsBusy); Assert.Equal(1, original.Saves);
        }
        catch (Exception error) { first = error; }
        finally
        {
            recovery.PropertyChanged -= changed;
            original.ReleaseExport.TrySetResult(true);
            if (restore is not null) try { await restore; } catch (Exception error) { first ??= error; }
            if (later is not null) try { await later; } catch (Exception error) { first ??= error; }
            try { recovery.Dispose(); } catch (Exception error) { first ??= error; }
        }
        if (first is not null) ExceptionDispatchInfo.Capture(first).Throw();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MessageChangingCanStopTheOriginalLifetimeWithoutALateSuccessStatusOrRefresh(bool dispose)
    {
        var original = new RecoveryOperations();
        var recovery = await PreviewAsync(original);
        var previousMessage = recovery.Message;
        var failures = new PresentationCleanup();
        Task? restore = null; Task? stopping = null; Exception? first = null;
        var changing = 0; var changed = 0; var refreshes = 0;
        PropertyChangingEventHandler before = (_, args) =>
        {
            if (args.PropertyName != nameof(recovery.Message)) return;
            changing++;
            Assert.Equal(previousMessage, recovery.Message);
            Assert.Same(original.Result, recovery.LastReturnedRestoreResult);
            Assert.False(recovery.HasPreview);
            if (dispose) recovery.Dispose(); else stopping = recovery.BeginStop(failures);
        };
        PropertyChangedEventHandler after = (_, args) =>
        {
            if (args.PropertyName == nameof(recovery.Message)) changed++;
        };
        EventHandler refreshed = (_, _) => refreshes++;
        recovery.PropertyChanging += before; recovery.PropertyChanged += after; recovery.Restored += refreshed;
        try
        {
            restore = recovery.RestoreCommand.ExecuteAsync(null);
            await restore;
            if (stopping is not null) await stopping;
            failures.ThrowIfFailed();
            Assert.Equal(1, changing); Assert.Equal(0, changed); Assert.Equal(0, refreshes);
            Assert.Equal(previousMessage, recovery.Message); Assert.False(recovery.HasPreview);
            Assert.Same(original.Result, recovery.LastReturnedRestoreResult);
            Assert.Null(recovery.LastReturnedRestorePublicationFailure); Assert.Null(recovery.OperationFailure);
            await recovery.RestoreCommand.ExecuteAsync(null);
            Assert.Equal(1, original.Restores); Assert.Equal(0, original.Exports); Assert.Equal(0, original.Saves);
        }
        catch (Exception error) { first = error; }
        finally
        {
            recovery.PropertyChanging -= before; recovery.PropertyChanged -= after; recovery.Restored -= refreshed;
            if (restore is not null) try { await restore; } catch (Exception error) { first ??= error; }
            if (stopping is not null) try { await stopping; } catch (Exception error) { first ??= error; }
            try { recovery.Dispose(); } catch (Exception error) { first ??= error; }
        }
        if (first is not null) ExceptionDispatchInfo.Capture(first).Throw();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletionAndBusyFailuresShareTheLatestResultWhileLifetimeFirstRemainsIntact(bool earlierFailure)
    {
        var original = new RecoveryOperations();
        using var recovery = await PreviewAsync(original);
        var earlier = new IOException("An earlier restore publication failed");
        if (earlierFailure)
        {
            PropertyChangedEventHandler oldObserver = (_, args) =>
            {
                if (args.PropertyName == nameof(recovery.HasPreview)) throw earlier;
            };
            recovery.PropertyChanged += oldObserver;
            try { await recovery.RestoreCommand.ExecuteAsync(null); }
            finally { recovery.PropertyChanged -= oldObserver; }
            Assert.Same(earlier, recovery.OperationFailure);
            Assert.Same(earlier, recovery.LastReturnedRestorePublicationFailure);
            recovery.Password = "a valid password for a later explicit preview";
            await recovery.PreviewCommand.ExecuteAsync(null);
            Assert.True(recovery.HasPreview);
        }
        var publication = new IOException("This restore publication failed");
        var busy = new InvalidOperationException("This restore Busy completion failed");
        var attempts = new List<string>(); var diagnosticErrors = new List<Exception>();
        PropertyChangedEventHandler changed = (_, args) =>
        {
            if (args.PropertyName == nameof(recovery.HasPreview))
            { attempts.Add("preview"); throw publication; }
            if (args.PropertyName == nameof(recovery.IsBusy) && !recovery.IsBusy)
            { attempts.Add("busy"); throw busy; }
        };
        EventHandler refreshed = (_, _) => attempts.Add("refresh");
        recovery.PropertyChanged += changed; recovery.Restored += refreshed;
        recovery.OperationDiagnostic = error => diagnosticErrors.Add(error);
        try
        {
            await recovery.RestoreCommand.ExecuteAsync(null);
            Assert.Equal(new[] { "preview", "refresh", "busy" }, attempts);
            var all = Assert.IsType<AggregateException>(recovery.LastReturnedRestorePublicationFailure);
            Assert.Equal(2, all.InnerExceptions.Count);
            Assert.Same(publication, all.InnerExceptions[0]); Assert.Same(busy, all.InnerExceptions[1]);
            Assert.Same(all, Assert.Single(diagnosticErrors));
            if (earlierFailure) Assert.Same(earlier, recovery.OperationFailure);
            else Assert.Same(all, recovery.OperationFailure);
            Assert.Same(original.Result, recovery.LastReturnedRestoreResult);
            Assert.Equal(Summary(original.Result), recovery.Message); Assert.False(recovery.IsBusy); Assert.False(recovery.HasPreview);
            Assert.Equal(earlierFailure ? 2 : 1, original.Restores);
            Assert.Equal(earlierFailure ? 2 : 1, original.Previews);
            Assert.Equal(0, original.Exports); Assert.Equal(0, original.Saves);
        }
        finally
        {
            recovery.PropertyChanged -= changed; recovery.Restored -= refreshed; recovery.OperationDiagnostic = null;
        }
        // The next explicit successful restore replaces only the bounded latest pair, not lifetime FIRST.
        var retainedFirst = recovery.OperationFailure;
        recovery.Password = "a valid password for another explicit preview";
        await recovery.PreviewCommand.ExecuteAsync(null);
        await recovery.RestoreCommand.ExecuteAsync(null);
        Assert.Same(original.Result, recovery.LastReturnedRestoreResult);
        Assert.Null(recovery.LastReturnedRestorePublicationFailure); Assert.Same(retainedFirst, recovery.OperationFailure);
        Assert.Equal(earlierFailure ? 3 : 2, original.Restores);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PublicPreviewOrExportOpeningObserverFailureReleasesTheOriginalReservation(bool preview, bool failChanged)
    {
        var original = new RecoveryOperations();
        var recovery = new WorkspaceRecoveryViewModel(original, original) { Password = "synthetic password" };
        var first = new IOException("Original Busy opening failed");
        Task? operation = null; Exception? failure = null; var joined = false;
        PropertyChangingEventHandler before = (_, args) =>
        { if (!failChanged && args.PropertyName == nameof(recovery.IsBusy) && !recovery.IsBusy) throw first; };
        PropertyChangedEventHandler after = (_, args) =>
        { if (failChanged && args.PropertyName == nameof(recovery.IsBusy) && recovery.IsBusy) throw first; };
        recovery.PropertyChanging += before; recovery.PropertyChanged += after;
        try
        {
            operation = preview ? recovery.PreviewCommand.ExecuteAsync(null) : recovery.ExportCommand.ExecuteAsync(null);
            Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => operation!)); joined = true;
            Assert.False(recovery.IsBusy); Assert.Equal(0, original.Picks);
            Assert.Equal(0, original.Previews); Assert.Equal(0, original.Exports); Assert.Equal(0, original.Saves);
            recovery.PropertyChanging -= before; recovery.PropertyChanged -= after;
            await recovery.ExportCommand.ExecuteAsync(null);
            Assert.Equal(1, original.Exports); Assert.Equal(1, original.Saves); Assert.False(recovery.IsBusy);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            recovery.PropertyChanging -= before; recovery.PropertyChanged -= after;
            await FinishBusyCaseAsync(recovery, original, failure, joined ? null : operation);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task StopOrDisposeDuringBusyOpeningRefusesTheBodyAndSilentlyReleasesItsOwner(bool dispose, bool changed)
    {
        var original = new RecoveryOperations();
        var recovery = new WorkspaceRecoveryViewModel(original, original) { Password = "synthetic password" };
        var cleanup = new PresentationCleanup(); Task? operation = null; Task? stopping = null;
        Exception? failure = null; var entered = false; var notices = 0; var afterStop = -1;
        void Stop()
        {
            if (entered) return;
            entered = true;
            if (dispose) recovery.Dispose(); else stopping = recovery.BeginStop(cleanup);
            afterStop = notices;
        }
        PropertyChangingEventHandler before = (_, args) =>
        { if (!changed && args.PropertyName == nameof(recovery.IsBusy)) Stop(); };
        PropertyChangedEventHandler after = (_, args) =>
        {
            notices++;
            if (changed && args.PropertyName == nameof(recovery.IsBusy) && recovery.IsBusy) Stop();
        };
        recovery.PropertyChanging += before; recovery.PropertyChanged += after;
        try
        {
            operation = recovery.PreviewCommand.ExecuteAsync(null);
            await operation;
            if (stopping is not null) await stopping;
            cleanup.ThrowIfFailed();
            Assert.True(entered); Assert.Equal(afterStop, notices); Assert.False(recovery.IsBusy);
            Assert.Equal(0, original.Picks); Assert.Equal(0, original.Previews); Assert.Equal(0, original.Exports);
            await recovery.ExportCommand.ExecuteAsync(null);
            Assert.Equal(0, original.Exports); Assert.Equal(0, original.Saves);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            recovery.PropertyChanging -= before; recovery.PropertyChanged -= after;
            await FinishBusyCaseAsync(recovery, original, failure, operation, stopping);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OrdinaryPreviewOrExportReleaseFailureClearsBusyAndRetainsItsExactError(bool preview, bool failChanged)
    {
        var original = new RecoveryOperations();
        var recovery = new WorkspaceRecoveryViewModel(original, original) { Password = "synthetic password" };
        var first = new IOException("Original Busy release failed");
        Task? operation = null; Exception? failure = null; var joined = false;
        PropertyChangingEventHandler before = (_, args) =>
        { if (!failChanged && args.PropertyName == nameof(recovery.IsBusy) && recovery.IsBusy) throw first; };
        PropertyChangedEventHandler after = (_, args) =>
        { if (failChanged && args.PropertyName == nameof(recovery.IsBusy) && !recovery.IsBusy) throw first; };
        recovery.PropertyChanging += before; recovery.PropertyChanged += after;
        try
        {
            operation = preview ? recovery.PreviewCommand.ExecuteAsync(null) : recovery.ExportCommand.ExecuteAsync(null);
            Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => operation!)); joined = true;
            Assert.False(recovery.IsBusy); Assert.Equal(preview ? 1 : 0, original.Previews);
            Assert.Equal(preview ? 0 : 1, original.Exports); Assert.Equal(preview ? 0 : 1, original.Saves);
            if (preview)
            {
                var selected = recovery.SelectedInputWork; Assert.NotNull(selected);
                Assert.True(recovery.HasPreview); Assert.Same(original.Preview, selected.ActualReturnedValue);
                Assert.True(selected.CloseReturned);
            }
            recovery.PropertyChanging -= before; recovery.PropertyChanged -= after;
            await recovery.ExportCommand.ExecuteAsync(null);
            Assert.Equal(preview ? 1 : 2, original.Saves); Assert.False(recovery.IsBusy);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            recovery.PropertyChanging -= before; recovery.PropertyChanged -= after;
            await FinishBusyCaseAsync(recovery, original, failure, joined ? null : operation);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EqualBusyWritesAndOtherPublicCommandsKeepTheActualOpeningAndHeldOwner(bool preview)
    {
        var original = new RecoveryOperations { HoldPreview = preview, HoldExport = !preview };
        var recovery = new WorkspaceRecoveryViewModel(original, original) { Password = "synthetic password" };
        Task? operation = null; Task? nested = null; Task? refused = null; Exception? failure = null; var entered = false;
        PropertyChangingEventHandler before = (_, args) =>
        {
            if (args.PropertyName != nameof(recovery.IsBusy) || recovery.IsBusy || entered) return;
            entered = true;
            recovery.IsBusy = false; // Generated equality suppression must preserve the pre-Busy reservation.
            nested = preview ? recovery.ExportCommand.ExecuteAsync(null) : recovery.PreviewCommand.ExecuteAsync(null);
        };
        recovery.PropertyChanging += before;
        try
        {
            operation = preview ? recovery.PreviewCommand.ExecuteAsync(null) : recovery.ExportCommand.ExecuteAsync(null);
            await (preview ? original.PreviewStarted.Task : original.ExportStarted.Task)
                .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(entered); Assert.NotNull(nested); await nested;
            Assert.False(operation.IsCompleted); Assert.True(recovery.IsBusy);
            Assert.Same(operation, preview ? recovery.PreviewCommand.ExecutionTask : recovery.ExportCommand.ExecutionTask);
            recovery.IsBusy = true;
            refused = preview ? recovery.ExportCommand.ExecuteAsync(null) : recovery.PreviewCommand.ExecuteAsync(null);
            await refused;
            Assert.True(recovery.IsBusy); Assert.False(operation.IsCompleted);
            Assert.Equal(preview ? 1 : 0, original.Picks); Assert.Equal(preview ? 1 : 0, original.Previews);
            Assert.Equal(preview ? 0 : 1, original.Exports); Assert.Equal(0, original.Saves);
            original.ReleasePreview.TrySetResult(original.Preview); original.ReleaseExport.TrySetResult(true);
            await operation;
            Assert.False(recovery.IsBusy); Assert.Equal(preview ? 0 : 1, original.Saves);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            recovery.PropertyChanging -= before;
            await FinishBusyCaseAsync(recovery, original, failure, operation, nested, refused);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANewExportAdmittedByPublicBusyReleaseCannotBeClearedByAnOlderPreviewOrReturnedRestore(bool restore)
    {
        var original = new RecoveryOperations { HoldExport = true };
        var recovery = restore ? await PreviewAsync(original) : new WorkspaceRecoveryViewModel(original, original);
        recovery.Password = "synthetic password";
        Task? operation = null; Task? later = null; Exception? failure = null; var entered = false;
        PropertyChangingEventHandler before = (_, args) =>
        {
            if (args.PropertyName != nameof(recovery.IsBusy) || !recovery.IsBusy || entered) return;
            entered = true;
            recovery.IsBusy = false; // Unequal public mutation retires A before B's original admission.
            later = recovery.ExportCommand.ExecuteAsync(null);
        };
        recovery.PropertyChanging += before;
        try
        {
            operation = restore ? recovery.RestoreCommand.ExecuteAsync(null) : recovery.PreviewCommand.ExecuteAsync(null);
            await operation;
            await original.ExportStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(entered); Assert.NotNull(later); Assert.False(later.IsCompleted); Assert.True(recovery.IsBusy);
            Assert.Same(later, recovery.ExportCommand.ExecutionTask); Assert.Equal(1, original.Exports); Assert.Equal(0, original.Saves);
            Assert.Equal(restore ? 1 : 0, original.Restores);
            if (restore) { Assert.Same(original.Result, recovery.LastReturnedRestoreResult); Assert.Null(recovery.LastReturnedRestorePublicationFailure); }
            original.ReleaseExport.TrySetResult(true);
            await later;
            Assert.False(recovery.IsBusy); Assert.Equal(1, original.Saves);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            recovery.PropertyChanging -= before;
            await FinishBusyCaseAsync(recovery, original, failure, operation, later);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnequalPublicBusyOpeningReentryKeepsOnlyTheNewerPreviewOrExportBody(bool preview)
    {
        var original = new RecoveryOperations { HoldExport = preview, HoldPreview = !preview };
        var recovery = new WorkspaceRecoveryViewModel(original, original) { Password = "synthetic password" };
        Task? operation = null; Task? later = null; Exception? failure = null; var entered = false;
        PropertyChangedEventHandler after = (_, args) =>
        {
            if (args.PropertyName != nameof(recovery.IsBusy) || !recovery.IsBusy || entered) return;
            entered = true; recovery.IsBusy = false;
            later = preview ? recovery.ExportCommand.ExecuteAsync(null) : recovery.PreviewCommand.ExecuteAsync(null);
        };
        recovery.PropertyChanged += after;
        try
        {
            operation = preview ? recovery.PreviewCommand.ExecuteAsync(null) : recovery.ExportCommand.ExecuteAsync(null);
            await operation;
            await (preview ? original.ExportStarted.Task : original.PreviewStarted.Task)
                .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(entered); Assert.NotNull(later); Assert.False(later.IsCompleted); Assert.True(recovery.IsBusy);
            Assert.Same(later, preview ? recovery.ExportCommand.ExecutionTask : recovery.PreviewCommand.ExecutionTask);
            Assert.Equal(preview ? 0 : 1, original.Picks); Assert.Equal(preview ? 0 : 1, original.Previews);
            Assert.Equal(preview ? 1 : 0, original.Exports); Assert.Equal(0, original.Saves);
            original.ReleasePreview.TrySetResult(original.Preview); original.ReleaseExport.TrySetResult(true);
            await later;
            Assert.False(recovery.IsBusy); Assert.Equal(preview ? 1 : 0, original.Saves);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            recovery.PropertyChanged -= after;
            await FinishBusyCaseAsync(recovery, original, failure, operation, later);
        }
    }

    [Fact]
    public async Task OpeningAndMandatoryReleaseFailuresRetainOriginalFirstInOrderWithoutEnteringTheService()
    {
        var original = new RecoveryOperations();
        var recovery = new WorkspaceRecoveryViewModel(original, original);
        var first = new IOException("Opening Changed failed"); var second = new InvalidOperationException("Release Changing failed");
        Task? operation = null; Exception? failure = null; var joined = false;
        PropertyChangedEventHandler after = (_, args) =>
        { if (args.PropertyName == nameof(recovery.IsBusy) && recovery.IsBusy) throw first; };
        PropertyChangingEventHandler before = (_, args) =>
        { if (args.PropertyName == nameof(recovery.IsBusy) && recovery.IsBusy) throw second; };
        recovery.PropertyChanged += after; recovery.PropertyChanging += before;
        try
        {
            operation = recovery.PreviewCommand.ExecuteAsync(null);
            var all = await Assert.ThrowsAsync<AggregateException>(() => operation!); joined = true;
            Assert.Equal(2, all.InnerExceptions.Count); Assert.Same(first, all.InnerExceptions[0]); Assert.Same(second, all.InnerExceptions[1]);
            Assert.False(recovery.IsBusy); Assert.Equal(0, original.Picks); Assert.Equal(0, original.Previews); Assert.Equal(0, original.Exports);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            recovery.PropertyChanged -= after; recovery.PropertyChanging -= before;
            await FinishBusyCaseAsync(recovery, original, failure, joined ? null : operation);
        }
    }

    private static async Task FinishBusyCaseAsync(WorkspaceRecoveryViewModel recovery, RecoveryOperations original,
        Exception? first, params Task?[] operations)
    {
        var failures = new PresentationCleanup(first);
        var selected = recovery.SelectedInputWork;
        // Release every test-owned gate before joining any original public, selected-input or service Task.
        original.ReleasePreview.TrySetResult(original.Preview); original.ReleaseExport.TrySetResult(true);
        original.ReleaseRestore.TrySetResult(original.Result);
        var tasks = new List<Task>();
        void Add(Task? task) { if (task is not null && !tasks.Any(existing => ReferenceEquals(existing, task))) tasks.Add(task); }
        foreach (var operation in operations) Add(operation);
        Add(selected?.UseTask); Add(selected?.PickerTask); Add(selected?.BodyTask);
        Add(selected?.RequestTask); Add(selected?.UnderlyingServiceTask);
        foreach (var task in tasks)
        {
            try { await task; }
            catch (Exception error) { failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        failures.Attempt(recovery.Dispose);
        failures.ThrowIfFailed();
    }

    private static string Summary(WorkspaceRestoreResult result) => AppText.Format(
        "ui.restored.0.projects.and.1.entries.2.colliding.ids.were.safely.remapped",
        AppText.Count("count.projects", result.ProjectCount), AppText.Count("count.entries", result.EntryCount), AppText.Count("count.collisions", result.RemappedIdentifiers));

    private static async Task<WorkspaceRecoveryViewModel> PreviewAsync(RecoveryOperations original)
    {
        var recovery = new WorkspaceRecoveryViewModel(original, original)
        { Password = "a valid synthetic recovery password", RestorePreferences = true };
        try
        {
            await recovery.PreviewCommand.ExecuteAsync(null);
            Assert.True(recovery.HasPreview); Assert.Empty(recovery.Password); Assert.Equal(1, original.Previews);
            return recovery;
        }
        catch (Exception first)
        {
            try { recovery.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(first, cleanup); }
            throw;
        }
    }

    private sealed class RecoveryOperations : IWorkspaceArchiveService, IWorkspaceArchiveFiles
    {
        private static readonly byte[] ArchiveBytes = [1, 2, 3, 4];
        public RecoveryOperations()
        {
            var now = new DateTime(2026, 10, 16, 12, 0, 0, DateTimeKind.Utc);
            var project = new LocalProjectDto(Guid.Parse("a411c3d3-b154-4c94-9f00-000000000001"), "Synthetic garden", "Local notes", now, now);
            var entry = new WorkspaceEntryDto(Guid.Parse("a411c3d3-b154-4c94-9f00-000000000002"), project.Id, WorkspaceEntryKind.Note, "Observation", "Synthetic text", false, now, now);
            var profile = new AppProfileDto(Guid.Parse("a411c3d3-b154-4c94-9f00-000000000003"), "Synthetic profile", Currency.USD, now);
            Preview = new(new WorkspaceArchive(1, now, profile, [project], [entry]), 1, 1);
        }
        public WorkspaceRestorePreview Preview { get; }
        public WorkspaceRestoreResult Result { get; } = new(1, 1, 2, true);
        public WorkspaceRestorePreview? ReceivedPreview { get; private set; }
        public bool ReceivedPreferences { get; private set; }
        public bool HoldPreview { get; init; }
        public bool HoldRestore { get; init; }
        public bool HoldExport { get; init; }
        public Exception? RestoreFailure { get; init; }
        public Exception? PreviewFailure { get; set; }
        public Exception? ExportFailure { get; set; }
        public int Picks { get; private set; }
        public int Restores { get; private set; }
        public int Previews { get; private set; }
        public int Exports { get; private set; }
        public int Saves { get; private set; }
        public TaskCompletionSource<bool> PreviewStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<WorkspaceRestorePreview> ReleasePreview { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<CancellationToken> RestoreStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<WorkspaceRestoreResult> ReleaseRestore { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ExportStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseExport { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default)
        { Picks++; return Task.FromResult<Stream?>(new MemoryStream(ArchiveBytes, writable: false)); }
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default)
        {
            Previews++; PreviewStarted.TrySetResult(true);
            return PreviewFailure is { } failure ? Task.FromException<WorkspaceRestorePreview>(failure)
                : HoldPreview ? ReleasePreview.Task : Task.FromResult(Preview);
        }
        public async Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default)
        {
            Restores++; ReceivedPreview = preview; ReceivedPreferences = restorePreferences; RestoreStarted.TrySetResult(ct);
            if (RestoreFailure is { } failure) throw failure;
            // A service may normally return a committed result after a late cancellation request.
            return HoldRestore ? await ReleaseRestore.Task : Result;
        }
        public async Task ExportAsync(Stream destination, string password, CancellationToken ct = default)
        {
            Exports++; ExportStarted.TrySetResult(true);
            if (ExportFailure is { } failure) throw failure;
            if (HoldExport) await ReleaseExport.Task;
            await destination.WriteAsync(ArchiveBytes, ct);
        }
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default)
        { Saves++; return Task.FromResult(new WorkspaceArchiveExportResult(true)); }
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Text.Json;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Recovery;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Tests.Recovery;

/// <summary>Original managed store/editor tasks and raw facts; no conditional storage or native close-fault proof.</summary>
public sealed partial class AppearanceFormRecoveryAdapterTests
{
    [AvaloniaFact]
    public async Task InitialLoadKeepsOriginalTaskAndReturnBeforePublishingAllFourLiveSelections()
    {
        var loaded = new TaskCompletionSource<PresentationPreferences>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new Store { Load = loaded.Task };
        var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge);
        var values = new PresentationPreferences(AppearanceMode.Dark, MaterialMode.Solid, true, false);
        var observed = false;
        PropertyChangedEventHandler listener = (_, change) =>
        {
            if (change.PropertyName != nameof(owner.Appearance)) return;
            Assert.Same(loaded.Task, bridge.OriginalLoadTask);
            Assert.Same(values, bridge.OriginalLoadedPreferences); observed = true;
        };
        owner.PropertyChanged += listener;
        var initialization = owner.InitializeAsync();
        try
        {
            Assert.Same(loaded.Task, bridge.OriginalLoadTask); Assert.False(initialization.IsCompleted);
            loaded.SetResult(values); await initialization.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(observed); AssertAppearanceRaw(bridge, owner, values);
            Assert.Empty(bridge.Saves); Assert.False(bridge.Session.HasCurrentCheckpoint);
        }
        finally { owner.PropertyChanged -= listener; loaded.TrySetCanceled(); await initialization; }
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task BlockedOriginalSaveKeepsLaterRawInputAndCoalescesTheCurrentTuple(int field)
    {
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new Store { Save = (_, index, _) => index == 0 ? first.Task : Task.CompletedTask };
        var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync();
        owner.Appearance = AppearanceMode.Dark;
        var work = Assert.Single(bridge.Saves); var producer = owner.OriginalCoalescedSaveTask!;
        Assert.Same(first.Task, work.OriginalStoreTask); Assert.Same(producer, work.Action.ActualFullTask);
        Assert.NotSame(first.Task, producer); Assert.NotSame(work.BridgeTask, producer);
        switch (field)
        {
            case 0: owner.Appearance = AppearanceMode.Light; break;
            case 1: owner.Material = MaterialMode.Solid; break;
            case 2: owner.ReduceMotion = true; break;
            case 3: owner.ShowCompanion = false; break;
        }
        var later = Values(owner);
        AssertAppearanceRaw(bridge, owner, later);
        AssertAppearanceCapturedRaw(bridge, owner, work, new(AppearanceMode.Dark));
        Assert.False(first.Task.IsCompleted); Assert.False(producer.IsCompleted); Assert.True(owner.HasUnresolvedPreferences);
        first.SetResult(); await producer.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(2, store.Calls.Count); Assert.Equal(later, store.Calls[1].Preferences);
        Assert.Equal(2, bridge.Saves.Count); Assert.True(work.OriginalReturnObserved); Assert.True(work.Action.OriginalReturnObserved);
        Assert.Same(producer, Assert.Single(bridge.CoalescedTasks));
        Assert.False(owner.HasUnresolvedPreferences); Assert.False(bridge.Session.HasCurrentCheckpoint);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CleanNotificationEditKeepsTheOriginalCoalescerUntilItsHeldSecondStoreReturns(bool deferFirst)
    {
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStoreTask = deferFirst ? first.Task : Task.CompletedTask;
        var store = new Store { Save = (_, index, _) => index == 0 ? firstStoreTask : index == 1
            ? second.Task : throw new InvalidOperationException("Unexpected replacement save") };
        var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync();
        var edited = false; PresentationPreferences? queued = null; Task? producer = null; Exception? firstFailure = null;
        PropertyChangedEventHandler listener = (_, change) =>
        {
            if (edited || change.PropertyName != nameof(owner.HasUnresolvedPreferences) || owner.HasUnresolvedPreferences) return;
            edited = true; owner.Material = MaterialMode.Solid; queued = Values(owner);
        };
        owner.PropertyChanged += listener;
        try
        {
            owner.Appearance = AppearanceMode.Dark; producer = owner.OriginalCoalescedSaveTask!;
            Assert.NotNull(producer); Assert.False(producer.IsCompleted); Assert.Same(firstStoreTask, bridge.Saves[0].OriginalStoreTask);
            if (deferFirst) first.SetResult();
            await store.SecondSaveEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(edited); Assert.Equal(new PresentationPreferences(AppearanceMode.Dark, MaterialMode.Solid), queued);
            Assert.Equal(2, store.Calls.Count); Assert.Equal(queued, store.Calls[1].Preferences);
            Assert.Equal(2, bridge.Saves.Count); Assert.Same(second.Task, bridge.Saves[1].OriginalStoreTask);
            Assert.Same(producer, bridge.Saves[1].Action.ActualFullTask);
            Assert.Same(producer, owner.OriginalCoalescedSaveTask); Assert.Same(producer, Assert.Single(bridge.CoalescedTasks));
            Assert.False(producer.IsCompleted); Assert.True(owner.HasUnresolvedPreferences); Assert.Null(owner.OperationFailure);
            AssertAppearanceRaw(bridge, owner, queued!);
            second.SetResult(); await producer.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(owner.HasUnresolvedPreferences); Assert.Null(owner.OperationFailure); Assert.Equal(2, store.Calls.Count);
            Assert.All(bridge.Saves, work => { Assert.True(work.OriginalReturnObserved); Assert.True(work.Action.OriginalReturnObserved); Assert.Null(work.OriginalFailure); });
            Assert.Same(producer, owner.OriginalCoalescedSaveTask); _ = Assert.Single(bridge.CoalescedTasks);
        }
        catch (Exception error) { firstFailure = error; }
        finally
        {
            owner.PropertyChanged -= listener; first.TrySetResult(); second.TrySetResult();
            var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(firstFailure);
            if (producer is not null)
                try { await producer; }
                catch (Exception error) { if (!ReferenceEquals(error, firstFailure)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            failures.ThrowIfFailed();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CleanNotificationEditThenSealDrainsOnlyItsCapturedTupleAndStopJoinsTheSameProducer(bool deferFirst)
    {
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new Store { Save = (_, index, _) => index == 0 ? deferFirst ? first.Task : Task.CompletedTask
            : index == 1 ? second.Task : throw new InvalidOperationException("Unexpected post-seal save") };
        var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync();
        var sealedAtClean = false; PresentationPreferences? queued = null; FormRecoverySession<AppearanceRawForm>.OwnedInputStamp? sealedInput = null;
        Task? producer = null; Task? stopped = null; Exception? firstFailure = null;
        PropertyChangedEventHandler listener = (_, change) =>
        {
            if (sealedAtClean || change.PropertyName != nameof(owner.HasUnresolvedPreferences) || owner.HasUnresolvedPreferences) return;
            sealedAtClean = true; owner.Material = MaterialMode.Solid; queued = Values(owner);
            stopped = owner.BeginStop(); sealedInput = AppearanceInputStamp(bridge);
            owner.Appearance = AppearanceMode.Light; owner.Material = MaterialMode.Glass;
            owner.ReduceMotion = true; owner.ShowCompanion = false;
        };
        owner.PropertyChanged += listener;
        try
        {
            owner.Appearance = AppearanceMode.Dark; producer = owner.OriginalCoalescedSaveTask!;
            if (deferFirst) first.SetResult();
            await store.SecondSaveEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(sealedAtClean); Assert.NotNull(stopped); Assert.NotNull(producer);
            Assert.False(stopped!.IsCompleted); Assert.False(producer.IsCompleted);
            Assert.Equal(new PresentationPreferences(AppearanceMode.Dark, MaterialMode.Solid), queued);
            Assert.Equal(queued, store.Calls[1].Preferences); Assert.False(store.Calls[1].Token.IsCancellationRequested);
            Assert.Equal(2, store.Calls.Count); Assert.Equal(2, bridge.Saves.Count);
            Assert.Same(second.Task, bridge.Saves[1].OriginalStoreTask); Assert.Same(producer, bridge.Saves[1].Action.ActualFullTask);
            Assert.Same(producer, owner.OriginalCoalescedSaveTask); Assert.Same(producer, Assert.Single(bridge.CoalescedTasks));
            Assert.Equal(sealedInput!.InputVersion, AppearanceInputStamp(bridge).InputVersion); AssertAppearanceRaw(bridge, owner, queued!);
            Assert.Equal(new PresentationPreferences(AppearanceMode.Light, MaterialMode.Glass, true, false), Values(owner));
            second.SetResult(); await stopped.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await producer.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal(2, store.Calls.Count); Assert.All(bridge.Saves, work => Assert.True(work.OriginalReturnObserved));
            Assert.Null(owner.OperationFailure); Assert.Equal(sealedInput!.InputVersion, AppearanceInputStamp(bridge).InputVersion);
            Assert.Same(producer, owner.OriginalCoalescedSaveTask);
        }
        catch (Exception error) { firstFailure = error; }
        finally
        {
            owner.PropertyChanged -= listener; first.TrySetResult(); second.TrySetResult();
            var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(firstFailure);
            foreach (var original in new[] { producer, stopped })
                if (original is not null)
                    try { await original; }
                    catch (Exception error) { if (!ReferenceEquals(error, firstFailure)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task FailedCleanNotificationRetainsItsActualFailureAndLaterDirtyInputWithoutAReplacementSave()
    {
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new Store { Save = (_, _, _) => first.Task }; var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync();
        var notification = new InvalidOperationException("Original clean notification failed"); var edited = false;
        Task? producer = null; Task? stopped = null; Exception? firstFailure = null;
        PropertyChangedEventHandler listener = (_, change) =>
        {
            if (edited || change.PropertyName != nameof(owner.HasUnresolvedPreferences) || owner.HasUnresolvedPreferences) return;
            edited = true; owner.Material = MaterialMode.Solid; throw notification;
        };
        owner.PropertyChanged += listener;
        try
        {
            owner.Appearance = AppearanceMode.Dark; producer = owner.OriginalCoalescedSaveTask!; first.SetResult();
            Assert.Same(notification, await Assert.ThrowsAsync<InvalidOperationException>(() =>
                producer.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)));
            Assert.True(edited); Assert.True(owner.HasUnresolvedPreferences); Assert.Equal(MaterialMode.Solid, owner.Material);
            AssertAppearanceRaw(bridge, owner, Values(owner));
            var work = Assert.Single(bridge.Saves); Assert.Same(first.Task, work.OriginalStoreTask);
            Assert.True(work.OriginalReturnObserved); Assert.True(work.Action.OriginalReturnObserved); Assert.Null(work.OriginalFailure);
            Assert.Single(store.Calls); Assert.Same(producer, Assert.Single(bridge.CoalescedTasks));
            stopped = owner.BeginStop();
            Assert.Same(notification, await Assert.ThrowsAsync<InvalidOperationException>(() =>
                stopped.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)));
            Assert.Same(notification, owner.OperationFailure); Assert.Single(store.Calls); Assert.True(owner.HasUnresolvedPreferences);
        }
        catch (Exception error) { firstFailure = error; }
        finally
        {
            owner.PropertyChanged -= listener; first.TrySetResult();
            var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(firstFailure);
            foreach (var original in new[] { producer, stopped })
                if (original is not null)
                    try { await original; }
                    catch (Exception error) { if (!ReferenceEquals(error, notification) && !ReferenceEquals(error, firstFailure)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task OriginalNestedSavedMessageFailurePrecedesLaterFinalNotificationFailure()
    {
        var store = new Store(); var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync();
        var first = new AggregateException("Original saved-message observer", new InvalidOperationException("First nested"), new IOException("Second nested"));
        var later = new InvalidOperationException("Later final notification"); var bodyThrown = false; var finalThrown = false;
        Task? producer = null; Task? stopped = null; Exception? firstFailure = null; AggregateException? actualFailure = null;
        PropertyChangedEventHandler listener = (_, change) =>
        {
            if (!bodyThrown && change.PropertyName == nameof(owner.SaveMessage)) { bodyThrown = true; throw first; }
            if (bodyThrown && !finalThrown && change.PropertyName == nameof(owner.HasUnresolvedPreferences) && !owner.HasUnresolvedPreferences)
            { finalThrown = true; throw later; }
        };
        owner.PropertyChanged += listener;
        try
        {
            owner.Appearance = AppearanceMode.Dark; producer = owner.OriginalCoalescedSaveTask!;
            actualFailure = await Assert.ThrowsAsync<AggregateException>(() => producer.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.True(bodyThrown); Assert.True(finalThrown);
            Assert.Collection(actualFailure.InnerExceptions, error => Assert.Same(first, error), error => Assert.Same(later, error));
            var work = Assert.Single(bridge.Saves); Assert.True(work.OriginalStoreTask!.IsCompletedSuccessfully);
            Assert.True(work.OriginalReturnObserved); Assert.True(work.Action.OriginalReturnObserved); Assert.Null(work.OriginalFailure);
            Assert.False(owner.HasUnresolvedPreferences); Assert.Single(store.Calls); Assert.Same(producer, Assert.Single(bridge.CoalescedTasks));
            stopped = owner.BeginStop();
            Assert.Same(actualFailure, await Assert.ThrowsAsync<AggregateException>(() =>
                stopped.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)));
            Assert.Same(actualFailure, owner.OperationFailure);
        }
        catch (Exception error) { firstFailure = error; }
        finally
        {
            owner.PropertyChanged -= listener;
            var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(firstFailure);
            foreach (var original in new[] { producer, stopped })
                if (original is not null)
                    try { await original; }
                    catch (Exception error) { if (!ReferenceEquals(error, actualFailure) && !ReferenceEquals(error, firstFailure)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task OrdinarySaveFailureRetainsOriginalTaskAndExactSessionOnlyChoiceExpiresOnLaterEdit()
    {
        var failure = new IOException("Original preference write refused");
        var actual = Task.FromException(failure);
        var store = new Store { Save = (_, _, _) => actual };
        var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync();
        owner.Appearance = AppearanceMode.Dark; await owner.OriginalCoalescedSaveTask!;
        var work = Assert.Single(bridge.Saves);
        Assert.Same(actual, work.OriginalStoreTask); Assert.Same(failure, work.OriginalFailure);
        Assert.Same(failure, work.Action.FirstFailure); Assert.Same(failure, owner.PersistenceFailure);
        Assert.Null(owner.OperationFailure); Assert.True(owner.HasUnresolvedPreferences);
        owner.AcceptSessionOnlyCommand.Execute(null); Assert.False(owner.HasUnresolvedPreferences);
        Assert.False(bridge.Session.HasCurrentCheckpoint); Assert.False(work.OriginalReturnObserved);
        owner.ReduceMotion = true; await owner.OriginalCoalescedSaveTask!;
        Assert.True(owner.HasUnresolvedPreferences); Assert.Equal(2, store.Calls.Count);
    }

    [AvaloniaFact]
    public async Task FailedCleanupRetainsOriginalReceiverBodyAndCloseTaskWithoutSessionOnlyOrStoreRetry()
    {
        // Synthetic already-observed error envelope, not a FileStream fault injector/native observation.
        var body = new IOException("Original serialize failed"); var close = new IOException("Original close failed");
        var closeTask = Task.FromException(close); _ = closeTask.Exception;
        var receiver = new MemoryStream();
        var failure = new PresentationPreferenceCleanupException(body, receiver, new ValueTask(closeTask), closeTask, "synthetic-stage", [close]);
        var actual = Task.FromException(failure);
        var store = new Store { Save = (_, _, _) => actual };
        var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync();
        owner.Appearance = AppearanceMode.Dark;
        Assert.Same(failure, await Assert.ThrowsAsync<PresentationPreferenceCleanupException>(() => owner.OriginalCoalescedSaveTask!));
        Assert.Same(body, failure.FirstFailure); Assert.Same(receiver, failure.OriginalStream); Assert.Same(closeTask, failure.OriginalCloseTask);
        Assert.Equal(new Exception[] { body, close }, failure.ErrorsInOrder);
        Assert.Same(failure, owner.CleanupFailure); Assert.Same(body, owner.PersistenceFailure);
        Assert.Same(failure, owner.OperationFailure); Assert.Same(actual, Assert.Single(bridge.Saves).OriginalStoreTask);
        var original = owner.OriginalCoalescedSaveTask; Assert.Same(original, Assert.Single(bridge.Saves).Action.ActualFullTask);
        owner.AcceptSessionOnlyCommand.Execute(null); Assert.True(owner.HasUnresolvedPreferences);
        owner.ReduceMotion = true; Assert.Same(original, owner.OriginalCoalescedSaveTask);
        Assert.Single(store.Calls); Assert.Single(bridge.Saves); Assert.True(owner.HasUnresolvedPreferences);
    }

    [AvaloniaFact]
    public async Task FailedOriginalLoadCleanupCannotBeAcknowledgedOrFollowedByAPreferenceWrite()
    {
        var close = new IOException("Original read close failed"); var closeTask = Task.FromException(close); _ = closeTask.Exception;
        var failure = new PresentationPreferenceCleanupException(null, new MemoryStream(), new ValueTask(closeTask), closeTask, null, [close]);
        var store = new Store { Load = Task.FromException<PresentationPreferences>(failure) };
        var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge);
        Assert.Same(failure, await Assert.ThrowsAsync<PresentationPreferenceCleanupException>(() => owner.InitializeAsync()));
        Assert.Same(store.Load, bridge.OriginalLoadTask); Assert.Same(failure, bridge.OriginalLoadFailure);
        Assert.Same(failure, owner.CleanupFailure); Assert.False(owner.IsLoading);
        owner.Appearance = AppearanceMode.Dark; Assert.Null(owner.OriginalCoalescedSaveTask);
        owner.AcceptSessionOnlyCommand.Execute(null); Assert.True(owner.HasUnresolvedPreferences); Assert.Empty(store.Calls);
    }

    [AvaloniaFact]
    public async Task OrdinaryUnreadablePreferencesKeepLiveRawAndAllowOnlyExplicitSessionOnlyResolution()
    {
        var failure = new JsonException("Original file cannot be read");
        var store = new Store { Load = Task.FromException<PresentationPreferences>(failure) };
        var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync();
        owner.ShowCompanion = false; Assert.Null(owner.OriginalCoalescedSaveTask);
        Assert.Same(failure, owner.PersistenceFailure); Assert.Empty(store.Calls); Assert.True(owner.HasUnresolvedPreferences);
        owner.AcceptSessionOnlyCommand.Execute(null); Assert.False(owner.HasUnresolvedPreferences);
        AssertAppearanceRaw(bridge, owner, Values(owner)); Assert.False(bridge.Session.HasCurrentCheckpoint);
    }

    [AvaloniaFact]
    public async Task OriginalAcceptedSealStopsRawInputButJoinsPendingSaveWithoutCancellingItsToken()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new Store { Save = (_, _, _) => pending.Task };
        var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync(); owner.Appearance = AppearanceMode.Dark;
        var work = Assert.Single(bridge.Saves); var current = AppearanceInputStamp(bridge); var producer = owner.OriginalCoalescedSaveTask;
        var stopped = owner.BeginStop();
        Assert.False(stopped.IsCompleted); Assert.False(store.Calls[0].Token.IsCancellationRequested);
        Assert.Same(pending.Task, work.OriginalStoreTask); Assert.Same(producer, Assert.Single(bridge.CoalescedTasks));
        owner.Material = MaterialMode.Solid; Assert.Same(current, AppearanceInputStamp(bridge));
        Assert.Throws<InvalidOperationException>(() => bridge.Session.AcceptOwnedInput(new(owner.Appearance, owner.Material, owner.ReduceMotion, owner.ShowCompanion)));
        pending.SetResult(); await stopped.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.True(work.OriginalReturnObserved); Assert.Single(store.Calls);
    }

    [AvaloniaFact]
    public async Task AcceptedSealDrainsOnlyTheCapturedSecondTupleAndRejectsLaterInputAndSaveEntry()
    {
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new Store { Save = (_, index, _) => index == 0 ? first.Task : second.Task };
        var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync();
        owner.Appearance = AppearanceMode.Dark; var producer = owner.OriginalCoalescedSaveTask!;
        owner.Material = MaterialMode.Solid; var queued = Values(owner);
        var stopped = owner.BeginStop();
        var pending = bridge.Saves[1];
        Assert.Equal(queued, pending.ParsedPreferences);
        AssertAppearanceCapturedRaw(bridge, owner, pending, queued);
        Assert.Null(pending.OriginalStoreTask); Assert.Same(producer, Assert.Single(bridge.CoalescedTasks));
        var sealedInput = AppearanceInputStamp(bridge);
        owner.Appearance = AppearanceMode.Light; owner.Material = MaterialMode.Glass;
        owner.ReduceMotion = true; owner.ShowCompanion = false;
        Assert.Same(sealedInput, AppearanceInputStamp(bridge));
        Assert.Throws<InvalidOperationException>(() => { _ = bridge.SaveAsync(queued, TestContext.Current.CancellationToken); });
        Assert.Single(store.Calls); Assert.False(stopped.IsCompleted);
        first.SetResult();
        await store.SecondSaveEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(2, store.Calls.Count); Assert.Equal(queued, store.Calls[1].Preferences);
        Assert.False(store.Calls[1].Token.IsCancellationRequested);
        Assert.Same(second.Task, pending.OriginalStoreTask); Assert.Same(producer, pending.Action.ActualFullTask);
        Assert.False(producer.IsCompleted); Assert.False(stopped.IsCompleted);
        second.SetResult(); await stopped.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Same(producer, owner.OriginalCoalescedSaveTask); Assert.True(pending.OriginalReturnObserved);
        Assert.True(pending.Action.OriginalReturnObserved); Assert.Null(pending.OriginalFailure);
        Assert.Equal(2, store.Calls.Count); Assert.Equal(2, bridge.Saves.Count);
        Assert.False(bridge.Session.HasCurrentCheckpoint);
    }

    [AvaloniaFact]
    public async Task ReentrantSealAndSavedMessageFaultKeepTheActualStoreReturnAndLateProducerTask()
    {
        var store = new Store(); var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync();
        var failure = new InvalidOperationException("Borrowed saved-message listener failed");
        PropertyChangedEventHandler listener = (_, change) =>
        {
            if (change.PropertyName != nameof(owner.SaveMessage)) return;
            var work = Assert.Single(bridge.Saves);
            Assert.True(work.OriginalReturnObserved); Assert.True(work.Action.OriginalReturnObserved);
            owner.SealInteractiveAdmission(); throw failure;
        };
        owner.PropertyChanged += listener;
        try { owner.Appearance = AppearanceMode.Dark; }
        finally { owner.PropertyChanged -= listener; }
        var producer = owner.OriginalCoalescedSaveTask!;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => producer));
        Assert.Same(producer, Assert.Single(bridge.CoalescedTasks));
        Assert.True(Assert.Single(bridge.Saves).OriginalStoreTask!.IsCompletedSuccessfully);
        Assert.Same(failure, owner.OperationFailure); Assert.Single(store.Calls);
    }

    [AvaloniaFact]
    public async Task CoalescedFactListenerFailureDoesNotReplaceTheOriginalAdmittedProducerWithItsObserver()
    {
        var store = new Store(); var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync();
        var failure = new InvalidOperationException("Coalesced fact listener failed");
        EventHandler listener = (_, _) => throw failure;
        owner.OriginalCoalescedSaveTaskRetained += listener;
        try { owner.Appearance = AppearanceMode.Dark; }
        finally { owner.OriginalCoalescedSaveTaskRetained -= listener; }
        var actual = owner.OriginalCoalescedSaveTask!;
        Assert.True(actual.IsCompletedSuccessfully); Assert.Same(actual, Assert.Single(bridge.CoalescedTasks));
        Assert.Same(failure, owner.OperationFailure);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => owner.BeginStop()));
        Assert.True(Assert.Single(bridge.Saves).OriginalReturnObserved); Assert.Single(store.Calls);
    }

    [Theory]
    [InlineData("{\"Version\":99,\"Appearance\":2,\"FutureValue\":\"kept\"}", true)]
    [InlineData("{malformed original", false)]
    public async Task OriginalReadRefusalPreservesExistingFileAndLeavesNoStageOrCleanupHold(string contents, bool future)
    {
        var directory = Path.Combine(Path.GetTempPath(), "aquavelle-appearance-adapter-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "presentation.json");
        try
        {
            await File.WriteAllTextAsync(path, contents, TestContext.Current.CancellationToken);
            var original = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
            var store = new JsonPresentationPreferenceStore(path);
            if (future)
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(TestContext.Current.CancellationToken));
                await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(new(), TestContext.Current.CancellationToken));
            }
            else
            {
                await Assert.ThrowsAnyAsync<JsonException>(() => store.LoadAsync(TestContext.Current.CancellationToken));
                await Assert.ThrowsAnyAsync<JsonException>(() => store.SaveAsync(new(), TestContext.Current.CancellationToken));
            }
            Assert.Equal(original, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
            Assert.Null(store.CleanupFailure); Assert.Equal(new[] { path }, Directory.GetFiles(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task PrecancelledOriginalSaveDoesNotCreateThePreferenceDirectoryOrAStage()
    {
        var directory = Path.Combine(Path.GetTempPath(), "aquavelle-cancelled-appearance-" + Guid.NewGuid().ToString("N"));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel(); var store = new JsonPresentationPreferenceStore(Path.Combine(directory, "presentation.json"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(new(), cancellation.Token));
        Assert.False(Directory.Exists(directory)); Assert.Null(store.CleanupFailure);
    }

    // Test-owned synchronous readers assert scalar/value facts only. Failed assertions retain
    // their actual issued borrow and ordered failures rather than automatically returning custody.
    private static FormRecoverySession<AppearanceRawForm>.OwnedInputStamp AppearanceInputStamp(AppearanceFormRecoveryStoreBridge bridge)
    {
        Assert.True(bridge.Session.TryGetOwnedInputStamp(out var stamp)); return stamp!;
    }
    private static void AssertAppearanceSnapshot(AppearanceFormRecoveryStoreBridge bridge, AppearanceViewModel owner,
        Action<FormRecoverySnapshot<AppearanceRawForm>> assertion)
    {
        var reader = new object(); var stable = bridge.Session;
        Assert.True(stable.TryBorrowCurrentSnapshot(owner, reader, out var borrow));
        try { assertion(borrow!.Snapshot); }
        catch (Exception error)
        {
            try { stable.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(stable.TryReturnSnapshotBorrow(borrow!, owner, reader));
    }
    private static void AssertAppearanceRaw(AppearanceFormRecoveryStoreBridge bridge, AppearanceViewModel owner,
        PresentationPreferences expected) => AssertAppearanceSnapshot(bridge, owner,
            snapshot => AssertRaw(snapshot.ImmutablePayload.ImmutableRawInput, expected));
    private static void AssertAppearanceCapturedRaw(AppearanceFormRecoveryStoreBridge bridge, AppearanceViewModel owner,
        AppearanceFormRecoveryStoreBridge.SaveInvocation work, PresentationPreferences expected)
    {
        var reader = new object(); var stable = bridge.Session;
        Assert.True(stable.TryBorrowCapturedSnapshot(work.Action, owner, reader, out var borrow));
        try { AssertRaw(borrow!.Snapshot.ImmutablePayload.ImmutableRawInput, expected); }
        catch (Exception error)
        {
            try { stable.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(stable.TryReturnSnapshotBorrow(borrow!, owner, reader));
    }
    private static AppearanceViewModel Attached(AppearanceFormRecoveryStoreBridge bridge)
    {
        var owner = new AppearanceViewModel(bridge, new ManualVisualEnvironment()); bridge.Attach(owner); return owner;
    }
    private static PresentationPreferences Values(AppearanceViewModel owner) =>
        new(owner.Appearance, owner.Material, owner.ReduceMotion, owner.ShowCompanion);
    private static void AssertRaw(AppearanceRawForm raw, PresentationPreferences expected)
    {
        Assert.Equal(expected.Appearance, raw.Appearance); Assert.Equal(expected.Material, raw.Material);
        Assert.Equal(expected.ReduceMotion, raw.ReduceMotion); Assert.Equal(expected.ShowCompanion, raw.ShowCompanion);
    }
    private sealed class Store : IPresentationPreferenceStore
    {
        internal Task<PresentationPreferences> Load { get; init; } = Task.FromResult(new PresentationPreferences());
        internal Func<PresentationPreferences, int, CancellationToken, Task> Save { get; init; } = (_, _, _) => Task.CompletedTask;
        internal List<(PresentationPreferences Preferences, CancellationToken Token)> Calls { get; } = [];
        internal TaskCompletionSource SecondSaveEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ThirdSaveEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Load;
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default)
        {
            var index = Calls.Count; Calls.Add((preferences, ct));
            var actual = Save(preferences, index, ct);
            if (index == 1) SecondSaveEntered.TrySetResult();
            if (index == 2) ThirdSaveEntered.TrySetResult();
            return actual;
        }
    }
}

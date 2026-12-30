// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Aquavelle.Presentation.Localization;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Recovery;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Tests.Recovery;

// Existing original editor/store and actual managed Tasks only. All definitions UNRUN.
public sealed partial class AppearanceFormRecoveryAdapterTests
{
    [AvaloniaFact]
    public async Task RepeatedCleanCyclesRetainActualFullAndChildrenThenCutOnlyTheirReturnedRoots()
    {
        var store = new Store(); var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync();
        var originals = new List<AppearanceFormRecoveryStoreBridge.SaveInvocation>(); Exception? first = null;
        try
        {
            for (var index = 0; index < 48; index++)
            {
                owner.Appearance = index % 2 == 0 ? AppearanceMode.Dark : AppearanceMode.Light;
                var work = Assert.Single(bridge.Saves); originals.Add(work);
                var actual = owner.OriginalCoalescedSaveTask!; await actual; await work.AdmissionReturnTask!; await work.ObserverTask!;
                Assert.Same(actual, work.CoalescerTask); Assert.Same(actual, work.Action.ActualFullTask);
                Assert.Same(actual, work.AdmissionReturnTask); Assert.Same(Task.CompletedTask, work.OriginalStoreTask);
                Assert.NotNull(work.BridgeTask); Assert.True(work.BridgeTask!.IsCompletedSuccessfully);
                Assert.True(work.OriginalReturnObserved); Assert.Same(work.ParsedPreferences, work.SavedBaselineAcknowledgement);
                Assert.Same(work.ParsedPreferences, owner.OriginalSavedPreferences); Assert.Null(work.FirstFailure);
                Assert.Equal(1, bridge.Session.ChargedCustodyFrames); _ = Assert.Single(bridge.CoalescedTasks);
                Assert.Equal(index == 0 ? 0 : 1, bridge.RetentionScope.AcknowledgedHistoryCount);
                AssertAppearanceSnapshot(bridge, owner, snapshot => Assert.Equal(index == 0 ? 0 : 1, snapshot.ImmutablePayload.Submissions.Count));
                Assert.True(work.InputReadReturned); Assert.Null(work.InputReadBorrow);
                if (index > 0)
                {
                    var previous = originals[index - 1]; Assert.True(previous.Action.IsExplicitlyRetired);
                    Assert.NotNull(previous.RetirementReceipt); Assert.Null(previous.ParentBorrowPreparation);
                    Assert.Same(previous.ParsedPreferences, previous.SavedBaselineAcknowledgement);
                    AssertAppearanceSnapshot(bridge, owner, snapshot => AssertRaw(
                        Assert.Single(snapshot.ImmutablePayload.Submissions).ImmutableInput, previous.ParsedPreferences));
                }
                Assert.False(owner.HasUnresolvedPreferences); Assert.Equal(index + 1, store.Calls.Count);
            }
            // Test-owned old aliases remain facts. There is no promise of global alias/heap erasure.
            Assert.All(originals.Take(47), work => Assert.True(work.Action.IsExplicitlyRetired));
            Assert.False(originals[^1].Action.IsExplicitlyRetired);
        }
        catch (Exception error) { first = error; }
        finally { await FinishAppearanceCustody(owner, originals, [], first); }
    }

    [AvaloniaFact]
    public async Task QueuedTupleUsesSameOriginalFullAndLatestActualAckSurvivesH1InCaptureOrder()
    {
        var firstStore = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStore = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new Store { Save = (_, index, _) => index == 0 ? firstStore.Task : index == 1 ? secondStore.Task : Task.CompletedTask };
        var bridge = new AppearanceFormRecoveryStoreBridge(store); using var owner = Attached(bridge); await owner.InitializeAsync();
        var originals = new List<AppearanceFormRecoveryStoreBridge.SaveInvocation>(); Exception? failure = null;
        try
        {
            owner.Appearance = AppearanceMode.Dark; var first = Assert.Single(bridge.Saves); originals.Add(first);
            var full = owner.OriginalCoalescedSaveTask!; owner.Material = MaterialMode.Solid; var queued = Values(owner);
            Assert.False(full.IsCompleted); Assert.False(first.Action.IsExplicitlyRetired);
            firstStore.SetResult(); await store.SecondSaveEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var second = bridge.Saves[1]; originals.Add(second);
            Assert.Same(first, second.Parent); Assert.Same(first.CoalescerIdentity, second.CoalescerIdentity);
            Assert.Same(full, second.Action.ActualFullTask); Assert.Same(secondStore.Task, second.OriginalStoreTask);
            Assert.Same(full, Assert.Single(bridge.CoalescedTasks)); Assert.False(second.Action.IsExplicitlyRetired);
            secondStore.SetResult(); await full; await first.ObserverTask!; await first.AdmissionReturnTask!;
            Assert.Same(second.ParsedPreferences, second.SavedBaselineAcknowledgement); Assert.Equal(queued, second.ParsedPreferences);
            owner.ReduceMotion = true; var third = Assert.Single(bridge.Saves); originals.Add(third); await third.CoalescerTask!;
            Assert.True(first.Action.IsExplicitlyRetired); Assert.True(second.Action.IsExplicitlyRetired);
            Assert.Null(second.Parent); Assert.Null(second.OriginalFirstCapture); Assert.NotNull(second.RetirementReceipt);
            Assert.Equal(1, bridge.Session.ChargedCustodyFrames);
            Assert.Equal(1, bridge.RetentionScope.AcknowledgedHistoryCount);
            AssertAppearanceSnapshot(bridge, owner, snapshot => AssertRaw(
                Assert.Single(snapshot.ImmutablePayload.Submissions).ImmutableInput, queued));
            AssertAppearanceRaw(bridge, owner, Values(owner));
        }
        catch (Exception error) { failure = error; }
        finally { firstStore.TrySetResult(); secondStore.TrySetResult(); await FinishAppearanceCustody(owner, originals, [], failure); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task NoPersistenceEditsDoNotAllocateEmptyCoalescersOrInventCleanupResolution(bool cleanup)
    {
        var close = new IOException("Original read close unknown"); var closeTask = Task.FromException(close); _ = closeTask.Exception;
        var receiver = new MemoryStream();
        Exception original = cleanup ? new PresentationPreferenceCleanupException(null, receiver, new ValueTask(closeTask), closeTask, null, [close])
            : new JsonException("Original appearance input refused");
        var store = new Store { Load = Task.FromException<PresentationPreferences>(original) };
        var bridge = new AppearanceFormRecoveryStoreBridge(store); using var owner = Attached(bridge); Exception? first = null;
        try
        {
            if (cleanup) Assert.Same(original, await Assert.ThrowsAsync<PresentationPreferenceCleanupException>(() => owner.InitializeAsync()));
            else await owner.InitializeAsync();
            for (var index = 0; index < 64; index++)
            {
                owner.Appearance = index % 2 == 0 ? AppearanceMode.Dark : AppearanceMode.Light;
                owner.ReduceMotion = index % 2 == 0; owner.ShowCompanion = index % 2 != 0;
                Assert.Null(owner.OriginalCoalescedSaveTask); Assert.Empty(bridge.CoalescedTasks);
                Assert.Empty(bridge.Saves); Assert.Empty(store.Calls); Assert.Equal(0, bridge.Session.ChargedCustodyFrames);
            }
            Assert.Same(original, bridge.OriginalLoadFailure); Assert.Same(store.Load, bridge.OriginalLoadTask);
            AssertAppearanceRaw(bridge, owner, Values(owner));
            owner.AcceptSessionOnlyCommand.Execute(null);
            Assert.Equal(cleanup, owner.HasUnresolvedPreferences);
            if (cleanup) { Assert.Same(original, owner.CleanupFailure); Assert.Same(closeTask, owner.CleanupFailure!.OriginalCloseTask); }
            else Assert.Same(original, owner.PersistenceFailure);
        }
        catch (Exception error) { first = error; }
        finally { await FinishAppearanceCustody(owner, [], [original], first); receiver.Dispose(); }
    }

    [AvaloniaFact]
    public async Task UnknownOriginalFailureRemainsChargedWhileLaterCleanCyclesReleaseTheirOwnHistory()
    {
        var original = new IOException("Original write outcome has no Product acknowledgement");
        var failed = Task.FromException(original);
        var store = new Store { Save = (_, index, _) => index == 0 ? failed : Task.CompletedTask };
        var bridge = new AppearanceFormRecoveryStoreBridge(store); using var owner = Attached(bridge); await owner.InitializeAsync();
        var originals = new List<AppearanceFormRecoveryStoreBridge.SaveInvocation>(); Exception? first = null;
        try
        {
            for (var index = 0; index < 40; index++)
            {
                owner.Appearance = index % 2 == 0 ? AppearanceMode.Dark : AppearanceMode.Light;
                var work = bridge.Saves[^1]; originals.Add(work); await work.CoalescerTask!; await work.ObserverTask!;
                if (index == 0) continue;
                Assert.False(originals[0].Action.IsExplicitlyRetired); Assert.Null(originals[0].RetirementReceipt);
                Assert.Same(original, originals[0].FirstFailure); Assert.Same(failed, originals[0].OriginalStoreTask);
                Assert.Equal(2, bridge.Session.ChargedCustodyFrames); Assert.Equal(2, bridge.CoalescedTasks.Count);
                // Distinct original cycle identities stay two occurrences even if an async runtime reuses a completed Task.
                Assert.NotSame(originals[0].CoalescerIdentity, work.CoalescerIdentity);
                if (index > 1) Assert.True(originals[index - 1].Action.IsExplicitlyRetired);
            }
            owner.AcceptSessionOnlyCommand.Execute(null);
            Assert.False(originals[0].Action.IsExplicitlyRetired); Assert.Equal(2, bridge.Session.ChargedCustodyFrames);
        }
        catch (Exception error) { first = error; }
        finally { await FinishAppearanceCustody(owner, originals, [original], first); }
    }

    [AvaloniaTheory]
    [InlineData("none")] [InlineData("raw")] [InlineData("raw-aba")]
    [InlineData("feedback")] [InlineData("feedback-aba")] [InlineData("session-only")]
    public async Task SixteenHeldCyclesRefuseBeforeNewReceiverOrCoalescerAndKeepQuotaCallbackChoices(string change)
    {
        var original = new IOException("Original unresolved preference save"); var failed = Task.FromException(original);
        var store = new Store { Save = (_, _, _) => failed };
        var bridge = new AppearanceFormRecoveryStoreBridge(store); using var owner = Attached(bridge); await owner.InitializeAsync();
        var originals = new List<AppearanceFormRecoveryStoreBridge.SaveInvocation>(); Exception? first = null;
        PropertyChangingEventHandler? listener = null; var fired = false;
        try
        {
            for (var index = 0; index < 16; index++)
            {
                owner.Appearance = index % 2 == 0 ? AppearanceMode.Dark : AppearanceMode.Light;
                var work = bridge.Saves[^1]; originals.Add(work); await work.CoalescerTask!; await work.ObserverTask!;
            }
            Assert.Equal(16, store.Calls.Count); Assert.Equal(16, bridge.Session.ChargedCustodyFrames);
            var last = owner.OriginalCoalescedSaveTask; var submitted = originals.Select(work => work.ParsedPreferences).ToArray();
            var beforeCapacity = AppearanceInputStamp(bridge);
            Assert.Equal(0, bridge.RetentionScope.AcknowledgedHistoryCount);
            Assert.False(bridge.Session.TryBorrowCurrentSnapshot(owner, new object(), out _));
            owner.SaveMessage = "Original feedback";
            listener = (_, e) =>
            {
                if (fired || e.PropertyName != nameof(owner.SaveMessage)) return; fired = true;
                if (change == "raw") { owner.Material = MaterialMode.Solid; owner.SaveMessage = "New raw feedback"; }
                else if (change == "raw-aba") { owner.ShowCompanion = false; owner.ShowCompanion = true; owner.SaveMessage = "New raw feedback"; }
                else if (change == "feedback") owner.SaveMessage = "New feedback";
                else if (change == "feedback-aba") { owner.SaveMessage = "Temporary feedback"; owner.SaveMessage = "Original feedback"; }
                else if (change == "session-only") owner.AcceptSessionOnlyCommand.Execute(null);
            };
            owner.PropertyChanging += listener; owner.ReduceMotion = true;
            Assert.True(fired); Assert.Same(last, owner.OriginalCoalescedSaveTask); Assert.Equal(16, store.Calls.Count);
            Assert.Equal(16, bridge.Saves.Count); Assert.Equal(16, bridge.CoalescedTasks.Count); Assert.Equal(16, bridge.Session.ChargedCustodyFrames);
            Assert.Equal(submitted, originals.Select(work => work.ParsedPreferences));
            Assert.True(AppearanceInputStamp(bridge).InputVersion > beforeCapacity.InputVersion);
            Assert.Equal(16, bridge.RetentionScope.ChargedCustodyFrames);
            Assert.All(originals, work => { Assert.False(work.Action.IsExplicitlyRetired); Assert.Null(work.RetirementReceipt); Assert.Same(original, work.FirstFailure); });
            if (change == "none") Assert.Equal(PresentationText.Get("shared.appearance.custody.full"), owner.SaveMessage);
            else if (change is "raw" or "raw-aba") Assert.Equal("New raw feedback", owner.SaveMessage);
            else if (change == "feedback") Assert.Equal("New feedback", owner.SaveMessage);
            else if (change == "feedback-aba") Assert.Equal("Original feedback", owner.SaveMessage);
            else Assert.Equal(PresentationText.Get("shared.appearance.session.only.accepted"), owner.SaveMessage);
            owner.PropertyChanging -= listener; listener = null;
            var editable = AppearanceInputStamp(bridge);
            for (var index = 0; index < 32; index++) owner.ReduceMotion = !owner.ReduceMotion;
            Assert.Equal(16, store.Calls.Count); Assert.Equal(16, bridge.Session.ChargedCustodyFrames); Assert.Same(last, owner.OriginalCoalescedSaveTask);
            Assert.True(AppearanceInputStamp(bridge).InputVersion > editable.InputVersion);
            Assert.False(bridge.Session.TryBorrowCurrentSnapshot(owner, new object(), out _));
        }
        catch (Exception error) { first = error; }
        finally { if (listener is not null) owner.PropertyChanging -= listener; await FinishAppearanceCustody(owner, originals, [original], first); }
    }

    [AvaloniaFact]
    public async Task AdmissionListenerAndLaterDiagnosticKeepBothActualErrorReturnsWithoutRelabellingFullTask()
    {
        var store = new Store(); var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync();
        var first = new InvalidOperationException("Original coalescer retained listener");
        var later = new IOException("Later original diagnostic"); Exception? failure = null;
        EventHandler listener = (_, _) => throw first;
        owner.OriginalCoalescedSaveTaskRetained += listener; owner.OperationDiagnostic = _ => throw later;
        var originals = new List<AppearanceFormRecoveryStoreBridge.SaveInvocation>();
        try
        {
            owner.Appearance = AppearanceMode.Dark; var work = Assert.Single(bridge.Saves); originals.Add(work);
            var full = owner.OriginalCoalescedSaveTask!; await full;
            var envelope = await Assert.ThrowsAsync<AggregateException>(() => work.AdmissionReturnTask!);
            Assert.Collection(envelope.InnerExceptions, error => Assert.Same(first, error), error => Assert.Same(later, error));
            Assert.Same(later, await Assert.ThrowsAsync<IOException>(() => work.ObserverTask!));
            Assert.Same(full, work.Action.ActualFullTask); Assert.NotSame(full, work.AdmissionReturnTask);
            Assert.Same(first, work.CoalescerFailure); Assert.Same(envelope, work.CoalescerOutcomeFailure);
            Assert.Same(first, work.Action.FirstFailure); Assert.True(work.OriginalReturnObserved);
            Assert.Same(work.ParsedPreferences, work.SavedBaselineAcknowledgement); Assert.False(work.Action.IsExplicitlyRetired);
            Assert.Equal(1, bridge.Session.ChargedCustodyFrames); Assert.Single(store.Calls);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            owner.OriginalCoalescedSaveTaskRetained -= listener; owner.OperationDiagnostic = null;
            await FinishAppearanceCustody(owner, originals, [first, later], failure);
        }
    }

    [AvaloniaFact]
    public async Task LegacyDirectBridgeReturnCannotInventCoalescerObserverOrSavedBaselineAcknowledgement()
    {
        var store = new Store(); var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync();
        var originals = new List<AppearanceFormRecoveryStoreBridge.SaveInvocation>(); Exception? failure = null;
        try
        {
            var value = Values(owner); var actual = bridge.SaveAsync(value, TestContext.Current.CancellationToken); await actual;
            var legacy = Assert.Single(bridge.Saves); originals.Add(legacy);
            Assert.True(legacy.LegacyDirect); Assert.Same(actual, legacy.BridgeTask); Assert.Null(legacy.CoalescerTask);
            Assert.Null(legacy.Action.ActualFullTask); Assert.Null(legacy.ObserverTask); Assert.Null(legacy.SavedBaselineAcknowledgement);
            owner.Appearance = AppearanceMode.Dark; var current = bridge.Saves[^1]; originals.Add(current); await current.CoalescerTask!;
            Assert.False(legacy.Action.IsExplicitlyRetired); Assert.Null(legacy.RetirementReceipt);
            Assert.Equal(2, bridge.Session.ChargedCustodyFrames); _ = Assert.Single(bridge.CoalescedTasks);
        }
        catch (Exception error) { failure = error; }
        finally { await FinishAppearanceCustody(owner, originals, [], failure); }
    }

    [AvaloniaFact]
    public async Task OriginalOrdinaryRefusalThenExplicitSessionOnlyStillStopsSuccessfullyWithoutResolvingItsRawFailure()
    {
        var original = new IOException("Original ordinary store refusal handled by its real Persist parent");
        var actualStore = Task.FromException(original); var store = new Store { Save = (_, _, _) => actualStore };
        var bridge = new AppearanceFormRecoveryStoreBridge(store); using var owner = Attached(bridge); await owner.InitializeAsync();
        var originals = new List<AppearanceFormRecoveryStoreBridge.SaveInvocation>(); Task? stopped = null; Exception? first = null;
        try
        {
            owner.Appearance = AppearanceMode.Dark; var work = Assert.Single(bridge.Saves); originals.Add(work);
            await work.CoalescerTask!; await work.AdmissionReturnTask!; await work.ObserverTask!;
            Assert.True(work.CoalescerTask!.IsCompletedSuccessfully); Assert.True(work.OriginalStoreTask!.IsFaulted);
            Assert.True(work.BridgeTask!.IsFaulted); Assert.Same(actualStore, work.OriginalStoreTask);
            Assert.Same(original, work.ParentHandledFailure); Assert.Same(original, work.OriginalFailure);
            Assert.Same(original, work.Action.FirstFailure); Assert.Same(original, owner.PersistenceFailure);
            Assert.False(work.OriginalReturnObserved); Assert.Null(work.SavedBaselineAcknowledgement);
            owner.AcceptSessionOnlyCommand.Execute(null); Assert.False(owner.HasUnresolvedPreferences);
            stopped = owner.BeginStop(); await stopped.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(stopped.IsCompletedSuccessfully); Assert.Single(store.Calls);
            Assert.False(work.Action.IsExplicitlyRetired); Assert.Null(work.RetirementReceipt);
            Assert.Same(original, work.Action.FirstFailure); Assert.Equal(1, bridge.Session.ChargedCustodyFrames);
            Assert.Same(original, await Assert.ThrowsAsync<IOException>(() => work.OriginalStoreTask!));
            Assert.Same(original, await Assert.ThrowsAsync<IOException>(() => work.BridgeTask!));
        }
        catch (Exception error) { first = error; }
        finally { await FinishAppearanceCustody(owner, originals, [original], first, new[] { stopped }.OfType<Task>()); }
    }

    [AvaloniaFact]
    public async Task OriginalParentCaughtSavedNoticeFailureRemainsChargedDespiteItsRealBackingAckAndSuccessfulFull()
    {
        var store = new Store(); var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync();
        var original = new IOException("Original saved notice failure caught by the existing Persist policy");
        var fired = false; Exception? first = null;
        var originals = new List<AppearanceFormRecoveryStoreBridge.SaveInvocation>();
        PropertyChangedEventHandler listener = (_, e) =>
        {
            if (fired || e.PropertyName != nameof(owner.SaveMessage)) return; fired = true; throw original;
        };
        owner.PropertyChanged += listener;
        try
        {
            owner.Appearance = AppearanceMode.Dark; var held = Assert.Single(bridge.Saves); originals.Add(held);
            await held.CoalescerTask!; await held.ObserverTask!;
            Assert.True(fired); Assert.True(held.OriginalReturnObserved); Assert.Same(held.ParsedPreferences, held.SavedBaselineAcknowledgement);
            Assert.True(held.CoalescerTask!.IsCompletedSuccessfully); Assert.True(held.OriginalStoreTask!.IsCompletedSuccessfully);
            Assert.Same(original, held.FirstFailure); Assert.Same(original, held.Action.FirstFailure);
            Assert.Null(held.ParentHandledFailure); // The failed notice was not a raw store/bridge Task's failure.
            owner.PropertyChanged -= listener;
            for (var index = 0; index < 32; index++)
            {
                owner.Appearance = index % 2 == 0 ? AppearanceMode.Light : AppearanceMode.Dark;
                var later = bridge.Saves[^1]; originals.Add(later); await later.CoalescerTask!; await later.ObserverTask!;
                Assert.False(held.Action.IsExplicitlyRetired); Assert.Null(held.RetirementReceipt);
                Assert.Equal(2, bridge.Session.ChargedCustodyFrames);
            }
        }
        catch (Exception error) { first = error; }
        finally { owner.PropertyChanged -= listener; await FinishAppearanceCustody(owner, originals, [original], first); }
    }

    [AvaloniaTheory]
    [InlineData(false, false)] [InlineData(true, false)] [InlineData(false, true)] [InlineData(true, true)]
    public async Task ReentrantStopWaitsActualLateAdmissionAndObserverEvenWhenFullAlreadyReturned(bool pendingStore, bool diagnosticFails)
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new Store { Save = (_, _, _) => pendingStore ? pending.Task : Task.CompletedTask };
        var bridge = new AppearanceFormRecoveryStoreBridge(store); using var owner = Attached(bridge); await owner.InitializeAsync();
        var original = new InvalidOperationException("Original retained-listener failure after Stop");
        var later = new IOException("Later actual diagnostic failure"); var diagnosticCalls = 0;
        Task? stopped = null; Exception? first = null; var originals = new List<AppearanceFormRecoveryStoreBridge.SaveInvocation>();
        EventHandler listener = (_, _) =>
        {
            stopped = owner.BeginStop(); Assert.False(stopped.IsCompleted);
            throw original;
        };
        owner.OriginalCoalescedSaveTaskRetained += listener;
        owner.OperationDiagnostic = _ =>
        {
            diagnosticCalls++; Assert.NotNull(stopped); Assert.False(stopped!.IsCompleted);
            if (diagnosticFails) throw later;
        };
        try
        {
            owner.Appearance = AppearanceMode.Dark; var work = Assert.Single(bridge.Saves); originals.Add(work);
            Assert.NotNull(stopped); Assert.Same(owner.OriginalCoalescedSaveTask, work.Action.ActualFullTask);
            if (pendingStore) { Assert.False(stopped!.IsCompleted); pending.SetResult(); }
            await work.CoalescerTask!;
            if (diagnosticFails)
            {
                var admission = await Assert.ThrowsAsync<AggregateException>(() => work.AdmissionReturnTask!);
                Assert.Collection(admission.InnerExceptions, error => Assert.Same(original, error), error => Assert.Same(later, error));
                Assert.Same(later, await Assert.ThrowsAsync<IOException>(() => work.ObserverTask!));
                var whole = await Assert.ThrowsAsync<AggregateException>(() => stopped!);
                Assert.Collection(whole.InnerExceptions, error => Assert.Same(admission, error), error => Assert.Same(later, error));
            }
            else
            {
                Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() => work.AdmissionReturnTask!));
                await work.ObserverTask!;
                Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() => stopped!));
            }
            Assert.Equal(2, diagnosticCalls); Assert.True(work.OriginalReturnObserved);
            Assert.False(work.Action.IsExplicitlyRetired); Assert.Equal(1, bridge.Session.ChargedCustodyFrames);
        }
        catch (Exception error) { first = error; }
        finally
        {
            owner.OriginalCoalescedSaveTaskRetained -= listener; owner.OperationDiagnostic = null; pending.TrySetResult();
            await FinishAppearanceCustody(owner, originals, [original, later], first, new[] { stopped }.OfType<Task>());
        }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task SyncFullRetainedCallbackCanStartNextOriginalThenSealItsQueuedTupleWithoutLosingLateOuterReturn(bool callbackFails)
    {
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var third = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new Store { Save = (_, index, _) => index == 0 ? Task.CompletedTask : index == 1 ? second.Task
            : index == 2 ? third.Task : throw new InvalidOperationException("Unexpected post-seal producer") };
        var bridge = new AppearanceFormRecoveryStoreBridge(store); using var owner = Attached(bridge); await owner.InitializeAsync();
        var original = new InvalidOperationException("Original outer retained callback after nested save and seal");
        var entered = false; Task? stopped = null; PresentationPreferences? sealedTuple = null;
        FormRecoverySession<AppearanceRawForm>.OwnedInputStamp? sealedInput = null; Exception? first = null;
        var originals = new List<AppearanceFormRecoveryStoreBridge.SaveInvocation>();
        EventHandler listener = (_, _) =>
        {
            if (entered) return; entered = true;
            Assert.True(owner.OriginalCoalescedSaveTask!.IsCompletedSuccessfully);
            owner.Material = MaterialMode.Solid; // Original full returned; this is a legitimate distinct next coalescer.
            Assert.Equal(2, store.Calls.Count); Assert.False(owner.OriginalCoalescedSaveTask!.IsCompleted);
            owner.ShowCompanion = false; sealedTuple = Values(owner);
            stopped = owner.BeginStop(); sealedInput = AppearanceInputStamp(bridge);
            Assert.False(stopped.IsCompleted); Assert.Equal(3, bridge.Saves.Count);
            owner.Appearance = AppearanceMode.Light; owner.ReduceMotion = true;
            if (callbackFails) throw original;
        };
        owner.OriginalCoalescedSaveTaskRetained += listener;
        try
        {
            owner.Appearance = AppearanceMode.Dark; originals.AddRange(bridge.Saves);
            Assert.True(entered); Assert.NotNull(stopped); Assert.False(stopped!.IsCompleted);
            Assert.Equal(new PresentationPreferences(AppearanceMode.Dark, MaterialMode.Solid, false, false), sealedTuple);
            var queued = bridge.Saves[2]; Assert.Null(queued.OriginalStoreTask);
            Assert.NotSame(bridge.Saves[0].CoalescerIdentity, bridge.Saves[1].CoalescerIdentity);
            Assert.Same(bridge.Saves[1].CoalescerIdentity, queued.CoalescerIdentity);
            Assert.Equal(sealedInput!.InputVersion, AppearanceInputStamp(bridge).InputVersion);
            second.SetResult();
            await bridge.Saves[1].OriginalStoreTask!;
            // The whole nested coalescer must enter and await exactly the pre-seal queued value.
            await store.ThirdSaveEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Same(third.Task, queued.OriginalStoreTask); Assert.Equal(sealedTuple, store.Calls[2].Preferences);
            Assert.False(store.Calls[2].Token.IsCancellationRequested); Assert.False(stopped.IsCompleted);
            third.SetResult();
            if (callbackFails) Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() => stopped));
            else await stopped;
            Assert.Equal(3, store.Calls.Count); Assert.All(originals, work => Assert.True(work.OriginalReturnObserved));
            Assert.Equal(sealedInput!.InputVersion, AppearanceInputStamp(bridge).InputVersion);
            Assert.Equal(new PresentationPreferences(AppearanceMode.Light, MaterialMode.Solid, true, false), Values(owner));
        }
        catch (Exception error) { first = error; }
        finally
        {
            owner.OriginalCoalescedSaveTaskRetained -= listener; second.TrySetResult(); third.TrySetResult();
            await FinishAppearanceCustody(owner, originals, [original], first, new[] { stopped }.OfType<Task>());
        }
    }

    // Owned-mode additions within R1060/R1196; maintained managed seams, UNCOMPILED / UNRUN.
    [AvaloniaFact]
    public async Task OwnedCapturedValuesReturnBeforeOriginalStoreAndLegacySnapshotRoutesRefuse()
    {
        AppearanceFormRecoveryStoreBridge? bridge = null;
        var store = new Store { Save = (values, _, _) =>
        {
            var work = Assert.Single(bridge!.Saves);
            Assert.True(work.InputReadReturned); Assert.Null(work.InputReadBorrow); Assert.Null(work.InputReadFailure);
            Assert.Same(values, work.ParsedPreferences);
            Assert.Throws<InvalidOperationException>(() => bridge.Session.Current);
            Assert.Throws<InvalidOperationException>(() => work.Action.Captured);
            return Task.CompletedTask;
        } };
        bridge = new(store); using var owner = Attached(bridge); await owner.InitializeAsync();
        var stable = bridge.Session; owner.Appearance = AppearanceMode.Dark;
        var original = Assert.Single(bridge.Saves); await original.CoalescerTask!; await original.ObserverTask!;
        Assert.Same(stable, bridge.Session); Assert.Same(original.ParsedPreferences, original.SavedBaselineAcknowledgement);
        Assert.Equal(1, stable.ChargedCustodyFrames); Assert.Equal(0, bridge.RetentionScope.AcknowledgedHistoryCount);
    }

    [AvaloniaFact]
    public async Task ForeignOwnedAcceptanceCannotReuseAnUnqualifiedFourValueCache()
    {
        var store = new Store(); var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = Attached(bridge); await owner.InitializeAsync();
        var stable = bridge.Session; var old = AppearanceInputStamp(bridge);
        // Deliberate external input acceptance is outside this bridge's sole-accepter contract.
        // It may not be blessed by matching values or a stamp from a different input version.
        stable.AcceptOwnedInput(new(owner.Appearance, owner.Material, owner.ReduceMotion, owner.ShowCompanion));
        Assert.True(AppearanceInputStamp(bridge).InputVersion > old.InputVersion);
        Assert.Throws<InvalidOperationException>(() => bridge.TryCapturePendingAppearanceSave(Values(owner), null, out _));
        Assert.Empty(bridge.Saves); Assert.Empty(store.Calls); Assert.Equal(0, stable.ChargedCustodyFrames);
        Assert.NotNull(bridge.InputFailure); Assert.Same(bridge.InputFailure, bridge.FirstInputFailure);
    }

    private static async Task FinishAppearanceCustody(AppearanceViewModel owner,
        IEnumerable<AppearanceFormRecoveryStoreBridge.SaveInvocation> originals, IReadOnlyCollection<Exception> expected, Exception? first,
        IEnumerable<Task>? originalStops = null)
    {
        var cleanup = new PresentationCleanup(first); var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        bool Expected(Exception error) => ReferenceEquals(error, first) || expected.Any(known => ReferenceEquals(known, error))
            || error is AggregateException nested && nested.InnerExceptions.All(Expected);
        async Task Join(Task? actual)
        {
            if (actual is null || !joined.Add(actual)) return;
            try { await actual; }
            catch (Exception error) { if (!Expected(error)) cleanup.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        foreach (var work in originals)
        { await Join(work.CoalescerTask); await Join(work.AdmissionReturnTask); await Join(work.ObserverTask); await Join(work.OriginalStoreTask); await Join(work.BridgeTask); }
        if (originalStops is not null) foreach (var originalStop in originalStops) await Join(originalStop);
        try { await Join(owner.BeginStop()); }
        catch (Exception error) { if (!Expected(error)) cleanup.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
        cleanup.ThrowIfFailed();
    }
}

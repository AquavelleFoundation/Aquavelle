// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.UI.Features.Profile;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Recovery;
using Aquavelle.UI.Recovery;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aquavelle.UI.Tests.Features.Profile;

// Real public commands and synthetic service Tasks; no production profile, database or device activation.
public sealed class LocalProfileSavingOwnershipTests
{
    [AvaloniaFact]
    public async Task CurrentSaveKeepsItsOriginalTasksAndEqualSavingWritesDoNotAdmitAnotherSave()
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Vm.DisplayName = "  Original submitted name  "; h.Vm.PreferredCurrency = Currency.EUR;
            var full = h.Start(); var work = h.Work(); await Wait(h.Store.Entered[0].Task);
            var notices = 0; h.Watch(false, nameof(h.Vm.IsSaving), () => notices++);
            h.Vm.IsSaving = true;
            var current = InputStamp(h.Vm); var duplicate = h.Start(); await duplicate;
            Assert.Equal(0, notices); Assert.Same(work, h.Vm.LastSaveOperation); Assert.Same(current, InputStamp(h.Vm));
            Assert.Equal(1, h.Store.Saves); Assert.False(full.IsCompleted); Assert.True(h.Vm.IsSaving);
            Assert.False(h.Vm.SaveCommand.CanExecute(null)); Assert.False(h.Vm.DiscardCommand.CanExecute(null));
            Assert.Same(full, work.ActualFullTask); Assert.Same(full, work.Frame.ActualFullTask);
            Assert.Same(h.Store, work.OriginalService); Assert.Same(h.Store.Returned[0].Task, work.OriginalServiceTask);
            Assert.NotSame(work.OriginalServiceTask, work.ActualServiceTask);
            h.Store.Release(0); await full;
            Assert.True(work.ReturnObserved); Assert.True(work.Frame.OriginalReturnObserved);
            Assert.Same(h.Store.Values[0], work.ActualReturnedValue); Assert.Same(work.ActualReturnedValue, work.Frame.ActualReturnedValue);
            Assert.Equal("Original submitted name", h.Vm.DisplayName); Assert.Equal(Currency.EUR, h.Vm.PreferredCurrency);
            Assert.False(h.Vm.IsSaving); Assert.False(h.Vm.IsDirty); Assert.True(h.Vm.SaveCommand.CanExecute(null));
            Assert.Null(work.FirstFailure); Assert.Null(work.OpeningCleanupFailure);
            h.Vm.DisplayName = "Later raw draft"; Assert.True(h.Vm.DiscardCommand.CanExecute(null));
            h.Vm.DiscardCommand.Execute(null); Assert.Equal("Original submitted name", h.Vm.DisplayName); Assert.Equal(1, h.Store.Saves);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaFact]
    public async Task EqualFalseAndActualDiscardDuringOpeningChangingPreserveTheOriginalReservationAndRawReceipt()
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Vm.DisplayName = "Original reservation"; var fired = false;
            LocalProfileViewModel.ProfileSaveOperation? original = null; object? originalSnapshot = null; object? originalInput = null;
            h.Watch(true, nameof(h.Vm.IsSaving), () =>
            {
                if (fired || h.Vm.IsSaving) return; fired = true; original = h.Work();
                originalSnapshot = InputStamp(h.Vm);
                originalInput = InputStamp(h.Vm);
                h.Vm.IsSaving = false; h.Vm.DiscardCommand.Execute(null);
                Assert.Equal("Original reservation", h.Vm.DisplayName); Assert.Same(original, h.Vm.LastSaveOperation);
                Assert.Same(originalSnapshot, InputStamp(h.Vm));
            });
            var full = h.Start(); await Wait(h.Store.Entered[0].Task);
            Assert.True(fired); Assert.Same(original, h.Work());
            // Retaining the actual full Task advances action facts, while this exact raw input remains current.
            Assert.Equal(((FormRecoverySession<LocalProfileRawForm>.OwnedInputStamp)originalInput!).InputVersion,
                InputStamp(h.Vm).InputVersion);
            Assert.Equal(1, h.Store.Saves); Assert.True(h.Vm.IsSaving); Assert.False(full.IsCompleted);
            h.Store.Release(0); await full; Assert.False(h.Vm.IsSaving); Assert.True(original!.ReturnObserved);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task TrueSavingOpeningChangingOrChangedFailureReleasesItsOriginalReservationWithoutAServiceCall(bool changed)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Vm.DisplayName = "Original true-opening draft"; h.Vm.PreferredCurrency = Currency.EUR;
            var failure = new InvalidOperationException("original true-saving opening notice"); var fired = false;
            object? captured = null;
            h.Watch(!changed, nameof(h.Vm.IsSaving), () =>
            {
                if (fired) return; fired = true; captured = InputStamp(h.Vm);
                Assert.Equal(changed, h.Vm.IsSaving); throw failure;
            });
            var full = h.Start(); Assert.Same(failure, await h.FailureAsync(full)); var work = h.Work();
            Assert.True(fired); Assert.False(h.Vm.IsSaving); Assert.True(h.Vm.SaveCommand.CanExecute(null));
            Assert.Equal(0, h.Store.Saves); Assert.Null(work.ActualServiceTask); Assert.Null(work.OriginalServiceTask);
            Assert.Same(full, work.ActualFullTask); Assert.Same(full, work.Frame.ActualFullTask);
            Assert.Same(failure, work.FirstFailure); Assert.Same(h.Vm, work.FirstFailureReceiver);
            Assert.Same(failure, work.Frame.FirstFailure); Assert.Single(work.Frame.Failures);
            Assert.False(work.ReturnObserved); Assert.Null(work.OpeningCleanupFailure);
            Assert.Equal("Original true-opening draft", h.Vm.DisplayName); Assert.Equal(Currency.EUR, h.Vm.PreferredCurrency);
            // Recording the original failure/full Task advances the snapshot, without replacing its raw input.
            Assert.Equal(((FormRecoverySession<LocalProfileRawForm>.OwnedInputStamp)captured!).InputVersion,
                InputStamp(h.Vm).InputVersion);
            var next = h.Start(); await Wait(h.Store.Entered[0].Task); Assert.NotSame(work, h.Work());
            h.Store.Release(0); await next; Assert.Equal(1, h.Store.Saves); Assert.False(h.Vm.IsSaving);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task OpeningAndReleaseFailuresRetainOriginalFirstAndBothErrorsWithoutEnteringTheService(bool changed)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Vm.DisplayName = "Keep opening draft"; h.Vm.SaveMessage = "Earlier feedback";
            var opening = new InvalidOperationException("original saving opening observer");
            var release = new InvalidOperationException("later saving release observer");
            var opened = false; var cleaned = false;
            h.Watch(!changed, nameof(h.Vm.SaveMessage), () =>
            { if (opened) return; opened = true; throw opening; });
            // Feedback opens after true backing, so both actual phases require mandatory false release.
            h.Watch(true, nameof(h.Vm.IsSaving), () =>
            { if (!opened || cleaned) return; cleaned = true; throw release; });
            var full = h.Start(); var error = Assert.IsType<AggregateException>(await h.FailureAsync(full)); var work = h.Work();
            Assert.Collection(error.InnerExceptions, value => Assert.Same(opening, value), value => Assert.Same(release, value));
            Assert.True(opened); Assert.True(cleaned); Assert.Equal(0, h.Store.Saves); Assert.False(h.Vm.IsSaving);
            Assert.Same(opening, work.FirstFailure); Assert.Same(h.Vm, work.FirstFailureReceiver);
            Assert.Same(opening, work.Frame.FirstFailure); Assert.Equal(2, work.Frame.Failures.Count);
            Assert.Same(release, work.OpeningCleanupFailure); Assert.Null(work.OriginalServiceTask); Assert.Null(work.ActualServiceTask);
            Assert.False(work.ReturnObserved); Assert.Equal("Keep opening draft", h.Vm.DisplayName);
            var retry = h.Start(); await Wait(h.Store.Entered[0].Task); h.Store.Release(0); await retry;
            Assert.False(h.Vm.IsSaving); Assert.Equal(1, h.Store.Saves);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData("Changing")] [InlineData("Changed")] [InlineData("SaveAvailability")]
    public async Task KnownReturnedSaveSurvivesAReleaseNotificationFailureAndMandatoryFalseAllowsRecovery(string boundary)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Vm.DisplayName = "Known committed profile"; var full = h.Start(); var work = h.Work();
            await Wait(h.Store.Entered[0].Task); var release = new InvalidOperationException("original false notifier"); var fired = false;
            var saveNotices = 0; var discardNotices = 0;
            h.WatchCommand(true, () => { if (work.ReturnObserved && !h.Vm.IsSaving) saveNotices++; });
            h.WatchCommand(false, () => { if (work.ReturnObserved && !h.Vm.IsSaving) discardNotices++; });
            void Fail()
            {
                if (fired || !work.ReturnObserved || (boundary == "Changing" ? !h.Vm.IsSaving : h.Vm.IsSaving)) return;
                fired = true; throw release;
            }
            if (boundary == "SaveAvailability") h.WatchCommand(true, Fail);
            else h.Watch(boundary == "Changing", nameof(h.Vm.IsSaving), Fail);
            h.Store.Release(0); Assert.Same(release, await h.FailureAsync(full));
            Assert.True(fired); Assert.False(h.Vm.IsSaving); Assert.True(work.ReturnObserved); Assert.True(work.Frame.OriginalReturnObserved);
            Assert.True(work.OriginalServiceTask!.IsCompletedSuccessfully); Assert.True(work.ActualServiceTask!.IsCompletedSuccessfully);
            Assert.Same(h.Store.Values[0], work.ActualReturnedValue); Assert.Equal("Known committed profile", h.Vm.SavedDisplayName);
            Assert.Same(release, work.FirstFailure); Assert.Same(release, work.Frame.FirstFailure); Assert.Null(work.OpeningCleanupFailure);
            Assert.True(saveNotices > 0); Assert.True(discardNotices > 0);
            h.Vm.DisplayName = "Explicit recovered save"; var recovered = h.Start(); await Wait(h.Store.Entered[1].Task);
            h.Store.Release(1); await recovered; Assert.Equal(2, h.Store.Saves); Assert.False(h.Vm.IsSaving);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaFact]
    public async Task AnActualDiscardFromReleasedFalseChangedRestoresTheKnownBaselineWithoutAnotherSave()
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Vm.DisplayName = "Committed A"; h.Vm.PreferredCurrency = Currency.EUR;
            var full = h.Start(); var work = h.Work(); await Wait(h.Store.Entered[0].Task);
            h.Vm.DisplayName = "Later unfinished B"; h.Vm.PreferredCurrency = Currency.USD; var fired = false;
            h.Watch(false, nameof(h.Vm.IsSaving), () =>
            {
                if (fired || h.Vm.IsSaving || !work.ReturnObserved) return; fired = true;
                Assert.True(h.Vm.DiscardCommand.CanExecute(null)); h.Vm.DiscardCommand.Execute(null);
            });
            h.Store.Release(0); await full;
            Assert.True(fired); Assert.True(work.ReturnObserved); Assert.Equal(1, h.Store.Saves);
            Assert.Equal("Committed A", h.Vm.DisplayName); Assert.Equal(Currency.EUR, h.Vm.PreferredCurrency);
            Assert.False(h.Vm.IsDirty); Assert.False(h.Vm.IsSaving); Assert.Same(work, h.Vm.LastSaveOperation);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData("Changed")] [InlineData("SaveAvailability")] [InlineData("DiscardAvailability")]
    public async Task ANewSaveFromTheReleasedNotificationTailRemainsTheOnlyCurrentSavingOwner(string boundary)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Vm.DisplayName = "Committed A"; var a = h.Start(); var original = h.Work(); await Wait(h.Store.Entered[0].Task);
            var fired = false; Task? b = null; LocalProfileViewModel.ProfileSaveOperation? next = null;
            void StartB()
            {
                if (fired || h.Vm.IsSaving || !original.ReturnObserved) return; fired = true;
                h.Vm.DisplayName = "Pending B"; h.Vm.PreferredCurrency = Currency.USD;
                b = h.Start(); next = h.Work();
            }
            if (boundary == "Changed") h.Watch(false, nameof(h.Vm.IsSaving), StartB);
            else h.WatchCommand(boundary == "SaveAvailability", StartB);
            h.Store.Release(0); await a; await Wait(h.Store.Entered[1].Task);
            Assert.True(fired); Assert.NotNull(b); Assert.NotSame(original, next); Assert.Same(next, h.Vm.LastSaveOperation);
            Assert.True(h.Vm.IsSaving); Assert.False(b!.IsCompleted); Assert.Equal("Pending B", h.Vm.DisplayName);
            Assert.True(original.ReturnObserved); Assert.Same(h.Store.Values[0], original.ActualReturnedValue);
            Assert.Same(b, next!.ActualFullTask); Assert.False(next.ReturnObserved); Assert.Equal(2, h.Store.Saves);
            h.Store.Release(1); await b; Assert.False(h.Vm.IsSaving); Assert.Equal("Pending B", h.Vm.SavedDisplayName);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaFact]
    public async Task UnequalSavingABAFromOpeningRetiresAWithoutEnteringItsServiceOrClearingB()
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Vm.DisplayName = "A must not enter"; var fired = false; Task? b = null;
            LocalProfileViewModel.ProfileSaveOperation? original = null;
            h.Watch(false, nameof(h.Vm.IsSaving), () =>
            {
                if (fired || !h.Vm.IsSaving) return; fired = true; original = h.Work();
                h.Vm.IsSaving = false; h.Vm.DisplayName = "Actual B"; b = h.Start();
            });
            var a = h.Start(); await a; await Wait(h.Store.Entered[0].Task); var next = h.Work();
            Assert.True(fired); Assert.NotSame(original, next); Assert.True(h.Vm.IsSaving); Assert.False(b!.IsCompleted);
            Assert.Null(original!.ActualServiceTask); Assert.Null(original.OriginalServiceTask); Assert.False(original.ReturnObserved);
            Assert.Equal(1, h.Store.Saves); Assert.Equal("Actual B", h.Store.Arguments[0].Name);
            h.Store.Release(0); await b; Assert.True(next.ReturnObserved); Assert.False(h.Vm.IsSaving);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData("ValidationTarget")] [InlineData("SaveMessage")]
    public async Task OpeningFeedbackChangingCannotCommitOverANewOwnerOrItsLaterFeedback(string property)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Vm.DisplayName = "A feedback"; h.Vm.ValidationTarget = "Earlier target"; h.Vm.SaveMessage = "Earlier message";
            var fired = false; Task? b = null; LocalProfileViewModel.ProfileSaveOperation? original = null;
            h.Watch(true, property, () =>
            {
                if (fired) return; fired = true; original = h.Work(); h.Vm.IsSaving = false;
                h.Vm.DisplayName = "B feedback"; b = h.Start();
                h.Vm.ValidationTarget = "B owns target"; h.Vm.SaveMessage = "B owns message";
            });
            var a = h.Start(); await a; await Wait(h.Store.Entered[0].Task); var next = h.Work();
            Assert.True(fired); Assert.NotSame(original, next); Assert.True(h.Vm.IsSaving); Assert.False(b!.IsCompleted);
            Assert.Equal("B owns target", h.Vm.ValidationTarget); Assert.Equal("B owns message", h.Vm.SaveMessage);
            Assert.Null(original!.OriginalServiceTask); Assert.False(original.ReturnObserved); Assert.Equal(1, h.Store.Saves);
            h.Store.Release(0); await b; Assert.True(next.ReturnObserved); Assert.False(h.Vm.IsSaving);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaFact]
    public async Task StopJoinsTheOriginalPendingSaveAndItsNormalReturnStillHasAKnownReceipt()
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Vm.DisplayName = "Original stop submission"; var full = h.Start(); var work = h.Work();
            await Wait(h.Store.Entered[0].Task); var cleanup = new PresentationCleanup();
            var stop = h.Vm.BeginStop(cleanup); h.Tasks.Add(stop); cleanup.ThrowIfFailed();
            Assert.False(stop.IsCompleted); Assert.False(full.IsCompleted); Assert.False(work.OriginalServiceTask!.IsCompleted);
            Assert.False(h.Vm.SaveCommand.CanExecute(null)); var refused = h.Start(); await refused;
            Assert.Same(work, h.Vm.LastSaveOperation); Assert.Equal(1, h.Store.Saves);
            h.Store.Release(0); await full; await stop;
            Assert.True(work.ReturnObserved); Assert.True(work.Frame.OriginalReturnObserved); Assert.False(h.Vm.IsSaving);
            Assert.Same(h.Store.Values[0], work.ActualReturnedValue); Assert.Same(full, work.Frame.ActualFullTask);
            Assert.Same(stop, h.Vm.BeginStop(cleanup));
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaFact]
    public async Task UnknownServiceFailureRemainsTheOriginalFirstWhenReleaseAlsoFails()
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Vm.DisplayName = "Unknown original save"; var full = h.Start(); var work = h.Work();
            await Wait(h.Store.Entered[0].Task); var service = new InvalidOperationException("no original DTO return");
            var release = new InvalidOperationException("later release failure"); var fired = false;
            h.Watch(true, nameof(h.Vm.IsSaving), () => { if (fired || !h.Vm.IsSaving) return; fired = true; throw release; });
            h.Store.Fail(0, service); Assert.Same(release, await h.FailureAsync(full));
            Assert.Same(service, await h.FailureAsync(work.OriginalServiceTask!));
            Assert.False(work.ReturnObserved); Assert.False(work.Frame.OriginalReturnObserved); Assert.Null(work.ActualReturnedValue);
            Assert.Same(service, work.FirstFailure); Assert.Same(service, work.Frame.FirstFailure);
            Assert.Same(work.OriginalServiceTask, work.FirstFailureReceiver); Assert.Equal(2, work.Frame.Failures.Count);
            Assert.Null(work.OpeningCleanupFailure); Assert.False(h.Vm.IsSaving); Assert.Equal(1, h.Store.Saves);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    private static FormRecoverySession<LocalProfileRawForm>.OwnedInputStamp InputStamp(LocalProfileViewModel profile)
    {
        Assert.True(profile.FormRecovery.TryGetOwnedInputStamp(out var stamp)); return stamp!;
    }
    private static Task Wait(Task task) => task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    private sealed class Host
    {
        internal Store Store { get; } = new();
        internal LocalProfileViewModel Vm { get; }
        internal List<Task?> Tasks { get; } = [];
        private readonly List<Action> _detach = [];
        private readonly List<LocalProfileViewModel.ProfileSaveOperation> _work = [];
        private readonly HashSet<Exception> _observed = new(ReferenceEqualityComparer.Instance);
        private Host() => Vm = new(new AppInfo(), new Initialization(), Store, new Accessibility(), NullLogger<LocalProfileViewModel>.Instance);
        internal static async Task<Host> OpenAsync()
        {
            var h = new Host();
            try
            {
                var initialize = h.Vm.InitializeCommand.ExecuteAsync(null); h.Tasks.Add(initialize); await initialize;
                Assert.True(h.Vm.IsReady); Assert.False(h.Vm.IsSaving); Assert.False(h.Vm.IsDirty); return h;
            }
            catch (Exception first) { await h.FinishAsync(first); throw; }
        }
        internal Task Start()
        {
            var actual = Vm.SaveCommand.ExecuteAsync(null); Tasks.Add(actual); Retain(); return actual;
        }
        internal LocalProfileViewModel.ProfileSaveOperation Work()
        {
            var work = Assert.IsType<LocalProfileViewModel.ProfileSaveOperation>(Vm.LastSaveOperation);
            if (!_work.Contains(work)) _work.Add(work); return work;
        }
        internal void Watch(bool changing, string property, Action action)
        {
            if (changing)
            {
                PropertyChangingEventHandler listener = (_, args) => { if (args.PropertyName == property) action(); };
                Vm.PropertyChanging += listener; _detach.Add(() => Vm.PropertyChanging -= listener);
            }
            else
            {
                PropertyChangedEventHandler listener = (_, args) => { if (args.PropertyName == property) action(); };
                Vm.PropertyChanged += listener; _detach.Add(() => Vm.PropertyChanged -= listener);
            }
        }
        internal void WatchCommand(bool save, Action action)
        {
            var command = save ? (System.Windows.Input.ICommand)Vm.SaveCommand : Vm.DiscardCommand;
            EventHandler listener = (_, _) => action(); command.CanExecuteChanged += listener;
            _detach.Add(() => command.CanExecuteChanged -= listener);
        }
        internal async Task<Exception> FailureAsync(Task task)
        {
            var error = await Record.ExceptionAsync(() => task); Assert.NotNull(error); _observed.Add(error!); return error!;
        }
        private void Retain()
        {
            if (Vm.LastSaveOperation is { } work && !_work.Contains(work)) _work.Add(work);
            Tasks.Add(Vm.InitializeCommand.ExecutionTask); Tasks.Add(Vm.SaveCommand.ExecutionTask);
        }
        internal async Task FinishAsync(Exception? first)
        {
            Retain(); var cleanup = new PresentationCleanup(first); var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            var seen = new HashSet<Exception>(_observed, ReferenceEqualityComparer.Instance); if (first is not null) seen.Add(first);
            cleanup.Attempt(Store.ReleaseAll); // Release every independent service response BEFORE any original task joins.
            Task? stop = null; cleanup.Attempt(() => stop = Vm.BeginStop(cleanup)); Tasks.Add(stop);
            async Task Join(Task? task)
            {
                if (task is null || !joined.Add(task)) return;
                try { await task; }
                catch (Exception error) { if (seen.Add(error)) cleanup.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
            }
            foreach (var task in Tasks.ToArray()) await Join(task);
            Retain();
            foreach (var task in Tasks.ToArray()) await Join(task);
            foreach (var work in _work) { await Join(work.ActualFullTask); await Join(work.ActualServiceTask); await Join(work.OriginalServiceTask); }
            foreach (var task in Store.OriginalTasks) await Join(task);
            foreach (var detach in _detach) cleanup.Attempt(detach);
            cleanup.Attempt(Vm.Dispose); cleanup.ThrowIfFailed();
        }
    }
    private sealed class Store : ILocalProfileService
    {
        private readonly object _gate = new();
        private readonly AppProfileDto _initial = new(Guid.NewGuid(), "Saved original name", Currency.INR, DateTime.UnixEpoch);
        private bool _released;
        internal int Saves { get; private set; }
        internal TaskCompletionSource[] Entered { get; } = [Signal(), Signal()];
        internal TaskCompletionSource<AppProfileDto>[] Returned { get; } = [Reply(), Reply()];
        internal List<(string Name, Currency Currency)> Arguments { get; } = [];
        internal List<AppProfileDto> Values { get; } = [];
        internal List<Task<AppProfileDto>> OriginalTasks { get; } = [];
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(_initial);
        public Task<AppProfileDto> SaveAsync(string name, Currency currency, CancellationToken ct = default)
        {
            lock (_gate)
            {
                var index = Saves++; Arguments.Add((name, currency));
                var value = _initial with { DisplayName = name.Trim(), PreferredCurrency = currency }; Values.Add(value);
                if (index >= Returned.Length) throw new InvalidOperationException("Unexpected third save entry");
                var original = Returned[index].Task; OriginalTasks.Add(original); Entered[index].TrySetResult();
                if (_released) Returned[index].TrySetResult(value); return original;
            }
        }
        internal void Release(int index) { lock (_gate) Returned[index].TrySetResult(Values[index]); }
        internal void Fail(int index, Exception error) { lock (_gate) Returned[index].TrySetException(error); }
        internal void ReleaseAll()
        {
            lock (_gate)
            {
                _released = true;
                for (var index = 0; index < Values.Count && index < Returned.Length; index++) Returned[index].TrySetResult(Values[index]);
            }
        }
        private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        private static TaskCompletionSource<AppProfileDto> Reply() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private sealed class Initialization : IDatabaseInitializationService
    { public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask; }
    private sealed class AppInfo : IAppInfoService
    { public AppStatusDto GetStatus() => new("Synthetic Profile fixture", "0.0.0", string.Empty); }
    private sealed class Accessibility : IAccessibilityService
    {
        public double FontScale => 1;
        public event EventHandler? FontScaleChanged { add { } remove { } }
    }
}

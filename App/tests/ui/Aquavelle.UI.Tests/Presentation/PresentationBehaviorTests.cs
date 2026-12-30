// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Assistant.Core;
using Aquavelle.Presentation.Assistant;
using Aquavelle.Presentation.Preferences;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Innvt.Framework.Abstractions.Presentation;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Platform.Desktop.Presentation;

namespace Aquavelle.UI.Tests.Presentation;

public sealed class PresentationBehaviorTests
{
    [Fact]
    public async Task PreferencesRoundTripWithoutChangingSiblingDatabase()
    {
        var directory = Path.Combine(Path.GetTempPath(), "aquavelle-presentation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var database = Path.Combine(directory, "aquavelle.db");
            var original = new byte[] { 7, 19, 23, 41 };
            await File.WriteAllBytesAsync(database, original, TestContext.Current.CancellationToken);
            var store = new JsonPresentationPreferenceStore(Path.Combine(directory, "presentation.json"));
            var preferences = new PresentationPreferences(AppearanceMode.Dark, MaterialMode.Solid, true, false);
            await store.SaveAsync(preferences, TestContext.Current.CancellationToken);
            Assert.Equal(preferences, await store.LoadAsync(TestContext.Current.CancellationToken));
            Assert.Equal(original, await File.ReadAllBytesAsync(database, TestContext.Current.CancellationToken));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task FuturePreferenceFormatIsPreservedOnReadAndSave()
    {
        var path = Path.Combine(Path.GetTempPath(), "aquavelle-future-prefs-" + Guid.NewGuid().ToString("N") + ".json");
        const string future = "{\"Version\":99,\"Appearance\":2,\"FutureValue\":\"kept\"}";
        try
        {
            await File.WriteAllTextAsync(path, future, TestContext.Current.CancellationToken);
            var store = new JsonPresentationPreferenceStore(path);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(new(), TestContext.Current.CancellationToken));
            Assert.Equal(future, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DisposedAppearanceIgnoresLatePreferenceLoad()
    {
        var completion = new TaskCompletionSource<PresentationPreferences>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new MemoryStore { Load = completion.Task };
        var viewModel = new AppearanceViewModel(store, new ManualVisualEnvironment());
        var initialization = viewModel.InitializeAsync();
        viewModel.Dispose();
        completion.SetResult(new(AppearanceMode.Dark));
        await initialization;
        Assert.Equal(AppearanceMode.System, viewModel.Appearance);
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public async Task SystemReductionsOverrideRequestedMaterialAndMotion()
    {
        using var viewModel = new AppearanceViewModel(new MemoryStore(), new ReducedEnvironment());
        await viewModel.InitializeAsync();
        Assert.Equal(MaterialMode.Glass, viewModel.Material);
        Assert.False(viewModel.ReduceMotion);
        Assert.True(viewModel.EffectiveSolid);
        Assert.True(viewModel.EffectiveReduceMotion);
        Assert.True(viewModel.IsHighContrast);
    }

    [AvaloniaFact]
    public async Task LoadingPreferencesAndInactiveHostStayMotionlessWithoutChangingUserChoice()
    {
        var completion = new TaskCompletionSource<PresentationPreferences>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new MemoryStore { Load = completion.Task };
        var environment = new ManualVisualEnvironment();
        using var viewModel = new AppearanceViewModel(store, environment);

        Assert.True(viewModel.IsLoading);
        Assert.True(environment.Snapshot.IsObservationCurrent); // Explicit manual policy, not a native receipt.
        Assert.True(viewModel.IsActive);
        Assert.False(viewModel.IsHighContrast);
        Assert.Equal(MaterialMode.Glass, viewModel.Material);
        Assert.True(viewModel.EffectiveReduceMotion);
        Assert.False(viewModel.EffectiveSolid); // Loading alone does not request a solid surface.
        var initialization = viewModel.InitializeAsync();
        environment.SetActive(false);
        Assert.False(viewModel.EffectiveSolid);
        completion.SetResult(new PresentationPreferences(ReduceMotion: false));
        await initialization;

        Assert.False(viewModel.IsLoading);
        Assert.False(viewModel.ReduceMotion);
        Assert.True(viewModel.EffectiveReduceMotion);
        environment.SetActive(true);
        Assert.False(viewModel.EffectiveReduceMotion);
        environment.SetActive(false);
        Assert.True(viewModel.EffectiveReduceMotion);
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public void InvalidLongActionSearchRetainsWholeInputAndExecutionStatusWithoutExecutingAnything()
    {
        var calls = 0;
        using var adapter = new AssistantPanelViewModel(new AquavelleAssistant(new CapabilityRegistry([
            new DelegateCapabilityHandler(new("app.status", "Check status", "Inspect local status"),
                () => CapabilityAvailability.Ready, _ =>
                {
                    calls++;
                    return Task.FromResult(CapabilityResult.Succeeded("Ready"));
                })])));
        var originalStatus = adapter.StatusMessage;
        var query = new string('x', 1000);
        adapter.SearchText = query;
        Assert.Equal(query, adapter.SearchText);
        Assert.True(adapter.HasSearchValidation);
        Assert.NotEmpty(adapter.SearchValidationMessage);
        Assert.False(adapter.HasNoMatches);
        Assert.Empty(adapter.Actions);
        Assert.Equal(originalStatus, adapter.StatusMessage);
        Assert.Equal(0, calls);
        adapter.SearchText = "Check";
        Assert.False(adapter.HasSearchValidation);
        Assert.Empty(adapter.SearchValidationMessage);
        Assert.Single(adapter.Actions);
        Assert.Equal(originalStatus, adapter.StatusMessage);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("e\u0301")]
    [InlineData("🇮🇳")]
    [InlineData("👩‍👩‍👧‍👦")]
    public void ActionSearchAcceptsWholeCommittedClustersAt256Graphemes(string cluster)
    {
        var query = new string('x', 255) + cluster;
        using var adapter = new AssistantPanelViewModel(new AquavelleAssistant(new CapabilityRegistry([
            new DelegateCapabilityHandler(new("app.search", "Search", query), () => CapabilityAvailability.Ready,
                _ => Task.FromResult(CapabilityResult.Succeeded("Done")))])));
        adapter.SearchText = query;
        Assert.Equal(query, adapter.SearchText);
        Assert.False(adapter.HasSearchValidation);
        Assert.Single(adapter.Actions);
    }

    [Theory]
    [InlineData(0xD800)]
    [InlineData(0xDC00)]
    public void InvalidCommittedSurrogatesRemainEditableWithoutSearchOrStatusException(int codeUnit)
    {
        var query = new string((char)codeUnit, 1);
        using var adapter = new AssistantPanelViewModel(new AquavelleAssistant(new CapabilityRegistry([])));
        var status = adapter.StatusMessage;
        adapter.SearchText = query;
        Assert.Equal(query, adapter.SearchText);
        Assert.True(adapter.HasSearchValidation);
        Assert.False(adapter.HasNoMatches);
        Assert.Empty(adapter.Actions);
        Assert.Equal(status, adapter.StatusMessage);
        adapter.SearchText = "";
        Assert.False(adapter.HasSearchValidation);
        Assert.Equal(status, adapter.StatusMessage);
    }

    [AvaloniaTheory]
    [InlineData(nameof(AssistantPanelViewModel.SearchValidationMessage), false, false)]
    [InlineData(nameof(AssistantPanelViewModel.SearchValidationMessage), true, false)]
    [InlineData(nameof(AssistantPanelViewModel.Actions), false, false)]
    [InlineData(nameof(AssistantPanelViewModel.Actions), true, false)]
    [InlineData(nameof(AssistantPanelViewModel.SearchValidationMessage), false, true)]
    [InlineData(nameof(AssistantPanelViewModel.SearchValidationMessage), true, true)]
    [InlineData(nameof(AssistantPanelViewModel.Actions), false, true)]
    [InlineData(nameof(AssistantPanelViewModel.Actions), true, true)]
    public void SearchPublicationKeepsTheLatestPublicQueryAcrossObserverReentry(string property, bool changed, bool aba)
    {
        var executions = 0;
        using var panel = CreateSearchPublicationPanel(execute: () => executions++);
        var originalStatus = panel.StatusMessage;
        var invalid = new string('x', 257);
        IReadOnlyList<AssistantActionViewModel>? latest = null;
        var armed = true;
        void Reenter(string? name, bool after)
        {
            if (!armed || name != property || after != changed) return;
            armed = false;
            panel.SearchText = "Beta";
            if (aba) panel.SearchText = invalid;
            latest = panel.Actions;
        }
        panel.PropertyChanging += (_, args) => Reenter(args.PropertyName, false);
        panel.PropertyChanged += (_, args) => Reenter(args.PropertyName, true);

        panel.SearchText = invalid;

        Assert.False(armed);
        Assert.Equal(aba ? invalid : "Beta", panel.SearchText);
        Assert.Same(latest, panel.Actions);
        Assert.Equal(aba, panel.HasSearchValidation);
        if (aba) Assert.Empty(panel.Actions);
        else Assert.Equal("Beta", Assert.Single(panel.Actions).Label);
        Assert.Equal(originalStatus, panel.StatusMessage);
        Assert.Equal(0, executions);
    }

    [AvaloniaTheory]
    [InlineData("availability", false)]
    [InlineData("icon", false)]
    [InlineData("mark", false)]
    [InlineData("availability", true)]
    [InlineData("icon", true)]
    [InlineData("mark", true)]
    public void SearchPreparationCannotPublishAnOlderAvailabilityOrIconResult(string boundary, bool aba)
    {
        AssistantPanelViewModel? panel = null;
        IReadOnlyList<AssistantActionViewModel>? latest = null;
        var armed = false;
        var executions = 0;
        using var owned = CreateSearchPublicationPanel(at =>
        {
            if (!armed || at != boundary) return;
            armed = false;
            panel!.SearchText = "Beta";
            if (aba) panel.SearchText = "Alpha";
            latest = panel.Actions;
        }, () => executions++);
        panel = owned;
        var originalStatus = panel.StatusMessage;
        armed = true;

        panel.SearchText = "Alpha";

        Assert.False(armed);
        Assert.Equal(aba ? "Alpha" : "Beta", panel.SearchText);
        Assert.Same(latest, panel.Actions);
        Assert.Equal(aba ? "Alpha" : "Beta", Assert.Single(panel.Actions).Label);
        Assert.False(panel.HasSearchValidation);
        Assert.Equal(originalStatus, panel.StatusMessage);
        Assert.Equal(0, executions);
    }

    [AvaloniaTheory]
    [InlineData("changing")]
    [InlineData("changed")]
    [InlineData("availability")]
    [InlineData("icon")]
    [InlineData("mark")]
    public void SearchReentryRetainsTheOriginalRawFailureAndNewerResults(string boundary)
    {
        AssistantPanelViewModel? panel = null;
        var armed = false;
        var original = new InvalidOperationException("original search observer failure");
        void Reenter(string at)
        {
            if (!armed || at != boundary) return;
            armed = false;
            panel!.SearchText = "Beta";
            throw original;
        }
        using var owned = CreateSearchPublicationPanel(Reenter);
        panel = owned;
        panel.PropertyChanging += (_, args) =>
        { if (args.PropertyName == nameof(panel.SearchValidationMessage)) Reenter("changing"); };
        panel.PropertyChanged += (_, args) =>
        { if (args.PropertyName == nameof(panel.SearchValidationMessage)) Reenter("changed"); };
        var originalStatus = panel.StatusMessage;
        armed = true;
        var query = boundary is "changing" or "changed" ? new string('x', 257) : "Alpha";

        Assert.Same(original, Assert.Throws<InvalidOperationException>(() => panel.SearchText = query));

        Assert.False(armed);
        Assert.Equal("Beta", panel.SearchText);
        Assert.Equal("Beta", Assert.Single(panel.Actions).Label);
        Assert.False(panel.HasSearchValidation);
        Assert.Equal(originalStatus, panel.StatusMessage);
        panel.SearchText = "Alpha"; // A new genuine query can begin after the received failure.
        Assert.Equal("Alpha", Assert.Single(panel.Actions).Label);
    }

    [AvaloniaFact]
    public void PublicSearchOutputSettersKeepTheirTypesEqualityAndNewerOwnership()
    {
        AssistantPanelViewModel? panel = null;
        var armed = false;
        IReadOnlyList<AssistantActionViewModel> manual =
        [new("Manual", "Explicit public output", "Available", true,
            new CommunityToolkit.Mvvm.Input.AsyncRelayCommand(() => Task.CompletedTask), "check")];
        using var owned = CreateSearchPublicationPanel(at =>
        {
            if (!armed || at != "availability") return;
            armed = false;
            panel!.SearchValidationMessage = "Manual validation";
            panel.Actions = manual;
        });
        panel = owned;
        armed = true;

        panel.SearchText = "Alpha";

        Assert.False(armed);
        Assert.Equal("Alpha", panel.SearchText);
        Assert.Equal("Manual validation", panel.SearchValidationMessage);
        Assert.NotSame(manual, panel.Actions);
        Assert.Same(manual[0], Assert.Single(panel.Actions));
        var notifications = 0;
        panel.PropertyChanging += (_, _) => notifications++;
        panel.PropertyChanged += (_, _) => notifications++;
        panel.SearchValidationMessage = panel.SearchValidationMessage;
        panel.Actions = panel.Actions;
        Assert.Equal(0, notifications); // The original generated setters suppress equal values.
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void SearchPreparationStopsPublishingAfterItsOriginalUiOwnerCloses(bool dispose)
    {
        AssistantPanelViewModel? panel = null;
        var armed = false;
        using var owned = CreateSearchPublicationPanel(at =>
        {
            if (!armed || at != "availability") return;
            armed = false;
            if (dispose) panel!.Dispose();
            else panel!.SealInteractiveAdmission();
        });
        panel = owned;
        var previous = panel.Actions;
        var previousValidation = panel.SearchValidationMessage;
        armed = true;

        panel.SearchText = "Alpha";

        Assert.False(armed);
        Assert.Equal("Alpha", panel.SearchText);
        Assert.Same(previous, panel.Actions);
        Assert.Equal(previousValidation, panel.SearchValidationMessage);
    }

    [Fact]
    public async Task NonvisualAssistantStopAndDisposeAllowALaterSerializedThreadTurn()
    {
        using var panel = CreateSearchPublicationPanel();
        var constructorThread = Environment.CurrentManagedThreadId;
        var rows = panel.Actions;
        // This model has no selected visual publisher and no native receiver callbacks.
        var original = Task.Factory.StartNew(() =>
        {
            Assert.NotEqual(constructorThread, Environment.CurrentManagedThreadId);
            var failures = new PresentationCleanup();
            var settled = panel.BeginStop(failures);
            Assert.Same(settled, panel.BeginStop(failures));
            Assert.True(settled.IsCompleted);
            failures.ThrowIfFailed();
            panel.Dispose(); panel.Dispose();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await original; // Join this exact started turn before the original model leaves scope.
        Assert.Same(rows, panel.Actions);
    }

    [AvaloniaTheory]
    [InlineData("query", false)]
    [InlineData("query", true)]
    [InlineData("actions", false)]
    [InlineData("validation", false)]
    public async Task AcceptedWorkingSnapshotCompletesBeforeRefreshingTheLatestQuery(string reentry, bool aba)
    {
        var returned = new TaskCompletionSource<CapabilityResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var panel = CreateRunningSearchPublicationPanel(returned.Task, () => calls++);
        var view = new Aquavelle.Presentation.Controls.AssistantPanel { DataContext = panel };
        var window = new Window { Content = view, Width = 390, Height = 800 };
        var command = panel.Actions[0].ExecuteCommand;
        Task? actual = null; Exception? first = null; var armed = true; var completedWorking = 0;
        panel.PropertyChanged += (_, args) =>
        {
            if (!armed || args.PropertyName != nameof(panel.State) || panel.State != AssistantState.Working) return;
            armed = false;
            if (reentry == "query") { panel.SearchText = "Beta"; if (aba) panel.SearchText = string.Empty; }
            else if (reentry == "actions")
                panel.Actions = [new AssistantActionViewModel("Interim manual action", "Interim", "Ready", true, command, "check")];
            else panel.SearchValidationMessage = "Interim manual validation";
        };
        panel.StateChanged += (_, _) => { if (panel.State == AssistantState.Working) { completedWorking++; Assert.True(panel.IsRunning); } };
        try
        {
            window.Show(); actual = command.ExecuteAsync(null); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.False(armed); Assert.Equal(1, calls); Assert.False(actual.IsCompleted); Assert.Same(actual, command.ExecutionTask);
            Assert.Equal(AssistantState.Working, panel.State); Assert.True(panel.IsRunning); Assert.Equal(1, completedWorking);
            Assert.Equal(Aquavelle.Presentation.Localization.PresentationText.Get("shared.working.on.your.selected.local.action"), panel.StatusMessage);
            Assert.Equal(reentry == "query" && !aba ? "Beta" : string.Empty, panel.SearchText);
            Assert.Empty(panel.SearchValidationMessage);
            Assert.All(panel.Actions, row => Assert.False(row.IsAvailable));
            Assert.DoesNotContain(panel.Actions, row => row.Label == "Interim manual action");
            if (reentry == "query" && !aba) Assert.Equal("Beta", Assert.Single(panel.Actions).Label);
            else Assert.Equal(2, panel.Actions.Count);
            // Same actual static Cancel visibility binding; no unselected native row publisher is invoked here.
            Assert.True(view.FindControl<Button>("CancelLocalAction")!.IsEffectivelyVisible);
            returned.TrySetResult(CapabilityResult.Succeeded("Original returned")); await actual; Dispatcher.UIThread.RunJobs();
            Assert.False(panel.IsRunning); Assert.Same(actual, command.ExecutionTask);
        }
        catch (Exception error) { first = error; }
        finally
        {
            returned.TrySetResult(CapabilityResult.Succeeded("Original released"));
            var failures = new PresentationCleanup(first); await JoinOriginalSearchTask(actual ?? command.ExecutionTask, failures, first);
            failures.Attempt(window.Close); failures.Attempt(panel.Dispose); failures.ThrowIfFailed();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcceptedWorkingSnapshotCannotContinueAfterItsOriginalSourceStops(bool dispose)
    {
        var returned = new TaskCompletionSource<CapabilityResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var panel = CreateRunningSearchPublicationPanel(returned.Task);
        var command = panel.Actions[0].ExecuteCommand; var previousStatus = panel.StatusMessage;
        Task? actual = null; Exception? first = null; var armed = true;
        panel.PropertyChanged += (_, args) =>
        {
            if (!armed || args.PropertyName != nameof(panel.State) || panel.State != AssistantState.Working) return;
            armed = false;
            if (dispose) panel.Dispose(); else panel.SealInteractiveAdmission();
        };
        try
        {
            actual = command.ExecuteAsync(null); Dispatcher.UIThread.RunJobs();
            Assert.False(armed); Assert.False(panel.IsRunning); Assert.Equal(previousStatus, panel.StatusMessage);
            Assert.False(actual.IsCompleted); Assert.Same(actual, command.ExecutionTask);
            returned.TrySetResult(CapabilityResult.Succeeded("Original returned")); await actual; Dispatcher.UIThread.RunJobs();
            Assert.False(panel.IsRunning); Assert.Equal(previousStatus, panel.StatusMessage);
        }
        catch (Exception error) { first = error; }
        finally
        {
            returned.TrySetResult(CapabilityResult.Succeeded("Original released"));
            var failures = new PresentationCleanup(first); await JoinOriginalSearchTask(actual ?? command.ExecutionTask, failures, first);
            failures.Attempt(panel.Dispose); failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task ANewerActualCompletedSnapshotSupersedesAnEnteredWorkingSnapshot()
    {
        // Synchronous continuation deliberately delivers the real completed notification before the old State callback returns.
        var returned = new TaskCompletionSource<CapabilityResult>();
        var panel = CreateRunningSearchPublicationPanel(returned.Task);
        var command = panel.Actions[0].ExecuteCommand; Task? actual = null; Exception? first = null; var armed = true;
        panel.PropertyChanged += (_, args) =>
        {
            if (!armed || args.PropertyName != nameof(panel.State) || panel.State != AssistantState.Working) return;
            armed = false;
            var priorContext = System.Threading.SynchronizationContext.Current;
            System.Threading.SynchronizationContext.SetSynchronizationContext(null);
            try { returned.TrySetResult(CapabilityResult.Succeeded("Newer actual completion")); }
            finally { System.Threading.SynchronizationContext.SetSynchronizationContext(priorContext); }
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(AssistantState.Succeeded, panel.State);
        };
        try
        {
            actual = command.ExecuteAsync(null); Dispatcher.UIThread.RunJobs(); await actual; Dispatcher.UIThread.RunJobs();
            Assert.False(armed); Assert.Equal(AssistantState.Succeeded, panel.State); Assert.False(panel.IsRunning);
            Assert.Equal("Newer actual completion", panel.StatusMessage); Assert.Same(actual, command.ExecutionTask);
        }
        catch (Exception error) { first = error; }
        finally
        {
            returned.TrySetResult(CapabilityResult.Succeeded("Original released"));
            var failures = new PresentationCleanup(first); await JoinOriginalSearchTask(actual ?? command.ExecutionTask, failures, first);
            failures.Attempt(panel.Dispose); failures.ThrowIfFailed();
        }
    }

    private static AssistantPanelViewModel CreateRunningSearchPublicationPanel(Task<CapabilityResult> original, Action? entered = null) =>
        new(new AquavelleAssistant(new CapabilityRegistry([
            new DelegateCapabilityHandler(new("app.alpha", "Alpha", "First local action"), () => CapabilityAvailability.Ready,
                _ => { entered?.Invoke(); return original; }),
            new DelegateCapabilityHandler(new("app.beta", "Beta", "Second local action"), () => CapabilityAvailability.Ready,
                _ => Task.FromResult(CapabilityResult.Succeeded("Beta done")))])));

    private static async Task JoinOriginalSearchTask(Task? original, PresentationCleanup failures, Exception? first)
    {
        if (original is null) return;
        try { await original; }
        catch (Exception error)
        { if (!ReferenceEquals(error, first)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
    }

    private static AssistantPanelViewModel CreateSearchPublicationPanel(Action<string>? borrowed = null, Action? execute = null)
    {
        var registry = new CapabilityRegistry([
            new DelegateCapabilityHandler(new("app.alpha", "Alpha", "First local action"),
                () => { borrowed?.Invoke("availability"); return CapabilityAvailability.Ready; },
                _ => { execute?.Invoke(); return Task.FromResult(CapabilityResult.Succeeded("Alpha done")); }),
            new DelegateCapabilityHandler(new("app.beta", "Beta", "Second local action"),
                () => CapabilityAvailability.Ready,
                _ => { execute?.Invoke(); return Task.FromResult(CapabilityResult.Succeeded("Beta done")); })]);
        return new AssistantPanelViewModel(new AquavelleAssistant(registry),
            descriptor => { if (descriptor.Id == "app.alpha") borrowed?.Invoke("icon"); return "check"; },
            descriptor => { if (descriptor.Id == "app.alpha") borrowed?.Invoke("mark"); return false; });
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void EqualPublicOutputAssignmentDuringAvailabilityDoesNotRetireTheOriginalQuery(bool actions)
    {
        AssistantPanelViewModel? panel = null;
        var armed = false;
        using var owned = CreateSearchPublicationPanel(at =>
        {
            if (!armed || at != "availability") return;
            armed = false;
            if (actions) panel!.Actions = panel.Actions;
            else panel!.SearchValidationMessage = panel.SearchValidationMessage;
        });
        panel = owned;
        panel.SearchText = "Beta";
        armed = true;

        panel.SearchText = "Alpha";

        Assert.False(armed);
        Assert.Equal("Alpha", panel.SearchText);
        Assert.Equal("Alpha", Assert.Single(panel.Actions).Label);
        Assert.False(panel.HasSearchValidation);
    }

    [AvaloniaTheory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void PublicActionsCopyCannotOverwriteAReentrantCountOrIndexQuery(bool indexRead, bool aba, bool fail)
    {
        using var panel = CreateSearchPublicationPanel();
        var original = new InvalidOperationException("original actions copy failure");
        var incoming = new ReentrantSearchActions(panel.Actions);
        IReadOnlyList<AssistantActionViewModel>? latest = null;
        var armed = true;
        incoming.Read = at =>
        {
            if (!armed || at != (indexRead ? "index" : "count")) return;
            armed = false;
            panel.SearchText = "Beta";
            if (aba) panel.SearchText = string.Empty;
            latest = panel.Actions;
            if (fail) throw original;
        };
        if (fail) Assert.Same(original, Assert.Throws<InvalidOperationException>(() => panel.Actions = incoming));
        else panel.Actions = incoming;
        Assert.False(armed);
        Assert.Equal(aba ? string.Empty : "Beta", panel.SearchText);
        Assert.Same(latest, panel.Actions);
        Assert.False(panel.HasSearchValidation);
        if (aba) Assert.Equal(2, panel.Actions.Count);
        else Assert.Equal("Beta", Assert.Single(panel.Actions).Label);
    }

    [AvaloniaFact]
    public void PublishedActionsOwnMembershipAndAlreadyOwnedSelfAssignmentIsANoop()
    {
        using var panel = CreateSearchPublicationPanel();
        var incoming = panel.Actions.ToList();
        var originalRows = incoming.ToArray();
        panel.Actions = incoming;
        var owned = panel.Actions;
        Assert.NotSame(incoming, owned);
        incoming.Clear();
        Assert.Equal(originalRows, owned);
        var list = Assert.IsAssignableFrom<IList<AssistantActionViewModel>>(owned);
        Assert.True(list.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => list.Clear());
        Assert.Throws<NotSupportedException>(() => list[0] = originalRows[1]);
        var notices = 0;
        panel.PropertyChanging += (_, _) => notices++;
        panel.PropertyChanged += (_, _) => notices++;
        panel.Actions = owned;
        Assert.Same(owned, panel.Actions); Assert.Equal(0, notices);
    }

    [AvaloniaFact]
    public void PublicOutputSettersCanPublishAgainAfterAnOriginalNotificationClosedTheCell()
    {
        using var panel = CreateSearchPublicationPanel();
        var original = new InvalidOperationException("original public output observer failure");
        System.ComponentModel.PropertyChangingEventHandler throwing = (_, args) =>
        { if (args.PropertyName == nameof(panel.Actions)) throw original; };
        panel.PropertyChanging += throwing;
        try
        {
            Assert.Same(original, Assert.Throws<InvalidOperationException>(() => panel.Actions = Array.Empty<AssistantActionViewModel>()));
        }
        finally { panel.PropertyChanging -= throwing; }

        panel.SearchValidationMessage = "Explicit after failure";
        var replacement = Array.Empty<AssistantActionViewModel>();
        panel.Actions = replacement;

        Assert.Equal("Explicit after failure", panel.SearchValidationMessage);
        Assert.NotSame(replacement, panel.Actions);
        Assert.Empty(panel.Actions);
    }

    private sealed class ReentrantSearchActions(IReadOnlyList<AssistantActionViewModel> items)
        : IReadOnlyList<AssistantActionViewModel>
    {
        public Action<string>? Read { get; set; }
        public int CountReads { get; private set; }
        public int IndexReads { get; private set; }
        public AssistantActionViewModel this[int index]
        { get { IndexReads++; Read?.Invoke("index"); return items[index]; } }
        public int Count { get { CountReads++; Read?.Invoke("count"); return items.Count; } }
        public IEnumerator<AssistantActionViewModel> GetEnumerator() => items.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public override bool Equals(object? other) => throw new InvalidOperationException("Foreign collection equality is not a membership publisher.");
        public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
    }

    [AvaloniaFact]
    public void EmptyRegistryValidationDoesNotNotifyOrReplaceAnEqualActionsValue()
    {
        using var panel = new AssistantPanelViewModel(new AquavelleAssistant(new CapabilityRegistry([])));
        var original = panel.Actions;
        var actionsChanging = 0; var actionsChanged = 0; var validationChanged = 0;
        panel.PropertyChanging += (_, args) =>
        { if (args.PropertyName == nameof(panel.Actions)) actionsChanging++; };
        panel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(panel.Actions)) actionsChanged++;
            if (args.PropertyName == nameof(panel.SearchValidationMessage)) validationChanged++;
        };

        panel.SearchText = new string('x', 257);
        Assert.True(panel.HasSearchValidation);
        Assert.Same(original, panel.Actions);
        panel.SearchText = string.Empty;

        Assert.False(panel.HasSearchValidation);
        Assert.True(panel.HasNoMatches);
        Assert.Same(original, panel.Actions);
        Assert.Equal(0, actionsChanging); Assert.Equal(0, actionsChanged);
        Assert.Equal(2, validationChanged);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefreshDoesNotRevisitTheOriginalCallerCollection(bool validationChanges)
    {
        using var panel = CreateSearchPublicationPanel();
        var incoming = new ReentrantSearchActions(panel.Actions);
        panel.Actions = incoming;
        var countReads = incoming.CountReads; var indexReads = incoming.IndexReads;
        incoming.Read = _ => throw new InvalidOperationException("Retired caller alias must not be read again.");
        if (validationChanges) panel.SearchValidationMessage = "Before validation";
        if (validationChanges) panel.SearchText = new string('x', 257);
        else panel.RefreshAvailability();
        Assert.Equal(countReads, incoming.CountReads); Assert.Equal(indexReads, incoming.IndexReads);
        Assert.NotSame(incoming, panel.Actions);
        Assert.Equal(validationChanges, panel.HasSearchValidation);
        if (validationChanges) Assert.Empty(panel.Actions); else Assert.Equal(2, panel.Actions.Count);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void IncomingCopyCannotReplaceNewerValidationOrItsQueryABA(bool aba)
    {
        using var panel = CreateSearchPublicationPanel();
        var incoming = new ReentrantSearchActions(panel.Actions);
        var invalid = new string('x', 257); var armed = true;
        IReadOnlyList<AssistantActionViewModel>? latest = null;
        incoming.Read = at =>
        {
            if (!armed || at != "index") return;
            armed = false;
            panel.SearchText = "Beta";
            if (aba) panel.SearchText = invalid;
            panel.SearchValidationMessage = "Later exact validation";
            latest = panel.Actions;
        };
        panel.Actions = incoming;
        Assert.False(armed); Assert.Equal(aba ? invalid : "Beta", panel.SearchText);
        Assert.Equal("Later exact validation", panel.SearchValidationMessage);
        Assert.Same(latest, panel.Actions); Assert.True(panel.HasSearchValidation);
    }

    [AvaloniaFact]
    public void RealVisibilityBindingsFollowNonemptyPublicActionsFromTheFirstValidationChangedCallback()
    {
        var executions = 0;
        using var panel = CreateSearchPublicationPanel(execute: () => executions++);
        var replacement = new List<AssistantActionViewModel> { panel.Actions[0] };
        panel.SearchText = new string('x', 257);
        var error = new TextBlock(); var empty = new TextBlock();
        using var errorBinding = error.Bind(TextBlock.IsVisibleProperty,
            new Binding(nameof(panel.HasSearchValidation)) { Source = panel });
        using var emptyBinding = empty.Bind(TextBlock.IsVisibleProperty,
            new Binding(nameof(panel.HasNoMatches)) { Source = panel });
        Dispatcher.UIThread.RunJobs(); Assert.True(error.IsVisible); Assert.False(empty.IsVisible);
        var fired = false;
        System.ComponentModel.PropertyChangedEventHandler reenter = (_, args) =>
        {
            if (args.PropertyName != nameof(panel.SearchValidationMessage) || fired) return;
            fired = true; panel.Actions = replacement;
        };
        panel.PropertyChanged += reenter;
        try
        {
            panel.SearchText = "Unmatched-zebra";
            Dispatcher.UIThread.RunJobs();
            Assert.True(fired); Assert.NotSame(replacement, panel.Actions); Assert.Same(replacement[0], Assert.Single(panel.Actions));
            Assert.Empty(panel.SearchValidationMessage); Assert.False(panel.HasSearchValidation); Assert.False(panel.HasNoMatches);
            Assert.Equal(panel.HasSearchValidation, error.IsVisible); Assert.Equal(panel.HasNoMatches, empty.IsVisible);
            Assert.Equal(0, executions);
        }
        finally { panel.PropertyChanged -= reenter; }
    }

    [AvaloniaFact]
    public void RealVisibilityBindingsFollowPublicValidationFromTheFirstActionsChangedCallback()
    {
        var executions = 0;
        using var panel = CreateSearchPublicationPanel(execute: () => executions++);
        var priorAction = panel.Actions[0];
        panel.SearchText = new string('x', 257);
        panel.Actions = new List<AssistantActionViewModel> { priorAction }; // Make the next Actions commit genuinely unequal.
        var error = new TextBlock(); var empty = new TextBlock();
        using var errorBinding = error.Bind(TextBlock.IsVisibleProperty,
            new Binding(nameof(panel.HasSearchValidation)) { Source = panel });
        using var emptyBinding = empty.Bind(TextBlock.IsVisibleProperty,
            new Binding(nameof(panel.HasNoMatches)) { Source = panel });
        Dispatcher.UIThread.RunJobs(); Assert.True(error.IsVisible); Assert.False(empty.IsVisible);
        var replacement = "Later explicit validation"; var fired = false;
        System.ComponentModel.PropertyChangedEventHandler reenter = (_, args) =>
        {
            if (args.PropertyName != nameof(panel.Actions) || fired) return;
            fired = true; Dispatcher.UIThread.RunJobs();
            // The committed empty result must already be reflected before this later public assignment.
            Assert.False(panel.HasSearchValidation); Assert.True(panel.HasNoMatches);
            Assert.False(error.IsVisible); Assert.True(empty.IsVisible);
            panel.SearchValidationMessage = replacement;
        };
        panel.PropertyChanged += reenter;
        try
        {
            panel.SearchText = "Unmatched-zebra";
            Dispatcher.UIThread.RunJobs();
            Assert.True(fired); Assert.Same(replacement, panel.SearchValidationMessage); Assert.Empty(panel.Actions);
            Assert.True(panel.HasSearchValidation); Assert.False(panel.HasNoMatches);
            Assert.Equal(panel.HasSearchValidation, error.IsVisible); Assert.Equal(panel.HasNoMatches, empty.IsVisible);
            Assert.Equal(0, executions);
        }
        finally { panel.PropertyChanged -= reenter; }
    }

    [Fact]
    public void NativeDesktopSourceStartsUnknownAndCachedReadsDoNotRefresh()
    {
        using var source = new DesktopSystemPresentationPreferencesSource();
        var notifications = 0;
        source.Changed += (_, _) => notifications++;
        for (var read = 0; read < 20; read++)
            Assert.Equal(default(SystemPresentationPreferencesSnapshot), source.Snapshot);
        Assert.Equal(0, notifications);
        source.Dispose();
        source.Dispose();
        source.Refresh(); // Disposed refresh must not enter native observation.
        Assert.Equal(default(SystemPresentationPreferencesSnapshot), source.Snapshot);
        Assert.Equal(0, notifications);
    }

    [AvaloniaFact]
    public void HostCachesUnknownFallbackAndPublishesActivityWithoutPolling()
    {
        using var source = new SystemSource();
        using var environment = new DesktopVisualEnvironment(source);
        Assert.Equal(1, source.Refreshes);
        var notifications = 0;
        var observations = new List<bool>();
        environment.Changed += (_, _) => { notifications++; observations.Add(environment.Snapshot.IsObservationCurrent); };
        for (var read = 0; read < 20; read++)
        {
            Assert.False(environment.Snapshot.ReduceMotion);
            Assert.False(environment.Snapshot.ReduceTransparency);
            Assert.False(environment.Snapshot.HighContrast);
            Assert.True(environment.Snapshot.IsActive);
        }
        Assert.Equal(1, source.Refreshes);
        Assert.True(environment.Snapshot.IsObservationCurrent);
        Assert.Equal(0, notifications);
        environment.SetActive(false);
        Assert.False(environment.Snapshot.IsActive);
        Assert.Equal(2, source.Refreshes);
        Assert.Equal(2, notifications);
        Assert.Equal(new[] { false, true }, observations);
        Assert.True(environment.Snapshot.IsObservationCurrent);
        source.Publish(new(true, null, true));
        Assert.False(environment.Snapshot.IsActive);
        Assert.True(environment.Snapshot.ReduceMotion);
        Assert.False(environment.Snapshot.ReduceTransparency);
        Assert.True(environment.Snapshot.HighContrast);
        Assert.Equal(2, source.Refreshes);
        Assert.Equal(4, notifications);
        Assert.Equal(new[] { false, true, false, true }, observations);
        Assert.True(environment.Snapshot.IsObservationCurrent);
    }

    [AvaloniaFact]
    public async Task NativeChangesPreserveUserChoicesAndInactiveMotionAdmission()
    {
        using var source = new SystemSource();
        using var environment = new DesktopVisualEnvironment(source);
        var store = new MemoryStore();
        using var appearance = new AppearanceViewModel(store, environment);
        await appearance.InitializeAsync();
        Assert.False(appearance.EffectiveReduceMotion);
        environment.SetActive(false);
        source.Publish(new(true, true, true));
        Assert.False(appearance.IsActive);
        Assert.True(appearance.EffectiveReduceMotion);
        Assert.True(appearance.EffectiveSolid);
        Assert.True(appearance.IsHighContrast);
        Assert.False(appearance.ReduceMotion);
        Assert.Equal(MaterialMode.Glass, appearance.Material);
        source.Publish(default); // Lost observations are unknown, not prior durable authority.
        Assert.True(appearance.EffectiveReduceMotion);
        Assert.False(appearance.IsHighContrast);
        environment.SetActive(true);
        Assert.False(appearance.EffectiveReduceMotion);
        Assert.False(appearance.EffectiveSolid);
        Assert.Equal(0, store.Saves);
    }

    [AvaloniaFact]
    public void FacadeOwnsOnlyItsSourceAndIgnoresLateNotifications()
    {
        var source = new SystemSource();
        var environment = new DesktopVisualEnvironment(source, ownsSource: true);
        Assert.Equal(1, source.Subscriptions);
        var notifications = 0;
        var observations = new List<bool>();
        environment.Changed += (_, _) => { notifications++; observations.Add(environment.Snapshot.IsObservationCurrent); };
        source.OnRefresh = () => source.Publish(new(true));
        environment.Refresh();
        Assert.Equal(2, notifications); // In-query source event is held; invalidation and completed observation publish.
        Assert.Equal(new[] { false, true }, observations);
        Assert.True(environment.Snapshot.ReduceMotion);
        var preserved = environment.Snapshot;
        Assert.True(preserved.IsObservationCurrent);
        environment.Dispose(); environment.Dispose();
        Assert.Equal(0, source.Subscriptions);
        Assert.Equal(1, source.Disposals);
        source.Publish(default);
        environment.SetActive(false); environment.Refresh();
        Assert.Equal(preserved with { IsObservationCurrent = false }, environment.Snapshot);
        Assert.True(preserved.IsObservationCurrent); // A captured immutable state is not retroactively revoked.
        Assert.Equal(2, source.Refreshes);
        Assert.Equal(2, notifications);

        using var external = new SystemSource();
        var borrowed = new DesktopVisualEnvironment(external);
        borrowed.Dispose();
        Assert.Equal(0, external.Subscriptions);
        Assert.Equal(0, external.Disposals);
    }

    [AvaloniaFact]
    public void FailedInitialRefreshReleasesOnlyOwnedSourceAndSubscription()
    {
        var owned = new SystemSource { OnRefresh = () => throw new InvalidOperationException("unavailable") };
        Assert.Throws<InvalidOperationException>(() => new DesktopVisualEnvironment(owned, ownsSource: true));
        Assert.Equal(0, owned.Subscriptions);
        Assert.Equal(1, owned.Disposals);
        using var borrowed = new SystemSource { OnRefresh = () => throw new InvalidOperationException("unavailable") };
        Assert.Throws<InvalidOperationException>(() => new DesktopVisualEnvironment(borrowed));
        Assert.Equal(0, borrowed.Subscriptions);
        Assert.Equal(0, borrowed.Disposals);
    }

    [AvaloniaFact]
    public void WorkerNotificationsUseUiAndLateCallbacksCannotPublishDisposedHost()
    {
        using var source = new SystemSource();
        using var environment = new DesktopVisualEnvironment(source);
        var notifications = 0;
        var observations = new List<bool>();
        environment.Changed += (sender, _) =>
        {
            Assert.Same(environment, sender);
            Assert.True(Dispatcher.UIThread.CheckAccess());
            notifications++; observations.Add(environment.Snapshot.IsObservationCurrent);
        };
        RunOnWorker(() => source.Publish(new(true, null, true)));
        Assert.True(environment.Snapshot.ReduceMotion); // Off-UI cache is descriptive, without current UI admission.
        Assert.False(environment.Snapshot.IsObservationCurrent);
        Assert.Equal(0, notifications);
        Dispatcher.UIThread.RunJobs();
        Assert.True(environment.Snapshot.ReduceMotion);
        Assert.True(environment.Snapshot.HighContrast);
        Assert.True(environment.Snapshot.IsObservationCurrent);
        Assert.Equal(new[] { false, true }, observations);
        Assert.Equal(2, notifications);

        var admitted = source.CaptureNotification(new(false));
        RunOnWorker(() => source.Publish(new(false, true, false)));
        var preserved = environment.Snapshot;
        Assert.False(preserved.IsObservationCurrent);
        environment.Dispose();
        RunOnWorker(admitted); // A native delegate captured before disposal can still arrive.
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(preserved, environment.Snapshot);
        Assert.Equal(2, notifications);
        Assert.Equal(0, source.Subscriptions);
    }

    [AvaloniaFact]
    public void WorkerRefreshKeepsCachedActivitySynchronousAndDefersOnlyUiPublication()
    {
        using var source = new SystemSource();
        using var environment = new DesktopVisualEnvironment(source);
        source.OnRefresh = () => source.Publish(new(true, true, true));
        var notifications = 0;
        var observations = new List<bool>();
        environment.Changed += (sender, _) =>
        {
            Assert.Same(environment, sender);
            Assert.True(Dispatcher.UIThread.CheckAccess());
            Assert.False(environment.Snapshot.IsActive);
            notifications++; observations.Add(environment.Snapshot.IsObservationCurrent);
        };
        RunOnWorker(() =>
        {
            environment.SetActive(false);
            Assert.False(environment.Snapshot.IsActive);
            Assert.True(environment.Snapshot.ReduceMotion);
            Assert.True(environment.Snapshot.ReduceTransparency);
            Assert.False(environment.Snapshot.IsObservationCurrent);
        });
        Assert.Equal(2, source.Refreshes);
        Assert.Equal(0, notifications);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, notifications);
        Assert.Equal(new[] { false, true }, observations);
        Assert.True(environment.Snapshot.IsObservationCurrent);
        Assert.Equal(2, source.Refreshes); // UI callback publication reads the cache, never polls native settings.
    }

    [AvaloniaFact]
    public void DelayedObservationCannotOverwriteNewerUiPublication()
    {
        using var source = new SystemSource();
        using var environment = new DesktopVisualEnvironment(source);
        source.CaptureNotification(new(true)); // Cache a value without admitting a host callback yet.
        using var copied = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        source.OnSnapshotRead = () =>
        {
            if (Dispatcher.UIThread.CheckAccess()) return;
            copied.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(5)), "The earlier cache read must be released.");
        };
        Exception? failure = null;
        var worker = new Thread(() =>
        {
            try { environment.Refresh(); }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        worker.Start();
        try
        {
            Assert.True(copied.Wait(TimeSpan.FromSeconds(5)), "The earlier observation must reach its cache read.");
            source.Publish(new(false, true, true)); // An event inside the old getter only dirties its source revision.
            Assert.False(environment.Snapshot.IsObservationCurrent);
            environment.Refresh(); // A genuinely newer UI request may publish descriptive fields, not currentness yet.
            Assert.False(environment.Snapshot.IsObservationCurrent);
            Assert.Equal(3, source.Refreshes);
            Assert.False(environment.Snapshot.ReduceMotion);
            Assert.True(environment.Snapshot.ReduceTransparency);
            Assert.True(environment.Snapshot.HighContrast);
        }
        finally { release.Set(); }
        Assert.True(worker.Join(TimeSpan.FromSeconds(5)), "The earlier observation must finish without waiting for UI work.");
        Assert.Null(failure);
        Dispatcher.UIThread.RunJobs();
        Assert.False(environment.Snapshot.ReduceMotion);
        Assert.True(environment.Snapshot.ReduceTransparency);
        Assert.True(environment.Snapshot.HighContrast);
        Assert.False(environment.Snapshot.IsObservationCurrent);
        Assert.Equal(3, source.Refreshes); // The older getter did not overwrite or invent another native attempt.
        environment.Refresh(); // Now no older entered scope remains; unchanged success can establish currentness.
        Assert.True(environment.Snapshot.IsObservationCurrent);
        Assert.False(environment.Snapshot.ReduceMotion);
        Assert.True(environment.Snapshot.ReduceTransparency);
        Assert.True(environment.Snapshot.HighContrast);
        Assert.Equal(4, source.Refreshes);
    }

    [AvaloniaFact]
    public void SharedPresenterPreservesUnknownValuesWithoutInvokingHostPayloadEquality()
    {
        using var source = new SystemSource();
        var payload = new OpaquePresentation();
        using var presenter = new GenericPresenter(source, payload);
        var cached = presenter.Snapshot;
        Assert.Null(cached.Preferences.ReducedMotion);
        Assert.Null(cached.Preferences.ReducedTransparency);
        Assert.Null(cached.Preferences.HighContrast);
        Assert.True(cached.IsActive);
        Assert.Same(payload, cached.Presentation);
        for (var read = 0; read < 20; read++) Assert.Same(cached, presenter.Snapshot);
        Assert.Equal(1, source.Refreshes);
        var notifications = 0;
        var observations = new List<bool>();
        presenter.Changed += (sender, _) =>
        {
            Assert.Same(presenter, sender);
            Assert.True(Dispatcher.UIThread.CheckAccess());
            notifications++; observations.Add(presenter.Snapshot.IsObservationCurrent);
        };
        source.Publish(new(true, null, false));
        Assert.True(presenter.Snapshot.Preferences.ReducedMotion);
        Assert.Null(presenter.Snapshot.Preferences.ReducedTransparency);
        Assert.False(presenter.Snapshot.Preferences.HighContrast);
        Assert.Same(payload, presenter.Snapshot.Presentation);
        presenter.SetActive(false);
        Assert.False(presenter.Snapshot.IsActive);
        Assert.Same(payload, presenter.Snapshot.Presentation);
        Assert.Equal(2, source.Refreshes);
        Assert.Equal(4, notifications);
        Assert.Equal(new[] { false, true, false, true }, observations);
        Assert.True(presenter.Snapshot.IsObservationCurrent);
    }

    [AvaloniaFact]
    public void DisposeBeforeInitializeNeverSubscribesRefreshesProjectsOrReadmits()
    {
        foreach (var owned in new[] { false, true })
        {
            using var source = new InitializationSource();
            using var presenter = new AdmissionPresenter(source, ownsSource: owned, initialize: false);
            var cached = presenter.Snapshot;
            var notifications = 0;
            presenter.Changed += (_, _) => notifications++;

            presenter.Dispose();
            presenter.Begin();
            presenter.Refresh();
            presenter.SetActive(false);
            source.Publish(new(true, true, true));
            presenter.Begin();
            presenter.Dispose();

            Assert.Equal(0, source.Adds);
            Assert.Equal(0, source.Removes);
            Assert.Equal(0, source.Subscribers);
            Assert.Equal(0, source.Refreshes);
            Assert.Equal(0, presenter.Projections);
            Assert.Equal(0, notifications);
            Assert.Equal(owned ? 1 : 0, source.DisposeCalls);
            Assert.Same(cached, presenter.Snapshot);
            Assert.Null(cached.Preferences.ReducedMotion);
            Assert.Null(cached.Preferences.ReducedTransparency);
            Assert.Null(cached.Preferences.HighContrast);
            Assert.True(cached.IsActive);
        }
    }

    [AvaloniaFact]
    public void ImmediateSubscriptionNotificationsWaitForDerivedInitializationAndRecoverLatestCache()
    {
        using var source = new InitializationSource();
        source.OnAdd = handler =>
        {
            var target = Assert.IsType<AdmissionPresenter>(handler.Target);
            source.Publish(new(true, null, true));
            target.Begin(); // Same-thread Initialize reentry must not subscribe again.
            target.Refresh(); // No native refresh or projection while the accessor is still adding.
            Assert.Equal(0, target.Projections);
            Assert.Equal(0, source.Refreshes);
        };
        using var presenter = new AdmissionPresenter(source);
        Assert.Equal(1, source.Adds);
        Assert.Equal(1, source.Refreshes);
        Assert.Equal(1, presenter.Projections);
        Assert.True(presenter.Snapshot.Preferences.ReducedMotion);
        Assert.True(presenter.Snapshot.Preferences.HighContrast);
        presenter.Begin();
        Assert.Equal(1, source.Adds);
        Assert.Equal(1, source.Refreshes);
    }

    [AvaloniaFact]
    public void PartialSubscriptionFailureDetachesWithoutDisposingBorrowedSource()
    {
        foreach (var owned in new[] { false, true })
        {
            using var source = new InitializationSource();
            AdmissionPresenter? captured = null;
            source.OnAdd = handler =>
            {
                captured = Assert.IsType<AdmissionPresenter>(handler.Target);
                source.Publish(new(true)); // Attached before the accessor fails.
                throw new InvalidOperationException("Partial add failed.");
            };
            Assert.Throws<InvalidOperationException>(() => new AdmissionPresenter(source, ownsSource: owned));
            Assert.Equal(1, source.Adds);
            Assert.Equal(1, source.Removes);
            Assert.Equal(0, source.Subscribers);
            Assert.Equal(0, source.Refreshes);
            Assert.Equal(owned ? 1 : 0, source.DisposeCalls);
            Assert.NotNull(captured);
            var preserved = captured.Snapshot;
            source.Publish(new(false, true));
            captured.Begin(); captured.Refresh(); captured.SetActive(false); captured.Dispose();
            Assert.Same(preserved, captured.Snapshot);
            Assert.Equal(0, captured.Projections);
            Assert.Equal(owned ? 1 : 0, source.DisposeCalls);
        }
    }

    [AvaloniaFact]
    public void ReentrantDisposeInsideSubscriptionDefersCleanupUntilAccessorReturns()
    {
        foreach (var owned in new[] { false, true })
        {
            using var source = new InitializationSource();
            source.OnAdd = handler =>
            {
                var target = Assert.IsType<AdmissionPresenter>(handler.Target);
                target.SetActive(false); // Cached activity works before readiness without a native query.
                Assert.False(target.Snapshot.IsActive);
                Assert.Equal(0, source.Refreshes);
                target.Dispose(); target.Dispose();
                Assert.Equal(0, source.Removes);
                Assert.Equal(0, source.DisposeCalls);
                source.Publish(new(true)); // The still-attached callback is already fenced.
                Assert.Equal(0, target.Projections);
            };
            using var presenter = new AdmissionPresenter(source, ownsSource: owned);
            Assert.False(presenter.Snapshot.IsActive);
            Assert.Equal(1, source.Removes);
            Assert.Equal(0, source.Subscribers);
            Assert.Equal(owned ? 1 : 0, source.DisposeCalls);
            Assert.Equal(0, source.Refreshes);
            Assert.Equal(0, presenter.Projections);
        }
    }

    [AvaloniaFact]
    public void ConcurrentDisposeDuringSubscriptionRemovesTheLaterAttachmentOnce()
    {
        using var source = new InitializationSource();
        using var presenter = new AdmissionPresenter(source, ownsSource: true, initialize: false);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        source.BeforeAdd = _ =>
        {
            entered.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(5)), "The adding accessor must be released.");
        };
        presenter.SetActive(false);
        Assert.False(presenter.Snapshot.IsActive);
        Assert.Equal(0, source.Refreshes);
        Exception? failure = null;
        var worker = new Thread(() =>
        {
            try { presenter.Begin(); }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        worker.Start();
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)), "The subscription must begin.");
            presenter.Dispose();
            Assert.Equal(0, source.Removes);
            Assert.Equal(0, source.DisposeCalls);
            source.Publish(new(true));
            presenter.Begin(); presenter.Refresh(); presenter.SetActive(true);
            Assert.False(presenter.Snapshot.IsActive);
            Assert.Equal(0, presenter.Projections);
        }
        finally { release.Set(); }
        Assert.True(worker.Join(TimeSpan.FromSeconds(5)), "Subscription cleanup must not wait for UI work.");
        Assert.Null(failure);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, source.Adds);
        Assert.Equal(1, source.Removes);
        Assert.Equal(0, source.Subscribers);
        Assert.Equal(1, source.DisposeCalls);
        Assert.Equal(0, source.Refreshes);
        Assert.Equal(0, presenter.Projections);
        Assert.Null(presenter.Snapshot.Preferences.ReducedMotion);
    }

    [AvaloniaFact]
    public void InitialRefreshFailureAfterSubscriptionReleasesOnlyOwnedSourceOnce()
    {
        foreach (var owned in new[] { false, true })
        {
            using var source = new InitializationSource();
            AdmissionPresenter? captured = null;
            source.OnAdd = handler => captured = Assert.IsType<AdmissionPresenter>(handler.Target);
            source.OnRefresh = () => throw new InvalidOperationException("Initial native refresh failed.");
            Assert.Throws<InvalidOperationException>(() => new AdmissionPresenter(source, ownsSource: owned));
            Assert.Equal(1, source.Adds);
            Assert.Equal(1, source.Removes);
            Assert.Equal(0, source.Subscribers);
            Assert.Equal(1, source.Refreshes);
            Assert.Equal(owned ? 1 : 0, source.DisposeCalls);
            Assert.NotNull(captured);
            captured.Begin(); captured.Dispose();
            Assert.Equal(owned ? 1 : 0, source.DisposeCalls);
            Assert.Equal(0, captured.Projections);
        }
    }

    [AvaloniaFact]
    public void PartialAddAndEveryImmediateCleanupFailureRemainObservable()
    {
        using var source = new InitializationSource();
        var initial = new InvalidOperationException("Initial add failed.");
        var removal = new InvalidOperationException("Event removal failed.");
        var release = new InvalidOperationException("Host release failed.");
        var disposal = new InvalidOperationException("Owned source disposal failed.");
        var releases = 0;
        FailingCleanupPresenter? captured = null;
        source.OnAdd = handler =>
        {
            captured = Assert.IsType<FailingCleanupPresenter>(handler.Target);
            ThrowInitializationFailure(initial);
        };
        source.OnRemove = () => throw removal;
        source.OnDispose = () => throw disposal;
        var error = Assert.Throws<AggregateException>(() => new FailingCleanupPresenter(source,
            () => { releases++; throw release; }));
        Assert.Collection(error.InnerExceptions,
            failure => Assert.Same(initial, failure), failure => Assert.Same(removal, failure),
            failure => Assert.Same(release, failure), failure => Assert.Same(disposal, failure));
        Assert.Contains(nameof(ThrowInitializationFailure), initial.StackTrace ?? "");
        Assert.Equal(1, source.Adds);
        Assert.Equal(1, source.Removes);
        Assert.Equal(0, source.Subscribers);
        Assert.Equal(1, releases);
        Assert.Equal(1, source.DisposeCalls);
        Assert.NotNull(captured);
        captured.Dispose();
        Assert.Equal(1, source.Removes);
        Assert.Equal(1, releases);
        Assert.Equal(1, source.DisposeCalls);
    }

    [AvaloniaFact]
    public void InitialRefreshAndCleanupFailuresAreReportedTogether()
    {
        using var source = new InitializationSource();
        var initial = new InvalidOperationException("Initial refresh failed.");
        var removal = new InvalidOperationException("Event removal failed.");
        var releases = 0;
        source.OnRefresh = () => ThrowInitializationFailure(initial);
        source.OnRemove = () => throw removal;
        var error = Assert.Throws<AggregateException>(() => new FailingCleanupPresenter(source, () => releases++));
        Assert.Collection(error.InnerExceptions,
            failure => Assert.Same(initial, failure), failure => Assert.Same(removal, failure));
        Assert.Contains(nameof(ThrowInitializationFailure), initial.StackTrace ?? "");
        Assert.Equal(1, source.Refreshes);
        Assert.Equal(1, source.Removes);
        Assert.Equal(1, releases);
        Assert.Equal(1, source.DisposeCalls);
        Assert.Equal(0, source.Subscribers);
    }

    [AvaloniaFact]
    public void SoleInitializationFailureRetainsItsInstanceTypeAndOriginalStack()
    {
        using var source = new InitializationSource();
        var initial = new InvalidOperationException("Only initialization failed.");
        var releases = 0;
        source.OnAdd = _ => ThrowInitializationFailure(initial);
        var error = Assert.Throws<InvalidOperationException>(() => new FailingCleanupPresenter(source, () => releases++));
        Assert.Same(initial, error);
        Assert.Contains(nameof(ThrowInitializationFailure), error.StackTrace ?? "");
        Assert.Equal(1, source.Removes);
        Assert.Equal(1, releases);
        Assert.Equal(1, source.DisposeCalls);
    }

    private static void ThrowInitializationFailure(Exception failure) => throw failure;

    [AvaloniaFact]
    public void HostAcquisitionFailureBeforeInitializeKeepsReadyCleanupAndBorrowedOwnership()
    {
        foreach (var owned in new[] { false, true })
        {
            using var source = new InitializationSource();
            var initial = new InvalidOperationException("Host token acquisition failed.");
            var release = new InvalidOperationException("Acquired host token release failed.");
            var disposal = new InvalidOperationException("Owned source disposal failed.");
            var releases = 0;
            if (owned) source.OnDispose = () => throw disposal;
            var error = Assert.Throws<AggregateException>(() => new HostAcquisitionPresenter(source,
                () => ThrowInitializationFailure(initial), () => { releases++; throw release; }, owned));
            Assert.Equal(owned ? 3 : 2, error.InnerExceptions.Count);
            Assert.Same(initial, error.InnerExceptions[0]);
            Assert.Same(release, error.InnerExceptions[1]);
            if (owned) Assert.Same(disposal, error.InnerExceptions[2]);
            Assert.Contains(nameof(ThrowInitializationFailure), initial.StackTrace ?? "");
            Assert.Equal(0, source.Adds);
            Assert.Equal(0, source.Removes);
            Assert.Equal(0, source.Refreshes);
            Assert.Equal(0, source.Subscribers);
            Assert.Equal(1, releases);
            Assert.Equal(owned ? 1 : 0, source.DisposeCalls);
        }
    }

    [AvaloniaFact]
    public void ComposedInitializationFailurePassesThroughHostCatchWithoutSecondCleanup()
    {
        using var source = new InitializationSource();
        var initial = new InvalidOperationException("Initial source add failed.");
        var release = new InvalidOperationException("Host release failed.");
        var disposal = new InvalidOperationException("Owned source disposal failed.");
        var releases = 0;
        HostAcquisitionPresenter? captured = null;
        source.OnAdd = handler =>
        {
            captured = Assert.IsType<HostAcquisitionPresenter>(handler.Target);
            ThrowInitializationFailure(initial);
        };
        source.OnDispose = () => throw disposal;
        var error = Assert.Throws<AggregateException>(() => new HostAcquisitionPresenter(source,
            () => { }, () => { releases++; throw release; }, ownsSource: true));
        Assert.NotNull(captured);
        Assert.Same(captured.FailureInHostCatch, error);
        Assert.Collection(error.InnerExceptions,
            failure => Assert.Same(initial, failure), failure => Assert.Same(release, failure),
            failure => Assert.Same(disposal, failure));
        Assert.Equal(1, source.Adds);
        Assert.Equal(1, source.Removes);
        Assert.Equal(1, releases);
        Assert.Equal(1, source.DisposeCalls);
        captured.Dispose();
        Assert.Equal(1, source.Removes);
        Assert.Equal(1, releases);
        Assert.Equal(1, source.DisposeCalls);
    }

    [AvaloniaFact]
    public void OwnedSubscriptionSequenceAttemptsBothFailuresAndKeepsSourceOwnership()
    {
        foreach (var owned in new[] { false, true })
        {
            using var source = new InitializationSource();
            var initial = new InvalidOperationException("Host acquisition failed.");
            var first = new InvalidOperationException("First subscription release failed.");
            var second = new InvalidOperationException("Second subscription release failed.");
            var disposal = new InvalidOperationException("Owned source disposal failed.");
            var attempts = new List<string>();
            IReadOnlyList<IDisposable> subscriptions = new IDisposable[]
            {
                new DisposalAction(() => { attempts.Add("first"); throw first; }),
                new DisposalAction(() => { attempts.Add("second"); throw second; })
            };
            if (owned) source.OnDispose = () => throw disposal;
            var error = Assert.Throws<AggregateException>(() => new OwnedSequencePresenter(source,
                subscriptions, () => ThrowInitializationFailure(initial), owned));
            Assert.Equal(new[] { "first", "second" }, attempts);
            Assert.Equal(owned ? 3 : 2, error.InnerExceptions.Count);
            Assert.Same(initial, error.InnerExceptions[0]);
            var tokenErrors = Assert.IsType<AggregateException>(error.InnerExceptions[1]);
            Assert.Collection(tokenErrors.InnerExceptions,
                failure => Assert.Same(first, failure), failure => Assert.Same(second, failure));
            if (owned) Assert.Same(disposal, error.InnerExceptions[2]);
            Assert.Equal(0, source.Adds);
            Assert.Equal(0, source.Removes);
            Assert.Equal(0, source.Refreshes);
            Assert.Equal(owned ? 1 : 0, source.DisposeCalls);
        }
    }

    private static void RunOnWorker(Action action)
    {
        Exception? failure = null;
        var worker = new Thread(() =>
        {
            try { action(); }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(5)), "The worker must finish without waiting for the UI dispatcher.");
        Assert.Null(failure);
    }

    private sealed class OpaquePresentation
    {
        public override bool Equals(object? value) => throw new InvalidOperationException("Host payload equality is not publication admission.");
        public override int GetHashCode() => throw new InvalidOperationException("Host payload hashing is not publication admission.");
    }
    private sealed class GenericPresenter : SystemPresentationPreferencesPresenter<OpaquePresentation>
    {
        private readonly OpaquePresentation _presentation;
        public GenericPresenter(ISystemPresentationPreferencesSource source, OpaquePresentation presentation)
            : base(source, presentation) { _presentation = presentation; Initialize(); }
        protected override OpaquePresentation ProjectPresentation(SystemPresentationPreferencesSnapshot system, bool onUi) => _presentation;
    }
    private sealed class AdmissionPresenter : SystemPresentationPreferencesPresenter<OpaquePresentation>
    {
        private readonly OpaquePresentation _presentation;
        private readonly bool _projectionReady;
        private int _projections;
        public int Projections => Volatile.Read(ref _projections);
        public AdmissionPresenter(ISystemPresentationPreferencesSource source, bool ownsSource = false, bool initialize = true)
            : base(source, new OpaquePresentation(), ownsSource)
        {
            _presentation = new OpaquePresentation();
            _projectionReady = true;
            if (initialize) Initialize();
        }
        public void Begin() => Initialize();
        protected override OpaquePresentation ProjectPresentation(SystemPresentationPreferencesSnapshot system, bool onUi)
        {
            if (!_projectionReady) throw new InvalidOperationException("Projection ran before derived construction.");
            Interlocked.Increment(ref _projections);
            return _presentation;
        }
    }
    private sealed class InitializationSource : ISystemPresentationPreferencesSource
    {
        private readonly object _gate = new();
        private EventHandler? _changed;
        private SystemPresentationPreferencesSnapshot _snapshot;
        private bool _disposed;
        private int _adds, _removes, _refreshes, _disposeCalls;
        public Action<EventHandler>? BeforeAdd { get; set; }
        public Action<EventHandler>? OnAdd { get; set; }
        public Action? OnRefresh { get; set; }
        public Action? OnRemove { get; set; }
        public Action? OnDispose { get; set; }
        public int Adds { get { lock (_gate) return _adds; } }
        public int Removes { get { lock (_gate) return _removes; } }
        public int Refreshes { get { lock (_gate) return _refreshes; } }
        public int DisposeCalls { get { lock (_gate) return _disposeCalls; } }
        public int Subscribers { get { lock (_gate) return _changed?.GetInvocationList().Length ?? 0; } }
        public SystemPresentationPreferencesSnapshot Snapshot { get { lock (_gate) return _snapshot; } }
        public event EventHandler? Changed
        {
            add
            {
                if (value is null) return;
                BeforeAdd?.Invoke(value); // A delayed accessor may attach only after host disposal.
                lock (_gate) { _adds++; _changed += value; }
                OnAdd?.Invoke(value); // Deliberately exercises immediate notification, reentry and partial failure.
            }
            remove
            {
                lock (_gate) { _removes++; _changed -= value; }
                OnRemove?.Invoke();
            }
        }
        public void Refresh()
        {
            lock (_gate) { if (_disposed) return; _refreshes++; }
            OnRefresh?.Invoke();
        }
        public void Publish(SystemPresentationPreferencesSnapshot snapshot)
        {
            EventHandler? admitted;
            lock (_gate) { if (_disposed) return; _snapshot = snapshot; admitted = _changed; }
            admitted?.Invoke(this, EventArgs.Empty);
        }
        public void Dispose()
        {
            lock (_gate) { _disposeCalls++; if (_disposed) return; _disposed = true; _changed = null; }
            OnDispose?.Invoke();
        }
    }
    private sealed class FailingCleanupPresenter : SystemPresentationPreferencesPresenter<OpaquePresentation>
    {
        private readonly Action _release;
        public FailingCleanupPresenter(ISystemPresentationPreferencesSource source, Action release)
            : base(source, new OpaquePresentation(), ownsSource: true) { _release = release; Initialize(); }
        protected override OpaquePresentation ProjectPresentation(SystemPresentationPreferencesSnapshot system, bool onUi) => new();
        protected override void ReleaseNativeSubscriptions() => _release();
    }
    private sealed class HostAcquisitionPresenter : SystemPresentationPreferencesPresenter<OpaquePresentation>
    {
        private readonly Action _release;
        private readonly bool _hostFieldsReady;
        public Exception? FailureInHostCatch { get; private set; }
        public HostAcquisitionPresenter(ISystemPresentationPreferencesSource source, Action acquire, Action release, bool ownsSource)
            : base(source, new OpaquePresentation(), ownsSource)
        {
            _release = release; _hostFieldsReady = true;
            try { acquire(); Initialize(); }
            catch (Exception error) { FailureInHostCatch = error; FailInitialization(error); }
        }
        protected override OpaquePresentation ProjectPresentation(SystemPresentationPreferencesSnapshot system, bool onUi) => new();
        protected override void ReleaseNativeSubscriptions()
        {
            if (!_hostFieldsReady) throw new InvalidOperationException("Host cleanup ran before its fields were ready.");
            _release();
        }
    }
    private sealed class OwnedSequencePresenter : SystemPresentationPreferencesPresenter<OpaquePresentation>
    {
        private readonly IReadOnlyList<IDisposable> _subscriptions;
        public OwnedSequencePresenter(ISystemPresentationPreferencesSource source, IReadOnlyList<IDisposable> subscriptions,
            Action acquire, bool ownsSource) : base(source, new OpaquePresentation(), ownsSource)
        {
            _subscriptions = subscriptions;
            try { acquire(); Initialize(); }
            catch (Exception error) { FailInitialization(error); }
        }
        protected override OpaquePresentation ProjectPresentation(SystemPresentationPreferencesSnapshot system, bool onUi) => new();
        protected override void ReleaseNativeSubscriptions() => DisposeOwnedSubscriptions(_subscriptions);
    }
    private sealed class DisposalAction(Action cleanup) : IDisposable
    {
        public void Dispose() => cleanup();
    }
    private sealed class MemoryStore : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> Load { get; init; } = Task.FromResult(new PresentationPreferences());
        public int Saves { get; private set; }
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Load;
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) { Saves++; return Task.CompletedTask; }
    }
    [AvaloniaTheory]
    [InlineData(MaterialMode.Glass)]
    [InlineData(MaterialMode.Solid)]
    public async Task CachedReactivationDoesNotEnableEffectsBeforeOrAfterFailedObservation(MaterialMode material)
    {
        using var source = new SystemSource();
        source.Publish(new(false, false, false));
        using var environment = new DesktopVisualEnvironment(source);
        var store = new MemoryStore { Load = Task.FromResult(new PresentationPreferences(Material: material)) };
        using var appearance = new AppearanceViewModel(store, environment);
        await appearance.InitializeAsync();
        Assert.True(environment.Snapshot.IsObservationCurrent);
        Assert.False(appearance.EffectiveReduceMotion);
        Assert.Equal(material == MaterialMode.Solid, appearance.EffectiveSolid);
        environment.SetActive(false);

        var original = new IOException("current activation query failed");
        var entered = false;
        source.OnRefresh = () =>
        {
            entered = true;
            Assert.False(appearance.IsLoading);
            Assert.True(environment.Snapshot.IsActive);
            Assert.False(environment.Snapshot.IsObservationCurrent);
            Assert.False(environment.Snapshot.ReduceMotion);
            Assert.False(environment.Snapshot.ReduceTransparency);
            Assert.False(environment.Snapshot.HighContrast);
            Assert.False(appearance.IsHighContrast);
            Assert.Equal(material, appearance.Material);
            Assert.True(appearance.EffectiveReduceMotion);
            Assert.True(appearance.EffectiveSolid);
            throw original;
        };
        Assert.Same(original, Assert.Throws<IOException>(() => environment.SetActive(true)));
        Assert.True(entered);
        Assert.False(appearance.IsLoading);
        Assert.True(environment.Snapshot.IsActive); // Host activity stays truthful while observation is pending.
        Assert.False(environment.Snapshot.IsObservationCurrent);
        Assert.False(appearance.IsHighContrast);
        Assert.Equal(material, appearance.Material);
        Assert.True(appearance.EffectiveReduceMotion);
        Assert.True(appearance.EffectiveSolid);
        source.Publish(new(false, false, false)); // Unattributed cache notification cannot repair the failed query.
        Assert.False(environment.Snapshot.IsObservationCurrent);
        Assert.True(appearance.EffectiveReduceMotion);
        Assert.True(appearance.EffectiveSolid);

        source.OnRefresh = null;
        environment.Refresh(); // Successful unchanged query is sufficient; value-change events are not required.
        Assert.True(environment.Snapshot.IsObservationCurrent);
        Assert.False(appearance.EffectiveReduceMotion);
        Assert.Equal(material == MaterialMode.Solid, appearance.EffectiveSolid);
        Assert.False(appearance.ReduceMotion);
        Assert.False(appearance.IsHighContrast);
        Assert.True(appearance.IsActive);
        Assert.Equal(material, appearance.Material);
        Assert.Equal(0, store.Saves);
    }

    [AvaloniaFact]
    public async Task InQueryNotificationCannotPublishCurrentBeforeOriginalQueryReturns()
    {
        using var source = new SystemSource();
        source.Publish(new(false, false, false));
        using var environment = new DesktopVisualEnvironment(source);
        var store = new MemoryStore();
        using var appearance = new AppearanceViewModel(store, environment);
        await appearance.InitializeAsync();
        environment.SetActive(false);
        var queried = false;
        source.OnRefresh = () =>
        {
            queried = true;
            source.Publish(new(true, true, false));
            Assert.False(environment.Snapshot.IsObservationCurrent);
            Assert.True(appearance.EffectiveReduceMotion);
            Assert.True(appearance.EffectiveSolid);
        };
        environment.SetActive(true);
        Assert.True(queried);
        Assert.True(environment.Snapshot.IsObservationCurrent);
        Assert.True(environment.Snapshot.ReduceMotion);
        Assert.True(environment.Snapshot.ReduceTransparency);
        Assert.False(environment.Snapshot.HighContrast);
        Assert.True(appearance.EffectiveReduceMotion);
        Assert.True(appearance.EffectiveSolid);
        Assert.False(appearance.ReduceMotion);
        Assert.Equal(MaterialMode.Glass, appearance.Material);
        Assert.Equal(0, store.Saves);
    }

    [AvaloniaFact]
    public async Task ManualFallbackPolicyIsExplicitAndDefaultSnapshotIsNotNativeObserved()
    {
        var unobserved = new VisualEnvironmentSnapshot(false, false, false, true, "not observed");
        var (motion, transparency, contrast, active, description) = unobserved;
        Assert.False(unobserved.IsObservationCurrent);
        Assert.False(motion); Assert.False(transparency); Assert.False(contrast);
        Assert.True(active); Assert.Equal("not observed", description); // Original five-value shape is retained.

        var environment = new ManualVisualEnvironment();
        var store = new MemoryStore();
        using var appearance = new AppearanceViewModel(store, environment);
        await appearance.InitializeAsync();
        Assert.True(environment.Snapshot.IsObservationCurrent); // Declared manual policy, no native receipt.
        Assert.False(appearance.EffectiveReduceMotion);
        Assert.False(appearance.EffectiveSolid);
        environment.SetActive(false);
        Assert.True(environment.Snapshot.IsObservationCurrent);
        Assert.True(appearance.EffectiveReduceMotion);
        environment.SetActive(true);
        Assert.True(environment.Snapshot.IsObservationCurrent);
        Assert.False(appearance.EffectiveReduceMotion);
        Assert.False(appearance.EffectiveSolid);
        Assert.Equal(0, store.Saves);
    }

    private sealed class ReducedEnvironment : IVisualEnvironment
    {
        public VisualEnvironmentSnapshot Snapshot { get; } = new(true, true, true) { IsObservationCurrent = true };
        public event EventHandler? Changed { add { } remove { } }
        public void Refresh() { }
        public void SetActive(bool active) { }
    }
    private sealed class SystemSource : ISystemPresentationPreferencesSource
    {
        private readonly object _gate = new();
        private EventHandler? _changed;
        private SystemPresentationPreferencesSnapshot _snapshot;
        private bool _disposed;
        private int _subscriptions;
        private int _refreshes;
        private int _disposals;
        private Action? _onRefresh;
        private Action? _onSnapshotRead;
        public SystemPresentationPreferencesSnapshot Snapshot
        {
            get
            {
                SystemPresentationPreferencesSnapshot snapshot;
                Action? copied;
                lock (_gate) { snapshot = _snapshot; copied = _onSnapshotRead; }
                copied?.Invoke(); // A controlled delayed copied value exercises concurrent host admission.
                return snapshot;
            }
        }
        public int Subscriptions { get { lock (_gate) return _subscriptions; } }
        public int Refreshes { get { lock (_gate) return _refreshes; } }
        public int Disposals { get { lock (_gate) return _disposals; } }
        public Action? OnRefresh { get { lock (_gate) return _onRefresh; } set { lock (_gate) _onRefresh = value; } }
        public Action? OnSnapshotRead { get { lock (_gate) return _onSnapshotRead; } set { lock (_gate) _onSnapshotRead = value; } }
        public event EventHandler? Changed
        {
            add { lock (_gate) { if (_disposed) return; _changed += value; _subscriptions++; } }
            remove { lock (_gate) { _changed -= value; _subscriptions--; } }
        }
        public void Refresh()
        {
            Action? refresh;
            lock (_gate) { if (_disposed) return; _refreshes++; refresh = _onRefresh; }
            refresh?.Invoke();
        }
        public void Publish(SystemPresentationPreferencesSnapshot snapshot) => CaptureNotification(snapshot)();
        public Action CaptureNotification(SystemPresentationPreferencesSnapshot snapshot)
        {
            EventHandler? admitted;
            lock (_gate)
            {
                if (_disposed) return () => { };
                _snapshot = snapshot; admitted = _changed;
            }
            return () => admitted?.Invoke(this, EventArgs.Empty);
        }
        public void Dispose() { lock (_gate) { if (_disposed) return; _disposed = true; _disposals++; } }
    }
}

// SPDX-License-Identifier: MPL-2.0
using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Home;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;
namespace Aquavelle.UI.Tests.Features.Connected;

// Actual shell/Host/native rows, public aliases and original draft pump. All cases UNRUN.
public sealed partial class CloudSessionTests
{
    private static void LoadOwnedTutorial(ProjectOwnedHost host, CloudSessionViewModel session)
    {
        var doc = TutorialDocument(session);
        doc = doc with { Showcase = new("tutorial", "tested", null, null,
            [new(1, "Prepare the bed", "First instruction", doc.Media[0].Id),
             new(2, "Plant the seeds", "Middle instruction", doc.Media[1].Id), new(3, "Water gently", "Last instruction", null)]) };
        Assert.True(host.Workspace.Bloom.TryEditDraft(doc));
        host.Workspace.Bloom.IsSecondaryDetailsExpanded = true;
        Assert.True(host.Main.Navigate("bloom")); host.Open();
    }
    private static DocumentsView OwnedTutorialView(ProjectOwnedHost host) =>
        Assert.Single(host.Window.GetVisualDescendants().OfType<DocumentsView>(), view => ReferenceEquals(view.DataContext, host.Workspace.Bloom));
    private static Button OwnedTutorialButton(ProjectOwnedHost host, string name, TutorialStepDto row) => TutorialButton(OwnedTutorialView(host), name, row);
    private static PresentationTemplatePublication<object> TutorialParent(ProjectOwnedHost host) =>
        Assert.IsType<PresentationTemplatePublication<object>>(typeof(Aquavelle.Presentation.Controls.WorkspaceShell)
            .GetField("_modulePublication", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host.Shell));
    private static long TutorialInput(DocumentsViewModel source) =>
        (long)typeof(DocumentsViewModel).GetField("_inputRevision", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(source)!;
    private static void RecoverTutorialParent(PresentationTemplatePublication<object>? parent, PresentationCleanup cleanup)
    { if (parent?.IsCleanupHeld == true) cleanup.Attempt(() => parent.RetryCleanup(cleanup)); }

    [AvaloniaFact]
    public async Task ExactOwnedRowParametersSurviveScalarEditsButNativeBackReopenNeverRevivesOldSlots()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null;
        try
        {
            LoadOwnedTutorial(host, session); var source = host.Workspace.Bloom; var row = source.TutorialSteps[1];
            var earlier = OwnedTutorialButton(host, "MoveTutorialStepEarlierAction", row); var old = Assert.IsType<PresentationCommandSlot>(earlier.Command);
            Assert.Same(row, earlier.CommandParameter); Assert.True(old.CanExecute(row)); Assert.False(old.CanExecute(row with { }));
            Assert.Null(BindingOperations.GetBindingExpressionBase(earlier, Button.CommandProperty));
            Assert.Null(BindingOperations.GetBindingExpressionBase(earlier, Button.CommandParameterProperty));
            source.Title = "A later scalar header"; Assert.True(old.CanExecute(row));
            new ButtonAutomationPeer(earlier).Invoke(); ProjectOwnedSettle(host.Window);
            Assert.Equal(row.Title, source.TutorialSteps[0].Title); Assert.False(old.CanExecute(row));
            new ButtonAutomationPeer(OwnedTutorialButton(host, "MoveTutorialStepLaterAction", source.TutorialSteps[0])).Invoke(); ProjectOwnedSettle(host.Window);
            Assert.Equal(row.Title, source.TutorialSteps[1].Title); var removed = source.TutorialSteps[1];
            new ButtonAutomationPeer(OwnedTutorialButton(host, "RemoveTutorialStepAction", removed)).Invoke(); ProjectOwnedSettle(host.Window);
            Assert.Equal(2, source.TutorialSteps.Count); Assert.DoesNotContain(source.TutorialSteps, value => ReferenceEquals(value, removed));
            var current = source.TutorialSteps[0]; var native = OwnedTutorialButton(host, "MoveTutorialStepLaterAction", current);
            var captured = Assert.IsType<PresentationCommandSlot>(native.Command); var before = source.TutorialSteps;
            EventHandler<RoutedEventArgs> leave = (_, _) => { Assert.True(host.Main.Navigate("about")); Assert.True(host.Main.Navigate("bloom")); };
            native.Click += leave; try { new ButtonAutomationPeer(native).Invoke(); } finally { native.Click -= leave; }
            ProjectOwnedSettle(host.Window); Assert.Same(before, source.TutorialSteps); Assert.False(captured.CanExecute(current)); captured.Execute(current);
            Assert.Same(before, source.TutorialSteps); Assert.True(Assert.IsType<PresentationCommandSlot>(OwnedTutorialButton(host, "MoveTutorialStepLaterAction", current).Command).CanExecute(current));
        }
        catch (Exception error) { first = error; }
        finally { var cleanup = new PresentationCleanup(first); await host.Finish(cleanup); cleanup.ThrowIfFailed(); }
    }

    [AvaloniaTheory] [InlineData("insert")] [InlineData("remove")] [InlineData("replace")] [InlineData("move")] [InlineData("clear")]
    public async Task CurrentAliasRetiresBeforeOriginalNotificationsAndCapturesExactlyOneRawRevision(string operation)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null;
        try
        {
            LoadOwnedTutorial(host, session); var source = host.Workspace.Bloom; var rows = source.TutorialSteps; var row = rows[1];
            var old = Assert.IsType<PresentationCommandSlot>(OwnedTutorialButton(host, "RemoveTutorialStepAction", row).Command);
            var revision = TutorialInput(source); var notices = new List<string>();
            PropertyChangedEventHandler property = (_, args) => { notices.Add(args.PropertyName!); Assert.False(old.CanExecute(row)); };
            NotifyCollectionChangedEventHandler collection = (_, args) => { notices.Add(args.Action.ToString()); Assert.False(old.CanExecute(row)); };
            ((INotifyPropertyChanged)rows).PropertyChanged += property; rows.CollectionChanged += collection;
            try
            {
                switch (operation)
                {
                    case "insert": rows.Insert(1, new(40, "Inserted", "Original added content", null)); break;
                    case "remove": rows.RemoveAt(1); break; case "replace": rows[1] = row with { Title = "Replacement" }; break;
                    case "move": rows.Move(0, 2); break; default: rows.Clear(); break;
                }
            }
            finally { ((INotifyPropertyChanged)rows).PropertyChanged -= property; rows.CollectionChanged -= collection; }
            string[] expected = operation switch { "insert" => ["Count", "Item[]", "Add"], "remove" => ["Count", "Item[]", "Remove"],
                "replace" => ["Item[]", "Replace"], "move" => ["Item[]", "Move"], _ => ["Count", "Item[]", "Reset"] };
            Assert.Equal(expected, notices); Assert.Equal(revision + 1, TutorialInput(source)); Assert.Same(rows, source.TutorialSteps);
            Assert.Equal(rows, ContentCurrentValues(source).TutorialSteps);
            old.Execute(row); Assert.Equal(revision + 1, TutorialInput(source));
        }
        catch (Exception error) { first = error; }
        finally { var cleanup = new PresentationCleanup(first); await host.Finish(cleanup); cleanup.ThrowIfFailed(); }
    }

    [AvaloniaTheory] [InlineData("alias-aba")] [InlineData("scalar-aba")] [InlineData("actor")] [InlineData("stop")]
    public async Task TargetCleanupCannotApplyAnOlderPendingAliasMutationAcrossLaterOriginalInput(string change)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null; PresentationTemplatePublication<object>? parent = null;
        Task? stopped = null; var stopErrors = new PresentationCleanup();
        try
        {
            LoadOwnedTutorial(host, session); var source = host.Workspace.Bloom; var rows = source.TutorialSteps; var initial = rows.ToArray();
            parent = TutorialParent(host); var button = OwnedTutorialButton(host, "RemoveTutorialStepAction", initial[1]);
            var old = Assert.IsType<PresentationCommandSlot>(button.Command); var entered = 0; var nested = new List<Exception?>();
            EventHandler<AvaloniaPropertyChangedEventArgs> observer = (_, args) =>
            {
                if (args.Property != Button.CommandProperty || args.NewValue is not null || entered != 0) return; entered++;
                if (change == "alias-aba")
                {
                    var value = new TutorialStepDto(4, "Later mutation", "Later", null);
                    nested.Add(Record.Exception(() => rows.Add(value))); nested.Add(Record.Exception(() => rows.Remove(value)));
                }
                else if (change == "scalar-aba") { var title = source.Title; source.Title = "Later input"; source.Title = title; }
                else if (change == "actor") nested.Add(Record.Exception(() => session.CurrentProfile = session.Profiles[1]));
                else stopped = source.BeginStop(stopErrors);
            };
            button.PropertyChanged += observer; Exception? returned;
            try { returned = Record.Exception(() => rows.Add(new(99, "Older pending append", "Cannot overwrite later input", null))); }
            finally { button.PropertyChanged -= observer; }
            Assert.Equal(1, entered); Assert.NotNull(returned); Assert.Equal(initial, rows); Assert.False(old.CanExecute(initial[1]));
            if (change is "alias-aba" or "actor") Assert.All(nested, value => Assert.NotNull(value));
            if (change is "alias-aba" or "scalar-aba") Assert.Same(rows, source.TutorialSteps); else Assert.NotSame(rows, source.TutorialSteps);
        }
        catch (Exception error) { first = error; }
        finally
        {
            var cleanup = new PresentationCleanup(first); cleanup.Attempt(stopErrors.ThrowIfFailed); await ProjectOwnedJoin(stopped, stopped, cleanup, first);
            RecoverTutorialParent(parent, cleanup); await host.Finish(cleanup); cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ActualObserverFailureRetainsRawFirstAndCompletedBclPrefixWithoutReplay(bool collectionNotice)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null; PresentationTemplatePublication<object>? parent = null;
        try
        {
            LoadOwnedTutorial(host, session); var source = host.Workspace.Bloom; var rows = source.TutorialSteps; var revision = TutorialInput(source);
            parent = TutorialParent(host); var raw = new IOException("Original tutorial observer"); var calls = 0;
            PropertyChangedEventHandler property = (_, args) => { if (!collectionNotice && args.PropertyName == "Count") { calls++; throw raw; } };
            NotifyCollectionChangedEventHandler collection = (_, _) => { if (collectionNotice) { calls++; throw raw; } };
            ((INotifyPropertyChanged)rows).PropertyChanged += property; rows.CollectionChanged += collection; Exception? returned;
            var added = new TutorialStepDto(4, "Entered once", "Exact body", null);
            try { returned = Record.Exception(() => rows.Add(added)); }
            finally { ((INotifyPropertyChanged)rows).PropertyChanged -= property; rows.CollectionChanged -= collection; }
            Assert.NotNull(returned); Assert.Same(raw, ProjectOwnedErrors(returned).First()); Assert.Equal(1, calls);
            Assert.Equal(4, rows.Count); Assert.Same(added, rows[3]); Assert.Same(rows, source.TutorialSteps);
            Assert.Equal(revision + (collectionNotice ? 1 : 0), TutorialInput(source));
            var recovery = new PresentationCleanup(); RecoverTutorialParent(parent, recovery); recovery.ThrowIfFailed(); Assert.Equal(4, rows.Count); Assert.Equal(1, calls);
        }
        catch (Exception error) { first = error; }
        finally { var cleanup = new PresentationCleanup(first); RecoverTutorialParent(parent, cleanup); await host.Finish(cleanup); cleanup.ThrowIfFailed(); }
    }

    [AvaloniaTheory] [InlineData("new")] [InlineData("discard")] [InlineData("load")] [InlineData("add")]
    [InlineData("row-move")] [InlineData("legacy")] [InlineData("restore")] [InlineData("clear")]
    public async Task OriginalRootAndLiveRestoreHandoversKeepTheCurrentRosterAndDetachOldAliases(string handover)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null;
        try
        {
            LoadOwnedTutorial(host, session); var source = host.Workspace.Bloom; var rows = source.TutorialSteps; var row = rows[1];
            var old = Assert.IsType<PresentationCommandSlot>(OwnedTutorialButton(host, "RemoveTutorialStepAction", row).Command);
            switch (handover)
            {
                case "new": source.NewDocument(); break; case "discard": source.DiscardDraftCommand.Execute(null); break;
                case "load": Assert.True(source.TryEditDraft(TutorialDocument(session) with { Showcase = new("tutorial", "tested", null, null, [row]) })); break;
                case "add": source.StepTitle = "New step"; source.StepInstructions = "Exact instruction"; source.AddStepCommand.Execute(null); break;
                case "row-move": source.MoveSelectedStepEarlierCommand.Execute(row); break;
                case "legacy": source.SelectedStep = row; source.RemoveStepCommand.Execute(null); Assert.Same(row, source.SelectedStep); break;
                case "restore": source.RestoreDraft(source.CaptureDraft()); break; default: source.ClearPrivateContext(); break;
            }
            ProjectOwnedSettle(host.Window); Assert.False(old.CanExecute(row)); var current = source.TutorialSteps;
            var added = new TutorialStepDto(12, "Current alias", "Real editable roster", null); current.Add(added); ProjectOwnedSettle(host.Window);
            Assert.Same(added, current[^1]); Assert.Equal(current, ContentCurrentValues(source).TutorialSteps);
            if (!ReferenceEquals(rows, current))
            {
                var raw = ContentStamp(source.FormRecovery); rows.Add(new(99, "Retired alias", "Mutable but not current", null));
                Assert.Same(raw, ContentStamp(source.FormRecovery)); Assert.DoesNotContain(current, value => value.Order == 99);
            }
        }
        catch (Exception error) { first = error; }
        finally { var cleanup = new PresentationCleanup(first); await host.Finish(cleanup); cleanup.ThrowIfFailed(); }
    }

    [AvaloniaFact]
    public async Task TypedRosterPreservesNonmemberReentrancyAndOriginalInvalidMovePartialPrefix()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var review = new ActionReviewViewModel(session); using var source = TutorialEditor(session, review);
        var rows = source.TutorialSteps; var initial = rows.ToArray(); var revision = TutorialInput(source);
        Assert.False(rows.Remove(new(20, "Nonmember", "No virtual mutation", null))); Assert.Equal(revision, TutorialInput(source));
        var nested = 0; NotifyCollectionChangedEventHandler observer = (_, _) =>
        { nested++; Assert.Throws<InvalidOperationException>(() => rows.Add(new(98, "Refused nested", "No mutation", null))); };
        rows.CollectionChanged += observer; try { rows.Add(new(4, "Real addition", "One notice", null)); } finally { rows.CollectionChanged -= observer; }
        Assert.Equal(1, nested); Assert.Equal(4, rows.Count); source.DiscardDraftCommand.Execute(null); source.NewDocument(); var raw = ContentStamp(source.FormRecovery);
        Assert.Throws<ArgumentOutOfRangeException>(() => rows.Move(0, rows.Count + 1)); Assert.Equal(3, rows.Count);
        Assert.DoesNotContain(rows, row => ReferenceEquals(row, initial[0])); Assert.Same(raw, ContentStamp(source.FormRecovery));
        rows.Clear(); rows.Add(initial[0]); Assert.Same(raw, ContentStamp(source.FormRecovery));
    }

    [AvaloniaFact]
    public async Task SharedRawHomeAndStandaloneRowsKeepTheirOriginalBindingsAndExactParameters()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null; Window? window = null, homeWindow = null;
        using var review = new ActionReviewViewModel(session); using var source = TutorialEditor(session, review);
        try
        {
            Assert.True(host.Main.Navigate("home")); host.Open();
            // Genuine standalone raw Home, not the now-converted common-owned shell position.
            var homeSource = Assert.IsType<HomeViewModel>(host.Main.CurrentModule);
            var home = Assert.IsType<HomeView>(new ViewLocator().Build(homeSource)); home.DataContext = homeSource;
            homeWindow = new() { Content = home, Width = 1100, Height = 1000 }; homeWindow.Show(); TutorialSettle(homeWindow);
            var stream = host.Workspace.Stream; var rawHome = Assert.Single(home.GetVisualDescendants().OfType<DocumentsView>());
            Assert.Same(stream, rawHome.DataContext); Assert.Same(stream.AddStepCommand, rawHome.FindControl<Button>("AddStepAction")!.Command);
            Assert.Same(stream.TutorialSteps, rawHome.FindControl<ItemsControl>("TutorialStepsList")!.ItemsSource);
            var raw = new DocumentsView { DataContext = source }; window = new() { Content = raw, Width = 1100, Height = 1000 };
            window.Show(); TutorialSettle(window); var row = source.TutorialSteps[1]; var earlier = TutorialButton(raw, "MoveTutorialStepEarlierAction", row);
            Assert.Same(source.MoveSelectedStepEarlierCommand, earlier.Command); Assert.Same(row, earlier.CommandParameter);
            new ButtonAutomationPeer(earlier).Invoke(); TutorialSettle(window); Assert.Equal(row.Title, source.TutorialSteps[0].Title);
            Assert.Same(source.TutorialSteps, raw.FindControl<ItemsControl>("TutorialStepsList")!.ItemsSource);
        }
        catch (Exception error) { first = error; }
        finally
        {
            var cleanup = new PresentationCleanup(first);
            if (homeWindow is not null) cleanup.Attempt(homeWindow.Close);
            if (window is not null) cleanup.Attempt(window.Close);
            await host.Finish(cleanup); cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task OriginalDraftWriteTaskSurvivesRosterRetirementAndOldAliasCannotQueueAnotherWrite()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var review = new ActionReviewViewModel(session); using var source = TutorialEditor(session, review);
        var storage = new PausingDraftStorage(); var store = new ConnectedDraftStore(storage, Path.Combine(_directory, "owned-tutorial-task"));
        using var drafts = new DraftPersistenceCoordinator(session, store, new Dictionary<string, ConnectedFeatureViewModel> { ["tutorial"] = source });
        var rows = source.TutorialSteps; Task? actual = null; Task? firstStore = null; Exception? first = null;
        try
        {
            rows.Add(new(4, "First write", "Original body", null)); actual = drafts.AutomaticCompletionTask;
            await storage.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            firstStore = drafts.AutomaticStoreWriteTask; Assert.NotNull(firstStore); Assert.False(actual.IsCompleted);
            source.DiscardDraftCommand.Execute(null); source.NewDocument(); var afterReset = drafts.AutomaticCompletionTask; rows.Add(new(5, "Old alias", "Cannot queue another write", null));
            Assert.Same(afterReset, drafts.AutomaticCompletionTask); Assert.Same(actual, drafts.AutomaticCompletionTask); Assert.False(actual.IsCompleted);
            source.StepTitle = "Newest current step"; source.StepInstructions = "Persist current original source"; source.AddStepCommand.Execute(null);
            storage.Release.TrySetResult(); await actual;
            var saved = await store.ReadAsync(session.ConfiguredGateway, session.Account!.AccountId, session.CurrentProfile!.Id, "tutorial", TestContext.Current.CancellationToken);
            Assert.Equal("Newest current step", saved!["steps"]![0]!["title"]!.GetValue<string>()); Assert.Single(source.TutorialSteps);
        }
        catch (Exception error) { first = error; }
        finally
        {
            storage.Release.TrySetResult(); var cleanup = new PresentationCleanup(first); Task? closing = null;
            cleanup.Attempt(() => closing = drafts.CloseAutomatic()); var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            foreach (var task in new[] { actual, firstStore, drafts.AutomaticCompletionTask, drafts.AutomaticSnapshotTask, drafts.AutomaticStoreWriteTask, closing })
                if (task is not null && joined.Add(task)) try { await task; } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.Attempt(drafts.Dispose); cleanup.ThrowIfFailed();
        }
    }
}

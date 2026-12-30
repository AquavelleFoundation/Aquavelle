// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Windows.Input;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Real public commands and actual row-template bindings; synthetic DTOs/transport only.
// All cases are source-only UNRUN. No physical provider, native/AT, server effect or R851 gate pass.
public sealed partial class CloudSessionTests
{
    private static ContentDocumentDto TutorialDocument(CloudSessionViewModel session) => new()
    {
        Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id, Kind = "showcase", Status = "draft",
        Revision = 7, Title = "Courtyard notebook", Summary = "Private tutorial", Body = "Original body", Language = "en",
        Media = [new() { Id = Guid.NewGuid(), Revision = 2, FileName = "First illustration.png", Status = "ready" },
            new() { Id = Guid.NewGuid(), Revision = 3, FileName = "Second illustration.png", Status = "ready" }]
    };
    private DocumentsViewModel TutorialEditor(CloudSessionViewModel session, ActionReviewViewModel review)
    {
        var editor = ContentMemoryEditor(session, review, "showcase");
        try
        {
            var document = TutorialDocument(session);
            document = document with { Showcase = new("tutorial", "tested", null, null,
                [new(1, "Prepare the bed", "Keep the original first instruction", document.Media[0].Id),
                 new(2, "Plant the seeds", "Keep the original middle instruction", document.Media[1].Id),
                 new(3, "Water gently", "Keep the original last instruction", null)]) };
            Assert.True(editor.TryEditDraft(document)); Assert.False(editor.HasDraft); return editor;
        }
        catch (Exception error)
        {
            var cleanup = new PresentationCleanup(error); cleanup.Attempt(editor.Dispose); cleanup.ThrowIfFailed(); throw;
        }
    }
    private static ICommand TutorialMove(DocumentsViewModel editor, int direction) => direction < 0
        ? editor.MoveSelectedStepEarlierCommand : editor.MoveSelectedStepLaterCommand;
    private static void TutorialSettle(Window window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    private static Button TutorialButton(DocumentsView view, string name, TutorialStepDto row) =>
        view.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name && ReferenceEquals(button.CommandParameter, row));

    [AvaloniaTheory]
    [InlineData(-1, -1)] [InlineData(-1, 0)] [InlineData(-1, 1)] [InlineData(1, -1)] [InlineData(1, 1)] [InlineData(1, 2)]
    public async Task TutorialMovePublishesOneContiguousSequenceAndPreservesEveryOriginalContentAndMedia(int direction, int selectedIndex)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        var original = editor.TutorialSteps; var rows = original.ToArray();
        var selected = selectedIndex < 0 ? null : rows[selectedIndex]; editor.SelectedStep = selected;
        var raw = ContentStamp(editor.FormRecovery); var notice = 0;
        editor.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != "") return; notice++;
            Assert.NotSame(original, editor.TutorialSteps); Assert.Equal(new[] { 1, 2, 3 }, editor.TutorialSteps.Select(row => row.Order));
            if (selected is null) Assert.Null(editor.SelectedStep);
            else Assert.Same(editor.TutorialSteps.Single(row => row.Title == selected.Title), editor.SelectedStep);
            Assert.Equal(editor.TutorialSteps, ContentCurrentValues(editor).TutorialSteps);
            Assert.True(editor.HasDraft);
        };
        var command = TutorialMove(editor, direction); Assert.True(command.CanExecute(rows[1])); command.Execute(rows[1]);
        Assert.Equal(1, notice); Assert.NotSame(raw, ContentStamp(editor.FormRecovery)); Assert.Equal(rows, original);
        var expected = rows.ToArray(); (expected[1], expected[1 + direction]) = (expected[1 + direction], expected[1]);
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.Equal(expected[index].Title, editor.TutorialSteps[index].Title);
            Assert.Equal(expected[index].Instructions, editor.TutorialSteps[index].Instructions);
            Assert.Equal(expected[index].MediaId, editor.TutorialSteps[index].MediaId);
        }
        Assert.Equal("", editor.StepTitle); Assert.Equal("", editor.StepInstructions); Assert.Null(editor.StepMedia);
        Assert.Null(editor.LastEditorSubmission); Assert.False(review.IsOpen); Assert.Equal(1, gateway.AccountRequests);
    }
    [AvaloniaTheory]
    [InlineData("none")] [InlineData("first")] [InlineData("last")] [InlineData("equal-row")] [InlineData("busy")] [InlineData("closed")]
    public async Task TutorialBoundaryAndForeignEqualRowsAreTrueNoOpsEvenForDirectExecute(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        var original = editor.TutorialSteps; object? parameter = null; ICommand command = editor.MoveSelectedStepEarlierCommand;
        if (boundary == "first") parameter = original[0];
        if (boundary == "last") { parameter = original[2]; command = editor.MoveSelectedStepLaterCommand; }
        if (boundary == "equal-row") parameter = original[1] with { };
        if (boundary == "busy") { parameter = original[1]; editor.IsBusy = true; }
        if (boundary == "closed") { parameter = original[1]; editor.Dispose(); }
        var current = editor.TutorialSteps; var raw = ContentStamp(editor.FormRecovery); var changed = 0;
        editor.PropertyChanged += (_, _) => changed++;
        Assert.False(command.CanExecute(parameter)); command.Execute(parameter);
        Assert.Same(current, editor.TutorialSteps); Assert.Same(raw, ContentStamp(editor.FormRecovery)); Assert.Equal(0, changed);
        Assert.Equal(new[] { 1, 2, 3 }, original.Select(row => row.Order)); Assert.Null(editor.LastEditorSubmission);
    }
    [AvaloniaFact]
    public async Task TutorialNullParameterFollowsSelectedContentAndOldClickedRowCannotBeReused()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        var row = editor.TutorialSteps[1]; editor.SelectedStep = row;
        editor.MoveSelectedStepEarlierCommand.Execute(null);
        Assert.Same(editor.TutorialSteps[0], editor.SelectedStep); Assert.Equal(row.Title, editor.SelectedStep!.Title);
        var current = editor.TutorialSteps; var raw = ContentStamp(editor.FormRecovery);
        Assert.False(editor.MoveSelectedStepLaterCommand.CanExecute(row)); editor.MoveSelectedStepLaterCommand.Execute(row);
        Assert.Same(current, editor.TutorialSteps); Assert.Same(raw, ContentStamp(editor.FormRecovery));
        editor.MoveSelectedStepLaterCommand.Execute(null); Assert.Same(editor.TutorialSteps[1], editor.SelectedStep);
        Assert.Equal(row.MediaId, editor.SelectedStep!.MediaId);
    }
    [AvaloniaTheory]
    [InlineData("input")] [InlineData("selection")] [InlineData("collection")] [InlineData("actor")] [InlineData("stop")]
    public async Task TutorialChangingReentryCannotCommitAnOlderReorderAcrossRawChoiceCollectionOrActorAba(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        var rows = editor.TutorialSteps; var original = rows.ToArray(); editor.SelectedStep = original[1]; var fired = false;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(editor.TutorialSteps)) return; fired = true;
            if (boundary == "input") { var title = editor.Title; editor.Title = "Later raw title"; editor.Title = title; }
            else if (boundary == "selection") { editor.SelectedStep = original[2]; editor.SelectedStep = original[1]; }
            else if (boundary == "collection") { var later = new TutorialStepDto(4, "Later", "Later", null); rows.Add(later); rows.Remove(later); }
            else if (boundary == "actor") { var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor; }
            else editor.Dispose();
        };
        editor.PropertyChanging += changing;
        try
        {
            editor.MoveSelectedStepEarlierCommand.Execute(original[1]); Assert.True(fired); Assert.Equal(original, rows);
            Assert.Equal(new[] { 1, 2, 3 }, rows.Select(row => row.Order));
            if (boundary is not ("actor" or "stop")) Assert.Same(rows, editor.TutorialSteps);
            else Assert.NotSame(rows, editor.TutorialSteps);
            Assert.Null(editor.LastEditorSubmission); Assert.Equal(1, gateway.AccountRequests);
        }
        finally { editor.PropertyChanging -= changing; }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task TutorialObserverFailureKeepsRawFirstAndDoesNotPartiallyRenumberOriginalRows(bool afterCommit)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        var rows = editor.TutorialSteps; var original = rows.ToArray(); var raw = ContentStamp(editor.FormRecovery);
        var failure = new IOException("Original tutorial order observer");
        PropertyChangingEventHandler changing = (_, args) => { if (!afterCommit && args.PropertyName == nameof(editor.TutorialSteps)) throw failure; };
        PropertyChangedEventHandler changed = (_, args) => { if (afterCommit && args.PropertyName == "") throw failure; };
        editor.PropertyChanging += changing; editor.PropertyChanged += changed;
        try
        {
            Assert.Same(failure, Assert.Throws<IOException>(() => editor.MoveSelectedStepEarlierCommand.Execute(original[1])));
            Assert.Equal(original, rows);
            if (!afterCommit) { Assert.Same(rows, editor.TutorialSteps); Assert.Same(raw, ContentStamp(editor.FormRecovery)); }
            else
            {
                Assert.NotSame(rows, editor.TutorialSteps); Assert.Equal(original[1].Title, editor.TutorialSteps[0].Title);
                Assert.Equal(editor.TutorialSteps, ContentCurrentValues(editor).TutorialSteps);
            }
        }
        finally { editor.PropertyChanging -= changing; editor.PropertyChanged -= changed; }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ActualTutorialRowsInvokeExactCommandsAndAllBindingsFollowLaterRawOrNestedReorder(bool nestedMove)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        var original = editor.TutorialSteps.ToArray(); editor.SelectedStep = original[1]; var fired = false;
        // Register before actual bindings: all-properties must be a complete multicast despite retirement here.
        editor.PropertyChanged += (_, args) =>
        {
            if (fired || args.PropertyName != "") return; fired = true;
            if (nestedMove) editor.MoveSelectedStepLaterCommand.Execute(editor.TutorialSteps[0]);
            else editor.Title = "Later title survives";
        };
        var view = new DocumentsView { DataContext = editor }; var window = new Window { Width = 1000, Height = 900, Content = new ScrollViewer { Content = view } };
        Exception? first = null;
        try
        {
            window.Show(); TutorialSettle(window);
            var old = TutorialButton(view, "MoveTutorialStepEarlierAction", original[1]);
            Assert.Same(editor.MoveSelectedStepEarlierCommand, old.Command); Assert.Same(original[1], old.CommandParameter);
            Assert.Equal("Move step earlier", AutomationProperties.GetName(old)); Assert.True(old.IsEffectivelyEnabled);
            new ButtonAutomationPeer(old).Invoke(); TutorialSettle(window); Assert.True(fired);
            var items = view.FindControl<ItemsControl>("TutorialStepsList")!; Assert.Same(editor.TutorialSteps, items.ItemsSource);
            Assert.Equal(nestedMove ? original[0].Title : original[1].Title, editor.TutorialSteps[0].Title);
            Assert.Same(editor.TutorialSteps[nestedMove ? 1 : 0], editor.SelectedStep);
            if (!nestedMove) Assert.Equal("Later title survives", editor.Title);
            foreach (var row in editor.TutorialSteps)
            {
                Assert.Same(row, TutorialButton(view, "MoveTutorialStepEarlierAction", row).CommandParameter);
                Assert.Same(editor.MoveSelectedStepLaterCommand, TutorialButton(view, "MoveTutorialStepLaterAction", row).Command);
                Assert.Same(editor.RemoveTutorialStepCommand, TutorialButton(view, "RemoveTutorialStepAction", row).Command);
            }
            Assert.False(TutorialButton(view, "MoveTutorialStepEarlierAction", editor.TutorialSteps[0]).IsEffectivelyEnabled);
            Assert.False(TutorialButton(view, "MoveTutorialStepLaterAction", editor.TutorialSteps[^1]).IsEffectivelyEnabled);
            Assert.False(editor.MoveSelectedStepEarlierCommand.CanExecute(original[1])); Assert.False(review.IsOpen);
        }
        catch (Exception error) { first = error; }
        finally
        {
            var cleanup = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
            cleanup.Attempt(window.Close); cleanup.ThrowIfFailed();
        }
    }
    [AvaloniaFact]
    public async Task TutorialAllPropertiesRebindsAutomaticDraftPersistenceAndRetiredAliasesCannotQueueNewWrites()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        var store = new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "tutorial-order-drafts"));
        using var drafts = new DraftPersistenceCoordinator(session, store, new Dictionary<string, ConnectedFeatureViewModel> { ["tutorial"] = editor });
        var old = editor.TutorialSteps; var clicked = old[1]; Task? firstWrite = null; Task? laterWrite = null;
        Exception? failure = null;
        try
        {
            editor.MoveSelectedStepEarlierCommand.Execute(clicked); firstWrite = drafts.AutomaticCompletionTask; await firstWrite;
            Assert.NotNull(drafts.AutomaticSnapshotTask); Assert.NotNull(drafts.AutomaticStoreWriteTask);
            var saved = await store.ReadAsync(session.ConfiguredGateway, session.Account!.AccountId, session.CurrentProfile!.Id, "tutorial", TestContext.Current.CancellationToken);
            Assert.Equal(clicked.Title, saved!["steps"]![0]!["title"]!.GetValue<string>());
            var settled = drafts.AutomaticCompletionTask; old.Add(new(4, "Retired alias", "Ignored", null));
            Assert.Same(settled, drafts.AutomaticCompletionTask); Assert.Equal(3, editor.TutorialSteps.Count);
            editor.TutorialSteps.Add(new(4, "New current step", "New current instruction", null));
            laterWrite = drafts.AutomaticCompletionTask; Assert.NotSame(settled, laterWrite); await laterWrite;
            saved = await store.ReadAsync(session.ConfiguredGateway, session.Account!.AccountId, session.CurrentProfile!.Id, "tutorial", TestContext.Current.CancellationToken);
            Assert.Equal("New current step", saved!["steps"]![3]!["title"]!.GetValue<string>());
            Assert.Equal(1, gateway.AccountRequests); Assert.False(review.IsOpen); Assert.Null(editor.LastEditorSubmission);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            var cleanup = failure is null ? new PresentationCleanup() : new PresentationCleanup(failure);
            Task? closing = null;
            cleanup.Attempt(() => closing = drafts.CloseAutomatic());
            var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            foreach (var task in new[] { firstWrite, laterWrite, drafts.AutomaticCompletionTask, drafts.AutomaticSnapshotTask, drafts.AutomaticStoreWriteTask, closing })
                if (task is not null && joined.Add(task)) try { await task; } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.Attempt(drafts.Dispose); cleanup.ThrowIfFailed();
        }
    }
    [AvaloniaFact]
    public async Task TutorialMoveRetainsUnaddedRawStepDetailsAndTheExistingUploadedMediaRoot()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        var media = editor.UploadedMedia; var chosen = media[0];
        editor.StepTitle = " Unadded raw title "; editor.StepInstructions = "Original\nunfinished instruction"; editor.StepMedia = chosen;
        editor.MoveSelectedStepEarlierCommand.Execute(editor.TutorialSteps[1]);
        Assert.Same(media, editor.UploadedMedia); Assert.Same(chosen, editor.StepMedia);
        var raw = ContentCurrentValues(editor);
        Assert.Equal(" Unadded raw title ", raw.Fields.StepTitle); Assert.Equal("Original\nunfinished instruction", raw.Fields.StepInstructions);
        Assert.Equal(chosen.Id, raw.PendingStepMedia!.Id); Assert.Equal(editor.TutorialSteps, raw.TutorialSteps);
        Assert.Null(editor.LastEditorSubmission); Assert.False(review.IsOpen); Assert.Equal(1, gateway.AccountRequests);
    }
    [AvaloniaFact]
    public async Task TutorialRowRemovePublishesContiguousRemainingStepsAndClearsOnlyTheRemovedSelection()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        var rows = editor.TutorialSteps; var removed = rows[1]; editor.SelectedStep = removed;
        editor.RemoveTutorialStepCommand.Execute(removed);
        Assert.Equal(3, rows.Count); Assert.Equal(new[] { 1, 2 }, editor.TutorialSteps.Select(row => row.Order)); Assert.Null(editor.SelectedStep);
        Assert.Equal(rows[0].Title, editor.TutorialSteps[0].Title); Assert.Equal(rows[2].MediaId, editor.TutorialSteps[1].MediaId);
        Assert.Equal(editor.TutorialSteps, ContentCurrentValues(editor).TutorialSteps);
        var current = editor.TutorialSteps; editor.RemoveTutorialStepCommand.Execute(removed); Assert.Same(current, editor.TutorialSteps);
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task AddTutorialStepCommitsExactRowAndConsumedDetailsWithoutNarrowingOriginalAdmission(bool outsideTutorialEditor)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session);
        using var editor = outsideTutorialEditor ? ContentMemoryEditor(session, review, "news") : TutorialEditor(session, review);
        var original = editor.TutorialSteps; var rows = original.ToArray(); var media = TutorialDocument(session).Media[0];
        var selected = rows.Length == 0 ? new TutorialStepDto(19, "Unchanged selection", "Not normalized", null) : rows[1];
        editor.SelectedStep = selected; editor.StepTitle = "  Plant 🌱  "; editor.StepInstructions = "First line\n  Keep the exact body 🌿 "; editor.StepMedia = media;
        if (outsideTutorialEditor) { Assert.False(editor.IsEditing); Assert.False(editor.IsShowcase); editor.IsBusy = true; }
        var uploaded = editor.UploadedMedia; var oldEvents = 0; original.CollectionChanged += (_, _) => oldEvents++;
        editor.AddStepCommand.Execute(null);
        Assert.NotSame(original, editor.TutorialSteps); Assert.Equal(rows, original); Assert.Equal(0, oldEvents);
        Assert.Equal(rows.Length + 1, editor.TutorialSteps.Count);
        for (var index = 0; index < rows.Length; index++) Assert.Same(rows[index], editor.TutorialSteps[index]);
        var added = editor.TutorialSteps[^1]; Assert.Equal(rows.Length + 1, added.Order);
        Assert.Equal("  Plant 🌱  ", added.Title); Assert.Equal("First line\n  Keep the exact body 🌿 ", added.Instructions); Assert.Equal(media.Id, added.MediaId);
        Assert.Same(uploaded, editor.UploadedMedia); Assert.Same(selected, editor.SelectedStep);
        Assert.Equal("", editor.StepTitle); Assert.Equal("", editor.StepInstructions); Assert.Null(editor.StepMedia);
        var raw = ContentCurrentValues(editor);
        Assert.Equal(editor.TutorialSteps, raw.TutorialSteps); Assert.Equal("", raw.Fields.StepTitle); Assert.Equal("", raw.Fields.StepInstructions); Assert.Null(raw.PendingStepMedia);
        Assert.Null(editor.LastEditorSubmission); Assert.False(review.IsOpen); Assert.Equal(1, gateway.AccountRequests);
    }
    [AvaloniaTheory]
    [InlineData("detail-aba")] [InlineData("editor-root")] [InlineData("actor-aba")] [InlineData("stop")]
    public async Task AddTutorialStepChangingCannotConsumeInputAfterItsOriginalEditorWasRetired(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        var original = editor.TutorialSteps; var rows = original.ToArray();
        editor.StepTitle = "Original detail title"; editor.StepInstructions = "Original detail body"; editor.StepMedia = editor.UploadedMedia[0];
        var fired = false; object? replacementRoot = null;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(editor.StepInstructions)) return; fired = true;
            if (boundary == "detail-aba") { editor.StepTitle = "Later detail"; editor.StepTitle = "Original detail title"; }
            else if (boundary == "editor-root")
            {
                editor.DiscardDraftCommand.Execute(null);
                Assert.True(editor.TryEditDraft(TutorialDocument(session) with { Title = "New editor root" }));
                editor.StepTitle = "New root pending title"; editor.StepInstructions = "New root pending body"; replacementRoot = editor.TutorialSteps;
            }
            else if (boundary == "actor-aba") { var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor; }
            else editor.Dispose();
        };
        editor.PropertyChanging += changing;
        try
        {
            editor.AddStepCommand.Execute(null); Assert.True(fired);
            if (boundary == "detail-aba")
            {
                Assert.Same(original, editor.TutorialSteps); Assert.Equal(rows, original);
                Assert.Equal("Original detail title", editor.StepTitle); Assert.Equal("Original detail body", editor.StepInstructions); Assert.Same(editor.UploadedMedia[0], editor.StepMedia);
            }
            else if (boundary == "editor-root")
            {
                Assert.Same(replacementRoot, editor.TutorialSteps); Assert.Empty(editor.TutorialSteps); Assert.Equal("New editor root", editor.Title);
                Assert.Equal("New root pending title", editor.StepTitle); Assert.Equal("New root pending body", editor.StepInstructions);
            }
            else { Assert.NotSame(original, editor.TutorialSteps); Assert.Empty(editor.TutorialSteps); }
            Assert.Null(editor.LastEditorSubmission); Assert.False(review.IsOpen); Assert.Equal(1, gateway.AccountRequests);
        }
        finally { editor.PropertyChanging -= changing; }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task AddTutorialStepObserverFailureKeepsRawFirstAndNeverLeavesAHalfConsumedDetail(bool afterCommit)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        var rows = editor.TutorialSteps; var original = rows.ToArray(); var chosen = editor.UploadedMedia[0];
        editor.StepTitle = "Original detail title"; editor.StepInstructions = "Original detail body"; editor.StepMedia = chosen;
        var raw = ContentStamp(editor.FormRecovery); var failure = new IOException("Original AddStep observer");
        PropertyChangingEventHandler changing = (_, args) => { if (!afterCommit && args.PropertyName == nameof(editor.StepInstructions)) throw failure; };
        PropertyChangedEventHandler changed = (_, args) => { if (afterCommit && args.PropertyName == "") throw failure; };
        editor.PropertyChanging += changing; editor.PropertyChanged += changed;
        try
        {
            Assert.Same(failure, Assert.Throws<IOException>(() => editor.AddStepCommand.Execute(null))); Assert.Equal(original, rows);
            if (!afterCommit)
            {
                Assert.Same(rows, editor.TutorialSteps); Assert.Same(raw, ContentStamp(editor.FormRecovery));
                Assert.Equal("Original detail title", editor.StepTitle); Assert.Equal("Original detail body", editor.StepInstructions); Assert.Same(chosen, editor.StepMedia);
            }
            else
            {
                Assert.NotSame(rows, editor.TutorialSteps); Assert.Equal(4, editor.TutorialSteps.Count);
                Assert.Equal("Original detail title", editor.TutorialSteps[^1].Title); Assert.Equal("Original detail body", editor.TutorialSteps[^1].Instructions); Assert.Equal(chosen.Id, editor.TutorialSteps[^1].MediaId);
                Assert.Equal("", editor.StepTitle); Assert.Equal("", editor.StepInstructions); Assert.Null(editor.StepMedia);
                var captured = ContentCurrentValues(editor);
                Assert.Equal(editor.TutorialSteps, captured.TutorialSteps); Assert.Equal("", captured.Fields.StepTitle); Assert.Equal("", captured.Fields.StepInstructions); Assert.Null(captured.PendingStepMedia);
            }
        }
        finally { editor.PropertyChanging -= changing; editor.PropertyChanged -= changed; }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ActualAddStepButtonPreservesLaterCommandCallbackDetailsAndCompleteEditorBindings(bool nestedAdd)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        editor.StepTitle = "First detail"; editor.StepInstructions = "First exact body"; editor.StepMedia = editor.UploadedMedia[0];
        var firstMedia = editor.StepMedia; var laterMedia = editor.UploadedMedia[1]; var armed = false; var fired = false;
        EventHandler availability = (_, _) =>
        {
            if (!armed || fired) return; fired = true;
            editor.StepTitle = "Later detail"; editor.StepInstructions = "Later exact body"; editor.StepMedia = laterMedia;
            if (nestedAdd) editor.AddStepCommand.Execute(null);
        };
        // This is the actual availability callback invoked by the former live CollectionChanged path.
        editor.MoveSelectedStepEarlierCommand.CanExecuteChanged += availability;
        var view = new DocumentsView { DataContext = editor }; var window = new Window { Width = 1000, Height = 900, Content = new ScrollViewer { Content = view } };
        Exception? first = null;
        try
        {
            window.Show(); TutorialSettle(window);
            var button = view.GetVisualDescendants().OfType<Button>().Single(target => ReferenceEquals(target.Command, editor.AddStepCommand));
            Assert.True(button.IsEffectivelyEnabled); armed = true; new ButtonAutomationPeer(button).Invoke(); TutorialSettle(window); Assert.True(fired);
            Assert.Equal(nestedAdd ? 5 : 4, editor.TutorialSteps.Count);
            Assert.Equal("First detail", editor.TutorialSteps[3].Title); Assert.Equal("First exact body", editor.TutorialSteps[3].Instructions); Assert.Equal(firstMedia!.Id, editor.TutorialSteps[3].MediaId);
            if (nestedAdd)
            {
                Assert.Equal("Later detail", editor.TutorialSteps[4].Title); Assert.Equal("Later exact body", editor.TutorialSteps[4].Instructions); Assert.Equal(laterMedia.Id, editor.TutorialSteps[4].MediaId);
            }
            Assert.Equal(nestedAdd ? "" : "Later detail", editor.StepTitle); Assert.Equal(nestedAdd ? "" : "Later exact body", editor.StepInstructions);
            if (nestedAdd) Assert.Null(editor.StepMedia); else Assert.Same(laterMedia, editor.StepMedia);
            var boxes = view.GetVisualDescendants().OfType<TextBox>().ToArray();
            Assert.Equal(editor.StepTitle, boxes.Single(box => AutomationProperties.GetName(box) == "Step title").Text);
            Assert.Equal(editor.StepInstructions, boxes.Single(box => AutomationProperties.GetName(box) == "Step instructions").Text);
            Assert.Same(editor.TutorialSteps, view.FindControl<ItemsControl>("TutorialStepsList")!.ItemsSource);
            var raw = ContentCurrentValues(editor);
            Assert.Equal(editor.TutorialSteps, raw.TutorialSteps); Assert.Equal(editor.StepTitle, raw.Fields.StepTitle); Assert.Equal(editor.StepInstructions, raw.Fields.StepInstructions);
            Assert.Equal(editor.StepMedia?.Id, raw.PendingStepMedia?.Id); Assert.Null(editor.LastEditorSubmission); Assert.False(review.IsOpen);
        }
        catch (Exception error) { first = error; }
        finally
        {
            editor.MoveSelectedStepEarlierCommand.CanExecuteChanged -= availability;
            var cleanup = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
            cleanup.Attempt(window.Close); cleanup.ThrowIfFailed();
        }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task AddTutorialStepAvailabilityReentryPreservesANewerEditorRootOrReturnedActor(bool actorAba)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        editor.StepTitle = "Original detail"; editor.StepInstructions = "Original body"; var media = editor.UploadedMedia[0]; editor.StepMedia = media;
        var fired = false; object? laterRoot = null;
        EventHandler availability = (_, _) =>
        {
            if (fired) return; fired = true;
            if (actorAba) { var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor; }
            else
            {
                editor.DiscardDraftCommand.Execute(null);
                Assert.True(editor.TryEditDraft(TutorialDocument(session) with { Title = "Later editor source" }));
            }
            editor.StepTitle = "Later pending title"; editor.StepInstructions = "Later pending body"; editor.StepMedia = media;
            laterRoot = editor.TutorialSteps;
        };
        editor.MoveSelectedStepEarlierCommand.CanExecuteChanged += availability;
        try
        {
            editor.AddStepCommand.Execute(null); Assert.True(fired); Assert.Same(laterRoot, editor.TutorialSteps); Assert.Empty(editor.TutorialSteps);
            Assert.Equal("Later pending title", editor.StepTitle); Assert.Equal("Later pending body", editor.StepInstructions); Assert.Same(media, editor.StepMedia);
            if (!actorAba) Assert.Equal("Later editor source", editor.Title);
            var raw = ContentCurrentValues(editor);
            Assert.Equal("Later pending title", raw.Fields.StepTitle); Assert.Equal("Later pending body", raw.Fields.StepInstructions); Assert.Equal(media.Id, raw.PendingStepMedia!.Id);
            Assert.Empty(raw.TutorialSteps); Assert.Null(editor.LastEditorSubmission); Assert.False(review.IsOpen); Assert.Equal(1, gateway.AccountRequests);
        }
        finally { editor.MoveSelectedStepEarlierCommand.CanExecuteChanged -= availability; }
    }
    [AvaloniaFact]
    public async Task AddTutorialStepDraftSnapshotContainsTheCommittedRowAndClearedDetailsWithoutFollowingRetiredAliases()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        editor.StepTitle = "Persist this detail"; editor.StepInstructions = "Persist this exact body"; editor.StepMedia = editor.UploadedMedia[1];
        var chosen = editor.StepMedia; var old = editor.TutorialSteps;
        var store = new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "tutorial-add-drafts"));
        using var drafts = new DraftPersistenceCoordinator(session, store, new Dictionary<string, ConnectedFeatureViewModel> { ["tutorial"] = editor });
        Task? write = null; Exception? failure = null;
        try
        {
            editor.AddStepCommand.Execute(null); write = drafts.AutomaticCompletionTask; await write;
            var saved = await store.ReadAsync(session.ConfiguredGateway, session.Account!.AccountId, session.CurrentProfile!.Id, "tutorial", TestContext.Current.CancellationToken);
            Assert.Equal("Persist this detail", saved!["steps"]![3]!["title"]!.GetValue<string>());
            Assert.Equal("Persist this exact body", saved["steps"]![3]!["instructions"]!.GetValue<string>());
            Assert.Equal(chosen!.Id.ToString(), saved["steps"]![3]!["mediaId"]!.GetValue<string>());
            Assert.Equal("", saved["StepTitle"]!.GetValue<string>()); Assert.Equal("", saved["StepInstructions"]!.GetValue<string>()); Assert.Null(saved["stepMediaId"]);
            var settled = drafts.AutomaticCompletionTask; old.Add(new(4, "Retired alias", "Must not persist", null));
            Assert.Same(settled, drafts.AutomaticCompletionTask); Assert.Equal(4, editor.TutorialSteps.Count);
            Assert.Equal("Persist this detail", editor.TutorialSteps[^1].Title); Assert.Null(editor.LastEditorSubmission); Assert.False(review.IsOpen);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            var cleanup = failure is null ? new PresentationCleanup() : new PresentationCleanup(failure); Task? closing = null;
            cleanup.Attempt(() => closing = drafts.CloseAutomatic());
            var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            foreach (var task in new[] { write, drafts.AutomaticCompletionTask, drafts.AutomaticSnapshotTask, drafts.AutomaticStoreWriteTask, closing })
                if (task is not null && joined.Add(task)) try { await task; } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            foreach (var task in new[] { drafts.AutomaticSnapshotTask, drafts.AutomaticStoreWriteTask })
                if (task is not null && joined.Add(task)) try { await task; } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.Attempt(drafts.Dispose); cleanup.ThrowIfFailed();
        }
    }
    [AvaloniaTheory]
    [InlineData("member")] [InlineData("equal")] [InlineData("nonmember")] [InlineData("legacy-admission")]
    public async Task LegacyStepRemoveRetainsValueMatchingFullRenumberSelectionAndUnrestrictedAdmission(string mode)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        if (mode == "legacy-admission") { editor.IsEditing = false; editor.Kind = "knowledge"; editor.IsBusy = true; }
        var old = editor.TutorialSteps;
        for (var index = 0; index < old.Count; index++) old[index] = old[index] with { Order = 10 + index * 10 };
        var original = old.ToArray(); var uploaded = editor.UploadedMedia;
        editor.StepTitle = " Unadded title "; editor.StepInstructions = "Unadded\nexact body"; editor.StepMedia = uploaded[0];
        var selected = mode == "nonmember" ? new TutorialStepDto(99, "Not a member", "Still renumber existing rows", null)
            : mode == "equal" ? original[1] with { } : original[1];
        editor.SelectedStep = selected; var oldEvents = 0; old.CollectionChanged += (_, _) => oldEvents++;
        Assert.True(editor.RemoveStepCommand.CanExecute(null)); editor.RemoveStepCommand.Execute(null);
        Assert.NotSame(old, editor.TutorialSteps); Assert.Equal(original, old); Assert.Equal(0, oldEvents); Assert.Same(selected, editor.SelectedStep);
        var expected = mode == "nonmember" ? original : new[] { original[0], original[2] };
        Assert.Equal(expected.Length, editor.TutorialSteps.Count);
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.Equal(index + 1, editor.TutorialSteps[index].Order); Assert.NotSame(expected[index], editor.TutorialSteps[index]);
            Assert.Equal(expected[index].Title, editor.TutorialSteps[index].Title); Assert.Equal(expected[index].Instructions, editor.TutorialSteps[index].Instructions);
            Assert.Equal(expected[index].MediaId, editor.TutorialSteps[index].MediaId);
        }
        Assert.Same(uploaded, editor.UploadedMedia); Assert.Same(uploaded[0], editor.StepMedia);
        Assert.Equal(" Unadded title ", editor.StepTitle); Assert.Equal("Unadded\nexact body", editor.StepInstructions);
        var raw = ContentCurrentValues(editor);
        Assert.Equal(editor.TutorialSteps, raw.TutorialSteps); Assert.Equal(editor.StepTitle, raw.Fields.StepTitle); Assert.Equal(uploaded[0].Id, raw.PendingStepMedia!.Id);
        if (mode == "legacy-admission") { Assert.True(editor.IsBusy); Assert.False(editor.IsEditing); Assert.False(editor.IsShowcase); }
        Assert.Null(editor.LastEditorSubmission); Assert.False(review.IsOpen); Assert.Equal(1, gateway.AccountRequests);
    }
    [AvaloniaTheory] [InlineData("none")] [InlineData("empty")] [InlineData("disposed")]
    public async Task LegacyStepRemoveKeepsItsTrueNoOpsWithoutChangingRawIdentity(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        if (boundary != "none") editor.SelectedStep = editor.TutorialSteps[1];
        if (boundary == "empty") { var selected = editor.SelectedStep; editor.DiscardDraftCommand.Execute(null); editor.SelectedStep = selected; }
        if (boundary == "disposed") editor.Dispose();
        var rows = editor.TutorialSteps; var raw = ContentStamp(editor.FormRecovery); var selectedBefore = editor.SelectedStep; var notices = 0;
        editor.PropertyChanged += (_, _) => notices++;
        editor.RemoveStepCommand.Execute(null);
        Assert.Same(rows, editor.TutorialSteps); Assert.Same(raw, ContentStamp(editor.FormRecovery)); Assert.Same(selectedBefore, editor.SelectedStep); Assert.Equal(0, notices);
    }
    [AvaloniaTheory] [InlineData("raw-aba")] [InlineData("selection-aba")] [InlineData("actor-aba")] [InlineData("stop")]
    public async Task LegacyStepRemoveChangingCannotReplaceALaterInputSelectionActorOrStoppedRoot(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        var rows = editor.TutorialSteps; var original = rows.ToArray(); editor.SelectedStep = original[1]; var fired = false;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(editor.TutorialSteps)) return; fired = true;
            if (boundary == "raw-aba") { var value = editor.StepTitle; editor.StepTitle = "Later detail"; editor.StepTitle = value; }
            else if (boundary == "selection-aba") { editor.SelectedStep = original[2]; editor.SelectedStep = original[1]; }
            else if (boundary == "actor-aba") { var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor; }
            else editor.Dispose();
        };
        editor.PropertyChanging += changing;
        try
        {
            editor.RemoveStepCommand.Execute(null); Assert.True(fired); Assert.Equal(original, rows);
            if (boundary is "raw-aba" or "selection-aba") { Assert.Same(rows, editor.TutorialSteps); Assert.Same(original[1], editor.SelectedStep); }
            else { Assert.NotSame(rows, editor.TutorialSteps); Assert.Empty(editor.TutorialSteps); }
            Assert.Null(editor.LastEditorSubmission); Assert.False(review.IsOpen);
        }
        finally { editor.PropertyChanging -= changing; }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task LegacyStepRemoveAvailabilityCannotRenumberLaterBoundRowsOrReplaceTheirSelectedReference(bool replaceRoot)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        var old = editor.TutorialSteps; var original = old.ToArray(); editor.SelectedStep = original[1];
        var armed = false; var fired = false; object? laterRoot = null;
        var later = new TutorialStepDto(91, "Later exact row", "Later exact instruction", editor.UploadedMedia[1].Id);
        EventHandler availability = (_, _) =>
        {
            if (!armed || fired) return; fired = true;
            if (replaceRoot)
            {
                editor.DiscardDraftCommand.Execute(null);
                Assert.True(editor.TryEditDraft(TutorialDocument(session) with { Title = "Later editor" }));
            }
            editor.TutorialSteps.Add(later); editor.SelectedStep = later; editor.StepTitle = "Later unfinished title";
            laterRoot = editor.TutorialSteps;
        };
        // Actual command availability is reached by both the old live Remove and the new complete handover.
        editor.MoveSelectedStepEarlierCommand.CanExecuteChanged += availability;
        var view = new DocumentsView { DataContext = editor }; var window = new Window { Width = 1000, Height = 900, Content = new ScrollViewer { Content = view } };
        Exception? failure = null;
        try
        {
            window.Show(); TutorialSettle(window); armed = true; editor.RemoveStepCommand.Execute(null); TutorialSettle(window);
            Assert.True(fired); Assert.Same(laterRoot, editor.TutorialSteps); Assert.Same(later, editor.TutorialSteps[^1]); Assert.Equal(91, later.Order);
            Assert.Same(later, editor.SelectedStep); Assert.Equal("Later unfinished title", editor.StepTitle); Assert.Equal(original, old);
            Assert.Equal(replaceRoot ? 1 : 3, editor.TutorialSteps.Count);
            Assert.Same(editor.TutorialSteps, view.FindControl<ItemsControl>("TutorialStepsList")!.ItemsSource);
            Assert.Same(later, TutorialButton(view, "RemoveTutorialStepAction", later).CommandParameter);
            Assert.Equal(editor.StepTitle, view.GetVisualDescendants().OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "Step title").Text);
            var raw = ContentCurrentValues(editor);
            Assert.Equal(editor.TutorialSteps, raw.TutorialSteps); Assert.Equal(91, raw.TutorialSteps[^1].Order); Assert.Equal(editor.StepTitle, raw.Fields.StepTitle);
            Assert.Null(editor.LastEditorSubmission); Assert.False(review.IsOpen);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            editor.MoveSelectedStepEarlierCommand.CanExecuteChanged -= availability;
            var cleanup = failure is null ? new PresentationCleanup() : new PresentationCleanup(failure); cleanup.Attempt(window.Close); cleanup.ThrowIfFailed();
        }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task LegacyStepRemoveObserverFailureKeepsRawFirstAndOnlyWholeBeforeOrAfterFacts(bool afterCommit)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        var old = editor.TutorialSteps; var original = old.ToArray(); editor.SelectedStep = original[1]; var raw = ContentStamp(editor.FormRecovery);
        var failure = new IOException("Legacy removal observer");
        PropertyChangingEventHandler changing = (_, args) => { if (!afterCommit && args.PropertyName == nameof(editor.TutorialSteps)) throw failure; };
        PropertyChangedEventHandler changed = (_, args) => { if (afterCommit && args.PropertyName == "") throw failure; };
        editor.PropertyChanging += changing; editor.PropertyChanged += changed;
        try
        {
            Assert.Same(failure, Assert.Throws<IOException>(() => editor.RemoveStepCommand.Execute(null))); Assert.Equal(original, old); Assert.Same(original[1], editor.SelectedStep);
            if (!afterCommit) { Assert.Same(old, editor.TutorialSteps); Assert.Same(raw, ContentStamp(editor.FormRecovery)); }
            else
            {
                Assert.NotSame(old, editor.TutorialSteps); Assert.Equal(new[] { original[0].Title, original[2].Title }, editor.TutorialSteps.Select(row => row.Title));
                Assert.Equal(new[] { 1, 2 }, editor.TutorialSteps.Select(row => row.Order)); Assert.Equal(editor.TutorialSteps, ContentCurrentValues(editor).TutorialSteps);
            }
        }
        finally { editor.PropertyChanging -= changing; editor.PropertyChanged -= changed; }
    }
    [AvaloniaFact]
    public async Task LegacyStepRemoveDraftPumpUsesTheWholeCommittedSequenceAndIgnoresRetiredAliases()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = TutorialEditor(session, review);
        var old = editor.TutorialSteps; var removed = old[1]; editor.SelectedStep = removed;
        var store = new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "legacy-step-remove-drafts"));
        using var drafts = new DraftPersistenceCoordinator(session, store, new Dictionary<string, ConnectedFeatureViewModel> { ["tutorial"] = editor });
        Task? write = null; Exception? failure = null;
        try
        {
            editor.RemoveStepCommand.Execute(null); write = drafts.AutomaticCompletionTask; await write;
            var saved = await store.ReadAsync(session.ConfiguredGateway, session.Account!.AccountId, session.CurrentProfile!.Id, "tutorial", TestContext.Current.CancellationToken);
            Assert.Equal(2, saved!["steps"]!.AsArray().Count); Assert.Equal(1, saved["steps"]![0]!["order"]!.GetValue<int>()); Assert.Equal(2, saved["steps"]![1]!["order"]!.GetValue<int>());
            Assert.Equal(old[0].Title, saved["steps"]![0]!["title"]!.GetValue<string>()); Assert.Equal(old[2].Title, saved["steps"]![1]!["title"]!.GetValue<string>());
            Assert.Same(removed, editor.SelectedStep); Assert.Equal(3, old.Count);
            var settled = drafts.AutomaticCompletionTask; old.Add(new(77, "Retired alias", "Does not queue", null));
            Assert.Same(settled, drafts.AutomaticCompletionTask); Assert.Equal(2, editor.TutorialSteps.Count);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            var cleanup = failure is null ? new PresentationCleanup() : new PresentationCleanup(failure); Task? closing = null;
            cleanup.Attempt(() => closing = drafts.CloseAutomatic()); var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            foreach (var task in new[] { write, drafts.AutomaticCompletionTask, drafts.AutomaticSnapshotTask, drafts.AutomaticStoreWriteTask, closing })
                if (task is not null && joined.Add(task)) try { await task; } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            foreach (var task in new[] { drafts.AutomaticSnapshotTask, drafts.AutomaticStoreWriteTask })
                if (task is not null && joined.Add(task)) try { await task; } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.Attempt(drafts.Dispose); cleanup.ThrowIfFailed();
        }
    }
}

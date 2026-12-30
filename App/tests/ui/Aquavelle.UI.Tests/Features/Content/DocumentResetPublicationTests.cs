// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Windows.Input;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Localization;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Actual public commands, stock bindings and original draft pump; synthetic services only.
// All cases UNRUN. No provider, Server commit, App-native/AT or R851 composition pass.
public sealed partial class CloudSessionTests
{
    private DocumentsViewModel ResetEditor(CloudSessionViewModel session, ActionReviewViewModel review, string command)
    {
        var editor = MappingEditor(session, review);
        try
        {
            editor.Title = "Original title"; editor.Summary = "Original summary"; editor.Body = "Original body";
            editor.SourceAuthor = "Original author"; editor.SourceUrl = " Original URL "; editor.Setting = "Original setting";
            editor.SourceLanguage = "fr"; editor.Language = "ta"; editor.Visibility = "public";
            editor.InventionStage = "unsupported retained stage"; editor.TranslationLanguage = "de";
            editor.UploadedMedia.Add(new() { Id = Guid.NewGuid(), FileName = "Original image.png", Revision = 3 });
            editor.TutorialSteps.Add(new(1, "Original step", "Original instructions", editor.UploadedMedia[0].Id));
            editor.SelectedStep = editor.TutorialSteps[0]; editor.SelectedMapping = editor.TaxonMappings[0];
            editor.StepTitle = "Pending step"; editor.StepInstructions = "Pending instructions"; editor.StepMedia = editor.UploadedMedia[0];
            MappingInput(editor, "Pending", " Original pending URL ");
            if (command == "new") editor.IsEditing = false;
            else { editor.TranslationTitle = "Original translation title"; editor.TranslationSummary = "Original translation summary"; editor.TranslationBody = "Original translation body"; }
            editor.IsBusy = true; // These original reset commands have no Busy admission gate.
            return editor;
        }
        catch (Exception error)
        { var cleanup = new PresentationCleanup(error); cleanup.Attempt(editor.Dispose); cleanup.ThrowIfFailed(); throw; }
    }
    private static ICommand ResetCommand(DocumentsViewModel editor, string command) => command switch
    { "new" => editor.NewDocumentCommand, "discard" => editor.DiscardDraftCommand, _ => editor.ClearTranslationCommand };
    private static string ResetBoundary(string command) => command == "translation" ? nameof(DocumentsViewModel.TranslationBody) : nameof(DocumentsViewModel.Title);
    private static void ResetLaterRaw(DocumentsViewModel editor, string command, string text)
    { if (command == "translation") editor.TranslationTitle = text; else editor.MappingTaxonId = text; }
    private static string ResetRaw(DocumentsViewModel editor, string command) => command == "translation" ? editor.TranslationTitle : editor.MappingTaxonId;
    private static TextBox ResetBox(DocumentsView view, string key) => view.GetVisualDescendants().OfType<TextBox>()
        .Single(box => AutomationProperties.GetName(box) == AppText.Get(key));
    private static void ResetSettle(Window window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }

    [AvaloniaTheory] [InlineData("new")] [InlineData("discard")] [InlineData("translation")]
    public async Task ResetCommitsOnlyItsOriginalFieldsAndPreservesRetainedBaselineContextAndAliases(string command)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ResetEditor(session, review, command);
        var before = editor.CaptureDraft(); var media = editor.UploadedMedia; var steps = editor.TutorialSteps; var mappings = editor.TaxonMappings;
        var originalMedia = media.ToArray(); var originalSteps = steps.ToArray(); var originalMappings = mappings.ToArray();
        var selected = editor.Selected; var selectedMapping = editor.SelectedMapping; var selectedStep = editor.SelectedStep;
        var collectionEvents = 0; media.CollectionChanged += (_, _) => collectionEvents++; steps.CollectionChanged += (_, _) => collectionEvents++; mappings.CollectionChanged += (_, _) => collectionEvents++;
        var earliest = DateTimeOffset.UtcNow; ResetCommand(editor, command).Execute(null); var after = editor.CaptureDraft();
        Assert.Equal(originalMedia, media); Assert.Equal(originalSteps, steps); Assert.Equal(originalMappings, mappings); Assert.Equal(0, collectionEvents);
        Assert.Same(selected, editor.Selected); Assert.Same(selectedMapping, editor.SelectedMapping); Assert.Equal("unsupported retained stage", editor.InventionStage); Assert.Equal("de", editor.TranslationLanguage);
        if (command == "translation")
        {
            Assert.Same(media, editor.UploadedMedia); Assert.Same(steps, editor.TutorialSteps); Assert.Same(mappings, editor.TaxonMappings); Assert.Same(selectedStep, editor.SelectedStep);
            Assert.Equal("Original title", editor.Title); Assert.Equal("Original body", editor.Body); Assert.True(editor.IsEditing);
            foreach (var key in before.Select(pair => pair.Key).Where(key => key is not ("TranslationTitle" or "TranslationSummary" or "TranslationBody")))
                Assert.Equal(before[key]?.ToJsonString(), after[key]?.ToJsonString());
            Assert.Equal("", editor.TranslationTitle); Assert.Equal("", editor.TranslationSummary); Assert.Equal("", editor.TranslationBody);
        }
        else
        {
            Assert.NotSame(media, editor.UploadedMedia); Assert.NotSame(steps, editor.TutorialSteps); Assert.NotSame(mappings, editor.TaxonMappings);
            Assert.Empty(editor.UploadedMedia); Assert.Empty(editor.TutorialSteps); Assert.Empty(editor.TaxonMappings);
            Assert.Equal("", editor.Title); Assert.Equal("", editor.Summary); Assert.Equal("", editor.Body); Assert.Equal("", editor.StepTitle); Assert.Equal("", editor.StepInstructions); Assert.Null(editor.StepMedia);
            foreach (var key in new[] { "MappingSource", "MappingDataset", "MappingVersion", "MappingTaxonId", "MappingUrl" }) Assert.Equal("", after[key]!.GetValue<string>());
            Assert.Null(after["editorId"]); Assert.False(editor.IsCorrection);
            if (command == "new")
            {
                Assert.True(editor.IsEditing); Assert.False(editor.HasDraft); Assert.Equal("private", editor.Visibility); Assert.Equal(editor.Language, editor.SourceLanguage);
                Assert.Equal("", editor.SourceAuthor); Assert.Equal("", editor.SourceUrl); Assert.Equal("", editor.Setting); Assert.Equal("current", editor.SourceCorrectionStatus);
                Assert.Null(after["revision"]); Assert.Null(after["snapshot"]); Assert.Null(after["linkedProjectId"]); Assert.Null(editor.LinkedProject);
                Assert.InRange(DateTimeOffset.Parse(after["sourceRetrieved"]!.GetValue<string>()), earliest, DateTimeOffset.UtcNow);
                Assert.NotEqual(before["saved"]!.GetValue<string>(), after["saved"]!.GetValue<string>()); Assert.Same(selectedStep, editor.SelectedStep);
            }
            else
            {
                Assert.False(editor.IsEditing); Assert.Null(editor.SelectedStep); Assert.True(editor.HasDraft); // Translation is deliberately retained.
                foreach (var key in new[] { "revision", "snapshot", "sourceRetrieved", "linkedProjectId", "saved", "Language", "SourceLanguage", "Visibility", "SourceAuthor", "SourceUrl", "Setting", "TranslationTitle", "TranslationSummary", "TranslationBody" })
                    Assert.Equal(before[key]?.ToJsonString(), after[key]?.ToJsonString());
            }
        }
        var raw = ContentCurrentValues(editor);
        Assert.Equal(editor.Title, raw.Fields.Title); Assert.Equal(editor.TranslationTitle, raw.Fields.TranslationTitle); Assert.Equal(editor.MappingTaxonId, raw.Fields.MappingTaxonId);
        Assert.Equal(editor.IsEditing, raw.Fields.IsEditing); Assert.Equal(editor.UploadedMedia.Count, raw.UploadedMedia.Count);
        for (var i = 0; i < editor.UploadedMedia.Count; i++) AssertLiveContentMedia(editor.UploadedMedia[i], raw.UploadedMedia[i]); Assert.Equal(editor.TutorialSteps, raw.TutorialSteps); Assert.Equal(editor.TaxonMappings, raw.TaxonMappings);
        Assert.Null(editor.LastEditorSubmission); Assert.False(review.IsOpen); Assert.Equal(1, gateway.AccountRequests);
    }
    [AvaloniaFact]
    public async Task NewStillRefusesAnExistingDraftAndEmptyTranslationClearKeepsItsExactInputIdentity()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ResetEditor(session, review, "new");
        editor.IsEditing = true; var before = editor.CaptureDraft().ToJsonString(); var media = editor.UploadedMedia; var raw = ContentStamp(editor.FormRecovery);
        editor.NewDocumentCommand.Execute(null); Assert.Equal(before, editor.CaptureDraft().ToJsonString()); Assert.Same(media, editor.UploadedMedia); Assert.Same(raw, ContentStamp(editor.FormRecovery));
        var notices = 0; PropertyChangedEventHandler changed = (_, _) => notices++; editor.PropertyChanged += changed;
        try { editor.ClearTranslationCommand.Execute(null); Assert.Equal(0, notices); Assert.Same(raw, ContentStamp(editor.FormRecovery)); }
        finally { editor.PropertyChanged -= changed; }
    }
    [AvaloniaTheory]
    [InlineData("new", "raw")] [InlineData("discard", "raw")] [InlineData("translation", "raw")]
    [InlineData("discard", "root")] [InlineData("discard", "actor-aba")] [InlineData("new", "collection-aba")] [InlineData("translation", "stop")]
    public async Task ResetChangingCannotCommitAcrossLaterRawRootActorAbaCollectionAbaOrStop(string command, string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ResetEditor(session, review, command);
        var before = editor.CaptureDraft(); var rows = editor.TaxonMappings; var originalRows = rows.ToArray(); var raw = ContentStamp(editor.FormRecovery);
        var fired = false; object? laterRoot = null;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || args.PropertyName != ResetBoundary(command)) return; fired = true;
            if (boundary == "stop") { editor.Dispose(); return; }
            if (boundary == "root") { var later = editor.CaptureDraft(); later["Title"] = "Later editor root"; editor.RestoreDraft(later); laterRoot = editor.TaxonMappings; }
            else if (boundary == "actor-aba") { var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor; editor.Title = "Later actor editor"; laterRoot = editor.TaxonMappings; }
            else if (boundary == "collection-aba") { var item = new TaxonMappingDto("Later", "Later", "Later", "Later", null); rows.Add(item); rows.Remove(item); }
            else ResetLaterRaw(editor, command, "Later unparsed raw\uD800");
        };
        editor.PropertyChanging += changing;
        try
        {
            ResetCommand(editor, command).Execute(null); Assert.True(fired);
            if (boundary == "stop") { Assert.True(editor.IsDisposed); Assert.Equal("", editor.TranslationTitle); }
            else if (boundary is "root" or "actor-aba") { Assert.Same(laterRoot, editor.TaxonMappings); Assert.Equal(boundary == "root" ? "Later editor root" : "Later actor editor", editor.Title); }
            else
            {
                Assert.Same(rows, editor.TaxonMappings); Assert.Equal(originalRows, rows); Assert.Equal("Original title", editor.Title); Assert.Equal("Original body", editor.Body);
                if (boundary == "raw") Assert.Equal("Later unparsed raw\uD800", ResetRaw(editor, command));
                else { Assert.Equal(before["sourceRetrieved"]!.GetValue<string>(), editor.CaptureDraft()["sourceRetrieved"]!.GetValue<string>()); Assert.NotSame(raw, ContentStamp(editor.FormRecovery)); }
            }
            Assert.Null(editor.LastEditorSubmission); Assert.Equal(1, gateway.AccountRequests);
        }
        finally { editor.PropertyChanging -= changing; }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ResetObserverFailureRetainsRawFirstAndHonestBeforeOrAfterAtomicFacts(bool afterCommit)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ResetEditor(session, review, "discard");
        var rows = editor.TaxonMappings; var raw = ContentStamp(editor.FormRecovery); var failure = new IOException("Original reset observer");
        PropertyChangingEventHandler changing = (_, args) => { if (!afterCommit && args.PropertyName == nameof(editor.Title)) throw failure; };
        PropertyChangedEventHandler changed = (_, args) => { if (afterCommit && args.PropertyName == "") throw failure; };
        editor.PropertyChanging += changing; editor.PropertyChanged += changed;
        try
        {
            Assert.Same(failure, Assert.Throws<IOException>(() => editor.DiscardDraftCommand.Execute(null)));
            if (afterCommit)
            {
                Assert.NotSame(rows, editor.TaxonMappings); Assert.Empty(editor.TaxonMappings); Assert.Equal("", editor.Title); Assert.Equal("", editor.MappingTaxonId); Assert.False(editor.IsEditing);
                Assert.Equal("", ContentCurrentValues(editor).Fields.MappingTaxonId);
            }
            else { Assert.Same(rows, editor.TaxonMappings); Assert.Same(raw, ContentStamp(editor.FormRecovery)); Assert.Equal("Original title", editor.Title); Assert.True(editor.IsEditing); }
        }
        finally { editor.PropertyChanging -= changing; editor.PropertyChanged -= changed; }
    }
    [AvaloniaTheory] [InlineData("new")] [InlineData("discard")] [InlineData("translation")]
    public async Task ActualResetButtonAndBoundFieldsPreserveLaterInputAndStockSelectionFeedback(string command)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ResetEditor(session, review, command);
        editor.IsBusy = false; // The actual UI parent is disabled while busy; direct-command admission is covered above.
        if (editor.Selected is { } selected) editor.Documents.Add(selected); // Actual bound result owner, not an orphan SelectedItem.
        var view = new DocumentsView { DataContext = editor }; var window = new Window { Width = 1000, Height = 1000, Content = new ScrollViewer { Content = view } };
        var armed = false; var fired = false;
        PropertyChangedEventHandler changed = (_, args) =>
        {
            if (!armed || fired || args.PropertyName != "" && args.PropertyName != ResetBoundary(command)) return;
            fired = true; ResetLaterRaw(editor, command, "Later bound input stays"); editor.Status = "Later editor owns feedback";
        };
        Exception? first = null;
        try
        {
            window.Show(); ResetSettle(window); foreach (var expander in view.GetVisualDescendants().OfType<Expander>().ToArray()) expander.IsExpanded = true; ResetSettle(window);
            var mappingList = view.GetVisualDescendants().OfType<ListBox>().Single(list => ReferenceEquals(list.ItemsSource, editor.TaxonMappings));
            Assert.Same(editor.SelectedMapping, mappingList.SelectedItem);
            var button = view.GetVisualDescendants().OfType<Button>().Single(target => ReferenceEquals(target.Command, ResetCommand(editor, command)));
            Assert.True(button.IsEffectivelyEnabled); editor.PropertyChanged += changed; armed = true;
            new ButtonAutomationPeer(button).Invoke(); ResetSettle(window); Assert.True(fired); Assert.Equal("Later bound input stays", ResetRaw(editor, command));
            Assert.Equal("Later editor owns feedback", editor.Status);
            Assert.Same(editor.TaxonMappings, mappingList.ItemsSource); Assert.Same(editor.SelectedMapping, mappingList.SelectedItem);
            if (command != "translation") { Assert.Empty(editor.TaxonMappings); Assert.Null(editor.SelectedMapping); }
            foreach (var (key, text) in new[] { ("ui.draft.title", editor.Title), ("ui.draft.summary", editor.Summary), ("ui.draft.body", editor.Body),
                ("ui.source.taxon.id", editor.MappingTaxonId), ("ui.translated.title", editor.TranslationTitle), ("ui.translated.summary", editor.TranslationSummary), ("ui.translated.contribution", editor.TranslationBody) })
                Assert.Equal(text, ResetBox(view, key).Text);
            var captured = ContentCurrentValues(editor);
            Assert.Equal(editor.MappingTaxonId, captured.Fields.MappingTaxonId); Assert.Equal(editor.TranslationTitle, captured.Fields.TranslationTitle);
            Assert.Null(editor.LastEditorSubmission); Assert.False(review.IsOpen);
        }
        catch (Exception error) { first = error; }
        finally
        {
            editor.PropertyChanged -= changed; var cleanup = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
            cleanup.Attempt(window.Close); cleanup.ThrowIfFailed();
        }
    }
    [AvaloniaTheory] [InlineData("root")] [InlineData("actor-aba")] [InlineData("current-list-aba")]
    public async Task NewEditorPostcommitTailCannotOverwriteAChangedEditorActorOrSameRootInput(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ResetEditor(session, review, "new"); var fired = false;
        object? laterRoot = null;
        PropertyChangedEventHandler changed = (_, args) =>
        {
            if (fired || args.PropertyName is not ("" or nameof(editor.Title))) return; fired = true;
            if (boundary == "root") { var later = editor.CaptureDraft(); later["Title"] = "Newer restored editor"; editor.RestoreDraft(later); }
            else if (boundary == "actor-aba") { var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor; editor.Title = "Newer actor editor"; }
            else { var row = new TaxonMappingDto("Current", "Current", "Current", "Current", null); editor.TaxonMappings.Add(row); editor.TaxonMappings.Remove(row); }
            laterRoot = editor.TaxonMappings; editor.Status = "Newer exact source feedback";
        };
        editor.PropertyChanged += changed;
        try
        {
            editor.NewDocumentCommand.Execute(null); Assert.True(fired); Assert.Same(laterRoot, editor.TaxonMappings); Assert.Equal("Newer exact source feedback", editor.Status);
            if (boundary != "current-list-aba") Assert.Equal(boundary == "root" ? "Newer restored editor" : "Newer actor editor", editor.Title);
            Assert.Null(editor.LastEditorSubmission); Assert.Equal(1, gateway.AccountRequests);
        }
        finally { editor.PropertyChanged -= changed; }
    }
    [AvaloniaTheory] [InlineData("new")] [InlineData("discard")] [InlineData("translation")]
    public async Task ResetDraftPumpStoresCompleteCurrentFieldsAndIgnoresRetiredCollectionAliases(string command)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ResetEditor(session, review, command);
        var old = editor.TaxonMappings; var oldRows = old.ToArray(); var store = new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "reset-drafts-" + command));
        using var drafts = new DraftPersistenceCoordinator(session, store, new Dictionary<string, ConnectedFeatureViewModel> { ["atlas"] = editor });
        Task? write = null; Exception? first = null;
        try
        {
            ResetCommand(editor, command).Execute(null); write = drafts.AutomaticCompletionTask; await write;
            var saved = await store.ReadAsync(session.ConfiguredGateway, session.Account!.AccountId, session.CurrentProfile!.Id, "atlas", TestContext.Current.CancellationToken);
            Assert.NotNull(saved);
            foreach (var key in new[] { "Title", "Summary", "Body", "StepTitle", "MappingTaxonId", "TranslationTitle", "TranslationSummary", "TranslationBody", "isEditing", "saved", "revision", "sourceRetrieved" })
                Assert.Equal(editor.CaptureDraft()[key]?.ToJsonString(), saved[key]?.ToJsonString());
            Assert.Equal(editor.TaxonMappings.Count, saved["mappings"]!.AsArray().Count); Assert.Equal(editor.UploadedMedia.Count, saved["media"]!.AsArray().Count); Assert.Equal(editor.TutorialSteps.Count, saved["steps"]!.AsArray().Count);
            if (command != "translation")
            {
                var settled = drafts.AutomaticCompletionTask; old.Add(new("Retired", "Retired", "Retired", "Retired", null)); Assert.Same(settled, drafts.AutomaticCompletionTask);
                Assert.Empty(editor.TaxonMappings); Assert.Equal(oldRows.Length + 1, old.Count);
            }
        }
        catch (Exception error) { first = error; }
        finally
        {
            var cleanup = first is null ? new PresentationCleanup() : new PresentationCleanup(first); Task? closing = null;
            cleanup.Attempt(() => closing = drafts.CloseAutomatic()); var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            foreach (var task in new[] { write, drafts.AutomaticCompletionTask, drafts.AutomaticSnapshotTask, drafts.AutomaticStoreWriteTask, closing })
                if (task is not null && joined.Add(task)) try { await task; } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            foreach (var task in new[] { drafts.AutomaticSnapshotTask, drafts.AutomaticStoreWriteTask })
                if (task is not null && joined.Add(task)) try { await task; } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.Attempt(drafts.Dispose); cleanup.ThrowIfFailed();
        }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task NewEditorFeedbackOnlyAndFeedbackAbaOwnCurrentStatusWithoutChangingRawInput(bool restoreOriginal)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ResetEditor(session, review, "new");
        const string original = "Original pre-reset feedback"; const string later = "Later feedback only";
        editor.Status = original; var fired = false; object? committedRows = null; object? committedRaw = null;
        PropertyChangedEventHandler changed = (_, args) =>
        {
            if (fired || args.PropertyName != "") return; fired = true;
            committedRows = editor.TaxonMappings; committedRaw = ContentStamp(editor.FormRecovery);
            editor.Status = later;
            if (restoreOriginal) editor.Status = original;
            // This isolates Status ownership: no raw, selection, collection or context edit masks it.
            Assert.Same(committedRows, editor.TaxonMappings); Assert.Same(committedRaw, ContentStamp(editor.FormRecovery));
        };
        editor.PropertyChanged += changed;
        try
        {
            editor.NewDocumentCommand.Execute(null); Assert.True(fired);
            Assert.Equal(restoreOriginal ? original : later, editor.Status);
            Assert.Same(committedRows, editor.TaxonMappings); Assert.Same(committedRaw, ContentStamp(editor.FormRecovery));
            Assert.True(editor.IsEditing); Assert.False(editor.HasDraft); Assert.Equal("", editor.Title); Assert.Empty(editor.TaxonMappings);
            Assert.Null(editor.LastEditorSubmission); Assert.Equal(1, gateway.AccountRequests);
        }
        finally { editor.PropertyChanged -= changed; }
    }

}

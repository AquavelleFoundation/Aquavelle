// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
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

// Real public command/stock bound controls and actual draft pump; synthetic DTOs/services only.
// All source cases UNRUN. No provider, native/AT, Server effect or full command-composition pass.
public sealed partial class CloudSessionTests
{
    private DocumentsViewModel MappingEditor(CloudSessionViewModel session, ActionReviewViewModel review)
    {
        var editor = ContentMemoryEditor(session, review, "knowledge");
        try
        {
            var basis = ContentMemoryKnowledgeBasis();
            var document = basis with
            {
                OwnerProfileId = session.CurrentProfile!.Id, Status = "draft",
                Knowledge = basis.Knowledge! with { TaxonMappings = [new("Original source", "Original dataset", "v1", "Original A", null), new("Second source", "Second dataset", "v2", "Original B", null)] }
            };
            Assert.True(editor.TryEditDraft(document)); Assert.False(editor.HasDraft); return editor;
        }
        catch (Exception error)
        {
            var cleanup = new PresentationCleanup(error); cleanup.Attempt(editor.Dispose); cleanup.ThrowIfFailed(); throw;
        }
    }
    private static void MappingInput(DocumentsViewModel editor, string suffix, string url)
    {
        editor.MappingSource = " Source " + suffix; editor.MappingDataset = " Dataset " + suffix;
        editor.MappingVersion = " Version " + suffix; editor.MappingTaxonId = " Taxon " + suffix; editor.MappingUrl = url;
    }
    private static void MappingSettle(Window window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task MappingAddRetainsExactIdentifiersUrlSelectionAndOriginalAdmission(bool legacyBusyEditor)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session);
        using var editor = legacyBusyEditor ? ContentMemoryEditor(session, review, "news") : MappingEditor(session, review);
        var rows = editor.TaxonMappings; var original = rows.ToArray(); var selected = original.Length == 0 ? null : original[1]; editor.SelectedMapping = selected;
        var body = editor.Body; var media = editor.UploadedMedia; var steps = editor.TutorialSteps;
        MappingInput(editor, "原始🌱", legacyBusyEditor ? " \t " : " https://example.org/taxon?q=raw ");
        if (legacyBusyEditor) { Assert.False(editor.IsEditing); Assert.False(editor.IsKnowledge); editor.IsBusy = true; }
        var originalEvents = 0; rows.CollectionChanged += (_, _) => originalEvents++;
        editor.AddTaxonMappingCommand.Execute(null);
        Assert.NotSame(rows, editor.TaxonMappings); Assert.Equal(original, rows); Assert.Equal(0, originalEvents);
        for (var index = 0; index < original.Length; index++) Assert.Same(original[index], editor.TaxonMappings[index]);
        var added = editor.TaxonMappings[^1]; Assert.Equal(" Source 原始🌱", added.Source); Assert.Equal(" Dataset 原始🌱", added.Dataset);
        Assert.Equal(" Version 原始🌱", added.Version); Assert.Equal(" Taxon 原始🌱", added.TaxonId);
        Assert.Equal(legacyBusyEditor ? null : " https://example.org/taxon?q=raw ", added.Url);
        Assert.Same(selected, editor.SelectedMapping); Assert.Same(media, editor.UploadedMedia); Assert.Same(steps, editor.TutorialSteps); Assert.Equal(body, editor.Body);
        Assert.Equal("", editor.MappingSource); Assert.Equal("", editor.MappingDataset); Assert.Equal("", editor.MappingVersion); Assert.Equal("", editor.MappingTaxonId); Assert.Equal("", editor.MappingUrl);
        var raw = ContentCurrentValues(editor);
        Assert.Equal(editor.TaxonMappings, raw.TaxonMappings); Assert.Equal("", raw.Fields.MappingSource); Assert.Equal("", raw.Fields.MappingDataset);
        Assert.Equal("", raw.Fields.MappingVersion); Assert.Equal("", raw.Fields.MappingTaxonId); Assert.Equal("", raw.Fields.MappingUrl);
        Assert.Null(editor.LastEditorSubmission); Assert.False(review.IsOpen); Assert.Equal(1, gateway.AccountRequests);
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task MappingAddBlankRequiredInputOrDisposedEditorDoesNotConsumeItsRawDetails(bool disposed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = MappingEditor(session, review);
        MappingInput(editor, "Original", "Original raw URL");
        if (disposed) editor.Dispose(); else editor.MappingDataset = " \t ";
        var root = editor.TaxonMappings; var raw = ContentStamp(editor.FormRecovery); var source = editor.MappingSource; var taxon = editor.MappingTaxonId;
        editor.AddTaxonMappingCommand.Execute(null);
        Assert.Same(root, editor.TaxonMappings); Assert.Same(raw, ContentStamp(editor.FormRecovery));
        Assert.Equal(source, editor.MappingSource); Assert.Equal(taxon, editor.MappingTaxonId); Assert.Null(editor.LastEditorSubmission);
    }
    [AvaloniaTheory]
    [InlineData("raw-aba")] [InlineData("selection-aba")] [InlineData("rows-aba")] [InlineData("stop")]
    public async Task MappingAddChangingCannotCommitAcrossNewerRawSelectionRowAbaOrStop(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = MappingEditor(session, review);
        MappingInput(editor, "Original", "Original URL"); var rows = editor.TaxonMappings; var original = rows.ToArray(); editor.SelectedMapping = original[0]; var fired = false;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(editor.MappingVersion)) return; fired = true;
            if (boundary == "raw-aba") { var taxon = editor.MappingTaxonId; editor.MappingTaxonId = "Later raw ID"; editor.MappingTaxonId = taxon; }
            else if (boundary == "selection-aba") { editor.SelectedMapping = original[1]; editor.SelectedMapping = original[0]; }
            else if (boundary == "rows-aba") { var later = new TaxonMappingDto("Later", "Later", "Later", "Later", null); rows.Add(later); rows.Remove(later); }
            else editor.Dispose();
        };
        editor.PropertyChanging += changing;
        try
        {
            editor.AddTaxonMappingCommand.Execute(null); Assert.True(fired); Assert.Equal(original, rows);
            if (boundary == "stop") { Assert.NotSame(rows, editor.TaxonMappings); Assert.Empty(editor.TaxonMappings); }
            else
            {
                Assert.Same(rows, editor.TaxonMappings); Assert.Same(original[0], editor.SelectedMapping);
                Assert.Equal(" Source Original", editor.MappingSource); Assert.Equal(" Dataset Original", editor.MappingDataset); Assert.Equal(" Version Original", editor.MappingVersion);
                Assert.Equal(" Taxon Original", editor.MappingTaxonId); Assert.Equal("Original URL", editor.MappingUrl);
            }
            Assert.Null(editor.LastEditorSubmission); Assert.Equal(1, gateway.AccountRequests);
        }
        finally { editor.PropertyChanging -= changing; }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task MappingAddObserverFailureRetainsRawFirstAndAtomicBeforeOrAfterCommitFacts(bool afterCommit)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = MappingEditor(session, review);
        MappingInput(editor, "Original", "Original URL"); var rows = editor.TaxonMappings; var original = rows.ToArray(); var raw = ContentStamp(editor.FormRecovery);
        var failure = new IOException("Original mapping publication observer");
        PropertyChangingEventHandler changing = (_, args) => { if (!afterCommit && args.PropertyName == nameof(editor.MappingVersion)) throw failure; };
        PropertyChangedEventHandler changed = (_, args) => { if (afterCommit && args.PropertyName == "") throw failure; };
        editor.PropertyChanging += changing; editor.PropertyChanged += changed;
        try
        {
            Assert.Same(failure, Assert.Throws<IOException>(() => editor.AddTaxonMappingCommand.Execute(null))); Assert.Equal(original, rows);
            if (!afterCommit)
            {
                Assert.Same(rows, editor.TaxonMappings); Assert.Same(raw, ContentStamp(editor.FormRecovery));
                Assert.Equal(" Source Original", editor.MappingSource); Assert.Equal(" Version Original", editor.MappingVersion); Assert.Equal("Original URL", editor.MappingUrl);
            }
            else
            {
                Assert.NotSame(rows, editor.TaxonMappings); Assert.Equal(3, editor.TaxonMappings.Count); Assert.Equal(" Taxon Original", editor.TaxonMappings[^1].TaxonId);
                Assert.Equal("", editor.MappingSource); Assert.Equal("", editor.MappingDataset); Assert.Equal("", editor.MappingVersion); Assert.Equal("", editor.MappingTaxonId); Assert.Equal("", editor.MappingUrl);
                var captured = ContentCurrentValues(editor); Assert.Equal(editor.TaxonMappings, captured.TaxonMappings);
                Assert.Equal("", captured.Fields.MappingSource); Assert.Equal("", captured.Fields.MappingDataset); Assert.Equal("", captured.Fields.MappingVersion); Assert.Equal("", captured.Fields.MappingTaxonId); Assert.Equal("", captured.Fields.MappingUrl);
            }
        }
        finally { editor.PropertyChanging -= changing; editor.PropertyChanged -= changed; }
    }
    [AvaloniaTheory] [InlineData("preserve")] [InlineData("clear")] [InlineData("select")] [InlineData("nested")]
    public async Task ActualMappingButtonAndStockListKeepSelectionFeedbackAndLaterDetailInput(string later)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = MappingEditor(session, review);
        MappingInput(editor, "First", " \t "); var original = editor.TaxonMappings; var a = original[0]; var b = original[1]; editor.SelectedMapping = a;
        var armed = false; var fired = false; ListBox? list = null;
        void LaterInput()
        {
            if (!armed || fired) return; fired = true;
            if (later == "clear") list!.SelectedItem = null;
            if (later is "select" or "nested") list!.SelectedItem = b;
            if (later is "clear" or "select") editor.MappingTaxonId = "Later raw ID survives";
            if (later == "nested") { MappingInput(editor, "Nested", "Nested raw URL"); editor.AddTaxonMappingCommand.Execute(null); }
        }
        // Both are genuine public boundaries: old live CollectionChanged calls availability;
        // fresh-root handover calls complete all-properties. No particular notice is asserted.
        EventHandler availability = (_, _) => LaterInput();
        PropertyChangedEventHandler changed = (_, args) => { if (args.PropertyName is "" or nameof(editor.TaxonMappings)) LaterInput(); };
        editor.MoveSelectedStepEarlierCommand.CanExecuteChanged += availability; editor.PropertyChanged += changed;
        var view = new DocumentsView { DataContext = editor }; var window = new Window { Width = 1000, Height = 900, Content = new ScrollViewer { Content = view } };
        Exception? first = null;
        try
        {
            window.Show(); MappingSettle(window);
            list = view.GetVisualDescendants().OfType<ListBox>().Single(target => ReferenceEquals(target.ItemsSource, editor.TaxonMappings));
            Assert.Same(a, list.SelectedItem); Assert.Same(a, editor.SelectedMapping);
            var button = view.GetVisualDescendants().OfType<Button>().Single(target => ReferenceEquals(target.Command, editor.AddTaxonMappingCommand));
            Assert.True(button.IsEffectivelyEnabled); armed = true; new ButtonAutomationPeer(button).Invoke(); MappingSettle(window); Assert.True(fired);
            Assert.Equal(later == "nested" ? 4 : 3, editor.TaxonMappings.Count); Assert.Same(editor.TaxonMappings, list.ItemsSource);
            Assert.Same(a, editor.TaxonMappings[0]); Assert.Same(b, editor.TaxonMappings[1]);
            Assert.Equal(" Taxon First", editor.TaxonMappings[2].TaxonId); Assert.Null(editor.TaxonMappings[2].Url);
            var expected = later == "clear" ? null : later == "preserve" ? a : b;
            Assert.Same(expected, editor.SelectedMapping); Assert.Same(expected, list.SelectedItem);
            if (later == "nested") { Assert.Equal(" Taxon Nested", editor.TaxonMappings[3].TaxonId); Assert.Equal("Nested raw URL", editor.TaxonMappings[3].Url); }
            Assert.Equal(later is "clear" or "select" ? "Later raw ID survives" : "", editor.MappingTaxonId);
            var boxes = view.GetVisualDescendants().OfType<TextBox>().ToArray();
            foreach (var (name, text) in new[] { ("Taxonomy source", editor.MappingSource), ("Taxonomy dataset", editor.MappingDataset), ("Taxonomy version", editor.MappingVersion), ("Source taxon ID", editor.MappingTaxonId), ("Taxonomy URL", editor.MappingUrl) })
                Assert.Equal(text, boxes.Single(box => AutomationProperties.GetName(box) == name).Text);
            var raw = ContentCurrentValues(editor); Assert.Equal(editor.TaxonMappings, raw.TaxonMappings); Assert.Equal(editor.MappingTaxonId, raw.Fields.MappingTaxonId);
            Assert.Equal(2, original.Count); Assert.False(review.IsOpen); Assert.Null(editor.LastEditorSubmission);
        }
        catch (Exception error) { first = error; }
        finally
        {
            editor.MoveSelectedStepEarlierCommand.CanExecuteChanged -= availability; editor.PropertyChanged -= changed;
            var cleanup = first is null ? new PresentationCleanup() : new PresentationCleanup(first); cleanup.Attempt(window.Close); cleanup.ThrowIfFailed();
        }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task MappingAddLaterEditorRootOrActorAbaKeepsTheNewPendingMapping(bool actorAba)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = MappingEditor(session, review);
        MappingInput(editor, "Original", "Original URL"); var fired = false; object? laterRoot = null;
        void LaterInput()
        {
            if (fired) return; fired = true;
            if (actorAba) { var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor; }
            else { editor.DiscardDraftCommand.Execute(null); Assert.True(editor.TryEditDraft(ContentMemoryKnowledgeBasis() with { OwnerProfileId = session.CurrentProfile!.Id, Status = "draft", Title = "New source" })); }
            MappingInput(editor, "Later", "Later URL"); laterRoot = editor.TaxonMappings;
        }
        EventHandler availability = (_, _) => LaterInput();
        PropertyChangedEventHandler changed = (_, args) => { if (args.PropertyName is "" or nameof(editor.TaxonMappings)) LaterInput(); };
        editor.MoveSelectedStepEarlierCommand.CanExecuteChanged += availability; editor.PropertyChanged += changed;
        try
        {
            editor.AddTaxonMappingCommand.Execute(null); Assert.True(fired); Assert.Same(laterRoot, editor.TaxonMappings); Assert.Empty(editor.TaxonMappings);
            Assert.Equal(" Source Later", editor.MappingSource); Assert.Equal(" Dataset Later", editor.MappingDataset); Assert.Equal(" Version Later", editor.MappingVersion); Assert.Equal(" Taxon Later", editor.MappingTaxonId); Assert.Equal("Later URL", editor.MappingUrl);
            var raw = ContentCurrentValues(editor); Assert.Empty(raw.TaxonMappings); Assert.Equal(" Source Later", raw.Fields.MappingSource); Assert.Equal(" Taxon Later", raw.Fields.MappingTaxonId);
            Assert.Null(editor.LastEditorSubmission); Assert.Equal(1, gateway.AccountRequests);
        }
        finally { editor.MoveSelectedStepEarlierCommand.CanExecuteChanged -= availability; editor.PropertyChanged -= changed; }
    }
    [AvaloniaFact]
    public async Task MappingAddDraftPumpCapturesOneCompleteMappingAndConsumedFieldsAndIgnoresRetiredRows()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = MappingEditor(session, review);
        MappingInput(editor, "Exact", " \t "); var old = editor.TaxonMappings;
        var store = new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "mapping-add-drafts"));
        using var drafts = new DraftPersistenceCoordinator(session, store, new Dictionary<string, ConnectedFeatureViewModel> { ["atlas"] = editor });
        Task? write = null; Exception? first = null;
        try
        {
            editor.AddTaxonMappingCommand.Execute(null); write = drafts.AutomaticCompletionTask; await write;
            var saved = await store.ReadAsync(session.ConfiguredGateway, session.Account!.AccountId, session.CurrentProfile!.Id, "atlas", TestContext.Current.CancellationToken);
            var mapping = saved!["mappings"]![2]!; Assert.Equal(" Source Exact", mapping["source"]!.GetValue<string>()); Assert.Equal(" Dataset Exact", mapping["dataset"]!.GetValue<string>());
            Assert.Equal(" Version Exact", mapping["version"]!.GetValue<string>()); Assert.Equal(" Taxon Exact", mapping["taxonId"]!.GetValue<string>()); Assert.Null(mapping["url"]);
            foreach (var property in new[] { "MappingSource", "MappingDataset", "MappingVersion", "MappingTaxonId", "MappingUrl" }) Assert.Equal("", saved[property]!.GetValue<string>());
            var settled = drafts.AutomaticCompletionTask; old.Add(new("Old", "Old", "Old", "Old", null)); Assert.Same(settled, drafts.AutomaticCompletionTask);
            Assert.Equal(3, editor.TaxonMappings.Count); Assert.Equal(" Taxon Exact", editor.TaxonMappings[^1].TaxonId);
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
}

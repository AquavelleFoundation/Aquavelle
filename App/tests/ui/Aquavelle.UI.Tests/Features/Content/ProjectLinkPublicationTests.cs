// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Projects;
using Aquavelle.UI.Localization;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Real public editor commands/stock shared ComboBox and synthetic DTO/transport only. ALL_UNRUN.
// No Server effect, provider/native storage, R851 execution-composition or prototype claim.
public sealed partial class CloudSessionTests
{
    private static ProjectDto ProjectLinkRow(CloudSessionViewModel session, string name) =>
        new(Guid.NewGuid(), session.CurrentProfile!.Id, name, "Retained description", "Notes", "Plan", "en", 1, DateTimeOffset.UtcNow, [], [], []);
    private static ContentDocumentDto ProjectLinkedDocument(CloudSessionViewModel session, Guid projectId) => new()
    {
        Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id, Kind = "showcase", Status = "draft", Visibility = "private",
        Revision = 7, Title = "Courtyard notebook", Summary = "Private tutorial", Body = "Original body", Language = "en",
        Showcase = new("tutorial", "tested", null, projectId, [])
    };
    private DocumentsViewModel ProjectLinkEditor(CloudSessionViewModel session, ActionReviewViewModel review, CloudProjectsViewModel projects) =>
        new(session, review, new AppLocaleService(Path.Combine(_directory, "project-clear-editor-" + Guid.NewGuid().ToString("N") + ".json")),
            new NoFiles(), new NoPlayback(), ["showcase"]) { Projects = projects };
    private CloudProjectsViewModel ProjectLinkProjects(CloudSessionViewModel session) =>
        new(session, new AppLocaleService(Path.Combine(_directory, "project-clear-projects-" + Guid.NewGuid().ToString("N") + ".json")), new NoFiles());
    private static void ProjectLinkSettle(Window window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ExplicitProjectClearPreservesOrdinaryNullUnresolvedIdAndOriginalAdmission(bool resolved)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var projects = ProjectLinkProjects(session);
        var a = ProjectLinkRow(session, "Original project"); if (resolved) projects.Projects.Add(a);
        using var editor = ProjectLinkEditor(session, review, projects);
        Assert.True(editor.TryEditDraft(ProjectLinkedDocument(session, a.Id)));
        if (resolved) { Assert.Same(a, editor.LinkedProject); editor.LinkedProject = null; }
        else { Assert.Null(editor.LinkedProject); editor.IsEditing = false; editor.IsBusy = true; }
        Assert.Equal(a.Id, ContentCurrentValues(editor).Fields.LinkedProjectId);
        Assert.Equal(a.Id.ToString(), editor.CaptureDraft()["linkedProjectId"]!.GetValue<string>());
        var media = editor.UploadedMedia; var steps = editor.TutorialSteps; var mappings = editor.TaxonMappings;
        editor.ClearProjectLinkCommand.Execute(null);
        Assert.Null(editor.LinkedProject); Assert.Null(ContentCurrentValues(editor).Fields.LinkedProjectId);
        Assert.Null(editor.CaptureDraft()["linkedProjectId"]); Assert.Same(media, editor.UploadedMedia); Assert.Same(steps, editor.TutorialSteps); Assert.Same(mappings, editor.TaxonMappings);
        if (!resolved) { Assert.True(editor.IsBusy); Assert.False(editor.IsEditing); }
        Assert.Null(editor.LastEditorSubmission); Assert.False(review.IsOpen); Assert.Equal(1, gateway.AccountRequests);
    }
    [AvaloniaTheory] [InlineData("selection")] [InlineData("selection-aba")] [InlineData("actor-aba")] [InlineData("editor-root")]
    public async Task ProjectClearChangingCannotEraseALaterSelectionOrItsOriginalRawId(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var projects = ProjectLinkProjects(session);
        var a = ProjectLinkRow(session, "Original project"); var b = ProjectLinkRow(session, "Later project"); projects.Projects.Add(a); projects.Projects.Add(b);
        using var editor = ProjectLinkEditor(session, review, projects); Assert.True(editor.TryEditDraft(ProjectLinkedDocument(session, a.Id)));
        var fired = false; var expected = boundary == "selection-aba" ? a : b;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(editor.LinkedProject)) return; fired = true;
            if (boundary == "actor-aba") { var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor; }
            if (boundary == "editor-root") { editor.DiscardDraftCommand.Execute(null); Assert.True(editor.TryEditDraft(ProjectLinkedDocument(session, b.Id))); }
            else { editor.LinkedProject = b; if (boundary == "selection-aba") editor.LinkedProject = a; }
        };
        editor.PropertyChanging += changing;
        try
        {
            editor.ClearProjectLinkCommand.Execute(null); Assert.True(fired); Assert.Same(expected, editor.LinkedProject);
            Assert.Equal(expected.Id, ContentCurrentValues(editor).Fields.LinkedProjectId);
            Assert.Equal(expected.Id.ToString(), editor.CaptureDraft()["linkedProjectId"]!.GetValue<string>());
            Assert.Null(editor.LastEditorSubmission); Assert.False(review.IsOpen);
        }
        finally { editor.PropertyChanging -= changing; }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ActualProjectClearButtonAndComboKeepLaterSelectionThroughTheOriginalSaveRequest(bool afterCommit)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var projects = ProjectLinkProjects(session);
        var a = ProjectLinkRow(session, "Original project"); var b = ProjectLinkRow(session, "Later project"); projects.Projects.Add(a); projects.Projects.Add(b);
        using var editor = ProjectLinkEditor(session, review, projects); var basis = ProjectLinkedDocument(session, a.Id); Assert.True(editor.TryEditDraft(basis));
        ComboBox? combo = null; var armed = false; var fired = false;
        void LaterSelection() { if (!armed || fired) return; fired = true; combo!.SelectedItem = b; }
        PropertyChangingEventHandler changing = (_, args) => { if (!afterCommit && args.PropertyName == nameof(editor.LinkedProject)) LaterSelection(); };
        PropertyChangedEventHandler changed = (_, args) => { if (afterCommit && args.PropertyName is "" or nameof(editor.LinkedProject)) LaterSelection(); };
        editor.PropertyChanging += changing; editor.PropertyChanged += changed;
        var started = PresentationSignal(); var release = PresentationSignal(); DocumentInput? sent = null; var actor = session.CurrentProfile!.Id;
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Put, request.Method); Assert.Equal($"/api/v1/content/documents/{basis.Id:D}", request.RequestUri!.AbsolutePath);
            sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            started.TrySetResult(); await release.Task;
            return Response(ContentMemoryResponse(sent, actor, basis.Id, basis.Revision + 1), PlatformJsonContext.Default.ContentDocumentDto);
        }
        gateway.Route = (request, ct) => Send(request, ct);
        var view = new DocumentsView { DataContext = editor }; var window = new Window { Width = 1000, Height = 900, Content = new ScrollViewer { Content = view } };
        Task? full = null; DocumentsViewModel.ContentEditorSubmission? work = null; Exception? first = null;
        try
        {
            window.Show(); ProjectLinkSettle(window);
            combo = view.GetVisualDescendants().OfType<ComboBox>().Single(target => ReferenceEquals(target.ItemsSource, projects.Projects)); Assert.Same(a, combo.SelectedItem);
            var button = view.GetVisualDescendants().OfType<Button>().Single(target => ReferenceEquals(target.Command, editor.ClearProjectLinkCommand));
            Assert.True(button.IsEffectivelyEnabled); armed = true; new ButtonAutomationPeer(button).Invoke(); ProjectLinkSettle(window);
            Assert.True(fired); Assert.Same(b, editor.LinkedProject); Assert.Same(b, combo.SelectedItem);
            Assert.Equal(b.Id, ContentCurrentValues(editor).Fields.LinkedProjectId); Assert.Equal(b.Id.ToString(), editor.CaptureDraft()["linkedProjectId"]!.GetValue<string>());
            full = editor.SaveDraftCommand.ExecuteAsync(null); work = editor.LastEditorSubmission;
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); work = editor.LastEditorSubmission;
            await WaitUntilAssignedAsync(() => work is not null && work.ActualFullTask is not null && work.Frame is not null && work.Frame.ActualFullTask is not null && work.OriginalSendTask is not null, full);
            Assert.NotNull(work); Assert.Same(full, work.ActualFullTask); Assert.Same(full, work.Frame!.ActualFullTask);
            Assert.Equal(b.Id, sent!.Showcase!.ProjectId); Assert.Equal(b.Id, Assert.IsType<DocumentInput>(work.ParsedRequest).Showcase!.ProjectId);
            Assert.Equal(b.Id, work.SubmittedValues!.Fields.LinkedProjectId); Assert.NotNull(work.OriginalSendTask); Assert.False(full.IsCompleted);
            release.TrySetResult(); await full; Assert.True(work.SendReturnObserved); Assert.Equal(b.Id, Assert.IsType<ContentDocumentDto>(work.ActualReturnedDto).Showcase!.ProjectId);
            Assert.False(review.IsOpen);
        }
        catch (Exception error) { first = error; }
        finally
        {
            editor.PropertyChanging -= changing; editor.PropertyChanged -= changed;
            var cleanup = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
            work ??= editor.LastEditorSubmission; release.TrySetResult(); var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            foreach (var task in new Task?[] { full, work?.ActualFullTask, work?.OriginalRequestTask, work?.OriginalSendTask, work?.Frame?.ActualFullTask })
                if (task is not null && joined.Add(task)) try { await task; } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            var late = editor.LastEditorSubmission;
            foreach (var task in new Task?[] { late?.ActualFullTask, late?.OriginalRequestTask, late?.OriginalSendTask })
                if (task is not null && joined.Add(task)) try { await task; } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.Attempt(window.Close); cleanup.ThrowIfFailed();
        }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ProjectClearObserverFailureKeepsRawFirstAndACompleteBeforeOrAfterLink(bool afterCommit)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var projects = ProjectLinkProjects(session);
        var a = ProjectLinkRow(session, "Original project"); projects.Projects.Add(a);
        using var editor = ProjectLinkEditor(session, review, projects); Assert.True(editor.TryEditDraft(ProjectLinkedDocument(session, a.Id))); var raw = ContentStamp(editor.FormRecovery);
        var failure = new IOException("Project clear observer");
        PropertyChangingEventHandler changing = (_, args) => { if (!afterCommit && args.PropertyName == nameof(editor.LinkedProject)) throw failure; };
        PropertyChangedEventHandler changed = (_, args) => { if (afterCommit && args.PropertyName == "") throw failure; };
        editor.PropertyChanging += changing; editor.PropertyChanged += changed;
        try
        {
            Assert.Same(failure, Assert.Throws<IOException>(() => editor.ClearProjectLinkCommand.Execute(null)));
            if (afterCommit) { Assert.Null(editor.LinkedProject); Assert.Null(ContentCurrentValues(editor).Fields.LinkedProjectId); }
            else { Assert.Same(a, editor.LinkedProject); Assert.Same(raw, ContentStamp(editor.FormRecovery)); Assert.Equal(a.Id, ContentCurrentValues(editor).Fields.LinkedProjectId); }
        }
        finally { editor.PropertyChanging -= changing; editor.PropertyChanged -= changed; }
    }
}

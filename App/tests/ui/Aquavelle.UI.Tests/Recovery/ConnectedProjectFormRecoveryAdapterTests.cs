// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Text.Json;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Projects;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Tests.Features.Connected;

// Actual original commands and isolated HTTP/session owners. Memory facts are not durable
// checkpoints, native/capture authority, or proof of an external service outcome. Source UNRUN.
public sealed partial class CloudSessionTests
{
    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("  ")] [InlineData("\ud800")]
    public void ConnectedProjectRawCopyPreservesInvalidAndNullableFacts(string? text)
    {
        var id = Guid.NewGuid(); var time = DateTimeOffset.UtcNow;
        var raw = new ConnectedProjectRawForm(id, -1, null, true, text, text, text, text, text,
            text, true, text, text, text, text, text, text, time, null, id, text, -2, -3);
        Assert.Same(text, raw.Name); Assert.Same(text, raw.ObservationValue); Assert.Same(text, raw.Gateway);
        Assert.Null(raw.TaskId); Assert.Null(raw.AccountId); Assert.Equal(id, raw.ProjectId);
        Assert.Equal(-1, raw.ExpectedRevision); Assert.Equal(time, raw.ObservationTime);
        Assert.True(raw.TaskCompleted); Assert.Equal(-3, raw.EditorVersion);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProjectCopyRefusalKeepsLiveTextWithoutBusyOrSend(bool aggregate)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        editor.NewProject(); var text = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + (aggregate ? 0 : 1));
        editor.Name = text;
        if (aggregate) { editor.Description = text; editor.Notes = "extra"; }
        var sends = 0; var busy = 0;
        http.Route = (request, _) => { if (ProjectWrite(request)) sends++; return null; };
        PropertyChangedEventHandler listener = (_, change) => { if (change.PropertyName == nameof(editor.IsBusy)) busy++; };
        editor.PropertyChanged += listener;
        try { await Assert.ThrowsAsync<ArgumentException>(() => editor.SaveCommand.ExecuteAsync(null)); }
        finally { editor.PropertyChanged -= listener; }
        Assert.Same(text, editor.Name); Assert.True(editor.HasDraft); Assert.Empty(editor.Submissions);
        Assert.IsType<ArgumentException>(editor.CaptureFailure); Assert.Equal(0, sends); Assert.Equal(0, busy);
    }

    [Fact] public async Task ConnectedProjectSaveFreezesArgumentsBeforeBusyAndKeepsReturnedIdForLaterSave()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        editor.NewProject(); editor.Name = "Submitted project"; editor.Description = "Original description";
        var returned = ProjectResult(session, name: editor.Name, description: editor.Description);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = ProjectSignal(); var paths = new List<string>();
        http.Route = (request, _) =>
        {
            if (!ProjectWrite(request)) return null;
            paths.Add(request.Method + " " + request.RequestUri!.AbsolutePath); entered.TrySetResult();
            return paths.Count == 1 ? response.Task : Task.FromResult(ProjectResponse(returned with { Name = "Later raw", Revision = 2 }));
        };
        PropertyChangedEventHandler edit = (_, change) =>
        { if (change.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) editor.Name = "Later raw"; };
        editor.PropertyChanged += edit; var actual = editor.SaveCommand.ExecuteAsync(null);
        try
        {
            await ProjectWait(entered.Task);
            var work = Assert.Single(editor.Submissions);
            await WaitUntilAssignedAsync(() => work.SendTask is not null && work.ProducerTask is not null && work.Action.ActualFullTask is not null, actual);
            var request = Assert.IsType<ProjectInput>(work.ParsedRequest);
            Assert.Equal("Submitted project", work.Values.Name); Assert.Equal("Submitted project", request.Name);
            Assert.Null(work.Values.ProjectId); Assert.NotNull(work.SendTask); Assert.False(work.SendTask!.IsCompleted);
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
            AssertProjectCapturedValues(editor, work);
            response.TrySetResult(ProjectResponse(returned)); await actual;
            Assert.True(work.ReturnObserved); Assert.Same(await work.SendTask, work.ReturnedValue);
            Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue);
            Assert.Equal("Later raw", editor.Name); Assert.True(editor.HasDraft);
            Assert.Equal(returned.Id.ToString(), editor.CaptureDraft()["id"]!.GetValue<string>());
            Assert.Equal(returned.Name, editor.CaptureDraft()["project"]!["name"]!.GetValue<string>());
            editor.PropertyChanged -= edit;
            await editor.SaveCommand.ExecuteAsync(null);
            Assert.Equal("POST /api/v1/app-services/projects", paths[0]);
            Assert.Equal($"PUT /api/v1/app-services/projects/{returned.Id:D}", paths[1]);
            Assert.Equal(returned.Id, editor.Submissions[1].Values.ProjectId);
            Assert.Equal(1, ((ProjectInput)editor.Submissions[1].ParsedRequest!).ExpectedRevision);
            Assert.False(editor.HasDraft); Assert.Equal(2, paths.Count);
        }
        finally { editor.PropertyChanged -= edit; response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProjectCommittedBaselineSurvivesLaterTextAndExplicitDiscard(bool existing)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        var old = ProjectResult(session, name: "Old saved");
        if (existing) await ProjectOpen(editor, http, old); else editor.NewProject();
        editor.Name = "Committed name";
        var returned = old with { Name = "Committed name", Revision = 2 };
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var entered = ProjectSignal(); var sends = 0;
        http.Route = (request, _) => { if (!ProjectWrite(request)) return null; sends++; entered.TrySetResult(); return response.Task; };
        var actual = editor.SaveCommand.ExecuteAsync(null);
        try
        {
            await ProjectWait(entered.Task); editor.Name = "Still unsent";
            response.TrySetResult(ProjectResponse(returned)); await actual;
            Assert.Equal("Still unsent", editor.Name); Assert.True(editor.HasDraft);
            editor.DiscardDraftCommand.Execute(null);
            Assert.Equal("Committed name", editor.Name); Assert.False(editor.HasDraft);
            Assert.Equal(returned.Id.ToString(), editor.CaptureDraft()["id"]!.GetValue<string>());
            Assert.Equal(1, sends);
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProjectTaskLaterInputKeepsExactCommittedIdAndBaseline(bool existingTask)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        var task = new ProjectTaskDto(Guid.NewGuid(), "Before", false);
        var project = ProjectResult(session) with { Tasks = existingTask ? [task] : [] };
        await ProjectOpen(editor, http, project);
        if (existingTask) { editor.SelectedTask = task; editor.EditTaskCommand.Execute(null); }
        editor.TaskTitle = "Submitted task"; editor.TaskCompleted = true;
        var returnedTask = task with { Title = "Submitted task", Completed = true };
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var entered = ProjectSignal(); var sends = 0;
        http.Route = (request, _) =>
        {
            if (!ProjectWrite(request)) return null; sends++; entered.TrySetResult();
            return sends == 1 ? response.Task : Task.FromResult(ProjectResponse(project with { Revision = 3, Tasks = [returnedTask with { Title = "Later task" }] }));
        };
        var actual = editor.SaveTaskCommand.ExecuteAsync(null);
        try
        {
            await ProjectWait(entered.Task); var work = Assert.Single(editor.Submissions);
            var input = Assert.IsType<ProjectTaskDto>(work.ParsedRequest);
            Assert.Equal(existingTask ? task.Id : Guid.Empty, input.Id); Assert.Equal("Submitted task", input.Title);
            editor.TaskTitle = "Later task";
            response.TrySetResult(ProjectResponse(project with { Revision = 2, Tasks = [returnedTask] })); await actual;
            Assert.Equal("Later task", editor.TaskTitle); Assert.True(editor.HasDraft); Assert.False(editor.TaskIdentityHeld);
            Assert.Equal(returnedTask.Id.ToString(), editor.CaptureDraft()["taskId"]!.GetValue<string>());
            Assert.Equal(2, editor.CaptureDraft()["revision"]!.GetValue<long>());
            await editor.SaveTaskCommand.ExecuteAsync(null);
            Assert.Equal(returnedTask.Id, ((ProjectTaskDto)editor.Submissions[1].ParsedRequest!).Id);
            Assert.Equal(2, sends); Assert.False(editor.HasDraft);
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Theory]
    [InlineData(0)] [InlineData(2)]
    public async Task ConnectedProjectAmbiguousCreatedTaskHoldsReturnWithoutReplayAndAllowsExplicitSelection(int matches)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        var old = ProjectResult(session); await ProjectOpen(editor, http, old); editor.TaskTitle = "New task";
        var tasks = Enumerable.Range(0, matches).Select(_ => new ProjectTaskDto(Guid.NewGuid(), "New task", false)).ToArray();
        var returned = old with { Tasks = tasks, Revision = 2 }; var sends = 0;
        http.Route = (request, _) => { if (!ProjectWrite(request)) return null; sends++; return Task.FromResult(ProjectResponse(returned)); };
        await editor.SaveTaskCommand.ExecuteAsync(null);
        var work = Assert.Single(editor.Submissions);
        Assert.True(work.ReturnObserved); Assert.Same(await work.SendTask!, work.ReturnedValue);
        Assert.True(editor.TaskIdentityHeld); Assert.True(editor.HasDraft); Assert.Equal("New task", editor.TaskTitle);
        Assert.Equal(2, editor.CaptureDraft()["revision"]!.GetValue<long>());
        await editor.SaveTaskCommand.ExecuteAsync(null); Assert.Equal(1, sends); Assert.Single(editor.Submissions);
        if (matches == 2)
        {
            editor.SelectedTask = editor.Tasks[1]; editor.EditTaskCommand.Execute(null);
            Assert.False(editor.TaskIdentityHeld); Assert.Equal(tasks[1].Id.ToString(), editor.CaptureDraft()["taskId"]!.GetValue<string>());
        }
        else editor.DiscardDraftCommand.Execute(null);
        Assert.False(editor.HasDraft); Assert.Equal(1, sends);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProjectTaskResetOrSameIdRestorePreventsOldReturnFromReplacingEditor(bool restoreSameId)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        var old = ProjectResult(session); await ProjectOpen(editor, http, old); editor.TaskTitle = "Original task";
        var draft = editor.CaptureDraft(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var entered = ProjectSignal();
        http.Route = (request, _) => { if (!ProjectWrite(request)) return null; entered.TrySetResult(); return response.Task; };
        var actual = editor.SaveTaskCommand.ExecuteAsync(null);
        try
        {
            await ProjectWait(entered.Task); var work = Assert.Single(editor.Submissions);
            var oldRecovery = work.Recovery; var oldSnapshot = ProjectCurrentValues(editor, oldRecovery);
            var scope = editor.ProjectRetentionScope; var charged = scope.ChargedCustodyFrames;
            if (restoreSameId) editor.RestoreDraft(draft); else editor.DiscardDraftCommand.Execute(null);
            Assert.False(oldRecovery.TryGetOwnedInputStamp(out _)); Assert.NotSame(oldRecovery, editor.Recovery);
            AssertProjectCapturedValues(editor, work);
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
            Assert.Equal(charged, scope.ChargedCustodyFrames); Assert.Null(editor.ClosedSnapshotFailure);
            Assert.Equal("Original task", oldSnapshot.TaskTitle);
            editor.TaskTitle = "New editor task";
            response.TrySetResult(ProjectResponse(old with { Revision = 2, Tasks = [new(Guid.NewGuid(), "Original task", false)] })); await actual;
            Assert.True(work.ReturnObserved); Assert.False(oldRecovery.TryGetOwnedInputStamp(out _));
            Assert.Equal("New editor task", editor.TaskTitle); Assert.Null(editor.CaptureDraft()["taskId"]);
            Assert.Equal(1, editor.CaptureDraft()["revision"]!.GetValue<long>()); Assert.True(editor.HasDraft);
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task ConnectedProjectObservationFreezesRawAndFiniteDoubleBeforeBusy(int valueKind)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http);
        var locale = new AppLocaleService(Path.Combine(_directory, "observation-memory-language.json"));
        if (valueKind == 3) await locale.SaveAsync(new Aquavelle.UI.Localization.LocalePreferences(FormattingCulture: "fr-FR"), TestContext.Current.CancellationToken);
        using var editor = new CloudProjectsViewModel(session, locale, new NoFiles());
        var project = ProjectResult(session); await ProjectOpen(editor, http, project);
        editor.ObservationSubject = "Original subject"; editor.ObservationUnit = "cm"; editor.ObservationNotes = "Original note";
        editor.ObservationValue = valueKind switch { 0 => "1.25", 1 => "  ", 3 => "1,25", _ => "NaN" };
        var sends = 0; http.Route = (request, _) => { if (!ProjectWrite(request)) return null; sends++; return Task.FromResult(ProjectResponse(project with { Revision = 2 })); };
        PropertyChangedEventHandler edit = (_, args) =>
        { if (args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) { editor.ObservationSubject = "Later subject"; editor.ObservationValue = "9"; } };
        editor.PropertyChanged += edit;
        try { await editor.AddObservationCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanged -= edit; }
        var work = Assert.Single(editor.Submissions);
        Assert.Equal("Original subject", work.Values.ObservationSubject); Assert.NotNull(work.Values.ObservationTime);
        Assert.Equal("Later subject", editor.ObservationSubject); Assert.Equal("9", editor.ObservationValue);
        if (valueKind == 2) { Assert.Equal(0, sends); Assert.IsType<ArgumentException>(work.FirstFailure); Assert.False(work.ReturnObserved); }
        else
        {
            var input = Assert.IsType<ManualObservationDto>(work.ParsedRequest);
            Assert.Equal(valueKind is 0 or 3 ? 1.25 : (double?)null, input.Value);
            Assert.Equal(locale.FormattingCulture.Name, work.Values.FormattingCulture);
            Assert.Equal(work.Values.ObservationTime, input.ObservedAtUtc);
            Assert.Equal(work.Values.ObservationTime!.Value.Ticks, input.ObservedAtUtc.Ticks);
            Assert.Equal(work.Values.ObservationTime.Value.Offset, input.ObservedAtUtc.Offset); Assert.Equal("cm", input.Unit);
            Assert.Equal(1, sends); Assert.True(work.ReturnObserved);
        }
        Assert.True(editor.HasDraft);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProjectOpeningChangingOrChangedFailureRetainsFirstAndRealProducer(bool afterBackingWrite)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        editor.NewProject(); editor.Name = "Kept raw"; var error = new InvalidOperationException("Original busy listener"); var sends = 0;
        http.Route = (request, _) => { if (ProjectWrite(request)) sends++; return null; };
        PropertyChangingEventHandler before = (_, args) => { if (args.PropertyName == nameof(editor.IsBusy) && !editor.IsBusy) throw error; };
        PropertyChangedEventHandler after = (_, args) => { if (args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) throw error; };
        if (afterBackingWrite) editor.PropertyChanged += after; else editor.PropertyChanging += before;
        Task actual = Task.CompletedTask;
        try
        {
            actual = editor.SaveCommand.ExecuteAsync(null);
            Assert.Same(error, await Assert.ThrowsAsync<InvalidOperationException>(() => actual));
        }
        finally { editor.PropertyChanging -= before; editor.PropertyChanged -= after; }
        var work = Assert.Single(editor.Submissions);
        Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
        Assert.Same(error, work.FirstFailure); Assert.Same(editor, work.FirstFailureReceiver); Assert.Same(error, work.Action.FirstFailure);
        Assert.Null(work.SendTask); Assert.False(editor.IsBusy); Assert.Equal(0, sends); Assert.Equal("Kept raw", editor.Name); Assert.True(editor.HasDraft);
    }

    [Fact] public async Task ConnectedProjectSendFailureAndCleanupFailureKeepBothOriginalObjectsInOrder()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        editor.NewProject(); editor.Name = "Unsent";
        var sendError = new HttpRequestException("Original Send failure"); var cleanupError = new IOException("Original busy cleanup");
        http.Route = (request, _) => ProjectWrite(request) ? Task.FromException<HttpResponseMessage>(sendError) : null;
        PropertyChangedEventHandler cleanup = (_, args) => { if (args.PropertyName == nameof(editor.IsBusy) && !editor.IsBusy) throw cleanupError; };
        editor.PropertyChanged += cleanup;
        try { Assert.Same(cleanupError, await Assert.ThrowsAsync<IOException>(() => editor.SaveCommand.ExecuteAsync(null))); }
        finally { editor.PropertyChanged -= cleanup; }
        var work = Assert.Single(editor.Submissions);
        Assert.Same(sendError, work.FirstFailure); Assert.Same(work.OriginalClient, work.FirstFailureReceiver);
        Assert.Equal(2, work.Failures.Count); Assert.Same(sendError, work.Failures[0]); Assert.Same(cleanupError, work.Failures[1]);
        Assert.Same(sendError, work.Action.FirstFailure); Assert.True(work.SendTask!.IsFaulted); Assert.False(work.ReturnObserved);
        Assert.Equal("Unsent", editor.Name); Assert.True(editor.HasDraft); Assert.False(editor.IsBusy);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProjectPostReturnPublicationFailureRetainsCommittedFactsAndLaterRaw(bool argumentError)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        editor.NewProject(); editor.Name = "Committed name"; var returned = ProjectResult(session, name: editor.Name);
        http.Route = (request, _) => ProjectWrite(request) ? Task.FromResult(ProjectResponse(returned)) : null;
        Exception error = argumentError ? new ArgumentException("Original selected listener") : new IOException("Original selected listener");
        PropertyChangedEventHandler listener = (_, args) =>
        { if (args.PropertyName == nameof(editor.Selected)) { editor.Name = "Later raw"; throw error; } };
        editor.PropertyChanged += listener;
        try { await editor.SaveCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanged -= listener; }
        var work = Assert.Single(editor.Submissions);
        Assert.True(work.ReturnObserved); Assert.Same(error, work.FirstFailure); Assert.Same(editor, work.FirstFailureReceiver);
        Assert.Same(await work.SendTask!, work.ReturnedValue); Assert.Equal("Later raw", editor.Name); Assert.True(editor.HasDraft);
        Assert.StartsWith(AppText.Get("ui.project.saved.to.this.gateway.profile.local.work.was.not"), editor.Status);
        editor.DiscardDraftCommand.Execute(null); Assert.Equal("Committed name", editor.Name); Assert.False(editor.HasDraft);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProjectActorChangeOrA_B_AInsideBusyCannotTransmit(bool returnToA)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        editor.NewProject(); editor.Name = "Original actor raw"; var original = session.CurrentProfile!; var sends = 0;
        http.Route = (request, _) => { if (ProjectWrite(request)) sends++; return null; };
        PropertyChangedEventHandler change = (_, args) =>
        {
            if (args.PropertyName != nameof(editor.IsBusy) || !editor.IsBusy) return;
            session.CurrentProfile = session.Profiles[1]; if (returnToA) session.CurrentProfile = original;
        };
        editor.PropertyChanged += change;
        try { await editor.SaveCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanged -= change; }
        var work = Assert.Single(editor.Submissions);
        Assert.Same(original, work.OriginalProfile); Assert.Equal(0, sends); Assert.Null(work.SendTask);
        Assert.IsType<InvalidOperationException>(work.FirstFailure); Assert.False(work.ReturnObserved);
    }

    [Fact] public async Task ConnectedProjectPrewriteRawCallbackCannotContaminateNewActorMemory()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        editor.NewProject(); editor.Name = "Old actor raw";
        PropertyChangingEventHandler change = (_, args) =>
        { if (args.PropertyName == nameof(editor.Name)) session.CurrentProfile = session.Profiles[1]; };
        editor.PropertyChanging += change;
        try { editor.Name = "Stale callback write"; }
        finally { editor.PropertyChanging -= change; }
        Assert.Equal("Old actor raw", editor.Name);
        Assert.NotEqual("Stale callback write", ProjectCurrentValues(editor, editor.Recovery!).Name);
        Assert.Empty(editor.Submissions);
    }

    [Fact] public async Task ConnectedProjectSealRejectsNewRawAndActionsWhileOriginalProducerJoinRemainsPending()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        editor.NewProject(); editor.Name = "Original raw";
        var entered = ProjectSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var sends = 0;
        http.Route = (request, _) => { if (!ProjectWrite(request)) return null; sends++; entered.TrySetResult(); return response.Task; };
        var actual = editor.SaveCommand.ExecuteAsync(null);
        try
        {
            await ProjectWait(entered.Task); var work = Assert.Single(editor.Submissions); var recovery = editor.Recovery!; var snapshot = ProjectStamp(recovery);
            editor.SealFormInput(); editor.SealInteractiveAdmission();
            Assert.True(recovery.TryGetOwnedInputStamp(out var stillCurrent)); Assert.Same(snapshot, stillCurrent);
            Assert.Null(editor.ClosedSnapshotFailure);
            editor.Name = "Not admitted"; Assert.Equal("Original raw", editor.Name);
            Assert.Throws<InvalidOperationException>(() => recovery.AcceptOwnedInput(ProjectRawCopy(work.Values)));
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null, actual);
            var failures = new PresentationCleanup(); var join = editor.BeginStop(failures);
            Assert.False(join.IsCompleted); Assert.Same(actual, work.ProducerTask);
            await editor.SaveCommand.ExecuteAsync(null); Assert.Equal(1, sends); Assert.Single(editor.Submissions);
            response.TrySetResult(ProjectResponse(ProjectResult(session))); await actual; await join;
            Assert.True(actual.IsCompleted); Assert.Same(actual, work.Action.ActualFullTask); Assert.Equal(1, sends);
            failures.ThrowIfFailed();
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Fact] public async Task ConnectedProjectTaskClearObserverKeepsLaterRawAndCommittedChildIdentity()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        var project = ProjectResult(session); await ProjectOpen(editor, http, project); editor.TaskTitle = "Submitted";
        var committed = new ProjectTaskDto(Guid.NewGuid(), "Submitted", false);
        http.Route = (request, _) => ProjectWrite(request) ? Task.FromResult(ProjectResponse(project with { Tasks = [committed], Revision = 2 })) : null;
        PropertyChangedEventHandler edit = (_, args) =>
        { if (args.PropertyName == nameof(editor.TaskTitle) && editor.TaskTitle == "") editor.TaskTitle = "Later during clear"; };
        editor.PropertyChanged += edit;
        try { await editor.SaveTaskCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanged -= edit; }
        var work = Assert.Single(editor.Submissions); Assert.True(work.ReturnObserved);
        Assert.Equal("Later during clear", editor.TaskTitle); Assert.True(editor.HasDraft);
        Assert.Equal(committed.Id.ToString(), editor.CaptureDraft()["taskId"]!.GetValue<string>());
        Assert.Equal(2, editor.CaptureDraft()["revision"]!.GetValue<long>()); Assert.False(editor.TaskIdentityHeld);
        editor.DiscardDraftCommand.Execute(null); Assert.False(editor.HasDraft);
    }

    [Fact] public async Task ConnectedProjectReturnedSelectionChangingResetCannotPublishOldIntoNewEditor()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        var old = ProjectResult(session); await ProjectOpen(editor, http, old); editor.Name = "Submitted";
        var current = ProjectResult(session, name: "New selected context");
        var newDraft = editor.CaptureDraft();
        newDraft["project"] = JsonSerializer.SerializeToNode(current, DraftJsonContext.Default.ProjectDto);
        newDraft["id"] = current.Id.ToString(); newDraft["revision"] = current.Revision;
        newDraft["name"] = current.Name; newDraft["saved"] = new System.Text.Json.Nodes.JsonArray(current.Name, current.Description, current.Notes, current.Plan, current.Language).ToJsonString();
        http.Route = (request, _) => ProjectWrite(request) ? Task.FromResult(ProjectResponse(old with { Name = "Submitted", Revision = 2 })) : null;
        var once = false;
        PropertyChangingEventHandler reset = (_, args) =>
        { if (args.PropertyName == nameof(editor.Selected) && !once) { once = true; editor.RestoreDraft(newDraft); } };
        editor.PropertyChanging += reset;
        try { await editor.SaveCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanging -= reset; }
        var work = Assert.Single(editor.Submissions); Assert.True(work.ReturnObserved);
        Assert.Equal(current.Id, editor.Selected!.Id); Assert.Equal(current.Name, editor.Name);
        Assert.Equal(current.Id.ToString(), editor.CaptureDraft()["id"]!.GetValue<string>());
        Assert.DoesNotContain(editor.Projects, item => item.Id == old.Id && item.Revision == 2);
    }

    [Fact] public async Task ConnectedProjectLogicalStopContextClearDoesNotLeavePrivateRawBehindClosedSetters()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        editor.NewProject(); editor.Name = "Private project"; editor.TaskTitle = "Private task"; editor.ObservationNotes = "Private note";
        var recovery = editor.Recovery!; var raw = ProjectCurrentValues(editor, recovery);
        editor.SealFormInput(); editor.SealInteractiveAdmission(); editor.ClearPrivateContext();
        Assert.Equal("", editor.Name); Assert.Equal("", editor.TaskTitle); Assert.Equal("", editor.ObservationNotes);
        Assert.False(editor.IsEditing); Assert.Empty(editor.Projects); Assert.Null(editor.Selected);
        Assert.Equal("Private project", raw.Name); Assert.Equal("Private task", raw.TaskTitle);
        Assert.Empty(editor.Submissions); Assert.Null(editor.Recovery);
        Assert.False(recovery.TryGetOwnedInputStamp(out _)); Assert.Null(editor.ClosedSnapshotFailure);
        Assert.Equal("Private note", raw.ObservationNotes);
    }

    [Fact] public async Task ConnectedProjectCreatedTaskIdentityPrecedesThrowingProjectReturnPublication()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        var project = ProjectResult(session); await ProjectOpen(editor, http, project); editor.TaskTitle = "Committed task";
        var committed = new ProjectTaskDto(Guid.NewGuid(), "Committed task", false); var sends = 0;
        http.Route = (request, _) =>
        { if (!ProjectWrite(request)) return null; sends++; return Task.FromResult(ProjectResponse(project with { Revision = sends + 1, Tasks = [sends == 1 ? committed : committed with { Title = "Next explicit edit" }] })); };
        var error = new IOException("Original project-return publication");
        PropertyChangedEventHandler fail = (_, args) => { if (args.PropertyName == nameof(editor.Selected)) throw error; };
        editor.PropertyChanged += fail;
        try { await editor.SaveTaskCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanged -= fail; }
        var work = Assert.Single(editor.Submissions);
        Assert.True(work.ReturnObserved); Assert.Same(error, work.FirstFailure);
        Assert.Same(work.ReturnedValue!.Tasks[0], work.AttributedReturnedTask);
        Assert.Equal(committed.Id.ToString(), editor.CaptureDraft()["taskId"]!.GetValue<string>());
        Assert.Equal(2, editor.CaptureDraft()["revision"]!.GetValue<long>());
        Assert.False(editor.TaskIdentityHeld); Assert.Equal(1, sends);
        editor.TaskTitle = "Next explicit edit"; await editor.SaveTaskCommand.ExecuteAsync(null);
        Assert.Equal(committed.Id, ((ProjectTaskDto)editor.Submissions[1].ParsedRequest!).Id);
        Assert.Equal(2, sends);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task ConnectedProjectPendingOpenRetainsReturnWithoutClearingLaterRaw(int field)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        var saved = ProjectResult(session); await ProjectOpen(editor, http, saved);
        var target = ProjectResult(session, name: "Other returned project");
        var entered = ProjectSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route = (request, _) => { if (request.Method != HttpMethod.Get) return null; entered.TrySetResult(); return response.Task; };
        var actual = editor.OpenProjectAsync(target.Id);
        try
        {
            await ProjectWait(entered.Task); var work = editor.Transfers[^1];
            if (field == 0) editor.Name = "Later project"; else if (field == 1) editor.TaskTitle = "Later task"; else editor.ObservationNotes = "Later observation";
            response.TrySetResult(ProjectResponse(target)); await actual;
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
            Assert.Same(await work.GetTask!, work.ReturnedValue); Assert.True(work.ReturnObserved);
            Assert.Equal(saved.Id.ToString(), editor.CaptureDraft()["id"]!.GetValue<string>()); Assert.Equal(saved.Id, editor.Selected!.Id);
            if (field == 0) Assert.Equal("Later project", editor.Name);
            else if (field == 1) Assert.Equal("Later task", editor.TaskTitle);
            else Assert.Equal("Later observation", editor.ObservationNotes);
            Assert.True(editor.HasDraft); Assert.Empty(editor.Submissions); Assert.False(editor.IsBusy);
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProjectPendingOpenCannotPublishAcrossResetOrSameIdRestoration(bool restoreSameId)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        var saved = ProjectResult(session); await ProjectOpen(editor, http, saved); var draft = editor.CaptureDraft();
        var target = ProjectResult(session); var entered = ProjectSignal();
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route = (request, _) => { if (request.Method != HttpMethod.Get) return null; entered.TrySetResult(); return response.Task; };
        var actual = editor.OpenProjectAsync(target.Id);
        try
        {
            await ProjectWait(entered.Task); var work = editor.Transfers[^1];
            var oldRecovery = work.Recovery; var oldSnapshot = ProjectCurrentValues(editor, oldRecovery);
            var charged = editor.ProjectRetentionScope.ChargedCustodyFrames;
            if (restoreSameId) editor.RestoreDraft(draft); else editor.NewProject();
            Assert.False(oldRecovery.TryGetOwnedInputStamp(out _)); Assert.NotSame(oldRecovery, editor.Recovery);
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
            AssertProjectCapturedValues(editor, work);
            Assert.Equal(saved.Id, oldSnapshot.ProjectId);
            Assert.Equal(charged, editor.ProjectRetentionScope.ChargedCustodyFrames); Assert.Null(editor.ClosedSnapshotFailure);
            editor.Name = "New context raw";
            response.TrySetResult(ProjectResponse(target)); await actual;
            Assert.True(work.ReturnObserved); Assert.False(oldRecovery.TryGetOwnedInputStamp(out _)); Assert.Same(await work.GetTask!, work.ReturnedValue);
            Assert.Equal("New context raw", editor.Name); Assert.True(editor.HasDraft);
            if (restoreSameId) Assert.Equal(saved.Id.ToString(), editor.CaptureDraft()["id"]!.GetValue<string>());
            else Assert.Null(editor.CaptureDraft()["id"]);
            Assert.DoesNotContain(editor.Projects, item => item.Id == target.Id);
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task ConnectedProjectOpenBusyCallbackCannotSubstituteInputOrActor(int change)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        var original = session.CurrentProfile!; var gets = 0;
        http.Route = (request, _) => { if (request.Method == HttpMethod.Get) gets++; return null; };
        PropertyChangedEventHandler listener = (_, args) =>
        {
            if (args.PropertyName != nameof(editor.IsBusy) || !editor.IsBusy) return;
            if (change == 0) editor.TaskTitle = "Typed before GET";
            else { session.CurrentProfile = session.Profiles[1]; if (change == 2) session.CurrentProfile = original; }
        };
        editor.PropertyChanged += listener;
        try { await editor.OpenProjectAsync(Guid.NewGuid()); }
        finally { editor.PropertyChanged -= listener; }
        var work = Assert.Single(editor.Transfers); Assert.Same(original, work.OriginalProfile);
        Assert.Null(work.GetTask); Assert.Equal(0, gets); Assert.IsType<InvalidOperationException>(work.FirstFailure);
        if (change == 0) { Assert.Equal("Typed before GET", editor.TaskTitle); Assert.True(editor.HasDraft); }
    }

    [Fact] public async Task ConnectedProjectOpenReturnCallbackCannotWriteThroughNewEditor()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        var target = ProjectResult(session); http.Route = (request, _) => request.Method == HttpMethod.Get ? Task.FromResult(ProjectResponse(target)) : null;
        var once = false;
        PropertyChangingEventHandler reset = (_, args) =>
        {
            if (args.PropertyName != nameof(editor.Selected) || once) return;
            once = true; editor.NewProject(); editor.Name = "Reentrant new editor";
        };
        editor.PropertyChanging += reset;
        try { await editor.OpenProjectAsync(target.Id); }
        finally { editor.PropertyChanging -= reset; }
        var work = Assert.Single(editor.Transfers); Assert.True(work.ReturnObserved);
        Assert.Equal("Reentrant new editor", editor.Name); Assert.Null(editor.CaptureDraft()["id"]); Assert.Null(editor.Selected);
        Assert.DoesNotContain(editor.Projects, item => item.Id == target.Id); Assert.True(editor.HasDraft);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProjectPendingPickerCannotUploadIntoResetEditor(bool restoreSameId)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http);
        var entered = ProjectSignal(); var picked = new TaskCompletionSource<ChosenAttachment?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var picker = new ProjectFiles(_ => { entered.TrySetResult(); return picked.Task; });
        using var editor = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "picker-project.json")), picker);
        var project = ProjectResult(session); await ProjectOpen(editor, http, project); await ReviewUploadForFixtureAsync(editor,http); var draft = editor.CaptureDraft(); var writes = 0;
        http.Route = (request, _) => { if (request.Method == HttpMethod.Post) writes++; return null; };
        var stream = new ProjectReadStream(); var chosen = new ChosenAttachment("photo.png", "image/png", stream);
        var actual = editor.AttachMediaCommand.ExecuteAsync(null);
        try
        {
            await ProjectWait(entered.Task);
            if (restoreSameId) editor.RestoreDraft(draft); else editor.NewProject();
            editor.Name = "New picker context"; picked.TrySetResult(chosen); await actual;
            var work = editor.Transfers[^1]; Assert.Same(picked.Task, work.PickerTask); Assert.Same(chosen, work.ChosenFile);
            Assert.True(work.PickerReturnObserved); Assert.True(work.CleanupAttempted); Assert.Null(work.UploadTask); Assert.Null(work.SendTask);
            Assert.Equal(1, stream.Closes); Assert.Equal(0, writes); Assert.Equal(project.Id, work.TargetProjectId);
            Assert.Equal("New picker context", editor.Name); Assert.True(editor.HasDraft);
        }
        finally { picked.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProjectPendingUploadRetainsKnownMediaButNeverRetargetsAttachment(bool restoreSameId)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var stream = new ProjectReadStream();
        var chosen = new ChosenAttachment("photo.png", "image/png", stream); var picker = new ProjectFiles(_ => Task.FromResult<ChosenAttachment?>(chosen));
        using var editor = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "upload-project.json")), picker);
        var project = ProjectResult(session); await ProjectOpen(editor, http, project); await ReviewUploadForFixtureAsync(editor,http); var draft = editor.CaptureDraft();
        var media = new MediaDto { Id = Guid.NewGuid(), FileName = "photo.png", ContentType = "image/png", SizeBytes = 8 };
        var upload = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var entered = ProjectSignal(); var attachments = 0;
        http.Route = (request, _) =>
        { if (ProjectUpload(request)) { entered.TrySetResult(); return upload.Task; } if (ProjectWrite(request)) attachments++; return null; };
        var actual = editor.AttachMediaCommand.ExecuteAsync(null);
        try
        {
            await ProjectWait(entered.Task);
            if (restoreSameId) editor.RestoreDraft(draft); else editor.NewProject();
            editor.Name = "New upload context";
            upload.TrySetResult(ProjectMediaResponse(media)); await actual;
            var work = editor.Transfers[^1]; Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
            Assert.True(work.UploadReturnObserved); Assert.Same(await work.UploadTask!, work.UploadedMedia);
            Assert.Equal(media.Id, work.UploadedMedia!.Id); Assert.Null(work.SendTask); Assert.Equal(0, attachments);
            Assert.Same(chosen, work.ChosenFile); Assert.Equal(1, stream.Closes); Assert.Equal("New upload context", editor.Name);
        }
        finally { upload.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProjectMediaCommitKeepsOriginalProjectAndLaterRawIncludingReturnCallback(bool reentrantEdit)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var stream = new ProjectReadStream();
        var chosen = new ChosenAttachment("photo.png", "image/png", stream); var picker = new ProjectFiles(_ => Task.FromResult<ChosenAttachment?>(chosen));
        using var editor = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "attach-project.json")), picker);
        var project = ProjectResult(session); await ProjectOpen(editor, http, project); await ReviewUploadForFixtureAsync(editor,http);
        var media = new MediaDto { Id = Guid.NewGuid(), FileName = "photo.png" }; var returned = project with { Revision = 2, Media = [media] };
        var attach = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var entered = ProjectSignal(); var paths = new List<string>();
        http.Route = (request, _) =>
        {
            if (ProjectUpload(request)) return Task.FromResult(ProjectMediaResponse(media));
            if (!ProjectWrite(request)) return null; paths.Add(request.RequestUri!.AbsolutePath); entered.TrySetResult(); return attach.Task;
        };
        PropertyChangedEventHandler edit = (_, args) =>
        { if (args.PropertyName == nameof(editor.Selected) && reentrantEdit) { editor.Name = "Later project"; editor.TaskTitle = "Later task"; editor.ObservationNotes = "Later observation"; } };
        editor.PropertyChanged += edit; var actual = editor.AttachMediaCommand.ExecuteAsync(null);
        try
        {
            await ProjectWait(entered.Task);
            if (!reentrantEdit) { editor.Name = "Later project"; editor.TaskTitle = "Later task"; editor.ObservationNotes = "Later observation"; }
            attach.TrySetResult(ProjectResponse(returned)); await actual;
            var work = editor.Transfers[^1]; Assert.True(work.ReturnObserved); Assert.Same(await work.SendTask!, work.ReturnedValue);
            Assert.Equal($"/api/v1/app-services/projects/{project.Id:D}/media/{media.Id:D}", Assert.Single(paths));
            Assert.Equal(project.Id, work.TargetProjectId); Assert.Equal("Later project", editor.Name);
            Assert.Equal("Later task", editor.TaskTitle); Assert.Equal("Later observation", editor.ObservationNotes); Assert.True(editor.HasDraft);
            Assert.Equal(2, editor.CaptureDraft()["revision"]!.GetValue<long>()); Assert.Equal(2, editor.CaptureDraft()["project"]!["revision"]!.GetValue<long>());
            Assert.Same(chosen, work.ChosenFile); Assert.True(work.CleanupAttempted); Assert.Equal(1, stream.Closes);
            editor.PropertyChanged -= edit; editor.DiscardDraftCommand.Execute(null); Assert.Equal(project.Name, editor.Name); Assert.False(editor.HasDraft);
            Assert.Single(paths);
        }
        finally { editor.PropertyChanged -= edit; attach.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Fact] public async Task ConnectedProjectMediaKnownAttachmentReturnCannotReplaceNewEditor()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var stream = new ProjectReadStream();
        var picker = new ProjectFiles(_ => Task.FromResult<ChosenAttachment?>(new("photo.png", "image/png", stream)));
        using var editor = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "reset-attach.json")), picker);
        var project = ProjectResult(session); await ProjectOpen(editor, http, project); await ReviewUploadForFixtureAsync(editor,http); var media = new MediaDto { Id = Guid.NewGuid() };
        var attach = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var entered = ProjectSignal(); var sends = 0;
        http.Route = (request, _) =>
        { if (ProjectUpload(request)) return Task.FromResult(ProjectMediaResponse(media)); if (!ProjectWrite(request)) return null; sends++; entered.TrySetResult(); return attach.Task; };
        var actual = editor.AttachMediaCommand.ExecuteAsync(null);
        try
        {
            await ProjectWait(entered.Task); editor.NewProject(); editor.Name = "New unsubmitted project";
            attach.TrySetResult(ProjectResponse(project with { Revision = 2, Media = [media] })); await actual;
            var work = editor.Transfers[^1]; Assert.True(work.ReturnObserved); Assert.Same(await work.SendTask!, work.ReturnedValue);
            Assert.Equal(project.Id, work.TargetProjectId); Assert.Null(editor.CaptureDraft()["id"]); Assert.Equal("New unsubmitted project", editor.Name);
            Assert.Equal(1, sends); Assert.Equal(1, stream.Closes); Assert.Empty(editor.Media); Assert.True(editor.HasDraft);
        }
        finally { attach.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProjectMediaBodyAndChosenHandleCleanupRetainExactFirstAndOrder(bool attachFailure)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http);
        var body = new HttpRequestException("Original media body"); var close = new IOException("Original chosen stream close");
        var stream = new ProjectReadStream(close); var chosen = new ChosenAttachment("photo.png", "image/png", stream);
        var picker = new ProjectFiles(_ => Task.FromResult<ChosenAttachment?>(chosen));
        using var editor = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "media-first.json")), picker);
        var project = ProjectResult(session); await ProjectOpen(editor, http, project); await ReviewUploadForFixtureAsync(editor,http); var media = new MediaDto { Id = Guid.NewGuid() }; var writes = 0;
        http.Route = (request, _) =>
        {
            if (ProjectUpload(request)) return attachFailure ? Task.FromResult(ProjectMediaResponse(media)) : Task.FromException<HttpResponseMessage>(body);
            if (!ProjectWrite(request)) return null; writes++; return Task.FromException<HttpResponseMessage>(body);
        };
        var failure = await Assert.ThrowsAsync<AggregateException>(() => editor.AttachMediaCommand.ExecuteAsync(null));
        var work = editor.Transfers[^1]; Assert.Same(body, work.FirstFailure); Assert.Same(work.OriginalClient, work.FirstFailureReceiver);
        Assert.Same(body, work.Failures[0]); Assert.Same(close, work.Failures[1]); Assert.Same(body, work.Action.FirstFailure);
        Assert.Same(body, failure.InnerExceptions[0]); Assert.Same(close, failure.InnerExceptions[1]);
        Assert.Same(chosen, work.ChosenFile); Assert.Same(close, work.CleanupFailure); Assert.Equal(1, stream.Closes);
        Assert.False(work.ReturnObserved); Assert.Equal(attachFailure ? 1 : 0, writes); Assert.False(editor.IsBusy);
        Assert.Equal(project.Id.ToString(), editor.CaptureDraft()["id"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProjectPickerCancelOrUnsupportedMediaDoesNotUpload(bool unsupported)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var stream = new ProjectReadStream();
        var chosen = unsupported ? new ChosenAttachment("text.txt", "text/plain", stream) : null;
        var picker = new ProjectFiles(_ => Task.FromResult(chosen));
        using var editor = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "media-refusal.json")), picker);
        var project = ProjectResult(session); await ProjectOpen(editor, http, project); await ReviewUploadForFixtureAsync(editor,http); var writes = 0;
        http.Route = (request, _) => { if (request.Method == HttpMethod.Post) writes++; return null; };
        await editor.AttachMediaCommand.ExecuteAsync(null);
        var work = editor.Transfers[^1]; Assert.True(work.PickerReturnObserved); Assert.Same(chosen, work.ChosenFile);
        Assert.Null(work.UploadTask); Assert.Null(work.SendTask); Assert.Equal(0, writes); Assert.Equal(unsupported ? 1 : 0, stream.Closes);
        if (unsupported) Assert.IsType<ArgumentException>(work.FirstFailure); else Assert.Null(work.FirstFailure);
        Assert.False(editor.HasDraft);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProjectOpenOriginalBusyPublicationFailureRetainsProducerAndResetsBackingState(bool changed)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = ProjectEditor(session);
        var first = new IOException("Original GET opening publication");
        PropertyChangingEventHandler before = (_, args) => { if (args.PropertyName == nameof(editor.IsBusy) && !editor.IsBusy) throw first; };
        PropertyChangedEventHandler after = (_, args) => { if (args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) throw first; };
        if (changed) editor.PropertyChanged += after; else editor.PropertyChanging += before;
        Task actual = Task.CompletedTask;
        try { actual = editor.OpenProjectAsync(Guid.NewGuid()); Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => actual)); }
        finally { editor.PropertyChanging -= before; editor.PropertyChanged -= after; }
        var work = Assert.Single(editor.Transfers); Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
        Assert.Same(first, work.FirstFailure); Assert.Same(editor, work.FirstFailureReceiver); Assert.Same(first, work.Action.FirstFailure);
        Assert.Null(work.GetTask); Assert.False(editor.IsBusy);
    }

    [Fact] public async Task ConnectedProjectMediaSealRetainsExactProducerAndChosenCleanupThroughOriginalJoin()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var stream = new ProjectReadStream();
        var picker = new ProjectFiles(_ => Task.FromResult<ChosenAttachment?>(new("photo.png", "image/png", stream)));
        using var editor = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "media-seal.json")), picker);
        var project = ProjectResult(session); await ProjectOpen(editor, http, project); await ReviewUploadForFixtureAsync(editor,http); var media = new MediaDto { Id = Guid.NewGuid() };
        var entered = ProjectSignal(); var upload = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var sends = 0;
        http.Route = (request, _) => { if (ProjectUpload(request)) { entered.TrySetResult(); return upload.Task; } if (ProjectWrite(request)) sends++; return null; };
        var actual = editor.AttachMediaCommand.ExecuteAsync(null);
        try
        {
            await ProjectWait(entered.Task); var work = editor.Transfers[^1]; var failures = new PresentationCleanup();
            editor.SealFormInput(); editor.SealInteractiveAdmission(); var join = editor.BeginStop(failures);
            Assert.False(join.IsCompleted); Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
            editor.Name = "Not admitted"; Assert.Equal(project.Name, editor.Name);
            await editor.AttachMediaCommand.ExecuteAsync(null); Assert.Equal(1, picker.Calls);
            upload.TrySetResult(ProjectMediaResponse(media)); await actual; await join;
            Assert.Equal(0, sends); Assert.Equal(1, stream.Closes); Assert.True(work.CleanupAttempted); failures.ThrowIfFailed();
            Assert.False(work.ReturnObserved); Assert.True(actual.IsCompleted);
        }
        finally { upload.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    private static bool ProjectUpload(HttpRequestMessage request) => request.Method == HttpMethod.Post
        && request.RequestUri!.AbsolutePath == "/api/v1/content/media";
    private static HttpResponseMessage ProjectMediaResponse(MediaDto media) => PresentationJson(media, PlatformJsonContext.Default.MediaDto);
    private sealed class ProjectFiles(Func<CancellationToken, Task<ChosenAttachment?>> choose) : ILocalAttachmentFiles
    {
        public int Calls { get; private set; }
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) { Calls++; return choose(ct); }
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string name, Stream content, CancellationToken ct = default) => throw new NotSupportedException();
    }
    private sealed class ProjectReadStream(Exception? failure = null) : MemoryStream(new byte[] { 137, 80, 78, 71, 1, 2, 3, 4 })
    {
        public int Closes { get; private set; }
        public override ValueTask DisposeAsync() { Closes++; if (failure is not null) return ValueTask.FromException(failure); return base.DisposeAsync(); }
    }

    [Fact] public async Task ConnectedProjectRepeatedMediaUsesUniqueOriginalReceiversInSameRecoverySession()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var streams = new List<ProjectReadStream>();
        var picker = new ProjectFiles(_ =>
        { var stream = new ProjectReadStream(); streams.Add(stream); return Task.FromResult<ChosenAttachment?>(new("photo.png", "image/png", stream)); });
        using var editor = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "repeat-media.json")), picker);
        var project = ProjectResult(session); await ProjectOpen(editor, http, project); await ReviewUploadForFixtureAsync(editor,http);
        var uploads = 0; var attachments = 0; var media = new MediaDto { Id = Guid.NewGuid() };
        http.Route = (request, _) =>
        {
            if (ProjectUpload(request)) { uploads++; media = new MediaDto { Id = Guid.NewGuid() }; return Task.FromResult(ProjectMediaResponse(media)); }
            if (!ProjectWrite(request)) return null; attachments++;
            return Task.FromResult(ProjectResponse(project with { Revision = attachments + 1, Media = [media] }));
        };
        await editor.AttachMediaCommand.ExecuteAsync(null); var first = editor.Transfers[^1];
        await editor.AttachMediaCommand.ExecuteAsync(null); var second = editor.Transfers[^1];
        Assert.NotSame(first, second); Assert.Same(first.Recovery, second.Recovery);
        Assert.Same(first, first.Action.OriginalReceiver); Assert.Same(second, second.Action.OriginalReceiver);
        Assert.Same(first.OriginalClient, second.OriginalClient); Assert.NotSame(first.Action, second.Action);
        Assert.Same(first.ProducerTask, first.Action.ActualFullTask); Assert.Same(second.ProducerTask, second.Action.ActualFullTask);
        Assert.True(first.ReturnObserved); Assert.True(second.ReturnObserved); Assert.Null(first.FirstFailure); Assert.Null(second.FirstFailure);
        Assert.Equal(2, uploads); Assert.Equal(2, attachments); Assert.Equal(2, picker.Calls); Assert.All(streams, stream => Assert.Equal(1, stream.Closes));
        Assert.Equal(3, editor.CaptureDraft()["revision"]!.GetValue<long>()); Assert.False(editor.HasDraft);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedTaskRequestUsesCapturedParentRevisionBeforeBusyAndKeepsLaterInput(bool existingTask)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); var oldTask = new ProjectTaskDto(Guid.NewGuid(), "Original saved task", false);
        var project = ProjectResult(session) with { Revision = 7, Tasks = existingTask ? [oldTask] : [] };
        await ProjectOpen(editor, http, project);
        if (existingTask) { editor.SelectedTask = oldTask; editor.EditTaskCommand.Execute(null); }
        editor.TaskTitle = "Submitted task"; editor.TaskCompleted = true;
        var entered = ProjectSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        ProjectTaskDto? wire = null; var paths = new List<string>();
        http.Route = (request, ct) => ProjectWrite(request) ? Send(request, ct) : null;
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            paths.Add(request.RequestUri!.AbsolutePath);
            wire = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.ProjectTaskDto);
            await Task.Yield();
            entered.TrySetResult(); return await response.Task;
        }
        PropertyChangedEventHandler later = (_, args) => { if (args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) editor.TaskTitle = "Later busy edit"; };
        editor.PropertyChanged += later; var actual = editor.SaveTaskCommand.ExecuteAsync(null);
        try
        {
            await ProjectWait(entered.Task); var work = Assert.Single(editor.Submissions);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.Action.ActualFullTask is not null && work.SendTask is not null, actual);
            var input = Assert.IsType<ProjectTaskDto>(work.ParsedRequest);
            Assert.Equal(7, work.Values.ExpectedRevision); Assert.Equal(existingTask ? 7L : (long?)null, input.ExpectedRevision);
            Assert.Equal(existingTask ? oldTask.Id : Guid.Empty, input.Id); Assert.Equal("Submitted task", input.Title); Assert.True(input.Completed);
            Assert.Equal(input, wire); Assert.Equal($"/api/v1/app-services/projects/{project.Id:D}/tasks", Assert.Single(paths));
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask); Assert.False(work.SendTask!.IsCompleted);
            var committed = oldTask with { Title = "Submitted task", Completed = true };
            response.SetResult(ProjectResponse(project with { Revision = 8, Tasks = [committed] })); await actual;
            Assert.Same(await work.SendTask, work.ReturnedValue); Assert.Equal("Later busy edit", editor.TaskTitle); Assert.True(editor.HasDraft);
            Assert.Equal(8, editor.CaptureDraft()["revision"]!.GetValue<long>()); Assert.Equal(committed.Id.ToString(), editor.CaptureDraft()["taskId"]!.GetValue<string>());
            editor.DiscardDraftCommand.Execute(null); Assert.False(editor.HasDraft); Assert.Equal(8, editor.Selected!.Revision);
            editor.SelectedTask = editor.Tasks.Single(); editor.EditTaskCommand.Execute(null); Assert.Equal("Submitted task", editor.TaskTitle);
        }
        finally { editor.PropertyChanged -= later; response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Fact]
    public async Task ConnectedTaskStaleConflictKeepsOriginalDraftUntilExplicitRefreshAndCurrentRevisionSave()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); var task = new ProjectTaskDto(Guid.NewGuid(), "Original task", false);
        var project = ProjectResult(session) with { Revision = 7, Tasks = [task] }; await ProjectOpen(editor, http, project);
        editor.SelectedTask = task; editor.EditTaskCommand.Execute(null); editor.TaskTitle = "Explicit task edit";
        var before = editor.CaptureDraft().ToJsonString(); var sends = 0; var effects = 0; var liveRevision = 8L; var wireInputs = new List<ProjectTaskDto>();
        http.Route = (request, ct) => ProjectWrite(request) ? Send(request, ct) : null;
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            sends++; var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.ProjectTaskDto)!; wireInputs.Add(input);
            if (input.ExpectedRevision != liveRevision)
            {
                var conflict = PresentationJson(new PlatformProblem { Status = 409, Code = "stale_revision", Title = "Refresh the parent project before editing this task." }, PlatformJsonContext.Default.PlatformProblem);
                conflict.StatusCode = System.Net.HttpStatusCode.Conflict; return conflict;
            }
            effects++; liveRevision++; return ProjectResponse(project with { Revision = liveRevision, Tasks = [task with { Title = input.Title, Completed = input.Completed }] });
        }
        await editor.SaveTaskCommand.ExecuteAsync(null); var failed = Assert.Single(editor.Submissions);
        Assert.Equal(7, Assert.Single(wireInputs).ExpectedRevision); Assert.Equal(task.Id, wireInputs[0].Id);
        var first = Assert.IsType<Aquavelle.Platform.Client.PlatformApiException>(failed.FirstFailure); Assert.Equal(System.Net.HttpStatusCode.Conflict, first.StatusCode);
        Assert.False(failed.ReturnObserved); Assert.True(failed.SendTask!.IsFaulted); Assert.True(failed.ProducerTask!.IsCompletedSuccessfully);
        Assert.Equal(before, editor.CaptureDraft().ToJsonString()); Assert.Equal("Explicit task edit", editor.TaskTitle); Assert.True(editor.HasDraft);
        Assert.Equal(1, sends); Assert.Equal(0, effects); Assert.Equal(7, editor.Selected!.Revision);
        editor.DiscardDraftCommand.Execute(null); Assert.False(editor.HasDraft);
        var refreshed = project with { Revision = liveRevision }; await ProjectOpen(editor, http, refreshed);
        editor.SelectedTask = task; editor.EditTaskCommand.Execute(null); editor.TaskTitle = "Explicit task edit";
        http.Route = (request, ct) => ProjectWrite(request) ? Send(request, ct) : null;
        await editor.SaveTaskCommand.ExecuteAsync(null); var accepted = editor.Submissions[^1];
        Assert.Equal(8, wireInputs[1].ExpectedRevision); Assert.Equal(2, sends); Assert.Equal(1, effects);
        Assert.True(accepted.ReturnObserved); Assert.Same(await accepted.SendTask!, accepted.ReturnedValue);
        Assert.Equal(9, editor.Selected!.Revision); Assert.False(editor.HasDraft);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedTaskKnownReturnWithCapturedRevisionCannotReplaceResetOrSameIdRestoredInput(bool restore)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); var task = new ProjectTaskDto(Guid.NewGuid(), "Saved task", false);
        var project = ProjectResult(session) with { Revision = 7, Tasks = [task] }; await ProjectOpen(editor, http, project);
        editor.SelectedTask = task; editor.EditTaskCommand.Execute(null); editor.TaskTitle = "Original submitted";
        var draft = editor.CaptureDraft(); var entered = ProjectSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route = (request, _) => { if (!ProjectWrite(request)) return null; entered.TrySetResult(); return response.Task; };
        var actual = editor.SaveTaskCommand.ExecuteAsync(null);
        try
        {
            await ProjectWait(entered.Task); var work = Assert.Single(editor.Submissions);
            Assert.Equal(7, Assert.IsType<ProjectTaskDto>(work.ParsedRequest).ExpectedRevision);
            if (restore) editor.RestoreDraft(draft); else editor.DiscardDraftCommand.Execute(null);
            editor.TaskTitle = "Restored or reset input";
            var beforeReturn = editor.CaptureDraft().ToJsonString();
            response.SetResult(ProjectResponse(project with { Revision = 8, Tasks = [task with { Title = "Original submitted" }] })); await actual;
            Assert.True(work.ReturnObserved); Assert.Same(await work.SendTask!, work.ReturnedValue);
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
            Assert.Equal(beforeReturn, editor.CaptureDraft().ToJsonString()); Assert.Equal("Restored or reset input", editor.TaskTitle); Assert.True(editor.HasDraft);
            Assert.Equal(7, editor.CaptureDraft()["revision"]!.GetValue<long>());
            Assert.Equal(restore ? task.Id.ToString() : null, editor.CaptureDraft()["taskId"]?.GetValue<string>());
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedTaskCapturedRevisionDoesNotAuthorizeBusyActorChangeOrABA(bool returnToA)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); var task = new ProjectTaskDto(Guid.NewGuid(), "Saved task", false);
        var project = ProjectResult(session) with { Revision = 7, Tasks = [task] }; await ProjectOpen(editor, http, project);
        editor.SelectedTask = task; editor.EditTaskCommand.Execute(null); editor.TaskTitle = "Original submitted";
        var original = session.CurrentProfile!; var sends = 0;
        http.Route = (request, _) => { if (ProjectWrite(request)) sends++; return null; };
        PropertyChangedEventHandler change = (_, args) =>
        {
            if (args.PropertyName != nameof(editor.IsBusy) || !editor.IsBusy) return;
            session.ProfileChoice = session.Profiles[1]; if (returnToA) session.ProfileChoice = original;
        };
        editor.PropertyChanged += change;
        try { await editor.SaveTaskCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanged -= change; }
        var work = Assert.Single(editor.Submissions); Assert.Same(original, work.OriginalProfile); Assert.Equal(7, work.Values.ExpectedRevision);
        Assert.Null(work.SendTask); Assert.Null(work.ParsedRequest); Assert.False(work.ReturnObserved); Assert.NotNull(work.FirstFailure); Assert.Equal(0, sends);
        Assert.Equal("", editor.TaskTitle); Assert.Null(editor.Selected); Assert.False(editor.HasDraft);
    }

    [Theory]
    [InlineData("discard")] [InlineData("restore")] [InlineData("private-clear")]
    public async Task ConnectedProjectUnsubmittedReplacementReleasesOnlyOldEditableSnapshot(string replacement)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); editor.NewProject();
        editor.Name = "  private project 🪴  "; editor.TaskTitle = "  private task  "; editor.ObservationNotes = "private observation";
        var recovery = editor.Recovery!; var raw = ProjectCurrentValues(editor, recovery);
        var draft = editor.CaptureDraft(); var scope = editor.ProjectRetentionScope; var sends = 0;
        http.Route = (_, _) => { sends++; throw new InvalidOperationException("No operation at editor replacement"); };
        if (replacement == "discard") editor.DiscardDraftCommand.Execute(null);
        else if (replacement == "restore") editor.RestoreDraft(draft);
        else editor.ClearPrivateContext();
        Assert.False(recovery.TryGetOwnedInputStamp(out _)); Assert.Throws<InvalidOperationException>(() => recovery.Current);
        Assert.NotSame(recovery, editor.Recovery); // An identical restored draft can remain uncaptured until real input/submit.
        Assert.Same(scope, editor.ProjectRetentionScope); Assert.Equal(0, scope.ChargedCustodyFrames);
        Assert.Empty(editor.Submissions); Assert.Empty(editor.Transfers); Assert.Equal(0, sends); Assert.Null(editor.ClosedSnapshotFailure);
        Assert.Equal("  private project 🪴  ", raw.Name); Assert.Equal("  private task  ", raw.TaskTitle);
        Assert.Equal("private observation", raw.ObservationNotes);
        Assert.Equal(replacement == "restore" ? raw.Name : "", editor.Name);
        Assert.Equal(replacement == "restore" ? raw.TaskTitle : "", editor.TaskTitle);
        editor.Name = "fresh private editor";
        Assert.Equal("fresh private editor", ProjectCurrentValues(editor, editor.Recovery!).Name);
        Assert.Equal("  private project 🪴  ", raw.Name); // External alias remains literal; no physical erasure claim.
    }

    private static FormRecoverySession<ConnectedProjectRawForm>.OwnedInputStamp ProjectStamp(FormRecoverySession<ConnectedProjectRawForm> recovery)
    { Assert.True(recovery.TryGetOwnedInputStamp(out var stamp)); return stamp!; }
    private static CloudProjectsViewModel.ProjectDraftValues ProjectValueCopy(ConnectedProjectRawForm raw) => new(raw.ProjectId,
        raw.ExpectedRevision, raw.TaskId, raw.IsEditing, raw.Name, raw.Description, raw.Notes, raw.Plan,
        raw.Language, raw.TaskTitle, raw.TaskCompleted, raw.ObservationSubject, raw.ObservationValue,
        raw.ObservationUnit, raw.ObservationNotes, raw.FormattingCulture, raw.ContentLanguage,
        raw.ObservationTime, raw.AccountId, raw.ProfileId, raw.Gateway, raw.ContextVersion, raw.EditorVersion);
    private static ConnectedProjectRawForm ProjectRawCopy(CloudProjectsViewModel.ProjectDraftValues raw) => new(raw.ProjectId,
        raw.ExpectedRevision, raw.TaskId, raw.IsEditing, raw.Name, raw.Description, raw.Notes, raw.Plan,
        raw.Language, raw.TaskTitle, raw.TaskCompleted, raw.ObservationSubject, raw.ObservationValue,
        raw.ObservationUnit, raw.ObservationNotes, raw.FormattingCulture, raw.ContentLanguage,
        raw.ObservationTime, raw.AccountId, raw.ProfileId, raw.Gateway, raw.ContextVersion, raw.EditorVersion);
    private static void ReadProjectCurrent(CloudProjectsViewModel editor, FormRecoverySession<ConnectedProjectRawForm> recovery,
        Action<FormRecoverySnapshot<ConnectedProjectRawForm>> assertion)
    {
        var reader = new object(); Assert.True(recovery.TryBorrowCurrentSnapshot(editor, reader, out var borrow));
        try { assertion(borrow!.Snapshot); }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, editor, reader));
    }
    private static CloudProjectsViewModel.ProjectDraftValues ProjectCurrentValues(CloudProjectsViewModel editor,
        FormRecoverySession<ConnectedProjectRawForm> recovery)
    {
        CloudProjectsViewModel.ProjectDraftValues? values = null;
        ReadProjectCurrent(editor, recovery, snapshot => values = ProjectValueCopy(snapshot.ImmutablePayload.ImmutableRawInput));
        return values!;
    }
    private static void AssertProjectCapturedValues(CloudProjectsViewModel editor, CloudProjectsViewModel.ProjectSubmission work)
    {
        var reader = new object(); var recovery = work.Recovery;
        Assert.True(work.InputReadReturned); Assert.Null(work.InputReadBorrow); Assert.Null(work.InputReadFailure);
        Assert.True(recovery.TryBorrowCapturedSnapshot(work.Action, editor, reader, out var borrow));
        try
        {
            Assert.Equal(work.InputStamp.InputVersion, borrow!.Snapshot.InputVersion);
            Assert.Equal(work.Values, ProjectValueCopy(borrow.Snapshot.ImmutablePayload.ImmutableRawInput));
            var observed = borrow.Snapshot.ImmutablePayload.ImmutableRawInput.ObservationTime;
            Assert.Equal(work.Values.ObservationTime?.Ticks, observed?.Ticks);
            Assert.Equal(work.Values.ObservationTime?.Offset, observed?.Offset);
        }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, editor, reader));
    }

    private CloudProjectsViewModel ProjectEditor(CloudSessionViewModel session) =>
        new(session, new AppLocaleService(Path.Combine(_directory, "project-memory-language.json")), new NoFiles());
    private static bool ProjectWrite(HttpRequestMessage request) => request.Method != HttpMethod.Get
        && request.RequestUri!.AbsolutePath.StartsWith("/api/v1/app-services/projects", StringComparison.Ordinal);
    private static ProjectDto ProjectResult(CloudSessionViewModel session, string name = "Saved project", string description = "") =>
        new(Guid.NewGuid(), session.CurrentProfile!.Id, name, description, "", "", "en", 1, DateTimeOffset.UtcNow, [], [], []);
    private static HttpResponseMessage ProjectResponse(ProjectDto project) => PresentationJson(project, PlatformJsonContext.Default.ProjectDto);
    private static async Task ProjectOpen(CloudProjectsViewModel editor, Gateway http, ProjectDto project)
    {
        http.Route = (request, _) => request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith(project.Id.ToString("D"), StringComparison.Ordinal)
            ? Task.FromResult(ProjectResponse(project)) : null;
        await editor.OpenProjectAsync(project.Id); Assert.False(editor.HasDraft); Assert.Equal(project.Id.ToString(), editor.CaptureDraft()["id"]!.GetValue<string>());
    }
    private static TaskCompletionSource ProjectSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task ProjectWait(Task actual) => actual.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
}

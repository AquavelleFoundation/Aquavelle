// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Projects;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Maintained cases in the existing CloudSessionTests fixture and actual Product commands.
// Authored UNRUN. Synthetic Gateway/chooser owners establish no server/native/runtime result.
public sealed partial class CloudSessionTests
{
    [Theory]
    [InlineData("project")] [InlineData("task")] [InlineData("observation")]
    [InlineData("open")] [InlineData("media")]
    public async Task ProjectFamilySeventeenthCaptureAfterPrivacyEpochsKeepsDraftAndEntersNoProducer(string kind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var files = new ProjectFiles(_ => throw new InvalidOperationException("Full custody must precede the chooser"));
        using var editor = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "family-full.json")), files);
        await FillProjectFamilyAsync(editor, session, http, 16);
        var scope = editor.ProjectRetentionScope; var head = editor.ProjectCaptureHead;
        var saved = ProjectResult(session, "  retained draft 🪴  ", "saved raw description") with { Notes = "saved notes" };
        RestoreProjectFamily(editor, saved); // Actual draft restore enrolls a fresh session in the SAME family.
        if (kind == "project") editor.Name = "  unsent project 🪴  ";
        if (kind == "task") editor.TaskTitle = "  unsent task 🪴  ";
        if (kind == "observation") { editor.ObservationSubject = "unsubmitted reading"; editor.ObservationValue = "not yet numeric"; }
        if (kind == "media") await ReviewUploadForFixtureAsync(editor, http);
        var before = editor.CaptureDraft().ToJsonString(); var recovery = editor.Recovery;
        var sends = 0; http.Route = (_, _) => { sends++; throw new InvalidOperationException("Full custody must precede HTTP"); };
        var saves = editor.Submissions.Count; var transfers = editor.Transfers.Count;
        await ProjectFamilyCommand(editor, kind, saved.Id);
        Assert.Equal(before, editor.CaptureDraft().ToJsonString()); Assert.Same(recovery, editor.Recovery);
        Assert.Equal(AppText.Get("ui.form.custody.full"), editor.Status);
        Assert.Equal(0, sends); Assert.Equal(0, files.Calls); Assert.Equal(saves, editor.Submissions.Count); Assert.Equal(transfers, editor.Transfers.Count);
        Assert.Same(scope, editor.ProjectRetentionScope); Assert.Equal(16, scope.ChargedCustodyFrames); Assert.Same(head, editor.ProjectCaptureHead);
        editor.Name = "  still editable after refusal  "; Assert.Equal("  still editable after refusal  ", editor.Name);
        editor.ClearPrivateContext(); Assert.Same(scope, editor.ProjectRetentionScope); Assert.Equal(16, scope.ChargedCustodyFrames);
    }

    [Theory]
    [InlineData("success")] [InlineData("fault")] [InlineData("cancel")]
    public async Task ProjectFamilyTaskSettlementWithoutValidatedAcknowledgementAndResetDoNotRefund(string settlement)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); var tasks = new List<Task>(); var calls = 0;
        http.Route = (_, _) => { calls++; return Task.FromResult(ProjectResponse(ProjectResult(session, editor.Name) with { OwnerProfileId = Guid.NewGuid() })); };
        var fault = new IOException("Original busy observer failure"); var cancelled = new OperationCanceledException(new CancellationToken(true));
        PropertyChangingEventHandler observer = (_, args) =>
        {
            if (args.PropertyName != nameof(editor.IsBusy) || editor.IsBusy || settlement == "success") return;
            if (settlement == "cancel") throw cancelled; throw fault;
        };
        editor.PropertyChanging += observer;
        try
        {
            for (var index = 0; index < 16; index++)
            {
                editor.ClearPrivateContext(); editor.NewProject(); editor.Name = "settlement " + index;
                var actual = editor.SaveCommand.ExecuteAsync(null); tasks.Add(actual);
                var error = await Record.ExceptionAsync(() => actual);
                var work = editor.Submissions[index]; Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
                if (settlement == "success") { Assert.Null(error); Assert.True(actual.IsCompletedSuccessfully); Assert.True(work.ReturnObserved); Assert.True(work.ResponseRejected); Assert.Null(work.SavedBaselineAcknowledgement); }
                else if (settlement == "fault") { Assert.Same(fault, error); Assert.True(actual.IsFaulted); Assert.Same(fault, work.FirstFailure); }
                else { Assert.Same(cancelled, error); Assert.True(actual.IsCanceled); Assert.Same(cancelled, work.FirstFailure); }
                Assert.Equal(index + 1, editor.ProjectRetentionScope.ChargedCustodyFrames);
            }
        }
        finally { editor.PropertyChanging -= observer; }
        editor.ClearPrivateContext(); editor.NewProject(); editor.Name = "seventeenth editable draft";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(16, editor.Submissions.Count); Assert.Equal(16, editor.ProjectRetentionScope.ChargedCustodyFrames);
        Assert.Equal(settlement == "success" ? 16 : 0, calls); Assert.Equal("seventeenth editable draft", editor.Name);
        Assert.All(tasks, actual => Assert.Contains(editor.Submissions, work => ReferenceEquals(actual, work.ProducerTask)));
    }

    [Fact]
    public async Task ProjectRealRestoreNullTaskConstructorFailureKeepsOriginalRawPrefixAndSessionAfterClear()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); var sends = 0;
        var malformed = ProjectResult(session) with { Tasks = [null!] };
        RestoreProjectFamily(editor, malformed); // Apply actually adds the null row; no artificial fault hook.
        Assert.Null(Assert.Single(editor.Tasks)); editor.Name = "  constructor raw A 🪴  ";
        var originalSession = editor.Recovery; var scope = editor.ProjectRetentionScope;
        http.Route = (_, _) => { sends++; throw new InvalidOperationException("Constructor A must precede HTTP"); };
        var rawA = await Assert.ThrowsAsync<NullReferenceException>(() => editor.SaveCommand.ExecuteAsync(null));
        var prefix = Assert.IsType<CloudProjectsViewModel.ProjectCapturePrefix>(editor.ProjectCaptureHead);
        Assert.Same(originalSession, prefix.Recovery); Assert.Equal("  constructor raw A 🪴  ", prefix.Values.Name);
        Assert.Equal(prefix.Values, ProjectCurrentValues(editor, originalSession!)); Assert.Same(rawA, prefix.FirstFailure);
        Assert.NotNull(prefix.Admission); Assert.True(prefix.Admission.ReceiverConstructionAttempted);
        Assert.Same(rawA, prefix.Admission.FirstConstructionFailure); Assert.Null(prefix.Work);
        Assert.Empty(editor.Submissions); Assert.Equal(0, sends); Assert.Equal(1, scope.ChargedCustodyFrames);
        editor.ClearPrivateContext(); editor.Name = "later editable raw";
        Assert.NotSame(originalSession, editor.Recovery); Assert.Same(prefix, editor.ProjectCaptureHead);
        Assert.Same(originalSession, prefix.Recovery); Assert.Equal("  constructor raw A 🪴  ", prefix.Values.Name);
        Assert.Same(rawA, prefix.FirstFailure); Assert.Equal("later editable raw", editor.Name); Assert.Equal(1, scope.ChargedCustodyFrames);
    }

    [Theory]
    [InlineData("status")] [InlineData("raw-aba")] [InlineData("actor-aba")] [InlineData("editor")]
    public async Task ProjectCapacityNoticeCannotOverwriteNewerStatusOrRawAndActorAba(string change)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); await FillProjectFamilyAsync(editor, session, http, 16);
        RestoreProjectFamily(editor, ProjectResult(session)); editor.Name = "original unsent raw";
        var before = ProjectStamp(editor.Recovery!); var original = session.CurrentProfile; var called = false; var sends = 0;
        http.Route = (_, _) => { sends++; throw new InvalidOperationException("No HTTP at full capacity"); };
        PropertyChangingEventHandler observer = (_, args) =>
        {
            if (called || args.PropertyName != nameof(editor.Status)) return; called = true;
            if (change == "raw-aba") { editor.Name = "intervening raw"; editor.Name = "original unsent raw"; }
            if (change == "actor-aba") { session.CurrentProfile = session.Profiles.First(profile => !ReferenceEquals(profile, original)); session.CurrentProfile = original; }
            if (change == "editor") { editor.ClearPrivateContext(); editor.Name = "new editor raw"; }
            editor.Status = "newer owner status";
        };
        editor.PropertyChanging += observer;
        try { await editor.SaveCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanging -= observer; }
        Assert.True(called); Assert.Equal("newer owner status", editor.Status); Assert.Equal(0, sends);
        Assert.Equal(change == "editor" ? "new editor raw" : "original unsent raw", editor.Name);
        if (change != "status") Assert.NotSame(before, ProjectStamp(editor.Recovery!));
        Assert.Equal(16, editor.Submissions.Count); Assert.Equal(16, editor.ProjectRetentionScope.ChargedCustodyFrames);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ProjectPendingOriginalTaskAndRawRemainHeldAfterPrivacyClearAndLateReturn(bool failed)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); editor.NewProject(); editor.Name = "original pending raw";
        var originalProfile = session.CurrentProfile; var returned = ProjectResult(session, editor.Name);
        var entered = ProjectSignal(); var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var originalFailure = new HttpRequestException("Original Project response failure after privacy replacement");
        using var response = failed ? null : ProjectResponse(returned);
        http.Route = (_, _) => { entered.TrySetResult(); return reply.Task; };
        var actual = editor.SaveCommand.ExecuteAsync(null); CloudProjectsViewModel.ProjectSubmission? work = null;
        var cleanup = new PresentationCleanup();
        try
        {
            await ProjectWait(entered.Task); work = Assert.Single(editor.Submissions);
            var oldRecovery = work.Recovery; var snapshot = ProjectCurrentValues(editor, oldRecovery);
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask); Assert.False(actual.IsCompleted);
            editor.ClearPrivateContext(); session.CurrentProfile = session.Profiles.First(profile => !ReferenceEquals(profile, originalProfile));
            editor.NewProject(); editor.Name = "new actor private draft"; editor.Status = "new actor status";
            Assert.False(oldRecovery.TryGetOwnedInputStamp(out _)); Assert.Same(work, editor.ProjectCaptureHead!.Work);
            AssertProjectCapturedValues(editor, work);
            Assert.Equal("original pending raw", snapshot.Name);
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
            Assert.Equal(1, editor.ProjectRetentionScope.ChargedCustodyFrames); Assert.Null(editor.ClosedSnapshotFailure);
            if (failed) reply.TrySetException(originalFailure); else reply.TrySetResult(response!);
            await actual;
            Assert.False(oldRecovery.TryGetOwnedInputStamp(out _)); Assert.Equal(!failed, work.ReturnObserved);
            if (failed)
            {
                Assert.Same(originalFailure, work.FirstFailure); Assert.Same(originalFailure, work.Action.FirstFailure);
                Assert.Null(work.ReturnedValue); Assert.Null(work.SavedBaselineAcknowledgement);
            }
            else
            {
                Assert.Same(await work.SendTask!, work.ReturnedValue); Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue);
                Assert.NotNull(work.FirstFailure); Assert.Null(work.SavedBaselineAcknowledgement); // Original actor fence prevents old publication.
            }
            Assert.Equal("new actor private draft", editor.Name); Assert.Equal("new actor status", editor.Status); Assert.False(editor.HasSavedProject);
        }
        catch (Exception error) { cleanup = new PresentationCleanup(error); }
        finally
        {
            if (failed) reply.TrySetException(originalFailure); else reply.TrySetResult(response!);
            try { await reply.Task; }
            catch (Exception error) when (failed && ReferenceEquals(error, originalFailure)) { }
            catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            try { await actual; }
            catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.ThrowIfFailed();
        }
        Assert.NotNull(work);
        await FillProjectFamilyAsync(editor, session, http, 15);
        editor.ClearPrivateContext(); editor.NewProject(); editor.Name = "full family draft";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(16, editor.Submissions.Count); Assert.Equal(16, editor.ProjectRetentionScope.ChargedCustodyFrames);
        Assert.Contains(editor.Submissions, retained => ReferenceEquals(retained, work)); Assert.Equal("original pending raw", work.Values.Name);
        Assert.Same(actual, work.Action.ActualFullTask); Assert.Equal("full family draft", editor.Name);
        Assert.False(work.Recovery.TryGetOwnedInputStamp(out _)); Assert.False(work.Action.IsExplicitlyRetired);
    }

    [Fact]
    public async Task ProjectFamilyAllFiveCaptureKindsShareTheSamePublicScopeAcrossRestoreAndPrivacyEpochs()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var files = new ProjectFiles(_ => Task.FromResult<Aquavelle.Application.Interfaces.Platform.ChosenAttachment?>(null));
        using var editor = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "family-kinds.json")), files);
        var scope = editor.ProjectRetentionScope;
        foreach (var kind in new[] { "project", "task", "observation", "open", "media" })
        {
            editor.ClearPrivateContext(); var project = ProjectResult(session); RestoreProjectFamily(editor, project);
            if (kind == "task") editor.TaskTitle = "new task";
            if (kind == "observation") { editor.ObservationSubject = "reading"; editor.ObservationValue = "1"; }
            if (kind == "media") await ReviewUploadForFixtureAsync(editor, http);
            http.Route = (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("Original entered request failure"));
            var count = scope.ChargedCustodyFrames; var readerCheckedAtEntry = false;
            PropertyChangingEventHandler opening = (_, args) =>
            {
                if (args.PropertyName != nameof(editor.IsBusy) || editor.IsBusy) return;
                readerCheckedAtEntry = true; AssertProjectCapturedValues(editor, editor.ProjectCaptureHead!.Work!);
            };
            editor.PropertyChanging += opening;
            try { await ProjectFamilyCommand(editor, kind, project.Id); }
            finally { editor.PropertyChanging -= opening; }
            Assert.True(readerCheckedAtEntry);
            Assert.Same(scope, editor.ProjectRetentionScope); Assert.Equal(count + 1, scope.ChargedCustodyFrames);
            var prefix = editor.ProjectCaptureHead!; Assert.NotNull(prefix.Work); Assert.Same(prefix.Values, prefix.Work.Values);
            Assert.Same(prefix.Values, prefix.Work.Values); Assert.Same(prefix.InputStamp, prefix.Work.InputStamp);
            AssertProjectCapturedValues(editor, prefix.Work);
            Assert.Same(prefix.Work.ProducerTask, prefix.Work.Action.ActualFullTask);
        }
        Assert.Equal(3, editor.Submissions.Count); Assert.Equal(2, editor.Transfers.Count); Assert.Equal(1, files.Calls);
        editor.ClearPrivateContext(); Assert.Equal(5, scope.ChargedCustodyFrames);
    }

    private static Task ProjectFamilyCommand(CloudProjectsViewModel editor, string kind, Guid project) => kind switch
    {
        "project" => editor.SaveCommand.ExecuteAsync(null), "task" => editor.SaveTaskCommand.ExecuteAsync(null),
        "observation" => editor.AddObservationCommand.ExecuteAsync(null), "open" => editor.OpenProjectAsync(project),
        "media" => editor.AttachMediaCommand.ExecuteAsync(null), _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static async Task FillProjectFamilyAsync(CloudProjectsViewModel editor, CloudSessionViewModel session, Gateway http, int count)
    {
        http.Route = (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("Original retained request failure"));
        for (var index = 0; index < count; index++)
        {
            editor.ClearPrivateContext(); session.CurrentProfile = session.Profiles[index % session.Profiles.Count];
            editor.NewProject(); editor.Name = "held raw " + index; await editor.SaveCommand.ExecuteAsync(null);
            var work = editor.Submissions.Last(); Assert.NotNull(work.ProducerTask); Assert.NotNull(work.SendTask); Assert.NotNull(work.FirstFailure);
        }
    }

    private static void RestoreProjectFamily(CloudProjectsViewModel editor, ProjectDto project) => editor.RestoreDraft(new JsonObject
    {
        ["version"] = 1, ["id"] = project.Id.ToString(), ["revision"] = project.Revision, ["isEditing"] = true,
        ["saved"] = new JsonArray(project.Name, project.Description, project.Notes, project.Plan, project.Language).ToJsonString(),
        ["name"] = project.Name, ["description"] = project.Description, ["notes"] = project.Notes, ["plan"] = project.Plan, ["language"] = project.Language,
        ["project"] = JsonSerializer.SerializeToNode(project, DraftJsonContext.Default.ProjectDto)
    });
}

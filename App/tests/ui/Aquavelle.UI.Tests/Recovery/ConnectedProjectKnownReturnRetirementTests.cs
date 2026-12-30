// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net.Http.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Projects;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;

namespace Aquavelle.UI.Tests.Features.Connected;

// Existing fixture and actual generated commands. Authored UNRUN; synthetic replies prove no server state.
public sealed partial class CloudSessionTests
{
    // R1209/R1210 maintained source cases. No native, Server commit or physical-erasure claim; all UNRUN.
    [Theory]
    [InlineData("account")] [InlineData("profile")]
    public async Task OwnedProjectActorOnlyAbaSeparatesAcknowledgedHistoryWithoutClearingItsLiveEditor(string actor)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var account = session.Account!; var profile = session.CurrentProfile!;
        using var editor = ProjectEditor(session); editor.NewProject(); var id = Guid.NewGuid(); long revision = 0; var sends = 0;
        http.Route = (request, _) => ProjectWrite(request) ? Reply(request) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            sends++; var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProjectInput))!;
            Assert.Equal(revision == 0 ? (long?)null : revision, input.ExpectedRevision); revision++;
            return ProjectResponse(ProjectResult(session, input.Name, input.Description) with { Id = id, Revision = revision });
        }
        for (var index = 0; index < 3; index++) { editor.Name = "actual " + index; await editor.SaveCommand.ExecuteAsync(null); }
        var previous = editor.Recovery!; var before = editor.CaptureDraft().ToJsonString(); var values = ProjectCurrentValues(editor, previous);
        var scope = editor.ProjectRetentionScope; var charge = scope.ChargedCustodyFrames; var held = editor.Submissions.ToArray();
        Assert.Equal(1, scope.AcknowledgedHistoryCount); ReadProjectCurrent(editor, previous, current => Assert.Single(current.ImmutablePayload.Submissions));
        if (actor == "account") { session.Account = account with { AccountId = Guid.NewGuid() }; session.Account = account; }
        else { session.CurrentProfile = profile with { Id = Guid.NewGuid() }; session.CurrentProfile = profile; }
        Assert.Equal(before, editor.CaptureDraft().ToJsonString()); Assert.NotSame(previous, editor.Recovery);
        Assert.False(previous.TryGetOwnedInputStamp(out _)); Assert.Same(scope, editor.ProjectRetentionScope);
        Assert.Equal(charge, scope.ChargedCustodyFrames); Assert.Equal(1, scope.AcknowledgedHistoryCount);
        Assert.Equal(values.EditorVersion, ProjectCurrentValues(editor, editor.Recovery!).EditorVersion);
        ReadProjectCurrent(editor, editor.Recovery!, current => Assert.Empty(current.ImmutablePayload.Submissions));
        Assert.All(held, work => { Assert.Contains(editor.Submissions, row => ReferenceEquals(row, work)); AssertProjectCapturedValues(editor, work); });
        Assert.Equal(3, sends);
    }

    [Fact]
    public async Task OwnedProjectPendingSaveKeepsItsOriginalCultureAndAuthorityAcrossTaskFrameAndLocaleChanges()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var locale = new AppLocaleService(Path.Combine(_directory, "owned-project-kind-specific-locale.json"));
        using var editor = new CloudProjectsViewModel(session, locale, new NoFiles()); editor.NewProject(); editor.Name = "original pending project";
        var recovery = editor.Recovery!; var entered = ProjectSignal(); var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route = (request, _) => { if (!ProjectWrite(request)) return null; entered.TrySetResult(); return reply.Task; };
        var actual = editor.SaveCommand.ExecuteAsync(null); using var response = ProjectResponse(ProjectResult(session, "original pending project"));
        try
        {
            await ProjectWait(entered.Task); var work = Assert.Single(editor.Submissions); var originalCulture = work.OriginalCulture;
            var cultureName = work.Values.FormattingCulture; var editorVersion = work.Values.EditorVersion;
            editor.NewTaskCommand.Execute(null);
            await locale.SaveAsync(new Aquavelle.UI.Localization.LocalePreferences(FormattingCulture: "fr-FR"), TestContext.Current.CancellationToken);
            Assert.Same(recovery, editor.Recovery); Assert.Equal(editorVersion, ProjectCurrentValues(editor, recovery).EditorVersion);
            Assert.Same(originalCulture, work.OriginalCulture); Assert.Equal(cultureName, work.OriginalCulture.Name);
            Assert.Equal("fr-FR", ProjectCurrentValues(editor, recovery).FormattingCulture); AssertProjectCapturedValues(editor, work);
            reply.TrySetResult(response); await actual;
            Assert.Same(await work.SendTask!, work.ReturnedValue); Assert.Same(work.ReturnedValue, work.SavedBaselineAcknowledgement);
            Assert.Null(work.FirstFailure); Assert.Equal("original pending project", editor.Name); Assert.False(editor.IsBusy);
            Assert.Same(recovery, editor.Recovery); Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.CommandTask);
        }
        finally { reply.TrySetResult(response); await actual; }
    }

    [Theory]
    [InlineData("account")] [InlineData("profile")]
    public async Task OwnedProjectActorChangeWithFailedRawCopyNeverAdmitsThePreviousDomainValues(string actor)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var account = session.Account!; var profile = session.CurrentProfile!;
        using var editor = ProjectEditor(session); editor.NewProject(); var id = Guid.NewGuid(); long revision = 0;
        http.Route = (request, _) => ProjectWrite(request) ? Reply(request) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProjectInput))!; revision++;
            return ProjectResponse(ProjectResult(session, input.Name, input.Description) with { Id = id, Revision = revision });
        }
        for (var index = 0; index < 3; index++) { editor.Name = "known " + index; await editor.SaveCommand.ExecuteAsync(null); }
        var original = new HttpRequestException("Original unknown project save");
        http.Route = (_, _) => Task.FromException<HttpResponseMessage>(original); editor.Name = "unknown original";
        await editor.SaveCommand.ExecuteAsync(null); var unknown = editor.Submissions.Last(); var old = editor.Recovery!;
        Assert.Same(original, unknown.FirstFailure); var head = editor.ProjectCaptureHead; var scope = editor.ProjectRetentionScope; var charge = scope.ChargedCustodyFrames;
        var invalid = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1); editor.Name = invalid;
        if (actor == "account") { session.Account = account with { AccountId = Guid.NewGuid() }; session.Account = account; }
        else { session.CurrentProfile = profile with { Id = Guid.NewGuid() }; session.CurrentProfile = profile; }
        Assert.IsType<ArgumentException>(editor.CaptureFailure); Assert.Same(old, editor.Recovery);
        var sends = 0; http.Route = (_, _) => { sends++; throw new InvalidOperationException("No accepted fallback is allowed"); };
        await Assert.ThrowsAsync<ArgumentException>(() => editor.SaveCommand.ExecuteAsync(null));
        Assert.Equal(0, sends); Assert.Same(old, editor.Recovery); Assert.Same(head, editor.ProjectCaptureHead);
        Assert.Equal(charge, scope.ChargedCustodyFrames); Assert.Same(original, unknown.FirstFailure); Assert.False(unknown.Action.IsExplicitlyRetired);
        editor.Name = "valid new actor raw"; Assert.NotSame(old, editor.Recovery); Assert.False(old.TryGetOwnedInputStamp(out _));
        Assert.Equal("valid new actor raw", ProjectCurrentValues(editor, editor.Recovery!).Name);
        ReadProjectCurrent(editor, editor.Recovery!, current => Assert.Empty(current.ImmutablePayload.Submissions));
        AssertProjectCapturedValues(editor, unknown); Assert.Same(original, unknown.FirstFailure); Assert.Equal(charge, scope.ChargedCustodyFrames);
    }

    [Theory]
    [InlineData("account")] [InlineData("profile")]
    public async Task ExhaustedProjectActorCounterJoinsItsActualPendingReturnWithoutAdoptingTheStaleBaseline(string actor)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var account = session.Account!; var profile = session.CurrentProfile!;
        using var editor = ProjectEditor(session); editor.NewProject();
        typeof(CloudProjectsViewModel).GetField("_actorVersion", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(editor, long.MaxValue); // Test-only before actual admission; no product counter reset.
        editor.Name = "original at actor maximum"; var baseline = editor.CaptureDraft(); var recovery = editor.Recovery!;
        var entered = ProjectSignal(); var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var sends = 0;
        http.Route = (request, _) => { if (!ProjectWrite(request)) return null; sends++; entered.TrySetResult(); return reply.Task; };
        using var response = ProjectResponse(ProjectResult(session, "returned stale project")); var actual = editor.SaveCommand.ExecuteAsync(null);
        try
        {
            await ProjectWait(entered.Task); var work = Assert.Single(editor.Submissions); Assert.Equal(long.MaxValue, work.ActorVersion);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.SendTask is not null, actual);
            AssertProjectCapturedValues(editor, work); Assert.Same(actual, work.ProducerTask); Assert.False(work.SendTask!.IsCompleted);
            if (actor == "account") { session.Account = account with { AccountId = Guid.NewGuid() }; session.Account = account; }
            else { session.CurrentProfile = profile with { Id = Guid.NewGuid() }; session.CurrentProfile = profile; }
            Assert.Same(recovery, editor.Recovery); Assert.NotNull(editor.CaptureFailure); Assert.False(work.OriginalToken.IsCancellationRequested);
            Assert.Same(account, session.Account); Assert.Same(profile, session.CurrentProfile); Assert.Equal(work.Values.ContextVersion, session.ContextVersion);
            editor.Name = "later raw survives"; editor.Status = "newer actor notice";
            reply.TrySetResult(response); await actual; var received = await work.SendTask;
            Assert.True(work.ReturnObserved); Assert.Same(received, work.ReturnedValue); Assert.Same(received, work.Action.ActualReturnedValue);
            Assert.True(work.SendTask.IsCompletedSuccessfully); Assert.Null(work.RequiredSendFailure); Assert.Null(work.SavedBaselineAcknowledgement);
            Assert.IsType<InvalidOperationException>(work.FirstFailure); Assert.False(work.ResponseRejected); Assert.Null(work.BookkeepingFailure);
            var current = editor.CaptureDraft(); Assert.Equal(baseline["id"]?.ToJsonString(), current["id"]?.ToJsonString());
            Assert.Equal(baseline["revision"]?.ToJsonString(), current["revision"]?.ToJsonString()); Assert.Equal(baseline["saved"]!.GetValue<string>(), current["saved"]!.GetValue<string>());
            Assert.Equal(baseline["project"]?.ToJsonString(), current["project"]?.ToJsonString());
            Assert.Equal("later raw survives", editor.Name); Assert.Equal("newer actor notice", editor.Status); Assert.False(editor.IsBusy);
            Assert.Equal(1, sends); Assert.Equal(1, editor.ProjectRetentionScope.ChargedCustodyFrames); Assert.False(work.Action.IsExplicitlyRetired);
        }
        finally { reply.TrySetResult(response); await actual; }
    }

    [Fact]
    public async Task CleanProjectPostPutUsesValidatedBaselineAndOriginalFullSendReturnsToRetireOnlyUnborrowedPredecessors()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); editor.NewProject();
        var id = Guid.NewGuid(); var revision = 0L; var methods = new List<HttpMethod>();
        http.Route = (request, _) => ProjectWrite(request) ? ReturnProject(request) : null;
        async Task<HttpResponseMessage> ReturnProject(HttpRequestMessage request)
        {
            methods.Add(request.Method);
            var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProjectInput))!;
            Assert.Equal(revision == 0 ? (long?)null : revision, input.ExpectedRevision);
            revision++;
            return ProjectResponse(ProjectResult(session, input.Name, input.Description) with { Id = id, Revision = revision });
        }
        CloudProjectsViewModel.ProjectSubmission? first = null; Task? firstFull = null;
        for (var index = 0; index < 20; index++)
        {
            editor.Name = "actual project " + index;
            var actual = editor.SaveCommand.ExecuteAsync(null); await actual;
            var work = editor.Submissions.Last();
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.CommandTask);
            Assert.Same(work.ReturnedValue, work.SavedBaselineAcknowledgement);
            Assert.Same(await work.SendTask!, work.ReturnedValue); Assert.Null(work.FirstFailure);
            if (index == 0) { first = work; firstFull = actual; }
            Assert.Equal(Math.Min(index + 1, 2), editor.Submissions.Count);
            Assert.Equal(Math.Min(index + 1, 2), editor.ProjectRetentionScope.ChargedCustodyFrames);
            Assert.Equal("actual project " + index, editor.Name);
        }
        Assert.NotNull(first); Assert.NotNull(firstFull); Assert.True(firstFull.IsCompletedSuccessfully);
        Assert.True(first.Action.IsExplicitlyRetired); Assert.DoesNotContain(editor.Submissions, item => ReferenceEquals(item, first));
        Assert.Equal(HttpMethod.Post, methods[0]); Assert.All(methods.Skip(1), method => Assert.Equal(HttpMethod.Put, method));
        ReadProjectCurrent(editor, editor.Recovery!, snapshot =>
        {
            var history = Assert.Single(snapshot.ImmutablePayload.Submissions);
            Assert.Equal(FormSubmissionDescription.Returned, history.Description);
            Assert.Equal("actual project 17", history.ImmutableInput.Name);
        });
        Assert.Equal(1, editor.ProjectRetentionScope.AcknowledgedHistoryCount); // Other two remain actual borrowed/live owners.
    }

    [Fact]
    public async Task CleanProjectRetirementRetainsExactUnknownAttemptAcrossFreshPrivacyEditors()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); editor.NewProject(); editor.Name = "unknown original";
        var original = new HttpRequestException("Actual original send failure");
        http.Route = (_, _) => Task.FromException<HttpResponseMessage>(original);
        await editor.SaveCommand.ExecuteAsync(null);
        var unknown = Assert.Single(editor.Submissions); var oldRecovery = unknown.Recovery;
        Assert.Same(original, unknown.FirstFailure); Assert.Null(unknown.SavedBaselineAcknowledgement);
        for (var index = 0; index < 20; index++)
        {
            editor.ClearPrivateContext(); Assert.False(unknown.Action.IsExplicitlyRetired);
            editor.NewProject(); editor.Name = "later explicit " + index;
            http.Route = (_, _) => Task.FromResult(ProjectResponse(ProjectResult(session, editor.Name)));
            await editor.SaveCommand.ExecuteAsync(null);
            Assert.Contains(editor.Submissions, item => ReferenceEquals(item, unknown));
            Assert.Equal(index == 0 ? 2 : 3, editor.ProjectRetentionScope.ChargedCustodyFrames);
            Assert.Same(original, unknown.FirstFailure); Assert.NotSame(oldRecovery, editor.Recovery);
        }
        Assert.False(unknown.Action.IsExplicitlyRetired); Assert.Equal("unknown original", unknown.Values.Name);
        Assert.Same(unknown, editor.ProjectCaptureHead!.Previous!.Previous!.Work);
        Assert.Null(editor.ProjectCaptureHead.Previous.Previous.Previous);
        // Per-closed-session history/raw disposition is deliberately not claimed by this slice.
    }

    [Theory]
    [InlineData("wrong-profile")] [InlineData("presentation-after-baseline")]
    public async Task ReturnedOrAcknowledgedProjectWithOriginalFailureStaysHeld(string failure)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); editor.NewProject(); editor.Name = "original returned project";
        var returned = ProjectResult(session, editor.Name);
        if (failure == "wrong-profile") returned = returned with { OwnerProfileId = Guid.NewGuid() };
        http.Route = (_, _) => Task.FromResult(ProjectResponse(returned));
        var original = new IOException("Actual borrowed Selected publication failure");
        PropertyChangingEventHandler observer = (_, args) =>
        { if (failure == "presentation-after-baseline" && args.PropertyName == nameof(editor.Selected)) throw original; };
        editor.PropertyChanging += observer;
        try { await editor.SaveCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanging -= observer; }
        var held = Assert.Single(editor.Submissions); Assert.True(held.ReturnObserved); Assert.NotNull(held.FirstFailure);
        if (failure == "wrong-profile") { Assert.Null(held.SavedBaselineAcknowledgement); Assert.True(held.ResponseRejected); }
        else { Assert.Same(held.ReturnedValue, held.SavedBaselineAcknowledgement); Assert.Same(original, held.FirstFailure); }
        editor.ClearPrivateContext(); editor.NewProject(); editor.Name = "new explicit project";
        http.Route = (_, _) => Task.FromResult(ProjectResponse(ProjectResult(session, editor.Name)));
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains(editor.Submissions, item => ReferenceEquals(item, held)); Assert.False(held.Action.IsExplicitlyRetired);
        Assert.Equal(2, editor.ProjectRetentionScope.ChargedCustodyFrames);
    }

    [Fact]
    public async Task CurrentReturnedProjectRowsAreRealBorrowsUntilTheirOriginalViewDropsThem()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session);
        http.Route = (_, _) => Task.FromResult(ProjectResponse(ProjectResult(session, editor.Name)));
        for (var index = 0; index < 3; index++)
        { editor.NewProject(); editor.Name = "distinct project " + index; await editor.SaveCommand.ExecuteAsync(null); }
        var first = editor.Submissions[0]; Assert.Equal(3, editor.Projects.Count);
        Assert.False(first.Action.IsExplicitlyRetired); Assert.Equal(3, editor.ProjectRetentionScope.ChargedCustodyFrames);
        Assert.True(editor.Projects.Remove(first.ReturnedValue!)); // Same ordinary view collection that Refresh/Clear own.
        editor.NewProject(); editor.Name = "later project"; await editor.SaveCommand.ExecuteAsync(null);
        Assert.True(first.Action.IsExplicitlyRetired); Assert.Equal(3, editor.ProjectRetentionScope.ChargedCustodyFrames);
        Assert.Equal("later project", editor.Name); Assert.Equal(3, editor.Projects.Count);
    }

    [Fact]
    public async Task ActualSelectedTaskKeepsItsReturnedParentBorrowAcrossProjectPutsUntilNewTaskResetAndLaterSave()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); editor.NewProject();
        var id = Guid.NewGuid(); var taskId = Guid.NewGuid(); var revision = 0L;
        http.Route = (request, _) => ProjectWrite(request) ? Reply(request) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProjectInput))!;
            Assert.Equal(revision == 0 ? (long?)null : revision, input.ExpectedRevision); revision++;
            return ProjectResponse(ProjectResult(session, input.Name) with
            { Id = id, Revision = revision, Tasks = [new(taskId, "Returned task " + revision, false)] });
        }
        editor.Name = "first project"; await editor.SaveCommand.ExecuteAsync(null);
        var first = Assert.Single(editor.Submissions); var selected = Assert.Single(editor.Tasks);
        editor.SelectedTask = selected; editor.EditTaskCommand.Execute(null); Assert.False(editor.HasDraft);
        for (var index = 0; index < 2; index++)
        {
            editor.Name = "later project " + index; await editor.SaveCommand.ExecuteAsync(null);
            Assert.Same(selected, editor.SelectedTask); Assert.NotSame(selected, Assert.Single(editor.Tasks));
        }
        Assert.False(first.Action.IsExplicitlyRetired); Assert.Equal(3, editor.ProjectRetentionScope.ChargedCustodyFrames);
        editor.NewTaskCommand.Execute(null); Assert.Null(editor.SelectedTask); Assert.Equal("", editor.TaskTitle);
        Assert.False(first.Action.IsExplicitlyRetired); // The actual reset ends a borrow; it does not itself retire.
        editor.Name = "after task reset"; await editor.SaveCommand.ExecuteAsync(null);
        Assert.True(first.Action.IsExplicitlyRetired); Assert.Equal(2, editor.ProjectRetentionScope.ChargedCustodyFrames);
        Assert.Equal("after task reset", editor.Name);
    }

    [Fact]
    public async Task PendingFullSaveAndItsNewerRawStayHeldUntilOriginalReturnAndLaterExplicitSubmission()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); editor.NewProject(); editor.Name = "submitted original";
        var started = ProjectSignal(); var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route = (_, _) => { started.TrySetResult(); return reply.Task; };
        var actual = editor.SaveCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var pending = Assert.Single(editor.Submissions);
            await WaitUntilAssignedAsync(() => pending.ProducerTask is not null && pending.Action.ActualFullTask is not null && pending.SendTask is not null, actual);
            editor.Name = "newer unsent raw";
            await editor.OpenProjectAsync(Guid.NewGuid()); Assert.Single(editor.Submissions);
            Assert.Same(actual, editor.SaveCommand.ExecutionTask); Assert.Same(actual, pending.ProducerTask);
            Assert.Same(actual, pending.Action.ActualFullTask); Assert.NotNull(pending.SendTask);
            Assert.Same(pending, editor.ProjectCaptureHead!.Work); Assert.NotNull(editor.ProjectCaptureHead.Admission);
            Assert.False(pending.Action.IsExplicitlyRetired); Assert.Equal(1, editor.ProjectRetentionScope.ChargedCustodyFrames);
        }
        finally { reply.TrySetResult(ProjectResponse(ProjectResult(session, "submitted original"))); await actual; }
        var completed = Assert.Single(editor.Submissions); Assert.Equal("newer unsent raw", editor.Name);
        Assert.Same(completed.ReturnedValue, completed.SavedBaselineAcknowledgement); Assert.False(completed.Action.IsExplicitlyRetired);
        editor.ClearPrivateContext(); Assert.False(completed.Action.IsExplicitlyRetired); // Clear itself is not retirement.
        editor.NewProject(); editor.Name = "later deliberate submit";
        http.Route = (_, _) => Task.FromResult(ProjectResponse(ProjectResult(session, editor.Name)));
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.False(completed.Action.IsExplicitlyRetired); // Previous generated command Task was still current during entry.
        Assert.Equal(2, editor.ProjectRetentionScope.ChargedCustodyFrames);
        editor.ClearPrivateContext(); editor.NewProject(); editor.Name = "next deliberate submit";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.True(completed.Action.IsExplicitlyRetired); Assert.Equal(2, editor.ProjectRetentionScope.ChargedCustodyFrames);
        Assert.Equal("next deliberate submit", editor.Name);
    }
}

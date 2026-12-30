// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Projects;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Features.Connected;

namespace Aquavelle.UI.Tests.Features.Connected;

// Existing actual command/Gateway/selected-file seams. Authored source cases are UNRUN;
// a fake gateway response demonstrates neither a remote commit nor actual permissions.
public sealed partial class CloudSessionTests
{
    [Theory]
    [InlineData("open", "id")]
    [InlineData("open", "owner")]
    [InlineData("open", "zero-revision")]
    [InlineData("project", "id")]
    [InlineData("project", "owner")]
    [InlineData("project", "cas-revision")]
    [InlineData("project", "duplicate-child")]
    [InlineData("project", "empty-child")]
    [InlineData("project", "missing-arrays")]
    [InlineData("task", "id")]
    [InlineData("task", "child")]
    [InlineData("observation", "id")]
    [InlineData("observation", "stale-revision")]
    [InlineData("media", "id")]
    [InlineData("media", "child")]
    public async Task ProjectReturnedMismatchKeepsOriginalBaselineRawAndLiteralActualResponse(string operation, string mismatch)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var stream = new ProjectReadStream(); var chosen = new ChosenAttachment("photo.png", "image/png", stream);
        var files = new ProjectFiles(_ => Task.FromResult<ChosenAttachment?>(chosen));
        using var editor = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, Guid.NewGuid()+".json")), files);
        var savedTask = new ProjectTaskDto(Guid.NewGuid(), "saved task", false);
        var project = ProjectResult(session) with { Revision = 7, Tasks = [savedTask] }; await ProjectOpen(editor, http, project);
        var media = new MediaDto { Id = Guid.NewGuid(), Revision = 1, FileName = "photo.png" };
        if (operation == "open") { editor.SelectedTask = savedTask; editor.EditTaskCommand.Execute(null); Assert.False(editor.HasDraft); }
        if (operation == "project") editor.Name = "current unsent project text";
        if (operation == "task") { editor.SelectedTask = savedTask; editor.EditTaskCommand.Execute(null); editor.TaskTitle = "current unsent task"; }
        if (operation == "observation") { editor.ObservationSubject = "current measurement"; editor.ObservationValue = "1"; }
        if (operation == "media") await ReviewUploadForFixtureAsync(editor, http);
        var before = editor.CaptureDraft().ToJsonString(); var returned = project with { Revision = 8,
            Tasks = [savedTask with { Title = "current unsent task" }], Media = operation == "media" ? [media with { Revision = 2 }] : [] };
        returned = mismatch switch
        {
            "id" => returned with { Id = Guid.NewGuid() },
            "owner" => returned with { OwnerProfileId = Guid.NewGuid() },
            "zero-revision" => returned with { Revision = 0 },
            "cas-revision" => returned with { Revision = 9 },
            "stale-revision" => returned with { Revision = 7 },
            "child" => operation == "media" ? returned with { Media = [] } : returned with { Tasks = [] },
            "duplicate-child" => returned with { Tasks = [savedTask, savedTask] },
            "empty-child" => returned with { Tasks = [savedTask with { Id = Guid.Empty }] },
            "missing-arrays" => returned with { Observations = null! },
            _ => throw new InvalidOperationException()
        };
        var requests = new List<string>();
        http.Route = (request, _) =>
        {
            if (ProjectUpload(request)) return Task.FromResult(ProjectMediaResponse(media));
            if (ProjectWrite(request) || operation == "open" && request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith(project.Id.ToString("D"), StringComparison.Ordinal))
            { requests.Add(request.RequestUri!.AbsolutePath); return Task.FromResult(ProjectResponse(returned)); }
            return null;
        };
        var original = operation switch
        {
            "open" => editor.OpenProjectAsync(project.Id), "project" => editor.SaveCommand.ExecuteAsync(null),
            "task" => editor.SaveTaskCommand.ExecuteAsync(null), "observation" => editor.AddObservationCommand.ExecuteAsync(null),
            "media" => editor.AttachMediaCommand.ExecuteAsync(null), _ => throw new InvalidOperationException()
        };
        await original;
        var work = operation is "open" or "media" ? editor.Transfers[^1] : editor.Submissions[^1];
        Assert.True(work.ReturnObserved); Assert.Same(original, work.ProducerTask); Assert.True(work.ResponseRejected);
        Assert.Same(work.ResponseIdentityFailure, work.FirstFailure); Assert.IsType<InvalidDataException>(work.FirstFailure);
        Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue);
        Assert.Same(operation == "open" ? await work.GetTask! : await work.SendTask!, work.ReturnedValue);
        Assert.Equal(returned.Id, work.ReturnedValue!.Id); Assert.Equal(returned.OwnerProfileId, work.ReturnedValue.OwnerProfileId);
        Assert.Equal(before, editor.CaptureDraft().ToJsonString()); Assert.Equal(project.Id, editor.Selected!.Id); Assert.Equal(7, editor.Selected.Revision);
        Assert.Equal(AppText.Get("ui.project.response.identity.mismatch"), editor.Status); Assert.Single(requests);
        if (operation == "media") { Assert.True(work.UploadReturnObserved); Assert.Same(chosen, work.ChosenFile); Assert.Equal(1, stream.Closes); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewProjectEmptyIdOrDifferentSelectedProfileIsNotAdopted(bool foreignOwner)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); editor.NewProject(); editor.Name = "current new project"; var before = editor.CaptureDraft().ToJsonString();
        var returned = ProjectResult(session) with { Id = foreignOwner ? Guid.NewGuid() : Guid.Empty,
            OwnerProfileId = foreignOwner ? Guid.NewGuid() : session.CurrentProfile!.Id };
        var sends = 0; http.Route = (request, _) => { if (!ProjectWrite(request)) return null; sends++; return Task.FromResult(ProjectResponse(returned)); };
        await editor.SaveCommand.ExecuteAsync(null); var work = Assert.Single(editor.Submissions);
        Assert.True(work.ReturnObserved); Assert.True(work.ResponseRejected); Assert.Same(await work.SendTask!, work.ReturnedValue);
        Assert.Null(editor.CaptureDraft()["id"]); Assert.Equal(before, editor.CaptureDraft().ToJsonString());
        Assert.Equal("current new project", editor.Name); Assert.Null(editor.Selected); Assert.Equal(1, sends);
        Assert.Equal(AppText.Get("ui.project.response.identity.mismatch"), editor.Status);
    }

    [Theory]
    [InlineData("task")]
    [InlineData("observation")]
    [InlineData("media")]
    public async Task UnversionedAppendsAcceptActualLaterParentRevisionWithoutPretendingToBeCAS(string kind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var stream = new ProjectReadStream(); var files = new ProjectFiles(_ => Task.FromResult<ChosenAttachment?>(new("photo.png", "image/png", stream)));
        using var editor = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, Guid.NewGuid()+".json")), files);
        var project = ProjectResult(session) with { Revision = 7 }; await ProjectOpen(editor, http, project);
        var task = new ProjectTaskDto(Guid.NewGuid(), "new independent task", false); var media = new MediaDto { Id = Guid.NewGuid(), Revision = 1 };
        if (kind == "task") editor.TaskTitle = task.Title;
        if (kind == "observation") editor.ObservationSubject = "independent observation";
        if (kind == "media") await ReviewUploadForFixtureAsync(editor, http);
        var returned = project with { Revision = 12, Tasks = kind == "task" ? [task] : [],
            Observations = kind == "observation" ? [new(Guid.NewGuid(), "independent observation", null, "", "", DateTimeOffset.UtcNow)] : [],
            Media = kind == "media" ? [media with { Revision = 2 }] : [] };
        http.Route = (request, _) => ProjectUpload(request) ? Task.FromResult(ProjectMediaResponse(media))
            : ProjectWrite(request) ? Task.FromResult(ProjectResponse(returned)) : null;
        await (kind == "task" ? editor.SaveTaskCommand.ExecuteAsync(null) : kind == "observation"
            ? editor.AddObservationCommand.ExecuteAsync(null) : editor.AttachMediaCommand.ExecuteAsync(null));
        var work = kind == "media" ? editor.Transfers[^1] : editor.Submissions[^1];
        Assert.True(work.ReturnObserved); Assert.False(work.ResponseRejected); Assert.Null(work.FirstFailure);
        Assert.Equal(project.Id, editor.Selected!.Id); Assert.Equal(12, editor.Selected.Revision);
    }

    [Fact]
    public async Task OpenUsesOriginalRequestedTargetRatherThanPreviousProjectOrPreviousRevision()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); var previous = ProjectResult(session) with { Revision = 7 }; await ProjectOpen(editor, http, previous);
        var requested = ProjectResult(session) with { Revision = 3 }; await ProjectOpen(editor, http, requested);
        var work = editor.Transfers[^1]; Assert.Equal(previous.Id, work.Values.ProjectId); Assert.Equal(requested.Id, work.TargetProjectId);
        Assert.True(work.ReturnObserved); Assert.False(work.ResponseRejected); Assert.Null(work.FirstFailure);
        Assert.Equal(requested.Id, editor.Selected!.Id); Assert.Equal(3, editor.Selected.Revision);
    }

    [Fact]
    public async Task SelectedMemberProfileIsAcceptedWithoutComparingItsOwnerProfileIdToTheUserAccountId()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        session.CurrentProfile = session.CurrentProfile! with { Kind = "team", Role = "editor" };
        using var editor = ProjectEditor(session); var project = ProjectResult(session) with { Revision = 7 }; await ProjectOpen(editor, http, project);
        editor.Name = "member's explicit edit"; var returned = project with { Name = editor.Name, Revision = 8 };
        http.Route = (request, _) => ProjectWrite(request) ? Task.FromResult(ProjectResponse(returned)) : null;
        await editor.SaveCommand.ExecuteAsync(null); var work = Assert.Single(editor.Submissions);
        Assert.Equal("editor", work.OriginalProfile.Role); Assert.Equal(work.OriginalProfile.Id, returned.OwnerProfileId);
        Assert.NotEqual(work.OriginalAccount.AccountId, returned.OwnerProfileId); Assert.False(work.ResponseRejected); Assert.Null(work.FirstFailure);
        Assert.Equal(8, editor.Selected!.Revision); Assert.Equal(returned.Name, editor.Name);
        // Real Server member access is separately described by ActorAuthority and maintained
        // RelationalPlatformTests.ProjectTaskRevisions; this client fixture grants no permission.
    }

    [Fact]
    public async Task WrongReturnedProjectCannotRedirectTheNextExplicitPutAndDoesNotAutomaticallyRetry()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); var project = ProjectResult(session) with { Revision = 7 }; await ProjectOpen(editor, http, project);
        editor.Name = "first current edit"; var unrelated = project with { Id = Guid.NewGuid(), Revision = 8 }; var paths = new List<string>();
        http.Route = (request, _) =>
        {
            if (!ProjectWrite(request)) return null; paths.Add(request.RequestUri!.AbsolutePath);
            if (paths.Count == 1) return Task.FromResult(ProjectResponse(unrelated));
            var conflict = PresentationJson(new PlatformProblem { Status = 409, Code = "revision_conflict", Title = "Refresh the original saved revision." }, PlatformJsonContext.Default.PlatformProblem);
            conflict.StatusCode = HttpStatusCode.Conflict; return Task.FromResult(conflict);
        };
        await editor.SaveCommand.ExecuteAsync(null); var first = Assert.Single(editor.Submissions); Assert.Single(paths);
        editor.Name = "later explicit edit"; await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(new[] { $"/api/v1/app-services/projects/{project.Id:D}", $"/api/v1/app-services/projects/{project.Id:D}" }, paths);
        Assert.True(first.ResponseRejected); Assert.Equal(unrelated.Id, first.ReturnedValue!.Id);
        Assert.Equal(project.Id, editor.Submissions[^1].Values.ProjectId); Assert.Equal(7, editor.Submissions[^1].Values.ExpectedRevision);
        Assert.IsType<Aquavelle.Platform.Client.PlatformApiException>(editor.Submissions[^1].FirstFailure);
        Assert.Equal(project.Id, editor.Selected!.Id); Assert.Equal("later explicit edit", editor.Name);
    }

    [Fact]
    public async Task EmptyReturnedUploadIdKeepsKnownUploadAndClosesOriginalFileWithoutEnteringAttach()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var stream = new ProjectReadStream(); var chosen = new ChosenAttachment("photo.png", "image/png", stream);
        var files = new ProjectFiles(_ => Task.FromResult<ChosenAttachment?>(chosen));
        using var editor = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, Guid.NewGuid()+".json")), files);
        var project = ProjectResult(session); await ProjectOpen(editor, http, project); await ReviewUploadForFixtureAsync(editor, http);
        var media = new MediaDto { Id = Guid.Empty, Revision = 1 }; var attaches = 0;
        http.Route = (request, _) => ProjectUpload(request) ? Task.FromResult(ProjectMediaResponse(media))
            : ProjectWrite(request) ? Attach() : null;
        Task<HttpResponseMessage> Attach() { attaches++; return Task.FromResult(ProjectResponse(project)); }
        await editor.AttachMediaCommand.ExecuteAsync(null); var work = editor.Transfers[^1];
        Assert.True(work.UploadReturnObserved); Assert.Same(await work.UploadTask!, work.UploadedMedia);
        Assert.True(work.ResponseRejected); Assert.Null(work.SendTask); Assert.False(work.ReturnObserved); Assert.Equal(0, attaches);
        Assert.Same(chosen, work.ChosenFile); Assert.True(work.CleanupAttempted); Assert.Equal(1, stream.Closes);
        Assert.Equal(project.Id, editor.Selected!.Id); Assert.NotNull(work.FirstFailure);
    }

    [Fact]
    public async Task WrongAttachmentProjectAndOriginalCloseFailurePreserveReceivedDtoFirstAndLaterByReference()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var closeFailure = new IOException("original selected file release"); var stream = new ProjectReadStream(closeFailure);
        var chosen = new ChosenAttachment("photo.png", "image/png", stream); var files = new ProjectFiles(_ => Task.FromResult<ChosenAttachment?>(chosen));
        using var editor = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, Guid.NewGuid()+".json")), files);
        var project = ProjectResult(session); await ProjectOpen(editor, http, project); await ReviewUploadForFixtureAsync(editor, http);
        var media = new MediaDto { Id = Guid.NewGuid(), Revision = 1 }; var wrong = project with { Id = Guid.NewGuid(), Revision = 2, Media = [media] };
        http.Route = (request, _) => ProjectUpload(request) ? Task.FromResult(ProjectMediaResponse(media))
            : ProjectWrite(request) ? Task.FromResult(ProjectResponse(wrong)) : null;
        var failure = await Assert.ThrowsAsync<AggregateException>(() => editor.AttachMediaCommand.ExecuteAsync(null));
        var work = editor.Transfers[^1]; Assert.True(work.ReturnObserved); Assert.Equal(wrong.Id, work.ReturnedValue!.Id);
        Assert.Same(await work.SendTask!, work.ReturnedValue); Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue);
        Assert.Same(work.ResponseIdentityFailure, work.FirstFailure); Assert.Same(work.FirstFailure, failure.InnerExceptions[0]);
        Assert.Same(closeFailure, work.CleanupFailure); Assert.Same(closeFailure, failure.InnerExceptions[1]);
        Assert.Same(work.FirstFailure, work.Failures[0]); Assert.Same(closeFailure, work.Failures[1]); Assert.Equal(1, stream.Closes);
        Assert.Equal(project.Id, editor.Selected!.Id); Assert.Equal(project.Revision, editor.Selected.Revision);
    }
}

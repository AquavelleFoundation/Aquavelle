// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Innvt.Framework.Avalonia.Presentation;
using Avalonia.Headless.XUnit;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ExportScopeRetainsTheOriginalReadAndDraftAndDoesNotPublishAcrossSelectedProjectABA(bool retireSelection)
    {
        var clock=new Clock();var http=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,http);
        var host=new ProjectOwnedHost(session,_directory);Task? actual=null;Exception? first=null;
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var project=ExportScopeProject(session);
        var preview=ExportScopePreview(project);
        using var response=PresentationJson(ExportScopeSnapshot(project,session.Account!.AccountId),PlatformJsonContext.Default.ProjectExportSnapshotDto);
        http.Route=(request,_)=>
        {
            var path=request.RequestUri!.AbsolutePath;
            if(path!=$"/api/v1/app-services/projects/{project.Id:D}/export-scope"&&path!=$"/api/v1/app-services/projects/{project.Id:D}/export-snapshot")return null;
            Assert.Equal(HttpMethod.Get,request.Method);Assert.Equal("?expectedRevision=17",request.RequestUri.Query);
            if(path==$"/api/v1/app-services/projects/{project.Id:D}/export-scope")
                return Task.FromResult(PresentationJson(preview,PlatformJsonContext.Default.ProjectExportPreviewDto));
            if(request.RequestUri.AbsolutePath==$"/api/v1/app-services/projects/{project.Id:D}/export-snapshot")
            { entered.TrySetResult();return returned.Task; }
            return null;
        };
        try
        {
            host.Open();host.Projects.Projects.Add(project);host.Projects.Selected=project;
            host.Projects.NewProject();host.Projects.Name="Unchanged raw draft";host.Projects.Selected=project;
            actual=host.Projects.ReviewExportScopeCommand.ExecuteAsync(null);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);
            Assert.False(actual.IsCompleted);Assert.Same(actual,host.Projects.ReviewExportScopeCommand.ExecutionTask);
            if(retireSelection){host.Projects.Selected=null;host.Projects.Selected=project;}
            returned.TrySetResult(response);await actual;
            Assert.Equal("Unchanged raw draft",host.Projects.Name);Assert.True(host.Projects.HasDraft);
            if(retireSelection)Assert.DoesNotContain(project.Id.ToString(),host.Projects.Status);
            else Assert.Contains(project.Id.ToString(),host.Projects.Status);
        }
        catch(Exception error){first=error;}
        finally
        {
            returned.TrySetResult(response);var failures=new PresentationCleanup(first);
            await ProjectOwnedJoin(actual,host.Projects.ReviewExportScopeCommand.ExecutionTask,failures,first);
            await host.Finish(failures);failures.ThrowIfFailed();
        }
    }

    // Meaningful source cases only; all remain UNRUN until the coding gate.
    private static ProjectDto ExportScopeProject(CloudSessionViewModel session) => new(
        Guid.NewGuid(),session.CurrentProfile!.Id,"Scope fixture","","","","en",17,DateTimeOffset.UnixEpoch,
        [new(Guid.NewGuid(),"Saved task",false)],
        [new(Guid.NewGuid(),"Observation one",null,"","",DateTimeOffset.UnixEpoch),
         new(Guid.NewGuid(),"Observation two",1.25,"m","",DateTimeOffset.UnixEpoch)],[]);
    private static ProjectExportPreviewDto ExportScopePreview(ProjectDto project) => new(
        project.OwnerProfileId,project.Id,project.Revision,project.UpdatedAtUtc,
        project.Tasks.Length,project.Observations.Length,[],false);
    private static ProjectExportSnapshotDto ExportScopeSnapshot(ProjectDto project,Guid account) => new(
        ProjectSnapshotInspector.Format,1,account,project.OwnerProfileId,project.Id,project.Revision,
        project.UpdatedAtUtc,DateTimeOffset.UnixEpoch,
        new(project.Name,project.Description,project.Notes,project.Plan,project.Language,project.Tasks,project.Observations,[]),
        new(true,true,true,true,false,false,false,false));

    [AvaloniaTheory]
    [InlineData("account")] [InlineData("profile")] [InlineData("project")] [InlineData("revision")]
    [InlineData("updated")] [InlineData("coverage")] [InlineData("task-count")] [InlineData("media")]
    [InlineData("format")] [InlineData("schema")] [InlineData("duplicate-task")]
    public async Task SavedExportSnapshotRefusesMismatchedScopeOrUnsupportedSchemaWithoutChangingDraft(string defect)
    {
        var clock=new Clock();var http=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,http);
        var host=new ProjectOwnedHost(session,_directory);Task? actual=null;Exception? first=null;
        var project=ExportScopeProject(session);var preview=ExportScopePreview(project);
        var snapshot=ExportScopeSnapshot(project,session.Account!.AccountId);
        if(defect=="media") preview=preview with{Media=[new(Guid.NewGuid(),7,3,"image.png","image/png",8,"quarantined")]};
        if(defect=="duplicate-task") preview=preview with{TaskCount=2};
        snapshot=defect switch
        {
            "account"=>snapshot with{AccountId=Guid.NewGuid()},
            "profile"=>snapshot with{OwnerProfileId=Guid.NewGuid()},
            "project"=>snapshot with{ProjectId=Guid.NewGuid()},
            "revision"=>snapshot with{Revision=18},
            "updated"=>snapshot with{UpdatedAtUtc=project.UpdatedAtUtc.AddTicks(1)},
            "coverage"=>snapshot with{Coverage=snapshot.Coverage with{AttachmentBytesIncluded=true}},
            "task-count"=>snapshot with{Project=snapshot.Project with{Tasks=[]}},
            "media"=>snapshot with{Project=snapshot.Project with{Media=[preview.Media[0] with{ContentRevision=4}]}},
            "format"=>snapshot with{Format="unsupported"},
            "schema"=>snapshot with{SchemaVersion=2},
            "duplicate-task"=>snapshot with{Project=snapshot.Project with{Tasks=[project.Tasks[0],project.Tasks[0]]}},
            _=>throw new ArgumentException(nameof(defect))
        };
        var requests=0;
        http.Route=(request,_)=>
        {
            var path=request.RequestUri!.AbsolutePath;
            if(path!=$"/api/v1/app-services/projects/{project.Id:D}/export-scope"&&path!=$"/api/v1/app-services/projects/{project.Id:D}/export-snapshot")return null;
            requests++;Assert.Equal(HttpMethod.Get,request.Method);Assert.Null(request.Content);
            if(path.EndsWith("/export-scope",StringComparison.Ordinal))
                return Task.FromResult(PresentationJson(preview,PlatformJsonContext.Default.ProjectExportPreviewDto));
            Assert.EndsWith("/export-snapshot",request.RequestUri.AbsolutePath);
            return Task.FromResult(PresentationJson(snapshot,PlatformJsonContext.Default.ProjectExportSnapshotDto));
        };
        try
        {
            host.Open();host.Projects.Projects.Add(project);host.Projects.Selected=project;
            host.Projects.NewProject();host.Projects.Name="Unchanged private draft";host.Projects.Selected=project;
            actual=host.Projects.ReviewExportScopeCommand.ExecuteAsync(null);await actual;
            Assert.Equal(2,requests);Assert.DoesNotContain(project.Id.ToString(),host.Projects.Status);
            Assert.Equal("Unchanged private draft",host.Projects.Name);Assert.True(host.Projects.HasDraft);Assert.False(host.Projects.IsBusy);
        }
        catch(Exception error){first=error;}
        finally
        {
            var failures=new PresentationCleanup(first);
            await ProjectOwnedJoin(actual,host.Projects.ReviewExportScopeCommand.ExecutionTask,failures,first);
            await host.Finish(failures);failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task RetiredPreviewNeverStartsTheSecondSavedSnapshotRequest()
    {
        var clock=new Clock();var http=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,http);
        var host=new ProjectOwnedHost(session,_directory);Task? actual=null;Exception? first=null;
        var project=ExportScopeProject(session);var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);var snapshots=0;
        using var response=PresentationJson(ExportScopePreview(project),PlatformJsonContext.Default.ProjectExportPreviewDto);
        http.Route=(request,_)=>
        {
            if(request.RequestUri!.AbsolutePath==$"/api/v1/app-services/projects/{project.Id:D}/export-scope")
            {entered.TrySetResult();return returned.Task;}
            if(request.RequestUri.AbsolutePath!=$"/api/v1/app-services/projects/{project.Id:D}/export-snapshot")return null;
            snapshots++;return Task.FromResult(PresentationJson(ExportScopeSnapshot(project,session.Account!.AccountId),PlatformJsonContext.Default.ProjectExportSnapshotDto));
        };
        try
        {
            host.Open();host.Projects.Projects.Add(project);host.Projects.Selected=project;
            actual=host.Projects.ReviewExportScopeCommand.ExecuteAsync(null);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);
            host.Projects.Selected=null;host.Projects.Selected=project;returned.TrySetResult(response);await actual;
            Assert.Equal(0,snapshots);Assert.DoesNotContain(project.Id.ToString(),host.Projects.Status);
        }
        catch(Exception error){first=error;}
        finally
        {
            returned.TrySetResult(response);var failures=new PresentationCleanup(first);
            await ProjectOwnedJoin(actual,host.Projects.ReviewExportScopeCommand.ExecutionTask,failures,first);
            await host.Finish(failures);failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task SnapshotWriterRefusesCanonicalExpansionBeyondTheFixedBudgetWithoutPublishingPrivateText()
    {
        var clock=new Clock();var http=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,http);
        var host=new ProjectOwnedHost(session,_directory);Task? actual=null;Exception? first=null;
        var project=ExportScopeProject(session);var snapshot=ExportScopeSnapshot(project,session.Account!.AccountId);
        var raw=System.Text.Encoding.UTF8.GetString(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(snapshot,PlatformJsonContext.Default.ProjectExportSnapshotDto));
        var oversized=new string('界',400000);var marker="\"notes\":\"\"";var at=raw.IndexOf(marker,StringComparison.Ordinal);Assert.True(at>=0);
        raw=raw[..at]+"\"notes\":\""+oversized+"\""+raw[(at+marker.Length)..];
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(raw)<ProjectExportSnapshotDto.MaximumPlaintextUtf8Bytes);
        http.Route=(request,_)=>
        {
            var path=request.RequestUri!.AbsolutePath;
            if(path==$"/api/v1/app-services/projects/{project.Id:D}/export-scope")
                return Task.FromResult(PresentationJson(ExportScopePreview(project),PlatformJsonContext.Default.ProjectExportPreviewDto));
            if(path!=$"/api/v1/app-services/projects/{project.Id:D}/export-snapshot")return null;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent(raw,System.Text.Encoding.UTF8,"application/json")});
        };
        try
        {
            host.Open();host.Projects.Projects.Add(project);host.Projects.Selected=project;
            actual=host.Projects.ReviewExportScopeCommand.ExecuteAsync(null);await actual;
            Assert.Equal(Aquavelle.UI.Localization.AppText.Get("ui.project.export.snapshot.bound"),host.Projects.Status);
            Assert.DoesNotContain(project.Id.ToString(),host.Projects.Status);Assert.DoesNotContain("界",host.Projects.Status);
            Assert.False(host.Projects.IsBusy);
        }
        catch(Exception error){first=error;}
        finally
        {
            var failures=new PresentationCleanup(first);
            await ProjectOwnedJoin(actual,host.Projects.ReviewExportScopeCommand.ExecutionTask,failures,first);
            await host.Finish(failures);failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task SnapshotContextCancellationJoinsTheOriginalRequestAndCannotPublishItsResult()
    {
        var clock=new Clock();var http=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,http);
        var host=new ProjectOwnedHost(session,_directory);Task? actual=null;Exception? first=null;
        var project=ExportScopeProject(session);var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken requestToken=default;var snapshots=0;
        using var response=PresentationJson(ExportScopeSnapshot(project,session.Account!.AccountId),PlatformJsonContext.Default.ProjectExportSnapshotDto);
        http.Route=(request,token)=>
        {
            if(request.RequestUri!.AbsolutePath==$"/api/v1/app-services/projects/{project.Id:D}/export-scope")
                return Task.FromResult(PresentationJson(ExportScopePreview(project),PlatformJsonContext.Default.ProjectExportPreviewDto));
            if(request.RequestUri.AbsolutePath!=$"/api/v1/app-services/projects/{project.Id:D}/export-snapshot")return null;
            snapshots++;requestToken=token;entered.TrySetResult();return returned.Task;
        };
        try
        {
            host.Open();host.Projects.Projects.Add(project);host.Projects.Selected=project;
            actual=host.Projects.ReviewExportScopeCommand.ExecuteAsync(null);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);
            Assert.Same(actual,host.Projects.ReviewExportScopeCommand.ExecutionTask);Assert.False(actual.IsCompleted);
            host.Projects.Dispose();Assert.True(requestToken.IsCancellationRequested);
            returned.TrySetResult(response);await actual;
            Assert.Equal(1,snapshots);Assert.DoesNotContain(project.Id.ToString(),host.Projects.Status);
        }
        catch(Exception error){first=error;}
        finally
        {
            returned.TrySetResult(response);var failures=new PresentationCleanup(first);
            await ProjectOwnedJoin(actual,host.Projects.ReviewExportScopeCommand.ExecutionTask,failures,first);
            await host.Finish(failures);failures.ThrowIfFailed();
        }
    }
}

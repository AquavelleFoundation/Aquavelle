// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Projects;
using Aquavelle.UI.Localization;
using Avalonia.Headless.XUnit;
using Avalonia.Controls;
using Avalonia.Automation.Peers;
using Innvt.Framework.Avalonia.Presentation;
namespace Aquavelle.UI.Tests.Features.Connected;

// Same actual Session/feature/form/review/fixed-view owners as maintained cases. ALL UNRUN.
public sealed partial class CloudSessionTests
{
    private static ProjectDiscussionSourceDto ProjectDiscussionSource(CloudSessionViewModel session)=>new(Guid.NewGuid(),session.CurrentProfile!.Id,7,
        "Exact saved project","Only this description","en",[new(Guid.NewGuid(),4,2,"selected.png","image/png",17,new('a',64),[new(Guid.NewGuid(),1,2,"en","reviewed")],[new("image","image/png",null,null,null)])]);
    private static DateTimeOffset ProjectDiscussionExpiry()=>DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds());
    private static string ProjectExpiryText(DateTimeOffset expiry)=>expiry.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",CultureInfo.InvariantCulture);
    private static PreparedActionDto ProjectDiscussionPreparation(CloudSessionViewModel session,ProjectDiscussionScopeDto scope,Guid recipient,string body)=>new(){Id=Guid.NewGuid(),OwnerProfileId=session.CurrentProfile!.Id,CapabilityId="community.message.project-summary.send",ResourceId=scope.Summary.ProjectId,ResourceRevision=scope.Summary.Revision,
        Summary="Exact summary share",Arguments=JsonSerializer.SerializeToElement(new ProjectMessageArguments(recipient,body,"en",scope),PlatformJsonContext.Default.ProjectMessageArguments),PayloadSha256=new('a',64),ApprovalToken=new('b',64),ExpiresAtUtc=DateTimeOffset.UtcNow.AddMinutes(10)};
    [AvaloniaFact]
    public async Task Saved_project_share_select_refuse_and_callback_ABA_retire_original_composer_before_original_callbacks()
    {
        var clock=new Clock();using var session=await CreateAsync(new Authorization(clock),clock,new Gateway());GrantConnectedReadPolicies(session);
        using var review=new ActionReviewViewModel(session);var locale=new AppLocaleService(Path.Combine(_directory,"project-context.json"));using var owner=new CommunityViewModel(session,review,locale);using var adapter=AttachPrivateRetirementAdapter(owner,locale);
        var old=adapter.Composer!;var source=ProjectDiscussionSource(session);var calls=0;
        session.OriginalPresentationPublisher=original=>{calls++;Assert.False(old.IsCurrent);original();original();};
        Assert.True(owner.TryPublishProjectDiscussion(source,true));Assert.Equal(1,calls);Assert.Equal(source.ProjectId,owner.ProjectDiscussion!.ProjectId);
        owner.MessageBody="  Original raw body\n ";adapter.UpdateLayout(844,1,null);var current=adapter.Composer!;
        session.OriginalPresentationPublisher=original=>{Assert.False(current.IsCurrent);original();};
        Assert.False(owner.TryPublishProjectDiscussion(ProjectDiscussionSource(session),true));Assert.Equal("  Original raw body\n ",owner.MessageBody);
        owner.ProjectAttachmentChoices[0].IsSelected=true;Assert.True(owner.ProjectAttachmentChoices[0].IsSelected);Assert.Null(review.CurrentMessageReview);
    }
    [AvaloniaFact]
    public async Task Project_summary_raw_v3_roundtrip_preserves_invalid_expiry_selection_text_and_v1_v2_remain_literal()
    {
        var clock=new Clock();var http=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,http);GrantConnectedReadPolicies(session);using var review=new ActionReviewViewModel(session);using var owner=new CommunityViewModel(session,review,new(Path.Combine(_directory,"project-v3.json")));
        var source=ProjectDiscussionSource(session);Assert.True(owner.TryPublishProjectDiscussion(source,true));owner.ProjectAttachmentChoices[0].IsSelected=true;owner.ProjectShareExpiry="  not yet a timestamp  ";owner.MessageBody=" newer 🪴 raw ";
        var raw=owner.CaptureDraft();Assert.Equal(3,raw["version"]!.GetValue<int>());var sends=0;http.Route=(_,_)=>{sends++;throw new InvalidOperationException("No request from restore");};
        owner.ClearPrivateContext();owner.RestoreDraft(raw);Assert.Equal("  not yet a timestamp  ",owner.ProjectShareExpiry);Assert.Equal(" newer 🪴 raw ",owner.MessageBody);Assert.True(owner.ProjectAttachmentChoices[0].IsSelected);Assert.Equal(0,sends);Assert.False(owner.CanApproveMessage);
        owner.ClearPrivateContext();var legacy=owner.CaptureDraft();Assert.Equal(1,legacy["version"]!.GetValue<int>());Assert.False(legacy.ContainsKey("projectDiscussion"));
        var context=DiscussionPreview();Assert.True(owner.TryPublishDiscussionContext(context,true));var published=owner.CaptureDraft();Assert.Equal(2,published["version"]!.GetValue<int>());Assert.False(published.ContainsKey("projectDiscussion"));
    }
    [AvaloniaTheory][InlineData(false)][InlineData(true)]
    public async Task Project_preparation_retains_original_task_raw_and_exact_metadata_but_never_approves_after_source_ABA(bool aba)
    {
        var clock=new Clock();var http=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,http);GrantConnectedReadPolicies(session);using var review=new ActionReviewViewModel(session);using var owner=new CommunityViewModel(session,review,new(Path.Combine(_directory,"project-review.json")));
        var source=ProjectDiscussionSource(session);Assert.True(owner.TryPublishProjectDiscussion(source,true));owner.ProjectAttachmentChoices[0].IsSelected=true;var expiry=ProjectDiscussionExpiry();owner.ProjectShareExpiry=ProjectExpiryText(expiry);
        var recipient=new ProfileDto{Id=Guid.NewGuid(),DisplayName="Recipient profile"};owner.People.Selected=recipient;owner.MessageBody="Exact body";var scope=new ProjectDiscussionScopeDto(source,expiry);var preparation=ProjectDiscussionPreparation(session,scope,recipient.Id,owner.MessageBody);
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var returned=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route=(request,_)=>{Assert.EndsWith("/messages/project-summary/prepare",request.RequestUri!.AbsolutePath);entered.TrySetResult();return returned.Task;};
        var actual=owner.PrepareMessageCommand.ExecuteAsync(null);try{await entered.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);
            if(aba){owner.RemoveProjectDiscussionCommand.Execute(null);Assert.True(owner.TryPublishProjectDiscussion(source,false));owner.ProjectShareExpiry=ProjectExpiryText(expiry);owner.ProjectAttachmentChoices[0].IsSelected=true;}
            returned.TrySetResult(DiscussionJson(preparation,PlatformJsonContext.Default.PreparedActionDto));await actual;
            var work=Assert.Single(owner.CommunitySubmissions);Assert.Same(actual,work.ProducerTask);Assert.True(work.ReturnObserved);Assert.Equal("Exact body",owner.MessageBody);Assert.Equal(source.ProjectId,work.Values.ProjectDiscussion!.Source.ProjectId);
            Assert.Equal(!aba,owner.CanApproveMessage);if(!aba){Assert.Equal(source.Media[0].MetadataSha256,review.CurrentMessageReview!.ProjectDiscussion!.Summary.Media[0].MetadataSha256);Assert.True(review.Display.HasProjectDiscussion);}
        }finally{returned.TrySetResult(DiscussionJson(preparation,PlatformJsonContext.Default.PreparedActionDto));await actual;}
    }
    [AvaloniaFact]
    public async Task Project_source_publisher_keeps_exact_first_failure_and_no_source_commit_after_swallowed_changing_failure()
    {
        var clock=new Clock();using var session=await CreateAsync(new Authorization(clock),clock,new Gateway());using var review=new ActionReviewViewModel(session);using var owner=new CommunityViewModel(session,review,new(Path.Combine(_directory,"project-error.json")));
        var first=new AggregateException(new IOException("Original changing"));var later=new ApplicationException("Later callback");PropertyChangingEventHandler fail=(_,e)=>{if(e.PropertyName==nameof(owner.ProjectDiscussion))throw first;};owner.PropertyChanging+=fail;
        try{session.OriginalPresentationPublisher=original=>{try{original();}catch{}throw later;};var got=Assert.Throws<AggregateException>(()=>owner.TryPublishProjectDiscussion(ProjectDiscussionSource(session),true));Assert.Collection(got.InnerExceptions,x=>Assert.Same(first,x),x=>Assert.Same(later,x));Assert.Null(owner.ProjectDiscussion);}
        finally{owner.PropertyChanging-=fail;session.OriginalPresentationPublisher=null;}
    }
    [AvaloniaTheory][InlineData(false)][InlineData(true)]
    public async Task Project_context_open_is_read_only_and_refuses_message_selection_ABA_while_preserving_newer_message_draft(bool aba)
    {
        var clock=new Clock();var http=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,http);GrantConnectedReadPolicies(session);using var review=new ActionReviewViewModel(session);using var owner=new CommunityViewModel(session,review,new(Path.Combine(_directory,"project-open.json")));
        var source=ProjectDiscussionSource(session);var expiry=ProjectDiscussionExpiry();var row=new MessageDto(Guid.NewGuid(),Guid.NewGuid(),session.CurrentProfile!.Id,"Retained body","en","available",DateTimeOffset.UtcNow){ProjectShare=new(source.ProjectId,source.Revision,"available",source.Name,expiry,false)};
        owner.Messages.Add(row);owner.ContextMessage=row;var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var returned=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route=(request,_)=>{Assert.EndsWith($"/messages/{row.Id:D}/project-summary",request.RequestUri!.AbsolutePath);Assert.Equal(HttpMethod.Get,request.Method);entered.TrySetResult();return returned.Task;};
        var actual=owner.OpenMessageContextCommand.ExecuteAsync(null);try{await entered.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);owner.MessageBody="Keep newer draft";if(aba){owner.ContextMessage=null;owner.ContextMessage=row;}
            returned.TrySetResult(DiscussionJson(new SharedProjectSummaryDto(row.Id,new(source,expiry),false),PlatformJsonContext.Default.SharedProjectSummaryDto));await actual;Assert.Equal("Keep newer draft",owner.MessageBody);Assert.Equal(!aba,owner.HasSharedProject);if(!aba)Assert.Equal(source.ProjectId,owner.SharedProject!.Project.Summary.ProjectId);
        }finally{returned.TrySetResult(DiscussionJson(new SharedProjectSummaryDto(row.Id,new(source,expiry),false),PlatformJsonContext.Default.SharedProjectSummaryDto));await actual;}
    }
    [AvaloniaFact]
    public async Task New_project_share_commands_are_declared_on_existing_owned_views_before_any_source()
    {
        var clock=new Clock();using var session=await CreateAsync(new Authorization(clock),clock,new Gateway());using var review=new ActionReviewViewModel(session);var locale=new AppLocaleService(Path.Combine(_directory,"project-fixed.json"));using var owner=new CommunityViewModel(session,review,locale);
        var view=new CommunityView();var targets=view.PrepareOwnedCommandTargets();Assert.Null(view.DataContext);
        Assert.Contains(targets,x=>x.Target.Name=="RemoveProjectDiscussionAction"&&ReferenceEquals(x.ReadCommand(owner),owner.RemoveProjectDiscussionCommand));
        Assert.Contains(targets,x=>x.Target.Name=="RevokeProjectShareAction"&&ReferenceEquals(x.ReadCommand(owner),owner.RevokeProjectShareCommand));
        Assert.Contains(targets,x=>x.Target.Name=="OpenSharedProjectMediaAction"&&ReferenceEquals(x.ReadCommand(owner),owner.OpenSharedProjectMediaCommand));Assert.All(targets,x=>Assert.Null(x.Target.Command));
        using var projects=new CloudProjectsViewModel(session,locale,new NoFiles());var projectView=new CloudProjectsView();Assert.Null(projectView.DataContext);Assert.Contains(projectView.GetCommandTargetDeclarations(),x=>x.Target.Name=="DiscussSavedProjectSummaryAction"&&ReferenceEquals(x.ReadCommand(projects),projects.DiscussSavedSummaryCommand));
    }
    [AvaloniaTheory][InlineData("positive")][InlineData("draft")][InlineData("aba")]
    public async Task Actual_saved_project_button_uses_Main_Grove_owner_and_never_replaces_a_draft_or_ABA_source(string mode)
    {
        var clock=new Clock();var http=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,http);GrantConnectedReadPolicies(session);
        var host=new ProjectOwnedHost(session,_directory);Task? actual=null;Exception? first=null;var source=ProjectDiscussionSource(session);
        var project=new ProjectDto(source.ProjectId,source.OwnerProfileId,source.Name,source.Description,"Private notes","Private plan","en",source.Revision,DateTimeOffset.UtcNow,[],[],[]);
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var returned=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var response=DiscussionJson(source,PlatformJsonContext.Default.ProjectDiscussionSourceDto);
        http.Route=(request,_)=>{if(request.RequestUri!.AbsolutePath==$"/api/v1/app-services/projects/{project.Id:D}/discussion-summary"){Assert.Equal("?expectedRevision="+project.Revision,request.RequestUri.Query);entered.TrySetResult();return returned.Task;}return null;};
        try
        {
            host.Open();host.Projects.Projects.Add(project);host.Projects.Selected=project;ProjectOwnedSettle(host.Window);
            if(mode=="draft")host.Workspace.Grove.MessageBody="Preserve existing raw Grove draft";
            var button=host.CurrentView().FindControl<Button>("DiscussSavedProjectSummaryAction")!;var original=Assert.IsType<PresentationCommandSlot>(button.Command);Assert.True(original.CanExecute(null));new ButtonAutomationPeer(button).Invoke();
            actual=Assert.IsAssignableFrom<Task>(host.Projects.DiscussSavedSummaryCommand.ExecutionTask);await entered.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);
            if(mode=="aba"){host.Projects.Selected=null;host.Projects.Selected=project;}
            returned.TrySetResult(response);await actual;ProjectOwnedSettle(host.Window);
            Assert.Same(project,host.Projects.Selected);
            if(mode=="positive"){Assert.Same(host.Workspace.Grove,host.Main.CurrentModule);Assert.False(original.CanExecute(null));Assert.Equal(source.ProjectId,host.Workspace.Grove.ProjectDiscussion!.ProjectId);}
            else{Assert.Null(host.Workspace.Grove.ProjectDiscussion);Assert.Same(host.Projects,host.Main.CurrentModule);}
            if(mode=="draft")Assert.Equal("Preserve existing raw Grove draft",host.Workspace.Grove.MessageBody);
        }
        catch(Exception error){first=error;}
        finally{returned.TrySetResult(response);var failures=new PresentationCleanup(first);await ProjectOwnedJoin(actual,host.Projects.DiscussSavedSummaryCommand.ExecutionTask,failures,first);await host.Finish(failures);failures.ThrowIfFailed();}
    }
    [AvaloniaFact]
    public async Task Deliberate_checkbox_order_survives_raw_draft_restore_and_scope_without_sorting_source_rows()
    {
        var clock=new Clock();using var session=await CreateAsync(new Authorization(clock),clock,new Gateway());using var review=new ActionReviewViewModel(session);using var owner=new CommunityViewModel(session,review,new(Path.Combine(_directory,"project-order.json")));
        var source=ProjectDiscussionSource(session);source=source with{Media=[source.Media[0],source.Media[0] with{Id=Guid.NewGuid(),FileName="Second.png"}]};Assert.True(owner.TryPublishProjectDiscussion(source,true));
        owner.ProjectAttachmentChoices[1].IsSelected=true;owner.ProjectAttachmentChoices[0].IsSelected=true;var raw=CommunityCurrentValues(owner).ProjectDiscussion!;var expected=new[]{source.Media[1].Id,source.Media[0].Id};
        Assert.Equal(expected,raw.MediaIds);Assert.Equal(expected,raw.Scope(ProjectDiscussionExpiry()).Summary.Media.Select(x=>x.Id));var draft=owner.CaptureDraft();owner.ClearPrivateContext();owner.RestoreDraft(draft);Assert.Equal(expected,CommunityCurrentValues(owner).ProjectDiscussion!.MediaIds);
    }
    [AvaloniaFact]
    public void Unavailable_project_descriptor_never_accepts_source_metadata_or_fake_default_ids()
    {
        Assert.True(CommunityViewModel.ValidProjectShare(new(null,null,"unavailable",null,null,true)));
        Assert.False(CommunityViewModel.ValidProjectShare(new(Guid.Empty,0,"unavailable",null,null,false)));
        Assert.False(CommunityViewModel.ValidProjectShare(new(Guid.NewGuid(),7,"unavailable","Never admitted title",DateTimeOffset.UtcNow,false)));
    }

    [AvaloniaTheory][InlineData(false)][InlineData(true)]
    public async Task Scoped_project_video_retains_original_grant_and_player_tasks_and_cannot_reopen_after_departure(bool depart)
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);GrantConnectedReadPolicies(session);var playback=new IntentPlayback();var(workspace,main)=CreatePlaybackShell(session,playback);
        Task? actual=null;Exception? first=null;var grant=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source=ProjectDiscussionSource(session);var media=source.Media[0] with{ContentType="video/mp4",FileName="Processed.mp4",Renditions=[new("mp4","video/mp4",null,null,null),new("hls","application/vnd.apple.mpegurl",null,null,null)]};source=source with{Media=[media]};var expiry=ProjectDiscussionExpiry();var message=new MessageDto(Guid.NewGuid(),Guid.NewGuid(),session.CurrentProfile!.Id,"Retained body","en","available",DateTimeOffset.UtcNow){ProjectShare=new(source.ProjectId,source.Revision,"available",source.Name,expiry,false)};
        using var response=DiscussionJson(new MediaDto{Id=media.Id,Revision=media.ContentRevision,Status="ready",ContentType="video/mp4",Url="https://gateway.invalid/secret-processed-grant",Renditions=[new("mp4","https://gateway.invalid/secret-processed-grant","video/mp4",null,null,null)]},PlatformJsonContext.Default.MediaDto);
        gateway.Route=(request,_)=>{if(request.RequestUri!.AbsolutePath.EndsWith("/project-summary"))return Task.FromResult(DiscussionJson(new SharedProjectSummaryDto(message.Id,new(source,expiry),false),PlatformJsonContext.Default.SharedProjectSummaryDto));if(request.RequestUri.AbsolutePath.EndsWith("/playback")){Assert.Equal($"/api/v1/content/media/{media.Id:D}/project-shares/{message.Id:D}/playback",request.RequestUri.AbsolutePath);entered.TrySetResult();return grant.Task;}return null;};
        try
        {
            Assert.True(main.Navigate("community"));await workspace.StopPlaybackAsync();workspace.Grove.Messages.Add(message);workspace.Grove.ContextMessage=message;await workspace.Grove.OpenMessageContextCommand.ExecuteAsync(null);workspace.Grove.SelectedSharedProjectMedia=workspace.Grove.SharedProject!.Project.Summary.Media[0];await workspace.StopPlaybackAsync();
            actual=workspace.Grove.OpenSharedProjectMediaCommand.ExecuteAsync(null);await entered.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);
            if(depart){Assert.True(main.Navigate("about"));var closing=workspace.StopPlaybackAsync();Assert.False(closing.IsCompleted);grant.TrySetResult(response);await actual;await closing;Assert.Empty(playback.Requests);}
            else{grant.TrySetResult(response);await actual;Assert.Single(playback.Requests);Assert.Equal(media.Id,playback.Requests[0].MediaId);Assert.Equal("https://gateway.invalid/secret-processed-grant",playback.Requests[0].Source.AbsoluteUri);}
            Assert.Equal("Retained body",message.Body);Assert.Equal("available",message.Status);
        }
        catch(Exception error){first=error;}
        finally
        {
            grant.TrySetResult(response);var failures=new PresentationCleanup(first);await ProjectOwnedJoin(actual,workspace.Grove.OpenSharedProjectMediaCommand.ExecutionTask,failures,first);
            try{await workspace.StopPlaybackAsync();}catch(Exception error){failures.Attempt(()=>System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());}
            Task? stopping=null;failures.Attempt(()=>stopping=main.PrepareShutdownAsync());if(stopping is not null)try{await stopping;}catch(Exception error){failures.Attempt(()=>System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());}failures.Attempt(main.Dispose);failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task Project_draft_restore_stops_after_a_newer_raw_callback_and_never_replays_a_share()
    {
        var clock=new Clock();var http=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,http);using var review=new ActionReviewViewModel(session);using var owner=new CommunityViewModel(session,review,new(Path.Combine(_directory,"project-restore-callback.json")));
        var source=ProjectDiscussionSource(session);Assert.True(owner.TryPublishProjectDiscussion(source,true));owner.ProjectAttachmentChoices[0].IsSelected=true;owner.ProjectShareExpiry="invalid earlier expiry";owner.MessageBody="Earlier raw draft";var raw=owner.CaptureDraft();owner.ClearPrivateContext();
        var calls=0;http.Route=(_,_)=>{calls++;throw new InvalidOperationException("Restore must not request");};var once=false;PropertyChangedEventHandler changed=(_,e)=>{if(e.PropertyName==nameof(owner.ProjectDiscussion)&&owner.ProjectDiscussion is not null&&!once){once=true;owner.MessageBody="Keep newer callback input";}};
        owner.PropertyChanged+=changed;try{owner.RestoreDraft(raw);Assert.True(once);Assert.Equal("Keep newer callback input",owner.MessageBody);Assert.Equal("",owner.ProjectShareExpiry);Assert.False(owner.CanApproveMessage);Assert.Equal(0,calls);}finally{owner.PropertyChanged-=changed;}
    }
    [AvaloniaFact]
    public async Task A_failed_fresh_share_open_clears_previous_private_detail_and_keeps_message_and_raw_draft()
    {
        var clock=new Clock();var http=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,http);GrantConnectedReadPolicies(session);using var review=new ActionReviewViewModel(session);using var owner=new CommunityViewModel(session,review,new(Path.Combine(_directory,"project-open-denied.json")));
        var source=ProjectDiscussionSource(session);var expiry=ProjectDiscussionExpiry();var message=new MessageDto(Guid.NewGuid(),Guid.NewGuid(),session.CurrentProfile!.Id,"Historical body","en","available",DateTimeOffset.UtcNow){ProjectShare=new(source.ProjectId,source.Revision,"available",source.Name,expiry,false)};owner.Messages.Add(message);owner.ContextMessage=message;
        http.Route=(_,_)=>Task.FromResult(DiscussionJson(new SharedProjectSummaryDto(message.Id,new(source,expiry),false),PlatformJsonContext.Default.SharedProjectSummaryDto));await owner.OpenMessageContextCommand.ExecuteAsync(null);Assert.True(owner.HasSharedProject);
        owner.MessageBody="Keep raw newer draft";http.Route=(_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound){Content=new StringContent("{\"status\":404,\"title\":\"Unavailable\",\"code\":\"not_found\"}",System.Text.Encoding.UTF8,"application/json")});await owner.OpenMessageContextCommand.ExecuteAsync(null);
        Assert.False(owner.HasSharedProject);Assert.Null(owner.SharedProject);Assert.Equal("Keep raw newer draft",owner.MessageBody);Assert.Same(message,Assert.Single(owner.Messages));Assert.Equal("Historical body",message.Body);
    }

    [AvaloniaTheory][InlineData(false)][InlineData(true)]
    public async Task Saved_summary_entry_refuses_an_initially_absent_or_value_equal_replaced_selected_row(bool replaced)
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);GrantConnectedReadPolicies(session);
        using var owner=new CloudProjectsViewModel(session,new(Path.Combine(_directory,"orphan-project.json")),new NoFiles());var calls=0;var offers=0;
        var source=ProjectDiscussionSource(session);var row=new ProjectDto(source.ProjectId,source.OwnerProfileId,source.Name,source.Description,"Private notes","Private plan","en",source.Revision,DateTimeOffset.UtcNow,[],[],[]);
        owner.OfferProjectDiscussion=(_,_)=>{offers++;return true;};gateway.Route=(_,_)=>{calls++;throw new InvalidOperationException("An orphan source must not request");};
        // No bound ListBox is mounted: its own selection cleanup cannot hide this actual public-setter boundary.
        owner.Selected=row;if(replaced)owner.Projects.Add(row with{});Assert.DoesNotContain(owner.Projects,x=>ReferenceEquals(row,x));
        var actual=owner.DiscussSavedSummaryCommand.ExecuteAsync(null);await actual;Assert.Equal(0,calls);Assert.Equal(0,offers);Assert.Same(row,owner.Selected);Assert.Same(actual,owner.DiscussSavedSummaryCommand.ExecutionTask);
    }

}

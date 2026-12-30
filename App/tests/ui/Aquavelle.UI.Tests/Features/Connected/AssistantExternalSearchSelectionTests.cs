// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Assistant;
using Aquavelle.UI.Features.Connected;
using Avalonia.Headless.XUnit;

namespace Aquavelle.UI.Tests.Features.Connected;

// Actual maintained session/editor/command + owned Gateway substitutions. All definitions UNRUN.
public sealed partial class CloudSessionTests
{
    private static ToolDescriptor ExternalChoice(string id="first")=>new("mcp_search_"+id,"1","Selected source","Unverified evidence","read-external",JsonSerializer.Deserialize<JsonElement>("{}"),true,null)
    {ExternalSearch=new(1,id,"Selected source","https://search.invalid","approved-server","1","search",new string('a',64),new string('b',64),true)};
    private static ProviderCapabilities ExternalProvider()=>new(){Id="fixture",Available=true,SupportsTools=true,Hosting="private",PrivacyStatus="fixture",Languages=["en"],Recipients=new(1,new string('c',64),"https://model.invalid",null,false,false)};
    private static async Task LoadExternalChoices(ConnectedAssistantViewModel editor,Gateway gateway,ToolDescriptor? value=null)
    {
        var rows=new[]{value??ExternalChoice()};gateway.Route=(_,_)=>Task.FromResult(PresentationJson(rows,PlatformJsonContext.Default.ToolDescriptorArray));
        await editor.RefreshExternalSearchesCommand.ExecuteAsync(null);
    }
    [AvaloniaFact]
    public async Task External_metadata_refresh_retains_exact_original_task_and_never_selects_a_source_automatically()
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var review=new ActionReviewViewModel(session);using var editor=AssistantMemoryEditor(session,review);editor.Provider=ExternalProvider();editor.Prompt="raw question";
        await LoadExternalChoices(editor,gateway);var row=Assert.Single(editor.ExternalSearches);Assert.False(row.IsSelected);Assert.Equal("https://search.invalid",row.Recipient.Origin);
        var work=editor.LastExternalSearchRead!;Assert.NotNull(work.OriginalRequest);Assert.True(work.FullTask!.IsCompleted);Assert.NotNull(work.Returned);Assert.Null(work.Failure);
        Assert.Equal("raw question",editor.Prompt);Assert.Equal(0,gateway.RunRequests);Assert.False(review.IsOpen);
    }
    [AvaloniaTheory] [InlineData("prompt")] [InlineData("provider")] [InlineData("actor")]
    public async Task External_choice_original_row_is_permanently_retired_after_actual_input_or_actor_aba(string change)
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var review=new ActionReviewViewModel(session);using var editor=AssistantMemoryEditor(session,review);var provider=ExternalProvider();editor.Provider=provider;editor.Prompt="original";
        await LoadExternalChoices(editor,gateway);var row=Assert.Single(editor.ExternalSearches);row.IsSelected=true;Assert.True(row.IsSelected);
        if(change=="prompt"){editor.Prompt="changed";editor.Prompt="original";}
        else if(change=="provider"){editor.Provider=ExternalProvider() with{Id="other"};editor.Provider=provider;}
        else{var actor=session.CurrentProfile;session.CurrentProfile=session.Profiles[1];session.CurrentProfile=actor;}
        row.IsSelected=true;Assert.False(row.IsSelected);Assert.All(editor.ExternalSearches,value=>Assert.False(value.IsSelected));Assert.Equal(0,gateway.RunRequests);
    }
    [AvaloniaFact]
    public async Task Throwing_or_reentrant_choice_changing_cannot_commit_an_old_row()
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var review=new ActionReviewViewModel(session);using var editor=AssistantMemoryEditor(session,review);editor.Provider=ExternalProvider();editor.Prompt="original";await LoadExternalChoices(editor,gateway);
        var row=Assert.Single(editor.ExternalSearches);var first=new InvalidOperationException("Actual borrowed checkbox failure");PropertyChangingEventHandler throwing=(_,_)=>throw first;
        row.PropertyChanging+=throwing;try{Assert.Same(first,Assert.Throws<InvalidOperationException>(()=>row.IsSelected=true));}finally{row.PropertyChanging-=throwing;}Assert.False(row.IsSelected);
        PropertyChangingEventHandler replacing=(_,_)=>{editor.Prompt="B";editor.Prompt="original";};row.PropertyChanging+=replacing;
        try{row.IsSelected=true;}finally{row.PropertyChanging-=replacing;}
        Assert.False(row.IsSelected);Assert.All(editor.ExternalSearches,value=>Assert.False(value.IsSelected));Assert.Equal(0,gateway.RunRequests);
    }
    [AvaloniaFact]
    public async Task Optional_catalogue_failure_clears_old_selection_but_preserves_valid_provider_and_raw_question()
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var review=new ActionReviewViewModel(session);using var editor=AssistantMemoryEditor(session,review);var provider=ExternalProvider();editor.Provider=provider;editor.Prompt="keep raw";
        await LoadExternalChoices(editor,gateway);var old=Assert.Single(editor.ExternalSearches);old.IsSelected=true;
        var failure=new HttpRequestException("Optional catalogue unavailable");gateway.Route=(_,_)=>throw failure;var original=editor.RefreshExternalSearchesCommand.ExecuteAsync(null);await original;
        Assert.Same(original,editor.LastExternalSearchRead!.FullTask);Assert.Same(failure,editor.LastExternalSearchRead.Failure);
        Assert.Empty(editor.ExternalSearches);old.IsSelected=true;Assert.False(old.IsSelected);Assert.Same(provider,editor.Provider);Assert.Equal("keep raw",editor.Prompt);Assert.Equal(0,gateway.RunRequests);
        AssistantRunInput? sent=null;editor.PersistRecoveryAsync=_=>Task.CompletedTask;AssistantMemoryCompletion(gateway);
        gateway.Route=(request,ct)=>!request.RequestUri!.AbsolutePath.EndsWith("/runs",StringComparison.Ordinal)?null:((Func<Task<HttpResponseMessage>>)(async()=>{sent=JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct),PlatformJsonContext.Default.AssistantRunInput);return PresentationJson(new AssistantRunDto(Guid.NewGuid(),"queued",Guid.NewGuid()),PlatformJsonContext.Default.AssistantRunDto);}))();
        var run=editor.RunAssistantCommand.ExecuteAsync(null);await run;Assert.NotNull(sent);Assert.Empty(sent.ReviewedExternalSearches!);Assert.Equal("keep raw",sent.Prompt);Assert.Same(run,editor.LastRunSubmission!.ActualFullTask);Assert.True(editor.LastRunSubmission.TerminalObserved);
    }
    [AvaloniaFact]
    public async Task Late_catalogue_return_keeps_original_receipt_but_cannot_publish_after_actor_aba()
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var review=new ActionReviewViewModel(session);using var editor=AssistantMemoryEditor(session,review);editor.Provider=ExternalProvider();
        var entered=PresentationSignal();var release=PresentationSignal();gateway.Route=async(_,_)=>{entered.TrySetResult();await release.Task;return PresentationJson(new[]{ExternalChoice()},PlatformJsonContext.Default.ToolDescriptorArray);};
        var original=editor.RefreshExternalSearchesCommand.ExecuteAsync(null);
        try{await entered.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);var profile=session.CurrentProfile;session.CurrentProfile=session.Profiles[1];session.CurrentProfile=profile;editor.Status="new actor";}
        finally{release.TrySetResult();await original;}
        Assert.Same(original,editor.LastExternalSearchRead!.FullTask);Assert.NotNull(editor.LastExternalSearchRead.Returned);Assert.Empty(editor.ExternalSearches);Assert.Equal("new actor",editor.Status);Assert.Equal(0,gateway.RunRequests);
    }
    [AvaloniaFact]
    public async Task Actual_submitted_external_tuple_and_original_send_settle_after_later_draft_change_without_replacing_it()
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var review=new ActionReviewViewModel(session);using var editor=AssistantMemoryEditor(session,review);editor.Provider=ExternalProvider();editor.Prompt="submitted raw";await LoadExternalChoices(editor,gateway);
        var selected=Assert.Single(editor.ExternalSearches);selected.IsSelected=true;editor.PersistRecoveryAsync=_=>Task.CompletedTask;AssistantMemoryCompletion(gateway);
        var entered=PresentationSignal();var response=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);AssistantRunInput? sent=null;
        gateway.Route=(request,ct)=>!request.RequestUri!.AbsolutePath.EndsWith("/runs",StringComparison.Ordinal)?null:((Func<Task<HttpResponseMessage>>)(async()=>{sent=JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct),PlatformJsonContext.Default.AssistantRunInput);entered.TrySetResult();return await response.Task;}))();
        var full=editor.RunAssistantCommand.ExecuteAsync(null);
        try{await entered.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);editor.Prompt="later raw";selected.IsSelected=true;Assert.False(selected.IsSelected);}
        finally{response.TrySetResult(PresentationJson(new AssistantRunDto(Guid.NewGuid(),"queued",Guid.NewGuid()),PlatformJsonContext.Default.AssistantRunDto));await full;}
        var work=editor.LastRunSubmission!;Assert.Same(full,work.ActualFullTask);Assert.NotNull(work.OriginalSendTask);Assert.True(work.SendReturnObserved);Assert.True(work.TerminalObserved);
        Assert.Equal("submitted raw",sent!.Prompt);Assert.Equal(selected.Recipient,Assert.Single(sent.ReviewedExternalSearches!));Assert.NotSame(selected.Recipient,sent.ReviewedExternalSearches![0]);Assert.Equal("later raw",editor.Prompt);Assert.All(editor.ExternalSearches,x=>Assert.False(x.IsSelected));
    }
    [AvaloniaFact]
    public async Task Selected_external_epoch_retirement_during_original_preservation_refuses_before_POST_without_rewriting_raw()
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var review=new ActionReviewViewModel(session);using var editor=AssistantMemoryEditor(session,review);editor.Provider=ExternalProvider();editor.Prompt="A";await LoadExternalChoices(editor,gateway);Assert.Single(editor.ExternalSearches).IsSelected=true;
        var entered=PresentationSignal();var release=PresentationSignal();editor.PersistRecoveryAsync=_=>{entered.TrySetResult();return release.Task;};var sends=0;gateway.Route=(_,_)=>{sends++;throw new InvalidOperationException("Retired external selection cannot POST");};
        var full=editor.RunAssistantCommand.ExecuteAsync(null);
        try{await entered.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);editor.Prompt="B";editor.Prompt="A";}
        finally{release.TrySetResult();await full;}
        var work=editor.LastRunSubmission!;Assert.Same(full,work.ActualFullTask);Assert.Single(work.ExternalSearches);Assert.NotEmpty(work.OriginalPersistenceTasks);Assert.Null(work.OriginalSendTask);Assert.False(work.CreationAttempted);Assert.Equal(0,sends);Assert.Equal("A",editor.Prompt);Assert.All(editor.ExternalSearches,x=>Assert.False(x.IsSelected));
    }

    [AvaloniaFact]
    public async Task Failed_refresh_publication_retires_old_choice_before_borrowed_Changing_and_never_enters_GET()
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var review=new ActionReviewViewModel(session);using var editor=AssistantMemoryEditor(session,review);editor.Provider=ExternalProvider();editor.Prompt="keep raw";await LoadExternalChoices(editor,gateway);
        var old=Assert.Single(editor.ExternalSearches);old.IsSelected=true;var first=new InvalidOperationException("Refresh Changing failure");var calls=0;gateway.Route=(_,_)=>{calls++;throw new InvalidOperationException("Refused refresh cannot GET");};
        PropertyChangingEventHandler observer=(_,change)=>{if(change.PropertyName!=nameof(editor.ExternalSearches))return;Assert.False(old.IsSelected);Assert.Empty(editor.ExternalSearches);throw first;};
        editor.PropertyChanging+=observer;Task? original=null;
        try{original=editor.RefreshExternalSearchesCommand.ExecuteAsync(null);try{await original;}catch(Exception error){Assert.Same(first,ConnectedFeatureViewModel.ReadPublication.UnwrapPresentationFailure(error));}}
        finally{editor.PropertyChanging-=observer;}
        Assert.NotNull(original);Assert.Same(original,editor.LastExternalSearchRead!.FullTask);Assert.Same(first,editor.LastExternalSearchRead.Failure);Assert.Null(editor.LastExternalSearchRead.OriginalRequest);Assert.Equal(0,calls);
        old.IsSelected=true;Assert.False(old.IsSelected);Assert.Empty(editor.ExternalSearches);Assert.Equal("keep raw",editor.Prompt);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task Original_catalogue_busy_identity_survives_queued_entry_seam_and_refuses_late_publication(bool queuedBeforeBody)
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var review=new ActionReviewViewModel(session);using var editor=AssistantMemoryEditor(session,review);editor.Provider=ExternalProvider();editor.Prompt="keep raw";
        var oldEntered=PresentationSignal();var replacementEntered=PresentationSignal();var queued=PresentationSignal();
        var oldResponse=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var replacementResponse=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);Task? replacement=null;var oldCalls=0;var scheduled=false;
        gateway.Route=(request,_)=>
        {
            if(request.RequestUri!.AbsolutePath.EndsWith("/mcp",StringComparison.Ordinal)){oldCalls++;oldEntered.TrySetResult();return oldResponse.Task;}
            if(request.RequestUri.AbsolutePath.EndsWith("/integrations",StringComparison.Ordinal)){replacementEntered.TrySetResult();return replacementResponse.Task;}
            return null;
        };
        void StartReplacement()
        {
            try{editor.IsBusy=false;replacement=editor.LoadConnectorsCommand.ExecuteAsync(null);editor.Status="replacement busy owner";queued.TrySetResult();}
            catch(Exception error){queued.TrySetException(error);}
        }
        PropertyChangedEventHandler observer=(_,args)=>
        {
            if(!queuedBeforeBody||scheduled||args.PropertyName!=nameof(editor.IsBusy)||!editor.IsBusy)return;
            scheduled=true;Avalonia.Threading.Dispatcher.UIThread.Post(StartReplacement,Avalonia.Threading.DispatcherPriority.Send);
        };
        editor.PropertyChanged+=observer;var original=editor.RefreshExternalSearchesCommand.ExecuteAsync(null);Exception? first=null;
        try
        {
            if(!queuedBeforeBody){await oldEntered.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);StartReplacement();}
            await queued.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);
            await replacementEntered.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);
            oldResponse.TrySetResult(PresentationJson(new[]{ExternalChoice()},PlatformJsonContext.Default.ToolDescriptorArray));await original;
            Assert.Equal(queuedBeforeBody?0:1,oldCalls);Assert.Same(original,editor.LastExternalSearchRead!.FullTask);
            if(queuedBeforeBody){Assert.Null(editor.LastExternalSearchRead.OriginalRequest);Assert.Null(editor.LastExternalSearchRead.Returned);}
            else{Assert.NotNull(editor.LastExternalSearchRead.OriginalRequest);Assert.NotNull(editor.LastExternalSearchRead.Returned);}
            Assert.Empty(editor.ExternalSearches);Assert.Equal("replacement busy owner",editor.Status);Assert.True(editor.IsBusy);Assert.False(replacement!.IsCompleted);Assert.Equal("keep raw",editor.Prompt);
        }
        catch(Exception error){first=error;}
        finally
        {
            oldResponse.TrySetResult(PresentationJson(new[]{ExternalChoice()},PlatformJsonContext.Default.ToolDescriptorArray));
            replacementResponse.TrySetResult(PresentationJson(Array.Empty<ConnectorInstance>(),PlatformJsonContext.Default.ConnectorInstanceArray));
            await SettleReadTasks(first,()=>editor.PropertyChanged-=observer,original,replacement);
        }
        Assert.False(editor.IsBusy);Assert.Empty(editor.ExternalSearches);
    }

}

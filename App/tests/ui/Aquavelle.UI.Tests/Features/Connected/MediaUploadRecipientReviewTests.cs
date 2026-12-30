// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.UI.Features.Assistant;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Profile;
using Avalonia.Headless.XUnit;
using Avalonia.Controls;
using Avalonia.Automation.Peers;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Maintained synthetic gateway/picker/stream owners only. All new cases authored UNRUN.
public sealed partial class CloudSessionTests
{
    private static MediaUploadRecipientDto UploadRecipient() => new(1,"service-filesystem",null,null,
        "local-filesystem","tcp://scanner.fixture.invalid:3310","tcp-plaintext","service-local-ffmpeg-ffprobe",new('a',64));

    // Existing positive lifetime/publication fixtures now deliberately receive the same real
    // metadata command and acknowledge it before entering their original selected-file path.
    // Caption review is its separate database path and never asks for storage/scanner metadata.
    private static async Task ReviewUploadForFixtureAsync(ConnectedFeatureViewModel feature,Gateway gateway)
    {
        if(feature is DocumentsViewModel caption && caption.CaptionMedia is not null)
        {caption.CaptionDisclosureAccepted=true;return;}
        var previous=gateway.Route;
        gateway.Route=(request,ct)=>request.RequestUri!.AbsolutePath.EndsWith("/media/upload-recipients",StringComparison.Ordinal)
            ?Task.FromResult(PresentationJson(new MediaUploadAvailabilityDto(true,"available",UploadRecipient()),PlatformJsonContext.Default.MediaUploadAvailabilityDto))
            :previous?.Invoke(request,ct);
        try
        {
            var actual=feature.RefreshMediaUploadRecipientsCommand.ExecuteAsync(null);await actual;
            Assert.Same(actual,feature.RefreshMediaUploadRecipientsCommand.ExecutionTask);
            Assert.Equal(UploadRecipient(),feature.MediaUploadAvailability!.Recipient);
            feature.MediaUploadDisclosureAccepted=true;
        }
        finally{gateway.Route=previous;}
    }

    [AvaloniaTheory]
    [InlineData("media")][InlineData("caption")][InlineData("guardian")][InlineData("assistant")][InlineData("proof")]
    public async Task UploadReviewIsRequiredBeforeTheActualPickerWithoutChangingTheRawDraft(string name)
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var review=new ActionReviewViewModel(session);var events=new List<string>();
        var files=new Workspace.SelectedStorageInputLifetimeTests.InputFiles(new("original.png","image/png",new Workspace.SelectedStorageInputLifetimeTests.InputStream(events)));
        using var vm=SelectedConsumer(name,session,review,files);var calls=0;gateway.Route=(_,_)=>{calls++;throw new InvalidOperationException("No file or metadata request is automatic");};
        await SelectedCommand(name,vm);
        Assert.Equal(0,files.Picks);Assert.Equal(0,calls);Assert.Null(SelectedWork(vm));Assert.False(vm.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData("media")][InlineData("guardian")][InlineData("assistant")][InlineData("proof")]
    public async Task ReviewedUploadUsesExactMultipartReceiptAndOriginalFullTasksAndClosesOnce(string name)
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var review=new ActionReviewViewModel(session);using var probe=await UploadPublication(name,session,review,gateway);
        var calls=0;string? body=null;
        gateway.Route=async(request,ct)=>
        {calls++;Assert.Equal(HttpMethod.Post,request.Method);body=await request.Content!.ReadAsStringAsync(ct);return probe.Reply();};
        var actual=probe.Run();await actual;
        Assert.Equal(1,calls);Assert.Contains("reviewedRecipients",body!);Assert.Contains("tcp://scanner.fixture.invalid:3310",body!);
        var work=probe.Work!;Assert.Same(probe.Files.PickerTask,work.PickerTask);Assert.True(work.RequestTask!.IsCompletedSuccessfully);
        Assert.NotNull(work.ActualReturnedValue);Assert.True(work.UseTask!.IsCompletedSuccessfully);
        Assert.Equal(1,probe.Stream.AsyncCloses);Assert.Equal(1,probe.Owner.Closes);Assert.Single(probe.Values());
    }

    [AvaloniaTheory]
    [InlineData("media")][InlineData("guardian")][InlineData("assistant")][InlineData("proof")]
    public async Task BusyCallbackConsentAbaRetiresTheOriginalUploadBeforeThePicker(string name)
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var review=new ActionReviewViewModel(session);using var probe=await UploadPublication(name,session,review,gateway);var fired=false;var calls=0;
        PropertyChangedEventHandler handler=(_,args)=>{if(!fired&&args.PropertyName==nameof(probe.Feature.IsBusy)&&probe.Feature.IsBusy){fired=true;probe.Feature.MediaUploadDisclosureAccepted=false;probe.Feature.MediaUploadDisclosureAccepted=true;probe.Feature.Status="Newer consent input";}};
        probe.Feature.PropertyChanged+=handler;gateway.Route=(_,_)=>{calls++;throw new InvalidOperationException("Retired upload must not enter HTTP");};
        try{await probe.Run();Assert.True(fired);Assert.Equal(0,probe.Files.Picks);Assert.Equal(0,calls);Assert.Null(probe.Work);Assert.Equal("Newer consent input",probe.Feature.Status);}
        finally{probe.Feature.PropertyChanged-=handler;}
    }

    [AvaloniaTheory]
    [InlineData("media")][InlineData("guardian")][InlineData("assistant")][InlineData("proof")]
    public async Task OriginalPendingPickerRefusesPostAfterReviewAttemptRetiresWithoutChangingDisplayedReceiptOrConsent(string name)
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var review=new ActionReviewViewModel(session);var entered=PresentationSignal();var picked=new TaskCompletionSource<ChosenAttachment?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var files=new ProjectFiles(_=>{entered.TrySetResult();return picked.Task;});var events=new List<string>();
        var stream=new Workspace.SelectedStorageInputLifetimeTests.InputStream(events);var owner=new Workspace.SelectedStorageInputLifetimeTests.InputOwner(events);var selected=new ChosenAttachment("original.png","image/png",stream,owner);
        using var vm=SelectedConsumer(name,session,review,files);await ReviewUploadForFixtureAsync(vm,gateway);var display=vm.MediaUploadAvailability;var posts=0;
        gateway.Route=(_,_)=>{posts++;throw new InvalidOperationException("The old selected file must not be sent");};
        var original=SelectedCommand(name,vm);Exception? first=null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);
            vm.IsBusy=false;vm.IsBusy=true;vm.Status="Newer attempt owns input";
            Assert.Same(display,vm.MediaUploadAvailability);Assert.True(vm.MediaUploadDisclosureAccepted);
        }
        catch(Exception error){first=error;}
        finally{picked.TrySetResult(selected);await SettlePostReturn(first,()=>{},original);}
        var work=SelectedWork(vm)!;Assert.Same(picked.Task,work.PickerTask);Assert.Same(selected,work.SelectedReceiver);Assert.Null(work.RequestTask);
        Assert.Equal(0,posts);Assert.Equal(1,files.Calls);Assert.Equal(1,stream.AsyncCloses);Assert.Equal(1,owner.Closes);Assert.Equal("Newer attempt owns input",vm.Status);
    }

    [AvaloniaTheory]
    [InlineData("media")][InlineData("guardian")][InlineData("assistant")][InlineData("proof")]
    public async Task EnteredOriginalUploadKeepsActualLateDtoButCannotPublishAfterReviewAttemptRetirement(string name)
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var review=new ActionReviewViewModel(session);using var probe=await UploadPublication(name,session,review,gateway);
        var entered=PresentationSignal();var response=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);using var reply=probe.Reply();
        var calls=0;RouteUpload(gateway,probe,()=>response.Task,()=>{calls++;entered.TrySetResult();});var display=probe.Feature.MediaUploadAvailability;
        var original=probe.Run();Exception? first=null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);
            probe.Feature.IsBusy=false;probe.Feature.IsBusy=true;probe.LaterRawInput();probe.Feature.Status="Newer attempt status";
            Assert.Same(display,probe.Feature.MediaUploadAvailability);Assert.True(probe.Feature.MediaUploadDisclosureAccepted);
        }
        catch(Exception error){first=error;}
        finally{response.TrySetResult(reply);await SettlePostReturn(first,()=>{},original);}
        Assert.Equal(1,calls);Assert.NotNull(probe.Work!.ActualReturnedValue);Assert.True(probe.Work.RequestTask!.IsCompletedSuccessfully);
        Assert.Empty(probe.Values());probe.AssertLaterRawInput();Assert.Equal("Newer attempt status",probe.Feature.Status);
        Assert.Equal(1,probe.Stream.AsyncCloses);Assert.Equal(1,probe.Owner.Closes);
    }

    [AvaloniaFact]
    public async Task CaptionUsesOnlyItsSeparateReviewAndOriginalCaptionTransport()
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var review=new ActionReviewViewModel(session);using var probe=await UploadPublication("caption",session,review,gateway);var gets=0;var posts=0;
        gateway.Route=(request,_)=>
        {if(request.Method==HttpMethod.Get){gets++;return Task.FromResult(PresentationJson(probe.Media,PlatformJsonContext.Default.MediaDto));}posts++;Assert.EndsWith("/captions",request.RequestUri!.AbsolutePath);return Task.FromResult(probe.Reply());};
        await probe.Run();Assert.Null(probe.Feature.MediaUploadAvailability);Assert.True(probe.Feature.CaptionDisclosureAccepted);
        Assert.Equal(1,gets);Assert.Equal(1,posts);Assert.NotNull(probe.Work!.ActualReturnedValue);Assert.Equal(1,probe.Owner.Closes);
    }

    [AvaloniaTheory][InlineData("unavailable")][InlineData("malformed")][InlineData("transport")]
    public async Task ExplicitFailedRefreshClearsPriorReceivedReviewAndKeepsRawInput(string failure)
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var vm=new PeopleViewModel(session,new NoFiles());await ReviewUploadForFixtureAsync(vm,gateway);vm.Bio="Unfinished private biography";var calls=0;
        gateway.Route=(_,_)=>
        {calls++;if(failure=="transport")throw new HttpRequestException("Original metadata transport");
            return Task.FromResult(PresentationJson(new MediaUploadAvailabilityDto(failure!="unavailable","unavailable",failure=="malformed"?UploadRecipient() with{ScannerTransport="https"}:null),PlatformJsonContext.Default.MediaUploadAvailabilityDto));};
        var actual=vm.RefreshMediaUploadRecipientsCommand.ExecuteAsync(null);await actual;
        Assert.False(vm.MediaUploadDisclosureAccepted);Assert.True(vm.MediaUploadAvailability?.Available!=true);Assert.Equal(1,calls);
        Assert.Equal("Unfinished private biography",vm.Bio);Assert.False(vm.IsBusy);
    }

    [AvaloniaTheory][InlineData(false)][InlineData(true)]
    public async Task PendingMetadataCannotPublishAfterBusyOwnerLossOrActorAba(bool actorAba)
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var vm=new PeopleViewModel(session,new NoFiles());var entered=PresentationSignal();var response=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reply=PresentationJson(new MediaUploadAvailabilityDto(true,"available",UploadRecipient()),PlatformJsonContext.Default.MediaUploadAvailabilityDto);
        gateway.Route=(_,_)=>{entered.TrySetResult();return response.Task;};var actual=vm.RefreshMediaUploadRecipientsCommand.ExecuteAsync(null);Exception? first=null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);
            if(actorAba){var old=session.CurrentProfile;session.CurrentProfile=session.Profiles[1];session.CurrentProfile=old;}
            else vm.IsBusy=false;
            vm.MediaUploadAvailability=new(false,"newer-owner",null);vm.MediaUploadDisclosureAccepted=false;vm.Bio="Newer private raw input";vm.Status="Newer owner status";
        }
        catch(Exception error){first=error;}
        finally{response.TrySetResult(reply);await SettlePostReturn(first,()=>{},actual);}
        Assert.Equal("newer-owner",vm.MediaUploadAvailability!.Status);Assert.Equal("Newer owner status",vm.Status);Assert.Equal("Newer private raw input",vm.Bio);Assert.False(vm.MediaUploadDisclosureAccepted);
    }

    [AvaloniaFact]
    public async Task ThrowingMetadataPublicationRetainsOriginalFaultAndStillReleasesTheExactBusyOwner()
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        using var vm=new PeopleViewModel(session,new NoFiles());var failure=new IOException("Actual metadata Changing callback");var calls=0;
        PropertyChangingEventHandler handler=(_,args)=>{if(args.PropertyName==nameof(vm.MediaUploadAvailability))throw failure;};
        vm.PropertyChanging+=handler;gateway.Route=(_,_)=>{calls++;return Task.FromResult(PresentationJson(new MediaUploadAvailabilityDto(true,"available",UploadRecipient()),PlatformJsonContext.Default.MediaUploadAvailabilityDto));};
        try{var actual=vm.RefreshMediaUploadRecipientsCommand.ExecuteAsync(null);Assert.Same(failure,await Assert.ThrowsAsync<IOException>(()=>actual));Assert.Same(actual,vm.RefreshMediaUploadRecipientsCommand.ExecutionTask);Assert.Equal(1,calls);Assert.False(vm.IsBusy);Assert.False(vm.MediaUploadDisclosureAccepted);}
        finally{vm.PropertyChanging-=handler;}
    }

    [AvaloniaFact]
    public async Task MountedUploadMetadataButtonUsesOwnedAdmissionAndARetiredVisitCannotStartAnotherCheck()
    {
        var clock=new Clock();var gateway=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,gateway);
        var host=new ProjectOwnedHost(session,_directory);Task? original=null;Exception? first=null;var calls=0;
        gateway.Route=(request,_)=>
        {if(!request.RequestUri!.AbsolutePath.EndsWith("/media/upload-recipients",StringComparison.Ordinal))return null;calls++;return Task.FromResult(PresentationJson(new MediaUploadAvailabilityDto(true,"available",UploadRecipient()),PlatformJsonContext.Default.MediaUploadAvailabilityDto));};
        try
        {
            Assert.True(host.Main.Navigate("ask"));host.Open();var view=Assert.Single(host.Window.GetVisualDescendants().OfType<ConnectedAssistantView>());
            var button=view.FindControl<Button>("CheckUploadRecipientsAction")!;var old=Assert.IsType<PresentationCommandSlot>(button.Command);
            Assert.False(old.CanExecute(null));button.GetLogicalAncestors().OfType<Expander>().First().IsExpanded=true;ProjectOwnedSettle(host.Window);
            Assert.True(old.CanExecute(null));new ButtonAutomationPeer(button).Invoke();original=Assert.IsAssignableFrom<Task>(host.Workspace.Ask.RefreshMediaUploadRecipientsCommand.ExecutionTask);
            await original;Assert.Equal(UploadRecipient(),host.Workspace.Ask.MediaUploadAvailability!.Recipient);Assert.False(host.Workspace.Ask.MediaUploadDisclosureAccepted);Assert.Equal(1,calls);
            Assert.True(host.Main.Navigate("about"));Assert.True(host.Main.Navigate("ask"));ProjectOwnedSettle(host.Window);Assert.False(old.CanExecute(null));old.Execute(null);
            Assert.Equal(1,calls);Assert.Same(original,host.Workspace.Ask.RefreshMediaUploadRecipientsCommand.ExecutionTask);
        }
        catch(Exception error){first=error;}
        finally{var cleanup=new PresentationCleanup(first);await ProjectOwnedJoin(original,host.Workspace.Ask.RefreshMediaUploadRecipientsCommand.ExecutionTask,cleanup,first);await host.Finish(cleanup);cleanup.ThrowIfFailed();}
    }
}

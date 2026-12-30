// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

#pragma warning disable MVVMTK0034 // Same original feature's guarded backing publication.
namespace Aquavelle.UI.Features.Connected;

// Media-specific review state uses this original feature's actor/read/Task owner, never a second session/lifetime.
public abstract partial class ConnectedFeatureViewModel
{
    [ObservableProperty] private MediaUploadAvailabilityDto? _mediaUploadAvailability;
    [ObservableProperty] private bool _mediaUploadDisclosureAccepted;
    [ObservableProperty] private bool _captionDisclosureAccepted;
    private object _mediaRecipientRead = new();
    private object? _mediaAvailableRead, _mediaAvailableView, _captionReviewedView;
    partial void OnCaptionDisclosureAcceptedChanged(bool value) => _captionReviewedView=value?_readView:null;
    private protected bool HasReviewedCaptionUpload => _captionDisclosureAccepted && ReferenceEquals(_captionReviewedView,_readView);
    partial void OnIsBusyChanging(bool value) { if(!value)_mediaRecipientRead=new(); }
    partial void OnMediaUploadAvailabilityChanging(MediaUploadAvailabilityDto? value) => _mediaAvailableRead=_mediaAvailableView=null;

    [RelayCommand(FlowExceptionsToTaskScheduler = true)] private Task RefreshMediaUploadRecipientsAsync()
    {
        if(IsDisposed || IsBusy)return Task.CompletedTask;
        var attempt=new object();_mediaRecipientRead=attempt; // before borrowed Busy/property callbacks; permanent attempt identity
        var read=CaptureRead(nameof(MediaUploadAvailability),nameof(MediaUploadDisclosureAccepted));
        var entered=false;FeaturePublication? busyOwner=null;
        read.TargetCurrent=()=>ReferenceEquals(attempt,_mediaRecipientRead)
            && (!entered || _isBusy && ReferenceEquals(busyOwner,_busyPublication));
        var original=StartRead(read,async(current,client,ct)=>
        {
            busyOwner=_busyPublication;entered=true;current.Check();
            current.Value(nameof(MediaUploadDisclosureAccepted),_mediaUploadDisclosureAccepted,false,()=>_mediaUploadDisclosureAccepted=false);
            current.Value(nameof(MediaUploadAvailability),_mediaUploadAvailability,(MediaUploadAvailabilityDto?)null,()=>_mediaUploadAvailability=null);
            var availability=await client.GetAsync<MediaUploadAvailabilityDto>("api/v1/content/media/upload-recipients",ct);
            if(availability.Available && !MediaUploadRecipientDto.IsComplete(availability.Recipient))
                throw new InvalidDataException(AppText.Get("ui.media.recipients.refresh.required"));
            current.Value(nameof(MediaUploadAvailability),_mediaUploadAvailability,availability,()=>{_mediaAvailableRead=attempt;_mediaAvailableView=_readView;_mediaUploadAvailability=availability;});
            current.Status(AppText.Get(availability.Available?"ui.media.recipients.loaded":"ui.media.recipients.unavailable"));
        },true);
        // Same admitted Task and mounted-command behavior as the existing local inspection owner.
        // Observe this exact fault without another Task/reservation or a fallible diagnostic callback.
        if(original.IsCompleted){_=original.Exception;}
        else original.ConfigureAwait(false).GetAwaiter().OnCompleted(()=>{_=original.Exception;});
        return original;
    }
    private protected MediaUploadRecipientDto? CaptureReviewedMediaUpload() =>
        ReferenceEquals(_mediaAvailableRead,_mediaRecipientRead) && ReferenceEquals(_mediaAvailableView,_readView) && _mediaUploadDisclosureAccepted && _mediaUploadAvailability is {Available:true,Recipient:{ } value}
            && MediaUploadRecipientDto.IsComplete(value) ? value with{} : null;
    private protected Func<bool> CaptureMediaUploadReviewCurrent()
    {
        var read=CaptureRead(nameof(MediaUploadAvailability),nameof(MediaUploadDisclosureAccepted));
        var attempt=_mediaRecipientRead;
        return ()=>read.Current && ReferenceEquals(attempt,_mediaRecipientRead) && CaptureReviewedMediaUpload() is not null;
    }
    private protected void WatchMediaUploadReview(ReadPublication read)
    {
        read.Watch(this,nameof(MediaUploadAvailability));read.Watch(this,nameof(MediaUploadDisclosureAccepted));
        // Public Busy retirement can invalidate review without changing the two displayed
        // properties. Retain that original attempt independently of each caller's target.
        var originalAttempt=_mediaRecipientRead;read.WatchRows(originalAttempt,()=>_mediaRecipientRead);
    }
    // Pure source-before retirement. Old input is unavailable even to reentrant actor callbacks.
    private protected void RetireMediaUploadReview()
    {
        _mediaRecipientRead=new();_mediaAvailableRead=_mediaAvailableView=_captionReviewedView=null;_mediaUploadAvailability=null;
        _mediaUploadDisclosureAccepted=false;_captionDisclosureAccepted=false;
    }
    private protected void ClearMediaUploadReview(ReadRetirement clear)
    {
        _mediaRecipientRead=new();_mediaAvailableRead=_mediaAvailableView=_captionReviewedView=null;
        clear.Value(nameof(MediaUploadDisclosureAccepted),_mediaUploadDisclosureAccepted,false,()=>_mediaUploadDisclosureAccepted=false);
        clear.Value(nameof(CaptionDisclosureAccepted),_captionDisclosureAccepted,false,()=>_captionDisclosureAccepted=false);
        clear.Value(nameof(MediaUploadAvailability),_mediaUploadAvailability,(MediaUploadAvailabilityDto?)null,()=>_mediaUploadAvailability=null);
        // An original actor retirement may already have cleared backing values before notifications.
        clear.Notify(nameof(MediaUploadDisclosureAccepted));clear.Notify(nameof(CaptionDisclosureAccepted));clear.Notify(nameof(MediaUploadAvailability));
    }
}
#pragma warning restore MVVMTK0034

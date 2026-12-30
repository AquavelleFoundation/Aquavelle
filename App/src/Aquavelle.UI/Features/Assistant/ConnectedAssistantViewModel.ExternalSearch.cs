// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Client;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Features.Assistant;

public partial class ConnectedAssistantViewModel
{
    private object _externalVersion=new();
    private long _externalRevision;
    private bool _externalExhausted;
    private ToolDescriptor[] _externalDescriptors=[];
    private IReadOnlyList<AssistantExternalSearchChoice> _externalChoices=Array.Empty<AssistantExternalSearchChoice>();
    public IReadOnlyList<AssistantExternalSearchChoice> ExternalSearches => _externalChoices;
    private bool OwnsExternalChoice(AssistantExternalSearchChoice row) => !IsDisposed&&!_rawInputClosed&&!_externalExhausted
        && ReferenceEquals(row.Version,_externalVersion)&&_externalChoices.Any(x=>ReferenceEquals(x,row));
    private bool CanChooseExternal(AssistantExternalSearchChoice row) => OwnsExternalChoice(row)&&!IsBusy&&!IsRunning
        && Session.IsContextReady&&!Session.IsChangingContext&&Provider is {Available:true,SupportsTools:true}
        && row.Descriptor.Available;
    private void AdvanceExternalRevision()
    {
        if(_externalRevision==long.MaxValue){_externalExhausted=true;FormBookkeepingFailure??=new InvalidOperationException("External selection revision is exhausted.");}
        else _externalRevision++;
    }
    internal bool IsExternalSelected(AssistantExternalSearchChoice row) => OwnsExternalChoice(row)&&row.SelectedBacking;
    internal void ChooseExternal(AssistantExternalSearchChoice row,bool value)
    {
        if(!CanChooseExternal(row)||row.SelectedBacking==value)return;
        var publication=CapturePublication();var version=_externalVersion;var revision=_externalRevision;
        bool Current()=>IsCurrentPublication(publication)&&ReferenceEquals(version,_externalVersion)
            && revision==_externalRevision&&CanChooseExternal(row);
        row.Changing();if(!Current())return;
        row.SelectedBacking=value;AdvanceExternalRevision();revision=_externalRevision;
        AdvanceInputRevision();CaptureRawInput();
        if(Current())row.Changed();
    }
    private void RetireExternalBacking()
    {
        _externalVersion=new object();_externalChoices=Array.Empty<AssistantExternalSearchChoice>();
        _externalDescriptors=[];AdvanceExternalRevision();
    }
    // Rebuild actual received metadata as fresh input rows. Old retained row callbacks cannot
    // reselect after a changed prompt/provider/attachment/context, even A→B→A.
    private void ResetExternalChoices(bool dropMetadata=false)
    {
        var next=new object();_externalVersion=next;AdvanceExternalRevision();
        _externalChoices=Array.Empty<AssistantExternalSearchChoice>();
        if(dropMetadata)_externalDescriptors=[];
        var rows=_externalDescriptors.Select(x=>new AssistantExternalSearchChoice(this,next,x)).ToArray();
        _externalChoices=Array.AsReadOnly(rows);AdvanceInputRevision();CaptureRawInput();
        var failures=new PresentationCleanup();
        failures.Attempt(()=>OnPropertyChanging(nameof(ExternalSearches)));
        if(ReferenceEquals(next,_externalVersion))failures.Attempt(()=>OnPropertyChanged(nameof(ExternalSearches)));
        failures.ThrowIfFailed();
    }
    private ExternalSearchRecipient[] CaptureExternalChoices()
    {
        if(_externalExhausted)throw new InvalidDataException(AppText.Get("ui.assistant.external.refresh"));
        var rows=_externalChoices.Where(x=>x.SelectedBacking).ToArray();
        if(rows.Length>8||rows.Any(x=>!OwnsExternalChoice(x)||!x.Descriptor.Available||!CompleteExternal(x.Recipient))
            ||rows.Select(x=>x.Recipient.ConnectorId).Distinct(StringComparer.Ordinal).Count()!=rows.Length
            ||rows.Length>0&&(Provider is not {Available:true,SupportsTools:true}
                ||!Session.IsExternalDependencyAllowed(ExternalDependencyCatalog.ResearchExternalSearchId)))throw new InvalidDataException(AppText.Get("ui.assistant.external.refresh"));
        return rows.Select(x=>x.Recipient with {}).ToArray();
    }
    private static bool CompleteExternal(ExternalSearchRecipient? x) => x is {SchemaVersion:1}
        && ExternalText(x.ConnectorId,40,40)&&x.ConnectorId.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_')
        && ExternalText(x.DisplayName,400,400)&&ExternalText(x.ServerName,100,400)&&ExternalText(x.ServerVersion,100,400)
        && ExternalText(x.ToolName,100,100)&&x.ToolName.All(c=>char.IsAsciiLetterOrDigit(c)||c is '_' or '-' or '.')
        && x.SchemaSha256 is {Length:64}&&x.SchemaSha256.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f')
        && x.ConfigurationSha256 is {Length:64}&&x.ConfigurationSha256.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f')
        && ExternalText(x.Origin,2048,2048)&&RecipientOrigin(x.Origin);
    private static bool ExternalText(string? value,int chars,int bytes)=>value is {Length:>0}&&value.Length<=chars
        && !value.Any(char.IsControl)&&System.Text.Encoding.UTF8.GetByteCount(value)<=bytes;
    internal sealed class ExternalSearchReadWork
    {
        internal Task<ToolDescriptor[]>? OriginalRequest;
        internal ToolDescriptor[]? Returned;
        internal Task? FullTask;
        internal Exception? Failure;
    }
    internal ExternalSearchReadWork? LastExternalSearchRead {get;private set;}
    [RelayCommand] private Task RefreshExternalSearchesAsync()
    {
        if(IsDisposed||IsBusy)return Task.CompletedTask;
        var read=CaptureRead();
        // Mandatory local retirement precedes busy/admission/publication callbacks. A refused
        // refresh cannot leave the original checkbox row's permission selected.
        RetireExternalBacking();AdvanceInputRevision();CaptureRawInput();
        var version=_externalVersion;var work=new ExternalSearchReadWork();LastExternalSearchRead=work;
        read.TargetCurrent=()=>ReferenceEquals(version,_externalVersion)&&!_rawInputClosed&&!_externalExhausted;
        var original=StartRead(read,async(current,client,ct)=>
        {
            try
            {
                // Entry already retired the original backing; these borrowed notifications
                // cannot revive it, including a throwing Changing observer before the GET.
                current.Changing(nameof(ExternalSearches));
                current.Notify(nameof(ExternalSearches));
                if(!Session.IsExternalDependencyAllowed(ExternalDependencyCatalog.ResearchExternalSearchId))
                    throw new NotSupportedException(AppText.Get("ui.external.dependency.search.disabled"));
                work.OriginalRequest=client.GetAsync<ToolDescriptor[]>("api/v1/app-services/mcp",ct);
                var received=await work.OriginalRequest;work.Returned=received;
                ct.ThrowIfCancellationRequested();current.Check();
                if(received is null||received.Length>8||received.Any(x=>x is null||x.Effect!="read-external"||!CompleteExternal(x.ExternalSearch)
                    ||x.Id!="mcp_search_"+x.ExternalSearch!.ConnectorId)
                    ||received.Select(x=>x.Id).Distinct(StringComparer.Ordinal).Count()!=received.Length)throw new InvalidDataException(AppText.Get("ui.assistant.external.refresh"));
                var descriptors=received.Select(x=>x with {ExternalSearch=x.ExternalSearch! with {}}).ToArray();
                var next=new object();var rows=Array.AsReadOnly(descriptors.Select(x=>new AssistantExternalSearchChoice(this,next,x)).ToArray());
                current.Value(nameof(ExternalSearches),_externalChoices,rows,()=>
                {_externalVersion=version=next;_externalDescriptors=descriptors;_externalChoices=rows;AdvanceExternalRevision();AdvanceInputRevision();CaptureRawInput();});
                current.Status(AppText.Get("ui.assistant.external.choose"));
            }
            catch(Exception error){work.Failure??=ReadPublication.UnwrapPresentationFailure(error);throw;}
        },true,retainOriginalBusyOwner:true);
        work.FullTask=original;return original;
    }
}

public sealed class AssistantExternalSearchChoice:ObservableObject
{
    private readonly ConnectedAssistantViewModel _owner;
    internal AssistantExternalSearchChoice(ConnectedAssistantViewModel owner,object version,ToolDescriptor descriptor)
    {_owner=owner;Version=version;Descriptor=descriptor;}
    internal object Version {get;}
    internal ToolDescriptor Descriptor {get;}
    internal bool SelectedBacking;
    public ExternalSearchRecipient Recipient=>Descriptor.ExternalSearch!;
    public bool Available=>Descriptor.Available;
    public string? UnavailableReason=>Descriptor.UnavailableReason;
    public bool IsSelected {get=>_owner.IsExternalSelected(this);set=>_owner.ChooseExternal(this,value);}
    internal void Changing()=>OnPropertyChanging(nameof(IsSelected));
    internal void Changed()=>OnPropertyChanged(nameof(IsSelected));
}

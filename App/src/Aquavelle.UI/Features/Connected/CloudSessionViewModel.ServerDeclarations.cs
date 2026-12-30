// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.ComponentModel;
using System.Text.Json;
using Innvt.Framework.Avalonia.Presentation;
using Aquavelle.Platform.Client;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;
using CommunityToolkit.Mvvm.Input;

namespace Aquavelle.UI.Features.Connected;
public sealed record ServerDeclarationRow(string AreaId, string Declaration);
public partial class CloudSessionViewModel
{
    private static readonly IReadOnlyList<ServerDeclarationRow> UnknownServerDeclarations = Array.AsReadOnly(
        ServerCapabilitiesDto.AreaIds.Select(id => new ServerDeclarationRow(id, "unknown")).ToArray());
    private IReadOnlyList<ServerDeclarationRow> _serverDeclarations = UnknownServerDeclarations;
    private Func<bool>? _serverDeclarationsCurrent;
    private object _serverDeclarationsInput = new();
    private string _serverDeclarationGateway = "", _serverDeclarationState = "idle";
    private bool _serverDeclarationsObservingContext;
    internal Func<Uri, CancellationToken, Task<ServerCapabilitiesDto>> ReadServerDeclarations { get; set; } = PlatformClient.ReadServerCapabilitiesAsync;
    internal Exception? FirstServerDeclarationFailure { get; private set; }
    public IReadOnlyList<ServerDeclarationRow> ServerDeclarations => _serverDeclarationsCurrent?.Invoke() == true ? _serverDeclarations : UnknownServerDeclarations;
    public string ServerDeclarationGateway => _serverDeclarationsCurrent?.Invoke() == true ? _serverDeclarationGateway : "";
    public string ServerDeclarationState => _serverDeclarationsCurrent?.Invoke() == true ? _serverDeclarationState : "idle";
    private void OnServerDeclarationContextChanged(object? sender, EventArgs args)
    {
        _serverDeclarationsInput = new(); _serverDeclarationsCurrent = null;
        _serverDeclarations = UnknownServerDeclarations; _serverDeclarationGateway = ""; _serverDeclarationState = "idle";
        var cleanup = new PresentationCleanup();
        cleanup.Attempt(() => OnPropertyChanged(nameof(ServerDeclarations)));
        cleanup.Attempt(() => OnPropertyChanged(nameof(ServerDeclarationGateway)));
        cleanup.Attempt(() => OnPropertyChanged(nameof(ServerDeclarationState)));
        cleanup.ThrowIfFailed();
    }
    private void OnServerDeclarationSelectionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(Account) or nameof(CurrentProfile) or nameof(ContextName)
            or nameof(IsConfigured) or nameof(IsLocalOnly)
            || args.PropertyName == nameof(IsBusy) && !IsBusy && _serverDeclarationsCurrent is { } captured && !captured())
            OnServerDeclarationContextChanged(sender, EventArgs.Empty);
    }
    [RelayCommand] private Task CheckServerDeclarationsAsync()
    {
        if (_disposed || _stopping) return Task.CompletedTask;
        var input = _serverDeclarationsInput = new();
        var client = Client; var options = _options; var source = ReadServerDeclarations;
        var generation = _sessionGeneration; var context = ContextVersion; var publication = _authorityPublicationVersion;
        var account = _account; var profile = _currentProfile; var localOnly = IsLocalOnly;
        bool Current() => !_disposed && !_stopping && ReferenceEquals(input, _serverDeclarationsInput)
            && ReferenceEquals(client, Client) && ReferenceEquals(options, _options) && ReferenceEquals(source, ReadServerDeclarations)
            && generation == _sessionGeneration && context == ContextVersion && publication == _authorityPublicationVersion
            && ReferenceEquals(account, _account) && ReferenceEquals(profile, _currentProfile) && localOnly == IsLocalOnly;
        void Publish(string state, IReadOnlyList<ServerDeclarationRow>? rows = null)
        {
            if (!Current()) return;
            OnPropertyChanging(nameof(ServerDeclarations)); if (!Current()) return;
            _serverDeclarationsCurrent = Current; _serverDeclarations = rows ?? UnknownServerDeclarations;
            _serverDeclarationGateway = options?.Gateway ?? ""; _serverDeclarationState = state;
            OnPropertyChanged(nameof(ServerDeclarations)); if (!Current()) return;
            OnPropertyChanged(nameof(ServerDeclarationGateway)); if (!Current()) return;
            OnPropertyChanged(nameof(ServerDeclarationState));
        }
        return ConnectedFeatureViewModel.StartOwned(_operations, () => RunCoreAsync(async ct =>
        {
            if (!Current()) return;
            if (!_serverDeclarationsObservingContext)
            {
                ContextChanged += OnServerDeclarationContextChanged;
                PropertyChanged += OnServerDeclarationSelectionChanged;
                _serverDeclarationsObservingContext = true; // Same owner/event lifetime; no remote subscription or automatic read.
            }
            if (client is null || options is null || localOnly) { Publish("not-connected"); return; }
            Publish("checking"); if (!Current()) return;
            try
            {
                var originalTask = source(new Uri(options.Gateway), ct);
                var received = await originalTask; ct.ThrowIfCancellationRequested(); if (!Current()) return;
                var accepted = ServerCapabilitiesDto.CopySupported(received);
                var rows = Array.AsReadOnly(accepted.Areas.Select(row => new ServerDeclarationRow(row.AreaId, row.Declaration)).ToArray());
                Publish("received", rows);
            }
            catch (PlatformApiException error) when (error.StatusCode == HttpStatusCode.NotFound)
            { FirstServerDeclarationFailure ??= error; Publish("unknown"); }
            catch (Exception error) when (error is JsonException or NotSupportedException or InvalidDataException)
            { FirstServerDeclarationFailure ??= error; Publish("unsupported"); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { Publish("cancelled"); throw; }
            catch (Exception error)
            { FirstServerDeclarationFailure ??= error; Publish("unavailable"); }
        }, error => FirstServerDeclarationFailure ??= error, Current), RecordOperationFailure);
    }
}

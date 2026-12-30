// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Aquavelle.Application.Services;
using Aquavelle.Assistant.Core;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Localization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.AI.Abstractions;
using Innvt.Framework.AI.Ava;

namespace Aquavelle.UI.Features.Connected;

/// <summary>
/// Portable R917 session-scoped workspace-owner consent presentation model.
/// Holds no durable consent across launches, defaults off, fences connected sign-out and
/// workspace transitions, and explicitly discloses that consent grants no inference or egress authority.
/// </summary>
public partial class WorkspaceOwnerConsentViewModel : ObservableObject, IDisposable, IAsyncDisposable
{
    private readonly CloudSessionViewModel _session;
    private readonly WorkspaceOwnerConsentController _controller;
    private readonly IVisualEnvironment? _visualEnvironment;
    private readonly bool _ownsController;
    private readonly bool _ownsMemKernelStore;
    private readonly string? _configuredStateDirectory;
    private readonly AiLocalModelCacheLocation? _cacheLocation;
    private readonly object _drainGate = new();
    private WorkspaceIncarnation _incarnation;
    private Task? _lastTrackedDrain;
    private bool _lastVisualObservationCurrent;
    private bool _hadSignedInConnectedContext;
    private Guid? _lastConnectedAccountId;
    private Guid? _lastConnectedProfileId;
    private bool _disposed;
    private bool _memKernelDisposed;

    public WorkspaceOwnerConsentViewModel(
        CloudSessionViewModel session,
        WorkspaceOwnerConsentController? controller = null,
        string? initialWorkspacePath = null,
        string? initialWorkspaceLabel = null,
        string? initialStateDirectory = null,
        IVisualEnvironment? visualEnvironment = null,
        LocalStorageIdentity? storageIdentity = null,
        CanonicalLocalInstanceRoleBinding? localInstanceRoleBinding = null,
        IAiCloudCredentialProvider? cloudCredentialProvider = null,
        IAiLocalModelCachePathResolver? cachePathResolver = null,
        IMemKernelStore? memKernelStore = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _visualEnvironment = visualEnvironment;
        _lastVisualObservationCurrent = visualEnvironment?.Snapshot.IsObservationCurrent ?? false;
        _ownsController = controller is null;
        _controller = controller ?? new WorkspaceOwnerConsentController();
        _ownsMemKernelStore = memKernelStore is null;
        MemKernelStore = memKernelStore ?? AvaMemKernelStore.CreateInMemory(new MemKernelStoreConfig(Namespace: "aquavelle-workspace"));
        _configuredStateDirectory = string.IsNullOrWhiteSpace(initialStateDirectory)
            ? null
            : Path.GetFullPath(initialStateDirectory.Trim());

        var path = string.IsNullOrWhiteSpace(initialWorkspacePath)
            ? Path.Combine(
                storageIdentity?.DataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aquavelle"),
                "session-workspace")
            : initialWorkspacePath;
        var label = string.IsNullOrWhiteSpace(initialWorkspaceLabel)
            ? AppText.Get("nav.local.context")
            : initialWorkspaceLabel;

        var effectiveRoleBinding = localInstanceRoleBinding ?? CreateRoleBinding(storageIdentity);
        var effectiveCacheResolver = cachePathResolver ?? AvaLocalModelCachePathResolver.Instance;
        _cacheLocation = effectiveRoleBinding is not null
            ? effectiveCacheResolver.Resolve(effectiveRoleBinding)
            : null;

        _incarnation = new WorkspaceIncarnation(path, label);
        _controller.NotifyWorkspaceChanged(_incarnation);
        _workspacePath = _incarnation.WorkspacePath;
        _workspaceLabel = _incarnation.WorkspaceLabel;

        CaptureConnectedContextBaseline();
        ConsentedAiClient = new ConsentedUnifiedAiClient(
            controller: _controller,
            incarnationProvider: () => _incarnation,
            configurationProvider: BuildConfigurationSnapshot,
            stateDirectoryProvider: () => ResolveStateDirectory(null),
            cloudEscalationAllowed: () => AllowCloudAiEscalation && _controller.CurrentMode == WorkspaceOwnerMode.LinkedConnectedSession,
            reportedHardwareTier: _reportedHardwareTier,
            localInstanceRoleBinding: effectiveRoleBinding,
            cloudCredentialProvider: cloudCredentialProvider,
            cachePathResolver: effectiveCacheResolver,
            preferNativeSystem1Guard: true,
            memKernelStore: MemKernelStore);
        Intelligence = new AquavelleWorkspaceIntelligenceService(ConsentedAiClient);
        _session.PropertyChanged += OnSessionPropertyChanged;
        _session.ContextChanged += OnSessionContextChanged;
        if (_visualEnvironment is not null)
            _visualEnvironment.Changed += OnVisualEnvironmentChanged;
        SyncState();
    }

    public WorkspaceOwnerConsentController Controller => _controller;
    public ConsentedUnifiedAiClient ConsentedAiClient { get; }
    public IUnifiedAiClient UnifiedAiClient => ConsentedAiClient;
    public AquavelleWorkspaceIntelligenceService Intelligence { get; }
    public IMemKernelStore MemKernelStore { get; }
    public AiLocalModelCacheLocation? LocalModelCacheLocation => ConsentedAiClient.ResolvedCacheLocation;
    public IAiCloudCredentialProvider CloudCredentialProvider => ConsentedAiClient.CredentialProvider;
    public IAiLocalModelCachePathResolver LocalModelCachePathResolver => ConsentedAiClient.CachePathResolver;

    private static CanonicalLocalInstanceRoleBinding? CreateRoleBinding(LocalStorageIdentity? storageIdentity)
    {
        if (storageIdentity is null)
            return null;

        var role = string.Equals(storageIdentity.Channel, "development", StringComparison.Ordinal)
            ? LocalInstanceRole.Development
            : LocalInstanceRole.Installed;
        var hostKind = OperatingSystem.IsAndroid() || OperatingSystem.IsIOS()
            ? LocalInstanceHostKind.Mobile
            : LocalInstanceHostKind.Desktop;

        return new CanonicalLocalInstanceRoleBinding(
            role: role,
            hostKind: hostKind,
            hostIdentifier: "aquavelle-app",
            absoluteProfileDirectory: storageIdentity.DataDirectory,
            persistentLockLeaf: ".instance.lock");
    }

    [ObservableProperty] private string _workspaceLabel = string.Empty;
    [ObservableProperty] private string _workspacePath = string.Empty;
    [ObservableProperty] private string _destination = "local-ava-session";
    [ObservableProperty] private string _profileLabel = "Local workspace assistant profile";
    [ObservableProperty] private string _role = "workspace-assistant-config";
    [ObservableProperty] private string _provider = "none-bundled";
    [ObservableProperty] private string _instructions = string.Empty;
    [ObservableProperty] private string _narrowingJson = "{}";
    [ObservableProperty] private string _changedFieldsSummary = "ProfileLabel, Role, Provider, Destination";
    [ObservableProperty] private bool _useLinkedConnectedActor;
    [ObservableProperty] private bool _allowNativeHostProbe;
    [ObservableProperty] private bool _allowCloudAiEscalation;
    [ObservableProperty] private AiHardwareTier _reportedHardwareTier = AiHardwareTier.DesktopUnifiedMemory;
    [ObservableProperty] private AiExecutionRoutingMode _activeAiRoutingMode;

    [ObservableProperty] private string _status = string.Empty;
    [ObservableProperty] private WorkspaceOwnerConsentStatus _consentStatus;
    [ObservableProperty] private WorkspaceOwnerMode _consentMode;
    [ObservableProperty] private long _currentEpoch;
    [ObservableProperty] private bool _isConsentActive;
    [ObservableProperty] private string _nativeCapabilitiesSummary = string.Empty;
    [ObservableProperty] private bool _isNativeV03Negotiated;
    [ObservableProperty] private string _availableNativeProviders = string.Empty;
    [ObservableProperty] private bool _hasActiveNativeHost;

    public string PromptTitle => AppText.Get("ui.assistant.owner.consent.title");
    public string SessionExplanation => AppText.Get("ui.assistant.owner.consent.explanation");
    public string ScopeDisclosure => AppText.Get("ui.assistant.owner.consent.scope");

    public void UpdateWorkspaceIncarnation(string workspacePath, string workspaceLabel)
    {
        if (_disposed)
            return;

        _incarnation = new WorkspaceIncarnation(workspacePath, workspaceLabel);
        _controller.NotifyWorkspaceChanged(_incarnation);
        TrackDetachedDrain();
        WorkspacePath = _incarnation.WorkspacePath;
        WorkspaceLabel = _incarnation.WorkspaceLabel;
        SyncState();
    }

    [RelayCommand]
    private void AllowForSession()
    {
        if (_disposed)
            return;

        if (_visualEnvironment is { Snapshot.IsActive: false })
        {
            Status = "Workspace window or application is inactive; cannot grant native workspace consent while inactive.";
            SyncState(preserveStatus: true);
            return;
        }

        ConnectedOwnerActor? connectedActor = null;
        var mode = WorkspaceOwnerMode.LocalDeviceSession;
        if (UseLinkedConnectedActor)
        {
            if (!_session.IsSignedIn || _session.Account is null || _session.CurrentProfile is null
                || _session.IsChangingContext || !_session.IsContextReady
                || !Uri.TryCreate(_session.ConfiguredGateway, UriKind.Absolute, out var gatewayUri))
            {
                Status = AppText.Get("ui.assistant.owner.consent.connected.required");
                SyncState(preserveStatus: true);
                return;
            }

            mode = WorkspaceOwnerMode.LinkedConnectedSession;
            connectedActor = new ConnectedOwnerActor(
                _session.Account.AccountId,
                _session.CurrentProfile.Id,
                gatewayUri,
                _session.ContextVersion,
                0);
        }

        CaptureConnectedContextBaseline();
        var snapshot = BuildConfigurationSnapshot();
        var result = _controller.TryGrantSessionConsent(
            mode: mode,
            incarnation: _incarnation,
            configuration: snapshot,
            connectedActor: connectedActor,
            allowNativeHostProbe: AllowNativeHostProbe);
        TrackDetachedDrain();

        Status = result.Detail;
        SyncState(preserveStatus: true);
    }

    internal void EnsureConnectedTransitionDrained()
    {
        if (!_disposed)
            TrackDetachedDrain();
    }

    internal void RevokeForContextTransition(string? reason = null)
    {
        if (_disposed)
            return;

        if (_controller.IsActive || _controller.HasActiveManagedHost || _controller.LastNativeCapabilities is not null)
        {
            _controller.RevokeAccess(reason);
            TrackDetachedDrain();
            SyncStateOnDispatcherIfNeeded(preserveStatus: false);
        }
    }

    [RelayCommand]
    private void DenyNotNow()
    {
        if (_disposed)
            return;

        var result = _controller.DenyForNow();
        Status = result.Detail;
        SyncState(preserveStatus: true);
    }

    [RelayCommand]
    private void RevokeAccess()
    {
        if (_disposed)
            return;

        var result = _controller.RevokeAccess();
        TrackDetachedDrain();
        Status = result.Detail;
        SyncState(preserveStatus: true);
    }

    [RelayCommand]
    private async Task RefreshNativeCapabilitiesAsync()
    {
        if (_disposed)
            return;

        var snapshot = BuildConfigurationSnapshot();
        if (!_controller.TryAuthorizeOperation("capabilities-refresh", _incarnation, snapshot, out var binding, out var authReason) ||
            binding is null)
        {
            Status = authReason;
            SyncState(preserveStatus: true);
            return;
        }

        var stateDir = ResolveStateDirectory(null);
        Directory.CreateDirectory(stateDir);

        var result = await _controller.TryQueryNativeCapabilitiesAsync(binding, stateDir);
        if (_disposed)
            return;

        Status = result.Detail ?? (result.Capabilities is not null
            ? FormatCapabilitiesSummary(result.Capabilities)
            : AppText.Get("ui.assistant.owner.consent.capabilities.unavailable"));
        SyncState(preserveStatus: true);
    }

    [RelayCommand]
    private async Task UnloadLocalBrainAsync()
    {
        if (_disposed)
            return;

        var unloaded = await ConsentedAiClient.UnloadLocalBrainAsync(CancellationToken.None);
        if (_disposed)
            return;

        Status = unloaded
            ? "Unloaded active Ava Core local brain models cleanly."
            : "No active Ava Core local brain session was loaded.";
        SyncState(preserveStatus: true);
    }

    public Task<WorkspaceOwnerManagedRunResult> RunLocalConsentedTurnAsync(
        string prompt,
        string? stateDirectory = null,
        CancellationToken ct = default)
        => RunLocalConsentedTurnAsync(prompt, attachments: null, stateDirectory: stateDirectory, ct: ct);

    public async Task<WorkspaceOwnerManagedRunResult> RunLocalConsentedTurnAsync(
        string prompt,
        IReadOnlyList<WorkspaceOwnerAttachmentInfo>? attachments,
        string? stateDirectory = null,
        CancellationToken ct = default)
    {
        if (_disposed)
        {
            return new(
                Admitted: false,
                ConsentStatus: _controller.CurrentStatus,
                RuntimeOpenInvoked: false,
                LeaseRemainedCurrentAfterEntry: false,
                Provider: Provider,
                WorkspaceId: null,
                SessionId: null,
                RunId: null,
                OutputText: string.Empty,
                Completion: null,
                Detail: "Workspace consent view-model has been disposed.");
        }

        if (string.IsNullOrWhiteSpace(prompt))
        {
            var requiredMessage = AppText.Get("ui.assistant.owner.consent.local.prompt.required");
            Status = requiredMessage;
            SyncState(preserveStatus: true);
            return new(
                Admitted: false,
                ConsentStatus: _controller.CurrentStatus,
                RuntimeOpenInvoked: false,
                LeaseRemainedCurrentAfterEntry: false,
                Provider: Provider,
                WorkspaceId: null,
                SessionId: null,
                RunId: null,
                OutputText: string.Empty,
                Completion: null,
                Detail: requiredMessage);
        }

        var snapshot = BuildConfigurationSnapshot();
        if (!_controller.TryAuthorizeOperation("local-managed-turn", _incarnation, snapshot, out var binding, out var authReason) ||
            binding is null)
        {
            Status = authReason;
            SyncState(preserveStatus: true);
            return new(
                Admitted: false,
                ConsentStatus: _controller.CurrentStatus,
                RuntimeOpenInvoked: false,
                LeaseRemainedCurrentAfterEntry: false,
                Provider: snapshot.Provider,
                WorkspaceId: null,
                SessionId: null,
                RunId: null,
                OutputText: string.Empty,
                Completion: null,
                Detail: authReason);
        }

        var effectiveStateDir = ResolveStateDirectory(stateDirectory);
        Directory.CreateDirectory(effectiveStateDir);
        Directory.CreateDirectory(_incarnation.WorkspacePath);

        var result = await _controller.TryRunConsentedManagedTurnAsync(
            binding,
            effectiveStateDir,
            _incarnation.WorkspacePath,
            prompt,
            attachments: attachments,
            onEvent: null,
            baseDirectory: null,
            ct: ct);

        if (!_disposed)
        {
            Status = result.Detail ?? string.Empty;
            SyncState(preserveStatus: true);
        }

        return result;
    }

    public async Task DrainNativeHostAsync(CancellationToken ct = default)
    {
        Task? tracked;
        lock (_drainGate)
        {
            tracked = _lastTrackedDrain;
        }

        if (tracked is not null)
        {
            await (ct.CanBeCanceled ? tracked.WaitAsync(ct) : tracked).ConfigureAwait(false);
        }

        await _controller.DrainDetachedHostsAsync(ct).ConfigureAwait(false);
        SyncStateOnDispatcherIfNeeded(preserveStatus: true);
    }

    private AssistantConfigurationReviewSnapshot BuildConfigurationSnapshot()
    {
        var fields = (ChangedFieldsSummary ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new AssistantConfigurationReviewSnapshot(
            workspacePath: _incarnation.WorkspacePath,
            workspaceLabel: _incarnation.WorkspaceLabel,
            destination: string.IsNullOrWhiteSpace(Destination) ? "local-ava-session" : Destination,
            profileLabel: string.IsNullOrWhiteSpace(ProfileLabel) ? _incarnation.WorkspaceLabel : ProfileLabel,
            role: Role,
            provider: Provider,
            instructions: Instructions,
            narrowingJson: NarrowingJson,
            changedFields: fields);
    }

    private string ResolveStateDirectory(string? explicitStateDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitStateDirectory))
            return Path.GetFullPath(explicitStateDirectory.Trim());

        if (!string.IsNullOrWhiteSpace(_configuredStateDirectory))
            return _configuredStateDirectory;

        if (_cacheLocation is not null)
            return _cacheLocation.AvaStateDirectory;

        var parentDir = Path.GetDirectoryName(_incarnation.WorkspacePath);
        var leaf = Path.GetFileName(_incarnation.WorkspacePath);
        return string.IsNullOrWhiteSpace(parentDir)
            ? Path.Combine(_incarnation.WorkspacePath, ".ava-state")
            : Path.Combine(parentDir, $"{leaf}-ava-state");
    }

    private void OnVisualEnvironmentChanged(object? sender, EventArgs args)
    {
        if (_disposed || _visualEnvironment is null)
            return;

        var snapshot = _visualEnvironment.Snapshot;
        var wasObservationCurrent = _lastVisualObservationCurrent;
        _lastVisualObservationCurrent = snapshot.IsObservationCurrent;

        var becameInactive = !snapshot.IsActive;
        var lostPrivacyObservation = wasObservationCurrent && !snapshot.IsObservationCurrent;
        if (!becameInactive && !lostPrivacyObservation)
            return;

        var reason = becameInactive
            ? "Application or window became inactive; active workspace consent revoked."
            : "Visual environment privacy observation is no longer current; active workspace consent revoked.";

        if (_controller.IsActive || _controller.HasActiveManagedHost || _controller.LastNativeCapabilities is not null)
        {
            _controller.RevokeAccess(reason);
            TrackDetachedDrain();
            SyncStateOnDispatcherIfNeeded(preserveStatus: false);
        }
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_disposed || args.PropertyName is not (
            nameof(CloudSessionViewModel.Account) or
            nameof(CloudSessionViewModel.CurrentProfile) or
            nameof(CloudSessionViewModel.ConfiguredGateway) or
            nameof(CloudSessionViewModel.IsSignedIn) or
            nameof(CloudSessionViewModel.IsChangingContext) or
            nameof(CloudSessionViewModel.IsContextReady)))
        {
            return;
        }

        ForwardConnectedActor();
    }

    private void OnSessionContextChanged(object? sender, EventArgs args)
    {
        if (!_disposed)
            ForwardConnectedActor();
    }

    private void CaptureConnectedContextBaseline()
    {
        _hadSignedInConnectedContext = _session.IsSignedIn &&
                                       _session.Account is not null &&
                                       _session.CurrentProfile is not null;
        _lastConnectedAccountId = _session.Account?.AccountId;
        _lastConnectedProfileId = _session.CurrentProfile?.Id;
    }

    private void ForwardConnectedActor()
    {
        Uri? gatewayUri = null;
        var hasSignedInActor = !_session.IsDisposed &&
                               _session.IsSignedIn &&
                               _session.Account is not null &&
                               _session.CurrentProfile is not null &&
                               Uri.TryCreate(_session.ConfiguredGateway, UriKind.Absolute, out gatewayUri);

        ConnectedOwnerActor? actor = hasSignedInActor && !_session.IsChangingContext && _session.IsContextReady
            ? new ConnectedOwnerActor(
                _session.Account!.AccountId,
                _session.CurrentProfile!.Id,
                gatewayUri!,
                _session.ContextVersion,
                0)
            : null;

        var signedOutOrCleared = _hadSignedInConnectedContext &&
                                 (_session.IsDisposed || !_session.IsSignedIn || _session.Account is null || _session.CurrentProfile is null);
        var profileOrAccountSwitched = _hadSignedInConnectedContext &&
                                       hasSignedInActor &&
                                       ((_lastConnectedAccountId is { } prevAcct && prevAcct != _session.Account!.AccountId) ||
                                        (_lastConnectedProfileId is { } prevProf && prevProf != _session.CurrentProfile!.Id));

        if ((signedOutOrCleared || _session.IsDisposed) &&
            _controller.IsActive &&
            _controller.CurrentMode == WorkspaceOwnerMode.LocalDeviceSession)
        {
            _controller.RevokeAccess("Connected session cleared or signed out; active workspace consent revoked.");
        }
        else if (profileOrAccountSwitched &&
                 _controller.IsActive &&
                 _controller.CurrentMode == WorkspaceOwnerMode.LocalDeviceSession)
        {
            _controller.RevokeAccess("Connected profile or account switched; active workspace consent revoked.");
        }

        _controller.NotifyConnectedContextChanged(actor);
        if (hasSignedInActor)
        {
            _hadSignedInConnectedContext = true;
            _lastConnectedAccountId = _session.Account!.AccountId;
            _lastConnectedProfileId = _session.CurrentProfile!.Id;
        }
        else if (!_session.IsSignedIn || _session.Account is null || _session.CurrentProfile is null || _session.IsDisposed)
        {
            _hadSignedInConnectedContext = false;
            _lastConnectedAccountId = null;
            _lastConnectedProfileId = null;
        }

        TrackDetachedDrain();
        SyncStateOnDispatcherIfNeeded(preserveStatus: false);
    }

    private void TrackDetachedDrain()
    {
        var drainTask = _controller.DrainDetachedHostsAsync(CancellationToken.None);
        ObserveBackgroundDrainFault(drainTask);
        lock (_drainGate)
        {
            _lastTrackedDrain = _lastTrackedDrain is { IsCompleted: false } prior
                ? AwaitBothDrainsAsync(prior, drainTask)
                : drainTask;
        }
    }

    private static async Task AwaitBothDrainsAsync(Task first, Task second)
    {
        await first.ConfigureAwait(false);
        await second.ConfigureAwait(false);
    }

    private static void ObserveBackgroundDrainFault(Task drainTask)
    {
        if (drainTask.IsCompleted)
        {
            if (drainTask.IsFaulted)
                _ = drainTask.Exception;
            return;
        }

        _ = drainTask.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void SyncStateOnDispatcherIfNeeded(bool preserveStatus)
    {
        if (_disposed)
            return;

        if (Avalonia.Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed)
                    SyncState(preserveStatus);
            });
            return;
        }

        SyncState(preserveStatus);
    }

    private void SyncState(bool preserveStatus = false)
    {
        ConsentStatus = _controller.CurrentStatus;
        ConsentMode = _controller.CurrentMode;
        CurrentEpoch = _controller.CurrentEpoch;
        IsConsentActive = _controller.IsActive;
        HasActiveNativeHost = _controller.HasActiveManagedHost;
        if (_controller.CurrentMode != WorkspaceOwnerMode.LinkedConnectedSession && AllowCloudAiEscalation)
            AllowCloudAiEscalation = false;
        ActiveAiRoutingMode = ComputeActiveAiRoutingMode();
        SyncCapabilitiesProjection(_controller.LastNativeCapabilities);
        if (!preserveStatus)
            Status = _controller.LastDetail;
    }

    partial void OnAllowCloudAiEscalationChanged(bool value)
    {
        if (_disposed)
            return;
        if (value && ConsentMode != WorkspaceOwnerMode.LinkedConnectedSession)
        {
            AllowCloudAiEscalation = false;
            return;
        }
        ActiveAiRoutingMode = ComputeActiveAiRoutingMode();
    }

    partial void OnUseLinkedConnectedActorChanged(bool value)
    {
        if (!_disposed && !value && AllowCloudAiEscalation)
            AllowCloudAiEscalation = false;
    }

    private AiExecutionRoutingMode ComputeActiveAiRoutingMode() =>
        !_controller.IsActive
            ? AiExecutionRoutingMode.Unspecified
            : _controller.CurrentMode == WorkspaceOwnerMode.LinkedConnectedSession && AllowCloudAiEscalation
                ? AiExecutionRoutingMode.HybridWithPiiGuard
                : AiExecutionRoutingMode.OfflineOnly;

    private void SyncCapabilitiesProjection(AvaCapabilitiesListResult? capabilities)
    {
        if (capabilities is null)
        {
            IsNativeV03Negotiated = false;
            AvailableNativeProviders = string.Empty;
            NativeCapabilitiesSummary = string.Empty;
            return;
        }

        IsNativeV03Negotiated = capabilities.EvaCapabilitiesProtocol?.SupportsV03 == true;
        AvailableNativeProviders = string.Join(", ", capabilities.Providers.Keys.OrderBy(static key => key, StringComparer.Ordinal));
        NativeCapabilitiesSummary = FormatCapabilitiesSummary(capabilities);
    }

    private static string FormatCapabilitiesSummary(AvaCapabilitiesListResult capabilities)
    {
        var protocol = capabilities.EvaCapabilitiesProtocol;
        var versionLabel = protocol is { SupportsV03: true } ? "0.3" : "0.2";
        var providersLabel = capabilities.Providers.Count == 0
            ? "none"
            : string.Join(", ", capabilities.Providers.Keys.OrderBy(static key => key, StringComparer.Ordinal));
        return $"Protocol {versionLabel} · Providers: {providersLabel} · Tools: {capabilities.Tools.Count} · Autonomy: {capabilities.Autonomy ?? "unspecified"}";
    }

    public void Dispose()
    {
        if (!BeginDisposeCore())
            return;
        if (_ownsMemKernelStore && !_memKernelDisposed)
        {
            _memKernelDisposed = true;
            var disposeTask = MemKernelStore.DisposeAsync();
            if (!disposeTask.IsCompleted)
                _ = disposeTask.AsTask();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _ = BeginDisposeCore();
        if (_ownsController)
            await _controller.DisposeAsync().ConfigureAwait(false);
        if (_ownsMemKernelStore && !_memKernelDisposed)
        {
            _memKernelDisposed = true;
            await MemKernelStore.DisposeAsync().ConfigureAwait(false);
        }
        await DrainNativeHostAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private bool BeginDisposeCore()
    {
        if (_disposed)
            return false;

        _disposed = true;
        _session.PropertyChanged -= OnSessionPropertyChanged;
        _session.ContextChanged -= OnSessionContextChanged;
        if (_visualEnvironment is not null)
            _visualEnvironment.Changed -= OnVisualEnvironmentChanged;
        if (_ownsController)
        {
            _controller.Dispose();
            TrackDetachedDrain();
        }
        SyncState();
        return true;
    }
}

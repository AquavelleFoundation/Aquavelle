// SPDX-License-Identifier: MPL-2.0
using System.Text;
using System.Text.Json;
using Innvt.Framework.AI.Ava;

namespace Aquavelle.Assistant.Core;

public enum WorkspaceOwnerMode
{
    None = 0,
    LocalDeviceSession = 1,
    LinkedConnectedSession = 2,
}

public enum WorkspaceOwnerConsentStatus
{
    DefaultOff = 0,
    DeniedNotNow = 1,
    HostNotQualified = 2,
    Active = 3,
    Revoked = 4,
    InvalidatedByTransition = 5,
    Disposed = 6,
    EpochExhausted = 7,
}

/// <summary>
/// Distinct live store/workspace opening incarnation. Closing and reopening the same path produces a new
/// incarnation so previously issued session leases fail currentness immediately.
/// </summary>
public sealed class WorkspaceIncarnation
{
    public WorkspaceIncarnation(string workspacePath, string workspaceLabel)
    {
        if (string.IsNullOrWhiteSpace(workspacePath))
            throw new ArgumentException("Workspace path must be non-empty.", nameof(workspacePath));
        if (string.IsNullOrWhiteSpace(workspaceLabel))
            throw new ArgumentException("Workspace label must be non-empty.", nameof(workspaceLabel));

        WorkspacePath = Path.GetFullPath(workspacePath.Trim());
        WorkspaceLabel = workspaceLabel.Trim();
        IncarnationToken = new object();
    }

    public string WorkspacePath { get; }
    public string WorkspaceLabel { get; }
    internal object IncarnationToken { get; }
}

/// <summary>
/// Verified connected session actor snapshot optionally associated alongside local workspace ownership.
/// Never fabricated from display preferences or client DTO constructors alone.
/// </summary>
public sealed record ConnectedOwnerActor
{
    public ConnectedOwnerActor(
        Guid accountId,
        Guid profileId,
        Uri configuredGateway,
        long contextVersion,
        long actorPublicationRevision)
    {
        if (accountId == Guid.Empty)
            throw new ArgumentException("Connected account identity must be non-empty.", nameof(accountId));
        if (profileId == Guid.Empty)
            throw new ArgumentException("Connected profile identity must be non-empty.", nameof(profileId));
        ArgumentNullException.ThrowIfNull(configuredGateway);
        if (!configuredGateway.IsAbsoluteUri)
            throw new ArgumentException("Connected gateway must be an absolute URI.", nameof(configuredGateway));
        if (contextVersion < 0)
            throw new ArgumentOutOfRangeException(nameof(contextVersion));
        if (actorPublicationRevision < 0)
            throw new ArgumentOutOfRangeException(nameof(actorPublicationRevision));

        AccountId = accountId;
        ProfileId = profileId;
        ConfiguredGateway = configuredGateway;
        ContextVersion = contextVersion;
        ActorPublicationRevision = actorPublicationRevision;
    }

    public Guid AccountId { get; }
    public Guid ProfileId { get; }
    public Uri ConfiguredGateway { get; }
    public long ContextVersion { get; }
    public long ActorPublicationRevision { get; }
}

/// <summary>
/// Immutable reviewed assistant configuration/profile fields authorized for a single session enrollment.
/// </summary>
public sealed record AssistantConfigurationReviewSnapshot
{
    public AssistantConfigurationReviewSnapshot(
        string workspacePath,
        string workspaceLabel,
        string destination,
        string profileLabel,
        string role,
        string provider,
        string instructions,
        string narrowingJson,
        IReadOnlyList<string> changedFields)
    {
        if (string.IsNullOrWhiteSpace(workspacePath))
            throw new ArgumentException("Reviewed workspace path must be non-empty.", nameof(workspacePath));
        if (string.IsNullOrWhiteSpace(workspaceLabel))
            throw new ArgumentException("Reviewed workspace label must be non-empty.", nameof(workspaceLabel));
        if (string.IsNullOrWhiteSpace(destination))
            throw new ArgumentException("Reviewed destination must be non-empty.", nameof(destination));
        if (string.IsNullOrWhiteSpace(profileLabel))
            throw new ArgumentException("Reviewed profile label must be non-empty.", nameof(profileLabel));

        WorkspacePath = Path.GetFullPath(workspacePath.Trim());
        WorkspaceLabel = workspaceLabel.Trim();
        Destination = destination.Trim();
        ProfileLabel = profileLabel.Trim();
        Role = (role ?? string.Empty).Trim();
        Provider = (provider ?? string.Empty).Trim();
        Instructions = (instructions ?? string.Empty).Trim();
        NarrowingJson = (narrowingJson ?? "{}").Trim();
        ChangedFields = Array.AsReadOnly((changedFields ?? Array.Empty<string>())
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item.Trim())
            .ToArray());
    }

    public string WorkspacePath { get; }
    public string WorkspaceLabel { get; }
    public string Destination { get; }
    public string ProfileLabel { get; }
    public string Role { get; }
    public string Provider { get; }
    public string Instructions { get; }
    public string NarrowingJson { get; }
    public IReadOnlyList<string> ChangedFields { get; }

    public bool StructuralEquals(AssistantConfigurationReviewSnapshot? other) =>
        other is not null
        && string.Equals(WorkspacePath, other.WorkspacePath, StringComparison.Ordinal)
        && string.Equals(WorkspaceLabel, other.WorkspaceLabel, StringComparison.Ordinal)
        && string.Equals(Destination, other.Destination, StringComparison.Ordinal)
        && string.Equals(ProfileLabel, other.ProfileLabel, StringComparison.Ordinal)
        && string.Equals(Role, other.Role, StringComparison.Ordinal)
        && string.Equals(Provider, other.Provider, StringComparison.Ordinal)
        && string.Equals(Instructions, other.Instructions, StringComparison.Ordinal)
        && string.Equals(NarrowingJson, other.NarrowingJson, StringComparison.Ordinal)
        && ChangedFields.SequenceEqual(other.ChangedFields, StringComparer.Ordinal);
}

public sealed class WorkspaceOwnerOperationBinding
{
    private readonly Func<bool> _leaseCurrentnessCheck;

    internal WorkspaceOwnerOperationBinding(
        string operationId,
        long epoch,
        object enrollmentToken,
        WorkspaceOwnerMode mode,
        WorkspaceIncarnation incarnation,
        AssistantConfigurationReviewSnapshot configuration,
        ConnectedOwnerActor? connectedActor,
        Func<bool> leaseCurrentnessCheck)
    {
        OperationId = operationId;
        Epoch = epoch;
        EnrollmentToken = enrollmentToken;
        Mode = mode;
        Incarnation = incarnation;
        Configuration = configuration;
        ConnectedActor = connectedActor;
        _leaseCurrentnessCheck = leaseCurrentnessCheck;
    }

    public string OperationId { get; }
    public long Epoch { get; }
    internal object EnrollmentToken { get; }
    public WorkspaceOwnerMode Mode { get; }
    public WorkspaceIncarnation Incarnation { get; }
    public AssistantConfigurationReviewSnapshot Configuration { get; }
    public ConnectedOwnerActor? ConnectedActor { get; }

    // Consent to workspace configuration never grants model execution, remote upload, or age/guardian authority.
    public bool GrantsInferenceAuthority => false;
    public bool GrantsRemoteTransmissionAuthority => false;
    public bool GrantsAgeOrGuardianAuthority => false;

    /// <summary>
    /// Bounded, synchronous, non-reentrant currentness check safe prior to committing an operation.
    /// </summary>
    public bool IsLeaseCurrent() => _leaseCurrentnessCheck();
}

public sealed record WorkspaceOwnerConsentResult(
    bool Succeeded,
    WorkspaceOwnerConsentStatus Status,
    WorkspaceOwnerMode Mode,
    long Epoch,
    WorkspaceOwnerOperationBinding? Binding,
    string Detail);

public sealed record WorkspaceOwnerSmokeResult(
    bool Admitted,
    WorkspaceOwnerConsentStatus ConsentStatus,
    bool RuntimeOpenInvoked,
    bool LeaseRemainedCurrentAfterEntry,
    AvaNativeSmokeProbeResult? ProbeSmoke,
    string Detail);

public sealed record WorkspaceOwnerCapabilitiesResult(
    bool Admitted,
    WorkspaceOwnerConsentStatus ConsentStatus,
    bool RuntimeOpenInvoked,
    bool LeaseRemainedCurrentAfterEntry,
    AvaCapabilitiesListResult? Capabilities,
    string? Detail);

public sealed record WorkspaceOwnerAttachmentInfo(
    string FileName,
    string ContentType,
    long SizeBytes)
{
    public bool IsImage =>
        !string.IsNullOrWhiteSpace(ContentType) &&
        ContentType.Trim().StartsWith("image/", StringComparison.OrdinalIgnoreCase);
}

public sealed record WorkspaceOwnerManagedRunResult(
    bool Admitted,
    WorkspaceOwnerConsentStatus ConsentStatus,
    bool RuntimeOpenInvoked,
    bool LeaseRemainedCurrentAfterEntry,
    string? Provider,
    string? WorkspaceId,
    string? SessionId,
    string? RunId,
    string OutputText,
    AvaManagedRunCompletion? Completion,
    string? Detail);

/// <summary>
/// Portable R917 session-scoped workspace-owner consent & enrollment controller.
/// Preserves <c>DefaultEnabled == false</c>, holds no durable on-disk permit table across launches,
/// fences synchronous leases against explicit revocation / workspace reopen / connected sign-out,
/// and gates opt-in qualified <see cref="AvaNativeIntakeProbe.RunQualifiedMockSmoke"/> and
/// <see cref="AvaManagedSessionHost"/> capabilities/inference execution.
/// </summary>
public sealed class WorkspaceOwnerConsentController : IDisposable, IAsyncDisposable
{
    public const bool DefaultEnabled = AvaNativeIntakeProbe.DefaultEnabled;

    private sealed class ActiveEnrollment
    {
        public required object EnrollmentToken { get; init; }
        public required long Epoch { get; init; }
        public required WorkspaceOwnerMode Mode { get; init; }
        public required WorkspaceIncarnation Incarnation { get; init; }
        public required AssistantConfigurationReviewSnapshot Configuration { get; init; }
        public required ConnectedOwnerActor? ConnectedActor { get; init; }
        public required AvaNativeIntakeReport HostProbe { get; init; }
    }

    private sealed record ObservedProviderDescriptorState(
        object EnrollmentToken,
        long Epoch,
        string ProviderName,
        string Fingerprint,
        string SnapshotJson,
        AvaCapabilitiesProtocolProfile? Profile,
        IReadOnlyDictionary<string, string?> AllFingerprints);

    private readonly object _gate = new();
    private readonly Func<bool, string?, AvaNativeIntakeReport> _probeRunner;
    private readonly Func<bool, string, string, string?, AvaNativeSmokeProbeResult> _smokeRunner;
    private readonly Func<AvaManagedSessionOptions, CancellationToken, Task<AvaManagedSessionOpenResult>> _hostOpener;
    private readonly List<Task<AvaManagedSessionCloseReport>> _detachedCloseTasks = [];
    private readonly List<CancellationTokenSource> _pendingOpenCts = [];

    private ActiveEnrollment? _active;
    private WorkspaceIncarnation? _currentIncarnation;
    private ConnectedOwnerActor? _currentConnectedActor;
    private AvaManagedSessionHost? _activeHost;
    private CancellationTokenSource? _activeHostCts;
    private object? _activeHostEnrollmentToken;
    private string? _activeHostStatePath;
    private string? _activeHostBaseDirectory;
    private AvaCapabilitiesListResult? _lastCapabilities;
    private long? _lastCapabilitiesEpoch;
    private ObservedProviderDescriptorState? _observedDescriptor;
    private WorkspaceOwnerConsentStatus _status = WorkspaceOwnerConsentStatus.DefaultOff;
    private long _epoch;
    private bool _disposed;
    private string _detail = "Native workspace assistant consent is off by default for this session.";

    public WorkspaceOwnerConsentController()
        : this(
            (allowLoaderProbe, baseDirectory) => AvaNativeIntakeProbe.Probe(allowLoaderProbe, baseDirectory),
            (allowLiveRuntimeOpen, statePath, workspacePath, baseDirectory) =>
                AvaNativeIntakeProbe.RunQualifiedMockSmoke(
                    allowLiveRuntimeOpen: allowLiveRuntimeOpen,
                    statePath: statePath,
                    workspacePath: workspacePath,
                    baseDirectory: baseDirectory))
    {
    }

    internal WorkspaceOwnerConsentController(
        Func<bool, string?, AvaNativeIntakeReport> probeRunner,
        Func<bool, string, string, string?, AvaNativeSmokeProbeResult> smokeRunner)
        : this(
            probeRunner,
            smokeRunner,
            static (options, ct) => AvaManagedSessionHost.TryOpenQualifiedStagedAsync(options, ct))
    {
    }

    internal WorkspaceOwnerConsentController(
        Func<bool, string?, AvaNativeIntakeReport> probeRunner,
        Func<bool, string, string, string?, AvaNativeSmokeProbeResult> smokeRunner,
        Func<AvaManagedSessionOptions, CancellationToken, Task<AvaManagedSessionOpenResult>> hostOpener)
    {
        _probeRunner = probeRunner ?? throw new ArgumentNullException(nameof(probeRunner));
        _smokeRunner = smokeRunner ?? throw new ArgumentNullException(nameof(smokeRunner));
        _hostOpener = hostOpener ?? throw new ArgumentNullException(nameof(hostOpener));
    }

    public bool IsSessionScopedOnly => true;
    public bool GrantsInferenceAuthority => false;
    public bool GrantsRemoteTransmissionAuthority => false;
    public bool GrantsAgeOrGuardianAuthority => false;

    public WorkspaceOwnerConsentStatus CurrentStatus { get { lock (_gate) return _status; } }
    public WorkspaceOwnerMode CurrentMode { get { lock (_gate) return _active?.Mode ?? WorkspaceOwnerMode.None; } }
    public long CurrentEpoch { get { lock (_gate) return _epoch; } }
    public WorkspaceIncarnation? ActiveIncarnation { get { lock (_gate) return _active?.Incarnation ?? _currentIncarnation; } }
    public AssistantConfigurationReviewSnapshot? ActiveConfiguration { get { lock (_gate) return _active?.Configuration; } }
    public bool IsActive { get { lock (_gate) return !_disposed && _status == WorkspaceOwnerConsentStatus.Active && _active is not null; } }
    public string LastDetail { get { lock (_gate) return _detail; } }
    public AvaCapabilitiesListResult? LastNativeCapabilities { get { lock (_gate) return _lastCapabilities; } }
    public long? LastNativeCapabilitiesEpoch { get { lock (_gate) return _lastCapabilitiesEpoch; } }

    public bool HasActiveManagedHost
    {
        get
        {
            lock (_gate)
            {
                return !_disposed
                    && _status == WorkspaceOwnerConsentStatus.Active
                    && _active is not null
                    && _activeHost is { State: AvaManagedSessionState.Active, IsClosed: false, IsOwnershipUnresolved: false }
                    && ReferenceEquals(_activeHostEnrollmentToken, _active.EnrollmentToken);
            }
        }
    }

    public WorkspaceOwnerConsentResult TryGrantSessionConsent(
        WorkspaceOwnerMode mode,
        WorkspaceIncarnation incarnation,
        AssistantConfigurationReviewSnapshot configuration,
        ConnectedOwnerActor? connectedActor = null,
        bool allowNativeHostProbe = false,
        string? probeBaseDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(incarnation);
        ArgumentNullException.ThrowIfNull(configuration);

        lock (_gate)
        {
            if (_disposed)
            {
                return new(false, WorkspaceOwnerConsentStatus.Disposed, WorkspaceOwnerMode.None, _epoch, null,
                    "Consent controller has been disposed.");
            }

            if (_status == WorkspaceOwnerConsentStatus.EpochExhausted || _epoch == long.MaxValue)
            {
                _status = WorkspaceOwnerConsentStatus.EpochExhausted;
                _active = null;
                _detail = "Consent epoch capacity exhausted; restart session cleanly.";
                return new(false, WorkspaceOwnerConsentStatus.EpochExhausted, WorkspaceOwnerMode.None, _epoch, null, _detail);
            }

            if (mode == WorkspaceOwnerMode.None)
            {
                _detail = "Select LocalDeviceSession or LinkedConnectedSession before granting consent.";
                return new(false, _status, WorkspaceOwnerMode.None, _epoch, null, _detail);
            }

            if (!string.Equals(incarnation.WorkspacePath, configuration.WorkspacePath, StringComparison.Ordinal) ||
                !string.Equals(incarnation.WorkspaceLabel, configuration.WorkspaceLabel, StringComparison.Ordinal))
            {
                _detail = "Reviewed workspace identity does not match the active workspace incarnation.";
                return new(false, _status, CurrentMode, _epoch, null, _detail);
            }

            if (mode == WorkspaceOwnerMode.LinkedConnectedSession && connectedActor is null)
            {
                _detail = "Linked connected ownership requires a verified connected account/profile actor.";
                return new(false, _status, CurrentMode, _epoch, null, _detail);
            }

            if (mode == WorkspaceOwnerMode.LocalDeviceSession && connectedActor is not null)
            {
                _detail = "Local device-session mode does not accept an implicit connected actor attachment.";
                return new(false, _status, CurrentMode, _epoch, null, _detail);
            }
        }

        // Fail closed unless the host loader/manifest probe confirms DefaultEnabled == false and runtime_open readiness.
        var hostProbe = _probeRunner(allowNativeHostProbe, probeBaseDirectory);

        if (hostProbe.IsEnabledByDefault ||
            hostProbe.Status != AvaNativeIntakeStatus.RuntimeOpenQualifiedReady ||
            hostProbe.Manifest is null ||
            !hostProbe.Manifest.RuntimeOpenQualified ||
            !hostProbe.Manifest.BoundedEngineLifetimeQualified)
        {
            AvaManagedSessionHost? failedPriorHost = null;
            CancellationTokenSource? failedPriorHostCts = null;
            TaskCompletionSource<AvaManagedSessionCloseReport>? failedPriorCloseTcs = null;
            List<CancellationTokenSource>? failedPriorPendingOpens = null;
            WorkspaceOwnerConsentResult failedResult;

            lock (_gate)
            {
                if (_disposed)
                {
                    return new(false, WorkspaceOwnerConsentStatus.Disposed, WorkspaceOwnerMode.None, _epoch, null,
                        "Consent controller was disposed during host qualification.");
                }

                if (_active is not null)
                    AdvanceEpochLocked();

                _active = null;
                _lastCapabilities = null;
                _lastCapabilitiesEpoch = null;
                _observedDescriptor = null;
                if (_status != WorkspaceOwnerConsentStatus.EpochExhausted)
                    _status = WorkspaceOwnerConsentStatus.HostNotQualified;
                _detail = hostProbe.Detail ?? "Staged Ava native host is not qualified or opt-in probe was disabled.";
                DetachActiveHostLocked(out failedPriorHost, out failedPriorHostCts, out failedPriorCloseTcs, out failedPriorPendingOpens);
                failedResult = new(false, _status, WorkspaceOwnerMode.None, _epoch, null, _detail);
            }

            TriggerDetachedClose(failedPriorHost, failedPriorHostCts, failedPriorCloseTcs, failedPriorPendingOpens);
            return failedResult;
        }

        AvaManagedSessionHost? priorHost = null;
        CancellationTokenSource? priorHostCts = null;
        TaskCompletionSource<AvaManagedSessionCloseReport>? priorCloseTcs = null;
        List<CancellationTokenSource>? priorPendingOpens = null;
        WorkspaceOwnerConsentResult result;

        lock (_gate)
        {
            if (_disposed)
            {
                return new(false, WorkspaceOwnerConsentStatus.Disposed, WorkspaceOwnerMode.None, _epoch, null,
                    "Consent controller has been disposed.");
            }

            if (_epoch == long.MaxValue)
            {
                _status = WorkspaceOwnerConsentStatus.EpochExhausted;
                _active = null;
                _lastCapabilities = null;
                _lastCapabilitiesEpoch = null;
                _observedDescriptor = null;
                DetachActiveHostLocked(out priorHost, out priorHostCts, out priorCloseTcs, out priorPendingOpens);
                _detail = "Consent epoch capacity exhausted.";
                result = new(false, WorkspaceOwnerConsentStatus.EpochExhausted, WorkspaceOwnerMode.None, _epoch, null, _detail);
            }
            else
            {
                // Advance monotonic epoch and supersede any earlier lease before exposing the new enrollment.
                _epoch++;
                var token = new object();
                _currentIncarnation = incarnation;
                _currentConnectedActor = connectedActor;
                var enrollment = new ActiveEnrollment
                {
                    EnrollmentToken = token,
                    Epoch = _epoch,
                    Mode = mode,
                    Incarnation = incarnation,
                    Configuration = configuration,
                    ConnectedActor = connectedActor,
                    HostProbe = hostProbe,
                };
                _active = enrollment;
                _lastCapabilities = null;
                _lastCapabilitiesEpoch = null;
                _observedDescriptor = null;
                DetachActiveHostLocked(out priorHost, out priorHostCts, out priorCloseTcs, out priorPendingOpens);
                _status = WorkspaceOwnerConsentStatus.Active;
                _detail = $"Session consent granted for '{incarnation.WorkspaceLabel}' (epoch {_epoch}); permission ends with this session.";

                var binding = CreateBindingLocked("session-grant", enrollment);
                result = new(true, WorkspaceOwnerConsentStatus.Active, mode, _epoch, binding, _detail);
            }
        }

        TriggerDetachedClose(priorHost, priorHostCts, priorCloseTcs, priorPendingOpens);
        return result;
    }

    public WorkspaceOwnerConsentResult DenyForNow(string? reason = null)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return new(false, WorkspaceOwnerConsentStatus.Disposed, WorkspaceOwnerMode.None, _epoch, null,
                    "Consent controller has been disposed.");
            }

            // Denying a pending prompt never activates unapproved configuration; revoke any pending state.
            if (_active is null)
            {
                _status = WorkspaceOwnerConsentStatus.DeniedNotNow;
            }

            _detail = string.IsNullOrWhiteSpace(reason)
                ? "Consent declined for now; unapproved assistant settings were not activated."
                : reason.Trim();

            return new(
                Succeeded: false,
                Status: _active is null ? WorkspaceOwnerConsentStatus.DeniedNotNow : _status,
                Mode: _active?.Mode ?? WorkspaceOwnerMode.None,
                Epoch: _epoch,
                Binding: null,
                Detail: _detail);
        }
    }

    public WorkspaceOwnerConsentResult RevokeAccess(string? reason = null)
    {
        AvaManagedSessionHost? hostToClose;
        CancellationTokenSource? hostCtsToCancel;
        TaskCompletionSource<AvaManagedSessionCloseReport>? closeTcs;
        List<CancellationTokenSource>? pendingOpens;
        WorkspaceOwnerConsentResult result;

        lock (_gate)
        {
            if (_disposed)
            {
                return new(false, WorkspaceOwnerConsentStatus.Disposed, WorkspaceOwnerMode.None, _epoch, null,
                    "Consent controller has been disposed.");
            }

            AdvanceEpochLocked();
            _active = null;
            _lastCapabilities = null;
            _lastCapabilitiesEpoch = null;
            _observedDescriptor = null;
            if (_status != WorkspaceOwnerConsentStatus.EpochExhausted)
                _status = WorkspaceOwnerConsentStatus.Revoked;
            _detail = string.IsNullOrWhiteSpace(reason)
                ? "Session consent revoked; future admission stopped immediately while saved settings stay."
                : reason.Trim();
            DetachActiveHostLocked(out hostToClose, out hostCtsToCancel, out closeTcs, out pendingOpens);

            result = new(true, _status, WorkspaceOwnerMode.None, _epoch, null, _detail);
        }

        TriggerDetachedClose(hostToClose, hostCtsToCancel, closeTcs, pendingOpens);
        return result;
    }

    public void NotifyWorkspaceChanged(WorkspaceIncarnation? nextIncarnation)
    {
        AvaManagedSessionHost? hostToClose = null;
        CancellationTokenSource? hostCtsToCancel = null;
        TaskCompletionSource<AvaManagedSessionCloseReport>? closeTcs = null;
        List<CancellationTokenSource>? pendingOpens = null;

        lock (_gate)
        {
            if (_disposed)
                return;

            var changed = !ReferenceEquals(_currentIncarnation, nextIncarnation);
            _currentIncarnation = nextIncarnation;

            if (_active is not null && (changed || !ReferenceEquals(_active.Incarnation, nextIncarnation)))
            {
                AdvanceEpochLocked();
                _active = null;
                _lastCapabilities = null;
                _lastCapabilitiesEpoch = null;
                _observedDescriptor = null;
                if (_status != WorkspaceOwnerConsentStatus.EpochExhausted)
                    _status = WorkspaceOwnerConsentStatus.InvalidatedByTransition;
                _detail = nextIncarnation is null
                    ? "Workspace closed; active session consent ended."
                    : $"Workspace changed to '{nextIncarnation.WorkspaceLabel}'; prior session lease invalidated.";
                DetachActiveHostLocked(out hostToClose, out hostCtsToCancel, out closeTcs, out pendingOpens);
            }
            else if (changed && (_activeHost is not null || _lastCapabilities is not null || _pendingOpenCts.Count > 0))
            {
                _lastCapabilities = null;
                _lastCapabilitiesEpoch = null;
                _observedDescriptor = null;
                DetachActiveHostLocked(out hostToClose, out hostCtsToCancel, out closeTcs, out pendingOpens);
            }
        }

        TriggerDetachedClose(hostToClose, hostCtsToCancel, closeTcs, pendingOpens);
    }

    public void NotifyConnectedContextChanged(ConnectedOwnerActor? nextActor)
    {
        AvaManagedSessionHost? hostToClose = null;
        CancellationTokenSource? hostCtsToCancel = null;
        TaskCompletionSource<AvaManagedSessionCloseReport>? closeTcs = null;
        List<CancellationTokenSource>? pendingOpens = null;

        lock (_gate)
        {
            if (_disposed)
                return;

            _currentConnectedActor = nextActor;
            if (_active is { Mode: WorkspaceOwnerMode.LinkedConnectedSession } active &&
                (nextActor is null || !Equals(active.ConnectedActor, nextActor)))
            {
                AdvanceEpochLocked();
                _active = null;
                _lastCapabilities = null;
                _lastCapabilitiesEpoch = null;
                _observedDescriptor = null;
                if (_status != WorkspaceOwnerConsentStatus.EpochExhausted)
                    _status = WorkspaceOwnerConsentStatus.InvalidatedByTransition;
                _detail = "Connected session actor or context changed; linked consent lease invalidated.";
                DetachActiveHostLocked(out hostToClose, out hostCtsToCancel, out closeTcs, out pendingOpens);
            }
        }

        TriggerDetachedClose(hostToClose, hostCtsToCancel, closeTcs, pendingOpens);
    }

    public bool TryAuthorizeOperation(
        string operationId,
        WorkspaceIncarnation incarnation,
        AssistantConfigurationReviewSnapshot configuration,
        out WorkspaceOwnerOperationBinding? binding,
        out string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(incarnation);
        ArgumentNullException.ThrowIfNull(configuration);

        lock (_gate)
        {
            binding = null;
            if (_disposed)
            {
                reason = "Consent controller has been disposed.";
                return false;
            }

            if (_status != WorkspaceOwnerConsentStatus.Active || _active is null)
            {
                reason = _detail;
                return false;
            }

            if (!ReferenceEquals(_active.Incarnation, incarnation) ||
                !ReferenceEquals(_currentIncarnation, incarnation))
            {
                reason = "Workspace incarnation changed; stale session lease refused.";
                return false;
            }

            if (!_active.Configuration.StructuralEquals(configuration))
            {
                reason = "Assistant configuration changed after consent; fresh review required.";
                return false;
            }

            if (_active.Mode == WorkspaceOwnerMode.LinkedConnectedSession &&
                (_currentConnectedActor is null || !Equals(_active.ConnectedActor, _currentConnectedActor)))
            {
                reason = "Linked connected actor is no longer current.";
                return false;
            }

            if (_lastCapabilities is not null && _lastCapabilitiesEpoch != _epoch)
            {
                reason = "Cached native capabilities belong to a superseded consent epoch; fresh authorization required.";
                return false;
            }

            if (_observedDescriptor is { } observed &&
                ReferenceEquals(observed.EnrollmentToken, _active.EnrollmentToken) &&
                observed.Epoch == _epoch &&
                !string.Equals(observed.ProviderName, configuration.Provider, StringComparison.Ordinal))
            {
                reason = "Configured provider does not match the session-verified descriptor; fresh consent review required.";
                return false;
            }

            binding = CreateBindingLocked(operationId.Trim(), _active);
            reason = "Operation binding issued for current session enrollment.";
            return true;
        }
    }

    public WorkspaceOwnerSmokeResult TryRunConsentedMockSmoke(
        WorkspaceOwnerOperationBinding binding,
        string statePath,
        string workspacePath,
        string? baseDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(binding);

        if (!binding.IsLeaseCurrent())
        {
            return new(false, CurrentStatus, false, false, null,
                "Consent lease is not current; runtime_open refused before entry.");
        }

        var smoke = _smokeRunner(true, statePath, workspacePath, baseDirectory);
        var currentAfter = binding.IsLeaseCurrent();
        var statusNow = CurrentStatus;
        var detail = smoke.SmokeReport is { Succeeded: true }
            ? (currentAfter
                ? "Consented Ava live ABI 1 mock smoke succeeded with active session lease."
                : "Ava live smoke finished after concurrent consent revocation or transition.")
            : (smoke.Detail ?? "Ava live mock smoke failed.");

        return new(
            Admitted: true,
            ConsentStatus: statusNow,
            RuntimeOpenInvoked: smoke.RuntimeOpenInvoked,
            LeaseRemainedCurrentAfterEntry: currentAfter,
            ProbeSmoke: smoke,
            Detail: detail);
    }

    public async Task<WorkspaceOwnerCapabilitiesResult> TryQueryNativeCapabilitiesAsync(
        WorkspaceOwnerOperationBinding binding,
        string statePath,
        string? baseDirectory = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentException.ThrowIfNullOrWhiteSpace(statePath);

        var session = await AcquireHostAndQueryCapabilitiesAsync(binding, statePath, baseDirectory, ct)
            .ConfigureAwait(false);
        try
        {
            return new(
                Admitted: session.Admitted,
                ConsentStatus: session.ConsentStatus,
                RuntimeOpenInvoked: session.RuntimeOpenInvoked,
                LeaseRemainedCurrentAfterEntry: session.LeaseRemainedCurrentAfterEntry,
                Capabilities: session.Capabilities,
                Detail: session.Detail);
        }
        finally
        {
            session.LinkedCts?.Dispose();
        }
    }

    public Task<WorkspaceOwnerManagedRunResult> TryRunConsentedManagedTurnAsync(
        WorkspaceOwnerOperationBinding binding,
        string statePath,
        string workspacePath,
        string prompt,
        Action<AvaManagedRunEvent>? onEvent = null,
        string? baseDirectory = null,
        CancellationToken ct = default)
        => TryRunConsentedManagedTurnAsync(
            binding,
            statePath,
            workspacePath,
            prompt,
            attachments: null,
            onEvent: onEvent,
            baseDirectory: baseDirectory,
            ct: ct);

    public async Task<WorkspaceOwnerManagedRunResult> TryRunConsentedManagedTurnAsync(
        WorkspaceOwnerOperationBinding binding,
        string statePath,
        string workspacePath,
        string prompt,
        IReadOnlyList<WorkspaceOwnerAttachmentInfo>? attachments,
        Action<AvaManagedRunEvent>? onEvent = null,
        string? baseDirectory = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentException.ThrowIfNullOrWhiteSpace(statePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspacePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);

        var attachmentList = attachments ?? Array.Empty<WorkspaceOwnerAttachmentInfo>();
        var hasImageOrVision = attachmentList.Any(static item => item.IsImage);

        var session = await AcquireHostAndQueryCapabilitiesAsync(binding, statePath, baseDirectory, ct)
            .ConfigureAwait(false);

        try
        {
            if (!session.Admitted)
            {
                return new(
                    Admitted: false,
                    ConsentStatus: session.ConsentStatus,
                    RuntimeOpenInvoked: session.RuntimeOpenInvoked,
                    LeaseRemainedCurrentAfterEntry: false,
                    Provider: binding.Configuration.Provider,
                    WorkspaceId: null,
                    SessionId: null,
                    RunId: null,
                    OutputText: string.Empty,
                    Completion: null,
                    Detail: session.Detail);
            }

            if (session.Host is null || session.LinkedCts is null || session.Capabilities is null)
            {
                return new(
                    Admitted: true,
                    ConsentStatus: session.ConsentStatus,
                    RuntimeOpenInvoked: session.RuntimeOpenInvoked,
                    LeaseRemainedCurrentAfterEntry: session.LeaseRemainedCurrentAfterEntry,
                    Provider: binding.Configuration.Provider,
                    WorkspaceId: null,
                    SessionId: null,
                    RunId: null,
                    OutputText: string.Empty,
                    Completion: null,
                    Detail: session.Detail ?? "Ava native host capabilities could not be validated.");
            }

            var configuredProvider = binding.Configuration.Provider;
            if (string.Equals(configuredProvider, "none-bundled", StringComparison.Ordinal))
            {
                return new(
                    Admitted: true,
                    ConsentStatus: CurrentStatus,
                    RuntimeOpenInvoked: true,
                    LeaseRemainedCurrentAfterEntry: binding.IsLeaseCurrent(),
                    Provider: configuredProvider,
                    WorkspaceId: null,
                    SessionId: null,
                    RunId: null,
                    OutputText: string.Empty,
                    Completion: null,
                    Detail: "Configured provider is 'none-bundled'; no model weights are bundled and no fallback provider was fabricated.");
            }

            if (!string.IsNullOrWhiteSpace(configuredProvider) &&
                !session.Capabilities.Providers.ContainsKey(configuredProvider))
            {
                return new(
                    Admitted: true,
                    ConsentStatus: CurrentStatus,
                    RuntimeOpenInvoked: true,
                    LeaseRemainedCurrentAfterEntry: binding.IsLeaseCurrent(),
                    Provider: configuredProvider,
                    WorkspaceId: null,
                    SessionId: null,
                    RunId: null,
                    OutputText: string.Empty,
                    Completion: null,
                    Detail: $"Configured provider '{configuredProvider}' is not advertised by the Ava host (available: {string.Join(", ", session.Capabilities.Providers.Keys)}).");
            }

            var effectiveProvider = string.IsNullOrWhiteSpace(configuredProvider) ? null : configuredProvider;
            if (!AvaNativeIntakeProbe.TryValidateProviderTurnAlignment(
                    session.Capabilities,
                    effectiveProvider,
                    prompt,
                    attachmentList.Count,
                    hasImageOrVision,
                    out var preAlignmentError))
            {
                return new(
                    Admitted: true,
                    ConsentStatus: CurrentStatus,
                    RuntimeOpenInvoked: true,
                    LeaseRemainedCurrentAfterEntry: binding.IsLeaseCurrent(),
                    Provider: effectiveProvider,
                    WorkspaceId: null,
                    SessionId: null,
                    RunId: null,
                    OutputText: string.Empty,
                    Completion: null,
                    Detail: preAlignmentError ?? "Turn modality or request limits failed 0.3 provider alignment.");
            }

            var host = session.Host;
            var linkedToken = session.LinkedCts.Token;

            string? workspaceId = null;
            string? sessionId = null;
            string? runId = null;
            var output = new StringBuilder();

            try
            {
                (var opened, workspaceId, sessionId, var openDetail) = await TryOpenWorkspaceAndSessionAsync(
                    host, binding, workspacePath, linkedToken).ConfigureAwait(false);
                if (!opened || workspaceId is null || sessionId is null)
                {
                    return new(
                        Admitted: true,
                        ConsentStatus: CurrentStatus,
                        RuntimeOpenInvoked: true,
                        LeaseRemainedCurrentAfterEntry: binding.IsLeaseCurrent(),
                        Provider: effectiveProvider,
                        WorkspaceId: workspaceId,
                        SessionId: null,
                        RunId: null,
                        OutputText: string.Empty,
                        Completion: null,
                        Detail: openDetail);
                }

                if (!binding.IsLeaseCurrent())
                {
                    DetachSpecificHostIfMatched(host);
                    return new(
                        Admitted: false,
                        ConsentStatus: CurrentStatus,
                        RuntimeOpenInvoked: true,
                        LeaseRemainedCurrentAfterEntry: false,
                        Provider: effectiveProvider,
                        WorkspaceId: workspaceId,
                        SessionId: sessionId,
                        RunId: null,
                        OutputText: string.Empty,
                        Completion: null,
                        Detail: "Consent lease was invalidated before SubmitRunAsync.");
                }

                if (!AvaNativeIntakeProbe.TryValidateProviderTurnAlignment(
                        session.Capabilities,
                        effectiveProvider,
                        prompt,
                        attachmentList.Count,
                        hasImageOrVision,
                        out var submitAlignmentError,
                        sessionId: sessionId))
                {
                    return new(
                        Admitted: true,
                        ConsentStatus: CurrentStatus,
                        RuntimeOpenInvoked: true,
                        LeaseRemainedCurrentAfterEntry: binding.IsLeaseCurrent(),
                        Provider: effectiveProvider,
                        WorkspaceId: workspaceId,
                        SessionId: sessionId,
                        RunId: null,
                        OutputText: string.Empty,
                        Completion: null,
                        Detail: submitAlignmentError ?? "Turn modality or request limits failed 0.3 provider alignment.");
                }

                var runOp = await host.SubmitRunAsync(
                    sessionId,
                    prompt,
                    effectiveProvider,
                    ct: linkedToken).ConfigureAwait(false);

                try
                {
                    await foreach (var ev in runOp.ReadEventsAsync(linkedToken).ConfigureAwait(false))
                    {
                        onEvent?.Invoke(ev);
                        AppendRunEventText(ev, output);
                    }
                }
                catch (OperationCanceledException) when (session.LinkedCts.IsCancellationRequested)
                {
                    // Host or caller canceled in-flight stream; await CompletionTask honestly below.
                }

                if (runOp.ResponseTask.IsCompletedSuccessfully &&
                    runOp.ResponseTask.Result.TryGetResultId(out var completedRunId))
                {
                    runId = completedRunId;
                }
                else
                {
                    try
                    {
                        var respEnvelope = await runOp.ResponseTask.ConfigureAwait(false);
                        respEnvelope.TryGetResultId(out runId);
                    }
                    catch
                    {
                        // CompletionTask captures the exact run/protocol failure or cancellation outcome.
                    }
                }

                var completion = await runOp.CompletionTask.ConfigureAwait(false);
                runId ??= completion.RunId;

                ct.ThrowIfCancellationRequested();

                var leaseCurrentAfter = binding.IsLeaseCurrent();
                if (!leaseCurrentAfter || host.State != AvaManagedSessionState.Active || host.IsOwnershipUnresolved)
                    DetachSpecificHostIfMatched(host);

                var succeeded = completion.Succeeded && !completion.CancelRequested && !completion.Overflowed && !completion.SequenceError;
                var detail = succeeded
                    ? (leaseCurrentAfter
                        ? "Consented Ava local run completed with active session lease."
                        : "Ava local run finished after concurrent consent revocation or transition.")
                    : (completion.ErrorMessage ?? "Ava local run did not complete.");

                return new(
                    Admitted: true,
                    ConsentStatus: CurrentStatus,
                    RuntimeOpenInvoked: true,
                    LeaseRemainedCurrentAfterEntry: leaseCurrentAfter,
                    Provider: effectiveProvider,
                    WorkspaceId: workspaceId,
                    SessionId: sessionId,
                    RunId: runId,
                    OutputText: output.ToString(),
                    Completion: completion,
                    Detail: detail);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested &&
                                                   (session.HostCts?.IsCancellationRequested == true || !binding.IsLeaseCurrent()))
            {
                DetachSpecificHostIfMatched(host);
                return new(
                    Admitted: true,
                    ConsentStatus: CurrentStatus,
                    RuntimeOpenInvoked: true,
                    LeaseRemainedCurrentAfterEntry: false,
                    Provider: effectiveProvider,
                    WorkspaceId: workspaceId,
                    SessionId: sessionId,
                    RunId: runId,
                    OutputText: output.ToString(),
                    Completion: null,
                    Detail: "Ava local run canceled due to consent revocation or transition.");
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                if (host.State != AvaManagedSessionState.Active || host.IsOwnershipUnresolved || !binding.IsLeaseCurrent())
                    DetachSpecificHostIfMatched(host);

                return new(
                    Admitted: true,
                    ConsentStatus: CurrentStatus,
                    RuntimeOpenInvoked: true,
                    LeaseRemainedCurrentAfterEntry: binding.IsLeaseCurrent(),
                    Provider: effectiveProvider,
                    WorkspaceId: workspaceId,
                    SessionId: sessionId,
                    RunId: runId,
                    OutputText: output.ToString(),
                    Completion: null,
                    Detail: ex.Message);
            }
        }
        finally
        {
            session.LinkedCts?.Dispose();
        }
    }

    public async Task<IReadOnlyList<AvaManagedSessionCloseReport>> DrainDetachedHostsAsync(CancellationToken ct = default)
    {
        var allReports = new List<AvaManagedSessionCloseReport>();
        while (true)
        {
            Task<AvaManagedSessionCloseReport>[] pending;
            lock (_gate)
            {
                if (_detachedCloseTasks.Count == 0)
                    break;
                pending = [.. _detachedCloseTasks];
            }

            var allTask = Task.WhenAll(pending);
            try
            {
                var reports = ct.CanBeCanceled
                    ? await allTask.WaitAsync(ct).ConfigureAwait(false)
                    : await allTask.ConfigureAwait(false);
                allReports.AddRange(reports);
            }
            finally
            {
                lock (_gate)
                {
                    foreach (var task in pending)
                    {
                        if (task.IsCompleted)
                            _detachedCloseTasks.Remove(task);
                    }
                }
            }
        }

        return allReports.AsReadOnly();
    }

    public void Dispose()
    {
        AvaManagedSessionHost? hostToClose;
        CancellationTokenSource? hostCtsToCancel;
        TaskCompletionSource<AvaManagedSessionCloseReport>? closeTcs;
        List<CancellationTokenSource>? pendingOpens;

        lock (_gate)
        {
            if (_disposed)
                return;

            AdvanceEpochLocked();
            _active = null;
            _currentIncarnation = null;
            _currentConnectedActor = null;
            _lastCapabilities = null;
            _lastCapabilitiesEpoch = null;
            _observedDescriptor = null;
            _disposed = true;
            _status = WorkspaceOwnerConsentStatus.Disposed;
            _detail = "Session ended; consent cleared.";
            DetachActiveHostLocked(out hostToClose, out hostCtsToCancel, out closeTcs, out pendingOpens);
        }

        TriggerDetachedClose(hostToClose, hostCtsToCancel, closeTcs, pendingOpens);
    }

    public async ValueTask DisposeAsync()
    {
        Dispose();
        await DrainDetachedHostsAsync(CancellationToken.None).ConfigureAwait(false);
    }

    internal Task<AcquiredHostCapabilitiesResult> AcquireHostForUnifiedClientAsync(
        WorkspaceOwnerOperationBinding binding,
        string statePath,
        string? baseDirectory,
        CancellationToken ct)
        => AcquireHostAndQueryCapabilitiesAsync(binding, statePath, baseDirectory, ct);

    internal void DetachHostIfCompromised(AvaManagedSessionHost host)
        => DetachSpecificHostIfMatched(host);

    internal async Task<(bool Succeeded, string? WorkspaceId, string? SessionId, string? Detail)> TryOpenWorkspaceAndSessionAsync(
        AvaManagedSessionHost host,
        WorkspaceOwnerOperationBinding binding,
        string workspacePath,
        CancellationToken ct)
    {
        var wsOpen = await host.OpenWorkspaceAsync(
            Path.GetFullPath(workspacePath.Trim()),
            binding.Incarnation.WorkspaceLabel,
            ct: ct).ConfigureAwait(false);
        if (!wsOpen.Succeeded || !wsOpen.TryGetResultId(out var workspaceId))
            return (false, null, null, wsOpen.ErrorMessage ?? "Ava workspace_open failed.");

        var sessCreate = await host.CreateSessionAsync(
            workspaceId,
            binding.Configuration.ProfileLabel,
            ct: ct).ConfigureAwait(false);
        if (!sessCreate.Succeeded || !sessCreate.TryGetResultId(out var sessionId))
            return (false, workspaceId, null, sessCreate.ErrorMessage ?? "Ava session_create failed.");

        return (true, workspaceId, sessionId, null);
    }

    private async Task<AcquiredHostCapabilitiesResult> AcquireHostAndQueryCapabilitiesAsync(
        WorkspaceOwnerOperationBinding binding,
        string statePath,
        string? baseDirectory,
        CancellationToken ct)
    {
        if (!binding.IsLeaseCurrent())
        {
            return new(false, CurrentStatus, false, false, null, null, null, null,
                "Consent lease is not current; native Ava host entry refused before runtime_open.");
        }

        ct.ThrowIfCancellationRequested();

        var normalizedStatePath = Path.GetFullPath(statePath.Trim());
        var normalizedBaseDir = string.IsNullOrWhiteSpace(baseDirectory) ? null : Path.GetFullPath(baseDirectory.Trim());

        AvaManagedSessionHost? host = null;
        CancellationTokenSource? hostCts = null;
        CancellationTokenSource? linkedCts = null;
        var runtimeOpenInvoked = false;

        AvaManagedSessionHost? staleHost = null;
        CancellationTokenSource? staleHostCts = null;
        TaskCompletionSource<AvaManagedSessionCloseReport>? staleCloseTcs = null;

        lock (_gate)
        {
            if (!IsBindingCurrentLocked(binding))
            {
                return new(false, _status, false, false, null, null, null, null,
                    "Consent lease is not current; native Ava host entry refused before runtime_open.");
            }

            if (_activeHost is not null)
            {
                var sameEnrollmentAndPaths =
                    ReferenceEquals(_activeHostEnrollmentToken, binding.EnrollmentToken) &&
                    string.Equals(_activeHostStatePath, normalizedStatePath, StringComparison.Ordinal) &&
                    string.Equals(_activeHostBaseDirectory, normalizedBaseDir, StringComparison.Ordinal) &&
                    _activeHost.State == AvaManagedSessionState.Active &&
                    !_activeHost.IsClosed &&
                    !_activeHost.IsOwnershipUnresolved &&
                    _activeHostCts is { IsCancellationRequested: false };

                if (sameEnrollmentAndPaths)
                {
                    host = _activeHost;
                    hostCts = _activeHostCts!;
                    linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, hostCts.Token);
                    runtimeOpenInvoked = true;
                }
                else
                {
                    DetachActiveHostLocked(out staleHost, out staleHostCts, out staleCloseTcs, out _, includePendingOpens: false);
                }
            }
        }

        if (staleHost is not null)
            TriggerDetachedClose(staleHost, staleHostCts, staleCloseTcs);

        if (host is null)
        {
            var newHostCts = new CancellationTokenSource();
            lock (_gate)
            {
                if (!IsBindingCurrentLocked(binding))
                {
                    newHostCts.Dispose();
                    return new(false, _status, false, false, null, null, null, null,
                        "Consent lease is not current; native Ava host entry refused before runtime_open.");
                }

                _pendingOpenCts.Add(newHostCts);
            }

            AvaManagedSessionOpenResult openResult;
            var installedAsActive = false;

            try
            {
                using var openLinkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, newHostCts.Token);
                var options = new AvaManagedSessionOptions(normalizedStatePath)
                {
                    AllowRuntimeOpen = true,
                    RunHelloOnOpen = true,
                    PollTimeoutMs = 50,
                    ShutdownDrainTimeout = TimeSpan.FromSeconds(5),
                    StagedBaseDirectory = normalizedBaseDir,
                    AdmissionCheck = binding.IsLeaseCurrent,
                };

                openResult = await _hostOpener(options, openLinkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && newHostCts.IsCancellationRequested)
            {
                lock (_gate) _pendingOpenCts.Remove(newHostCts);
                newHostCts.Dispose();
                return new(false, CurrentStatus, false, false, null, null, null, null,
                    "Consent was revoked or transitioned while opening the Ava native host.");
            }
            catch
            {
                lock (_gate) _pendingOpenCts.Remove(newHostCts);
                newHostCts.Dispose();
                throw;
            }

            if (!openResult.Succeeded || openResult.Host is null)
            {
                lock (_gate) _pendingOpenCts.Remove(newHostCts);
                newHostCts.Dispose();
                return new(
                    Admitted: true,
                    ConsentStatus: CurrentStatus,
                    RuntimeOpenInvoked: openResult.HelloResult is not null || openResult.IsOwnershipUnresolved,
                    LeaseRemainedCurrentAfterEntry: binding.IsLeaseCurrent(),
                    Host: null,
                    LinkedCts: null,
                    HostCts: null,
                    Capabilities: null,
                    Detail: openResult.ErrorMessage ?? $"Ava managed host open returned {openResult.Status}.");
            }

            runtimeOpenInvoked = true;
            var openedHost = openResult.Host;
            AvaManagedSessionHost? hostToClose = null;
            CancellationTokenSource? ctsToClose = null;
            TaskCompletionSource<AvaManagedSessionCloseReport>? closeTcs = null;

            lock (_gate)
            {
                _pendingOpenCts.Remove(newHostCts);

                if (!IsBindingCurrentLocked(binding) || newHostCts.IsCancellationRequested)
                {
                    hostToClose = openedHost;
                    ctsToClose = newHostCts;
                    closeTcs = new TaskCompletionSource<AvaManagedSessionCloseReport>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _detachedCloseTasks.Add(closeTcs.Task);
                }
                else if (_activeHost is not null &&
                         ReferenceEquals(_activeHostEnrollmentToken, binding.EnrollmentToken) &&
                         string.Equals(_activeHostStatePath, normalizedStatePath, StringComparison.Ordinal) &&
                         string.Equals(_activeHostBaseDirectory, normalizedBaseDir, StringComparison.Ordinal) &&
                         _activeHost.State == AvaManagedSessionState.Active &&
                         !_activeHost.IsClosed &&
                         !_activeHost.IsOwnershipUnresolved &&
                         _activeHostCts is { IsCancellationRequested: false })
                {
                    host = _activeHost;
                    hostCts = _activeHostCts;
                    linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, hostCts.Token);

                    hostToClose = openedHost;
                    ctsToClose = newHostCts;
                    closeTcs = new TaskCompletionSource<AvaManagedSessionCloseReport>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _detachedCloseTasks.Add(closeTcs.Task);
                }
                else
                {
                    if (_activeHost is not null)
                        DetachActiveHostLocked(out hostToClose, out ctsToClose, out closeTcs, out _, includePendingOpens: false);

                    _activeHost = openedHost;
                    _activeHostCts = newHostCts;
                    _activeHostEnrollmentToken = binding.EnrollmentToken;
                    _activeHostStatePath = normalizedStatePath;
                    _activeHostBaseDirectory = normalizedBaseDir;
                    installedAsActive = true;

                    host = openedHost;
                    hostCts = newHostCts;
                    linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, newHostCts.Token);
                }
            }

            if (hostToClose is not null)
                TriggerDetachedClose(hostToClose, ctsToClose, closeTcs);

            if (!installedAsActive && host is null)
            {
                return new(
                    Admitted: true,
                    ConsentStatus: CurrentStatus,
                    RuntimeOpenInvoked: true,
                    LeaseRemainedCurrentAfterEntry: false,
                    Host: null,
                    LinkedCts: null,
                    HostCts: null,
                    Capabilities: null,
                    Detail: "Consent was revoked or transitioned while opening the Ava native host.");
            }
        }

        try
        {
            var capsUnary = await host!.ListCapabilitiesAsync(ct: linkedCts!.Token).ConfigureAwait(false);
            if (!AvaCapabilitiesProtocolParser.TryParseCapabilitiesListResult(capsUnary, out var parsed, out var parseError))
            {
                AvaManagedSessionHost? parseDriftHost = null;
                CancellationTokenSource? parseDriftCts = null;
                TaskCompletionSource<AvaManagedSessionCloseReport>? parseDriftCloseTcs = null;
                List<CancellationTokenSource>? parseDriftPendingOpens = null;
                var parseDriftDetected = false;
                WorkspaceOwnerConsentStatus parseDriftStatus;
                string parseDriftDetail;

                lock (_gate)
                {
                    if (IsBindingCurrentLocked(binding) &&
                        _observedDescriptor is { } priorObs &&
                        ReferenceEquals(priorObs.EnrollmentToken, binding.EnrollmentToken) &&
                        priorObs.Epoch == binding.Epoch)
                    {
                        parseDriftDetected = true;
                        AdvanceEpochLocked();
                        _active = null;
                        _lastCapabilities = null;
                        _lastCapabilitiesEpoch = null;
                        _observedDescriptor = null;
                        if (_status != WorkspaceOwnerConsentStatus.EpochExhausted)
                            _status = WorkspaceOwnerConsentStatus.InvalidatedByTransition;
                        _detail = "Native capabilities refresh returned invalid payload; active consent epoch invalidated.";
                        parseDriftStatus = _status;
                        parseDriftDetail = _detail;
                        DetachActiveHostLocked(out parseDriftHost, out parseDriftCts, out parseDriftCloseTcs, out parseDriftPendingOpens);
                    }
                    else
                    {
                        parseDriftStatus = _status;
                        parseDriftDetail = parseError ?? capsUnary.ErrorMessage ?? "capabilities_list failed.";
                    }
                }

                if (parseDriftHost is not null || parseDriftPendingOpens is not null)
                    TriggerDetachedClose(parseDriftHost, parseDriftCts, parseDriftCloseTcs, parseDriftPendingOpens);

                if (parseDriftDetected)
                {
                    linkedCts.Dispose();
                    return new(
                        Admitted: false,
                        ConsentStatus: parseDriftStatus,
                        RuntimeOpenInvoked: runtimeOpenInvoked,
                        LeaseRemainedCurrentAfterEntry: false,
                        Host: null,
                        LinkedCts: null,
                        HostCts: null,
                        Capabilities: null,
                        Detail: parseDriftDetail);
                }

                return new(
                    Admitted: true,
                    ConsentStatus: CurrentStatus,
                    RuntimeOpenInvoked: runtimeOpenInvoked,
                    LeaseRemainedCurrentAfterEntry: binding.IsLeaseCurrent(),
                    Host: host,
                    LinkedCts: linkedCts,
                    HostCts: hostCts,
                    Capabilities: null,
                    Detail: parseError ?? capsUnary.ErrorMessage ?? "capabilities_list failed.");
            }

            var configuredProvider = binding.Configuration.Provider;
            var hasConcreteProvider = !string.IsNullOrWhiteSpace(configuredProvider) &&
                                      !string.Equals(configuredProvider, "none-bundled", StringComparison.Ordinal);
            var providerAdvertisedOrEmpty =
                !hasConcreteProvider ||
                parsed.Providers.ContainsKey(configuredProvider);
            var descriptorsValid = AvaNativeIntakeProbe.TryValidateCapabilitiesV03Descriptors(
                parsed,
                out var descriptorValidationError,
                requiredProvider: hasConcreteProvider && providerAdvertisedOrEmpty ? configuredProvider : null);

            AvaManagedSessionHost? staleAfterQueryHost = null;
            CancellationTokenSource? staleAfterQueryCts = null;
            TaskCompletionSource<AvaManagedSessionCloseReport>? staleAfterQueryCloseTcs = null;
            List<CancellationTokenSource>? staleAfterQueryPendingOpens = null;
            bool stillCurrent;
            var descriptorDrifted = false;
            var driftDetail = string.Empty;
            WorkspaceOwnerConsentStatus statusSnapshot;

            lock (_gate)
            {
                stillCurrent = IsBindingCurrentLocked(binding) && !(hostCts?.IsCancellationRequested ?? false);
                statusSnapshot = _status;

                if (stillCurrent)
                {
                    var currentFingerprints = BuildDescriptorFingerprintMap(parsed);
                    if (_observedDescriptor is { } priorObserved &&
                        ReferenceEquals(priorObserved.EnrollmentToken, binding.EnrollmentToken) &&
                        priorObserved.Epoch == binding.Epoch)
                    {
                        var sameSelectedProvider = string.Equals(priorObserved.ProviderName, configuredProvider, StringComparison.Ordinal);
                        var selectedMatches = false;
                        if (sameSelectedProvider && providerAdvertisedOrEmpty && descriptorsValid)
                        {
                            if (!hasConcreteProvider)
                            {
                                selectedMatches = true;
                            }
                            else if (parsed.ProviderDescriptors is not null &&
                                     parsed.ProviderDescriptors.TryGetValue(configuredProvider, out var refreshedDesc) &&
                                     refreshedDesc is not null &&
                                     parsed.EvaCapabilitiesProtocol is not null &&
                                     parsed.EvaCapabilitiesProtocol.Profiles.TryGetValue(configuredProvider, out var refreshedProfile))
                            {
                                selectedMatches =
                                    string.Equals(refreshedDesc.Fingerprint, priorObserved.Fingerprint, StringComparison.Ordinal) &&
                                    string.Equals(refreshedDesc.SnapshotJson, priorObserved.SnapshotJson, StringComparison.Ordinal) &&
                                    Equals(refreshedProfile, priorObserved.Profile);
                            }
                        }

                        if (!selectedMatches || !FingerprintMapsEqual(priorObserved.AllFingerprints, currentFingerprints))
                        {
                            descriptorDrifted = true;
                            AdvanceEpochLocked();
                            _active = null;
                            _lastCapabilities = null;
                            _lastCapabilitiesEpoch = null;
                            _observedDescriptor = null;
                            if (_status != WorkspaceOwnerConsentStatus.EpochExhausted)
                                _status = WorkspaceOwnerConsentStatus.InvalidatedByTransition;
                            _detail = string.IsNullOrWhiteSpace(configuredProvider)
                                ? "Native 0.3 provider_descriptors changed on refresh; active consent epoch invalidated."
                                : $"Native 0.3 provider descriptor for '{configuredProvider}' changed on refresh; active consent epoch invalidated.";
                            statusSnapshot = _status;
                            driftDetail = _detail;
                            DetachActiveHostLocked(out staleAfterQueryHost, out staleAfterQueryCts, out staleAfterQueryCloseTcs, out staleAfterQueryPendingOpens);
                        }
                        else
                        {
                            _lastCapabilities = parsed;
                            _lastCapabilitiesEpoch = binding.Epoch;
                        }
                    }
                    else if (providerAdvertisedOrEmpty && descriptorsValid)
                    {
                        _lastCapabilities = parsed;
                        _lastCapabilitiesEpoch = binding.Epoch;
                        if (hasConcreteProvider)
                        {
                            var desc = parsed.ProviderDescriptors![configuredProvider]!;
                            var prof = parsed.EvaCapabilitiesProtocol!.Profiles[configuredProvider];
                            _observedDescriptor = new(
                                binding.EnrollmentToken,
                                binding.Epoch,
                                configuredProvider,
                                desc.Fingerprint,
                                desc.SnapshotJson,
                                prof,
                                currentFingerprints);
                        }
                        else
                        {
                            _observedDescriptor = new(
                                binding.EnrollmentToken,
                                binding.Epoch,
                                configuredProvider,
                                string.Empty,
                                string.Empty,
                                null,
                                currentFingerprints);
                        }
                    }
                    else
                    {
                        _lastCapabilities = null;
                        _lastCapabilitiesEpoch = null;
                        _observedDescriptor = null;
                    }
                }
                else
                {
                    _lastCapabilities = null;
                    _lastCapabilitiesEpoch = null;
                    _observedDescriptor = null;
                    if (ReferenceEquals(_activeHost, host))
                        DetachActiveHostLocked(out staleAfterQueryHost, out staleAfterQueryCts, out staleAfterQueryCloseTcs, out _, includePendingOpens: false);
                }
            }

            if (staleAfterQueryHost is not null || staleAfterQueryPendingOpens is not null)
                TriggerDetachedClose(staleAfterQueryHost, staleAfterQueryCts, staleAfterQueryCloseTcs, staleAfterQueryPendingOpens);

            if (!stillCurrent || descriptorDrifted)
            {
                linkedCts.Dispose();
                return new(
                    Admitted: !descriptorDrifted,
                    ConsentStatus: statusSnapshot,
                    RuntimeOpenInvoked: runtimeOpenInvoked,
                    LeaseRemainedCurrentAfterEntry: false,
                    Host: null,
                    LinkedCts: null,
                    HostCts: null,
                    Capabilities: null,
                    Detail: descriptorDrifted
                        ? driftDetail
                        : "Consent was revoked or transitioned during capabilities_list query.");
            }

            if (!providerAdvertisedOrEmpty)
            {
                return new(
                    Admitted: true,
                    ConsentStatus: statusSnapshot,
                    RuntimeOpenInvoked: runtimeOpenInvoked,
                    LeaseRemainedCurrentAfterEntry: true,
                    Host: host,
                    LinkedCts: linkedCts,
                    HostCts: hostCts,
                    Capabilities: null,
                    Detail: $"Configured provider '{configuredProvider}' is not advertised by the Ava host (available: {string.Join(", ", parsed.Providers.Keys)}).");
            }

            if (!descriptorsValid)
            {
                return new(
                    Admitted: true,
                    ConsentStatus: statusSnapshot,
                    RuntimeOpenInvoked: runtimeOpenInvoked,
                    LeaseRemainedCurrentAfterEntry: true,
                    Host: host,
                    LinkedCts: linkedCts,
                    HostCts: hostCts,
                    Capabilities: null,
                    Detail: descriptorValidationError ?? "Ava 0.3 provider_descriptors validation failed.");
            }

            var detail = $"Ava 0.3 capabilities and provider_descriptors verified ({parsed.EvaCapabilitiesProtocol!.NegotiatedNativeSchema}).";

            return new(
                Admitted: true,
                ConsentStatus: statusSnapshot,
                RuntimeOpenInvoked: runtimeOpenInvoked,
                LeaseRemainedCurrentAfterEntry: true,
                Host: host,
                LinkedCts: linkedCts,
                HostCts: hostCts,
                Capabilities: parsed,
                Detail: detail);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested &&
                                               (hostCts?.IsCancellationRequested == true || !binding.IsLeaseCurrent()))
        {
            DetachSpecificHostIfMatched(host!);
            linkedCts?.Dispose();
            return new(
                Admitted: true,
                ConsentStatus: CurrentStatus,
                RuntimeOpenInvoked: runtimeOpenInvoked,
                LeaseRemainedCurrentAfterEntry: false,
                Host: null,
                LinkedCts: null,
                HostCts: null,
                Capabilities: null,
                Detail: "Consent was revoked or transitioned during capabilities_list query.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            if (host is not null && (host.State != AvaManagedSessionState.Active || host.IsOwnershipUnresolved || !binding.IsLeaseCurrent()))
                DetachSpecificHostIfMatched(host);
            linkedCts?.Dispose();
            return new(
                Admitted: true,
                ConsentStatus: CurrentStatus,
                RuntimeOpenInvoked: runtimeOpenInvoked,
                LeaseRemainedCurrentAfterEntry: binding.IsLeaseCurrent(),
                Host: null,
                LinkedCts: null,
                HostCts: null,
                Capabilities: null,
                Detail: ex.Message);
        }
        catch
        {
            linkedCts?.Dispose();
            throw;
        }
    }

    internal sealed record AcquiredHostCapabilitiesResult(
        bool Admitted,
        WorkspaceOwnerConsentStatus ConsentStatus,
        bool RuntimeOpenInvoked,
        bool LeaseRemainedCurrentAfterEntry,
        AvaManagedSessionHost? Host,
        CancellationTokenSource? LinkedCts,
        CancellationTokenSource? HostCts,
        AvaCapabilitiesListResult? Capabilities,
        string? Detail);

    private void DetachActiveHostLocked(
        out AvaManagedSessionHost? hostToClose,
        out CancellationTokenSource? hostCtsToCancel,
        out TaskCompletionSource<AvaManagedSessionCloseReport>? closeTcs,
        out List<CancellationTokenSource>? pendingOpenCts,
        bool includePendingOpens = true)
    {
        hostToClose = _activeHost;
        hostCtsToCancel = _activeHostCts;
        _activeHost = null;
        _activeHostCts = null;
        _activeHostEnrollmentToken = null;
        _activeHostStatePath = null;
        _activeHostBaseDirectory = null;

        if (hostToClose is not null)
        {
            closeTcs = new TaskCompletionSource<AvaManagedSessionCloseReport>(TaskCreationOptions.RunContinuationsAsynchronously);
            _detachedCloseTasks.Add(closeTcs.Task);
        }
        else
        {
            closeTcs = null;
        }

        if (includePendingOpens && _pendingOpenCts.Count > 0)
        {
            pendingOpenCts = [.. _pendingOpenCts];
            _pendingOpenCts.Clear();
        }
        else
        {
            pendingOpenCts = null;
        }
    }

    private void DetachSpecificHostIfMatched(AvaManagedSessionHost host)
    {
        AvaManagedSessionHost? hostToClose = null;
        CancellationTokenSource? hostCtsToCancel = null;
        TaskCompletionSource<AvaManagedSessionCloseReport>? closeTcs = null;

        lock (_gate)
        {
            if (ReferenceEquals(_activeHost, host))
            {
                DetachActiveHostLocked(out hostToClose, out hostCtsToCancel, out closeTcs, out _, includePendingOpens: false);
            }
        }

        if (hostToClose is not null)
            TriggerDetachedClose(hostToClose, hostCtsToCancel, closeTcs);
    }

    private static void TriggerDetachedClose(
        AvaManagedSessionHost? host,
        CancellationTokenSource? hostCts,
        TaskCompletionSource<AvaManagedSessionCloseReport>? closeTcs,
        List<CancellationTokenSource>? pendingOpenCts = null)
    {
        if (pendingOpenCts is not null)
        {
            foreach (var pending in pendingOpenCts)
            {
                try { pending.Cancel(); }
                catch { }
            }
        }

        try { hostCts?.Cancel(); }
        catch { }

        if (host is not null && closeTcs is not null)
        {
            _ = CloseDetachedHostCoreAsync(host, hostCts, closeTcs);
        }
    }

    private static async Task CloseDetachedHostCoreAsync(
        AvaManagedSessionHost host,
        CancellationTokenSource? hostCts,
        TaskCompletionSource<AvaManagedSessionCloseReport> closeTcs)
    {
        try
        {
            var report = await host.ShutdownAndCloseAsync(CancellationToken.None).ConfigureAwait(false);
            closeTcs.TrySetResult(report);
        }
        catch (Exception ex)
        {
            closeTcs.TrySetException(ex);
        }
        finally
        {
            try { hostCts?.Dispose(); }
            catch { }
        }
    }

    internal static bool TryExtractRunEventText(AvaManagedRunEvent ev, out string text)
    {
        var sb = new StringBuilder();
        AppendRunEventText(ev, sb);
        text = sb.ToString();
        return text.Length > 0;
    }

    private static void AppendRunEventText(AvaManagedRunEvent ev, StringBuilder output)
    {
        if (string.IsNullOrWhiteSpace(ev.EventJson))
            return;

        try
        {
            using var doc = JsonDocument.Parse(ev.EventJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return;

            if (root.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Object)
            {
                if (dataEl.TryGetProperty("event", out var innerEventEl) && innerEventEl.ValueKind == JsonValueKind.Object)
                {
                    if (TryReadTextDelta(innerEventEl, requireTextDeltaType: true, out var innerDelta))
                    {
                        output.Append(innerDelta);
                        return;
                    }
                }

                if ((string.Equals(ev.EventKind, "text_delta", StringComparison.Ordinal) ||
                     string.Equals(ev.EventKind, "provider.event", StringComparison.Ordinal)) &&
                    TryReadTextDelta(dataEl, requireTextDeltaType: false, out var dataDelta))
                {
                    output.Append(dataDelta);
                    return;
                }
            }

            if (string.Equals(ev.EventKind, "text_delta", StringComparison.Ordinal) ||
                (root.TryGetProperty("type", out var typeEl) &&
                 typeEl.ValueKind == JsonValueKind.String &&
                 string.Equals(typeEl.GetString(), "text_delta", StringComparison.Ordinal)))
            {
                if (TryReadTextDelta(root, requireTextDeltaType: false, out var rootDelta))
                    output.Append(rootDelta);
            }
        }
        catch (JsonException)
        {
            // Ignore non-JSON or unrelated event shapes safely.
        }
    }

    private static bool TryReadTextDelta(JsonElement element, bool requireTextDeltaType, out string text)
    {
        text = string.Empty;
        if (requireTextDeltaType)
        {
            if (!element.TryGetProperty("type", out var typeEl) ||
                typeEl.ValueKind != JsonValueKind.String ||
                !string.Equals(typeEl.GetString(), "text_delta", StringComparison.Ordinal))
            {
                return false;
            }
        }

        if (element.TryGetProperty("delta", out var deltaEl) && deltaEl.ValueKind == JsonValueKind.String)
        {
            text = deltaEl.GetString() ?? string.Empty;
            return text.Length > 0;
        }

        if (element.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
        {
            text = textEl.GetString() ?? string.Empty;
            return text.Length > 0;
        }

        return false;
    }

    private WorkspaceOwnerOperationBinding CreateBindingLocked(string operationId, ActiveEnrollment enrollment)
    {
        var token = enrollment.EnrollmentToken;
        var epoch = enrollment.Epoch;
        var mode = enrollment.Mode;
        var incarnation = enrollment.Incarnation;
        var config = enrollment.Configuration;
        var actor = enrollment.ConnectedActor;

        return new WorkspaceOwnerOperationBinding(
            operationId: operationId,
            epoch: epoch,
            enrollmentToken: token,
            mode: mode,
            incarnation: incarnation,
            configuration: config,
            connectedActor: actor,
            leaseCurrentnessCheck: () => IsBindingCurrent(token, epoch, mode, incarnation, config, actor));
    }

    private bool IsBindingCurrentLocked(WorkspaceOwnerOperationBinding binding) =>
        IsEnrollmentCurrentLocked(
            binding.EnrollmentToken,
            binding.Epoch,
            binding.Mode,
            binding.Incarnation,
            binding.Configuration,
            binding.ConnectedActor);

    private bool IsBindingCurrent(
        object enrollmentToken,
        long epoch,
        WorkspaceOwnerMode mode,
        WorkspaceIncarnation incarnation,
        AssistantConfigurationReviewSnapshot config,
        ConnectedOwnerActor? actor)
    {
        lock (_gate)
        {
            return IsEnrollmentCurrentLocked(enrollmentToken, epoch, mode, incarnation, config, actor);
        }
    }

    private bool IsEnrollmentCurrentLocked(
        object enrollmentToken,
        long epoch,
        WorkspaceOwnerMode mode,
        WorkspaceIncarnation incarnation,
        AssistantConfigurationReviewSnapshot config,
        ConnectedOwnerActor? actor) =>
        !_disposed
        && _status == WorkspaceOwnerConsentStatus.Active
        && _active is not null
        && _epoch == epoch
        && ReferenceEquals(_active.EnrollmentToken, enrollmentToken)
        && _active.Epoch == epoch
        && _active.Mode == mode
        && ReferenceEquals(_active.Incarnation, incarnation)
        && ReferenceEquals(_currentIncarnation, incarnation)
        && _active.Configuration.StructuralEquals(config)
        && (mode != WorkspaceOwnerMode.LinkedConnectedSession
            || (_currentConnectedActor is not null
                && Equals(_active.ConnectedActor, actor)
                && Equals(_currentConnectedActor, actor)));

    private static IReadOnlyDictionary<string, string?> BuildDescriptorFingerprintMap(AvaCapabilitiesListResult capabilities)
    {
        var map = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (capabilities.ProviderDescriptors is null)
            return map;

        foreach (var (name, descriptor) in capabilities.ProviderDescriptors)
            map[name] = descriptor?.Fingerprint;

        return map;
    }

    private static bool FingerprintMapsEqual(
        IReadOnlyDictionary<string, string?> expected,
        IReadOnlyDictionary<string, string?> actual)
    {
        if (expected.Count != actual.Count)
            return false;

        foreach (var (key, value) in expected)
        {
            if (!actual.TryGetValue(key, out var actualValue) ||
                !string.Equals(value, actualValue, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private void AdvanceEpochLocked()
    {
        if (_epoch == long.MaxValue)
        {
            _status = WorkspaceOwnerConsentStatus.EpochExhausted;
            return;
        }
        _epoch++;
    }
}

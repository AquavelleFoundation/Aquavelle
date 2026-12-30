// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.AI.Abstractions;
using Innvt.Framework.AI.Ava;

namespace Aquavelle.Assistant.Core;

/// <summary>
/// Consent-fenced outcome for unary <c>Ava Core</c> operations (<c>hybrid_route_configure</c>,
/// <c>specialist_dispatch</c>, <c>composite_dispatch</c>).
/// </summary>
public sealed record ConsentedAiUnaryResult(
    bool Succeeded,
    string? ResultJson,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    AiSafetyDecision? SafetyDecision = null);

/// <summary>
/// Consent-fenced unified local (<c>Ava Core</c>) and opt-in cloud AI client implementing
/// <see cref="IUnifiedAiClient"/> over <see cref="WorkspaceOwnerConsentController"/> and Framework's
/// <see cref="UnifiedAiHostFactory"/> / <see cref="AvaUnifiedAiClient"/>. Enforces fail-closed session consent,
/// profile-anchored cache resolution, fail-closed cloud credentials, operating-mode routing boundaries,
/// and System-1 PII/credential guarding with zero silent cloud fallback.
/// </summary>
public sealed class ConsentedUnifiedAiClient : IUnifiedAiClient
{
    private const string CloudProviderPrefix = "cloud:";

    private readonly WorkspaceOwnerConsentController _controller;
    private readonly Func<WorkspaceIncarnation> _incarnationProvider;
    private readonly Func<AssistantConfigurationReviewSnapshot> _configurationProvider;
    private readonly Func<string> _stateDirectoryProvider;
    private readonly Func<bool> _cloudEscalationAllowed;
    private readonly IAiSystem1SafetyGuard _safetyGuard;
    private readonly IUnifiedAiChatClient? _cloudFallbackChatClient;
    private readonly IUnifiedAiEmbeddingClient? _localEmbeddingClient;
    private readonly IUnifiedAiEmbeddingClient? _cloudEmbeddingClient;
    private readonly AiHardwareTier _reportedHardwareTier;
    private readonly long? _reportedAvailableMemoryMegabytes;
    private readonly string? _probeBaseDirectory;
    private readonly CanonicalLocalInstanceRoleBinding? _roleBinding;
    private readonly IAiCloudCredentialProvider _cloudCredentialProvider;
    private readonly IAiLocalModelCachePathResolver _cachePathResolver;
    private readonly bool _preferNativeSystem1Guard;
    private readonly WorkspaceOwnerConsentGateAdapter _consentGate;
    private readonly IMemKernelStore? _memKernelStore;

    public ConsentedUnifiedAiClient(
        WorkspaceOwnerConsentController controller,
        Func<WorkspaceIncarnation> incarnationProvider,
        Func<AssistantConfigurationReviewSnapshot> configurationProvider,
        Func<string> stateDirectoryProvider,
        Func<bool>? cloudEscalationAllowed = null,
        IAiSystem1SafetyGuard? safetyGuard = null,
        IUnifiedAiChatClient? cloudFallbackChatClient = null,
        IUnifiedAiEmbeddingClient? localEmbeddingClient = null,
        IUnifiedAiEmbeddingClient? cloudEmbeddingClient = null,
        AiHardwareTier reportedHardwareTier = AiHardwareTier.Unknown,
        long? reportedAvailableMemoryMegabytes = null,
        string? probeBaseDirectory = null,
        CanonicalLocalInstanceRoleBinding? localInstanceRoleBinding = null,
        IAiCloudCredentialProvider? cloudCredentialProvider = null,
        IAiLocalModelCachePathResolver? cachePathResolver = null,
        bool preferNativeSystem1Guard = true,
        IMemKernelStore? memKernelStore = null)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(incarnationProvider);
        ArgumentNullException.ThrowIfNull(configurationProvider);
        ArgumentNullException.ThrowIfNull(stateDirectoryProvider);

        if (!Enum.IsDefined(reportedHardwareTier))
            throw new ArgumentOutOfRangeException(nameof(reportedHardwareTier), reportedHardwareTier, "Hardware tier must be defined.");
        if (reportedAvailableMemoryMegabytes is < 0)
            throw new ArgumentOutOfRangeException(nameof(reportedAvailableMemoryMegabytes), reportedAvailableMemoryMegabytes, "Available memory cannot be negative.");

        _controller = controller;
        _incarnationProvider = incarnationProvider;
        _configurationProvider = configurationProvider;
        _stateDirectoryProvider = stateDirectoryProvider;
        _cloudEscalationAllowed = cloudEscalationAllowed ?? (static () => false);
        _safetyGuard = safetyGuard ?? AvaSystem1BaselineSafetyGuard.Instance;
        _cloudFallbackChatClient = cloudFallbackChatClient;
        _localEmbeddingClient = localEmbeddingClient;
        _cloudEmbeddingClient = cloudEmbeddingClient;
        _reportedHardwareTier = reportedHardwareTier;
        _reportedAvailableMemoryMegabytes = reportedAvailableMemoryMegabytes;
        _probeBaseDirectory = probeBaseDirectory;
        _roleBinding = localInstanceRoleBinding;
        _cloudCredentialProvider = cloudCredentialProvider ?? NullFailClosedCloudCredentialProvider.Instance;
        _cachePathResolver = cachePathResolver ?? AvaLocalModelCachePathResolver.Instance;
        _preferNativeSystem1Guard = preferNativeSystem1Guard;
        _memKernelStore = memKernelStore;
        ResolvedCacheLocation = localInstanceRoleBinding is not null
            ? _cachePathResolver.Resolve(localInstanceRoleBinding)
            : null;
        _consentGate = new WorkspaceOwnerConsentGateAdapter(
            controller: controller,
            incarnationProvider: incarnationProvider,
            configurationProvider: configurationProvider,
            cloudEscalationAllowed: _cloudEscalationAllowed);
    }

    public IAiCloudCredentialProvider CredentialProvider => _cloudCredentialProvider;
    public IAiLocalModelCachePathResolver CachePathResolver => _cachePathResolver;
    public AiLocalModelCacheLocation? ResolvedCacheLocation { get; }
    public bool PreferNativeSystem1Guard => _preferNativeSystem1Guard;
    public IAiWorkspaceOwnerConsentGate ConsentGate => _consentGate;
    public IMemKernelStore? MemKernelStore => _memKernelStore;

    public Frozen02ValidationContext CreateConsentBoundValidationContext(
        Frozen02ValidationContext template,
        string operationName = "metadata_validation",
        bool requiresCloudEgress = false)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationName);

        var decision = _consentGate.TryAuthorize(operationName, requiresCloudEgress);
        if (!decision.IsEffectiveFor(requiresCloudEgress))
        {
            throw new UnauthorizedAccessException(
                decision.DenialReason ?? $"Workspace owner consent denied '{operationName}' ({decision.Status}).");
        }

        return template.WithConsentGeneration(decision.ConsentGeneration);
    }

    public async Task<AiSafetyDecision> EvaluateAsync(AiSafetyCheckRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        ct.ThrowIfCancellationRequested();

        var baseline = await _safetyGuard.EvaluateAsync(request, ct).ConfigureAwait(false);
        if (baseline.Action == AiSafetyAction.Block ||
            !_preferNativeSystem1Guard ||
            !_controller.HasActiveManagedHost ||
            string.IsNullOrWhiteSpace(request.Content))
        {
            return baseline;
        }

        var incarnation = _incarnationProvider();
        var configuration = _configurationProvider();
        if (!_controller.TryAuthorizeOperation("unified-ai-safety", incarnation, configuration, out var binding, out _) ||
            binding is null)
        {
            return baseline;
        }

        var statePath = _stateDirectoryProvider();
        Directory.CreateDirectory(statePath);
        var session = await _controller.AcquireHostForUnifiedClientAsync(binding, statePath, _probeBaseDirectory, ct)
            .ConfigureAwait(false);
        try
        {
            if (!session.Admitted || session.Host is null || session.LinkedCts is null || !binding.IsLeaseCurrent())
                return baseline;

            await using var registration = CreateInnerRegistration(
                session.Host,
                configuration.Provider,
                sessionId: null,
                allowCloudNow: IsCloudEscalationPermitted(binding));
            var decision = await registration.Client.EvaluateAsync(request, session.LinkedCts.Token).ConfigureAwait(false);
            return binding.IsLeaseCurrent() ? decision : baseline;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && session.LinkedCts?.IsCancellationRequested == true)
        {
            return baseline;
        }
        finally
        {
            session.LinkedCts?.Dispose();
        }
    }

    public async Task<AiRuntimeAvailabilitySnapshot> GetAvailabilityAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var incarnation = _incarnationProvider();
        var configuration = _configurationProvider();
        if (!_controller.TryAuthorizeOperation("unified-ai-availability", incarnation, configuration, out var binding, out var authReason) ||
            binding is null)
        {
            return new AiRuntimeAvailabilitySnapshot(
                HardwareTier: _reportedHardwareTier,
                AvailableMemoryMegabytes: _reportedAvailableMemoryMegabytes,
                IsLocalAvaCoreReady: false,
                IsCloudConfigured: false,
                LocalModels: ImmutableArray<AiLocalModelDescriptor>.Empty,
                ObservedAtUtc: DateTimeOffset.UtcNow,
                Error: ProviderDiscoveryError.Unauthorized,
                DiagnosticNote: authReason);
        }

        var statePath = _stateDirectoryProvider();
        Directory.CreateDirectory(statePath);

        var session = await _controller.AcquireHostForUnifiedClientAsync(binding, statePath, _probeBaseDirectory, ct)
            .ConfigureAwait(false);
        try
        {
            var allowCloudNow = IsCloudEscalationPermitted(binding);
            if (!session.Admitted || session.Host is null || session.LinkedCts is null || session.Capabilities is null)
            {
                return new AiRuntimeAvailabilitySnapshot(
                    HardwareTier: _reportedHardwareTier,
                    AvailableMemoryMegabytes: _reportedAvailableMemoryMegabytes,
                    IsLocalAvaCoreReady: false,
                    IsCloudConfigured: allowCloudNow && (_cloudFallbackChatClient is not null || _cloudEmbeddingClient is not null),
                    LocalModels: ImmutableArray<AiLocalModelDescriptor>.Empty,
                    ObservedAtUtc: DateTimeOffset.UtcNow,
                    Error: ProviderDiscoveryError.GatewayUnavailable,
                    DiagnosticNote: session.Detail ?? "Unable to acquire active Ava session host.");
            }

            await using var registration = CreateInnerRegistration(session.Host, configuration.Provider, sessionId: null, allowCloudNow);
            return await registration.Client.GetAvailabilityAsync(session.LinkedCts.Token).ConfigureAwait(false);
        }
        finally
        {
            session.LinkedCts?.Dispose();
        }
    }

    /// <summary>
    /// Requests the active <c>Ava Core</c> host to unload locally loaded model weights cleanly.
    /// Returns <c>false</c> without opening a host when workspace consent is inactive or no host is active.
    /// </summary>
    public async Task<bool> UnloadLocalBrainAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!_controller.HasActiveManagedHost)
            return false;

        var incarnation = _incarnationProvider();
        var configuration = _configurationProvider();
        if (!_controller.TryAuthorizeOperation("unified-ai-unload", incarnation, configuration, out var binding, out _) ||
            binding is null)
        {
            return false;
        }

        var statePath = _stateDirectoryProvider();
        Directory.CreateDirectory(statePath);
        var session = await _controller.AcquireHostForUnifiedClientAsync(binding, statePath, _probeBaseDirectory, ct)
            .ConfigureAwait(false);
        if (!session.Admitted || session.Host is null || session.LinkedCts is null)
        {
            session.LinkedCts?.Dispose();
            return false;
        }

        var host = session.Host;
        var linkedCts = session.LinkedCts;
        try
        {
            await using var registration = CreateInnerRegistration(host, configuration.Provider, sessionId: null, allowCloudNow: false);
            if (registration.Client is not AvaUnifiedAiClient avaClient)
                return false;

            var unloaded = await avaClient.UnloadLocalBrainAsync(linkedCts.Token).ConfigureAwait(false);
            if (!binding.IsLeaseCurrent())
            {
                _controller.DetachHostIfCompromised(host);
                return false;
            }

            return unloaded;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested &&
                                               (linkedCts.IsCancellationRequested || !binding.IsLeaseCurrent()))
        {
            _controller.DetachHostIfCompromised(host);
            return false;
        }
        finally
        {
            linkedCts.Dispose();
        }
    }

    public Task<ConsentedAiUnaryResult> ConfigureHybridRouteAsync(
        AiRoutingPolicy routing,
        bool airGapped = false,
        AvaHardwareBudgetHint? hardwareBudget = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(routing);
        routing.Validate();
        return ConfigureHybridRouteAsync(
            new AvaHybridRouteConfigureRequest(
                Routing: routing,
                AirGapped: airGapped,
                HardwareBudget: hardwareBudget),
            ct);
    }

    /// <summary>
    /// Configures hybrid routing with additive Stage 2 options (such as <see cref="AiLanguageTrack"/>)
    /// under active workspace-owner consent.
    /// </summary>
    public Task<ConsentedAiUnaryResult> ConfigureHybridRouteAsync(
        AvaHybridRouteConfigureRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        return ExecuteUnaryWithConsentAsync(
            operationId: "unified-ai-route",
            routing: request.Routing,
            requestedAirGapped: request.AirGapped,
            safetyCheckContent: null,
            fallbackErrorCode: "hybrid_route_configure_failed",
            invokeAsync: (avaClient, _, effectiveAirGapped, token) => avaClient.ConfigureHybridRouteAsync(
                request with { AirGapped = effectiveAirGapped },
                ct: token),
            ct: ct);
    }

    /// <summary>
    /// Configures the active <c>Ava Core</c> Stage 2 language track (<see cref="AiLanguageTrack.Global"/> or <see cref="AiLanguageTrack.Indic"/>)
    /// under workspace-owner consent.
    /// </summary>
    public Task<ConsentedAiUnaryResult> ConfigureLanguageTrackAsync(
        AiLanguageTrack languageTrack,
        AiRoutingPolicy? routing = null,
        bool airGapped = true,
        AvaHardwareBudgetHint? hardwareBudget = null,
        AiHardwareTier? hardwareTier = null,
        CancellationToken ct = default)
    {
        if (languageTrack is not (AiLanguageTrack.Global or AiLanguageTrack.Indic))
            throw new ArgumentOutOfRangeException(nameof(languageTrack), languageTrack, "Stage 2 language track must be Global or Indic.");

        return ConfigureHybridRouteAsync(
            new AvaHybridRouteConfigureRequest(
                Routing: routing ?? AiRoutingPolicy.OfflineOnlyDefault,
                AirGapped: airGapped,
                HardwareBudget: hardwareBudget,
                LanguageTrack: languageTrack,
                HardwareTier: hardwareTier),
            ct);
    }

    public Task<ConsentedAiUnaryResult> DispatchSpecialistAsync(
        string category,
        string prompt,
        AiRoutingPolicy routing,
        bool airGapped = false,
        AvaHardwareBudgetHint? hardwareBudget = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(routing);
        routing.Validate();
        return DispatchSpecialistAsync(
            new AvaSpecialistDispatchRequest(
                Category: category,
                Prompt: prompt,
                Routing: routing,
                AirGapped: airGapped,
                HardwareBudget: hardwareBudget),
            ct);
    }

    /// <summary>
    /// Dispatches an <c>Ava Core</c> specialist task using Stage 2 routing fields (<see cref="AiLanguageTrack"/>, <see cref="AiHardwareTier"/>)
    /// under active workspace-owner consent and System-1 safety checks.
    /// </summary>
    public Task<ConsentedAiUnaryResult> DispatchSpecialistAsync(
        AvaSpecialistDispatchRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        return ExecuteUnaryWithConsentAsync(
            operationId: "unified-ai-specialist",
            routing: request.Routing,
            requestedAirGapped: request.AirGapped,
            safetyCheckContent: request.Prompt,
            fallbackErrorCode: "specialist_dispatch_failed",
            invokeAsync: (avaClient, effectivePrompt, effectiveAirGapped, token) => avaClient.DispatchSpecialistAsync(
                request with { Prompt = effectivePrompt, AirGapped = effectiveAirGapped },
                ct: token),
            ct: ct);
    }

    public Task<ConsentedAiUnaryResult> DispatchCompositeAsync(
        string compositeId,
        string input,
        AiRoutingPolicy routing,
        bool airGapped = false,
        AvaHardwareBudgetHint? hardwareBudget = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(compositeId);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(routing);
        routing.Validate();
        return DispatchCompositeAsync(
            new AvaCompositeDispatchRequest(
                CompositeId: compositeId,
                Input: input,
                Routing: routing,
                AirGapped: airGapped,
                HardwareBudget: hardwareBudget),
            ct);
    }

    /// <summary>
    /// Dispatches an <c>Ava Core</c> Layer-27 composite pipeline using Stage 2 routing fields
    /// under active workspace-owner consent and System-1 safety checks.
    /// </summary>
    public Task<ConsentedAiUnaryResult> DispatchCompositeAsync(
        AvaCompositeDispatchRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        return ExecuteUnaryWithConsentAsync(
            operationId: "unified-ai-composite",
            routing: request.Routing,
            requestedAirGapped: request.AirGapped,
            safetyCheckContent: request.Input,
            fallbackErrorCode: "composite_dispatch_failed",
            invokeAsync: (avaClient, effectiveInput, effectiveAirGapped, token) => avaClient.DispatchCompositeAsync(
                request with { Input = effectiveInput, AirGapped = effectiveAirGapped },
                ct: token),
            ct: ct);
    }

    public async IAsyncEnumerable<AiChatStreamChunk> StreamChatAsync(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        ct.ThrowIfCancellationRequested();

        var prep = await PrepareExecutionAsync("unified-ai-chat", request.Routing, request.SessionId, requiresChatProviderCheck: true, ct)
            .ConfigureAwait(false);

        if (!prep.Succeeded || prep.Session?.Host is null || prep.Session.LinkedCts is null || prep.Binding is null)
        {
            yield return new AiChatStreamChunk(
                Sequence: 1,
                Kind: AiChatStreamDeltaKind.Error,
                ExecutedBackend: AiBackendKind.Unknown,
                ErrorCode: prep.ErrorCode ?? "workspace_consent_required",
                ErrorMessage: prep.ErrorMessage ?? "Unified AI execution refused.");
            yield break;
        }

        var host = prep.Session.Host;
        var binding = prep.Binding;
        var linkedCts = prep.Session.LinkedCts;

        try
        {
            await using var registration = CreateInnerRegistration(host, binding.Configuration.Provider, prep.SessionId, prep.AllowCloudEgress);
            var effectiveRequest = !string.IsNullOrWhiteSpace(prep.SessionId) && string.IsNullOrWhiteSpace(request.SessionId)
                ? request with { SessionId = prep.SessionId }
                : request;

            long lastSeq = 0;
            IAsyncEnumerator<AiChatStreamChunk>? enumerator = null;
            AiChatStreamChunk? terminalLeaseFailure = null;

            try
            {
                enumerator = registration.Client.StreamChatAsync(effectiveRequest, linkedCts.Token).GetAsyncEnumerator(linkedCts.Token);
                while (true)
                {
                    bool moved;
                    try
                    {
                        moved = await enumerator.MoveNextAsync().ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested &&
                                                           (linkedCts.IsCancellationRequested || !binding.IsLeaseCurrent()))
                    {
                        _controller.DetachHostIfCompromised(host);
                        terminalLeaseFailure = new AiChatStreamChunk(
                            Sequence: lastSeq + 1,
                            Kind: AiChatStreamDeltaKind.Error,
                            ExecutedBackend: AiBackendKind.Unknown,
                            ErrorCode: "consent_lease_invalidated",
                            ErrorMessage: "Workspace consent was revoked or transitioned during AI stream.");
                        break;
                    }

                    if (!moved)
                        break;

                    if (!binding.IsLeaseCurrent())
                    {
                        _controller.DetachHostIfCompromised(host);
                        terminalLeaseFailure = new AiChatStreamChunk(
                            Sequence: lastSeq + 1,
                            Kind: AiChatStreamDeltaKind.Error,
                            ExecutedBackend: AiBackendKind.Unknown,
                            ErrorCode: "consent_lease_invalidated",
                            ErrorMessage: "Workspace consent was revoked or transitioned during AI stream.");
                        break;
                    }

                    lastSeq = enumerator.Current.Sequence;
                    yield return enumerator.Current;
                }
            }
            finally
            {
                if (enumerator is not null)
                    await enumerator.DisposeAsync().ConfigureAwait(false);
            }

            if (terminalLeaseFailure is not null)
                yield return terminalLeaseFailure;
        }
        finally
        {
            linkedCts.Dispose();
        }
    }

    public async Task<AiChatCompletionResult> CompleteChatAsync(AiChatRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        ct.ThrowIfCancellationRequested();

        var text = new System.Text.StringBuilder();
        var toolCalls = ImmutableArray.CreateBuilder<AiToolCall>();
        string? structuredJson = null;
        AiTokenUsage? usage = null;
        AiSafetyDecision? safety = null;
        var backend = AiBackendKind.Unknown;
        ProviderModelProvenance? provenance = null;
        AiChatStreamChunk? errorChunk = null;

        await foreach (var chunk in StreamChatAsync(request, ct).ConfigureAwait(false))
        {
            if (chunk.ExecutedBackend != AiBackendKind.Unknown)
                backend = chunk.ExecutedBackend;
            if (chunk.ModelProvenance is not null)
                provenance = chunk.ModelProvenance;
            if (chunk.SafetyDecision is not null)
                safety = chunk.SafetyDecision;
            if (chunk.Usage is not null)
                usage = chunk.Usage;
            if (chunk.StructuredOutputJson is not null)
                structuredJson = chunk.StructuredOutputJson;

            switch (chunk.Kind)
            {
                case AiChatStreamDeltaKind.TextDelta when chunk.TextDelta is not null:
                    text.Append(chunk.TextDelta);
                    break;
                case AiChatStreamDeltaKind.ToolCallDelta when chunk.ToolCall is not null:
                    toolCalls.Add(chunk.ToolCall);
                    break;
                case AiChatStreamDeltaKind.Error:
                    errorChunk = chunk;
                    break;
            }
        }

        if (errorChunk is not null)
        {
            return new AiChatCompletionResult(
                Succeeded: false,
                Content: text.ToString(),
                ToolCalls: toolCalls.ToImmutable(),
                StructuredOutputJson: structuredJson,
                Usage: usage,
                ExecutedBackend: backend,
                ModelProvenance: provenance,
                SafetyDecision: errorChunk.SafetyDecision ?? safety,
                ErrorCode: errorChunk.ErrorCode ?? "chat_failed",
                ErrorMessage: errorChunk.ErrorMessage ?? "Unified AI chat completion failed.");
        }

        return new AiChatCompletionResult(
            Succeeded: true,
            Content: text.ToString(),
            ToolCalls: toolCalls.ToImmutable(),
            StructuredOutputJson: structuredJson,
            Usage: usage,
            ExecutedBackend: backend,
            ModelProvenance: provenance,
            SafetyDecision: safety);
    }

    public async Task<AiEmbeddingResponse> CreateEmbeddingsAsync(AiEmbeddingRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        ct.ThrowIfCancellationRequested();

        var prep = await PrepareExecutionAsync("unified-ai-embeddings", request.Routing, explicitSessionId: null, requiresChatProviderCheck: false, ct)
            .ConfigureAwait(false);

        if (!prep.Succeeded || prep.Session?.Host is null || prep.Session.LinkedCts is null || prep.Binding is null)
        {
            return new AiEmbeddingResponse(
                Succeeded: false,
                Vectors: ImmutableArray<AiEmbeddingVector>.Empty,
                Dimensions: 0,
                ExecutedBackend: AiBackendKind.Unknown,
                ErrorCode: prep.ErrorCode ?? "workspace_consent_required",
                ErrorMessage: prep.ErrorMessage ?? "Unified AI embeddings refused.");
        }

        var host = prep.Session.Host;
        var binding = prep.Binding;
        var linkedCts = prep.Session.LinkedCts;

        try
        {
            await using var registration = CreateInnerRegistration(host, binding.Configuration.Provider, prep.SessionId, prep.AllowCloudEgress);
            var response = await registration.Client.CreateEmbeddingsAsync(request, linkedCts.Token).ConfigureAwait(false);
            if (!binding.IsLeaseCurrent())
            {
                _controller.DetachHostIfCompromised(host);
                return new AiEmbeddingResponse(
                    Succeeded: false,
                    Vectors: ImmutableArray<AiEmbeddingVector>.Empty,
                    Dimensions: 0,
                    ExecutedBackend: AiBackendKind.Unknown,
                    SafetyDecision: response.SafetyDecision,
                    ErrorCode: "consent_lease_invalidated",
                    ErrorMessage: "Workspace consent was revoked or transitioned during embedding generation.");
            }

            return response;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested &&
                                               (linkedCts.IsCancellationRequested || !binding.IsLeaseCurrent()))
        {
            _controller.DetachHostIfCompromised(host);
            return new AiEmbeddingResponse(
                Succeeded: false,
                Vectors: ImmutableArray<AiEmbeddingVector>.Empty,
                Dimensions: 0,
                ExecutedBackend: AiBackendKind.Unknown,
                ErrorCode: "consent_lease_invalidated",
                ErrorMessage: "Workspace consent was revoked or transitioned during embedding generation.");
        }
        finally
        {
            linkedCts.Dispose();
        }
    }

    private async Task<ConsentedAiUnaryResult> ExecuteUnaryWithConsentAsync(
        string operationId,
        AiRoutingPolicy routing,
        bool requestedAirGapped,
        string? safetyCheckContent,
        string fallbackErrorCode,
        Func<AvaUnifiedAiClient, string, bool, CancellationToken, Task<AvaManagedUnaryResult>> invokeAsync,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (!string.IsNullOrEmpty(safetyCheckContent))
        {
            var safetyDecision = await EvaluateAsync(
                new AiSafetyCheckRequest(
                    safetyCheckContent,
                    AiSafetyDirection.InboundPrompt,
                    AiBackendKind.LocalAvaCore,
                    AllowRedaction: false),
                ct).ConfigureAwait(false);

            if (safetyDecision.Action is AiSafetyAction.Block or AiSafetyAction.RouteLocalOnly)
            {
                return new ConsentedAiUnaryResult(
                    Succeeded: false,
                    ResultJson: null,
                    ErrorCode: safetyDecision.DiagnosticCode ?? "safety_blocked",
                    ErrorMessage: safetyDecision.Reason ?? "Request blocked by System-1 safety guard.",
                    SafetyDecision: safetyDecision);
            }
        }

        var prep = await PrepareExecutionAsync(operationId, routing, explicitSessionId: null, requiresChatProviderCheck: false, ct)
            .ConfigureAwait(false);
        if (!prep.Succeeded || prep.Session?.Host is null || prep.Session.LinkedCts is null || prep.Binding is null)
        {
            return new ConsentedAiUnaryResult(
                Succeeded: false,
                ResultJson: null,
                ErrorCode: prep.ErrorCode ?? "workspace_consent_required",
                ErrorMessage: prep.ErrorMessage ?? "Unified AI operation refused.");
        }

        var host = prep.Session.Host;
        var binding = prep.Binding;
        var linkedCts = prep.Session.LinkedCts;

        try
        {
            await using var registration = CreateInnerRegistration(host, binding.Configuration.Provider, prep.SessionId, prep.AllowCloudEgress);
            if (registration.Client is not AvaUnifiedAiClient avaClient)
            {
                return new ConsentedAiUnaryResult(
                    Succeeded: false,
                    ResultJson: null,
                    ErrorCode: "ava_client_unavailable",
                    ErrorMessage: "AvaUnifiedAiClient registration was unavailable.");
            }

            var effectiveContent = safetyCheckContent ?? string.Empty;
            var effectiveAirGapped = requestedAirGapped || !prep.AllowCloudEgress || routing.Mode == AiExecutionRoutingMode.OfflineOnly;
            AiSafetyDecision? outboundSafetyDecision = null;

            if (!effectiveAirGapped &&
                !string.IsNullOrEmpty(effectiveContent) &&
                (routing.Mode == AiExecutionRoutingMode.HybridWithPiiGuard || routing.RequireSystem1PiiGuard))
            {
                var outboundDecision = await EvaluateAsync(
                    new AiSafetyCheckRequest(
                        effectiveContent,
                        AiSafetyDirection.OutboundCloudPayload,
                        AiBackendKind.CloudProvider,
                        AllowRedaction: true),
                    linkedCts.Token).ConfigureAwait(false);

                if (outboundDecision.Action is AiSafetyAction.Block or AiSafetyAction.RouteLocalOnly ||
                    !outboundDecision.AllowsCloudEgress)
                {
                    return new ConsentedAiUnaryResult(
                        Succeeded: false,
                        ResultJson: null,
                        ErrorCode: outboundDecision.DiagnosticCode ?? "cloud_egress_blocked_by_safety",
                        ErrorMessage: outboundDecision.Reason ?? "Cloud egress refused by System-1 safety guard.",
                        SafetyDecision: outboundDecision);
                }

                if (outboundDecision.Action == AiSafetyAction.RedactAndAllow)
                {
                    if (outboundDecision.RedactedContent is null)
                    {
                        return new ConsentedAiUnaryResult(
                            Succeeded: false,
                            ResultJson: null,
                            ErrorCode: "safety_redaction_missing",
                            ErrorMessage: "System-1 safety guard requested redaction without supplying redacted content.",
                            SafetyDecision: outboundDecision);
                    }

                    effectiveContent = outboundDecision.RedactedContent;
                }

                outboundSafetyDecision = outboundDecision;

                if (!binding.IsLeaseCurrent())
                {
                    _controller.DetachHostIfCompromised(host);
                    return new ConsentedAiUnaryResult(
                        Succeeded: false,
                        ResultJson: null,
                        ErrorCode: "consent_lease_invalidated",
                        ErrorMessage: "Workspace consent was revoked or transitioned during Ava Core operation.");
                }
            }

            var unary = await invokeAsync(avaClient, effectiveContent, effectiveAirGapped, linkedCts.Token).ConfigureAwait(false);
            if (!binding.IsLeaseCurrent())
            {
                _controller.DetachHostIfCompromised(host);
                return new ConsentedAiUnaryResult(
                    Succeeded: false,
                    ResultJson: null,
                    ErrorCode: "consent_lease_invalidated",
                    ErrorMessage: "Workspace consent was revoked or transitioned during Ava Core operation.");
            }

            if (unary.Succeeded)
            {
                return new ConsentedAiUnaryResult(
                    Succeeded: true,
                    ResultJson: unary.ResultJson,
                    SafetyDecision: outboundSafetyDecision);
            }

            return new ConsentedAiUnaryResult(
                Succeeded: false,
                ResultJson: unary.ResultJson,
                ErrorCode: unary.ProtocolError?.Code ?? unary.StreamError?.Code ?? fallbackErrorCode,
                ErrorMessage: unary.ErrorMessage ?? unary.ProtocolError?.Message ?? unary.StreamError?.Message ?? "Ava Core operation failed.",
                SafetyDecision: outboundSafetyDecision);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested &&
                                               (linkedCts.IsCancellationRequested || !binding.IsLeaseCurrent()))
        {
            _controller.DetachHostIfCompromised(host);
            return new ConsentedAiUnaryResult(
                Succeeded: false,
                ResultJson: null,
                ErrorCode: "consent_lease_invalidated",
                ErrorMessage: "Workspace consent was revoked or transitioned during Ava Core operation.");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ObjectDisposedException)
        {
            return new ConsentedAiUnaryResult(
                Succeeded: false,
                ResultJson: null,
                ErrorCode: fallbackErrorCode,
                ErrorMessage: ex.Message);
        }
        finally
        {
            linkedCts.Dispose();
        }
    }

    private sealed record ExecutionPreparation(
        bool Succeeded,
        WorkspaceOwnerOperationBinding? Binding,
        WorkspaceOwnerConsentController.AcquiredHostCapabilitiesResult? Session,
        string? SessionId,
        bool AllowCloudEgress,
        string? ErrorCode,
        string? ErrorMessage);

    private async Task<ExecutionPreparation> PrepareExecutionAsync(
        string operationId,
        AiRoutingPolicy routing,
        string? explicitSessionId,
        bool requiresChatProviderCheck,
        CancellationToken ct)
    {
        var incarnation = _incarnationProvider();
        var configuration = _configurationProvider();

        if (!_controller.TryAuthorizeOperation(operationId, incarnation, configuration, out var binding, out var authReason) ||
            binding is null)
        {
            return new(false, null, null, null, false, "workspace_consent_required", authReason);
        }

        if (!TryValidateOperatingModeRouting(binding, routing, out var allowCloudNow, out var routeErrorCode, out var routeErrorMessage))
        {
            return new(false, binding, null, null, false, routeErrorCode, routeErrorMessage);
        }

        var targetsExplicitCloud = routing.Mode == AiExecutionRoutingMode.ExplicitModel &&
                                   IsExplicitCloudProvider(routing.ExplicitProviderId);
        if (!targetsExplicitCloud &&
            string.Equals(configuration.Provider, "none-bundled", StringComparison.Ordinal))
        {
            return new(
                false,
                binding,
                null,
                null,
                false,
                "configured_provider_none_bundled",
                "Configured provider is 'none-bundled'; no model weights are bundled and no silent cloud fallback was permitted.");
        }

        var statePath = _stateDirectoryProvider();
        Directory.CreateDirectory(statePath);
        Directory.CreateDirectory(incarnation.WorkspacePath);

        var session = await _controller.AcquireHostForUnifiedClientAsync(binding, statePath, _probeBaseDirectory, ct)
            .ConfigureAwait(false);
        if (!session.Admitted || session.Host is null || session.LinkedCts is null || session.Capabilities is null)
        {
            session.LinkedCts?.Dispose();
            return new(
                false,
                binding,
                null,
                null,
                false,
                "local_runtime_unavailable",
                session.Detail ?? "Unable to acquire active Ava session host.");
        }

        string? sessionId = explicitSessionId;
        if (requiresChatProviderCheck && !targetsExplicitCloud && string.IsNullOrWhiteSpace(sessionId))
        {
            var (opened, _, openedSessionId, openDetail) = await _controller.TryOpenWorkspaceAndSessionAsync(
                session.Host,
                binding,
                incarnation.WorkspacePath,
                session.LinkedCts.Token).ConfigureAwait(false);
            if (!opened || string.IsNullOrWhiteSpace(openedSessionId) || !binding.IsLeaseCurrent())
            {
                _controller.DetachHostIfCompromised(session.Host);
                session.LinkedCts.Dispose();
                return new(
                    false,
                    binding,
                    null,
                    null,
                    false,
                    "local_session_open_failed",
                    openDetail ?? "Unable to establish consented Ava workspace session.");
            }

            sessionId = openedSessionId;
        }

        return new(true, binding, session, sessionId, allowCloudNow, null, null);
    }

    private bool IsCloudEscalationPermitted(WorkspaceOwnerOperationBinding binding) =>
        binding.Mode == WorkspaceOwnerMode.LinkedConnectedSession && _cloudEscalationAllowed();

    private bool TryValidateOperatingModeRouting(
        WorkspaceOwnerOperationBinding binding,
        AiRoutingPolicy routing,
        out bool allowCloudNow,
        out string? errorCode,
        out string? errorMessage)
    {
        allowCloudNow = false;
        errorCode = null;
        errorMessage = null;

        var requestsOrPermitsCloud =
            routing.AllowCloudEgress ||
            routing.Mode is AiExecutionRoutingMode.CloudFallback or AiExecutionRoutingMode.HybridWithPiiGuard ||
            (routing.Mode == AiExecutionRoutingMode.ExplicitModel && IsExplicitCloudProvider(routing.ExplicitProviderId));

        if (!requestsOrPermitsCloud)
            return true;

        if (binding.Mode != WorkspaceOwnerMode.LinkedConnectedSession)
        {
            errorCode = "cloud_egress_requires_linked_connected_consent";
            errorMessage = "Cloud AI routing requires active LinkedConnectedSession workspace-owner consent.";
            return false;
        }

        if (!_cloudEscalationAllowed())
        {
            errorCode = "cloud_egress_disabled_by_policy";
            errorMessage = "Cloud AI escalation is disabled by explicit session privacy policy.";
            return false;
        }

        if (routing.AllowCloudEgress && !routing.RequireSystem1PiiGuard)
        {
            errorCode = "system1_pii_guard_required";
            errorMessage = "Outbound cloud AI routing requires System-1 PII and credential guarding.";
            return false;
        }

        allowCloudNow = routing.AllowCloudEgress;
        return true;
    }

    private UnifiedAiGovernanceRegistration CreateInnerRegistration(
        AvaManagedSessionHost host,
        string? configuredProvider,
        string? sessionId,
        bool allowCloudNow)
    {
        var defaultProvider = string.IsNullOrWhiteSpace(configuredProvider) ||
                              string.Equals(configuredProvider, "none-bundled", StringComparison.Ordinal)
            ? null
            : configuredProvider;
        var options = new UnifiedAiServiceOptions
        {
            DefaultSessionId = string.IsNullOrWhiteSpace(sessionId) ? "default" : sessionId,
            DefaultLocalProvider = defaultProvider,
            ReportedHardwareTier = _reportedHardwareTier,
            ReportedAvailableMemoryMegabytes = _reportedAvailableMemoryMegabytes,
            PreferNativeSystem1Guard = _preferNativeSystem1Guard,
            AllowCloudEgress = allowCloudNow,
            AllowStagedNativeRuntimeOpen = false,
            StagedBaseDirectory = _probeBaseDirectory,
        };

        return UnifiedAiHostFactory.Create(
            sessionHost: host,
            options: options,
            roleBinding: _roleBinding,
            cloudCredentialProvider: _cloudCredentialProvider,
            safetyGuard: _safetyGuard,
            rawCloudChatClient: allowCloudNow ? _cloudFallbackChatClient : null,
            localEmbeddingClient: _localEmbeddingClient,
            rawCloudEmbeddingClient: allowCloudNow ? _cloudEmbeddingClient : null,
            cachePathResolver: _cachePathResolver,
            consentGate: _consentGate,
            memKernelStore: _memKernelStore);
    }

    private static bool IsExplicitCloudProvider(string? explicitProviderId) =>
        explicitProviderId is not null &&
        explicitProviderId.StartsWith(CloudProviderPrefix, StringComparison.OrdinalIgnoreCase);
}

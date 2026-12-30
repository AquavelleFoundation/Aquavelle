// SPDX-License-Identifier: MPL-2.0
using Innvt.Framework.AI.Abstractions;

namespace Aquavelle.Assistant.Core;

/// <summary>
/// Bridges Aquavelle's session-scoped <see cref="WorkspaceOwnerConsentController"/> to Framework's
/// canonical fail-closed <see cref="IAiWorkspaceOwnerConsentGate"/> contract (<c>R917 / C1422</c>).
/// </summary>
public sealed class WorkspaceOwnerConsentGateAdapter : IAiWorkspaceOwnerConsentGate
{
    private readonly WorkspaceOwnerConsentController _controller;
    private readonly Func<WorkspaceIncarnation> _incarnationProvider;
    private readonly Func<AssistantConfigurationReviewSnapshot> _configurationProvider;
    private readonly Func<bool> _cloudEscalationAllowed;

    public WorkspaceOwnerConsentGateAdapter(
        WorkspaceOwnerConsentController controller,
        Func<WorkspaceIncarnation> incarnationProvider,
        Func<AssistantConfigurationReviewSnapshot> configurationProvider,
        Func<bool>? cloudEscalationAllowed = null)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(incarnationProvider);
        ArgumentNullException.ThrowIfNull(configurationProvider);

        _controller = controller;
        _incarnationProvider = incarnationProvider;
        _configurationProvider = configurationProvider;
        _cloudEscalationAllowed = cloudEscalationAllowed ?? (static () => false);
    }

    public AiWorkspaceConsentDecision TryAuthorize(string operationName, bool requiresCloudEgress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationName);

        var incarnation = _incarnationProvider();
        var configuration = _configurationProvider();
        if (!_controller.TryAuthorizeOperation(operationName, incarnation, configuration, out var binding, out var reason) ||
            binding is null)
        {
            var mappedStatus = _controller.CurrentStatus switch
            {
                WorkspaceOwnerConsentStatus.DefaultOff => AiWorkspaceConsentStatus.NotEnrolled,
                WorkspaceOwnerConsentStatus.Revoked or
                    WorkspaceOwnerConsentStatus.InvalidatedByTransition or
                    WorkspaceOwnerConsentStatus.Disposed => AiWorkspaceConsentStatus.Revoked,
                WorkspaceOwnerConsentStatus.DeniedNotNow or
                    WorkspaceOwnerConsentStatus.HostNotQualified or
                    WorkspaceOwnerConsentStatus.EpochExhausted => AiWorkspaceConsentStatus.Denied,
                _ => AiWorkspaceConsentStatus.Denied,
            };

            return new AiWorkspaceConsentDecision(
                IsAuthorized: false,
                Status: mappedStatus,
                ConsentGeneration: (ulong)Math.Max(0L, _controller.CurrentEpoch),
                WorkspaceScopeId: null,
                AllowCloudEgress: false,
                DenialReason: reason);
        }

        var allowCloud = binding.Mode == WorkspaceOwnerMode.LinkedConnectedSession && _cloudEscalationAllowed();
        if (requiresCloudEgress && !allowCloud)
        {
            return new AiWorkspaceConsentDecision(
                IsAuthorized: false,
                Status: AiWorkspaceConsentStatus.AuthorizedLocalOnly,
                ConsentGeneration: (ulong)Math.Max(0L, binding.Epoch),
                WorkspaceScopeId: binding.Incarnation.WorkspacePath,
                AllowCloudEgress: false,
                DenialReason: "Cloud egress requires LinkedConnectedSession workspace-owner consent and explicit opt-in.");
        }

        return new AiWorkspaceConsentDecision(
            IsAuthorized: true,
            Status: allowCloud ? AiWorkspaceConsentStatus.AuthorizedWithCloudEgress : AiWorkspaceConsentStatus.AuthorizedLocalOnly,
            ConsentGeneration: (ulong)Math.Max(0L, binding.Epoch),
            WorkspaceScopeId: binding.Incarnation.WorkspacePath,
            AllowCloudEgress: allowCloud);
    }
}

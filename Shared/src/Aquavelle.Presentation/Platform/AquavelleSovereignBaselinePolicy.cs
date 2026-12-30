// SPDX-License-Identifier: MPL-2.0
using Innvt.Framework.Abstractions.Services;
using Innvt.Framework.Core.Services;

namespace Aquavelle.Presentation.Platform;

/// <summary>
/// Evaluates Aquavelle's open-source self-host component baseline and sovereign hosting mode transitions
/// through shared Framework sovereign policy evaluators.
/// </summary>
public static class AquavelleSovereignBaselinePolicy
{
    public static IReadOnlyList<SovereignBaselineComponentDescriptor> BaselineComponents { get; } =
    [
        new(
            ComponentId: "aquavelle-app",
            LicenseFamily: SovereignLicenseFamily.Mpl2,
            DependencyKind: SovereignServiceDependencyKind.CoreRequiredSelfHost,
            NoticeReference: "App/LICENSE + App/THIRD_PARTY_NOTICES.md",
            SecurityMaintenanceOwner: "Aquavelle maintainers",
            RequiresActivationServer: false,
            DisablesCoreBaselineWhenAbsent: false),
        new(
            ComponentId: "aquavelle-server-baseline",
            LicenseFamily: SovereignLicenseFamily.Mpl2,
            DependencyKind: SovereignServiceDependencyKind.CoreRequiredSelfHost,
            NoticeReference: "Server/LICENSE + Server/NOTICE",
            SecurityMaintenanceOwner: "Aquavelle maintainers",
            RequiresActivationServer: false,
            DisablesCoreBaselineWhenAbsent: false),
        new(
            ComponentId: "innvt-framework",
            LicenseFamily: SovereignLicenseFamily.Mit,
            DependencyKind: SovereignServiceDependencyKind.CoreRequiredSelfHost,
            NoticeReference: "Dependencies/InnvtFramework/LICENSE + NOTICE",
            SecurityMaintenanceOwner: "Innvt Framework maintainers",
            RequiresActivationServer: false,
            DisablesCoreBaselineWhenAbsent: false),
    ];

    public static SovereignBaselineEvaluationResult EvaluateOpenSourceBaseline() =>
        SovereignOpenSourceBaselineEvaluator.Evaluate(BaselineComponents);

    public static SovereignTopologyProfile GetTopologyProfile(SovereignHostingMode mode) =>
        SovereignHostingModeCoordinator.GetTopologyProfile(mode);

    public static SovereignModeTransitionResult TryHostingModeTransition(SovereignModeTransitionRequest request) =>
        SovereignHostingModeCoordinator.TryTransition(request);
}

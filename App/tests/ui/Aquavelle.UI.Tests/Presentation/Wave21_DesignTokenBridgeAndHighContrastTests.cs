// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Aquavelle.Presentation.Design;
using Aquavelle.Presentation.Platform;
using Innvt.Framework.Abstractions.Media;
using Innvt.Framework.Abstractions.Presentation;
using Innvt.Framework.Abstractions.Services;
using Innvt.Framework.Core.Presentation;

namespace Aquavelle.UI.Tests.Presentation;

public sealed class Wave21_DesignTokenBridgeAndHighContrastTests
{
    private static string ResolveRepositoriesRoot([CallerFilePath] string? callerFilePath = null)
    {
        var dir = new FileInfo(callerFilePath!).Directory;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Shared/design/tokens.json")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Aquavelle/Repositories root.");
    }

    private static string ResolveOrganizationRoot([CallerFilePath] string? callerFilePath = null)
    {
        var dir = new DirectoryInfo(ResolveRepositoriesRoot(callerFilePath));
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Framework/design/tokens.json")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Organization root containing Framework.");
    }

    [Fact]
    public void BrandOverlayAndFigmaBridge_ValidateCanonicalTokensAndFailClosedOnMismatch()
    {
        var repoRoot = ResolveRepositoriesRoot();
        var orgRoot = ResolveOrganizationRoot();

        var overlayBytes = File.ReadAllBytes(Path.Combine(repoRoot, "Shared/design/tokens.json"));
        var overlayResult = AquavelleDesignTokenBridge.ValidateBrandOverlayJson(overlayBytes);
        Assert.True(overlayResult.IsValid);
        Assert.True(overlayResult.LightContrastRatio >= DesignTokenBrandOverlayEvaluator.MinimumWcagContrastRatio);
        Assert.True(overlayResult.DarkContrastRatio >= DesignTokenBrandOverlayEvaluator.MinimumWcagContrastRatio);

        var defaultResult = AquavelleDesignTokenBridge.ValidateDefaultBrandOverlay();
        Assert.True(defaultResult.IsValid);

        var canonicalTokensBytes = File.ReadAllBytes(Path.Combine(orgRoot, "Framework/design/tokens.json"));
        var expectedSha = Convert.ToHexStringLower(SHA256.HashData(canonicalTokensBytes));

        var entries = new[]
        {
            new DesignFigmaVariableBridgeEntry("Accent", AquavelleDesignTokenBridge.CanonicalFigmaVariableCollectionId, "VariableID:3:10", "Light", expectedSha, DesignFeatureReviewTag.Approved),
            new DesignFigmaVariableBridgeEntry("Accent", AquavelleDesignTokenBridge.CanonicalFigmaVariableCollectionId, "VariableID:3:10", "Dark", expectedSha, DesignFeatureReviewTag.Approved),
            new DesignFigmaVariableBridgeEntry("Background", AquavelleDesignTokenBridge.CanonicalFigmaVariableCollectionId, "VariableID:3:11", "Light", expectedSha, DesignFeatureReviewTag.Published),
        };

        var bridgeOk = AquavelleDesignTokenBridge.ValidateFigmaVariableBridge(entries, canonicalTokensBytes, expectedSha);
        Assert.True(bridgeOk.IsValid);
        Assert.Equal(3, bridgeOk.ValidatedEntryCount);

        var mismatchedEntries = new[]
        {
            new DesignFigmaVariableBridgeEntry("Accent", AquavelleDesignTokenBridge.CanonicalFigmaVariableCollectionId, "VariableID:3:10", "Light", new string('f', 64), DesignFeatureReviewTag.Approved),
        };
        var bridgeMismatch = AquavelleDesignTokenBridge.ValidateFigmaVariableBridge(mismatchedEntries, canonicalTokensBytes, expectedSha);
        Assert.False(bridgeMismatch.IsValid);
        Assert.Equal("token_source_sha256_mismatch", bridgeMismatch.RefusalReason);

        var unknownRoleEntries = new[]
        {
            new DesignFigmaVariableBridgeEntry("NonExistentCustomRole", AquavelleDesignTokenBridge.CanonicalFigmaVariableCollectionId, "VariableID:3:99", "Light", expectedSha, DesignFeatureReviewTag.Pending),
        };
        var bridgeUnknownRole = AquavelleDesignTokenBridge.ValidateFigmaVariableBridge(unknownRoleEntries, canonicalTokensBytes, expectedSha);
        Assert.False(bridgeUnknownRole.IsValid);
        Assert.StartsWith("unknown_canonical_token_role:", bridgeUnknownRole.RefusalReason, StringComparison.Ordinal);
    }

    [Fact]
    public void HighContrastAndRasterHeaderPolicies_PreservePolarityAndEnforceR885Bounds()
    {
        var hcDark = AquavelleDesignTokenBridge.ResolveHighContrastPolicy(
            HighContrastBasePolarity.Dark,
            highContrastEnabled: true,
            systemReducedTransparency: true,
            systemReducedMotion: true,
            requestSolidSurface: false,
            requestReducedMotion: false);
        Assert.True(hcDark.UseHighContrastClass);
        Assert.Equal(HighContrastBasePolarity.Dark, hcDark.PreservedPolarity);
        Assert.True(hcDark.UseSolidSurface);
        Assert.True(hcDark.UseReduceMotion);
        Assert.Equal(2.0, hcDark.StandardBorderThickness);
        Assert.Equal(255, hcDark.RequiredSurfaceAlpha);
        Assert.True(hcDark.UsesSharedThemeWithoutMasterFork);

        // Synthetic minimal valid 128x96 PNG header
        byte[] pngHeader =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, (byte)'I', (byte)'H', (byte)'D', (byte)'R',
            0x00, 0x00, 0x00, 0x80,
            0x00, 0x00, 0x00, 0x60,
        ];
        var pngPlan = AquavelleDesignTokenBridge.EvaluatePreviewRasterHeader(pngHeader, 16384);
        Assert.True(pngPlan.CanDecode);
        Assert.Equal(RasterDecodePlanStatus.Admitted, pngPlan.Status);
        Assert.Equal(RasterImageFormat.Png, pngPlan.Header!.Format);
        Assert.Equal(128, pngPlan.Header.Width);
        Assert.Equal(96, pngPlan.Header.Height);

        var corruptPlan = AquavelleDesignTokenBridge.EvaluatePreviewRasterHeader("not-an-image"u8, 128);
        Assert.False(corruptPlan.CanDecode);
        Assert.Equal(RasterDecodePlanStatus.InvalidOrUnsupportedHeader, corruptPlan.Status);

        var oversizedPlan = AquavelleDesignTokenBridge.EvaluatePreviewRasterHeader(pngHeader, 11L * 1024 * 1024);
        Assert.False(oversizedPlan.CanDecode);
        Assert.Equal(RasterDecodePlanStatus.EncodedBytesExceeded, oversizedPlan.Status);
    }

    [Fact]
    public void SovereignBaselinePolicy_ValidatesOpenSourceComponentsAndHostingModeTransitions()
    {
        var baseline = AquavelleSovereignBaselinePolicy.EvaluateOpenSourceBaseline();
        Assert.True(baseline.IsValid);
        Assert.Equal(3, baseline.VerifiedCoreComponentIds.Count);
        Assert.Empty(baseline.OptionalCommercialComponentIds);

        var localProfile = AquavelleSovereignBaselinePolicy.GetTopologyProfile(SovereignHostingMode.LocalOnly);
        Assert.False(localProfile.SupportsFederation);
        Assert.True(localProfile.PreservesLocalCoreDuringProviderOutage);

        var unconfirmed = AquavelleSovereignBaselinePolicy.TryHostingModeTransition(
            new SovereignModeTransitionRequest(SovereignHostingMode.LocalOnly, SovereignHostingMode.PersonalServer, HasExplicitUserConfirmation: false, HasValidatedEndpointOrLocalReturn: true));
        Assert.False(unconfirmed.IsAllowed);
        Assert.Equal("explicit_confirmation_required", unconfirmed.RefusalReason);

        var outageBlocked = AquavelleSovereignBaselinePolicy.TryHostingModeTransition(
            new SovereignModeTransitionRequest(SovereignHostingMode.PersonalServer, SovereignHostingMode.OrganizationServer, HasExplicitUserConfirmation: true, HasValidatedEndpointOrLocalReturn: true, IsProviderOutageActive: true));
        Assert.False(outageBlocked.IsAllowed);
        Assert.True(outageBlocked.PreservesLocalCoreWorkflows);

        var allowed = AquavelleSovereignBaselinePolicy.TryHostingModeTransition(
            new SovereignModeTransitionRequest(SovereignHostingMode.LocalOnly, SovereignHostingMode.PersonalServer, HasExplicitUserConfirmation: true, HasValidatedEndpointOrLocalReturn: true));
        Assert.True(allowed.IsAllowed);
        Assert.Equal(SovereignHostingMode.PersonalServer, allowed.ResultingMode);
    }
}

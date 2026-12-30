// SPDX-License-Identifier: MPL-2.0
using Innvt.Framework.Abstractions.Media;
using Innvt.Framework.Abstractions.Presentation;
using Innvt.Framework.Core.Media;
using Innvt.Framework.Core.Presentation;

namespace Aquavelle.Presentation.Design;

/// <summary>
/// Connects Aquavelle's canonical Clear water brand overlay, Figma file variable bridge, HighContrast
/// geometry/surface resolver, and R885 bounded preview raster header admission to shared Framework evaluators.
/// </summary>
public static class AquavelleDesignTokenBridge
{
    public const string CanonicalFigmaFileKey = "5XXiRwpfXGwyaZ4be0i24A";
    public const string CanonicalFigmaVariableCollectionId = "VariableCollectionId:3:5";

    private static readonly IBoundedRasterHeaderInspector HeaderInspector = new SupportedRasterHeaderAdmission();

    public static DesignBrandOverlayProfile AquavelleBrandOverlay { get; } = new(
        SchemaVersion: 1,
        PaletteMode: DesignTokenBrandOverlayEvaluator.BrandOverlayModeV1,
        Accent: new DesignBrandColorPair("#0a6ac4", "#56d6ec"),
        OnAccent: new DesignBrandColorPair("#ffffff", "#05202c"),
        Name: "Aquavelle Clear water",
        Description: "Aquavelle blue and cyan accent pairs over the inherited Innvt neutral palette.");

    public static BoundedRasterPolicy DefaultPreviewRasterPolicy => BoundedRasterPolicy.AquavellePreviewDefault;

    public static DesignBrandOverlayEvaluationResult ValidateDefaultBrandOverlay() =>
        DesignTokenBrandOverlayEvaluator.EvaluateBrandOverlay(AquavelleBrandOverlay);

    public static DesignBrandOverlayEvaluationResult ValidateBrandOverlayJson(ReadOnlySpan<byte> overlayJsonUtf8) =>
        DesignTokenBrandOverlayEvaluator.ParseAndValidateBrandOverlayJson(overlayJsonUtf8);

    public static DesignFigmaBridgeValidationResult ValidateFigmaVariableBridge(
        IReadOnlyList<DesignFigmaVariableBridgeEntry> entries,
        ReadOnlySpan<byte> canonicalTokensJsonUtf8,
        string expectedTokenSourceSha256)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var roles = DesignTokenBrandOverlayEvaluator.ParseCanonicalColorRolesJson(canonicalTokensJsonUtf8);
        return DesignTokenBrandOverlayEvaluator.ValidateFigmaVariableBridge(entries, roles, expectedTokenSourceSha256);
    }

    public static HighContrastResolvedPolicy ResolveHighContrastPolicy(
        HighContrastBasePolarity basePolarity,
        bool highContrastEnabled,
        bool systemReducedTransparency,
        bool systemReducedMotion,
        bool requestSolidSurface,
        bool requestReducedMotion,
        bool isWindowActive = true,
        bool isLoading = false) =>
        HighContrastPolicyEvaluator.Resolve(new HighContrastModeContract(
            BasePolarity: basePolarity,
            HighContrastEnabled: highContrastEnabled,
            SystemReducedTransparency: systemReducedTransparency,
            SystemReducedMotion: systemReducedMotion,
            RequestSolidSurface: requestSolidSurface,
            RequestReducedMotion: requestReducedMotion,
            IsWindowActive: isWindowActive,
            IsLoading: isLoading));

    public static BoundedRasterDecodePlan EvaluatePreviewRasterHeader(
        ReadOnlySpan<byte> headerBytes,
        long totalEncodedBytes,
        int? requestedMaxEdge = null) =>
        HeaderInspector.EvaluateHeaderPlan(headerBytes, totalEncodedBytes, DefaultPreviewRasterPolicy, requestedMaxEdge);
}

// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Aquavelle contributors.
using Innvt.Framework.Core.Layout;

namespace Aquavelle.Presentation.Platform;

/// <summary>Product area identifiers across Aquavelle's eight core functional domains.</summary>
public enum AquavelleProductArea
{
    LocalWorkspace = 0,
    Community = 1,
    Content = 2,
    Discovery = 3,
    Family = 4,
    Market = 5,
    Haven = 6,
    ProfileAndAssistant = 7,
}

/// <summary>Honest surface delivery classification distinguishing native workspaces from deliberate handoffs.</summary>
public enum AquavelleSurfaceCapabilityMode
{
    NativeFull = 0,
    CompanionReadOnlyGlance = 1,
    DeliberateHandoff = 2,
    UnsupportedPendingQualification = 3,
}

/// <summary>Describes how a product area maps onto a target form factor without inventing unverified capabilities.</summary>
public sealed record AquavelleSurfaceAreaMapping(
    AquavelleProductArea Area,
    DeviceFormFactorClass SurfaceClass,
    string SurfaceLabel,
    AquavelleSurfaceCapabilityMode Mode,
    bool PreservesLocalOnlyOperation,
    bool RequiresActiveCompanion,
    string Rationale);

/// <summary>
/// Authoritative eight-area capability catalog across Desktop, Phone/Tablet, Foldables, Watch, Wear OS,
/// visionOS, Android XR, and lightweight Android eyewear (<c>R1103</c> / <c>R1110</c>).
/// </summary>
public static class AquavelleSurfaceCapabilityCatalog
{
    private static readonly AquavelleSurfaceAreaMapping[] AllMappings = BuildMappings();

    public static IReadOnlyList<AquavelleSurfaceAreaMapping> Mappings => AllMappings;

    public static IReadOnlyList<AquavelleSurfaceAreaMapping> GetForSurface(string surfaceLabel)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(surfaceLabel);
        return AllMappings
            .Where(mapping => string.Equals(mapping.SurfaceLabel, surfaceLabel, StringComparison.Ordinal))
            .ToArray();
    }

    public static AquavelleSurfaceAreaMapping? Find(AquavelleProductArea area, string surfaceLabel)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(surfaceLabel);
        return AllMappings.FirstOrDefault(mapping =>
            mapping.Area == area && string.Equals(mapping.SurfaceLabel, surfaceLabel, StringComparison.Ordinal));
    }

    private static AquavelleSurfaceAreaMapping[] BuildMappings()
    {
        var rows = new List<AquavelleSurfaceAreaMapping>(64);
        foreach (AquavelleProductArea area in Enum.GetValues<AquavelleProductArea>())
        {
            rows.Add(new(
                area,
                DeviceFormFactorClass.DesktopExpanded,
                "Desktop",
                AquavelleSurfaceCapabilityMode.NativeFull,
                PreservesLocalOnlyOperation: true,
                RequiresActiveCompanion: false,
                "Full local-first desktop workspace with independent offline persistence and connected opt-in."));

            rows.Add(new(
                area,
                DeviceFormFactorClass.PhoneCompact,
                "PhoneAndTablet",
                AquavelleSurfaceCapabilityMode.NativeFull,
                PreservesLocalOnlyOperation: true,
                RequiresActiveCompanion: false,
                "Adaptive single-pane phone and expanded tablet views hosted on Android and iOS."));

            rows.Add(new(
                area,
                DeviceFormFactorClass.FoldableDualPane,
                "Foldable",
                AquavelleSurfaceCapabilityMode.NativeFull,
                PreservesLocalOnlyOperation: true,
                RequiresActiveCompanion: false,
                "Adaptive list-detail and hinge-aware panes driven by Framework WindowRegionSnapshot posture resolution."));

            rows.Add(MapWristSurface(area, "AppleWatch", isWearOs: false));
            rows.Add(MapWristSurface(area, "WearOs", isWearOs: true));
            rows.Add(MapSpatialSurface(area, "VisionOs"));
            rows.Add(MapSpatialSurface(area, "AndroidXr"));
            rows.Add(MapEyewearSurface(area));
        }

        return rows.ToArray();
    }

    private static AquavelleSurfaceAreaMapping MapWristSurface(
        AquavelleProductArea area,
        string surfaceLabel,
        bool isWearOs) => area switch
    {
        AquavelleProductArea.LocalWorkspace => new(
            area,
            DeviceFormFactorClass.Watch,
            surfaceLabel,
            AquavelleSurfaceCapabilityMode.CompanionReadOnlyGlance,
            PreservesLocalOnlyOperation: false,
            RequiresActiveCompanion: true,
            isWearOs
                ? "Read-only AQWATCH1 companion viewport preview; GMS Wear Data Layer relay remains unactivated pending qualification."
                : "Phone-reviewed read-only saved project and task glance over WatchConnectivity with explicit phone continuation."),
        AquavelleProductArea.ProfileAndAssistant => new(
            area,
            DeviceFormFactorClass.Watch,
            surfaceLabel,
            AquavelleSurfaceCapabilityMode.DeliberateHandoff,
            PreservesLocalOnlyOperation: false,
            RequiresActiveCompanion: true,
            "Explicit phone handoff only; no standalone account login, password entry, or autonomous assistant authority on wrist."),
        _ => new(
            area,
            DeviceFormFactorClass.Watch,
            surfaceLabel,
            AquavelleSurfaceCapabilityMode.DeliberateHandoff,
            PreservesLocalOnlyOperation: false,
            RequiresActiveCompanion: true,
            "Deliberate continuation handoff to the active paired phone; dense authoring and rich feeds stay off wrist."),
    };

    private static AquavelleSurfaceAreaMapping MapSpatialSurface(AquavelleProductArea area, string surfaceLabel) =>
        new(
            area,
            DeviceFormFactorClass.SpatialWindow,
            surfaceLabel,
            AquavelleSurfaceCapabilityMode.UnsupportedPendingQualification,
            PreservesLocalOnlyOperation: true,
            RequiresActiveCompanion: false,
            $"Spatial navigation plan contracts are mapped via Framework AdaptivePostureNavigationPlanner; {surfaceLabel} native host binaries and hardware remain pending physical SDK/device qualification.");

    private static AquavelleSurfaceAreaMapping MapEyewearSurface(AquavelleProductArea area) => area switch
    {
        AquavelleProductArea.LocalWorkspace => new(
            area,
            DeviceFormFactorClass.Watch,
            "AndroidEyewear",
            AquavelleSurfaceCapabilityMode.DeliberateHandoff,
            PreservesLocalOnlyOperation: false,
            RequiresActiveCompanion: true,
            "Scoped companion audio/task-glance handoff candidate only; no standalone display, camera/AR sensor, or autonomous equipment authority is claimed."),
        _ => new(
            area,
            DeviceFormFactorClass.Watch,
            "AndroidEyewear",
            AquavelleSurfaceCapabilityMode.UnsupportedPendingQualification,
            PreservesLocalOnlyOperation: false,
            RequiresActiveCompanion: true,
            "Unsupported on companion audio/display eyewear without an active companion handset and platform XR/eyewear SDK qualification."),
    };
}

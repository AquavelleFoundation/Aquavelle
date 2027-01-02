// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Aquavelle contributors.

#if !INNVT_FRAMEWORK_OPENSOURCE
using Innvt.Framework.Abstractions.Onboarding;
#else
using Innvt.Framework.Contracts.Onboarding;
#endif

namespace Aquavelle.UI.Features.Onboarding;

/// <summary>
/// Canonical Aquavelle Wave 33 visual onboarding, terms summary, and versioned release highlight copy
/// aligned strictly to Clear Water aquaculture, nature sanctuaries, and local-first field science.
/// </summary>
public static class AquavelleOnboardingContent
{
    public const string CurrentAppVersion = "0.4.4";
    public const string CurrentTermsVersion = "2026-12-30";
    public const string AppDisplayName = "Aquavelle";
    public const string AppFolderName = "Aquavelle";

    public const string WelcomeHeadline = "Clear water & living sanctuaries";

    public const string WelcomeSubtitle =
        "Encrypted field notebooks for living water.";

    public const string TermsSummary =
        "Encrypted on device. Optional Innvt One cloud sync.";

    public const string FullAgreementText =
        "Aquavelle Terms of Use, User Agreement & Privacy Promise (Effective 2026-12-30)\n\n" +
        "1. Local-First & Encrypted by Default: Your field journals, habitat logs, aquaculture records, and encryption keys stay local-first and encrypted on devices you control.\n" +
        "2. Optional Cloud Sync & Server Features — Your Choice: Optional Innvt One encrypted cloud sync, connected community spaces, and server features activate only when you explicitly sign in or enable them through private Framework boundaries.\n" +
        "3. Zero Ads & Zero Hidden Tracking: We never scan your workspace for advertising, sell personal research records, or run hidden background telemetry. Ask Ava runs locally first, and optional cloud AI requires explicit consent.\n" +
        "4. Portable CNSA 2.0 Encrypted Backups: Workspace exports use CNSA 2.0 INNVTKE1 (ML-KEM-1024 + HKDF-SHA-512 + AES-256-GCM) and FIPS 204 ML-DSA-87 verification across This Device, iCloud Drive, Google Drive, OneDrive, or any folder you trust.\n" +
        "5. Ownership & Settings Access: You retain complete ownership of your records and observations, and can review these Terms or change backup settings anytime from Settings.";

#if !INNVT_FRAMEWORK_OPENSOURCE
    public static IReadOnlyList<InnvtTermsHighlight> TermsHighlights { get; } = Array.AsReadOnly(
    [
        new InnvtTermsHighlight(
            "lock-filled",
            "Encrypted on device",
            "Your journals and keys stay yours."),
        new InnvtTermsHighlight(
            "devices",
            "Optional cloud sync",
            "Innvt One connects only when you choose."),
        new InnvtTermsHighlight(
            "verified-user-filled",
            "Zero hidden tracking",
            "No ads, profiling, or background tracking."),
        new InnvtTermsHighlight(
            "save",
            "Portable encrypted backups",
            "Save locally or in any trusted folder."),
    ]);

    public static IReadOnlyList<InnvtOnboardingStoryItem> StoryItems { get; } = Array.AsReadOnly(
    [
        new InnvtOnboardingStoryItem(
            "droplet",
            "Aquaculture & Science",
            "Water chemistry, aeration, and pond notes"),
        new InnvtOnboardingStoryItem(
            "compass",
            "Living Sanctuaries",
            "Document wetlands and reefs by choice"),
        new InnvtOnboardingStoryItem(
            "shield",
            "Private Companion",
            "On-device Ask Ava with explicit consent"),
    ]);

    public static InnvtWhatsNewRelease CurrentRelease { get; } = new(
        CurrentAppVersion,
        "Calm visual setup & backups",
        [
            new InnvtWhatsNewHighlight(
                "sparkles",
                "Animated Setup",
                "Clear visual steps that wait for you."),
            new InnvtWhatsNewHighlight(
                "shield",
                "Flexible Backups",
                "Local, cloud drive, or custom folder."),
            new InnvtWhatsNewHighlight(
                "refresh",
                "Easy Settings",
                "Switch destinations or revisit Terms anytime."),
        ],
        "Release 0.4.4 adds animated welcome halos, frosted icon medallions, single-action onboarding, and verified recovery.");
#else
    public static IReadOnlyList<InnvtContractTermsHighlight> TermsHighlights { get; } = Array.AsReadOnly(
    [
        new InnvtContractTermsHighlight(
            "lock-filled",
            "Encrypted on device",
            "Your journals and keys stay yours."),
        new InnvtContractTermsHighlight(
            "devices",
            "Optional cloud sync",
            "Innvt One connects only when you choose."),
        new InnvtContractTermsHighlight(
            "verified-user-filled",
            "Zero hidden tracking",
            "No ads, profiling, or background tracking."),
        new InnvtContractTermsHighlight(
            "save",
            "Portable encrypted backups",
            "Save locally or in any trusted folder."),
    ]);

    public static IReadOnlyList<InnvtContractStoryItem> StoryItems { get; } = Array.AsReadOnly(
    [
        new InnvtContractStoryItem(
            "Aquaculture & Science",
            "Water chemistry, aeration, and pond notes",
            "droplet"),
        new InnvtContractStoryItem(
            "Living Sanctuaries",
            "Document wetlands and reefs by choice",
            "compass"),
        new InnvtContractStoryItem(
            "Private Companion",
            "On-device workspace with encrypted backups",
            "shield"),
    ]);

    public static InnvtContractWhatsNewRelease CurrentRelease { get; } = new(
        CurrentAppVersion,
        "Calm visual setup & backups",
        [
            new InnvtContractWhatsNewHighlight(
                "Animated Setup",
                "Clear visual steps that wait for you.",
                "sparkles"),
            new InnvtContractWhatsNewHighlight(
                "Flexible Backups",
                "Local, cloud drive, or custom folder.",
                "shield"),
            new InnvtContractWhatsNewHighlight(
                "Easy Settings",
                "Switch destinations or revisit Terms anytime.",
                "refresh"),
        ],
        "Release 0.4.4 adds animated welcome halos, frosted icon medallions, single-action onboarding, and verified recovery.");
#endif
}

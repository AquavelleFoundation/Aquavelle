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

    public const string WelcomeHeadline = "Clear water, sanctuaries & field science";

    public const string WelcomeSubtitle =
        "Local-first and encrypted on your device by default — calm tools for aquaculture, living sanctuaries, and optional connected sharing when you choose.";

    public const string TermsSummary =
        "Local-first and encrypted on your device by default; optional Innvt One encrypted cloud sync and server features activate only when you choose them.";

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
            "Encrypted on your device",
            "Local-first and encrypted on your device by default so your research stays yours."),
        new InnvtTermsHighlight(
            "devices",
            "Optional cloud & server features",
            "Optional Innvt One encrypted cloud sync and server features activate only when you choose them."),
        new InnvtTermsHighlight(
            "verified-user-filled",
            "Zero ads or hidden tracking",
            "No ad profiling, hidden telemetry, or data brokers; optional cloud AI stays opt-in."),
        new InnvtTermsHighlight(
            "save",
            "Portable CNSA 2.0 backups",
            "Export encrypted backups to This Device, iCloud Drive, Google Drive, OneDrive, or any folder."),
    ]);

    public static IReadOnlyList<InnvtOnboardingStoryItem> StoryItems { get; } = Array.AsReadOnly(
    [
        new InnvtOnboardingStoryItem(
            "droplet",
            "Aquaculture & Field Science",
            "Track water chemistry, biofilter tuning, and pond journals on your device by default."),
        new InnvtOnboardingStoryItem(
            "compass",
            "Living Sanctuaries",
            "Document mangrove reserves, wetlands, and ecological havens — with optional connected sharing when you choose."),
        new InnvtOnboardingStoryItem(
            "shield",
            "Private Local Companion",
            "Ask Ava runs locally by default; optional connected guidance activates only with your consent."),
    ]);

    public static InnvtWhatsNewRelease CurrentRelease { get; } = new(
        CurrentAppVersion,
        "Guided setup & post-quantum backups",
        [
            new InnvtWhatsNewHighlight(
                "sparkles",
                "Zero-Flash Guided Setup",
                "First-run onboarding waits until you finish, while returning launches open straight into your workspace."),
            new InnvtWhatsNewHighlight(
                "shield",
                "WhatsApp-Style Backup Choice",
                "Pick This Device, iCloud Drive, Google Drive, OneDrive, or a custom folder sealed with CNSA 2.0 encryption."),
            new InnvtWhatsNewHighlight(
                "refresh",
                "Settings Access Anytime",
                "Revisit What's New, review Terms & Privacy, or switch your backup destination whenever you choose."),
        ],
        "Release 0.4.4 integrates Framework Wave 37 draggable overlay chrome, Google-style structured Terms highlights, " +
        "InnvtBackupLocationResolver, and INNVTKE1 + ML-DSA-87 verified backup manifests.");
#else
    public static IReadOnlyList<InnvtContractTermsHighlight> TermsHighlights { get; } = Array.AsReadOnly(
    [
        new InnvtContractTermsHighlight(
            "lock-filled",
            "Encrypted on your device",
            "Local-first and encrypted on your device by default so your research stays yours."),
        new InnvtContractTermsHighlight(
            "devices",
            "Optional cloud & server features",
            "Optional Innvt One encrypted cloud sync and server features activate only when you choose them."),
        new InnvtContractTermsHighlight(
            "verified-user-filled",
            "Zero ads or hidden tracking",
            "No ad profiling, hidden telemetry, or data brokers; optional cloud AI stays opt-in."),
        new InnvtContractTermsHighlight(
            "save",
            "Portable CNSA 2.0 backups",
            "Export encrypted backups to This Device, iCloud Drive, Google Drive, OneDrive, or any folder."),
    ]);

    public static IReadOnlyList<InnvtContractStoryItem> StoryItems { get; } = Array.AsReadOnly(
    [
        new InnvtContractStoryItem(
            "Aquaculture & Field Science",
            "Track water chemistry, biofilter tuning, and pond journals on your device by default.",
            "droplet"),
        new InnvtContractStoryItem(
            "Living Sanctuaries",
            "Document mangrove reserves, wetlands, and ethical havens with optional connected sharing.",
            "compass"),
        new InnvtContractStoryItem(
            "Private Local Companion",
            "Local-first and encrypted on your device by default, with optional portable CNSA 2.0 backups.",
            "shield"),
    ]);

    public static InnvtContractWhatsNewRelease CurrentRelease { get; } = new(
        CurrentAppVersion,
        "Guided setup & post-quantum backups",
        [
            new InnvtContractWhatsNewHighlight(
                "Zero-Flash Guided Setup",
                "First-run onboarding stays visible until completed, while returning launches open straight into your workspace.",
                "sparkles"),
            new InnvtContractWhatsNewHighlight(
                "Flexible Backup Destination",
                "Pick This Device, iCloud Drive, Google Drive, OneDrive, or a custom folder sealed with CNSA 2.0 encryption.",
                "shield"),
            new InnvtContractWhatsNewHighlight(
                "Settings Access Anytime",
                "Revisit What's New, review Terms & Privacy, or change your backup destination anytime in Settings.",
                "refresh"),
        ],
        "Release 0.4.4 integrates the Apache-2.0 contract onboarding gate and CNSA 2.0 INNVTKE1 + ML-DSA-87 workspace backups.");
#endif
}

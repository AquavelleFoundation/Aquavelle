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
        "A calm local-first workspace for aquaculture, living habitats, and private on-device guidance.";

    public const string TermsSummary =
        "Your workspace and field history stay private on this device. Expand to read Terms & Privacy.";

    public const string FullAgreementText =
        "By continuing, you acknowledge the Aquavelle Terms of Use, User Agreement, and Privacy Promise.\n\n" +
        "1. Local-First Data Custody: Field journals, habitat logs, and encryption keys stay on devices you control.\n" +
        "2. Zero Tracking Telemetry: Aquavelle runs locally without selling data or tracking your research.\n" +
        "3. Post-Quantum Encrypted Backups: Workspace exports use CNSA 2.0 INNVTKE1 (ML-KEM-1024 + HKDF-SHA-512 + AES-256-GCM) " +
        "and FIPS 204 ML-DSA-87 verification before restoring.\n" +
        "4. Shared Services Boundary: Optional connected features and future Innvt One Cloud Sync operate solely through private Framework boundaries.";

#if !INNVT_FRAMEWORK_OPENSOURCE
    public static IReadOnlyList<InnvtOnboardingStoryItem> StoryItems { get; } = Array.AsReadOnly(
    [
        new InnvtOnboardingStoryItem(
            "droplet",
            "Aquaculture & Field Science",
            "Track water chemistry, biofilter tuning, and pond journals offline."),
        new InnvtOnboardingStoryItem(
            "compass",
            "Living Sanctuaries",
            "Document mangrove reserves, wetlands, and ethical ecological havens."),
        new InnvtOnboardingStoryItem(
            "shield",
            "Private Local Companion",
            "Ask Ava works locally first with zero silent cloud telemetry."),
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
        "Release 0.4.4 integrates Framework Wave 33 three-state startup routing (FirstRun -> UpdateWhatsNew -> Ready), " +
        "InnvtBackupLocationResolver, and INNVTKE1 + ML-DSA-87 verified backup manifests.");
#else
    public static IReadOnlyList<InnvtContractStoryItem> StoryItems { get; } = Array.AsReadOnly(
    [
        new InnvtContractStoryItem(
            "Aquaculture & Field Science",
            "Track water chemistry, biofilter tuning, and pond journals offline.",
            "droplet"),
        new InnvtContractStoryItem(
            "Living Sanctuaries",
            "Document mangrove reserves, wetlands, and ethical ecological havens.",
            "compass"),
        new InnvtContractStoryItem(
            "Private Local Companion",
            "Keep your local research history private with CNSA 2.0 encrypted backups.",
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

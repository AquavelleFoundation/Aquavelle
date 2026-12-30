// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Aquavelle contributors.

using Aquavelle.Presentation.Companion;
using Aquavelle.Presentation.Preferences;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
#if !INNVT_FRAMEWORK_OPENSOURCE
using Innvt.Framework.Abstractions.Onboarding;
using Innvt.Framework.Avalonia.Controls;
#else
using Innvt.Framework.Contracts.Avalonia;
using Innvt.Framework.Contracts.Onboarding;
#endif

namespace Aquavelle.UI.Features.Onboarding;

/// <summary>
/// Builds cross-platform Wave 33 onboarding, What's New, backup preference, and Terms review overlays
/// aligned to Framework shared controls (with Apache-2.0 contract fallbacks for <c>OpenSource</c> builds).
/// </summary>
public static class AquavelleOnboardingOverlayFactory
{
#if !INNVT_FRAMEWORK_OPENSOURCE
    public static Control BuildOnboardingFlowHost(
        AquavelleOnboardingCoordinator coordinator,
        AppearanceViewModel appearance,
        bool isVendorMode,
        Action<bool> setVendorMode,
        Action<InnvtOnboardingCompletionArgs> onCompleted)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(appearance);
        ArgumentNullException.ThrowIfNull(setVendorMode);
        ArgumentNullException.ThrowIfNull(onCompleted);

        var logo = new CompanionView
        {
            Width = 72,
            Height = 50,
            IsActive = false,
            ReduceMotion = appearance.EffectiveReduceMotion,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        var state = coordinator.CurrentState;
        var host = new InnvtOnboardingFlowHost
        {
            AppDisplayName = AquavelleOnboardingContent.AppDisplayName,
            LogoContent = logo,
            Headline = AquavelleOnboardingContent.WelcomeHeadline,
            Subtitle = AquavelleOnboardingContent.WelcomeSubtitle,
            StoryItems = AquavelleOnboardingContent.StoryItems,
            TermsSummary = AquavelleOnboardingContent.TermsSummary,
            FullAgreementText = AquavelleOnboardingContent.FullAgreementText,
            DetectedLocations = coordinator.DetectBackupLocations(),
            SelectedBackupProvider = state.BackupProvider == InnvtBackupProvider.InnvtOneFuture
                ? InnvtBackupProvider.LocalOnly
                : state.BackupProvider,
            BackupCustomPath = state.BackupCustomPath,
            SelectedBackupCadence = state.BackupCadence,
            QuickStartTitle = "Choose your Aquavelle perspective",
            QuickStartSubtitle = "You can switch between Member and Vendor views anytime from the toolbar.",
            FinishButtonText = "Open Aquavelle",
            IsSolid = appearance.EffectiveSolid,
            IsReducedMotion = appearance.EffectiveReduceMotion,
            ProductQuickStartContent = BuildRoleQuickStart(isVendorMode, setVendorMode),
        };

        host.BrowseFolderCommand = new AsyncRelayCommand(async () =>
        {
            var picked = await coordinator.PickCustomFolderAsync().ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                host.SelectedBackupProvider = InnvtBackupProvider.CustomFolder;
                host.BackupCustomPath = picked;
            }
        });

        host.OnboardingCompleted += (_, args) => onCompleted(args);

        var backdrop = new Grid();
        backdrop.Children.Add(host);
        return backdrop;
    }

    public static Control BuildWhatsNewDialog(
        AppearanceViewModel appearance,
        Action onContinue)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        ArgumentNullException.ThrowIfNull(onContinue);

        var dialog = new InnvtWhatsNewDialog
        {
            AppDisplayName = AquavelleOnboardingContent.AppDisplayName,
            LogoContent = new CompanionView
            {
                Width = 64,
                Height = 44,
                IsActive = false,
                ReduceMotion = appearance.EffectiveReduceMotion,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
            Release = AquavelleOnboardingContent.CurrentRelease,
            IsSolid = appearance.EffectiveSolid,
            IsReducedMotion = appearance.EffectiveReduceMotion,
        };
        dialog.ContinueRequested += (_, _) => onContinue();
        return dialog;
    }

    public static Control BuildBackupPreferencesSheet(
        AquavelleOnboardingCoordinator coordinator,
        AppearanceViewModel appearance,
        Action onSavedOrClosed)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(appearance);
        ArgumentNullException.ThrowIfNull(onSavedOrClosed);

        var state = coordinator.CurrentState;
        var step = new InnvtBackupPreferenceStep
        {
            DetectedLocations = coordinator.DetectBackupLocations(),
            SelectedProvider = state.BackupProvider == InnvtBackupProvider.InnvtOneFuture
                ? InnvtBackupProvider.LocalOnly
                : state.BackupProvider,
            CustomFolderPath = state.BackupCustomPath,
            SelectedCadence = state.BackupCadence,
            ShowBackButton = false,
            ContinueButtonText = "Save Backup Destination",
            SetupLaterButtonText = "Cancel",
            IsReducedMotion = appearance.EffectiveReduceMotion,
        };

        var errorText = new TextBlock
        {
            Name = "PART_SettingsBackupError",
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
            Foreground = Brushes.IndianRed,
        };

        step.BrowseFolderCommand = new AsyncRelayCommand(async () =>
        {
            var picked = await coordinator.PickCustomFolderAsync().ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                step.SelectedProvider = InnvtBackupProvider.CustomFolder;
                step.CustomFolderPath = picked;
                errorText.IsVisible = false;
            }
        });

        step.ContinueRequested += (_, _) =>
        {
            if (step.SelectedProvider == InnvtBackupProvider.CustomFolder
                && string.IsNullOrWhiteSpace(step.CustomFolderPath))
            {
                errorText.Text = "Please choose or enter a backup folder path before saving.";
                errorText.IsVisible = true;
                return;
            }

            errorText.IsVisible = false;
            coordinator.UpdateBackupPreference(step.SelectedProvider, step.CustomFolderPath, step.SelectedCadence);
            onSavedOrClosed();
        };
        step.SetupLaterRequested += (_, _) => onSavedOrClosed();

        return WrapModalGlassSurface(appearance.EffectiveSolid, new StackPanel
        {
            Spacing = 10,
            Children = { step, errorText },
        });
    }

    public static Control BuildTermsReviewSheet(
        AquavelleOnboardingCoordinator coordinator,
        AppearanceViewModel appearance,
        Action onClose)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(appearance);
        ArgumentNullException.ThrowIfNull(onClose);

        var agreementCard = new InnvtExpandableAgreementCard
        {
            SummaryText = $"{AquavelleOnboardingContent.TermsSummary} ({coordinator.TermsAcceptanceSummary})",
            FullAgreementText = AquavelleOnboardingContent.FullAgreementText,
            IsExpanded = true,
            IsReducedMotion = appearance.EffectiveReduceMotion,
        };

        var closeBtn = new Button
        {
            Name = "PART_CloseTermsSheetButton",
            Content = "Close",
            Classes = { "primary" },
            HorizontalAlignment = HorizontalAlignment.Right,
            MinHeight = 40,
            Padding = new Thickness(20, 8),
        };
        closeBtn.Click += (_, _) => onClose();

        return WrapModalGlassSurface(appearance.EffectiveSolid, new StackPanel
        {
            Spacing = 14,
            Children =
            {
                new TextBlock { Text = "Terms & Privacy Promise", FontSize = 20, FontWeight = FontWeight.SemiBold },
                agreementCard,
                closeBtn,
            },
        });
    }

    private static Control BuildRoleQuickStart(bool initialVendorMode, Action<bool> setVendorMode)
    {
        var memberRadio = new RadioButton
        {
            Name = "PART_OnboardingRoleMember",
            Content = "Member — Stream, field research & sanctuaries",
            GroupName = "AquavelleOnboardingRole",
            IsChecked = !initialVendorMode,
        };
        var vendorRadio = new RadioButton
        {
            Name = "PART_OnboardingRoleVendor",
            Content = "Vendor — Sustainable habitats & equipment offerings",
            GroupName = "AquavelleOnboardingRole",
            IsChecked = initialVendorMode,
        };
        memberRadio.IsCheckedChanged += (_, _) =>
        {
            if (memberRadio.IsChecked == true) setVendorMode(false);
        };
        vendorRadio.IsCheckedChanged += (_, _) =>
        {
            if (vendorRadio.IsChecked == true) setVendorMode(true);
        };

        return new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(80, 20, 148, 176)),
            Padding = new Thickness(14),
            Child = new StackPanel
            {
                Spacing = 8,
                Children = { memberRadio, vendorRadio },
            },
        };
    }

    private static Control WrapModalGlassSurface(bool isSolid, Control content)
    {
        var scrim = new Border { Background = new SolidColorBrush(Color.FromArgb(140, 6, 18, 28)) };
        var surface = new GlassSurface
        {
            IsSolid = isSolid,
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(22),
            MaxWidth = 720,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Child = content,
        };

        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Grid
            {
                Margin = new Thickness(16),
                Children = { surface },
            },
        };
        return new Grid { Children = { scrim, scroller } };
    }
#else
    public static Control BuildOnboardingFlowHost(
        AquavelleOnboardingCoordinator coordinator,
        AppearanceViewModel appearance,
        bool isVendorMode,
        Action<bool> setVendorMode,
        Action<InnvtContractBackupProvider, string?, InnvtContractBackupCadence> onCompleted)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(onCompleted);

        var view = new InnvtOssOnboardingView(
            AquavelleOnboardingContent.AppDisplayName,
            AquavelleOnboardingContent.WelcomeSubtitle,
            AquavelleOnboardingContent.FullAgreementText);
        view.Completed += (_, provider) =>
            onCompleted(provider, view.CustomFolderPath, InnvtContractBackupCadence.Daily);
        return view;
    }

    public static Control BuildWhatsNewDialog(
        AppearanceViewModel appearance,
        Action onContinue)
    {
        var release = AquavelleOnboardingContent.CurrentRelease;
        var continueButton = new Button
        {
            Name = "PART_ContinueButton",
            Content = "Continue",
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        continueButton.Click += (_, _) => onContinue();

        var stack = new StackPanel { Spacing = 12, Margin = new Thickness(24), MaxWidth = 560 };
        stack.Children.Add(new TextBlock { Text = $"What's New in {AquavelleOnboardingContent.AppDisplayName} {release.Version}", FontSize = 22, FontWeight = FontWeight.SemiBold });
        stack.Children.Add(new TextBlock { Text = release.Headline, TextWrapping = TextWrapping.Wrap });
        foreach (var item in release.Highlights)
        {
            stack.Children.Add(new TextBlock { Text = $"{item.Title}: {item.Summary}", TextWrapping = TextWrapping.Wrap });
        }
        stack.Children.Add(continueButton);
        return new ScrollViewer { Content = stack };
    }

    public static Control BuildBackupPreferencesSheet(
        AquavelleOnboardingCoordinator coordinator,
        AppearanceViewModel appearance,
        Action onSavedOrClosed)
    {
        var box = new TextBox { Text = coordinator.CurrentState.CustomBackupDirectory ?? string.Empty, PlaceholderText = "Optional custom folder path" };
        var save = new Button { Content = "Save Backup Destination" };
        save.Click += (_, _) =>
        {
            var provider = string.IsNullOrWhiteSpace(box.Text)
                ? InnvtContractBackupProvider.LocalOnly
                : InnvtContractBackupProvider.CustomFolder;
            coordinator.UpdateBackupPreference(provider, box.Text, InnvtContractBackupCadence.Daily);
            onSavedOrClosed();
        };
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => onSavedOrClosed();
        return new StackPanel { Spacing = 10, Margin = new Thickness(24), MaxWidth = 560, Children = { new TextBlock { Text = "Backup Destination" }, box, save, cancel } };
    }

    public static Control BuildTermsReviewSheet(
        AquavelleOnboardingCoordinator coordinator,
        AppearanceViewModel appearance,
        Action onClose)
    {
        var close = new Button { Content = "Close" };
        close.Click += (_, _) => onClose();
        return new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 12,
                Margin = new Thickness(24),
                MaxWidth = 560,
                Children =
                {
                    new TextBlock { Text = "Terms & Privacy Promise", FontSize = 20, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = AquavelleOnboardingContent.FullAgreementText, TextWrapping = TextWrapping.Wrap },
                    close,
                },
            },
        };
    }
#endif
}

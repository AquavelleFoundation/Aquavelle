// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Aquavelle contributors.

using Aquavelle.Presentation.Companion;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Shell;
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
using Avalonia.Automation;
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
    public static Control BuildStartupRecoveryHost(MainViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(vm);

        var host = new InnvtStartupRecoveryHost
        {
            AppDisplayName = AquavelleOnboardingContent.AppDisplayName,
            LogoContent = new CompanionView
            {
                Width = 36,
                Height = 26,
                IsActive = false,
                ReduceMotion = vm.Appearance.EffectiveReduceMotion,
                VerticalAlignment = VerticalAlignment.Center,
            },
            RetryCommand = vm.RetryStartupRecoveryCommand,
            RestoreFromBackupCommand = vm.RestoreFromBackupCommand,
            MigrateLegacyCommand = vm.MigrateLegacyStartupWorkspaceCommand,
            ArchiveAndStartFreshCommand = vm.ArchiveAndStartFreshCommand,
            QuitCommand = vm.QuitStartupRecoveryCommand,
        };

        UpdateStartupRecoveryHost(host, vm);
        return host;
    }

    public static void UpdateStartupRecoveryHost(Control? control, MainViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(vm);
        if (control is not InnvtStartupRecoveryHost host)
        {
            return;
        }

        host.Reason = vm.StartupRecoveryReason;
        host.ErrorTitle = null;
        host.ErrorSummary = null;
        host.DetailDiagnostics = vm.StartupRecoveryDiagnostics;
        host.ArchiveDestinationPreview = vm.StartupRecoveryArchivePreview;
        host.CanRetry = vm.CanRetryStartupRecovery;
        host.CanRestoreFromBackup = vm.CanRestoreFromBackup;
        host.BackupSummaryPreview = vm.StartupRecoveryBackupSummary;
        host.CanMigrateLegacyKey = vm.CanMigrateLegacyStartupWorkspace;
        host.CanArchiveAndStartFresh = vm.CanArchiveAndStartFresh;
        host.IsSolid = vm.Appearance.EffectiveSolid;
        host.IsBusy = vm.IsStartupRecoveryBusy;
        host.BusyMessage = vm.StartupRecoveryBusyMessage;
        host.StatusMessage = vm.StartupRecoveryStatusMessage;
        if (host.LogoContent is CompanionView mark)
        {
            mark.ReduceMotion = vm.Appearance.EffectiveReduceMotion;
        }
    }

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
    public static Control BuildStartupRecoveryHost(MainViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(vm);

        var host = new OpenSourceStartupRecoveryView(vm);
        host.UpdateFromViewModel(vm);
        return host;
    }

    public static void UpdateStartupRecoveryHost(Control? control, MainViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(vm);
        if (control is OpenSourceStartupRecoveryView view)
        {
            view.UpdateFromViewModel(vm);
        }
    }

    private sealed class OpenSourceStartupRecoveryView : UserControl
    {
        private readonly Border _surface = new()
        {
            Name = "PART_RecoverySurface",
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(24),
            MaxWidth = 580,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly ContentControl _logoHost = new()
        {
            Name = "PART_RecoveryLogoHost",
            VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly TextBlock _appTitleText = new()
        {
            Name = "PART_AppDisplayName",
            Text = AquavelleOnboardingContent.AppDisplayName,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Opacity = 0.72,
            VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly TextBlock _errorTitleText = new()
        {
            Name = "PART_ErrorTitle",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };
        private readonly TextBlock _errorSummaryText = new()
        {
            Name = "PART_ErrorSummary",
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
        };
        private readonly Border _technicalCard = new()
        {
            Name = "PART_TechnicalDetailsCard",
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8),
            IsVisible = false,
        };
        private readonly ToggleButton _technicalToggle = new()
        {
            Name = "PART_TechnicalDetailsToggle",
            MinHeight = 44,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4),
            Content = new TextBlock { Text = "Technical details", FontSize = 12, FontWeight = FontWeight.SemiBold },
        };
        private readonly Border _technicalBody = new()
        {
            Name = "PART_TechnicalDetailsBody",
            IsVisible = false,
            Padding = new Thickness(6, 8, 6, 4),
        };
        private readonly TextBlock _detailText = new()
        {
            Name = "PART_DetailDiagnostics",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        private readonly TextBlock _statusText = new()
        {
            Name = "PART_StatusText",
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap,
        };
        private readonly Border _archiveConfirmBanner = new()
        {
            Name = "PART_ArchiveConfirmBanner",
            IsVisible = false,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12),
        };
        private readonly TextBlock _archiveConfirmText = new()
        {
            Name = "PART_ArchiveConfirmText",
            TextWrapping = TextWrapping.Wrap,
        };
        private readonly Button _confirmArchiveButton = new()
        {
            Name = "PART_ConfirmArchiveButton",
            Content = "Confirm Archive & Start Fresh",
            MinHeight = 44,
        };
        private readonly Button _cancelArchiveButton = new()
        {
            Name = "PART_CancelArchiveButton",
            Content = "Cancel",
            MinHeight = 44,
        };
        private readonly TextBlock _busyText = new()
        {
            Name = "PART_BusyText",
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap,
        };
        private readonly Border _backupSummaryBanner = new()
        {
            Name = "PART_BackupSummaryBanner",
            IsVisible = false,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(90, 20, 148, 176)),
            Padding = new Thickness(12, 8),
        };
        private readonly TextBlock _backupSummaryText = new()
        {
            Name = "PART_BackupSummaryText",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        private readonly Button _retryButton = new()
        {
            Name = "PART_RetryButton",
            Content = "Try Again",
            Classes = { "primary" },
            MinHeight = 44,
        };
        private readonly Button _restoreBackupButton = new()
        {
            Name = "PART_RestoreBackupButton",
            Content = "Restore from Backup",
            Classes = { "secondary" },
            MinHeight = 44,
            IsVisible = false,
        };
        private readonly Button _migrateButton = new()
        {
            Name = "PART_MigrateLegacyButton",
            Content = "Keep Existing Workspace",
            MinHeight = 44,
        };
        private readonly Button _archiveButton = new()
        {
            Name = "PART_ArchiveButton",
            Content = "Archive & Start Fresh",
            MinHeight = 44,
        };
        private readonly Button _quitButton = new()
        {
            Name = "PART_QuitButton",
            Content = "Quit",
            MinHeight = 44,
            IsEnabled = true,
        };
        private bool _isTechnicalDetailsExpanded;
        private bool _isArchiveConfirmationOpen;
        private bool _isBusy;
        private bool _canArchiveAndStartFresh = true;

        public OpenSourceStartupRecoveryView(MainViewModel vm)
        {
            _logoHost.Content = new CompanionView
            {
                Width = 36,
                Height = 26,
                IsActive = false,
                ReduceMotion = vm.Appearance.EffectiveReduceMotion,
                VerticalAlignment = VerticalAlignment.Center,
            };

            _technicalToggle.Click += (_, _) =>
            {
                _isTechnicalDetailsExpanded = !_isTechnicalDetailsExpanded;
                SyncDisclosureAndConfirm();
            };
            AutomationProperties.SetName(_technicalToggle, "Toggle technical details");

            _technicalBody.Child = _detailText;
            _technicalCard.Child = new StackPanel { Children = { _technicalToggle, _technicalBody } };

            _retryButton.Click += (_, _) =>
            {
                if (!_isBusy && vm.RetryStartupRecoveryCommand.CanExecute(null))
                {
                    vm.RetryStartupRecoveryCommand.Execute(null);
                }
            };
            _restoreBackupButton.Click += (_, _) =>
            {
                if (!_isBusy && vm.RestoreFromBackupCommand.CanExecute(null))
                {
                    vm.RestoreFromBackupCommand.Execute(null);
                }
            };
            _migrateButton.Click += (_, _) =>
            {
                if (!_isBusy && vm.MigrateLegacyStartupWorkspaceCommand.CanExecute(null))
                {
                    vm.MigrateLegacyStartupWorkspaceCommand.Execute(null);
                }
            };
            _archiveButton.Click += (_, _) =>
            {
                if (_isBusy) return;
                _isArchiveConfirmationOpen = true;
                SyncDisclosureAndConfirm();
            };
            _confirmArchiveButton.Click += (_, _) =>
            {
                _isArchiveConfirmationOpen = false;
                SyncDisclosureAndConfirm();
                if (vm.ArchiveAndStartFreshCommand.CanExecute(null))
                {
                    vm.ArchiveAndStartFreshCommand.Execute(null);
                }
            };
            _cancelArchiveButton.Click += (_, _) =>
            {
                _isArchiveConfirmationOpen = false;
                SyncDisclosureAndConfirm();
            };
            _quitButton.Click += (_, _) =>
            {
                if (vm.QuitStartupRecoveryCommand.CanExecute(null))
                {
                    vm.QuitStartupRecoveryCommand.Execute(null);
                }
            };

            _archiveConfirmBanner.Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    _archiveConfirmText,
                    new WrapPanel
                    {
                        Orientation = Orientation.Horizontal,
                        ItemSpacing = 8,
                        LineSpacing = 8,
                        Children = { _confirmArchiveButton, _cancelArchiveButton },
                    },
                },
            };

            _backupSummaryBanner.Child = _backupSummaryText;

            _surface.Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        Children = { _logoHost, _appTitleText },
                    },
                    _errorTitleText,
                    _errorSummaryText,
                    _technicalCard,
                    _backupSummaryBanner,
                    _statusText,
                    _archiveConfirmBanner,
                    _busyText,
                    new WrapPanel
                    {
                        Name = "PART_RecoveryActions",
                        Orientation = Orientation.Horizontal,
                        ItemSpacing = 8,
                        LineSpacing = 8,
                        Children = { _retryButton, _restoreBackupButton, _migrateButton, _archiveButton, _quitButton },
                    },
                },
            };

            Content = new ScrollViewer
            {
                Name = "PART_RecoveryScroller",
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new Grid
                {
                    Margin = new Thickness(16),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Children = { _surface },
                },
            };
        }

        public void UpdateFromViewModel(MainViewModel vm)
        {
            var (title, summary) = AquavelleStartupRecovery.ResolvePlainEnglishCopy(
                AquavelleOnboardingContent.AppDisplayName,
                vm.StartupRecoveryReason);
            _errorTitleText.Text = title;
            _errorSummaryText.Text = summary;

            var diagnostics = vm.StartupRecoveryDiagnostics;
            var hasDetails = !string.IsNullOrWhiteSpace(diagnostics);
            _detailText.Text = diagnostics ?? string.Empty;
            _technicalCard.IsVisible = hasDetails;

            var destination = string.IsNullOrWhiteSpace(vm.StartupRecoveryArchivePreview)
                ? "a timestamped recovery-archives subfolder"
                : $"'{vm.StartupRecoveryArchivePreview}'";
            _archiveConfirmText.Text =
                $"Your existing data will NOT be deleted — it will be safely moved to {destination} before creating a clean profile.";

            _statusText.Text = vm.StartupRecoveryStatusMessage ?? string.Empty;
            _statusText.IsVisible = !string.IsNullOrWhiteSpace(vm.StartupRecoveryStatusMessage);

            _isBusy = vm.IsStartupRecoveryBusy;
            _canArchiveAndStartFresh = vm.CanArchiveAndStartFresh;
            _busyText.Text = string.IsNullOrWhiteSpace(vm.StartupRecoveryBusyMessage) ? "Working…" : vm.StartupRecoveryBusyMessage;
            _busyText.IsVisible = _isBusy;

            var canRetry = vm.CanRetryStartupRecovery;
            var canRestore = vm.CanRestoreFromBackup;
            var backupSummary = vm.StartupRecoveryBackupSummary;
            var hasBackupPreview = canRestore && !string.IsNullOrWhiteSpace(backupSummary);
            _backupSummaryText.Text = hasBackupPreview ? $"Latest encrypted backup: {backupSummary!.Trim()}" : string.Empty;
            _backupSummaryBanner.IsVisible = hasBackupPreview;

            var preferRestorePrimary = canRestore
                && (!canRetry || vm.StartupRecoveryReason is AquavelleStartupRecoveryReason.ProfileCorruptOrLocked or AquavelleStartupRecoveryReason.BackupAvailable);
            _retryButton.Classes.Set("primary", canRetry && !preferRestorePrimary);
            _retryButton.Classes.Set("secondary", !canRetry || preferRestorePrimary);
            _restoreBackupButton.Classes.Set("primary", preferRestorePrimary);
            _restoreBackupButton.Classes.Set("secondary", !preferRestorePrimary);
            _archiveButton.Classes.Set("primary", false);
            _archiveButton.Classes.Set("destructive", false);
            _archiveButton.Classes.Set("secondary", true);

            _retryButton.IsVisible = canRetry;
            _retryButton.IsEnabled = !_isBusy;
            _restoreBackupButton.IsVisible = canRestore;
            _restoreBackupButton.IsEnabled = !_isBusy;
            _migrateButton.IsVisible = vm.CanMigrateLegacyStartupWorkspace;
            _migrateButton.IsEnabled = !_isBusy;
            _archiveButton.IsVisible = _canArchiveAndStartFresh;
            _confirmArchiveButton.IsEnabled = !_isBusy;
            _cancelArchiveButton.IsEnabled = !_isBusy;
            _quitButton.IsVisible = true;
            _quitButton.IsEnabled = true;

            _surface.Background = new SolidColorBrush(vm.Appearance.EffectiveSolid
                ? Color.FromRgb(18, 28, 38)
                : Color.FromArgb(228, 16, 28, 38));
            _surface.BorderBrush = new SolidColorBrush(Color.FromArgb(90, 20, 148, 176));

            if (_logoHost.Content is CompanionView mark)
            {
                mark.ReduceMotion = vm.Appearance.EffectiveReduceMotion;
            }

            SyncDisclosureAndConfirm();
        }

        private void SyncDisclosureAndConfirm()
        {
            _technicalBody.IsVisible = _technicalCard.IsVisible && _isTechnicalDetailsExpanded;
            _technicalToggle.IsChecked = _isTechnicalDetailsExpanded;
            _archiveConfirmBanner.IsVisible = _canArchiveAndStartFresh && _isArchiveConfirmationOpen && !_isBusy;
            _archiveButton.IsEnabled = !_isBusy && !_isArchiveConfirmationOpen;
        }
    }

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

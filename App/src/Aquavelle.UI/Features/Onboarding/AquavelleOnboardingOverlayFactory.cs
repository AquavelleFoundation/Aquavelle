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
using Innvt.Framework.Avalonia.Presentation;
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
        host.DiagnosticCode = vm.StartupRecoveryDiagnosticCode;
        host.DetailDiagnostics = vm.StartupRecoveryDiagnostics;
        host.CanRetry = vm.CanRetryStartupRecovery;
        host.CanRestoreFromBackup = vm.CanRestoreFromBackup;
        host.BackupSummaryPreview = vm.StartupRecoveryBackupSummary;
        host.CanMigrateLegacyKey = vm.CanMigrateLegacyStartupWorkspace;
        host.IsSolid = vm.Appearance.EffectiveSolid;
        host.IsReducedMotion = vm.Appearance.EffectiveReduceMotion;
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
            TermsHighlights = AquavelleOnboardingContent.TermsHighlights,
            TermsSummary = AquavelleOnboardingContent.TermsSummary,
            FullAgreementText = AquavelleOnboardingContent.FullAgreementText,
            FullTermsBody = AquavelleOnboardingContent.FullAgreementText,
            DetectedLocations = coordinator.DetectBackupLocations(),
            SelectedBackupProvider = state.BackupProvider == InnvtBackupProvider.InnvtOneFuture
                ? InnvtBackupProvider.LocalOnly
                : state.BackupProvider,
            BackupCustomPath = state.BackupCustomPath,
            SelectedBackupCadence = state.BackupCadence,
            QuickStartTitle = "Choose your view",
            QuickStartSubtitle = "Switch between Member and Vendor anytime.",
            FinishButtonText = "Open Aquavelle",
            IsFinishButtonSecondary = false,
            HideStepBackWhenInlineBackActive = false,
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
        return host;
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
        Action onSavedOrClosed,
        Action? onWorkspaceRestored = null)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(appearance);
        ArgumentNullException.ThrowIfNull(onSavedOrClosed);

        var state = coordinator.CurrentState;
        var activeProvider = state.BackupProvider == InnvtBackupProvider.InnvtOneFuture
            ? InnvtBackupProvider.LocalOnly
            : state.BackupProvider;
        var activeDirectory = ResolveBackupDirectorySafely(coordinator, activeProvider, state.BackupCustomPath);
        var backupStatus = coordinator.ReadBackupStatus();
        var migrationCoordinator = coordinator.CreateBackupMigrationCoordinator();
        var pendingRestoreRefresh = false;

        var settingsView = new InnvtBackupDestinationSettingsView
        {
            Name = "PART_AquavelleBackupSettingsView",
            MinHeight = 440,
            DetectedLocations = coordinator.DetectBackupLocations(),
            ActiveProvider = activeProvider,
            ActiveDirectoryPath = activeDirectory,
            ActiveCadence = state.BackupCadence,
            LastBackupUtc = backupStatus.LastBackupUtc,
            LastBackupSizeBytes = backupStatus.LastBackupSizeBytes,
            IsSolid = appearance.EffectiveSolid,
            IsReducedMotion = appearance.EffectiveReduceMotion,
        };

        var errorText = new TextBlock
        {
            Name = "PART_SettingsBackupError",
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
            Foreground = Brushes.IndianRed,
        };

        settingsView.ConflictResolutionSelected += (_, resolution) =>
        {
            pendingRestoreRefresh = resolution == InnvtBackupTargetConflictResolution.RestoreFromExistingTarget;
        };

        settingsView.PropertyChanged += (_, args) =>
        {
            if (args.Property != InnvtBackupDestinationSettingsView.StatusResultProperty)
            {
                return;
            }

            var result = settingsView.StatusResult;
            if (result is null)
            {
                return;
            }

            if (result.IsSuccess)
            {
                var updated = coordinator.ReadBackupStatus();
                settingsView.LastBackupUtc = updated.LastBackupUtc;
                settingsView.LastBackupSizeBytes = updated.LastBackupSizeBytes;
                if (pendingRestoreRefresh)
                {
                    pendingRestoreRefresh = false;
                    onWorkspaceRestored?.Invoke();
                }
            }
            else if (result.Status != InnvtBackupMigrationStatus.TargetBackupConflict)
            {
                pendingRestoreRefresh = false;
            }
        };

        settingsView.BrowseFolderCommand = new AsyncRelayCommand(async () =>
        {
            var picked = await coordinator.PickCustomFolderAsync().ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                settingsView.PendingProvider = InnvtBackupProvider.CustomFolder;
                settingsView.PendingCustomFolderPath = picked;
                errorText.IsVisible = false;
            }
        });

        settingsView.BackupNowCommand = new AsyncRelayCommand(async () =>
        {
            errorText.IsVisible = false;
            var result = await coordinator.RunBackupNowAsync().ConfigureAwait(true);
            settingsView.StatusResult = result;
            if (result.IsSuccess)
            {
                var updated = coordinator.ReadBackupStatus();
                settingsView.LastBackupUtc = updated.LastBackupUtc;
                settingsView.LastBackupSizeBytes = updated.LastBackupSizeBytes;
                if (result.ActiveEndpoint is { } active)
                {
                    settingsView.ActiveProvider = active.Provider;
                    settingsView.ActiveDirectoryPath = active.DirectoryPath;
                    settingsView.ActiveCadence = active.Cadence;
                }
            }
        });

        settingsView.StartMigrationCommand = new AsyncRelayCommand<InnvtBackupDestinationChangeRequestedArgs?>(async req =>
        {
            var targetProvider = req?.TargetProvider ?? settingsView.PendingProvider;
            var targetCustomPath = req?.CustomFolderPath ?? settingsView.PendingCustomFolderPath;
            var targetCadence = req?.Cadence ?? settingsView.PendingCadence;
            var oldDisposition = req?.OldDisposition ?? settingsView.OldDisposition;

            if (targetProvider == InnvtBackupProvider.CustomFolder && string.IsNullOrWhiteSpace(targetCustomPath))
            {
                errorText.Text = "Please choose or enter a backup folder path before switching.";
                errorText.IsVisible = true;
                return;
            }

            errorText.IsVisible = false;
            try
            {
                var migrationRequest = await coordinator.BuildMigrationRequestAsync(
                    targetProvider,
                    targetCustomPath,
                    targetCadence,
                    oldDisposition,
                    InnvtBackupTargetConflictResolution.Prompt).ConfigureAwait(true);
                await settingsView.RunMigrationAsync(migrationCoordinator, migrationRequest).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException or IOException)
            {
                errorText.Text = ex.Message;
                errorText.IsVisible = true;
                settingsView.StatusResult = new InnvtBackupMigrationResult
                {
                    Status = InnvtBackupMigrationStatus.InvalidNestedOrLiveVaultPath,
                    Message = ex.Message,
                };
            }
        });

        var doneButton = new Button
        {
            Name = "PART_CloseBackupSettingsButton",
            Content = "Done",
            Classes = { "secondary" },
            HorizontalAlignment = HorizontalAlignment.Right,
            MinWidth = 104,
            MinHeight = 40,
            Padding = new Thickness(18, 8),
        };
        doneButton.Click += (_, _) => onSavedOrClosed();

        var container = new StackPanel
        {
            Spacing = 12,
            Children = { settingsView, errorText, doneButton },
        };
        var wrapped = WrapModalGlassSurface(appearance.EffectiveSolid, container);
        wrapped.Unloaded += (_, _) => migrationCoordinator.Dispose();
        return wrapped;
    }

    private static string ResolveBackupDirectorySafely(
        AquavelleOnboardingCoordinator coordinator,
        InnvtBackupProvider provider,
        string? customPath)
    {
        try
        {
            return coordinator.ResolveBackupDirectoryFor(provider, customPath);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return string.IsNullOrWhiteSpace(customPath)
                ? coordinator.ResolveBackupDirectoryFor(InnvtBackupProvider.LocalOnly, null)
                : customPath.Trim();
        }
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
            TermsHighlights = AquavelleOnboardingContent.TermsHighlights,
            FullAgreementText = AquavelleOnboardingContent.FullAgreementText,
            FullTermsBody = AquavelleOnboardingContent.FullAgreementText,
            IsExpanded = true,
            IsReducedMotion = appearance.EffectiveReduceMotion,
        };

        var fullTermsSheet = new Border
        {
            Name = "PART_FullTermsSheet",
            IsVisible = false,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(90, 20, 148, 176)),
            Padding = new Thickness(14),
            Child = new ScrollViewer
            {
                MaxHeight = 240,
                Content = new TextBlock
                {
                    Name = "PART_FullTermsDocumentText",
                    Text = AquavelleOnboardingContent.FullAgreementText,
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 20,
                    FontSize = 13,
                },
            },
        };
        agreementCard.ReadFullTermsRequested += (_, _) => fullTermsSheet.IsVisible = !fullTermsSheet.IsVisible;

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
                fullTermsSheet,
                closeBtn,
            },
        });
    }

    private static Control BuildRoleQuickStart(bool initialVendorMode, Action<bool> setVendorMode)
    {
        var memberRadio = new RadioButton
        {
            Name = "PART_OnboardingRoleMember",
            Content = "Member — Field notes & sanctuaries",
            GroupName = "AquavelleOnboardingRole",
            IsChecked = !initialVendorMode,
        };
        var vendorRadio = new RadioButton
        {
            Name = "PART_OnboardingRoleVendor",
            Content = "Vendor — Habitats & equipment",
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
        var scrim = new Border
        {
            Name = "PART_ModalBackdropScrim",
            Background = new SolidColorBrush(Color.FromArgb(140, 6, 18, 28)),
        };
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
        var root = new Grid { Children = { scrim, scroller } };
        InnvtOverlayDragHelper.AttachBackdropWindowDrag(root);
        return root;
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
        private readonly TextBlock _diagnosticCodeText = new()
        {
            Name = "PART_DiagnosticCodeText",
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
        };
        private readonly Border _diagnosticCodeTag = new()
        {
            Name = "PART_DiagnosticCodeTag",
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(90, 20, 148, 176)),
            Background = new SolidColorBrush(Color.FromArgb(36, 20, 148, 176)),
            Padding = new Thickness(8, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            IsVisible = false,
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
            MinHeight = 40,
            Padding = new Thickness(18, 10),
            CornerRadius = new CornerRadius(10),
        };
        private readonly Button _restoreBackupButton = new()
        {
            Name = "PART_RestoreBackupButton",
            Content = "Restore from Backup",
            Classes = { "secondary" },
            MinHeight = 40,
            Padding = new Thickness(18, 10),
            CornerRadius = new CornerRadius(10),
            IsVisible = false,
        };
        private readonly Button _migrateButton = new()
        {
            Name = "PART_MigrateLegacyButton",
            Content = "Keep Existing Workspace",
            Classes = { "secondary" },
            MinHeight = 40,
            Padding = new Thickness(18, 10),
            CornerRadius = new CornerRadius(10),
        };
        private readonly Button _quitButton = new()
        {
            Name = "PART_QuitButton",
            Content = "Quit",
            Classes = { "secondary" },
            MinWidth = 96d,
            MinHeight = 40d,
            Padding = new Thickness(16, 10),
            CornerRadius = new CornerRadius(10),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            IsEnabled = true,
        };
        private bool _isTechnicalDetailsExpanded;
        private bool _isBusy;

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
                SyncDisclosure();
            };
            AutomationProperties.SetName(_technicalToggle, "Toggle technical details");

            _diagnosticCodeTag.Child = _diagnosticCodeText;
            _technicalBody.Child = new StackPanel
            {
                Spacing = 6,
                Children = { _diagnosticCodeTag, _detailText },
            };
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
            _quitButton.Click += (_, _) =>
            {
                if (vm.QuitStartupRecoveryCommand.CanExecute(null))
                {
                    vm.QuitStartupRecoveryCommand.Execute(null);
                }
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
                    _busyText,
                    new WrapPanel
                    {
                        Name = "PART_RecoveryActions",
                        Orientation = Orientation.Horizontal,
                        ItemSpacing = 8,
                        LineSpacing = 8,
                        Children = { _retryButton, _restoreBackupButton, _migrateButton, _quitButton },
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

            var code = string.IsNullOrWhiteSpace(vm.StartupRecoveryDiagnosticCode) ? null : vm.StartupRecoveryDiagnosticCode.Trim();
            var diagnostics = vm.StartupRecoveryDiagnostics;
            var hasDiagText = !string.IsNullOrWhiteSpace(diagnostics);
            var hasDetails = hasDiagText || code is not null;
            _diagnosticCodeText.Text = code ?? string.Empty;
            _diagnosticCodeTag.IsVisible = code is not null;
            _detailText.Text = diagnostics ?? string.Empty;
            _detailText.IsVisible = hasDiagText;
            _technicalCard.IsVisible = hasDetails;

            _statusText.Text = vm.StartupRecoveryStatusMessage ?? string.Empty;
            _statusText.IsVisible = !string.IsNullOrWhiteSpace(vm.StartupRecoveryStatusMessage);

            _isBusy = vm.IsStartupRecoveryBusy;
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

            _retryButton.IsVisible = canRetry;
            _retryButton.IsEnabled = !_isBusy;
            _restoreBackupButton.IsVisible = canRestore;
            _restoreBackupButton.IsEnabled = !_isBusy;
            _migrateButton.IsVisible = vm.CanMigrateLegacyStartupWorkspace;
            _migrateButton.IsEnabled = !_isBusy;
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

            SyncDisclosure();
        }

        private void SyncDisclosure()
        {
            _technicalBody.IsVisible = _technicalCard.IsVisible && _isTechnicalDetailsExpanded;
            _technicalToggle.IsChecked = _isTechnicalDetailsExpanded;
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
            Classes = { "primary" },
            MinHeight = 40,
            Padding = new Thickness(20, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        continueButton.Click += (_, _) => onContinue();

        var stack = new StackPanel { Spacing = 14, Margin = new Thickness(24), MaxWidth = 560 };
        stack.Children.Add(new TextBlock { Text = $"What's New in {AquavelleOnboardingContent.AppDisplayName} {release.Version}", FontSize = 22, FontWeight = FontWeight.SemiBold });
        stack.Children.Add(new TextBlock { Text = release.Headline, FontSize = 14, Opacity = 0.82, TextWrapping = TextWrapping.Wrap });
        foreach (var item in release.Highlights)
        {
            stack.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(80, 20, 148, 176)),
                Padding = new Thickness(14),
                Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock { Text = item.Title, FontSize = 14, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = item.Summary, FontSize = 12, Opacity = 0.82, TextWrapping = TextWrapping.Wrap },
                    },
                },
            });
        }
        stack.Children.Add(continueButton);
        return new ScrollViewer { Content = stack };
    }

    public static Control BuildBackupPreferencesSheet(
        AquavelleOnboardingCoordinator coordinator,
        AppearanceViewModel appearance,
        Action onSavedOrClosed,
        Action? onWorkspaceRestored = null)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(appearance);
        ArgumentNullException.ThrowIfNull(onSavedOrClosed);

        var contractCoordinator = coordinator.CreateContractBackupMigrationCoordinator();
        var state = coordinator.CurrentState;
        var activeProvider = state.SelectedBackupProvider == InnvtContractBackupProvider.InnvtOneFuture
            ? InnvtContractBackupProvider.LocalOnly
            : state.SelectedBackupProvider;
        var activePath = ResolveContractDirectorySafely(coordinator, activeProvider, state.CustomBackupDirectory);

        var pendingProvider = activeProvider;
        var pendingCadence = state.BackupCadence;
        var pendingDisposition = InnvtContractBackupOldDestinationDisposition.RemoveAfterVerifiedCommit;
        InnvtContractBackupMigrationRequest? pendingConflictRequest = null;

        var activeProviderText = new TextBlock
        {
            Name = "PART_ActiveProviderLabel",
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
        };
        var activePathText = new TextBlock
        {
            Name = "PART_ActivePathLabel",
            FontSize = 12,
            Opacity = 0.85,
            TextWrapping = TextWrapping.Wrap,
        };
        var lastBackupMetaText = new TextBlock
        {
            Name = "PART_LastBackupMeta",
            FontSize = 12,
            Opacity = 0.78,
            TextWrapping = TextWrapping.Wrap,
        };

        void RefreshActiveSummary()
        {
            var cur = coordinator.CurrentState;
            var curProv = cur.SelectedBackupProvider == InnvtContractBackupProvider.InnvtOneFuture
                ? InnvtContractBackupProvider.LocalOnly
                : cur.SelectedBackupProvider;
            var curPath = ResolveContractDirectorySafely(coordinator, curProv, cur.CustomBackupDirectory);
            activeProviderText.Text = $"Active destination: {FormatContractProviderName(curProv)} ({cur.BackupCadence})";
            activePathText.Text = curPath;
            var status = coordinator.ReadBackupStatus();
            lastBackupMetaText.Text = status.LastBackupUtc is { } lastUtc
                ? $"Last verified backup: {lastUtc:yyyy-MM-dd HH:mm 'UTC'} ({FormatByteCount(status.LastBackupSizeBytes ?? 0)})"
                : "No verified backup snapshot recorded yet.";
        }
        RefreshActiveSummary();

        var backupNowButton = new Button
        {
            Name = "PART_BackupNowButton",
            Content = "Back up now",
            Classes = { "primary" },
            MinHeight = 40,
            Padding = new Thickness(16, 8),
        };
        var changeDestinationButton = new Button
        {
            Name = "PART_ChangeDestinationButton",
            Content = "Change destination",
            Classes = { "secondary" },
            MinHeight = 40,
            Padding = new Thickness(16, 8),
        };

        var customBox = new TextBox
        {
            Name = "PART_SettingsCustomFolderPathBox",
            Text = state.CustomBackupDirectory ?? string.Empty,
            PlaceholderText = "Enter or browse a custom folder path",
            MinHeight = 38,
        };
        var browseButton = new Button
        {
            Name = "PART_SettingsBrowseFolderButton",
            Content = "Choose folder",
            MinHeight = 38,
            Padding = new Thickness(14, 6),
        };

        var dailyButton = new Button { Name = "PART_SettingsCadence_Daily", Content = "Daily", MinHeight = 36, Padding = new Thickness(12, 6) };
        var weeklyButton = new Button { Name = "PART_SettingsCadence_Weekly", Content = "Weekly", MinHeight = 36, Padding = new Thickness(12, 6) };
        var manualButton = new Button { Name = "PART_SettingsCadence_Manual", Content = "Manual", MinHeight = 36, Padding = new Thickness(12, 6) };
        var moveButton = new Button { Name = "PART_DispositionMoveButton", Content = "Move backup (clean old copy)", MinHeight = 36, Padding = new Thickness(12, 6) };
        var keepButton = new Button { Name = "PART_DispositionKeepButton", Content = "Copy & keep old backup", MinHeight = 36, Padding = new Thickness(12, 6) };

        var providerButtons = new Dictionary<InnvtContractBackupProvider, Button>();
        var providerRow = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };

        void UpdateSelectionStyles()
        {
            foreach (var (prov, btn) in providerButtons)
            {
                btn.Classes.Set("primary", prov == pendingProvider);
                btn.Classes.Set("secondary", prov != pendingProvider);
            }
            dailyButton.Classes.Set("primary", pendingCadence == InnvtContractBackupCadence.Daily);
            weeklyButton.Classes.Set("primary", pendingCadence == InnvtContractBackupCadence.Weekly);
            manualButton.Classes.Set("primary", pendingCadence == InnvtContractBackupCadence.Manual);
            moveButton.Classes.Set("primary", pendingDisposition == InnvtContractBackupOldDestinationDisposition.RemoveAfterVerifiedCommit);
            keepButton.Classes.Set("primary", pendingDisposition == InnvtContractBackupOldDestinationDisposition.KeepOldCopy);
            customBox.IsEnabled = pendingProvider == InnvtContractBackupProvider.CustomFolder;
        }

        foreach (var (provider, label, enabled) in new (InnvtContractBackupProvider Provider, string Label, bool Enabled)[]
        {
            (InnvtContractBackupProvider.LocalOnly, "On This Device", true),
            (InnvtContractBackupProvider.AppleICloudDrive, "iCloud Drive", true),
            (InnvtContractBackupProvider.GoogleDrive, "Google Drive", true),
            (InnvtContractBackupProvider.OneDrive, "OneDrive", true),
            (InnvtContractBackupProvider.CustomFolder, "Custom Folder", true),
            (InnvtContractBackupProvider.InnvtOneFuture, "Innvt One (Coming Soon)", false),
        })
        {
            var tile = new Button
            {
                Name = $"PART_SettingsTile_{provider}",
                Content = label,
                IsEnabled = enabled,
                MinHeight = 38,
                Padding = new Thickness(12, 8),
            };
            tile.Click += (_, _) =>
            {
                pendingProvider = provider;
                UpdateSelectionStyles();
            };
            providerButtons[provider] = tile;
            providerRow.Children.Add(tile);
        }

        dailyButton.Click += (_, _) => { pendingCadence = InnvtContractBackupCadence.Daily; UpdateSelectionStyles(); };
        weeklyButton.Click += (_, _) => { pendingCadence = InnvtContractBackupCadence.Weekly; UpdateSelectionStyles(); };
        manualButton.Click += (_, _) => { pendingCadence = InnvtContractBackupCadence.Manual; UpdateSelectionStyles(); };
        moveButton.Click += (_, _) => { pendingDisposition = InnvtContractBackupOldDestinationDisposition.RemoveAfterVerifiedCommit; UpdateSelectionStyles(); };
        keepButton.Click += (_, _) => { pendingDisposition = InnvtContractBackupOldDestinationDisposition.KeepOldCopy; UpdateSelectionStyles(); };
        UpdateSelectionStyles();

        var customGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(customBox, 0);
        Grid.SetColumn(browseButton, 1);
        customGrid.Children.Add(customBox);
        customGrid.Children.Add(browseButton);

        var applyButton = new Button
        {
            Name = "PART_ApplyDestinationButton",
            Content = "Switch backup location",
            Classes = { "primary" },
            MinHeight = 40,
            Padding = new Thickness(18, 8),
        };
        var pickerCancelButton = new Button
        {
            Name = "PART_PickerCancelButton",
            Content = "Cancel",
            Classes = { "secondary" },
            MinHeight = 40,
            Padding = new Thickness(16, 8),
        };

        var pickerPanel = new Border
        {
            Name = "PART_DestinationPickerPanel",
            IsVisible = false,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(80, 20, 148, 176)),
            Padding = new Thickness(14),
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "Choose backup destination", FontSize = 14, FontWeight = FontWeight.SemiBold },
                    providerRow,
                    customGrid,
                    new TextBlock { Text = "Schedule", FontSize = 13, FontWeight = FontWeight.SemiBold },
                    new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, Children = { dailyButton, weeklyButton, manualButton } },
                    new TextBlock { Text = "Previous backup handling", FontSize = 13, FontWeight = FontWeight.SemiBold },
                    new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, Children = { moveButton, keepButton } },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { pickerCancelButton, applyButton } },
                },
            },
        };

        var statusTitle = new TextBlock
        {
            Name = "PART_MigrationStatusTitle",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
        };
        var statusBanner = new Border
        {
            Name = "PART_MigrationStatusBanner",
            IsVisible = false,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(90, 20, 148, 176)),
            Padding = new Thickness(12, 8),
            Child = statusTitle,
        };

        var conflictDetailsText = new TextBlock { Name = "PART_ConflictDetailsText", TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        var conflictOverwriteButton = new Button { Name = "PART_ConflictOverwriteButton", Content = "Use this device's data", Classes = { "secondary" }, MinHeight = 38 };
        var conflictRestoreButton = new Button { Name = "PART_ConflictRestoreButton", Content = "Restore backup to this device", Classes = { "primary" }, MinHeight = 38 };
        var conflictCancelButton = new Button { Name = "PART_ConflictCancelButton", Content = "Cancel switch", Classes = { "secondary" }, MinHeight = 38 };
        var conflictPanel = new Border
        {
            Name = "PART_ConflictResolutionPanel",
            IsVisible = false,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(140, 232, 162, 54)),
            Padding = new Thickness(14),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "Existing backup found at target destination", FontSize = 15, FontWeight = FontWeight.SemiBold },
                    conflictDetailsText,
                    new WrapPanel
                    {
                        Orientation = Orientation.Horizontal,
                        ItemSpacing = 8,
                        LineSpacing = 8,
                        Children = { conflictOverwriteButton, conflictRestoreButton, conflictCancelButton },
                    },
                },
            },
        };

        void ApplyResult(InnvtContractBackupMigrationResult result, bool invokedRestore)
        {
            statusTitle.Text = result.Message;
            statusBanner.IsVisible = true;
            if (result.Status == InnvtContractBackupMigrationStatus.TargetBackupConflict && result.Conflict is { } conflict)
            {
                conflictDetailsText.Text = conflict.SummaryDescription;
                conflictRestoreButton.IsEnabled = conflict.IsVerifiedIntact && conflict.KeyFingerprintMatches;
                conflictPanel.IsVisible = true;
                return;
            }

            conflictPanel.IsVisible = false;
            pendingConflictRequest = null;
            if (result.IsSuccess)
            {
                pickerPanel.IsVisible = false;
                RefreshActiveSummary();
                if (invokedRestore)
                {
                    onWorkspaceRestored?.Invoke();
                }
            }
        }

        async Task ExecuteContractMigrationAsync(InnvtContractBackupMigrationRequest req, bool isRestore)
        {
            statusTitle.Text = "Preparing encrypted backup switch...";
            statusBanner.IsVisible = true;
            var result = await contractCoordinator.MigrateAsync(req).ConfigureAwait(true);
            if (result.Status == InnvtContractBackupMigrationStatus.TargetBackupConflict)
            {
                pendingConflictRequest = req;
            }
            ApplyResult(result, isRestore);
        }

        changeDestinationButton.Click += (_, _) => pickerPanel.IsVisible = !pickerPanel.IsVisible;
        pickerCancelButton.Click += (_, _) => pickerPanel.IsVisible = false;

        browseButton.Click += async (_, _) =>
        {
            var picked = await coordinator.PickCustomFolderAsync().ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                pendingProvider = InnvtContractBackupProvider.CustomFolder;
                customBox.Text = picked;
                UpdateSelectionStyles();
            }
        };

        backupNowButton.Click += async (_, _) =>
        {
            var res = await coordinator.RunBackupNowAsync().ConfigureAwait(true);
            ApplyResult(res, invokedRestore: false);
        };

        applyButton.Click += async (_, _) =>
        {
            if (pendingProvider == InnvtContractBackupProvider.CustomFolder && string.IsNullOrWhiteSpace(customBox.Text))
            {
                statusTitle.Text = "Please choose or enter a backup folder path before switching.";
                statusBanner.IsVisible = true;
                return;
            }

            try
            {
                var req = await coordinator.BuildMigrationRequestAsync(
                    pendingProvider,
                    customBox.Text,
                    pendingCadence,
                    pendingDisposition,
                    InnvtContractBackupTargetConflictResolution.Prompt).ConfigureAwait(true);
                await ExecuteContractMigrationAsync(req, isRestore: false).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException or IOException)
            {
                statusTitle.Text = ex.Message;
                statusBanner.IsVisible = true;
            }
        };

        conflictOverwriteButton.Click += async (_, _) =>
        {
            if (pendingConflictRequest is null) return;
            await ExecuteContractMigrationAsync(
                pendingConflictRequest with { ConflictResolution = InnvtContractBackupTargetConflictResolution.OverwriteTargetWithCurrent },
                isRestore: false).ConfigureAwait(true);
        };

        conflictRestoreButton.Click += async (_, _) =>
        {
            if (pendingConflictRequest is null) return;
            await ExecuteContractMigrationAsync(
                pendingConflictRequest with { ConflictResolution = InnvtContractBackupTargetConflictResolution.RestoreFromExistingTarget },
                isRestore: true).ConfigureAwait(true);
        };

        conflictCancelButton.Click += async (_, _) =>
        {
            if (pendingConflictRequest is null)
            {
                conflictPanel.IsVisible = false;
                return;
            }

            await ExecuteContractMigrationAsync(
                pendingConflictRequest with { ConflictResolution = InnvtContractBackupTargetConflictResolution.Cancel },
                isRestore: false).ConfigureAwait(true);
        };

        var doneButton = new Button
        {
            Name = "PART_CloseBackupSettingsButton",
            Content = "Done",
            Classes = { "secondary" },
            HorizontalAlignment = HorizontalAlignment.Right,
            MinHeight = 40,
            MinWidth = 104,
            Padding = new Thickness(18, 8),
        };
        doneButton.Click += (_, _) => onSavedOrClosed();

        var card = new Border
        {
            Name = "PART_OpenSourceBackupSettingsRoot",
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(90, 20, 148, 176)),
            Background = new SolidColorBrush(appearance.EffectiveSolid ? Color.FromRgb(18, 28, 38) : Color.FromArgb(228, 16, 28, 38)),
            Padding = new Thickness(22),
            MaxWidth = 720,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = "Backup Destination", FontSize = 20, FontWeight = FontWeight.SemiBold },
                    activeProviderText,
                    activePathText,
                    lastBackupMetaText,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { backupNowButton, changeDestinationButton } },
                    statusBanner,
                    pickerPanel,
                    conflictPanel,
                    doneButton,
                },
            },
        };

        var root = new Grid
        {
            Children =
            {
                new Border { Background = new SolidColorBrush(Color.FromArgb(140, 6, 18, 28)) },
                new ScrollViewer
                {
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = new Grid { Margin = new Thickness(16), Children = { card } },
                },
            },
        };
        root.Unloaded += (_, _) => contractCoordinator.Dispose();
        return root;
    }

    private static string ResolveContractDirectorySafely(
        AquavelleOnboardingCoordinator coordinator,
        InnvtContractBackupProvider provider,
        string? customPath)
    {
        try
        {
            return coordinator.ResolveBackupDirectoryFor(provider, customPath);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return string.IsNullOrWhiteSpace(customPath)
                ? coordinator.ResolveBackupDirectoryFor(InnvtContractBackupProvider.LocalOnly, null)
                : customPath.Trim();
        }
    }

    private static string FormatContractProviderName(InnvtContractBackupProvider provider) => provider switch
    {
        InnvtContractBackupProvider.LocalOnly => "On This Device",
        InnvtContractBackupProvider.AppleICloudDrive => "iCloud Drive",
        InnvtContractBackupProvider.GoogleDrive => "Google Drive",
        InnvtContractBackupProvider.OneDrive => "OneDrive",
        InnvtContractBackupProvider.CustomFolder => "Custom Folder",
        _ => "Backup Folder",
    };

    private static string FormatByteCount(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }

    public static Control BuildTermsReviewSheet(
        AquavelleOnboardingCoordinator coordinator,
        AppearanceViewModel appearance,
        Action onClose)
    {
        var close = new Button { Content = "Close" };
        close.Click += (_, _) => onClose();
        var stack = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(24),
            MaxWidth = 560,
        };
        stack.Children.Add(new TextBlock { Text = "Terms & Privacy Promise", FontSize = 20, FontWeight = FontWeight.SemiBold });
        foreach (var highlight in AquavelleOnboardingContent.TermsHighlights)
        {
            stack.Children.Add(new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = highlight.Title, FontSize = 13, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = highlight.Summary, FontSize = 12, Opacity = 0.85, TextWrapping = TextWrapping.Wrap },
                },
            });
        }
        stack.Children.Add(new TextBlock { Name = "PART_FullTermsDocumentText", Text = AquavelleOnboardingContent.FullAgreementText, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(close);
        return new ScrollViewer { Content = stack };
    }
#endif
}

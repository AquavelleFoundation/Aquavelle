// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Onboarding;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;
using Microsoft.Extensions.Logging.Abstractions;
#if !INNVT_FRAMEWORK_OPENSOURCE
using Innvt.Framework.Abstractions.Onboarding;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Core.Onboarding;
#else
using Innvt.Framework.Contracts.Onboarding;
#endif

namespace Aquavelle.UI.Tests.Presentation;

public sealed class Wave33_OnboardingBackupWhatsNewTests : IDisposable
{
    private readonly string _rootDir = Path.Combine(
        Path.GetTempPath(),
        "Aquavelle-wave33-ui-" + Guid.NewGuid().ToString("N"));

    public Wave33_OnboardingBackupWhatsNewTests()
    {
        Directory.CreateDirectory(_rootDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

#if !INNVT_FRAMEWORK_OPENSOURCE
    [AvaloniaFact]
    public async Task FirstRun_ZeroFlashStartupGate_DoesNotAutoDismissOnProfileReady_And_ColdRestartsToWorkspaceReady()
    {
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w33-first-run");
        var probe = CreateMacCloudProbe(Path.Combine(_rootDir, "fake-home"));
        var stubPqc = new StubPqcWorkspaceArchiveService();
        var coordinator = new AquavelleOnboardingCoordinator(
            identity,
            stubPqc,
            backupProbe: probe,
            localFallbackRoot: Path.Combine(_rootDir, "fallback-backups"));

        using var firstHost = await CreateHostAsync(Path.Combine(_rootDir, "host-1"), coordinator, completeInitializationImmediately: false);
        firstHost.Window.Show();
        Settle(firstHost.Window);

        // Zero-flash startup gate: FirstRun shows Onboarding immediately, hiding workspace shell and skipping legacy Welcome.
        Assert.True(firstHost.Main.ShowOnboarding);
        Assert.False(firstHost.Main.ShowWhatsNew);
        Assert.False(firstHost.Main.ShowWelcome);
        Assert.False(firstHost.Main.IsWorkspaceShellVisible);

        var flowHost = Assert.Single(firstHost.Window.GetVisualDescendants().OfType<InnvtOnboardingFlowHost>());
        Assert.Equal(InnvtOnboardingStep.Welcome, flowHost.CurrentStep);

        // Terms & Privacy card is collapsed by default and expands on toggle click.
        var agreementCard = Assert.Single(flowHost.GetVisualDescendants().OfType<InnvtExpandableAgreementCard>());
        Assert.False(agreementCard.IsExpanded);
        var agreementToggle = Assert.Single(agreementCard.GetVisualDescendants().OfType<ToggleButton>());
        agreementToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(firstHost.Window);
        Assert.True(agreementCard.IsExpanded);

        // Initializing profile to Ready must NEVER auto-dismiss FirstRun onboarding while terms/backup setup is unfinished.
        firstHost.Initialization.Complete();
        await firstHost.Main.InitializeAsync();
        Settle(firstHost.Window);
        Assert.True(firstHost.Main.Profile.IsReady);
        Assert.True(firstHost.Main.ShowOnboarding);
        Assert.False(firstHost.Main.IsWorkspaceShellVisible);

        // Advance Step 1 (Welcome + Terms) -> Step 2 (WhatsApp-style Backup Choice).
        FindByName<Button>(flowHost, "PART_AgreeAndContinueButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(firstHost.Window);
        Assert.Equal(InnvtOnboardingStep.Backup, flowHost.CurrentStep);

        var detected = coordinator.DetectBackupLocations();
        Assert.Equal(6, detected.Count);
        Assert.True(detected.Single(l => l.Provider == InnvtBackupProvider.LocalOnly).IsDetected);
        Assert.True(detected.Single(l => l.Provider == InnvtBackupProvider.AppleICloudDrive).IsDetected);
        Assert.True(detected.Single(l => l.Provider == InnvtBackupProvider.GoogleDrive).IsDetected);
        Assert.True(detected.Single(l => l.Provider == InnvtBackupProvider.OneDrive).IsDetected);
        Assert.True(detected.Single(l => l.Provider == InnvtBackupProvider.CustomFolder).IsDetected);
        Assert.True(detected.Single(l => l.Provider == InnvtBackupProvider.InnvtOneFuture).IsComingSoon);

        var customDir = Path.Combine(_rootDir, "picked-backup-folder");
        Directory.CreateDirectory(customDir);
        flowHost.SelectedBackupProvider = InnvtBackupProvider.CustomFolder;
        flowHost.BackupCustomPath = customDir;
        flowHost.SelectedBackupCadence = InnvtBackupCadence.Weekly;
        Settle(firstHost.Window);

        // Step 2 -> Step 3 (Aquavelle Perspective Quick Start) -> Finish.
        var backupStep = Assert.Single(flowHost.GetVisualDescendants().OfType<InnvtBackupPreferenceStep>());
        FindByName<Button>(backupStep, "PART_BackupContinueButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(firstHost.Window);
        Assert.Equal(InnvtOnboardingStep.ProductQuickStart, flowHost.CurrentStep);

        FindByName<Button>(flowHost, "PART_FinishButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(firstHost.Window);

        Assert.False(firstHost.Main.ShowOnboarding);
        Assert.True(firstHost.Main.IsWorkspaceShellVisible);
        Assert.True(coordinator.CurrentState.OnboardingCompleted);
        Assert.Equal(AquavelleOnboardingContent.CurrentTermsVersion, coordinator.CurrentState.TermsAcceptedVersion);
        Assert.Equal(AquavelleOnboardingContent.CurrentAppVersion, coordinator.CurrentState.LastSeenAppVersion);
        Assert.Equal(InnvtBackupProvider.CustomFolder, coordinator.CurrentState.BackupProvider);
        Assert.Equal(InnvtBackupCadence.Weekly, coordinator.CurrentState.BackupCadence);

        // Verify persisted state file enforces owner-only 0600 UNIX permissions on Unix hosts.
        var store = new InnvtOnboardingStateStore(identity.DataDirectory);
        Assert.True(File.Exists(store.StateFilePath!));
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(store.StateFilePath!);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        }

        // Cold relaunch under the same version goes directly into WorkspaceReady with zero flash.
        var relaunchedCoordinator = new AquavelleOnboardingCoordinator(
            identity,
            stubPqc,
            backupProbe: probe,
            localFallbackRoot: Path.Combine(_rootDir, "fallback-backups"));
        using var relaunchedHost = await CreateHostAsync(Path.Combine(_rootDir, "host-2"), relaunchedCoordinator, completeInitializationImmediately: true);
        relaunchedHost.Window.Show();
        Settle(relaunchedHost.Window);

        Assert.False(relaunchedHost.Main.ShowOnboarding);
        Assert.False(relaunchedHost.Main.ShowWhatsNew);
        Assert.False(relaunchedHost.Main.ShowWelcome);
        Assert.True(relaunchedHost.Main.IsWorkspaceShellVisible);
    }

    [AvaloniaFact]
    public async Task VersionBump_ShowsWhatsNewOnce_PersistsSeenVersion_And_AllowsSettingsReentry_AcrossViews()
    {
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w33-version-bump");
        var customDir = Path.Combine(_rootDir, "version-bump-backups");
        Directory.CreateDirectory(customDir);

        var initialCoordinator = new AquavelleOnboardingCoordinator(
            identity,
            currentAppVersion: "0.4.4",
            requiredTermsVersion: "2026-12-30");
        initialCoordinator.CompleteOnboarding(InnvtBackupProvider.LocalOnly, null, InnvtBackupCadence.Daily);

        var upgradedStubPqc = new StubPqcWorkspaceArchiveService();
        var upgradedCoordinator = new AquavelleOnboardingCoordinator(
            identity,
            upgradedStubPqc,
            pickFolderAsync: _ => Task.FromResult<string?>(customDir),
            localFallbackRoot: Path.Combine(_rootDir, "fallback-v045"),
            currentAppVersion: "0.4.5",
            requiredTermsVersion: "2026-12-30");

        using var upgradeHost = await CreateHostAsync(Path.Combine(_rootDir, "host-upgrade"), upgradedCoordinator, completeInitializationImmediately: true);
        upgradeHost.Window.Show();
        Settle(upgradeHost.Window);

        // Returning user after app upgrade sees What's New dialog exclusively over hidden workspace shell.
        Assert.False(upgradeHost.Main.ShowOnboarding);
        Assert.True(upgradeHost.Main.ShowWhatsNew);
        Assert.False(upgradeHost.Main.IsWorkspaceShellVisible);

        var whatsNewDialog = Assert.Single(upgradeHost.Window.GetVisualDescendants().OfType<InnvtWhatsNewDialog>());
        FindByName<Button>(whatsNewDialog, "PART_ContinueButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(upgradeHost.Window);

        Assert.False(upgradeHost.Main.ShowWhatsNew);
        Assert.True(upgradeHost.Main.IsWorkspaceShellVisible);
        Assert.Equal("0.4.5", upgradedCoordinator.CurrentState.LastSeenAppVersion);

        // Second launch at 0.4.5 must NOT repeat What's New.
        var thirdCoordinator = new AquavelleOnboardingCoordinator(
            identity,
            upgradedStubPqc,
            localFallbackRoot: Path.Combine(_rootDir, "fallback-v045"),
            currentAppVersion: "0.4.5",
            requiredTermsVersion: "2026-12-30");
        using var steadyHost = await CreateHostAsync(Path.Combine(_rootDir, "host-steady"), thirdCoordinator, completeInitializationImmediately: true);
        steadyHost.Window.Show();
        Settle(steadyHost.Window);

        Assert.False(steadyHost.Main.ShowWhatsNew);
        Assert.False(steadyHost.Main.ShowOnboarding);
        Assert.True(steadyHost.Main.IsWorkspaceShellVisible);

        // Settings Re-Entry: ProfileHub -> BackupPreferences sheet, About -> Terms/What's New, Recovery section 04.
        var profileHub = Assert.IsType<ProfileHubViewModel>(steadyHost.Main.Modules.Single(m => m.Id == "profile").ViewModel);
        Assert.True(profileHub.HasOnboardingReentry);
        profileHub.OpenBackupPreferencesCommand.Execute(null);
        Settle(steadyHost.Window);
        Assert.True(steadyHost.Main.ShowBackupPreferencesSheet);
        Assert.True(steadyHost.Main.HasSettingsSheet);

        var settingsView = Assert.Single(steadyHost.Window.GetVisualDescendants().OfType<InnvtBackupDestinationSettingsView>());
        FindByName<Button>(settingsView, "PART_ChangeDestinationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(steadyHost.Window);
        FindByName<Button>(settingsView, "PART_SettingsTile_CustomFolder").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        FindByName<TextBox>(settingsView, "PART_SettingsCustomFolderPathBox").Text = customDir;
        FindByName<Button>(settingsView, "PART_SettingsCadence_Weekly").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(steadyHost.Window);
        FindByName<Button>(settingsView, "PART_ApplyDestinationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 80; i++)
        {
            Settle(steadyHost.Window);
            if (settingsView.StatusResult is { IsSuccess: true } && !settingsView.MigrationSheet.IsOpen)
            {
                break;
            }

            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        Assert.True(settingsView.StatusResult?.IsSuccess, settingsView.StatusResult?.Message);
        FindByName<Button>(steadyHost.Window, "PART_CloseBackupSettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(steadyHost.Window);

        Assert.False(steadyHost.Main.ShowBackupPreferencesSheet);
        Assert.Equal(InnvtBackupProvider.CustomFolder, thirdCoordinator.CurrentState.BackupProvider);
        Assert.Equal(InnvtBackupCadence.Weekly, thirdCoordinator.CurrentState.BackupCadence);

        var about = Assert.IsType<AboutViewModel>(steadyHost.Main.Modules.Single(m => m.Id == "about").ViewModel);
        Assert.True(about.HasWhatsNewReentry);
        Assert.True(about.HasTermsReentry);
        Assert.Contains("2026-12-30", about.TermsAcceptanceSummary ?? string.Empty, StringComparison.Ordinal);

        about.OpenTermsCommand.Execute(null);
        Settle(steadyHost.Window);
        Assert.True(steadyHost.Main.ShowTermsSheet);
        steadyHost.Main.DismissSettingsSheetCommand.Execute(null);
        Settle(steadyHost.Window);
        Assert.False(steadyHost.Main.ShowTermsSheet);

        about.OpenWhatsNewCommand.Execute(null);
        Settle(steadyHost.Window);
        Assert.True(steadyHost.Main.ShowWhatsNew);
        steadyHost.Main.DismissWhatsNewCommand.Execute(null);
        Settle(steadyHost.Window);
        Assert.False(steadyHost.Main.ShowWhatsNew);

        // WorkspaceRecovery section 04 invokes real ExportPqcBackupToConfiguredDestinationAsync and writes manifest + 0600 bundle.
        var recovery = steadyHost.Workspace.Recovery;
        Assert.True(recovery.HasOnboardingBackupCoordinator);
        Assert.True(recovery.CanChangeBackupDestination);
        Assert.Contains("Custom Folder", recovery.ActiveBackupSummary, StringComparison.Ordinal);

        await recovery.ExportConfiguredPqcBackupCommand.ExecuteAsync(null);
        Settle(steadyHost.Window);

        var targetDir = thirdCoordinator.ResolveActiveBackupDirectory();
        var bundleFiles = Directory.GetFiles(targetDir, "*.aquavelle-pqc.json");
        var bundlePath = Assert.Single(bundleFiles);
        var manifestPath = Path.Combine(targetDir, InnvtBackupLocationResolver.ManifestFileName);
        Assert.True(File.Exists(manifestPath));

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(bundlePath));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(manifestPath));
        }

        var manifestJson = await File.ReadAllTextAsync(manifestPath);
        Assert.True(InnvtBackupLocationResolver.TryParseManifestJson(manifestJson, out var parsedManifest));
        Assert.NotNull(parsedManifest);
        Assert.Equal("com.innvt.aquavelle", parsedManifest!.ApplicationId);
        Assert.Equal("0.4.5", parsedManifest.AppVersion);
        Assert.Equal(InnvtBackupProvider.CustomFolder, parsedManifest.Provider);
        Assert.Equal(InnvtBackupCadence.Weekly, parsedManifest.Cadence);
        Assert.Contains("CNSA 2.0 backup sealed", recovery.Message, StringComparison.Ordinal);

        recovery.ChangeBackupDestinationCommand.Execute(null);
        Settle(steadyHost.Window);
        Assert.True(steadyHost.Main.ShowBackupPreferencesSheet);
    }

    [AvaloniaFact]
    public async Task InnvtOneFuture_ComingSoon_CannotBeSelectedOrPersisted_And_RefusesExport()
    {
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w33-coming-soon");
        var coordinator = new AquavelleOnboardingCoordinator(
            identity,
            new StubPqcWorkspaceArchiveService(),
            localFallbackRoot: Path.Combine(_rootDir, "fallback-coming-soon"));

        Assert.Throws<ArgumentException>(() =>
            coordinator.CompleteOnboarding(InnvtBackupProvider.InnvtOneFuture, null, InnvtBackupCadence.Daily));
        Assert.Throws<ArgumentException>(() =>
            coordinator.UpdateBackupPreference(InnvtBackupProvider.InnvtOneFuture, null, InnvtBackupCadence.Daily));

        var step = new InnvtBackupPreferenceStep
        {
            DetectedLocations = coordinator.DetectBackupLocations(),
        };
        var window = new Window { Width = 720, Height = 640, Content = step };
        try
        {
            window.Show();
            Settle(window);

            // Setting SelectedProvider to InnvtOneFuture is rejected by StyledProperty validate callback.
            Assert.Throws<ArgumentException>(() => step.SelectedProvider = InnvtBackupProvider.InnvtOneFuture);

            // Corrupt stored state with InnvtOneFuture -> fresh load sanitizes fail-closed to empty/LocalOnly.
            var store = new InnvtOnboardingStateStore(identity.DataDirectory);
            await File.WriteAllTextAsync(store.StateFilePath!, "{\"schemaVersion\":1,\"onboardingCompleted\":true,\"backupProvider\":5}");
            var reloadedCoordinator = new AquavelleOnboardingCoordinator(
                identity,
                new StubPqcWorkspaceArchiveService(),
                localFallbackRoot: Path.Combine(_rootDir, "fallback-coming-soon"));
            Assert.False(reloadedCoordinator.CurrentState.OnboardingCompleted);
            Assert.Equal(InnvtBackupProvider.LocalOnly, reloadedCoordinator.CurrentState.BackupProvider);
            Assert.Equal(InnvtStartupRouteDecision.FirstTimeOnboarding, reloadedCoordinator.EvaluateStartupRoute());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Wave37_DraggableOverlayChrome_SmoothTermsHighlights_ZeroFluentBlue_And_FullTermsSheet_WorkInLightAndDark()
    {
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            var profileName = theme == ThemeVariant.Light ? "w37-light" : "w37-dark";
            var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, profileName);
            var coordinator = new AquavelleOnboardingCoordinator(
                identity,
                new StubPqcWorkspaceArchiveService(),
                localFallbackRoot: Path.Combine(_rootDir, $"fallback-{profileName}"));

            using var host = await CreateHostAsync(
                Path.Combine(_rootDir, $"host-{profileName}"),
                coordinator,
                completeInitializationImmediately: true,
                reduceMotion: true);
            host.Window.RequestedThemeVariant = theme;
            host.Window.Show();
            Settle(host.Window);

            Assert.True(host.Main.ShowOnboarding);
            var gateHost = Assert.Single(host.Window.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.Onboarding.InnvtStartupGateOverlayHost>());
            var gateDragStrip = FindByName<Border>(gateHost, "PART_WindowDragStrip");
            Assert.True(gateDragStrip.IsVisible);
            Assert.True(gateDragStrip.IsHitTestVisible);
            Assert.True(gateDragStrip.Height >= 44d);
            Assert.Equal(Brushes.Transparent, gateDragStrip.Background);
            if (OperatingSystem.IsMacOS())
            {
                Assert.True(gateDragStrip.Margin.Left >= 78d);
            }

            var flowHost = Assert.Single(host.Window.GetVisualDescendants().OfType<InnvtOnboardingFlowHost>());

            // Wave 37.1 (49260f49): post-Show() live IsReducedMotion toggle (true -> false -> true)
            // must update disclosure/reveal transitions cleanly without ControlTheme hot-swap InvalidOperationException.
            Assert.True(flowHost.IsReducedMotion);
            flowHost.IsReducedMotion = false;
            Settle(host.Window);
            Assert.False(flowHost.IsReducedMotion);
            flowHost.IsReducedMotion = true;
            Settle(host.Window);
            Assert.True(flowHost.IsReducedMotion);

            var flowDragStrip = FindByName<Border>(flowHost, "PART_WindowDragStrip");
            Assert.True(flowDragStrip.IsHitTestVisible);
            Assert.True(flowDragStrip.Height >= 44d);
            Assert.Equal(Brushes.Transparent, flowDragStrip.Background);

            var agreementCard = Assert.Single(flowHost.GetVisualDescendants().OfType<InnvtExpandableAgreementCard>());
            Assert.NotNull(agreementCard.TermsHighlights);
            Assert.Equal(4, agreementCard.TermsHighlights!.Count);

            var toggle = FindByName<ToggleButton>(agreementCard, "PART_AgreementToggle");
            var body = FindByName<Border>(agreementCard, "PART_AgreementBody");
            var overlay = FindByName<Grid>(flowHost, "PART_FullTermsOverlay");
            Assert.False(body.IsVisible);
            Assert.False(overlay.IsVisible);

            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(host.Window);

            Assert.True(agreementCard.IsExpanded);
            Assert.True(toggle.IsChecked);
            Assert.True(body.IsVisible);

            var toggleBorder = FindByName<Border>(toggle, "PART_DisclosureToggleBorder");
            AssertNotFluentBlue(toggle.Background);
            AssertNotFluentBlue(toggleBorder.Background);

            var chevron = FindByName<Innvt.Framework.Avalonia.Controls.IconView>(agreementCard, "PART_AgreementChevron");
            var rot = Assert.IsType<RotateTransform>(chevron.RenderTransform);
            Assert.Equal(180d, rot.Angle);

            for (var idx = 0; idx < 4; idx++)
            {
                Assert.NotNull(FindByName<Grid>(agreementCard, $"PART_TermsHighlight_{idx}"));
            }

            FindByName<Button>(agreementCard, "PART_ReadFullTermsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(host.Window);

            Assert.True(flowHost.IsFullTermsOpen);
            Assert.True(overlay.IsVisible);
            var fullText = FindByName<TextBlock>(flowHost, "PART_FullTermsDocumentText").Text ?? string.Empty;
            Assert.Contains("Local-First & Encrypted by Default", fullText, StringComparison.Ordinal);
            Assert.Contains("Innvt One", fullText, StringComparison.Ordinal);
            Assert.DoesNotContain("Pre-Release Template", fullText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("never uses servers", fullText, StringComparison.OrdinalIgnoreCase);

            FindByName<Button>(flowHost, "PART_DoneFullTermsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(host.Window);
            Assert.False(flowHost.IsFullTermsOpen);
            Assert.False(overlay.IsVisible);

            // Completing onboarding hides the overlay drag strip once Workspace becomes active.
            FindByName<Button>(flowHost, "PART_AgreeAndContinueButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(host.Window);
            var backupStep = Assert.Single(flowHost.GetVisualDescendants().OfType<InnvtBackupPreferenceStep>());
            FindByName<Button>(backupStep, "PART_BackupContinueButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(host.Window);
            FindByName<Button>(flowHost, "PART_FinishButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(host.Window);

            Assert.True(host.Main.IsWorkspaceShellVisible);
            Assert.False(gateDragStrip.IsVisible);
            Assert.False(gateDragStrip.IsHitTestVisible);
        }
    }

    private static void AssertNotFluentBlue(IBrush? brush)
    {
        if (brush is ISolidColorBrush solid)
        {
            var c = solid.Color;
            var isFluentBlue = c.A > 180 && c.R < 50 && c.B > 170;
            Assert.False(isFluentBlue, $"Unexpected Fluent checked blue color #{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}");
        }
    }
#else
    [Fact]
    public async Task OpenSourceContracts_GateAndConfiguredManifestRoundTrip_SucceedCleanly()
    {
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w33-oss");
        var customDir = Path.Combine(_rootDir, "oss-backups");
        Directory.CreateDirectory(customDir);

        Assert.Equal(4, AquavelleOnboardingContent.TermsHighlights.Count);
        Assert.DoesNotContain("Pre-Release Template", AquavelleOnboardingContent.FullAgreementText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("never uses servers", AquavelleOnboardingContent.FullAgreementText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Innvt One", AquavelleOnboardingContent.TermsSummary, StringComparison.Ordinal);
        Assert.Contains("Innvt One", AquavelleOnboardingContent.FullAgreementText, StringComparison.Ordinal);

        var coordinator = new AquavelleOnboardingCoordinator(
            identity,
            new StubPqcWorkspaceArchiveService(),
            localFallbackRoot: Path.Combine(_rootDir, "oss-fallback"));

        Assert.Equal(InnvtContractStartupRoute.FirstTimeOnboarding, coordinator.EvaluateStartupRoute(hasReleaseHighlights: true));
        coordinator.CompleteOnboarding(InnvtContractBackupProvider.CustomFolder, customDir, InnvtContractBackupCadence.Daily);
        Assert.Equal(InnvtContractStartupRoute.WorkspaceReady, coordinator.EvaluateStartupRoute(hasReleaseHighlights: true));

        var result = await coordinator.ExportPqcBackupToConfiguredDestinationAsync(
            ct: TestContext.Current.CancellationToken);
        Assert.True(File.Exists(result.BackupFilePath));
        Assert.True(File.Exists(result.ManifestFilePath));
        using var doc = JsonDocument.Parse(
            await File.ReadAllTextAsync(result.ManifestFilePath, TestContext.Current.CancellationToken));
        Assert.Equal("com.innvt.aquavelle", doc.RootElement.GetProperty("applicationId").GetString());
    }

    [AvaloniaFact]
    public async Task OpenSource_Wave37_DragStrip_ActiveDuringOnboarding_And_HiddenOnWorkspace()
    {
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w37-oss-drag");
        var coordinator = new AquavelleOnboardingCoordinator(
            identity,
            new StubPqcWorkspaceArchiveService(),
            localFallbackRoot: Path.Combine(_rootDir, "oss-drag-fallback"));

        using var host = await CreateHostAsync(
            Path.Combine(_rootDir, "host-oss-drag"),
            coordinator,
            completeInitializationImmediately: true);
        host.Window.Show();
        Settle(host.Window);

        Assert.True(host.Main.ShowOnboarding);
        var dragStrip = FindByName<Border>(host.Window, "PART_WindowDragStrip");
        Assert.True(dragStrip.IsVisible);
        Assert.True(dragStrip.IsHitTestVisible);
        Assert.True(dragStrip.Height >= 44d);
        if (OperatingSystem.IsMacOS())
        {
            Assert.True(dragStrip.Margin.Left >= 78d);
        }

        host.Main.CompleteOnboarding(InnvtContractBackupProvider.LocalOnly, null, InnvtContractBackupCadence.Daily);
        Settle(host.Window);
        Assert.True(host.Main.IsWorkspaceShellVisible);
        Assert.False(dragStrip.IsVisible);
        Assert.False(dragStrip.IsHitTestVisible);
    }
#endif

#if !INNVT_FRAMEWORK_OPENSOURCE
    private static TestBackupProbe CreateMacCloudProbe(string home)
    {
        var cloudDocs = Path.Combine(home, "Library", "Mobile Documents", "com~apple~CloudDocs");
        var cloudStorage = Path.Combine(home, "Library", "CloudStorage");
        var gDrive = Path.Combine(cloudStorage, "GoogleDrive-field");
        var gDriveMy = Path.Combine(gDrive, "My Drive");
        var oneDrive = Path.Combine(cloudStorage, "OneDrive-Aquavelle");
        return new TestBackupProbe(
            isMacOS: true,
            isWindows: false,
            userProfilePath: home,
            existingDirs: [cloudDocs, cloudStorage, gDrive, gDriveMy, oneDrive],
            children: new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                [cloudStorage] = [gDrive, oneDrive],
            });
    }

    private sealed class TestBackupProbe(
        bool isMacOS,
        bool isWindows,
        string userProfilePath,
        IEnumerable<string> existingDirs,
        IReadOnlyDictionary<string, string[]> children) : IInnvtBackupEnvironmentProbe
    {
        private readonly HashSet<string> _dirs = new(existingDirs, StringComparer.Ordinal);
        public bool IsMacOS { get; } = isMacOS;
        public bool IsWindows { get; } = isWindows;
        public string? UserProfilePath { get; } = userProfilePath;
        public string? GetEnvironmentVariable(string variableName) => null;
        public bool DirectoryExists(string path) => _dirs.Contains(path);
        public IEnumerable<string> EnumerateDirectories(string directoryPath, string searchPattern) =>
            children.TryGetValue(directoryPath, out var entries) ? entries : [];
    }
#endif

    private static async Task<Wave33TestHost> CreateHostAsync(
        string directory,
        AquavelleOnboardingCoordinator coordinator,
        bool completeInitializationImmediately,
        bool reduceMotion = false)
    {
        Directory.CreateDirectory(directory);
        var initialization = new TestDatabaseInitialization();
        if (completeInitializationImmediately)
        {
            initialization.Complete();
        }

        var locale = new AppLocaleService(Path.Combine(directory, "language.json"));
        await locale.InitializeAsync();
        var session = new CloudSessionViewModel(new NoopCloudAuth(), Path.Combine(directory, "gateway.json"));
        await session.InitializeAsync();
        var files = new NoopArchiveAndAttachmentFiles();
        var workspace = new PlatformWorkspace(
            locale,
            session,
            new NoopLocalWorkspace(),
            files,
            files,
            files,
            new NoopMediaPlayback(),
            new ConnectedDraftStore(new NoopSecureStorage(), Path.Combine(directory, "drafts")));
        var profile = new LocalProfileViewModel(
            new TestAppInfo(Path.Combine(directory, "test.db")),
            initialization,
            new NoopProfiles(),
            new NoopAccessibility(),
            NullLogger<LocalProfileViewModel>.Instance);
        if (completeInitializationImmediately)
        {
            await profile.InitializeCommand.ExecuteAsync(null);
        }

        var appearance = new AppearanceViewModel(new NoopPreferences(reduceMotion), new ManualVisualEnvironment());
        await appearance.InitializeAsync();
        return new Wave33TestHost(initialization, workspace, profile, appearance, coordinator);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static T FindByName<T>(Control root, string name) where T : Control
    {
        foreach (var candidate in root.GetVisualDescendants())
        {
            if (candidate is T match && string.Equals(match.Name, name, StringComparison.Ordinal))
            {
                return match;
            }
        }

        throw new InvalidOperationException($"Unable to find control '{name}' of type {typeof(T).Name}.");
    }

    private sealed class Wave33TestHost : IDisposable
    {
        public TestDatabaseInitialization Initialization { get; }
        public PlatformWorkspace Workspace { get; }
        public MainViewModel Main { get; }
        public Window Window { get; }

        public Wave33TestHost(
            TestDatabaseInitialization initialization,
            PlatformWorkspace workspace,
            LocalProfileViewModel profile,
            AppearanceViewModel appearance,
            AquavelleOnboardingCoordinator coordinator)
        {
            Initialization = initialization;
            Workspace = workspace;
            Main = new MainViewModel(profile, appearance, Workspace, coordinator);
            Window = new Window
            {
                Width = 1280,
                Height = 800,
                RequestedThemeVariant = ThemeVariant.Dark,
                Content = new MainView(Main),
            };
        }

        public void Dispose()
        {
            Window.Close();
            Main.Dispose();
        }
    }

    private sealed class StubPqcWorkspaceArchiveService : IPqcWorkspaceArchiveService
    {
        public (byte[] PublicKey, byte[] PrivateKey) GenerateBackupEncryptionKeyPair() =>
            (RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));

        public (byte[] PublicKey, byte[] PrivateKey) GenerateBackupSigningKeyPair() =>
            (RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));

        public Task<PqcWorkspaceBackupBundle> ExportPqcBackupAsync(
            ReadOnlyMemory<byte> recipientMlKem1024PublicKey,
            ReadOnlyMemory<byte> signerMlDsa87PublicKey,
            ReadOnlyMemory<byte> signerMlDsa87PrivateKey,
            string? backupId = null,
            CancellationToken ct = default)
        {
            var resolvedId = string.IsNullOrWhiteSpace(backupId) ? "stub-backup" : backupId;
            var envelopeBytes = Encoding.UTF8.GetBytes("INNVTKE1-STUB-" + resolvedId);
            var fingerprint = Convert.ToHexStringLower(SHA384.HashData(signerMlDsa87PublicKey.Span));
            var digest = Convert.ToHexStringLower(SHA512.HashData(envelopeBytes));
            return Task.FromResult(new PqcWorkspaceBackupBundle(
                Schema: "aquavelle.pqc-backup.v1",
                BackupId: resolvedId,
                AppId: "com.innvt.aquavelle",
                CreatedAtUtc: DateTimeOffset.UtcNow,
                KemAlgorithm: "ML-KEM-1024",
                EnvelopeMagic: "INNVTKE1",
                SignatureAlgorithm: "ML-DSA-87",
                SignatureContext: "aquavelle-backup-v1",
                SignerPublicKeyFingerprintSha384Hex: fingerprint,
                EnvelopeSha512Hex: digest,
                EnvelopeBase64: Convert.ToBase64String(envelopeBytes),
                SignatureBase64: Convert.ToBase64String(RandomNumberGenerator.GetBytes(64))));
        }

        public async Task ExportPqcBackupStreamAsync(
            Stream destination,
            ReadOnlyMemory<byte> recipientMlKem1024PublicKey,
            ReadOnlyMemory<byte> signerMlDsa87PublicKey,
            ReadOnlyMemory<byte> signerMlDsa87PrivateKey,
            string? backupId = null,
            CancellationToken ct = default)
        {
            var bundle = await ExportPqcBackupAsync(
                recipientMlKem1024PublicKey,
                signerMlDsa87PublicKey,
                signerMlDsa87PrivateKey,
                backupId,
                ct).ConfigureAwait(false);
            await JsonSerializer.SerializeAsync(destination, bundle, cancellationToken: ct).ConfigureAwait(false);
        }

        public Task<PqcWorkspaceBackupPreviewResult> TryPreviewPqcBackupAsync(
            Stream source,
            ReadOnlyMemory<byte> recipientMlKem1024PrivateKey,
            ReadOnlyMemory<byte> expectedSignerMlDsa87PublicKey,
            CancellationToken ct = default) =>
            Task.FromResult(PqcWorkspaceBackupPreviewResult.Fail("stub", "Use Infrastructure suite for cryptographic preview."));

        public PqcWorkspaceBackupPreviewResult TryPreviewPqcBackupBundle(
            PqcWorkspaceBackupBundle bundle,
            ReadOnlySpan<byte> recipientMlKem1024PrivateKey,
            ReadOnlySpan<byte> expectedSignerMlDsa87PublicKey) =>
            PqcWorkspaceBackupPreviewResult.Fail("stub", "Use Infrastructure suite for cryptographic preview.");
    }

    private sealed class TestDatabaseInitialization : IDatabaseInitializationService
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Complete() => _ready.TrySetResult();
        public Task InitializeAsync(CancellationToken ct = default) => _ready.Task.WaitAsync(ct);
    }

    private sealed class NoopCloudAuth : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopLocalWorkspace : ILocalWorkspaceService
    {
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalProjectDto>>([]);
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>([]);
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool isCompleted, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalAttachmentDto>>([]);
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string fileName, string contentType, Stream source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid attachmentId, Stream destination, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid attachmentId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopArchiveAndAttachmentFiles : ILocalAttachmentFiles, IWorkspaceArchiveFiles, IWorkspaceArchiveService
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => Task.FromResult<ChosenAttachment?>(null);
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default) => Task.FromResult(new LocalAttachmentExportResult(false));
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default) => Task.FromResult(new WorkspaceArchiveExportResult(false));
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => Task.FromResult<Stream?>(null);
        public Task ExportAsync(Stream destination, string password, CancellationToken ct = default) => Task.CompletedTask;
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class NoopSecureStorage : ISecureStorageService
    {
        public Task<string?> GetAsync(string key) => Task.FromResult<string?>(null);
        public Task SetAsync(string key, string value) => Task.CompletedTask;
        public Task<bool> RemoveAsync(string key) => Task.FromResult(true);
    }

    private sealed class NoopMediaPlayback : IMediaPlayback
    {
        public MediaPlaybackAvailability Availability => new(false, "Unused");
        public Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TestAppInfo(string databasePath) : IAppInfoService
    {
        public AppStatusDto GetStatus() => new("Aquavelle", "0.4.4", databasePath);
    }

    private sealed class NoopAccessibility : IAccessibilityService
    {
        public double FontScale => 1.0;
        public event EventHandler? FontScaleChanged { add { } remove { } }
    }

    private sealed class NoopPreferences(bool reduceMotion = false) : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult(new PresentationPreferences(ReduceMotion: reduceMotion));
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopProfiles : ILocalProfileService
    {
        private readonly AppProfileDto _profile = new(Guid.NewGuid(), "Local Keeper", Currency.INR, DateTime.UtcNow);
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(_profile);
        public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default) => Task.FromResult(_profile);
    }
}

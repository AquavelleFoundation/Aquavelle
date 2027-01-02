// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Presentation.Shell;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Onboarding;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.Logging.Abstractions;
#if !INNVT_FRAMEWORK_OPENSOURCE
using Innvt.Framework.Abstractions.Onboarding;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Onboarding;
#else
using Innvt.Framework.Contracts.Onboarding;
#endif

namespace Aquavelle.UI.Tests.Presentation;

public sealed class Wave38_SplitFooterAndLiveSettingsBackupTests : IDisposable
{
    private readonly string _rootDir = Path.Combine(Path.GetTempPath(), $"aquavelle-w38-ui-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

#if !INNVT_FRAMEWORK_OPENSOURCE
    [AvaloniaFact]
    public async Task LocalSource_PillarA_Onboarding_SplitBackFooter_QuickStartBack_ReducedMotion_And_Compact390OverflowCheck()
    {
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w38-pillar-a");
        var coordinator = new AquavelleOnboardingCoordinator(
            identity,
            new StubPqcWorkspaceArchiveService(),
            localFallbackRoot: Path.Combine(_rootDir, "pillar-a-fallback"));

        using var host = await CreateHostAsync(
            Path.Combine(_rootDir, "host-pillar-a"),
            coordinator,
            completeInitializationImmediately: true);
        host.Window.Show();
        Settle(host.Window);

        Assert.True(host.Main.ShowOnboarding);
        var flowHost = Assert.Single(host.Window.GetVisualDescendants().OfType<InnvtOnboardingFlowHost>());
        Assert.Equal(InnvtOnboardingStep.Welcome, flowHost.CurrentStep);

        // Move to Step 2 (Backup destination)
        flowHost.CurrentStep = InnvtOnboardingStep.Backup;
        Settle(host.Window);

        var backupStep = Assert.Single(flowHost.GetVisualDescendants().OfType<InnvtBackupPreferenceStep>());
        Assert.True(backupStep.ShowBackButton);

        var actionsRow = FindByName<Control>(backupStep, "PART_BackupActions");
        var backBtn = FindByName<Button>(backupStep, "PART_BackupBackButton");
        var laterBtn = FindByName<Button>(backupStep, "PART_SetupLaterButton");
        var continueBtn = FindByName<Button>(backupStep, "PART_BackupContinueButton");
        var backIcon = FindByName<Control>(backBtn, "PART_BackupBackButton_Icon");

        Assert.True(backBtn.IsVisible);
        Assert.True(backIcon.IsVisible);
        Assert.True(backBtn.Bounds.Width >= 96d, $"Expected back button width >= 96, got {backBtn.Bounds.Width}");
        Assert.True(backBtn.Bounds.Height >= 40d, $"Expected back button height >= 40, got {backBtn.Bounds.Height}");
        var backX = backBtn.TranslatePoint(default, backupStep)!.Value.X;
        var laterX = laterBtn.TranslatePoint(default, backupStep)!.Value.X;
        var continueX = continueBtn.TranslatePoint(default, backupStep)!.Value.X;
        Assert.True(backX < laterX, $"Expected back ({backX}) left of later ({laterX}).");
        Assert.True(laterX < continueX, $"Expected later ({laterX}) left of continue ({continueX}).");

        // Verify compact 390px layout fits without horizontal clipping or overflow
        host.Window.Width = 390d;
        host.Window.Height = 780d;
        Settle(host.Window);
        Assert.True(actionsRow.Bounds.Width <= 390d + 1d, $"Actions row width {actionsRow.Bounds.Width} exceeded 390px compact width.");
        Assert.True(backBtn.Bounds.Width >= 96d);
        Assert.True(continueBtn.IsVisible);

        // Live post-Show() reduced-motion change stays responsive without throwing
        host.Window.Width = 1280d;
        host.Window.Height = 800d;
        host.Appearance.ReduceMotion = true;
        flowHost.IsReducedMotion = true;
        Settle(host.Window);

        // Continue to Step 3 (Quick Start) -> verify PART_QuickStartBackButton navigates back to Step 2
        continueBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(host.Window);
        Assert.Equal(InnvtOnboardingStep.ProductQuickStart, flowHost.CurrentStep);

        var quickStartBack = FindByName<Button>(flowHost, "PART_QuickStartBackButton");
        Assert.True(quickStartBack.IsVisible);
        Assert.True(quickStartBack.Bounds.Width >= 96d);
        quickStartBack.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(host.Window);
        Assert.Equal(InnvtOnboardingStep.Backup, flowHost.CurrentStep);

        // Click Step 2 Back -> returns cleanly to Step 1 (Welcome)
        FindByName<Button>(flowHost, "PART_BackupBackButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(host.Window);
        Assert.Equal(InnvtOnboardingStep.Welcome, flowHost.CurrentStep);
    }

    [AvaloniaFact]
    public async Task LocalSource_PillarB_StartupRecovery_SettingsBackupNow_InsufficientSpace_And_3WayConflict()
    {
        var ct = TestContext.Current.CancellationToken;
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w38-pillar-b");
        var localFallback = Path.Combine(_rootDir, "pillar-b-fallback");

        // Pre-seed interrupted migration state prior to MainViewModel startup
        var seedCoord = new AquavelleOnboardingCoordinator(
            identity,
            new StubPqcWorkspaceArchiveService(),
            localFallbackRoot: localFallback);
        seedCoord.CompleteOnboarding(InnvtBackupProvider.LocalOnly, null, InnvtBackupCadence.Daily);

        var localDir = seedCoord.ResolveBackupDirectoryFor(InnvtBackupProvider.LocalOnly);
        var orphanedStage = Path.Combine(localDir, ".innvt-migration-staging-startupdead");
        Directory.CreateDirectory(orphanedStage);
        await File.WriteAllTextAsync(Path.Combine(orphanedStage, "tmp.part"), "partial", ct);
        await new FileBackupMigrationJournalStore(identity.DataDirectory).SaveAsync(new InnvtBackupMigrationJournalEntry
        {
            MigrationId = "startupdead",
            Stage = InnvtBackupMigrationStage.VerifyingTarget,
            Source = new InnvtBackupEndpoint(InnvtBackupProvider.LocalOnly, localDir, InnvtBackupCadence.Daily),
            Target = new InnvtBackupEndpoint(InnvtBackupProvider.LocalOnly, localDir, InnvtBackupCadence.Daily),
            StagingDirectoryPath = orphanedStage,
            Disposition = InnvtBackupOldDestinationDisposition.RemoveAfterVerifiedCommit,
            UpdatedUtc = DateTimeOffset.UtcNow,
        }, ct);

        // Seed a valid backup snapshot inside conflictDir using matching key fingerprint
        var conflictDir = Path.Combine(_rootDir, "conflict-target");
        var conflictResolvedDir = seedCoord.ResolveBackupDirectoryFor(InnvtBackupProvider.CustomFolder, conflictDir);
        Directory.CreateDirectory(conflictResolvedDir);
        Assert.True((await seedCoord.RunBackupNowAsync(ct)).IsSuccess);
        foreach (var file in Directory.EnumerateFiles(localDir))
        {
            File.Copy(file, Path.Combine(conflictResolvedDir, Path.GetFileName(file)), overwrite: true);
        }

        // Launch live MainViewModel host and verify startup recovery cleans orphaned staging dir
        var liveCoord = new AquavelleOnboardingCoordinator(
            identity,
            new StubPqcWorkspaceArchiveService(),
            localFallbackRoot: localFallback);
        using var host = await CreateHostAsync(
            Path.Combine(_rootDir, "host-pillar-b"),
            liveCoord,
            completeInitializationImmediately: true);
        host.Window.Show();
        Settle(host.Window);
        await host.Main.InitializeAsync();
        Settle(host.Window);

        Assert.False(Directory.Exists(orphanedStage), "Startup RecoverInterruptedMigrationSafelyAsync should remove orphaned staging dirs.");
        Assert.True(host.Main.IsWorkspaceShellVisible);

        // Open Settings -> Backup Destination
        host.Main.OpenBackupPreferencesCommand.Execute(null);
        Settle(host.Window);
        Assert.True(host.Main.ShowBackupPreferencesSheet);

        var settingsView = Assert.Single(host.Window.GetVisualDescendants().OfType<InnvtBackupDestinationSettingsView>());

        // 1. Live "Back up now"
        FindByName<Button>(settingsView, "PART_BackupNowButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await PumpUntilAsync(host.Window, () => settingsView.StatusResult is not null, ct);
        Assert.True(settingsView.StatusResult?.IsSuccess, settingsView.StatusResult?.Message);
        Assert.NotNull(settingsView.LastBackupUtc);

        // 2. Conflict resolution 3-way modal: Prompt -> Cancel, then Prompt -> Restore
        FindByName<Button>(settingsView, "PART_ChangeDestinationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(host.Window);
        FindByName<Button>(settingsView, "PART_SettingsTile_CustomFolder").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        FindByName<TextBox>(settingsView, "PART_SettingsCustomFolderPathBox").Text = conflictDir;
        Settle(host.Window);

        FindByName<Button>(settingsView, "PART_ApplyDestinationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await PumpUntilAsync(
            host.Window,
            () => settingsView.MigrationSheet.IsOpen && settingsView.MigrationSheet.Mode == InnvtBackupMigrationSheetMode.ConflictResolution,
            ct);
        Assert.True(settingsView.MigrationSheet.IsOpen);
        Assert.Equal(InnvtBackupMigrationSheetMode.ConflictResolution, settingsView.MigrationSheet.Mode);

        // Cancel conflict preserves LocalOnly
        FindByName<Button>(settingsView.MigrationSheet, "PART_ConflictCancelButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await PumpUntilAsync(
            host.Window,
            () => !settingsView.MigrationSheet.IsOpen && settingsView.StatusResult?.Status == InnvtBackupMigrationStatus.Cancelled,
            ct);
        Assert.Equal(InnvtBackupProvider.LocalOnly, liveCoord.CurrentState.BackupProvider);

        // Trigger switch again -> Overwrite existing target succeeds and commits CustomFolder
        FindByName<Button>(settingsView, "PART_ApplyDestinationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await PumpUntilAsync(
            host.Window,
            () => settingsView.MigrationSheet.IsOpen && settingsView.MigrationSheet.Mode == InnvtBackupMigrationSheetMode.ConflictResolution,
            ct);
        FindByName<Button>(settingsView.MigrationSheet, "PART_ConflictOverwriteButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await PumpUntilAsync(
            host.Window,
            () => !settingsView.MigrationSheet.IsOpen && settingsView.StatusResult is { IsSuccess: true },
            ct);
        Assert.Equal(InnvtBackupProvider.CustomFolder, liveCoord.CurrentState.BackupProvider);
        Assert.Equal(Path.GetFullPath(conflictResolvedDir), settingsView.ActiveDirectoryPath);

        // Done closes Settings sheet
        FindByName<Button>(host.Window, "PART_CloseBackupSettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(host.Window);
        Assert.False(host.Main.ShowBackupPreferencesSheet);

        // 3. InsufficientSpace probe surfaces clean failure banner without changing active destination
        var constrainedCoord = new AquavelleOnboardingCoordinator(
            identity,
            new StubPqcWorkspaceArchiveService(),
            localFallbackRoot: localFallback,
            destinationProbe: new ConstrainedSpaceProbe(256));
        var constrainedWindow = new Window
        {
            Width = 1080,
            Height = 760,
            RequestedThemeVariant = ThemeVariant.Light,
            Content = AquavelleOnboardingOverlayFactory.BuildBackupPreferencesSheet(
                constrainedCoord,
                host.Appearance,
                () => { }),
        };
        try
        {
            constrainedWindow.Show();
            Settle(constrainedWindow);
            var constrainedSettings = Assert.Single(constrainedWindow.GetVisualDescendants().OfType<InnvtBackupDestinationSettingsView>());
            FindByName<Button>(constrainedSettings, "PART_BackupNowButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await PumpUntilAsync(constrainedWindow, () => constrainedSettings.StatusResult is not null, ct);
            Assert.Equal(InnvtBackupMigrationStatus.InsufficientSpace, constrainedSettings.StatusResult?.Status);
            Assert.True(FindByName<Border>(constrainedSettings, "PART_MigrationStatusBanner").IsVisible);
        }
        finally
        {
            constrainedWindow.Close();
        }
    }

    [AvaloniaFact]
    public async Task LocalSource_Wave38_1_MainWindow_DesktopDefaults_And_PublicOverlayDragHelper_InteractiveGuards()
    {
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w381-chrome");
        var coordinator = new AquavelleOnboardingCoordinator(
            identity,
            new StubPqcWorkspaceArchiveService(),
            localFallbackRoot: Path.Combine(_rootDir, "w381-fallback"));

        using var host = await CreateHostAsync(
            Path.Combine(_rootDir, "host-w381"),
            coordinator,
            completeInitializationImmediately: true);

        var mainWindow = new MainWindow(host.Main);
        try
        {
            mainWindow.Show();
            Settle(mainWindow);

            Assert.True(mainWindow.CanResize);
            Assert.Equal(360d, mainWindow.MinWidth);
            Assert.Equal(480d, mainWindow.MinHeight);
            Assert.True(mainWindow.MinWidth <= InnvtWindowChrome.MaxTilingSafeMinWidth);
            Assert.True(mainWindow.MinHeight <= InnvtWindowChrome.MaxTilingSafeMinHeight);
            Assert.Equal(1280d, mainWindow.Width);
            Assert.Equal(800d, mainWindow.Height);
            Assert.Equal(WindowDecorations.Full, mainWindow.WindowDecorations);
            Assert.True(mainWindow.ExtendClientAreaToDecorationsHint);
            Assert.Equal(InnvtWindowChrome.DefaultTitleBarHeight, mainWindow.ExtendClientAreaTitleBarHeightHint);

            var strip = FindByName<Border>(mainWindow, "PART_WindowDragStrip");
            Assert.Equal(WindowDecorationsElementRole.TitleBar, WindowDecorationProperties.GetElementRole(strip));

            host.Main.CompleteOnboarding(new InnvtOnboardingCompletionArgs(InnvtBackupProvider.LocalOnly, null, InnvtBackupCadence.Daily, TermsAccepted: true));
            Settle(mainWindow);
            host.Main.OpenBackupPreferencesCommand.Execute(null);
            Settle(mainWindow);

            var settingsView = Assert.Single(mainWindow.GetVisualDescendants().OfType<InnvtBackupDestinationSettingsView>());
            var backupNow = FindByName<Button>(settingsView, "PART_BackupNowButton");
            Assert.True(InnvtOverlayDragHelper.IsFromInteractiveDescendant(backupNow));
            Assert.False(InnvtOverlayDragHelper.IsFromInteractiveDescendant(FindByName<Border>(mainWindow, "PART_ModalBackdropScrim")));
        }
        finally
        {
            mainWindow.Close();
        }
    }

    private sealed class ConstrainedSpaceProbe(long freeBytes) : IBackupDestinationProbe
    {
        public string NormalizeCanonicalPath(string path) => FileSystemBackupDestinationProbe.Instance.NormalizeCanonicalPath(path);
        public Task<InnvtBackupDestinationProbeResult> ProbeWriteAccessAsync(string targetDirectory, CancellationToken cancellationToken)
        {
            var inner = FileSystemBackupDestinationProbe.Instance.ProbeWriteAccessAsync(targetDirectory, cancellationToken);
            return inner.ContinueWith(t => t.Result with { AvailableFreeBytes = freeBytes }, cancellationToken);
        }
        public Task<IReadOnlyList<string>> DetectUnhydratedCloudStubsAsync(string directory, CancellationToken cancellationToken) =>
            FileSystemBackupDestinationProbe.Instance.DetectUnhydratedCloudStubsAsync(directory, cancellationToken);
        public long? TryGetAvailableFreeSpaceBytes(string targetDirectory) => freeBytes;
    }
#else
    [AvaloniaFact]
    public async Task OpenSource_Wave38_StartupRecovery_SettingsBackupNow_Switch_And_3WayConflict()
    {
        var ct = TestContext.Current.CancellationToken;
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w38-oss-ui");
        var localFallback = Path.Combine(_rootDir, "oss-ui-fallback");

        var seedCoord = new AquavelleOnboardingCoordinator(
            identity,
            new StubPqcWorkspaceArchiveService(),
            localFallbackRoot: localFallback);
        seedCoord.CompleteOnboarding(InnvtContractBackupProvider.LocalOnly, null, InnvtContractBackupCadence.Daily);
        var localDir = seedCoord.ResolveBackupDirectoryFor(InnvtContractBackupProvider.LocalOnly);
        Assert.True((await seedCoord.RunBackupNowAsync(ct)).IsSuccess);

        var conflictDir = Path.Combine(_rootDir, "oss-conflict-dir");
        var conflictResolvedDir = seedCoord.ResolveBackupDirectoryFor(InnvtContractBackupProvider.CustomFolder, conflictDir);
        Directory.CreateDirectory(conflictResolvedDir);
        foreach (var file in Directory.EnumerateFiles(localDir))
        {
            File.Copy(file, Path.Combine(conflictResolvedDir, Path.GetFileName(file)), overwrite: true);
        }

        // Seed orphaned staging dir + contract journal before host startup
        var orphanedStage = Path.Combine(localDir, ".innvt-migration-staging-ossdead");
        Directory.CreateDirectory(orphanedStage);
        await new FileContractBackupMigrationJournalStore(identity.DataDirectory).SaveAsync(new InnvtContractBackupMigrationJournalEntry
        {
            MigrationId = "ossdead",
            Stage = InnvtContractBackupMigrationStage.VerifyingTarget,
            Source = new InnvtContractBackupEndpoint(InnvtContractBackupProvider.LocalOnly, localDir, InnvtContractBackupCadence.Daily),
            Target = new InnvtContractBackupEndpoint(InnvtContractBackupProvider.LocalOnly, localDir, InnvtContractBackupCadence.Daily),
            StagingDirectoryPath = orphanedStage,
            Disposition = InnvtContractBackupOldDestinationDisposition.RemoveAfterVerifiedCommit,
            UpdatedUtc = DateTimeOffset.UtcNow,
        }, ct);

        var liveCoord = new AquavelleOnboardingCoordinator(
            identity,
            new StubPqcWorkspaceArchiveService(),
            localFallbackRoot: localFallback);
        using var host = await CreateHostAsync(
            Path.Combine(_rootDir, "host-oss-w38"),
            liveCoord,
            completeInitializationImmediately: true);
        host.Window.Show();
        Settle(host.Window);
        await host.Main.InitializeAsync();
        Settle(host.Window);

        Assert.False(Directory.Exists(orphanedStage));
        Assert.True(host.Main.IsWorkspaceShellVisible);

        host.Main.OpenBackupPreferencesCommand.Execute(null);
        Settle(host.Window);
        Assert.True(host.Main.ShowBackupPreferencesSheet);

        var settingsRoot = FindByName<Border>(host.Window, "PART_OpenSourceBackupSettingsRoot");
        Assert.True(settingsRoot.IsVisible);

        // Live Back up now
        FindByName<Button>(settingsRoot, "PART_BackupNowButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var banner = FindByName<Border>(settingsRoot, "PART_MigrationStatusBanner");
        await PumpUntilAsync(host.Window, () => banner.IsVisible && FindByName<TextBlock>(banner, "PART_MigrationStatusTitle").Text?.Contains("verified", StringComparison.OrdinalIgnoreCase) == true, ct);

        // Trigger conflict modal against conflictDir -> Cancel -> then Restore
        FindByName<Button>(settingsRoot, "PART_ChangeDestinationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(host.Window);
        FindByName<Button>(settingsRoot, "PART_SettingsTile_CustomFolder").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        FindByName<TextBox>(settingsRoot, "PART_SettingsCustomFolderPathBox").Text = conflictDir;
        FindByName<Button>(settingsRoot, "PART_SettingsCadence_Weekly").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(host.Window);

        var conflictPanel = FindByName<Border>(settingsRoot, "PART_ConflictResolutionPanel");
        FindByName<Button>(settingsRoot, "PART_ApplyDestinationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await PumpUntilAsync(host.Window, () => conflictPanel.IsVisible, ct);

        // Restore from conflict target succeeds and updates active provider to CustomFolder
        FindByName<Button>(conflictPanel, "PART_ConflictRestoreButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await PumpUntilAsync(
            host.Window,
            () => !conflictPanel.IsVisible && liveCoord.CurrentState.SelectedBackupProvider == InnvtContractBackupProvider.CustomFolder,
            ct);
        Assert.Equal(InnvtContractBackupCadence.Weekly, liveCoord.CurrentState.BackupCadence);

        FindByName<Button>(settingsRoot, "PART_CloseBackupSettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(host.Window);
        Assert.False(host.Main.ShowBackupPreferencesSheet);
    }

    [AvaloniaFact]
    public async Task OpenSource_Wave38_1_MainWindow_DesktopDefaults_And_DragStripTitleBarRole()
    {
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w381-oss-chrome");
        var coordinator = new AquavelleOnboardingCoordinator(
            identity,
            new StubPqcWorkspaceArchiveService(),
            localFallbackRoot: Path.Combine(_rootDir, "w381-oss-fallback"));

        using var host = await CreateHostAsync(
            Path.Combine(_rootDir, "host-oss-w381"),
            coordinator,
            completeInitializationImmediately: true);

        var mainWindow = new MainWindow(host.Main);
        try
        {
            mainWindow.Show();
            Settle(mainWindow);

            Assert.True(mainWindow.CanResize);
            Assert.Equal(360d, mainWindow.MinWidth);
            Assert.Equal(480d, mainWindow.MinHeight);
            Assert.Equal(1280d, mainWindow.Width);
            Assert.Equal(800d, mainWindow.Height);
            Assert.Equal(WindowDecorations.Full, mainWindow.WindowDecorations);
            Assert.True(mainWindow.ExtendClientAreaToDecorationsHint);

            var strip = FindByName<Border>(mainWindow, "PART_WindowDragStrip");
            Assert.True(strip.IsVisible);
            Assert.Equal(WindowDecorationsElementRole.TitleBar, WindowDecorationProperties.GetElementRole(strip));
        }
        finally
        {
            mainWindow.Close();
        }
    }
#endif

    private static async Task PumpUntilAsync(Window window, Func<bool> predicate, CancellationToken ct)
    {
        for (var i = 0; i < 120; i++)
        {
            Settle(window);
            if (predicate())
            {
                return;
            }

            await Task.Delay(25, ct);
        }

        Settle(window);
    }

    private static async Task<Wave38UiHost> CreateHostAsync(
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
        return new Wave38UiHost(workspace, profile, appearance, coordinator);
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

    private sealed class Wave38UiHost : IDisposable
    {
        public AppearanceViewModel Appearance { get; }
        public MainViewModel Main { get; }
        public Window Window { get; }

        public Wave38UiHost(
            PlatformWorkspace workspace,
            LocalProfileViewModel profile,
            AppearanceViewModel appearance,
            AquavelleOnboardingCoordinator coordinator)
        {
            Appearance = appearance;
            Main = new MainViewModel(profile, appearance, workspace, coordinator);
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

// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Aquavelle contributors.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Presentation.Companion;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Onboarding;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;
using Microsoft.Extensions.Logging.Abstractions;
#if !INNVT_FRAMEWORK_OPENSOURCE
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Abstractions.Onboarding;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Controls.Onboarding;
using Innvt.Framework.Core.Onboarding;
#else
using Innvt.Framework.Contracts.Onboarding;
#endif

namespace Aquavelle.UI.Tests.Presentation;

public sealed class Wave34_CalmStartupRecoveryTests : IDisposable
{
    private readonly string _rootDir = Path.Combine(
        Path.GetTempPath(),
        "Aquavelle-wave34-ui-" + Guid.NewGuid().ToString("N"));

    public Wave34_CalmStartupRecoveryTests()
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
    public async Task StartupRecovery_EnforcesSingleSurfaceExclusivity_CenteredLayout_CalmCopy_And_CollapsedTechnicalDetails()
    {
        var viewports = new[]
        {
            (Width: 1280d, Height: 800d, Theme: ThemeVariant.Light),
            (Width: 390d, Height: 844d, Theme: ThemeVariant.Dark),
        };

        for (var i = 0; i < viewports.Length; i++)
        {
            var (width, height, theme) = viewports[i];
            var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, $"w34-surface-{i}");
            var coordinator = new AquavelleOnboardingCoordinator(identity);
            coordinator.CompleteOnboarding(InnvtBackupProvider.LocalOnly, null, InnvtBackupCadence.Daily);

            var init = new ScriptedDatabaseInitialization();
            init.EnqueueFailure(new LocalStorageException("macOS Keychain declined key access (-25293). Password=super-secret-value"));

            using var host = await CreateHostAsync(Path.Combine(_rootDir, $"host-{i}"), coordinator, init, width, height, theme);
            await host.Main.InitializeAsync();
            host.Window.Show();
            Settle(host.Window);

            Assert.True(host.Main.ShowStartupRecovery);
            Assert.Equal(InnvtStartupStage.StartupRecovery, host.Main.ActiveStartupStage);
            Assert.Equal(InnvtStartupRecoveryReason.KeychainDenied, host.Main.StartupRecoveryReason);
            Assert.False(host.Main.IsWorkspaceShellVisible);

            var gateHost = Assert.Single(host.Window.GetVisualDescendants().OfType<InnvtStartupGateOverlayHost>());
            var recoveryLayer = FindByName<ContentControl>(gateHost, "PART_StartupRecoveryLayer");
            var workspaceLayer = FindByName<ContentControl>(gateHost, "PART_WorkspaceLayer");
            var onboardingLayer = FindByName<ContentControl>(gateHost, "PART_OnboardingLayer");
            var whatsNewLayer = FindByName<ContentControl>(gateHost, "PART_WhatsNewLayer");
            Assert.True(recoveryLayer.IsVisible);
            Assert.True(recoveryLayer.IsEnabled);
            Assert.False(workspaceLayer.IsVisible);
            Assert.False(workspaceLayer.IsEnabled);
            Assert.False(onboardingLayer.IsVisible);
            Assert.False(whatsNewLayer.IsVisible);

            var recoveryHost = Assert.Single(host.Window.GetVisualDescendants().OfType<InnvtStartupRecoveryHost>());
            var surface = Assert.Single(recoveryHost.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.GlassSurface>(),
                g => g.Name == "PART_RecoverySurface");
            var logoHost = FindByName<ContentControl>(recoveryHost, "PART_RecoveryLogoHost");
            Assert.True(logoHost.IsVisible);
            Assert.IsType<CompanionView>(logoHost.Content);
            Assert.True(surface.Bounds.Width <= 581.0);

            if (width >= 1000)
            {
                var pos = surface.TranslatePoint(new Point(0, 0), recoveryHost);
                Assert.NotNull(pos);
                var center = pos!.Value.X + (surface.Bounds.Width / 2.0);
                Assert.InRange(Math.Abs(center - (width / 2.0)), 0, 4.0);
            }

            // Verify zero technical jargon in visible copy across all recovery reasons.
            foreach (var reason in Enum.GetValues<InnvtStartupRecoveryReason>())
            {
                recoveryHost.Reason = reason;
                Settle(host.Window);
                var title = FindByName<TextBlock>(recoveryHost, "PART_ErrorTitle").Text ?? string.Empty;
                var summary = FindByName<TextBlock>(recoveryHost, "PART_ErrorSummary").Text ?? string.Empty;
                foreach (var forbidden in new[] { "keychain", "sqlcipher", "sqlite", "vault" })
                {
                    Assert.DoesNotContain(forbidden, title, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain(forbidden, summary, StringComparison.OrdinalIgnoreCase);
                }
            }

            // Restore initial reason and verify collapsed technical details with secret redaction.
            AquavelleOnboardingOverlayFactory.UpdateStartupRecoveryHost(recoveryHost, host.Main);
            Settle(host.Window);

            var techToggle = FindByName<ToggleButton>(recoveryHost, "PART_TechnicalDetailsToggle");
            var techBody = FindByName<Border>(recoveryHost, "PART_TechnicalDetailsBody");
            var techText = FindByName<TextBlock>(recoveryHost, "PART_DetailDiagnostics");
            Assert.False(recoveryHost.IsTechnicalDetailsExpanded);
            Assert.False(techBody.IsVisible);
            Assert.DoesNotContain("super-secret-value", techText.Text ?? string.Empty, StringComparison.Ordinal);

            techToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(host.Window);
            Assert.True(recoveryHost.IsTechnicalDetailsExpanded);
            Assert.True(techBody.IsVisible);

            techToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(host.Window);
            Assert.False(recoveryHost.IsTechnicalDetailsExpanded);
            Assert.False(techBody.IsVisible);

            AssertNoHorizontalOverflow(recoveryHost, width);
        }
    }

    [AvaloniaFact]
    public async Task StartupRecovery_ArchiveAndStartFresh_ArchivesExistingFiles_ResetsOnboarding_And_EntersFirstRun()
    {
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w34-archive-reset");
        Directory.CreateDirectory(identity.DataDirectory);
        await File.WriteAllTextAsync(identity.DatabasePath, "corrupted-db-payload");
        await File.WriteAllTextAsync(identity.DatabasePath + "-wal", "wal-payload");

        var coordinator = new AquavelleOnboardingCoordinator(identity);
        coordinator.CompleteOnboarding(InnvtBackupProvider.LocalOnly, null, InnvtBackupCadence.Daily);
        var statePath = new InnvtOnboardingStateStore(identity.DataDirectory).StateFilePath!;
        Assert.True(File.Exists(statePath));

        var init = new ScriptedDatabaseInitialization();
        init.EnqueueFailure(new LocalStorageException("The profile database is corrupted or has an unsupported layout."));
        init.EnqueueSuccess();

        using var host = await CreateHostAsync(Path.Combine(_rootDir, "host-archive"), coordinator, init, 1280, 800, ThemeVariant.Dark);
        await host.Main.InitializeAsync();
        host.Window.Show();
        Settle(host.Window);

        Assert.True(host.Main.ShowStartupRecovery);
        Assert.Equal(InnvtStartupRecoveryReason.ProfileCorruptOrLocked, host.Main.StartupRecoveryReason);

        var recoveryHost = Assert.Single(host.Window.GetVisualDescendants().OfType<InnvtStartupRecoveryHost>());
        var confirmBanner = FindByName<Border>(recoveryHost, "PART_ArchiveConfirmBanner");
        Assert.False(confirmBanner.IsVisible);

        FindByName<Button>(recoveryHost, "PART_ArchiveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(host.Window);
        Assert.True(confirmBanner.IsVisible);
        Assert.Contains("NOT be deleted", FindByName<TextBlock>(recoveryHost, "PART_ArchiveConfirmText").Text ?? string.Empty, StringComparison.Ordinal);

        FindByName<Button>(recoveryHost, "PART_ConfirmArchiveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => !host.Main.ShowStartupRecovery && !host.Main.IsStartupRecoveryBusy, host.Window);

        // Original files moved intact into recovery-archives/workspace-*, not deleted.
        var archiveRoot = AquavelleStartupRecovery.GetArchiveDestinationPreview(identity);
        var archiveBundles = Directory.GetDirectories(archiveRoot, "workspace-*");
        var bundle = Assert.Single(archiveBundles);
        Assert.True(File.Exists(Path.Combine(bundle, "aquavelle.db")));
        Assert.True(File.Exists(Path.Combine(bundle, "aquavelle.db-wal")));
        Assert.True(File.Exists(Path.Combine(bundle, "onboarding-state.v1.json")));
        Assert.Equal("corrupted-db-payload", await File.ReadAllTextAsync(Path.Combine(bundle, "aquavelle.db")));

        Assert.False(File.Exists(statePath));
        Assert.False(coordinator.CurrentState.OnboardingCompleted);
        Assert.False(host.Main.ShowStartupRecovery);
        Assert.True(host.Main.ShowOnboarding);
        Assert.Equal(InnvtStartupStage.FirstTimeOnboarding, host.Main.ActiveStartupStage);
        Assert.False(host.Main.IsWorkspaceShellVisible);
        Assert.True(host.Main.Profile.IsReady);
    }

    [AvaloniaFact]
    public async Task StartupRecovery_QuitRemainsNonBlocking_And_LegacyTermsTriggerFirstRunOnboarding()
    {
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w34-quit-and-legacy");
        Directory.CreateDirectory(identity.DataDirectory);
        var store = new InnvtOnboardingStateStore(identity.DataDirectory);
        await File.WriteAllTextAsync(
            store.StateFilePath!,
            "{\"schemaVersion\":1,\"onboardingCompleted\":true,\"termsAcceptedVersion\":\"legacy-2026\",\"lastSeenAppVersion\":\"0.4.4\",\"backupProvider\":0,\"backupCadence\":0}");

        var coordinator = new AquavelleOnboardingCoordinator(identity);
        Assert.Equal(InnvtStartupRouteDecision.FirstTimeOnboarding, coordinator.EvaluateStartupRoute(hasReleaseHighlights: true));
        Assert.Contains("Pending review", coordinator.TermsAcceptanceSummary, StringComparison.Ordinal);

        var init = new ScriptedDatabaseInitialization();
        init.EnqueueFailure(new LocalStorageException("Encrypted local storage requires a persistent device key provider."));

        using var host = await CreateHostAsync(Path.Combine(_rootDir, "host-quit"), coordinator, init, 1280, 800, ThemeVariant.Dark);
        var quitInvoked = 0;
        host.Main.AttachQuitHandler(() => quitInvoked++);

        await host.Main.InitializeAsync();
        host.Window.Show();
        Settle(host.Window);

        Assert.True(host.Main.ShowStartupRecovery);
        Assert.Equal(InnvtStartupRecoveryReason.KeychainUnavailable, host.Main.StartupRecoveryReason);
        Assert.True(host.Main.TryResolveDeparture());

        var recoveryHost = Assert.Single(host.Window.GetVisualDescendants().OfType<InnvtStartupRecoveryHost>());
        var quitBtn = FindByName<Button>(recoveryHost, "PART_QuitButton");
        Assert.True(quitBtn.IsEnabled);
        quitBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(host.Window);
        Assert.Equal(1, quitInvoked);
    }
#else
    [AvaloniaFact]
    public async Task OpenSource_StartupRecovery_ArchiveAndStartFresh_ResetForFreshStart_And_LegacyTerms_WorkCleanly()
    {
        foreach (var reason in Enum.GetValues<AquavelleStartupRecoveryReason>())
        {
            var (title, summary) = AquavelleStartupRecovery.ResolvePlainEnglishCopy("Aquavelle", reason);
            foreach (var forbidden in new[] { "keychain", "sqlcipher", "sqlite", "vault" })
            {
                Assert.DoesNotContain(forbidden, title, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(forbidden, summary, StringComparison.OrdinalIgnoreCase);
            }
        }

        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w34-oss");
        Directory.CreateDirectory(identity.DataDirectory);
        var storePath = Path.Combine(identity.DataDirectory, "onboarding-state.v1.json");
        await File.WriteAllTextAsync(
            storePath,
            "{\"hasCompletedOnboarding\":true,\"acceptedTermsVersion\":\"legacy-2026\",\"lastSeenAppVersion\":\"0.4.4\",\"selectedBackupProvider\":0,\"backupCadence\":0}",
            TestContext.Current.CancellationToken);

        var legacyCoordinator = new AquavelleOnboardingCoordinator(identity);
        Assert.Equal(InnvtContractStartupRoute.FirstTimeOnboarding, legacyCoordinator.EvaluateStartupRoute(hasReleaseHighlights: true));
        Assert.Contains("Pending review", legacyCoordinator.TermsAcceptanceSummary, StringComparison.Ordinal);

        await File.WriteAllTextAsync(
            identity.DatabasePath,
            "oss-corrupt-db",
            TestContext.Current.CancellationToken);
        legacyCoordinator.CompleteOnboarding(InnvtContractBackupProvider.LocalOnly, null, InnvtContractBackupCadence.Daily);
        Assert.Equal(InnvtContractStartupRoute.WorkspaceReady, legacyCoordinator.EvaluateStartupRoute(hasReleaseHighlights: true));

        var init = new ScriptedDatabaseInitialization();
        init.EnqueueFailure(new LocalStorageException("The profile database is corrupted or has an unsupported layout."));
        init.EnqueueSuccess();

        using var host = await CreateHostAsync(Path.Combine(_rootDir, "host-oss"), legacyCoordinator, init, 1280, 800, ThemeVariant.Dark);
        var quitInvoked = 0;
        host.Main.AttachQuitHandler(() => quitInvoked++);
        await host.Main.InitializeAsync();
        host.Window.Show();
        Settle(host.Window);

        Assert.True(host.Main.ShowStartupRecovery);
        Assert.Equal(AquavelleStartupStage.StartupRecovery, host.Main.ActiveStartupStage);
        Assert.False(host.Main.IsWorkspaceShellVisible);

        var techToggle = FindByName<ToggleButton>(host.Window, "PART_TechnicalDetailsToggle");
        var techBody = FindByName<Border>(host.Window, "PART_TechnicalDetailsBody");
        Assert.False(techBody.IsVisible);
        techToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(host.Window);
        Assert.True(techBody.IsVisible);

        var quitBtn = FindByName<Button>(host.Window, "PART_QuitButton");
        Assert.True(quitBtn.IsEnabled);
        quitBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, quitInvoked);

        FindByName<Button>(host.Window, "PART_ArchiveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(host.Window);
        Assert.True(FindByName<Border>(host.Window, "PART_ArchiveConfirmBanner").IsVisible);

        FindByName<Button>(host.Window, "PART_ConfirmArchiveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => !host.Main.ShowStartupRecovery && !host.Main.IsStartupRecoveryBusy, host.Window);

        Assert.False(legacyCoordinator.CurrentState.HasCompletedOnboarding);
        Assert.True(host.Main.ShowOnboarding);
        Assert.Equal(AquavelleStartupStage.FirstTimeOnboarding, host.Main.ActiveStartupStage);
        Assert.Single(Directory.GetDirectories(AquavelleStartupRecovery.GetArchiveDestinationPreview(identity), "workspace-*"));
    }
#endif

    private static async Task<Wave34TestHost> CreateHostAsync(
        string directory,
        AquavelleOnboardingCoordinator coordinator,
        ScriptedDatabaseInitialization initialization,
        double width,
        double height,
        ThemeVariant theme)
    {
        Directory.CreateDirectory(directory);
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
            new TestAppInfo(coordinator.StorageIdentity.DatabasePath),
            initialization,
            new NoopProfiles(),
            new NoopAccessibility(),
            NullLogger<LocalProfileViewModel>.Instance);
        var appearance = new AppearanceViewModel(new NoopPreferences(), new ManualVisualEnvironment());
        await appearance.InitializeAsync();
        return new Wave34TestHost(workspace, profile, appearance, coordinator, width, height, theme);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, Window window)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            Settle(window);
            if (condition())
            {
                return;
            }

            await Task.Delay(20);
        }

        Settle(window);
        Assert.True(condition(), "Timed out waiting for startup recovery state transition.");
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

    private static void AssertNoHorizontalOverflow(Control root, double viewportWidth)
    {
        foreach (var descendant in root.GetVisualDescendants())
        {
            if (descendant is not Control ctrl || !ctrl.IsVisible || ctrl.Bounds.Width <= 0)
            {
                continue;
            }

            var topLeft = ctrl.TranslatePoint(new Point(0, 0), root);
            var topRight = ctrl.TranslatePoint(new Point(ctrl.Bounds.Width, 0), root);
            if (topLeft is { } pt && topRight is { } pr)
            {
                var minX = Math.Min(pt.X, pr.X);
                var maxX = Math.Max(pt.X, pr.X);
                Assert.True(
                    minX >= -1.0 && maxX <= viewportWidth + 1.0,
                    $"Control '{ctrl.Name ?? ctrl.GetType().Name}' overflowed viewport {viewportWidth}: left={minX:F1}, right={maxX:F1}");
            }
        }
    }

    private sealed class Wave34TestHost : IDisposable
    {
        public MainViewModel Main { get; }
        public Window Window { get; }

        public Wave34TestHost(
            PlatformWorkspace workspace,
            LocalProfileViewModel profile,
            AppearanceViewModel appearance,
            AquavelleOnboardingCoordinator coordinator,
            double width,
            double height,
            ThemeVariant theme)
        {
            Main = new MainViewModel(profile, appearance, workspace, coordinator);
            Window = new Window
            {
                Width = width,
                Height = height,
                RequestedThemeVariant = theme,
                Content = new MainView(Main),
            };
        }

        public void Dispose()
        {
            Window.Close();
            Main.Dispose();
        }
    }

    private sealed class ScriptedDatabaseInitialization : IDatabaseInitializationService
    {
        private readonly Queue<Func<Task>> _script = new();
        public void EnqueueFailure(Exception error) => _script.Enqueue(() => Task.FromException(error));
        public void EnqueueSuccess() => _script.Enqueue(() => Task.CompletedTask);

        public Task InitializeAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return _script.Count > 0 ? _script.Dequeue()() : Task.CompletedTask;
        }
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

    private sealed class NoopPreferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopProfiles : ILocalProfileService
    {
        private readonly AppProfileDto _profile = new(Guid.NewGuid(), "Local Keeper", Currency.INR, DateTime.UtcNow);
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(_profile);
        public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default) => Task.FromResult(_profile);
    }
}

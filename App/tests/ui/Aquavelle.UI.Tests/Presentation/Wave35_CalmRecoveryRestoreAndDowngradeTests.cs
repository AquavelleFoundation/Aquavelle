// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Aquavelle contributors.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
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
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Onboarding;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Views;
using Avalonia;
using Avalonia.Controls;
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
#else
using Innvt.Framework.Contracts.Onboarding;
#endif

namespace Aquavelle.UI.Tests.Presentation;

public sealed class Wave35_CalmRecoveryRestoreAndDowngradeTests : IDisposable
{
    private readonly string _rootDir = Path.Combine(
        Path.GetTempPath(),
        "Aquavelle-wave35-ui-" + Guid.NewGuid().ToString("N"));

    public Wave35_CalmRecoveryRestoreAndDowngradeTests()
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
    public async Task RestoreFromBackup_ShowsBanner_PromotesRestorePrimary_HasNoArchiveButton_And_RecoversWorkspace()
    {
        var ct = TestContext.Current.CancellationToken;
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w35-restore-flow");
        Directory.CreateDirectory(identity.DataDirectory);

        var coordinator = new AquavelleOnboardingCoordinator(identity);
        coordinator.CompleteOnboarding(InnvtBackupProvider.LocalOnly, null, InnvtBackupCadence.Daily);

        // Seed a verified pre-update snapshot on disk so RestoreFromBackup activates naturally.
        var snapshotDir = Path.Combine(identity.DataDirectory, "migration-snapshots");
        Directory.CreateDirectory(snapshotDir);
        var restoredBytes = "clean-snapshot-sqlite-payload"u8.ToArray();
        var sha = Convert.ToHexStringLower(SHA384.HashData(restoredBytes));
        var snapName = "aquavelle.db.pre-v3.20270101-130000000Z.bak";
        await File.WriteAllBytesAsync(Path.Combine(snapshotDir, snapName), restoredBytes, ct);
        await File.WriteAllTextAsync(
            Path.Combine(snapshotDir, "aquavelle.db.pre-v3.20270101-130000000Z.sha384.json"),
            JsonSerializer.Serialize(new
            {
                snapshotFileName = snapName,
                plaintextSha384 = sha,
                encrypted = false,
                createdUtc = "2027-01-01T13:00:00Z",
            }),
            ct);
        await File.WriteAllTextAsync(identity.DatabasePath, "corrupted-db", ct);
        await File.WriteAllTextAsync(identity.DatabasePath + "-wal", "stale-wal", ct);

        var init = new ScriptedDatabaseInitialization();
        init.EnqueueFailure(new LocalStorageException("The profile database is corrupted or has an unsupported layout."));
        init.EnqueueSuccess();

        using var host = await CreateHostAsync(Path.Combine(_rootDir, "host-restore"), coordinator, init, 1280, 800, ThemeVariant.Light);
        await host.Main.InitializeAsync();
        host.Window.Show();
        Settle(host.Window);

        Assert.True(host.Main.ShowStartupRecovery);
        Assert.True(host.Main.CanRestoreFromBackup);
        Assert.Equal(InnvtStartupRecoveryReason.ProfileCorruptOrLocked, host.Main.StartupRecoveryReason);

        var recoveryHost = Assert.Single(host.Window.GetVisualDescendants().OfType<InnvtStartupRecoveryHost>());
        var backupBanner = FindByName<Border>(recoveryHost, "PART_BackupSummaryBanner");
        var restoreBtn = FindByName<Button>(recoveryHost, "PART_RestoreBackupButton");
        var retryBtn = FindByName<Button>(recoveryHost, "PART_RetryButton");

        Assert.True(backupBanner.IsVisible);
        Assert.Contains("Latest encrypted backup:", FindByName<TextBlock>(recoveryHost, "PART_BackupSummaryText").Text ?? string.Empty, StringComparison.Ordinal);
        Assert.True(restoreBtn.IsVisible);
        Assert.Contains("primary", restoreBtn.Classes);
        Assert.Contains("secondary", retryBtn.Classes);
        Assert.Null(FindOptionalByName<Button>(recoveryHost, "PART_ArchiveButton"));
        Assert.Null(FindOptionalByName<Border>(recoveryHost, "PART_ArchiveConfirmBanner"));

        restoreBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => !host.Main.ShowStartupRecovery && !host.Main.IsStartupRecoveryBusy, host.Window);

        Assert.True(host.Main.Profile.IsReady);
        Assert.True(host.Main.IsWorkspaceShellVisible);
        Assert.Equal(restoredBytes, await File.ReadAllBytesAsync(identity.DatabasePath, ct));
        Assert.False(File.Exists(identity.DatabasePath + "-wal"));
        Assert.False(Directory.Exists(Path.Combine(identity.DataDirectory, "recovery-archives")));
    }

    [AvaloniaFact]
    public async Task DowngradeRequired_And_MigrationFailedRestored_RenderCalmCopy_HideRetryOnDowngrade_And_KeepQuitResponsive()
    {
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w35-downgrade");
        var coordinator = new AquavelleOnboardingCoordinator(identity);
        coordinator.CompleteOnboarding(InnvtBackupProvider.LocalOnly, null, InnvtBackupCadence.Daily);

        var init = new ScriptedDatabaseInitialization();
        init.EnqueueFailure(new LocalStorageException("Your local data was saved by a newer version of Aquavelle. Update the app to open it."));
        init.EnqueueFailure(new LocalStorageException("Database update paused and automatically restored your pre-update snapshot with zero data loss."));

        using var host = await CreateHostAsync(Path.Combine(_rootDir, "host-downgrade"), coordinator, init, 1280, 800, ThemeVariant.Dark);
        var quitCount = 0;
        host.Main.AttachQuitHandler(() => quitCount++);
        await host.Main.InitializeAsync();
        host.Window.Show();
        Settle(host.Window);

        Assert.True(host.Main.ShowStartupRecovery);
        Assert.Equal(InnvtStartupRecoveryReason.DowngradeRequired, host.Main.StartupRecoveryReason);
        Assert.False(host.Main.CanRetryStartupRecovery);

        var recoveryHost = Assert.Single(host.Window.GetVisualDescendants().OfType<InnvtStartupRecoveryHost>());
        var retryBtn = FindByName<Button>(recoveryHost, "PART_RetryButton");
        var quitBtn = FindByName<Button>(recoveryHost, "PART_QuitButton");
        Assert.False(retryBtn.IsVisible);
        Assert.True(quitBtn.IsEnabled);

        var downgradeTitle = FindByName<TextBlock>(recoveryHost, "PART_ErrorTitle").Text ?? string.Empty;
        var downgradeSummary = FindByName<TextBlock>(recoveryHost, "PART_ErrorSummary").Text ?? string.Empty;
        Assert.Contains("Update Aquavelle", downgradeTitle, StringComparison.Ordinal);
        AssertCalmCopy(downgradeTitle, downgradeSummary);

        quitBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(host.Window);
        Assert.Equal(1, quitCount);

        // Transition to MigrationFailedRestored on second initialization failure.
        await host.Main.RetryStartupRecoveryCommand.ExecuteAsync(null);
        Settle(host.Window);

        Assert.Equal(InnvtStartupRecoveryReason.MigrationFailedRestored, host.Main.StartupRecoveryReason);
        Assert.True(host.Main.CanRetryStartupRecovery);
        Assert.True(FindByName<Button>(recoveryHost, "PART_RetryButton").IsVisible);
        var restoredTitle = FindByName<TextBlock>(recoveryHost, "PART_ErrorTitle").Text ?? string.Empty;
        var restoredSummary = FindByName<TextBlock>(recoveryHost, "PART_ErrorSummary").Text ?? string.Empty;
        Assert.Contains("Update paused", restoredTitle, StringComparison.Ordinal);
        AssertCalmCopy(restoredTitle, restoredSummary);
    }
#else
    [AvaloniaFact]
    public async Task OpenSource_Wave35_RestoreFromBackup_DowngradeProtection_And_CalmHierarchy_WorkCleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var reason in Enum.GetValues<AquavelleStartupRecoveryReason>())
        {
            var (title, summary) = AquavelleStartupRecovery.ResolvePlainEnglishCopy("Aquavelle", reason);
            AssertCalmCopy(title, summary);
        }

        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w35-oss");
        Directory.CreateDirectory(identity.DataDirectory);
        var coordinator = new AquavelleOnboardingCoordinator(identity);
        coordinator.CompleteOnboarding(InnvtContractBackupProvider.LocalOnly, null, InnvtContractBackupCadence.Daily);

        var snapshotDir = Path.Combine(identity.DataDirectory, "migration-snapshots");
        Directory.CreateDirectory(snapshotDir);
        var restoredBytes = "oss-clean-snapshot"u8.ToArray();
        var sha = Convert.ToHexStringLower(SHA384.HashData(restoredBytes));
        var snapName = "aquavelle.db.pre-v3.20270101-131000000Z.bak";
        await File.WriteAllBytesAsync(Path.Combine(snapshotDir, snapName), restoredBytes, ct);
        await File.WriteAllTextAsync(
            Path.Combine(snapshotDir, "aquavelle.db.pre-v3.20270101-131000000Z.sha384.json"),
            JsonSerializer.Serialize(new
            {
                snapshotFileName = snapName,
                plaintextSha384 = sha,
                encrypted = false,
                createdUtc = "2027-01-01T13:10:00Z",
            }),
            ct);
        await File.WriteAllTextAsync(identity.DatabasePath, "oss-corrupt-db", ct);

        var init = new ScriptedDatabaseInitialization();
        init.EnqueueFailure(new LocalStorageException("Your local data was saved by a newer version of Aquavelle. Update the app to open it."));
        init.EnqueueSuccess();

        using var host = await CreateHostAsync(Path.Combine(_rootDir, "host-oss"), coordinator, init, 1280, 800, ThemeVariant.Light);
        await host.Main.InitializeAsync();
        host.Window.Show();
        Settle(host.Window);

        Assert.Equal(AquavelleStartupRecoveryReason.DowngradeRequired, host.Main.StartupRecoveryReason);
        Assert.False(host.Main.CanRetryStartupRecovery);
        Assert.True(host.Main.CanRestoreFromBackup);

        var retryBtn = FindByName<Button>(host.Window, "PART_RetryButton");
        var restoreBtn = FindByName<Button>(host.Window, "PART_RestoreBackupButton");
        var banner = FindByName<Border>(host.Window, "PART_BackupSummaryBanner");

        Assert.False(retryBtn.IsVisible);
        Assert.True(banner.IsVisible);
        Assert.True(restoreBtn.IsVisible);
        Assert.Contains("primary", restoreBtn.Classes);
        Assert.Null(FindOptionalByName<Button>(host.Window, "PART_ArchiveButton"));
        Assert.Null(FindOptionalByName<Border>(host.Window, "PART_ArchiveConfirmBanner"));

        restoreBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => !host.Main.ShowStartupRecovery && !host.Main.IsStartupRecoveryBusy, host.Window);

        Assert.True(host.Main.Profile.IsReady);
        Assert.True(host.Main.IsWorkspaceShellVisible);
        Assert.Equal(restoredBytes, await File.ReadAllBytesAsync(identity.DatabasePath, ct));
        Assert.False(Directory.Exists(Path.Combine(identity.DataDirectory, "recovery-archives")));
    }
#endif

    private static void AssertCalmCopy(string title, string summary)
    {
        foreach (var forbidden in new[] { "keychain", "sqlcipher", "sqlite", "vault", "archive", "start fresh" })
        {
            Assert.DoesNotContain(forbidden, title, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(forbidden, summary, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static async Task<Wave35TestHost> CreateHostAsync(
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
        return new Wave35TestHost(workspace, profile, appearance, coordinator, width, height, theme);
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
        Assert.True(condition(), "Timed out waiting for Wave 35 startup recovery state transition.");
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static T FindByName<T>(Control root, string name) where T : Control =>
        FindOptionalByName<T>(root, name)
        ?? throw new InvalidOperationException($"Unable to find control '{name}' of type {typeof(T).Name}.");

    private static T? FindOptionalByName<T>(Control root, string name) where T : Control
    {
        foreach (var candidate in root.GetVisualDescendants())
        {
            if (candidate is T match && string.Equals(match.Name, name, StringComparison.Ordinal))
            {
                return match;
            }
        }

        return null;
    }

    private sealed class Wave35TestHost : IDisposable
    {
        public MainViewModel Main { get; }
        public Window Window { get; }

        public Wave35TestHost(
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

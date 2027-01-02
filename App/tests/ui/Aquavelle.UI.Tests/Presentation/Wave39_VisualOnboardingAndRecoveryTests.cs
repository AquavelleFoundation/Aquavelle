// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Aquavelle contributors.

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
using Microsoft.Extensions.Logging.Abstractions;
#if !INNVT_FRAMEWORK_OPENSOURCE
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Abstractions.Onboarding;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Core.Onboarding;
#else
using Innvt.Framework.Contracts.Onboarding;
#endif

namespace Aquavelle.UI.Tests.Presentation;

public sealed class Wave39_VisualOnboardingAndRecoveryTests : IDisposable
{
    private readonly string _rootDir = Path.Combine(
        Path.GetTempPath(),
        $"aquavelle-w39-ui-{Guid.NewGuid():N}");

    public Wave39_VisualOnboardingAndRecoveryTests()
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

    private static int CountTokens(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? 0
            : text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    private static void AssertPrunedCopy(string title, string caption, int maxTitleWords = 4, int maxCaptionWords = 8)
    {
        Assert.InRange(CountTokens(title), 1, maxTitleWords);
        Assert.InRange(CountTokens(caption), 1, maxCaptionWords);
    }

#if !INNVT_FRAMEWORK_OPENSOURCE
    [AvaloniaFact]
    public async Task Wave39_Onboarding_AnimatedHeroHalos_FrostedMedallions_PrunedCopy_And_SingleCtaDiscipline()
    {
        foreach (var item in AquavelleOnboardingContent.StoryItems)
        {
            AssertPrunedCopy(item.Title, item.Subtitle);
        }

        foreach (var item in AquavelleOnboardingContent.TermsHighlights)
        {
            AssertPrunedCopy(item.Title, item.Summary);
        }

        foreach (var item in AquavelleOnboardingContent.CurrentRelease.Highlights)
        {
            AssertPrunedCopy(item.Headline, item.UserBenefit);
        }

        Assert.InRange(CountTokens(AquavelleOnboardingContent.WelcomeHeadline), 1, 5);
        Assert.InRange(CountTokens(AquavelleOnboardingContent.WelcomeSubtitle), 1, 8);
        Assert.InRange(CountTokens(AquavelleOnboardingContent.TermsSummary), 1, 8);

        foreach (var viewport in new[]
                 {
                     (Width: 1280d, Height: 800d, Theme: ThemeVariant.Light, Label: "light"),
                     (Width: 1280d, Height: 800d, Theme: ThemeVariant.Dark, Label: "dark"),
                     (Width: 390d, Height: 844d, Theme: ThemeVariant.Dark, Label: "compact"),
                 })
        {
            var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, $"w39-{viewport.Label}");
            var coordinator = new AquavelleOnboardingCoordinator(
                identity,
                new StubPqcWorkspaceArchiveService(),
                localFallbackRoot: Path.Combine(_rootDir, $"fallback-{viewport.Label}"));
            var init = new ScriptedDatabaseInitialization();
            init.EnqueueSuccess();

            using var host = await CreateHostAsync(
                Path.Combine(_rootDir, $"host-{viewport.Label}"),
                coordinator,
                init,
                viewport.Width,
                viewport.Height,
                viewport.Theme);
            await host.Main.InitializeAsync();
            host.Window.Show();
            Settle(host.Window);

            Assert.True(host.Main.ShowOnboarding);
            var flowHost = Assert.Single(host.Window.GetVisualDescendants().OfType<InnvtOnboardingFlowHost>());
            Assert.Equal(InnvtOnboardingStep.Welcome, flowHost.CurrentStep);

            // Animated breathing hero rings around CompanionView emblem + >= 40px story medallions
            var centerpiece = FindByName<Grid>(flowHost, "PART_HeroCenterpiece");
            var outerHalo = FindByName<Border>(flowHost, "PART_HeroHaloOuter");
            var innerHalo = FindByName<Border>(flowHost, "PART_HeroHaloInner");
            Assert.True(centerpiece.Bounds.Width >= 88d);
            Assert.True(outerHalo.Bounds.Width >= 88d);
            Assert.True(innerHalo.Bounds.Width >= 72d);
            Assert.IsType<CompanionView>(flowHost.LogoContent);

            for (var i = 0; i < 3; i++)
            {
                Assert.True(FindByName<Border>(flowHost, $"PART_StoryCardIcon_{i}").Bounds.Width >= 40d);
            }

            // Live post-Show IsReducedMotion toggle preserves ControlTheme without throwing
            var toggle = FindByName<ToggleButton>(flowHost, "PART_AgreementToggle");
            var initialTheme = toggle.Theme;
            flowHost.IsReducedMotion = true;
            Settle(host.Window);
            Assert.Same(initialTheme, toggle.Theme);
            flowHost.IsReducedMotion = false;
            Settle(host.Window);
            Assert.Same(initialTheme, toggle.Theme);

            // Step 2: concise backup subheading + compact single-line Innvt One pill
            FindByName<Button>(flowHost, "PART_AgreeAndContinueButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(host.Window);
            Assert.Equal(InnvtOnboardingStep.Backup, flowHost.CurrentStep);

            var backupStep = Assert.Single(flowHost.GetVisualDescendants().OfType<InnvtBackupPreferenceStep>());
            var subheading = FindByName<TextBlock>(backupStep, "PART_BackupSubheading");
            Assert.DoesNotContain("Settings", subheading.Text ?? string.Empty, StringComparison.Ordinal);
            var innvtOneCard = FindByName<Border>(backupStep, "PART_InnvtOneComingSoonCard");
            Assert.True(innvtOneCard.IsVisible);
            Assert.True(innvtOneCard.Bounds.Height <= 56d, $"Expected compact Innvt One pill height <= 56, got {innvtOneCard.Bounds.Height:F1}");

            // Step 3: single primary Finish CTA ("Open Aquavelle") + single Back button
            FindByName<Button>(backupStep, "PART_BackupContinueButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(host.Window);
            Assert.Equal(InnvtOnboardingStep.ProductQuickStart, flowHost.CurrentStep);

            var finishBtn = FindByName<Button>(flowHost, "PART_FinishButton");
            var quickBackBtn = FindByName<Button>(flowHost, "PART_QuickStartBackButton");
            Assert.True(finishBtn.IsVisible);
            Assert.Contains("primary", finishBtn.Classes);
            Assert.DoesNotContain("secondary-finish", finishBtn.Classes);
            Assert.True(quickBackBtn.IsVisible);
            Assert.Single(flowHost.GetVisualDescendants().OfType<Button>(), b => b.Name == "PART_QuickStartBackButton" && b.IsVisible);

            // Wave 39 Step 3 hooks work cleanly if a view opts into secondary finish or intercepts Back
            flowHost.IsFinishButtonSecondary = true;
            Settle(host.Window);
            Assert.Contains("secondary-finish", finishBtn.Classes);
            flowHost.IsFinishButtonSecondary = false;
            Settle(host.Window);

            var cancelledBack = false;
            flowHost.QuickStartBackRequested += (_, args) =>
            {
                if (!cancelledBack)
                {
                    cancelledBack = true;
                    args.Cancel = true;
                }
            };
            quickBackBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(host.Window);
            Assert.True(cancelledBack);
            Assert.Equal(InnvtOnboardingStep.ProductQuickStart, flowHost.CurrentStep);
        }
    }

    [AvaloniaFact]
    public async Task Wave39_StartupRecovery_DiagnosticCode_WidenedQuitButton_And_WhatsNewMedallions()
    {
        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w39-recovery-code");
        var coordinator = new AquavelleOnboardingCoordinator(
            identity,
            new StubPqcWorkspaceArchiveService(),
            localFallbackRoot: Path.Combine(_rootDir, "fallback-recovery"));
        coordinator.CompleteOnboarding(InnvtBackupProvider.LocalOnly, null, InnvtBackupCadence.Daily);

        var init = new ScriptedDatabaseInitialization();
        init.EnqueueFailure(new LocalStorageException("Encrypted local storage requires a persistent device key provider."));
        init.EnqueueFailure(new LocalStorageException("The profile database is corrupted or has an unsupported layout."));

        using var host = await CreateHostAsync(
            Path.Combine(_rootDir, "host-recovery"),
            coordinator,
            init,
            1280,
            800,
            ThemeVariant.Dark);
        await host.Main.InitializeAsync();
        host.Window.Show();
        Settle(host.Window);

        Assert.True(host.Main.ShowStartupRecovery);
        Assert.Equal(InnvtStartupRecoveryReason.KeychainUnavailable, host.Main.StartupRecoveryReason);
        Assert.Equal("VAULT_KEY_MISSING", host.Main.StartupRecoveryDiagnosticCode);

        var recoveryHost = Assert.Single(host.Window.GetVisualDescendants().OfType<InnvtStartupRecoveryHost>());
        var quitBtn = FindByName<Button>(recoveryHost, "PART_QuitButton");
        var initialQuitTheme = quitBtn.Theme;
        Assert.True(quitBtn.Bounds.Width >= 96d, $"Expected widened Quit width >= 96, got {quitBtn.Bounds.Width:F1}");
        Assert.True(quitBtn.Bounds.Height >= 40d, $"Expected Quit height >= 40, got {quitBtn.Bounds.Height:F1}");
        Assert.True(quitBtn.Bounds.Width >= quitBtn.Bounds.Height * 1.4d);

        var techToggle = FindByName<ToggleButton>(recoveryHost, "PART_TechnicalDetailsToggle");
        var techBody = FindByName<Border>(recoveryHost, "PART_TechnicalDetailsBody");
        var codeTag = FindByName<StatusTag>(recoveryHost, "PART_DiagnosticCodeTag");
        Assert.False(techBody.IsVisible);

        techToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(host.Window);
        Assert.True(techBody.IsVisible);
        Assert.True(codeTag.IsVisible);
        Assert.Equal("VAULT_KEY_MISSING", codeTag.Text);

        // Live Appearance ReduceMotion update refreshes recovery host without mutating Quit ControlTheme
        host.Appearance.ReduceMotion = true;
        Settle(host.Window);
        Assert.Same(initialQuitTheme, quitBtn.Theme);
        Assert.Contains("reduce-motion", quitBtn.Classes);

        // Second failure updates DiagnosticCode dynamically
        await host.Main.RetryStartupRecoveryCommand.ExecuteAsync(null);
        Settle(host.Window);
        Assert.Equal(InnvtStartupRecoveryReason.ProfileCorruptOrLocked, host.Main.StartupRecoveryReason);
        Assert.Equal("DATABASE_UNREADABLE", host.Main.StartupRecoveryDiagnosticCode);
        Assert.Equal("DATABASE_UNREADABLE", codeTag.Text);

        // Verify What's New dialog renders >= 44px frosted highlight medallions cleanly
        var whatsNew = AquavelleOnboardingOverlayFactory.BuildWhatsNewDialog(host.Appearance, () => { });
        var dialogWindow = new Window { Width = 960, Height = 720, Content = whatsNew };
        try
        {
            dialogWindow.Show();
            Settle(dialogWindow);
            for (var i = 0; i < AquavelleOnboardingContent.CurrentRelease.Highlights.Count; i++)
            {
                Assert.True(FindByName<Border>(whatsNew, $"PART_HighlightIcon_{i}").Bounds.Width >= 44d);
            }
        }
        finally
        {
            dialogWindow.Close();
        }
    }
#else
    [AvaloniaFact]
    public async Task OpenSource_Wave39_PrunedCopy_WidenedQuitButton_And_DiagnosticCodeTag()
    {
        foreach (var item in AquavelleOnboardingContent.StoryItems)
        {
            AssertPrunedCopy(item.Title, item.Subtitle);
        }

        foreach (var item in AquavelleOnboardingContent.TermsHighlights)
        {
            AssertPrunedCopy(item.Title, item.Summary);
        }

        foreach (var item in AquavelleOnboardingContent.CurrentRelease.Highlights)
        {
            AssertPrunedCopy(item.Title, item.Summary);
        }

        Assert.InRange(CountTokens(AquavelleOnboardingContent.WelcomeHeadline), 1, 5);
        Assert.InRange(CountTokens(AquavelleOnboardingContent.WelcomeSubtitle), 1, 8);
        Assert.InRange(CountTokens(AquavelleOnboardingContent.TermsSummary), 1, 8);

        var identity = LocalStorageIdentity.ForDevelopmentAtRoot(_rootDir, "w39-oss-recovery");
        var coordinator = new AquavelleOnboardingCoordinator(
            identity,
            new StubPqcWorkspaceArchiveService(),
            localFallbackRoot: Path.Combine(_rootDir, "oss-fallback"));
        coordinator.CompleteOnboarding(InnvtContractBackupProvider.LocalOnly, null, InnvtContractBackupCadence.Daily);

        var init = new ScriptedDatabaseInitialization();
        init.EnqueueFailure(new LocalStorageException("The profile database is corrupted or has an unsupported layout."));

        using var host = await CreateHostAsync(
            Path.Combine(_rootDir, "host-oss"),
            coordinator,
            init,
            1280,
            800,
            ThemeVariant.Dark);
        await host.Main.InitializeAsync();
        host.Window.Show();
        Settle(host.Window);

        Assert.True(host.Main.ShowStartupRecovery);
        Assert.Equal("DATABASE_UNREADABLE", host.Main.StartupRecoveryDiagnosticCode);

        var quitBtn = FindByName<Button>(host.Window, "PART_QuitButton");
        Assert.True(quitBtn.Bounds.Width >= 96d, $"Expected OpenSource Quit width >= 96, got {quitBtn.Bounds.Width:F1}");
        Assert.True(quitBtn.Bounds.Height >= 40d, $"Expected OpenSource Quit height >= 40, got {quitBtn.Bounds.Height:F1}");

        var techToggle = FindByName<ToggleButton>(host.Window, "PART_TechnicalDetailsToggle");
        var techBody = FindByName<Border>(host.Window, "PART_TechnicalDetailsBody");
        var codeTag = FindByName<Border>(host.Window, "PART_DiagnosticCodeTag");
        var codeText = FindByName<TextBlock>(host.Window, "PART_DiagnosticCodeText");
        Assert.False(techBody.IsVisible);

        techToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(host.Window);
        Assert.True(techBody.IsVisible);
        Assert.True(codeTag.IsVisible);
        Assert.Equal("DATABASE_UNREADABLE", codeText.Text);
    }
#endif

    private static async Task<Wave39UiHost> CreateHostAsync(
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
        return new Wave39UiHost(workspace, profile, appearance, coordinator, width, height, theme);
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

    private sealed class Wave39UiHost : IDisposable
    {
        public AppearanceViewModel Appearance { get; }
        public MainViewModel Main { get; }
        public Window Window { get; }

        public Wave39UiHost(
            PlatformWorkspace workspace,
            LocalProfileViewModel profile,
            AppearanceViewModel appearance,
            AquavelleOnboardingCoordinator coordinator,
            double width,
            double height,
            ThemeVariant theme)
        {
            Appearance = appearance;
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
            WorkspaceCleanup();
        }

        private void WorkspaceCleanup()
        {
            (Main.Workspace as IDisposable)?.Dispose();
        }
    }

    private sealed class ScriptedDatabaseInitialization : IDatabaseInitializationService
    {
        private readonly Queue<Exception?> _outcomes = new();
        public void EnqueueFailure(Exception error) => _outcomes.Enqueue(error);
        public void EnqueueSuccess() => _outcomes.Enqueue(null);

        public Task InitializeAsync(CancellationToken ct = default)
        {
            if (_outcomes.Count > 0 && _outcomes.Dequeue() is { } ex)
            {
                return Task.FromException(ex);
            }

            return Task.CompletedTask;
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
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult(new PresentationPreferences(ReduceMotion: false));
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopProfiles : ILocalProfileService
    {
        private readonly AppProfileDto _profile = new(Guid.NewGuid(), "Local Keeper", Currency.INR, DateTime.UtcNow);
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(_profile);
        public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default) => Task.FromResult(_profile);
    }
}

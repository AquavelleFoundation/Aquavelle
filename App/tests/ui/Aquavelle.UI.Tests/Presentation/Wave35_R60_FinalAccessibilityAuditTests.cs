// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Presentation.Design;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Home;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Welcome;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Platform;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Views;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Abstractions.Presentation;
using Innvt.Framework.Avalonia.Controls;
using Microsoft.Extensions.Logging.Abstractions;
using ProductGlassSurface = Aquavelle.Presentation.Controls.GlassSurface;
using ProductWorkspaceShell = Aquavelle.Presentation.Controls.WorkspaceShell;

namespace Aquavelle.UI.Tests.Presentation;

public sealed class Wave35_R60_FinalAccessibilityAuditTests : IDisposable
{
    private readonly string _directory = Path.Combine(AppContext.BaseDirectory, "wave35-a11y-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task R60_ContrastMatrix_PassesWcagAcrossLightDarkSolidAndHighContrast(bool dark, bool highContrast)
    {
        var dir = Path.Combine(_directory, $"contrast-{dark}-{highContrast}");
        Directory.CreateDirectory(dir);
        var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        var environment = new MutableVisualEnvironment(new VisualEnvironmentSnapshot(
            ReduceMotion: highContrast,
            ReduceTransparency: highContrast,
            HighContrast: highContrast,
            IsActive: true));

        using var host = await CreateHostAsync(dir, environment, fontScale: 1.0, showWelcomeInitially: false);
        try
        {
            host.Main.Appearance.Appearance = dark ? AppearanceMode.Dark : AppearanceMode.Light;
            host.Main.Appearance.Material = highContrast ? MaterialMode.Solid : MaterialMode.Glass;
            host.Window.RequestedThemeVariant = variant;
            host.Window.Width = 1280;
            host.Window.Height = 800;
            host.Window.Show();
            Settle(host.Window);

            Color ReadBrush(string key)
            {
                Assert.True(host.Window.TryFindResource(key, variant, out var raw), $"Missing brush {key}.");
                return Assert.IsAssignableFrom<ISolidColorBrush>(raw).Color;
            }

            var bg = ReadBrush("AquaBackgroundBrush");
            var surface = ReadBrush("AquaSurfaceBrush");
            var raised = ReadBrush("AquaRaisedSurfaceBrush");
            var solidGlass = ReadBrush("AquaSolidGlassBrush");
            var text = ReadBrush("AquaTextBrush");
            var secondary = ReadBrush("AquaSecondaryTextBrush");
            var muted = ReadBrush("AquaMutedTextBrush");
            var accent = ReadBrush("AquaAccentBrush");
            var onAccent = ReadBrush("AquaOnAccentBrush");
            var success = ReadBrush("AquaSuccessBrush");
            var warning = ReadBrush("AquaWarningBrush");
            var error = ReadBrush("AquaErrorBrush");

            foreach (var backdrop in new[] { bg, surface, raised, solidGlass })
            {
                Assert.True(ContrastRatio(text, backdrop) >= 7.0);
                Assert.True(ContrastRatio(secondary, backdrop) >= 4.5);
                Assert.True(ContrastRatio(muted, backdrop) >= 4.5);
                Assert.True(ContrastRatio(success, backdrop) >= 4.5);
                Assert.True(ContrastRatio(warning, backdrop) >= 4.5);
                Assert.True(ContrastRatio(error, backdrop) >= 4.5);
            }
            Assert.True(ContrastRatio(onAccent, accent) >= 4.5);

            var hcPolicy = AquavelleDesignTokenBridge.ResolveHighContrastPolicy(
                dark ? HighContrastBasePolarity.Dark : HighContrastBasePolarity.Light,
                highContrastEnabled: highContrast,
                systemReducedTransparency: highContrast,
                systemReducedMotion: highContrast,
                requestSolidSurface: false,
                requestReducedMotion: false);
            var workspaceShell = host.Window.GetVisualDescendants().OfType<ProductWorkspaceShell>().Single();
            Assert.Equal(highContrast, workspaceShell.Classes.Contains("high-contrast"));
            Assert.Equal(highContrast, workspaceShell.Classes.Contains("reduce-motion"));

            if (highContrast)
            {
                Assert.Equal(2.0, hcPolicy.StandardBorderThickness);
                Assert.Equal(255, hcPolicy.RequiredSurfaceAlpha);
                foreach (var surfaceCtrl in host.Window.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.GlassSurface>().Where(s => s.IsVisible))
                {
                    Assert.Equal(GlassMaterialMode.SolidReducedTransparency, surfaceCtrl.EffectiveMaterialMode);
                }
            }
        }
        finally
        {
            host.Main.SealInteractiveAdmission();
            await host.Main.PrepareShutdownAsync();
        }
    }

    [AvaloniaTheory]
    [InlineData(320, 640, 1.0)]
    [InlineData(390, 844, 1.5)]
    [InlineData(390, 844, 2.0)]
    [InlineData(1280, 800, 1.5)]
    public async Task R60_ReflowDynamicFontScaleAndRtl_PreservesPositiveBoundsAcrossCompactAndWide(double width, double height, double fontScale)
    {
        var dir = Path.Combine(_directory, $"reflow-{width}-{height}-{fontScale}");
        Directory.CreateDirectory(dir);
        var environment = new MutableVisualEnvironment(new VisualEnvironmentSnapshot(IsActive: true));
        using var host = await CreateHostAsync(dir, environment, fontScale, showWelcomeInitially: false);
        try
        {
            host.Window.Width = width;
            host.Window.Height = height;
            host.Window.Show();
            Settle(host.Window);

            Assert.True(host.MainViewControl.Bounds.Width > 0 && double.IsFinite(host.MainViewControl.Bounds.Width));
            Assert.True(host.MainViewControl.Bounds.Height > 0 && double.IsFinite(host.MainViewControl.Bounds.Height));

            var workspaceShell = host.Window.GetVisualDescendants().OfType<ProductWorkspaceShell>().Single();
            var scroller = workspaceShell.FindControl<ScrollViewer>("ContentScroller");
            Assert.NotNull(scroller);
            Assert.Equal(ScrollBarVisibility.Disabled, scroller!.HorizontalScrollBarVisibility);

            foreach (var tb in workspaceShell.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
            {
                Assert.True(double.IsFinite(tb.Bounds.Width) && tb.Bounds.Width > 0, $"Collapsed text width for '{tb.Text}'.");
                Assert.True(double.IsFinite(tb.Bounds.Height) && tb.Bounds.Height > 0, $"Collapsed text height for '{tb.Text}'.");
            }

            var rtlPack = new LocalePack
            {
                Manifest = new()
                {
                    PackId = "wave35-ar-rtl",
                    Target = "app",
                    LanguageTag = "ar",
                    ReferenceCatalogSha256 = host.Workspace.Locale.OriginalCatalogSha256,
                    Publisher = "Wave 35 A11y Audit",
                    Quality = "machine-preview",
                    LicenseSpdx = "MPL-2.0",
                    LicenseText = "MPL-2.0",
                    PluralRules = []
                },
                Messages = new() { ["home"] = "الرئيسية" }
            };
            using (var packStream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(rtlPack, PlatformJsonContext.Default.LocalePack)))
                await host.Workspace.Locale.ImportPackAsync(packStream);
            await host.Workspace.Locale.SaveAsync(new Aquavelle.UI.Localization.LocalePreferences(UiLanguage: "ar", ContentLanguage: "ar"));
            Settle(host.Window);
            Assert.Equal(FlowDirection.RightToLeft, workspaceShell.FlowDirection);
        }
        finally
        {
            host.Workspace.Locale.RemovePack();
            host.Main.SealInteractiveAdmission();
            await host.Main.PrepareShutdownAsync();
        }
    }

    [AvaloniaFact]
    public async Task R60_CompactTouchTargets_Enforce44x44AndSuppressDuplicateAssistantAccessButton()
    {
        var dir = Path.Combine(_directory, "compact-touch");
        Directory.CreateDirectory(dir);
        var environment = new MutableVisualEnvironment(new VisualEnvironmentSnapshot(IsActive: true));
        using var host = await CreateHostAsync(dir, environment, fontScale: 1.0, showWelcomeInitially: true);
        try
        {
            // 1. Welcome compact (390x844): artwork loads as Bitmap, pill & touch buttons >= 44x44.
            host.Window.Width = 390;
            host.Window.Height = 844;
            host.Window.Show();
            Settle(host.Window);

            Assert.True(host.Main.ShowWelcome);
            var welcome = host.Window.GetVisualDescendants().OfType<WelcomeView>().Single();
            Assert.NotNull(host.Main.Welcome?.SceneBitmap);
            var sceneImg = welcome.FindControl<Image>("WelcomeSceneImage");
            Assert.NotNull(sceneImg);
            Assert.NotNull(sceneImg!.Source);
            Assert.False(sceneImg.IsHitTestVisible);
            Assert.False(sceneImg.Focusable);

            var intro = welcome.FindControl<StackPanel>("WelcomeIntro");
            Assert.NotNull(intro);
            Assert.Contains("compact-touch", intro!.Classes);
            Assert.DoesNotContain("welcome-wide", intro.Classes);

            foreach (var name in new[] { "SelectMemberModeAction", "SelectVendorModeAction", "EnterStreamAction" })
            {
                var btn = welcome.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
                Assert.True(btn.IsEffectivelyVisible);
                Assert.True(btn.Bounds.Width >= 44 && btn.Bounds.Height >= 44, $"{name} compact size {btn.Bounds.Width}x{btn.Bounds.Height} < 44x44.");
            }

            // 2. Welcome wide (1280x800): welcome-wide centers eyebrow pill while preserving 32px desktop height.
            host.Window.Width = 1280;
            host.Window.Height = 800;
            Settle(host.Window);
            Assert.Contains("welcome-wide", intro.Classes);
            Assert.DoesNotContain("compact-touch", intro.Classes);
            var pill = welcome.FindControl<Border>("WelcomeEyebrowPill");
            Assert.NotNull(pill);
            Assert.Equal(HorizontalAlignment.Center, pill!.HorizontalAlignment);

            // 3. Enter Stream -> MainView / HomeView on 390x844 compact portrait.
            var enterBtn = welcome.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "EnterStreamAction");
            new ButtonAutomationPeer(enterBtn).Invoke();
            Settle(host.Window);
            Assert.False(host.Main.ShowWelcome);

            host.Window.Width = 390;
            host.Window.Height = 844;
            Settle(host.Window);

            var spatialShell = host.Window.GetVisualDescendants().OfType<InnvtSpatialShell>().Single();
            Assert.True(spatialShell.IsCompactLayout);
            Assert.True(host.Main.IsSpatialCompact);

            var workspaceShell = host.Window.GetVisualDescendants().OfType<ProductWorkspaceShell>().Single();
            Assert.True(workspaceShell.SuppressOuterChrome);
            var shellFrame = workspaceShell.FindControl<AdaptiveShell>("ShellFrame");
            Assert.NotNull(shellFrame);
            Assert.Equal(string.Empty, shellFrame!.AssistantAccessLabel);
            Assert.DoesNotContain(
                shellFrame.GetVisualDescendants().OfType<Button>(),
                b => b.IsEffectivelyVisible && b.Classes.Contains("innvt-shell-access"));

            var topAccountBtn = host.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "TopAccountModeButton");
            Assert.False(topAccountBtn.IsEffectivelyVisible);

            foreach (var name in new[]
            {
                "TopThemeToggleButton",
                "TopShareButton",
                "ReadGuideAction",
                "SaveToAtlasAction",
                "OpenAssistantAction",
                "OpenProfileAction",
                "OpenAppearanceAction",
                "BloomCard",
                "HavenCard",
                "GroveCard"
            })
            {
                var btn = host.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
                Assert.True(btn.IsEffectivelyVisible, $"{name} expected visible.");
                Assert.True(btn.IsEffectivelyEnabled, $"{name} expected enabled.");
                Assert.True(btn.Bounds.Width >= 44 && btn.Bounds.Height >= 44,
                    $"Compact touch target {name} was {btn.Bounds.Width:F1}x{btn.Bounds.Height:F1} (< 44x44).");
            }

            var compactActionsPanel = spatialShell.GetVisualDescendants().OfType<StackPanel>()
                .Single(p => p.Name == "PART_CompactActionsPanel");
            Assert.True(compactActionsPanel.IsEffectivelyVisible);

            foreach (var name in new[] { "PART_CompactAskAvaButton", "PART_CompactSettingsButton" })
            {
                var compactAction = spatialShell.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
                Assert.True(compactAction.IsEffectivelyVisible, $"{name} expected visible in compact mode.");
                Assert.True(compactAction.IsEffectivelyEnabled, $"{name} expected enabled in compact mode.");
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(compactAction)),
                    $"{name} missing accessible name.");
                Assert.True(compactAction.Bounds.Width >= 44 && compactAction.Bounds.Height >= 44,
                    $"Compact spatial header trigger {name} was {compactAction.Bounds.Width:F1}x{compactAction.Bounds.Height:F1} (< 44x44).");
                var rightEdge = compactAction.TranslatePoint(new Point(compactAction.Bounds.Width, compactAction.Bounds.Height), spatialShell);
                Assert.NotNull(rightEdge);
                Assert.True(rightEdge!.Value.X <= 390.5,
                    $"Compact spatial header trigger {name} overflowed 390px topbar (right={rightEdge.Value.X:F1}).");
            }

            // 4. Wave 25B utility active state: compact Ask Ava & Settings clear false Stream active highlight.
            var compactAskAva = spatialShell.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_CompactAskAvaButton");
            new ButtonAutomationPeer(compactAskAva).Invoke();
            Settle(host.Window);
            Assert.True(spatialShell.IsAskAvaActive);
            Assert.False(spatialShell.IsSettingsActive);
            Assert.All(host.Main.SpatialPrimaryNavItems, item => Assert.False(item.IsActive));

            var compactSettings = spatialShell.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_CompactSettingsButton");
            new ButtonAutomationPeer(compactSettings).Invoke();
            Settle(host.Window);
            Assert.True(spatialShell.IsSettingsActive);
            Assert.False(spatialShell.IsAskAvaActive);
            Assert.All(host.Main.SpatialPrimaryNavItems, item => Assert.False(item.IsActive));

            Assert.True(host.Main.Navigate("home"));
            Settle(host.Window);
            Assert.False(spatialShell.IsAskAvaActive);
            Assert.False(spatialShell.IsSettingsActive);
            Assert.True(host.Main.SpatialPrimaryNavItems.Single(item => item.Id == "stream").IsActive);
        }
        finally
        {
            host.Main.SealInteractiveAdmission();
            await host.Main.PrepareShutdownAsync();
        }
    }

    [AvaloniaFact]
    public async Task R60_ReducedMotionAndAssistiveTechnology_ExposeAutomationNamesAndPoliteLiveRegions()
    {
        var dir = Path.Combine(_directory, "at-audit");
        Directory.CreateDirectory(dir);
        var environment = new MutableVisualEnvironment(new VisualEnvironmentSnapshot(ReduceMotion: true, IsActive: true));
        using var host = await CreateHostAsync(dir, environment, fontScale: 1.0, showWelcomeInitially: false);
        try
        {
            host.Window.Width = 1280;
            host.Window.Height = 800;
            host.Window.Show();
            Settle(host.Window);

            var workspaceShell = host.Window.GetVisualDescendants().OfType<ProductWorkspaceShell>().Single();
            Assert.True(host.Main.Appearance.EffectiveReduceMotion);
            Assert.Contains("reduce-motion", workspaceShell.Classes);

            foreach (var moduleId in new[] { "home", "community", "bloom", "market", "haven", "profile", "appearance", "language", "recovery" })
            {
                Assert.True(host.Main.Navigate(moduleId), $"Navigate failed for {moduleId}.");
                Settle(host.Window);

                var activePresenter = workspaceShell.FindControl<ContentControl>("ModuleContent");
                Assert.NotNull(activePresenter);

                foreach (var btn in activePresenter!.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled))
                {
                    var peerName = ControlAutomationPeer.CreatePeerForElement(btn)?.GetName();
                    var explicitName = AutomationProperties.GetName(btn);
                    Assert.False(string.IsNullOrWhiteSpace(peerName) && string.IsNullOrWhiteSpace(explicitName),
                        $"Missing accessible name for button '{btn.Name ?? "<unnamed>"}' in module '{moduleId}'.");
                }

                foreach (var live in activePresenter.GetVisualDescendants().OfType<LiveTextBlock>().Where(l => l.IsEffectivelyVisible))
                {
                    Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(live));
                }
            }
        }
        finally
        {
            host.Main.SealInteractiveAdmission();
            await host.Main.PrepareShutdownAsync();
        }
    }

    private static double ContrastRatio(Color fg, Color bg)
    {
        static double Channel(byte c)
        {
            var v = c / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        static double Luminance(Color color) =>
            0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);

        var l1 = Luminance(fg);
        var l2 = Luminance(bg);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static async Task<AuditHost> CreateHostAsync(
        string directory,
        IVisualEnvironment environment,
        double fontScale,
        bool showWelcomeInitially)
    {
        var init = new ReadyInit();
        init.Complete();
        var locale = new AppLocaleService(Path.Combine(directory, "language.json"));
        var session = new CloudSessionViewModel(new NoopAuth(), Path.Combine(directory, "gateway.json"));
        var files = new NoopFiles();
        var workspace = new PlatformWorkspace(locale, session, new NoopLocal(), files, files, files, new NoopPlayback(),
            new ConnectedDraftStore(new NoopSecure(), Path.Combine(directory, "drafts")));
        var profile = new LocalProfileViewModel(new NoopAppInfo(), init, new NoopProfiles(), new TestAccessibility(fontScale),
            NullLogger<LocalProfileViewModel>.Instance);
        var appearance = new AppearanceViewModel(new NoopPreferences(), environment);

        if (showWelcomeInitially)
        {
            await locale.InitializeAsync();
            await session.InitializeAsync();
            await profile.InitializeCommand.ExecuteAsync(null);
            await appearance.InitializeAsync();
            var welcomeMain = new MainViewModel(profile, appearance, workspace);
            return new AuditHost(welcomeMain, workspace);
        }

        var main = new MainViewModel(profile, appearance, workspace);
        await main.InitializeAsync();
        return new AuditHost(main, workspace);
    }

    private sealed class AuditHost : IDisposable
    {
        public MainViewModel Main { get; }
        public PlatformWorkspace Workspace { get; }
        public MainView MainViewControl { get; }
        public Window Window { get; }

        public AuditHost(MainViewModel main, PlatformWorkspace workspace)
        {
            Main = main;
            Workspace = workspace;
            MainViewControl = new MainView(main);
            Window = new Window { Width = 1280, Height = 800, Content = MainViewControl };
        }

        public void Dispose()
        {
            Window.Close();
            Main.Dispose();
        }
    }

    private sealed class MutableVisualEnvironment(VisualEnvironmentSnapshot initial) : IVisualEnvironment
    {
        public VisualEnvironmentSnapshot Snapshot { get; private set; } = initial with { IsObservationCurrent = true };
        public event EventHandler? Changed;
        public void Refresh() => Changed?.Invoke(this, EventArgs.Empty);
        public void SetActive(bool active)
        {
            Snapshot = Snapshot with { IsActive = active, IsObservationCurrent = true };
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class TestAccessibility(double scale) : IAccessibilityService
    {
        public double FontScale => scale;
        public event EventHandler? FontScaleChanged { add { } remove { } }
    }

    private sealed class ReadyInit : IDatabaseInitializationService
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Complete() => _ready.TrySetResult();
        public Task InitializeAsync(CancellationToken ct = default) => _ready.Task.WaitAsync(ct);
    }

    private sealed class NoopAuth : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopLocal : ILocalWorkspaceService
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

    private sealed class NoopFiles : ILocalAttachmentFiles, IWorkspaceArchiveFiles, IWorkspaceArchiveService
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => Task.FromResult<ChosenAttachment?>(null);
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default) => Task.FromResult(new LocalAttachmentExportResult(false));
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default) => Task.FromResult(new WorkspaceArchiveExportResult(false));
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => Task.FromResult<Stream?>(null);
        public Task ExportAsync(Stream destination, string password, CancellationToken ct = default) => Task.CompletedTask;
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class NoopSecure : ISecureStorageService
    {
        public Task<string?> GetAsync(string key) => Task.FromResult<string?>(null);
        public Task SetAsync(string key, string value) => Task.CompletedTask;
        public Task<bool> RemoveAsync(string key) => Task.FromResult(true);
    }

    private sealed class NoopPlayback : IMediaPlayback
    {
        public MediaPlaybackAvailability Availability => new(false, "Unused");
        public Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoopAppInfo : IAppInfoService { public AppStatusDto GetStatus() => new("Aquavelle", "0.4.4", "local/wave35-a11y.db"); }
    private sealed class NoopPreferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class NoopProfiles : ILocalProfileService
    {
        private readonly AppProfileDto _profile = new(Guid.NewGuid(), "Local user", Currency.INR, DateTime.UtcNow);
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(_profile);
        public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default) => Task.FromResult(_profile);
    }
}

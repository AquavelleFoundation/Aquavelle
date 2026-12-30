// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Presentation.Companion;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Design;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Presentation.Shell;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Welcome;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Platform;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Views;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Layout;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aquavelle.UI.Tests.Presentation;

/// <summary>
/// Runtime parity and visual-contract verification covering the Phase 1 Figma-approved product surfaces
/// across Light/Dark themes, Frosted/Solid materials, WCAG AA contrast, semantic navigation, and native flows.
/// </summary>
public sealed class FigmaApprovedRuntimeParityTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-figma-parity-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void R838_R886_LightAndDarkThemePaletteMeetsWcagContrastAndBrandMarkRemainsUnchanged(bool dark)
    {
        var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        var host = new Border { Child = new Aquavelle.Presentation.Controls.GlassSurface { IsSolid = false, Child = new TextBlock { Text = "Parity" } } };
        var window = new Window { Width = 640, Height = 480, RequestedThemeVariant = variant, Content = host };

        try
        {
            window.Show();
            Settle(window);

            Color BrushColor(string key)
            {
                Assert.True(window.TryFindResource(key, variant, out var raw), $"Missing theme brush {key} for {variant}.");
                return Assert.IsAssignableFrom<ISolidColorBrush>(raw).Color;
            }

            static double Channel(byte c)
            {
                var v = c / 255.0;
                return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }

            static double Luminance(Color color) =>
                0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);

            static double ContrastRatio(Color fg, Color bg)
            {
                var l1 = Luminance(fg);
                var l2 = Luminance(bg);
                return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
            }

            var bg = BrushColor("AquaBackgroundBrush");
            var surface = BrushColor("AquaSurfaceBrush");
            var raised = BrushColor("AquaRaisedSurfaceBrush");
            var solidGlass = BrushColor("AquaSolidGlassBrush");
            var text = BrushColor("AquaTextBrush");
            var secondary = BrushColor("AquaSecondaryTextBrush");
            var muted = BrushColor("AquaMutedTextBrush");
            var accent = BrushColor("AquaAccentBrush");
            var onAccent = BrushColor("AquaOnAccentBrush");
            var success = BrushColor("AquaSuccessBrush");
            var warning = BrushColor("AquaWarningBrush");
            var error = BrushColor("AquaErrorBrush");

            foreach (var backdrop in new[] { bg, surface, raised, solidGlass })
            {
                Assert.True(ContrastRatio(text, backdrop) >= 7.0, $"Primary text contrast below AAA on {variant}");
                Assert.True(ContrastRatio(secondary, backdrop) >= 4.5, $"Secondary text contrast below AA on {variant}");
                Assert.True(ContrastRatio(muted, backdrop) >= 4.5, $"Muted text contrast below AA on {variant}");
                Assert.True(ContrastRatio(success, backdrop) >= 4.5, $"Success text contrast below AA on {variant}");
                Assert.True(ContrastRatio(warning, backdrop) >= 4.5, $"Warning text contrast below AA on {variant}");
                Assert.True(ContrastRatio(error, backdrop) >= 4.5, $"Error text contrast below AA on {variant}");
            }
            Assert.True(ContrastRatio(onAccent, accent) >= 4.5, $"OnAccent contrast below AA on {variant}");

            Assert.True(window.TryFindResource("AquaGlassBlurRadius", variant, out var blurRaw));
            Assert.Equal(24d, Assert.IsType<double>(blurRaw));
            Assert.Equal(9, BrandMarkGeometry.Polygons.Count);
            Assert.Equal(9, BrandMarkGeometry.Gradients.Count);
            Assert.Equal("c8db4ff9e15dd42f8b576161d801a9a92fec914d309c9b1869b12ed8aa50a506", BrandMarkGeometry.SourceSha256);

            var glass = host.Child as Aquavelle.Presentation.Controls.GlassSurface;
            Assert.NotNull(glass);
            glass!.IsSolid = true;
            Settle(window);
            Assert.True(glass.IsSolid);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task R816_R817_R1252_R1253_WelcomeShellAndDistinctPrimaryNavIconsAndAskMarkPreserveLocalWork()
    {
        Directory.CreateDirectory(_directory);
        var host = new ParityHost(_directory);
        try
        {
            host.Initialization.Complete();
            await host.Main.InitializeAsync();
            host.Window.Show();
            Settle(host.Window);

            // R816: Welcome uses artwork + unchanged BrandMarkView + error-only retry, no preferences gate.
            var welcome = new WelcomeView { DataContext = host.Main.Welcome };
            var retry = welcome.FindControl<Button>("RetryInitialization")!;
            Assert.False(retry.IsVisible);
            Assert.Single(welcome.GetLogicalDescendants().OfType<BrandMarkView>());

            // R817 / R1252 / R1253: Five compact destinations use 5 distinct icons that resolve cleanly in IconView.
            var compactIds = host.Main.CompactModules!.Select(m => m.Id).ToArray();
            var compactIcons = host.Main.CompactModules!.Select(m => m.IconId).ToArray();
            Assert.Equal(new[] { "home", "community", "create", "explore", "profile" }, compactIds);
            Assert.Equal(new[] { "home", "group-filled", "add-circle-filled", "search", "profile" }, compactIcons);
            Assert.Equal(compactIcons.Length, compactIcons.Distinct(StringComparer.Ordinal).Count());

            var spatialShell = host.Window.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.InnvtSpatialShell>().Single();
            Assert.Equal("Aquavelle", spatialShell.AppName);
            var resolved = spatialShell.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.IconView>()
                .Select(i => i.ResolvedIconId)
                .Where(id => !string.IsNullOrEmpty(id))
                .ToArray();
            Assert.Contains("home", resolved);
            Assert.Contains("leaf", resolved);
            Assert.Contains("sparkles", resolved);
            Assert.Contains("compass", resolved);
            var askAvaMark = spatialShell.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>()
                .Single(p => p.Name == "PART_AskAvaMark");
            Assert.Equal(15d, askAvaMark.Width);
            Assert.Equal(15d, askAvaMark.Height);
            Assert.NotNull(askAvaMark.Data);
            Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(askAvaMark.Fill);

            Assert.True(host.Main.Navigate("workspace"));
            Settle(host.Window);
            host.Workspace.Local.ProjectTitle = "Keep across hub navigation";
            Assert.True(host.Main.Navigate("create"));
            Settle(host.Window);
            Assert.Equal("Keep across hub navigation", host.Workspace.Local.ProjectTitle);
        }
        finally
        {
            host.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task R818_R820_R822_R824_R825_R826_R827_R828_R1256_R1258_R1268_R1272_R1284_ProductSurfacesRenderCleanly()
    {
        Directory.CreateDirectory(_directory);
        var host = new ParityHost(_directory);
        try
        {
            host.Initialization.Complete();
            await host.Main.InitializeAsync();
            host.Window.Width = 1080;
            host.Window.Show();
            Settle(host.Window);

            // R818 / R820 / R826 / R1268: Stream modes & Bloom tutorial step editor + caption/player controls
            Assert.True(host.Main.Navigate("bloom"));
            Settle(host.Window);
            var docs = host.Window.GetVisualDescendants().OfType<DocumentsView>().Single();
            Assert.Same(host.Workspace.Bloom, docs.DataContext);
            host.Workspace.Bloom.NewDocument();
            Settle(host.Window);
            Assert.NotNull(docs.FindControl<Button>("AddStepAction"));
            Assert.NotNull(docs.FindControl<Button>("SaveDraftAction"));
            Assert.NotNull(docs.FindControl<Button>("PreparePublicationAction"));
            Assert.NotNull(docs.FindControl<Button>("UploadCaptionAction"));

            // R822 / R825 / R827 / R828 / R1258 / R1272: Market & Haven discovery + read-only visitor guidance + INR field & validation control
            Assert.True(host.Main.Navigate("market"));
            Settle(host.Window);
            var marketView = host.Window.GetVisualDescendants().OfType<DiscoveryView>().Single();
            Assert.Same(host.Workspace.Market, marketView.DataContext);
            host.Workspace.Market.NewDraft();
            host.Workspace.Market.PriceText = "not-a-number";
            Settle(host.Window);
            Assert.Equal("not-a-number", host.Workspace.Market.PriceText);
            Assert.NotNull(marketView.FindControl<Innvt.Framework.Avalonia.Controls.LiveTextBlock>("MarketPriceValidationText"));
            Assert.NotNull(marketView.FindControl<Button>("PrepareEnquiryAction"));

            Assert.True(host.Main.Navigate("haven"));
            Settle(host.Window);
            var havenView = host.Window.GetVisualDescendants().OfType<DiscoveryView>().Single();
            Assert.Same(host.Workspace.Haven, havenView.DataContext);
            Assert.True(host.Workspace.Haven.IsHaven);

            // R819 / R1256 / R1284: Community / Grove progressive views
            Assert.True(host.Main.Navigate("community"));
            Settle(host.Window);
            var groveView = host.Window.GetVisualDescendants().OfType<Aquavelle.UI.Features.Community.CommunityView>().Single();
            Assert.NotNull(groveView.FindControl<Button>("CreateGroupAction"));
            Assert.NotNull(groveView.FindControl<Button>("AcceptInvitationAction"));

            // R824: Language separation + RTL flow
            Assert.True(host.Main.Navigate("language"));
            Settle(host.Window);
            var langView = host.Window.GetVisualDescendants().OfType<LanguageView>().Single();
            Assert.NotNull(langView.FindControl<Button>("SaveAction"));
            Assert.Contains("metric", host.Workspace.Language.UnitSystems);
        }
        finally
        {
            host.Dispose();
        }
    }

    [Fact]
    public void R830_LocalizationHasNonEmptyProductCopyForAllNavigationAndSurfaceKeys()
    {
        foreach (var key in new[]
        {
            "home", "community", "create", "explore", "profile", "workspace", "recovery",
            "welcome", "ui.project.snapshot.import.local", "ui.external.dependencies.heading"
        })
        {
            var value = AppText.Get(key);
            Assert.False(string.IsNullOrWhiteSpace(value), $"Missing localized copy for {key}.");
            Assert.DoesNotContain("TODO", value, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("UNRUN", value, StringComparison.OrdinalIgnoreCase);
        }
    }

    [AvaloniaFact]
    public async Task Wave31_WelcomeInteractiveControls_SyncVendorMode_ReflectLocale_And_EnterStreamViaRetiredSlots()
    {
        Directory.CreateDirectory(_directory);
        var host = new ParityHost(_directory);
        Task? initTask = null;
        try
        {
            initTask = host.Main.InitializeAsync();
            host.Window.Show();
            Settle(host.Window);

            var welcome = Assert.Single(host.Window.GetVisualDescendants().OfType<WelcomeView>());
            var welcomeButtons = welcome.GetVisualDescendants().OfType<Button>().ToArray();
            var memberBtn = welcomeButtons.Single(b => b.Name == "SelectMemberModeAction");
            var vendorBtn = welcomeButtons.Single(b => b.Name == "SelectVendorModeAction");
            var enterBtn = welcomeButtons.Single(b => b.Name == "EnterStreamAction");

            var memberSlot = Assert.IsType<PresentationCommandSlot>(memberBtn.Command);
            var vendorSlot = Assert.IsType<PresentationCommandSlot>(vendorBtn.Command);
            var enterSlot = Assert.IsType<PresentationCommandSlot>(enterBtn.Command);

            Assert.True(memberSlot.CanExecute(null));
            Assert.True(vendorSlot.CanExecute(null));
            Assert.False(enterSlot.CanExecute(null)); // Profile initialization is still pending.
            Assert.True(host.Main.Welcome!.IsMemberMode);
            Assert.False(host.Main.IsVendorMode);

            new ButtonAutomationPeer(vendorBtn).Invoke();
            Settle(host.Window);
            Assert.True(host.Main.Welcome.IsVendorMode);
            Assert.True(host.Main.IsVendorMode);
            Assert.Contains("selected", vendorBtn.Classes);
            Assert.DoesNotContain("selected", memberBtn.Classes);

            new ButtonAutomationPeer(memberBtn).Invoke();
            Settle(host.Window);
            Assert.True(host.Main.Welcome.IsMemberMode);
            Assert.False(host.Main.IsVendorMode);
            Assert.Contains("selected", memberBtn.Classes);

            await host.Workspace.Locale.SaveAsync(new Aquavelle.UI.Localization.LocalePreferences(UiLanguage: "ar", ContentLanguage: "ar"));
            Settle(host.Window);
            Assert.Contains("Arabic", host.Main.Welcome.SelectedLanguageLabel, StringComparison.Ordinal);

            host.Initialization.Complete();
            await initTask;
            Settle(host.Window);
            Assert.False(host.Main.ShowWelcome);

            // Retiring MainView retires Welcome slots cleanly.
            var mainView = Assert.IsType<MainView>(host.Window.Content);
            host.Window.Content = null;
            Settle(host.Window);
            Assert.False(memberSlot.CanExecute(null));
            Assert.False(vendorSlot.CanExecute(null));
            Assert.False(enterSlot.CanExecute(null));
            mainView.RetryWelcomeCleanup();
        }
        finally
        {
            host.Main.SealInteractiveAdmission();
            host.Initialization.Complete();
            if (initTask is not null) await initTask;
            await host.Main.PrepareShutdownAsync();
            host.Dispose();
        }

        // Pre-initialized Profile still starts on Welcome until EnterStreamAction is clicked.
        using var readyHost = await CreateReadyWelcomeHostAsync(Path.Combine(_directory, "ready-enter"));
        try
        {
            readyHost.Window.Show();
            Settle(readyHost.Window);
            Assert.True(readyHost.Main.ShowWelcome);
            var activeWelcome = Assert.Single(readyHost.Window.GetVisualDescendants().OfType<WelcomeView>());
            var activeEnterBtn = activeWelcome.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "EnterStreamAction");
            var activeEnterSlot = Assert.IsType<PresentationCommandSlot>(activeEnterBtn.Command);
            Assert.True(activeEnterSlot.CanExecute(null));
            new ButtonAutomationPeer(activeEnterBtn).Invoke();
            Settle(readyHost.Window);
            Assert.False(readyHost.Main.ShowWelcome);

            readyHost.Window.Content = null;
            Settle(readyHost.Window);
            Assert.False(activeEnterSlot.CanExecute(null));
        }
        finally
        {
            readyHost.Main.SealInteractiveAdmission();
            await readyHost.Main.PrepareShutdownAsync();
        }
    }

    [AvaloniaFact]
    public async Task Wave31_HomeInteractiveCards_MobileThemeToggle_And_WorkspaceIdentity_MatchFigmaV3Parity()
    {
        Directory.CreateDirectory(_directory);
        var host = new ParityHost(_directory);
        try
        {
            host.Window.Width = 390;
            host.Window.Height = 844;
            host.Initialization.Complete();
            await host.Main.InitializeAsync();
            host.Window.Show();
            Settle(host.Window);

            var spatialShell = host.Window.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.InnvtSpatialShell>().Single();
            Assert.True(spatialShell.IsCompactLayout);
            Assert.Equal("Local user", spatialShell.WorkspaceName);
            Assert.Equal("LU", spatialShell.WorkspaceInitials);
            Assert.Equal("Encrypted · Local", spatialShell.WorkspaceStatus);

            var themeBtn = host.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "TopThemeToggleButton");
            var accountBtn = host.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "TopAccountModeButton");
            Assert.True(themeBtn.IsEffectivelyVisible);
            Assert.False(accountBtn.IsEffectivelyVisible);

            new ButtonAutomationPeer(themeBtn).Invoke();
            Settle(host.Window);
            Assert.Equal(AppearanceMode.Dark, host.Main.Appearance.Appearance);
            new ButtonAutomationPeer(themeBtn).Invoke();
            Settle(host.Window);
            Assert.Equal(AppearanceMode.Light, host.Main.Appearance.Appearance);

            void InvokeHomeButton(string name)
            {
                var home = Assert.Single(host.Window.GetVisualDescendants().OfType<Aquavelle.UI.Features.Home.HomeView>());
                var btn = home.FindControl<Button>(name)!;
                Assert.IsType<PresentationCommandSlot>(btn.Command);
                Assert.True(btn.IsEffectivelyVisible);
                Assert.True(btn.IsEffectivelyEnabled);
                new ButtonAutomationPeer(btn).Invoke();
                Settle(host.Window);
            }

            InvokeHomeButton("ReadGuideAction");
            Assert.Equal("atlas", host.Main.SelectedModule!.Id);
            Assert.True(host.Main.Navigate("home")); Settle(host.Window);

            InvokeHomeButton("SaveToAtlasAction");
            Assert.Equal("atlas", host.Main.SelectedModule!.Id);
            Assert.True(host.Main.Navigate("home")); Settle(host.Window);

            InvokeHomeButton("BloomCard");
            Assert.Equal("bloom", host.Main.SelectedModule!.Id);
            Assert.True(host.Main.Navigate("home")); Settle(host.Window);

            InvokeHomeButton("HavenCard");
            Assert.Equal("haven", host.Main.SelectedModule!.Id);
            Assert.True(host.Main.Navigate("home")); Settle(host.Window);

            InvokeHomeButton("GroveCard");
            Assert.Equal("community", host.Main.SelectedModule!.Id);
            Assert.True(host.Main.Navigate("home")); Settle(host.Window);

            InvokeHomeButton("OpenAssistantAction");
            Assert.True(host.Main.IsAssistantOpen);
            host.Main.CloseAssistantCommand.Execute(null); Settle(host.Window);

            InvokeHomeButton("OpenProfileAction");
            Assert.Equal("profile", host.Main.SelectedModule!.Id);
            Assert.True(host.Main.Navigate("home")); Settle(host.Window);

            InvokeHomeButton("OpenAppearanceAction");
            Assert.Same(host.Main.Appearance, host.Main.CurrentModule);
        }
        finally
        {
            host.Main.SealInteractiveAdmission();
            host.Initialization.Complete();
            await host.Main.PrepareShutdownAsync();
            host.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Wave31_CaptureLiveVisualParityRetinaPngs()
    {
        Directory.CreateDirectory(_directory);
        using var host = await CreateReadyWelcomeHostAsync(Path.Combine(_directory, "capture"));
        var outDir = Environment.GetEnvironmentVariable("AQUAVELLE_WAVE31_PNG_DIR");
        try
        {
            host.Main.Appearance.Appearance = AppearanceMode.Dark;
            host.Window.Width = 1280;
            host.Window.Height = 800;
            host.Window.RequestedThemeVariant = ThemeVariant.Dark;
            host.Window.Show();
            Settle(host.Window);

            // 1. Live Welcome screen (Desktop 1280x800 @2x Dark)
            Assert.True(host.Main.ShowWelcome);
            var welcome = Assert.Single(host.Window.GetVisualDescendants().OfType<WelcomeView>());
            var enterBtn = welcome.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "EnterStreamAction");
            Assert.True(welcome.IsEffectivelyVisible);
            Assert.True(enterBtn.IsEffectivelyEnabled);
            RenderRetina(host.Window, 1280, 800, ThemeVariant.Dark, "welcome-dark.png", outDir);

            // 2. Click Enter Stream -> Live Stream / Home Desktop Dark (1280x800 @2x)
            new ButtonAutomationPeer(enterBtn).Invoke();
            Settle(host.Window);
            Assert.False(host.Main.ShowWelcome);
            var home = Assert.Single(host.Window.GetVisualDescendants().OfType<Aquavelle.UI.Features.Home.HomeView>());
            Assert.True(home.IsEffectivelyVisible);
            RenderRetina(host.Window, 1280, 800, ThemeVariant.Dark, "home-desktop-dark.png", outDir);

            // 3. Click TopThemeToggleButton -> Live Stream / Home Desktop Light (1280x800 @2x)
            var themeBtn = host.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "TopThemeToggleButton");
            new ButtonAutomationPeer(themeBtn).Invoke();
            Settle(host.Window);
            Assert.Equal(AppearanceMode.Light, host.Main.Appearance.Appearance);
            RenderRetina(host.Window, 1280, 800, ThemeVariant.Light, "home-desktop-light.png", outDir);

            // 4. Switch back Dark & resize -> Live Mobile Dark (390x844 @2x)
            new ButtonAutomationPeer(themeBtn).Invoke();
            Settle(host.Window);
            Assert.Equal(AppearanceMode.Dark, host.Main.Appearance.Appearance);
            RenderRetina(host.Window, 390, 844, ThemeVariant.Dark, "main-mobile-dark.png", outDir);
            var spatialShell = host.Window.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.InnvtSpatialShell>().Single();
            Assert.True(spatialShell.IsCompactLayout);
            Assert.True(themeBtn.IsEffectivelyVisible);
            var accountBtn = host.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "TopAccountModeButton");
            Assert.False(accountBtn.IsEffectivelyVisible);
        }
        finally
        {
            host.Main.SealInteractiveAdmission();
            await host.Main.PrepareShutdownAsync();
        }
    }

    [AvaloniaFact]
    public async Task Wave32_CaptureWorkspaceRecoveryRetinaPngs()
    {
        Directory.CreateDirectory(_directory);
        using var host = await CreateReadyWelcomeHostAsync(Path.Combine(_directory, "capture-recovery"));
        var outDir = Environment.GetEnvironmentVariable("AQUAVELLE_WAVE32_PNG_DIR");
        try
        {
            host.Main.Appearance.Appearance = AppearanceMode.Dark;
            host.Window.Width = 1280;
            host.Window.Height = 1040;
            host.Window.RequestedThemeVariant = ThemeVariant.Dark;
            host.Window.Show();
            Settle(host.Window);

            var welcome = Assert.Single(host.Window.GetVisualDescendants().OfType<WelcomeView>());
            var enterBtn = welcome.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "EnterStreamAction");
            new ButtonAutomationPeer(enterBtn).Invoke();
            Settle(host.Window);
            Assert.False(host.Main.ShowWelcome);

            Assert.True(host.Main.Navigate("recovery"));
            Settle(host.Window);

            var recovery = Assert.Single(host.Window.GetVisualDescendants().OfType<Aquavelle.UI.Features.Workspace.WorkspaceRecoveryView>());
            Assert.True(recovery.IsEffectivelyVisible);
            foreach (var name in new[]
            {
                "InspectProjectSnapshotAction",
                "InspectProtectedProjectSnapshotAction",
                "ExportAction",
                "PreviewAction",
                "ClearRecoveryAction"
            })
            {
                var ctrl = recovery.FindControl<Button>(name);
                Assert.NotNull(ctrl);
                Assert.True(ctrl!.IsEffectivelyVisible, $"{name} should be visible");
                Assert.True(ctrl.IsEffectivelyEnabled, $"{name} should be enabled");
            }

            RenderRetina(host.Window, 1280, 1040, ThemeVariant.Dark, "recovery-desktop-dark.png", outDir);

            var themeBtn = host.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "TopThemeToggleButton");
            new ButtonAutomationPeer(themeBtn).Invoke();
            Settle(host.Window);
            Assert.Equal(AppearanceMode.Light, host.Main.Appearance.Appearance);
            RenderRetina(host.Window, 1280, 1040, ThemeVariant.Light, "recovery-desktop-light.png", outDir);
        }
        finally
        {
            host.Main.SealInteractiveAdmission();
            await host.Main.PrepareShutdownAsync();
        }
    }

    [AvaloniaFact]
    public async Task Wave34_CaptureDiscoveryLabeledFieldsRetinaPngs()
    {
        Directory.CreateDirectory(_directory);
        using var host = await CreateReadyWelcomeHostAsync(Path.Combine(_directory, "capture-discovery"));
        var outDir = Environment.GetEnvironmentVariable("AQUAVELLE_WAVE34_PNG_DIR");
        try
        {
            host.Main.Appearance.Appearance = AppearanceMode.Dark;
            host.Window.Width = 1280;
            host.Window.Height = 1040;
            host.Window.RequestedThemeVariant = ThemeVariant.Dark;
            host.Window.Show();
            Settle(host.Window);

            var welcome = Assert.Single(host.Window.GetVisualDescendants().OfType<WelcomeView>());
            var enterBtn = welcome.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "EnterStreamAction");
            new ButtonAutomationPeer(enterBtn).Invoke();
            Settle(host.Window);
            Assert.False(host.Main.ShowWelcome);

            Assert.True(host.Main.Navigate("market"));
            Settle(host.Window);

            var discovery = Assert.Single(host.Window.GetVisualDescendants().OfType<DiscoveryView>());
            Assert.True(discovery.IsEffectivelyVisible);
            var newDraftBtn = discovery.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "NewDraftAction");
            new ButtonAutomationPeer(newDraftBtn).Invoke();
            Settle(host.Window);
            Assert.True(host.Workspace.Market.IsEditing);

            LabeledTextField? nameField = null;
            foreach (var name in new[]
            {
                "DiscoveryNameField",
                "DiscoveryRegionField",
                "DiscoveryProductField",
                "DiscoveryPriceField"
            })
            {
                var ctrl = discovery.FindControl<LabeledTextField>(name);
                Assert.NotNull(ctrl);
                Assert.True(ctrl!.IsEffectivelyVisible, $"{name} should be visible");
                if (name == "DiscoveryNameField")
                    nameField = ctrl;
            }

            nameField!.BringIntoView();
            Settle(host.Window);

            RenderRetina(host.Window, 1280, 1040, ThemeVariant.Dark, "discovery-desktop-dark.png", outDir);

            var themeBtn = host.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "TopThemeToggleButton");
            new ButtonAutomationPeer(themeBtn).Invoke();
            Settle(host.Window);
            Assert.Equal(AppearanceMode.Light, host.Main.Appearance.Appearance);
            RenderRetina(host.Window, 1280, 1040, ThemeVariant.Light, "discovery-desktop-light.png", outDir);
        }
        finally
        {
            host.Main.SealInteractiveAdmission();
            await host.Main.PrepareShutdownAsync();
        }
    }

    private static void RenderRetina(Window window, double width, double height, ThemeVariant theme, string fileName, string? pngDir)
    {
        if (Math.Abs(window.RenderScaling - 2.0) > 0.01)
            window.SetRenderScaling(2.0);
        window.Width = width;
        window.Height = height;
        window.RequestedThemeVariant = theme;
        window.Background = new SolidColorBrush(Color.Parse(theme == ThemeVariant.Dark ? "#09090b" : "#f5f6fa"));
        Settle(window);
        Settle(window);
        using var _ = window.CaptureRenderedFrame();
        Settle(window);
        var pixelWidth = (int)Math.Round(width * 2);
        var pixelHeight = (int)Math.Round(height * 2);
        using var bitmap = window.CaptureRenderedFrame();
        Assert.NotNull(bitmap);
        Assert.Equal(pixelWidth, bitmap!.PixelSize.Width);
        Assert.Equal(pixelHeight, bitmap.PixelSize.Height);
        if (!string.IsNullOrWhiteSpace(pngDir))
        {
            Directory.CreateDirectory(pngDir);
            bitmap.Save(Path.Combine(pngDir, fileName), PngBitmapEncoderOptions.Default);
        }
    }

    private static async Task<ParityHost> CreateReadyWelcomeHostAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var initialization = new Initialization();
        initialization.Complete();
        var locale = new AppLocaleService(Path.Combine(directory, "language.json"));
        await locale.InitializeAsync();
        var session = new CloudSessionViewModel(new NoopAuth(), Path.Combine(directory, "gateway.json"));
        await session.InitializeAsync();
        var files = new NoopFiles();
        var workspace = new PlatformWorkspace(locale, session, new NoopLocal(), files, files, files, new NoopPlayback(),
            new ConnectedDraftStore(new NoopSecure(), Path.Combine(directory, "drafts")));
        var profile = new LocalProfileViewModel(new NoopAppInfo(), initialization, new NoopProfiles(), new NoopAccessibility(),
            NullLogger<LocalProfileViewModel>.Instance);
        await profile.InitializeCommand.ExecuteAsync(null);
        var appearance = new AppearanceViewModel(new NoopPreferences(), new ManualVisualEnvironment());
        await appearance.InitializeAsync();
        return new ParityHost(directory, initialization, workspace, profile, appearance);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private sealed class ParityHost : IDisposable
    {
        private readonly string _dir;
        public Initialization Initialization { get; }
        public PlatformWorkspace Workspace { get; }
        public MainViewModel Main { get; }
        public Window Window { get; }

        public ParityHost(string directory)
        {
            _dir = directory;
            Initialization = new Initialization();
            var locale = new AppLocaleService(Path.Combine(directory, "language.json"));
            var session = new CloudSessionViewModel(new NoopAuth(), Path.Combine(directory, "gateway.json"));
            var files = new NoopFiles();
            Workspace = new PlatformWorkspace(locale, session, new NoopLocal(), files, files, files, new NoopPlayback(),
                new ConnectedDraftStore(new NoopSecure(), Path.Combine(directory, "drafts")));
            var profile = new LocalProfileViewModel(new NoopAppInfo(), Initialization, new NoopProfiles(), new NoopAccessibility(),
                NullLogger<LocalProfileViewModel>.Instance);
            Main = new MainViewModel(profile, new AppearanceViewModel(new NoopPreferences(), new ManualVisualEnvironment()), Workspace);
            Window = new Window { Width = 390, Height = 780, Content = new MainView(Main) };
        }

        internal ParityHost(
            string directory,
            Initialization initialization,
            PlatformWorkspace workspace,
            LocalProfileViewModel profile,
            AppearanceViewModel appearance)
        {
            _dir = directory;
            Initialization = initialization;
            Workspace = workspace;
            Main = new MainViewModel(profile, appearance, Workspace);
            Window = new Window { Width = 390, Height = 780, Content = new MainView(Main) };
        }

        public void Dispose()
        {
            Window.Close();
            Main.Dispose();
        }
    }

    private sealed class Initialization : IDatabaseInitializationService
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

    private sealed class NoopAppInfo : IAppInfoService { public AppStatusDto GetStatus() => new("Aquavelle", "0.4.4", "/tmp/parity.db"); }
    private sealed class NoopAccessibility : IAccessibilityService { public double FontScale => 1.0; public event EventHandler? FontScaleChanged { add { } remove { } } }
    private sealed class NoopPreferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class NoopProfiles : ILocalProfileService
    {
        private readonly AppProfileDto _p = new(Guid.NewGuid(), "Local user", Currency.INR, DateTime.UtcNow);
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(_p);
        public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default) => Task.FromResult(_p);
    }
}

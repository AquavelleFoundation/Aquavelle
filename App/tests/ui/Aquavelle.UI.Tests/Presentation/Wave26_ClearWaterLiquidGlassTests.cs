// SPDX-License-Identifier: MPL-2.0
using System;
using System.Linq;
using System.Threading.Tasks;
using Aquavelle.Presentation.Companion;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Design;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Welcome;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Presentation;
using Microsoft.Extensions.Logging.Abstractions;
using ProductGlassSurface = Aquavelle.Presentation.Controls.GlassSurface;

namespace Aquavelle.UI.Tests.Presentation;

public sealed class Wave26_ClearWaterLiquidGlassTests
{
    [AvaloniaTheory]
    [InlineData(false, "#f5f6fa", "#0a6ac4", "#ffffff", "#a3ffffff")]
    [InlineData(true, "#09090b", "#56d6ec", "#05202c", "#a30f1117")]
    public void ClearWater_ConstitutionV3_Tokens_And_FrostedGlass_ApplyWithoutLegacyGrays(
        bool dark,
        string expectedBg,
        string expectedAccent,
        string expectedOnAccent,
        string expectedGlass)
    {
        var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        var host = new ProductGlassSurface
        {
            IsSolid = false,
            Classes = { "glass-toolbar" },
            Child = new TextBlock { Text = "Clear Water", Classes = { "heading" } },
        };
        var window = new Window
        {
            Width = 800,
            Height = 600,
            RequestedThemeVariant = variant,
            Content = host,
        };

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Color ReadColor(string key)
            {
                Assert.True(window.TryFindResource(key, variant, out var value), $"Missing resource {key}");
                return Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
            }

            Assert.Equal(Color.Parse(expectedBg), ReadColor("AquaBackgroundBrush"));
            Assert.Equal(Color.Parse(expectedAccent), ReadColor("AquaAccentBrush"));
            Assert.Equal(Color.Parse(expectedOnAccent), ReadColor("AquaOnAccentBrush"));
            Assert.Equal(Color.Parse(expectedGlass), ReadColor("AquaGlassBrush"));
            Assert.Equal(GlassMaterialMode.FrostedDefault, host.EffectiveMaterialMode);
            Assert.Equal(24d, host.EffectiveBlurRadius);

            host.IsSolid = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(GlassMaterialMode.SolidReducedTransparency, host.EffectiveMaterialMode);
            Assert.Equal(0d, host.EffectiveBlurRadius);

            // Intact 9-polygon original SVG mascot invariant
            Assert.Equal(9, BrandMarkGeometry.Polygons.Count);
            Assert.Equal(9, BrandMarkGeometry.Gradients.Count);
            Assert.Equal("c8db4ff9e15dd42f8b576161d801a9a92fec914d309c9b1869b12ed8aa50a506", BrandMarkGeometry.SourceSha256);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void InnvtWindowChrome_AppliesFrameless52pxTitlebar_And_TrafficLightInset()
    {
        var window = new Window { Width = 1280, Height = 800 };
        try
        {
            InnvtWindowChrome.ApplyForMaterial(window, isSolid: false);
            Assert.Equal(WindowDecorations.Full, window.WindowDecorations);
            Assert.True(window.ExtendClientAreaToDecorationsHint);
            Assert.Equal(InnvtWindowChrome.DefaultTitleBarHeight, window.ExtendClientAreaTitleBarHeightHint);
            Assert.Equal(52d, InnvtWindowChrome.DefaultTitleBarHeight);
            Assert.Equal(Brushes.Transparent, window.Background);
            Assert.Contains(WindowTransparencyLevel.AcrylicBlur, window.TransparencyLevelHint);

            InnvtWindowChrome.ApplyForMaterial(window, isSolid: true);
            Assert.Equal([WindowTransparencyLevel.None], window.TransparencyLevelHint.ToArray());

            var inset = InnvtWindowChrome.GetTrafficLightSafePadding(top: 10, right: 16, forceMacOsInset: true);
            Assert.Equal(78d, inset.Left);
            Assert.Equal(10d, inset.Top);
            Assert.Equal(16d, inset.Right);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ClearWaterBaseShell_BuildsUnifiedInnvtSpatialShell_AcrossDesktopLightDark_Welcome_And_Mobile()
    {
        var cases = new[]
        {
            (Theme: ThemeVariant.Dark, Width: 1280d, Height: 800d, ExpectSpatialShell: true, ExpectCompact: false, Build: (Func<Control>)(() => ClearWaterBaseShell.BuildDesktopShell(ThemeVariant.Dark))),
            (Theme: ThemeVariant.Light, Width: 1280d, Height: 800d, ExpectSpatialShell: true, ExpectCompact: false, Build: (Func<Control>)(() => ClearWaterBaseShell.BuildDesktopShell(ThemeVariant.Light))),
            (Theme: ThemeVariant.Dark, Width: 1280d, Height: 800d, ExpectSpatialShell: false, ExpectCompact: false, Build: (Func<Control>)(() => ClearWaterBaseShell.BuildWelcomeScreen(ThemeVariant.Dark))),
            (Theme: ThemeVariant.Dark, Width: 390d, Height: 844d, ExpectSpatialShell: true, ExpectCompact: true, Build: (Func<Control>)(() => ClearWaterBaseShell.BuildMobileShell(ThemeVariant.Dark))),
        };

        foreach (var entry in cases)
        {
            var view = entry.Build();
            var window = new Window
            {
                Width = entry.Width,
                Height = entry.Height,
                RequestedThemeVariant = entry.Theme,
                Content = view,
            };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                var glassSurfaces = window.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.GlassSurface>().ToArray();
                Assert.NotEmpty(glassSurfaces);

                if (entry.ExpectSpatialShell)
                {
                    var spatial = Assert.Single(window.GetVisualDescendants().OfType<InnvtSpatialShell>());
                    Assert.Equal("Aquavelle", spatial.AppName);
                    Assert.Equal(entry.ExpectCompact, spatial.IsCompactLayout);
                    Assert.Equal(["stream", "grove", "bloom", "haven"], spatial.PrimaryNavItems.Select(item => item.Id).ToArray());
                }
                else
                {
                    Assert.NotEmpty(window.GetVisualDescendants().OfType<BrandMarkView>());
                }
            }
            finally
            {
                window.Close();
            }
        }
    }
}

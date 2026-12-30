// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Presentation.Companion;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using BrandMarkView = Aquavelle.Presentation.Companion.BrandMarkView;
using FrameworkGlassSurface = Innvt.Framework.Avalonia.Controls.GlassSurface;
using FrameworkIconView = Innvt.Framework.Avalonia.Controls.IconView;
using InnvtSpatialShell = Innvt.Framework.Avalonia.Controls.InnvtSpatialShell;
using SpatialCollectionItem = Innvt.Framework.Avalonia.Controls.SpatialCollectionItem;
using SpatialNavItem = Innvt.Framework.Avalonia.Controls.SpatialNavItem;
using PathShape = Avalonia.Controls.Shapes.Path;

namespace Aquavelle.UI.Views;

/// <summary>
/// Constitution v3 Unified Spatial Glassmorphism composition for Aquavelle across Desktop Light/Dark,
/// Warm Illustrated Welcome with the intact 9-polygon SVG mascot, and Compact Mobile (390x844).
/// Hosts real <see cref="InnvtSpatialShell"/> directly to guarantee 1:1 layout geometry with all Innvt apps.
/// </summary>
public static class ClearWaterBaseShell
{
    public enum ClearWaterPillar
    {
        Stream,
        Grove,
        Bloom,
        Market,
        Haven,
        Atlas,
        Ask,
        Profile,
    }

    private static AvaloniaList<SpatialNavItem> CreatePrimaryNavItems(ClearWaterPillar activePillar) =>
    [
        new() { Id = "stream", Label = "Stream", IconId = "home", IsActive = activePillar == ClearWaterPillar.Stream },
        new() { Id = "grove", Label = "Grove", IconId = "leaf", Badge = "12", IsActive = activePillar == ClearWaterPillar.Grove },
        new() { Id = "bloom", Label = "Bloom Showcase", IconId = "sparkles", IsActive = activePillar == ClearWaterPillar.Bloom },
        new() { Id = "haven", Label = "Nature Havens", IconId = "compass", IsActive = activePillar == ClearWaterPillar.Haven },
    ];

    private static AvaloniaList<SpatialCollectionItem> CreateDiscoveryCollections() =>
    [
        new() { Id = "atlas", Label = "Atlas Encyclopedia", Meta = "4.2k" },
        new() { Id = "market", Label = "Market · Vendors", Meta = "Live" },
        new() { Id = "profile", Label = "Profile" },
    ];

    /// <summary>Builds the Desktop (1280x800) Spatial Glassmorphism v3 frame over real <see cref="InnvtSpatialShell"/>.</summary>
    public static Control BuildDesktopShell(
        ThemeVariant theme,
        bool isSolid = false,
        ClearWaterPillar activePillar = ClearWaterPillar.Stream,
        bool isVendorMode = false,
        Action<ThemeVariant>? onToggleTheme = null)
    {
        var isDark = theme == ThemeVariant.Dark;
        var root = new Panel
        {
            Width = 1280,
            Height = 800,
            ClipToBounds = true,
        };
        root.Children.Add(BuildSpatialAuroraBackdrop(isDark, isMobile: false));

        var shell = new InnvtSpatialShell
        {
            AppName = "Aquavelle",
            AppIconId = "droplet",
            ActiveNavId = MapPillarId(activePillar),
            ActiveSectionTitle = MapPillarTitle(activePillar),
            SearchPlaceholder = "Search species, aquaculture research, or havens…",
            PrimaryNavHeader = "WORKSPACE",
            PrimaryNavItems = CreatePrimaryNavItems(activePillar),
            CollectionsTitle = "DISCOVER",
            CollectionItems = CreateDiscoveryCollections(),
            AskAvaLabel = "Ask Ava",
            AskAvaBadge = "50/50",
            SettingsLabel = "Settings",
            WorkspaceName = "Personal Workspace",
            WorkspaceStatus = "Encrypted · Local",
            WorkspaceInitials = "JP",
            IsSolid = isSolid,
            ShowSimulatedTrafficLights = true,
            ReserveMacOsTrafficLightInset = false,
            ShellCornerRadius = new CornerRadius(20),
            TopActions = BuildTopActions(theme, isVendorMode, isCompact: false, onToggleTheme),
            MainContent = BuildStreamStage(isDark, isMobile: false),
        };

        root.Children.Add(new Border
        {
            Margin = new Thickness(40, 34),
            CornerRadius = new CornerRadius(20),
            BoxShadow = BoxShadows.Parse(isDark ? "0 30 70 0 #94000000, 0 6 20 0 #52000000" : "0 26 64 0 #210F172A, 0 4 16 0 #0F0F172A"),
            Child = shell,
        });
        return root;
    }

    /// <summary>Builds the Compact Mobile (390x844) layout over real <see cref="InnvtSpatialShell"/> with VisionOS 50px ornament dock.</summary>
    public static Control BuildMobileShell(
        ThemeVariant theme,
        bool isSolid = false,
        ClearWaterPillar activePillar = ClearWaterPillar.Stream)
    {
        var isDark = theme == ThemeVariant.Dark;
        var root = new Panel
        {
            Width = 390,
            Height = 844,
            ClipToBounds = true,
        };
        root.Children.Add(BuildSpatialAuroraBackdrop(isDark, isMobile: true));

        var shell = new InnvtSpatialShell
        {
            AppName = "Aquavelle",
            AppIconId = "droplet",
            ActiveNavId = MapPillarId(activePillar),
            ActiveSectionTitle = MapPillarTitle(activePillar),
            PrimaryNavHeader = "WORKSPACE",
            PrimaryNavItems = CreatePrimaryNavItems(activePillar),
            CollectionsTitle = "DISCOVER",
            CollectionItems = CreateDiscoveryCollections(),
            IsSolid = isSolid,
            ShowSimulatedTrafficLights = false,
            ReserveMacOsTrafficLightInset = false,
            ShellCornerRadius = new CornerRadius(0),
            CompactBreakpoint = 680,
            TopActions = BuildTopActions(theme, isVendorMode: false, isCompact: true, onToggleTheme: null),
            MainContent = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = BuildStreamStage(isDark, isMobile: true),
            },
        };
        root.Children.Add(shell);
        return root;
    }

    /// <summary>Builds the Warm Illustrated Clear-Water Welcome Screen (1280x800) with the intact 9-polygon original SVG mascot.</summary>
    public static Control BuildWelcomeScreen(
        ThemeVariant theme,
        bool isSolid = false,
        bool isVendorMode = false)
    {
        var isDark = theme == ThemeVariant.Dark;
        var root = new Panel
        {
            Width = 1280,
            Height = 800,
            ClipToBounds = true,
        };
        root.Children.Add(BuildSpatialAuroraBackdrop(isDark, isMobile: false));

        var windowShell = new FrameworkGlassSurface
        {
            IsSolid = isSolid,
            BlurRadius = 42,
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Classes = { "spatial-window" },
        };

        var chromeBar = new Border
        {
            Height = 52,
            Padding = new Thickness(16, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = new SolidColorBrush(Color.Parse(isDark ? "#14FFFFFF" : "#140F172A")),
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                ColumnSpacing = 12,
                Children =
                {
                    SetColumn(new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 10,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new StackPanel
                            {
                                Orientation = Orientation.Horizontal,
                                Spacing = 6,
                                VerticalAlignment = VerticalAlignment.Center,
                                Children =
                                {
                                    MakeTrafficDot("#FF5F57"),
                                    MakeTrafficDot("#FEBC2E"),
                                    MakeTrafficDot("#28C840"),
                                },
                            },
                            new Border
                            {
                                Width = 1,
                                Height = 16,
                                Margin = new Thickness(2, 0),
                                Background = new SolidColorBrush(Color.Parse(isDark ? "#1FFFFFFF" : "#140F172A")),
                            },
                            new Border
                            {
                                Width = 24,
                                Height = 24,
                                CornerRadius = new CornerRadius(8),
                                Background = SoftAccentBrush(isDark),
                                BorderBrush = BorderAccentBrush(isDark),
                                BorderThickness = new Thickness(1),
                                Child = new FrameworkIconView
                                {
                                    IconId = "droplet",
                                    IconSize = 14,
                                    Foreground = AccentBrush(isDark),
                                    IsDecorative = true,
                                    HorizontalAlignment = HorizontalAlignment.Center,
                                    VerticalAlignment = VerticalAlignment.Center,
                                },
                            },
                            new TextBlock
                            {
                                Text = "Aquavelle",
                                FontSize = 13.5,
                                FontWeight = FontWeight.SemiBold,
                                Foreground = PrimaryTextBrush(isDark),
                                VerticalAlignment = VerticalAlignment.Center,
                            },
                            new TextBlock
                            {
                                Text = "· Welcome",
                                FontSize = 12.5,
                                Opacity = 0.60,
                                Foreground = PrimaryTextBrush(isDark),
                                VerticalAlignment = VerticalAlignment.Center,
                            },
                        },
                    }, 0),
                    SetColumn(new Border
                    {
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(8, 3),
                        Background = new SolidColorBrush(Color.Parse(isDark ? "#14FFFFFF" : "#0F0F172A")),
                        BorderBrush = new SolidColorBrush(Color.Parse(isDark ? "#18FFFFFF" : "#140F172A")),
                        BorderThickness = new Thickness(1),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = "Encrypted · Local Ready",
                            FontSize = 11,
                            FontWeight = FontWeight.Medium,
                            Foreground = SecondaryTextBrush(isDark),
                        },
                    }, 2),
                },
            },
        };

        // Illustrated Panoramic Water Garden Scene + Calm Sunbeam + Soft Wave + Intact 9-Polygon BrandMarkView
        var sceneBanner = new Border
        {
            CornerRadius = new CornerRadius(14),
            ClipToBounds = true,
            BorderBrush = new SolidColorBrush(Color.Parse(isDark ? "#1FFFFFFF" : "#180F172A")),
            BorderThickness = new Thickness(1),
            Height = 236,
        };
        var sceneLayers = new Grid();
        sceneLayers.Children.Add(new Image
        {
            Source = LoadEmbeddedSceneBitmap("avares://Aquavelle.UI/Assets/welcome/water-garden.png"),
            Stretch = Stretch.UniformToFill,
            IsHitTestVisible = false,
            Focusable = false,
        });
        sceneLayers.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.85, 0.85, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.Parse("#42FDE68A"), 0.0),
                    new GradientStop(Color.Parse("#2456D6EC"), 0.45),
                    new GradientStop(Color.Parse("#00000000"), 1.0),
                ],
            },
        });
        sceneLayers.Children.Add(new PathShape
        {
            IsHitTestVisible = false,
            Stroke = new SolidColorBrush(Color.FromArgb(0x5A, 0xFF, 0xFF, 0xFF)),
            StrokeThickness = 1.5,
            Stretch = Stretch.Fill,
            Height = 24,
            Margin = new Thickness(0, 0, 0, 32),
            VerticalAlignment = VerticalAlignment.Bottom,
            Data = Geometry.Parse("M 0,14 Q 140,2 280,14 T 560,14 T 840,14"),
        });
        sceneLayers.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0.0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1.0, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.Parse("#0009090B"), 0.0),
                    new GradientStop(Color.Parse(isDark ? "#520C1018" : "#22EFF8FF"), 0.54),
                    new GradientStop(Color.Parse(isDark ? "#E6111319" : "#EBFFFFFF"), 1.0),
                ],
            },
        });
        sceneLayers.Children.Add(new FrameworkGlassSurface
        {
            IsSolid = isSolid,
            BlurRadius = 26,
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(18, 12),
            Margin = new Thickness(0, 0, 0, 14),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = new BrandMarkView { Width = 84, Height = 58 },
        });
        sceneBanner.Child = sceneLayers;

        var copyStack = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        copyStack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 3),
            Background = SoftAccentBrush(isDark),
            BorderBrush = BorderAccentBrush(isDark),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock
            {
                Text = "CLEAR WATER · SPATIAL NATURE PLATFORM",
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                LetterSpacing = 0.7,
                Foreground = AccentBrush(isDark),
            },
        });
        copyStack.Children.Add(new TextBlock
        {
            Text = "Welcome to Aquavelle",
            FontSize = 28,
            FontWeight = FontWeight.SemiBold,
            LetterSpacing = -0.6,
            Foreground = PrimaryTextBrush(isDark),
            TextAlignment = TextAlignment.Center,
        });
        copyStack.Children.Add(new TextBlock
        {
            Text = "A living platform for aquaculture, nature conservation, and sustainable farming — private on your device.",
            FontSize = 13.5,
            Foreground = SecondaryTextBrush(isDark),
            TextAlignment = TextAlignment.Center,
        });

        var highlightsGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            ColumnSpacing = 12,
        };
        highlightsGrid.Children.Add(SetColumn(MakeHighlightCard(
            isDark,
            "01 · STREAM & RESEARCH",
            "Aquaculture & Field Science",
            "Peer-reviewed water chemistry, biofilter tuning, and watershed notes."), 0));
        highlightsGrid.Children.Add(SetColumn(MakeHighlightCard(
            isDark,
            "02 · ETHICAL HAVENS",
            "Living Sanctuaries, Never Zoos",
            "Verified mangrove reserves, estuarine habitats, and ecological retreats."), 1));
        highlightsGrid.Children.Add(SetColumn(MakeHighlightCard(
            isDark,
            "03 · ASK AVA · 50/50 LOCAL",
            "Private On-Device Companion",
            "Species care, planted biotopes, and farm journal insights without cloud leakage."), 2));

        // Bottom Architectural Action Bar (32px / 8px buttons — zero egg buttons)
        var segmentBorder = new Border
        {
            Height = 32,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(3),
            Background = new SolidColorBrush(Color.Parse(isDark ? "#0FFFFFFF" : "#A6FFFFFF")),
            BorderBrush = new SolidColorBrush(Color.Parse(isDark ? "#17FFFFFF" : "#160F172A")),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                Children =
                {
                    MakeSegmentChip("Member", !isVendorMode, isDark),
                    MakeSegmentChip("Vendor", isVendorMode, isDark),
                },
            },
        };
        var languageChip = new Border
        {
            Height = 32,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 0),
            Background = new SolidColorBrush(Color.Parse(isDark ? "#0FFFFFFF" : "#A6FFFFFF")),
            BorderBrush = new SolidColorBrush(Color.Parse(isDark ? "#17FFFFFF" : "#160F172A")),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock
            {
                Text = "All World Languages · English",
                FontSize = 12.5,
                FontWeight = FontWeight.Medium,
                Foreground = SecondaryTextBrush(isDark),
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var enterButton = new Button
        {
            Classes = { "primary" },
            Height = 32,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = "Enter Stream",
                        FontSize = 12.5,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = OnAccentBrush(isDark),
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    new FrameworkIconView
                    {
                        IconId = "arrow-right",
                        IconSize = 14,
                        Foreground = OnAccentBrush(isDark),
                        IsDecorative = true,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            },
        };
        var actionBar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 12,
            Children =
            {
                SetColumn(segmentBorder, 0),
                SetColumn(languageChip, 1),
                SetColumn(enterButton, 2),
            },
        };

        var bodyStack = new StackPanel
        {
            Margin = new Thickness(28, 22),
            Spacing = 18,
            Children = { sceneBanner, copyStack, highlightsGrid, actionBar },
        };

        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        layout.Children.Add(SetRow(chromeBar, 0));
        layout.Children.Add(SetRow(bodyStack, 1));
        windowShell.Child = layout;

        root.Children.Add(new Border
        {
            Margin = new Thickness(72, 34),
            CornerRadius = new CornerRadius(20),
            BoxShadow = BoxShadows.Parse(isDark ? "0 30 70 0 #94000000, 0 6 20 0 #52000000" : "0 26 64 0 #210F172A, 0 4 16 0 #0F0F172A"),
            Child = windowShell,
        });
        return root;
    }

    private static StackPanel BuildTopActions(ThemeVariant theme, bool isVendorMode, bool isCompact, Action<ThemeVariant>? onToggleTheme)
    {
        var isDark = theme == ThemeVariant.Dark;
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (!isCompact)
        {
            panel.Children.Add(new Button
            {
                Classes = { "subtle" },
                Height = 32,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 0),
                Content = new TextBlock
                {
                    Text = isVendorMode ? "Vendor" : "Member",
                    FontSize = 12.5,
                    FontWeight = FontWeight.Medium,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }

        var themeBtn = new Button
        {
            Classes = { "subtle", "icon-only" },
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Foreground = PrimaryTextBrush(isDark),
            Content = new FrameworkIconView
            {
                IconId = isDark ? "sun" : "moon",
                IconSize = 15,
                Foreground = PrimaryTextBrush(isDark),
                IsDecorative = true,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        if (onToggleTheme is not null)
            themeBtn.Click += (_, _) => onToggleTheme(isDark ? ThemeVariant.Light : ThemeVariant.Dark);
        panel.Children.Add(themeBtn);

        panel.Children.Add(new Button
        {
            Classes = { "primary" },
            Height = 32,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FrameworkIconView
                    {
                        IconId = "plus",
                        IconSize = 14,
                        Foreground = OnAccentBrush(isDark),
                        IsDecorative = true,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = "Share",
                        FontSize = 12.5,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = OnAccentBrush(isDark),
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            },
        });
        return panel;
    }

    private static StackPanel BuildStreamStage(bool isDark, bool isMobile)
    {
        var stack = new StackPanel { Spacing = 14 };

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 12,
        };
        var titleBlock = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock
                {
                    Text = "CLEAR WATER · NATURE & AQUACULTURE",
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    LetterSpacing = 0.7,
                    Foreground = AccentBrush(isDark),
                },
                new TextBlock
                {
                    Text = "Morning Stream",
                    FontSize = 20,
                    FontWeight = FontWeight.SemiBold,
                    LetterSpacing = -0.35,
                    Foreground = PrimaryTextBrush(isDark),
                },
            },
        };
        header.Children.Add(SetColumn(titleBlock, 0));
        if (!isMobile)
        {
            header.Children.Add(SetColumn(new TextBlock
            {
                Text = "All World Languages · Local Ready",
                FontSize = 12,
                Foreground = MutedTextBrush(isDark),
                VerticalAlignment = VerticalAlignment.Bottom,
            }, 1));
        }
        stack.Children.Add(header);

        // Featured Field Research Spatial Glass Card (CornerRadius=14)
        var featuredCard = MakeSpatialCard(isDark, padding: new Thickness(20), child: new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock
                {
                    Text = "FEATURED FIELD RESEARCH",
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    LetterSpacing = 0.7,
                    Foreground = AccentBrush(isDark),
                },
                new TextBlock
                {
                    Text = "Closed-Loop Recirculating Aquaponics for Native Freshwater Ecosystems",
                    FontSize = isMobile ? 16 : 18,
                    FontWeight = FontWeight.SemiBold,
                    LetterSpacing = -0.2,
                    Foreground = PrimaryTextBrush(isDark),
                    TextWrapping = TextWrapping.Wrap,
                },
                new TextBlock
                {
                    Text = "New biological filtration methods cut water exchange by 92% while thriving alongside native aquatic flora — curated from peer-reviewed aquaculture journals.",
                    FontSize = 13,
                    LineHeight = 19,
                    MaxWidth = 680,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Foreground = MutedTextBrush(isDark),
                    TextWrapping = TextWrapping.Wrap,
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Margin = new Thickness(0, 4, 0, 0),
                    Children =
                    {
                        new Button
                        {
                            Classes = { "primary" },
                            Height = 32,
                            CornerRadius = new CornerRadius(8),
                            Padding = new Thickness(12, 0),
                            Content = new TextBlock
                            {
                                Text = "Read Guide",
                                FontSize = 12.5,
                                FontWeight = FontWeight.SemiBold,
                                Foreground = OnAccentBrush(isDark),
                                VerticalAlignment = VerticalAlignment.Center,
                            },
                        },
                        new Button
                        {
                            Classes = { "subtle" },
                            Height = 32,
                            CornerRadius = new CornerRadius(8),
                            Padding = new Thickness(12, 0),
                            Content = new TextBlock
                            {
                                Text = "Save to Atlas",
                                FontSize = 12.5,
                                FontWeight = FontWeight.Medium,
                                VerticalAlignment = VerticalAlignment.Center,
                            },
                        },
                    },
                },
            },
        });
        stack.Children.Add(featuredCard);

        // 3-Card Bento Discovery Row (3 columns desktop, stacked mobile)
        var bentoGrid = new Grid
        {
            ColumnDefinitions = isMobile ? new ColumnDefinitions("*") : new ColumnDefinitions("*,*,*"),
            RowDefinitions = isMobile ? new RowDefinitions("Auto,Auto,Auto") : new RowDefinitions("Auto"),
            ColumnSpacing = 12,
            RowSpacing = 12,
        };
        var cards = new[]
        {
            MakeHighlightCard(isDark, "BLOOM", "Planted River Biotope", "Step-by-step natural substrate build & lighting spectrum notes."),
            MakeHighlightCard(isDark, "HAVEN", "Silent Valley Sanctuary", "Ethical open-habitat wetland retreat · Verified zero-captivity."),
            MakeHighlightCard(isDark, "GROVE", "Monsoon Pond Prep", "38 growers sharing pH stabilization & oxygen tips today."),
        };
        for (var i = 0; i < cards.Length; i++)
            bentoGrid.Children.Add(SetPosition(cards[i], isMobile ? i : 0, isMobile ? 0 : i));
        stack.Children.Add(bentoGrid);

        return stack;
    }

    private static Control BuildSpatialAuroraBackdrop(bool isDark, bool isMobile)
    {
        var panel = new Panel { IsHitTestVisible = false };
        panel.Children.Add(new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.42, 1.0, RelativeUnit.Relative),
                GradientStops = isDark
                    ? [new GradientStop(Color.Parse("#0B0D14"), 0.0), new GradientStop(Color.Parse("#07080D"), 0.55), new GradientStop(Color.Parse("#0C0E17"), 1.0)]
                    : [new GradientStop(Color.Parse("#E7EDF7"), 0.0), new GradientStop(Color.Parse("#EEF2F8"), 0.52), new GradientStop(Color.Parse("#E4EAF4"), 1.0)],
            },
        });
        var s = isMobile ? 0.58 : 1.0;
        panel.Children.Add(CreateGlowOrb(
            Color.Parse(isDark ? "#420A6AC4" : "#290A6AC4"),
            -120 * s, -90 * s, 720 * s, 540 * s));
        panel.Children.Add(CreateGlowOrb(
            Color.Parse(isDark ? "#3356D6EC" : "#3856D6EC"),
            (isMobile ? 160 : 620) * s, -40 * s, 680 * s, 520 * s));
        panel.Children.Add(CreateGlowOrb(
            Color.Parse(isDark ? "#2410B981" : "#2634D399"),
            (isMobile ? 20 : 280) * s, (isMobile ? 460 : 420) * s, 640 * s, 460 * s));
        return panel;
    }

    private static Border MakeSpatialCard(bool isDark, Thickness padding, Control child) => new()
    {
        CornerRadius = new CornerRadius(14),
        Padding = padding,
        Background = new SolidColorBrush(Color.Parse(isDark ? "#0CFFFFFF" : "#B8FFFFFF")),
        BorderBrush = new SolidColorBrush(Color.Parse(isDark ? "#16FFFFFF" : "#130F172A")),
        BorderThickness = new Thickness(1),
        BoxShadow = BoxShadows.Parse(isDark ? "0 8 24 0 #38000000" : "0 6 20 0 #0D0F172A"),
        Child = child,
    };

    private static Border MakeHighlightCard(bool isDark, string eyebrow, string title, string summary) => MakeSpatialCard(
        isDark,
        padding: new Thickness(16),
        child: new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock
                {
                    Text = eyebrow,
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    LetterSpacing = 0.7,
                    Foreground = AccentBrush(isDark),
                },
                new TextBlock
                {
                    Text = title,
                    FontSize = 14,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = PrimaryTextBrush(isDark),
                    TextWrapping = TextWrapping.Wrap,
                },
                new TextBlock
                {
                    Text = summary,
                    FontSize = 12,
                    LineHeight = 17,
                    Foreground = MutedTextBrush(isDark),
                    TextWrapping = TextWrapping.Wrap,
                },
            },
        });

    private static Border MakeSegmentChip(string text, bool active, bool isDark) => new()
    {
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(11, 0),
        Background = active ? SoftAccentBrush(isDark) : Brushes.Transparent,
        BorderBrush = active ? BorderAccentBrush(isDark) : Brushes.Transparent,
        BorderThickness = new Thickness(1),
        VerticalAlignment = VerticalAlignment.Stretch,
        Child = new TextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = active ? FontWeight.SemiBold : FontWeight.Medium,
            Foreground = active ? AccentBrush(isDark) : MutedTextBrush(isDark),
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private static string MapPillarId(ClearWaterPillar pillar) => pillar switch
    {
        ClearWaterPillar.Grove => "grove",
        ClearWaterPillar.Bloom => "bloom",
        ClearWaterPillar.Haven => "haven",
        _ => "stream",
    };

    private static string MapPillarTitle(ClearWaterPillar pillar) => pillar switch
    {
        ClearWaterPillar.Grove => "Grove",
        ClearWaterPillar.Bloom => "Bloom Showcase",
        ClearWaterPillar.Haven => "Nature Havens",
        _ => "Stream",
    };

    private static Border MakeTrafficDot(string hex) => new()
    {
        Width = 12,
        Height = 12,
        CornerRadius = new CornerRadius(6),
        Background = new SolidColorBrush(Color.Parse(hex)),
    };

    private static Control CreateGlowOrb(Color color, double left, double top, double width, double height) => new Border
    {
        Width = width,
        Height = height,
        Margin = new Thickness(left, top, 0, 0),
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false,
        Background = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(color, 0.0),
                new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1.0),
            ],
        },
    };

    private static Bitmap LoadEmbeddedSceneBitmap(string avaresUri)
    {
        using var stream = AssetLoader.Open(new Uri(avaresUri));
        return new Bitmap(stream);
    }

    private static IBrush AccentBrush(bool isDark) => new SolidColorBrush(Color.Parse(isDark ? "#56D6EC" : "#0A6AC4"));
    private static IBrush OnAccentBrush(bool isDark) => new SolidColorBrush(Color.Parse(isDark ? "#05202C" : "#FFFFFF"));
    private static IBrush SoftAccentBrush(bool isDark) => new SolidColorBrush(Color.Parse(isDark ? "#2656D6EC" : "#1B0A6AC4"));
    private static IBrush BorderAccentBrush(bool isDark) => new SolidColorBrush(Color.Parse(isDark ? "#5756D6EC" : "#450A6AC4"));
    private static IBrush PrimaryTextBrush(bool isDark) => new SolidColorBrush(Color.Parse(isDark ? "#F4F4F6" : "#14161C"));
    private static IBrush SecondaryTextBrush(bool isDark) => new SolidColorBrush(Color.Parse(isDark ? "#C4C4CC" : "#3F3F46"));
    private static IBrush MutedTextBrush(bool isDark) => new SolidColorBrush(Color.Parse(isDark ? "#9A9AA6" : "#52525B"));

    private static T SetColumn<T>(T control, int col) where T : Control { Grid.SetColumn(control, col); return control; }
    private static T SetRow<T>(T control, int row) where T : Control { Grid.SetRow(control, row); return control; }
    private static T SetPosition<T>(T control, int row, int col) where T : Control
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, col);
        return control;
    }
}

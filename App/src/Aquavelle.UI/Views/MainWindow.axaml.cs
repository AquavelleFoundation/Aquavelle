// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using Avalonia.Threading;
using Aquavelle.UI.Shell;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _chromeSource;
    private EventHandler? _chromeEffectsChanged;

    public MainWindow(MainViewModel source) : this()
    {
        // The unchanged XAML Content is exactly this single MainView, never a tree search.
        if (Content is not MainView view) throw new InvalidOperationException("The original main view is unavailable.");
        _chromeSource = source;
        InnvtWindowChrome.ApplyDesktopWindowDefaults(
            this,
            defaultWidth: 1280d,
            defaultHeight: 800d,
            minWidth: 360d,
            minHeight: 480d,
            allowTransparency: !source.Appearance.EffectiveSolid);
        _chromeEffectsChanged = (_, _) =>
        {
            if (_chromeSource is not { } current) return;
            if (Dispatcher.UIThread.CheckAccess())
                InnvtWindowChrome.ApplyForMaterial(this, current.Appearance.EffectiveSolid);
            else
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_chromeSource, current))
                        InnvtWindowChrome.ApplyForMaterial(this, current.Appearance.EffectiveSolid);
                });
        };
        source.Appearance.EffectsChanged += _chromeEffectsChanged;
        Closed += OnChromeWindowClosed;
        view.PublishSource(source);
        DataContext = source;
    }

    public MainWindow()
    {
        InitializeComponent();
        InnvtWindowChrome.ApplyDesktopWindowDefaults(
            this,
            defaultWidth: 1280d,
            defaultHeight: 800d,
            minWidth: 360d,
            minHeight: 480d,
            allowTransparency: true);
    }

    private void OnChromeWindowClosed(object? sender, EventArgs args)
    {
        Closed -= OnChromeWindowClosed;
        if (_chromeSource is { } source && _chromeEffectsChanged is { } handler)
            source.Appearance.EffectsChanged -= handler;
        _chromeSource = null;
        _chromeEffectsChanged = null;
    }
}

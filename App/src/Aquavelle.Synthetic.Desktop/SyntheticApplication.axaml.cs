// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.Synthetic.Desktop;

public partial class SyntheticApplication : Avalonia.Application
{
    private SyntheticPreviewWindow? _window;
    private bool _desktopExited;
    private bool _desktopShutdownInProgress;

    public static InnvtAppIdentity DefaultIdentity { get; } = new(
        brandId: "aquavelle-synthetic",
        displayName: "Aquavelle Synthetic Preview",
        applicationId: "com.innvt.aquavelle.synthetic");

    public SyntheticApplication()
    {
        InnvtApplicationConfigurator.Configure(this, DefaultIdentity);
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);
    public override void OnFrameworkInitializationCompleted()
    {
        var desktop = ApplicationLifetime as IClassicDesktopStyleApplicationLifetime
            ?? throw new NotSupportedException("This distinct synthetic head requires the Desktop lifetime.");
        if (_window is not null) throw new InvalidOperationException("The synthetic head is already composed.");
        // No production App/DI/StorageIdentity/Infrastructure/PlatformWorkspace composition.
        var window = SyntheticPreviewWindow.CreateMemoryOnly();
        _window = window;
        desktop.MainWindow = window;
        desktop.Exit += (_, _) => _desktopExited = true;
        desktop.ShutdownRequested += (_, args) =>
        {
            if (window.ExitAllowed || window.TryAllowTerminalFailureExit())
            {
                _desktopShutdownInProgress = true;
                return;
            }
            args.Cancel = true; window.RequestClose();
        };
        window.Closed += (_, _) =>
        {
            if (window.ExitAllowed && !_desktopExited && !_desktopShutdownInProgress) desktop.Shutdown();
        };
        var prepared = window.Prepare();
        base.OnFrameworkInitializationCompleted();
        if (prepared) window.Start();
    }
}
